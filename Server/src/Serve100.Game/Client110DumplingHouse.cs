namespace Serve100.Game;

public sealed partial record Client110DumplingHouseState
{
    public const ushort EventId = 4163;
    public int PubLevel { get; init; } = 1;
    public int GuestCount { get; init; } = 1;
    public int RestaurantCoins { get; init; }
    public long NextDumplingAt { get; init; }

    // [barrel level] in 0111_ChineseNewYear/VikingPub.evt, in native level order.
    private static readonly int[] Capacities = [0, 50, 80, 110, 140, 170, 200, 230, 260, 300, 330];
    public static int CapacityForLevel(int level) => level >= 0 && level < Capacities.Length
        ? Capacities[level == 0 ? 1 : level] : throw new InvalidDataException("Invalid dumpling steamer level");

    [System.Text.Json.Serialization.JsonIgnore]
    public int Dumplings => FoodCounts.Sum();
    [System.Text.Json.Serialization.JsonIgnore]
    public int SteamerLevel => FoodLevels[0] == 0 ? 1 : FoodLevels[0];
    public int Capacity() => FoodLevels.Sum(CapacityForLevel);

    public void ValidateStock()
    {
        if (FoodLevels.Length != 4 || FoodCounts.Length != 4)
            throw new InvalidDataException("Expected four native steamers");
        for (int i = 0; i < FoodCounts.Length; i++)
            if (FoodCounts[i] < 0 || FoodCounts[i] > CapacityForLevel(FoodLevels[i]))
                throw new InvalidDataException("Dumpling stock outside steamer capacity");
    }

    public Client110DumplingHouseState Refill(int count)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        var state = NormalizeEquipment();
        state.ValidateStock();
        int added = Math.Min(state.Capacity() - state.Dumplings, count);
        if (added == 0) return state;
        // Allocation is server policy: keep ten dumplings together as one native
        // serving. Balance complete servings, then finish the largest remainder.
        // This preserves a usable serving for an online +10 or two clear +5s.
        var counts = state.FoodCounts.ToBuilder();
        for (int n = 0; n < added; n++)
        {
            int target = -1;
            for (int i = 0; i < counts.Count; i++)
                if (counts[i] < CapacityForLevel(state.FoodLevels[i]) && (target < 0
                    || counts[i] / 10 < counts[target] / 10
                    || counts[i] / 10 == counts[target] / 10 && counts[i] % 10 > counts[target] % 10))
                    target = i;
            counts[target]++;
        }
        return state with { FoodCounts = counts.ToImmutable() };
    }
}

public static class Client110DumplingHouseClears
{
    public static int SettlementCount(uint dungeon, Client110MainMissionCatalog catalog)
    {
        if (dungeon is > int.MaxValue or (>= 100003321 and <= 100003325) or 100003420
            || Client110GrowthSupportRules.LegionAndRaidManagedDungeonIds.Contains(dungeon))
            return 0;
        if (catalog.HigherDungeons.Contains((int)dungeon)) return 15;
        return dungeon == LocalDungeonCombatRules.ArbitratorDungeonId || catalog.ProperDungeons.Contains((int)dungeon) ? 5 : 0;
    }
}

public interface IClient110DumplingHouseStore
{
    ValueTask<Client110DumplingHouseState> ReadAsync(LocalAccountSnapshot account, CancellationToken token);
    ValueTask<Client110DumplingHouseState> UpdateAsync(LocalAccountSnapshot account,
        Func<Client110DumplingHouseState, Client110DumplingHouseState> update, CancellationToken token);
    ValueTask CreditCompletionAsync(LocalAccountSnapshot account, string completion, int count, CancellationToken token);
}
