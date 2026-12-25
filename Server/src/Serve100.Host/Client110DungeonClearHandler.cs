using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal delegate ValueTask Client110ClearProjector(RouteContext recipient, ushort sequence,
    LocalDungeonState run, Client110PartyClearProgress? committed, CancellationToken token);

internal sealed class Client110DungeonClearHandler(IFrameHandler inner, Client110ClearProjector project) : IFrameHandler
{
    public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
    {
        var before = context.Session.Snapshot.Get<LocalDungeonState>();
        if (!context.Client110Bridge || before is null || before.DungeonCleared)
            return await inner.HandleAsync(packet, context, token);

        // The party gate observes the transition and owns the per-member projection.
        // A second sender may have sampled an uncleared run before waiting for that gate.
        if (before.GuildParty?.Matches(before) == true || LocalOperationHopeAdmission.IsSharedCombatRun(before))
        {
            var outer = context.ProjectPartyClear;
            async ValueTask Project(RouteContext recipient, ushort sequence, LocalDungeonState run,
                Client110PartyClearProgress? committed, CancellationToken ct)
            {
                await project(recipient, sequence, run, committed, ct);
                if (outer is not null)
                    await outer(recipient, sequence, run, committed, ct);
            }
            return await inner.HandleAsync(packet, context with { ProjectPartyClear = Project }, token);
        }

        var result = await inner.HandleAsync(packet, context, token);
        if (context.Session.Snapshot.Get<LocalDungeonState>() is { DungeonCleared: true } run && run.RunId == before.RunId)
            await project(context, packet.Sequence, run, null, token);
        return result;
    }
}
