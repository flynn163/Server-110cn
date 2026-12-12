using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using static Serve100.Tests.LocalGmGameTests;

namespace Serve100.Tests;

internal static class LocalAncientHeroLuckyBoxStorageTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Lucky-box MySQL abort cancellation reward failure and generic gauge write preserve assets",Rollback);
        yield return("Lucky-box MySQL ordinary limited rewards and account gauge survive cold login and character switch",Restore);
        yield return("Lucky-box executor replay and replaced owner cannot debit or award twice",ReplayAndOwner);
    }
    private static Func<long,long> Rolls(params long[] values)
    {var pending=new Queue<long>(values);return maximum=>pending.Count>0?pending.Dequeue():maximum-1;}
    private static uint Count(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Where(x=>x.Template.TemplateId==id).Aggregate(0u,(sum,x)=>checked(sum+x.Count));
    private static LocalAncientHeroLuckyBoxPlan Plan(Fixture f,bool limited=false)
        =>LocalAncientHeroLuckyBoxRules.Plan(f.Account,f.Assets,LocalAncientHeroLuckyBoxTests.Request(f.Assets),
            new LocalAncientHeroLuckyBoxTests.Catalog(),new LocalAncientHeroLuckyBoxTests.Towns(),DateTimeOffset.UtcNow,Rolls(0,0,0,limited?0:99999));
    private static async Task Commit(Fixture f,LocalAncientHeroLuckyBoxPlan plan)
    {
        using var write=await f.AssetsStore.PrepareAncientHeroLuckyBoxAsync(f.Account,f.Assets,plan,new LocalAncientHeroLuckyBoxTests.Towns(),default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static async Task Unchanged(Fixture f,LocalAssetsSnapshot before)
    {
        var saved=await f.ReadColdAssets(f.Account);
        Check.True(LocalItemRules.SameAssets(before,saved));Check.Equal(before.TreasureGauge,saved.TreasureGauge);
        Check.Equal(before.Revision,saved.Revision);Check.Equal(before.AccountRevision,saved.AccountRevision);
    }
    private static async Task Rollback()
    {
        await using var f=await LocalAncientHeroLuckyBoxTests.Create();await Commit(f,Plan(f));
        var before=f.Assets;Check.Equal(10u,before.TreasureGauge);var plan=Plan(f,true);var towns=new LocalAncientHeroLuckyBoxTests.Towns();
        using(var aborted=await f.AssetsStore.PrepareAncientHeroLuckyBoxAsync(f.Account,before,plan,towns,default)){}
        await Unchanged(f,before);
        using(var cancelled=new CancellationTokenSource())
        {
            cancelled.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(async()=>
            {using var write=await f.AssetsStore.PrepareAncientHeroLuckyBoxAsync(f.Account,before,plan,towns,cancelled.Token);write.Commit();});
        }
        await Unchanged(f,before);
        // Failure while inserting the additional reward must roll back the debit and ordinary award too.
        await ExecuteMySql(f,$"""
            CREATE TRIGGER reject_lucky_box_limited BEFORE INSERT ON local_item_assets FOR EACH ROW
            BEGIN
                IF JSON_EXTRACT(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')={LocalAncientHeroLuckyBoxTests.LimitedPrizeId} THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='limited reward rollback';
                END IF;
            END
            """);
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
        {using var write=await f.AssetsStore.PrepareAncientHeroLuckyBoxAsync(f.Account,before,plan,towns,default);write.Commit();});
        await Unchanged(f,before);await ExecuteMySql(f,"DROP TRIGGER reject_lucky_box_limited");
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,before with {TreasureGauge=0},default);write.Commit();});
        await Unchanged(f,before);
        // The identical frozen plan is still usable after the failed transaction; no partial commit or hidden reservation remains.
        await Commit(f,plan);Check.Equal(18u,Count(f.Assets,490708135));Check.Equal(4u,Count(f.Assets,21));
        Check.Equal(5u,Count(f.Assets,LocalAncientHeroLuckyBoxTests.LimitedPrizeId));Check.Equal(0u,f.Assets.TreasureGauge);
    }
    private static async Task Restore()
    {
        await using var f=await LocalAncientHeroLuckyBoxTests.Create();await Commit(f,Plan(f));
        ushort first=f.Account.Selected!.Id;var stale=f.Account;var reward=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==21);
        await ColdLogin(f,Guid.NewGuid(),first);Check.Equal(10u,f.Assets.TreasureGauge);Check.Equal(19u,Count(f.Assets,490708135));
        Check.True(LocalItemRules.Same(reward,LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==reward.InstanceId)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await f.AssetsStore.ReadAssetsAsync(stale,default);});
        using(var list=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();f.Account=list.Proposed;}
        using(var create=await f.EntryStore.PrepareCreateAsync(f.Account,"LuckyAlt",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
        {create.Commit();f.Account=create.Proposed;}
        ushort second=f.Account.Characters.Single(x=>x.Id!=first).Id;
        await Select(second);Check.Equal(10u,f.Assets.TreasureGauge);Check.Equal(0u,Count(f.Assets,490708135));Check.Equal(0u,Count(f.Assets,21));
        await Select(first);await Commit(f,Plan(f,true));
        var limited=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==LocalAncientHeroLuckyBoxTests.LimitedPrizeId);
        await Select(second);Check.Equal(0u,f.Assets.TreasureGauge);Check.Equal(0u,Count(f.Assets,LocalAncientHeroLuckyBoxTests.LimitedPrizeId));
        await ColdLogin(f,Guid.NewGuid(),first);Check.Equal(0u,f.Assets.TreasureGauge);Check.Equal(18u,Count(f.Assets,490708135));
        Check.Equal(4u,Count(f.Assets,21));Check.Equal(5u,Count(f.Assets,LocalAncientHeroLuckyBoxTests.LimitedPrizeId));
        Check.True(LocalItemRules.Same(limited,LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==limited.InstanceId)));

        async Task Select(ushort id)
        {
            if(f.Account.Selected is not null)
            {
                using var roster=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default);
                roster.Commit();f.Account=roster.Proposed;
            }
            using var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(x=>x.Id==id)},false,default);
            select.Commit();f.Account=select.Proposed;f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        }
    }
    private static async Task ColdLogin(Fixture f,Guid owner,ushort characterId)
    {
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        await f.Database!.Factory.ClearPoolAsync();
        var cold=new MySqlStateStore(f.Lease!);
        await cold.InitializeLocalEntryAsync(default);
        using(var login=await cold.PrepareLoginAsync(owner,default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await cold.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(x=>x.Id==characterId)},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"Boot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(LocalChannelKind.Town,true)];}
    private sealed class Bootstrap(Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"LuckyBoxStorageBoot"}
                ?ValueTask.FromResult(new CommandEffect("LuckyBoxStorageBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task ReplayAndOwner()
    {
        await using var f=await LocalAncientHeroLuckyBoxTests.Create();
        ushort characterId=f.Account.Selected!.Id;
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAncientHeroLuckyBoxExecutor(f.AssetsStore,
            new LocalAncientHeroLuckyBoxTests.Catalog(),new LocalAncientHeroLuckyBoxTests.Towns(),new FoundationExecutor(),random:Rolls(0,0,0,99999))));
        await ColdLogin(f,owner.Id,characterId);await owner.SubmitAsync(new ObserveFrameCommand("LuckyBoxStorageBoot"));
        var request=LocalAncientHeroLuckyBoxTests.Request(f.Assets);
        Check.Equal(LocalAncientHeroLuckyBoxStatus.Opened,((LocalAncientHeroLuckyBoxOutcome)(await owner.SubmitAsync(request)).Outcome!).Result);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(19u,Count(f.Assets,490708135));Check.Equal(2u,Count(f.Assets,21));Check.Equal(10u,f.Assets.TreasureGauge);
        Check.Equal(LocalAncientHeroLuckyBoxStatus.Replay,((LocalAncientHeroLuckyBoxOutcome)(await owner.SubmitAsync(request)).Outcome!).Result);
        await Unchanged(f,f.Assets);
        var stale=f.Account;await ColdLogin(f,Guid.NewGuid(),characterId);var restored=f.Assets;
        Check.Equal(LocalAncientHeroLuckyBoxStatus.LeaseLost,((LocalAncientHeroLuckyBoxOutcome)(await owner.SubmitAsync(request with {Sequence=18})).Outcome!).Result);
        await Unchanged(f,restored);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await f.AssetsStore.ReadAssetsAsync(stale,default);});
    }
}
