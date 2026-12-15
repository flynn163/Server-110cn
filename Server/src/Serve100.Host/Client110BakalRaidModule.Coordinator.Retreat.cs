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
        private static uint AngerFailureThreshold(BakalRaidInstance raid)
            => raid.IsHard ? 7000u : 8000u;

        private bool RecordPalaceRetryCooldownLocked(BakalRaidInstance raid, byte partyIndex, long nowUnixSec)
        {
            uint cooldown = raid.IsHard
                ? _options.HardPalaceRetryCooldownSeconds
                : _options.NormalPalaceRetryCooldownSeconds;
            if (cooldown == 0u)
                return false;
            long readyAt = nowUnixSec + cooldown;
            bool updated = false;
            foreach (var m in raid.Members)
            {
                if (m.PartyIndex == partyIndex && m.PalaceRetryAvailableUnixSec < readyAt)
                {
                    m.PalaceRetryAvailableUnixSec = readyAt;
                    updated = true;
                }
            }
            return updated;
        }

        private ReadOnlySpan<uint> ResolveRetreatPenaltySchedule()
            => !_options.RetreatPenaltySeconds.IsDefaultOrEmpty
                ? _options.RetreatPenaltySeconds.AsSpan()
                : RevivalWaitSeconds;

        private bool ShouldApplyRetreatPenaltyLocked(BakalRaidInstance raid, uint dungeonId, bool runCleared)
        {
            if (!_options.EnableRetreatPenaltyCooldown)
                return false;
            if (dungeonId == 0u || dungeonId == BakalFinalStrikeDungeonId || !_dungeonsById.ContainsKey(dungeonId))
                return false;
            if (raid.LastBlowPending
                || raid.ClearedDungeons.Contains(BakalPalaceDungeonId)
                || raid.Symbols.GetValueOrDefault(SymbolBakalHp) == 0u)
            {
                return false;
            }
            if (runCleared || IsCoreBakalBossDefeatedLocked(raid, dungeonId))
                return false;
            return true;
        }

        /// <summary>
        /// 对齐 bakal.etc [REVIVAL TIME] 15 30 45 60 与 DNF.exe 0x11fefb0 / 0x120a5b2：
        /// 撤退或死亡回城时按成员累计惩罚次数递增记录营地复活等待冷却截止时间，经 N578 Status.Raw7C 下发并由 C2061 拦截。
        /// </summary>
        private bool RecordRetreatOrDeathPenaltyCooldownLocked(BakalRaidInstance raid, byte partyIndex, long nowUnixSec)
        {
            if (!_options.EnableRetreatPenaltyCooldown)
                return false;
            var schedule = ResolveRetreatPenaltySchedule();
            if (schedule.IsEmpty)
                return false;

            bool updated = false;
            foreach (var m in raid.Members)
            {
                if (m.PartyIndex != partyIndex)
                    continue;
                int idx = (int)Math.Min(m.RetreatOrDeathPenaltyCount, (uint)(schedule.Length - 1));
                uint cooldown = schedule[idx];
                if (cooldown == 0u)
                    continue;
                m.RetreatOrDeathPenaltyCount++;
                long readyAt = nowUnixSec + cooldown;
                if (m.RevivalPenaltyAvailableUnixSec < readyAt)
                {
                    m.RevivalPenaltyAvailableUnixSec = readyAt;
                    updated = true;
                }
            }
            return updated;
        }

        private static bool ClearAllRetreatPenaltiesLocked(BakalRaidInstance raid)
        {
            bool cleared = false;
            for (int i = 0; i < raid.Members.Count; i++)
            {
                if (raid.Members[i].RevivalPenaltyAvailableUnixSec > 0)
                {
                    raid.Members[i].RevivalPenaltyAvailableUnixSec = 0;
                    cleared = true;
                }
            }
            foreach (var held in raid.DisconnectedSlots.Values)
            {
                if (held.Member.RevivalPenaltyAvailableUnixSec > 0)
                {
                    held.Member.RevivalPenaltyAvailableUnixSec = 0;
                    cleared = true;
                }
            }
            return cleared;
        }

        private static void ResetDragonAngerTimerOnRetreatLocked(BakalRaidInstance raid, uint dragonDungeonId, long nowUnixSec)
        {
            if (!IsDragonLordDungeon(dragonDungeonId) || raid.ClearedDungeons.Contains(dragonDungeonId))
                return;
            if (TryGetDragonAwakenSymbolByDungeon(dragonDungeonId, out uint awakenSym)
                && raid.Symbols.TryGetValue(awakenSym, out uint awakened)
                && awakened != 0u)
            {
                raid.DragonLastAngerTickUnixSec[dragonDungeonId] = nowUnixSec;
            }
        }

        public async ValueTask<RouteResult> HandleRetreatOrBaseMoveAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadRetreatOrBaseMove(packet.Body);
            (uint targetLoc, ushort targetArea) = req.TargetBaseId switch
            {
                2 => (Client110BakalRaidPackets.MainBaseLocationId, Client110BakalRaidPackets.MainBaseAreaId),
                3 => (Client110BakalRaidPackets.NorthBaseLocationId, Client110BakalRaidPackets.NorthBaseAreaId),
                4 => (Client110BakalRaidPackets.SouthBaseLocationId, Client110BakalRaidPackets.SouthBaseAreaId),
                _ => (0u, (ushort)0)
            };

            if (targetLoc == 0)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2073RetreatRejected(1), token);
                return new("Client110BakalRetreatRejected", $"targetBaseId={req.TargetBaseId}");
            }

            bool notPartyLeader = false;
            BakalRaidInstance? retreatRaid = null;
            BakalPartyState? retreatParty = null;
            uint retreatEpoch = 0;
            Guid retreatAttempt = Guid.Empty;
            uint dungeonId = 0;
            Guid runId = Guid.Empty;
            bool anyRunCleared = false;
            List<(RouteContext Peer, Guid RunId)> retreatMembers = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote)
                {
                    var member = raid.FindMember(context.Session.Id);
                    if (TryGetMemberParty(raid, member, out var party))
                    {
                        var partyMembers = raid.GetPartyMembers(member!.PartyIndex);
                        if (partyMembers.Count > 1 && !raid.IsPartyLeader(member))
                        {
                            notPartyLeader = true;
                        }
                        else if (!party.CampRetreatInProgress
                            && !DirectMovePendingLocked(raid, party, party.ActiveDungeonId, exclusive: false))
                        {
                            retreatRaid = raid;
                            retreatParty = party;
                            retreatEpoch = raid.RunEpoch;
                            dungeonId = party.ActiveDungeonId;
                            runId = party.ActiveRunId;
                            foreach (var partyMember in partyMembers)
                            {
                                var peer = ResolveOnlineMemberContext(context, partyMember.SessionId);
                                if (peer is null || !peer.Session.Snapshot.Active)
                                    continue;

                                // 经 C16 入图的旧入口可能还没有建立共享 RunId，按该成员已经加载的副本抓取具体 run。
                                var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                                if (peerRun is { DungeonCleared: true, Definition.Id: var clearedDungeonId }
                                    && clearedDungeonId == dungeonId)
                                {
                                    anyRunCleared = true;
                                }
                                Guid memberRunId = runId == Guid.Empty && peerRun is { Definition.Id: var peerDungeonId }
                                    && peerDungeonId == dungeonId
                                    ? peerRun.RunId
                                    : runId;
                                retreatMembers.Add((peer, memberRunId));
                            }
                            retreatAttempt = Guid.NewGuid();
                            party.CampRetreatAttempt = retreatAttempt;
                        }
                    }
                }
            }

            if (notPartyLeader)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2073RetreatRejected(3), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement("仅小队长可带领小队撤退或转移营地。"), token);
                return new("Client110BakalRetreatRejected", "Only party leader may retreat or move base");
            }

            if (retreatRaid is null || retreatParty is null)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2073RetreatRejected(2), token);
                return new("Client110BakalRetreatRejected", "No available Bakal party retreat");
            }

            bool RetreatRaidCurrentLocked()
                => _raidsByWireId.TryGetValue(retreatRaid.WireRaidId, out var current)
                    && ReferenceEquals(current, retreatRaid) && current.RunEpoch == retreatEpoch
                    && retreatParty.CampRetreatAttempt == retreatAttempt
                    && current.StateRaw is RaidStateRunning or RaidStateStandbyVote;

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
                List<(RouteContext Peer, LocalAssetsSnapshot? Assets)> returningPeers = [];
                bool activeRunRemains = false;
                // 退图先提交到各自会话，保持 LocalTownRecovery 等待原生 C35。连接取消不能中断其他成员退图。
                // 退图完成前保留原占用，同队 C2061 和其他小队对原独占节点的入场均须等待。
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
                    if (snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready } activeRun)
                    {
                        activeRunRemains |= activeRun.RunId == memberRunId;
                        continue;
                    }
                    returningPeers.Add((peer, returnedAssets));
                }

                byte[]? n2293 = null;
                byte[]? clearPalaceTimerN583 = null;
                byte[]? n578Members = null;
                List<Guid> memberSessions = [];
                lock (_gate)
                {
                    bool sameRun = retreatParty.ActiveDungeonId == dungeonId && retreatParty.ActiveRunId == runId;
                    bool alreadyReleased = retreatParty.ActiveDungeonId == 0u && retreatParty.ActiveRunId == Guid.Empty;
                    if (!activeRunRemains && RetreatRaidCurrentLocked() && (sameRun || alreadyReleased))
                    {
                        long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                        bool memberCooldownUpdated = false;
                        if (dungeonId == BakalPalaceDungeonId
                            && !retreatRaid.ClearedDungeons.Contains(BakalPalaceDungeonId)
                            && RecordPalaceRetryCooldownLocked(retreatRaid, retreatParty.PartyIndex, nowSec))
                        {
                            memberCooldownUpdated = true;
                        }
                        if (ShouldApplyRetreatPenaltyLocked(retreatRaid, dungeonId, anyRunCleared)
                            && RecordRetreatOrDeathPenaltyCooldownLocked(retreatRaid, retreatParty.PartyIndex, nowSec))
                        {
                            memberCooldownUpdated = true;
                        }
                        if (memberCooldownUpdated)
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
                        retreatParty.TryEnsureGuaranteeReviveCoins(retreatRaid.IsHard, _options.GuaranteePartyCoinCount);
                        n2293 = BuildPartyInfoN2293(retreatRaid);
                        memberSessions = retreatRaid.Members.Select(m => m.SessionId).ToList();
                    }
                }

                if (n2293 is null)
                {
                    await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2073RetreatRejected(2), token);
                    return new("Client110BakalRetreatRejected", "Retreat run changed or remained active");
                }

                var accepted = new RouteResult("Client110BakalRetreatAccepted", $"base={req.TargetBaseId}; loc={targetLoc}; area={targetArea}");
                bool partyInfoBroadcast = false;
                try
                {
                    await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2073RetreatAccepted(), token);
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
                    bool teleportedFollowers = false;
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
                            teleportedFollowers = true;
                        }
                        catch (OperationCanceledException) when (!peer.Session.Snapshot.Active) { }
                        catch (ObjectDisposedException) when (!peer.Session.Snapshot.Active) { }
                    }
                    if (teleportedFollowers)
                    {
                        lock (_gate)
                        {
                            if (RetreatRaidCurrentLocked())
                                retreatParty.LastCampTeleportUtcMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
                        }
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

        /// <summary>拦截巴卡尔活跃副本内多人小队非队长队员（PartySlot != 0）的 C42 / C72 [1,2,0] 未结算单人撤退，防止小队撕裂（最后一击 100003165 放行全员按 ESC 跳过）。</summary>
        public async ValueTask<RouteResult?> TryRejectNonLeaderDungeonRetreatAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (context.Session.Snapshot.Get<LocalDungeonState>() is { Definition.Id: BakalFinalStrikeDungeonId, Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                return null;

            if (packet.Opcode == 72)
            {
                LocalDungeonSettlementExit exit;
                try
                {
                    exit = Client110DungeonPackets.ReadExit110(packet.Body);
                }
                catch (ProtocolException)
                {
                    return null;
                }

                // 仅拦截战斗中按 ESC 触发的未结算撤退 C72 [1,2,0]；已通关/结算退图放行。
                if (exit.Action != 1 || exit.Option != 2)
                    return null;

                var snapshot = context.Session.Snapshot;
                var account = snapshot.Get<LocalAccountSnapshot>();
                var run = snapshot.Get<LocalDungeonState>();
                var settlement = snapshot.Get<LocalDungeonSettlementState>();
                if (account?.Selected is null
                    || run is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, DungeonCleared: false }
                    || (settlement?.Current(account, run) == true && settlement.ResultSent))
                {
                    return null;
                }

                if (!IsNonLeaderDungeonRetreatBlocked(context))
                    return null;

                // C72 必须回 ACK72 拒绝帧，否则客户端将卡死等待回包。
                await SendAckAsync(context, packet, LocalDungeonSettlementPackets.ExitRejected(exit.Option), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement("巴卡尔攻坚战中仅小队长可带队撤退，如需离开请退出攻坚队。"), token);
                return new("Client110BakalRetreatBlocked", "Non-leader single C72 retreat blocked in Bakal dungeon");
            }

            if (!IsNonLeaderDungeonRetreatBlocked(context))
                return null;

            await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                LocalServerNoticePackets.Announcement("巴卡尔攻坚战中仅小队长可带队撤退，如需离开请退出攻坚队。"), token);
            return new("Client110BakalRetreatBlocked", "Non-leader single C42 retreat blocked in Bakal dungeon");
        }

        private async ValueTask PropagateLeaderDungeonExitToFollowersAsync(
            RouteContext context,
            LocalDungeonState? beforeRun,
            CancellationToken token)
        {
            uint exitedDungeonId = beforeRun?.Definition?.Id ?? 0u;
            if (exitedDungeonId == 0u || !_dungeonsById.ContainsKey(exitedDungeonId))
                return;
            var afterRun = context.Session.Snapshot.Get<LocalDungeonState>();
            if (afterRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                return;

            List<Guid> followers = [];
            List<Guid> palaceTimerClearMembers = [];
            List<Guid> memberSessionsForN578 = [];
            byte[]? memberCooldownN578 = null;
            byte leaderPartyIndex = 0;
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { } actor
                    && TryGetMemberParty(raid, actor, out var party))
                {
                    long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                    bool memberCooldownUpdated = false;
                    if (exitedDungeonId == BakalPalaceDungeonId && !raid.ClearedDungeons.Contains(BakalPalaceDungeonId))
                    {
                        if (RecordPalaceRetryCooldownLocked(raid, actor.PartyIndex, nowSec))
                            memberCooldownUpdated = true;
                        party.PalaceEnteredUnixSec = 0;
                        palaceTimerClearMembers = raid.Members.Select(m => m.SessionId).ToList();
                    }
                    else if (IsDragonLordDungeon(exitedDungeonId))
                    {
                        ResetDragonAngerTimerOnRetreatLocked(raid, exitedDungeonId, nowSec);
                    }

                    if (raid.IsPartyLeader(actor))
                    {
                        if (party.ActiveDungeonId == exitedDungeonId
                            && ShouldApplyRetreatPenaltyLocked(raid, exitedDungeonId, beforeRun?.DungeonCleared == true)
                            && RecordRetreatOrDeathPenaltyCooldownLocked(raid, actor.PartyIndex, nowSec))
                        {
                            memberCooldownUpdated = true;
                        }
                        leaderPartyIndex = actor.PartyIndex;
                        party.ActiveDungeonId = 0;
                        party.ActiveRunId = Guid.Empty;
                        party.RoomGeneration = 0;
                        party.CreatedRoomsBySession.Clear();
                        party.PendingPeerMovesBySession.Clear();
                        party.ClearPendingPhase2Publish();
                        followers = raid.Members
                            .Where(m => m.PartyIndex == actor.PartyIndex && m.SessionId != context.Session.Id)
                            .Select(m => m.SessionId)
                            .ToList();
                    }
                    if (memberCooldownUpdated)
                    {
                        memberCooldownN578 = Client110BakalRaidPackets.RaidChanged110Members(raid.WireRaidId, BuildMembers110(raid));
                        memberSessionsForN578 = raid.Members.Select(m => m.SessionId).ToList();
                    }
                }
            }
            if (palaceTimerClearMembers.Count > 0)
            {
                byte[] clearTimer = BuildClearPalaceCombatTimerN583();
                await SendNoticeAsync(context, Client110BakalRaidPackets.TimerNoticeOpcode, 0, clearTimer, token);
                BroadcastNoticeToMembers(context, palaceTimerClearMembers, Client110BakalRaidPackets.TimerNoticeOpcode, clearTimer);
            }
            if (memberCooldownN578 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.RaidChangedNoticeOpcode, 0, memberCooldownN578, token);
                BroadcastNoticeToMembers(context, memberSessionsForN578, Client110BakalRaidPackets.RaidChangedNoticeOpcode, memberCooldownN578);
            }
            if (followers.Count == 0)
            {
                if (leaderPartyIndex is >= 1 and <= 3)
                    await FlushPendingPartyRosterOnCampReturnAsync(context, leaderPartyIndex, sequence: 0, token);
                return;
            }

            ushort campArea = context.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Position: { } pos }
                && pos.Town == _options.TownId && pos.Area is >= 2 and <= 4
                ? pos.Area
                : Client110BakalRaidPackets.MainBaseAreaId;

            int teleported = 0;
            for (int i = 0; i < followers.Count; i++)
            {
                var peer = context.OnlinePeer(followers[i]);
                if (peer is null || !peer.Session.Snapshot.Active)
                    continue;
                var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                if (peerRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var peerDgn }
                    || peerDgn != exitedDungeonId)
                    continue;

                var peerReturnedAssets = await ReturnPeerActiveDungeonIfAnyAsync(peer, token);
                await TeleportPeerToCampAsync(peer, campArea, token, peerReturnedAssets);
                teleported++;
            }
            if (teleported > 0 && leaderPartyIndex is >= 1 and <= 3)
            {
                long teleportMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
                lock (_gate)
                {
                    if (TryFindSessionRaidLocked(context.Session.Id, out var raidAfter))
                        raidAfter.Parties[leaderPartyIndex - 1].LastCampTeleportUtcMs = teleportMs;
                }
            }
            if (leaderPartyIndex is >= 1 and <= 3)
                await FlushPendingPartyRosterOnCampReturnAsync(context, leaderPartyIndex, sequence: 0, token);
        }

        /// <summary>
        /// 巴卡尔副本内单人阵亡倒计时到期或多人全队团灭 10 秒到期由 <see cref="LocalDeathLifecycle"/> 送回营地时的收尾闭环：
        /// 立即释放小队独占副本占用、重置三龙狂暴计时、登记正殿侵蚀与递增复活等待冷却（N578 Status.Raw7C）、
        /// 回补营地保底复活币与药水，并向全团同步 N2293/N571/N578/N583/N2299。
        /// </summary>
        public async ValueTask HandleDungeonDeathReturnAsync(
            RouteContext anchorContext,
            uint exitedDungeonId,
            Guid exitedRunId,
            CancellationToken token)
        {
            if (exitedDungeonId == 0u || !_dungeonsById.ContainsKey(exitedDungeonId))
                return;

            ushort effectiveArea = anchorContext.Session.Snapshot.Get<LocalChannelState>() is
            {
                Kind: LocalChannelKind.SpecialLobby,
                Position: { } pos
            } && pos.Town == _options.TownId
                ? pos.Area
                : Client110BakalRaidPackets.MainBaseAreaId;

            uint campLoc = effectiveArea switch
            {
                Client110BakalRaidPackets.NorthBaseAreaId => Client110BakalRaidPackets.NorthBaseLocationId,
                Client110BakalRaidPackets.SouthBaseAreaId => Client110BakalRaidPackets.SouthBaseLocationId,
                _ => Client110BakalRaidPackets.MainBaseLocationId
            };

            byte[]? n2293 = null;
            byte[]? n571 = null;
            byte[]? clearPalaceTimerN583 = null;
            byte[]? n578Members = null;
            List<Guid> memberSessions = [];
            List<(Guid SessionId, uint RemainingPotionCount)> restoredPotions = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(anchorContext.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(anchorContext.Session.Id) is { } member
                    && TryGetMemberParty(raid, member, out var party))
                {
                    bool sameDungeon = party.ActiveDungeonId == exitedDungeonId;
                    bool sameRun = exitedRunId == Guid.Empty || party.ActiveRunId == Guid.Empty || party.ActiveRunId == exitedRunId;
                    if (sameDungeon && sameRun)
                    {
                        long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                        bool memberCooldownUpdated = false;
                        if (exitedDungeonId == BakalPalaceDungeonId
                            && !raid.ClearedDungeons.Contains(BakalPalaceDungeonId)
                            && RecordPalaceRetryCooldownLocked(raid, party.PartyIndex, nowSec))
                        {
                            memberCooldownUpdated = true;
                        }
                        if (ShouldApplyRetreatPenaltyLocked(raid, exitedDungeonId, runCleared: false)
                            && RecordRetreatOrDeathPenaltyCooldownLocked(raid, party.PartyIndex, nowSec))
                        {
                            memberCooldownUpdated = true;
                        }
                        if (IsDragonLordDungeon(exitedDungeonId))
                            ResetDragonAngerTimerOnRetreatLocked(raid, exitedDungeonId, nowSec);
                        if (exitedDungeonId == BakalPalaceDungeonId || party.PalaceEnteredUnixSec > 0)
                            clearPalaceTimerN583 = BuildClearPalaceCombatTimerN583();

                        party.CurrentLocation = campLoc;
                        party.ActiveDungeonId = 0;
                        party.ActiveRunId = Guid.Empty;
                        party.RoomGeneration = 0;
                        party.CreatedRoomsBySession.Clear();
                        party.PendingPeerMovesBySession.Clear();
                        party.ClearPendingPhase2Publish();
                        party.PalaceEnteredUnixSec = 0;
                        party.TryEnsureGuaranteeReviveCoins(raid.IsHard, _options.GuaranteePartyCoinCount);
                        foreach (var pm in raid.Members)
                        {
                            if (pm.PartyIndex == party.PartyIndex && pm.RemainingPotionCount < _options.GuaranteePartyPotionCount)
                            {
                                pm.RemainingPotionCount = _options.GuaranteePartyPotionCount;
                                restoredPotions.Add((pm.SessionId, pm.RemainingPotionCount));
                            }
                        }

                        n2293 = BuildPartyInfoN2293(raid);
                        n571 = BuildParticipationN571(raid);
                        if (memberCooldownUpdated)
                            n578Members = Client110BakalRaidPackets.RaidChanged110Members(raid.WireRaidId, BuildMembers110(raid));
                        memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                    }
                }
            }

            if (n2293 is null)
                return;

            var outbound = new List<(ushort Opcode, byte[] Body)>(4)
            {
                (Client110BakalRaidPackets.PartyInfoNoticeOpcode, n2293),
                (Client110BakalRaidPackets.ParticipationNoticeOpcode, n571!)
            };
            if (clearPalaceTimerN583 is not null)
                outbound.Add((Client110BakalRaidPackets.TimerNoticeOpcode, clearPalaceTimerN583));
            if (n578Members is not null)
                outbound.Add((Client110BakalRaidPackets.RaidChangedNoticeOpcode, n578Members));

            if (anchorContext.Session.Snapshot.Active)
            {
                for (int i = 0; i < outbound.Count; i++)
                    await SendNoticeAsync(anchorContext, outbound[i].Opcode, 0, outbound[i].Body, token);
            }
            BroadcastBatchToMembers(anchorContext, memberSessions, outbound);
            if (restoredPotions.Count > 0)
                await SyncPartyPotionCountsAsync(anchorContext, 0, restoredPotions, token);
        }
    }
}
