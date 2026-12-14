using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalEntryTests
{
    private static async Task DumplingMissionTransactions()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();await using var lease=await Activate(database);
        var store=new MySqlStateStore(lease){DumplingHouseEnabled=true};
        var restaurant=(IClient110DumplingHouseStore)store;var claims=(IClient110DumplingMissionStore)store;
        var account=Commit(await store.PrepareLoginAsync(Guid.NewGuid(),"cloud:18",default));
        account=Commit(await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default));
        account=Commit(await store.PrepareCreateAsync(account,"饺子任务",Template,1,default));
        var character=account.Characters.Single();
        account=Commit(await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=character},false,default));
        var before=await store.ReadAssetsAsync(account,default);
        character=account.Selected! with {Gameplay=account.Selected!.Gameplay with {Initialized=true}};
        using(var initialize=await store.PrepareGameplayChangeAsync(account,before,character,before,default))
        {initialize.Commit();account=initialize.ProposedAccount;before=initialize.ProposedAssets;}
        Check.True(account.Selected!.Gameplay.Initialized,"Fixture must persist initialized gameplay before mission planning");
        Check.True(before.Current(account),"Fixture assets must match the committed selected revision");
        var catalog=Client110DumplingMissionTests.SampleCatalog();
        var now=DateTimeOffset.Parse("2026-12-08T12:00:00+08:00");
        var previous=await restaurant.ReadAsync(account,default);
        Check.Throws<InvalidDataException>(()=>Client110DumplingHouseMissions.Plan(account,before,previous,0,catalog,now));
        previous=await restaurant.UpdateAsync(account,state=>Client110DumplingHouseMissions.Normalize(state,now.ToUnixTimeSeconds()) with {DailyScore=500},default);
        var plan=Client110DumplingHouseMissions.Plan(account,before,previous,0,catalog,now);
        long revision=before.Revision;
        using(var rollback=await claims.PrepareMissionClaimAsync(account,before,plan,default)){}
        Check.True(!(await restaurant.ReadAsync(account,default)).MissionClaimed.Contains(0));
        Check.Equal(revision,(await store.ReadAssetsAsync(account,default)).Revision);
        using(var write=await claims.PrepareMissionClaimAsync(account,before,plan,default))
        {write.Commit();account=write.ProposedAccount;before=write.ProposedAssets;}
        Check.Equal(revision+1,before.Revision);
        var cold=new MySqlStateStore(lease){DumplingHouseEnabled=true};
        var saved=await ((IClient110DumplingHouseStore)cold).ReadAsync(account,default);
        Check.True(saved.MissionClaimed.Contains(0));Check.Equal(1,saved.MissionTotalDailyScoreCompletions);
        Check.Equal(1U,before.Items.Where(i=>i.Template.TemplateId==490034017).Aggregate(0U,(n,i)=>n+i.Count));
        var replay=Client110DumplingHouseMissions.Plan(account,before,saved,0,catalog,now);
        Check.True(replay.Replay&&!replay.AssetsChanged&&!replay.MailDelivered);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await claims.PrepareMissionClaimAsync(account,before,plan,default));
        Check.Equal(1,(await restaurant.ReadAsync(account,default)).MissionTotalDailyScoreCompletions);
        Check.Equal(revision+1,(await cold.ReadAssetsAsync(account,default)).Revision);
    }
}
