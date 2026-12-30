using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

internal sealed class OfflineReceiptArchiveService(MySqlStateStore store, TcpServer server,
    ILogger<OfflineReceiptArchiveService> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        new ReceiptArchiveWorker(new ReceiptMaintenanceWindow(server, log), log).RunAsync(
            new(store.ReadOfflineReceiptCandidatesAsync, (c,t) => store.TryArchiveOfflineReceiptsAsync(c,t,server.HasActiveDungeon)),
            store.SupportsDeselectedReceiptArchive
                ? new(store.ReadDeselectedReceiptCandidatesAsync, (c,t) => store.TryArchiveDeselectedReceiptsAsync(c,t,server.HasActiveDungeon)) : null,
            stoppingToken);

    // Finish rollback or commit before the host releases this process's database writer lease.
    public override Task StopAsync(CancellationToken cancellationToken) => base.StopAsync(CancellationToken.None);
}

internal sealed record ReceiptArchiveQueue(
    Func<long, int, CancellationToken, Task<IReadOnlyList<OfflineReceiptCandidate>>> Read,
    Func<OfflineReceiptCandidate, CancellationToken, Task<OfflineReceiptCandidate?>> Archive);

internal sealed class ReceiptArchiveWorker(ReceiptMaintenanceWindow window, ILogger log)
{
    private readonly ReceiptRetrySchedule _retries = new();
    private const int PageSize = 16;
    private const int ScanIntervalMs = 60_000;
    private const int BatchIntervalMs = 1_000;

    internal async Task RunAsync(ReceiptArchiveQueue offline, ReceiptArchiveQueue? deselected, CancellationToken stoppingToken)
    {
        // Character IDs are unsigned 16-bit values. Keep one successful version per ID for this process.
        // On restart the worker reads the archive and retained history committed by its predecessor.
        var completed = new Dictionary<ushort, OfflineReceiptCandidate>();
        long cursor = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            IReadOnlyList<OfflineReceiptCandidate> page;
            try
            {
                await window.WaitAsync(stoppingToken);
                page = await offline.Read(cursor, PageSize, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning(error, "OfflineReceiptArchiveScanFailed AfterCharacter={Character}", cursor);
                await window.WaitAsync(stoppingToken, ScanIntervalMs);
                continue;
            }

            foreach (var candidate in page)
            {
                stoppingToken.ThrowIfCancellationRequested();
                cursor = candidate.CharacterId;
                try
                {
                    var id = checked((ushort)candidate.CharacterId);
                    if (_retries.Waiting(candidate)) continue;
                    if (!candidate.ExpiryDue && completed.TryGetValue(id, out var previous) && previous == candidate)
                        continue;

                    await window.WaitAsync(stoppingToken);
                    var result = await offline.Archive(candidate, stoppingToken);
                    if (result is not null)
                    {
                        _retries.Succeeded(id);
                        completed[id] = result;
                        if (candidate.ExpiryDue || candidate.ReceiptGeneration != result.ReceiptGeneration)
                            log.LogInformation("OfflineReceiptArchiveCommitted Character={Character}", id);
                    }
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(error, "OfflineReceiptArchiveCharacterFailed Character={Character} RetryMinutes={Minutes}",
                        cursor, _retries.Failed(candidate));
                }
                await window.WaitAsync(stoppingToken, BatchIntervalMs);
            }

            if (page.Count < PageSize)
            {
                cursor = 0;
                if (deselected is not null)
                {
                    await ArchiveDeselectedPassAsync(deselected, completed, stoppingToken);
                }
                await window.WaitAsync(stoppingToken, ScanIntervalMs);
            }
            else
                await window.WaitAsync(stoppingToken, BatchIntervalMs);
        }
    }

    private async Task ArchiveDeselectedPassAsync(ReceiptArchiveQueue deselected,
        Dictionary<ushort, OfflineReceiptCandidate> completed, CancellationToken stoppingToken)
    {
        long deselectedCursor = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            IReadOnlyList<OfflineReceiptCandidate> deselectedPage;
            try
            {
                await window.WaitAsync(stoppingToken);
                deselectedPage = await deselected.Read(deselectedCursor, PageSize, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning(error, "DeselectedReceiptArchiveScanFailed AfterCharacter={Character}", deselectedCursor);
                return;
            }

            foreach (var candidate in deselectedPage)
            {
                stoppingToken.ThrowIfCancellationRequested();
                deselectedCursor = candidate.CharacterId;
                try
                {
                    var id = checked((ushort)candidate.CharacterId);
                    if (_retries.Waiting(candidate)) continue;
                    if (!candidate.ExpiryDue && completed.TryGetValue(id, out var previous) && previous == candidate)
                        continue;

                    await window.WaitAsync(stoppingToken);
                    var result = await deselected.Archive(candidate, stoppingToken);
                    if (result is not null)
                    {
                        _retries.Succeeded(id);
                        completed[id] = result;
                        if (candidate.ExpiryDue || candidate.ReceiptGeneration != result.ReceiptGeneration)
                            log.LogInformation("DeselectedReceiptArchiveCommitted Character={Character}", id);
                    }
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogWarning(error, "DeselectedReceiptArchiveCharacterFailed Character={Character} RetryMinutes={Minutes}",
                        deselectedCursor, _retries.Failed(candidate));
                }
                await window.WaitAsync(stoppingToken, BatchIntervalMs);
            }

            if (deselectedPage.Count < PageSize)
                return;
        }
    }
}
