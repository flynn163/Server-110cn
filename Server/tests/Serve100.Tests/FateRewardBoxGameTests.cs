using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Synthetic exchange templates, ordinary rewards and isolated real SQLite.
internal static class FateRewardBoxGameTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Fate reward booster exchange acquisition single debit ordinary UID receipt exact replay and new owner",SerialFlow);
        yield return("Fate reward booster MySQL disposal SQL prepare fault and known commit rollback preserve every fact",SqlFailures);
        yield return("Fate reward booster uncertain COMMIT preserves original cause and reloads actual ordinary grant",UncertainCommit);
        yield return("Fate reward booster scene and independent resource replay guards reject before a second consumption",ReplayGuards);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B102 fate exchange booster checks the slot before awarding ordinary items",BoosterSlot);
        yield return("Fate reward boosters ordinary category merge capacity frozen source and quantity policy",Rules);
    }
    private static readonly string Hash=new('D',64);
    internal const ushort SeededBoxSlot=3;
    private static LocalItemTemplate Source(uint id)=>FateExchangeStorageTests.Definition().Offers[id].Product;
    private static LocalItemTemplate Reward(uint id)=>new(id,LocalItemKind.Stackable,
        id==10319615?(ushort)121:(ushort)65,id==10319615?(ushort)176:(ushort)120,ushort.MaxValue,int.MaxValue,0,1,ushort.MaxValue,new string('E',64));
    internal static LocalFateRewardBoxDefinition Definition()=>new(LocalFateRewardBoxRules.Products.ToImmutableDictionary(pair=>pair.Key,
        pair=>new LocalFateBoxRule(Source(pair.Key),Reward(pair.Value.Reward),pair.Value.Count,1)
            {RewardAttachType=pair.Value.Reward==490023505?(byte)5:(byte)1}),Hash,true);
    private sealed class Catalog : ILocalFateRewardBoxCatalog
    {public LocalFateRewardBoxDefinition? Definition {get;set;}=FateRewardBoxGameTests.Definition();}
    private sealed class PhaseCatalog : ILocalFateCatalog
    {public LocalFateDefinition? Definition=>null;}
    private static LocalFateBoxCommand Open(ushort sequence=10,uint count=1,ushort slot=65,int bytes=6)
    {
        var body=new byte[bytes];BinaryPrimitives.WriteUInt16LittleEndian(body,slot);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),count);
        return new(sequence,slot,count,body.ToImmutableArray());
    }
    private static LocalItemAsset Item(LocalItemTemplate template,uint count,ushort slot)=>new(Guid.NewGuid(),template,count,0,slot,
        new(0,0),new byte[119].ToImmutableArray(),[]);
    private static LocalAccountSnapshot Account(GameSession session)=>session.Snapshot.Get<LocalAccountSnapshot>()!;
    private static LocalAssetsSnapshot Assets(GameSession session)=>session.Snapshot.Get<LocalAssetsSnapshot>()!;
    private static GameSession Session(MySqlStateStore store,Catalog? catalog=null,ILocalAssetsStore? faults=null,ICommandExecutor? inner=null)
        =>FateExchangeGameTests.Session(store,new FateExchangeGameTests.Clock(),entry:new LocalFateBoxExecutor(faults??store,
            new PhaseCatalog(),inner??new FoundationExecutor(),catalog??new Catalog()));
    internal static GameSession CreateSession(MySqlStateStore store)=>Session(store);
    private static async Task<LocalFateBoxOutcome> Expect(GameSession session,LocalFateBoxCommand command,LocalFateBoxStatus status)
    {var result=(LocalFateBoxOutcome)(await session.SubmitAsync(command)).Outcome!;Check.Equal(status,result.Result);return result;}
    private static LocalAccountSnapshot PureAccount()
    {
        var character=new LocalCharacter(1,0,"Synthetic",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),135,0,454,207,5,0,Hash);
        return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
    }
    private static LocalAssetsSnapshot PureAssets(LocalAccountSnapshot account,params LocalItemAsset[] items)=>new(account.OwnerGuid,account.Epoch,
        account.Selected!.Id,account.Selected.Revision,[]){Items=items.ToImmutableArray()};
    private static bool SameSharedAssets(LocalAssetsSnapshot left,LocalAssetsSnapshot right)
    {
        var before=left.Items.Where(LocalSharedMaterialRules.IsShared).OrderBy(row=>row.Slot).ToArray();
        var after=right.Items.Where(LocalSharedMaterialRules.IsShared).OrderBy(row=>row.Slot).ToArray();
        return before.Length==after.Length&&before.Zip(after).All(pair=>pair.First.Location==pair.Second.Location
            &&pair.First.Slot==pair.Second.Slot&&LocalItemRules.Same(pair.First,pair.Second));
    }
    private static Task BoosterSlot()
    {
        var account=PureAccount();var definition=Definition();
        var rule=definition.Boxes[490023506];
        var source=Item(rule.Source,1,97);
        var before=PureAssets(account,source) with{BagExpansion=0};
        var request=Open(slot:97,bytes:8);
        var opened=LocalFateRewardBoxRules.Plan(account,before with{BagExpansion=8},definition,request);
        Check.Equal(rule.RewardCount,opened.Granted);
        Check.Equal(rule.Reward.TemplateId,opened.Next.Items.Single().Template.TemplateId);
        Check.Throws<InvalidDataException>(()=>LocalFateRewardBoxRules.Plan(account,before,definition,request));
        return Task.CompletedTask;
    }
    private static Task Rules()
    {
        var account=PureAccount();var definition=Definition();
        foreach(var pair in definition.Boxes)
        {
            var source=Item(pair.Value.Source,3,65);var before=PureAssets(account,source);
            var plan=LocalFateRewardBoxRules.Plan(account,before,definition,Open(count:2,bytes:8));
            var remaining=plan.Next.Items.Single(row=>row.Template==source.Template);var reward=plan.Next.Items.Single(row=>row.Template==pair.Value.Reward);
            Check.Equal(source.InstanceId,remaining.InstanceId);Check.Equal(1U,remaining.Count);Check.Bytes(source.Raw119.ToArray(),remaining.Raw119.ToArray());
            Check.Equal(pair.Value.RewardCount*2,plan.Granted);Check.Equal((byte)0,reward.Location);Check.Equal(pair.Key==490023506?(ushort)121:(ushort)3,reward.Slot);
            Check.Equal(Guid.Empty,reward.InstanceId);Check.True(LocalItemRules.OrdinaryNew(reward));Check.True(reward.Detail.IsEmpty);
            Check.Equal(before.AccountRevision,plan.Next.AccountRevision);Check.True(SameSharedAssets(before,plan.Next));
            var receipt=plan.Next.Receipts.Single().Value;using var input=JsonDocument.Parse(receipt.Input);
            Check.Equal(Hash,input.RootElement.GetProperty("ResourceHash").GetString());
            var savedSource=JsonSerializer.Deserialize<LocalItemAsset>(input.RootElement.GetProperty("Source"))!;Check.True(LocalItemRules.Same(source,savedSource));
            using var result=JsonDocument.Parse(receipt.Result);Check.Equal(pair.Key==490023504?(byte)5:(byte)1,result.RootElement.GetProperty("RewardAttachType").GetByte());
            var existing=Item(pair.Value.Reward,5,pair.Value.Reward.TemplateId==10319615?(ushort)121:(ushort)66);
            var merged=LocalFateRewardBoxRules.Plan(account,PureAssets(account,source,existing),definition,Open()).Next;
            Check.Equal(existing.InstanceId,merged.Items.Single(row=>row.Template==existing.Template).InstanceId);
            Check.Equal(5+pair.Value.RewardCount,merged.Items.Single(row=>row.Template==existing.Template).Count);
            var filler=Reward(123);var positions=Enumerable.Range(pair.Value.Reward.FirstBagSlot,
                pair.Value.Reward.LastBagSlot-pair.Value.Reward.FirstBagSlot+1);
            if(pair.Value.Reward.FirstBagSlot==65)positions=positions.Concat(Enumerable.Range(3,6));
            var full=PureAssets(account,[source,..positions.Where(slot=>slot!=65)
                .Select(slot=>Item(filler with {FirstBagSlot=pair.Value.Reward.FirstBagSlot,LastBagSlot=pair.Value.Reward.LastBagSlot},1,(ushort)slot))]);
            Check.Throws<InvalidDataException>(()=>LocalFateRewardBoxRules.Plan(account,full,definition,Open()));
            Check.True(LocalItemRules.Same(source,full.Items.Single(row=>row.InstanceId==source.InstanceId)));
            var fullMerge=full with {Items=full.Items.Select(row=>row.Slot==existing.Slot?existing:row).ToImmutableArray()};
            Check.Equal(5+pair.Value.RewardCount,LocalFateRewardBoxRules.Plan(account,fullMerge,definition,Open()).Next.Items.Single(row=>row.InstanceId==existing.InstanceId).Count);
        }
        var rule=definition.Boxes[490023506];var sourceBox=Item(rule.Source,1,65);
        foreach(var changed in new[]{sourceBox with {Template=sourceBox.Template with {ResourceHash=new string('F',64)}},
            sourceBox with {Attributes=sourceBox.Attributes with {Locked=true}},sourceBox with {Detail=[1]}})
            Check.Throws<InvalidDataException>(()=>LocalFateRewardBoxRules.Plan(account,PureAssets(account,changed),definition,Open()));
        var raw=sourceBox.Raw119.ToArray();raw[50]=1;
        Check.Throws<InvalidDataException>(()=>LocalFateRewardBoxRules.Plan(account,PureAssets(account,sourceBox with {Raw119=raw.ToImmutableArray()}),definition,Open()));
        foreach(var changed in new[]{rule with {Reward=rule.Reward with {AccountCommonInventory=true}},rule with {RewardCount=49},
            rule with {Reward=Reward(490023508)},rule with {Reward=rule.Reward with {Kind=LocalItemKind.Equipment}},
            rule with {Source=rule.Source with {MinimumLevel=2}},rule with {Source=rule.Source with {UsableJobs=1}},
            rule with {RewardAttachType=0},rule with {Reward=rule.Reward with {FirstBagSlot=65,LastBagSlot=120}}})
            Check.Throws<InvalidDataException>(()=>LocalFateRewardBoxRules.ValidateDefinition(definition with {Boxes=definition.Boxes.SetItem(490023506,changed)}));
        foreach(var changed in new[]{definition with {Boxes=definition.Boxes.Remove(490023504)},definition with {ArchivedEventReactivated=false},definition with {ResourceHash="invalid"}})
            Check.Throws<InvalidDataException>(()=>LocalFateRewardBoxRules.ValidateDefinition(changed));
        var underlevel=account with {Selected=account.Selected! with {Level=0}};
        Check.Throws<InvalidDataException>(()=>LocalFateRewardBoxRules.Plan(underlevel,PureAssets(underlevel,sourceBox),definition,Open()));
        var large=sourceBox with {Template=sourceBox.Template with {StackLimit=int.MaxValue},Count=int.MaxValue};
        var largeDefinition=definition with {Boxes=definition.Boxes.SetItem(490023506,rule with {Source=large.Template})};
        Check.Throws<InvalidDataException>(()=>LocalFateRewardBoxRules.Plan(account,PureAssets(account,large),largeDefinition,Open(count:42949673)));
        Check.Throws<OverflowException>(()=>LocalFateRewardBoxRules.Plan(account,PureAssets(account,large),largeDefinition,Open(count:int.MaxValue)));
        Check.Throws<InvalidDataException>(()=>LocalFateRewardBoxRules.Plan(account,PureAssets(account,Item(Reward(490023505),1,65)),definition,Open()));
        return Task.CompletedTask;
    }
    private static async Task SerialFlow()
    {
        await using var f=await FateExchangeStorageTests.MySqlFixture.Create();await f.MoveShop(false);
        await using var session=Session(f.Store);await session.SubmitAsync(new FateExchangeGameTests.Boot());
        int index=0;var rewards=new List<Guid>();
        foreach(uint product in new uint[]{490023504,490023506,490023507})
        {
            var bought=(LocalCommerceOutcome)(await session.SubmitAsync(new LocalNpcBuyCommand((ushort)(1+index),product,1,400001285,400000197))).Outcome!;
            Check.Equal(LocalCommerceStatus.Bought,bought.Result);var source=Assets(session).Items.Single(row=>row.Template.TemplateId==product);
            var before=Assets(session);var account=Account(session);uint material=before.Items.Single(row=>row.Location==45).Count;
            var command=Open((ushort)(10+index),slot:source.Slot,bytes:8);var opened=await Expect(session,command,LocalFateBoxStatus.Opened);
            Check.True(!opened.RewardCommonInventory);Check.Equal(product==490023504?(byte)5:(byte)1,opened.RewardAttachType);
            Check.Equal(before.Revision+1,opened.Assets!.Revision);Check.Equal(before.AccountRevision,opened.Assets.AccountRevision);
            Check.Equal(account.AssetRevision,opened.Account.AssetRevision);Check.True(LocalFateExchangeRules.Same(account.Exchange,opened.Account.Exchange));
            Check.Equal(material,opened.Assets.Items.Single(row=>row.Location==45).Count);Check.Equal(before.Gold,opened.Assets.Gold);Check.Equal(before.Cera,opened.Assets.Cera);
            Check.True(!opened.Assets.Items.Any(row=>row.InstanceId==source.InstanceId));
            var receipt=opened.Assets.Receipts.Values.Single(row=>row.Revision==opened.Assets.Revision);var grant=receipt.Grants.Single();
            Check.Equal((byte)0,grant.Location);Check.Equal(opened.RewardCount,grant.Granted);Check.Equal(opened.RewardTemplate,grant.TemplateId);
            var reward=opened.Assets.Items.Single(row=>row.InstanceId==grant.InstanceId);Check.True(grant.InstanceId!=Guid.Empty);Check.True(LocalItemRules.OrdinaryNew(reward));rewards.Add(grant.InstanceId);
            string durable=await f.ReadFactsAsync();var replay=await Expect(session,command,LocalFateBoxStatus.Replayed);Check.True(!replay.RewardCommonInventory);Check.Equal(opened.RewardAttachType,replay.RewardAttachType);
            Check.Equal(durable,await f.ReadFactsAsync());await Expect(session,Open(command.Sequence,count:2,slot:source.Slot,bytes:8),LocalFateBoxStatus.Rejected);Check.Equal(durable,await f.ReadFactsAsync());
            var limited=(LocalCommerceOutcome)(await session.SubmitAsync(new LocalNpcBuyCommand((ushort)(50+index),product,1,400001285,400000197))).Outcome!;
            Check.Equal(LocalCommerceStatus.Rejected,limited.Result);Check.Equal(durable,await f.ReadFactsAsync());index++;
        }
        Check.Equal(3,Assets(session).Receipts.Count);Check.Equal(3L,Account(session).Exchange.Total);
        Check.Equal(625U,Assets(session).Items.Single(row=>row.Location==45).Count);var oldAccount=Account(session);
        await using var recovered=Session(f.Store);await recovered.SubmitAsync(new FateExchangeGameTests.Boot());
        Check.True(recovered.Snapshot.Get<LocalFateBoxReplay>() is null);Check.True(rewards.All(uid=>Assets(recovered).Items.Any(row=>row.InstanceId==uid)));
        Check.Equal(3,Assets(recovered).Receipts.Count);Check.Equal(3L,Account(recovered).Exchange.Total);
        string restored=await f.ReadFactsAsync();await Expect(recovered,Open(sequence:12),LocalFateBoxStatus.Rejected);Check.Equal(restored,await f.ReadFactsAsync());
        await Expect(session,Open(sequence:20),LocalFateBoxStatus.LeaseLost);Check.Equal(restored,await f.ReadFactsAsync());
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await f.Store.ReadAssetsAsync(oldAccount,default));
    }
    internal static async Task<FateExchangeStorageTests.MySqlFixture> Seed(uint count=1)
    {
        var f=await FateExchangeStorageTests.MySqlFixture.Create();
        try
        {
            await f.Save(LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Source(490023506),count,new(0,0))));
            Check.Equal(SeededBoxSlot,f.Assets.Items.Single(row=>row.Template.TemplateId==490023506).Slot);
            return f;
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static async Task SqlFailures()
    {
        await using var disposal=await Seed(2);string before=await disposal.ReadFactsAsync();
        var request=Open(slot:SeededBoxSlot);
        var plan=LocalFateRewardBoxRules.Plan(disposal.Account,disposal.Assets,Definition(),request).Next;
        using(var write=await disposal.Store.PrepareGameplayChangeAsync(disposal.Account,disposal.Assets,disposal.Account.Selected!,plan,default))
        {
            Check.Equal(disposal.Assets.AccountRevision,write.ProposedAssets.AccountRevision);Check.Equal(disposal.Assets.Revision+1,write.ProposedAssets.Revision);
            Check.True(write.ProposedAssets.Receipts.Single().Value.Grants.Single().InstanceId!=Guid.Empty);
        }
        Check.Equal(before,await disposal.ReadFactsAsync());
        foreach(bool commit in new[]{false,true})
        {
            await using var f=await Seed();var fault=new FaultStore(f.Store,commit?Fault.KnownRollback:Fault.None);
            await using var session=Session(f.Store,faults:fault);await session.SubmitAsync(new FateExchangeGameTests.Boot());
            before=await f.ReadFactsAsync();string account=JsonSerializer.Serialize(Account(session)),assets=JsonSerializer.Serialize(Assets(session));
            if(!commit)await f.ExecuteAsync("""
                CREATE TRIGGER reward_box_fault AFTER INSERT ON local_item_assets FOR EACH ROW
                BEGIN
                    IF NEW.slot=121 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='ordinary reward prepare failed'; END IF;
                END
                """);
            await Expect(session,request,LocalFateBoxStatus.PersistenceFailure);Check.Equal(before,await f.ReadFactsAsync());
            Check.Equal(account,JsonSerializer.Serialize(Account(session)));Check.Equal(assets,JsonSerializer.Serialize(Assets(session)));
            Check.Equal(commit?1:0,fault.KnownRollbacks);
            if(!commit)await f.ExecuteAsync("DROP TRIGGER reward_box_fault");
            await Expect(session,request,LocalFateBoxStatus.Opened);Check.Equal(1,Assets(session).Receipts.Count);
        }
    }
    private enum Fault { None,KnownRollback,Before,After }
    private sealed class FaultStore(ILocalAssetsStore actual,Fault fault) : ILocalAssetsStore
    {
        private Fault _next=fault;
        public int KnownRollbacks {get;private set;}
        public IOException Cause {get;}=new("Synthetic uncertain ordinary reward box COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var prepared=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);
            var selected=_next;_next=Fault.None;
            return new Write(prepared,selected,this);
        }
        private sealed class Write(IPreparedLocalAssetsWrite actual,Fault fault,FaultStore store) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit()
            {
                if(fault==Fault.KnownRollback)
                {
                    // MySQL has no deferred FK check. Dispose the actual
                    // prepared write before reporting its known rollback.
                    actual.Dispose();store.KnownRollbacks++;
                    throw new LocalEntryPersistenceException("Commit",new IOException("Synthetic known reward box rollback"));
                }
                if(fault==Fault.Before)throw store.Cause;
                actual.Commit();
                if(fault==Fault.After)throw store.Cause;
            }
            public void Dispose()=>actual.Dispose();
        }
    }
    private static async Task UncertainCommit()
    {
        foreach(var fault in new[]{Fault.Before,Fault.After})
        {
            await using var f=await Seed();var store=new FaultStore(f.Store,fault);await using var session=Session(f.Store,faults:store);
            await session.SubmitAsync(new FateExchangeGameTests.Boot());string before=JsonSerializer.Serialize(Assets(session));
            long shared=Account(session).AssetRevision;Exception? observed=null;
            var request=Open(slot:SeededBoxSlot);
            try{await session.SubmitAsync(request);}catch(Exception error){observed=error;}
            Check.True(ReferenceEquals(store.Cause,observed));await session.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!session.Snapshot.Active);Check.True(ReferenceEquals(store.Cause,session.UncertainCommit!.Cause));Check.Equal(before,JsonSerializer.Serialize(Assets(session)));
            await using var recovered=Session(f.Store);await recovered.SubmitAsync(new FateExchangeGameTests.Boot());bool committed=fault==Fault.After;
            Check.Equal(shared,Account(recovered).AssetRevision);Check.Equal(1000U,Assets(recovered).Items.Single(row=>row.Location==45).Count);
            Check.Equal(committed?1:0,Assets(recovered).Receipts.Count);Check.Equal(committed?50U:0U,Assets(recovered).Items.SingleOrDefault(row=>row.Template.TemplateId==10319615)?.Count??0);
            Check.Equal(committed?0:1,Assets(recovered).Items.Count(row=>row.Template.TemplateId==490023506));
            await Expect(recovered,request,committed?LocalFateBoxStatus.Rejected:LocalFateBoxStatus.Opened);Check.Equal(1,Assets(recovered).Receipts.Count);
        }
    }
    private sealed record Scene(LocalDungeonPhase Phase,bool Recovery=false) : SessionCommand;
    private sealed record SceneOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome {public string Status=>"RewardBoxScene";}
    private sealed class SceneExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not Scene scene)return new FoundationExecutor().ExecuteAsync(command,context,token);
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
            return ValueTask.FromResult(new CommandEffect("RewardBoxScene",new SceneOutcome([
                new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,scene.Phase,-1,[]),
                scene.Recovery?new LocalTownRecovery(account.OwnerGuid,account.Epoch,account.Selected.Id,Guid.NewGuid()):LocalTownRecovery.Empty])));
        }
    }
    private static async Task ReplayGuards()
    {
        await using var f=await Seed(3);var catalog=new Catalog();await using var session=Session(f.Store,catalog,inner:new SceneExecutor());
        var request=Open(slot:SeededBoxSlot);
        await session.SubmitAsync(new FateExchangeGameTests.Boot());await Expect(session,request,LocalFateBoxStatus.Opened);string before=await f.ReadFactsAsync();
        foreach(var scene in new[]{new Scene(LocalDungeonPhase.Loading),new Scene(LocalDungeonPhase.Ready),new Scene(LocalDungeonPhase.Idle,true)})
        {await session.SubmitAsync(scene);await Expect(session,request,LocalFateBoxStatus.Rejected);Check.Equal(before,await f.ReadFactsAsync());}
        await session.SubmitAsync(new Scene(LocalDungeonPhase.Idle));await Expect(session,request,LocalFateBoxStatus.Replayed);Check.Equal(before,await f.ReadFactsAsync());
        catalog.Definition=Definition() with {ArchivedEventReactivated=false};await Expect(session,request,LocalFateBoxStatus.Rejected);Check.Equal(before,await f.ReadFactsAsync());
        // Changing this independent resource hash expires transient replay. The
        // still-matching committed source permits a new explicit consumption.
        catalog.Definition=Definition() with {ResourceHash=new string('F',64)};await Expect(session,request,LocalFateBoxStatus.Opened);
        Check.Equal(2,Assets(session).Receipts.Count);Check.Equal(100U,Assets(session).Items.Single(row=>row.Template.TemplateId==10319615).Count);
        Check.Equal(1U,Assets(session).Items.Single(row=>row.Template.TemplateId==490023506).Count);
    }
}
