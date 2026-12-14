using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalEntryTests
{
    private static async Task DumplingSteamerCredits()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        await using var lease = await Activate(fixture);
        var store = new MySqlStateStore(lease) { DumplingHouseEnabled = true };
        IClient110DumplingHouseStore restaurant = store;
        var missions = new Client110MainMissionCatalog([], [], [123, 100003223], [456], 0, [], "test");
        store.InitializeClient110MainMission(missions);
        Check.Equal(5, Client110DumplingHouseClears.SettlementCount(LocalDungeonCombatRules.ArbitratorDungeonId, missions));
        Check.Equal(15, Client110DumplingHouseClears.SettlementCount(456, missions));
        Check.Equal(0, Client110DumplingHouseClears.SettlementCount(100003223, missions));
        Check.Equal(0, Client110DumplingHouseClears.SettlementCount(999, missions));

        var account = Commit(await store.PrepareLoginAsync(Guid.NewGuid(), "cloud:17", default));
        account = Commit(await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.CharacterList }, false, default));
        account = Commit(await store.PrepareCreateAsync(account, "食客", Template, 1, default));
        var character = account.Characters.Single();
        account = Commit(await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.TownReady, Selected = character }, false, default));
        var before = await store.ReadAssetsAsync(account, default);
        var run = Guid.NewGuid();
        var input = new LocalDungeonSettlementReceiptInput("v1",account.OwnerGuid,account.Epoch,character.Id,run,123,0,101,1,new string('A',64),1000,[],"");
        var result = new LocalDungeonSettlementReceiptResult(1000,1,[]);
        string key = $"dungeon-settlement:v1:{account.OwnerGuid:N}:{account.Epoch}:{character.Id}:{run:N}:result";
        var receipt = new LocalRewardReceipt(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result));
        var next = before with { Receipts = before.Receipts.Add(key, receipt) };
        using (var rollback = await store.PrepareGameplayChangeAsync(account,before,character,next,default)) { }
        Check.Equal(0,(await restaurant.ReadAsync(account,default)).Dumplings);
        using (var write = await store.PrepareGameplayChangeAsync(account,before,character,next,default))
        {
            write.Commit(); account=write.ProposedAccount; before=write.ProposedAssets;
        }
        Check.Equal(5,(await restaurant.ReadAsync(account,default)).Dumplings);
        await restaurant.CreditCompletionAsync(account,"legion:one",40,default);
        await restaurant.CreditCompletionAsync(account,"legion:one",40,default);
        Check.Equal(45,(await restaurant.ReadAsync(account,default)).Dumplings);
        await restaurant.CreditCompletionAsync(account,"raid:two",60,default);
        Check.Equal(105,(await restaurant.ReadAsync(account,default)).Dumplings);
        var larger=await restaurant.UpdateAsync(account,s=>s with {FoodLevels=s.FoodLevels.SetItem(0,2)},default);
        Check.Equal(230,larger.Capacity());
        await restaurant.CreditCompletionAsync(account,"raid:two",60,default);
        Check.Equal(105,(await ((IClient110DumplingHouseStore)new MySqlStateStore(lease)).ReadAsync(account,default)).Dumplings);
        string f4 = $"direct-reward:client110:gaebolg:{character.Id}:1:1:1700000000";
        var award = LocalReceiptChanges.Add(before, new(f4, "{}", "{}"));
        using (var write = await store.PrepareGameplayChangeAsync(account, before, character, award, default))
        { write.Commit(); account = write.ProposedAccount; before = write.ProposedAssets; }
        Check.Equal(135, (await restaurant.ReadAsync(account,default)).Dumplings);

        await restaurant.CreditCompletionAsync(account, "raid:three", 60, default);
        await restaurant.CreditCompletionAsync(account, "raid:four", 60, default);
        Check.Equal(230, (await restaurant.ReadAsync(account, default)).Dumplings);
        await restaurant.UpdateAsync(account, s => s with { FoodLevels = s.FoodLevels.SetItem(1, 2) }, default);
        await restaurant.CreditCompletionAsync(account, "raid:four", 60, default);
        Check.Equal(230, (await restaurant.ReadAsync(account, default)).Dumplings);

        // Seed the on-disk representation from before all seven original stations were initialized.
        var oldRestaurant = new Client110DumplingHouseState
        {
            FoodLevels = [2, 0, 0, 0], FoodCounts = [50, 0, 0, 0],
            CookwareLevels = [2, 0, 0], RestaurantCoins = 17, ServingCount = 4
        };
        await using (var db = await fixture.Factory.OpenAsync(default))
        using (var reset = db.CreateCommand())
        {
            reset.CommandText = "UPDATE foundation_state SET `value`=@state WHERE `key`=@key";
            reset.Parameters.AddWithValue("@state", JsonSerializer.SerializeToUtf8Bytes(oldRestaurant));
            reset.Parameters.AddWithValue("@key", System.Text.Encoding.UTF8.GetBytes("client110-dumpling-house:v1:" + account.Account));
            Check.Equal(1, await reset.ExecuteNonQueryAsync());
        }
        const long now = 1800000000;
        await restaurant.UpdateAsync(account,
            s => Client110DumplingHousePlay.Apply(s, 0, (int)now, -1, now, "old-save-open").State, default);
        IClient110DumplingHouseStore reopened = new MySqlStateStore(lease) { DumplingHouseEnabled = true };
        var restored = await reopened.ReadAsync(account, default);
        Check.True(restored.FoodLevels.SequenceEqual(new[] { 2, 1, 1, 1 }));
        Check.True(restored.CookwareLevels.SequenceEqual(new byte[] { 2, 1, 1 }));
        Check.True(restored.FoodCounts.SequenceEqual(new[] { 50, 0, 0, 0 }));
        Check.Equal(17, restored.RestaurantCoins);
        Check.Equal(4, restored.ServingCount);
        Check.Equal(0, Client110DumplingHouseClears.SettlementCount(100003325, missions));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
            await restaurant.CreditCompletionAsync(account with {OwnerGuid=Guid.NewGuid()},"other",60,default));
    }
}
