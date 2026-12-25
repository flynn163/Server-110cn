using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Game;

namespace Serve100.Host;

// Only immutable, published session snapshots. The game never waits for the launcher or the filesystem.
internal sealed class DungeonDamageService(LocalPlayerConnections players, ILogger<DungeonDamageService> logger)
    : BackgroundService
{
    private readonly Dictionary<string,(byte[] Data, long Updated)> written = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (DamageFeed.DirectoryPath() is not {} root) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(750));
        long retryLog = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    Directory.CreateDirectory(root);
                    await PublishAsync(root, stoppingToken);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (Environment.TickCount64 >= retryLog)
                    {
                        logger.LogWarning(ex, "Could not publish launcher damage statistics");
                        retryLog = Environment.TickCount64 + 60000;
                    }
                }
            }
        }
        finally
        {
            foreach (var path in written.Keys) Remove(path);
        }
    }

    private async Task PublishAsync(string root, CancellationToken token)
    {
        var active = new HashSet<string>(StringComparer.Ordinal);
        var runs = players.CurrentPlayers().Select(view => (view.Account, Run: view.Snapshot.Get<LocalDungeonState>()))
            .Where(p => p.Run is { Phase: LocalDungeonPhase.Ready or LocalDungeonPhase.Loading }
                && p.Run.RunId != Guid.Empty && p.Account.Selected!.Id == p.Run.CharacterId
                && p.Account.Account.StartsWith("cloud:", StringComparison.Ordinal))
            .GroupBy(p => (p.Run!.RunId, p.Run.SharedPartyGeneration));
        foreach (var group in runs)
        {
            var damage = LocalDungeonDamage.ForRun(group.Key.RunId, group.Select(p => p.Run!.Damage));

            var names = new Dictionary<ushort, string>();
            var jobs = new Dictionary<ushort, byte>();
            foreach (var player in group)
            {
                var character = player.Account.Selected!;
                if (names.TryAdd(character.Id, character.Name)) jobs.Add(character.Id, character.Job);
            }
            foreach (var (account, state) in group)
            {
                token.ThrowIfCancellationRequested();
                var run = state!;
                string file = Path.Combine(root, DamageFeed.Id(account.Account) + ".json");
                ushort[] live;
                try { live = DungeonDamageView.LiveActors(run); }
                catch (Exception ex) when (ex is InvalidDataException or OverflowException) { live = []; }
                if (damage is null && live.Length == 0) continue;
                active.Add(file);
                var basis = CurrentView(run, damage, names, jobs, Stopwatch.GetTimestamp());
                var data = JsonSerializer.SerializeToUtf8Bytes(basis with
                {
                    RunId = run.RunId,
                    Members = names.Select(pair => new DungeonDamageMember(pair.Key, pair.Value, jobs[pair.Key])).ToArray(),
                    Alive = live
                });
                long now = Environment.TickCount64;
                if (written.TryGetValue(file, out var prev) && prev.Data.AsSpan().SequenceEqual(data))
                {
                    if (now - prev.Updated < 5000) continue;
                    if (File.Exists(file))
                    {
                        File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
                        written[file] = (data, now);
                        continue;
                    }
                }
                try
                {
                    await File.WriteAllBytesAsync(file + ".tmp", data, token);
                    File.Move(file + ".tmp", file, true);
                    written[file] = (data, now);
                }
                finally { Remove(file + ".tmp"); }
            }
        }
        foreach (string path in written.Keys.Where(p => !active.Contains(p)).ToArray())
        {
            Remove(path);
            written.Remove(path);
        }
    }

    // Damage.ElapsedMs is the last kill time. Live DPS also needs time spent before and between kills.
    internal static DungeonDamageView CurrentView(LocalDungeonState run, LocalDungeonDamage? damage,
        IReadOnlyDictionary<ushort, string> names, IReadOnlyDictionary<ushort, byte> jobs, long timestamp)
    {
        if (run.DungeonCleared)
            return damage?.View(names, run.ClearElapsedMilliseconds, true, jobs)
                ?? new DungeonDamageView(run.ClearElapsedMilliseconds, true, []);

        long elapsed = Math.Max(1, damage?.ElapsedMs ?? 0);
        if (run.StartedAtTimestamp > 0 && timestamp >= run.StartedAtTimestamp)
            elapsed = Math.Max(elapsed, (long)Stopwatch.GetElapsedTime(run.StartedAtTimestamp, timestamp).TotalMilliseconds);
        return damage is null ? new DungeonDamageView(elapsed, false, [])
            : (damage with { ElapsedMs = elapsed }).View(names, 0, false, jobs);
    }

    private static void Remove(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* expires at gateway */ }
    }
}
