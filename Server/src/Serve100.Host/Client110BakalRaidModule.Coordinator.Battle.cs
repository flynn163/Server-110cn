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
        public async ValueTask<RouteResult> HandleRequestRaidInfoAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadRequestRaidInfo(packet.Body);
            if (req.Mode == 1)
                await CaptureRecruitmentPreviewAsync(context, req.RaidId, token);
            else
                lock (_gate) _recruitmentPreviews.Remove(context.Session);
            await context.RecordResultAsync("Client110RaidInfoObserved", $"mode={req.Mode}; raidId={req.RaidId}");
            return new("Client110RaidInfoObserved", $"mode={req.Mode}; raidId={req.RaidId}");
        }

        private static bool IsExclusiveBakalDungeon(uint dungeonId)
            => dungeonId is >= 100003149u and <= 100003159u;

        private static bool IsCorridorDungeon(uint dungeonId)
            => dungeonId is >= 100003160u and <= 100003164u;

        private static bool IsDragonLadyDungeon(uint dungeonId)
            => dungeonId is 100003153u or 100003155u or 100003159u;

        private static bool IsGatekeeperDungeon(uint dungeonId)
            => dungeonId is 100003154u or 100003156u or 100003157u or 100003158u;

        private static bool IsDragonLordDungeon(uint dungeonId)
            => dungeonId is 100003150u or 100003151u or 100003152u;

        // 4 守门将(3154/3156/3157/3158)与 3 条龙(3150/3151/3152)在 PVF 中：
        // (0,0) 为击破后的安全补给通行房（内置补给 NPC 与跨格传送门），[LOCATION SPECIFIC XY] 为 Boss 战斗房；
        // 巴卡尔正殿(100003149)的 (0,0) 无意义，其入口为 (1,5)/(1,1)。
        private static bool HasSafeHubRoomAtOrigin(uint dungeonId)
            => IsGatekeeperDungeon(dungeonId) || IsDragonLordDungeon(dungeonId);

        private static bool IsSpecificEntryCoreBakalDungeon(uint dungeonId)
            => dungeonId is 100003149u or 100003150u or 100003151u or 100003152u
                or 100003154u or 100003156u or 100003157u or 100003158u;

        private static bool IsCoreBakalBossDefeatedLocked(BakalRaidInstance raid, uint dungeonId)
        {
            if (IsGatekeeperDungeon(dungeonId))
            {
                if (raid.PendingMiniBossRespawns.ContainsKey(dungeonId) || raid.ClearedDungeons.Contains(dungeonId))
                    return true;
                if (TryGetExistSymbolByDungeon(dungeonId, out uint existSym)
                    && raid.Symbols.TryGetValue(existSym, out uint existVal)
                    && existVal == 0u)
                {
                    return true;
                }
                return false;
            }
            if (IsDragonLordDungeon(dungeonId))
                return raid.ClearedDungeons.Contains(dungeonId);
            return false;
        }

        private static readonly (uint DungeonId, uint LocationId, uint AwakenSymbol)[] ThreeDragons =
        [
            (100003151u, 12u, SymbolSparazziAwaken), // 邪龙
            (100003150u, 26u, SymbolSkasaAwaken),    // 冰龙
            (100003152u, 40u, SymbolHismaAwaken)     // 狂龙
        ];

        private static readonly uint[] RevivalWaitSeconds = [15u, 30u, 45u, 60u];

        private const long LastBlowTimeoutSeconds = 180L;
        private static readonly (byte X, byte Y) LastBlowPresentationRoom = (1, 0);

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

        private static bool TryGetMemberParty(BakalRaidInstance raid, BakalMemberRecord? member, out BakalPartyState party)
        {
            if (member is { PartyIndex: >= 1 and <= 3 } && member.PartyIndex - 1 < raid.Parties.Length)
            {
                party = raid.Parties[member.PartyIndex - 1];
                return true;
            }
            party = null!;
            return false;
        }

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

        private static RouteContext? ResolveOnlineMemberContext(RouteContext anchor, Guid sessionId)
            => sessionId == anchor.Session.Id ? anchor : anchor.OnlinePeer(sessionId);

        private bool IsSlotOccupiedByActivePartyLocked(
            BakalRaidInstance raid,
            uint slot,
            Func<Guid, RouteContext?>? resolveMember = null)
        {
            if (HasPendingInvaderRoomLocked(raid, slot))
                return true;

            for (int i = 0; i < raid.Parties.Length; i++)
            {
                var party = raid.Parties[i];
                if (party.ActiveDungeonId != 0u && party.CurrentLocation == slot)
                    return true;
            }
            if (resolveMember is not null)
            {
                for (int i = 0; i < raid.Members.Count; i++)
                {
                    var peer = resolveMember(raid.Members[i].SessionId);
                    if (peer is null || !peer.Session.Snapshot.Active)
                        continue;
                    var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                    if (peerRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Room.MapId: var roomMapId }
                        && MapIdToLocationSlot.TryGetValue(roomMapId, out uint peerSlot)
                        && peerSlot == slot)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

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

        private static byte? ResolvePartyRecipientSlotLocked(BakalRaidInstance raid, BakalMemberRecord member)
        {
            if (member.PartyIndex is < 1 or > 3)
                return null;
            // 巴卡尔开团时会通过 N9 为 1~4 人有效分队统一建队（g_Party != null），
            // 因此即便是 1 人小队也必须写实际物理槽位，避免 N29 尾字节 0xFF 导致 0x49fbda0 拒发 C45。
            return member.PartySlot <= 3 ? member.PartySlot : null;
        }

        public async ValueTask<RouteResult> HandleDirectMoveAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadDungeonDirectMove(packet.Body);
            if (req.DungeonId <= 0 || req.Difficulty > 4)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2061DirectMoveRejected(1), token);
                return new("Client110BakalDirectMoveRejected", $"dungeonId={req.DungeonId}; diff={req.Difficulty}");
            }

            uint targetDungeonId = (uint)req.DungeonId;
            if (_options.EndRaidOnPalaceClear && targetDungeonId == BakalFinalStrikeDungeonId)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2061DirectMoveRejected(1), token);
                return new("Client110BakalDirectMoveRejected", $"dungeonId={targetDungeonId}; last blow disabled");
            }

            byte difficulty = (byte)req.Difficulty;
            (byte X, byte Y)? startRoomOverride = req.StartRoomX is >= 0 and <= byte.MaxValue
                && req.StartRoomY is >= 0 and <= byte.MaxValue
                ? ((byte)req.StartRoomX, (byte)req.StartRoomY)
                : null;
            if (targetDungeonId == BakalFinalStrikeDungeonId)
                startRoomOverride = LastBlowPresentationRoom;
            bool allowUnreachableStartRoom = false;

            bool isBakalTarget = _dungeonsById.ContainsKey(targetDungeonId);
            using var reservation = isBakalTarget ? new BakalDirectMoveReservation(this, context.Session.Id, targetDungeonId) : null;
            BakalPartyProjectionSnapshot? partySnap = null;
            List<(Guid SessionId, byte PartySlot)> followerPartySessions = [];
            byte leaderPartySlot = 0;
            ImmutableDictionary<uint, ImmutableArray<LocalDungeonMonster>>? extraInvadersByMapId = null;
            ImmutableDictionary<(byte X, byte Y), uint>? roomMapIdOverrides = null;
            uint? replaceBossCode = null;
            if (isBakalTarget)
            {
                bool runningInRaid = false;
                bool isPartyLeader = true;
                bool occupiedByOtherParty = false;
                bool campTeleportCooling = false;
                uint retreatPenaltyRemain = 0u;
                uint palaceCooldownRemain = 0u;
                long nowUtcMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
                long nowUnixSec = nowUtcMs / 1000L;
                lock (_gate)
                {
                    if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                        && raid.StateRaw == RaidStateRunning
                        && raid.FindMember(context.Session.Id) is { } member
                        && TryGetMemberParty(raid, member, out var party))
                    {
                        runningInRaid = true;
                        bool targetBossDefeated = HasSafeHubRoomAtOrigin(targetDungeonId)
                            && IsCoreBakalBossDefeatedLocked(raid, targetDungeonId);
                        if (targetBossDefeated)
                        {
                            // 门将 870s 复活冷却期或三龙已击破期间：直接进入 (0,0) 安全补给通行房（无 Boss，跨格传送门全开）
                            startRoomOverride = ((byte)0, (byte)0);
                            allowUnreachableStartRoom = true;
                        }
                        else if (startRoomOverride is { X: 0, Y: 0 } && IsSpecificEntryCoreBakalDungeon(targetDungeonId))
                        {
                            // Boss 存活时若收到 (0,0)，回退交由引擎选择可达 Boss 战斗入口；走廊图 100003160..3164 保留合法 (0,0)
                            startRoomOverride = null;
                        }

                        var partyMembers = raid.GetPartyMembers(member.PartyIndex);
                        if (partyMembers.Count > 1 && !raid.IsPartyLeader(member))
                        {
                            isPartyLeader = false;
                        }
                        else
                        {
                            campTeleportCooling = party.CampRetreatInProgress;
                            // C2073 切营地后短窗口竞态保护：仅当存在同队其他在线队员且刚执行过营地传送时防止覆盖黑屏
                            if (partyMembers.Count > 1
                                && _options.CampTeleportMoveCooldownMs > 0u
                                && party.LastCampTeleportUtcMs > 0
                                && nowUtcMs - party.LastCampTeleportUtcMs < _options.CampTeleportMoveCooldownMs)
                            {
                                bool anyFollowerOnline = partyMembers.Any(pm =>
                                    pm.SessionId != context.Session.Id
                                    && context.OnlinePeer(pm.SessionId) is { } peer
                                    && peer.Session.Snapshot.Active);
                                if (anyFollowerOnline)
                                    campTeleportCooling = true;
                            }

                            // 巴卡尔撤退/死亡回城复活等待惩罚冷却校验（bakal.etc [REVIVAL TIME] 15/30/45/60s -> N578 Status.Raw7C）
                            if (!campTeleportCooling && targetDungeonId != BakalFinalStrikeDungeonId)
                            {
                                for (int i = 0; i < partyMembers.Count; i++)
                                {
                                    long readyAt = partyMembers[i].RevivalPenaltyAvailableUnixSec;
                                    if (readyAt > nowUnixSec)
                                    {
                                        uint remain = (uint)(readyAt - nowUnixSec);
                                        if (remain > retreatPenaltyRemain)
                                            retreatPenaltyRemain = remain;
                                    }
                                }
                            }

                            // 巴卡尔正殿再入场冷却校验（[MEMBER RETRY TIME]：普通 300s / 困难 480s）
                            if (!campTeleportCooling && retreatPenaltyRemain == 0u && targetDungeonId == BakalPalaceDungeonId)
                            {
                                for (int i = 0; i < partyMembers.Count; i++)
                                {
                                    long readyAt = partyMembers[i].PalaceRetryAvailableUnixSec;
                                    if (readyAt > nowUnixSec)
                                    {
                                        uint remain = (uint)(readyAt - nowUnixSec);
                                        if (remain > palaceCooldownRemain)
                                            palaceCooldownRemain = remain;
                                    }
                                }
                            }

                            // 国服 bakal.etc [PARTY MAX] 1：核心 Boss 存活作战期间同一时间仅允许 1 支队伍作战；
                            // 门将/三龙已击破进入 (0,0) 安全通行房期间允许多队自由路过补给与过门进正殿。
                            bool exclusive = !targetBossDefeated && IsExclusiveBakalDungeon(targetDungeonId);
                            if (!campTeleportCooling && retreatPenaltyRemain == 0u && palaceCooldownRemain == 0u)
                                occupiedByOtherParty = DirectMovePendingLocked(raid, party, targetDungeonId, exclusive);
                            if (!campTeleportCooling && retreatPenaltyRemain == 0u && palaceCooldownRemain == 0u && !occupiedByOtherParty && exclusive)
                            {
                                foreach (var otherParty in raid.Parties)
                                {
                                    if (otherParty.PartyIndex == member.PartyIndex || otherParty.ActiveDungeonId != targetDungeonId)
                                        continue;
                                    if (otherParty.CampRetreatInProgress)
                                    {
                                        occupiedByOtherParty = true;
                                        break;
                                    }
                                    var otherMembers = raid.GetPartyMembers(otherParty.PartyIndex);
                                    bool anyStillActive = otherMembers.Any(om =>
                                    {
                                        var peer = om.SessionId == context.Session.Id ? context : context.OnlinePeer(om.SessionId);
                                        if (peer is null || !peer.Session.Snapshot.Active)
                                            return false;
                                        var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                                        // 纯协议单测未挂载 LocalDungeonState 时，只要对方在线且 ActiveDungeonId 仍指向目标即视为占用
                                        return peerRun is null || peerRun.Phase != LocalDungeonPhase.Idle;
                                    });
                                    if (anyStillActive)
                                    {
                                        occupiedByOtherParty = true;
                                        break;
                                    }
                                    otherParty.ActiveDungeonId = 0;
                                }
                            }

                            if (!campTeleportCooling && retreatPenaltyRemain == 0u && palaceCooldownRemain == 0u && !occupiedByOtherParty)
                            {
                                partySnap = CapturePartyProjectionLocked(raid, member.PartyIndex)!;
                                reservation!.ReserveLocked(raid, party, partySnap, exclusive, targetBossDefeated);
                                leaderPartySlot = member.PartySlot;
                                extraInvadersByMapId = BuildActiveInvaderExtraMonstersByMapIdLocked(raid);
                                if (targetDungeonId == BakalPalaceDungeonId)
                                {
                                    allowUnreachableStartRoom = true;
                                    if (raid.BakalPhase >= 2)
                                    {
                                        // 2 阶段：直接从下半区 (1,5) 室王座进入对战 109014483
                                        startRoomOverride = ((byte)1, (byte)5);
                                        replaceBossCode = BakalPalacePhase2MonsterCode;
                                        if (raid.Symbols.GetValueOrDefault(SymbolBakalPhase) == 0u)
                                            raid.Symbols[SymbolBakalPhase] = 1u;
                                    }
                                    else
                                    {
                                        // 1 阶段：对齐 100003149_bakal.dgn [start map] 1 1 1 5，一律直接落入中心王座 (1,1)。
                                        // 首次进正殿(!PalaceEnteredOnce) 替换使用 100007529.map（内置 109105654 王座登场演出 -> Frame 21 原地相变切 100007434.map）；
                                        // 109014482 控权已强制对齐队长且首房 N29 尾字节为 0xFF，由队长侧稳定驱动演出并同步全队；非首次直接落 100007434.map。
                                        startRoomOverride = ((byte)1, (byte)1);
                                        if (!raid.PalaceEnteredOnce)
                                        {
                                            roomMapIdOverrides = ImmutableDictionary.CreateRange(
                                            [
                                                KeyValuePair.Create(((byte)1, (byte)1), BakalPalaceFirstEnterMapId)
                                            ]);
                                        }
                                    }
                                }
                                else if (targetDungeonId == BakalIceDragonDungeonId && !targetBossDefeated)
                                {
                                    // 冰龙的彻寒堂 (100003150)：100003150_icedragon.dgn [warp map condition] 原生允许 -1,-1 -> (1,1)，
                                    // 冰龙存活时全队一步直达冰龙真身 Boss 房 (1,1) (100007440)，避免落入 (0,1) 空前室后因个人独立过图将队友滞留前室。
                                    startRoomOverride = ((byte)1, (byte)1);
                                    allowUnreachableStartRoom = true;
                                }
                                for (int i = 0; i < partyMembers.Count; i++)
                                {
                                    if (partyMembers[i].SessionId != context.Session.Id)
                                        followerPartySessions.Add((partyMembers[i].SessionId, partyMembers[i].PartySlot));
                                }
                            }
                        }
                    }
                }

                if (!runningInRaid)
                {
                    await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2061DirectMoveRejected(3), token);
                    return new("Client110BakalDirectMoveRejected", "Not in an active running Bakal raid");
                }

                if (!isPartyLeader)
                {
                    await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2061DirectMoveRejected(5), token);
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement("仅小队长可带领小队进入作战区域。"), token);
                    return new("Client110BakalDirectMoveRejected", "Only party leader may lead direct move");
                }

                if (campTeleportCooling)
                {
                    await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2061DirectMoveRejected(8), token);
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement("小队正在切换营地，请稍候再进入。"), token);
                    return new("Client110BakalDirectMoveRejected", "Party camp teleport cooldown active");
                }

                if (retreatPenaltyRemain > 0u)
                {
                    await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2061DirectMoveRejected(10), token);
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement($"小队撤退/复活惩罚冷却中，剩余 {retreatPenaltyRemain} 秒。"), token);
                    return new("Client110BakalDirectMoveRejected", $"Retreat penalty cooldown remaining={retreatPenaltyRemain}s");
                }

                if (palaceCooldownRemain > 0u)
                {
                    await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2061DirectMoveRejected(9), token);
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement($"巴卡尔正殿再入场冷却中，剩余 {palaceCooldownRemain} 秒。"), token);
                    return new("Client110BakalDirectMoveRejected", $"Palace retry cooldown remaining={palaceCooldownRemain}s");
                }

                if (occupiedByOtherParty)
                {
                    await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2061DirectMoveRejected(7), token);
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement("该区域已有其他队伍正在作战。"), token);
                    return new("Client110BakalDirectMoveRejected", $"Target dungeon={targetDungeonId} occupied by another party");
                }

                // 进图前仅当分队尚未发布当前 P2P 端点签名时才下发 N11 -> N9 -> N11 -> N26；
                // 已在开团或编队完成握手时绝不重复下发，避免客户端在进图瞬间销毁重建 P2P 隧道导致前几秒严重卡顿。
                if (partySnap is not null && partySnap.Members.Length >= 2)
                {
                    bool p2pReady = await PublishPartyRosterAsync(
                        partySnap, context, onlinePeers: null, packet.Sequence, token,
                        requireP2pReadyForMulti: true, skipIfSignatureUnchanged: true);
                    if (!p2pReady)
                    {
                        reservation!.Dispose();
                        await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2061DirectMoveRejected(6), token);
                        await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement("分队成员的组队连接尚未就绪，请稍后再进入副本。"), token);
                        return new("Client110BakalDirectMoveRejected", "Subparty P2P endpoints not ready");
                    }
                }
            }

            // Phase 1 全员预检与状态归一化（在队长提交进图前统一完成）：
            // 1) 解除残留的城镇恢复屏障（LocalTownRecovery）；
            // 2) 复位上次异常残留的 DungeonPhase.Selecting，避免成员卡死在 Selecting 无法切图/进图；
            // 3) 若成员在营地/大厅遗留阵亡 Hp==0（如上一局倒地后断线），自动回满城镇血量，彻底避免 EnterCommand 因 Hp==0 拒掉跟随者。
            await NormalizeMemberBeforeDirectMoveAsync(context, packet.Sequence, token, "C2061 LeaderPrecheck");
            if (isBakalTarget && followerPartySessions.Count > 0)
            {
                for (int i = 0; i < followerPartySessions.Count; i++)
                {
                    var peer = context.OnlinePeer(followerPartySessions[i].SessionId);
                    if (peer is null || !peer.Session.Snapshot.Active)
                        continue;
                    await NormalizeMemberBeforeDirectMoveAsync(peer, sequence: 0, token, "C2061 FollowerPrecheck");
                }
            }

            // 若玩家在上一张巴卡尔副本内已击破领主、直接走出口跨格门切下一张图，先幂等提交上一张图的节点击破与增益发放
            var beforeRun = context.Session.Snapshot.Get<LocalDungeonState>();
            bool isBakalKeepStateTarget = isBakalTarget && targetDungeonId != BakalFinalStrikeDungeonId;
            bool leaderInBakalDungeon = beforeRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var curDungeonId }
                && _dungeonsById.ContainsKey(curDungeonId);
            byte leaderDirectMoveKeepStateMask = isBakalKeepStateTarget && leaderInBakalDungeon
                ? Client110DungeonPackets.DirectMoveKeepAllStateMask
                : (byte)0;
            if (beforeRun is { DungeonCleared: true, Definition.Id: var prevDungeonId }
                && _dungeonsById.ContainsKey(prevDungeonId))
            {
                await CommitObservedDungeonClearAsync(context, beforeRun, prevDungeonId, packet.Sequence, token);
            }

            if (reservation is not null && !reservation.CanEnter())
                return await RejectChangedDirectMoveAsync(context, packet, token);

            LocalDungeonOutcome? enterOutcome = null;
            bool executorUnsupported = false;
            try
            {
                var selectEffect = await context.Session.SubmitAsync(
                    new LocalDungeonSelectCommand(targetDungeonId) { DirectMoveReplaceActive = true },
                    token);
                if (selectEffect.Outcome is LocalDungeonOutcome
                    {
                        Result: LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged
                    })
                {
                    if (reservation is not null && !reservation.CanEnter())
                    {
                        await RollBackUnpublishedDirectMoveAsync(context, run: null);
                        return await RejectChangedDirectMoveAsync(context, packet, token);
                    }
                    token.ThrowIfCancellationRequested();
                    // DNF.exe 0x471f5a0 -> 0x45d1720 固定返回常量 8：怪物控权按 abs(ActorId) % 8 计算；
                    // 命中在线物理槽位直接归该成员，否则按空槽序号对在线人数取模。
                    // 多人组队统一以模数 8 对齐至队长物理槽位 (leader.PartySlot)，确保 1~4 人及任意稀疏槽位下 100% 命中队长。
                    int alignModulus = isBakalTarget && partySnap is { Members.Length: >= 2 }
                        ? ClientActorControlHostModulus
                        : 1;
                    var alignLeader = partySnap?.Members.FirstOrDefault(m => m.PartySlot == partySnap.LeaderSlot)
                        ?? (partySnap is { Members.Length: > 0 } ? partySnap.Members[0] : null);
                    int alignLeaderSlot = alignModulus > 1 && alignLeader is not null
                        ? alignLeader.PartySlot % ClientActorControlHostModulus
                        : 0;
                    // 等待会话确认入场提交结果，避免路由取消先于底层提交并提前解除团本预留。
                    var enterEffect = await context.Session.SubmitAsync(
                        new LocalDungeonEnterCommand(targetDungeonId, NormalOptions: true, QuestHint: 0)
                        {
                            Difficulty = difficulty,
                            DirectMoveReplaceActive = true,
                            StartRoomOverride = startRoomOverride,
                            AllowUnreachableStartRoom = allowUnreachableStartRoom,
                            ExtraMonstersByMapId = extraInvadersByMapId,
                            RoomMapIdOverrides = roomMapIdOverrides,
                            ReplaceBossCode = replaceBossCode,
                            ActorFirstAlignModulus = alignModulus,
                            ActorFirstAlignRemainder = alignLeaderSlot
                        },
                        reservation is null ? token : CancellationToken.None);
                    if (enterEffect.Outcome is LocalDungeonOutcome
                        {
                            Result: LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed
                        } committed)
                    {
                        enterOutcome = committed;
                    }
                }
            }
            catch (NotSupportedException)
            {
                // 纯协议单测桩未挂载 LocalDungeonExecutor 时降级仅同步巴卡尔战况板状态
                executorUnsupported = isBakalTarget;
            }

            if (reservation is not null && token.IsCancellationRequested)
            {
                await RollBackUnpublishedDirectMoveAsync(context, enterOutcome?.Run);
                token.ThrowIfCancellationRequested();
            }

            if (enterOutcome is null && !executorUnsupported)
            {
                reservation?.Dispose();
                await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2061DirectMoveRejected(4), token);
                return new("Client110BakalDirectMoveRejected", $"Admission rejected for dungeon={targetDungeonId}");
            }

            // 收集本次同进的在线小队全员（用于多人 N2 Mode0/PeerMode1 与 N3 State 投影）
            var onlinePartyMembers = new List<(RouteContext Context, LocalCharacter Character)>(followerPartySessions.Count + 1);
            if (TryGetSelectedCharacter(context) is { } leaderChar)
                onlinePartyMembers.Add((context, leaderChar));
            for (int i = 0; i < followerPartySessions.Count; i++)
            {
                var peer = context.OnlinePeer(followerPartySessions[i].SessionId);
                if (peer is null || !peer.Session.Snapshot.Active || TryGetSelectedCharacter(peer) is not { } peerChar)
                    continue;
                onlinePartyMembers.Add((peer, peerChar));
            }
            bool multiPartyEntry = followerPartySessions.Count > 0 && onlinePartyMembers.Count >= 2;
            bool inRaidParty = partySnap is { Members.Length: >= 1 };
            // DNF.exe 0x3fc0513 -> 0x46c02c7..0x46c02e1 实证：
            // 首房加载态（IsStageState(3)）调 CreateRoom(..., targetPlayer = r15)；若 N29 尾字节为 0..3，
            // r15 != NULL 会在 [individual map movement] 首房建房时跳过其他队友注册；
            // 首房加载统一写 0xFF（null）才能一次性将全队加入首房，副本运行态切房（C45/C2069）再按需写 0..3。
            byte? leaderRecipientSlot = null;

            if (reservation is not null && !reservation.TryCommit(
                    context, enterOutcome?.Run, onlinePartyMembers.Select(member => member.Context.Session.Id)))
            {
                if (enterOutcome is not null)
                    await RollBackUnpublishedDirectMoveAsync(context, enterOutcome.Run);
                return await RejectChangedDirectMoveAsync(context, packet, token);
            }

            // 严格顺序：ACK 2061 ([1] 释放客户端 5000ms 防抖锁) -> [N26 Host] -> N27(激活加载器场景) -> SendEntryCoreAsync(自己) -> [多人: 队友 N2 Mode0 + N2 PeerMode1 + 全员 N3 State] -> 同小队队员同步进图 -> 巴卡尔大地图联动广播
            await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2061DirectMoveAccepted(), token);

            if (reservation is not null && !reservation.IsCommittedPartyCurrent())
                return new("Client110BakalDirectMoveAccepted", "Raid or subparty changed after dungeon admission");

            // 仅当实际落入首房与客户端 C2061 请求房间完全一致（未触发死房规避/冰龙直达/正殿强制改房）时，
            // 将门对象传入的目标落地像素坐标 (SpawnPixelX/Y, WidthX/Y) 打包进首房 N29 RoomExtension，
            // 供 DNF.exe 0x49f6eb9..0x49f6f44 精确落位至对应门前（而非退回目标房默认出生点）。
            byte[] entryRoomExtension = enterOutcome?.Run.Room is { } actualStartRoom
                && actualStartRoom.X == req.StartRoomX
                && actualStartRoom.Y == req.StartRoomY
                ? Client110DungeonPackets.BuildRoomExtensionForSpawn(
                    req.SpawnPixelX, req.SpawnPixelY, req.SpawnParamA, req.SpawnParamB)
                : [];

            if (enterOutcome is not null)
            {
                var ctx110 = Client110DungeonModule.WithBridgeFlag(context);
                // 对齐 DNF.exe 与军团多人同屏已验证帧序（Client110LegionPreBakalModule.cs L1072-1100）：
                // 仅在从营地/大厅首次进图（!leaderInBakalDungeon）时发送队友 N2 Mode0 + N2 PeerMode1（创建 CDungeonCharacter / 绑定 P2PSyncMgr）；
                // 已在巴卡尔副本内无缝跨图（leaderInBakalDungeon == true）时绝不重发 N2 Mode0/PeerMode1，避免切图瞬间重建 P2P 通道导致黑屏或闪退。
                if (multiPartyEntry)
                {
                    if (!leaderInBakalDungeon)
                    {
                        for (int i = 0; i < onlinePartyMembers.Count; i++)
                        {
                            var (peerCtx, peerChar) = onlinePartyMembers[i];
                            if (peerCtx.Session == context.Session)
                                continue;
                            var peerView = LocalEntryModule.View(peerChar);
                            await SendNoticeAsync(
                                ctx110,
                                LocalEntryPackets.RosterOpcode,
                                packet.Sequence,
                                LocalActorProjection.Client110Mode0(ctx110, peerCtx.Session.Snapshot, peerView),
                                token);
                            await SendNoticeAsync(
                                ctx110,
                                LocalEntryPackets.RosterOpcode,
                                packet.Sequence,
                                LocalActorProjection.Client110PeerMode1(ctx110, peerCtx.Session.Snapshot, peerCtx.Session.Id, peerView),
                                token);
                        }
                    }
                    for (int i = 0; i < onlinePartyMembers.Count; i++)
                    {
                        await SendNoticeAsync(
                            ctx110,
                            3,
                            packet.Sequence,
                            LocalDungeonPackets.State(onlinePartyMembers[i].Character.Id),
                            token);
                    }
                }
                if (inRaidParty)
                    await SendNoticeAsync(ctx110, 26, packet.Sequence, LocalPartyP2pPackets.Host(partySnap!.LeaderSlot), token);
                await SendNoticeAsync(ctx110, 27, packet.Sequence, Client110DungeonPackets.DirectMoveN27(leaderDirectMoveKeepStateMask), token);
                await Client110DungeonModule.SendEntryCoreAsync(
                    enterOutcome,
                    ctx110,
                    packet.Sequence,
                    acknowledgeEntry: false,
                    token,
                    recipientSlot: leaderRecipientSlot,
                    roomExtension: entryRoomExtension);
                if (multiPartyEntry)
                {
                    for (int i = 0; i < onlinePartyMembers.Count; i++)
                    {
                        await SendNoticeAsync(
                            ctx110,
                            3,
                            packet.Sequence,
                            LocalDungeonPackets.State(onlinePartyMembers[i].Character.Id),
                            token);
                    }
                }
            }

            // 同小队其余在线队员同步拉入同一张巴卡尔副本，共享同一 RunId/Seed/ActorFirst 与攻城怪注入表，保证 2~4 人小队共进同一局
            if (isBakalTarget && followerPartySessions.Count > 0)
            {
                byte hostSlot = partySnap?.LeaderSlot ?? 0;
                LocalDungeonPlanningIdentity? sharedIdentity = enterOutcome?.Run is { } leaderRun
                    ? new LocalDungeonPlanningIdentity(leaderRun.RunId, leaderRun.Seed, leaderRun.ActorFirst, leaderRun.StartedAtTimestamp)
                    : null;
                for (int i = 0; i < followerPartySessions.Count; i++)
                {
                    if (!reservation!.IsCommittedPartyCurrent())
                        break;

                    var (followerSessionId, followerPartySlot) = followerPartySessions[i];
                    var peer = context.OnlinePeer(followerSessionId);
                    if (peer is null || !peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                        continue;

                    byte? peerRecipientSlot = null;
                    await DirectMoveFollowerIntoDungeonAsync(
                        context,
                        peer,
                        targetDungeonId,
                        difficulty,
                        startRoomOverride,
                        allowUnreachableStartRoom,
                        hostSlot,
                        peerRecipientSlot,
                        sharedIdentity,
                        extraInvadersByMapId,
                        roomMapIdOverrides,
                        replaceBossCode,
                        multiPartyEntry ? onlinePartyMembers : null,
                        isBakalKeepStateTarget,
                        token,
                        reservation,
                        entryRoomExtension);
                }
            }

            if (isBakalTarget)
                await PublishBakalDungeonEnteredAsync(targetDungeonId, packet.Sequence, context, token, reservation);

            byte[]? activeSlotsDiag = partySnap?.Members.Select(m => m.PartySlot).ToArray();
            string diagSuffix = FormatRunActorDiag(enterOutcome?.Run, partySnap?.Members.Length ?? 1, n29Tail: 0xFF, activeSlotsDiag);
            await context.RecordResultAsync("Client110BakalDirectMoveAccepted",
                $"dungeon={targetDungeonId}; diff={difficulty}; room=({req.StartRoomX},{req.StartRoomY}); followers={followerPartySessions.Count}{diagSuffix}");
            return new("Client110BakalDirectMoveAccepted", $"dungeon={targetDungeonId}; room=({req.StartRoomX},{req.StartRoomY})");
        }

        private static async ValueTask NormalizeMemberBeforeDirectMoveAsync(
            RouteContext memberCtx,
            ushort sequence,
            CancellationToken token,
            string triggerLabel)
        {
            var captured = new List<byte[]>();
            var sinkCtx = sequence == 0 && memberCtx.TrySendBatch is not null
                ? Client110DungeonModule.WithBridgeFlag(memberCtx) with
                {
                    SendAsync = (frame, _) =>
                    {
                        captured.Add(frame);
                        return ValueTask.CompletedTask;
                    }
                }
                : memberCtx;

            try
            {
                await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
                    sinkCtx, sequence, quests: null, token, triggerLabel: triggerLabel);

                if (memberCtx.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Selecting })
                {
                    await memberCtx.Session.SubmitAsync(new LocalDungeonSelectionReturnCommand(), token);
                    await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
                        sinkCtx, sequence, quests: null, token, triggerLabel: triggerLabel + ":ResetSelecting");
                }

                var selected = TryGetSelectedCharacter(memberCtx);
                var currentRun = memberCtx.Session.Snapshot.Get<LocalDungeonState>();
                if (selected is { Gameplay.Initialized: true, Gameplay.Progression.Hp: 0 }
                    && currentRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                {
                    await memberCtx.Session.SubmitAsync(new LocalRestoreTownVitalsCommand(), token);
                }
            }
            catch (NotSupportedException)
            {
                // 纯协议单测桩未挂载 LocalRevival/LocalDungeon 执行器时安全忽略
            }

            if (captured.Count > 0 && memberCtx.TrySendBatch is not null)
                memberCtx.TrySendBatchChunked(captured, () => memberCtx.Session.Snapshot.Active);
        }

        private async ValueTask DirectMoveFollowerIntoDungeonAsync(
            RouteContext leaderContext,
            RouteContext peer,
            uint targetDungeonId,
            byte difficulty,
            (byte X, byte Y)? startRoomOverride,
            bool allowUnreachableStartRoom,
            byte hostSlot,
            byte? peerRecipientSlot,
            LocalDungeonPlanningIdentity? sharedIdentity,
            ImmutableDictionary<uint, ImmutableArray<LocalDungeonMonster>>? extraInvadersByMapId,
            ImmutableDictionary<(byte X, byte Y), uint>? roomMapIdOverrides,
            uint? replaceBossCode,
            IReadOnlyList<(RouteContext Context, LocalCharacter Character)>? onlinePartyMembers,
            bool isBakalKeepStateTarget,
            CancellationToken token,
            BakalDirectMoveReservation? reservation = null,
            ReadOnlyMemory<byte> entryRoomExtension = default)
        {
            var captured = new List<byte[]>();
            var captureCtx = Client110DungeonModule.WithBridgeFlag(peer) with
            {
                SendAsync = (frame, _) =>
                {
                    captured.Add(frame);
                    return ValueTask.CompletedTask;
                }
            };

            // 若队员仍滞留于旧副本 Loading 态，切新副本前优雅收敛提交 LocalDungeonLoadedCommand，防止状态机重叠黑屏
            var priorRun = peer.Session.Snapshot.Get<LocalDungeonState>();
            bool peerInBakalDungeon = priorRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var peerPrevDungeonId }
                && _dungeonsById.ContainsKey(peerPrevDungeonId);
            byte peerDirectMoveKeepStateMask = isBakalKeepStateTarget && peerInBakalDungeon
                ? Client110DungeonPackets.DirectMoveKeepAllStateMask
                : (byte)0;
            if (priorRun is { Phase: LocalDungeonPhase.Loading })
            {
                try
                {
                    await peer.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                }
                catch
                {
                    // 收敛旧加载态失败时忽略，继续尝试安全切图
                }
            }

            if (isBakalKeepStateTarget
                && peerInBakalDungeon
                && TryGetSelectedCharacter(peer) is { Gameplay.Initialized: true, Gameplay.Progression.Hp: 0 })
            {
                try
                {
                    await peer.Session.SubmitAsync(new LocalRestoreTownVitalsCommand(), token);
                    peerDirectMoveKeepStateMask = (byte)(Client110DungeonPackets.DirectMoveKeepAllStateMask & ~0x02);
                }
                catch (NotSupportedException)
                {
                }
            }

            await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
                captureCtx, sequence: 0, quests: null, token, triggerLabel: "C2061 FollowerDirectMove");

            if (reservation is not null && !reservation.IsCommittedPartyCurrent())
                return;

            LocalDungeonOutcome? peerOutcome = null;
            bool selectSucceeded = false;
            string? rejectReason = null;
            try
            {
                var selectEffect = await peer.Session.SubmitAsync(
                    new LocalDungeonSelectCommand(targetDungeonId) { DirectMoveReplaceActive = true },
                    token);
                if (selectEffect.Outcome is LocalDungeonOutcome
                    {
                        Result: LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged
                    })
                {
                    selectSucceeded = true;
                    if (reservation is not null && !reservation.IsCommittedPartyCurrent())
                    {
                        await RollBackUnpublishedDirectMoveAsync(peer, run: null);
                        return;
                    }
                    token.ThrowIfCancellationRequested();
                    var enterEffect = await peer.Session.SubmitAsync(
                        new LocalDungeonEnterCommand(targetDungeonId, NormalOptions: true, QuestHint: 0)
                        {
                            Difficulty = difficulty,
                            DirectMoveReplaceActive = true,
                            StartRoomOverride = startRoomOverride,
                            AllowUnreachableStartRoom = allowUnreachableStartRoom,
                            SharedIdentity = sharedIdentity,
                            ExtraMonstersByMapId = extraInvadersByMapId,
                            RoomMapIdOverrides = roomMapIdOverrides,
                            ReplaceBossCode = replaceBossCode
                        },
                        reservation is null ? token : CancellationToken.None);
                    if (enterEffect.Outcome is LocalDungeonOutcome
                        {
                            Result: LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed
                        } committed)
                    {
                        peerOutcome = committed;
                    }
                    else if (enterEffect.Outcome is LocalDungeonOutcome rejectedEnter)
                    {
                        rejectReason = rejectedEnter.Reason ?? rejectedEnter.Result.ToString();
                    }
                }
                else if (selectEffect.Outcome is LocalDungeonOutcome rejectedSelect)
                {
                    rejectReason = rejectedSelect.Reason ?? rejectedSelect.Result.ToString();
                }
            }
            catch (NotSupportedException)
            {
                return;
            }

            if (reservation is not null && (token.IsCancellationRequested || !reservation.IsCommittedPartyCurrent()))
            {
                if (selectSucceeded)
                    await RollBackUnpublishedDirectMoveAsync(peer, peerOutcome?.Run);
                token.ThrowIfCancellationRequested();
                return;
            }

            if (peerOutcome is null)
            {
                // 严禁把跟随者遗留在 DungeonPhase.Selecting 僵尸态（会导致后续 C36 全报 InvalidPhase）
                if (selectSucceeded && peer.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Selecting })
                {
                    try
                    {
                        await peer.Session.SubmitAsync(new LocalDungeonSelectionReturnCommand(), token);
                        await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
                            captureCtx, sequence: 0, quests: null, token, triggerLabel: "C2061 FollowerRollbackSelecting");
                    }
                    catch
                    {
                        // 回滚尽力执行
                    }
                }
                string peerName = TryGetSelectedCharacter(peer)?.Name ?? peer.Session.Id.ToString("N")[..8];
                string detail = $"peer={peerName}; dungeon={targetDungeonId}; reason={rejectReason ?? "unknown"}";
                await leaderContext.RecordResultAsync("Client110BakalFollowerDirectMoveFailed", detail);
                byte[] warnBody = LocalServerNoticePackets.Announcement($"队员「{peerName}」未能同步进入副本（{rejectReason ?? "状态不满足"}），已安全恢复至营地状态。");
                await SendNoticeAsync(leaderContext, LocalServerNoticePackets.Opcode, 0, warnBody, token);
                captured.Add(EncodeNotice(LocalServerNoticePackets.Opcode, 0, warnBody));
                if (captured.Count > 0)
                    peer.TrySendBatchChunked(captured, () => peer.Session.Snapshot.Active);
                return;
            }

            if (onlinePartyMembers is { Count: >= 2 })
            {
                // 已在巴卡尔副本内无缝跨图（peerInBakalDungeon == true）时跳过重复 N2 Mode0 / N2 PeerMode1，
                // 防止切图加载期间重置 P2PSyncMgr 通道引发双端互等黑屏或崩溃。
                if (!peerInBakalDungeon)
                {
                    for (int i = 0; i < onlinePartyMembers.Count; i++)
                    {
                        var (otherCtx, otherChar) = onlinePartyMembers[i];
                        if (otherCtx.Session == peer.Session)
                            continue;
                        var otherView = LocalEntryModule.View(otherChar);
                        captured.Add(EncodeNotice(
                            LocalEntryPackets.RosterOpcode,
                            0,
                            LocalActorProjection.Client110Mode0(captureCtx, otherCtx.Session.Snapshot, otherView)));
                        captured.Add(EncodeNotice(
                            LocalEntryPackets.RosterOpcode,
                            0,
                            LocalActorProjection.Client110PeerMode1(captureCtx, otherCtx.Session.Snapshot, otherCtx.Session.Id, otherView)));
                    }
                }
                for (int i = 0; i < onlinePartyMembers.Count; i++)
                {
                    captured.Add(EncodeNotice(3, 0, LocalDungeonPackets.State(onlinePartyMembers[i].Character.Id)));
                }
            }

            captured.Add(EncodeNotice(26, 0, LocalPartyP2pPackets.Host(hostSlot)));
            captured.Add(EncodeNotice(27, 0, Client110DungeonPackets.DirectMoveN27(peerDirectMoveKeepStateMask)));
            await Client110DungeonModule.SendEntryCoreAsync(
                peerOutcome,
                captureCtx,
                sequence: 0,
                acknowledgeEntry: false,
                token,
                recipientSlot: peerRecipientSlot,
                roomExtension: entryRoomExtension);

            if (onlinePartyMembers is { Count: >= 2 })
            {
                for (int i = 0; i < onlinePartyMembers.Count; i++)
                {
                    captured.Add(EncodeNotice(3, 0, LocalDungeonPackets.State(onlinePartyMembers[i].Character.Id)));
                }
            }

            if (captured.Count > 0)
                peer.TrySendBatchChunked(captured, () => peer.Session.Snapshot.Active);
        }

        /// <summary>
        /// 巴卡尔多人副本加载就绪双向 N3 State 同步：
        /// 无论成员通过 C2072 还是 C37 完成房间加载，均向自己补发同队在图队友 N3，
        /// 并向所有在线在图队友广播自身 N3，确保双端门检测不再因对方“未就绪”锁死过图。
        /// </summary>
        private async ValueTask SyncPartyMemberLoadedN3Async(RouteContext context, ushort sequence, CancellationToken token)
        {
            var selfChar = TryGetSelectedCharacter(context);
            if (selfChar is null)
                return;

            var peerIds = GetActivePartyPeerSessionIds(context.Session.Id);
            if (peerIds.Count > 0)
            {
                byte[] selfStateBody = LocalDungeonPackets.State(selfChar.Id);
                byte[] selfStateFrame = EncodeNotice(3, 0, selfStateBody);
                int syncedPeers = 0;

                for (int i = 0; i < peerIds.Count; i++)
                {
                    var peer = context.OnlinePeer(peerIds[i]);
                    if (peer is null || !peer.Session.Snapshot.Active)
                        continue;
                    var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                    if (peerRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                        && TryGetSelectedCharacter(peer) is { } peerChar)
                    {
                        await SendNoticeAsync(context, 3, sequence, LocalDungeonPackets.State(peerChar.Id), token);
                        if (peer.TrySendBatch is not null)
                            peer.TrySendBatchChunked([selfStateFrame], () => peer.Session.Snapshot.Active);
                        syncedPeers++;
                    }
                }

                if (syncedPeers > 0)
                {
                    var cur = context.Session.Snapshot.Get<LocalDungeonState>();
                    await context.RecordResultAsync("Client110BakalLoadedN3Synced",
                        $"ch={selfChar.Id}; dgn={cur?.Definition?.Id ?? 0}; room=({cur?.Room?.X ?? 0},{cur?.Room?.Y ?? 0}); peers={syncedPeers}");
                }
            }

            await FlushPendingIndividualPeerMovesAsync(context, token);
            await PublishPendingPhase2TransitionIfReadyAsync(context, sequence, token);
        }

        private const int ClientActorControlHostModulus = 8;

        internal static int ResolveClientControlHostSlot(int actorId, IReadOnlyList<byte>? activePartySlots)
        {
            int mod8 = Math.Abs(actorId) % ClientActorControlHostModulus;
            if (activePartySlots is not { Count: > 0 })
                return mod8;

            Span<byte> sorted = stackalloc byte[Math.Min(activePartySlots.Count, ClientActorControlHostModulus)];
            int uniqueCount = 0;
            for (int s = 0; s < ClientActorControlHostModulus; s++)
            {
                for (int i = 0; i < activePartySlots.Count; i++)
                {
                    if (activePartySlots[i] == s)
                    {
                        sorted[uniqueCount++] = (byte)s;
                        break;
                    }
                }
            }
            if (uniqueCount == 0)
                return mod8;

            for (int i = 0; i < uniqueCount; i++)
            {
                if (sorted[i] == mod8)
                    return mod8;
            }

            int emptyOrdinal = 0;
            for (int s = 0; s < mod8; s++)
            {
                bool occupied = false;
                for (int i = 0; i < uniqueCount; i++)
                {
                    if (sorted[i] == s)
                    {
                        occupied = true;
                        break;
                    }
                }
                if (!occupied)
                    emptyOrdinal++;
            }
            return sorted[emptyOrdinal % uniqueCount];
        }

        private static string FormatWireFramesDiag(IReadOnlyList<byte[]> frames)
        {
            if (frames.Count == 0)
                return "none";
            var parts = new string[frames.Count];
            for (int i = 0; i < frames.Count; i++)
            {
                try
                {
                    var pkt = PacketCodec.Decode(frames[i], TransportKind.Game, PacketDirection.ServerToClient);
                    parts[i] = $"{(pkt.Class == 1 ? "ACK" : "N")}{pkt.Opcode}(len={pkt.Body.Length},hex={Convert.ToHexString(pkt.Body)})";
                }
                catch
                {
                    parts[i] = $"RAW(len={frames[i].Length},hex={Convert.ToHexString(frames[i])})";
                }
            }
            return string.Join("|", parts);
        }

        private static string FormatRunActorDiag(
            LocalDungeonState? run,
            int partySize,
            byte? n29Tail = null,
            IReadOnlyList<byte>? activePartySlots = null)
        {
            if (run?.Definition is not { } def || run.Room is not { } room)
                return string.Empty;
            int effectiveParty = Math.Max(1, partySize);
            ushort actorBase = LocalDungeonNavigation.SceneActorBase(run);
            int bossIdx = -1;
            for (int i = 0; i < room.Monsters.Length; i++)
            {
                var m = room.Monsters[i];
                if (m.Type == 3 && m.BlocksRoom && !m.Dummy)
                {
                    bossIdx = i;
                    break;
                }
            }
            string slotsPart = activePartySlots is { Count: > 0 }
                ? $"; slots=[{string.Join(',', activePartySlots.OrderBy(s => s))}]"
                : string.Empty;
            string bossPart = string.Empty;
            if (bossIdx >= 0)
            {
                ushort bossActor = checked((ushort)(actorBase + bossIdx));
                int hostSlot = ResolveClientControlHostSlot(bossActor, activePartySlots);
                bossPart = $"; bossActor={bossActor}; mod8={bossActor % ClientActorControlHostModulus}; hostSlot={hostSlot}";
            }
            string tailPart = n29Tail is { } tail ? $"; n29Tail={tail}" : string.Empty;
            return $"; map={room.MapId}; actorFirst={run.ActorFirst}; partySize={effectiveParty}{slotsPart}{bossPart}{tailPart}";
        }

        /// <summary>
        /// 巴卡尔正殿转二阶段（C2069 -> (1,5)）延后过场发布：
        /// 等本小队所有共同迁入 (1,5) 的在线成员全部完成 FadeOut/CreateRoom 并上报 C37/C2072 进入 Ready（或 3 秒超时兜底）后，
        /// 再幂等广播 N570(Symbol 230 = 1) 与二阶段全团公告，避免过场视频抢跑慢端成员的房间加载。
        /// </summary>
        private async ValueTask PublishPendingPhase2TransitionIfReadyAsync(RouteContext context, ushort sequence, CancellationToken token)
        {
            var cur = context.Session.Snapshot.Get<LocalDungeonState>();
            if (cur is not { Phase: LocalDungeonPhase.Ready, Definition.Id: BakalPalaceDungeonId, Room: { X: 1, Y: 5 } })
                return;

            byte[]? phase2N570 = null;
            List<Guid> phase2BroadcastMembers = [];
            string? readyDiag = null;
            string? waitingDiag = null;
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { } member
                    && TryGetMemberParty(raid, member, out var party)
                    && party.PendingPhase2PublishRunId == cur.RunId)
                {
                    var partyMembers = raid.GetPartyMembers(member.PartyIndex);
                    var readySlots = new List<string>(partyMembers.Count);
                    var waitingSlots = new List<string>(partyMembers.Count);

                    for (int i = 0; i < partyMembers.Count; i++)
                    {
                        var pm = partyMembers[i];
                        if (party.PendingPhase2ExpectedSessions.Count > 0
                            && !party.PendingPhase2ExpectedSessions.Contains(pm.SessionId))
                        {
                            continue;
                        }

                        if (pm.SessionId == context.Session.Id)
                        {
                            readySlots.Add($"slot{pm.PartySlot}:ch{pm.CharacterId}");
                            continue;
                        }

                        var peer = context.OnlinePeer(pm.SessionId);
                        if (peer is null || !peer.Session.Snapshot.Active)
                            continue;

                        var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                        if (peerRun is null || peerRun.RunId != cur.RunId || peerRun.Phase == LocalDungeonPhase.Idle)
                            continue;

                        if (peerRun is { Phase: LocalDungeonPhase.Ready, Definition.Id: BakalPalaceDungeonId, Room: { X: 1, Y: 5 } })
                        {
                            readySlots.Add($"slot{pm.PartySlot}:ch{pm.CharacterId}");
                        }
                        else
                        {
                            waitingSlots.Add($"slot{pm.PartySlot}:ch{pm.CharacterId}({peerRun.Phase}@({peerRun.Room?.X ?? 255},{peerRun.Room?.Y ?? 255}))");
                        }
                    }

                    if (waitingSlots.Count == 0)
                    {
                        party.ClearPendingPhase2Publish();
                        raid.BakalPhase = 2;
                        readyDiag = string.Join(",", readySlots);
                        if (raid.Symbols.GetValueOrDefault(SymbolBakalPhase) == 0u)
                        {
                            raid.Symbols[SymbolBakalPhase] = 1u;
                            phase2N570 = BuildChangedSymbolsN570Locked(raid);
                            phase2BroadcastMembers = raid.Members.Select(m => m.SessionId).ToList();
                        }
                    }
                    else
                    {
                        waitingDiag = $"callerSlot={member.PartySlot}; ready=[{string.Join(",", readySlots)}]; waiting=[{string.Join(",", waitingSlots)}]";
                    }
                }
            }

            if (waitingDiag is not null)
            {
                await context.RecordResultAsync("Client110BakalPalaceDiag",
                    $"stage=Phase2WaitPeers; run={cur.RunId:N}; {waitingDiag}");
                return;
            }

            if (phase2N570 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.SymbolsNoticeOpcode, sequence, phase2N570, token);
                BroadcastNoticeToMembers(context, phase2BroadcastMembers, Client110BakalRaidPackets.SymbolsNoticeOpcode, phase2N570);
                await context.RecordResultAsync("Client110BakalPhase2Published",
                    $"run={cur.RunId:N}; room=(1,5); trigger=all_ready; ready=[{readyDiag}]; members={phase2BroadcastMembers.Count}; n570Hex={Convert.ToHexString(phase2N570)}");
            }
        }

        private void SchedulePendingPhase2Timeout(
            RouteContext anchorContext,
            uint wireRaidId,
            byte partyIndex,
            Guid expectedRunId,
            CancellationTokenSource delayCts)
        {
            var ct = delayCts.Token;
            uint timeoutMs = Math.Max(1u, _options.Phase2PublishTimeoutMs);
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(timeoutMs), _clock, ct).ConfigureAwait(false);
                    byte[]? phase2N570 = null;
                    List<Guid> memberIds = [];
                    string timedOutSummary = string.Empty;
                    RouteContext? recordAnchor = null;

                    lock (_gate)
                    {
                        if (_raidsByWireId.TryGetValue(wireRaidId, out var raid)
                            && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                            && partyIndex is >= 1 and <= 3)
                        {
                            var party = raid.Parties[partyIndex - 1];
                            if (party.PendingPhase2PublishRunId == expectedRunId
                                && ReferenceEquals(party.PendingPhase2TimeoutCts, delayCts))
                            {
                                var partyMembers = raid.GetPartyMembers(partyIndex);
                                var pendingDesc = new List<string>(partyMembers.Count);
                                for (int i = 0; i < partyMembers.Count; i++)
                                {
                                    var pm = partyMembers[i];
                                    var peer = ResolveOnlinePeer(anchorContext, null, pm.SessionId);
                                    var peerRun = peer?.Session.Snapshot.Get<LocalDungeonState>();
                                    if (peerRun is not { Phase: LocalDungeonPhase.Ready, Definition.Id: BakalPalaceDungeonId, Room: { X: 1, Y: 5 } })
                                        pendingDesc.Add($"slot{pm.PartySlot}:ch{pm.CharacterId}");
                                }
                                timedOutSummary = string.Join(",", pendingDesc);
                                party.ClearPendingPhase2Publish();
                                raid.BakalPhase = 2;
                                if (raid.Symbols.GetValueOrDefault(SymbolBakalPhase) == 0u)
                                {
                                    raid.Symbols[SymbolBakalPhase] = 1u;
                                    phase2N570 = BuildChangedSymbolsN570Locked(raid);
                                    memberIds = raid.Members.Select(m => m.SessionId).ToList();
                                }
                                recordAnchor = ResolveOnlinePeer(anchorContext, null, anchorContext.Session.Id);
                            }
                        }
                    }

                    if (phase2N570 is not null && memberIds.Count > 0)
                    {
                        byte[][] frames =
                        [
                            EncodeNotice(Client110BakalRaidPackets.SymbolsNoticeOpcode, 0, phase2N570)
                        ];
                        for (int i = 0; i < memberIds.Count; i++)
                        {
                            var peer = ResolveOnlinePeer(anchorContext, null, memberIds[i]);
                            if (peer is null || !peer.Session.Snapshot.Active)
                                continue;
                            recordAnchor ??= peer;
                            if (peer.TrySendBatch is not null)
                            {
                                peer.TrySendBatchChunked(frames, () => peer.Session.Snapshot.Active);
                            }
                            else
                            {
                                for (int f = 0; f < frames.Length; f++)
                                    await peer.SendAsync(frames[f], CancellationToken.None).ConfigureAwait(false);
                            }
                        }
                        if (recordAnchor is not null)
                        {
                            await recordAnchor.RecordResultAsync("Client110BakalPhase2Published",
                                $"run={expectedRunId:N}; room=(1,5); trigger=timeout_3s; timedOut=[{timedOutSummary}]; members={memberIds.Count}; n570Hex={Convert.ToHexString(phase2N570)}").ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch { }
            }, CancellationToken.None);
        }

        /// <summary>
        /// 独立切房副本（如巴卡尔正殿转二阶段 C2069）两阶段时序第二阶段：
        /// 本机完成 FadeOut + CreateRoom(isSelf=1) + ChangeMap 并上报 C37/C2072 后，
        /// 再补发同批队友 N29(peerSlot, CreateRoom=0, ext=18B) + N30，避免异人 N29 抢先建房或覆写 RoomInfo+0x48=0 导致黑屏死锁。
        /// </summary>
        private async ValueTask FlushPendingIndividualPeerMovesAsync(RouteContext context, CancellationToken token)
        {
            var cur = context.Session.Snapshot.Get<LocalDungeonState>();
            if (cur is not { Phase: LocalDungeonPhase.Ready, Room: { } room })
                return;

            byte[][]? pendingFrames = null;
            byte? selfSlotDiag = null;
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.FindMember(context.Session.Id) is { } member
                    && TryGetMemberParty(raid, member, out var party)
                    && party.PendingPeerMovesBySession.TryGetValue(context.Session.Id, out var pending))
                {
                    selfSlotDiag = member.PartySlot;
                    if (pending.RunId == cur.RunId && pending.TargetX == room.X && pending.TargetY == room.Y)
                    {
                        party.PendingPeerMovesBySession.Remove(context.Session.Id);
                        pendingFrames = pending.Frames;
                    }
                    else if (pending.RunId != cur.RunId)
                    {
                        party.PendingPeerMovesBySession.Remove(context.Session.Id);
                    }
                }
            }

            if (pendingFrames is { Length: > 0 })
            {
                for (int i = 0; i < pendingFrames.Length; i++)
                    await context.SendAsync(pendingFrames[i], token);
                if (cur.Definition?.Id == BakalPalaceDungeonId)
                {
                    await context.RecordResultAsync("Client110BakalPalaceDiag",
                        $"stage=FlushDeferredPeerMoves; run={cur.RunId:N}; room=({room.X},{room.Y}); slot={selfSlotDiag}; frames={FormatWireFramesDiag(pendingFrames)}");
                }
            }
        }

        public async ValueTask<RouteResult> HandleFinishLoadingAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110BakalRaidPackets.ReadBakalFinishLoading(packet.Body);

            // 若客户端在某分支仅发 C2072 而未发 C37（Phase 仍处于 Loading），幂等推进副本至 Ready 并补发就绪通知
            var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
            if (currentRun is { Phase: LocalDungeonPhase.Loading })
            {
                try
                {
                    var loadedEffect = await context.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                    if (loadedEffect.Outcome is LocalDungeonOutcome
                        {
                            Result: LocalDungeonStatus.Loaded,
                            Account.Selected: { } selected
                        })
                    {
                        var actor = LocalEntryModule.View(selected);
                        await SendNoticeAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(selected), token);
                        await SendNoticeAsync(context, 30, packet.Sequence, new byte[5], token);
                        await SendNoticeAsync(context, 120, packet.Sequence, LocalEntryPackets.TownScene(), token);
                        await SendNoticeAsync(context, 36, packet.Sequence, Client110EntryPackets.Fatigue(actor), token);
                        await SendNoticeAsync(context, 3, packet.Sequence, LocalDungeonPackets.State(actor.Id), token);
                    }
                }
                catch (NotSupportedException)
                {
                    // 协议单测桩安全跳过
                }
            }

            // 无论通过 C2072 还是此前 C37 进入 Ready，均向双方互发全队 N3 State，防止多人加载屏障互等卡死过门
            if (context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                await SyncPartyMemberLoadedN3Async(context, packet.Sequence, token);

            await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack2072FinishLoadingAccepted(), token);
            ObserveLastStrikeLoaded(context);

            byte[]? n2293 = null;
            byte[]? n2294 = null;
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote)
                {
                    n2293 = BuildPartyInfoN2293(raid);
                    if (TryGetMemberParty(raid, raid.FindMember(context.Session.Id), out var party))
                    {
                        uint loc = party.CurrentLocation;
                        if (raid.MonstersByLocation.TryGetValue(loc, out var mon))
                            n2294 = Client110BakalRaidPackets.BakalMonsterInfoN2294([mon.ToView()]);
                    }
                }
            }

            if (n2293 is not null)
                await SendNoticeAsync(context, Client110BakalRaidPackets.PartyInfoNoticeOpcode, packet.Sequence, n2293, token);
            if (n2294 is not null)
                await SendNoticeAsync(context, Client110BakalRaidPackets.MonsterInfoNoticeOpcode, packet.Sequence, n2294, token);

            // 非 Host 队友在 DNF.exe 0x1458e9770 分支不发送 C2072，队长加载完成时同步将 N2293/N2294 广播给同队在图队友
            if (n2293 is not null || n2294 is not null)
            {
                var samePartyPeers = GetActivePartyPeerSessionIds(context.Session.Id);
                for (int i = 0; i < samePartyPeers.Count; i++)
                {
                    var peer = context.OnlinePeer(samePartyPeers[i]);
                    if (peer is null || !peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                        continue;
                    var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                    if (peerRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                        continue;
                    var peerFrames = new List<byte[]>(2);
                    if (n2293 is not null)
                        peerFrames.Add(EncodeNotice(Client110BakalRaidPackets.PartyInfoNoticeOpcode, 0, n2293));
                    if (n2294 is not null)
                        peerFrames.Add(EncodeNotice(Client110BakalRaidPackets.MonsterInfoNoticeOpcode, 0, n2294));
                    if (peerFrames.Count > 0)
                        peer.TrySendBatchChunked(peerFrames, () => peer.Session.Snapshot.Active);
                }
            }

            return new("Client110BakalFinishLoadingAccepted");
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

                    byte? selfRecipientSlot = null;
                    List<(Guid SessionId, byte? RecipientSlot)> samePartyPeers = [];
                    lock (_gate)
                    {
                        if (TryFindSessionRaidLocked(context.Session.Id, out var peekRaid)
                            && peekRaid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                            && peekRaid.FindMember(context.Session.Id) is { } peekMember)
                        {
                            selfRecipientSlot = ResolvePartyRecipientSlotLocked(peekRaid, peekMember);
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
                        // 多人组队正殿 1->2 阶段 C2069(1,5)：
                        // 复用已实机验证的副本内 DirectMoveKeepAllStateMask(0x3F) 首房(1,5)全状态无缝重入，
                        // 彻底析构 (1,1) 残留的一阶段实体与 PhaseShiftScreen(109105725) 双端分裂状态，全队以 tail=0xFF 一步落入纯净 (1,5)。
                        if (isPalacePhase2Shift && onlinePeers.Count > 0)
                        {
                            var phase2DirectMove = await TryDirectMovePartyToPalacePhase2Async(
                                packet, context, currentRun, req, targetRoom.MapId, onlinePeers, token);
                            if (phase2DirectMove is not null)
                                return phase2DirectMove;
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
                            //    必须对每名待迁入成员先发所有同队异人 N29(recipientSlot=peerSlot, 18B ext，仅首帧按需 CreateRoom=1 立即同步建房并挂 250ms 队列)，
                            //    再发本机 N29(recipientSlot=selfSlot, 18B ext, CreateRoom=仅尚未建房时为1) + N36（由随后的 C37->N30 自然清零切房锁并淡入）。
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
                                        $"stage=C2069Dispatched; run={primaryRunId:N}; from=({currentRun.Room?.X ?? 255},{currentRun.Room?.Y ?? 255}); to=({targetX},{targetY}); ext18={Convert.ToHexString(c2069RoomExtension)}{p1Diag}{moveDiag}; entries=[{string.Join(" || ", palaceC2069StageDiag)}]");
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

        private async ValueTask<RouteResult?> TryDirectMovePartyToPalacePhase2Async(
            WirePacket packet,
            RouteContext context,
            LocalDungeonState currentRun,
            Client110BakalDungeonSyncRequest req,
            uint targetMapId,
            List<(RouteContext Peer, byte? Slot, LocalDungeonState Run, bool AlreadyOnTarget, bool AlreadyVisited)> onlinePeers,
            CancellationToken token)
        {
            BakalPartyProjectionSnapshot? partySnap = null;
            ImmutableDictionary<uint, ImmutableArray<LocalDungeonMonster>>? extraInvadersByMapId = null;
            byte? selfRecipientSlot = null;
            byte hostSlot = 0;
            int alignModulus = ClientActorControlHostModulus;
            int alignLeaderSlot = 0;

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    || raid.StateRaw is not (RaidStateRunning or RaidStateStandbyVote)
                    || raid.FindMember(context.Session.Id) is not { PartyIndex: >= 1 and <= 3 } selfMember
                    || !TryGetMemberParty(raid, selfMember, out _))
                {
                    return null;
                }

                selfRecipientSlot = ResolvePartyRecipientSlotLocked(raid, selfMember);
                partySnap = CapturePartyProjectionLocked(raid, selfMember.PartyIndex);
                extraInvadersByMapId = BuildActiveInvaderExtraMonstersByMapIdLocked(raid);
                if (partySnap is { Members.Length: > 0 })
                {
                    var alignLeader = partySnap.Members.FirstOrDefault(m => m.PartySlot == partySnap.LeaderSlot)
                        ?? partySnap.Members[0];
                    hostSlot = partySnap.LeaderSlot;
                    alignLeaderSlot = alignLeader.PartySlot % ClientActorControlHostModulus;
                }
            }

            if (partySnap is null)
                return null;

            byte curDifficulty = currentRun.Definition?.Difficulty ?? 0;
            byte senderKeepStateMask = Client110DungeonPackets.DirectMoveKeepAllStateMask;
            if (currentRun.Phase == LocalDungeonPhase.Loading)
            {
                try { await context.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token); }
                catch { }
            }
            if (TryGetSelectedCharacter(context) is { Gameplay.Initialized: true, Gameplay.Progression.Hp: 0 })
            {
                try
                {
                    await context.Session.SubmitAsync(new LocalRestoreTownVitalsCommand(), token);
                    senderKeepStateMask = (byte)(Client110DungeonPackets.DirectMoveKeepAllStateMask & ~0x02);
                }
                catch (NotSupportedException) { }
            }

            var ctx110 = Client110DungeonModule.WithBridgeFlag(context);
            await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
                ctx110, packet.Sequence, quests: null, token, triggerLabel: "C2069 PalacePhase2Leader");

            LocalDungeonOutcome? enterOutcome = null;
            try
            {
                var selectEffect = await context.Session.SubmitAsync(
                    new LocalDungeonSelectCommand(BakalPalaceDungeonId) { DirectMoveReplaceActive = true },
                    token);
                if (selectEffect.Outcome is LocalDungeonOutcome
                    {
                        Result: LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged
                    })
                {
                    var enterEffect = await context.Session.SubmitAsync(
                        new LocalDungeonEnterCommand(BakalPalaceDungeonId, NormalOptions: true, QuestHint: 0)
                        {
                            Difficulty = curDifficulty,
                            DirectMoveReplaceActive = true,
                            StartRoomOverride = ((byte)1, (byte)5),
                            AllowUnreachableStartRoom = true,
                            ExtraMonstersByMapId = extraInvadersByMapId,
                            ReplaceBossCode = BakalPalacePhase2MonsterCode,
                            ActorFirstAlignModulus = alignModulus,
                            ActorFirstAlignRemainder = alignLeaderSlot
                        },
                        token);
                    if (enterEffect.Outcome is LocalDungeonOutcome
                        {
                            Result: LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed
                        } committed)
                    {
                        enterOutcome = committed;
                    }
                }
            }
            catch (NotSupportedException)
            {
                return null;
            }

            if (enterOutcome is null)
            {
                if (context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Selecting })
                {
                    try { await context.Session.SubmitAsync(new LocalDungeonSelectionReturnCommand(), token); }
                    catch { }
                }
                return null;
            }

            byte[] entryRoomExtension = req.Arg3 > 0 || req.Arg4 > 0
                ? Client110DungeonPackets.BuildRoomExtensionForSpawn(req.Arg3, req.Arg4, req.Arg5, req.Arg6)
                : [];

            var onlinePartyMembers = new List<(RouteContext Context, LocalCharacter Character)>(1 + onlinePeers.Count);
            if (TryGetSelectedCharacter(context) is { } senderChar)
                onlinePartyMembers.Add((context, senderChar));
            for (int i = 0; i < onlinePeers.Count; i++)
            {
                var peer = onlinePeers[i].Peer;
                if (peer.Session.Snapshot.Active && TryGetSelectedCharacter(peer) is { } peerChar)
                    onlinePartyMembers.Add((peer, peerChar));
            }
            bool multiPartyEntry = onlinePartyMembers.Count >= 2;

            if (multiPartyEntry)
            {
                for (int i = 0; i < onlinePartyMembers.Count; i++)
                {
                    await SendNoticeAsync(
                        ctx110,
                        3,
                        packet.Sequence,
                        LocalDungeonPackets.State(onlinePartyMembers[i].Character.Id),
                        token);
                }
            }
            await SendNoticeAsync(ctx110, 26, packet.Sequence, LocalPartyP2pPackets.Host(hostSlot), token);
            await SendNoticeAsync(ctx110, 27, packet.Sequence, Client110DungeonPackets.DirectMoveN27(senderKeepStateMask), token);
            await Client110DungeonModule.SendEntryCoreAsync(
                enterOutcome,
                ctx110,
                packet.Sequence,
                acknowledgeEntry: false,
                token,
                recipientSlot: null,
                roomExtension: entryRoomExtension);
            if (multiPartyEntry)
            {
                for (int i = 0; i < onlinePartyMembers.Count; i++)
                {
                    await SendNoticeAsync(
                        ctx110,
                        3,
                        packet.Sequence,
                        LocalDungeonPackets.State(onlinePartyMembers[i].Character.Id),
                        token);
                }
            }

            var leaderRun = enterOutcome.Run;
            var sharedIdentity = new LocalDungeonPlanningIdentity(
                leaderRun.RunId, leaderRun.Seed, leaderRun.ActorFirst, leaderRun.StartedAtTimestamp);
            var admittedSessions = new List<Guid>(1 + onlinePeers.Count) { context.Session.Id };
            int movedPeers = 0;

            for (int i = 0; i < onlinePeers.Count; i++)
            {
                var peer = onlinePeers[i].Peer;
                if (!peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                    continue;

                await DirectMoveFollowerIntoDungeonAsync(
                    context,
                    peer,
                    BakalPalaceDungeonId,
                    curDifficulty,
                    startRoomOverride: ((byte)1, (byte)5),
                    allowUnreachableStartRoom: true,
                    hostSlot: hostSlot,
                    peerRecipientSlot: null,
                    sharedIdentity: sharedIdentity,
                    extraInvadersByMapId: extraInvadersByMapId,
                    roomMapIdOverrides: null,
                    replaceBossCode: BakalPalacePhase2MonsterCode,
                    onlinePartyMembers: multiPartyEntry ? onlinePartyMembers : null,
                    isBakalKeepStateTarget: true,
                    token: token,
                    reservation: null,
                    entryRoomExtension: entryRoomExtension);

                if (peer.Session.Snapshot.Get<LocalDungeonState>() is { RunId: var pRunId } && pRunId == leaderRun.RunId)
                {
                    admittedSessions.Add(peer.Session.Id);
                    movedPeers++;
                }
            }

            byte[]? movedN2293 = null;
            List<Guid> raidMemberSessions = [];
            List<(Guid SessionId, uint RemainingPotionCount)> partyPotionSync = [];
            bool phase2Pending = false;
            uint phase2TimeoutWireRaidId = 0;
            byte phase2TimeoutPartyIndex = 0;
            CancellationTokenSource? phase2TimeoutCts = null;
            int diagPartySize = Math.Max(1, admittedSessions.Count);
            byte[]? diagActiveSlots = null;

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { } selfMember
                    && TryGetMemberParty(raid, selfMember, out var party))
                {
                    var pMembers = raid.GetPartyMembers(selfMember.PartyIndex);
                    diagPartySize = Math.Max(1, pMembers.Count);
                    diagActiveSlots = pMembers.Select(m => m.PartySlot).ToArray();

                    party.ActiveDungeonId = BakalPalaceDungeonId;
                    party.ResetCreatedRoomsForRun(leaderRun.RunId, ((byte)1, (byte)5), admittedSessions);
                    party.RoomGeneration++;
                    party.PendingPeerMovesBySession.Clear();
                    if (MapIdToLocationSlot.TryGetValue(targetMapId, out uint nextLoc))
                        party.CurrentLocation = nextLoc;

                    for (int i = 0; i < pMembers.Count; i++)
                    {
                        var pm = pMembers[i];
                        partyPotionSync.Add((pm.SessionId, pm.RemainingPotionCount));
                    }

                    if (raid.BakalPhase < 2
                        || raid.Symbols.GetValueOrDefault(SymbolBakalPhase) == 0u)
                    {
                        raid.BakalPhase = 2;
                        party.ClearPendingPhase2Publish();
                        party.PendingPhase2PublishRunId = leaderRun.RunId;
                        for (int i = 0; i < admittedSessions.Count; i++)
                            party.PendingPhase2ExpectedSessions.Add(admittedSessions[i]);
                        phase2TimeoutCts = new CancellationTokenSource();
                        party.PendingPhase2TimeoutCts = phase2TimeoutCts;
                        phase2TimeoutWireRaidId = raid.WireRaidId;
                        phase2TimeoutPartyIndex = selfMember.PartyIndex;
                        phase2Pending = true;
                    }

                    movedN2293 = BuildPartyInfoN2293(raid);
                    raidMemberSessions = raid.Members.Select(m => m.SessionId).ToList();
                }
            }

            if (phase2TimeoutCts is not null)
            {
                SchedulePendingPhase2Timeout(
                    context, phase2TimeoutWireRaidId, phase2TimeoutPartyIndex, leaderRun.RunId, phase2TimeoutCts);
            }

            if (partyPotionSync.Count > 0)
                await SyncPartyPotionCountsAsync(context, packet.Sequence, partyPotionSync, token);

            if (movedN2293 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.PartyInfoNoticeOpcode, packet.Sequence, movedN2293, token);
                BroadcastNoticeToMembers(context, raidMemberSessions, Client110BakalRaidPackets.PartyInfoNoticeOpcode, movedN2293);
            }

            string p1Diag = FormatRunActorDiag(currentRun, diagPartySize, activePartySlots: diagActiveSlots);
            string p2Diag = FormatRunActorDiag(leaderRun, diagPartySize, activePartySlots: diagActiveSlots);
            await context.RecordResultAsync("Client110BakalPalaceDiag",
                $"stage=C2069Phase2DirectMove; oldRun={currentRun.RunId:N}; newRun={leaderRun.RunId:N}; from=({currentRun.Room?.X ?? 255},{currentRun.Room?.Y ?? 255}); to=(1,5); spawn=({req.Arg3},{req.Arg4}); keepMask=0x{senderKeepStateMask:X2}; admitted={admittedSessions.Count}{p1Diag}{p2Diag}");
            await context.RecordResultAsync("Client110BakalAfterMoveMap",
                $"dgn={BakalPalaceDungeonId}; target=(1,5); slot={selfRecipientSlot}; peers={movedPeers}; phase2=True; phase2Pending={phase2Pending}; phase2Published=False; directMove=True{p2Diag}");
            return new("Client110BakalAfterMoveMap", $"dgn={BakalPalaceDungeonId}; target=(1,5); peers={movedPeers}");
        }

        public async ValueTask<RouteResult> HandleVoteAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadVoteRequestOrCast(packet.Body);
            var outbound = new List<(ushort Opcode, byte[] Body)>();
            List<Guid> memberSessions = [];
            Dictionary<Guid, ushort>? abortPartyWires = null;
            bool voteAborted = false;

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote)
                {
                    var member = raid.FindMember(context.Session.Id);
                    if (member is not null)
                    {
                        memberSessions = raid.Members.Select(m => m.SessionId).ToList();

                        if (req.VoteId == 0)
                        {
                            // 发起新投票
                            uint nextVoteId = ++raid.NextVoteId;
                            var vote = new BakalVoteSession(nextVoteId);
                            foreach (var m in raid.Members)
                                vote.MemberStates[m.CharacterId] = m.SessionId == context.Session.Id ? 1u : 0u;
                            raid.ActiveVote = vote;

                            outbound.Add((Client110BakalRaidPackets.VoteOpenNoticeOpcode,
                                Client110BakalRaidPackets.BakalVoteOpenN2351(vote.ToView(voteStatus: 0))));

                            // 单人团直接全票达成，立即结束投票并下发 N2352(status=1)
                            if (vote.IsResolved(out bool passed))
                            {
                                outbound.Add((Client110BakalRaidPackets.VoteUpdateNoticeOpcode,
                                    Client110BakalRaidPackets.BakalVoteUpdateN2352(vote.ToView(voteStatus: 1))));
                                raid.ActiveVote = null;
                                if (passed)
                                {
                                    voteAborted = true;
                                    abortPartyWires = CaptureMemberPartyWireIdsLocked(raid);
                                    AppendAbortedByVoteNoticesLocked(raid, outbound);
                                }
                            }
                        }
                        // The electorate and its denominator remain the same through disconnect/rejoin.
                        else if (raid.ActiveVote is { } active && active.VoteId == req.VoteId
                            && active.MemberStates.ContainsKey(member.CharacterId))
                        {
                            // 成员表决：1=同意(绿), 2=拒绝(红)
                            active.MemberStates[member.CharacterId] = req.ActionOrChoice == 1 ? 1u : 2u;
                            bool resolved = active.IsResolved(out bool passed);
                            outbound.Add((Client110BakalRaidPackets.VoteUpdateNoticeOpcode,
                                Client110BakalRaidPackets.BakalVoteUpdateN2352(active.ToView(voteStatus: resolved ? 1u : 0u))));

                            if (resolved)
                            {
                                raid.ActiveVote = null;
                                if (passed)
                                {
                                    voteAborted = true;
                                    abortPartyWires = CaptureMemberPartyWireIdsLocked(raid);
                                    AppendAbortedByVoteNoticesLocked(raid, outbound);
                                }
                            }
                        }
                    }
                }
            }

            foreach (var (opcode, body) in outbound)
                await SendNoticeAsync(context, opcode, packet.Sequence, body, token);
            if (outbound.Count > 0)
                BroadcastBatchToMembers(context, memberSessions, outbound);
            if (voteAborted)
            {
                await ReturnAllRaidMembersToCampAsync(
                    context,
                    memberSessions,
                    Client110BakalRaidPackets.WaitingAreaId,
                    packet.Sequence,
                    flushRewards: true,
                    token,
                    teleportAllToCamp: true,
                    sendForceCleanup: true,
                    removePartyWireIds: abortPartyWires);
            }

            return new("Client110BakalVoteProcessed", $"choice={req.ActionOrChoice}; voteId={req.VoteId}; frames={outbound.Count}");
        }

        private static Dictionary<Guid, ushort> CaptureMemberPartyWireIdsLocked(BakalRaidInstance raid)
        {
            var map = new Dictionary<Guid, ushort>(raid.Members.Count);
            foreach (var m in raid.Members)
            {
                if (m.PartyIndex is >= 1 and <= 3)
                    map[m.SessionId] = raid.Parties[m.PartyIndex - 1].WirePartyId;
            }
            return map;
        }

        /// <summary>
        /// 国服门控：
        /// 1) 巴卡尔备战房间（Town 152, Area 2，内含开战 NPC）：已加入攻坚队的成员（含招募期/倒计时/进行中）均可进入；未入团散人禁止进入；
        /// 2) 北/南作战营地（Town 152, Area 3/4）：仅攻坚战正式开始后（Running/StandbyVote/Cleared）允许进入。
        /// </summary>
        public async ValueTask<RouteResult?> TryRejectPrematureCampAreaChangeAsync(
            WirePacket packet,
            RouteContext context,
            CancellationToken token)
        {
            if (context.ChannelId != _options.ChannelId)
                return null;

            LocalTownChangeRequest req;
            try
            {
                req = context.Client110Bridge
                    ? Client110EntryPackets.ReadTownChangeRequest(packet.Body)
                    : LocalEntryPackets.ReadTownChangeRequest(packet.Body);
            }
            catch (ProtocolException)
            {
                return null;
            }

            ushort area = (ushort)req.Area;
            if (req.Town != _options.TownId || area is not (Client110BakalRaidPackets.MainBaseAreaId
                or Client110BakalRaidPackets.NorthBaseAreaId
                or Client110BakalRaidPackets.SouthBaseAreaId))
            {
                return null;
            }

            bool inRaid;
            bool started;
            lock (_gate)
            {
                inRaid = TryFindSessionRaidLocked(context.Session.Id, out var raid);
                started = inRaid && raid!.StateRaw is RaidStateRunning or RaidStateStandbyVote or RaidStateCleared;
            }

            bool allowed = area == Client110BakalRaidPackets.MainBaseAreaId ? inRaid : started;
            if (allowed)
                return null;

            byte[] rejectBody = context.Client110Bridge
                ? Client110EntryPackets.TownChangeRejected(req.Town, req.Area)
                : LocalEntryPackets.TownChangeRejected(req.Town, req.Area);
            await SendAckAsync(context, packet, rejectBody, token);
            string reason = !inRaid
                ? "请先创建或加入巴卡尔攻坚队后再进入备战房间。"
                : "攻坚战尚未开始，无法进入北/南作战营地。";
            await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                LocalServerNoticePackets.Announcement(reason), token);
            return new("Client110BakalCampAreaBlocked", $"town={req.Town}; area={req.Area}");
        }

        private static bool IsSameRoomNonLayerMoveReplay(WirePacket packet, LocalDungeonState run)
        {
            if (packet.Opcode != 45 || run.Room is not { } room)
                return false;
            try
            {
                var move = Client110DungeonPackets.ReadMoveRoom(packet.Body);
                return !move.Layer && move.X == room.X && move.Y == room.Y;
            }
            catch (ProtocolException)
            {
                return false;
            }
        }

        /// <summary>
        /// 巴卡尔多人副本前置护航（对齐军团/开战已验证机制）：
        /// 1) Loading 态收到 C39/C117 或跨坐标/切层 C45 自动推进 LocalDungeonLoadedCommand（同坐标非切层 C45 重放保持 Loading 走 RoomReplay）；
        /// 2) 双端重复上报 C39（或已镜像进 DeadActors）直接幂等回空 N38，防止 ACK39 拒绝导致锁门或复活怪；
        /// 3) 同巴卡尔小队队友合击/击杀的 C39/C117 将 ReportedOwnerKey 归一化为当前提交者 ID，通过单人归属校验；
        /// 4) 多人同副本尚有存活或未超时队友时，超时 C41 拒绝并不触发单人踢出副本。
        /// </summary>
        public async ValueTask<(WirePacket Packet, RouteResult? ShortCircuit)> PrepareBakalCombatPacketAsync(
            WirePacket packet,
            RouteContext context,
            CancellationToken token)
        {
            var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
            if (currentRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var dungeonId }
                || !_dungeonsById.ContainsKey(dungeonId))
            {
                return (packet, null);
            }

            if (packet.Opcode == 46 && dungeonId == BakalPalaceDungeonId && !HasDefeatedBakalPhaseTwo(currentRun))
                return (packet, new RouteResult("Client110BakalPalaceResultIgnored", "Phase-two boss death has not been committed"));

            // 必须在 Loading 自动完成和队伍 owner 归一化之前识别转场销毁。
            // 不发 N38：相同 actor 已被新阶段复用，移除通知会误删真正的二阶段 Boss。
            if (packet.Opcode == 39 && dungeonId == BakalPalaceDungeonId && currentRun.Room is { } palaceRoom)
            {
                LocalDungeonDeathReport? removal = null;
                try { removal = Client110DungeonPackets.ReadMonsterDeath(packet.Body); }
                catch (ProtocolException) { }
                if (removal is { ActorKey: > 0 and <= ushort.MaxValue } parsedRemoval)
                {
                    long index = (long)parsedRemoval.ActorKey - LocalDungeonNavigation.SceneActorBase(currentRun);
                    if (index >= 0 && index < palaceRoom.Monsters.Length
                        && LocalDungeonCombatRules.IsBakalPalaceTransitionRemoval(
                            new LocalDungeonDeathCommand(parsedRemoval.ActorKey, parsedRemoval.ReportedOwnerKey, packet.Body.ToImmutableArray()),
                            palaceRoom.Monsters[(int)index], currentRun.Definition!))
                    {
                        const string outcome = "Client110BakalPhaseTransitionRemovalIgnored";
                        await context.RecordResultAsync(outcome, $"actor={parsedRemoval.ActorKey}; room=({palaceRoom.X},{palaceRoom.Y}); phase={currentRun.Phase}; run={currentRun.RunId}");
                        return (packet, new RouteResult(outcome, "Bakal transition removal is not a combat kill"));
                    }
                }
            }

            var selfChar = TryGetSelectedCharacter(context);
            if (selfChar is null)
                return (packet, null);

            if (packet.Opcode is 39 or 45 or 117
                && currentRun.Phase == LocalDungeonPhase.Loading
                && !IsSameRoomNonLayerMoveReplay(packet, currentRun))
            {
                bool staleOldRoomDeathReport = false;
                if (packet.Opcode == 39 && currentRun.Room is { } loadingRoom)
                {
                    LocalDungeonDeathReport? loadingReport = null;
                    try { loadingReport = Client110DungeonPackets.ReadMonsterDeath(packet.Body); }
                    catch (ProtocolException) { }
                    if (loadingReport is { ActorKey: > 0 and <= ushort.MaxValue } parsedLoading)
                    {
                        ushort loadingFirst = LocalDungeonNavigation.ActorBase(currentRun);
                        int loadingIndex = (int)parsedLoading.ActorKey - loadingFirst;
                        if (loadingIndex < 0 || loadingIndex >= loadingRoom.Monsters.Length)
                        {
                            // 典型场景：正殿 1->2 阶段 C2069(1,5) 刚把队员切入 (1,5) Loading，
                            // 队员客户端在发 (1,5) C37 前 6ms 先送达旧房 (1,1) 的迟到 C39 Actor=511。
                            // 绝不可替旧房 C39 静默提交 LocalDungeonLoadedCommand()（否则 6ms 后真正的 C37
                            // 会落入 LoadReplay 漏发 N30，导致客户端黑屏锁 0x14b4d0ec1 永不解除、Boss 永久无敌）。
                            staleOldRoomDeathReport = true;
                            if (dungeonId == BakalPalaceDungeonId && loadingRoom is { X: 1, Y: 5 })
                            {
                                await SendNoticeAsync(
                                    Client110DungeonModule.WithBridgeFlag(context),
                                    38,
                                    packet.Sequence,
                                    Client110DungeonPackets.DropsN38((ushort)parsedLoading.ActorKey, [], selfChar.Id),
                                    token);
                                await context.RecordResultAsync(
                                    "Client110BakalStalePhase1DeathIgnoredDuringPhase2Load",
                                    $"actor={parsedLoading.ActorKey}; room=(1,5); run={currentRun.RunId}");
                                return (packet, new RouteResult("LocalDungeonCombatReplay", "BakalStalePhase1DeathIgnoredDuringPhase2Load"));
                            }
                        }
                    }
                }

                if (!staleOldRoomDeathReport)
                {
                    try
                    {
                        await context.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                        currentRun = context.Session.Snapshot.Get<LocalDungeonState>() ?? currentRun;
                    }
                    catch (NotSupportedException) { }
                }
            }

            HashSet<ushort>? partyMemberUids = null;
            List<Guid>? partyPeerSessions = null;
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { PartyIndex: >= 1 and <= 3 } selfMember)
                {
                    var members = raid.GetPartyMembers(selfMember.PartyIndex);
                    if (members.Count >= 2)
                    {
                        partyMemberUids = new HashSet<ushort>(members.Count);
                        partyPeerSessions = new List<Guid>(members.Count - 1);
                        for (int i = 0; i < members.Count; i++)
                        {
                            partyMemberUids.Add(members[i].CharacterId);
                            if (members[i].SessionId != context.Session.Id)
                                partyPeerSessions.Add(members[i].SessionId);
                        }
                    }
                }
            }

            if (packet.Opcode == 39)
            {
                LocalDungeonDeathReport? parsed = null;
                try
                {
                    parsed = Client110DungeonPackets.ReadMonsterDeath(packet.Body);
                }
                catch (ProtocolException) { }

                if (parsed is { ActorKey: > 0 and <= ushort.MaxValue } report)
                {
                    if (currentRun.DeadActors.Contains((ushort)report.ActorKey))
                    {
                        await SendNoticeAsync(
                            Client110DungeonModule.WithBridgeFlag(context),
                            38,
                            packet.Sequence,
                            Client110DungeonPackets.DropsN38((ushort)report.ActorKey, [], selfChar.Id),
                            token);
                        await context.RecordResultAsync(
                            "Client110BakalCombatPartyMirroredReplay",
                            $"actor={report.ActorKey}; run={currentRun.RunId}");
                        return (packet, new RouteResult("LocalDungeonCombatReplay", "BakalPartyMirroredMonsterAlreadyDead"));
                    }

                    if (partyMemberUids is not null
                        && report.ReportedOwnerKey != selfChar.Id
                        && (report.ReportedOwnerKey is 0 or ushort.MaxValue || partyMemberUids.Contains(report.ReportedOwnerKey))
                        && packet.Body.Length >= 6)
                    {
                        byte[] patched = packet.Body.ToArray();
                        BinaryPrimitives.WriteUInt16LittleEndian(patched.AsSpan(4, 2), selfChar.Id);
                        return (packet with { Body = patched, Raw = patched }, null);
                    }
                }
            }
            else if (packet.Opcode == 117 && partyMemberUids is not null && packet.Body.Length == 39)
            {
                ushort ownerKey = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(0, 2));
                if (ownerKey != selfChar.Id
                    && (ownerKey is 0 or ushort.MaxValue || partyMemberUids.Contains(ownerKey)))
                {
                    byte[] patched = packet.Body.ToArray();
                    BinaryPrimitives.WriteUInt16LittleEndian(patched.AsSpan(0, 2), selfChar.Id);
                    return (packet with { Body = patched, Raw = patched }, null);
                }
            }

            return (packet, null);
        }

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

        // ---------------------------------------------------------------------
        // 4. 副本战斗联动 -> 通关 -> N588(10B) + N587(37B) + C652 选牌 + 110CN 竞拍闭环
        // ---------------------------------------------------------------------

        /// <summary>
        /// 巴卡尔活跃副本 C45 专用处理：
        /// 1) 多人小队切房时向自身 N29 传入实际物理槽位 recipientSlot (0..3)，对齐 LocalPartyDungeonHost；
        /// 2) 切入走廊目标格存在活跃攻城怪（109014471/109014479）时动态注入房间怪物列表，保证大地图红叉交战与图内实体一致。
        /// </summary>
        public async ValueTask<(RouteResult? Result, bool? PartyLocationChanged)> TryHandleBakalMoveRoomAsync(
            WirePacket packet,
            RouteContext context,
            CancellationToken token)
        {
            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            if (run is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition: { Id: var dungeonId } definition }
                || !_dungeonsById.ContainsKey(dungeonId))
            {
                return default;
            }

            Client110MoveRoomRequest move;
            try
            {
                move = Client110DungeonPackets.ReadMoveRoom(packet.Body);
            }
            catch (ProtocolException)
            {
                return default;
            }

            byte? selfRecipientSlot = null;
            (BakalRaidInstance Raid, uint RunEpoch, uint Slot)? roomReservation = null;
            ImmutableArray<LocalDungeonMonster> extraMonsters = [];
            var targetRoom = !move.Layer
                ? definition.Rooms.FirstOrDefault(r => r.X == move.X && r.Y == move.Y)
                : null;

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { } selfMember)
                {
                    selfRecipientSlot = ResolvePartyRecipientSlotLocked(raid, selfMember);
                    if (targetRoom is not null)
                    {
                        extraMonsters = GetActiveInvaderMonstersForMapIdLocked(raid, targetRoom.MapId);
                        if ((selfRecipientSlot is not null || !extraMonsters.IsEmpty)
                            && MapIdToLocationSlot.TryGetValue(targetRoom.MapId, out uint slot)
                            && InvaderSlotToMapId.ContainsKey(slot))
                        {
                            var key = (raid, raid.RunEpoch, slot);
                            _pendingRoomMoves[key] = _pendingRoomMoves.GetValueOrDefault(key) + 1;
                            roomReservation = key;
                        }
                    }
                }
            }

            if (selfRecipientSlot is null && extraMonsters.IsEmpty)
                return default;

            var ctx110 = Client110DungeonModule.WithBridgeFlag(context);
            try
            {
                token.ThrowIfCancellationRequested();
                await Client110AvatarAutoPickup.SweepBeforeRoomMoveLockedAsync(ctx110, token);
                var effect = await context.Session.SubmitAsync(
                    new LocalDungeonMoveCommand(move.X, move.Y)
                    {
                        Layer = move.Layer,
                        Sequence = packet.Sequence,
                        ExtraRoomMonsters = extraMonsters
                    },
                    roomReservation is null ? token : CancellationToken.None);
                if (effect.Outcome is not LocalDungeonOutcome outcome)
                    return default;

                switch (outcome.Result)
                {
                    case LocalDungeonStatus.RoomStarted:
                        BakalPartyState? individualRoomParty = null;
                        bool? partyLocationChanged = null;
                        List<Guid> individualSyncPeers = [];
                        lock (_gate)
                        {
                            if (TryFindSessionRaidLocked(context.Session.Id, out var movedRaid)
                                && movedRaid.FindMember(context.Session.Id) is { } movedMember
                                && TryGetMemberParty(movedRaid, movedMember, out var movedParty)
                                && !movedParty.CampRetreatInProgress
                                && context.Session.Snapshot.Get<LocalDungeonState>()?.RunId == outcome.Run.RunId)
                            {
                                if (movedParty.ActiveRunId == Guid.Empty || movedParty.ActiveRunId == outcome.Run.RunId)
                                {
                                    movedParty.ActiveDungeonId = definition.Id;
                                    if (movedParty.ActiveRunId != outcome.Run.RunId)
                                    {
                                        var initRoom = run.Room is { } prevRoom ? ((byte X, byte Y)?)(prevRoom.X, prevRoom.Y) : null;
                                        movedParty.ResetCreatedRoomsForRun(
                                            outcome.Run.RunId,
                                            initRoom,
                                            movedRaid.GetPartyMembers(movedMember.PartyIndex).Select(m => m.SessionId));
                                    }
                                    movedParty.RoomGeneration++;
                                    // 独立切房的接收端建房事实随完整 N29 批次入队提交。
                                    if (definition.IndividualMapMovement)
                                        individualRoomParty = movedParty;
                                    else
                                        movedParty.MarkRoomCreatedForSession(context.Session.Id, move.X, move.Y);
                                    if (outcome.Run.Room is { MapId: var movedMapId }
                                        && MapIdToLocationSlot.TryGetValue(movedMapId, out uint movedSlot))
                                    {
                                        // Update occupancy now and carry the change through room packet delivery.
                                        partyLocationChanged = movedParty.CurrentLocation != movedSlot;
                                        movedParty.CurrentLocation = movedSlot;
                                    }
                                    if (definition.IndividualMapMovement && selfRecipientSlot is <= 3)
                                    {
                                        foreach (var pm in movedRaid.Members)
                                        {
                                            if (pm.PartyIndex == movedMember.PartyIndex && pm.SessionId != context.Session.Id)
                                                individualSyncPeers.Add(pm.SessionId);
                                        }
                                    }
                                }
                            }
                        }
                        ReadOnlyMemory<byte> moveRoomExtension = move.RoomExtension.Length == Client110DungeonPackets.RoomExtensionBytes
                            ? move.RoomExtension.AsMemory()
                            : default;
                        if (individualRoomParty is null || selfRecipientSlot is not ({ } ownSlot and <= 3))
                        {
                            await Client110DungeonModule.SendRoomAsync(outcome, ctx110, packet.Sequence, token,
                                recipientSlot: selfRecipientSlot, roomExtension: moveRoomExtension);
                        }
                        else
                        {
                            bool published = await PublishBakalIndividualSelfRoomAsync(
                                ctx110, individualRoomParty, outcome, ownSlot, packet.Sequence, token, moveRoomExtension);
                            if (!published)
                                return (new RouteResult("Client110BakalMoveRoomSuperseded"), partyLocationChanged);
                        }

                        // DNF.exe 0x143fbf77f / 0x143fc071e..0x143fc0917 / 0x144a01740 / 0x143fb84d0 及 PVF SummonMeteoTarget 实证：
                        // 1) 在 [individual map movement] 副本（正殿 100003149 / 三龙 / 布洛娜）中，Host 必须收到队友切房 N29(recipientSlot=moverSlot)
                        //    才会调用 0x144a01740 将切房者与其跟随对象（放火陨石 109105641、打图标角色位置）迁出 Boss 房；
                        // 2) 严禁对接收者已建过或正站着的房间发 CreateRoom=1（会触发 0x1446be050 覆盖崩溃）：必须按接收者自己的已建房集合决定 CreateRoom=1/0；
                        // 3) N29 入口 0x143fbf77f 无条件置位全局切房锁 byte[0x14b4d0ec1]=1，必须紧跟 1 帧 5B N30（0x143fb8502）立即清零解锁，
                        //    副本态 (Stage==2) 下 N30 跳过物体遍历、零副作用彻底杜绝黑屏/卡死。
                        int syncedIndividualPeers = 0;
                        if (definition.IndividualMapMovement && selfRecipientSlot is { } moverSlot and <= 3 && individualSyncPeers.Count > 0)
                        {
                            byte[] createN29 = EncodeNotice(29, 0,
                                Client110DungeonPackets.RoomStateSharedN29(
                                    Client110DungeonModule.BuildRoomWireRun(outcome.Run, createRoomOverride: true), moverSlot, moveRoomExtension.Span));
                            byte[] cachedN29 = EncodeNotice(29, 0,
                                Client110DungeonPackets.RoomStateSharedN29(
                                    Client110DungeonModule.BuildRoomWireRun(outcome.Run, createRoomOverride: false), moverSlot, moveRoomExtension.Span));
                            byte[] unlockN30 = EncodeNotice(30, 0, new byte[5]);
                            byte[][] createBatch = [createN29, unlockN30];
                            byte[][] cachedBatch = [cachedN29, unlockN30];

                            foreach (Guid peerSid in individualSyncPeers)
                            {
                                var peer = context.OnlinePeer(peerSid);
                                if (peer is null || !peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                                    continue;

                                lock (_gate)
                                {
                                    if (individualRoomParty is null
                                        || !OwnsBakalIndividualRoomMoveLocked(context, individualRoomParty, outcome.Run)
                                        || !TryFindSessionRaidLocked(peerSid, out var peerRaid)
                                        || peerRaid.FindMember(peerSid) is not { } peerMember
                                        || !TryGetMemberParty(peerRaid, peerMember, out var peerParty)
                                        || !ReferenceEquals(peerParty, individualRoomParty)
                                        || peer.Session.Snapshot.Get<LocalDungeonState>() is not
                                            { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, RunId: var peerRunId }
                                        || peerRunId != outcome.Run.RunId)
                                        continue;

                                    if (TryQueueBakalIndividualRoomLocked(peer, individualRoomParty, outcome.Run.RunId,
                                        move.X, move.Y, createBatch, cachedBatch))
                                        syncedIndividualPeers++;
                                }
                            }
                        }

                        await context.RecordResultAsync("Client110BakalMoveRoomSync",
                            $"dgn={dungeonId}; room=({move.X},{move.Y}); slot={selfRecipientSlot}; indiv={definition.IndividualMapMovement}; syncedPeers={syncedIndividualPeers}; invaders={extraMonsters.Length}");
                        if (dungeonId == BakalPalaceDungeonId)
                        {
                            await context.RecordResultAsync("Client110BakalPalaceDiag",
                                $"stage=C45Accepted; run={outcome.Run.RunId:N}; from=({run.Room?.X ?? 255},{run.Room?.Y ?? 255}); to=({move.X},{move.Y}); slot={selfRecipientSlot}; ack45Hex=01; ext18={Convert.ToHexString(moveRoomExtension.Span)}");
                        }
                        return (new RouteResult("LocalDungeonRoomStarted", $"dungeon={dungeonId}; room=({move.X},{move.Y}); slot={selfRecipientSlot}"),
                            partyLocationChanged);
                    case LocalDungeonStatus.RoomReplay:
                        await SendAckAsync(ctx110, packet, [1], token);
                        if (dungeonId == BakalPalaceDungeonId)
                        {
                            await context.RecordResultAsync("Client110BakalPalaceDiag",
                                $"stage=C45Replay; run={run.RunId:N}; from=({run.Room?.X ?? 255},{run.Room?.Y ?? 255}); to=({move.X},{move.Y}); slot={selfRecipientSlot}; ack45Hex=01");
                        }
                        return (new RouteResult("LocalDungeonRoomReplay", $"dungeon={dungeonId}; room=({move.X},{move.Y})"), null);
                    case LocalDungeonStatus.Rejected:
                        await SendAckAsync(ctx110, packet, [0, 4, 0], token);
                        if (dungeonId == BakalPalaceDungeonId)
                        {
                            await context.RecordResultAsync("Client110BakalPalaceDiag",
                                $"stage=C45Rejected; run={run.RunId:N}; from=({run.Room?.X ?? 255},{run.Room?.Y ?? 255}); to=({move.X},{move.Y}); slot={selfRecipientSlot}; ack45Hex=000400; reason={outcome.Reason}");
                        }
                        return (new RouteResult("LocalDungeonRejected", outcome.Reason ?? "Bakal room move rejected"), null);
                    default:
                        return default;
                }
            }
            catch (NotSupportedException)
            {
                return default;
            }
            finally
            {
                if (roomReservation is { } key)
                {
                    lock (_gate)
                    {
                        int remaining = _pendingRoomMoves[key] - 1;
                        if (remaining == 0)
                            _pendingRoomMoves.Remove(key);
                        else
                            _pendingRoomMoves[key] = remaining;
                    }
                }
            }
        }

        public async ValueTask ObserveGameplayTransitionAsync(
            WirePacket packet,
            RouteContext context,
            LocalDungeonState? beforeRun,
            RouteResult innerResult,
            CancellationToken token,
            bool hadTownRecoveryBefore = false,
            bool? partyLocationChanged = null)
        {
            switch (packet.Opcode)
            {
                case 2:
                    await OnPeerRegisteredAsync(context, token);
                    break;

                case 120 or 143:
                    await HandleTownEntrySyncAsync(packet.Sequence, context, token);
                    await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, token);
                    break;

                case 16:
                    await HandleDungeonEnterObservedAsync(packet.Sequence, context, token);
                    break;

                case 37:
                    if (context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Ready, Definition.Id: var loadedDungeonId }
                        && _dungeonsById.ContainsKey(loadedDungeonId))
                    {
                        await SyncPartyMemberLoadedN3Async(context, packet.Sequence, token);
                        if (innerResult.Outcome is "LocalDungeonLoaded" or "LocalDungeonLoadReplay")
                            ObserveLastStrikeLoaded(context);
                    }
                    break;

                case 45:
                    ReadOnlyMemory<byte> observedMoveRoomExt = packet.Body.Length >= Client110DungeonPackets.MoveRoomRequestBytes
                        ? packet.Body.AsMemory(100, Client110DungeonPackets.RoomExtensionBytes)
                        : default;
                    await HandleDungeonRoomMovedObservedAsync(packet.Sequence, context, token, partyLocationChanged, observedMoveRoomExt);
                    break;

                case 39 or 46 or 72 or 117:
                    if (packet.Opcode == 39)
                    {
                        if (beforeRun?.Definition?.Id == BakalPalaceDungeonId)
                        {
                            uint? obsActor = null;
                            try { obsActor = Client110DungeonPackets.ReadMonsterDeath(packet.Body).ActorKey; } catch { }
                            byte? callerSlot = null;
                            lock (_gate)
                            {
                                if (TryFindSessionRaidLocked(context.Session.Id, out var diagRaid)
                                    && diagRaid.FindMember(context.Session.Id) is { } diagMem)
                                    callerSlot = diagMem.PartySlot;
                            }
                            await context.RecordResultAsync("Client110BakalPalaceDiag",
                                $"stage=C39Observed; run={beforeRun.RunId:N}; room=({beforeRun.Room?.X ?? 255},{beforeRun.Room?.Y ?? 255}); slot={callerSlot}; actor={obsActor}; mod8={(obsActor is { } ak ? (int)(ak % ClientActorControlHostModulus) : -1)}; outcome={innerResult.Outcome}; detail={innerResult.Detail}");
                        }
                        if (innerResult.Outcome == "LocalDungeonCombatAccepted" && beforeRun is not null
                            && context.Session.Snapshot.Get<LocalDungeonState>() is { } committedRun
                            && Client110DungeonPackets.ReadMonsterDeath(packet.Body).ActorKey is <= ushort.MaxValue and var bossActor)
                        {
                            foreach (byte[] notice in BuildDragonLadyCleanupNotices(beforeRun, committedRun, (ushort)bossActor, packet.Sequence))
                                await context.SendAsync(notice, token);
                        }
                        await MirrorMonsterDeathToPartyPeersAsync(packet, context, beforeRun, innerResult, token);
                    }
                    await HandleDungeonProgressOrClearObservedAsync(packet.Sequence, context, beforeRun, innerResult, token);
                    if (packet.Opcode is 39 or 46)
                    {
                        await TryScheduleAutoEnterLastBlowAfterPalaceClearAsync(context, beforeRun, packet.Sequence, token);
                    }
                    if (packet.Opcode == 72)
                    {
                        if (innerResult.Outcome is ("LocalRevivalReturned" or "LocalDungeonSettlementExited")
                            && await TrySkipLastBlowByMemberExitAsync(context, beforeRun, packet.Sequence, token))
                            break;
                        await PropagateLeaderDungeonExitToFollowersAsync(context, beforeRun, token);
                        if (!await TryAutoEnterLastBlowOnPalaceExitAsync(context, beforeRun, packet.Sequence, token))
                        {
                            await HandleCampAreaSyncObservedAsync(packet.Sequence, context, token);
                            await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, token);
                        }
                    }
                    break;

                case 40:
                    HandlePlayerDeathObserved(context, innerResult);
                    break;

                case 41:
                    if (innerResult.Outcome == "LocalRevivalRevived")
                        await HandleReviveUsedObservedAsync(packet.Sequence, context, token);
                    break;

                case 44:
                    if (innerResult.Outcome is "LocalPotionUsed" or "Client110PotionUsed")
                        await HandlePotionUsedObservedAsync(packet, context, token);
                    else
                        await RefreshEntryCostsIfChangedAsync(context, packet.Sequence, token);
                    break;

                case 18 or 21 or 22 or 26 or 95 or 160 or 510:
                    await RefreshEntryCostsIfChangedAsync(context, packet.Sequence, token);
                    break;

                case 35:
                    await HandleEndingCampReadyAsync(context, token);
                    if (hadTownRecoveryBefore)
                    {
                        var afterAcc = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                        bool stillRecovering = afterAcc is not null
                            && context.Session.Snapshot.Get<LocalTownRecovery>()?.Current(afterAcc) == true;
                        if (!stillRecovering
                            && context.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Position: { } campPos }
                            && campPos.Town == _options.TownId && campPos.Area is >= 2 and <= 4)
                        {
                            List<Guid> campRaidMembers = [];
                            byte campPartyIndex = 0;
                            lock (_gate)
                            {
                                if (TryFindSessionRaidLocked(context.Session.Id, out var campRaid)
                                    && campRaid.StateRaw is RaidStateRunning or RaidStateStandbyVote)
                                {
                                    campRaidMembers = campRaid.Members.Select(m => m.SessionId).ToList();
                                    if (campRaid.FindMember(context.Session.Id) is { PartyIndex: >= 1 and <= 3 } campMember)
                                        campPartyIndex = campMember.PartyIndex;
                                }
                            }
                            if (campRaidMembers.Count >= 2)
                                await BroadcastCampVisibilityAsync(context, campRaidMembers, campPos.Area, packet.Sequence, token);
                            if (campPartyIndex is >= 1 and <= 3)
                                await FlushPendingPartyRosterOnCampReturnAsync(context, campPartyIndex, packet.Sequence, token);
                        }
                    }
                    if (HasPendingRewards(context))
                        await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, token);
                    await ReplayPendingClearResultIfReadyAsync(context, packet.Sequence, token);
                    break;

                case 36 or 42:
                    if (packet.Opcode == 42)
                    {
                        if (innerResult.Outcome == "LocalRevivalReturned"
                            && await TrySkipLastBlowByMemberExitAsync(context, beforeRun, packet.Sequence, token))
                            break;
                        await PropagateLeaderDungeonExitToFollowersAsync(context, beforeRun, token);
                        if (await TryAutoEnterLastBlowOnPalaceExitAsync(context, beforeRun, packet.Sequence, token))
                            break;
                    }
                    await HandleCampAreaSyncObservedAsync(packet.Sequence, context, token);
                    await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, token);
                    await ReplayPendingClearResultIfReadyAsync(context, packet.Sequence, token);
                    break;
            }
        }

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

        /// <summary>
        /// 国服 bakal.etc [MOVE LAST BAKAL DUNGEON]：
        /// 100003149.dgn 配置了 [ignore default dungeon clear] + [reward card] 0，客户端击杀巴卡尔 2 阶段后只发 C46 不会自动发 C72。
        /// 收到 C39/C46 解锁 LastBlowPending 后安排宽容延迟（等待正殿同队全员收齐 C46 或最多 4500ms 兜底；单测设为 0 立即执行），
        /// 将攻坚团全部在线小队（红/黄/绿）无缝切入 100003165 最后一击演出副本，让全团都能共同观看过场。
        /// </summary>
        private async ValueTask TryScheduleAutoEnterLastBlowAfterPalaceClearAsync(
            RouteContext context,
            LocalDungeonState? beforeRun,
            ushort sequence,
            CancellationToken token)
        {
            uint dgnId = beforeRun?.Definition?.Id ?? context.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id ?? 0u;
            if (dgnId != BakalPalaceDungeonId || !UsesLastBlowTransition)
                return;

            uint wireRaidId = 0;
            CancellationTokenSource? delayCts = null;
            uint delayMs = _options.LastBlowAutoEnterDelayMs;
            uint effectiveDelayMs = delayMs;
            bool shouldSchedule = false;

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    || raid.StateRaw != RaidStateRunning
                    || !raid.LastBlowPending
                    || raid.ClearedDungeons.Contains(BakalFinalStrikeDungeonId))
                {
                    return;
                }

                raid.PalaceClearSettledSessions.Add(context.Session.Id);

                // 判断正殿击杀小队在线成员是否均已上报 C46，避免队长晚到 2s 的 C46 因提前切图而被拒
                bool allPalaceOnlineSettled = true;
                if (raid.FindMember(context.Session.Id) is { PartyIndex: >= 1 and <= 3 } selfMember)
                {
                    var partyMembers = raid.GetPartyMembers(selfMember.PartyIndex);
                    for (int i = 0; i < partyMembers.Count; i++)
                    {
                        var pm = partyMembers[i];
                        if (raid.PalaceClearSettledSessions.Contains(pm.SessionId))
                            continue;
                        var peer = ResolveOnlineMemberContext(context, pm.SessionId);
                        if (peer is not null
                            && peer.Session.Snapshot.Active
                            && peer.Session.Snapshot.Get<LocalDungeonState>() is { Definition.Id: BakalPalaceDungeonId, Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                        {
                            allPalaceOnlineSettled = false;
                            break;
                        }
                    }
                }

                if (raid.LastBlowAutoEnterTriggered)
                {
                    // 若延迟任务仍在等待且此刻正殿小队已收齐全部 C46，缩短至 1000ms 尽快全团切入最后一击
                    if (delayMs > 0 && allPalaceOnlineSettled && raid.LastBlowTransitionCts is { } existingCts)
                    {
                        raid.LastBlowTransitionCts = null;
                        try { existingCts.Cancel(); } catch { }
                        try { existingCts.Dispose(); } catch { }
                        wireRaidId = raid.WireRaidId;
                        effectiveDelayMs = Math.Min(delayMs, 1000u);
                        delayCts = new CancellationTokenSource();
                        raid.LastBlowTransitionCts = delayCts;
                        shouldSchedule = true;
                    }
                    else
                    {
                        return;
                    }
                }
                else
                {
                    raid.LastBlowAutoEnterTriggered = true;
                    wireRaidId = raid.WireRaidId;
                    shouldSchedule = true;
                    if (delayMs > 0)
                    {
                        if (raid.LastBlowTransitionCts is { } oldCts)
                        {
                            try { oldCts.Cancel(); } catch { }
                            try { oldCts.Dispose(); } catch { }
                        }
                        effectiveDelayMs = allPalaceOnlineSettled
                            ? Math.Min(delayMs, 1200u)
                            : Math.Max(delayMs, 4500u);
                        delayCts = new CancellationTokenSource();
                        raid.LastBlowTransitionCts = delayCts;
                    }
                }
            }

            if (!shouldSchedule)
                return;

            if (delayMs == 0)
            {
                await TryAutoEnterLastBlowOnPalaceExitAsync(context, beforeRun, sequence, token, ignoreTriggeredGuard: true);
                return;
            }

            var ct = delayCts!.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(effectiveDelayMs), _clock, ct).ConfigureAwait(false);
                    RouteContext? anchor = null;
                    lock (_gate)
                    {
                        if (_raidsByWireId.TryGetValue(wireRaidId, out var activeRaid)
                            && activeRaid.StateRaw == RaidStateRunning
                            && activeRaid.LastBlowPending
                            && !activeRaid.ClearedDungeons.Contains(BakalFinalStrikeDungeonId))
                        {
                            if (ReferenceEquals(activeRaid.LastBlowTransitionCts, delayCts))
                                activeRaid.LastBlowTransitionCts = null;
                            anchor = ResolveOnlineMemberContext(context, context.Session.Id);
                            if (anchor is null)
                            {
                                foreach (var m in activeRaid.Members)
                                {
                                    var peer = ResolveOnlineMemberContext(context, m.SessionId);
                                    if (peer is not null)
                                    {
                                        anchor = peer;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                    if (anchor is not null)
                    {
                        await TryAutoEnterLastBlowOnPalaceExitAsync(
                            anchor, beforeRun, sequence: 0, CancellationToken.None, ignoreTriggeredGuard: true).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { }
                catch { }
            }, CancellationToken.None);
        }

        /// <summary>
        /// 任意攻坚队成员在最后一击（100003165）中按 ESC 返回城镇（发送 C42）时，
        /// 全团跳过副本内的最后一击演出，回到主营地后进入通关影片及后续奖励流程。
        /// </summary>
        private async ValueTask<bool> TrySkipLastBlowByMemberExitAsync(
            RouteContext context,
            LocalDungeonState? beforeRun,
            ushort sequence,
            CancellationToken token)
        {
            if (beforeRun?.Definition?.Id != BakalFinalStrikeDungeonId || !UsesLastBlowTransition)
                return false;

            var outbound = new List<(ushort Opcode, byte[] Body)>();
            List<Guid> memberSessions = [];
            uint clearedWireRaidId = 0;
            string actorName = "队员";

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    || raid.StateRaw != RaidStateRunning
                    || !raid.LastBlowPending
                    || raid.ClearedDungeons.Contains(BakalFinalStrikeDungeonId))
                {
                    return false;
                }

                if (raid.FindMember(context.Session.Id) is { } selfMember && !string.IsNullOrWhiteSpace(selfMember.Name))
                    actorName = selfMember.Name;

                raid.LastBlowUnlockedUnixSec = 0;
                raid.ClearedDungeons.Add(BakalFinalStrikeDungeonId);
                raid.DungeonStates[BakalFinalStrikeDungeonId] = DungeonStateCleared;
                for (int i = 0; i < raid.Parties.Length; i++)
                {
                    if (raid.Parties[i].ActiveDungeonId == BakalFinalStrikeDungeonId)
                        raid.Parties[i].ActiveDungeonId = 0;
                }

                outbound.Add((Client110BakalRaidPackets.DungeonStatesNoticeOpcode, BuildDungeonStatesN572(raid)));
                CompleteRaidAndOpenAuctionLocked(raid, outbound, waitForEndingMovie: _options.EventDrivenEndingEnabled);

                clearedWireRaidId = raid.WireRaidId;
                memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                // 触发 C42 的当前成员刚刚由内层退图模块发出了 N23+N24，尚未发送 C35 落地营地 Stage==3，
                // 必须同步登记 PendingClearResultReplaySessions，确保其落地营地首个 C35 必弹翻牌界面。
                if (_options.EventDrivenEndingEnabled)
                {
                    if (IsEndingCampLocation(context.Session.Snapshot))
                        MarkEndingCampReturnSent(context);
                }
                else
                {
                    raid.PendingClearResultReplaySessions.Add(context.Session.Id);
                }
            }

            // 若触发者在非主营地区域（如待机室），确保其落点对齐主营地 Area 2
            var selfPos = context.Session.Snapshot.Get<LocalChannelState>()?.Position;
            if (!_options.EventDrivenEndingEnabled
                && (selfPos is null || selfPos.Town != _options.TownId || selfPos.Area != Client110BakalRaidPackets.MainBaseAreaId))
                await TeleportToCampAsync(context, Client110BakalRaidPackets.MainBaseAreaId, sequence, token);

            await FinishDungeonClearBroadcastAsync(
                context,
                sequence,
                outbound,
                memberSessions,
                raidJustCleared: true,
                clearedWireRaidId,
                killerPartySessions: null,
                kickKillerPartyFirst: true,
                token);

            await context.RecordResultAsync("Client110BakalLastBlowSkipped",
                $"actor={actorName}; raid={clearedWireRaidId}; members={memberSessions.Count}");
            return true;
        }

        /// <summary>
        /// 国服 bakal.etc [MOVE LAST BAKAL DUNGEON]：
        /// 当正殿小队击杀巴卡尔 (100003149) 解锁最后一击 (100003165) 后（由 C46 宽容延迟触发，或由 C72/C42 退图兜底），
        /// 将攻坚团全部有在线成员的小队（红/黄/绿，无论在正殿、营地还是其他副本）各自切入独立的 100003165 最后一击演出实例，
        /// 确保全团所有队伍均能看到过场动画。
        /// </summary>
        private async ValueTask<bool> TryAutoEnterLastBlowOnPalaceExitAsync(
            RouteContext context,
            LocalDungeonState? beforeRun,
            ushort sequence,
            CancellationToken token,
            bool ignoreTriggeredGuard = false)
        {
            uint dgnId = beforeRun?.Definition?.Id ?? context.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id ?? 0u;
            if (dgnId != BakalPalaceDungeonId)
                return false;

            List<byte> targetParties = [];
            byte primaryPartyIndex = 0;

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    || raid.StateRaw != RaidStateRunning
                    || !raid.LastBlowPending
                    || raid.ClearedDungeons.Contains(BakalFinalStrikeDungeonId)
                    || raid.FindMember(context.Session.Id) is not { } selfMember
                    || selfMember.PartyIndex is < 1 or > 3)
                {
                    return false;
                }

                primaryPartyIndex = selfMember.PartyIndex;
                if (!ignoreTriggeredGuard && raid.LastBlowAutoEnterTriggered)
                {
                    // 若延迟任务尚未落地，玩家主动按 C72/C42 退出时取消延迟并立即执行全团切图
                    if (raid.LastBlowTransitionCts is { } pendingCts)
                    {
                        raid.LastBlowTransitionCts = null;
                        try { pendingCts.Cancel(); } catch { }
                        try { pendingCts.Dispose(); } catch { }
                    }
                    else
                    {
                        return false;
                    }
                }
                else
                {
                    raid.LastBlowAutoEnterTriggered = true;
                }

                // 优先正殿击杀队，再把其余所有有在线成员且尚未进入 100003165 的攻坚小队（红/黄/绿）一并拉入
                byte[] orderedParties = primaryPartyIndex switch
                {
                    2 => [2, 1, 3],
                    3 => [3, 1, 2],
                    _ => [1, 2, 3]
                };
                for (int i = 0; i < orderedParties.Length; i++)
                {
                    byte pIdx = orderedParties[i];
                    var ps = raid.Parties[pIdx - 1];
                    if (ps.ActiveDungeonId == BakalFinalStrikeDungeonId)
                        continue;
                    if (raid.GetPartyMembers(pIdx).Count > 0)
                        targetParties.Add(pIdx);
                }
            }

            if (targetParties.Count == 0)
                return false;

            int enteredParties = 0;
            int totalFollowers = 0;
            byte? primaryLeaderSlot = null;
            for (int i = 0; i < targetParties.Count; i++)
            {
                byte pIdx = targetParties[i];
                ushort partySeq = pIdx == primaryPartyIndex ? sequence : (ushort)0;
                var (entered, followers, leaderSlot) = await EnterSinglePartyIntoLastBlowAsync(context, pIdx, partySeq, token);
                if (entered)
                {
                    enteredParties++;
                    totalFollowers += followers;
                    if (pIdx == primaryPartyIndex)
                        primaryLeaderSlot = leaderSlot;
                }
            }

            if (enteredParties == 0)
                return false;

            await context.RecordResultAsync("Client110BakalLastBlowAutoEntered",
                $"parties={enteredParties}; followers={totalFollowers}; slot={primaryLeaderSlot}");
            return true;
        }

        private async ValueTask<(bool Entered, int Followers, byte? LeaderSlot)> EnterSinglePartyIntoLastBlowAsync(
            RouteContext anchorContext,
            byte partyIndex,
            ushort sequence,
            CancellationToken token)
        {
            BakalPartyProjectionSnapshot? partySnap = null;
            List<(Guid SessionId, byte PartySlot)> followerPartySessions = [];
            Guid leaderSessionId = Guid.Empty;
            byte leaderPartySlot = 0;

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(anchorContext.Session.Id, out var raid)
                    || raid.StateRaw != RaidStateRunning
                    || !raid.LastBlowPending
                    || raid.ClearedDungeons.Contains(BakalFinalStrikeDungeonId)
                    || partyIndex is < 1 or > 3)
                {
                    return (false, 0, null);
                }

                var partyState = raid.Parties[partyIndex - 1];
                if (partyState.ActiveDungeonId == BakalFinalStrikeDungeonId)
                    return (false, 0, null);

                var partyMembers = raid.GetPartyMembers(partyIndex);
                if (partyMembers.Count == 0)
                    return (false, 0, null);

                partySnap = CapturePartyProjectionLocked(raid, partyIndex);
                BakalMemberRecord? leaderMember = partyMembers.FirstOrDefault(m => raid.IsPartyLeader(m));
                if (leaderMember is null || ResolveOnlineMemberContext(anchorContext, leaderMember.SessionId) is null)
                {
                    leaderMember = partyMembers.FirstOrDefault(m => ResolveOnlineMemberContext(anchorContext, m.SessionId) is not null);
                }
                if (leaderMember is null)
                    return (false, 0, null);

                leaderSessionId = leaderMember.SessionId;
                leaderPartySlot = leaderMember.PartySlot;
                for (int i = 0; i < partyMembers.Count; i++)
                {
                    if (partyMembers[i].SessionId != leaderSessionId)
                        followerPartySessions.Add((partyMembers[i].SessionId, partyMembers[i].PartySlot));
                }
            }

            var leaderCtx = ResolveOnlineMemberContext(anchorContext, leaderSessionId);
            if (leaderCtx is null || !leaderCtx.Session.Snapshot.Active)
                return (false, 0, null);

            bool useDirectAnchorSend = sequence != 0 && leaderCtx.Session == anchorContext.Session;
            ushort leaderSeq = useDirectAnchorSend ? sequence : (ushort)0;
            bool leaderCapturedMode = !useDirectAnchorSend && leaderCtx.TrySendBatch is not null;
            List<byte[]>? leaderBatch = leaderCapturedMode ? [] : null;
            RouteContext leaderSendCtx = leaderCapturedMode
                ? Client110DungeonModule.WithBridgeFlag(leaderCtx) with
                {
                    SendAsync = (frame, _) =>
                    {
                        leaderBatch!.Add(frame);
                        return ValueTask.CompletedTask;
                    }
                }
                : Client110DungeonModule.WithBridgeFlag(leaderCtx);

            if (leaderCtx.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading })
            {
                try { await leaderCtx.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token); }
                catch { }
            }

            await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(
                leaderSendCtx, leaderSeq, quests: null, token, triggerLabel: "Bakal LastBlow AutoEnter");

            LocalDungeonOutcome? enterOutcome = null;
            try
            {
                var selectEffect = await leaderCtx.Session.SubmitAsync(
                    new LocalDungeonSelectCommand(BakalFinalStrikeDungeonId) { DirectMoveReplaceActive = true },
                    token);
                if (selectEffect.Outcome is LocalDungeonOutcome
                    {
                        Result: LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged
                    })
                {
                    var enterEffect = await leaderCtx.Session.SubmitAsync(
                        new LocalDungeonEnterCommand(BakalFinalStrikeDungeonId, NormalOptions: true, QuestHint: 0)
                        {
                            Difficulty = 0,
                            DirectMoveReplaceActive = true,
                            StartRoomOverride = LastBlowPresentationRoom
                        },
                        token);
                    if (enterEffect.Outcome is LocalDungeonOutcome
                        {
                            Result: LocalDungeonStatus.EntryStarted or LocalDungeonStatus.EntryResumed
                        } committed)
                    {
                        enterOutcome = committed;
                    }
                }
            }
            catch (NotSupportedException)
            {
                return (false, 0, null);
            }

            if (enterOutcome is null)
                return (false, 0, null);

            var onlinePartyMembers = new List<(RouteContext Context, LocalCharacter Character)>(followerPartySessions.Count + 1);
            if (TryGetSelectedCharacter(leaderCtx) is { } leaderChar)
                onlinePartyMembers.Add((leaderCtx, leaderChar));
            for (int i = 0; i < followerPartySessions.Count; i++)
            {
                var peer = ResolveOnlineMemberContext(leaderCtx, followerPartySessions[i].SessionId);
                if (peer is null || !peer.Session.Snapshot.Active || TryGetSelectedCharacter(peer) is not { } peerChar)
                    continue;
                onlinePartyMembers.Add((peer, peerChar));
            }
            bool multiPartyEntry = followerPartySessions.Count > 0 && onlinePartyMembers.Count >= 2;
            byte? leaderRecipientSlot = null;

            if (partySnap is { Members.Length: >= 2 })
                await SendNoticeAsync(leaderSendCtx, 26, leaderSeq, LocalPartyP2pPackets.Host(partySnap.LeaderSlot), token);
            await SendNoticeAsync(leaderSendCtx, 27, leaderSeq, Client110DungeonPackets.EmptyN27(), token);
            await Client110DungeonModule.SendEntryCoreAsync(
                enterOutcome, leaderSendCtx, leaderSeq, acknowledgeEntry: false, token, recipientSlot: leaderRecipientSlot);
            if (multiPartyEntry)
            {
                for (int i = 0; i < onlinePartyMembers.Count; i++)
                    await SendNoticeAsync(leaderSendCtx, 3, leaderSeq, LocalDungeonPackets.State(onlinePartyMembers[i].Character.Id), token);
            }
            if (leaderCapturedMode && leaderBatch is { Count: > 0 })
                leaderCtx.TrySendBatchChunked(leaderBatch, () => leaderCtx.Session.Snapshot.Active);

            if (partySnap is not null)
            {
                lock (_gate)
                {
                    if (_raidsByWireId.TryGetValue(partySnap.WireRaidId, out var rAfter)
                        && partySnap.PartyIndex is >= 1 and <= 3)
                    {
                        var ps = rAfter.Parties[partySnap.PartyIndex - 1];
                        ps.ActiveDungeonId = BakalFinalStrikeDungeonId;
                        var initRoom = enterOutcome.Run.Room is { } ir ? ((byte X, byte Y)?)(ir.X, ir.Y) : null;
                        ps.ResetCreatedRoomsForRun(enterOutcome.Run.RunId, initRoom, onlinePartyMembers.Select(m => m.Context.Session.Id));
                    }
                }
            }

            if (followerPartySessions.Count > 0)
            {
                byte hostSlot = partySnap?.LeaderSlot ?? 0;
                var leaderRun = enterOutcome.Run;
                (byte X, byte Y)? leaderStartRoom = leaderRun.Room is { } room ? (room.X, room.Y) : null;
                var sharedIdentity = new LocalDungeonPlanningIdentity(
                    leaderRun.RunId, leaderRun.Seed, leaderRun.ActorFirst, leaderRun.StartedAtTimestamp);
                for (int i = 0; i < followerPartySessions.Count; i++)
                {
                    var (followerSessionId, followerPartySlot) = followerPartySessions[i];
                    var peer = ResolveOnlineMemberContext(leaderCtx, followerSessionId);
                    if (peer is null || !peer.Session.Snapshot.Active || peer.TrySendBatch is null)
                        continue;
                    await NormalizeMemberBeforeDirectMoveAsync(peer, sequence: 0, token, "BakalLastBlow FollowerPrecheck");
                    byte? peerRecipientSlot = null;
                    await DirectMoveFollowerIntoDungeonAsync(
                        leaderCtx, peer, BakalFinalStrikeDungeonId, difficulty: 0, startRoomOverride: leaderStartRoom,
                        allowUnreachableStartRoom: false,
                        hostSlot, peerRecipientSlot, sharedIdentity, extraInvadersByMapId: null,
                        roomMapIdOverrides: null,
                        replaceBossCode: null, onlinePartyMembers: multiPartyEntry ? onlinePartyMembers : null,
                        isBakalKeepStateTarget: false, token: token);
                }
            }

            await PublishBakalDungeonEnteredAsync(BakalFinalStrikeDungeonId, leaderSeq, leaderCtx, token);
            return (true, followerPartySessions.Count, leaderRecipientSlot);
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

        private async ValueTask ReturnAllRaidMembersToCampAsync(
            RouteContext? initiator,
            IReadOnlyList<Guid> memberSessions,
            ushort campArea,
            ushort sequence,
            bool flushRewards,
            CancellationToken token,
            IReadOnlySet<Guid>? skipSessionIds = null,
            bool teleportAllToCamp = false,
            bool sendForceCleanup = false,
            IReadOnlyDictionary<Guid, ushort>? removePartyWireIds = null,
            bool forceUsePeerBatch = false)
        {
            byte channelByte = SafeChannelByte(_options.ChannelId);
            byte[]? cleanupBody = sendForceCleanup ? Client110BakalRaidPackets.ForceCleanupN2353() : null;

            for (int i = 0; i < memberSessions.Count; i++)
            {
                Guid sid = memberSessions[i];
                if (skipSessionIds is not null && skipSessionIds.Contains(sid))
                    continue;
                var peer = initiator is not null && sid == initiator.Session.Id
                    ? initiator
                    : initiator?.OnlinePeer(sid);
                if (peer is null || !peer.Session.Snapshot.Active)
                    continue;

                bool isInitiator = initiator is not null && peer.Session == initiator.Session;
                bool useDirectInitiatorSend = isInitiator && (!forceUsePeerBatch || peer.TrySendBatch is null);
                bool inDungeon = peer.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready };
                bool needsTeleport = inDungeon;
                if (!needsTeleport && teleportAllToCamp)
                {
                    var curPos = peer.Session.Snapshot.Get<LocalChannelState>()?.Position;
                    needsTeleport = curPos is null || curPos.Town != _options.TownId || curPos.Area != campArea;
                }

                LocalAssetsSnapshot? returnedAssets = null;
                if (inDungeon)
                {
                    returnedAssets = useDirectInitiatorSend
                        ? await ReturnActiveDungeonIfAnyAsync(peer, sequence, token)
                        : await ReturnPeerActiveDungeonIfAnyAsync(peer, token);
                }

                if (removePartyWireIds is not null && removePartyWireIds.TryGetValue(sid, out ushort wirePartyId) && wirePartyId != 0)
                    await SendPartyRemoveToMemberAsync(initiator, onlinePeers: null, sid, wirePartyId, channelByte, token);

                if (cleanupBody is not null)
                {
                    if (useDirectInitiatorSend)
                        await SendNoticeAsync(peer, Client110BakalRaidPackets.ForceCleanupNoticeOpcode, sequence, cleanupBody, token);
                    else if (peer.TrySendBatch is { } enqueueCleanup)
                        enqueueCleanup([EncodeNotice(Client110BakalRaidPackets.ForceCleanupNoticeOpcode, 0, cleanupBody)], () => peer.Session.Snapshot.Active);
                }

                if (needsTeleport)
                {
                    if (useDirectInitiatorSend)
                        await TeleportToCampAsync(peer, campArea, sequence, token, returnedAssets);
                    else
                        await TeleportPeerToCampAsync(peer, campArea, token, returnedAssets);
                }

                if (flushRewards && HasPendingRewards(peer))
                    await FlushPendingRewardsIfReadyAsync(peer, useDirectInitiatorSend ? sequence : (ushort)0, token);
            }

            if (initiator is not null)
                await BroadcastCampVisibilityAsync(initiator, memberSessions, campArea, sequence, token);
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

        internal async ValueTask HandleTownEntrySyncAsync(ushort sequence, RouteContext context, CancellationToken token)
        {
            if (!IsRaid8LobbyChannel(context.ChannelId))
                return;
            if (TryGetSelectedCharacter(context) is not { } selectedChar)
                return;

            // 进巴卡尔大厅/营地时若角色因上次阵亡掉线遗留持久化 Hp==0，立即归一化恢复满血，防止再次进图被 Hp==0 静默拒绝
            if (context.ChannelId == _options.ChannelId
                && selectedChar is { Gameplay.Initialized: true, Gameplay.Progression.Hp: 0 }
                && context.Session.Snapshot.Get<LocalDungeonState>() is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
            {
                try
                {
                    await context.Session.SubmitAsync(new LocalRestoreTownVitalsCommand(), token);
                }
                catch (NotSupportedException)
                {
                    // 纯协议测试桩安全忽略
                }
            }

            byte[] n577List;
            lock (_gate)
                n577List = Client110BakalRaidPackets.RaidList110(BuildAllListRowsLocked());

            await SendNoticeAsync(context, Client110BakalRaidPackets.SearchReadyNoticeOpcode, sequence,
                Client110BakalRaidPackets.SearchReady(0), token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.RaidListNoticeOpcode, sequence, n577List, token);

            // 巴卡尔频道 82 进城同步一并下发 N1434(raidType=8)，确保客户端 g_RaidMgr+0x380 有合法初始值（频道 83 由开战模块统一权威下发）。
            if (context.ChannelId == _options.ChannelId)
            {
                await SendNoticeAsync(context, Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode, sequence,
                    Client110LegionPreBakalPackets.Notice1434SingleRaid(Client110BakalRaidPackets.RaidType), token);
            }

            // 掉线重登进特殊频道 83 存在两次 C120（Loading -> Ready）；
            // 仅在非 SpecialLobby Loading 态时执行断线保坑恢复，确保 TeleportToCampAsync 真正提交 Area 2 落盘且不被第 2 次 C120 覆写回 Area 1。
            var channelState = context.Session.Snapshot.Get<LocalChannelState>();
            if (channelState is not { Kind: LocalChannelKind.SpecialLobby, Ready: false })
                await TryRestoreDisconnectedMemberAsync(requestedWireRaidId: 0, sequence, context, acknowledgeRejoinPacket: null, token);
        }

        private ValueTask HandleDungeonEnterObservedAsync(ushort sequence, RouteContext context, CancellationToken token)
        {
            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            uint dungeonId = run?.Definition?.Id ?? run?.RequestedDungeon ?? 0;
            return PublishBakalDungeonEnteredAsync(dungeonId, sequence, context, token);
        }

        private static (uint DungeonId, uint LocationId, uint AwakenSymbol)[] ResolveDragonAwakeOrder(BakalRaidInstance raid)
        {
            uint seed = raid.WireRaidId ^ unchecked((uint)raid.StartedAtUnixSec);
            return (seed % 6u) switch
            {
                0u => [ThreeDragons[0], ThreeDragons[1], ThreeDragons[2]],
                1u => [ThreeDragons[0], ThreeDragons[2], ThreeDragons[1]],
                2u => [ThreeDragons[1], ThreeDragons[0], ThreeDragons[2]],
                3u => [ThreeDragons[1], ThreeDragons[2], ThreeDragons[0]],
                4u => [ThreeDragons[2], ThreeDragons[0], ThreeDragons[1]],
                _ => [ThreeDragons[2], ThreeDragons[1], ThreeDragons[0]]
            };
        }

        private async ValueTask PublishBakalDungeonEnteredAsync(
            uint dungeonId,
            ushort sequence,
            RouteContext context,
            CancellationToken token,
            BakalDirectMoveReservation? reservation = null)
        {
            if (!_dungeonsById.TryGetValue(dungeonId, out var spec))
                return;

            var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
            uint resolvedLocation = ResolveBakalDungeonLocation(currentRun, spec.MapLocationId);
            var outbound = new List<(ushort Opcode, byte[] Body)>();
            List<Guid> memberSessions = [];
            List<(Guid SessionId, uint RemainingPotionCount)> partyPotionSync = [];
            bool enteredSafeSupplyRoom = HasSafeHubRoomAtOrigin(dungeonId)
                && currentRun?.Room is { X: 0, Y: 0 };

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid) || raid.StateRaw != RaidStateRunning)
                    return;
                if (reservation is not null && !reservation.IsCommittedPartyCurrentLocked())
                    return;
                var member = raid.FindMember(context.Session.Id);
                if (!TryGetMemberParty(raid, member, out var party))
                    return;

                if (enteredSafeSupplyRoom)
                    party.TryEnsureGuaranteeReviveCoins(raid.IsHard, _options.GuaranteePartyCoinCount);
                foreach (var pm in raid.Members)
                {
                    if (pm.PartyIndex == member!.PartyIndex)
                    {
                        if (enteredSafeSupplyRoom && pm.RemainingPotionCount < _options.GuaranteePartyPotionCount)
                            pm.RemainingPotionCount = _options.GuaranteePartyPotionCount;
                        partyPotionSync.Add((pm.SessionId, pm.RemainingPotionCount));
                    }
                }

                long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                bool wasInPalace = reservation is not null
                    ? reservation.LeftPalace
                    : party.ActiveDungeonId == BakalPalaceDungeonId;
                bool palaceRetryRecorded = reservation is not null
                    ? reservation.PalaceRetryRecorded
                    : SetBakalPartyDungeonLocked(raid, party, dungeonId, resolvedLocation, nowSec);

                outbound.Add((Client110BakalRaidPackets.PartyInfoNoticeOpcode, BuildPartyInfoN2293(raid)));
                outbound.Add((Client110BakalRaidPackets.ParticipationNoticeOpcode, BuildParticipationN571(raid)));
                outbound.Add((Client110BakalRaidPackets.DungeonStateNoticeOpcode,
                    Client110BakalRaidPackets.DungeonState(dungeonId, DungeonStateOpen)));
                if (dungeonId == BakalPalaceDungeonId
                    && BuildPalaceCombatTimerN583Locked(raid, nowSec) is { } palaceTimerN583)
                {
                    outbound.Add((Client110BakalRaidPackets.TimerNoticeOpcode, palaceTimerN583));
                }
                else if (wasInPalace && dungeonId != BakalPalaceDungeonId)
                {
                    outbound.Add((Client110BakalRaidPackets.TimerNoticeOpcode, BuildClearPalaceCombatTimerN583()));
                }
                if (palaceRetryRecorded)
                {
                    outbound.Add((Client110BakalRaidPackets.RaidChangedNoticeOpcode,
                        Client110BakalRaidPackets.RaidChanged110Members(raid.WireRaidId, BuildMembers110(raid))));
                }

                bool symbolsChanged = false;
                var extraMonsterUpdates = new List<Client110BakalMonsterInfoView>();

                // 对齐 bakal.etc：首次进入 4 门将图之一触发三龙苏醒机制（困难全唤醒；普通 0s / +900s / +1800s 依次唤醒）
                if (IsGatekeeperDungeon(dungeonId) && !raid.HatcheryFirstEntered)
                {
                    raid.HatcheryFirstEntered = true;
                    var order = ResolveDragonAwakeOrder(raid);
                    int delayStep = 0;
                    for (int i = 0; i < order.Length; i++)
                    {
                        var (dId, dLoc, dSym) = order[i];
                        if (raid.ClearedDungeons.Contains(dId))
                            continue;
                        if (raid.Symbols.TryGetValue(dSym, out uint already) && already != 0u)
                            continue;

                        if (raid.IsHard || delayStep == 0)
                        {
                            raid.Symbols[dSym] = 1u;
                            raid.DragonAwakeScheduledUnixSec.Remove(dId);
                            raid.DragonLastAngerTickUnixSec[dId] = nowSec;
                            symbolsChanged = true;
                            if (raid.MonstersByLocation.TryGetValue(dLoc, out var dMon))
                            {
                                dMon.ObjectState = MonsterStateActive;
                                extraMonsterUpdates.Add(dMon.ToView());
                            }
                            outbound.Add((Client110BakalRaidPackets.BattleLogNoticeOpcode,
                                Client110BakalRaidPackets.BakalBattleLogN2297(
                                    new Client110BakalBattleLogView(MsgType: 3, PartyIconIndex: 4, Param0: dLoc))));
                        }
                        else
                        {
                            raid.DragonAwakeScheduledUnixSec[dId] = nowSec + delayStep * 900L;
                        }
                        delayStep++;
                    }
                }

                // 提前进入未苏醒的龙房（100003150/3151/3152）立即唤醒该龙；已击杀空房禁止再次置位污染符号
                if (!raid.ClearedDungeons.Contains(dungeonId)
                    && TryGetDragonAwakenSymbolByDungeon(dungeonId, out uint awakenSym)
                    && (!raid.Symbols.TryGetValue(awakenSym, out uint prevAwaken) || prevAwaken == 0u))
                {
                    raid.Symbols[awakenSym] = 1u;
                    raid.DragonAwakeScheduledUnixSec.Remove(dungeonId);
                    raid.DragonLastAngerTickUnixSec[dungeonId] = nowSec;
                    symbolsChanged = true;
                }

                if (symbolsChanged && BuildChangedSymbolsN570Locked(raid) is { } enterChangedSymbolsN570)
                    outbound.Add((Client110BakalRaidPackets.SymbolsNoticeOpcode, enterChangedSymbolsN570));

                // 进图只写 ObjectState=0，绝不重置已存在的残血 HpPer10000（跨队接力完整继承剩余血量）
                if (raid.MonstersByLocation.TryGetValue(resolvedLocation, out var mon))
                {
                    mon.ObjectState = MonsterStateActive;
                    if (!extraMonsterUpdates.Any(v => v.Location == resolvedLocation))
                        extraMonsterUpdates.Insert(0, mon.ToView());
                }
                if (extraMonsterUpdates.Count > 0)
                {
                    outbound.Add((Client110BakalRaidPackets.MonsterInfoNoticeOpcode,
                        Client110BakalRaidPackets.BakalMonsterInfoN2294(extraMonsterUpdates)));
                }
                memberSessions = raid.Members.Select(m => m.SessionId).ToList();
            }

            foreach (var (opcode, body) in outbound)
                await SendNoticeAsync(context, opcode, sequence, body, token);
            BroadcastBatchToMembers(context, memberSessions, outbound);
            if (partyPotionSync.Count > 0)
                await SyncPartyPotionCountsAsync(context, sequence, partyPotionSync, token);
        }

        private static bool IsBakalRoomPublishedLocked(BakalPartyState party, Guid sessionId, byte x, byte y)
            => party.CreatedRoomsBySession.TryGetValue(sessionId, out var rooms) && rooms.Contains((x, y));

        private bool TryQueueBakalIndividualRoomLocked(
            RouteContext receiver, BakalPartyState party, Guid runId, byte x, byte y,
            IReadOnlyList<byte[]> createFrames, IReadOnlyList<byte[]> cachedFrames)
        {
            Guid sessionId = receiver.Session.Id;
            bool published = IsBakalRoomPublishedLocked(party, sessionId, x, y);
            if (receiver.TrySendBatch is not { } enqueue
                || !enqueue(published ? cachedFrames : createFrames, IsCurrentRecipient))
                return false;
            // The first complete create batch and all following cached projections enter one FIFO.
            party.MarkRoomCreatedForSession(sessionId, x, y);
            return true;

            bool IsCurrentRecipient()
            {
                lock (_gate)
                {
                    return receiver.Session.Snapshot.Active
                        && receiver.Session.Snapshot.Get<LocalDungeonState>()?.RunId == runId
                        && party.ActiveRunId == runId
                        && TryFindSessionRaidLocked(sessionId, out var raid)
                        && raid.FindMember(sessionId) is { } member
                        && TryGetMemberParty(raid, member, out var currentParty)
                        && ReferenceEquals(currentParty, party);
                }
            }
        }

        private bool OwnsBakalIndividualRoomMoveLocked(
            RouteContext context, BakalPartyState expectedParty, LocalDungeonState movedRun)
        {
            Guid sessionId = context.Session.Id;
            return TryFindSessionRaidLocked(sessionId, out var raid)
                && raid.FindMember(sessionId) is { } member
                && TryGetMemberParty(raid, member, out var party)
                && ReferenceEquals(party, expectedParty) && party.ActiveRunId == movedRun.RunId
                && !party.CampRetreatInProgress
                && context.Session.Snapshot.Get<LocalDungeonState>() is { Room: { } room } current
                && current.RunId == movedRun.RunId && room.X == movedRun.Room?.X && room.Y == movedRun.Room?.Y;
        }

        private async ValueTask<bool> PublishBakalIndividualSelfRoomAsync(
            RouteContext context, BakalPartyState party, LocalDungeonOutcome outcome, byte ownSlot, ushort sequence,
            CancellationToken token, ReadOnlyMemory<byte> roomExtension = default)
        {
            LocalDungeonState run = outcome.Run;
            var room = run.Room ?? throw new InvalidOperationException("Bakal room projection has no committed target.");
            Guid sessionId = context.Session.Id;
            if (context.TrySendBatch is null)
            {
                bool published;
                lock (_gate)
                {
                    if (!OwnsBakalIndividualRoomMoveLocked(context, party, run))
                        return false;
                    published = IsBakalRoomPublishedLocked(party, sessionId, room.X, room.Y);
                }
                await Client110DungeonModule.SendRoomAsync(outcome, context, sequence, token,
                    recipientSlot: ownSlot, roomExtension: roomExtension, createRoomOverride: !published);
                lock (_gate)
                {
                    if (OwnsBakalIndividualRoomMoveLocked(context, party, run))
                        party.MarkRoomCreatedForSession(sessionId, room.X, room.Y);
                }
                return true;
            }

            var createBatch = await CaptureMoveFramesAsync(create: true);
            var cachedBatch = await CaptureMoveFramesAsync(create: false);
            lock (_gate)
            {
                if (!OwnsBakalIndividualRoomMoveLocked(context, party, run))
                    return false;
                if (!TryQueueBakalIndividualRoomLocked(context, party, run.RunId, room.X, room.Y, createBatch, cachedBatch))
                    throw new IOException("Bakal self room projection could not be queued.");
                return true;
            }

            async ValueTask<byte[][]> CaptureMoveFramesAsync(bool create)
            {
                var frames = new List<byte[]>(3);
                var capture = context with
                {
                    SendAsync = (frame, _) =>
                    {
                        frames.Add(frame);
                        return ValueTask.CompletedTask;
                    }
                };
                await Client110DungeonModule.SendRoomAsync(outcome, capture, sequence, token,
                    recipientSlot: ownSlot, roomExtension: roomExtension, createRoomOverride: create);
                return frames.ToArray();
            }
        }

        private async ValueTask HandleDungeonRoomMovedObservedAsync(
            ushort sequence,
            RouteContext context,
            CancellationToken token,
            bool? partyLocationChanged,
            ReadOnlyMemory<byte> roomExtension = default)
        {
            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            if (run is not { Definition.Id: var dungeonId, Room: { MapId: var mapId, X: var roomX, Y: var roomY } }
                || !_dungeonsById.ContainsKey(dungeonId))
            {
                return;
            }
            bool hasLocationSlot = MapIdToLocationSlot.TryGetValue(mapId, out uint nextSlot);

            BakalPartyState? changedParty = null;
            List<(Guid SessionId, byte? RecipientSlot)> samePartyPeers = [];
            ImmutableArray<LocalDungeonMonster> roomInvaderMonsters = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw == RaidStateRunning
                    && raid.FindMember(context.Session.Id) is { } member
                    && TryGetMemberParty(raid, member, out var party)
                    && !party.CampRetreatInProgress
                    && context.Session.Snapshot.Get<LocalDungeonState>()?.RunId == run.RunId)
                {
                    if (hasLocationSlot)
                    {
                        if (partyLocationChanged is null && party.CurrentLocation != nextSlot)
                        {
                            party.CurrentLocation = nextSlot;
                            party.ActiveDungeonId = dungeonId;
                            partyLocationChanged = true;
                        }
                        if (partyLocationChanged == true && party.CurrentLocation == nextSlot)
                            changedParty = party;
                    }
                    roomInvaderMonsters = GetActiveInvaderMonstersForMapIdLocked(raid, mapId);
                    // [individual map movement] 副本（正殿/三龙/布洛娜）允许单人独立进出机制房（搬陨石/九宫格试炼等），
                    // 严禁在此把其余在线队友强拉切房（已在 TryHandleBakalMoveRoomAsync 广播 moverSlot N29 同步角色迁移）；
                    // 仅对非独立切房副本（走廊/门将等）保持全队同步推进滞后队友。
                    if (run.Definition?.IndividualMapMovement != true)
                    {
                        samePartyPeers = raid.Members
                            .Where(m => m.PartyIndex == member.PartyIndex && m.SessionId != context.Session.Id)
                            .Select(m => (m.SessionId, ResolvePartyRecipientSlotLocked(raid, m)))
                            .ToList();
                    }
                }
            }

            for (int i = 0; i < samePartyPeers.Count; i++)
            {
                var (peerSessionId, peerRecipientSlot) = samePartyPeers[i];
                var peer = context.OnlinePeer(peerSessionId);
                if (peer is null || !peer.Session.Snapshot.Active)
                    continue;
                var peerRun = peer.Session.Snapshot.Get<LocalDungeonState>();
                if (peerRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var peerDungeonId, Room: { X: var px, Y: var py } }
                    && peerDungeonId == dungeonId
                    && (px != roomX || py != roomY))
                {
                    try
                    {
                        if (peerRun.Phase == LocalDungeonPhase.Loading)
                            await peer.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                        var moveEffect = await peer.Session.SubmitAsync(
                            new LocalDungeonMoveCommand(roomX, roomY)
                            {
                                PartyFollower = peerRun.Death is not null,
                                ExtraRoomMonsters = roomInvaderMonsters
                            },
                            token);
                        if (moveEffect.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.RoomStarted } peerMoved
                            && peer.TrySendBatch is not null)
                        {
                            var roomFrames = new List<byte[]>(4);
                            var captureCtx = Client110DungeonModule.WithBridgeFlag(peer) with
                            {
                                SendAsync = (frame, _) =>
                                {
                                    var decoded = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient);
                                    if (!(decoded.Class == 1 && decoded.Opcode == 45))
                                        roomFrames.Add(frame);
                                    return ValueTask.CompletedTask;
                                }
                            };
                            await Client110DungeonModule.SendRoomAsync(
                                peerMoved,
                                captureCtx,
                                sequence: 0,
                                token,
                                recipientSlot: peerRecipientSlot,
                                roomExtension: roomExtension);
                            if (roomFrames.Count > 0)
                                peer.TrySendBatchChunked(roomFrames, () => peer.Session.Snapshot.Active);
                        }
                    }
                    catch (NotSupportedException) { }
                    catch (InvalidDataException) { }
                }
            }

            if (changedParty is null)
                return;

            byte[] n2293;
            List<Guid> memberSessions;
            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    || raid.StateRaw != RaidStateRunning
                    || raid.FindMember(context.Session.Id) is not { } member
                    || !TryGetMemberParty(raid, member, out var party)
                    || party != changedParty || party.CampRetreatInProgress || party.CurrentLocation != nextSlot
                    || context.Session.Snapshot.Get<LocalDungeonState>()?.RunId != run.RunId)
                    return;
                n2293 = BuildPartyInfoN2293(raid);
                memberSessions = raid.Members.Select(m => m.SessionId).ToList();
            }
            BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.PartyInfoNoticeOpcode, n2293);
            await SendNoticeAsync(context, Client110BakalRaidPackets.PartyInfoNoticeOpcode, sequence, n2293, token);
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
        /// 小队全员回到营地安全态后，若存在因战斗期间跳过 N9 发布或断线重连延迟挂起的小队刷新（PendingRosterRefresh），
        /// 立即统一补发 N11 -> N9 -> N11 -> N26 -> N153，完成营地重连汇合。
        /// </summary>
        private async ValueTask FlushPendingPartyRosterOnCampReturnAsync(
            RouteContext context,
            byte partyIndex,
            ushort sequence,
            CancellationToken token)
        {
            BakalPartyProjectionSnapshot? pendingSnap = null;
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote
                    && partyIndex is >= 1 and <= 3
                    && raid.Parties[partyIndex - 1].PendingRosterRefresh)
                {
                    pendingSnap = CapturePartyProjectionLocked(raid, partyIndex);
                }
            }
            if (pendingSnap is not null)
                await PublishPartyRosterIfSafeAsync(pendingSnap, context, onlinePeers: null, sequence, token);
        }

        private static async ValueTask<LocalAssetsSnapshot?> ReturnPeerActiveDungeonIfAnyAsync(
            RouteContext peer,
            CancellationToken token,
            Guid? expectedRunId = null)
        {
            var activeRun = peer.Session.Snapshot.Get<LocalDungeonState>();
            if (activeRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                || expectedRunId is { } expected && activeRun.RunId != expected)
                return null;

            // 严格对齐 Client110DungeonModule.ProjectRevivalAsync / LocalDeathLifecycle / Client110LegionPreBakalModule：
            // 仅提交 LocalDungeonReturnCommand 退出副本并保留 LocalTownRecovery 屏障，绝不在 N23/N24 之前提前调
            // EnsureTownRecoveryConfirmedAsync（否则提前灌入 45 帧 N2/N14/N120 并清空屏障，导致队友客户端卡死在副本无法回城）。
            try
            {
                if (activeRun.Phase == LocalDungeonPhase.Loading)
                    await peer.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                if (expectedRunId is { } expectedAfterLoad
                    && peer.Session.Snapshot.Get<LocalDungeonState>()?.RunId != expectedAfterLoad)
                    return null;
                var effect = await peer.Session.SubmitAsync(new LocalDungeonReturnCommand(), token);
                return effect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Returned, Assets: var assets }
                    ? assets
                    : null;
            }
            catch (NotSupportedException)
            {
                return null;
            }
        }

        private static async ValueTask<LocalAssetsSnapshot?> ReturnActiveDungeonIfAnyAsync(
            RouteContext context,
            ushort sequence,
            CancellationToken token)
        {
            _ = sequence;
            var activeRun = context.Session.Snapshot.Get<LocalDungeonState>();
            if (activeRun is not { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                return null;

            try
            {
                if (activeRun.Phase == LocalDungeonPhase.Loading)
                    await context.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                var effect = await context.Session.SubmitAsync(new LocalDungeonReturnCommand(), token);
                return effect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Returned, Assets: var assets }
                    ? assets
                    : null;
            }
            catch (NotSupportedException)
            {
                // 纯协议单测桩安全忽略
                return null;
            }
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

        private async ValueTask TeleportToCampAsync(
            RouteContext targetContext,
            ushort targetArea,
            ushort sequence,
            CancellationToken token,
            LocalAssetsSnapshot? returnedAssets = null,
            Action? onTownNoticeSent = null,
            BakalCardCompletion? inRoomEnding = null)
        {
            const ushort CampX = 480;
            const ushort CampY = 240;

            var channel = targetContext.Session.Snapshot.Get<LocalChannelState>();
            if (channel is { Kind: LocalChannelKind.SpecialLobby, Ready: true }
                && channel.SpecialChannelId == _options.ChannelId)
            {
                try
                {
                    await targetContext.Session.SubmitAsync(
                        new LocalSpecialLobbyTeleportCommand(_options.TownId, targetArea, CampX, CampY, 0),
                        token);
                }
                catch (NotSupportedException)
                {
                    // Unit-test harnesses without LocalEntryExecutor skip session-state teleport safely.
                }
            }

            if (TryGetSelectedCharacter(targetContext) is { } character)
            {
                var movedView = LocalEntryModule.View(character) with
                {
                    Town = checked((byte)_options.TownId),
                    Area = checked((byte)targetArea),
                    X = CampX,
                    Y = CampY,
                    Direction = 0,
                    AreaState = 0
                };
                if (inRoomEnding is not null && targetContext.SendCompletedAsync is not null && targetContext.TrySendProjection is not null)
                    await PublishInRoomMovieAndCampAsync(targetContext, inRoomEnding, sequence,
                        EncodeNotice(LocalEntryPackets.AreaOpcode, sequence, Client110EntryPackets.Area(movedView)),
                        EncodeNotice(LocalEntryPackets.TownOpcode, sequence, Client110EntryPackets.Town(movedView)), token);
                else
                {
                    await SendNoticeAsync(targetContext, LocalEntryPackets.AreaOpcode, sequence, Client110EntryPackets.Area(movedView), token);
                    await SendNoticeAsync(targetContext, LocalEntryPackets.TownOpcode, sequence, Client110EntryPackets.Town(movedView), token);
                }
                onTownNoticeSent?.Invoke();
                if (returnedAssets is not null)
                    await SendNoticeAsync(targetContext, 13, sequence, Client110DungeonModule.BuildBagN13(returnedAssets), token);
            }
        }

        private async ValueTask TeleportPeerToCampAsync(
            RouteContext peer,
            ushort targetArea,
            CancellationToken token,
            LocalAssetsSnapshot? returnedAssets = null)
        {
            const ushort CampX = 480;
            const ushort CampY = 240;

            var channel = peer.Session.Snapshot.Get<LocalChannelState>();
            if (channel is { Kind: LocalChannelKind.SpecialLobby, Ready: true }
                && channel.SpecialChannelId == _options.ChannelId)
            {
                try
                {
                    await peer.Session.SubmitAsync(
                        new LocalSpecialLobbyTeleportCommand(_options.TownId, targetArea, CampX, CampY, 0),
                        token);
                }
                catch (NotSupportedException)
                {
                    // Ignore in isolated harnesses.
                }
            }

            if (TryGetSelectedCharacter(peer) is { } character && peer.TrySendBatch is { } enqueue)
            {
                var movedView = LocalEntryModule.View(character) with
                {
                    Town = checked((byte)_options.TownId),
                    Area = checked((byte)targetArea),
                    X = CampX,
                    Y = CampY,
                    Direction = 0,
                    AreaState = 0
                };
                var frames = new List<byte[]>(3)
                {
                    EncodeNotice(LocalEntryPackets.AreaOpcode, 0, Client110EntryPackets.Area(movedView)),
                    EncodeNotice(LocalEntryPackets.TownOpcode, 0, Client110EntryPackets.Town(movedView))
                };
                if (returnedAssets is not null)
                    frames.Add(EncodeNotice(13, 0, Client110DungeonModule.BuildBagN13(returnedAssets)));
                enqueue(frames, () => peer.Session.Snapshot.Active);
            }
        }

        private async ValueTask BroadcastCampVisibilityAsync(
            RouteContext sender,
            IReadOnlyList<Guid> memberSessions,
            ushort campArea,
            ushort sequence,
            CancellationToken token)
        {
            if (memberSessions.Count < 2)
                return;

            byte channelByte = SafeChannelByte(_options.ChannelId);
            var present = new List<(RouteContext Context, LocalCharacter Character, LocalCharacterView View)>(memberSessions.Count);
            for (int i = 0; i < memberSessions.Count; i++)
            {
                Guid sid = memberSessions[i];
                var peer = sid == sender.Session.Id ? sender : sender.OnlinePeer(sid);
                if (peer is null || !peer.Session.Snapshot.Active)
                    continue;
                if (peer.Session.Snapshot.Get<LocalDungeonState>() is { Phase: not LocalDungeonPhase.Idle })
                    continue;
                if (peer.Session.Snapshot.Get<LocalAccountSnapshot>() is { } peerAccount
                    && peer.Session.Snapshot.Get<LocalTownRecovery>()?.Current(peerAccount) == true)
                    continue;
                if (TryGetSelectedCharacter(peer) is not { } ch)
                    continue;
                var pos = peer.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Position: { } lobbyPos }
                    ? lobbyPos
                    : new LocalTownPoint(_options.TownId, campArea, 480, 240, 0);
                if (pos.Town != _options.TownId || pos.Area != campArea)
                    continue;
                var view = LocalEntryModule.View(ch) with
                {
                    ServerGroup = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup,
                    Channel = channelByte,
                    Town = checked((byte)pos.Town),
                    Area = checked((byte)pos.Area),
                    X = pos.X,
                    Y = pos.Y,
                    Direction = pos.Direction,
                    AreaState = (byte)(ch.State | 1)
                };
                present.Add((peer, ch, view));
            }

            if (present.Count < 2)
                return;

            for (int i = 0; i < present.Count; i++)
            {
                var viewer = present[i];
                var batch = new List<byte[]>((present.Count - 1) * 2);
                for (int j = 0; j < present.Count; j++)
                {
                    if (i == j) continue;
                    var other = present[j];
                    ushort seq = viewer.Context.Session == sender.Session ? sequence : (ushort)0;
                    batch.Add(EncodeNotice(
                        LocalEntryPackets.RosterOpcode,
                        seq,
                        LocalActorProjection.Client110Mode0(viewer.Context, other.Context.Session.Snapshot, other.View)));
                    batch.Add(EncodeNotice(
                        LocalEntryPackets.AreaOpcode,
                        seq,
                        Client110EntryPackets.Area(other.View)));
                }
                if (batch.Count == 0) continue;
                if (viewer.Context.Session == sender.Session)
                {
                    for (int k = 0; k < batch.Count; k++)
                        await viewer.Context.SendAsync(batch[k], token);
                }
                else if (viewer.Context.TrySendBatch is not null)
                {
                    var targetViewer = viewer.Context;
                    targetViewer.TrySendBatchChunked(batch, () => targetViewer.Session.Snapshot.Active);
                }
            }
        }

        private async ValueTask HandleCampAreaSyncObservedAsync(ushort sequence, RouteContext context, CancellationToken token)
        {
            var character = TryGetSelectedCharacter(context);
            if (character is null)
                return;

            // SpecialLobby（频道 83）下持久化 character.Town 保留普通城镇，真实坐标位于 LocalChannelState.Position。
            var specialPos = context.Session.Snapshot.Get<LocalChannelState>() is
            {
                Kind: LocalChannelKind.SpecialLobby,
                Position: { } pos
            } && pos.Town == _options.TownId ? pos : null;

            ushort effectiveTown = specialPos?.Town ?? checked((ushort)character.Town);
            ushort effectiveArea = specialPos?.Area ?? checked((ushort)character.Area);
            if (effectiveTown != _options.TownId)
                return;

            uint? campLoc = effectiveArea switch
            {
                Client110BakalRaidPackets.MainBaseAreaId => Client110BakalRaidPackets.MainBaseLocationId,
                Client110BakalRaidPackets.NorthBaseAreaId => Client110BakalRaidPackets.NorthBaseLocationId,
                Client110BakalRaidPackets.SouthBaseAreaId => Client110BakalRaidPackets.SouthBaseLocationId,
                _ => null
            };
            if (campLoc is not uint loc)
                return;

            byte[]? n2293 = null;
            byte[]? clearPalaceTimerOnTownSync = null;
            byte[]? palaceRetryN578OnTownSync = null;
            List<Guid> memberSessions = [];
            List<(Guid SessionId, uint RemainingPotionCount)> restoredPotions = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote)
                {
                    var member = raid.FindMember(context.Session.Id);
                    if (TryGetMemberParty(raid, member, out var party))
                    {
                        if (member!.RemainingPotionCount < _options.GuaranteePartyPotionCount)
                        {
                            member.RemainingPotionCount = _options.GuaranteePartyPotionCount;
                            restoredPotions.Add((member.SessionId, member.RemainingPotionCount));
                        }
                        bool anyOtherStillInDungeon = raid.Members.Any(m =>
                            m.PartyIndex == member.PartyIndex
                            && m.SessionId != context.Session.Id
                            && context.OnlinePeer(m.SessionId) is { } peer
                            && peer.Session.Snapshot.Active
                            && peer.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var dId }
                            && _dungeonsById.ContainsKey(dId));
                        bool coinsRestored = !anyOtherStillInDungeon
                            && party.TryEnsureGuaranteeReviveCoins(raid.IsHard, _options.GuaranteePartyCoinCount);
                        if (!anyOtherStillInDungeon && (party.CurrentLocation != loc || party.ActiveDungeonId != 0 || coinsRestored))
                        {
                            long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                            uint prevActive = party.ActiveDungeonId;
                            if (prevActive == BakalPalaceDungeonId
                                && !raid.ClearedDungeons.Contains(BakalPalaceDungeonId)
                                && RecordPalaceRetryCooldownLocked(raid, member.PartyIndex, nowSec))
                            {
                                palaceRetryN578OnTownSync = Client110BakalRaidPackets.RaidChanged110Members(raid.WireRaidId, BuildMembers110(raid));
                            }
                            else if (IsDragonLordDungeon(prevActive))
                                ResetDragonAngerTimerOnRetreatLocked(raid, prevActive, nowSec);

                            party.CurrentLocation = loc;
                            party.ActiveDungeonId = 0;
                            party.PendingPeerMovesBySession.Clear();
                            party.ClearPendingPhase2Publish();
                            party.PalaceEnteredUnixSec = 0;
                            if (prevActive == BakalPalaceDungeonId)
                                clearPalaceTimerOnTownSync = BuildClearPalaceCombatTimerN583();
                            foreach (var pm in raid.Members)
                            {
                                if (pm.PartyIndex == member.PartyIndex && pm.RemainingPotionCount < _options.GuaranteePartyPotionCount)
                                {
                                    pm.RemainingPotionCount = _options.GuaranteePartyPotionCount;
                                    restoredPotions.Add((pm.SessionId, pm.RemainingPotionCount));
                                }
                            }
                            n2293 = BuildPartyInfoN2293(raid);
                            memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                        }
                    }
                }
            }

            if (n2293 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.PartyInfoNoticeOpcode, sequence, n2293, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.PartyInfoNoticeOpcode, n2293);
            }
            if (clearPalaceTimerOnTownSync is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.TimerNoticeOpcode, sequence, clearPalaceTimerOnTownSync, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.TimerNoticeOpcode, clearPalaceTimerOnTownSync);
            }
            if (palaceRetryN578OnTownSync is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.RaidChangedNoticeOpcode, sequence, palaceRetryN578OnTownSync, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.RaidChangedNoticeOpcode, palaceRetryN578OnTownSync);
            }
            if (restoredPotions.Count > 0)
                await SyncPartyPotionCountsAsync(context, sequence, restoredPotions, token);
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

        // ---------------------------------------------------------------------
        // 快照与封包构造（锁内调用）
        // ---------------------------------------------------------------------

    }
}
