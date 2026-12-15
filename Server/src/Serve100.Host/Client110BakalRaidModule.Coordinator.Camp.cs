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
    }
}
