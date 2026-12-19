using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;

namespace Serve100.Game;

// Transient projection of accepted deaths. No effect on combat, rewards or the durable receipt identity.
public sealed record LocalDungeonDamage(Guid RunId, long ElapsedMs, ImmutableDictionary<ushort,decimal> Totals,
    ImmutableDictionary<ushort,decimal>? SummonTotals = null)
{
    public static LocalDungeonDamage? AfterKill(LocalDungeonState run, LocalDungeonDeathCommand report)
    {
        var current = run.Damage?.RunId == run.RunId ? run.Damage : null;
        if (run.RunId == Guid.Empty || run.DungeonCleared || report.GmAuthorized
            || !LocalDungeonCombatRules.BodyMatches(report) || report.ActorKey is 0 or >= ushort.MaxValue
            || run.DeadActors.Contains((ushort)report.ActorKey)) return current;

        var body = report.CompleteBody.AsSpan();
        var totals = current?.Totals ?? ImmutableDictionary<ushort,decimal>.Empty;
        var summonTotals = current?.SummonTotals ?? ImmutableDictionary<ushort,decimal>.Empty;
        bool hasMemberRow = false, hasOtherPlayerRow = false;
        for (int i = 0; i < body[30]; ++i)
        {
            var row = body.Slice(31 + 14 * i, 14);
            if (BinaryPrimitives.ReadUInt16LittleEndian(row) != 0x0111) continue;
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(row[2..]);
            ulong amount = BinaryPrimitives.ReadUInt64LittleEndian(row[4..]);
            if (amount == 0 || BinaryPrimitives.ReadUInt16LittleEndian(row[12..]) == 0) continue;
            if (id is not (0 or ushort.MaxValue) && id != run.CharacterId) hasOtherPlayerRow = true;
            if (!IsMember(run, id)) continue;
            hasMemberRow = true;
            totals = totals.SetItem(id, totals.GetValueOrDefault(id) + amount);
        }
        bool hasMemberCredit = hasMemberRow || IsMember(run, report.ReportedOwnerKey) || run.NativeSummon is not null;
        if (hasMemberCredit)
        {
            bool solo = !HasOtherMembers(run) && !hasOtherPlayerRow;
            for (int i = 0; i < body[30]; ++i)
            {
                var row = body.Slice(31 + 14 * i, 14);
                ushort kind = BinaryPrimitives.ReadUInt16LittleEndian(row);
                if (kind is not (0x0211 or 0xF111)) continue;
                ushort id = BinaryPrimitives.ReadUInt16LittleEndian(row[2..]);
                if (id is 0 or ushort.MaxValue || id == report.ActorKey || IsGeneratedDungeonActor(run, id)) continue;
                ulong amount = BinaryPrimitives.ReadUInt64LittleEndian(row[4..]);
                if (amount == 0 || BinaryPrimitives.ReadUInt16LittleEndian(row[12..]) == 0) continue;
                if (solo) totals = totals.SetItem(run.CharacterId, totals.GetValueOrDefault(run.CharacterId) + amount);
                else summonTotals = summonTotals.SetItem(id, summonTotals.GetValueOrDefault(id) + amount);
            }
        }
        if (totals.Count == 0 && summonTotals.Count == 0) return null;
        return new(run.RunId, Math.Max(1, (long)Stopwatch.GetElapsedTime(run.StartedAtTimestamp).TotalMilliseconds),
            totals, summonTotals.Count > 0 ? summonTotals : null);
    }

    private static bool IsMember(LocalDungeonState run, ushort id)
        => id is not (0 or ushort.MaxValue) && (id == run.CharacterId
            || run.PartyCombatMembers.Contains(id)
            || run.GuildParty?.MemberCharacters.Contains(id) == true
            || run.ExileEntry?.MemberCharacters.Contains(id) == true
            || run.BlackPurgatoryEntry?.MemberCharacters.Contains(id) == true);

    private static bool HasOtherMembers(LocalDungeonState run)
        // Some dungeon projections carry the party size without the combat roster.
        => run.PartyMemberCount > 1 || run.SharedPartyGeneration != Guid.Empty
            || run.PartyCombatMembers.Any(id => id is not (0 or ushort.MaxValue) && id != run.CharacterId)
            || run.GuildParty?.MemberCharacters.Any(id => id is not (0 or ushort.MaxValue) && id != run.CharacterId) == true
            || run.ExileEntry?.MemberCharacters.Any(id => id is not (0 or ushort.MaxValue) && id != run.CharacterId) == true
            || run.BlackPurgatoryEntry?.MemberCharacters.Any(id => id is not (0 or ushort.MaxValue) && id != run.CharacterId) == true;

    private static bool IsGeneratedDungeonActor(LocalDungeonState run, ushort actor)
    {
        if (run.Definition is null || run.ActorFirst < 402) return false;
        try
        {
            var layout = LocalDungeonNavigation.LayoutFor(run.Definition);
            return actor >= run.ActorFirst && actor < run.ActorFirst + layout.ActorCount;
        }
        catch (InvalidDataException) { return false; }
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
            var summons = result.SummonTotals ?? ImmutableDictionary<ushort,decimal>.Empty;
            if (candidate.SummonTotals is not null)
                foreach (var (id, value) in candidate.SummonTotals)
                    if (value > summons.GetValueOrDefault(id)) summons = summons.SetItem(id, value);
            result = new(runId, Math.Max(result.ElapsedMs, candidate.ElapsedMs), counters,
                summons.Count > 0 ? summons : null);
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
        return new(ms, cleared, rows)
        {
            Summons = SummonTotals is { Count: > 0 } ? new Dictionary<ushort,decimal>(SummonTotals) : null
        };
    }
}

public sealed record DungeonDamageMember(ushort Id, string Name, byte Job);
public sealed record DungeonDamageView(long ElapsedMs, bool Cleared, DungeonDamageRow[] Rows)
{
    public DungeonDamageMember[]? Members { get; init; }
    public ushort[]? Alive { get; init; }
    public Guid RunId { get; init; }
    public Dictionary<ushort,decimal>? Summons { get; init; }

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
