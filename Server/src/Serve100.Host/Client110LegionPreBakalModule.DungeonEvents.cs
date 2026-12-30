using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110LegionPreBakalModule
{
    // -------------------------------------------------------------------------
    // Gentle Pass-Through Wrapper (C4/C15/C16/C35/C36/C37/C39/C45/C72/C117)
    // Zero side-effects on ordinary channels & ordinary dungeons!
    // -------------------------------------------------------------------------

    private sealed partial class PassThroughSyncWrapper(IFrameHandler inner, RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            int channelBefore = ResolveActiveChannelType(context);
            bool inManagedBefore = IsInManagedDungeon(context, runtime.Catalog, out uint dungeonBefore);
            bool clearedBefore = context.Session.Snapshot.Get<LocalDungeonState>()?.DungeonCleared == true;

            // 快速判定是否与频道 81/84/83/91 或对应副本相关；完全无关时 100% 透传零介入！
            uint? requestedDungeon = TryPeekRequestedDungeon(packet);
            bool requestedManaged = requestedDungeon is uint reqId
                && (runtime.Catalog.Ispins.IsLegionDungeon(reqId)
                    || runtime.Catalog.DimensionCloister.IsCloisterDungeon(reqId)
                    || runtime.Catalog.DuskyIsland.IsDuskyDungeon(reqId)
                    || reqId == runtime.Catalog.PreBakal.DungeonId);

            // 机械崛起：开战（ch82, 100003219）进图门禁（超时/撤退重进冷却）与多人组队 N26 Host + 整队共进 + 已清房间进度继承
            if (packet.Opcode is 15 or 16
                && requestedDungeon == runtime.Catalog.PreBakal.DungeonId
                && TryGetCharacter(context, out var preAccount, out var preCharacter))
            {
                var preScope = ResolvePartyScope(runtime, context, preAccount, preCharacter);
                if (await TryHandlePreBakalTimeoutAsync(preScope, context, packet.Sequence, runtime, token))
                {
                    byte[] timeoutReject = packet.Opcode == 16
                        ? Client110DungeonPackets.EnterRejected(4)
                        : Client110DungeonPackets.SelectRejected(4);
                    await SendAckFrameAsync(context, packet.Opcode, packet.Sequence, timeoutReject, token);
                    return new("Client110PreBakalTimeoutEntryRejected");
                }

                uint nowUnix = checked((uint)Math.Max(0L, runtime.Clock().ToUnixTimeSeconds()));
                uint cooldownRemain = 0u;
                lock (preScope.AuthoritativeState.SyncRoot)
                {
                    if (runtime.StrictGates
                        && preScope.AuthoritativeState.PreBakalState == PreBakalStateInProgress
                        && preScope.AuthoritativeState.PreBakalReenterCooldownEndUnix > nowUnix)
                    {
                        cooldownRemain = preScope.AuthoritativeState.PreBakalReenterCooldownEndUnix - nowUnix;
                    }
                }
                if (cooldownRemain > 0u)
                {
                    byte[] cdReject = packet.Opcode == 16
                        ? Client110DungeonPackets.EnterRejected(4)
                        : Client110DungeonPackets.SelectRejected(4);
                    await SendAckFrameAsync(context, packet.Opcode, packet.Sequence, cdReject, token);
                    await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement($"机械崛起：开战撤退冷却中，请等待 {cooldownRemain} 秒后再次入场。"), token);
                    return new("Client110PreBakalReenterCooldownRejected", $"remain={cooldownRemain}");
                }

                if (preScope.IsMultiMemberParty)
                {
                    if (!preScope.IsSenderLeader)
                    {
                        byte[] rejectBody = packet.Opcode == 16
                            ? Client110DungeonPackets.EnterRejected(4)
                            : Client110DungeonPackets.SelectRejected(4);
                        await SendAckFrameAsync(context, packet.Opcode, packet.Sequence, rejectBody, token);
                        await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement("仅队长可带领队伍进入机械崛起：开战。"), token);
                        return new("Client110PreBakalPartyEntryLeaderOnly");
                    }

                    if (packet.Opcode == 15)
                    {
                        var capturedSelect = new List<byte[]>();
                        var captureSelectCtx = context with
                        {
                            SendAsync = (frame, _) =>
                            {
                                capturedSelect.Add(frame);
                                return ValueTask.CompletedTask;
                            }
                        };
                        var selectResult = await inner.HandleAsync(packet, captureSelectCtx, token);
                        var ctxLeader110 = Client110DungeonModule.WithBridgeFlag(context);
                        bool injectedPartyPreN27 = false;
                        foreach (var frame in capturedSelect)
                        {
                            if (!injectedPartyPreN27)
                            {
                                var decoded = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient);
                                if (decoded.Class == 0 && decoded.Opcode == 27)
                                {
                                    // 对齐 LocalPartyDungeonHost 与 TryEnterManagedDungeonForPartyAsync：
                                    // 必须在 N27 之前向队长下发队友 N2(Mode0+PeerMode1)、全队 N3 与 N26 Host，
                                    // 确保撤退重进开战时客户端在 N27 前完成队友 CDungeonCharacter 与 Host 槽位注册。
                                    foreach (var member in preScope.OnlineMembers)
                                    {
                                        if (member.Context.Session == context.Session)
                                            continue;
                                        var peerView = LocalEntryModule.View(member.Character);
                                        await SendNoticeFrameAsync(
                                            ctxLeader110,
                                            2,
                                            packet.Sequence,
                                            LocalActorProjection.Client110Mode0(ctxLeader110, member.Context.Session.Snapshot, peerView),
                                            token);
                                        await SendNoticeFrameAsync(
                                            ctxLeader110,
                                            2,
                                            packet.Sequence,
                                            LocalActorProjection.Client110PeerMode1(ctxLeader110, member.Context.Session.Snapshot, member.Context.Session.Id, peerView),
                                            token);
                                    }
                                    foreach (var member in preScope.OnlineMembers)
                                    {
                                        await SendNoticeFrameAsync(
                                            ctxLeader110,
                                            3,
                                            packet.Sequence,
                                            LocalDungeonPackets.State(member.Character.Id),
                                            token);
                                    }
                                    await SendNoticeFrameAsync(
                                        ctxLeader110,
                                        26,
                                        packet.Sequence,
                                        LocalPartyP2pPackets.Host(preScope.LeaderSlot),
                                        token);
                                    injectedPartyPreN27 = true;
                                }
                            }
                            await context.SendAsync(frame, token);
                        }
                        return selectResult;
                    }

                    if (packet.Opcode == 16)
                    {
                        var captured = new List<byte[]>();
                        var captureCtx = context with
                        {
                            SendAsync = (frame, _) =>
                            {
                                captured.Add(frame);
                                return ValueTask.CompletedTask;
                            }
                        };
                        var enterResult = await inner.HandleAsync(packet, captureCtx, token);
                        bool enteredNow = IsInManagedDungeon(context, runtime.Catalog, out uint enteredId)
                            && enteredId == runtime.Catalog.PreBakal.DungeonId;

                        ImmutableArray<(byte X, byte Y)> inheritedCleared = [];
                        if (enteredNow)
                        {
                            var authState = preScope.AuthoritativeState;
                            lock (authState.SyncRoot)
                            {
                                if (!runtime.StrictGates && authState.PreBakalState != PreBakalStateInProgress)
                                {
                                    authState.ResetPreBakalBoard(runtime.Catalog.PreBakal, runtime.StrictGates);
                                    authState.PreBakalState = PreBakalStateInProgress;
                                    authState.PreBakalSubState = 1;
                                    authState.PreBakalStartedAtUtc = runtime.Clock();
                                    authState.PreBakalRunCounter++;
                                }
                                if (authState.ActivePartyRunToken == Guid.Empty)
                                    authState.ActivePartyRunToken = Guid.NewGuid();
                                inheritedCleared = authState.GetPreBakalClearedRoomsSnapshot();
                            }

                            var ctxLeader110 = Client110DungeonModule.WithBridgeFlag(context);
                            foreach (var member in preScope.OnlineMembers)
                            {
                                if (member.Context.Session == context.Session)
                                    continue;
                                var peerView = LocalEntryModule.View(member.Character);
                                await SendNoticeFrameAsync(
                                    ctxLeader110,
                                    2,
                                    packet.Sequence,
                                    LocalActorProjection.Client110Mode0(ctxLeader110, member.Context.Session.Snapshot, peerView),
                                    token);
                                await SendNoticeFrameAsync(
                                    ctxLeader110,
                                    2,
                                    packet.Sequence,
                                    LocalActorProjection.Client110PeerMode1(ctxLeader110, member.Context.Session.Snapshot, member.Context.Session.Id, peerView),
                                    token);
                            }
                            foreach (var member in preScope.OnlineMembers)
                            {
                                await SendNoticeFrameAsync(
                                    ctxLeader110,
                                    3,
                                    packet.Sequence,
                                    LocalDungeonPackets.State(member.Character.Id),
                                    token);
                            }
                            await SendNoticeFrameAsync(
                                ctxLeader110,
                                26,
                                packet.Sequence,
                                LocalPartyP2pPackets.Host(preScope.LeaderSlot),
                                token);
                        }

                        foreach (var frame in captured)
                            await context.SendAsync(frame, token);

                        if (enteredNow)
                        {
                            var ctxLeader110After = Client110DungeonModule.WithBridgeFlag(context);
                            foreach (var member in preScope.OnlineMembers)
                            {
                                await SendNoticeFrameAsync(
                                    ctxLeader110After,
                                    3,
                                    packet.Sequence,
                                    LocalDungeonPackets.State(member.Character.Id),
                                    token);
                            }
                            var leaderRun = context.Session.Snapshot.Get<LocalDungeonState>();
                            LocalDungeonPlanningIdentity? sharedIdentity = leaderRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                                ? new LocalDungeonPlanningIdentity(leaderRun.RunId, leaderRun.Seed, leaderRun.ActorFirst, leaderRun.StartedAtTimestamp)
                                : null;
                            foreach (var member in preScope.OnlineMembers)
                            {
                                if (member.Context.Session == context.Session)
                                    continue;
                                await EnterFollowerIntoManagedDungeonAsync(
                                    member.Context,
                                    runtime.Catalog.PreBakal.DungeonId,
                                    preScope.LeaderSlot,
                                    sharedIdentity,
                                    token,
                                    preScope);
                            }
                            if (!inheritedCleared.IsDefaultOrEmpty)
                                await SyncPreBakalClearedRoomsToPartyRunsAsync(preScope, inheritedCleared, markDungeonCleared: false, runtime.Catalog.PreBakal.DungeonId, token);
                            await BroadcastPreBakalPanelsAsync(preScope, context, packet.Sequence, runtime, token);
                        }
                        return enterResult;
                    }
                }
            }

            // 机械崛起：开战（100003219）已通过 C1645 自动回城后的滞后 C72，或军团本多人由队长带回准备房后的队员滞后 C72 幂等放行
            if (packet.Opcode == 72
                && !inManagedBefore
                && runtime.Catalog.IsLegionOrPreBakalChannel(channelBefore)
                && TryGetCharacter(context, out var postClearAccount, out var postClearChar))
            {
                var postScope = ResolvePartyScope(runtime, context, postClearAccount, postClearChar);
                if (channelBefore == runtime.Catalog.PreBakal.ChannelType)
                {
                    bool inRewardWindow;
                    lock (postScope.AuthoritativeState.SyncRoot)
                    {
                        inRewardWindow = postScope.AuthoritativeState.PreBakalState is PreBakalStateCleared or PreBakalStateReward;
                    }
                    if (inRewardWindow)
                    {
                        byte exitOpt = packet.Body.Length >= 2 ? packet.Body[1] : (byte)2;
                        await SendAckFrameAsync(context, 72, packet.Sequence, LocalDungeonSettlementPackets.Exit(1, exitOpt), token);
                        await BroadcastPreBakalPanelsAsync(postScope, context, packet.Sequence, runtime, token);
                        await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, runtime.GetOrCreateState(postClearAccount.Account, postClearChar.Id), runtime, token);
                        return new("Client110PreBakalPostReturnExitReplay");
                    }
                }
                else if (postScope.IsMultiMemberParty
                    && context.Session.Snapshot.Get<LocalTownRecovery>() is { } postRecovery
                    && postRecovery.Current(postClearAccount))
                {
                    byte exitOpt = packet.Body.Length >= 2 ? packet.Body[1] : (byte)2;
                    await SendAckFrameAsync(context, 72, packet.Sequence, LocalDungeonSettlementPackets.Exit(1, exitOpt), token);
                    await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, runtime.GetOrCreateState(postClearAccount.Account, postClearChar.Id), runtime, token);
                    return new("Client110LegionPostReturnExitReplay");
                }
            }

            // 机械崛起：开战副本内前置校验：超时失败结算、复活币上限校验（C41）、多人非队长禁止私自 C42 撤退
            uint? killedPreBakalMonsterCode = null;
            ushort? preBakalActor = null;
            int preBakalDeadActorsBefore = 0;
            int preBakalClearedRoomsBefore = 0;
            if (inManagedBefore && dungeonBefore == runtime.Catalog.PreBakal.DungeonId
                && TryGetCharacter(context, out var preActAccount, out var preActChar))
            {
                var preActScope = ResolvePartyScope(runtime, context, preActAccount, preActChar);
                if (packet.Opcode is 37 or 39 or 40 or 41 or 45 or 117
                    && await TryHandlePreBakalTimeoutAsync(preActScope, context, packet.Sequence, runtime, token))
                {
                    return new("Client110PreBakalTimedOut");
                }

                if (packet.Opcode == 42 && !clearedBefore && preActScope.IsMultiMemberParty && !preActScope.IsSenderLeader)
                {
                    await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement("机械崛起：开战中仅队长可带领队伍撤退。"), token);
                    return new("Client110PreBakalNonLeaderRetreatBlocked");
                }

                if (packet.Opcode == 41)
                {
                    bool coinExhausted;
                    lock (preActScope.AuthoritativeState.SyncRoot)
                    {
                        coinExhausted = preActScope.AuthoritativeState.PreBakalReviveCoinsUsed >= preActScope.AuthoritativeState.PreBakalReviveCoins;
                    }
                    if (coinExhausted)
                    {
                        await SendAckFrameAsync(context, 41, packet.Sequence, Client110DungeonPackets.ReviveRejected(), token);
                        await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement("机械崛起：开战全队复活币已耗尽，击杀隐藏目标可获得额外复活币。"), token);
                        return new("Client110PreBakalReviveCoinExhausted");
                    }
                }

                if (packet.Opcode == 39)
                {
                    try
                    {
                        var peekReport = Client110DungeonPackets.ReadMonsterDeath(packet.Body);
                        var peekRun = context.Session.Snapshot.Get<LocalDungeonState>();
                        if (peekRun?.Room is { } peekRoom)
                        {
                            preBakalDeadActorsBefore = peekRun.DeadActors.Count;
                            preBakalClearedRoomsBefore = peekRun.ClearedRooms.Count;
                            int actorBase = LocalDungeonNavigation.SceneActorBase(peekRun);
                            int monsterIdx = checked((int)peekReport.ActorKey) - actorBase;
                            if (monsterIdx >= 0 && monsterIdx < peekRoom.Monsters.Length && peekReport.ActorKey <= ushort.MaxValue)
                            {
                                preBakalActor = (ushort)peekReport.ActorKey;
                                killedPreBakalMonsterCode = peekRoom.Monsters[monsterIdx].Code;
                            }
                        }
                    }
                    catch (ProtocolException) { }
                }
            }

            // 多人军团/开战战斗与结算前置护航：
            // 1) 兼容未先发 C37 的简化测试或极端乱序（Loading 态收到 C39/C117 或跨坐标/切层 C45 自动推进 Loaded）；
            //    但对同坐标非切层 C45 重放（如幽暗岛二/三图 [arcade scroll move map] 卷轴滑屏 400~2250ms 期间每 50ms 重发 C45(1,0)）
            //    严禁提前推进 Loaded，否则重放 C45 会被拒为 ACK45[0,4,0]，且后续真正 C37 退化为 LoadReplay 漏发 N30 导致房间永久锁死！
            // 2) 多人同屏各自上报 C39 时，若该怪已被队友击杀并镜像进当前 DeadActors，直接幂等回空 N38，
            //    绝不转发给单人 CombatHandler 触发永久收据冲突与 ACK 39 (dl==0) 强行复活 Boss；
            // 3) 多人合击最后一击归属队友时，将 C39/C117 的 ReportedOwnerKey 归一化为当前会话角色以通过单人归属校验；
            // 4) 未单独上报 C39 的队友侧本地 DungeonCleared 仍可能为 false，护航 C46/C69/C70/C72。
            WirePacket dispatchPacket = packet;
            if (inManagedBefore && TryGetCharacter(context, out var activeAccount, out var activeCharacter))
            {
                if (packet.Opcode is 39 or 45 or 117
                    && context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading } loadingRun
                    && !IsSameRoomNonLayerMoveReplay(packet, loadingRun))
                {
                    try
                    {
                        await context.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                    }
                    catch (NotSupportedException) { }
                }

                var activeScope = ResolvePartyScope(runtime, context, activeAccount, activeCharacter);
                // 对齐巴卡尔攻坚战：多人军团本/开战战斗中（未通关）严禁非队长私自 C42 或未结算 C72 [1,2,0] 撤退，防止撕裂队伍
                if (!clearedBefore && activeScope.IsMultiMemberParty && !activeScope.IsSenderLeader)
                {
                    if (packet.Opcode == 42)
                    {
                        await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement("组队挑战中仅队长可带领队伍撤退。"), token);
                        return new("Client110LegionNonLeaderRetreatBlocked");
                    }
                    if (packet.Opcode == 72 && packet.Body.Length >= 2 && packet.Body[0] == 1 && packet.Body[1] == 2)
                    {
                        bool partyAlreadySettled = false;
                        lock (activeScope.AuthoritativeState.SyncRoot)
                        {
                            var auth = activeScope.AuthoritativeState;
                            partyAlreadySettled = auth.ActivePartyRunToken != Guid.Empty && auth.LastSettledRunId == auth.ActivePartyRunToken;
                        }
                        if (!partyAlreadySettled)
                        {
                            await SendAckFrameAsync(context, 72, packet.Sequence, LocalDungeonSettlementPackets.ExitRejected(packet.Body[1]), token);
                            await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                                LocalServerNoticePackets.Announcement("组队挑战中仅队长可带领队伍撤退。"), token);
                            return new("Client110LegionNonLeaderRetreatBlocked");
                        }
                    }
                }
                if (packet.Opcode == 39)
                {
                    if (context.DungeonDeaths is not null
                        && (dungeonBefore == runtime.Catalog.PreBakal.DungeonId || activeScope.OnlineMembers.Count > 1))
                    {
                        context = context with { DungeonDeaths = null };
                    }
                    LocalDungeonDeathReport? parsedReport = null;
                    try
                    {
                        parsedReport = Client110DungeonPackets.ReadMonsterDeath(packet.Body);
                    }
                    catch (ProtocolException) { }

                    if (parsedReport is { ActorKey: > 0 and <= ushort.MaxValue } report)
                    {
                        var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
                        if (currentRun is not null && (currentRun.DeadActors.Contains((ushort)report.ActorKey)
                            || (currentRun.Room is { } room && currentRun.ClearedRooms.Contains((room.X, room.Y))
                                && MatchesPreBakalDragon(currentRun, preBakalActor, killedPreBakalMonsterCode))))
                        {
                            await SendNoticeFrameAsync(
                                Client110DungeonModule.WithBridgeFlag(context),
                                38,
                                packet.Sequence,
                                Client110DungeonPackets.DropsN38((ushort)report.ActorKey, [], activeCharacter.Id),
                                token);
                            await context.RecordResultAsync(
                                "Client110DungeonCombatPartyMirroredReplay",
                                $"actor={report.ActorKey}; run={currentRun.RunId}");

                            if (currentRun.DungeonCleared)
                            {
                                Guid settleKey;
                                bool shouldSettle;
                                var auth = activeScope.AuthoritativeState;
                                lock (auth.SyncRoot)
                                {
                                    settleKey = auth.ActivePartyRunToken != Guid.Empty ? auth.ActivePartyRunToken : currentRun.RunId;
                                    shouldSettle = settleKey == Guid.Empty || auth.LastSettledRunId != settleKey;
                                }
                                if (shouldSettle)
                                    await HandleManagedDungeonClearedAsync(context, packet.Sequence, dungeonBefore, currentRun, activeScope, settleKey, token);
                            }

                            return new("LocalDungeonCombatReplay", "PartyMirroredMonsterAlreadyDead");
                        }

                        if (activeScope.IsMultiMemberParty
                            && report.ReportedOwnerKey != activeCharacter.Id
                            && (report.ReportedOwnerKey == 0
                                || report.ReportedOwnerKey == ushort.MaxValue
                                || activeScope.OnlineMembers.Any(m => m.Character.Id == report.ReportedOwnerKey))
                            && packet.Body.Length >= 6)
                        {
                            byte[] patchedDeath = packet.Body.ToArray();
                            BinaryPrimitives.WriteUInt16LittleEndian(patchedDeath.AsSpan(4, 2), activeCharacter.Id);
                            dispatchPacket = packet with { Body = patchedDeath, Raw = patchedDeath };
                        }
                    }
                }
                else if (packet.Opcode == 41 && activeScope.IsMultiMemberParty)
                {
                    // 多人组队下若有同副本队友仍存活（或未全员满 10 秒团灭），迟到的 C41 绝不能走单人 LocalRevivalExecutor 的 goto default 把单人踢回城！
                    var currentRun = context.Session.Snapshot.Get<LocalDungeonState>();
                    long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (currentRun is { Phase: LocalDungeonPhase.Ready, Death: not null, DungeonCleared: false })
                    {
                        bool anyPeerNotExpired = false;
                        foreach (var member in activeScope.OnlineMembers)
                        {
                            if (member.Context.Session == context.Session || !member.Context.Session.Snapshot.Active)
                                continue;
                            var peerRun = member.Context.Session.Snapshot.Get<LocalDungeonState>();
                            if (peerRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                                && peerRun.RunId == currentRun.RunId
                                && (peerRun.DungeonCleared || peerRun.Death is null
                                    || !LocalRevivalRules.Due(peerRun, nowTicks, System.Diagnostics.Stopwatch.Frequency)))
                            {
                                anyPeerNotExpired = true;
                                // 开战的幽灵仍能按 X。只有同局存活队友可延长自救窗口，不能延长整队团灭倒计时。
                                if (dungeonBefore == runtime.Catalog.PreBakal.DungeonId && peerRun.Definition?.Id == dungeonBefore
                                    && peerRun.Death is null && !peerRun.DungeonCleared)
                                {
                                    context = context with { PreBakalLivePeerRevivalRun = currentRun.RunId };
                                    break;
                                }
                            }
                        }
                        if (anyPeerNotExpired && context.PreBakalLivePeerRevivalRun is null
                            && LocalRevivalRules.Due(currentRun, nowTicks, System.Diagnostics.Stopwatch.Frequency))
                        {
                            await SendAckFrameAsync(context, 41, packet.Sequence, Client110DungeonPackets.ReviveRejected(), token);
                            await context.RecordResultAsync("Client110RevivalRejected",
                                $"run={currentRun.RunId}; cycle={currentRun.DeathCycle}; reason=PartyMemberRevivalWindowExpired");
                            return new("LocalRevivalRejected", "PartyMemberRevivalWindowExpired");
                        }
                    }
                }
                else if (packet.Opcode == 117 && activeScope.IsMultiMemberParty && packet.Body.Length == 39)
                {
                    ushort ownerKey = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(0, 2));
                    if (ownerKey != activeCharacter.Id
                        && (ownerKey is 0 or ushort.MaxValue || activeScope.OnlineMembers.Any(m => m.Character.Id == ownerKey)))
                    {
                        byte[] patchedConfirm = packet.Body.ToArray();
                        BinaryPrimitives.WriteUInt16LittleEndian(patchedConfirm.AsSpan(0, 2), activeCharacter.Id);
                        dispatchPacket = packet with { Body = patchedConfirm, Raw = patchedConfirm };
                    }
                }
            }

            if (inManagedBefore && !clearedBefore && packet.Opcode is 46 or 69 or 70 or 72
                && TryGetCharacter(context, out var settleAccount, out var settleCharacter))
            {
                var settleScope = ResolvePartyScope(runtime, context, settleAccount, settleCharacter);
                if (settleScope.IsMultiMemberParty)
                {
                    bool partySettled;
                    byte[]? cached2260 = null;
                    byte[]? cached2261 = null;
                    byte[]? cached2324 = null;
                    byte[]? cached2292 = null;
                    lock (settleScope.AuthoritativeState.SyncRoot)
                    {
                        var auth = settleScope.AuthoritativeState;
                        partySettled = auth.ActivePartyRunToken != Guid.Empty && auth.LastSettledRunId == auth.ActivePartyRunToken;
                        if (partySettled && auth.LastClearNoticeRunId == auth.ActivePartyRunToken)
                        {
                            cached2260 = auth.LastBasicRewardNotice;
                            cached2261 = auth.LastAdditionalRewardNotice;
                            cached2324 = auth.LastCloisterOperRewardNotice;
                            cached2292 = auth.LastPreBakalRewardNotice;
                        }
                    }

                    if (partySettled)
                    {
                        if (packet.Opcode == 46)
                        {
                            var actor = LocalEntryModule.View(settleCharacter);
                            await SendNoticeFrameAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(settleCharacter), token);
                            await SendNoticeFrameAsync(context, 36, packet.Sequence, Client110EntryPackets.Fatigue(actor), token);
                            return new("Client110LegionPartyFollowerPlayResultSynced");
                        }
                        if (packet.Opcode == 69)
                        {
                            await SendAckFrameAsync(context, 69, packet.Sequence, LocalDungeonSettlementPackets.Scroll(), token);
                            return new("Client110LegionPartyFollowerScrollSynced");
                        }
                        if (packet.Opcode == 70)
                        {
                            await SendAckFrameAsync(context, 70, packet.Sequence,
                                LocalDungeonSettlementPackets.CardLayout(settleCharacter.Gameplay.Progression.Fatigue, 1), token);
                            if (cached2260 is not null)
                                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionBasicClearRewardNoticeOpcode, packet.Sequence, cached2260, token);
                            if (cached2261 is not null)
                                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionAdditionalClearRewardNoticeOpcode, packet.Sequence, cached2261, token);
                            if (cached2324 is not null)
                                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterOperationRewardNoticeOpcode, packet.Sequence, cached2324, token);
                            if (cached2292 is not null)
                                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, packet.Sequence, cached2292, token);
                            return new("Client110LegionPartyFollowerLayoutSynced");
                        }
                        if (packet.Opcode == 72 && (packet.Body.Length < 2 || packet.Body[0] != 1 || packet.Body[1] != 2))
                        {
                            byte[] retreatBody = [1, 2, 0];
                            dispatchPacket = packet with { Body = retreatBody, Raw = retreatBody };
                        }
                    }
                }
            }

            if (packet.Opcode == 45 && dungeonBefore == runtime.Catalog.PreBakal.DungeonId
                && TryGetCharacter(context, out var moveAccount, out var moveCharacter))
            {
                try
                {
                    var move = Client110DungeonPackets.ReadMoveRoom(packet.Body);
                    if (!move.Layer)
                    {
                        var moveState = ResolvePartyScope(runtime, context, moveAccount, moveCharacter).AuthoritativeState;
                        lock (moveState.SyncRoot)
                            context = context with { Client110RoomMonsters = moveState.GetPreBakalRoomMonsters(move.X, move.Y) };
                    }
                }
                catch (ProtocolException) { }
            }

            RouteResult result;
            bool handledIndividualPartyMove = false;
            ReadOnlyMemory<byte> partyMoveRoomExtension = default;
            (byte X, byte Y)? partyMoveClearedSourceRoom = null;
            // 军团/开战副本已通关（如开战三龙击杀下发 N2292 后直接退图），若客户端未走普通地下城 C46 结算就发 C72 退出，
            // 仅在明确执行退出/撤退 (action == 1) 时直接走 LocalDungeonReturnCommand 回到特殊大厅，避免 action == 2 预选按钮误销毁活跃副本，
            // 同时避免单人结算执行器抛 "No current committed settlement result to exit"。
            bool directClearedReturn = packet.Opcode == 72
                && inManagedBefore
                && clearedBefore
                && packet.Body.Length >= 2
                && packet.Body[0] == 1
                && context.Session.Snapshot.Get<LocalDungeonSettlementState>() is not { ResultSent: true };
            if (packet.Opcode == 45
                && inManagedBefore
                && TryGetCharacter(context, out var movePartyAccount, out var movePartyCharacter)
                && ResolvePartyScope(runtime, context, movePartyAccount, movePartyCharacter) is { IsMultiMemberParty: true } movePartyScope)
            {
                var (moveResult, handledIndividual, moveExt, clearedSrc) = await TryHandleManagedPartyMoveRoomAsync(
                    movePartyScope, dispatchPacket, context, token);
                handledIndividualPartyMove = handledIndividual;
                partyMoveRoomExtension = moveExt;
                partyMoveClearedSourceRoom = clearedSrc;
                result = moveResult ?? await inner.HandleAsync(dispatchPacket, context, token);
            }
            else if (directClearedReturn)
            {
                LocalRevivalOutcome? returnOutcome = null;
                try
                {
                    var returnEffect = await context.Session.SubmitAsync(new LocalDungeonReturnCommand(), token);
                    if (returnEffect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Returned } returned)
                        returnOutcome = returned;
                }
                catch (NotSupportedException)
                {
                    // 轻量测试夹具未注册 LocalRevivalExecutor 时安全回退至 inner。
                }

                if (returnOutcome?.Account.Selected is { } returnedChar)
                {
                    byte exitOpt = packet.Body.Length >= 2 ? packet.Body[1] : (byte)2;
                    await SendAckFrameAsync(context, 72, packet.Sequence, LocalDungeonSettlementPackets.Exit(1, exitOpt), token);
                    LocalCharacterView returnedActor;
                    if (dungeonBefore == runtime.Catalog.PreBakal.DungeonId)
                    {
                        // DNF.exe 0xe1a320 硬性要求开战通关回等待区 (161, 2) 才保留 0x229 奖励面板
                        returnedActor = BuildPreBakalWaitingAreaActor(returnedChar);
                    }
                    else
                    {
                        returnedActor = LocalEntryModule.View(returnedChar);
                        if (context.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Position: { } lobbyPos })
                        {
                            returnedActor = returnedActor with
                            {
                                Town = checked((byte)lobbyPos.Town),
                                Area = checked((byte)lobbyPos.Area),
                                X = lobbyPos.X,
                                Y = lobbyPos.Y,
                                Direction = lobbyPos.Direction,
                                AreaState = 0
                            };
                        }
                    }
                    await SendNoticeFrameAsync(context, LocalEntryPackets.AreaOpcode, packet.Sequence, Client110EntryPackets.Area(returnedActor), token);
                    await SendNoticeFrameAsync(context, LocalEntryPackets.TownOpcode, packet.Sequence, Client110EntryPackets.Town(returnedActor), token);
                    result = new("Client110LegionClearedDirectReturn");
                }
                else
                {
                    result = await inner.HandleAsync(dispatchPacket, context, token);
                }
            }
            else
            {
                result = await inner.HandleAsync(dispatchPacket, context, token);
            }

            int channelAfter = ResolveActiveChannelType(context);
            bool inManagedAfter = IsInManagedDungeon(context, runtime.Catalog, out uint dungeonAfter);
            bool relevantChannel = runtime.Catalog.IsLegionOrPreBakalChannel(channelBefore)
                || runtime.Catalog.IsLegionOrPreBakalChannel(channelAfter);

            bool isPreBakalCountSyncOpcode = packet.Opcode is 4 or 120 or 143;
            bool isDuelChannel = context.Session.Snapshot.Get<LocalChannelState>()?.Kind
                is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel;

            if (!relevantChannel && !inManagedBefore && !inManagedAfter && !requestedManaged)
            {
                if (isPreBakalCountSyncOpcode && !isDuelChannel
                    && TryGetCharacter(context, out var ordinaryAccount, out var ordinaryCharacter)
                    && ordinaryAccount.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady)
                {
                    var ordinaryState = runtime.GetOrCreateState(ordinaryAccount.Account, ordinaryCharacter.Id);
                    await runtime.HydrateWeeklyUsageAsync(ordinaryAccount.Account, ordinaryCharacter.Id, ordinaryState, token);
                    // 在城镇就按当前角色刷新军团次数，无需进入军团频道或打开作战面板。
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode,
                        packet.Sequence, BuildNotice2262(ordinaryState, runtime.Catalog, runtime.EnforceWeeklyQuotas), token);
                    await SendPreBakalCountNoticesAsync(context, packet.Sequence, ordinaryState, runtime, token);
                }
                return result;
            }

            if (!TryGetCharacter(context, out var account, out var character))
                return result;

            var ownState = runtime.GetOrCreateState(account.Account, character.Id);
            await runtime.HydrateWeeklyUsageAsync(account.Account, character.Id, ownState, token);
            var scope = ResolvePartyScope(runtime, context, account, character);
            var state = scope.AuthoritativeState;

            // 1. 选角/进大厅/切城镇（C4/C35/C36/C120/C143）：首次同步 N108 + N2262 + 专属频道状态，并在城镇/大厅投递挂起邮件奖励
            if (packet.Opcode is 4 or 35 or 36 or 120 or 143)
            {
                if (packet.Opcode == 4)
                    runtime.InvalidateChannelSync(context.Session.Id);

                bool pushedInitialSync = false;
                if (runtime.Catalog.IsLegionOrPreBakalChannel(channelAfter)
                    && account.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
                    && runtime.ShouldPushInitialChannelSync(context.Session.Id, character.Id, channelAfter))
                {
                    await SyncSpecialChannelAsync(context, packet.Sequence, channelAfter, scope, ownState, runtime, token);
                    pushedInitialSync = true;
                }

                // 除已随频道 83 首次同步发送外，其余军团/开战频道在 C4/C120/C143 均补发 N537(100003219)+N1434(raidType=8)，
                // 防止客户端切城初始化清空 g_DungeonMgr+0xfee8 或跨频道查看“切换频道 -> 机械崛起”时显示 0/3。
                if (isPreBakalCountSyncOpcode && !isDuelChannel
                    && account.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
                    && !(pushedInitialSync && channelAfter == runtime.Catalog.PreBakal.ChannelType))
                {
                    if (!pushedInitialSync)
                        await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode,
                            packet.Sequence, BuildNotice2262(ownState, runtime.Catalog, runtime.EnforceWeeklyQuotas, state), token);
                    await SendPreBakalCountNoticesAsync(context, packet.Sequence, ownState, runtime, token);
                }

                // 死亡倒计时等异步回城（C35）或建队后切入准备房间（C36 Area >= 2）：清理残留活跃副本 ID、重置已完结轮次、补推当前队伍面板，
                // 并在军团通关推进至下一关且回到准备区（C35）时，按成员幂等主动弹出下一关选牌窗（ACK 2046/2079/2142 action=1）。
                if (packet.Opcode is 35 or 36 && dungeonAfter == 0 && runtime.Catalog.IsLegionOrPreBakalChannel(channelAfter))
                {
                    bool inWaitingArea = context.Session.Snapshot.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Position.Area: >= 2 };
                    bool needPanelPush = false;
                    ushort autoOperOpcode = 0;
                    byte[]? autoOperAckWire = null;
                    lock (state.SyncRoot)
                    {
                        // 开战通关回城后发 C35 时必须保留 state=5 供客户端弹出 0x229 奖励窗口；仅在玩家明确切区离开等待区（C36 Area<2）时重置回 0
                        bool preservePreBakalReward = packet.Opcode == 35
                            && (inWaitingArea || channelAfter == runtime.Catalog.PreBakal.ChannelType);
                        if (state.ResetFinishedLegionIfNeeded(channelAfter, runtime.Catalog, preservePreBakalReward, runtime.StrictGates))
                            needPanelPush = true;

                        if (packet.Opcode == 36 && !inWaitingArea && scope.IsSenderLeader
                            && channelAfter == runtime.Catalog.PreBakal.ChannelType
                            && state.PreBakalState == PreBakalStateStarting)
                        {
                            state.CancelPreBakalStartCountdownLocked();
                            state.PreBakalState = PreBakalStateIdle;
                            state.PreBakalSubState = 0;
                            needPanelPush = true;
                        }

                        if (packet.Opcode == 35)
                        {
                            if (channelAfter == runtime.Catalog.Ispins.ChannelType && state.IspinsActiveDungeonId != 0)
                            {
                                state.IspinsActiveDungeonId = 0;
                                needPanelPush = true;
                            }
                            else if (channelAfter == runtime.Catalog.DimensionCloister.ChannelType && state.CloisterActiveDungeonId != 0)
                            {
                                state.CloisterActiveDungeonId = 0;
                                needPanelPush = true;
                            }
                            else if (channelAfter == runtime.Catalog.DuskyIsland.ChannelType && state.DuskyActiveDungeonId != 0)
                            {
                                state.DuskyActiveDungeonId = 0;
                                needPanelPush = true;
                            }

                            if (TryConsumeNextPhaseOperPromptLocked(
                                state, channelAfter, context.Session.Id, runtime, out autoOperOpcode, out autoOperAckWire))
                            {
                                needPanelPush = true;
                            }
                        }
                    }

                    if (packet.Opcode == 36 && inWaitingArea)
                    {
                        needPanelPush = true;
                    }

                    if (needPanelPush && !pushedInitialSync)
                        await PushLegionChannelPanelsAsync(context, packet.Sequence, channelAfter, ownState, state, runtime, token);

                    if (autoOperAckWire is not null)
                        await SendAckFrameAsync(context, autoOperOpcode, sequence: 0, autoOperAckWire, token);
                }

                await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, ownState, runtime, token);
                return result;
            }

            // 2. 选图/进图（C15/C16）：单人开战进 100003219 时确保状态就绪、同步 N2290+N2291，并继承撤退前已击杀三龙与已清迷宫房间
            if (packet.Opcode is 15 or 16)
            {
                uint targetId = dungeonAfter != 0 ? dungeonAfter : requestedDungeon ?? 0;
                if (targetId == runtime.Catalog.PreBakal.DungeonId)
                {
                    bool autoStarted = false;
                    ImmutableArray<(byte X, byte Y)> inheritedCleared = [];
                    lock (state.SyncRoot)
                    {
                        if (!runtime.StrictGates && state.PreBakalState != PreBakalStateInProgress)
                        {
                            state.ResetPreBakalBoard(runtime.Catalog.PreBakal, runtime.StrictGates);
                            state.PreBakalState = PreBakalStateInProgress;
                            state.PreBakalSubState = 1;
                            state.PreBakalStartedAtUtc = runtime.Clock();
                            state.PreBakalRunCounter++;
                            state.ActivePartyRunToken = Guid.NewGuid();
                            autoStarted = true;
                        }
                        if (packet.Opcode == 16 && dungeonAfter == runtime.Catalog.PreBakal.DungeonId && state.PreBakalState == PreBakalStateInProgress)
                            inheritedCleared = state.GetPreBakalClearedRoomsSnapshot();
                    }

                    if (!inheritedCleared.IsDefaultOrEmpty)
                        await SyncPreBakalClearedRoomsToPartyRunsAsync(scope, inheritedCleared, markDungeonCleared: false, runtime.Catalog.PreBakal.DungeonId, token);

                    if (autoStarted || (packet.Opcode == 16 && dungeonAfter == runtime.Catalog.PreBakal.DungeonId))
                        await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token);
                }
                return result;
            }

            // 3. 副本加载完成（C37）：双向互推全队 N3 State 防多人互等卡门，并补推当前副本对应 HUD/面板态与 N1474 倒计时
            if (packet.Opcode == 37 && inManagedAfter)
            {
                if (scope.IsMultiMemberParty)
                    await SyncPartyMemberLoadedN3Async(scope, context, packet.Sequence, character, dungeonAfter, token);
                if (runtime.Catalog.Ispins.IsLegionDungeon(dungeonAfter))
                {
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode,
                        packet.Sequence, BuildNotice2263(state, runtime.Catalog), token);
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionTimerNoticeOpcode,
                        packet.Sequence, BuildLegionTimerNotice(state, (uint)Client110LegionType.Ispins, runtime), token);
                }
                else if (runtime.Catalog.DimensionCloister.IsCloisterDungeon(dungeonAfter))
                {
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode,
                        packet.Sequence, BuildNotice2322(state, runtime.Catalog), token);
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionTimerNoticeOpcode,
                        packet.Sequence, BuildLegionTimerNotice(state, (uint)Client110LegionType.DimensionCloister, runtime), token);
                }
                else if (runtime.Catalog.DuskyIsland.IsDuskyDungeon(dungeonAfter))
                {
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode,
                        packet.Sequence, BuildNotice2468(state, runtime.Catalog), token);
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionTimerNoticeOpcode,
                        packet.Sequence, BuildLegionTimerNotice(state, (uint)Client110LegionType.DuskyIsland, runtime), token);
                }
                else if (dungeonAfter == runtime.Catalog.PreBakal.DungeonId)
                {
                    var (info2290, gauge2291) = BuildPreBakalNotices(state, runtime);
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, packet.Sequence, info2290, token);
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, packet.Sequence, gauge2291, token);
                }
                return result;
            }

            // 4. 迷宫切房（C45）：[individual map movement] 副本已在 TryHandleManagedPartyMoveRoomAsync 按独立切房协议完成同步，绝不拉队友切房；
            //    非独立切房副本（机械崛起：开战 / 幽暗岛）仅在发起方成功切房后同步滞后队友并透传 18B RoomExtension 与旧房清房状态；
            //    同时推进机械崛起：开战 7×7 迷宫移动、暴龙王兵团游荡、龙交战状态与地域能量（0..3）并全队广播。
            if (packet.Opcode == 45 && inManagedAfter)
            {
                var runAfterMove = context.Session.Snapshot.Get<LocalDungeonState>();
                if (scope.IsMultiMemberParty
                    && !handledIndividualPartyMove
                    && runAfterMove?.Definition?.IndividualMapMovement != true
                    && result.Outcome == "LocalDungeonRoomStarted"
                    && runAfterMove is { Room: { } movedRoom })
                {
                    if (partyMoveRoomExtension.IsEmpty && packet.Body.Length >= Client110DungeonPackets.MoveRoomRequestBytes)
                        partyMoveRoomExtension = packet.Body.AsMemory(100, Client110DungeonPackets.RoomExtensionBytes);
                    await MirrorRoomMoveToPartyPeersAsync(
                        scope,
                        context,
                        dungeonAfter,
                        movedRoom.X,
                        movedRoom.Y,
                        token,
                        roomExtension: partyMoveRoomExtension,
                        clearedSourceRoom: partyMoveClearedSourceRoom);
                }

                if (dungeonAfter == runtime.Catalog.PreBakal.DungeonId
                    && result.Outcome == "LocalDungeonRoomStarted"
                    && packet.Body.Length >= 2)
                {
                    byte x = packet.Body[0];
                    byte y = packet.Body[1];
                    if (x < 7 && y < 7)
                    {
                        bool triggerAutoRevive = false;
                        ImmutableArray<(byte X, byte Y)> newlyClearedZoneRooms = [];
                        lock (state.SyncRoot)
                        {
                            if (runAfterMove is not null)
                                state.ApplyPreBakalKillProgress(runAfterMove, runtime.Catalog.PreBakal, killedMonsterCode: null, out _, out triggerAutoRevive, out newlyClearedZoneRooms);

                            state.AdvancePreBakalOnRoomMove(x, y, runtime.Catalog.PreBakal);
                        }

                        if (!newlyClearedZoneRooms.IsDefaultOrEmpty)
                            await SyncPreBakalClearedRoomsToPartyRunsAsync(scope, newlyClearedZoneRooms, markDungeonCleared: false, runtime.Catalog.PreBakal.DungeonId, token);
                        if (triggerAutoRevive)
                            await TriggerPreBakalAutoReviveDeadPeersAsync(scope, context, packet.Sequence, runtime, token);

                        await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token);
                    }
                }
                return result;
            }

            // 5. 击杀与领主确认（C39 / C117）：镜像同步多人队友怪物死亡，同步开战龙女/兵团/隐藏目标/单龙击杀与 3×3 龙域清空 + 自动复活队友 + 检测通关广播结算面板
            if (packet.Opcode is 39 or 117)
            {
                var runAfter = context.Session.Snapshot.Get<LocalDungeonState>();
                uint activeDungeon = dungeonAfter != 0 ? dungeonAfter : dungeonBefore;
                var confirmedPeer = packet.Opcode == 39
                    ? await MirrorMonsterDeathToPartyPeersAsync(scope, packet, context, activeDungeon, runAfter, result, token)
                    : null;
                if (runAfter is not null && activeDungeon == runtime.Catalog.PreBakal.DungeonId)
                {
                    bool boardUpdated;
                    int newlyKilledDragons;
                    bool triggerAutoRevive;
                    bool allDragonsNowKilled;
                    ImmutableArray<(byte X, byte Y)> newlyClearedZoneRooms;
                    // 幽灵先报 C39 时本人走无副作用分支，只有同局同房队友实际提交的目标死亡可推进龙域。
                    bool peerDragon = MatchesPreBakalDragon(confirmedPeer, preBakalActor, killedPreBakalMonsterCode);
                    bool verifiedKill = packet.Opcode == 39
                        && (runAfter.DeadActors.Count > preBakalDeadActorsBefore
                            || runAfter.ClearedRooms.Count > preBakalClearedRoomsBefore || peerDragon);
                    lock (state.SyncRoot)
                    {
                        boardUpdated = state.ApplyPreBakalKillProgress(
                            runAfter,
                            runtime.Catalog.PreBakal,
                            verifiedKill ? killedPreBakalMonsterCode : null,
                            out newlyKilledDragons,
                            out triggerAutoRevive,
                            out newlyClearedZoneRooms);

                        if (newlyKilledDragons > 0)
                        {
                            foreach (var member in scope.OnlineMembers)
                            {
                                var memberRun = member.Context.Session.Snapshot.Get<LocalDungeonState>();
                                if (memberRun is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready, Definition.Id: var mDgn }
                                    && mDgn == runtime.Catalog.PreBakal.DungeonId)
                                {
                                    string mKey = BuildPreBakalMemberKey(member.Account, member.Character);
                                    state.PreBakalMemberDragonKills[mKey] = state.PreBakalMemberDragonKills.GetValueOrDefault(mKey) + newlyKilledDragons;
                                }
                            }
                        }

                        allDragonsNowKilled = state.AreAllPreBakalDragonsKilled();
                    }

                    if (!newlyClearedZoneRooms.IsDefaultOrEmpty || (allDragonsNowKilled && !runAfter.DungeonCleared))
                    {
                        await SyncPreBakalClearedRoomsToPartyRunsAsync(
                            scope,
                            newlyClearedZoneRooms,
                            markDungeonCleared: allDragonsNowKilled,
                            runtime.Catalog.PreBakal.DungeonId,
                            token);
                        runAfter = context.Session.Snapshot.Get<LocalDungeonState>();
                    }

                    if (newlyKilledDragons > 0 && verifiedKill && preBakalActor is { } dragonActor
                        && MatchesPreBakalDragon(runAfter, dragonActor, killedPreBakalMonsterCode))
                    {
                        // 阵亡者不会产生个人击杀收据，补发空掉落死亡通知，避免仍在本地等待开门。
                        foreach (var member in scope.OnlineMembers)
                        {
                            var peer = member.Context;
                            var spectator = peer.Session.Snapshot.Get<LocalDungeonState>();
                            if (spectator is not { Death: not null, Room: { } peerRoom } || spectator.RunId != runAfter?.RunId
                                || peerRoom.MapId != runAfter.Room?.MapId || spectator.DeadActors.Contains(dragonActor)
                                || !MatchesPreBakalDragon(spectator, dragonActor, killedPreBakalMonsterCode))
                                continue;
                            var body = Client110DungeonPackets.DropsN38(dragonActor, [], member.Character.Id);
                            if (peer.Session == context.Session)
                                await SendNoticeFrameAsync(context, 38, packet.Sequence, body, token);
                            else
                                peer.TrySendBatch?.Invoke([EncodeNoticeFrame(38, 0, body)], () => peer.Session.Snapshot.Active
                                    && peer.Session.Snapshot.Get<LocalDungeonState>()?.RunId == spectator.RunId);
                        }
                    }
                    if (triggerAutoRevive)
                        await TriggerPreBakalAutoReviveDeadPeersAsync(scope, context, packet.Sequence, runtime, token);

                    if (boardUpdated && runAfter is not { DungeonCleared: true })
                        await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token);
                }
                if (runAfter is { DungeonCleared: true })
                {
                    Guid settleKey;
                    bool shouldSettle;
                    lock (state.SyncRoot)
                    {
                        settleKey = state.ActivePartyRunToken != Guid.Empty ? state.ActivePartyRunToken : runAfter.RunId;
                        shouldSettle = !clearedBefore || settleKey == Guid.Empty || state.LastSettledRunId != settleKey;
                    }
                    if (shouldSettle)
                        await HandleManagedDungeonClearedAsync(context, packet.Sequence, activeDungeon, runAfter, scope, settleKey, token);
                }
                return result;
            }

            // 5a. 副本玩家阵亡/复活币复活（C40/C41）：机械崛起：开战扣减全队复活币并刷新 N2290；多人副本广播 N32 同步头像与存活态
            if (packet.Opcode is 40 or 41)
            {
                if (packet.Opcode == 41
                    && (dungeonAfter == runtime.Catalog.PreBakal.DungeonId || dungeonBefore == runtime.Catalog.PreBakal.DungeonId)
                    && string.Equals(result.Outcome, "LocalRevivalRevived", StringComparison.Ordinal))
                {
                    lock (state.SyncRoot)
                    {
                        if (state.PreBakalReviveCoinsUsed < state.PreBakalReviveCoins)
                            state.PreBakalReviveCoinsUsed++;
                    }
                    await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token);
                }

                if (scope.IsMultiMemberParty)
                {
                    if (packet.Opcode == 40 && string.Equals(result.Outcome, "LocalRevivalDead", StringComparison.Ordinal))
                        BroadcastLifeStateToPartyPeers(scope, context, LocalRevivalPackets.State(character.Id, alive: false));
                    else if (packet.Opcode == 41 && string.Equals(result.Outcome, "LocalRevivalRevived", StringComparison.Ordinal))
                        BroadcastLifeStateToPartyPeers(scope, context, LocalRevivalPackets.State(character.Id, alive: true));
                }
                return result;
            }

            // 5b. 结算上报（C46 / C70 PlayResult）：军团/开战本已抑制普通 N34/N35 翻牌，在此及时补推专属奖励面板（N2260/N2261/N2324/N2292）
            if (packet.Opcode is 46 or 70
                && !string.Equals(result.Outcome, "LocalDungeonSettlementResultReplay", StringComparison.Ordinal))
            {
                var runAfter = context.Session.Snapshot.Get<LocalDungeonState>();
                uint activeDungeon = dungeonAfter != 0 ? dungeonAfter : dungeonBefore;
                if (runtime.Catalog.Ispins.IsLegionDungeon(activeDungeon)
                    || runtime.Catalog.DimensionCloister.IsCloisterDungeon(activeDungeon)
                    || runtime.Catalog.DuskyIsland.IsDuskyDungeon(activeDungeon)
                    || activeDungeon == runtime.Catalog.PreBakal.DungeonId)
                {
                    Guid settleKey;
                    byte[]? cached2260 = null;
                    byte[]? cached2261 = null;
                    byte[]? cached2324 = null;
                    byte[]? cached2292 = null;
                    bool needSettle = false;
                    bool advancedPreBakalToReward = false;
                    lock (state.SyncRoot)
                    {
                        settleKey = state.ActivePartyRunToken != Guid.Empty ? state.ActivePartyRunToken : (runAfter?.RunId ?? Guid.Empty);
                        bool alreadySettled = settleKey != Guid.Empty && state.LastSettledRunId == settleKey;
                        if (!alreadySettled && runAfter is { DungeonCleared: true })
                        {
                            needSettle = true;
                        }
                        else if (state.LastClearNoticeRunId == settleKey && settleKey != Guid.Empty)
                        {
                            cached2260 = state.LastBasicRewardNotice;
                            cached2261 = state.LastAdditionalRewardNotice;
                            cached2324 = state.LastCloisterOperRewardNotice;
                            cached2292 = state.LastPreBakalRewardNotice;
                        }
                        if (packet.Opcode == 70
                            && activeDungeon == runtime.Catalog.PreBakal.DungeonId
                            && state.PreBakalState == PreBakalStateCleared)
                        {
                            state.PreBakalState = PreBakalStateReward;
                            state.PreBakalSubState = PreBakalSubStateVictory;
                            advancedPreBakalToReward = true;
                        }
                    }

                    if (needSettle && runAfter is not null)
                    {
                        await HandleManagedDungeonClearedAsync(context, packet.Sequence, activeDungeon, runAfter, scope, settleKey, token);
                    }
                    else
                    {
                        if (cached2260 is not null)
                            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionBasicClearRewardNoticeOpcode, packet.Sequence, cached2260, token);
                        if (cached2261 is not null)
                            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionAdditionalClearRewardNoticeOpcode, packet.Sequence, cached2261, token);
                        if (cached2324 is not null)
                            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterOperationRewardNoticeOpcode, packet.Sequence, cached2324, token);
                        if (cached2292 is not null)
                            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, packet.Sequence, cached2292, token);
                        if (advancedPreBakalToReward)
                            await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token);
                    }
                }
                return result;
            }

            // 6. 结算退图（C72）或中途撤退回城（C42/未通关C72）：
            //    - 开战已通关后不论发 C42 还是 C72 均保留/推进至 state=5 (PreBakalStateReward) 并补发 N2292 + 等待区 (161,2) 以弹出 0x229 结算翻牌窗；
            //    - 开战未通关中途撤退：保留已杀三龙/迷宫进度，按 PVF [retry dungeon time] 30/60/90/120/180s 施加递增再入场冷却！
            if (packet.Opcode is 42 or 72)
            {
                bool isPreBakalExit = channelAfter == runtime.Catalog.PreBakal.ChannelType
                    || dungeonBefore == runtime.Catalog.PreBakal.DungeonId;
                bool preBakalClearedOrReward;
                lock (state.SyncRoot)
                {
                    preBakalClearedOrReward = isPreBakalExit
                        && (clearedBefore || state.PreBakalState is PreBakalStateCleared or PreBakalStateReward);
                }

                bool retreatedIncomplete = (packet.Opcode == 42 || (packet.Opcode == 72 && !clearedBefore))
                    && !preBakalClearedOrReward;
                bool finishedReset = false;
                bool preBakalCooldownApplied = false;
                byte[]? cached2292ForRewardExit = null;
                lock (state.SyncRoot)
                {
                    if (retreatedIncomplete)
                    {
                        if (channelAfter == runtime.Catalog.Ispins.ChannelType)
                            state.IspinsActiveDungeonId = 0;
                        else if (channelAfter == runtime.Catalog.DimensionCloister.ChannelType)
                            state.CloisterActiveDungeonId = 0;
                        else if (channelAfter == runtime.Catalog.DuskyIsland.ChannelType)
                            state.DuskyActiveDungeonId = 0;
                        else if (isPreBakalExit && dungeonBefore == runtime.Catalog.PreBakal.DungeonId && dungeonAfter == 0
                            && state.PreBakalState == PreBakalStateInProgress)
                        {
                            state.PreBakalRetreatCount++;
                            int cdIdx = Math.Clamp(state.PreBakalRetreatCount - 1, 0, PreBakalRetryCooldownSeconds.Length - 1);
                            uint nowUnix = checked((uint)Math.Max(0L, runtime.Clock().ToUnixTimeSeconds()));
                            state.PreBakalReenterCooldownEndUnix = nowUnix + PreBakalRetryCooldownSeconds[cdIdx];
                            preBakalCooldownApplied = true;
                        }
                    }

                    if (dungeonAfter == 0 && runtime.Catalog.IsLegionOrPreBakalChannel(channelAfter))
                    {
                        bool preservePreBakalReward = preBakalClearedOrReward;
                        finishedReset = state.ResetFinishedLegionIfNeeded(channelAfter, runtime.Catalog, preservePreBakalReward, runtime.StrictGates);
                        if (preservePreBakalReward && state.PreBakalSubState != PreBakalSubStateFailure)
                            cached2292ForRewardExit = state.LastPreBakalRewardNotice;
                    }
                }

                if (dungeonBefore != 0 && dungeonAfter == 0 && scope.IsMultiMemberParty && scope.IsSenderLeader)
                {
                    await MirrorExitToPartyPeersAsync(
                        scope,
                        context,
                        dungeonBefore,
                        channelAfter,
                        runtime,
                        token,
                        preBakalClearedOrReward: preBakalClearedOrReward,
                        preBakalRewardNotice: cached2292ForRewardExit);
                }

                // 若玩家通关后通过 C42 手动返回且落点不在等待区 (161, 2)，主动修正落点至 (161, 2) 并确保已下发 N2292 再推 N2290(state=5)
                if (preBakalClearedOrReward && dungeonBefore == runtime.Catalog.PreBakal.DungeonId && dungeonAfter == 0)
                {
                    if (cached2292ForRewardExit is not null)
                        await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalClearRewardNoticeOpcode, packet.Sequence, cached2292ForRewardExit, token);
                    if (packet.Opcode == 42)
                    {
                        var waitingActor = BuildPreBakalWaitingAreaActor(character);
                        await SendNoticeFrameAsync(context, LocalEntryPackets.AreaOpcode, packet.Sequence, Client110EntryPackets.Area(waitingActor), token);
                        await SendNoticeFrameAsync(context, LocalEntryPackets.TownOpcode, packet.Sequence, Client110EntryPackets.Town(waitingActor), token);
                    }
                }

                if (runtime.Catalog.IsLegionOrPreBakalChannel(channelAfter))
                {
                    if (finishedReset || preBakalCooldownApplied)
                    {
                        if (channelAfter == runtime.Catalog.PreBakal.ChannelType)
                            await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token, includeCounts: true);
                        else
                            await BroadcastLegionPanelsAsync(scope, context, packet.Sequence, channelAfter, runtime, token, onlyInLobby: true);
                    }
                    else
                    {
                        await PushLegionChannelPanelsAsync(context, packet.Sequence, channelAfter, ownState, state, runtime, token);
                    }
                }

                await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, ownState, runtime, token);
            }

            return result;
        }

        private static async ValueTask PushLegionChannelPanelsAsync(
            RouteContext context,
            ushort sequence,
            int channelType,
            CharacterContentState ownState,
            CharacterContentState progressState,
            RuntimeState runtime,
            CancellationToken token)
        {
            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode,
                sequence, BuildNotice2262(ownState, runtime.Catalog, runtime.EnforceWeeklyQuotas, progressState), token);

            if (channelType == runtime.Catalog.Ispins.ChannelType)
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode, sequence, BuildNotice2263(progressState, runtime.Catalog), token);
            else if (channelType == runtime.Catalog.DimensionCloister.ChannelType)
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode, sequence, BuildNotice2322(progressState, runtime.Catalog), token);
            else if (channelType == runtime.Catalog.DuskyIsland.ChannelType)
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode, sequence, BuildNotice2468(progressState, runtime.Catalog), token);
            else if (channelType == runtime.Catalog.PreBakal.ChannelType)
            {
                var (info2290, gauge2291) = BuildPreBakalNotices(progressState, runtime);
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, sequence, info2290, token);
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, sequence, gauge2291, token);
            }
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

        private static uint? TryPeekRequestedDungeon(WirePacket packet)
        {
            if (packet.Opcode is 15 or 16 && packet.Body.Length >= 4)
                return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(0, 4));
            return null;
        }
    }
}
