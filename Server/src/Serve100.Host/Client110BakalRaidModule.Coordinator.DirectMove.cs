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
            bool resetHardOpening = false;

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
                                        resetHardOpening = raid.IsHard;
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
                // 对齐 DNF.exe 与军团多人同屏已验证帧序（Client110LegionPreBakalModule.PartyEntry.cs）：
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
                if (resetHardOpening)
                    await SendNoticeAsync(ctx110, Client110BakalRaidPackets.SymbolsNoticeOpcode, packet.Sequence, HardOpeningNotice(false), token);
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
                        entryRoomExtension,
                        hardOpening: resetHardOpening ? false : null);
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
            ReadOnlyMemory<byte> entryRoomExtension = default,
            bool? hardOpening = null)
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
            if (hardOpening is { } opening)
                captured.Add(EncodeNotice(Client110BakalRaidPackets.SymbolsNoticeOpcode, 0, HardOpeningNotice(opening)));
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
    }
}
