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
        public async ValueTask<RouteResult> HandleUseBuffAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadUseBuffOrItem(packet.Body);
            byte[]? n2296 = null;
            byte[]? n2293 = null;
            byte[]? n2297 = null;
            uint resolvedBuffId = Client110BakalRaidPackets.BuffIdNone;
            bool unauthorized = false;
            List<Guid> memberSessions = [];

            // 4 号支援（朱维尼尔《确保退路》）需锁外执行全小队免惩罚退图并回主营地
            BakalRaidInstance? campTeleportRaid = null;
            BakalPartyState? campTeleportParty = null;
            uint campTeleportEpoch = 0;
            Guid campTeleportAttempt = Guid.Empty;
            uint campTeleportDungeonId = 0;
            Guid campTeleportRunId = Guid.Empty;
            List<(RouteContext Peer, Guid RunId)> campTeleportMembers = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw == RaidStateRunning
                    && TryResolveRaidBuffCommand(req.BakalBuffOrItemId, out resolvedBuffId, out int stockIndex))
                {
                    EnsureRaidOptionsAppliedLocked(raid);
                    var member = raid.FindMember(context.Session.Id);
                    if (TryGetMemberParty(raid, member, out var party))
                    {
                        bool isRaidLeader = raid.LeaderSessionId == context.Session.Id;
                        bool isPartyLeader = raid.IsPartyLeader(member!);
                        if (!isRaidLeader && !isPartyLeader)
                        {
                            unauthorized = true;
                        }
                        else if (raid.ConsumableStocks[stockIndex] > 0)
                        {
                            uint partyIdx = member!.PartyIndex; // 1..3
                            if (resolvedBuffId == Client110BakalRaidPackets.RaidBuffCampTeleport)
                            {
                                var partyMembers = raid.GetPartyMembers(member.PartyIndex);
                                bool inDungeon = party.ActiveDungeonId != 0u;
                                foreach (var partyMember in partyMembers)
                                {
                                    var peer = ResolveOnlineMemberContext(context, partyMember.SessionId);
                                    if (peer is null || !peer.Session.Snapshot.Active)
                                        continue;
                                    var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                                    if (peerRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                                        inDungeon = true;
                                }

                                if (inDungeon
                                    && !party.CampRetreatInProgress
                                    && !DirectMovePendingLocked(raid, party, party.ActiveDungeonId, exclusive: false))
                                {
                                    raid.ConsumableStocks[stockIndex]--;
                                    raid.LastActiveBuffId = resolvedBuffId;
                                    raid.LastActiveBuffPartyIndex = partyIdx;

                                    campTeleportRaid = raid;
                                    campTeleportParty = party;
                                    campTeleportEpoch = raid.RunEpoch;
                                    campTeleportDungeonId = party.ActiveDungeonId;
                                    campTeleportRunId = party.ActiveRunId;
                                    foreach (var partyMember in partyMembers)
                                    {
                                        var peer = ResolveOnlineMemberContext(context, partyMember.SessionId);
                                        if (peer is null || !peer.Session.Snapshot.Active)
                                            continue;
                                        var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                                        Guid memberRunId = campTeleportRunId == Guid.Empty
                                            && peerRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                                            ? peerRun.RunId
                                            : campTeleportRunId;
                                        if (campTeleportDungeonId == 0u
                                            && peerRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var activePeerDungeonId })
                                        {
                                            campTeleportDungeonId = activePeerDungeonId;
                                        }
                                        campTeleportMembers.Add((peer, memberRunId));
                                    }
                                    campTeleportAttempt = Guid.NewGuid();
                                    party.CampRetreatAttempt = campTeleportAttempt;

                                    n2296 = BuildConsumableSyncN2296(raid, resolvedBuffId, partyIdx);
                                    n2297 = Client110BakalRaidPackets.BakalBattleLogN2297(
                                        new Client110BakalBattleLogView(
                                            MsgType: 2,
                                            PartyIconIndex: (byte)partyIdx,
                                            Param0: resolvedBuffId,
                                            Param1BuffId1: resolvedBuffId));
                                    memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                                }
                            }
                            else
                            {
                                raid.ConsumableStocks[stockIndex]--;
                                uint duration = raid.MonsterBuffDuration(resolvedBuffId);
                                if (duration > 0u)
                                {
                                    uint expireSec = checked((uint)Math.Max(0, _clock.GetUtcNow().ToUnixTimeSeconds() + duration));
                                    party.AddOrRefreshBuff(resolvedBuffId, expireSec);
                                }
                                raid.LastActiveBuffId = resolvedBuffId;
                                raid.LastActiveBuffPartyIndex = partyIdx;

                                // 指挥官支援 RaidBuffAddCoin (1, 洛莎·尤尔根《权宜之计》):
                                // 对齐 bakalbuff.cos [SERVER VALUE] 3，小队复活币使用上限 +3 并通过 N2293.+0x08 刷新。
                                if (resolvedBuffId == Client110BakalRaidPackets.RaidBuffAddCoin)
                                {
                                    const uint AddCoinCount = 3u;
                                    uint restoreFromUsed = Math.Min(party.UsedReviveCoins, AddCoinCount);
                                    party.UsedReviveCoins -= restoreFromUsed;
                                    party.BonusReviveCoins += AddCoinCount - restoreFromUsed;
                                }

                                n2296 = BuildConsumableSyncN2296(raid, resolvedBuffId, partyIdx);
                                n2293 = BuildPartyInfoN2293(raid);
                                n2297 = Client110BakalRaidPackets.BakalBattleLogN2297(
                                    new Client110BakalBattleLogView(
                                        MsgType: 2,
                                        PartyIconIndex: (byte)partyIdx,
                                        Param0: resolvedBuffId,
                                        Param1BuffId1: resolvedBuffId));
                                memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                            }
                        }
                    }
                }
            }

            if (unauthorized)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2071UseBuffRejected(2), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement("仅攻坚团长或小队长可使用攻坚队支援。"), token);
                return new("Client110BakalUseBuffRejected", "Only raid leader or party leader may use support buff");
            }

            if (campTeleportRaid is not null && campTeleportParty is not null && n2296 is not null && n2297 is not null)
            {
                return await CompleteCampTeleportSupportAsync(
                    packet, context, campTeleportRaid, campTeleportParty, campTeleportEpoch,
                    campTeleportAttempt, campTeleportDungeonId, campTeleportRunId, campTeleportMembers,
                    n2296, n2297, memberSessions, token);
            }

            if (n2296 is null || n2293 is null || n2297 is null)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2071UseBuffRejected(1), token);
                return new("Client110BakalUseBuffRejected", $"buffId={req.BakalBuffOrItemId}");
            }

            await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2071UseBuffAccepted(), token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.ConsumableAndBuffSyncNoticeOpcode, packet.Sequence, n2296, token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.PartyInfoNoticeOpcode, packet.Sequence, n2293, token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.BattleLogNoticeOpcode, packet.Sequence, n2297, token);

            var batch = new List<(ushort Opcode, byte[] Body)>
            {
                (Client110BakalRaidPackets.ConsumableAndBuffSyncNoticeOpcode, n2296),
                (Client110BakalRaidPackets.PartyInfoNoticeOpcode, n2293),
                (Client110BakalRaidPackets.BattleLogNoticeOpcode, n2297)
            };
            BroadcastBatchToMembers(context, memberSessions, batch);
            return new("Client110BakalUseBuffAccepted", $"buffId={resolvedBuffId}");
        }

        private async ValueTask<RouteResult> CompleteCampTeleportSupportAsync(
            WirePacket packet,
            RouteContext context,
            BakalRaidInstance retreatRaid,
            BakalPartyState retreatParty,
            uint retreatEpoch,
            Guid retreatAttempt,
            uint dungeonId,
            Guid runId,
            List<(RouteContext Peer, Guid RunId)> retreatMembers,
            byte[] n2296,
            byte[] n2297,
            List<Guid> initialMembers,
            CancellationToken token)
        {
            const uint targetLoc = Client110BakalRaidPackets.MainBaseLocationId;
            const ushort targetArea = Client110BakalRaidPackets.MainBaseAreaId;

            bool RetreatRaidCurrentLocked()
                => _raidsByWireId.TryGetValue(retreatRaid.WireRaidId, out var current)
                    && ReferenceEquals(current, retreatRaid) && current.RunEpoch == retreatEpoch
                    && retreatParty.CampRetreatAttempt == retreatAttempt
                    && current.StateRaw == RaidStateRunning;

            bool IsRetreatCurrent()
            {
                lock (_gate)
                    return RetreatRaidCurrentLocked();
            }

            bool IsRetreatMemberLocked(RouteContext peer)
                => RetreatRaidCurrentLocked()
                    && retreatRaid.FindMember(peer.Session.Id)?.PartyIndex == retreatParty.PartyIndex;

            try
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2071UseBuffAccepted(), token);
                await SendNoticeAsync(context, Client110BakalRaidPackets.ConsumableAndBuffSyncNoticeOpcode, packet.Sequence, n2296, token);
                await SendNoticeAsync(context, Client110BakalRaidPackets.BattleLogNoticeOpcode, packet.Sequence, n2297, token);
                BroadcastBatchToMembers(context, initialMembers,
                [
                    (Client110BakalRaidPackets.ConsumableAndBuffSyncNoticeOpcode, n2296),
                    (Client110BakalRaidPackets.BattleLogNoticeOpcode, n2297)
                ]);

                List<(RouteContext Peer, LocalAssetsSnapshot? Assets)> returningPeers = [];
                foreach (var (peer, memberRunId) in retreatMembers)
                {
                    if (!peer.Session.Snapshot.Active)
                        continue;
                    lock (_gate)
                    {
                        if (!IsRetreatMemberLocked(peer))
                            continue;
                    }

                    LocalAssetsSnapshot? returnedAssets = null;
                    try
                    {
                        if (memberRunId != Guid.Empty)
                            returnedAssets = await ReturnPeerActiveDungeonIfAnyAsync(peer, CancellationToken.None, memberRunId);
                    }
                    catch (OperationCanceledException) when (!peer.Session.Snapshot.Active) { }
                    catch (ObjectDisposedException) when (!peer.Session.Snapshot.Active) { }

                    var snapshot = peer.Session.Snapshot;
                    if (!snapshot.Active)
                        continue;
                    if (snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                        continue;
                    returningPeers.Add((peer, returnedAssets));
                }

                byte[]? n2293 = null;
                byte[]? clearPalaceTimerN583 = null;
                byte[]? n578Members = null;
                List<Guid> memberSessions = [];
                lock (_gate)
                {
                    if (RetreatRaidCurrentLocked())
                    {
                        long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                        // 原版明确标注“(无法阻止侵蚀效果)”：从巴卡尔正殿使用《确保退路》仍触发正殿侵蚀冷却并同步 N578
                        if (dungeonId == BakalPalaceDungeonId
                            && !retreatRaid.ClearedDungeons.Contains(BakalPalaceDungeonId)
                            && RecordPalaceRetryCooldownLocked(retreatRaid, retreatParty.PartyIndex, nowSec))
                        {
                            n578Members = Client110BakalRaidPackets.RaidChanged110Members(retreatRaid.WireRaidId, BuildMembers110(retreatRaid));
                        }
                        if (IsDragonLordDungeon(dungeonId))
                            ResetDragonAngerTimerOnRetreatLocked(retreatRaid, dungeonId, nowSec);
                        if (dungeonId == BakalPalaceDungeonId || retreatParty.PalaceEnteredUnixSec > 0)
                            clearPalaceTimerN583 = BuildClearPalaceCombatTimerN583();

                        retreatParty.CurrentLocation = targetLoc;
                        retreatParty.ActiveDungeonId = 0;
                        retreatParty.ActiveRunId = Guid.Empty;
                        retreatParty.RoomGeneration = 0;
                        retreatParty.PendingPeerMovesBySession.Clear();
                        retreatParty.ClearPendingPhase2Publish();
                        retreatParty.PalaceEnteredUnixSec = 0;
                        retreatParty.LastCampTeleportUtcMs = 0;
                        retreatParty.TryEnsureGuaranteeReviveCoins(retreatRaid.IsHard, _options.GuaranteePartyCoinCount);
                        n2293 = BuildPartyInfoN2293(retreatRaid);
                        memberSessions = retreatRaid.Members.Select(m => m.SessionId).ToList();
                    }
                }

                var accepted = new RouteResult("Client110BakalUseBuffAccepted", $"buffId={Client110BakalRaidPackets.RaidBuffCampTeleport}");
                if (n2293 is null)
                    return accepted;

                bool partyInfoBroadcast = false;
                try
                {
                    if (!IsRetreatCurrent())
                        return accepted;
                    await SendNoticeAsync(context, Client110BakalRaidPackets.PartyInfoNoticeOpcode, packet.Sequence, n2293, token);
                    if (clearPalaceTimerN583 is not null)
                        await SendNoticeAsync(context, Client110BakalRaidPackets.TimerNoticeOpcode, packet.Sequence, clearPalaceTimerN583, token);
                    if (n578Members is not null)
                        await SendNoticeAsync(context, Client110BakalRaidPackets.RaidChangedNoticeOpcode, packet.Sequence, n578Members, token);
                    if (!IsRetreatCurrent())
                        return accepted;
                    partyInfoBroadcast = true;
                    BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.PartyInfoNoticeOpcode, n2293);
                    if (clearPalaceTimerN583 is not null)
                        BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.TimerNoticeOpcode, clearPalaceTimerN583);
                    if (n578Members is not null)
                        BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.RaidChangedNoticeOpcode, n578Members);

                    var leader = returningPeers.FirstOrDefault(entry => entry.Peer.Session.Id == context.Session.Id);
                    bool projectLeader;
                    lock (_gate)
                        projectLeader = leader.Peer is not null && IsRetreatMemberLocked(context);
                    if (projectLeader && context.Session.Snapshot.Active)
                    {
                        await TeleportToCampAsync(context, targetArea, packet.Sequence, token, leader.Assets);
                        if (HasPendingRewards(context))
                            await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, token);
                    }
                }
                finally
                {
                    if (!partyInfoBroadcast && IsRetreatCurrent())
                    {
                        BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.PartyInfoNoticeOpcode, n2293);
                        if (n578Members is not null)
                            BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.RaidChangedNoticeOpcode, n578Members);
                    }
                    foreach (var (peer, returnedAssets) in returningPeers)
                    {
                        if (peer.Session.Id == context.Session.Id || !peer.Session.Snapshot.Active
                            || peer.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                            continue;
                        lock (_gate)
                        {
                            if (!IsRetreatMemberLocked(peer))
                                continue;
                        }
                        try
                        {
                            await TeleportPeerToCampAsync(peer, targetArea, CancellationToken.None, returnedAssets);
                        }
                        catch (OperationCanceledException) when (!peer.Session.Snapshot.Active) { }
                        catch (ObjectDisposedException) when (!peer.Session.Snapshot.Active) { }
                    }
                }

                if (IsRetreatCurrent())
                    await BroadcastCampVisibilityAsync(context, memberSessions, targetArea, packet.Sequence, token);
                if (IsRetreatCurrent())
                    await FlushPendingPartyRosterOnCampReturnAsync(context, retreatParty.PartyIndex, packet.Sequence, token);
                return accepted;
            }
            finally
            {
                lock (_gate)
                {
                    if (retreatParty.CampRetreatAttempt == retreatAttempt)
                        retreatParty.CampRetreatAttempt = Guid.Empty;
                }
            }
        }

        private static bool TryResolveRaidBuffCommand(uint rawId, out uint buffId, out int stockIndex)
        {
            if (rawId <= Client110BakalRaidPackets.RaidBuffCampTeleport)
            {
                buffId = rawId;
                stockIndex = (int)rawId;
                return true;
            }
            buffId = Client110BakalRaidPackets.BuffIdNone;
            stockIndex = -1;
            return false;
        }

        private List<(Guid SessionId, uint RemainingPotionCount)>? RefillPotionsForMonsterBuffLocked(
            BakalRaidInstance raid, byte partyIdx, uint buff1, uint buff2)
        {
            if (buff1 != Client110BakalRaidPackets.BuffStackablePotion && buff2 != Client110BakalRaidPackets.BuffStackablePotion)
                return null;
            var updates = new List<(Guid, uint)>();
            foreach (var member in raid.Members)
            {
                if (member.PartyIndex != partyIdx) continue;
                member.RemainingPotionCount = _options.MaxPotionCount;
                updates.Add((member.SessionId, member.RemainingPotionCount));
            }
            return updates;
        }

        private (uint Buff1, uint Buff2, bool StockAdded) ApplyBuffIdsLocked(
            BakalRaidInstance raid,
            byte partyIdx,
            uint b0,
            uint b1,
            uint b2)
        {
            const uint None = Client110BakalRaidPackets.BuffIdNone;
            long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
            var party = raid.Parties[Math.Clamp(partyIdx - 1, 0, raid.Parties.Length - 1)];

            uint granted1 = None;
            uint granted2 = None;
            bool stockAdded = false;

            ReadOnlySpan<uint> candidates = [b0, b1, b2];
            foreach (uint buffId in candidates)
            {
                if (buffId >= None)
                    continue;

                if (granted1 == None) granted1 = buffId;
                else if (granted2 == None) granted2 = buffId;

                if (buffId <= Client110BakalRaidPackets.RaidBuffCampTeleport)
                {
                    int slot = (int)buffId;
                    if (slot >= 0 && slot < raid.ConsumableStocks.Length && raid.ConsumableStocks[slot] < byte.MaxValue)
                    {
                        raid.ConsumableStocks[slot]++;
                        stockAdded = true;
                    }
                }
                else if (buffId == Client110BakalRaidPackets.BuffAddRandomRaidBuff)
                {
                    int randomSlot = Random.Shared.Next(raid.ConsumableStocks.Length);
                    if (raid.ConsumableStocks[randomSlot] < byte.MaxValue)
                    {
                        raid.ConsumableStocks[randomSlot]++;
                        stockAdded = true;
                    }
                }
                else if (raid.MonsterBuffDuration(buffId) is > 0 and var duration)
                {
                    party.AddOrRefreshBuff(buffId, checked((uint)Math.Max(0, nowSec + duration)));
                }
            }

            return (granted1, granted2, stockAdded);
        }
    }
}
