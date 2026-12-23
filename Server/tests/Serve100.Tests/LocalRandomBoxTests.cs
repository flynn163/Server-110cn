using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalRandomBoxTests
{
    private static LocalItemTemplate Template(uint id,ushort first=65,ushort last=120)=>new(id,LocalItemKind.Stackable,first,last,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('C',64))
        {PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
    private static readonly LocalRandomBoxDefinition Definition=new(Template(490708133),Template(490708134,121,176),Template(490708135),2554);
    private sealed class Catalog:ILocalRandomBoxCatalog
    {public LocalRandomBoxDefinition? FindRandomBox(uint id)=>id==Definition.Source.TemplateId?Definition:null;}
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B125 relic opens when the stored fixed deadline is disabled",()=>RelicDeadline(false,false,false));
        yield return("110CN B125 scroll opens when the stored fixed deadline is disabled",()=>RelicDeadline(true,false,false));
        yield return("110CN B125 scroll accepts suppressed relative expiry",()=>RelicDeadline(true,true,true));
        yield return("110CN B125 scroll rejects a relative expiry at the exact deadline",()=>RelicDeadline(true,true,false));
        yield return("110CN B125 relic and scroll still debit together before expiry",()=>RelicDeadline(false,true,false,1));
        yield return("Keyed random box inactive event exact instances complete quantity and capacity",Rules);
        yield return("Keyed random box special lobby waiting room accepts town scene and rejects unready channel",SpecialLobby);
        yield return("Keyed random box complete resource block rejects extra reward and missing key",Resources);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Keyed random box atomic source key reward rollback and cold restore",Storage);
        yield return("Keyed random box1122 actual handler delta ACK before N13 replay and inactivity",Handler);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 ancient relic complete fixed reward and preserved activity2554",Actual);}
    private static async Task<QuestCinematicTests.Fixture> Create()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var seeded=Seed(f.Account,f.Assets,DateTimeOffset.UtcNow);
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return f;
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static LocalAssetsSnapshot Seed(LocalAccountSnapshot account,LocalAssetsSnapshot before,DateTimeOffset now)
        =>LocalAssetMutations.PlanChange(account,before,[],[LocalGiftBoxRules.Grant(Definition.Source,5,now),
            LocalGiftBoxRules.Grant(Definition.Key,5,now),LocalGiftBoxRules.Grant(Definition.Reward,7,now)],new());
    private static LocalAssetsSnapshot PlanningIdentities(LocalAssetsSnapshot assets)=>LocalItemRules.WithItems(assets,
        LocalItemRules.All(assets).Select(item=>item.InstanceId==Guid.Empty?item with {InstanceId=Guid.NewGuid()}:item));
    private static uint Count(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Where(x=>x.Template.TemplateId==id).Aggregate(0u,(sum,x)=>sum+x.Count);
    private static LocalRandomBoxOpenCommand Request(LocalAssetsSnapshot assets,ushort count=2)=>new(10,
        LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==490708133).Slot,490708133,
        LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==490708134).Slot,490708134,count);
    private sealed class TimedCatalog(LocalRandomBoxDefinition definition):ILocalRandomBoxCatalog
    {public LocalRandomBoxDefinition? FindRandomBox(uint id)=>id==definition.Source.TemplateId?definition:null;}

    private static Task RelicDeadline(bool key,bool relative,bool all,int seconds=0)
    {
        var (account,empty)=AvatarServiceTestSeed.Empty();
        var now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var before=PlanningIdentities(Seed(account,empty,now));
        var original=key?Definition.Key:Definition.Source;
        var stamp=now.ToUnixTimeSeconds()+seconds;
        var timed=relative?original with {RelativeLifetimeSeconds=3600}:original with {ResourceExpiration=stamp};
        var catalog=new TimedCatalog(key?Definition with {Key=timed}:Definition with {Source=timed});
        var item=before.Items.Single(row=>row.Template.TemplateId==timed.TemplateId);
        var raw=item.Raw119.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)stamp));
        before=before with {Items=before.Items.Replace(item,item with
            {Template=timed,Attributes=item.Attributes with {ExpiresAt=stamp},Raw119=raw.ToImmutableArray()})};
        bool fixedBefore=LocalFixedExpirationPolicy.DisableFixedExpirations;
        bool allBefore=LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=all;
            LocalGiftBoxPlan Open()=>LocalRandomBoxRules.Plan(account,before,Request(before),catalog,[2554],now);
            if(relative&&!all&&seconds==0)Check.Throws<InvalidDataException>(()=>Open());
            else
            {
                var result=Open().Assets;
                Check.Equal(3u,Count(result,Definition.Source.TemplateId));
                Check.Equal(3u,Count(result,Definition.Key.TemplateId));
                Check.Equal(9u,Count(result,Definition.Reward.TemplateId));
                Check.Equal(stamp,result.Items.Single(row=>row.InstanceId==item.InstanceId).Attributes.ExpiresAt!.Value);
            }
            Check.Equal(5u,Count(before,timed.TemplateId));
            return Task.CompletedTask;
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=fixedBefore;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=allBefore;
        }
    }
    private static Task Rules()
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Cinema",0,22,1,1,template.Stats,39,0,2000,240,5,0,template.SourceHash)
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
        var now=DateTimeOffset.UtcNow;var before=PlanningIdentities(Seed(account,empty,now));var request=Request(before);var catalog=new Catalog();
        Check.Throws<InvalidDataException>(()=>LocalRandomBoxRules.Plan(account,before,request,catalog,[4171,2520],now));
        Check.Equal(5u,Count(before,490708133));Check.Equal(5u,Count(before,490708134));Check.Equal(7u,Count(before,490708135));
        var plan=LocalRandomBoxRules.Plan(account,before,request,catalog,LocalServerActivities.Current,now);
        Check.Equal(3u,Count(plan.Assets,490708133));Check.Equal(3u,Count(plan.Assets,490708134));Check.Equal(9u,Count(plan.Assets,490708135));
        Check.Equal(before.Gold,plan.Assets.Gold);Check.Equal(before.Cera,plan.Assets.Cera);Check.Equal(2,plan.Debits.Length);
        foreach(var bad in new[]{request with {Count=0},request with {Count=101},request with {Count=6},request with {SourceTemplateId=490708134},
            request with {KeyTemplateId=490708135},request with {KeySlot=request.SourceSlot},request with {SourceSlot=120}})
            Check.Throws<InvalidDataException>(()=>LocalRandomBoxRules.Plan(account,before,bad,catalog,[2554],now));
        foreach(uint id in new uint[]{490708133,490708134})
        {
            var locked=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.Template.TemplateId==id?x with {Attributes=x.Attributes with {Locked=true}}:x));
            Check.Throws<InvalidDataException>(()=>LocalRandomBoxRules.Plan(account,locked,request,catalog,[2554],now));
        }
        // Leave source present after one debit; no slot is freed for a new reward.
        var withoutReward=LocalItemRules.WithItems(before,LocalItemRules.All(before).Where(x=>x.Template.TemplateId!=490708135));
        ushort last=LocalItemRules.BagLastSlot(Definition.Source,withoutReward);
        var grants=Enumerable.Range(0,last-65).Select(i=>LocalGiftBoxRules.Grant(Template((uint)(100000+i)),1,now)).ToImmutableArray();
        var filled=LocalAssetMutations.PlanChange(account,withoutReward,[],grants,new());
        ushort bagSlot=65;
        filled=PlanningIdentities(LocalItemRules.WithItems(filled,LocalItemRules.All(filled).Select(row=>row.Template.FirstBagSlot==65
            ?row with {Slot=bagSlot++}:row)));
        request=Request(filled);
        // Ordinary bag full is not full inventory: complete ordinary gifts can
        // still occupy the native shared quick slots 3..8.
        var quick=LocalRandomBoxRules.Plan(account,filled,request with {Count=1},catalog,[2554],now);
        Check.True(LocalItemRules.All(quick.Assets).Single(x=>x.Template.TemplateId==Definition.Reward.TemplateId).Slot is >=3 and <=8);
        filled=PlanningIdentities(LocalAssetMutations.PlanChange(account,filled,[],Enumerable.Range(0,6)
            .Select(i=>LocalGiftBoxRules.Grant(Template((uint)(200000+i)),1,now)).ToImmutableArray(),new()));
        Check.Throws<InvalidDataException>(()=>LocalRandomBoxRules.Plan(account,filled,request with {Count=1},catalog,[2554],now));
        return Task.CompletedTask;
    }
    private static async Task SpecialLobby()
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var special=LocalSpecialChannelRules.Find(81)!;
        var character=new LocalCharacter(1,0,"Cinema",0,110,1,1,template.Stats,39,0,2000,240,5,0,template.SourceHash)
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.Selected,[character],character);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
        var before=PlanningIdentities(Seed(account,empty,DateTimeOffset.UtcNow));
        var request=Request(before);
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(special.Town,special.LobbyArea,500,330,5))
            {SpecialChannelId=special.Id,SelectionGeneration=7,RelaxedClient110Admission=true};
        var store=new ChannelTownFeatureTestStore(before);
        var executor=new LocalRandomBoxExecutor(store,new Catalog(),new FoundationExecutor());

        // Ready special lobby waiting room (e.g. channel 81 Ispins) captures townScene and opens cleanly.
        var effect=await executor.ExecuteAsync(request,ChannelTownFeatureTestStore.Context(account,before,channel),default);
        Check.True(effect.Prepared is not null,"Special lobby random box must prepare through town-scene write");
        using(effect.Prepared)
        {
            Check.True(effect.Prepared!.Commit() is null);
            var outcome=(LocalRandomBoxOutcome)effect.Prepared.Success.Outcome!;
            Check.Equal(LocalRandomBoxStatus.Opened,outcome.Result);
            Check.Equal(1,store.Prepares);
            Check.True(store.LastTownScene is {Kind:LocalChannelKind.SpecialLobby,ChannelId:81});
            Check.Equal(3u,Count(outcome.Assets!,490708133));
            Check.Equal(3u,Count(outcome.Assets!,490708134));
            Check.Equal(9u,Count(outcome.Assets!,490708135));
        }

        // Unready special channel (not placed in lobby) must still be rejected without touching storage.
        var unready=await executor.ExecuteAsync(request,ChannelTownFeatureTestStore.Context(account,before,channel with {Ready=false}),default);
        Check.True(unready.Prepared is null);
        Check.Equal(LocalRandomBoxStatus.Rejected,((LocalRandomBoxOutcome)unready.Outcome!).Result);
        Check.Equal(1,store.Prepares);
    }
    private static async Task Storage()
    {
        await using var f=await Create();var before=f.Assets;var plan=LocalRandomBoxRules.Plan(f.Account,before,Request(before),new Catalog(),[2554],DateTimeOffset.UtcNow);
        using(var aborted=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_random_box BEFORE UPDATE ON local_item_assets FOR EACH ROW
            BEGIN IF NEW.count>OLD.count THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='random box merged reward rollback'; END IF; END
            """);
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);write.Commit();});
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await f.ExecuteMySqlAsync("DROP TRIGGER reject_random_box");
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var reward=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==490708135);var stale=f.Account;
        await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();var assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(3u,Count(assets,490708133));Check.Equal(3u,Count(assets,490708134));Check.Equal(9u,Count(assets,490708135));
        var restored=LocalItemRules.All(assets).Single(x=>x.InstanceId==reward.InstanceId);Check.True(LocalItemRules.Same(reward,restored));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await cold.ReadAssetsAsync(stale,default);});
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"Boot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>command is ObserveFrameCommand {Name:"RandomBoxBoot"}?ValueTask.FromResult(new CommandEffect("RandomBoxBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);}
    private static async Task Handler()
    {
        await using var f=await Create();
        await using(var owner=new GameSession(8,new Bootstrap(f,new LocalRandomBoxExecutor(f.AssetsStore,new Catalog(),new FoundationExecutor()))))
        {
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RandomBoxBoot"));
            var frames=new List<WirePacket>();var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            var request=Request(f.Assets);var handler=LocalRandomBoxModule.Routes().Single().Value;
            byte[] body=new PacketWriter().U8(0).U16(request.SourceSlot).U32(request.SourceTemplateId).U16(request.KeySlot).U32(request.KeyTemplateId).U16(request.Count).Bytes();
            WirePacket Packet()=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1122,10,body),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(Packet(),context,default);
            Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,1122),(0,13)}));
            Check.Equal((byte)1,frames[0].Body[0]);Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(frames[0].Body.AsSpan(17)));
            var saved=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal(9u,Count(saved,490708135));Check.Equal(3u,Count(saved,490708133));
            frames.Clear();await handler.HandleAsync(Packet(),context,default);Check.Bytes([0,0,0],frames[0].Body);Check.True(LocalItemRules.SameAssets(saved,await f.AssetsStore.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
        }
        await using var inactive=new GameSession(8,new Bootstrap(f,new LocalRandomBoxExecutor(f.AssetsStore,new Catalog(),new FoundationExecutor(),activities:[4171,2520])));
        await f.Reconnect(inactive.Id);await inactive.SubmitAsync(new ObserveFrameCommand("RandomBoxBoot"));
        string facts=await f.ReadFactsAsync();var rejected=await inactive.SubmitAsync(Request(f.Assets));
        Check.Equal(LocalRandomBoxStatus.Rejected,((LocalRandomBoxOutcome)rejected.Outcome!).Result);Check.Equal(facts,await f.ReadFactsAsync());
    }
    private const string SourceText="""
        [name]
        `Relic`
        [minimum level]
        1
        [usable job]
        `[all]`
        [/usable job]
        [attach type]
        `[account]`
        [stackable type]
        `[random upgradable legacy]` 1
        [action type]
        `[randombox]` 1
        [/action type]
        [RANDOMBOX]
        [int data]
        490708135 1 0 490708135 50000 1 0
        [/int data]
        [sealing removal item]
        2 490708134 1 490708133 1
        [/sealing removal item]
        [/RANDOMBOX]
        [action usable place]
        `[village]` `[seria room]`
        [/action usable place]
        [usable event]
        2554
        """;
    private static LocalPvfRandomBoxCatalog Synthetic(string source=SourceText,string? key=null,bool commerceRoots=false)
    {
        var texts=new Dictionary<string,string>{{"source",source},{"key",key??"[stackable type]\n`[material]` 1\n[minimum level]\n1\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n"},
            {"reward","[stackable type]\n`[lucky box]` 1\n[minimum level]\n1\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[action type]\n`[ancient hero lucky box]`\n[/action type]\n"}};
        var index=new Dictionary<long,string>{{490708133,"source"},{490708134,"key"},{490708135,"reward"}};
        if(commerceRoots)
        {
            texts["ordinary"]="[stackable type]\n`[material]` 0\n[stackable type]\n`[quest]` 0\n";
            foreach(int id in Enumerable.Range(1000,5000))index[id]="ordinary";
        }
        return new(new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>{{"stackable",index}}));
    }
    private static Task Resources()
    {
        var catalog=Synthetic();Check.True(catalog.Prepare([490708133])==1,catalog.Unavailable.GetValueOrDefault(490708133u,"Complete synthetic source not admitted"));Check.Equal(3,catalog.Templates.Count());
        Check.Equal((ushort)2554,catalog.FindRandomBox(490708133)!.UsableEvent);
        foreach(var text in new[]{SourceText.Replace("50000 1 0","50000 1 0 490708136 1 1 0"),
            SourceText.Replace("2 490708134 1","2 490708134 2"),SourceText.Replace("2554","-1"),SourceText+"\n[unknown future effect]\n1\n"})
        {var bad=Synthetic(text);Check.Equal(0,bad.Prepare([490708133]));Check.True(bad.Unavailable.ContainsKey(490708133));}
        var wrongKey=Synthetic(key:"[stackable type]\n`[material]` 0\n");Check.Equal(0,wrongKey.Prepare([490708133]));
        var mixed=Synthetic(commerceRoots:true);
        Check.Equal(1,mixed.Prepare(Enumerable.Range(1000,5000).Select(id=>(uint)id).Append(490708133u)));
        Check.Equal(3,mixed.Templates.Count());Check.Equal(0,mixed.Unavailable.Count);
        var duplicate=Synthetic(SourceText+"\n[stackable type]\n`[material]` 0\n");
        Check.Equal(0,duplicate.Prepare([490708133]));Check.True(duplicate.Unavailable.ContainsKey(490708133));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPvfRandomBoxCatalog(provider);Check.Equal(1,catalog.Prepare([490708133]));
        var row=catalog.FindRandomBox(490708133)!;Check.Equal(490708134u,row.Key.TemplateId);Check.Equal(490708135u,row.Reward.TemplateId);
        Check.Equal((ushort)2554,row.UsableEvent);Check.True(LocalServerActivities.Current.Contains(row.UsableEvent));Check.Equal((ushort)121,row.Key.FirstBagSlot);
        Check.Equal("1E8E3D90F677129B50F898EDB32B5724CC1A5A950C46734876C7939B9CCDFFE5",row.Source.ResourceHash);
        return Task.CompletedTask;
    }
}
