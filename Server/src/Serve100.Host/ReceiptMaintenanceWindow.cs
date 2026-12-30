using Microsoft.Extensions.Logging;
using Serve100.Game;

namespace Serve100.Host;

// Owned by the single archive loop. Waits are always outside database operations.
internal sealed class ReceiptMaintenanceWindow(Func<bool> dungeonActive, ILogger log,
    Func<long> nowMs, Func<int, CancellationToken, Task> delay)
{
    internal ReceiptMaintenanceWindow(TcpServer server, ILogger log)
        : this(server.HasActiveDungeon, log, static () => Environment.TickCount64, Task.Delay) { }

    internal static bool Protects(SessionSnapshot snapshot) =>
        snapshot.Active && snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready };

    private const int CheckMs = 2_000;
    private const int QuietMs = 30_000;
    private long? _idleSince;
    private bool _paused;

    // Sample during the normal scan interval too, so a quick retry doesn't inherit
    // the previous quiet period. Recheck immediately before every page and character.
    internal async ValueTask WaitAsync(CancellationToken token, int minimumDelayMs = 0)
    {
        long earliest = nowMs() + minimumDelayMs;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (dungeonActive())
            {
                _idleSince = null;
                if (!_paused)
                {
                    _paused = true;
                    log.LogInformation("ReceiptMaintenancePaused ActiveDungeon=true");
                }
                await delay(CheckMs, token);
                continue;
            }

            long now = nowMs();
            _idleSince ??= now;
            long remaining = Math.Max(earliest, _idleSince.Value + QuietMs) - now;
            if (remaining > 0)
            {
                await delay((int)Math.Min(CheckMs, remaining), token);
                continue;
            }
            if (_paused)
            {
                _paused = false;
                log.LogInformation("ReceiptMaintenanceResumed IdleMs={IdleMs}", now - _idleSince.Value);
            }
            return;
        }
    }
}
