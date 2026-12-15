using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

/// <summary>Latch arrival only from an owned saved town position, never from a client progress increment.</summary>
public static class LocalQuestTownRange
{
    private const int MaximumActive = LocalQuestsRules.MaximumActiveWithGrowthGuide;
    private const int MaximumHashLength = 128;
    private const int MaximumReceiptLength = 192;
    private const string ReceiptPrefix = "town-range:";

    public static bool InRange(LocalCharacter c, LocalQuestDefinition q) =>
        c is not null && Supported(q) && LocalQuestNpcVisibility.Allows(c,q) && LocalQuestChildNpcRanges.Qualified(c,q) && Contains(q, c.Town, c.Area, c.X, c.Y);

    public static bool HasArrival(LocalActiveQuest active, LocalQuestDefinition q)
    {
        if (!Matches(active, q) || active.Remaining[0] != 0) return false;
        foreach (string receipt in active.Receipts)
        {
            if (receipt is null || receipt.Length > MaximumReceiptLength
                || !receipt.StartsWith(ReceiptPrefix, StringComparison.Ordinal)) continue;
            string[] fields = receipt.Split(':');
            if (fields.Length != 7 || !string.Equals(fields[2], q.Hash, StringComparison.Ordinal)
                || !CanonicalNumber(fields[1], out ushort id) || id != q.Id
                || !CanonicalNumber(fields[3], out ushort town) || !CanonicalNumber(fields[4], out ushort area)
                || !CanonicalNumber(fields[5], out ushort x) || !CanonicalNumber(fields[6], out ushort y)) continue;
            if (Contains(q, town, area, x, y)
                || q.Subtype == 0 && q.NpcRangeTarget is { Client110Dynamic: true, Town: 0 } && town > 0) return true;
        }
        return false;
    }

    /// <summary>Freeze only matching active objectives; unrelated missing or old resource definitions do not block motion.</summary>
    public static ImmutableArray<LocalQuestDefinition> Eligible(LocalCharacter c, ILocalQuestCatalog catalog, bool pendingOnly = false)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(catalog);
        var active = c.Gameplay.Quests.Active;
        if (active.Count > MaximumActive) return [];
        ImmutableArray<LocalQuestDefinition>.Builder? eligible = null;
        foreach (var (id, objective) in active)
            if (catalog.Get(id) is { } definition && definition.Id == id && Matches(objective, definition)
                && (!pendingOnly || !HasArrival(objective, definition)))
                (eligible ??= ImmutableArray.CreateBuilder<LocalQuestDefinition>()).Add(definition);
        if (eligible is null) return [];
        eligible.Sort(static (first, second) => first.Id.CompareTo(second.Id));
        return eligible.ToImmutable();
    }

    /// <summary>Preserve the destination profile and record at most one canonical arrival per active range objective.</summary>
    public static LocalCharacter Advance(LocalCharacter previous, LocalCharacter destination,
        IReadOnlyList<LocalQuestDefinition> definitions, ILocalTownRoutes? towns = null) =>
        AdvanceCore(previous, destination, definitions, q => InRange(destination, q)
            && (q.Subtype != 0
                || towns?.HasNpc(destination, q.NpcRangeTarget!) == true
                || q.NpcRangeTarget?.Client110Dynamic == true && towns?.AllowsPosition(destination, LocalTownRules.Point(destination)) == true));

    /// <summary>Storage rechecks the exact frozen geometry after fencing the original profile.
    /// Game has already qualified the NPC in the immutable current scene; this does not grant scene permission.</summary>
    public static LocalCharacter RevalidateSavedDestination(LocalCharacter previous, LocalCharacter destination,
        IReadOnlyList<LocalQuestDefinition> definitions) =>
        AdvanceCore(previous, destination, definitions, q => LocalQuestNpcVisibility.Allows(destination,q) && LocalQuestChildNpcRanges.Qualified(destination,q) && Contains(q, destination.Town, destination.Area, destination.X, destination.Y));

    private static LocalCharacter AdvanceCore(LocalCharacter previous, LocalCharacter destination,
        IReadOnlyList<LocalQuestDefinition> definitions, Func<LocalQuestDefinition, bool> inRange)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(definitions);
        if (previous.Id != destination.Id || definitions.Count > MaximumActive
            || previous.Gameplay.Quests.Active.Count > MaximumActive
            || destination.Gameplay.Quests.Active.Count > MaximumActive) return destination;
        var active = destination.Gameplay.Quests.Active;
        foreach (var definition in definitions)
        {
            if (!Supported(definition) || !active.TryGetValue(definition.Id, out var objective)
                || !Matches(objective, definition) || HasArrival(objective, definition)
                || !inRange(definition)) continue;
            if (previous.Gameplay.Quests.Active.TryGetValue(definition.Id, out var oldObjective)
                && (!Matches(oldObjective, definition) || HasArrival(oldObjective, definition))) continue;
            string receipt = Receipt(definition, destination);
            // Ordinal membership preserves canonical hash/number spelling even if a legacy set used another comparer.
            var receipts = objective.Receipts.WithComparer(StringComparer.Ordinal).Add(receipt);
            active = active.SetItem(definition.Id, objective with { Remaining = [0], Receipts = receipts });
        }
        return ReferenceEquals(active, destination.Gameplay.Quests.Active) ? destination
            : destination with { Gameplay = destination.Gameplay with
                { Quests = destination.Gameplay.Quests with { Active = active } } };
    }

    private static bool Supported(LocalQuestDefinition? q) => q is not null
        && q.UnsupportedReason is null && q.Id > 0 && q.Id < (q.Client110Verified ? 40000 : 30000)
        && q.Kind == LocalQuestKind.ReachRange && SafeHash(q.Hash)
        && (SupportedNpcObjective(q) || q.Subtype == 1 && !q.Data.IsDefault && q.Data.Length == 6
            && q.Data[0] > 0 && q.Data[0] <= (q.Client110Verified ? ushort.MaxValue : byte.MaxValue)
            && q.Data[1] >= 0 && q.Data[1] <= (q.Client110Verified ? ushort.MaxValue : byte.MaxValue)
            && (q.Client110Verified
                ? q.Data[2] is >= short.MinValue and <= short.MaxValue && q.Data[3] is >= short.MinValue and <= short.MaxValue
                : q.Data[2] is >= 0 and <= short.MaxValue && q.Data[3] is >= 0 and <= short.MaxValue)
            && q.Data[4] > 0 && q.Data[5] > 0);
    public static bool SupportedNpcObjective(LocalQuestDefinition? q) => q is not null
        && q.UnsupportedReason is null && q.Kind == LocalQuestKind.ReachRange
        && q.Subtype == 0 && !q.Data.IsDefault && q.Data.Length == 3 && q.Data[0] > 0 && q.Data[1] > 0 && q.Data[2] > 0
        && SafeHash(q.Hash) && q.NpcRangeTarget is { } target && target.NpcId == (uint)q.Data[0]
        && (q.Id == 3162 && q.Data[0] == 13 && q.Data[1] == 350 && q.Data[2] == 250 && target.Town == 40 && target.Area == 3
            || q.Id == 3224 && q.Data[0] == 15 && q.Data[1] == 100 && q.Data[2] == 100 && target.Town == 39 && target.Area == 0
            || q.Id == 3672 && q.Data[0] == 15 && q.Data[1] == 50 && q.Data[2] == 50 && target.Town == 39 && target.Area == 0
            || q.Id == 3281 && q.Data[0] == 39 && q.Data[1] == 250 && q.Data[2] == 250 && target.Town == 43 && target.Area == 0
            || LocalQuestNpcVisibility.Supported(q) || LocalQuestChildNpcRanges.Supported(q)
            || target.Client110Dynamic)
        && target.X <= short.MaxValue && target.Y <= short.MaxValue && SafeHash(target.ResourceHash);
    private static bool Matches(LocalActiveQuest? active, LocalQuestDefinition? q) => Supported(q) && active is not null
        && string.Equals(active.ObjectiveHash, q!.Hash, StringComparison.Ordinal)
        && !active.Remaining.IsDefault && active.Remaining.Length == 1 && active.Remaining[0] <= 1
        && active.Receipts is not null;
    private static bool Contains(LocalQuestDefinition q, ushort town, ushort area, ushort x, ushort y)
    {
        if (x > short.MaxValue || y > short.MaxValue) return false;
        if (q.Subtype == 0 && q.NpcRangeTarget is { } npc)
            return town == npc.Town && area == npc.Area
                && Math.Abs((long)x - npc.X) <= (long)q.Data[1] + 40
                && Math.Abs((long)y - npc.Y) <= (long)q.Data[2] + 40;
        return town == q.Data[0] && area == q.Data[1]
            && x >= q.Data[2] && y >= q.Data[3]
            && x < (long)q.Data[2] + q.Data[4] && y < (long)q.Data[3] + q.Data[5];
    }
    private static bool SafeHash(string? hash) => !string.IsNullOrEmpty(hash) && hash.Length <= MaximumHashLength
        && hash.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '-' or '_' or '.');
    private static bool CanonicalNumber(string text, out ushort value) =>
        ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value)
        && string.Equals(text, value.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    private static string Receipt(LocalQuestDefinition q, LocalCharacter c) => string.Create(CultureInfo.InvariantCulture,
        $"{ReceiptPrefix}{q.Id}:{q.Hash}:{c.Town}:{c.Area}:{c.X}:{c.Y}");
}
