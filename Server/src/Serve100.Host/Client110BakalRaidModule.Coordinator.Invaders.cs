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
        // 原生 PVF 100003160_kingsroad.dgn [preload monster] 实证的攻城怪实体代码：
        // monsterType=12 -> 109014471 (爆龙王亲卫队布鲁特 brute)；monsterType=13 -> 109014479 (钢铁之龙 steel dragon)
        private const uint InvaderBruteMonsterCode = 109014471u;
        private const uint InvaderSteelDragonMonsterCode = 109014479u;
        private const byte InvaderMonsterLevel = 140;
        private const uint InvaderNativeSpawnIndex = 10000u;

        // 三条攻城走廊 12 个大地图槽位 -> 原生 MapId 精确映射（来自 MapIdToLocationSlot 反向表）
        private static readonly ImmutableDictionary<uint, uint> InvaderSlotToMapId =
            ImmutableDictionary.CreateRange(new KeyValuePair<uint, uint>[]
            {
                // 黄路：100003161 龙牙廊入口
                new(8u, 100007501u), new(9u, 100007502u), new(10u, 100007503u), new(11u, 100007504u),
                // 红路：100003160 爆龙王御道
                new(19u, 100007500u), new(20u, 100007499u), new(21u, 100007498u), new(22u, 100007497u),
                // 绿路：100003162 龙牙廊（南）
                new(48u, 100007505u), new(49u, 100007506u), new(50u, 100007507u), new(51u, 100007508u)
            });

        private static bool TryCreateInvaderDungeonMonster(uint monsterType, out LocalDungeonMonster monster)
        {
            uint code = monsterType switch
            {
                12u => InvaderBruteMonsterCode,
                13u => InvaderSteelDragonMonsterCode,
                _ => 0u
            };
            if (code == 0u)
            {
                monster = default!;
                return false;
            }
            monster = new LocalDungeonMonster(code, InvaderMonsterLevel, Type: 3, BlocksRoom: true)
            {
                NativeSpawnIndex = InvaderNativeSpawnIndex
            };
            return true;
        }

        private static ImmutableDictionary<uint, ImmutableArray<LocalDungeonMonster>>? BuildActiveInvaderExtraMonstersByMapIdLocked(BakalRaidInstance raid)
        {
            ImmutableDictionary<uint, ImmutableArray<LocalDungeonMonster>>.Builder? builder = null;
            for (int i = 0; i < raid.InvaderLanes.Count; i++)
            {
                var lane = raid.InvaderLanes[i];
                uint slot = lane.ActiveLocation;
                if (slot == 0u || !InvaderSlotToMapId.TryGetValue(slot, out uint mapId))
                    continue;
                if (!raid.MonstersByLocation.TryGetValue(slot, out var mon)
                    || mon.ObjectState is not (MonsterStateActive or MonsterStateHpRefresh)
                    || mon.HpPer10000 == 0u
                    || !TryCreateInvaderDungeonMonster(mon.MonsterType, out var dungeonMonster))
                    continue;
                builder ??= ImmutableDictionary.CreateBuilder<uint, ImmutableArray<LocalDungeonMonster>>();
                builder[mapId] = [dungeonMonster];
            }
            return builder is { Count: > 0 } ? builder.ToImmutable() : null;
        }

        private static ImmutableArray<LocalDungeonMonster> GetActiveInvaderMonstersForMapIdLocked(BakalRaidInstance raid, uint mapId)
        {
            if (!MapIdToLocationSlot.TryGetValue(mapId, out uint slot))
                return [];
            if (!raid.MonstersByLocation.TryGetValue(slot, out var mon)
                || mon.ObjectState is not (MonsterStateActive or MonsterStateHpRefresh)
                || mon.HpPer10000 == 0u
                || !TryCreateInvaderDungeonMonster(mon.MonsterType, out var dungeonMonster))
                return [];
            return [dungeonMonster];
        }

        // ---------------------------------------------------------------------
        // 三路进攻小怪定时出击、每 60s 推进与营地受击/玩家拦截逻辑
        // ---------------------------------------------------------------------

        /// <summary>
        /// 按当前时钟确定性步进该会话所在巴卡尔攻坚团的三路进攻小怪波次，并将产生的 N2294/N2298/N570 推送给当前团员。
        /// 供后台定时循环与单测时钟推进共用。
        /// </summary>
        public async ValueTask<int> AdvanceInvaderWavesAsync(
            RouteContext context,
            ushort sequence,
            CancellationToken token)
        {
            List<(ushort Opcode, byte[] Body)>? outbound = null;
            List<Guid> memberSessions = [];
            Dictionary<Guid, ushort>? failPartyWires = null;
            List<Guid>? timedOutPalaceSessions = null;
            bool raidFailed = false;
            bool raidClearedByLastBlow = false;
            uint clearedWireRaidId = 0;

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw == RaidStateRunning)
                {
                    long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                    outbound = StepInvaderWavesLocked(
                        raid,
                        nowSec,
                        out raidFailed,
                        out timedOutPalaceSessions,
                        out raidClearedByLastBlow,
                        sid => ResolveOnlineMemberContext(context, sid));
                    if (outbound.Count > 0)
                        memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                    if (raidFailed)
                        failPartyWires = CaptureMemberPartyWireIdsLocked(raid);
                    if (raidClearedByLastBlow)
                        clearedWireRaidId = raid.WireRaidId;
                }
            }

            if (outbound is null || outbound.Count == 0)
                return 0;

            if (raidClearedByLastBlow)
            {
                await NotifyRaidClearedMembersAsync(context, sequence, clearedWireRaidId, memberSessions, token);
                if (_options.EventDrivenEndingEnabled)
                {
                    await PublishEndingPresentationAsync(clearedWireRaidId, context, sequence);
                    return outbound.Count;
                }

                var kickedOnTimeout = new List<Guid>();
                for (int i = 0; i < memberSessions.Count; i++)
                {
                    Guid sid = memberSessions[i];
                    var peer = sid == context.Session.Id ? context : context.OnlinePeer(sid);
                    if (peer?.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                        kickedOnTimeout.Add(sid);
                }
                if (kickedOnTimeout.Count > 0)
                {
                    lock (_gate)
                    {
                        if (_raidsByWireId.TryGetValue(clearedWireRaidId, out var clearedRaid))
                        {
                            for (int i = 0; i < kickedOnTimeout.Count; i++)
                                clearedRaid.PendingClearResultReplaySessions.Add(kickedOnTimeout[i]);
                        }
                    }
                }
                await ReturnAllRaidMembersToCampAsync(
                    context,
                    memberSessions,
                    Client110BakalRaidPackets.MainBaseAreaId,
                    sequence,
                    flushRewards: false,
                    token);
                foreach (var (opcode, body) in outbound)
                    await SendNoticeAsync(context, opcode, sequence, body, token);
                BroadcastBatchToMembers(context, memberSessions, outbound);
                StartAuctionTimerLoop(clearedWireRaidId, context);
                return outbound.Count;
            }

            foreach (var (opcode, body) in outbound)
                await SendNoticeAsync(context, opcode, sequence, body, token);
            BroadcastBatchToMembers(context, memberSessions, outbound);

            if (timedOutPalaceSessions is { Count: > 0 } && !raidFailed)
            {
                await ReturnAllRaidMembersToCampAsync(
                    context,
                    timedOutPalaceSessions,
                    Client110BakalRaidPackets.MainBaseAreaId,
                    sequence,
                    flushRewards: false,
                    token,
                    teleportAllToCamp: true);
            }

            if (raidFailed)
            {
                await ReturnAllRaidMembersToCampAsync(
                    context,
                    memberSessions,
                    Client110BakalRaidPackets.WaitingAreaId,
                    sequence,
                    flushRewards: true,
                    token,
                    teleportAllToCamp: true,
                    sendForceCleanup: true,
                    removePartyWireIds: failPartyWires);
            }
            return outbound.Count;
        }

        private void StartInvaderWaveLoop(uint wireRaidId, RouteContext initiatorContext)
        {
            if (!_options.EnableInvaderWaveTimer)
                return;

            CancellationTokenSource cts;
            CancellationToken ct;
            lock (_gate)
            {
                if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid) || raid.StateRaw != RaidStateRunning
                    || raid.WaveLoopCts is not null)
                    return;
                cts = new CancellationTokenSource();
                ct = cts.Token;
                raid.WaveLoopCts = cts;
            }

            Guid initiatorSessionId = initiatorContext.Session.Id;

            _ = Task.Run(async () =>
            {
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), _clock, ct).ConfigureAwait(false);

                        List<(ushort Opcode, byte[] Body)>? notices = null;
                        List<Guid> memberSessions = [];
                        Dictionary<Guid, ushort>? failPartyWires = null;
                        List<Guid>? timedOutPalaceSessions = null;
                        bool keepRunning = false;
                        bool raidFailed = false;
                        bool raidClearedByLastBlow = false;

                        lock (_gate)
                        {
                            if (_raidsByWireId.TryGetValue(wireRaidId, out var raid)
                                && raid.StateRaw == RaidStateRunning
                                && ReferenceEquals(raid.WaveLoopCts, cts))
                            {
                                keepRunning = true;
                                long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                                notices = StepInvaderWavesLocked(
                                    raid,
                                    nowSec,
                                    out raidFailed,
                                    out timedOutPalaceSessions,
                                    out raidClearedByLastBlow,
                                    sid => ResolveOnlineMemberContext(initiatorContext, sid));
                                if (notices.Count > 0)
                                    memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                                if (raidFailed)
                                    failPartyWires = CaptureMemberPartyWireIdsLocked(raid);
                            }
                        }

                        if (!keepRunning)
                            break;

                        if (notices is { Count: > 0 } && memberSessions.Count > 0)
                        {
                            var frames = new byte[notices.Count][];
                            for (int i = 0; i < notices.Count; i++)
                                frames[i] = EncodeNotice(notices[i].Opcode, 0, notices[i].Body);

                            RouteContext? anchorPeer = null;
                            var onlineTargets = new List<RouteContext>(memberSessions.Count);
                            for (int i = 0; i < memberSessions.Count; i++)
                            {
                                Guid sid = memberSessions[i];
                                var peer = initiatorContext.OnlinePeer(sid)
                                    ?? (sid == initiatorSessionId ? initiatorContext : null);
                                if (peer is null || !peer.Session.Snapshot.Active)
                                    continue;
                                anchorPeer ??= peer;
                                onlineTargets.Add(peer);
                            }

                            if (raidClearedByLastBlow && anchorPeer is not null)
                            {
                                if (_options.EventDrivenEndingEnabled)
                                {
                                    await PublishEndingPresentationAsync(wireRaidId, anchorPeer, 0).ConfigureAwait(false);
                                    break;
                                }

                                // 严格对齐国服 bakal.etc [KICK OUT DUNGEON NO PENALTY] 100003165 -> [CLEAR PHASE] 与 DNF.exe 0x39aae80：
                                // 1) 必须先登记所有仍在副本内的成员到 PendingClearResultReplaySessions；
                                // 2) 先将全团在图成员无惩罚拉回主营地 Area 2（传入 CancellationToken.None，绝不可用已被 StopWaveLoop() 取消的 ct！）；
                                // 3) 再广播战报/通关动画 N588(phaseIndex=0)/翻牌 N587/竞拍 N2068+N2069+N2067；
                                // 4) 最后启动竞拍定时器。
                                var kickedSessions = new List<Guid>();
                                for (int i = 0; i < onlineTargets.Count; i++)
                                {
                                    if (onlineTargets[i].Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                                        kickedSessions.Add(onlineTargets[i].Session.Id);
                                }
                                if (kickedSessions.Count > 0)
                                {
                                    lock (_gate)
                                    {
                                        if (_raidsByWireId.TryGetValue(wireRaidId, out var clearedRaid))
                                        {
                                            for (int i = 0; i < kickedSessions.Count; i++)
                                                clearedRaid.PendingClearResultReplaySessions.Add(kickedSessions[i]);
                                        }
                                    }
                                }

                                await ReturnAllRaidMembersToCampAsync(
                                    anchorPeer,
                                    memberSessions,
                                    Client110BakalRaidPackets.MainBaseAreaId,
                                    sequence: 0,
                                    flushRewards: false,
                                    CancellationToken.None,
                                    forceUsePeerBatch: true).ConfigureAwait(false);

                                for (int i = 0; i < onlineTargets.Count; i++)
                                {
                                    var peer = onlineTargets[i];
                                    if (peer.Session.Snapshot.Active && peer.TrySendBatch is not null)
                                        peer.TrySendBatchChunked(frames, () => peer.Session.Snapshot.Active);
                                }

                                StartAuctionTimerLoop(wireRaidId, anchorPeer);
                                break;
                            }

                            for (int i = 0; i < onlineTargets.Count; i++)
                            {
                                var peer = onlineTargets[i];
                                if (peer.TrySendBatch is not null)
                                    peer.TrySendBatchChunked(frames, () => peer.Session.Snapshot.Active);
                            }

                            if (timedOutPalaceSessions is { Count: > 0 } && !raidFailed && !raidClearedByLastBlow && anchorPeer is not null)
                            {
                                await ReturnAllRaidMembersToCampAsync(
                                    anchorPeer,
                                    timedOutPalaceSessions,
                                    Client110BakalRaidPackets.MainBaseAreaId,
                                    sequence: 0,
                                    flushRewards: false,
                                    CancellationToken.None,
                                    teleportAllToCamp: true,
                                    forceUsePeerBatch: true).ConfigureAwait(false);
                            }

                            if (raidFailed && anchorPeer is not null)
                            {
                                await ReturnAllRaidMembersToCampAsync(
                                    anchorPeer,
                                    memberSessions,
                                    Client110BakalRaidPackets.WaitingAreaId,
                                    sequence: 0,
                                    flushRewards: true,
                                    CancellationToken.None,
                                    teleportAllToCamp: true,
                                    sendForceCleanup: true,
                                    removePartyWireIds: failPartyWires,
                                    forceUsePeerBatch: true).ConfigureAwait(false);
                                break;
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // 团结束/解散/重开时正常取消
                }
                catch
                {
                    // 后台波次推进绝不拖垮主服进程
                }
                finally
                {
                    lock (_gate)
                    {
                        if (_raidsByWireId.TryGetValue(wireRaidId, out var raid) && ReferenceEquals(raid.WaveLoopCts, cts))
                        {
                            raid.WaveLoopCts = null;
                            cts.Dispose();
                        }
                    }
                }
            }, CancellationToken.None);
        }

        private List<(ushort Opcode, byte[] Body)> StepInvaderWavesLocked(
            BakalRaidInstance raid,
            long nowUnixSec,
            out bool raidFailed,
            out List<Guid>? timedOutPalaceSessions,
            out bool raidClearedByLastBlow,
            Func<Guid, RouteContext?>? resolveMember = null)
        {
            var outbound = new List<(ushort Opcode, byte[] Body)>();
            var monsterUpdates = new List<Client110BakalMonsterInfoView>();
            bool symbolsChanged = false;
            raidFailed = false;
            timedOutPalaceSessions = null;
            raidClearedByLastBlow = false;

            // 1. 门将（870s）与三龙女（300s）到期重生（严格对齐 bakal.etc [RESERVE CREATE MONSTER]）
            if (raid.PendingMiniBossRespawns.Count > 0)
            {
                List<uint>? dueRespawns = null;
                foreach (var kv in raid.PendingMiniBossRespawns)
                {
                    if (nowUnixSec >= kv.Value)
                        (dueRespawns ??= []).Add(kv.Key);
                }
                if (dueRespawns is not null)
                {
                    for (int i = 0; i < dueRespawns.Count; i++)
                    {
                        uint respawnDungeonId = dueRespawns[i];
                        raid.PendingMiniBossRespawns.Remove(respawnDungeonId);
                        raid.ClearedDungeons.Remove(respawnDungeonId);
                        if (_dungeonsById.TryGetValue(respawnDungeonId, out var respawnSpec)
                            && respawnSpec.MapLocationId is >= Client110BakalRaidPackets.MapLocationMin and <= 51u
                            && respawnSpec.MonsterType is >= 1u and <= 16u)
                        {
                            var (rb0, rb1, rb2) = raid.RollMonsterBuffs(respawnSpec.MonsterType);
                            var respawned = new BakalMonsterState(
                                respawnSpec.MonsterType,
                                respawnSpec.MapLocationId,
                                MonsterStateActive,
                                Client110BakalRaidPackets.MaxHpPer10000,
                                auxSigned0: rb0,
                                auxSigned1: rb1,
                                auxSigned2: rb2);
                            raid.MonstersByLocation[respawnSpec.MapLocationId] = respawned;
                            monsterUpdates.Add(respawned.ToView());
                            if (TryGetExistSymbolByDungeon(respawnDungeonId, out uint respawnExistSym))
                            {
                                raid.Symbols[respawnExistSym] = 1u;
                                symbolsChanged = true;
                            }
                            if (TryGetMiniBossRespawnTimerKey(respawnDungeonId, out sbyte rKey, out uint rSlot))
                            {
                                outbound.Add((Client110BakalRaidPackets.TimerNoticeOpcode,
                                    Client110BakalRaidPackets.Timer(rKey, rSlot, 0u, 0u)));
                            }
                        }
                    }
                }
            }

            // 1.3 定时清理各小队已过期 Buff 并按需推送 N2293，避免过期图标残留
            uint nowU32 = (uint)Math.Clamp(nowUnixSec, 0, uint.MaxValue);
            bool anyBuffPurged = false;
            for (int i = 0; i < raid.Parties.Length; i++)
            {
                if (raid.Parties[i].PurgeExpiredBuffs(nowU32))
                    anyBuffPurged = true;
            }
            if (anyBuffPurged)
                outbound.Add((Client110BakalRaidPackets.PartyInfoNoticeOpcode, BuildPartyInfoN2293(raid)));

            // 1.5 三龙按 bakal.etc 定时自动苏醒 + 已苏醒存活龙每 60s 使巴卡尔狂暴 +50
            if (raid.DragonAwakeScheduledUnixSec.Count > 0)
            {
                List<uint>? dueDragons = null;
                foreach (var kv in raid.DragonAwakeScheduledUnixSec)
                {
                    if (nowUnixSec >= kv.Value)
                        (dueDragons ??= []).Add(kv.Key);
                }
                if (dueDragons is not null)
                {
                    for (int i = 0; i < dueDragons.Count; i++)
                    {
                        uint dId = dueDragons[i];
                        raid.DragonAwakeScheduledUnixSec.Remove(dId);
                        if (raid.ClearedDungeons.Contains(dId))
                            continue;
                        if (TryGetDragonAwakenSymbolByDungeon(dId, out uint awakenSym)
                            && (!raid.Symbols.TryGetValue(awakenSym, out uint prev) || prev == 0u))
                        {
                            raid.Symbols[awakenSym] = 1u;
                            raid.DragonLastAngerTickUnixSec[dId] = nowUnixSec;
                            symbolsChanged = true;
                            if (_dungeonsById.TryGetValue(dId, out var dSpec))
                            {
                                if (raid.MonstersByLocation.TryGetValue(dSpec.MapLocationId, out var dMon))
                                {
                                    dMon.ObjectState = MonsterStateActive;
                                    monsterUpdates.Add(dMon.ToView());
                                }
                                outbound.Add((Client110BakalRaidPackets.BattleLogNoticeOpcode,
                                    Client110BakalRaidPackets.BakalBattleLogN2297(
                                        new Client110BakalBattleLogView(MsgType: 3, PartyIconIndex: 4, Param0: dSpec.MapLocationId))));
                                if (TryGetDragonAwakenTimerKey(dId, out sbyte aKey, out uint aSlot))
                                    outbound.Add((Client110BakalRaidPackets.TimerNoticeOpcode,
                                        Client110BakalRaidPackets.Timer(aKey, aSlot, 0u, 0u)));
                            }
                        }
                    }
                }
            }

            if (_options.EnableDragonAwakenAnger && !raid.LastBlowPending)
            {
                for (int i = 0; i < ThreeDragons.Length; i++)
                {
                    var (dId, dLoc, dSym) = ThreeDragons[i];
                    if (raid.ClearedDungeons.Contains(dId))
                        continue;
                    if (!raid.Symbols.TryGetValue(dSym, out uint awakened) || awakened == 0u)
                        continue;
                    if (raid.MonstersByLocation.TryGetValue(dLoc, out var dMon) && dMon.HpPer10000 == 0u)
                        continue;

                    if (!raid.DragonLastAngerTickUnixSec.TryGetValue(dId, out long lastTick) || lastTick <= 0)
                    {
                        raid.DragonLastAngerTickUnixSec[dId] = nowUnixSec;
                        continue;
                    }

                    long elapsed = nowUnixSec - lastTick;
                    if (elapsed >= 60L)
                    {
                        long ticks = elapsed / 60L;
                        raid.DragonLastAngerTickUnixSec[dId] = lastTick + ticks * 60L;
                        uint curAnger = raid.Symbols.TryGetValue(SymbolBakalAnger, out uint a) ? a : 0u;
                        ulong next = curAnger + (ulong)ticks * 50UL;
                        uint clamped = (uint)Math.Min((ulong)Client110BakalRaidPackets.MaxHpPer10000, next);
                        if (clamped != curAnger)
                        {
                            raid.Symbols[SymbolBakalAnger] = clamped;
                            symbolsChanged = true;
                        }
                    }
                }
            }

            foreach (var lane in raid.InvaderLanes)
            {
                if (nowUnixSec < lane.NextEventUnixSec)
                    continue;

                if (lane.ActiveStepIndex < 0)
                {
                    // 对应守门将已被击杀，不再刷出新波次小怪
                    if (raid.ClearedDungeons.Contains(lane.Spec.GatekeeperDungeonId))
                    {
                        lane.NextEventUnixSec = nowUnixSec + lane.Spec.RespawnIntervalSeconds;
                        continue;
                    }

                    uint spawnSlot = lane.Spec.PathSlots[0];
                    // 防割裂保护：若首格正有小队身处房间内，暂缓刷出，避免大地图显示交战但房间内无动态怪实体
                    if (IsSlotOccupiedByActivePartyLocked(raid, spawnSlot, resolveMember))
                    {
                        lane.NextEventUnixSec = nowUnixSec + 5;
                        continue;
                    }

                    // 原生 bakal.etc: steel dragon (13) 60% / brute (12) 40%，交替刷新避免单调
                    uint monType = (lane.WaveCount % 2 == 0) ? 13u : 12u;
                    lane.WaveCount++;
                    lane.ActiveStepIndex = 0;
                    lane.ActiveMonsterType = monType;
                    lane.NextEventUnixSec = nowUnixSec + lane.Spec.StepIntervalSeconds;

                    var (ib0, ib1, ib2) = raid.RollMonsterBuffs(monType);
                    var spawned = new BakalMonsterState(
                        monType,
                        spawnSlot,
                        MonsterStateActive,
                        Client110BakalRaidPackets.MaxHpPer10000,
                        auxSigned0: ib0,
                        auxSigned1: ib1,
                        auxSigned2: ib2);
                    raid.MonstersByLocation[spawnSlot] = spawned;
                    monsterUpdates.Add(spawned.ToView());
                }
                else if (lane.ActiveStepIndex + 1 < lane.Spec.PathSlots.Length)
                {
                    uint prevSlot = lane.Spec.PathSlots[lane.ActiveStepIndex];
                    uint nextSlot = lane.Spec.PathSlots[lane.ActiveStepIndex + 1];
                    // 防割裂保护：
                    // 1) 当前格已有小队驻守交战时冻结推进，避免正在战斗的攻城怪脱离房间；
                    // 2) 目标格已有小队身处房间内时暂缓进入，避免大地图叠加红叉交战但玩家房间内无攻城怪实体。
                    if ((lane.PendingBreakthrough is null && IsSlotOccupiedByActivePartyLocked(raid, prevSlot, resolveMember))
                        || IsSlotOccupiedByActivePartyLocked(raid, nextSlot, resolveMember))
                    {
                        lane.NextEventUnixSec = nowUnixSec + 5;
                        continue;
                    }

                    if (lane.PendingBreakthrough is { } breakthrough)
                    {
                        MoveInvaderToNextSlotLocked(raid, lane, breakthrough, nowUnixSec, monsterUpdates);
                        continue;
                    }

                    const sbyte noBuff = (sbyte)Client110BakalRaidPackets.BuffIdNone;
                    sbyte carry0 = noBuff, carry1 = noBuff, carry2 = noBuff;
                    uint carryHp = Client110BakalRaidPackets.MaxHpPer10000;
                    if (raid.MonstersByLocation.TryGetValue(prevSlot, out var prevMon))
                    {
                        carry0 = prevMon.AuxSigned0;
                        carry1 = prevMon.AuxSigned1;
                        carry2 = prevMon.AuxSigned2;
                        if (prevMon.HpPer10000 > 0u)
                            carryHp = prevMon.HpPer10000;
                        prevMon.MonsterType = 0;
                        prevMon.HpPer10000 = 0;
                        prevMon.ObjectState = MonsterStateIdleOrCleared;
                        prevMon.ClearBuffSlots();
                        monsterUpdates.Add(prevMon.ToView());
                    }

                    var moved = new BakalMonsterState(
                        lane.ActiveMonsterType,
                        nextSlot,
                        MonsterStateActive,
                        carryHp,
                        auxSigned0: carry0,
                        auxSigned1: carry1,
                        auxSigned2: carry2);
                    MoveInvaderToNextSlotLocked(raid, lane, moved, nowUnixSec, monsterUpdates);
                }
                else
                {
                    // 已抵达营地前一格（11/22/51）：若有小队正处于该格作战拦截，冻结撞击营地直到击杀或撤退
                    uint finalSlot = lane.Spec.PathSlots[lane.ActiveStepIndex];
                    if (IsSlotOccupiedByActivePartyLocked(raid, finalSlot, resolveMember))
                    {
                        lane.NextEventUnixSec = nowUnixSec + 5;
                        continue;
                    }

                    if (raid.MonstersByLocation.TryGetValue(finalSlot, out var finalMon))
                    {
                        finalMon.MonsterType = 0;
                        finalMon.HpPer10000 = 0;
                        finalMon.ObjectState = MonsterStateIdleOrCleared;
                        finalMon.ClearBuffSlots();
                        monsterUpdates.Add(finalMon.ToView());
                    }

                    lane.ActiveStepIndex = -1;
                    lane.ActiveMonsterType = 0;
                    lane.NextEventUnixSec = nowUnixSec + lane.Spec.RespawnIntervalSeconds;

                    uint curAnger = raid.Symbols.TryGetValue(SymbolBakalAnger, out uint a) ? a : 0u;
                    raid.Symbols[SymbolBakalAnger] = Math.Min(Client110BakalRaidPackets.MaxHpPer10000, curAnger + 2000u);
                    symbolsChanged = true;

                    if (Client110BakalRaidPackets.IsCampAttackVisualLocation(finalSlot))
                    {
                        outbound.Add((Client110BakalRaidPackets.MapNodeVisualEventNoticeOpcode,
                            Client110BakalRaidPackets.BakalMapNodeVisualEventN2298(finalSlot, VisualEventCampAttacked)));
                    }
                }
            }

            // 1.8 巴卡尔正殿单次作战限时（默认 600s）：到期无惩罚踢回主营地并登记再入场冷却
            if (_options.PalaceCombatTimeLimitSeconds > 0u && !raid.LastBlowPending)
            {
                bool anyPalaceTimeout = false;
                for (int i = 0; i < raid.Parties.Length; i++)
                {
                    var p = raid.Parties[i];
                    if (p.ActiveDungeonId == BakalPalaceDungeonId
                        && p.PalaceEnteredUnixSec > 0
                        && nowUnixSec - p.PalaceEnteredUnixSec >= _options.PalaceCombatTimeLimitSeconds)
                    {
                        p.ActiveDungeonId = 0;
                        p.ActiveRunId = Guid.Empty;
                        p.RoomGeneration = 0;
                        p.CreatedRoomsBySession.Clear();
                        p.PendingPeerMovesBySession.Clear();
                        p.ClearPendingPhase2Publish();
                        p.PalaceEnteredUnixSec = 0;
                        p.CurrentLocation = Client110BakalRaidPackets.MainBaseLocationId;
                        RecordPalaceRetryCooldownLocked(raid, p.PartyIndex, nowUnixSec);
                        timedOutPalaceSessions ??= [];
                        foreach (var m in raid.Members)
                        {
                            if (m.PartyIndex == p.PartyIndex)
                                timedOutPalaceSessions.Add(m.SessionId);
                        }
                        anyPalaceTimeout = true;
                    }
                }
                if (anyPalaceTimeout)
                {
                    outbound.Add((Client110BakalRaidPackets.TimerNoticeOpcode, BuildClearPalaceCombatTimerN583()));
                    outbound.Add((Client110BakalRaidPackets.PartyInfoNoticeOpcode, BuildPartyInfoN2293(raid)));
                    outbound.Add((Client110BakalRaidPackets.ParticipationNoticeOpcode, BuildParticipationN571(raid)));
                    outbound.Add((Client110BakalRaidPackets.RaidChangedNoticeOpcode,
                        Client110BakalRaidPackets.RaidChanged110Members(raid.WireRaidId, BuildMembers110(raid))));
                    outbound.Add((LocalServerNoticePackets.Opcode,
                        LocalServerNoticePackets.Announcement("巴卡尔正殿单次作战时间已到，已将小队无惩罚撤回主营地。")));
                }
            }

            // 2. 巴卡尔正殿狂暴流速（对齐 bakal.etc：正殿有人默认 1/s，无人默认 10/s；宽限普通 120s / 困难 420s；支持显式覆盖）
            raid.CleanupExpiredDisconnectedSlots(nowUnixSec);
            if (_options.EnableEmptyPalaceAnger && !raid.LastBlowPending)
            {
                int activePartyCount = 0;
                bool palaceOccupied = false;
                for (int i = 0; i < raid.Parties.Length; i++)
                {
                    if (raid.CountMembersInParty(raid.Parties[i].PartyIndex) > 0)
                        activePartyCount++;
                    if (raid.Parties[i].ActiveDungeonId == BakalPalaceDungeonId)
                        palaceOccupied = true;
                }

                bool partyCountOk = !_options.RequireMultiPartyForEmptyPalaceAnger || activePartyCount >= 2;
                if (partyCountOk)
                {
                    uint graceSeconds = _options.EmptyPalaceAngerGraceSeconds != 180u
                        ? _options.EmptyPalaceAngerGraceSeconds
                        : (raid.IsHard ? _options.HardEmptyPalaceAngerGraceSeconds : _options.NormalEmptyPalaceAngerGraceSeconds);

                    if (palaceOccupied)
                    {
                        if (_options.OccupiedPalaceAngerPerSecond > 0u && nowUnixSec > raid.LastEmptyPalaceAngerCheckUnixSec)
                        {
                            ulong gain = (ulong)(nowUnixSec - raid.LastEmptyPalaceAngerCheckUnixSec) * _options.OccupiedPalaceAngerPerSecond;
                            if (gain > 0)
                            {
                                uint curAnger = raid.Symbols.TryGetValue(SymbolBakalAnger, out uint a) ? a : 0u;
                                uint nextAnger = (uint)Math.Min((ulong)Client110BakalRaidPackets.MaxHpPer10000, curAnger + gain);
                                if (nextAnger != curAnger)
                                {
                                    raid.Symbols[SymbolBakalAnger] = nextAnger;
                                    symbolsChanged = true;
                                }
                            }
                        }
                        raid.LastEmptyPalaceAngerCheckUnixSec = nowUnixSec;
                    }
                    else if (_options.EmptyPalaceAngerPerSecond > 0u
                        && (raid.PalaceEnteredOnce || (nowUnixSec - raid.StartedAtUnixSec >= graceSeconds)))
                    {
                        long effectiveStart = raid.PalaceEnteredOnce
                            ? raid.LastEmptyPalaceAngerCheckUnixSec
                            : Math.Max(raid.LastEmptyPalaceAngerCheckUnixSec, raid.StartedAtUnixSec + graceSeconds);
                        if (nowUnixSec > effectiveStart)
                        {
                            ulong gain = (ulong)(nowUnixSec - effectiveStart) * _options.EmptyPalaceAngerPerSecond;
                            if (gain > 0)
                            {
                                uint curAnger = raid.Symbols.TryGetValue(SymbolBakalAnger, out uint a) ? a : 0u;
                                uint nextAnger = (uint)Math.Min((ulong)Client110BakalRaidPackets.MaxHpPer10000, curAnger + gain);
                                if (nextAnger != curAnger)
                                {
                                    raid.Symbols[SymbolBakalAnger] = nextAnger;
                                    symbolsChanged = true;
                                }
                            }
                            raid.LastEmptyPalaceAngerCheckUnixSec = nowUnixSec;
                        }
                    }
                }
            }

            if (monsterUpdates.Count > 0)
            {
                outbound.Insert(0, (Client110BakalRaidPackets.MonsterInfoNoticeOpcode,
                    Client110BakalRaidPackets.BakalMonsterInfoN2294(monsterUpdates)));
            }
            if (symbolsChanged && BuildChangedSymbolsN570Locked(raid) is { } tickChangedSymbolsN570)
                outbound.Add((Client110BakalRaidPackets.SymbolsNoticeOpcode, tickChangedSymbolsN570));

            // 2.5 最后一击图（100003165）180s 限时到期自动触发最终通关结算
            if (raid.LastBlowPending && nowUnixSec - raid.LastBlowUnlockedUnixSec >= LastBlowTimeoutSeconds)
            {
                raid.LastBlowUnlockedUnixSec = 0;
                raid.ClearedDungeons.Add(BakalFinalStrikeDungeonId);
                raid.DungeonStates[BakalFinalStrikeDungeonId] = DungeonStateCleared;
                CompleteRaidAndOpenAuctionLocked(raid, outbound, waitForEndingMovie: _options.EventDrivenEndingEnabled);
                raidClearedByLastBlow = true;
                return outbound;
            }

            // 3. 国服 bakal.etc 狂暴值满阈值（普通 8000 / 困难 7000）或限时归零 -> 判定攻坚失败（炸团）
            if (_options.EnableAngerAndTimeoutFailure && !raid.LastBlowPending)
            {
                uint curAnger = raid.Symbols.TryGetValue(SymbolBakalAnger, out uint a) ? a : 0u;
                bool angerFull = curAnger >= AngerFailureThreshold(raid);
                bool timedOut = ComputeRemainingSeconds(raid) == 0;
                if (angerFull || timedOut)
                {
                    raidFailed = true;
                    AppendAbortedByVoteNoticesLocked(raid, outbound);
                    outbound.Add((LocalServerNoticePackets.Opcode,
                        LocalServerNoticePackets.Announcement(
                            angerFull ? "巴卡尔狂暴值已满，攻坚战失败。" : "攻坚战时间耗尽，攻坚战失败。")));
                }
            }

            return outbound;
        }

        private static void MoveInvaderToNextSlotLocked(
            BakalRaidInstance raid, BakalInvaderLaneState lane, BakalMonsterState moved,
            long nowUnixSec, List<Client110BakalMonsterInfoView> monsterUpdates)
        {
            lane.PendingBreakthrough = null;
            lane.ActiveStepIndex++;
            lane.NextEventUnixSec = nowUnixSec + lane.Spec.StepIntervalSeconds;
            raid.MonstersByLocation[lane.ActiveLocation] = moved;
            monsterUpdates.Add(moved.ToView());
        }

        private async ValueTask InterceptInvaderAtLocationAsync(
            RouteContext context,
            uint locationSlot,
            ushort sequence,
            CancellationToken token)
        {
            List<(ushort Opcode, byte[] Body)>? outbound = null;
            List<Guid> memberSessions = [];
            List<(Guid SessionId, uint RemainingPotionCount)>? potionRefillSync = null;

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw == RaidStateRunning)
                {
                    var hitLane = raid.InvaderLanes.FirstOrDefault(l => l.PendingBreakthrough is null && l.ActiveLocation == locationSlot);
                    if (hitLane is not null)
                    {
                        long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                        hitLane.ActiveStepIndex = -1;
                        hitLane.ActiveMonsterType = 0;
                        hitLane.NextEventUnixSec = nowSec + hitLane.Spec.RespawnIntervalSeconds;

                        outbound = [];
                        byte partyIdx = raid.FindMember(context.Session.Id)?.PartyIndex ?? 1;
                        sbyte ib0 = (sbyte)Client110BakalRaidPackets.BuffIdNone;
                        sbyte ib1 = (sbyte)Client110BakalRaidPackets.BuffIdNone;
                        sbyte ib2 = (sbyte)Client110BakalRaidPackets.BuffIdNone;
                        if (raid.MonstersByLocation.TryGetValue(locationSlot, out var mon))
                        {
                            ib0 = mon.AuxSigned0;
                            ib1 = mon.AuxSigned1;
                            ib2 = mon.AuxSigned2;
                            mon.MonsterType = 0;
                            mon.HpPer10000 = 0;
                            mon.ObjectState = MonsterStateIdleOrCleared;
                            mon.ClearBuffSlots();
                            outbound.Add((Client110BakalRaidPackets.MonsterInfoNoticeOpcode,
                                Client110BakalRaidPackets.BakalMonsterInfoN2294([mon.ToView()])));
                        }
                        // DNF.exe 0x11f25d0 实证：半路截杀攻城怪严禁发 N2298(slot, 12)，大地图清除已由上方 N2294 完成
                        var (gb1, gb2, stockAdded) = ApplyBuffIdsLocked(
                            raid,
                            partyIdx,
                            ib0 >= 0 && ib0 < (sbyte)Client110BakalRaidPackets.BuffIdNone ? (uint)ib0 : Client110BakalRaidPackets.BuffIdNone,
                            ib1 >= 0 && ib1 < (sbyte)Client110BakalRaidPackets.BuffIdNone ? (uint)ib1 : Client110BakalRaidPackets.BuffIdNone,
                            ib2 >= 0 && ib2 < (sbyte)Client110BakalRaidPackets.BuffIdNone ? (uint)ib2 : Client110BakalRaidPackets.BuffIdNone);
                        potionRefillSync = RefillPotionsForMonsterBuffLocked(raid, partyIdx, gb1, gb2);
                        if (gb1 != Client110BakalRaidPackets.BuffIdNone)
                        {
                            outbound.Add((Client110BakalRaidPackets.PartyInfoNoticeOpcode, BuildPartyInfoN2293(raid)));
                            outbound.Add((Client110BakalRaidPackets.BattleLogNoticeOpcode,
                                Client110BakalRaidPackets.BakalBattleLogN2297(
                                    new Client110BakalBattleLogView(1, partyIdx, locationSlot, gb1, gb2))));
                        }
                        if (stockAdded)
                        {
                            outbound.Add((Client110BakalRaidPackets.ConsumableAndBuffSyncNoticeOpcode,
                                BuildConsumableSyncN2296(raid, Client110BakalRaidPackets.BuffIdNone, 0u)));
                        }
                        memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                    }
                }
            }

            if (outbound is null || outbound.Count == 0)
                return;

            foreach (var (opcode, body) in outbound)
                await SendNoticeAsync(context, opcode, sequence, body, token);
            BroadcastBatchToMembers(context, memberSessions, outbound);
            if (potionRefillSync is { Count: > 0 })
                await SyncPartyPotionCountsAsync(context, sequence, potionRefillSync, token);
        }
    }
}
