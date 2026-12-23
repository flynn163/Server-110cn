using Serve100.Game;

namespace Serve100.Host;

/// <summary>Required social frames use the receiver's existing bounded transport batch, without awaiting its socket.</summary>
public static class LocalSocialDelivery
{
    public static ValueTask SendFramesAsync(RouteContext context, IEnumerable<byte[]> frames, CancellationToken token)
        => SendFramesAsync(context, frames, token, TimeSpan.FromSeconds(5));

    internal static ValueTask SendFramesAsync(RouteContext context, IEnumerable<byte[]> frames, CancellationToken token,
        TimeSpan fallbackTimeout, Func<SessionSnapshot, bool>? projectionCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(context); ArgumentNullException.ThrowIfNull(frames);
        token.ThrowIfCancellationRequested();
        var session = context.Session;
        var identity = session.Snapshot.Get<LocalAccountSnapshot>();
        string? accountName = identity?.Account; Guid? owner = identity?.OwnerGuid;
        long? epoch = identity?.Epoch; ushort? selected = identity?.Selected?.Id;
        // Materialize before admitting any frame. Every ACK and required notice keeps its original order.
        var batch = frames.ToArray();
        if (batch.Any(frame => frame == null)) throw new ArgumentException("A social frame cannot be null", nameof(frames));
        if (batch.Length == 0) return ValueTask.CompletedTask;
        bool Current()
        {
            var current = session.Snapshot;
            var account = current.Get<LocalAccountSnapshot>();
            return current.Active && account?.Account == accountName && account?.OwnerGuid == owner
                && account?.Epoch == epoch && account?.Selected?.Id == selected
                && (projectionCurrent is null || projectionCurrent(current));
        }
        if (projectionCurrent is not null && !Current()) return ValueTask.CompletedTask;
        if (context.TrySendProjection is { } enqueue)
        {
            // A false result belongs to this receiver: the transport already handles saturation/retirement.
            // Generic delivery owns no successfully-sent projection baseline.
            enqueue(batch, Current, static () => { });
            return ValueTask.CompletedTask;
        }
        return FallbackAsync(context, batch, Current, token, fallbackTimeout);
    }

    private static async ValueTask FallbackAsync(RouteContext context, IReadOnlyList<byte[]> frames,
        Func<bool> current, CancellationToken token, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        try
        {
            foreach (var frame in frames)
            {
                token.ThrowIfCancellationRequested();
                if (!current()) return;
                await context.SendAsync(frame, linked.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
        {
            // Synthetic/legacy contexts retain a receiver-local deadline and cancel the actual delegated operation.
            context.Session.Cancel();
        }
    }
}
