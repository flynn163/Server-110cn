namespace Serve100.Game;

/// <summary>Read the selected character's committed usage without changing reset or reward state.</summary>
public sealed record LocalItemUsageCounts(
    IReadOnlyDictionary<uint, uint> Daily,
    IReadOnlyDictionary<uint, uint> Weekly,
    IReadOnlyDictionary<uint, uint> Accumulated)
{
    public static LocalItemUsageCounts Read(LocalGameplayProfile profile, DateTimeOffset now)
    {
        var daily = new SortedDictionary<uint, uint>();
        var weekly = new SortedDictionary<uint, uint>();
        var accumulated = new SortedDictionary<uint, uint>();
        long day = LocalProgressionRules.DayKey(now);
        var start = LocalGiftBoxRules.UsageDayStart(now);
        long today = start.ToUnixTimeSeconds();
        long previousWeek = start.AddDays(-7).ToUnixTimeSeconds();

        foreach (var (id, use) in profile.FatigueItemUses)
            if (use.Day == day && use.Count > 0) daily[id] = use.Count;
        foreach (var (id, use) in profile.CargoTransportUses)
            if (use.Day >= day && use.Count > 0) daily[id] = use.Count;
        foreach (var (id, use) in profile.GiftBoxUses)
        {
            if (use.Day == today && use.DailyCount > 0) daily[id] = use.DailyCount;
            // Week is the actual start of this template's configured week, including its reset weekday.
            if (use.Week > previousWeek && use.Week <= today && use.WeeklyCount > 0)
                weekly[id] = use.WeeklyCount;
            if (use.AccumulatedCount > 0) accumulated[id] = use.AccumulatedCount;
        }
        return new(daily, weekly, accumulated);
    }
}
