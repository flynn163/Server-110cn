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
        private static bool CanUpdateDragonHpLocked(
            BakalRaidInstance raid, RouteContext context, uint locationId, uint damageParty = 0u)
        {
            // 巴卡尔本体的血量也由全团符号同步更新。三条守门龙的上报属于当前战斗小队。
            if (locationId == 24u)
                return !raid.ClearedDungeons.Contains(BakalPalaceDungeonId);

            uint dungeonId = locationId switch
            {
                12u => 100003151u,
                26u => 100003150u,
                40u => 100003152u,
                _ => 0u
            };
            if (dungeonId == 0u)
                return true;

            return !raid.ClearedDungeons.Contains(dungeonId)
                && raid.FindMember(context.Session.Id) is { } member
                && TryGetMemberParty(raid, member, out var party)
                && (damageParty == 0u || party.PartyIndex == damageParty)
                && party.ActiveDungeonId == dungeonId
                && context.Session.Snapshot.Get<LocalDungeonState>() is
                    { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready,
                        Definition.Id: var reportingDungeonId, RunId: var reportingRunId }
                && reportingDungeonId == dungeonId && reportingRunId != Guid.Empty
                && (party.ActiveRunId == Guid.Empty || reportingRunId == party.ActiveRunId);
        }

        public async ValueTask<RouteResult> HandleLeaderTargetMarkAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadLeaderTargetMark(packet.Body);
            byte[]? n1583 = null;
            bool notRaidLeader = false;
            List<Guid> memberSessions = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote)
                {
                    if (raid.LeaderSessionId != context.Session.Id)
                    {
                        notRaidLeader = true;
                    }
                    else if (req.PartySlotRaw <= 2)
                    {
                        raid.PartyTargetLocations[req.PartySlotRaw] = req.ActionRaw == 0 ? req.AreaKeyRaw : 0u;
                        n1583 = Client110BakalRaidPackets.LeaderTargetNotice(req.ActionRaw, req.PartySlotRaw, req.AreaKeyRaw);
                        memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                    }
                }
            }

            if (notRaidLeader)
            {
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement("仅攻坚团长可设置作战指挥标记。"), token);
                return new("Client110BakalTargetMarkRejected", "Only raid leader may set target mark");
            }

            if (n1583 is null)
                return new("Client110BakalTargetMarkIgnored", $"action={req.ActionRaw}; party={req.PartySlotRaw}");

            await SendNoticeAsync(context, Client110BakalRaidPackets.LeaderTargetNoticeOpcode, packet.Sequence, n1583, token);
            BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.LeaderTargetNoticeOpcode, n1583);
            return new("Client110BakalTargetMarked", $"action={req.ActionRaw}; party={req.PartySlotRaw}; loc={req.AreaKeyRaw}");
        }

        public async ValueTask<RouteResult> HandleCombatReportAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110BakalCombatReportRequest req;
            try
            {
                req = Client110BakalRaidPackets.ReadCombatReport2068(packet.Body);
            }
            catch (ProtocolException)
            {
                return new("Client110BakalCombatReportIgnored", $"len={packet.Body.Length}");
            }

            byte[]? n2308 = null;
            List<Guid> memberSessions = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateCleared
                    && raid.FindMember(context.Session.Id) is { } member)
                {
                    for (int i = 0; i < member.CombatStats.Length && i < req.Stats12.Length; i++)
                    {
                        ulong next = member.CombatStats[i] + req.Stats12[i];
                        member.CombatStats[i] = next < member.CombatStats[i] ? ulong.MaxValue : next;
                    }
                    n2308 = BuildCombatReportN2308(raid);
                    memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                }
            }

            // C2068 为单向无 ACK 包（DNF.exe 0xb149f0）；聚合后向全团推送 1296B N2308 刷新 0xc5 战报 UI。
            if (n2308 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.CombatReportResultNoticeOpcode, packet.Sequence, n2308, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.CombatReportResultNoticeOpcode, n2308);
            }

            return new("Client110BakalCombatReportRecorded", $"mode={req.DungeonOrMode}");
        }

        public async ValueTask<RouteResult> HandleMonsterHpReportAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadMonsterHpReport(packet.Body);
            byte[]? n2294 = null;
            byte[]? n570 = null;
            byte[]? n2298 = null;
            bool invaderRetreated = false;
            bool invaderHitCamp = false;
            uint invaderNextSlot = 0u;
            List<Guid> memberSessions = [];
            List<Guid> samePartySessions = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw == RaidStateRunning
                    && req.LocationId is >= Client110BakalRaidPackets.MapLocationMin and <= Client110BakalRaidPackets.MapLocationMax
                    && CanUpdateDragonHpLocked(raid, context, req.LocationId))
                {
                    uint clampedHp = Math.Clamp(req.HpPer10000, 1u, Client110BakalRaidPackets.MaxHpPer10000);
                    // 按 bakal.etc T64~T66 对巴卡尔本体(格24)执行三龙锁血下限 (3=>5500, 2=>3000, 1=>1000, 0=>无锁血)
                    if (_options.EnforceDragonHpLock && req.LocationId == 24u && raid.BakalHpUnlockGrade > 0)
                    {
                        uint floorHp = raid.BakalHpUnlockGrade switch
                        {
                            >= 3 => 5500u,
                            2 => 3000u,
                            1 => 1000u,
                            _ => 1u
                        };
                        if (clampedHp < floorHp)
                            clampedHp = floorHp;
                    }
                    if (raid.MonstersByLocation.TryGetValue(req.LocationId, out var mon)
                        && !raid.InvaderLanes.Any(l => l.PendingBreakthrough is not null && l.ActiveLocation == req.LocationId))
                    {
                        // DNF.exe 0x1403ae280 -> 0x1411fcfd0 & Dragonchariot Attack_0_1.act 实证：
                        // 钢铁龙战车/攻城怪在 60s 超时或路障击破时锁 0.1% 血并发送 C2070(FlagByte=0, loc, hp)，
                        // 通知服务端拦截失败、攻城怪携带残血突破防线推进至下一格（或撞击营地），同时解除当前房间阻挡。
                        var matchedLane = req.FlagByte == 0
                            && mon.MonsterType is 12u or 13u
                            ? raid.InvaderLanes.FirstOrDefault(l => l.ActiveStepIndex >= 0 && l.ActiveLocation == req.LocationId)
                            : null;
                        if (matchedLane is not null)
                        {
                            long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                            uint activeMonType = matchedLane.ActiveMonsterType != 0u ? matchedLane.ActiveMonsterType : mon.MonsterType;
                            sbyte carry0 = mon.AuxSigned0;
                            sbyte carry1 = mon.AuxSigned1;
                            sbyte carry2 = mon.AuxSigned2;
                            var monsterUpdates = new List<Client110BakalMonsterInfoView>(2);

                            mon.MonsterType = 0;
                            mon.HpPer10000 = 0;
                            mon.ObjectState = MonsterStateIdleOrCleared;
                            mon.ClearBuffSlots();
                            monsterUpdates.Add(mon.ToView());

                            if (matchedLane.ActiveStepIndex + 1 < matchedLane.Spec.PathSlots.Length)
                            {
                                uint nextSlot = matchedLane.Spec.PathSlots[matchedLane.ActiveStepIndex + 1];
                                var moved = new BakalMonsterState(
                                    activeMonType,
                                    nextSlot,
                                    MonsterStateActive,
                                    clampedHp,
                                    auxSigned0: carry0,
                                    auxSigned1: carry1,
                                    auxSigned2: carry2);
                                if (IsSlotOccupiedByActivePartyLocked(raid, nextSlot,
                                    sessionId => ResolveOnlineMemberContext(context, sessionId)))
                                {
                                    // 拦截已结束，原房解阻。等待目标房清空后再发布地图怪物，保留同一波次和残血。
                                    matchedLane.PendingBreakthrough = moved;
                                    matchedLane.NextEventUnixSec = nowSec + 5;
                                }
                                else
                                {
                                    MoveInvaderToNextSlotLocked(raid, matchedLane, moved, nowSec, monsterUpdates);
                                    invaderNextSlot = nextSlot;
                                }
                                invaderRetreated = true;
                            }
                            else
                            {
                                matchedLane.ActiveStepIndex = -1;
                                matchedLane.ActiveMonsterType = 0;
                                matchedLane.NextEventUnixSec = nowSec + matchedLane.Spec.RespawnIntervalSeconds;
                                uint curAnger = raid.Symbols.TryGetValue(SymbolBakalAnger, out uint a) ? a : 0u;
                                raid.Symbols[SymbolBakalAnger] = Math.Min(Client110BakalRaidPackets.MaxHpPer10000, curAnger + 2000u);
                                n570 = BuildChangedSymbolsN570Locked(raid);
                                if (Client110BakalRaidPackets.IsCampAttackVisualLocation(req.LocationId))
                                    n2298 = Client110BakalRaidPackets.BakalMapNodeVisualEventN2298(req.LocationId, VisualEventCampAttacked);
                                invaderRetreated = true;
                                invaderHitCamp = true;
                            }

                            n2294 = Client110BakalRaidPackets.BakalMonsterInfoN2294(monsterUpdates);
                            memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                            if (raid.FindMember(context.Session.Id) is { } selfMember && selfMember.PartyIndex is >= 1 and <= 3)
                            {
                                samePartySessions = raid.Members
                                    .Where(m => m.PartyIndex == selfMember.PartyIndex)
                                    .Select(m => m.SessionId)
                                    .ToList();
                            }
                        }
                        else
                        {
                            mon.HpPer10000 = clampedHp;
                            mon.ObjectState = MonsterStateHpRefresh;
                            n2294 = Client110BakalRaidPackets.BakalMonsterInfoN2294([mon.ToView()]);
                            if (TryGetDragonHpSymbolByLocation(req.LocationId, out uint hpSym))
                            {
                                raid.Symbols[hpSym] = clampedHp;
                                n570 = BuildChangedSymbolsN570Locked(raid);
                            }
                            memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                        }
                    }
                }
            }

            if (invaderRetreated)
            {
                // 解除上报者及同房队友当前房间的战车阻挡，使其可立即穿门追击下一格残血攻城怪
                var targets = samePartySessions.Count > 0 ? samePartySessions : [context.Session.Id];
                for (int i = 0; i < targets.Count; i++)
                {
                    var peer = ResolveOnlineMemberContext(context, targets[i]);
                    if (peer is null || !peer.Session.Snapshot.Active)
                        continue;
                    var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                    if (peerRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Room: { } activeRoom })
                        continue;
                    if (!MapIdToLocationSlot.TryGetValue(activeRoom.MapId, out uint roomSlot) || roomSlot != req.LocationId)
                        continue;
                    if (peerRun.ClearedRooms.Contains((activeRoom.X, activeRoom.Y)))
                        continue;
                    try
                    {
                        await peer.Session.SubmitAsync(
                            new LocalDungeonSyncClearedRoomsCommand([(activeRoom.X, activeRoom.Y)]),
                            token);
                    }
                    catch (NotSupportedException) { }
                }
            }

            if (n2294 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.MonsterInfoNoticeOpcode, packet.Sequence, n2294, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.MonsterInfoNoticeOpcode, n2294);
            }
            if (n570 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.SymbolsNoticeOpcode, packet.Sequence, n570, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.SymbolsNoticeOpcode, n570);
            }
            if (n2298 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.MapNodeVisualEventNoticeOpcode, packet.Sequence, n2298, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.MapNodeVisualEventNoticeOpcode, n2298);
            }
            return new(
                invaderRetreated ? "Client110BakalInvaderRetreated" : "Client110BakalHpReported",
                invaderRetreated
                    ? $"loc={req.LocationId}; next={invaderNextSlot}; hitCamp={invaderHitCamp}; hp={req.HpPer10000}"
                    : $"loc={req.LocationId}; hp={req.HpPer10000}");
        }

        /// <summary>
        /// 处理 C2069 (ENUM_CMDPACKET_BAKAL_DUNGEON_AFTER_MOVEMAP)：
        /// 1) DNF.exe 0x573f689..0x573f6ef / 0x3ad780..0x3ad855 实证：门将(3154/3156/3157/3158)与三龙(3150/3151/3152)击破后，
        ///    客户端自动查表取当前副本 [LOCATION XY]=(0,0) 并发送 C2069(param0=targetRoomX, param1=targetRoomY)，
        ///    请求将全小队从 Boss 战斗房切至安全补给通行房（内置补给 NPC 与通往巴卡尔正殿等方向的跨格传送门）。
        /// 2) 兼容非房间坐标（如大地图格子号 1..54）同步回退逻辑。
        /// </summary>
        public async ValueTask<RouteResult> HandleDungeonSyncAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadDungeonOrCombatSync(packet.Body);

            // 优先路径：当前处于巴卡尔副本内，且 (Param0, Param1) 命中本副本合法房间坐标（如门将/三龙通关后切至 (0,0) 安全通行房）
            var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
            if (currentRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition: { Id: var curDungeonId } curDef }
                && _dungeonsById.ContainsKey(curDungeonId)
                && req.Param0 <= byte.MaxValue
                && req.Param1 <= byte.MaxValue)
            {
                byte targetX = (byte)req.Param0;
                byte targetY = (byte)req.Param1;
                var targetRoom = curDef.Rooms.FirstOrDefault(r => r.X == targetX && r.Y == targetY);
                if (targetRoom is not null)
                {
                    bool isPalacePhase2Shift = curDungeonId == BakalPalaceDungeonId && targetX == 1 && targetY == 5;
                    bool isSafeSupplyRoomMove = !isPalacePhase2Shift && targetX == 0 && targetY == 0 && HasSafeHubRoomAtOrigin(curDungeonId);
                    bool senderAlreadyOnTarget = currentRun.Room is { X: var sx, Y: var sy } && sx == targetX && sy == targetY;
                    bool senderAlreadyVisitedTarget = currentRun.Visited.Contains((targetX, targetY));
                    bool hardOpening = false;

                    byte? selfRecipientSlot = null;
                    List<(Guid SessionId, byte? RecipientSlot)> samePartyPeers = [];
                    lock (_gate)
                    {
                        if (TryFindSessionRaidLocked(context.Session.Id, out var peekRaid)
                            && peekRaid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                            && peekRaid.FindMember(context.Session.Id) is { } peekMember)
                        {
                            selfRecipientSlot = ResolvePartyRecipientSlotLocked(peekRaid, peekMember);
                            // 仅给本次入场的成员发送开场条件，不能依赖 N27 重载前的副本变量。
                            hardOpening = isPalacePhase2Shift && curDef.IndividualMapMovement
                                && currentRun.Room is { X: 1, Y: 1 } && !senderAlreadyVisitedTarget
                                && peekRaid.IsHard && peekRaid.BakalPhase == 1
                                && peekRaid.Symbols.GetValueOrDefault(SymbolBakalPhase) == 0
                                && peekRaid.Symbols.GetValueOrDefault(SymbolSparazziCounterWeapon) >= 1;
                            samePartyPeers = peekRaid.Members
                                .Where(m => m.PartyIndex == peekMember.PartyIndex && m.SessionId != context.Session.Id)
                                .Select(m => (m.SessionId, ResolvePartyRecipientSlotLocked(peekRaid, m)))
                                .ToList();
                        }
                    }

                    var onlinePeers = new List<(RouteContext Peer, byte? Slot, LocalDungeonState Run, bool AlreadyOnTarget, bool AlreadyVisited)>(samePartyPeers.Count);
                    bool anyPeerNeedsMove = false;
                    for (int i = 0; i < samePartyPeers.Count; i++)
                    {
                        var (peerSessionId, peerSlot) = samePartyPeers[i];
                        var peer = context.OnlinePeer(peerSessionId);
                        if (peer is null || !peer.Session.Snapshot.Active)
                            continue;
                        var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                        if (peerRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var peerDgnId }
                            || peerDgnId != curDungeonId)
                        {
                            continue;
                        }
                        bool peerAlreadyOnTarget = peerRun.Room is { X: var px, Y: var py } && px == targetX && py == targetY;
                        bool peerAlreadyVisited = peerRun.Visited.Contains((targetX, targetY));
                        if (!peerAlreadyOnTarget)
                            anyPeerNeedsMove = true;
                        onlinePeers.Add((peer, peerSlot, peerRun, peerAlreadyOnTarget, peerAlreadyVisited));
                    }

                    if (!senderAlreadyOnTarget || (curDef.IndividualMapMovement && anyPeerNeedsMove))
                    {
                        // 组队时必须清除上一阶段的遮屏和相机对象，不能把客户端再次请求切图当作恢复条件。
                        if (isPalacePhase2Shift && onlinePeers.Count > 0)
                        {
                            var phase2DirectMove = await TryDirectMovePartyToPalacePhase2Async(
                                packet, context, currentRun, req, targetRoom.MapId, onlinePeers, hardOpening, token);
                            return phase2DirectMove ?? new("Client110BakalPhase2MoveRejected", "Party direct entry unavailable");
                        }

                        if (!isPalacePhase2Shift
                            && !IsCorridorDungeon(curDungeonId)
                            && (currentRun.DungeonCleared || currentRun.ClearedRooms.Contains((curDef.BossX, curDef.BossY))))
                        {
                            await CommitObservedDungeonClearAsync(context, currentRun, curDungeonId, packet.Sequence, token);
                        }

                        List<(Guid SessionId, uint RemainingPotionCount)> supplyRoomPotions = [];
                        lock (_gate)
                        {
                            if (TryFindSessionRaidLocked(context.Session.Id, out var activeRaid)
                                && activeRaid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                                && activeRaid.FindMember(context.Session.Id) is { } selfMember)
                            {
                                if (isSafeSupplyRoomMove)
                                {
                                    if (TryGetMemberParty(activeRaid, selfMember, out var supplyParty))
                                        supplyParty.TryEnsureGuaranteeReviveCoins(activeRaid.IsHard, _options.GuaranteePartyCoinCount);
                                    foreach (var pm in activeRaid.Members)
                                    {
                                        if (pm.PartyIndex == selfMember.PartyIndex && pm.RemainingPotionCount < _options.GuaranteePartyPotionCount)
                                        {
                                            pm.RemainingPotionCount = _options.GuaranteePartyPotionCount;
                                            supplyRoomPotions.Add((pm.SessionId, pm.RemainingPotionCount));
                                        }
                                    }
                                }
                            }
                        }

                        try
                        {
                            // DNF.exe 0x11fcf20 / 0x3fbf9e8->0x4a016c0 / 0x4a012dd..0x4a0132f / 0x3fc0735..0x3fc0917 / 0x4a01740 实证：
                            // 1) C2069 尾部 18B (ST_MOVE_MAP_OPTION) 与 N29 +13..+30 RoomExtension 逐字节同构，必须原样透传；
                            // 2) 非 [individual map movement] 副本（如门将切 (0,0)）：N29 尾字节写 0xFF（recipientSlot: null）即可全队迁房；
                            // 3) [individual map movement] 副本（如巴卡尔正殿 100003149 1->2 切 (1,5)、三龙/布洛娜切 (0,0)）：
                            //    CNRDMap::ChangeRoom(0x4a012dd) 在副本内会忽略 0xFF、只迁本机 1 人，导致双端互认为对方滞留 (1,1)，
                            //    引发 PhaseShiftCam(109105726) 锁死全局相机、PhaseShiftScreen(109105725) 黑屏遮蔽及 25s/31s 重复 C2069！
                            //    先发本机 N29 + N36，等本机 C37/C2072 后补发异人 N29(CreateRoom=0)，避免覆盖淡出期间的建房状态。
                            byte[] c2069RoomExtension = req.ToRoomExtension18();
                            var movedEntries = new List<(RouteContext Context, Guid SessionId, byte? Slot, bool IsSender, LocalDungeonOutcome Outcome, bool AlreadyVisited)>(1 + onlinePeers.Count);
                            var stayEntries = new List<(RouteContext Context, Guid SessionId, bool IsSender)>(1 + onlinePeers.Count);

                            if (!senderAlreadyOnTarget)
                            {
                                var moveEffect = await context.Session.SubmitAsync(
                                    new LocalDungeonMoveCommand(targetX, targetY)
                                    {
                                        AllowBakalAfterMoveMap = true,
                                        PartyFollower = currentRun.Death is not null,
                                        Sequence = packet.Sequence
                                    },
                                    token);
                                if (moveEffect.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.RoomStarted } movedOutcome)
                                {
                                    movedEntries.Add((context, context.Session.Id, selfRecipientSlot, true, movedOutcome, senderAlreadyVisitedTarget));
                                }
                            }
                            else
                            {
                                stayEntries.Add((context, context.Session.Id, true));
                            }

                            int movedPeers = 0;
                            if (movedEntries.Count > 0 || senderAlreadyOnTarget)
                            {
                                for (int i = 0; i < onlinePeers.Count; i++)
                                {
                                    var (peer, peerSlot, peerRun, peerAlreadyOnTarget, peerAlreadyVisited) = onlinePeers[i];
                                    if (peerAlreadyOnTarget)
                                    {
                                        stayEntries.Add((peer, peer.Session.Id, false));
                                        continue;
                                    }
                                    try
                                    {
                                        var peerMove = await peer.Session.SubmitAsync(
                                            new LocalDungeonMoveCommand(targetX, targetY)
                                            {
                                                AllowBakalAfterMoveMap = true,
                                                PartyFollower = peerRun.Death is not null
                                            },
                                            token);
                                        if (peerMove.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.RoomStarted } peerMoved)
                                        {
                                            movedEntries.Add((peer, peer.Session.Id, peerSlot, false, peerMoved, peerAlreadyVisited));
                                            if (peer.TrySendBatch is not null)
                                                movedPeers++;
                                        }
                                    }
                                    catch (NotSupportedException) { }
                                    catch (InvalidDataException) { }
                                }
                            }

                            if (movedEntries.Count > 0)
                            {
                                var needsCreateBySession = new Dictionary<Guid, bool>(movedEntries.Count);
                                BakalPartyState? individualRoomParty = null;
                                bool senderQueueFailed = false;
                                byte[]? movedN2293 = null;
                                List<Guid> movedMembers = [];
                                Guid primaryRunId = movedEntries[0].Outcome.Run.RunId;

                                lock (_gate)
                                {
                                    if (TryFindSessionRaidLocked(context.Session.Id, out var movedRaid)
                                        && movedRaid.FindMember(context.Session.Id) is { } movedMember
                                        && TryGetMemberParty(movedRaid, movedMember, out var movedParty))
                                    {
                                        if (curDef.IndividualMapMovement)
                                            individualRoomParty = movedParty;
                                        if (movedParty.ActiveRunId != primaryRunId)
                                        {
                                            var initRoom = currentRun.Room is { } prevRoom ? ((byte X, byte Y)?)(prevRoom.X, prevRoom.Y) : null;
                                            movedParty.ResetCreatedRoomsForRun(
                                                primaryRunId,
                                                initRoom,
                                                movedRaid.GetPartyMembers(movedMember.PartyIndex).Select(m => m.SessionId));
                                        }
                                        else
                                        {
                                            movedParty.ActiveRunId = primaryRunId;
                                        }
                                        movedParty.RoomGeneration++;
                                        for (int i = 0; i < movedEntries.Count; i++)
                                        {
                                            var entry = movedEntries[i];
                                            if (individualRoomParty is null)
                                            {
                                                bool newlyCreated = movedParty.MarkRoomCreatedForSession(entry.SessionId, targetX, targetY);
                                                needsCreateBySession[entry.SessionId] = newlyCreated && !entry.AlreadyVisited;
                                            }
                                        }

                                        if (MapIdToLocationSlot.TryGetValue(targetRoom.MapId, out uint nextLoc))
                                            movedParty.CurrentLocation = nextLoc;
                                        movedN2293 = BuildPartyInfoN2293(movedRaid);
                                        movedMembers = movedRaid.Members.Select(m => m.SessionId).ToList();
                                    }
                                    else
                                    {
                                        for (int i = 0; i < movedEntries.Count; i++)
                                        {
                                            var entry = movedEntries[i];
                                            needsCreateBySession[entry.SessionId] = entry.Outcome.Run.CreateCurrentRoom && !entry.AlreadyVisited;
                                        }
                                    }
                                }

                                List<string>? palaceC2069StageDiag = curDungeonId == BakalPalaceDungeonId
                                    ? new List<string>(movedEntries.Count)
                                    : null;
                                for (int i = 0; i < movedEntries.Count; i++)
                                {
                                    var entry = movedEntries[i];
                                    if (!entry.IsSender && entry.Context.TrySendBatch is null)
                                        continue;

                                    ushort seq = entry.IsSender ? packet.Sequence : (ushort)0;
                                    if (hardOpening)
                                        await SendNoticeAsync(entry.Context, Client110BakalRaidPackets.SymbolsNoticeOpcode,
                                            seq, HardOpeningNotice(true), token);
                                    byte[][] deferredPeerFrames = BuildDeferredPeerSyncFrames();
                                    if (individualRoomParty is not null && entry.Context.TrySendBatch is not null)
                                    {
                                        var createFrames = await BuildMovedEntryFramesAsync(createRoom: true);
                                        var cachedFrames = await BuildMovedEntryFramesAsync(createRoom: false);
                                        bool usedCreateDiag = false;
                                        lock (_gate)
                                        {
                                            if (OwnsBakalIndividualRoomMoveLocked(entry.Context, individualRoomParty, entry.Outcome.Run))
                                            {
                                                usedCreateDiag = !IsBakalRoomPublishedLocked(individualRoomParty, entry.SessionId, targetX, targetY);
                                                if (TryQueueBakalIndividualRoomLocked(entry.Context, individualRoomParty,
                                                    entry.Outcome.Run.RunId, targetX, targetY, createFrames, cachedFrames))
                                                {
                                                    if (deferredPeerFrames.Length > 0)
                                                        individualRoomParty.PendingPeerMovesBySession[entry.SessionId] =
                                                            new(entry.Outcome.Run.RunId, targetX, targetY, deferredPeerFrames);
                                                    else
                                                        individualRoomParty.PendingPeerMovesBySession.Remove(entry.SessionId);
                                                }
                                                else
                                                {
                                                    senderQueueFailed |= entry.IsSender;
                                                }
                                            }
                                        }
                                        palaceC2069StageDiag?.Add(
                                            $"slot={entry.Slot},stage1={FormatWireFramesDiag(usedCreateDiag ? createFrames : cachedFrames)},stage2={FormatWireFramesDiag(deferredPeerFrames)}");
                                    }
                                    else
                                    {
                                        bool createRoom = needsCreateBySession.GetValueOrDefault(entry.SessionId, entry.Outcome.Run.CreateCurrentRoom);
                                        if (individualRoomParty is not null)
                                        {
                                            lock (_gate)
                                                createRoom = !IsBakalRoomPublishedLocked(individualRoomParty, entry.SessionId, targetX, targetY);
                                        }

                                        byte[][] frames = await BuildMovedEntryFramesAsync(createRoom);
                                        if (entry.IsSender)
                                        {
                                            foreach (byte[] frame in frames)
                                                await context.SendAsync(frame, token);
                                            if (individualRoomParty is not null)
                                            {
                                                lock (_gate)
                                                {
                                                    if (OwnsBakalIndividualRoomMoveLocked(entry.Context, individualRoomParty, entry.Outcome.Run))
                                                    {
                                                        individualRoomParty.MarkRoomCreatedForSession(entry.SessionId, targetX, targetY);
                                                        if (deferredPeerFrames.Length > 0)
                                                            individualRoomParty.PendingPeerMovesBySession[entry.SessionId] =
                                                                new(entry.Outcome.Run.RunId, targetX, targetY, deferredPeerFrames);
                                                        else
                                                            individualRoomParty.PendingPeerMovesBySession.Remove(entry.SessionId);
                                                    }
                                                }
                                            }
                                        }
                                        else if (frames.Length > 0)
                                        {
                                            entry.Context.TrySendBatchChunked(frames, () => entry.Context.Session.Snapshot.Active);
                                            if (individualRoomParty is not null)
                                            {
                                                lock (_gate)
                                                {
                                                    if (OwnsBakalIndividualRoomMoveLocked(entry.Context, individualRoomParty, entry.Outcome.Run))
                                                    {
                                                        if (deferredPeerFrames.Length > 0)
                                                            individualRoomParty.PendingPeerMovesBySession[entry.SessionId] =
                                                                new(entry.Outcome.Run.RunId, targetX, targetY, deferredPeerFrames);
                                                        else
                                                            individualRoomParty.PendingPeerMovesBySession.Remove(entry.SessionId);
                                                    }
                                                }
                                            }
                                        }
                                        palaceC2069StageDiag?.Add(
                                            $"slot={entry.Slot},stage1={FormatWireFramesDiag(frames)},stage2={FormatWireFramesDiag(deferredPeerFrames)}");
                                    }

                                    byte[][] BuildDeferredPeerSyncFrames()
                                    {
                                        if (!curDef.IndividualMapMovement)
                                            return [];
                                        var peerFrames = new List<byte[]>(movedEntries.Count);
                                        foreach (var other in movedEntries)
                                        {
                                            if (other.SessionId == entry.SessionId || other.Slot is not ({ } peerSlot and <= 3))
                                                continue;
                                            byte[] peerN29Body = Client110DungeonPackets.RoomStateSharedN29(
                                                Client110DungeonModule.BuildRoomWireRun(entry.Outcome.Run, createRoomOverride: false),
                                                peerSlot, c2069RoomExtension);
                                            peerFrames.Add(EncodeNotice(29, 0, peerN29Body));
                                        }
                                        if (peerFrames.Count > 0)
                                            peerFrames.Add(EncodeNotice(30, 0, new byte[5]));
                                        return peerFrames.ToArray();
                                    }

                                    async ValueTask<byte[][]> BuildMovedEntryFramesAsync(bool createRoom)
                                    {
                                        var frames = new List<byte[]>(4);
                                        // 独立切房副本（DNF.exe 0x3fbfd87 / 0x3fc0735 / 0x588e162 / 0x589754a）：
                                        // 阶段 1 仅先发本机 N29(selfSlot, CreateRoom=createRoom, ext=18B) + N36，与单人建房字节级一致；
                                        // 同批异人 N29(peerSlot, CreateRoom=0) 延后至本机 C37/C2072 加载完成后再补发。
                                        // C2069 uses the same room projection without the C45 acknowledgement.
                                        var captureCtx = Client110DungeonModule.WithBridgeFlag(entry.Context) with
                                        {
                                            SendAsync = (frame, _) =>
                                            {
                                                var decoded = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient);
                                                if (!(decoded.Class == 1 && decoded.Opcode == 45))
                                                    frames.Add(frame);
                                                return ValueTask.CompletedTask;
                                            }
                                        };
                                        byte? selfTargetSlot = curDef.IndividualMapMovement && entry.Slot is { } ownSlot and <= 3
                                            ? ownSlot
                                            : null;
                                        await Client110DungeonModule.SendRoomAsync(entry.Outcome, captureCtx, seq, token,
                                            recipientSlot: selfTargetSlot, roomExtension: c2069RoomExtension, createRoomOverride: createRoom);
                                        return frames.ToArray();
                                    }
                                }

                                // Already-present peers receive the newly moved members without being moved again.
                                if (curDef.IndividualMapMovement && stayEntries.Count > 0)
                                {
                                    foreach (var stay in stayEntries)
                                    {
                                        if (!stay.IsSender && stay.Context.TrySendBatch is null)
                                            continue;
                                        ushort staySeq = stay.IsSender ? packet.Sequence : (ushort)0;
                                        var movers = movedEntries.Where(moved => moved.SessionId != stay.SessionId
                                            && moved.Slot is <= 3).ToArray();
                                        if (movers.Length == 0)
                                            continue;
                                        byte[][] cachedFrames = BuildStayFrames(createRoom: false);
                                        if (individualRoomParty is not null && stay.Context.TrySendBatch is not null)
                                        {
                                            byte[][] createFrames = BuildStayFrames(createRoom: true);
                                            lock (_gate)
                                            {
                                                if (OwnsBakalIndividualRoomMoveLocked(stay.Context, individualRoomParty, movers[0].Outcome.Run)
                                                    && !TryQueueBakalIndividualRoomLocked(stay.Context, individualRoomParty,
                                                        primaryRunId, targetX, targetY, createFrames, cachedFrames))
                                                    senderQueueFailed |= stay.IsSender;
                                            }
                                        }
                                        else if (stay.IsSender)
                                        {
                                            foreach (byte[] frame in cachedFrames)
                                                await context.SendAsync(frame, token);
                                        }
                                        else
                                        {
                                            stay.Context.TrySendBatchChunked(cachedFrames, () => stay.Context.Session.Snapshot.Active);
                                        }

                                        byte[][] BuildStayFrames(bool createRoom)
                                        {
                                            var frames = new List<byte[]>(movers.Length + 1);
                                            foreach (var moved in movers)
                                            {
                                                byte[] syncN29 = Client110DungeonPackets.RoomStateSharedN29(
                                                    Client110DungeonModule.BuildRoomWireRun(moved.Outcome.Run, createRoomOverride: createRoom),
                                                    moved.Slot!.Value, c2069RoomExtension);
                                                frames.Add(EncodeNotice(29, staySeq, syncN29));
                                                createRoom = false;
                                            }
                                            frames.Add(EncodeNotice(30, staySeq, new byte[5]));
                                            return frames.ToArray();
                                        }
                                    }
                                }

                                if (senderQueueFailed)
                                    throw new IOException("Bakal after-move room projection could not be queued.");

                                byte[]? phase2N570 = null;
                                List<Guid> phase2BroadcastMembers = [];
                                bool phase2Pending = false;
                                int diagPartySize = 1;
                                byte[]? diagActiveSlots = null;
                                uint phase2TimeoutWireRaidId = 0;
                                byte phase2TimeoutPartyIndex = 0;
                                CancellationTokenSource? phase2TimeoutCts = null;
                                if (isPalacePhase2Shift)
                                {
                                    lock (_gate)
                                    {
                                        if (TryFindSessionRaidLocked(context.Session.Id, out var phaseRaid)
                                            && phaseRaid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                                            && phaseRaid.FindMember(context.Session.Id) is { } phaseMember
                                            && TryGetMemberParty(phaseRaid, phaseMember, out var phaseParty)
                                            && OwnsBakalIndividualRoomMoveLocked(context, phaseParty, movedEntries[0].Outcome.Run))
                                        {
                                            var pMembers = phaseRaid.GetPartyMembers(phaseMember.PartyIndex);
                                            diagPartySize = Math.Max(1, pMembers.Count);
                                            diagActiveSlots = pMembers.Select(m => m.PartySlot).ToArray();
                                            if (phaseRaid.BakalPhase < 2
                                                || phaseRaid.Symbols.GetValueOrDefault(SymbolBakalPhase) == 0u)
                                            {
                                                phaseRaid.BakalPhase = 2;
                                                // N570 的 Symbol 230 上升沿会立刻触发 Bakal_2phz.avi。
                                                // 延后至本小队所有迁入 (1,5) 的在线成员完成 FadeOut/CreateRoom 并上报 C37/C2072（或 3 秒超时兜底）后再广播。
                                                phaseParty.ClearPendingPhase2Publish();
                                                phaseParty.PendingPhase2PublishRunId = primaryRunId;
                                                for (int i = 0; i < movedEntries.Count; i++)
                                                    phaseParty.PendingPhase2ExpectedSessions.Add(movedEntries[i].SessionId);
                                                for (int i = 0; i < stayEntries.Count; i++)
                                                    phaseParty.PendingPhase2ExpectedSessions.Add(stayEntries[i].SessionId);
                                                phase2TimeoutCts = new CancellationTokenSource();
                                                phaseParty.PendingPhase2TimeoutCts = phase2TimeoutCts;
                                                phase2TimeoutWireRaidId = phaseRaid.WireRaidId;
                                                phase2TimeoutPartyIndex = phaseMember.PartyIndex;
                                                phase2Pending = true;
                                            }
                                        }
                                    }
                                    if (phase2TimeoutCts is not null)
                                    {
                                        SchedulePendingPhase2Timeout(
                                            context, phase2TimeoutWireRaidId, phase2TimeoutPartyIndex, primaryRunId, phase2TimeoutCts);
                                    }
                                }
                                else
                                {
                                    lock (_gate)
                                    {
                                        if (TryFindSessionRaidLocked(context.Session.Id, out var diagRaid)
                                            && diagRaid.FindMember(context.Session.Id) is { } diagMember)
                                        {
                                            var pMembers = diagRaid.GetPartyMembers(diagMember.PartyIndex);
                                            diagPartySize = Math.Max(1, pMembers.Count);
                                            diagActiveSlots = pMembers.Select(m => m.PartySlot).ToArray();
                                        }
                                    }
                                }

                                if (phase2N570 is not null)
                                {
                                    await SendNoticeAsync(context, Client110BakalRaidPackets.SymbolsNoticeOpcode, packet.Sequence, phase2N570, token);
                                    BroadcastNoticeToMembers(context, phase2BroadcastMembers, Client110BakalRaidPackets.SymbolsNoticeOpcode, phase2N570);
                                }

                                if (movedN2293 is not null)
                                {
                                    await SendNoticeAsync(context, Client110BakalRaidPackets.PartyInfoNoticeOpcode, packet.Sequence, movedN2293, token);
                                    BroadcastNoticeToMembers(context, movedMembers, Client110BakalRaidPackets.PartyInfoNoticeOpcode, movedN2293);
                                }
                                if (supplyRoomPotions.Count > 0)
                                    await SyncPartyPotionCountsAsync(context, packet.Sequence, supplyRoomPotions, token);

                                string moveDiag = FormatRunActorDiag(movedEntries[0].Outcome.Run, diagPartySize, activePartySlots: diagActiveSlots);
                                string p1Diag = FormatRunActorDiag(currentRun, diagPartySize, activePartySlots: diagActiveSlots);
                                if (palaceC2069StageDiag is { Count: > 0 })
                                {
                                    await context.RecordResultAsync("Client110BakalPalaceDiag",
                                        $"stage=C2069Dispatched; run={primaryRunId:N}; hardOpening={hardOpening}; from=({currentRun.Room?.X ?? 255},{currentRun.Room?.Y ?? 255}); to=({targetX},{targetY}); ext18={Convert.ToHexString(c2069RoomExtension)}{p1Diag}{moveDiag}; entries=[{string.Join(" || ", palaceC2069StageDiag)}]");
                                }
                                await context.RecordResultAsync("Client110BakalAfterMoveMap",
                                    $"dgn={curDungeonId}; target=({targetX},{targetY}); slot={selfRecipientSlot}; peers={movedPeers}; phase2={isPalacePhase2Shift}; phase2Pending={phase2Pending}; phase2Published={phase2N570 is not null}; indiv={curDef.IndividualMapMovement}{moveDiag}");
                                return new("Client110BakalAfterMoveMap", $"dgn={curDungeonId}; target=({targetX},{targetY}); peers={movedPeers}");
                            }
                        }
                        catch (NotSupportedException)
                        {
                            // 纯协议单测未挂载 LocalDungeonExecutor 时落入下方大地图同步回退
                        }
                    }
                    else if (isPalacePhase2Shift)
                    {
                        return new("Client110BakalAfterMoveMap", $"dgn={curDungeonId}; target=({targetX},{targetY}); duplicate=true");
                    }
                }
            }

            byte[]? n2293 = null;
            byte[]? n2294 = null;
            List<Guid> memberSessions = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote)
                {
                    var member = raid.FindMember(context.Session.Id);
                    if (TryGetMemberParty(raid, member, out var party))
                    {
                        uint mappedLocation = ResolveLocationFromSyncParam(req.Param0);
                        if (mappedLocation is >= Client110BakalRaidPackets.MapLocationMin and <= Client110BakalRaidPackets.MapLocationMax)
                        {
                            party.CurrentLocation = mappedLocation;
                            n2293 = BuildPartyInfoN2293(raid);
                            if (raid.MonstersByLocation.TryGetValue(mappedLocation, out var mon))
                                n2294 = Client110BakalRaidPackets.BakalMonsterInfoN2294([mon.ToView()]);
                            memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                        }
                    }
                }
            }

            if (n2293 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.PartyInfoNoticeOpcode, packet.Sequence, n2293, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.PartyInfoNoticeOpcode, n2293);
            }
            if (n2294 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.MonsterInfoNoticeOpcode, packet.Sequence, n2294, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.MonsterInfoNoticeOpcode, n2294);
            }

            return new("Client110BakalDungeonSynced", $"p0={req.Param0}; p1={req.Param1}");
        }

        private async ValueTask MirrorMonsterDeathToPartyPeersAsync(
            WirePacket packet,
            RouteContext context,
            LocalDungeonState? beforeRun,
            RouteResult innerResult,
            CancellationToken token)
        {
            if (innerResult.Outcome is not ("LocalDungeonCombatAccepted" or "LocalDungeonCombatReplay"))
                return;

            var afterRun = context.Session.Snapshot.Get<LocalDungeonState>();
            uint dungeonId = afterRun?.Definition?.Id ?? beforeRun?.Definition?.Id ?? 0u;
            if (!_dungeonsById.ContainsKey(dungeonId))
                return;

            var peerSessionIds = GetActivePartyPeerSessionIds(context.Session.Id);
            if (peerSessionIds.Count == 0)
                return;

            uint actorKey;
            ImmutableArray<byte> canonicalBody;
            try
            {
                var report = Client110DungeonPackets.ReadMonsterDeath(packet.Body);
                if (report.ActorKey == 0)
                    return;
                actorKey = report.ActorKey;
                if (!report.OpaqueTrailer.IsEmpty)
                {
                    canonicalBody = report.CompleteBody;
                }
                else
                {
                    byte[] extended = new byte[report.CompleteBody.Length + 4];
                    report.CompleteBody.CopyTo(extended);
                    canonicalBody = extended.ToImmutableArray();
                }
            }
            catch
            {
                return;
            }

            var currentRoom = afterRun?.Room ?? beforeRun?.Room;
            for (int i = 0; i < peerSessionIds.Count; i++)
            {
                var peer = context.OnlinePeer(peerSessionIds[i]);
                if (peer is null || !peer.Session.Snapshot.Active)
                    continue;
                var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                if (peerRun is not { Definition.Id: var peerDgn } || peerDgn != dungeonId)
                    continue;
                if (peerRun.Phase == LocalDungeonPhase.Idle)
                    continue;
                if (currentRoom is not null && peerRun.Room is { } peerRoom
                    && (peerRoom.X != currentRoom.X || peerRoom.Y != currentRoom.Y))
                    continue;
                if (actorKey <= ushort.MaxValue && peerRun.DeadActors.Contains((ushort)actorKey))
                    continue;

                if (TryGetSelectedCharacter(peer) is not { } peerChar)
                    continue;

                try
                {
                    if (peerRun.Phase == LocalDungeonPhase.Loading)
                        await peer.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                    byte[] peerBody = canonicalBody.ToArray();
                    if (peerBody.Length >= 6)
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(peerBody.AsSpan(4, 2), peerChar.Id);
                    var effect = await peer.Session.SubmitAsync(
                        new LocalDungeonDeathCommand(actorKey, peerChar.Id, peerBody.ToImmutableArray()),
                        token);
                    if (effect.Outcome is LocalDungeonCombatOutcome peerCombat
                        && peerCombat.Result is LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay
                        && peer.TrySendBatch is not null)
                    {
                        var peerNotices = new List<byte[]>(2);
                        bool widePassive = peerCombat.Actor == 0 || LocalDungeonCombatRules.IsWidePassiveWire(peerCombat);
                        if (!widePassive && actorKey <= ushort.MaxValue)
                        {
                            peerNotices.Add(EncodeNotice(
                                38,
                                0,
                                Client110DungeonPackets.DropsN38((ushort)actorKey, [], peerChar.Id)));
                        }
                        if (peerCombat.DungeonClearCommitted)
                        {
                            if (actorKey <= ushort.MaxValue && peerRun.RunId == afterRun?.RunId
                                && peerRun.Room?.MapId == currentRoom?.MapId)
                                peerNotices.AddRange(BuildDragonLadyCleanupNotices(peerRun, peerCombat.Run, (ushort)actorKey, 0));
                            if (!Client110DungeonModule.SuppressDungeonClearNoticeN31(peerCombat.Run.Definition?.Id))
                                peerNotices.Add(EncodeNotice(31, 0, Client110DungeonPackets.DungeonClearedNoticeN31()));
                        }
                        if (peerNotices.Count > 0)
                            peer.TrySendBatchChunked(peerNotices, () => peer.Session.Snapshot.Active);
                    }
                }
                catch
                {
                    // 单名队员镜像失败绝不中断主战局
                }
            }
        }
    }
}
