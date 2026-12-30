using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

// One archive worker owns both passes. Do not let a switch between the offline
// and deselected queues bypass the delay, or hold up a newly changed history.
internal sealed class ReceiptRetrySchedule
{
    private readonly Dictionary<ushort, (long Revision, string Generation, int Delay, long Until)> _failed = [];

    internal bool Waiting(OfflineReceiptCandidate candidate) =>
        _failed.TryGetValue(checked((ushort)candidate.CharacterId), out var failure)
        && failure.Revision == candidate.CharacterRevision && failure.Generation == candidate.ReceiptGeneration
        && Environment.TickCount64 < failure.Until;

    internal int Failed(OfflineReceiptCandidate candidate)
    {
        ushort id = checked((ushort)candidate.CharacterId);
        int delay = _failed.TryGetValue(id, out var failure) && failure.Revision == candidate.CharacterRevision
            && failure.Generation == candidate.ReceiptGeneration ? Math.Min(30, failure.Delay * 2) : 2;
        _failed[id] = (candidate.CharacterRevision, candidate.ReceiptGeneration, delay, Environment.TickCount64 + delay * 60000L);
        return delay;
    }

    internal void Succeeded(ushort id) => _failed.Remove(id);
}

// Independent timer: cleanup continues even during slow or unavailable storage.
// Only drop optional read caches. The runtime owns collection and heap release.
internal sealed class IdleStorageCacheService(MySqlStateStore store, ILogger<IdleStorageCacheService> log) : BackgroundService
{
    internal static bool UnderPressure(long committed, long budget, long memoryLoad, long threshold) =>
        (budget > 0 && committed >= budget * 0.85) || (threshold > 0 && memoryLoad >= threshold * 0.95);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var info = GC.GetGCMemoryInfo();
                bool pressure = UnderPressure(info.TotalCommittedBytes, info.TotalAvailableMemoryBytes,
                    info.MemoryLoadBytes, info.HighMemoryLoadThresholdBytes);
                var trimmed = store.TrimIdleCaches(pressure);
                log.LogInformation("StorageCacheSweep Pressure={Pressure} SnapshotsRemoved={Snapshots} ReceiptBudgetReleased={Bytes} " +
                    "Heap={Heap} Fragmented={Fragmented} Committed={Committed} WorkingSet={WorkingSet} Gen2={Gen2}",
                    pressure, trimmed.Snapshots, trimmed.ReceiptBytes, info.HeapSizeBytes, info.FragmentedBytes,
                    info.TotalCommittedBytes, Environment.WorkingSet, GC.CollectionCount(2));
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning(error, "StorageCacheSweepFailed");
            }
        }
    }
}
