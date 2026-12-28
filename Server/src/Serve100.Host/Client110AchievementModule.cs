using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed record Client110AchievementSupport(Client110AchievementCatalog? Catalog)
{
    public static Client110AchievementSupport Load(PvfResourceProvider pvf)
    {
        try { return new(Client110AchievementResources.Load(pvf)); }
        catch (FileNotFoundException) { return new(Catalog: null); }
    }
}

internal sealed class Client110AchievementModule(Client110AchievementCatalog catalog, Client110ReturnCatalog? returns) : IFrameHandler
{
    private sealed class CategoryStageTracker
    {
        public ImmutableDictionary<int, int> Stages { get; set; } = ImmutableDictionary<int, int>.Empty;
        public bool Initialized { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSession, CategoryStageTracker> CategoryStages = new();

    private static Client110AchievementWireRow Wire(Client110AchievementEntry row) => new(row.Id, row.Stage, row.Progress);

    private static async ValueTask NotifyCategoryLevelUpIfNeededAsync(
        RouteContext context,
        ushort sequence,
        Client110AchievementProjection projection,
        CancellationToken token)
    {
        ushort actorId = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id ?? 0;
        var tracker = CategoryStages.GetOrCreateValue(context.Session);
        bool leveledUp = false;
        var next = ImmutableDictionary.CreateBuilder<int, int>();
        foreach (var category in projection.Categories)
        {
            next[category.Id] = category.Stage;
            if (tracker.Initialized
                && tracker.Stages.TryGetValue(category.Id, out int previousStage)
                && category.Stage > previousStage)
                leveledUp = true;
        }
        tracker.Stages = next.ToImmutable();
        tracker.Initialized = true;
        if (leveledUp && actorId != 0)
            await Client110FestivalItemsModule.SendNoticeAsync(
                context,
                Client110AchievementPackets.CategoryLevelUpNoticeOpcode,
                sequence,
                Client110AchievementPackets.CategoryLevelUpNotice(actorId),
                token);
    }

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
    {
        Client110AchievementRequest request;
        try { request = Client110AchievementPackets.Read(packet.Body); }
        catch (ProtocolException error) { return await RejectAsync(error.Message); }
        bool validSelector = request.Kind switch
        {
            1 => catalog.Definitions.Any(row => row.Subcategory == request.Category),
            2 => catalog.Definitions.Any(row => row.Id == request.Category),
            _ => false
        };
        if (!validSelector)
            return await RejectAsync("Invalid achievement category or achievement ID");

        var result = await context.Session.SubmitAsync(new Client110AchievementProjectCommand(request.Kind, request.Category), token);
        if (result.Outcome is not Client110AchievementOutcome { Projection: { } projection } outcome)
            return await RejectAsync((result.Outcome as Client110AchievementOutcome)?.Reason);
        var rows = catalog.Definitions.Where(definition => request.Kind == 2 ? definition.Id == request.Category :
            definition.Category == request.Category || definition.Subcategory == request.Category)
            .Select(definition => definition.Id).ToHashSet();
        byte[] body = Client110AchievementPackets.Ack(projection.Categories.Select(Wire).ToArray(),
            projection.Entries.Where(row => rows.Contains(row.Id)).Select(Wire).ToArray());
        if (outcome.Assets is { } assets)
            await Client110FestivalItemsModule.SendNoticeAsync(context, 13, packet.Sequence,
                Client110AssetsPackets.OrdinaryBag(Client110FestivalItemsModule.ClampGoldU32(assets.Gold),
                    checked((uint)assets.Coin), Client110AssetsSkillsModule.BuildBagViews(assets, 0), assets.BagExpansion), token);
        await Client110FestivalItemsModule.SendAckAsync(context, Client110AchievementPackets.RequestOpcode, packet.Sequence, body, token);
        await NotifyCategoryLevelUpIfNeededAsync(context, packet.Sequence, projection, token);
        if (returns is not null && returns.Missions.Values.Any(mission =>
                mission.Type == "achievements point" && projection.Points >= mission.Condition))
            await Client110ReturnModule.ProjectAsync(packet, context, returns, token);
        return new("Client110AchievementClaimed");

        async ValueTask<RouteResult> RejectAsync(string? reason)
        {
            await Client110FestivalItemsModule.SendAckAsync(context, Client110AchievementPackets.RequestOpcode, packet.Sequence,
                Client110AchievementPackets.Reject(), token);
            return new("Client110AchievementRejected", reason);
        }
    }

    internal static IFrameHandler AfterTownProgress(IFrameHandler inner) => new TownProgressProjection(inner);

    private sealed class TownProgressProjection(IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var before = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            var result = await inner.HandleAsync(packet, context, token);
            if (before is not null && context.Session.Snapshot.Get<LocalAccountSnapshot>() is
                { Phase: LocalEntryPhase.TownReady, Selected: { } after } && before.Id == after.Id
                && (before.Level != after.Level
                    || before.Gameplay.Quests.Cleared != after.Gameplay.Quests.Cleared
                    || (packet.Opcode == 46 && before.Revision != after.Revision)))
                return await LocalSessionProjectionGate.RunAsync(context, token, async () =>
                {
                    await ProjectAsync(packet, context, token);
                    return result;
                });
            return result;
        }
    }

    public static ValueTask ProjectAsync(WirePacket packet, RouteContext context, CancellationToken token)
        => ProjectAsync(context, packet.Sequence, token);

    public static async ValueTask ProjectAsync(RouteContext context, ushort sequence, CancellationToken token)
    {
        if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is not { Phase: LocalEntryPhase.TownReady, Selected: not null })
            return;
        var result = await context.Session.SubmitAsync(new Client110AchievementProjectCommand(), token);
        if (result.Outcome is not Client110AchievementOutcome { Projection: { } projection })
            return;
        await Client110FestivalItemsModule.SendNoticeAsync(context, Client110AchievementPackets.NoticeOpcode,
            sequence, Client110AchievementPackets.Notice(projection.Categories.Select(Wire).ToArray(),
                projection.Entries.Where(row => row.Stage > 1 || row.Progress > 0).Select(Wire).ToArray()), token);
        await NotifyCategoryLevelUpIfNeededAsync(context, sequence, projection, token);
    }

    public static async ValueTask TryProjectAsync(RouteContext context, ushort sequence, CancellationToken token)
    {
        try
        {
            await ProjectAsync(context, sequence, token);
        }
        catch (NotSupportedException)
        {
            // 轻量单测桩未挂载 Client110AchievementExecutor 时安全忽略
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
        }
    }

    public static async ValueTask<byte[]?> TryBuildNoticeBodyAsync(RouteContext context, CancellationToken token)
    {
        if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is not { Phase: LocalEntryPhase.TownReady, Selected: not null })
            return null;
        try
        {
            var result = await context.Session.SubmitAsync(new Client110AchievementProjectCommand(), token);
            if (result.Outcome is not Client110AchievementOutcome { Projection: { } projection })
                return null;
            return Client110AchievementPackets.Notice(
                projection.Categories.Select(Wire).ToArray(),
                projection.Entries.Where(row => row.Stage > 1 || row.Progress > 0).Select(Wire).ToArray());
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    public static ValueTask<byte[]?> TryBuildOtherNoticeAsync(RouteContext subjectContext, CancellationToken token)
        => TryBuildNoticeBodyAsync(subjectContext, token);
}
