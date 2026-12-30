using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class ReceiptMaintenanceTests
{
    private static readonly NullLogger Log = NullLogger.Instance;

    internal static async Task BattleWindow()
    {
        static SessionSnapshot Session(LocalDungeonPhase phase, bool active = true, bool cleared = false) =>
            new(active, 0, null, ImmutableDictionary<Type, IModuleState>.Empty.Add(typeof(LocalDungeonState),
                LocalDungeonState.Empty with { Phase = phase, DungeonCleared = cleared }));

        Check.False(ReceiptMaintenanceWindow.Protects(new SessionSnapshot(true, 0, null)));
        Check.False(ReceiptMaintenanceWindow.Protects(Session(LocalDungeonPhase.Idle)));
        Check.False(ReceiptMaintenanceWindow.Protects(Session(LocalDungeonPhase.Selecting)));
        Check.False(ReceiptMaintenanceWindow.Protects(Session(LocalDungeonPhase.Ready, active: false)));
        Check.True(ReceiptMaintenanceWindow.Protects(Session(LocalDungeonPhase.Loading)));
        Check.True(ReceiptMaintenanceWindow.Protects(Session(LocalDungeonPhase.Ready)));
        Check.True(ReceiptMaintenanceWindow.Protects(Session(LocalDungeonPhase.Ready, cleared: true)));

        // A second fight starts 29 seconds into the quiet period. One player still in
        // battle protects everyone even after the other three have left the dungeon.
        long now = 0;
        var window = new ReceiptMaintenanceWindow(() =>
        {
            var last = now < 4_000 || now is >= 33_000 and < 40_000
                ? Session(LocalDungeonPhase.Ready) : Session(LocalDungeonPhase.Ready, active: false);
            return new[] { Session(LocalDungeonPhase.Idle), Session(LocalDungeonPhase.Selecting),
                Session(LocalDungeonPhase.Idle), last }.Any(ReceiptMaintenanceWindow.Protects);
        }, Log, () => now, (ms, _) => { now += ms; return Task.CompletedTask; });
        await window.WaitAsync(default);
        Check.Equal(70_000L, now);
        await window.WaitAsync(default, 1_000);
        Check.Equal(71_000L, now);

        // A short dungeon entirely inside the minute between two scans resets quiet time.
        var scan = new ReceiptMaintenanceWindow(() => now is >= 150_000 and < 155_000, Log,
            () => now, (ms, _) => { now += ms; return Task.CompletedTask; });
        await scan.WaitAsync(default);
        await scan.WaitAsync(default, 60_000);
        Check.Equal(185_000L, now);
    }

    internal static async Task BothQueues()
    {
        using var stop = new CancellationTokenSource();
        long now = 0, busyUntil = 0;
        var events = new List<string>();
        var window = new ReceiptMaintenanceWindow(() => now < busyUntil, Log, () => now, (ms, _) =>
        {
            now += ms;
            if (now > 180_000) stop.Cancel();
            return Task.CompletedTask;
        });
        ReceiptArchiveQueue Queue(int first) => new(
            (cursor, limit, _) =>
            {
                events.Add($"read({first},{cursor},{limit})@{now}");
                // Someone entered while the candidate list was being fetched.
                busyUntil = now + 4_000;
                return Task.FromResult<IReadOnlyList<OfflineReceiptCandidate>>(
                    [new(first, "a", 1, "00", false), new(first + 1, "b", 1, "01", true)]);
            },
            (candidate, token) =>
            {
                events.Add($"archive({candidate.CharacterId})@{now}");
                // The current transaction can finish, but the next one must wait again.
                if (candidate.CharacterId == first) busyUntil = now + 4_000;
                if (candidate.CharacterId == 4) stop.Cancel();
                return Task.FromResult<OfflineReceiptCandidate?>(candidate);
            });

        var worker = new ReceiptArchiveWorker(window, Log);
        await Check.ThrowsAsync<OperationCanceledException>(() => worker.RunAsync(Queue(1), Queue(3), stop.Token));
        Check.Equal("read(1,0,16)@30000 archive(1)@64000 archive(2)@98000 " +
            "read(3,0,16)@99000 archive(3)@133000 archive(4)@167000", string.Join(' ', events));
    }

    internal static async Task Shutdown()
    {
        using var stop = new CancellationTokenSource();
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new ReceiptMaintenanceWindow(() => true, Log, () => 0, (_, token) =>
        {
            waiting.TrySetResult();
            return Task.Delay(Timeout.Infinite, token);
        });
        int calls = 0;
        var queue = new ReceiptArchiveQueue(
            (_, _, _) => { calls++; return Task.FromResult<IReadOnlyList<OfflineReceiptCandidate>>([]); },
            (_, _) => { calls++; return Task.FromResult<OfflineReceiptCandidate?>(null); });
        var task = new ReceiptArchiveWorker(window, Log).RunAsync(queue, null, stop.Token);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(2));
        stop.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(2)));
        Check.Equal(0, calls);
    }
}
