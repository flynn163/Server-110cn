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
        private bool UsesLastBlowTransition => _options.EnableLastBlowTransition && !_options.EndRaidOnPalaceClear;

        private ValueTask<bool> CommitObservedDungeonClearAsync(
            RouteContext context, LocalDungeonState? run, uint dungeonId, ushort sequence, CancellationToken token)
        {
            if (dungeonId == BakalPalaceDungeonId && !HasDefeatedBakalPhaseTwo(run))
                return ValueTask.FromResult(false);

            return CommitDungeonClearAsync(context, dungeonId, sequence, token);
        }

        private static bool HasDefeatedBakalPhaseTwo(LocalDungeonState? run)
        {
            if (run is not { DungeonCleared: true, Definition: { Id: BakalPalaceDungeonId } definition }
                || definition.Rooms.FirstOrDefault(room => room.X == definition.BossX && room.Y == definition.BossY) is not { } bossRoom)
            {
                return false;
            }

            int firstActor = LocalDungeonNavigation.ActorBase(run with { Room = bossRoom });
            for (int i = 0; i < bossRoom.Monsters.Length; i++)
            {
                if (bossRoom.Monsters[i].Code == BakalPalacePhase2MonsterCode
                    && run.DeadActors.Contains(checked((ushort)(firstActor + i))))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 显式触发指定巴卡尔副本的击破处理（亦供集成测试与 GM 工具直接验证 17 图进度与通关翻牌竞拍全链路）。
        /// </summary>
        public async ValueTask<bool> CommitDungeonClearAsync(
            RouteContext context,
            uint dungeonId,
            ushort sequence,
            CancellationToken token)
        {
            if (!_dungeonsById.TryGetValue(dungeonId, out var spec))
                return false;

            bool directPalaceClear = _options.EndRaidOnPalaceClear && dungeonId == BakalPalaceDungeonId;
            var outbound = new List<(ushort Opcode, byte[] Body)>();
            List<Guid> memberSessions = [];
            List<(Guid SessionId, uint RemainingPotionCount)>? potionRefillSync = null;
            HashSet<Guid>? killerPartySessions = null;
            bool raidJustCleared = false;
            uint clearedWireRaidId = 0;

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid) || raid.StateRaw != RaidStateRunning)
                    return false;
                EnsureRaidOptionsAppliedLocked(raid);

                long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                if (!IsCorridorDungeon(dungeonId))
                {
                    if (!raid.ClearedDungeons.Add(dungeonId))
                        return false;

                    if (IsDragonLadyDungeon(dungeonId) && _options.MiniBossRespawnSeconds > 0)
                    {
                        long respawnAt = nowSec + _options.MiniBossRespawnSeconds;
                        raid.PendingMiniBossRespawns[dungeonId] = respawnAt;
                        if (TryGetMiniBossRespawnTimerKey(dungeonId, out sbyte rKey, out uint rSlot))
                            outbound.Add((Client110BakalRaidPackets.TimerNoticeOpcode,
                                Client110BakalRaidPackets.Timer(rKey, rSlot, (uint)Math.Clamp(respawnAt, 0, uint.MaxValue), _options.MiniBossRespawnSeconds)));
                    }
                    else if (IsGatekeeperDungeon(dungeonId) && _options.GatekeeperRespawnSeconds > 0)
                    {
                        long respawnAt = nowSec + _options.GatekeeperRespawnSeconds;
                        raid.PendingMiniBossRespawns[dungeonId] = respawnAt;
                        if (TryGetMiniBossRespawnTimerKey(dungeonId, out sbyte rKey, out uint rSlot))
                            outbound.Add((Client110BakalRaidPackets.TimerNoticeOpcode,
                                Client110BakalRaidPackets.Timer(rKey, rSlot, (uint)Math.Clamp(respawnAt, 0, uint.MaxValue), _options.GatekeeperRespawnSeconds)));
                    }
                }

                var member = raid.FindMember(context.Session.Id);
                byte partyIdx = member is { PartyIndex: >= 1 and <= 3 } ? member.PartyIndex : (byte)1;

                // 个人消灭领主计数：每次小队击破非走廊领主副本，参与该副本的小队成员计数 +1 并通过 N578(action=3) 同步全团
                if (!IsCorridorDungeon(dungeonId))
                {
                    bool clearCountChanged = false;
                    foreach (var pm in raid.Members)
                    {
                        if (pm.PartyIndex == partyIdx)
                        {
                            pm.ClearedDungeonCount++;
                            clearCountChanged = true;
                        }
                    }
                    if (clearCountChanged)
                    {
                        outbound.Add((Client110BakalRaidPackets.RaidChangedNoticeOpcode,
                            Client110BakalRaidPackets.RaidChanged110Members(raid.WireRaidId, BuildMembers110(raid))));
                    }
                }

                if (IsDragonLordDungeon(dungeonId))
                {
                    raid.DragonAwakeScheduledUnixSec.Remove(dungeonId);
                    raid.DragonLastAngerTickUnixSec.Remove(dungeonId);
                }

                if (dungeonId == BakalPalaceDungeonId && partyIdx is >= 1 and <= 3)
                {
                    raid.Parties[partyIdx - 1].PalaceEnteredUnixSec = 0;
                    raid.Parties[partyIdx - 1].PendingPeerMovesBySession.Clear();
                    raid.Parties[partyIdx - 1].ClearPendingPhase2Publish();
                    outbound.Add((Client110BakalRaidPackets.TimerNoticeOpcode, BuildClearPalaceCombatTimerN583()));
                }

                // 原生 bakal.etc 与 0x1411f8b84：非终结图击破怪物后地下城保持 DungeonStateOpen(0) 以便自由通行，仅最终领主置 Cleared(2)
                byte nextDungeonState = spec.IsFinalBoss ? DungeonStateCleared : DungeonStateOpen;
                raid.DungeonStates[dungeonId] = nextDungeonState;

                outbound.Add((Client110BakalRaidPackets.DungeonStateNoticeOpcode,
                    Client110BakalRaidPackets.DungeonState(dungeonId, nextDungeonState)));

                (sbyte Buff0, sbyte Buff1, sbyte Buff2)? clearedMonsterBuffs = null;
                if (raid.MonstersByLocation.TryGetValue(spec.MapLocationId, out var mon))
                {
                    clearedMonsterBuffs = (mon.AuxSigned0, mon.AuxSigned1, mon.AuxSigned2);
                    mon.MonsterType = 0;
                    mon.HpPer10000 = 0;
                    mon.ObjectState = MonsterStateIdleOrCleared;
                    mon.ClearBuffSlots();
                    outbound.Add((Client110BakalRaidPackets.MonsterInfoNoticeOpcode,
                        Client110BakalRaidPackets.BakalMonsterInfoN2294([mon.ToView()])));
                }

                // DNF.exe 0x11f3fc0 / 0x11f25d0 实证：严禁在普通节点击破时发送 N2298(loc, 12)，
                // 否则非 {11,22,51} 节点在 mode=2 分支越界读取 BakalMapUI+0xd18 导致所有打开大地图的玩家闪退；
                // 大地图节点清空由上方 N2294(MonsterType=0) + N572 + N570 + N2297 完整驱动。

                // Apply the slots already published for this spawn, including an explicitly empty set.
                var buffs = clearedMonsterBuffs ?? raid.RollMonsterBuffs(spec.MonsterType);
                var (grantedBuff1, grantedBuff2, stockAdded) = ApplyBuffIdsLocked(
                    raid, partyIdx, (uint)buffs.Buff0, (uint)buffs.Buff1, (uint)buffs.Buff2);
                potionRefillSync = RefillPotionsForMonsterBuffLocked(raid, partyIdx, grantedBuff1, grantedBuff2);
                if (grantedBuff1 != Client110BakalRaidPackets.BuffIdNone)
                    outbound.Add((Client110BakalRaidPackets.PartyInfoNoticeOpcode, BuildPartyInfoN2293(raid)));
                if (stockAdded)
                    outbound.Add((Client110BakalRaidPackets.ConsumableAndBuffSyncNoticeOpcode,
                        BuildConsumableSyncN2296(raid, Client110BakalRaidPackets.BuffIdNone, 0u)));

                bool symbolsChanged = false;
                if (TryGetDragonHpSymbolByLocation(spec.MapLocationId, out uint hpSym))
                {
                    raid.Symbols[hpSym] = 0u;
                    symbolsChanged = true;
                }
                if (TryGetExistSymbolByDungeon(dungeonId, out uint existSym))
                {
                    raid.Symbols[existSym] = 0u;
                    symbolsChanged = true;
                }
                if (spec.IsDragonLord && !spec.IsFinalBoss)
                {
                    if (raid.BakalHpUnlockGrade > 0)
                        raid.BakalHpUnlockGrade--;
                    raid.Symbols[SymbolBakalHpUnlockGrade] = raid.BakalHpUnlockGrade;
                    if (TryGetDragonAwakenSymbolByDungeon(dungeonId, out uint awakenSym))
                        raid.Symbols[awakenSym] = 0u;
                    if (raid.IsHard && TryGetCounterWeaponSymbolByDungeon(dungeonId, out uint counterSym))
                        raid.Symbols[counterSym] = 1u;
                    if (TryGetDragonAwakenTimerKey(dungeonId, out sbyte aKey, out uint aSlot))
                        outbound.Add((Client110BakalRaidPackets.TimerNoticeOpcode,
                            Client110BakalRaidPackets.Timer(aKey, aSlot, 0u, 0u)));
                    symbolsChanged = true;
                }
                if (symbolsChanged && BuildChangedSymbolsN570Locked(raid) is { } changedSymbolsN570)
                    outbound.Add((Client110BakalRaidPackets.SymbolsNoticeOpcode, changedSymbolsN570));

                outbound.Add((Client110BakalRaidPackets.BattleLogNoticeOpcode,
                    Client110BakalRaidPackets.BakalBattleLogN2297(
                        new Client110BakalBattleLogView(
                            MsgType: 1,
                            PartyIconIndex: partyIdx,
                            Param0: spec.MapLocationId,
                            Param1BuffId1: grantedBuff1,
                            Param2BuffId2: grantedBuff2))));

                if (dungeonId == BakalPalaceDungeonId && UsesLastBlowTransition)
                {
                    raid.BakalPhase = 2;
                    raid.Symbols[SymbolBakalHp] = 0u;
                    raid.DungeonStates[BakalFinalStrikeDungeonId] = DungeonStateOpen;
                    raid.LastBlowUnlockedUnixSec = nowSec;
                    raid.PalaceClearSettledSessions.Add(context.Session.Id);
                    if (ClearAllRetreatPenaltiesLocked(raid))
                        outbound.Add((Client110BakalRaidPackets.RaidChangedNoticeOpcode,
                            Client110BakalRaidPackets.RaidChanged110Members(raid.WireRaidId, BuildMembers110(raid))));
                    outbound.Add((Client110BakalRaidPackets.DungeonStatesNoticeOpcode, BuildDungeonStatesN572(raid)));
                    if (BuildChangedSymbolsN570Locked(raid) is { } palaceClearSymbolsN570)
                        outbound.Add((Client110BakalRaidPackets.SymbolsNoticeOpcode, palaceClearSymbolsN570));
                    long lastBlowEnd = nowSec + LastBlowTimeoutSeconds;
                    outbound.Add((Client110BakalRaidPackets.TimerNoticeOpcode,
                        Client110BakalRaidPackets.Timer(
                            TimerKeyLastBlow,
                            TimerSlotLastBlow,
                            (uint)Math.Clamp(lastBlowEnd, 0, uint.MaxValue),
                            (uint)LastBlowTimeoutSeconds)));
                }
                else if (spec.IsFinalBoss)
                {
                    raid.LastBlowUnlockedUnixSec = 0;
                    CompleteRaidAndOpenAuctionLocked(raid, outbound,
                        waitForEndingMovie: directPalaceClear || _options.EventDrivenEndingEnabled);
                    raidJustCleared = true;
                    clearedWireRaidId = raid.WireRaidId;
                    killerPartySessions = [context.Session.Id];
                    foreach (var m in raid.Members)
                    {
                        if (m.PartyIndex == partyIdx)
                            killerPartySessions.Add(m.SessionId);
                    }
                }

                memberSessions = raid.Members.Select(m => m.SessionId).ToList();
            }

            bool kickKillerPartyFirst = raidJustCleared && (dungeonId == BakalFinalStrikeDungeonId || directPalaceClear);
            bool broadcastOk = await FinishDungeonClearBroadcastAsync(
                context, sequence, outbound, memberSessions, raidJustCleared, clearedWireRaidId, killerPartySessions,
                kickKillerPartyFirst, token, teleportAllToCamp: directPalaceClear);
            if (potionRefillSync is { Count: > 0 })
                await SyncPartyPotionCountsAsync(context, sequence, potionRefillSync, token);
            return broadcastOk;
        }

        private async ValueTask ReplayPendingClearResultIfReadyAsync(
            RouteContext context,
            ushort sequence,
            CancellationToken token,
            bool skipEndingMovie = false)
        {
            if (skipEndingMovie && await ReplayEndingPresentationAsync(context, sequence, token))
                return;

            if (context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                return;
            var channel = context.Session.Snapshot.Get<LocalChannelState>();
            if (channel is not { Kind: LocalChannelKind.SpecialLobby, Ready: true, Position: { } pos }
                || pos.Town != _options.TownId)
            {
                return;
            }

            List<(ushort Opcode, byte[] Body)>? replayNotices = null;
            BakalRaidInstance? replayRaid = null;
            List<(ushort Opcode, byte[] Body)>? replaySource = null;
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw == RaidStateCleared
                    && raid.PendingClearResultReplaySessions.Contains(context.Session.Id)
                    && raid.CachedClearResultReplayNotices is { Count: > 0 } cached)
                {
                    replayNotices = skipEndingMovie
                        ? cached.Where(frame => frame.Opcode != Client110BakalRaidPackets.ResultNoticeOpcode).ToList()
                        : [.. cached];
                    replayRaid = raid;
                    replaySource = cached;
                }
            }

            if (replayNotices is null)
                return;

            foreach (var (opcode, body) in replayNotices)
            {
                if (context.SendCompletedAsync is { } sendCompleted)
                    await sendCompleted(EncodeNotice(opcode, sequence, body), null, token);
                else
                    await SendNoticeAsync(context, opcode, sequence, body, token);
            }

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var current)
                    && ReferenceEquals(current, replayRaid)
                    && ReferenceEquals(current.CachedClearResultReplayNotices, replaySource))
                    current.PendingClearResultReplaySessions.Remove(context.Session.Id);
            }
        }

        private async ValueTask<bool> FinishDungeonClearBroadcastAsync(
            RouteContext context,
            ushort sequence,
            List<(ushort Opcode, byte[] Body)> outbound,
            List<Guid> memberSessions,
            bool raidJustCleared,
            uint clearedWireRaidId,
            IReadOnlySet<Guid>? killerPartySessions,
            bool kickKillerPartyFirst,
            CancellationToken token,
            bool teleportAllToCamp = false)
        {
            if (raidJustCleared)
            {
                await NotifyRaidClearedMembersAsync(context, sequence, clearedWireRaidId, memberSessions, token);
                if (_options.EventDrivenEndingEnabled)
                {
                    await PublishEndingPresentationAsync(clearedWireRaidId, context, sequence);
                    return true;
                }

                // 保留旧客户端的结算发包顺序与回营重放。配套客户端使用上方的影片确认流程。
                IReadOnlySet<Guid>? skipSet = kickKillerPartyFirst ? null : killerPartySessions;
                var kickedSessions = new List<Guid>();
                for (int i = 0; i < memberSessions.Count; i++)
                {
                    Guid sid = memberSessions[i];
                    if (skipSet is not null && skipSet.Contains(sid))
                        continue;
                    var peer = sid == context.Session.Id ? context : context.OnlinePeer(sid);
                    if (peer is null || !peer.Session.Snapshot.Active)
                        continue;
                    var snapshot = peer.Session.Snapshot;
                    var position = snapshot.Get<LocalChannelState>()?.Position;
                    if (snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                        || (teleportAllToCamp && (position is null || position.Town != _options.TownId || position.Area != Client110BakalRaidPackets.MainBaseAreaId)))
                        kickedSessions.Add(sid);
                }
                if (kickedSessions.Count > 0)
                {
                    lock (_gate)
                    {
                        if (_raidsByWireId.TryGetValue(clearedWireRaidId, out var clearedRaid))
                        {
                            for (int i = 0; i < kickedSessions.Count; i++)
                                clearedRaid.PendingClearResultReplaySessions.Add(kickedSessions[i]);
                        }
                    }
                }

                void PreservePendingReplay(Guid sessionId)
                {
                    lock (_gate)
                    {
                        if (TryFindSessionRaidLocked(sessionId, out var current) && current.WireRaidId == clearedWireRaidId
                            && current.StateRaw == RaidStateCleared)
                            current.PendingClearResultReplaySessions.Add(sessionId);
                    }
                }

                // 清团已提交，每个会话独立返营。发起者的异常延后原样抛出，其他会话由各自的 owner 保留退役状态与故障。
                ExceptionDispatchInfo? initiatorReturnFailure = null;
                var failedReturns = new HashSet<Guid>();
                foreach (Guid sid in memberSessions)
                {
                    if (skipSet?.Contains(sid) == true)
                        continue;
                    var peer = sid == context.Session.Id ? context : context.OnlinePeer(sid);
                    if (peer is null || !peer.Session.Snapshot.Active)
                        continue;
                    try
                    {
                        await ReturnAllRaidMembersToCampAsync(context, [sid], Client110BakalRaidPackets.MainBaseAreaId,
                            sequence, flushRewards: false, CancellationToken.None, teleportAllToCamp: teleportAllToCamp);
                    }
                    catch (Exception error)
                    {
                        failedReturns.Add(sid);
                        PreservePendingReplay(sid);
                        if (sid == context.Session.Id)
                            initiatorReturnFailure = ExceptionDispatchInfo.Capture(error);
                        await RecordAuctionDiagnosticAsync(peer, "Client110BakalClearReturnFailed", error.Message);
                    }
                }

                // 每个接收者独立保留必要包序，跨会话仍使用既有有界发送队列。
                foreach (Guid sid in memberSessions)
                {
                    var peer = sid == context.Session.Id ? context : context.OnlinePeer(sid);
                    if (peer is null || !peer.Session.Snapshot.Active || failedReturns.Contains(sid))
                        continue;
                    try
                    {
                        if (sid != context.Session.Id && peer.TrySendBatch is not null)
                        {
                            var frames = outbound.Select(n => EncodeNotice(n.Opcode, 0, n.Body)).ToArray();
                            if (!peer.TrySendBatchChunked(frames, () => peer.Session.Snapshot.Active))
                                throw new IOException("Clear result queue rejected the member batch.");
                        }
                        else
                        {
                            foreach (var (opcode, body) in outbound)
                                await SendNoticeAsync(peer, opcode, sid == context.Session.Id ? sequence : (ushort)0, body, CancellationToken.None);
                        }
                    }
                    catch (Exception error)
                    {
                        PreservePendingReplay(sid);
                        await RecordAuctionDiagnosticAsync(peer, "Client110BakalClearNotificationFailed", error.Message);
                    }
                }
                StartAuctionTimerLoop(clearedWireRaidId, context);
                try
                {
                    await BroadcastCampVisibilityAsync(context, memberSessions, Client110BakalRaidPackets.MainBaseAreaId,
                        sequence, CancellationToken.None);
                }
                catch (Exception error)
                {
                    await RecordAuctionDiagnosticAsync(context, "Client110BakalClearVisibilityFailed", error.Message);
                }
                initiatorReturnFailure?.Throw();
                return true;
            }

            foreach (var (opcode, body) in outbound)
                await SendNoticeAsync(context, opcode, sequence, body, token);
            BroadcastBatchToMembers(context, memberSessions, outbound);
            return true;
        }

        private async ValueTask HandleDungeonProgressOrClearObservedAsync(
            ushort sequence,
            RouteContext context,
            LocalDungeonState? beforeRun,
            RouteResult innerResult,
            CancellationToken token)
        {
            var afterRun = context.Session.Snapshot.Get<LocalDungeonState>();
            uint dungeonId = afterRun?.Definition?.Id ?? beforeRun?.Definition?.Id ?? 0;
            if (!_dungeonsById.ContainsKey(dungeonId))
                return;

            // 若玩家在通路图（爆龙王御道/龙牙廊入口/龙牙廊南）击杀动态注入的攻城怪实体或清完当前房间，立即拦截清除大地图攻城怪
            if (afterRun?.Room is { X: var rx, Y: var ry, MapId: var curMapId } activeRoom
                && MapIdToLocationSlot.TryGetValue(curMapId, out uint currentSlot))
            {
                bool roomNewlyCleared = afterRun.ClearedRooms.Contains((rx, ry))
                    && (beforeRun is null || !beforeRun.ClearedRooms.Contains((rx, ry)));
                bool invaderEntityDefeated = false;
                if (!roomNewlyCleared && activeRoom.Monsters.Any(m => m.Code is InvaderBruteMonsterCode or InvaderSteelDragonMonsterCode))
                {
                    ushort firstActor = LocalDungeonNavigation.SceneActorBase(afterRun);
                    for (int i = 0; i < activeRoom.Monsters.Length; i++)
                    {
                        var mon = activeRoom.Monsters[i];
                        if (mon.Code is InvaderBruteMonsterCode or InvaderSteelDragonMonsterCode
                            && afterRun.DeadActors.Contains(checked((ushort)(firstActor + i))))
                        {
                            invaderEntityDefeated = true;
                            break;
                        }
                    }
                }
                if (roomNewlyCleared || invaderEntityDefeated)
                    await InterceptInvaderAtLocationAsync(context, currentSlot, sequence, token);
            }

            bool bossRoomCleared = afterRun?.Definition is { } afterDef
                && afterRun.ClearedRooms.Contains((afterDef.BossX, afterDef.BossY))
                && (beforeRun is null || !beforeRun.ClearedRooms.Contains((afterDef.BossX, afterDef.BossY)))
                && afterDef.Rooms.Any(r => r.X == afterDef.BossX && r.Y == afterDef.BossY
                    && r.Monsters.Any(m => m.Type == 3 && m.BlocksRoom && !m.Dummy));

            bool newlyCleared = (afterRun?.DungeonCleared == true && beforeRun?.DungeonCleared != true)
                || bossRoomCleared
                || innerResult.Outcome is "LocalDungeonSettlementCompleted" or "LocalDungeonCompleted";
            if (!newlyCleared)
                return;

            await CommitObservedDungeonClearAsync(context, afterRun ?? beforeRun, dungeonId, sequence, token);
        }
    }
}
