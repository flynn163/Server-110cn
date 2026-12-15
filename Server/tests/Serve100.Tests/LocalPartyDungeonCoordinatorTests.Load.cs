using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalPartyDungeonCoordinatorTests
{
    // Two deliberately separate workloads. Only the first exercises sockets.
    // The second uses live session owners, a single party world and synthetic stores.
    internal static async Task<int> RunLoadAsync(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[1], out int teams) || teams is < 1 or > 32 ||
            !int.TryParse(args[2], out int rounds) || rounds is < 1 or > 100)
            throw new ArgumentException("--party-load <teams 1..32> <rounds 1..100>");

        const int requests = 192;
        int players = teams * 4;
        var clock = Stopwatch.StartNew();
        await TcpTests.MeasureTraffic(players, requests, TimeSpan.FromSeconds(60));
        var tcpMs = clock.Elapsed.TotalMilliseconds;
        // Warm up the entire business flow before measuring it.
        await MeasureTeams(1,1);
        long allocated = GC.GetTotalAllocatedBytes(true);
        long retained = GC.GetTotalMemory(true);
        clock.Restart();
        double[] samples = await MeasureTeams(teams,rounds);
        clock.Stop();
        long bytes = GC.GetTotalAllocatedBytes(true) - allocated;
        long retainedDelta = GC.GetTotalMemory(true) - retained;
        Array.Sort(samples);
        double Quantile(double q) => samples[(int)Math.Ceiling(q * samples.Length)-1];
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Teams = teams, SimultaneousPlayers = players, Rounds = rounds,
            TcpLoopback = new { Requests = players * requests, ElapsedMs = tcpMs },
            SharedWorldInMemory = new
            {
                Runs = teams * rounds, Commands = samples.Length,
                ElapsedMs = clock.Elapsed.TotalMilliseconds,
                CommandP50Ms = Quantile(.5), CommandP95Ms = Quantile(.95), CommandP99Ms = Quantile(.99),
                AllocatedBytes = bytes, RetainedDeltaBytes = retainedDelta
            },
            Assertions = Check.Assertions
        }));
        return 0;
    }

    private static async Task<double[]> MeasureTeams(int teams, int rounds)
    {
        var samples = new ConcurrentQueue<double>();
        for (int round = 0; round < rounds; ++round)
        {
            await using var world = new LocalPartyWorld(teams * 4);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int waiting = teams;
            Task Ready()
            {
                if (Interlocked.Decrement(ref waiting) == 0) start.TrySetResult();
                return start.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
            async Task Run(int team)
            {
                try
                {
                    await OrdinaryCombat(4, raceReports:true, world:world, idOffset:team*4,
                        rendezvous:Ready, observe:samples.Enqueue);
                }
                catch
                {
                    start.TrySetCanceled();
                    throw;
                }
            }
            await Task.WhenAll(Enumerable.Range(0,teams).Select(Run));
            Check.Equal(0,waiting);
        }
        return samples.ToArray();
    }
}
