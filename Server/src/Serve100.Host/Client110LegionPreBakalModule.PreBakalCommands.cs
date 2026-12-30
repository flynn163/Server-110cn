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
    // Pre-Bakal Start Handler (C2064 -> ACK 2064 + N2290 + N2291)
    // -------------------------------------------------------------------------

    private sealed class PreBakalStartHandler(RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110LegionPreBakalPackets.ReadC2064(packet.Body);

            if (!TryGetCharacter(context, out var account, out var character))
            {
                byte[] fail = Client110LegionPreBakalPackets.WrapClass1AckFailure(
                    (ushort)PreBakalMemberCheckError,
                    Client110LegionPreBakalPackets.Ack2064Failure(PreBakalMemberCheckError, [LegionGateErrorCode, 0, 0, 0]));
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.PreBakalStartOpcode, packet.Sequence, fail, token);
                return new("Client110PreBakalNoCharacter");
            }

            var scope = ResolvePartyScope(runtime, context, account, character);
            var state = scope.AuthoritativeState;
            bool alreadyStarting;
            lock (state.SyncRoot)
                alreadyStarting = state.PreBakalState == PreBakalStateStarting;

            uint[] memberErrors = new uint[4];
            if (!scope.IsSenderLeader)
                memberErrors[0] = LegionGateErrorCode;
            else if (!alreadyStarting)
            {
                if (runtime.EnforceWeeklyQuotas)
                {
                    foreach (var member in scope.OnlineMembers)
                        await runtime.HydrateWeeklyUsageAsync(member.Account.Account, member.Character.Id, member.OwnState, token);
                }
                CheckPreBakalEntryGates(scope, runtime, memberErrors);
            }

            if (memberErrors.Any(error => error != 0))
            {
                byte[] failBody = Client110LegionPreBakalPackets.WrapClass1AckFailure(
                    (ushort)PreBakalMemberCheckError,
                    Client110LegionPreBakalPackets.Ack2064Failure(PreBakalMemberCheckError, memberErrors));
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.PreBakalStartOpcode, packet.Sequence, failBody, token);
                await context.RecordResultAsync("Client110PreBakalStartRejected", $"memberErrs={string.Join(',', memberErrors)}");
                return new("Client110PreBakalStartRejected", $"memberErr={memberErrors.FirstOrDefault(e => e != 0)}");
            }

            if (alreadyStarting)
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.PreBakalStartOpcode,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckSuccess(Client110LegionPreBakalPackets.Ack2064Success()),
                    token);
                await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token, includeCounts: true);
                return new("Client110PreBakalStartCountdownReplay");
            }

            bool useCountdown = runtime.PreBakalStartCountdownMs > 0;
            uint countdownSeconds = useCountdown
                ? (uint)Math.Max(1, (runtime.PreBakalStartCountdownMs + 999) / 1000)
                : 0u;
            Guid runToken;
            lock (state.SyncRoot)
            {
                state.ResetPreBakalBoard(runtime.Catalog.PreBakal, runtime.StrictGates);
                state.PreBakalState = useCountdown ? PreBakalStateStarting : PreBakalStateInProgress;
                if (useCountdown && scope.Roster is null)
                    state.PreBakalSoloCountdownOwner = context.Session;
                state.PreBakalSubState = 1;
                state.PreBakalCountdownSeconds = countdownSeconds;
                state.PreBakalStartedAtUtc = useCountdown ? null : runtime.Clock();
                state.PreBakalReenterCooldownEndUnix = 0;
                state.PreBakalRunCounter++;
                runToken = Guid.NewGuid();
                state.ActivePartyRunToken = runToken;
            }

            if (!useCountdown)
                ChargePreBakalEntryCounts(scope, runtime);

            try
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.PreBakalStartOpcode,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckSuccess(Client110LegionPreBakalPackets.Ack2064Success()),
                    token);
                await BroadcastPreBakalPanelsAsync(scope, context, packet.Sequence, runtime, token, includeCounts: true);
            }
            finally
            {
                if (useCountdown)
                    SchedulePreBakalStartCountdown(scope, context, runToken, runtime);
            }

            await context.RecordResultAsync("Client110PreBakalStarted",
                $"character={character.Id}; strict={runtime.StrictGates}; members={scope.OnlineMembers.Count}; countdownMs={runtime.PreBakalStartCountdownMs}");
            return new("Client110PreBakalStarted", useCountdown ? $"countdownMs={runtime.PreBakalStartCountdownMs}" : null);
        }

        private static void CheckPreBakalEntryGates(LegionPartyScope scope, RuntimeState runtime, uint[] errors)
        {
            if (!runtime.StrictGates && !runtime.EnforceWeeklyQuotas)
                return;

            foreach (var member in scope.OnlineMembers)
            {
                int slot = Math.Clamp((int)member.Slot, 0, errors.Length - 1);
                long fame = LocalFarmingDungeonRules.Fame(member.Character);
                lock (member.OwnState.SyncRoot)
                {
                    if (runtime.StrictGates && fame < runtime.Catalog.PreBakal.RequiredFame)
                        errors[slot] = LegionGateErrorCode;
                    else if (runtime.EnforceWeeklyQuotas && member.OwnState.PreBakalWeeklyEntryUsed >= runtime.Catalog.PreBakal.WeeklyEntryLimit)
                        errors[slot] = PreBakalWeeklyCountError;
                }
            }
        }

        private static void ChargePreBakalEntryCounts(LegionPartyScope scope, RuntimeState runtime)
        {
            if (!runtime.EnforceWeeklyQuotas)
                return;

            foreach (var member in scope.OnlineMembers)
            {
                lock (member.OwnState.SyncRoot)
                {
                    if (member.OwnState.PreBakalWeeklyEntryUsed < runtime.Catalog.PreBakal.WeeklyEntryLimit)
                        member.OwnState.PreBakalWeeklyEntryUsed++;
                }
                _ = runtime.PersistWeeklyUsageAsync(
                    member.Account.Account,
                    member.Character.Id,
                    Client110AdvancedDungeonWeeklyRules.PreBakalBucketDungeonId,
                    isRewardClear: false,
                    CancellationToken.None);
            }
        }

        private static void SchedulePreBakalStartCountdown(
            LegionPartyScope initialScope, RouteContext leaderContext, Guid expectedRunToken, RuntimeState runtime)
        {
            var state = initialScope.AuthoritativeState;
            CancellationTokenSource source;
            CancellationToken ct;
            lock (state.SyncRoot)
            {
                if (state.PreBakalState != PreBakalStateStarting || state.ActivePartyRunToken != expectedRunToken)
                    return;

                source = new CancellationTokenSource();
                ct = source.Token;
                state.PreBakalStartCountdownCts = source;
            }

            _ = Task.Run(async () =>
            {
                RouteContext? activeLeader = null;
                LegionPartyScope? scope = null;
                string reason = "The initiating character or party is no longer available";
                try
                {
                    await Task.Delay(runtime.PreBakalStartCountdownMs, ct).ConfigureAwait(false);
                    (activeLeader, scope) = ResolveCountdownLeader(initialScope, leaderContext, runtime);
                    if (activeLeader is not null && scope is not null)
                    {
                        var errors = new uint[4];
                        CheckPreBakalEntryGates(scope, runtime, errors);
                        if (errors.Any(error => error != 0))
                        {
                            reason = $"Member entry gates changed: {string.Join(',', errors)}";
                            return;
                        }

                        bool IsCurrent()
                        {
                            lock (state.SyncRoot)
                                return state.ActivePartyRunToken == expectedRunToken && state.PreBakalState == PreBakalStateStarting;
                        }

                        var (info, gauge) = BuildPreBakalNotices(state, runtime, entering: true);
                        void PrepareFrames(ManagedDungeonEntry entry)
                        {
                            entry.Frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalInfoNoticeOpcode, 0, info));
                            entry.Frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.PreBakalLocalGaugeNoticeOpcode, 0, gauge));
                        }

                        var failure = await TryEnterManagedDungeonForPartyAsync(runtime, scope, activeLeader, 0,
                            runtime.Catalog.PreBakal.DungeonId, IsCurrent, entry => PublishManagedEntryAsync(entry, ct), ct,
                            prepareFrames: PrepareFrames).ConfigureAwait(false);
                        if (failure is not null)
                        {
                            reason = failure;
                            return;
                        }

                        lock (state.SyncRoot)
                        {
                            if (!IsCurrent())
                                return;

                            state.PreBakalStartCountdownCts = null;
                            state.PreBakalSoloCountdownOwner = null;
                            state.PreBakalCountdownSeconds = 0;
                            state.PreBakalState = PreBakalStateInProgress;
                            state.PreBakalStartedAtUtc = runtime.Clock();
                        }

                        ChargePreBakalEntryCounts(scope, runtime);
                        await activeLeader.RecordResultAsync("Client110PreBakalCountdownAutoEntered",
                            $"members={scope.OnlineMembers.Count}").ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException ex)
                {
                    reason = ex.Message;
                }
                catch (Exception ex)
                {
                    reason = ex.ToString();
                }
                finally
                {
                    bool canceled = false;
                    lock (state.SyncRoot)
                    {
                        if (ReferenceEquals(state.PreBakalStartCountdownCts, source))
                        {
                            state.PreBakalStartCountdownCts = null;
                            state.PreBakalSoloCountdownOwner = null;
                            state.PreBakalCountdownSeconds = 0;
                            state.PreBakalState = PreBakalStateIdle;
                            state.PreBakalSubState = 0;
                            state.ActivePartyRunToken = Guid.Empty;
                            canceled = true;
                        }
                    }
                    source.Dispose();

                    if (canceled)
                    {
                        (activeLeader, scope) = ResolveCountdownLeader(initialScope, leaderContext, runtime);
                        var diagnosticContext = activeLeader ?? leaderContext;
                        await diagnosticContext.RecordResultAsync("Client110PreBakalCountdownCanceled", reason).ConfigureAwait(false);
                        if (activeLeader is not null && scope is not null)
                            await BroadcastPreBakalPanelsAsync(scope, activeLeader, 0, runtime, CancellationToken.None, includeCounts: true);
                    }
                }
            });
        }

        private static (RouteContext? Leader, LegionPartyScope? Scope) ResolveCountdownLeader(
            LegionPartyScope initialScope, RouteContext originalLeader, RuntimeState runtime)
        {
            var candidates = initialScope.Roster is null
                ? [originalLeader]
                : initialScope.OnlineMembers.Select(member => member.Context)
                    .Concat(originalLeader.OnlinePeers?.Invoke() ?? [])
                    .DistinctBy(peer => peer.Session.Id);
            foreach (var candidate in candidates)
            {
                if (!candidate.Session.Snapshot.Active || candidate.ChannelId != originalLeader.ChannelId
                    || !TryGetCharacter(candidate, out var account, out var character))
                    continue;

                var scope = ResolvePartyScope(runtime, candidate, account, character);
                if (scope.IsSenderLeader && scope.Roster?.Generation == initialScope.Roster?.Generation
                    && ReferenceEquals(scope.AuthoritativeState, initialScope.AuthoritativeState))
                    return (candidate, scope);
            }

            return (null, null);
        }
    }

    // -------------------------------------------------------------------------
    // Party Movie Skip Handler (C1645)
    // -------------------------------------------------------------------------

    private sealed class PartyMovieSkipHandler(RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC1645(packet.Body);
            int channelType = ResolveActiveChannelType(context);

            // 110CN 全屏过场窗 0x642（军团 / 机械崛起：开战 / 巴卡尔 / 其他副本）跳过同步：
            // 收到 C1645(skip!=0) 时统一向单人或小队全员广播 0B N1660 (DNF.exe 0x39a8f70 -> 0x37d9b50)，确保按 ESC 立即关闭电影窗。
            if (context.Client110Bridge && req.SkipFlag != 0)
            {
                if (TryGetCharacter(context, out var skipAccount, out var skipChar))
                {
                    var skipScope = ResolvePartyScope(runtime, context, skipAccount, skipChar);
                    await BroadcastNoticesToPartyAsync(
                        skipScope,
                        context,
                        packet.Sequence,
                        [(Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode, [])],
                        token);
                }
                else
                {
                    await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode, packet.Sequence, [], token);
                }
            }

            // 机械崛起：开战胜利动画（state=3, subState=1）播完或跳过后客户端发送 C1645(0x66d)：
            // DNF.exe 0xe1be9a 实证客户端在胜利态不会自行发 C72 回城，必须由服务端推进至 state=5 (PreBakalStateReward)
            // 并主动将单人/全队安全传回等待区 (161, 2)（先补发 N2292 再发 N2290(state=5) + Area/Town(161, 2)），
            // 确保客户端回到城镇态满足 0xe16bf5/0xe16c2f/0xe1a320/0xe1f837 全部条件自动弹出 0x229 开战结算翻牌面板！
            if ((channelType == runtime.Catalog.PreBakal.ChannelType
                    || (IsInManagedDungeon(context, runtime.Catalog, out uint dgn) && dgn == runtime.Catalog.PreBakal.DungeonId))
                && TryGetCharacter(context, out var account, out var character))
            {
                var scope = ResolvePartyScope(runtime, context, account, character);
                var state = scope.AuthoritativeState;
                bool shouldReturnForReward = false;
                lock (state.SyncRoot)
                {
                    if (state.PreBakalState is PreBakalStateCleared or PreBakalStateReward
                        && state.PreBakalSubState != PreBakalSubStateFailure)
                    {
                        shouldReturnForReward = true;
                    }
                }
                if (shouldReturnForReward)
                {
                    await ReturnPartyToPreBakalWaitingAreaAsync(
                        scope,
                        context,
                        packet.Sequence,
                        runtime,
                        token,
                        targetState: PreBakalStateReward,
                        targetSubState: PreBakalSubStateVictory,
                        includeCounts: true);
                }
            }

            await context.RecordResultAsync("Client110PartyMovieSkip", $"skip={req.SkipFlag}; channel={channelType}");
            return new("Client110PartyMovieSkipped", $"skip={req.SkipFlag}");
        }
    }
}
