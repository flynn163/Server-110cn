using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110BakalRaidModule
{
    public sealed partial class Client110BakalRaidCoordinator
    {
        /// <summary>校验成员当前是否满足巴卡尔复活币递增等待冷却（[REVIVAL TIME] 15/30/45/60s）。</summary>
        internal bool TryCheckReviveCooldownLocked(
            BakalRaidInstance raid,
            Guid sessionId,
            long nowUnixSec,
            out uint remainingSeconds)
        {
            remainingSeconds = 0u;
            if (!_options.EnableRevivalCooldown)
                return true;

            var member = raid.FindMember(sessionId);
            if (member is null || member.NextReviveAllowedUnixSec <= nowUnixSec)
                return true;

            remainingSeconds = (uint)(member.NextReviveAllowedUnixSec - nowUnixSec);
            return false;
        }

        /// <summary>在执行 C41 复活前校验巴卡尔本小队独立复活币上限（普通 8 / 困难 4 + 支援加币）与可选个人递增等待时间（15/30/45/60s）。</summary>
        public async ValueTask<RouteResult?> TryRejectReviveIfExhaustedAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            if (run is not { Phase: LocalDungeonPhase.Ready, Definition.Id: var dungeonId } || !_dungeonsById.ContainsKey(dungeonId))
                return null;

            bool exhausted = false;
            uint used = 0;
            uint max = 0;
            uint cooldownRemain = 0;
            long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && TryGetMemberParty(raid, raid.FindMember(context.Session.Id), out var party))
                {
                    uint partyMax = party.MaxReviveCoins(raid.IsHard);
                    if (_options.EnforceReviveCoinLimit && party.UsedReviveCoins >= partyMax)
                    {
                        exhausted = true;
                        used = party.UsedReviveCoins;
                        max = partyMax;
                    }
                    else if (!TryCheckReviveCooldownLocked(raid, context.Session.Id, nowSec, out cooldownRemain))
                    {
                        // 个人递增复活等待未到期
                    }
                }
            }

            if (exhausted)
            {
                await SendAckAsync(context, packet, Client110DungeonPackets.ReviveRejected(0), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement($"本小队复活币已耗尽（{used}/{max}），无法继续复活。"), token);
                return new("Client110BakalReviveRejected", $"used={used}; max={max}");
            }

            if (cooldownRemain > 0u)
            {
                await SendAckAsync(context, packet, Client110DungeonPackets.ReviveRejected(0), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement($"复活等待冷却中，剩余 {cooldownRemain} 秒。"), token);
                return new("Client110BakalReviveCooldown", $"remain={cooldownRemain}");
            }

            return null;
        }

        private bool IsLimitedRecoveryPotion(uint templateId)
        {
            if (templateId == 0)
                return false;
            if (_options.LimitedPotionItemIds is { Count: > 0 } configured)
                return configured.Contains(templateId);
            return DefaultLimitedPotionItemIds.Contains(templateId);
        }

        private static readonly ImmutableHashSet<uint> DefaultLimitedPotionItemIds =
        [
            8u, 1000u, 1001u, 1002u, 1003u, 1004u, 2600008u, 2600009u, 2600023u, 2600024u,
            2600028u, 2600253u, 2600254u, 2600257u, 2660671u, 2660672u, 2682611u, 2682612u,
            10007455u, 10007482u, 10007483u, 10007484u, 10092376u, 10307661u, 490703929u
        ];

        /// <summary>在执行 C44 喝药水前校验巴卡尔单角色恢复药水剩余次数（DNF.exe 0x11f5130 + stackabledungeonlimit.etc）。</summary>
        public async ValueTask<RouteResult?> TryRejectPotionIfExhaustedAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            if (run is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var dungeonId }
                || !_dungeonsById.ContainsKey(dungeonId))
            {
                return null;
            }

            LocalPotionUseRequest use;
            try
            {
                use = Client110FestivalItemsPackets.ReadPotion110(packet.Body);
            }
            catch (ProtocolException)
            {
                return null;
            }

            if (!IsLimitedRecoveryPotion(use.TemplateId))
                return null;

            bool exhausted = false;
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { } member
                    && member.RemainingPotionCount == 0u)
                {
                    exhausted = true;
                }
            }

            if (!exhausted)
                return null;

            await SendAckAsync(context, packet, LocalPotionPackets.Rejected(use), token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.PotionLimitNoticeOpcode, packet.Sequence,
                Client110BakalRaidPackets.BakalRemainingPotionCountN2299(0u), token);
            await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                LocalServerNoticePackets.Announcement("恢复药水使用次数已耗尽，请返回营地或安全区域补充。"), token);
            return new("Client110BakalPotionRejected", $"templateId={use.TemplateId}; remaining=0");
        }

        private void HandlePlayerDeathObserved(RouteContext context, RouteResult innerResult)
        {
            if (innerResult.Outcome != "LocalRevivalDead")
                return;

            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            if (run is not { Definition.Id: var dungeonId } || !_dungeonsById.ContainsKey(dungeonId))
                return;

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { } member)
                {
                    long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                    uint waitSec = RevivalWaitSeconds[Math.Min((int)member.ReviveCount, RevivalWaitSeconds.Length - 1)];
                    member.LastDeathUnixSec = nowSec;
                    member.NextReviveAllowedUnixSec = nowSec + waitSec;
                }
            }
        }

        private async ValueTask HandleReviveUsedObservedAsync(ushort sequence, RouteContext context, CancellationToken token)
        {
            byte[]? n2293 = null;
            List<Guid> memberSessions = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { } member
                    && TryGetMemberParty(raid, member, out var party))
                {
                    party.UsedReviveCoins++;
                    member.ReviveCount++;
                    member.NextReviveAllowedUnixSec = 0;
                    // DNF.exe 0x11f4c7f..0x11f4e0c 实证：复活币剩余次数走 N2293 每队记录 +0x08，绝非 N2299
                    n2293 = BuildPartyInfoN2293(raid);
                    memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                }
            }

            if (n2293 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.PartyInfoNoticeOpcode, sequence, n2293, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.PartyInfoNoticeOpcode, n2293);
            }
        }

        private async ValueTask HandlePotionUsedObservedAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            if (run is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var dungeonId }
                || !_dungeonsById.ContainsKey(dungeonId))
            {
                return;
            }

            LocalPotionUseRequest use;
            try
            {
                use = Client110FestivalItemsPackets.ReadPotion110(packet.Body);
            }
            catch (ProtocolException)
            {
                return;
            }

            if (!IsLimitedRecoveryPotion(use.TemplateId))
                return;

            uint? nextRemaining = null;
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { } member)
                {
                    if (member.RemainingPotionCount > 0u)
                        member.RemainingPotionCount--;
                    nextRemaining = member.RemainingPotionCount;
                }
            }

            if (nextRemaining is uint rem)
            {
                await SendNoticeAsync(
                    context,
                    Client110BakalRaidPackets.PotionLimitNoticeOpcode,
                    packet.Sequence,
                    Client110BakalRaidPackets.BakalRemainingPotionCountN2299(rem),
                    token);
            }
        }

        private async ValueTask SyncPartyPotionCountsAsync(
            RouteContext sender,
            ushort sequence,
            IReadOnlyList<(Guid SessionId, uint RemainingPotionCount)> snapshots,
            CancellationToken token)
        {
            for (int i = 0; i < snapshots.Count; i++)
            {
                var (sid, remaining) = snapshots[i];
                byte[] body = Client110BakalRaidPackets.BakalRemainingPotionCountN2299(remaining);
                if (sid == sender.Session.Id)
                {
                    await SendNoticeAsync(sender, Client110BakalRaidPackets.PotionLimitNoticeOpcode, sequence, body, token);
                }
                else
                {
                    var peer = sender.OnlinePeer(sid);
                    if (peer is not null && peer.Session.Snapshot.Active && peer.TrySendBatch is not null)
                    {
                        byte[] frame = PacketCodec.EncodeGame(
                            PacketDirection.ServerToClient,
                            0,
                            Client110BakalRaidPackets.PotionLimitNoticeOpcode,
                            0,
                            body);
                        peer.TrySendBatchChunked([frame], () => peer.Session.Snapshot.Active);
                    }
                }
            }
        }
    }
}
