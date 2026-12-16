using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110DumplingHousePlayTests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN restaurant Hongbao progress validates native settings and only rolls on very satisfied dishes", FeverTrigger);
        yield return ("110CN restaurant Hongbao settles all current orders without consuming held food or issuing a second bonus", FeverSettlement);
        yield return ("110CN restaurant Hongbao settles thirteen full queues at a single cleanliness and updates missions once", FeverFullHouse);
        yield return ("110CN restaurant upgrade and old saves activate additional guests and retain paid hires", ExpandedRestaurant);
        yield return ("110CN original restaurant ordinary guest, pickup, ordered serving and receipt replay", OrdinaryServing);
        yield return ("110CN restaurant consumes wrong food but rejects full tables and expired guests without consuming dungeon dumplings", FailureIsolation);
        yield return ("110CN restaurant zero-state cooks and serves, timed restock consumes 10 per serving, chef recipe produces 25 once", ZeroStateCooking);
        yield return ("110CN restaurant legacy zero equipment keeps saved stock and serves original cookware code", LegacyEquipment);
        yield return ("110CN restaurant replenishment keeps complete servings and respects every station capacity", ServingAllocation);
        yield return ("110CN restaurant three mixed dishes consume from the bottom and recycle only one", MixedCarry);
        yield return ("110CN restaurant chef eleven then five consumes final ingredient exactly once", ChefReturn);
        yield return ("110CN restaurant native tray slots follow held food independently of ready cookware", NativeTrayProjection);
        yield return ("110CN restaurant all seven native station codes preserve orders tray and resource indexes", SevenStationCodes);
        yield return ("110CN restaurant real queue three three four consumes the bottom order even for a mismatched dish", RealQueueSequence);

    }
    private static Task FeverTrigger()
    {
        const string native = "[visible fever time count]\n29 \n[visible fever time prob]\n500000 \n[total prob]\n1000000 \n[mission]";
        Client110DumplingMissionResources.ValidateFeverRules(native);
        Check.Throws<InvalidDataException>(() => Client110DumplingMissionResources.ValidateFeverRules(native.Replace("29", "30")));
        Check.Throws<InvalidDataException>(() => Client110DumplingMissionResources.ValidateFeverRules(native + "\n[total prob]\n1"));
        const long now = 1800000000;
        var initial = JsonSerializer.Deserialize<Client110DumplingHouseState>("{\"VerySatisfiedCount\":100}")!;
        Check.Equal(0, initial.FeverProgress);
        initial = initial with { FeverProgress = 27, Tables = [new([1, 2, 3], now)], HeldFood = [1, 2, 3] };
        int rolls = 0;
        int Draw(int bound)
        {
            Check.Equal(1_000_000, bound);
            return ++rolls == 1 ? 500_000 : 499_999;
        }
        Client110DumplingHouseState Serve(Client110DumplingHouseState state, string receipt, long delay = 0)
        {
            var result = Client110DumplingHousePlay.Apply(state, 4, 0, -1, now + delay, receipt, Draw);
            Check.True(result.Accepted);
            return result.State;
        }
        var step = Serve(initial, "first");
        Check.Equal(28, step.FeverProgress);
        var wrong = Serve(step with { HeldFood = [3] }, "mismatch");
        Check.Equal(28, wrong.FeverProgress);
        Check.Equal(step.VerySatisfiedCount, wrong.VerySatisfiedCount);
        Check.Equal(step.DirtyCount + 1, wrong.DirtyCount);
        Check.True(wrong.HeldFood.IsEmpty);
        Check.Equal("3", string.Join(',', wrong.Tables[0].Orders));
        Check.Equal(wrong, Serve(wrong, "mismatch"));
        Check.Equal(28, Serve(step, "late", 30).FeverProgress);
        Check.Equal(28, Serve(step with { DirtyCount = 15 }, "dirty").FeverProgress);
        Check.Equal(0, rolls);
        var miss = Serve(step, "miss");
        Check.Equal(28, miss.FeverProgress);
        Check.Equal(miss, Serve(miss, "miss"));
        Check.Equal(1, rolls);
        Check.True(!Client110DumplingHousePlay.ClaimFever(miss, now, "premature").Accepted);
        var hit = Serve(miss, "hit");
        Check.Equal(29, hit.FeverProgress);
        Check.Equal(103, hit.VerySatisfiedCount);
        Check.Equal(2, rolls);
        var restored = JsonSerializer.Deserialize<Client110DumplingHouseState>(JsonSerializer.Serialize(hit))!;
        var empty = Client110DumplingHousePlay.ClaimFever(restored, now, "empty");
        Check.True(!empty.Accepted);
        Check.Equal(29, empty.State.FeverProgress);
        var held = Serve(restored with { HeldFood = [4], Tables = [new([4, 6], now)] }, "another");
        Check.Equal(29, held.FeverProgress);
        Check.Equal(2, rolls);
        Check.True(Client110DumplingHousePlay.ClaimFever(held, now, "first-fever").Accepted);
        return Task.CompletedTask;
    }

    private static Task FeverSettlement()
    {
        const long now = 1800000000;
        var state = new Client110DumplingHouseState
        {
            PubLevel = 3, GuestCount = 4, FeverProgress = 29, DirtyCount = 14, RestaurantCoins = 6,
            HeldFood = [5, 6, 7], FoodCounts = [20, 19, 8, 7], CookwareFood = [0, 1, 1],
            Tables = [new([1, 2, 3], now - 29), new([4, 5], now - 30), new([6], now - 45), new([7], now - 60)]
        };
        var expired = Client110DumplingHousePlay.ClaimFever(state, now + 31, "expired");
        Check.True(!expired.Accepted);
        Check.Equal(29, expired.State.FeverProgress);
        Check.Equal(6, expired.State.RestaurantCoins);
        Check.Equal(0, expired.State.ServingCount);
        var claim = Client110DumplingHousePlay.ClaimFever(state, now, "bonus");
        Check.True(claim.Accepted);
        var next = claim.State;
        Check.True(next.Tables.All(row => row.Orders.IsEmpty && row.WaitingSince == 0));
        Check.Equal(0, next.FeverProgress);
        Check.Equal(6, next.ServingCount);
        Check.Equal(3, next.VerySatisfiedCount);
        Check.Equal(6, next.MissionDailyServing);
        Check.Equal(3, next.MissionWeeklyVerySatisfied);
        Check.Equal(70, next.TotalScore);
        Check.Equal(70, next.DailyScore);
        Check.Equal(29, next.RestaurantCoins);
        Check.Equal(20, next.DirtyCount);
        Check.Equal(state.HeldFood, next.HeldFood);
        Check.Equal(state.FoodCounts, next.FoodCounts);
        Check.Equal(state.CookwareFood, next.CookwareFood);
        var later = Client110DumplingHousePlay.Apply(next, 2, 0x0300, 0, now + 1, "new-order").State;
        var replay = Client110DumplingHousePlay.ClaimFever(later, now + 2, "bonus");
        Check.True(replay.Accepted);
        Check.Equal(later, replay.State);
        var twice = Client110DumplingHousePlay.ClaimFever(later, now + 2, "second-request");
        Check.True(!twice.Accepted);
        Check.Equal(later, twice.State);
        return Task.CompletedTask;
    }

    private static Task FeverFullHouse()
    {
        const long now = 1800000000;
        var state = new Client110DumplingHouseState
        {
            PubLevel = 5, GuestCount = 13, FeverProgress = 29,
            Tables = [.. Enumerable.Repeat(new Client110DumplingHouseTable([1, 2, 4], now), 13)]
        };
        var claim = Client110DumplingHousePlay.ClaimFever(state, now, "all");
        Check.True(claim.Accepted);
        var next = claim.State;
        Check.Equal(39, next.ServingCount);
        Check.Equal(39, next.VerySatisfiedCount);
        Check.Equal(39, next.MissionDailyVerySatisfied);
        Check.Equal(39, next.MissionWeeklyServing);
        Check.Equal(585, next.DailyScore);
        Check.Equal(195, next.RestaurantCoins);
        Check.Equal(0, next.FeverProgress);
        Check.True(next.MissionClaimed.IsEmpty);
        return Task.CompletedTask;
    }

    private static Task ExpandedRestaurant()
    {
        const long now = 1800000000;
        var original = new Client110DumplingHouseState { RestaurantCoins = 150 };
        var upgrade = Client110DumplingHousePlay.Apply(original, 6, -1, -1, now, "upgrade");
        Check.True(upgrade.Accepted);
        Check.Equal(2, upgrade.State.GuestCount);
        Check.Equal(100, upgrade.State.RestaurantCoins);
        var legacy = upgrade.State with { GuestCount = 1 };
        var snapshot = Serve100.Host.Client110DumplingHouseModule.BuildNativeInfo(legacy, now);
        Check.Equal(2, System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(snapshot.AsSpan(0x1c)));
        var orders = Client110DumplingHousePlay.Apply(legacy,2,0x02010100,0,now,"guests");
        Check.True(orders.Accepted);
        Check.Equal((byte)1, orders.State.Tables[0].Orders.Single());
        Check.Equal((byte)2, orders.State.Tables[1].Orders.Single());
        var hired = Client110DumplingHousePlay.Apply(orders.State,9,-1,-1,now,"hire");
        Check.True(hired.Accepted);
        Check.Equal(3,hired.State.GuestCount);
        Check.Equal(50,hired.State.RestaurantCoins);
        Check.Equal(hired.State,Client110DumplingHousePlay.Apply(hired.State,9,-1,-1,now,"hire").State);
        return Task.CompletedTask;
    }

    private static Task OrdinaryServing()
    {
        const long now = 1800000000;
        var state = new Client110DumplingHouseState { GuestCount = 1, FoodCounts = [20, 0, 0, 0] };
        var entered = Client110DumplingHousePlay.Apply(state, 0, (int)now, -1, now, "entry");
        Check.Equal(true, entered.Accepted);
        var guest = Client110DumplingHousePlay.Apply(entered.State, 2, 0x0400, 0, now, "guest");
        Check.Equal(true, guest.Accepted);
        Check.Equal((byte)4, guest.State.Tables[0].Orders[0]);
        var pickup = Client110DumplingHousePlay.Apply(guest.State, 3, 4, -1, now + 1, "pickup");
        Check.Equal(true, pickup.Accepted);
        Check.Equal(10, pickup.State.FoodCounts[0]);
        var served = Client110DumplingHousePlay.Apply(pickup.State, 4, 0, -1, now + 2, "serve");
        Check.Equal(true, served.Accepted);
        Check.Equal(true, served.State.Tables[0].Orders.IsEmpty);
        Check.Equal(true, served.State.HeldFood.IsEmpty);
        Check.Equal(1, served.State.ServingCount);
        Check.Equal(1, served.State.VerySatisfiedCount);
        Check.Equal(10, served.State.Dumplings);
        var replay = Client110DumplingHousePlay.Apply(served.State, 4, 0, -1, now + 3, "serve");
        Check.Equal(true, replay.Accepted);
        Check.Equal("Replay", replay.Reason);
        Check.Equal(served.State, replay.State);
        return Task.CompletedTask;
    }

    private static Task FailureIsolation()
    {
        const long now = 1800000000;
        var state = new Client110DumplingHouseState { GuestCount = 1, FoodLevels = [1,1,0,0], FoodCounts = [0, 10, 0, 0] };
        var guest = Client110DumplingHousePlay.Apply(state, 2, 0x0100, 0, now, "guest");
        var pickup = Client110DumplingHousePlay.Apply(guest.State, 3, 5, -1, now, "pickup");
        var wrong = Client110DumplingHousePlay.Apply(pickup.State, 4, 0, -1, now, "wrong");
        Check.Equal(true, wrong.Accepted);
        Check.Equal(true, wrong.State.HeldFood.IsEmpty);
        Check.Equal(true, wrong.State.Tables[0].Orders.IsEmpty);
        Check.Equal(pickup.State.RestaurantCoins, wrong.State.RestaurantCoins);
        var three = pickup.State with { HeldFood = [5,2,3], Tables = pickup.State.Tables.SetItem(0,new([1,2,3],now)) };
        var first = Client110DumplingHousePlay.Apply(three,4,0,-1,now,"fifo");
        Check.Equal(true,first.Accepted);
        Check.Equal(true, first.State.HeldFood.SequenceEqual(new byte[]{2,3}));
        Check.Equal(true, first.State.Tables[0].Orders.SequenceEqual(new byte[]{2,3}));
        var again = Client110DumplingHousePlay.Apply(first.State,4,0,-1,now,"fifo");
        Check.Equal(2,again.State.Tables[0].Orders.Length);
        Check.Equal(false, Client110DumplingHousePlay.Apply(three with { HeldFood=[8] },4,0,-1,now,"raw").Accepted);
        Check.Equal(0, wrong.State.Dumplings);
        var expired = Client110DumplingHousePlay.Apply(pickup.State, 4, 0, -1, now + 60, "expired");
        Check.Equal(false, expired.Accepted);
        Check.Equal(true, expired.State.Tables[0].Orders.IsEmpty);
        Check.Equal((byte)5, expired.State.HeldFood[0]);
        var invalidTable = Client110DumplingHousePlay.Apply(guest.State, 2, 0x0101, 0, now, "invalidTable");
        Check.Equal(false, invalidTable.Accepted);
        var ingredient = Client110DumplingHousePlay.Apply(guest.State, 3, 8, -1, now, "ingredient");
        Check.Equal(true, ingredient.Accepted);
        Check.Equal((byte)8, ingredient.State.HeldFood[0]);
        Check.Equal(10, ingredient.State.Dumplings);
        return Task.CompletedTask;
    }

    private static Task ZeroStateCooking()
    {
        const long utc = 1800000000;
        var state = Client110DumplingHousePlay.Apply(new(), 0, (int)utc, -1, utc, "zero-entry").State;
        Check.Equal(0, state.Dumplings);
        var guest = Client110DumplingHousePlay.Apply(state, 2, 0x0100, 0, utc + 15, "zero-guest");
        Check.Equal(true, guest.Accepted);
        var pickup = Client110DumplingHousePlay.Apply(guest.State, 3, 1, -1, utc + 15, "zero-cooked-pickup");
        Check.Equal(true, pickup.Accepted);
        Check.Equal((byte)1, pickup.State.HeldFood[0]);
        var serve = Client110DumplingHousePlay.Apply(pickup.State, 4, 0, -1, utc + 16, "zero-serve");
        Check.Equal(true, serve.Accepted);
        Check.Equal(1, serve.State.ServingCount);
        Check.Equal(0, serve.State.Dumplings);
        var restocked = Client110DumplingHousePlay.Advance(serve.State, utc + 300);
        Check.Equal(10, restocked.Dumplings);
        var dumpling = Client110DumplingHousePlay.Apply(restocked, 3, 4, -1, utc + 300, "stock-pickup");
        Check.Equal(true, dumpling.Accepted);
        Check.Equal(0, dumpling.State.Dumplings);
        Check.Equal((byte)4, dumpling.State.HeldFood[0]);

        state = Client110DumplingHousePlay.Apply(new(), 0, (int)utc, -1, utc, "chef-entry").State;
        byte[] recipe = [8,11,10,9,10];
        for (int i = 0; i < recipe.Length; i++)
        {
            var take = Client110DumplingHousePlay.Apply(state, 3, recipe[i], -1, utc + i, "ingredient-" + i);
            Check.Equal(true, take.Accepted);
            var delivery = Client110DumplingHousePlay.Apply(take.State, i == recipe.Length - 1 ? 11 : 5,
                -1, -1, utc + i, "delivery-" + i);
            Check.Equal(true, delivery.Accepted);
            state = delivery.State;
            if (i == recipe.Length - 1)
            {
                var returned = Client110DumplingHousePlay.Apply(state, 5, -1, -1, utc + i, "chef-final-return");
                Check.Equal(true, returned.Accepted);
                Check.Equal(true, returned.State.HeldFood.IsEmpty);
                state = returned.State;
            }
        }
        Check.Equal(25, state.Dumplings);
        Check.Equal(utc + 304, state.NextDumplingAt);
        var replay = Client110DumplingHousePlay.Apply(state, 11, -1, -1, utc + 5, "delivery-4");
        Check.Equal(true, replay.Accepted);
        Check.Equal(25, replay.State.Dumplings);
        var premature = Client110DumplingHousePlay.Apply(state, 11, -1, -1, utc + 5, "too-soon");
        Check.Equal(false, premature.Accepted);
        Check.Equal(25, premature.State.Dumplings);

        var funded = state with { RestaurantCoins = 100 };
        var upgraded = Client110DumplingHousePlay.Apply(funded, 7, 0, -1, utc + 5, "upgrade-first");
        Check.Equal(true, upgraded.Accepted);
        Check.Equal(2, upgraded.State.FoodLevels[0]);
        Check.Equal(25, upgraded.State.RestaurantCoins);
        var capped = Client110DumplingHousePlay.Apply(upgraded.State, 7, 0, -1, utc + 5, "above-pub-cap");
        Check.Equal(false, capped.Accepted);
        return Task.CompletedTask;
    }

    private static Task LegacyEquipment()
    {
        const long utc = 1800000000;
        var legacy = new Client110DumplingHouseState
        {
            FoodLevels = [1,0,0,0], CookwareLevels = [1,0,0], FoodCounts = [50,0,0,0],
            RestaurantCoins = 17, ServingCount = 4
        };
        legacy.ValidateStock();
        Check.Equal(200, legacy.Capacity());
        Check.Equal(50, Client110DumplingHouseState.CapacityForLevel(0));
        var view = legacy.NormalizeEquipment();
        Check.Equal("1,1,1,1", string.Join(',', view.FoodLevels));
        Check.Equal("1,1,1", string.Join(',', view.CookwareLevels));
        Check.Equal("50,0,0,0", string.Join(',', view.FoodCounts));
        Check.Equal(17, view.RestaurantCoins);
        Check.Equal(4, view.ServingCount);
        Check.Equal("1,0,0,0", string.Join(',', legacy.FoodLevels)); // pure read/preload view
        Check.Equal(view, view.NormalizeEquipment());
        var entry = Client110DumplingHousePlay.Apply(legacy, 0, (int)utc, -1, utc, "legacy-entry");
        Check.Equal(true, entry.Accepted);
        Check.Equal(50, entry.State.Dumplings);
        Check.Equal("1,1,1", string.Join(',', entry.State.CookwareLevels));
        var guest = Client110DumplingHousePlay.Apply(entry.State, 2, 0x0300, 0, utc + 15, "legacy-kind-three");
        Check.Equal(true, guest.Accepted);
        Check.Equal((byte)3, guest.State.Tables[0].Orders[0]);
        Check.Equal("1,1,1", string.Join(',', guest.State.CookwareFood));
        var take = Client110DumplingHousePlay.Apply(guest.State, 3, 3, -1, utc + 15, "legacy-take-three");
        Check.Equal(true, take.Accepted);
        Check.Equal((byte)3, take.State.HeldFood[0]);
        var served = Client110DumplingHousePlay.Apply(take.State, 4, 0, -1, utc + 16, "legacy-serve-three");
        Check.Equal(true, served.Accepted);
        Check.Equal(50, served.State.Dumplings);
        Check.Equal(5, served.State.ServingCount);
        Check.Equal(22, served.State.RestaurantCoins);
        var persistedUpgrades = legacy with { FoodLevels = [2,0,4,0], CookwareLevels = [3,0,5] };
        var repaired = persistedUpgrades.Refill(0);
        Check.Equal("2,1,4,1", string.Join(',', repaired.FoodLevels));
        Check.Equal("3,1,5", string.Join(',', repaired.CookwareLevels));
        Check.Equal(50, repaired.Dumplings);
        var replay = Client110DumplingHousePlay.Apply(legacy with { NativeOperationReceipts = ["already"] }, 3, 3, -1, utc, "already");
        Check.Equal("Replay", replay.Reason);
        Check.Equal("1,1,1", string.Join(',', replay.State.CookwareLevels));
        return Task.CompletedTask;
    }

    private static Task ServingAllocation()
    {
        var empty = new Client110DumplingHouseState();
        Check.Equal(200, empty.Capacity());
        Check.Equal("10,0,0,0", string.Join(',', empty.Refill(10).FoodCounts));
        Check.Equal("5,0,0,0", string.Join(',', empty.Refill(5).FoodCounts));
        Check.Equal("10,0,0,0", string.Join(',', empty.Refill(5).Refill(5).FoodCounts));
        Check.Equal("10,5,0,0", string.Join(',', empty.Refill(15).FoodCounts));
        Check.Equal("10,10,0,0", string.Join(',', empty.Refill(15).Refill(5).FoodCounts));
        Check.Equal("10,10,10,10", string.Join(',', empty.Refill(40).FoodCounts));
        Check.Equal("20,10,10,10", string.Join(',', empty.Refill(50).FoodCounts));
        Check.Equal("50,50,50,50", string.Join(',', empty.Refill(1000).FoodCounts));
        var almostFull = empty with { FoodCounts = [50,50,50,45] };
        var filled = almostFull.Refill(10);
        Check.Equal("50,50,50,50", string.Join(',', filled.FoodCounts));
        Check.Equal(200, filled.Dumplings);
        filled.ValidateStock();
        var legacy = empty with { FoodLevels = [1,0,0,0], CookwareLevels = [1,0,0], FoodCounts = [50,0,0,0] };
        var clear = legacy.Refill(5).Refill(5);
        Check.Equal("50,10,0,0", string.Join(',', clear.FoodCounts));
        Check.Equal("1,1,1,1", string.Join(',', clear.FoodLevels));
        Check.Equal("1,1,1", string.Join(',', clear.CookwareLevels));
        Check.Equal(60, clear.Dumplings);
        clear.ValidateStock();
        return Task.CompletedTask;
    }

    private static Task MixedCarry()
    {
        const long utc = 1800000000;
        var state = Client110DumplingHousePlay.Advance(new() { FoodCounts = [10,0,0,10] }, utc);
        foreach (int food in new[] { 1,7,2 })
        {
            var order = Client110DumplingHousePlay.Apply(state, 2, food << 8, 0, utc + 15, "mixed-order-" + food);
            Check.Equal(true, order.Accepted);
            state = order.State;
        }
        var overOrder = Client110DumplingHousePlay.Apply(state, 2, 3 << 8, 0, utc + 15, "fourth-order");
        Check.Equal(false, overOrder.Accepted);
        Check.Equal("1,7,2", string.Join(',', overOrder.State.Tables[0].Orders));
        foreach (int station in new[] { 1,7,2 })
        {
            var take = Client110DumplingHousePlay.Apply(state, 3, station, -1, utc + 15, "mixed-take-" + station);
            Check.Equal(true, take.Accepted);
            state = take.State;
        }
        Check.Equal("1,7,2", string.Join(',', state.HeldFood));
        CheckNativeTray(state, "1,7,2");
        Check.Equal(10, state.Dumplings);
        var fourth = Client110DumplingHousePlay.Apply(state, 3, 4, -1, utc + 15, "fourth-dish");
        Check.Equal(false, fourth.Accepted);
        Check.Equal("1,7,2", string.Join(',', fourth.State.HeldFood));
        Check.Equal(10, fourth.State.Dumplings);
        var served = Client110DumplingHousePlay.Apply(state, 4, 0, -1, utc + 16, "bottom-serve");
        Check.Equal(true, served.Accepted);
        Check.Equal("7,2", string.Join(',', served.State.HeldFood));
        CheckNativeTray(served.State, "7,2,0");
        Check.Equal("7,2", string.Join(',', served.State.Tables[0].Orders));
        var returned = Client110DumplingHousePlay.Apply(served.State, 5, -1, -1, utc + 16, "bottom-return");
        Check.Equal(true, returned.Accepted);
        Check.Equal("2", string.Join(',', returned.State.HeldFood));
        CheckNativeTray(returned.State, "2,0,0");
        Check.Equal("7,2", string.Join(',', returned.State.Tables[0].Orders));
        Check.Equal(10, returned.State.Dumplings);
        Check.Equal(served.State.RestaurantCoins, returned.State.RestaurantCoins);
        var wrong = Client110DumplingHousePlay.Apply(returned.State, 4, 0, -1, utc + 17, "remaining-wrong-dish");
        Check.Equal(true, wrong.Accepted);
        Check.Equal(true, wrong.State.HeldFood.IsEmpty);
        Check.Equal("2",string.Join(',',wrong.State.Tables[0].Orders));
        var lastReturn = Client110DumplingHousePlay.Apply(returned.State, 5, -1, -1, utc + 17, "last-return");
        Check.Equal(true, lastReturn.Accepted);
        Check.Equal(true, lastReturn.State.HeldFood.IsEmpty);
        var emptyReturn = Client110DumplingHousePlay.Apply(lastReturn.State, 5, -1, -1, utc + 17, "empty-return");
        Check.Equal(true, emptyReturn.Accepted);
        Check.Equal(true, emptyReturn.State.HeldFood.IsEmpty);
        CheckNativeTray(emptyReturn.State, "0,0,0");
        Check.Equal(1, emptyReturn.State.ServingCount);
        Check.Equal(10, emptyReturn.State.Dumplings);
        var replay = Client110DumplingHousePlay.Apply(emptyReturn.State, 5, -1, -1, utc + 17, "bottom-return");
        Check.Equal("Replay", replay.Reason);
        Check.Equal(emptyReturn.State, replay.State);
        return Task.CompletedTask;
    }

    private static Task ChefReturn()
    {
        const long utc = 1800000000;
        var state = Client110DumplingHousePlay.Advance(new(), utc) with
        {
            HeldFood = [10,8], DeliveredIngredients = [8,11,10,9], IngredientDeliveryStartedAt = utc
        };
        var completed = Client110DumplingHousePlay.Apply(state, 11, -1, -1, utc + 1, "chef-eleven");
        Check.Equal(true, completed.Accepted);
        Check.Equal(25, completed.State.Dumplings);
        Check.Equal("10,8", string.Join(',', completed.State.HeldFood));
        var returned = Client110DumplingHousePlay.Apply(completed.State, 5, -1, -1, utc + 1, "chef-five");
        Check.Equal(true, returned.Accepted);
        Check.Equal("8", string.Join(',', returned.State.HeldFood));
        Check.Equal(true, returned.State.DeliveredIngredients.IsEmpty);
        Check.Equal(25, returned.State.Dumplings);
        var replay = Client110DumplingHousePlay.Apply(returned.State, 5, -1, -1, utc + 2, "chef-five");
        Check.Equal(returned.State, replay.State);
        var rewardReplay = Client110DumplingHousePlay.Apply(returned.State, 11, -1, -1, utc + 2, "chef-eleven");
        Check.Equal(returned.State, rewardReplay.State);
        var nextIngredient = Client110DumplingHousePlay.Apply(returned.State, 5, -1, -1, utc + 2, "next-recipe-first");
        Check.Equal(true, nextIngredient.Accepted);
        Check.Equal("8", string.Join(',', nextIngredient.State.DeliveredIngredients));
        var exit = Client110DumplingHousePlay.Apply(completed.State, 1, -1, -1, utc + 2, "chef-disconnect");
        Check.Equal(true, exit.State.HeldFood.IsEmpty);
        Check.Equal(true, exit.State.DeliveredIngredients.IsEmpty);
        var enter = Client110DumplingHousePlay.Apply(exit.State, 0, (int)(utc + 3), -1, utc + 3, "chef-reenter");
        var take = Client110DumplingHousePlay.Apply(enter.State, 3, 8, -1, utc + 3, "fresh-ingredient");
        var delivered = Client110DumplingHousePlay.Apply(take.State, 5, -1, -1, utc + 3, "fresh-delivery");
        Check.Equal("8", string.Join(',', delivered.State.DeliveredIngredients));
        Check.Equal(25, delivered.State.Dumplings);
        return Task.CompletedTask;
    }

    private static void CheckNativeTray(Client110DumplingHouseState state, string expected)
    {
        byte[] body = Serve100.Host.Client110DumplingHouseModule.BuildNativeInfo(state, 1800000017);
        Check.Equal(389, body.Length);
        Check.Equal(expected, string.Join(',', body.Skip(0x43).Take(3)));
    }

    private static Task NativeTrayProjection()
    {
        var cooked = new Client110DumplingHouseState { CookwareFood = [1,1,1] };
        CheckNativeTray(cooked, "0,0,0");
        CheckNativeTray(cooked with { HeldFood = [1,7,2] }, "1,7,2");
        CheckNativeTray(cooked with { HeldFood = [8,11,10] }, "8,11,10");
        return Task.CompletedTask;
    }

    private static Task SevenStationCodes()
    {
        const long utc = 1800000000;
        for (int code = 1; code <= 7; code++)
        {
            var opened = Client110DumplingHousePlay.Apply(new() { FoodCounts = [10,10,10,10] }, 0, (int)utc, -1, utc, "seven-entry");
            var ordered = Client110DumplingHousePlay.Apply(opened.State, 2, code << 8, 0, utc + 15, "seven-order");
            Check.Equal(true, ordered.Accepted);
            Check.Equal((byte)code, ordered.State.Tables[0].Orders[0]);
            var taken = Client110DumplingHousePlay.Apply(ordered.State, 3, code, 0, utc + 15, "seven-pickup");
            Check.Equal(true, taken.Accepted);
            Check.Equal((byte)code, taken.State.HeldFood[0]);
            CheckNativeTray(taken.State, code + ",0,0");
            for (int i = 0; i < 4; i++)
                Check.Equal(code >= 4 && i == code - 4 ? 0 : 10, taken.State.FoodCounts[i]);
            for (int i = 0; i < 3; i++)
            {
                Check.Equal((byte)(code <= 3 && i == code - 1 ? 0 : 1), taken.State.CookwareFood[i]);
                Check.Equal(utc + (code <= 3 && i == code - 1 ? 30 : 15), taken.State.CookwareReadyAt[i]);
            }
            var duplicate = Client110DumplingHousePlay.Apply(taken.State, 3, code, 0, utc + 15, "seven-pickup");
            Check.Equal("Replay", duplicate.Reason);
            Check.Equal(taken.State, duplicate.State);
            var empty = Client110DumplingHousePlay.Apply(taken.State, 3, code, 0, utc + 15, "seven-empty-pickup");
            Check.Equal(false, empty.Accepted);
            Check.Equal((byte)code, empty.State.HeldFood[0]);
            Check.Equal(taken.State.Dumplings, empty.State.Dumplings);
            var served = Client110DumplingHousePlay.Apply(taken.State, 4, 0, -1, utc + 16, "seven-serve");
            Check.Equal(true, served.Accepted);
            Check.Equal(true, served.State.HeldFood.IsEmpty);
            Check.Equal(true, served.State.Tables[0].Orders.IsEmpty);
            Check.Equal(1, served.State.ServingCount);
            Check.Equal(1, served.State.VerySatisfiedCount);
            Check.Equal(15, served.State.TotalScore);
            Check.Equal(5, served.State.RestaurantCoins);
            Check.Equal(code <= 3 ? 40 : 30, served.State.Dumplings);
            CheckNativeTray(served.State, "0,0,0");
        }
        return Task.CompletedTask;
    }

    private static Task RealQueueSequence()
    {
        const long utc = 1800000000;
        var state = Client110DumplingHousePlay.Apply(new() { FoodCounts = [50,30,30,20] }, 0, (int)utc, -1, utc, "real-entry").State;
        var first = Client110DumplingHousePlay.Apply(state, 2, 0x0300, 0, utc + 5, "real-order-one");
        var second = Client110DumplingHousePlay.Apply(first.State, 2, 0x0300, 0, utc + 10, "real-order-two");
        var third = Client110DumplingHousePlay.Apply(second.State, 2, 0x0400, 0, utc + 15, "real-order-three");
        Check.Equal(true, third.Accepted);
        Check.Equal("3,3,4", string.Join(',', third.State.Tables[0].Orders));
        var wrong = Client110DumplingHousePlay.Apply(third.State, 3, 7, 0, utc + 15, "real-take-seven");
        Check.Equal(true, wrong.Accepted);
        Check.Equal("7", string.Join(',', wrong.State.HeldFood));
        CheckNativeTray(wrong.State, "7,0,0");
        Check.Equal("50,30,30,10", string.Join(',', wrong.State.FoodCounts));
        for (int n = 0; n < 2; n++)
        {
            var mismatched = Client110DumplingHousePlay.Apply(wrong.State, 4, 0, -1, utc + 16 + n, "real-wrong-serve-" + n);
            Check.Equal(true, mismatched.Accepted);
            Check.Equal("3,4", string.Join(',', mismatched.State.Tables[0].Orders));
            Check.Equal(true, mismatched.State.HeldFood.IsEmpty);
            Check.Equal(0, mismatched.State.ServingCount);
            Check.Equal(0, mismatched.State.RestaurantCoins);
            Check.Equal(0, mismatched.State.TotalScore);
            Check.Equal(120, mismatched.State.Dumplings);
        }
        var returned = Client110DumplingHousePlay.Apply(wrong.State, 5, -1, -1, utc + 17, "real-return-seven");
        Check.Equal(true, returned.Accepted);
        Check.Equal(true, returned.State.HeldFood.IsEmpty);
        var later = Client110DumplingHousePlay.Apply(returned.State, 3, 4, 0, utc + 17, "real-later-order-four");
        var notFirst = Client110DumplingHousePlay.Apply(later.State, 4, 0, -1, utc + 18, "real-later-order-refused");
        Check.Equal(true, notFirst.Accepted); // remove bottom, never skip to a matching later order
        Check.Equal("3,4", string.Join(',', notFirst.State.Tables[0].Orders));
        state = Client110DumplingHousePlay.Apply(later.State, 5, -1, -1, utc + 18, "real-return-four").State;
        foreach (var (code, time) in new[] { (3,utc+18), (3,utc+33), (4,utc+34) })
        {
            var take = Client110DumplingHousePlay.Apply(state, 3, code, 0, time, "real-correct-take-" + time);
            Check.Equal(true, take.Accepted);
            Check.Equal((byte)code, take.State.HeldFood[0]);
            var serve = Client110DumplingHousePlay.Apply(take.State, 4, 0, -1, time, "real-correct-serve-" + time);
            Check.Equal(true, serve.Accepted);
            state = serve.State;
        }
        Check.Equal(true, state.HeldFood.IsEmpty);
        Check.Equal(true, state.Tables[0].Orders.IsEmpty);
        Check.Equal(3, state.ServingCount);
        Check.Equal(3, state.VerySatisfiedCount);
        Check.Equal(45, state.TotalScore);
        Check.Equal(15, state.RestaurantCoins);
        Check.Equal(100, state.Dumplings); // station7 one, station4 discarded one + served one
        Check.Equal("30,30,30,10", string.Join(',', state.FoodCounts));
        return Task.CompletedTask;
    }
}
