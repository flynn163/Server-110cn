using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110AdvancedDungeonModule
{
    private sealed class WrappedHandler(IFrameHandler inner, RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            uint charId = ResolveCharacterId(context);

            // C1735 SEMIRAID_FAIL：仅在当前角色或小队有活跃 M1 半团本/盖波加状态时介入，否则透传给 100 级洞察之眼等模块。
            if (packet.Opcode == Client110AdvancedDungeonPackets.SemiRaidFailOpcode)
            {
                if (charId != 0)
                {
                    var scope = runtime.ResolveMeisterScope(context, charId);
                    CharacterState? activeState = null;
                    lock (scope.State.SyncRoot)
                    {
                        if (scope.State.Active != ActiveKind.None)
                            activeState = scope.State;
                    }
                    if (activeState is null
                        && runtime.Characters.TryGetValue(charId, out var ownActive)
                        && !ReferenceEquals(ownActive, scope.State))
                    {
                        lock (ownActive.SyncRoot)
                        {
                            if (ownActive.Active != ActiveKind.None)
                                activeState = ownActive;
                        }
                    }

                    if (activeState is not null)
                    {
                        await ResetActiveSemiRaidAsync(scope, context, packet.Sequence, activeState, runtime.NowUnix(), token);
                        return new("Client110SemiRaidAborted", "Active M1 semi-raid aborted");
                    }
                }
                return await inner.HandleAsync(packet, context, token);
            }

            // 记录退图前的副本 ID，用于判定结算完成后的阶段推进
            var beforeRun = context.Session.Snapshot.Get<LocalDungeonState>();
            uint beforeDungeonId = beforeRun?.Definition?.Id ?? 0u;
            bool wasCleared = beforeRun?.DungeonCleared == true;

            // C1645 PARTY_MOVIE_SKIP：
            // 1) 机械七战神 1 阶段 (400001561)：DNF.exe 0x15e5955 收到 N2181(phase=0,state=3) 后打开全屏过场窗 0x642 并将本地阶段写 5（不自动发 C72），
            //    过场结束/跳过发 C1645 时必须先广播 N1660(0B, 0x39a8f70->0x37d9b50) 关掉电影窗，再安全送单人/全队回城镇并补推 N2181(phase=1,state=2) 切换 Gate 323 -> 400001392！
            // 2) 盖波加 F4 胜利态：送全队回等候区展示 0x22e 结算面板；
            // 3) 其余 100% 透传（含开战/100级洞察等）。
            if (packet.Opcode == Client110LegionPreBakalPackets.PartyMovieSkipOpcode && charId != 0)
            {
                if (beforeDungeonId == MeisterPhase1DungeonId)
                {
                    var meisterScope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = meisterScope.State;
                    uint skipNow = runtime.NowUnix();
                    bool shouldExitPhase1;
                    byte[] phase2Info;
                    lock (meisterState.SyncRoot)
                    {
                        shouldExitPhase1 = meisterState.Active == ActiveKind.Meister
                            && !meisterState.MeisterPhase1Exited
                            && (meisterState.MeisterPhase == 1 || meisterState.MeisterPhase1Completed || wasCleared);
                        if (shouldExitPhase1)
                        {
                            if (context.SharedDungeonHandler is null && runtime.PartyDungeons?.Contains(context.Session.Id) == true)
                                return new("Client110MeisterMovieSkipDeferred", "Shared phase 1 return is unavailable");
                            meisterState.MeisterPhase = 1;
                            meisterState.MeisterState = 2;
                            meisterState.MeisterPhase1Completed = true;
                            meisterState.MeisterPhase1Exited = true;
                        }
                        phase2Info = BuildMeisterInfo(meisterState, stateOverride: 2, skipNow);
                    }
                    if (shouldExitPhase1)
                    {
                        // 先发 N1660(0B) 立即关闭客户端 0x642/0x692 全屏过场动画窗
                        await BroadcastNoticesAsync(meisterScope, context, packet.Sequence,
                            [(Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode, [])], token);

                        bool sharedReturned = false;
                        if (beforeRun is { SharedPartyGeneration: var gen } && gen != Guid.Empty
                            && context.SharedDungeonHandler is { } sharedReturn)
                        {
                            var returnPacket = packet with { Opcode = 42, Body = [] };
                            var returned = await sharedReturn(returnPacket, context with
                            {
                                SharedMovieReturn = new(beforeRun.RunId, beforeDungeonId)
                            }, token);
                            sharedReturned = returned?.Outcome is "LocalPartyDungeonClosed" or "LocalPartyDungeonCloseReplay";
                            if (returned is not null && !sharedReturned) return returned;
                        }
                        if (!sharedReturned)
                        {
                            // A disbanded party can leave its generation on the character until the movie ends.
                            if (runtime.PartyDungeons?.Contains(context.Session.Id) == true)
                                return new("Client110MeisterMovieSkipDeferred", "Shared phase 1 is still active");
                            await ReturnMeisterPhase1MembersToTownAsync(meisterScope, context, packet.Sequence, token);
                        }

                        await BroadcastNoticesAsync(meisterScope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, phase2Info)], token);
                        return new("Client110MeisterPhase1MovieSkipped", "Closed phase-1 movie (N1660) and returned to town for phase 2");
                    }
                }

                bool inGaeBolgContext = ResolveSpecialChannelId(context) == CodeNameGaeBolgChannelId
                    || beforeDungeonId == GaeBolgStageDungeonIds[3];
                if (inGaeBolgContext)
                {
                    var gbScope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = gbScope.State;
                    bool handleGaeBolgMovieSkip;
                    byte[]? replay = null;
                    lock (gbState.SyncRoot)
                    {
                        handleGaeBolgMovieSkip = gbState.GaeBolgF4Cleared && gbState.GaeBolgState == 3
                            && wasCleared && beforeDungeonId == GaeBolgStageDungeonIds[3];
                        if (gbState.GaeBolgF4Cleared && gbState.GaeBolgState == 5
                            && beforeRun is null or { Phase: LocalDungeonPhase.Idle })
                            replay = BuildGaeBolgInfo(gbState, runtime.NowUnix(), (uint)Math.Clamp(gbScope.SenderSlot, 0, 3));
                    }
                    if (replay is not null)
                    {
                        await SendNoticeAsync(context, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode,
                            packet.Sequence, replay, token);
                        return new("Client110GaeBolgMovieSkipped", "Waiting room replay");
                    }
                    if (handleGaeBolgMovieSkip)
                    {
                        // 先广播 N1660(0B) 立即关闭 0x642 全屏胜利动画窗，再执行回等候区
                        await BroadcastNoticesAsync(gbScope, context, packet.Sequence,
                            [(Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode, [])], token);
                        if (beforeRun is { SharedPartyGeneration: var generation } && generation != Guid.Empty)
                        {
                            if (!wasCleared || beforeDungeonId != GaeBolgStageDungeonIds[3]
                                || context.SharedDungeonHandler is not { } sharedReturn)
                                return new("Client110GaeBolgMovieSkipDeferred", "No cleared shared F4 is available to return");

                            // C1645 and C42 both have no ACK. Reuse C42's shared return and town projection.
                            var returnPacket = packet with { Opcode = 42, Body = [] };
                            var returned = await sharedReturn(returnPacket, context with
                            {
                                SharedMovieReturn = new(beforeRun.RunId, beforeDungeonId)
                            }, token);
                            if (returned?.Outcome is "LocalPartyDungeonClosed" or "LocalPartyDungeonCloseReplay")
                            {
                                await HandleGaeBolgExitAsync(gbScope, context, packet.Sequence, beforeDungeonId,
                                    wasCleared, runtime, runtime.NowUnix(), token);
                                await FlushPendingGaeBolgRewardsAsync(context, packet.Sequence, runtime.GetOrCreate(charId), runtime, token);
                                return new("Client110GaeBolgMovieSkipped", "Returned shared F4 to the waiting area with state=5");
                            }
                            if (returned is not null)
                                return returned;
                            // 若共享队伍已解散导致 sharedReturn 返回 null，则安全回退到单人/等候区收尾，防止永久滞留 F4。
                        }
                        await ReturnPartyToGaeBolgWaitingAreaAsync(gbScope, context, packet.Sequence, runtime, runtime.NowUnix(), token);
                        return new("Client110GaeBolgMovieSkipped", "Returned to GaeBolg waiting area with state=5");
                    }
                }

                // 其余所有 M1 高级地下城（机械七战神 2 阶段 / 贵族机要：暮色 / 白云溪谷 / 索利达里斯 / 寂静城 / 未知之森）：
                // 通关播 0x642 全屏过场动画期间按 ESC 跳过发 C1645(1)，统一向单人/全队广播 N1660(0B) 秒关过场电影窗。
                if (IsM1AdvancedDungeon(beforeDungeonId)
                    && Client110LegionPreBakalPackets.ReadC1645(packet.Body).SkipFlag != 0)
                {
                    var advScope = runtime.ResolveMeisterScope(context, charId);
                    await BroadcastNoticesAsync(advScope, context, packet.Sequence,
                        [(Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode, [])], token);
                    return new("Client110AdvancedMovieSkipped", $"Closed 0x642 movie (N1660) for dungeon {beforeDungeonId}");
                }
                return await inner.HandleAsync(packet, context, token);
            }

            // C2061 DUNGEON_DIRECT_MOVE：仅在频道 88 或盖波加副本语境拦截（F1~F3 电梯跨区传送门），其余 100% 透传（零影响巴卡尔）。
            if (packet.Opcode == Client110BakalRaidPackets.DungeonDirectMoveOpcode && charId != 0)
            {
                var req = Client110BakalRaidPackets.ReadDungeonDirectMove(packet.Body);
                uint reqDungeonId = req.DungeonId > 0 ? (uint)req.DungeonId : 0u;
                bool isGaeBolgDirectMove = ResolveSpecialChannelId(context) == CodeNameGaeBolgChannelId
                    || Array.IndexOf(GaeBolgStageDungeonIds, reqDungeonId) >= 0
                    || Array.IndexOf(GaeBolgStageDungeonIds, beforeDungeonId) >= 0;
                if (isGaeBolgDirectMove)
                {
                    return await HandleGaeBolgDirectMoveAsync(
                        packet,
                        req,
                        context,
                        charId,
                        runtime,
                        token);
                }
                return await inner.HandleAsync(packet, context, token);
            }

            // 频道 88 等候区/续战 C15/C16：自动将入口 100003322 重映射到当前作战阶段 F1..F4，
            // 并按双端一致规则映射 F4 3/4 阶段 Maze 1 难度，杜绝重回第 1 区打转或进错迷宫。
            WirePacket effectivePacket = packet;
            if (packet.Opcode is 15 or 16 && charId != 0 && ResolveSpecialChannelId(context) == CodeNameGaeBolgChannelId)
            {
                var gbScope = runtime.ResolveMeisterScope(context, charId);
                if (packet.Opcode == 16 && packet.Body.Length is 21 or 25
                    && GaeBolgStageDungeonIds.Contains(BinaryPrimitives.ReadUInt32LittleEndian(packet.Body))
                    && FindGaeBolgFameFailure(gbScope) is { } failed)
                {
                    await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                        Client110DungeonPackets.EnterRejected(4, (byte)failed.PartySlot), token);
                    return await AnnounceGaeBolgFameFailureAsync(context, packet.Sequence, failed.PartySlot, token);
                }
                effectivePacket = TryRewriteGaeBolgEntryPacket(packet, gbScope.State, runtime.NowUnix(), charId);
            }

            // 全部高级地下城 C16 入口统一守卫：
            // 1) 真实会话中须先走对应 Start 包激活半团本资格，防止绕过扣疲劳/门票/周次免费进图；
            // 2) 未知之森 (100003392/100003393) 分本名望校验；
            // 3) 3 难度高级本将难度钳位在 0..2（普通/冒险/勇士）。
            var (c16Allowed, guardedPacket, c16Rejection) = await CheckAdvancedC16EntryGuardAsync(
                effectivePacket, context, charId, runtime, token);
            if (!c16Allowed)
                return c16Rejection!;
            effectivePacket = guardedPacket;

            var beforePartyRoster = effectivePacket.Opcode is 13 or 14 && charId != 0
                ? runtime.Parties?.ForCharacter(charId)
                : null;

            RouteResult? sharedResult = context.SharedDungeonHandler is { } shared
                && effectivePacket.Opcode is 15 or 16 or 42 or 45 or 72
                ? await shared(effectivePacket, context, token)
                : null;
            RouteResult result = sharedResult ?? await inner.HandleAsync(effectivePacket, context, token);

            if (charId == 0)
                return result;

            var state = runtime.GetOrCreate(charId);
            uint now = runtime.NowUnix();

            // 0. 通过 C16 进入各高级本时同步记录实际副本难度与入图状态
            if (packet.Opcode == 16)
            {
                var enteredRun = context.Session.Snapshot.Get<LocalDungeonState>();
                if (enteredRun?.Definition is { } enteredDef)
                {
                    if (enteredDef.Id == DcodDungeonId)
                    {
                        var dcodScope = runtime.ResolveMeisterScope(context, charId);
                        lock (dcodScope.State.SyncRoot)
                            dcodScope.State.DcodDifficulty = Math.Clamp((int)enteredDef.Difficulty, 0, 2);
                    }
                    else if (enteredDef.Id == WhiteCloudValleyDungeonId)
                    {
                        var wcvScope = runtime.ResolveMeisterScope(context, charId);
                        lock (wcvScope.State.SyncRoot)
                            wcvScope.State.WcvDifficulty = (sbyte)Math.Clamp((int)enteredDef.Difficulty, 0, 2);
                    }
                    else if (enteredDef.Id == SolidarisDungeonId)
                    {
                        var solScope = runtime.ResolveMeisterScope(context, charId);
                        var solState = solScope.State;
                        byte[]? solNotice = null;
                        lock (solState.SyncRoot)
                        {
                            solState.SolidarisDifficulty = Math.Clamp((int)enteredDef.Difficulty, 0, 2);
                            solState.SolidarisCurrentX = enteredRun.Room?.X ?? 0;
                            solState.SolidarisCurrentY = enteredRun.Room?.Y ?? 0;
                            solState.SolidarisNodes.Clear();
                            solState.SolidarisNodes.AddRange(BuildSolidarisInitialNodes(solState.SolidarisDifficulty));
                            solNotice = BuildSolidarisInfoLocked(solState, stateOverride: 2, now);
                        }
                        if (solNotice is not null)
                        {
                            await BroadcastNoticesAsync(solScope, context, packet.Sequence,
                                [(Client110AdvancedDungeonPackets.SolidarisInfoNoticeOpcode, solNotice)], token);
                        }
                    }
                    else if (enteredDef.Id is UnknownForestNormalDungeonId or UnknownForestEvilDungeonId)
                    {
                        var ufScope = runtime.ResolveMeisterScope(context, charId);
                        lock (ufScope.State.SyncRoot)
                            ufScope.State.UnknownForestDungeonId = enteredDef.Id;
                    }
                    if (enteredDef.Id == NoblesseSemiDungeonId)
                    {
                        var semiScope = runtime.ResolveMeisterScope(context, charId);
                        var semiState = semiScope.State;
                        lock (semiState.SyncRoot)
                        {
                            semiState.NoblesseSemiEnteredDungeon = true;
                            semiState.NoblesseSemiDifficulty = Math.Clamp((int)enteredDef.Difficulty, 0, 2);
                            if (semiState.Active != ActiveKind.NoblesseSemi)
                            {
                                semiState.Active = ActiveKind.NoblesseSemi;
                                semiState.NoblesseSemiState = 2;
                                if (semiState.NoblesseSemiStartedAtUnix == 0)
                                    semiState.NoblesseSemiStartedAtUnix = now;
                            }
                        }
                    }

                    int enteredStage = Array.IndexOf(GaeBolgStageDungeonIds, enteredDef.Id);
                    if (enteredStage >= 0)
                    {
                        var gbScope = runtime.ResolveMeisterScope(context, charId);
                        var gbState = gbScope.State;
                        bool shouldSyncInfo = false;
                        lock (gbState.SyncRoot)
                        {
                            if (gbState.Active != ActiveKind.GaeBolg
                                || gbState.GaeBolgStage != enteredStage
                                || gbState.GaeBolgState != 2
                                || gbState.GaeBolgStageCleared)
                            {
                                gbState.Active = ActiveKind.GaeBolg;
                                gbState.GaeBolgStage = enteredStage;
                                gbState.GaeBolgState = 2;
                                gbState.GaeBolgSubState = 0;
                                gbState.GaeBolgStageCleared = false;
                                if (gbState.GaeBolgStartedAtUnix == 0)
                                    gbState.GaeBolgStartedAtUnix = now;
                                if (gbState.GaeBolgDifficulty >= GaeBolgUnselectedDifficulty)
                                {
                                    uint fallbackDiff = enteredStage == 3 && enteredDef.MazeIndex == 1
                                        ? 3u
                                        : Math.Min((uint)enteredDef.Difficulty, 3u);
                                    gbState.GaeBolgDifficulty = fallbackDiff;
                                }
                                if (gbState.GaeBolgStageDiffs[enteredStage] >= GaeBolgUnselectedStageDifficulty
                                    || gbState.GaeBolgSecurityDevices12[enteredStage * 3] < 0)
                                {
                                    gbState.GaeBolgStageDiffs[enteredStage] = gbState.GaeBolgDifficulty;
                                    AssignGaeBolgStageSecurityDevicesLocked(gbState, enteredStage, gbState.GaeBolgDifficulty, now ^ charId);
                                }
                                shouldSyncInfo = true;
                            }
                        }
                        if (shouldSyncInfo)
                            await BroadcastGaeBolgInfoAsync(gbScope, context, packet.Sequence, gbState, now, token);
                    }
                }
                return result;
            }

            // 0b. 频道 88 建队 (C12) / 离队 (C13) / 踢人 (C14)：
            // - 若角色尚停留在 F4 通关结算态 (state=5)，立即复位为 state=7 允许无限制重开下一轮；
            // - 若活跃半团本队伍减员或最后 1 人离队解散，为离队者解锁客户端半团本 UI，并为幸存者自动重算未决 C1991 投票。
            if (packet.Opcode is 12 or 13 or 14)
            {
                if (packet.Opcode is 13 or 14 && beforePartyRoster is not null)
                {
                    await ReconcilePartyDepartureCoreAsync(runtime, beforePartyRoster, context, packet.Sequence, now, token);
                }

                if (packet.Opcode is 12 or 13 && ResolveSpecialChannelId(context) == CodeNameGaeBolgChannelId)
                {
                    var gbScope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = gbScope.State;
                    bool wasReset = false;
                    byte[]? resetInfo = null;
                    lock (gbState.SyncRoot)
                    {
                        if (gbState.GaeBolgF4Cleared && gbState.GaeBolgState == 5)
                        {
                            gbState.ResetGaeBolgLocked();
                            gbState.Active = ActiveKind.None;
                            resetInfo = BuildGaeBolgInfo(gbState, now, (uint)Math.Clamp(gbScope.SenderSlot, 0, 3));
                            wasReset = true;
                        }
                    }
                    if (!ReferenceEquals(state, gbState))
                    {
                        lock (state.SyncRoot)
                        {
                            if (state.GaeBolgF4Cleared && state.GaeBolgState == 5)
                            {
                                state.ResetGaeBolgLocked();
                                state.Active = ActiveKind.None;
                                if (!wasReset)
                                {
                                    resetInfo = BuildGaeBolgInfo(state, now, (uint)Math.Clamp(gbScope.SenderSlot, 0, 3));
                                    wasReset = true;
                                }
                            }
                        }
                    }
                    if (wasReset && resetInfo is not null)
                    {
                        await SendNoticeAsync(context, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode, packet.Sequence, resetInfo, token);
                        await Client110DungeonModule.ProjectSpecialRewards110Async(context, packet.Sequence, token);
                    }
                }
                await SyncUnknownForestTownStateAsync(context, packet, charId, runtime, now, token);
                return result;
            }

            // 1. 进频道 88（代号：盖波加）或进城镇 174（均衡仲裁者）同步 UI 初始状态
            if (packet.Opcode is 4 or 35 or 36 or 120 or 143)
            {
                if (ResolveSpecialChannelId(context) == CodeNameGaeBolgChannelId)
                {
                    var gbScope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = gbScope.State;
                    ushort currentArea = ResolveCurrentArea(context);
                    bool shouldResetFinishedState = packet.Opcode == 4
                        || (packet.Opcode == 36 && currentArea != 2);
                    byte[] gbInfo;
                    byte[]? townReplayN2362 = null;
                    bool shouldRefreshUnlimitedCounts = false;
                    lock (gbState.SyncRoot)
                    {
                        // F4 通关回等候区 (Town 170 Area 2) 需保活 state=5 展示 0x22e 结算面板；
                        // 一旦玩家离开等候区 (C36 切至非 Area 2) 或重新选角进频道 (C4)，立即复位为 state=7 允许无限开下一轮。
                        // 首次落地展示翻牌。成员都收到后，等候区内再移动也可结束旧轮次。
                        shouldResetFinishedState |= packet.Opcode == 36 && currentArea == 2
                            && gbScope.OnlineMembers.All(m => gbState.GaeBolgTownRewardPushedChars.Contains(m.CharId));
                        if (shouldResetFinishedState && gbState.GaeBolgF4Cleared && gbState.GaeBolgState == 5)
                        {
                            gbState.ResetGaeBolgLocked();
                            gbState.Active = ActiveKind.None;
                            shouldRefreshUnlimitedCounts = true;
                        }
                        gbInfo = BuildGaeBolgInfo(gbState, now, (uint)Math.Clamp(gbScope.SenderSlot, 0, 3));
                        // DNF.exe 0xa9d1a0 -> 0xa94db0 -> 0xa8ac70(ui_0x22e, 4) 实证：
                        // 仅当城镇等候区 0x22e 创建后收到 N2362 才切换至 mode=4 翻牌奖励页；
                        // 落地 C35/C120/C143 时为每名成员补推一次 N2362，避免切城销毁副本 UI 后无翻牌。
                        if (packet.Opcode is 35 or 36 or 120 or 143
                            && gbState.GaeBolgF4Cleared
                            && gbState.GaeBolgState == 5
                            && gbState.LastGaeBolgRewardNotice is { } cachedReward
                            && gbState.GaeBolgTownRewardPushedChars.Add(charId))
                        {
                            townReplayN2362 = cachedReward;
                            shouldRefreshUnlimitedCounts = true;
                        }
                    }
                    await SendNoticeAsync(context, Client110AdvancedDungeonPackets.GaeBolgInfoNoticeOpcode, packet.Sequence, gbInfo, token);
                    if (townReplayN2362 is not null)
                        await SendNoticeAsync(context, Client110AdvancedDungeonPackets.GaeBolgClearRewardNoticeOpcode, packet.Sequence, townReplayN2362, token);
                    if (shouldRefreshUnlimitedCounts)
                        await Client110DungeonModule.ProjectSpecialRewards110Async(context, packet.Sequence, token);
                }

                // C120/C143 已由 Client110EntrySyncPipeline 无条件从持久化角色资料下发 N2441；
                // 这里在 C4/C35/C36 进入城镇 174 时按持久化值兜底补同步一次，避免重复发包或跨城丢步。
                if (packet.Opcode is 4 or 35 or 36
                    && context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is { Town: 174 } selected)
                {
                    uint gauge = checked((uint)LocalArbitratorGaugeRules.Read(selected.Gameplay));
                    await SendNoticeAsync(context, Client110AdvancedDungeonPackets.ArbitratorGaugeNoticeOpcode, packet.Sequence,
                        Client110AdvancedDungeonPackets.N2441ArbitratorGauge(gauge), token);
                }
                // 组队模式下 LocalPartyDungeonHost 接管 C42 退图回城后，成员落地 C35/C36 时若本轮暮色已离开副本且未通关，及时清理活跃态并广播 N2325(state=4)
                if (packet.Opcode is 35 or 36)
                {
                    var townRun = context.Session.Snapshot.Get<LocalDungeonState>();
                    if (townRun is null or { Phase: LocalDungeonPhase.Idle })
                    {
                        var semiScope = runtime.ResolveMeisterScope(context, charId);
                        var semiState = semiScope.State;
                        byte[]? retreatNotice = null;
                        lock (semiState.SyncRoot)
                        {
                            if (semiState.Active == ActiveKind.NoblesseSemi && semiState.NoblesseSemiEnteredDungeon && semiState.NoblesseSemiState == 2)
                            {
                                semiState.Active = ActiveKind.None;
                                semiState.NoblesseSemiState = SemiRaidEndState;
                                semiState.NoblesseSemiEnteredDungeon = false;
                                retreatNotice = BuildNoblesseSemiInfo(semiState, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidAbortSubState);
                            }
                        }
                        if (retreatNotice is not null)
                        {
                            await BroadcastNoticesAsync(semiScope, context, packet.Sequence,
                                [(Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode, retreatNotice)], token);
                        }
                    }
                }

                await SyncUnknownForestTownStateAsync(context, packet, charId, runtime, now, token);
                await FlushPendingGaeBolgRewardsAsync(context, packet.Sequence, state, runtime, token);
                await FlushPendingMeisterRewardsAsync(context, packet.Sequence, state, runtime, token);
                await FlushPendingNoblesseSemiRewardsAsync(context, packet.Sequence, state, runtime, token);
                await FlushPendingSimpleAdvancedRewardsAsync(context, packet.Sequence, state, runtime, token);
                return result;
            }

            // 2. 机械七战神 1/2 阶段清房与代号：盖波加 F1~F3 电梯计分 / F4 通关结算
            if (packet.Opcode is 39 or 45 or 46 or 117)
            {
                var afterRun = context.Session.Snapshot.Get<LocalDungeonState>();
                // 机械七战神 1 阶段 (400001561)：DNF.exe 0x15e5955 实证，击败 Boss 通关瞬间必须广播 N2181(phase=0, state=3)，
                // 触发客户端关闭战车 UI(0xb2)、销毁载具并拉起过场动画窗 0x642，播完或 ESC 跳过后发 C1645(1) 安全回城切二阶段。
                if (afterRun is { DungeonCleared: true, Definition.Id: MeisterPhase1DungeonId })
                {
                    var meisterScope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = meisterScope.State;
                    byte[]? phase1ClearNotice = null;
                    lock (meisterState.SyncRoot)
                    {
                        if (meisterState.Active == ActiveKind.Meister
                            && meisterState.MeisterPhase == 0
                            && (meisterState.MeisterState != 3 || !meisterState.MeisterPhase1Completed))
                        {
                            meisterState.MeisterPhase1Completed = true;
                            meisterState.MeisterState = 3;
                            phase1ClearNotice = BuildMeisterInfo(meisterState, stateOverride: 3, now, phaseOverride: 0);
                        }
                    }
                    if (phase1ClearNotice is not null)
                    {
                        await BroadcastNoticesAsync(meisterScope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode, phase1ClearNotice)], token);
                    }
                }
                if (afterRun?.Definition?.Id == MeisterPhase2DungeonId)
                {
                    var meisterScope = runtime.ResolveMeisterScope(context, charId);
                    var meisterState = meisterScope.State;
                    var notices = new List<(ushort Opcode, byte[] Body)>(2);
                    bool roomCleared = afterRun.Room is { } clearedRoom && IsRoomCleared(afterRun, clearedRoom);

                    if (roomCleared || afterRun.DungeonCleared)
                    {
                        bool isBossOrNamedRoom = false;
                        var matchedBossIndices = new List<int>(4);
                        if (roomCleared && afterRun.Room is { } room)
                        {
                            isBossOrNamedRoom = afterRun.Definition is { } def
                                && room.X == def.BossX && room.Y == def.BossY;
                            for (int i = 0; i < room.Monsters.Length; i++)
                            {
                                var monster = room.Monsters[i];
                                if (monster.Type == 3)
                                    isBossOrNamedRoom = true;
                                int bossIdx = Array.IndexOf(MeisterBossMonsterCodes, monster.Code);
                                if (bossIdx >= 0)
                                {
                                    isBossOrNamedRoom = true;
                                    if (!matchedBossIndices.Contains(bossIdx))
                                        matchedBossIndices.Add(bossIdx);
                                }
                            }
                        }

                        lock (meisterState.SyncRoot)
                        {
                            bool partProgressChanged = false;
                            for (int i = 0; i < matchedBossIndices.Count; i++)
                            {
                                int idx = matchedBossIndices[i];
                                // DNF.exe 0x15e3508..0x15e364c 实证：N2181 partProgress[0..3] 必须写入击破领主的真实怪物 ID
                                // （407003280/3556/2200/3879），才能同时触发 4 个脚本全局变量 *_Kill 与 N2248 > 0 计数联动！
                                if (meisterState.MeisterPartProgress[idx] != MeisterBossMonsterCodes[idx])
                                {
                                    meisterState.MeisterPartProgress[idx] = MeisterBossMonsterCodes[idx];
                                    partProgressChanged = true;
                                }
                            }

                            bool gridsChanged = false;
                            if (roomCleared && afterRun.Room is { } r)
                            {
                                var coord = new Client110GridCoord(r.X, r.Y);
                                if (!meisterState.MeisterClearedGrids.Contains(coord))
                                {
                                    if (meisterState.MeisterClearedGrids.Count < 16)
                                    {
                                        meisterState.MeisterClearedGrids.Add(coord);
                                        if (isBossOrNamedRoom)
                                            meisterState.MeisterBossGrids.Add(coord);
                                        gridsChanged = true;
                                    }
                                    else if (isBossOrNamedRoom)
                                    {
                                        int replaceIdx = -1;
                                        for (int i = 0; i < meisterState.MeisterClearedGrids.Count; i++)
                                        {
                                            if (!meisterState.MeisterBossGrids.Contains(meisterState.MeisterClearedGrids[i]))
                                            {
                                                replaceIdx = i;
                                                break;
                                            }
                                        }
                                        if (replaceIdx >= 0)
                                        {
                                            meisterState.MeisterClearedGrids.RemoveAt(replaceIdx);
                                            meisterState.MeisterClearedGrids.Add(coord);
                                            meisterState.MeisterBossGrids.Add(coord);
                                            gridsChanged = true;
                                        }
                                    }
                                }
                                else if (isBossOrNamedRoom)
                                {
                                    meisterState.MeisterBossGrids.Add(coord);
                                }
                            }

                            if (gridsChanged)
                            {
                                notices.Add((Client110AdvancedDungeonPackets.MeisterClearedGridsNoticeOpcode,
                                    Client110AdvancedDungeonPackets.N2244MeisterClearedGrids(meisterState.MeisterClearedGrids.ToArray())));
                            }

                            if (afterRun.DungeonCleared)
                            {
                                bool becameClearedEnd = meisterState.MeisterState != SemiRaidEndState
                                    || meisterState.Active == ActiveKind.Meister
                                    || partProgressChanged;
                                meisterState.MeisterPhase = 1;
                                meisterState.MeisterState = SemiRaidEndState;
                                meisterState.Active = ActiveKind.None;
                                meisterState.ResetMeisterVoteLocked();
                                if (becameClearedEnd)
                                {
                                    notices.Add((Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode,
                                        BuildMeisterInfo(meisterState, stateOverride: SemiRaidEndState, now, phaseOverride: 1, subStateOverride: SemiRaidClearSubState)));
                                }
                            }
                            else if (partProgressChanged)
                            {
                                notices.Add((Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode,
                                    BuildMeisterInfo(meisterState, null, now)));
                            }
                        }

                        if (notices.Count > 0)
                            await BroadcastNoticesAsync(meisterScope, context, packet.Sequence, notices, token);
                    }

                    // A failed progress notification can leave the clear committed before rewards run.
                    // Replay must reach the existing reward guard instead of requiring a new clear edge.
                    if (afterRun is { DungeonCleared: true })
                        await CommitMeisterClearRewardsAsync(meisterScope, context, packet.Sequence, runtime, now, token);
                }

                // 毁坏的寂静城 / 白云溪谷 / 索利达里斯 图内推进、通关瞬间推 state=3 及原子直发专属通关奖励
                if (afterRun?.Definition?.Id is DcodDungeonId or WhiteCloudValleyDungeonId or SolidarisDungeonId)
                {
                    var simpleScope = runtime.ResolveMeisterScope(context, charId);
                    await HandleSimpleSemiRaidInDungeonProgressAsync(afterRun, simpleScope, context, packet.Sequence, runtime, now, token);
                }

                // 未知之森 (100003392 / 100003393) 通关瞬间广播 N2419 + N2418(state=3) 并原子直发奖励礼盒
                if (afterRun is { DungeonCleared: true, Definition.Id: var clearedUfId }
                    && clearedUfId is UnknownForestNormalDungeonId or UnknownForestEvilDungeonId)
                {
                    var ufScope = runtime.ResolveMeisterScope(context, charId);
                    await TryCommitUnknownForestClearAsync(ufScope, context, packet.Sequence, clearedUfId, runtime, now, token);
                }

                // 贵族机要：暮色 (100003315) 图内实时推进 4 领主 / 边路网格进度、记录博尔特自毁补偿，并在通关瞬间幂等入队全队 PVF 奖励 + 广播 N2325(state=3)
                if (afterRun?.Definition is { Id: NoblesseSemiDungeonId } semiDef)
                {
                    var semiScope = runtime.ResolveMeisterScope(context, charId);
                    var semiState = semiScope.State;
                    byte[]? liveNotice = null;
                    bool shouldEnqueueClearRewards = false;

                    lock (semiState.SyncRoot)
                    {
                        semiState.NoblesseSemiEnteredDungeon = true;
                        semiState.NoblesseSemiDifficulty = Math.Clamp((int)semiDef.Difficulty, 0, 2);
                        if (semiState.Active != ActiveKind.NoblesseSemi && !afterRun.DungeonCleared)
                        {
                            semiState.Active = ActiveKind.NoblesseSemi;
                            semiState.NoblesseSemiState = 2;
                            if (semiState.NoblesseSemiStartedAtUnix == 0)
                                semiState.NoblesseSemiStartedAtUnix = now;
                        }

                        // 记录博尔特MX-3 (100008790) 本局是否发生脚本自毁（C39 owner=0xFFFF），通关时自动补偿一次博尔特 105 史诗 Roll
                        if (packet.Opcode == 39 && afterRun.Room is { MapId: 100008790u }
                            && packet.Body.Length >= 8
                            && BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(6, 2)) == ushort.MaxValue)
                        {
                            semiState.NoblesseSemiVoltScriptedKill = true;
                        }

                        bool gridChanged = false;
                        for (int i = 0; i < semiState.NoblesseSemiNodes.Count; i++)
                        {
                            var node = semiState.NoblesseSemiNodes[i];
                            if (node.Cleared != 0)
                                continue;
                            bool roomNowCleared = afterRun.ClearedRooms.Contains((node.X, node.Y))
                                || (afterRun.Room is { } curRoom && curRoom.X == node.X && curRoom.Y == node.Y && IsRoomCleared(afterRun, curRoom));
                            if (roomNowCleared)
                            {
                                semiState.NoblesseSemiNodes[i] = node with { Cleared = 1 };
                                gridChanged = true;
                            }
                        }

                        if (afterRun.DungeonCleared)
                        {
                            bool becameCleared = semiState.NoblesseSemiState != SemiRaidEndState || !semiState.NoblesseSemiRewardGranted;
                            for (int i = 0; i < semiState.NoblesseSemiNodes.Count; i++)
                            {
                                if (semiState.NoblesseSemiNodes[i].X == 5 && semiState.NoblesseSemiNodes[i].Y == 1)
                                    semiState.NoblesseSemiNodes[i] = semiState.NoblesseSemiNodes[i] with { Cleared = 1 };
                            }
                            semiState.NoblesseSemiState = SemiRaidEndState;
                            semiState.Active = ActiveKind.None;
                            if (becameCleared)
                            {
                                liveNotice = BuildNoblesseSemiInfo(semiState, stateOverride: SemiRaidEndState, now, subStateOverride: SemiRaidClearSubState);
                                shouldEnqueueClearRewards = !semiState.NoblesseSemiRewardGranted;
                            }
                        }
                        else if (gridChanged)
                        {
                            liveNotice = BuildNoblesseSemiInfo(semiState, stateOverride: 2, now);
                        }
                    }

                    if (shouldEnqueueClearRewards)
                        await CommitNoblesseSemiClearRewardsAsync(semiScope, context, packet.Sequence, runtime, now, token);

                    if (liveNotice is not null)
                    {
                        await BroadcastNoticesAsync(semiScope, context, packet.Sequence,
                            [(Client110AdvancedDungeonPackets.NoblesseSemiInfoNoticeOpcode, liveNotice)], token);
                    }
                }

                // 代号：盖波加 F1~F3 电梯间通关时幂等结算本层积分、置 isStageCleared=1 并刷新 N2361 计分板
                if (afterRun is { DungeonCleared: true, Definition.Id: var clearedGbId }
                    && clearedGbId is 100003322u or 100003323u or 100003324u)
                {
                    int stageIdx = Array.IndexOf(GaeBolgStageDungeonIds, clearedGbId);
                    var gbScope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = gbScope.State;
                    bool scoreBroadcastNeeded = false;
                    lock (gbState.SyncRoot)
                    {
                        bool awarded = AwardGaeBolgStageScoreLocked(gbState, stageIdx);
                        if (awarded || !gbState.GaeBolgStageCleared)
                        {
                            gbState.GaeBolgStageCleared = true;
                            scoreBroadcastNeeded = true;
                        }
                    }
                    if (scoreBroadcastNeeded)
                        await BroadcastGaeBolgInfoAsync(gbScope, context, packet.Sequence, gbState, now, token);
                }

                // 代号：盖波加 F4 3/4 阶段 (100003325 Maze 1 map100008824)：
                // 击杀赫兹 (109015883) 后立即向全队广播 N2361[+0x35]=1 (isClearedHerz)，
                // 客户端 0xa96031 -> 0xa84440 置位 c:is_cleared_herz=1 并切换 Boss 血条至 109015728..109015731，
                // 驱动 phase_die_02/action/loop.act 在 15s 窗口内唤出 3Phase 盖波加本体 (109015730)。
                if (afterRun is { DungeonCleared: false, Definition: { Id: var gbF4Id, MazeIndex: 1 } gbF4Def }
                    && gbF4Id == GaeBolgStageDungeonIds[3]
                    && IsGaeBolgHerzDead(afterRun, gbF4Def))
                {
                    var gbScope = runtime.ResolveMeisterScope(context, charId);
                    var gbState = gbScope.State;
                    bool herzBroadcastNeeded = false;
                    lock (gbState.SyncRoot)
                    {
                        if (!gbState.GaeBolgHerzCleared)
                        {
                            gbState.GaeBolgHerzCleared = true;
                            gbState.Active = ActiveKind.GaeBolg;
                            gbState.GaeBolgStage = 3;
                            gbState.GaeBolgState = 2;
                            gbState.GaeBolgSubState = 0;
                            herzBroadcastNeeded = true;
                        }
                    }
                    if (herzBroadcastNeeded)
                        await BroadcastGaeBolgInfoAsync(gbScope, context, packet.Sequence, gbState, now, token);
                }

                // 代号：盖波加 F4 (100003325) 通关时（支持 C39/C117/C46 任意入口幂等防重）广播 N2362 + N2361(state=3, subState=1) 并入队全员奖励
                if (afterRun is { DungeonCleared: true } && afterRun.Definition?.Id == GaeBolgStageDungeonIds[3])
                {
                    var gbScope = runtime.ResolveMeisterScope(context, charId);
                    await TryCommitGaeBolgF4ClearAsync(gbScope, context, packet.Sequence, runtime, now, token);
                }
                return result;
            }

            // 3. C42/C72 副本退图：仅当副本已真正退出（放过 ChoicePreview 预览包）时推进多阶段状态机或结束本轮半团本
            if (packet.Opcode is 42 or 72 && beforeDungeonId != 0)
            {
                var afterExitRun = context.Session.Snapshot.Get<LocalDungeonState>();
                if (HasDungeonTrulyExited(afterExitRun, result))
                {
                    if (beforeDungeonId is MeisterPhase1DungeonId or MeisterPhase2DungeonId)
                    {
                        var meisterScope = runtime.ResolveMeisterScope(context, charId);
                        await HandleMeisterExitAsync(meisterScope, context, packet.Sequence, beforeDungeonId, wasCleared, runtime, now, token);
                    }
                    else if (beforeDungeonId is 100003322u or 100003323u or 100003324u or 100003325u)
                    {
                        var gbScope = runtime.ResolveMeisterScope(context, charId);
                        await HandleGaeBolgExitAsync(gbScope, context, packet.Sequence, beforeDungeonId, wasCleared, runtime, now, token);
                    }
                    else if (beforeDungeonId == NoblesseSemiDungeonId)
                    {
                        var semiScope = runtime.ResolveMeisterScope(context, charId);
                        await HandleNoblesseSemiExitAsync(semiScope, context, packet.Sequence, wasCleared, runtime, now, token);
                    }
                    else if (beforeDungeonId is DcodDungeonId or WhiteCloudValleyDungeonId or SolidarisDungeonId)
                    {
                        var simpleScope = runtime.ResolveMeisterScope(context, charId);
                        await HandleSimpleSemiRaidExitAsync(simpleScope, context, packet.Sequence, beforeDungeonId, wasCleared, now, token);
                    }
                    else if (beforeDungeonId is UnknownForestNormalDungeonId or UnknownForestEvilDungeonId)
                    {
                        var ufScope = runtime.ResolveMeisterScope(context, charId);
                        await HandleUnknownForestExitAsync(ufScope, context, packet.Sequence, beforeDungeonId, wasCleared, runtime, now, token);
                    }
                    await FlushPendingGaeBolgRewardsAsync(context, packet.Sequence, state, runtime, token);
                    await FlushPendingMeisterRewardsAsync(context, packet.Sequence, state, runtime, token);
                    await FlushPendingNoblesseSemiRewardsAsync(context, packet.Sequence, state, runtime, token);
                    await FlushPendingSimpleAdvancedRewardsAsync(context, packet.Sequence, state, runtime, token);
                }
            }

            return result;
        }
    }

    private static bool IsRoomCleared(LocalDungeonState run, LocalDungeonRoom room)
    {
        if (run.ClearedRooms.Contains((room.X, room.Y)))
            return true;

        bool hasBlocking = false;
        for (int i = 0; i < room.Monsters.Length; i++)
        {
            if (room.Monsters[i].BlocksRoom)
            {
                hasBlocking = true;
                break;
            }
        }
        if (!hasBlocking)
            return true;

        ushort first;
        try
        {
            first = run.Definition is not null
                ? LocalDungeonNavigation.ActorBase(run)
                : run.ActorFirst;
        }
        catch (InvalidDataException)
        {
            first = run.ActorFirst;
        }

        for (int i = 0; i < room.Monsters.Length; i++)
        {
            if (!room.Monsters[i].BlocksRoom)
                continue;
            ushort actor = checked((ushort)(first + i));
            if (!run.DeadActors.Contains(actor))
                return false;
        }
        return true;
    }
}
