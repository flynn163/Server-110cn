using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

/// <summary>Native guest order queue (legacy storage name). Its byte age is elapsed waiting time.</summary>
public sealed record Client110DumplingHouseTable(ImmutableArray<byte> Orders, long WaitingSince)
{
    public static Client110DumplingHouseTable Empty { get; } = new([], 0);
}

public sealed partial record Client110DumplingHouseState
{
    public ImmutableArray<int> FoodLevels { get; init; } = [1, 1, 1, 1];
    public ImmutableArray<int> FoodCounts { get; init; } = [0, 0, 0, 0];
    public ImmutableArray<byte> CookwareLevels { get; init; } = [1, 1, 1];
    public ImmutableArray<byte> CookwareFood { get; init; } = [0, 0, 0];
    public ImmutableArray<byte> HeldFood { get; init; } = [];
    public ImmutableArray<Client110DumplingHouseTable> Tables { get; init; } = [];
    public ImmutableArray<string> NativeOperationReceipts { get; init; } = [];
    public int TotalScore { get; init; }
    public int ServingCount { get; init; }
    public int VerySatisfiedCount { get; init; }
    // Separate from lifetime/mission counts. The threshold is one pending Hongbao.
    // Old saves start at zero and never convert historical mission counts into claims.
    public int FeverProgress { get; init; }
    public int DirtyCount { get; init; }
    public long NextStockRechargeAt { get; init; }
    public ImmutableArray<long> CookwareReadyAt { get; init; } = [0, 0, 0];
    public ImmutableArray<byte> DeliveredIngredients { get; init; } = [];
    public long IngredientDeliveryStartedAt { get; init; }

    /// <summary>
    /// Older server saves used zero as a station lock. Native 4163 has no such
    /// level: all four steamers and three cookware stations start at level one.
    /// Keep this a pure view so mission transaction CAS can retain the raw save.
    /// The next normal gameplay/clear transaction persists the same repair.
    /// </summary>
    public Client110DumplingHouseState NormalizeEquipment()
    {
        var food = FoodLevels;
        var cookware = CookwareLevels;
        if (food.Length == 4 && food.Contains(0))
            food = food.Select(level => level == 0 ? 1 : level).ToImmutableArray();
        if (cookware.Length == 3 && cookware.Contains((byte)0))
            cookware = cookware.Select(level => level == 0 ? (byte)1 : level).ToImmutableArray();
        // The native scene assigns each guest to an available seat across the active tables.
        int guests = PubLevel is >= 1 and <= 5 ? Math.Max(GuestCount, PubLevel) : GuestCount;
        return food == FoodLevels && cookware == CookwareLevels && guests == GuestCount ? this
            : this with { FoodLevels = food, CookwareLevels = cookware, GuestCount = guests };
    }
}

public sealed record Client110DumplingHousePlayResult(Client110DumplingHouseState State, bool Accepted, string Reason);

/// <summary>
/// Original ordinary restaurant operations. C680 backpack rewards stay in the reward owner.
/// Native food codes are shared by C2 orders, C3 pickup and N1899 carrying slots:
/// cookware 1..3, steamers 4..7, ingredients 8..11 (DNF.exe e33229fd..de22b).
/// Station storage uses a separate zero-based index; it must not change the food code.
/// </summary>
public static class Client110DumplingHousePlay
{
    // VikingPub.evt, validated together with the native mission table on startup.
    public const int VisibleFeverCount = 29, VisibleFeverProbability = 500_000, TotalProbability = 1_000_000;

    private static readonly int[] CookSeconds = [15, 14, 13, 12, 11, 10, 9, 8, 7, 6];
    private static readonly int[] GuestLimits = [1, 4, 7, 10, 13];
    private static readonly int[] PubCosts = [0, 50, 250, 750, 1500];
    private static readonly byte[][] Recipes =
    [
        [8,11,10,9,10], [9,9,8,11,11], [9,10,8,11], [10,8,8,9],
        [11,8,9,10], [8,9,10,9], [11,10,8,8,9]
    ];

    public static Client110DumplingHousePlayResult Apply(Client110DumplingHouseState state,
        int action, int argument, int extra, long now, string receipt, Func<int, int>? feverRoll = null)
    {
        state = state.NormalizeEquipment();
        if (state.NativeOperationReceipts.Contains(receipt)) return new(state, true, "Replay");
        var next = Advance(state, now);
        var rejected = new Client110DumplingHousePlayResult(next, false, "Unsupported native operation");
        switch (action)
        {
            case 0:
            case 1:
                // The client owns the visible carrying stack and resets it across entry.
                next = next with { HeldFood = [], DeliveredIngredients = [], IngredientDeliveryStartedAt = 0 };
                break;
            case 2:
            {
                Span<byte> pairs = stackalloc byte[8];
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(pairs, argument);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(pairs[4..], extra);
                var tables = Rows(next).ToBuilder();
                var seen = new HashSet<int>();
                bool ended = false;
                for (int i = 0; i < 8; i += 2)
                {
                    int table = pairs[i], kind = pairs[i + 1];
                    if (kind == 0)
                    {
                        if (table != 0) return rejected with { Reason = "Malformed guest pair" };
                        ended = true;
                        continue;
                    }
                    if (ended || table >= next.GuestCount || table >= 15 || kind > 7 || !seen.Add(table))
                        return rejected with { Reason = "Guest table or kind is outside the native range" };
                    var row = tables[table];
                    if (row.Orders.Length >= 3) return rejected with { Reason = "Guest table is full" };
                    // The native sender chooses a food code, not an NPC archetype.
                    // All seven stations exist from level one; preserve its order.
                    tables[table] = row with { Orders = row.Orders.Add((byte)kind), WaitingSince = row.Orders.IsEmpty ? now : row.WaitingSince };
                }
                if (seen.Count == 0) return rejected with { Reason = "Empty guest batch" };
                next = next with { Tables = tables.ToImmutable() };
                break;
            }
            case 3:
            {
                if (argument is >= 8 and <= 11)
                {
                    // Raw ingredients use the separate native branch before the three-dish
                    // carrying limit; recipe-info has eight cells, with -1 marking its end.
                    if (next.HeldFood.Length >= 8 || next.HeldFood.Any(food => food < 8))
                        return rejected with { Reason = "Native ingredient carrying stack is full or contains prepared food" };
                    next = next with { HeldFood = next.HeldFood.Add((byte)argument) };
                    break;
                }
                if (next.HeldFood.Length >= 3 || next.HeldFood.Any(food => food >= 8))
                    return rejected with { Reason = "Native carrying stack is full or contains raw ingredients" };
                if (argument is >= 4 and <= 7)
                {
                    int index = argument - 4;
                    if (next.FoodCounts.Length != 4 || next.FoodCounts[index] < 10)
                        return rejected with { Reason = "Requested prepared food is empty" };
                    // Native config+170 is [serving amount] first value=10;
                    // stock>=10 gates the pickup flag (4ad04f9 -> 4ad898f).
                    next = next with { FoodCounts = next.FoodCounts.SetItem(index, next.FoodCounts[index] - 10), HeldFood = next.HeldFood.Add((byte)argument) };
                }
                else if (argument is >= 1 and <= 3)
                {
                    int index = argument - 1;
                    if (next.CookwareFood.Length != 3 || next.CookwareFood[index] == 0)
                        return rejected with { Reason = "Cookware has no prepared dish" };
                    next = next with { CookwareFood = next.CookwareFood.SetItem(index, 0),
                        CookwareReadyAt = next.CookwareReadyAt.SetItem(index, now + CookSeconds[next.CookwareLevels[index] - 1]),
                        HeldFood = next.HeldFood.Add((byte)argument) };
                }
                else return rejected with { Reason = "Unknown native pickup item" };
                break;
            }
            case 4:
            {
                if (argument < 0 || argument >= next.GuestCount || argument >= 15)
                    return rejected with { Reason = "Serving table is outside the native range" };
                var tables = Rows(next);
                var row = tables[argument];
                if (row.Orders.IsEmpty || next.HeldFood.IsEmpty)
                    return rejected with { Reason = "Serving requires a guest order and carried food" };
                // The UI shows the bottom order first and carries a FIFO stack.
                if (next.HeldFood[0] is < 1 or > 7)
                    return rejected with { Reason = "Raw ingredients cannot be served" };
                bool matched = row.Orders[0] == next.HeldFood[0];
                next = next with
                {
                    Tables = tables.SetItem(argument, new(row.Orders.RemoveAt(0), row.Orders.Length == 1 ? 0 : row.WaitingSince)),
                    HeldFood = next.HeldFood.RemoveAt(0)
                };
                if (!matched)
                {
                    next = next with { DirtyCount = checked(next.DirtyCount + 1) };
                    break;
                }
                int grade = Satisfaction(row, now, next.DirtyCount);
                next = CreditOrder(next, grade, now);
                if (grade == 3 && next.FeverProgress < VisibleFeverCount)
                {
                    // After a miss, the next very satisfied guest can roll again.
                    // Never roll on notices, failed dishes, retries or the mass settlement itself.
                    int progress = next.FeverProgress + 1;
                    if (progress == VisibleFeverCount)
                    {
                        int draw = feverRoll is null ? RandomNumberGenerator.GetInt32(TotalProbability) : feverRoll(TotalProbability);
                        if (draw is < 0 or >= TotalProbability) throw new ArgumentOutOfRangeException(nameof(feverRoll));
                        if (draw >= VisibleFeverProbability) progress--;
                    }
                    next = next with { FeverProgress = progress };
                }
                break;
            }
            case 5:
            {
                // A normal chef completion sends action 11 immediately followed by
                // action 5; empty/repeated cleanup is a successful no-op.
                if (next.HeldFood.IsEmpty) break;
                byte item = next.HeldFood[0];
                bool chefCompleted = next.IngredientDeliveryStartedAt == 0
                    && Recipes.Any(recipe => recipe.AsSpan().SequenceEqual(next.DeliveredIngredients.AsSpan()));
                var delivered = !chefCompleted && now - next.IngredientDeliveryStartedAt < 60 ? next.DeliveredIngredients : [];
                delivered = item >= 8 && !chefCompleted ? delivered.Add(item) : [];
                if (!Recipes.Any(recipe => recipe.AsSpan().StartsWith(delivered.AsSpan()))) delivered = [];
                next = next with { HeldFood = next.HeldFood.RemoveAt(0), DeliveredIngredients = delivered,
                    IngredientDeliveryStartedAt = delivered.Length == 1 ? now : next.IngredientDeliveryStartedAt };
                break;
            }
            case 6:
            {
                if (next.PubLevel is < 1 or >= 5) return rejected with { Reason = "Restaurant is already at its maximum level" };
                int cost = PubCosts[next.PubLevel];
                if (next.RestaurantCoins < cost) return rejected with { Reason = "Insufficient restaurant upgrade points" };
                next = next with { RestaurantCoins = next.RestaurantCoins - cost, PubLevel = next.PubLevel + 1,
                    GuestCount = next.GuestCount + 1 };
                break;
            }
            case 7:
            case 8:
            {
                bool steamer = action == 7;
                if (argument < 0 || argument >= (steamer ? 4 : 3)) return rejected with { Reason = "Invalid food station index" };
                int level = steamer ? next.FoodLevels[argument] : next.CookwareLevels[argument];
                if (level >= Math.Min(10, next.PubLevel * 2)) return rejected with { Reason = "Food station reached the restaurant level cap" };
                int cost = level * 75;
                if (next.RestaurantCoins < cost) return rejected with { Reason = "Insufficient food station upgrade points" };
                next = next with { RestaurantCoins = next.RestaurantCoins - cost };
                next = steamer ? next with { FoodLevels = next.FoodLevels.SetItem(argument, level + 1) }
                    : next with { CookwareLevels = next.CookwareLevels.SetItem(argument, (byte)(level + 1)),
                        CookwareReadyAt = next.CookwareReadyAt.SetItem(argument, now + CookSeconds[level]) };
                break;
            }
            case 9:
                if (next.GuestCount >= GuestLimits[next.PubLevel - 1] || next.RestaurantCoins < 50)
                    return rejected with { Reason = "Restaurant guest limit or upgrade points are insufficient" };
                next = next with { GuestCount = next.GuestCount + 1, RestaurantCoins = next.RestaurantCoins - 50 };
                break;
            case 10:
            {
                int cost = next.DirtyCount >= 30 ? 15 : next.DirtyCount >= 15 ? 5 : 0;
                if (cost == 0 || next.RestaurantCoins < cost) return rejected with { Reason = "Cleaning is not needed or upgrade points are insufficient" };
                next = next with { DirtyCount = 0, RestaurantCoins = next.RestaurantCoins - cost };
                next = Client110DumplingHouseMissions.RecordClean(next, now);
                break;
            }
            case 11:
            {
                if (now < next.NextDumplingAt || now - next.IngredientDeliveryStartedAt >= 60 || next.HeldFood.IsEmpty)
                    return rejected with { Reason = "Chef cooldown, delivery time or last ingredient is invalid" };
                var delivered = next.DeliveredIngredients.Add(next.HeldFood[0]);
                if (!Recipes.Any(recipe => recipe.AsSpan().SequenceEqual(delivered.AsSpan())))
                    return rejected with { Reason = "Chef ingredient recipe is incomplete or in the wrong order" };
                // Native 4ad82f8 sends 11, then 4ad8457 always sends 5. The latter
                // removes the first ingredient, exactly once even with extras held.
                next = next.Refill(25) with { DeliveredIngredients = delivered,
                    IngredientDeliveryStartedAt = 0, NextDumplingAt = now + 300 };
                next = Client110DumplingHouseMissions.RecordMakeDumpling(next, now);
                break;
            }
            default:
                return rejected;
        }
        return Commit(next, receipt);
    }

    // The client picks the highlighted guest. C680/0 has no guest number, food or quantity.
    public static Client110DumplingHousePlayResult ClaimFever(Client110DumplingHouseState state, long now, string receipt)
    {
        if (state.NativeOperationReceipts.Contains(receipt)) return new(state, true, "Replay");
        if (state.FeverProgress != VisibleFeverCount) return new(state, false, "No special guest available");
        var next = Advance(state, now);
        if (next.GuestCount < 1 || next.GuestCount > next.Tables.Length)
            return new(state, false, "Invalid restaurant guest count");

        // Evaluate every current order at the same instant and cleanliness. Later seats
        // must not be penalized because earlier seats crossed a cleaning threshold.
        var rows = next.Tables.ToBuilder();
        int dirty = next.DirtyCount;
        for (int i = 0; i < next.GuestCount; i++)
        {
            var row = rows[i];
            if (row.Orders.IsEmpty) continue;
            if (row.Orders.Length > 3 || row.Orders.Any(code => code is < 1 or > 7))
                return new(state, false, "Invalid special guest order");
            int grade = Satisfaction(row, now, dirty);
            for (int j = 0; j < row.Orders.Length; j++) next = CreditOrder(next, grade, now);
            rows[i] = Client110DumplingHouseTable.Empty;
        }
        if (next.ServingCount == state.ServingCount) return new(next, false, "No unexpired orders");
        return Commit(next with { Tables = rows.ToImmutable(), FeverProgress = 0 }, receipt);
    }

    private static int Satisfaction(Client110DumplingHouseTable row, long now, int dirty)
    {
        long waiting = Math.Max(0, now - row.WaitingSince);
        return Math.Max(0, (waiting < 30 ? 3 : waiting < 45 ? 2 : 1) - (dirty >= 30 ? 3 : dirty >= 15 ? 1 : 0));
    }

    private static Client110DumplingHouseState CreditOrder(Client110DumplingHouseState state, int grade, long now)
    {
        // [satisfaction grade] = grade / wait lower bound / score / coin.
        int coins = grade == 3 ? 5 : grade + 1;
        return Client110DumplingHouseMissions.RecordServing(state with
        {
            RestaurantCoins = checked(state.RestaurantCoins + coins),
            DirtyCount = checked(state.DirtyCount + 1)
        }, grade * 5, grade == 3, now);
    }

    private static Client110DumplingHousePlayResult Commit(Client110DumplingHouseState next, string receipt)
    {
        var receipts = next.NativeOperationReceipts.Add(receipt);
        if (receipts.Length > 64) receipts = receipts.RemoveRange(0, receipts.Length - 64);
        return new(next with { NativeOperationReceipts = receipts }, true, "Committed");
    }

    public static ImmutableArray<Client110DumplingHouseTable> Rows(Client110DumplingHouseState state)
        => Enumerable.Range(0, 15).Select(i => i < state.Tables.Length ? state.Tables[i] : Client110DumplingHouseTable.Empty).ToImmutableArray();

    public static Client110DumplingHouseState Expire(Client110DumplingHouseState state, long now)
    {
        var rows = Rows(state);
        var next = rows.Select(row => !row.Orders.IsEmpty && now - row.WaitingSince >= 60 ? Client110DumplingHouseTable.Empty : row).ToImmutableArray();
        return next.SequenceEqual(rows) && state.Tables.Length == 15 ? state : state with { Tables = next };
    }
    public static Client110DumplingHouseState Advance(Client110DumplingHouseState state, long now)
    {
        var next = Expire(Client110DumplingHouseMissions.Normalize(state.NormalizeEquipment(), now), now);
        if (next.NextStockRechargeAt == 0) next = next with { NextStockRechargeAt = now + 300 };
        else if (now >= next.NextStockRechargeAt)
        {
            long ticks = (now - next.NextStockRechargeAt) / 300 + 1;
            next = next.Refill((int)Math.Min(ticks * 10, 1320)) with { NextStockRechargeAt = next.NextStockRechargeAt + ticks * 300 };
        }
        var ready = next.CookwareReadyAt.Length == 3 ? next.CookwareReadyAt : ImmutableArray.Create(0L, 0L, 0L);
        var food = next.CookwareFood;
        for (int i = 0; i < 3; i++)
        {
            int level = next.CookwareLevels[i];
            if (ready[i] == 0) ready = ready.SetItem(i, now + CookSeconds[level - 1]);
            else if (now >= ready[i] && food[i] != 1) food = food.SetItem(i, 1);
        }
        return next with { CookwareReadyAt = ready, CookwareFood = food };
    }
}
