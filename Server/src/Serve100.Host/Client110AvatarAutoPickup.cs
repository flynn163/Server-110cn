using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 稀有/神器装扮自动拾物调度与投影协调器（纯服务端原生协议驱动：走权威拾取事务 + 推送 N39 + N14/N13，不发伪 ACK43）。
/// </summary>
internal static class Client110AvatarAutoPickup
{
    private sealed record PendingSweep(Guid RunId, byte X, byte Y);

    private sealed class SessionState
    {
        public PendingSweep? Pending;

        public void Release(PendingSweep sweep)
        {
            lock (this)
                if (ReferenceEquals(Pending, sweep))
                    Pending = null;
        }
    }

    private static readonly ConditionalWeakTable<GameSession, SessionState> States = new();

    /// <summary>PVF 装扮稀有度查询器，由 GameplayRoutes 在启动时挂载，单测可直接注入。</summary>
    internal static Func<uint, byte>? GradeLookup { get; set; }

    /// <summary>单测延迟覆写钩子；生产环境保持 null，使用策略默认延迟（稀有 1200ms / 神器 450ms）。</summary>
    internal static Func<Client110AvatarAutoPickupTier, TimeSpan>? DelayOverride { get; set; }

    /// <summary>组队共享副本协调器，由 GameplayRoutes 挂载，确保组队本自动拾取走协调器锁与原子事务。</summary>
    internal static LocalPartyDungeonCoordinator? PartyCoordinator { get; set; }

    internal static Client110AvatarAutoPickupPolicy Evaluate(LocalCharacter? character)
        => Client110AvatarAutoPickupRules.Evaluate(character, GradeLookup);

    /// <summary>
    /// 在 N38 地面掉落发往客户端后调度延迟自动拾取（不阻塞战斗，保留掉落闪光展示）。
    /// 同房已有未到期定时器时不重复排期也不推迟，确保首波掉落准点吸入且高频击杀不堆定时器。
    /// </summary>
    internal static void ScheduleAfterDrops(
        RouteContext liveContext,
        LocalDungeonState? run,
        LocalCharacter? character)
    {
        if (run is null
            || run.RunId == Guid.Empty
            || run.Phase != LocalDungeonPhase.Ready
            || run.Death is not null
            || run.Room is not { } room
            || character is null
            || !liveContext.Session.Snapshot.Active)
        {
            return;
        }

        var policy = Evaluate(character);
        if (!policy.Enabled)
            return;

        var eligible = Client110AvatarAutoPickupRules.SelectEligibleDrops(run, character.Id, maxCount: 1,
            assets: liveContext.Session.Snapshot.Get<LocalAssetsSnapshot>());
        if (eligible.IsEmpty)
            return;

        var state = States.GetOrCreateValue(liveContext.Session);
        var sweep = new PendingSweep(run.RunId, room.X, room.Y);
        lock (state)
        {
            if (state.Pending == sweep)
                return;
            state.Pending = sweep;
        }

        TimeSpan delay = DelayOverride?.Invoke(policy.Tier) ?? policy.Delay;
        if (delay < TimeSpan.Zero)
            delay = TimeSpan.Zero;

        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay).ConfigureAwait(false);

                await ExecuteScheduledSweepAsync(liveContext, state, sweep).ConfigureAwait(false);
            }
            catch
            {
                // 后台自动拾取为尽力而为增强，绝不可抛出未观测异常影响宿主或中断会话。
            }
            finally
            {
                state.Release(sweep);
            }
        });
    }

    /// <summary>
    /// 切房（C45）前调用（调用方已持有当前会话或队长投影锁）：
    /// 仅神器装扮（8件套，SweepOnRoomMove=true）在过图前同步扫光本房残留掉落，实现全房无死角不漏件。
    /// </summary>
    internal static async ValueTask SweepBeforeRoomMoveLockedAsync(
        RouteContext context,
        CancellationToken token,
        LocalPartyDungeonCoordinator? partyCoordinator = null)
    {
        if (!context.Session.Snapshot.Active)
            return;

        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var run = context.Session.Snapshot.Get<LocalDungeonState>();
        if (account?.Selected is not { Gameplay.Initialized: true } character || run is null)
            return;

        var policy = Evaluate(character);
        if (!policy.SweepOnRoomMove)
            return;

        await SweepCurrentRoomLockedAsync(context, run.RunId, run.Room?.X ?? 0, run.Room?.Y ?? 0, partyCoordinator ?? PartyCoordinator, token);
    }

    /// <summary>
    /// 玩家主动/踩金币触发一次 C43 拾取后调用（调用方已持有投影锁）：
    /// 稀有/神器装扮顺手将本房其余可拾取掉落一并连锁吸入，告别连按 X。
    /// </summary>
    internal static async ValueTask SweepChainAfterManualPickupLockedAsync(
        RouteContext context,
        CancellationToken token,
        LocalPartyDungeonCoordinator? partyCoordinator = null)
    {
        if (!context.Session.Snapshot.Active)
            return;

        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var run = context.Session.Snapshot.Get<LocalDungeonState>();
        if (account?.Selected is not { Gameplay.Initialized: true } character || run is null || run.Room is not { } room)
            return;

        var policy = Evaluate(character);
        if (!policy.ChainOnManualPickup)
            return;

        await SweepCurrentRoomLockedAsync(context, run.RunId, room.X, room.Y, partyCoordinator ?? PartyCoordinator, token);
    }

    private static async Task ExecuteScheduledSweepAsync(
        RouteContext context,
        SessionState state,
        PendingSweep sweep)
    {
        if (!context.Session.Snapshot.Active)
            return;

        var coordinator = PartyCoordinator;
        var cohort = coordinator?.ForSession(context.Session.Id);
        var gate = cohort is not null
            ? LocalSessionProjectionGate.ForParty(cohort.Roster.Generation)
            : LocalSessionProjectionGate.For(context.Session);
        await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            // Only coalesce drops until we take the snapshot. A later break needs its own sweep,
            // even if the previous worker has not finished sending the pickup notices yet.
            state.Release(sweep);
            await SweepCurrentRoomLockedAsync(context, sweep.RunId, sweep.X, sweep.Y, coordinator, CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// 在已持有对应投影锁的前提下，权威执行当前房间内所有归属本人的剩余地面掉落拾取，
    /// 并下发原生 N39 + N14/N13（绝不发伪 ACK43）。
    /// </summary>
    internal static async ValueTask<int> SweepCurrentRoomLockedAsync(
        RouteContext context,
        Guid expectedRunId,
        byte expectedRoomX,
        byte expectedRoomY,
        LocalPartyDungeonCoordinator? coordinator,
        CancellationToken token)
    {
        if (!context.Session.Snapshot.Active)
            return 0;

        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var run = context.Session.Snapshot.Get<LocalDungeonState>();
        if (account?.Selected is not { Gameplay.Initialized: true, Gameplay.Progression.Hp: > 0 } character
            || run is null
            || run.RunId != expectedRunId
            || run.Phase != LocalDungeonPhase.Ready
            || run.Death is not null
            || run.Room is not { } room
            || room.X != expectedRoomX
            || room.Y != expectedRoomY)
        {
            return 0;
        }

        // 若已经进入通关结算并选择离场则不再自动拾取，避免与退图包竞争。
        if (context.Session.Snapshot.Get<LocalDungeonSettlementState>() is { ExitOption: not null } settlement
            && settlement.Current(account, run))
        {
            return 0;
        }

        var policy = Evaluate(character);
        if (!policy.Enabled)
            return 0;

        var drops = Client110AvatarAutoPickupRules.SelectEligibleDrops(run, character.Id,
            assets: context.Session.Snapshot.Get<LocalAssetsSnapshot>());
        if (drops.IsEmpty)
            return 0;

        bool isSharedPartyRun = coordinator is not null
            && (run.GuildParty?.Matches(run) == true || LocalOperationHopeAdmission.IsSharedCombatRun(run))
            && coordinator.ForSession(context.Session.Id) is not null;

        int pickedCount = 0;

        if (isSharedPartyRun)
        {
            var identity = LocalPartyIdentity.CaptureSelection(context.Session, context.ChannelId);
            if (identity is null)
                return 0;

            foreach (var drop in drops)
            {
                var before = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                var cmd = Client110AvatarAutoPickupRules.BuildSyntheticPickupCommand(drop);
                var result = await coordinator!.ExecuteAsync(identity, cmd, token);
                if (!result.Accepted)
                    continue;

                var memberOutcome = result.Members
                    .FirstOrDefault(m => m.Identity.Session == context.Session)?.Outcome as LocalDungeonPickupOutcome;
                if (memberOutcome is null || memberOutcome.Result != LocalDungeonPickupStatus.Accepted)
                    continue;

                await SendAutoPickupNoticesAsync(context, memberOutcome, before, token);
                pickedCount++;
            }
        }
        else if (run.WeiyangEntry is not null)
        {
            // 未央单件拾取需要独立永久配方收据，逐件走 LocalDungeonPickupCommand。
            foreach (var drop in drops)
            {
                var before = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                var cmd = Client110AvatarAutoPickupRules.BuildSyntheticPickupCommand(drop);
                var effect = await context.Session.SubmitAsync(cmd, token);
                if (effect.Outcome is not LocalDungeonPickupOutcome outcome
                    || outcome.Result != LocalDungeonPickupStatus.Accepted)
                {
                    continue;
                }

                await SendAutoPickupNoticesAsync(context, outcome, before, token);
                pickedCount++;
            }
        }
        else
        {
            // 普通副本使用批量拾取事务，单次持久化原子落库，极低延迟与 DB 压力。
            var before = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var commands = drops.Select(Client110AvatarAutoPickupRules.BuildSyntheticPickupCommand).ToImmutableArray();
            var effect = await context.Session.SubmitAsync(new LocalDungeonPickupBatchCommand(commands), token);
            if (effect.Outcome is LocalDungeonPickupBatchOutcome batch)
            {
                foreach (var itemOutcome in batch.Items)
                {
                    if (itemOutcome.Result != LocalDungeonPickupStatus.Accepted)
                        continue;

                    await SendAutoPickupNoticesAsync(context, itemOutcome, before, token);
                    pickedCount++;
                    if (itemOutcome.Assets is { } nextAssets)
                        before = nextAssets;
                }
            }
        }

        return pickedCount;
    }

    private static async ValueTask SendAutoPickupNoticesAsync(
        RouteContext context,
        LocalDungeonPickupOutcome outcome,
        LocalAssetsSnapshot? before,
        CancellationToken token)
    {
        var outbound = Client110DungeonModule.BuildPickupNoticeFrames(context, outcome, before, includeAck43: false);
        var encoded = outbound
            .Select(p => PacketCodec.EncodeGame(PacketDirection.ServerToClient, p.Class, p.Opcode, 0, p.Body))
            .ToArray();
        if (encoded.Length == 0)
            return;

        if (context.TrySendBatch is not null)
        {
            Guid runId = outcome.Run.RunId;
            context.TrySendBatchChunked(
                encoded,
                () => context.Session.Snapshot.Active
                    && context.Session.Snapshot.Get<LocalDungeonState>()?.RunId == runId);
            return;
        }

        foreach (var frame in encoded)
            await context.SendAsync(frame, token);
    }
}
