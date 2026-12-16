using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;

namespace Serve100.Game;

// Transient projection of accepted deaths. No effect on combat, rewards or the durable receipt identity.
public sealed record LocalDungeonDamage(Guid RunId, long ElapsedMs, ImmutableDictionary<ushort,decimal> Totals)
{
    public static LocalDungeonDamage? AfterKill(LocalDungeonState run, LocalDungeonDeathCommand report)
    {
        var current = run.Damage?.RunId == run.RunId ? run.Damage : null;
        if (run.RunId == Guid.Empty || run.DungeonCleared || report.GmAuthorized
            || !LocalDungeonCombatRules.BodyMatches(report) || report.ActorKey is 0 or >= ushort.MaxValue
            || run.DeadActors.Contains((ushort)report.ActorKey)) return current;

        var body = report.CompleteBody.AsSpan();
        var totals = current?.Totals ?? ImmutableDictionary<ushort,decimal>.Empty;
        for (int i = 0; i < body[30]; ++i)
        {
            var row = body.Slice(31 + 14 * i, 14);
            if (BinaryPrimitives.ReadUInt16LittleEndian(row) != 0x0111) continue;
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(row[2..]);
            if (id is 0 or ushort.MaxValue || (id != run.CharacterId
                && !run.PartyCombatMembers.Contains(id)
                && run.GuildParty?.MemberCharacters.Contains(id) != true
                && run.ExileEntry?.MemberCharacters.Contains(id) != true
                && run.BlackPurgatoryEntry?.MemberCharacters.Contains(id) != true)) continue;
            ulong amount = BinaryPrimitives.ReadUInt64LittleEndian(row[4..]);
            if (amount == 0 || BinaryPrimitives.ReadUInt16LittleEndian(row[12..]) == 0) continue;
            totals = totals.SetItem(id, totals.GetValueOrDefault(id) + amount);
        }
        if (totals.Count == 0) return null;
        return new(run.RunId, Math.Max(1, (long)Stopwatch.GetElapsedTime(run.StartedAtTimestamp).TotalMilliseconds), totals);
    }

    // Legion and Bakal may copy one report to several sessions, changing only the owner.
    // Combine disjoint participants, never add copies of the same actor's cumulative counter.
    public static LocalDungeonDamage? ForRun(Guid runId, IEnumerable<LocalDungeonDamage?> candidates)
    {
        LocalDungeonDamage? result = null;
        foreach (var candidate in candidates)
        {
            if (candidate is null || candidate.RunId != runId) continue;
            if (result is null) { result = candidate; continue; }
            var counters = result.Totals;
            foreach (var (id, value) in candidate.Totals)
                if (value > counters.GetValueOrDefault(id)) counters = counters.SetItem(id, value);
            result = new(runId, Math.Max(result.ElapsedMs, candidate.ElapsedMs), counters);
        }
        return result;
    }

    public DungeonDamageView View(IReadOnlyDictionary<ushort,string> names, uint clearMs, bool cleared,
        IReadOnlyDictionary<ushort,byte>? jobs = null)
    {
        long ms = cleared && clearMs > 0 ? clearMs : ElapsedMs;
        var sum = Totals.Values.Sum();
        var rows = Totals.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key)
            .Select(pair => new DungeonDamageRow(names.GetValueOrDefault(pair.Key) ?? "已离队",
                pair.Value, Math.Round(pair.Value * 100 / sum, 1), Math.Round(pair.Value / ms * 1000),
                jobs is not null && jobs.TryGetValue(pair.Key, out var job) ? job : null)).ToArray();
        return new(ms, cleared, rows);
    }
}

public sealed record DungeonDamageMember(ushort Id, string Name, byte Job);
public sealed record DungeonDamageView(long ElapsedMs, bool Cleared, DungeonDamageRow[] Rows)
{
    public DungeonDamageMember[]? Members { get; init; }
    public ushort[]? Alive { get; init; }
    public Guid RunId { get; init; }

    // Supply only combat identities for the current room. Never add client samples to authoritative totals.
    public static ushort[] LiveActors(LocalDungeonState run)
    {
        if (run.Phase != LocalDungeonPhase.Ready || run.DungeonCleared || run.Definition is null
            || run.Room is null || run.Scene is not { Monsters.Length: > 0 and <= 256 } room) return [];
        ushort first = LocalDungeonNavigation.SceneActorBase(run);
        return Enumerable.Range(first, room.Monsters.Length).Where(i => i < ushort.MaxValue && !run.DeadActors.Contains((ushort)i))
            .Select(i => (ushort)i).ToArray();
    }
}
public sealed record DungeonDamageRow(string Name, decimal Damage, decimal Percent, decimal Dps, byte? Job = null);
