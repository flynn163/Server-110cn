using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CargoStageGiftTests
{
    private sealed class Catalog(uint id=LocalCargoStageGiftRules.SourceId):ILocalCargoStageGiftCatalog
    {
        public LocalItemTemplate? Source {get;}=new(id,LocalItemKind.Stackable,65,120,
            ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint f,LocalTownPoint t,byte l)=>false;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Cargo104 exact booster wire and stage qualification without fake item",Rules);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Cargo104 MySQL atomic debit proof rollback and cold reconnect",Storage);
        yield return("Cargo104 actual C160 handler commit send failure and immediate replay",()=>Handler());
        yield return("Cargo104 quick-slot source C160 handler commit and replay",()=>Handler(8));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual100 cargo104 complete source expiration and fixed service resource",Actual);
        yield return("Actual110 cargo104 admits its pinned ticket and preserves its expiration policy",ActualClient110);
    }
    private static LocalCashPackageOpenCommand Request(LocalAssetsSnapshot a)=>new(160,
        LocalItemRules.All(a).Single(x=>x.Template.TemplateId==LocalCargoStageGiftRules.SourceId).Slot){RequestOpcode=160,RandomRequest=true};
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var c=new Catalog();var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            // Seed the isolated role's 8-slot starting cargo before granting its coupon.
            await using(var db=await f.OpenMySqlAsync())
            using(var update=db.CreateCommand())
            {
                update.CommandText="UPDATE local_entry_characters SET personal_capacity_100=8 WHERE id=@id";
                update.Parameters.AddWithValue("@id",f.Account.Selected!.Id);
                Check.Equal(1,await update.ExecuteNonQueryAsync());
            }
            f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
            Check.Equal((ushort)8,f.Assets.PersonalCargoCapacity);
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(c.Source!,2,DateTimeOffset.UtcNow));
            using(var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
            return(f,c);
        }
        catch { await f.DisposeAsync();throw; }
    }
    private static Task Rules()
    {
        var c=new Catalog();var time=DateTimeOffset.UtcNow;long now=time.ToUnixTimeSeconds();
        var (account,empty)=AvatarServiceTestSeed.Empty();
        empty=empty with {PersonalCargoCapacity=8,Coin=LocalEntryRules.InitialRevivalCoins};
        var planned=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(c.Source!,2,time));
        var assets=LocalItemRules.WithItems(planned,planned.Items.Select(item=>item with {InstanceId=Guid.NewGuid()}));
        var request=Request(assets);
        var silver=new Catalog(LocalCargoStageGiftRules.RefinedSilverSourceId);
        var silverAssets=LocalItemRules.WithItems(assets,assets.Items.Select(x=>x with {Template=silver.Source!}));
        foreach(ushort capacity in new ushort[]{8,24,40})
        {
            var before=silverAssets with {PersonalCargoCapacity=capacity};
            var plan=LocalCargoStageGiftRules.Plan(account,before,request,silver,now);
            Check.Equal((ushort)56,plan.Assets.PersonalCargoCapacity);
            Check.Equal(1u,LocalItemRules.All(plan.Assets).Single().Count);
            Check.Equal(before.ExtendedPersonalCargoCapacity,plan.Assets.ExtendedPersonalCargoCapacity);
            LocalCargoStageGiftRules.ValidatePlan(account,before,plan);
            Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.ValidatePlan(account,before,
                plan with {Assets=plan.Assets with {PersonalCargoCapacity=104}}));
        }
        foreach(ushort cap in new ushort[]{9,56,72,104,264})
            Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(account,silverAssets with {PersonalCargoCapacity=cap},request,silver,now));
        var body=LocalCommercePackets.CargoStageGiftOpened(request.Slot);
        Check.Equal(18,body.Length);var r=new PacketReader(body);Check.Equal((byte)1,r.U8());Check.Equal((byte)0,r.U8());
        Check.Equal(LocalCargoStageGiftRules.SourceId,r.U32());Check.Equal(request.Slot,r.U16());Check.Equal(1u,r.U32());Check.Equal(0u,r.U32());Check.Equal((ushort)0,r.U16());r.End();
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.SelectionBoxOpened(LocalCargoStageGiftRules.SourceId,request.Slot,[]));
        var native=LocalCommercePackets.ReadGiftBoxUse(new PacketWriter().U16(request.Slot).U32(1).Bytes());Check.True(native.Random);
        foreach(ushort capacity in new ushort[]{8,24,40,56,72,88})
        {
            var before=assets with {PersonalCargoCapacity=capacity};var p=LocalCargoStageGiftRules.Plan(account,before,request,c,now);
            Check.Equal((ushort)104,p.Assets.PersonalCargoCapacity);Check.Equal(1u,LocalItemRules.All(p.Assets).Single(x=>x.Template.TemplateId==LocalCargoStageGiftRules.SourceId).Count);
            Check.True(!LocalItemRules.All(p.Assets).Any(x=>x.Template.TemplateId==LocalCargoStageGiftRules.ServiceId));
            LocalCargoStageGiftRules.ValidatePlan(account,before,p);
        }
        foreach(ushort cap in new ushort[]{0,9,104,120,264})
            Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(account,assets with {PersonalCargoCapacity=cap},request,c,now));
        Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(account,assets,request with {RandomRequest=false},c,now));
        Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(account,assets,request with {RequestOpcode=510},c,now));
        var source=LocalItemRules.All(assets).Single(x=>x.Slot==request.Slot);
        for(ushort slot=3;slot<=8;slot++)
        {
            var before=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(x=>x.InstanceId==source.InstanceId?x with {Slot=slot}:x));
            var p=LocalCargoStageGiftRules.Plan(account,before,request with {Slot=slot},c,now);
            Check.Equal((ushort)104,p.Assets.PersonalCargoCapacity);
            var remaining=LocalItemRules.All(p.Assets).Single(x=>x.InstanceId==source.InstanceId);
            Check.Equal(slot,remaining.Slot);Check.Equal(1u,remaining.Count);
            LocalCargoStageGiftRules.ValidatePlan(account,before,p);
        }
        for(ushort slot=9;slot<=64;slot++)
            Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(account,assets,request with {Slot=slot},c,now));
        foreach(var attribute in new[]{source.Attributes with {Locked=true},source.Attributes with {ExpiresAt=now}})
        {
            var changed=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(x=>x.InstanceId==source.InstanceId?x with {Attributes=attribute}:x));
            Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(account,changed,request,c,now));
        }
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();await using var cleanup=f;var store=f.AssetsStore;
        var before=f.Assets;var p=LocalCargoStageGiftRules.Plan(f.Account,before,Request(before),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        string facts=await f.ReadFactsAsync();
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await store.PrepareGameplayChangeAsync(f.Account,before,p.Character,p.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await store.PrepareCargoStageGiftAsync(f.Account,before,p with {Assets=p.Assets with {PersonalCargoCapacity=120}},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await store.PrepareCargoStageGiftAsync(f.Account,before,p with {Assets=before with {PersonalCargoCapacity=104}},default);});
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_cargo_stage BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='cargo stage rollback'");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {
                try { using var w=await store.PrepareCargoStageGiftAsync(f.Account,before,p,default);w.Commit(); }
                catch(LocalEntryPersistenceException error)
                {
                    Check.True(error.InnerException is MySqlException {Number:1644} fault&&fault.Message=="cargo stage rollback");
                    throw;
                }
            });
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_cargo_stage");}
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(f.Account,default)));
        using(var w=await store.PrepareCargoStageGiftAsync(f.Account,before,p,default)){w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
        var saved=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal((ushort)104,saved.PersonalCargoCapacity);
        Check.True(LocalItemRules.Same(before.Items.Single() with {Count=1},saved.Items.Single()));
        Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(f.Account,f.Assets,Request(f.Assets),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"CargoStageBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets,new LocalChannelState(LocalChannelKind.Town)];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)=>c is ObserveFrameCommand {Name:"CargoStageBoot"}
        ?ValueTask.FromResult(new CommandEffect("CargoStageBoot",new Boot(f))):inner.ExecuteAsync(c,context,token);}
    private static async Task Handler(ushort? quickSlot=null)
    {
        var(f,c)=await Create();await using var cleanup=f;
        if(quickSlot is {} quick)
        {
            var source=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==LocalCargoStageGiftRules.SourceId);
            var move=new LocalAssetMove(9,0,quick,0,0,0,source.Slot,source.Template.TemplateId,0,uint.MaxValue,0,0);
            var moved=LocalAssetsRules.Plan(f.Account,f.Assets,move).Next;
            using var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,moved,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalCargoStageGiftExecutor(f.AssetsStore,c,new Towns(),new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CargoStageBoot"));
        var req=Request(f.Assets);var handler=LocalCommerceModule.Routes().Single(x=>x.Key.Opcode==160).Value;
        if(quickSlot is ushort slot)Check.Equal(slot,req.Slot);
        bool fail=true;var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("send failed");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,160,160,new PacketWriter().U16(req.Slot).U32(1).Bytes()),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal((ushort)104,committed.PersonalCargoCapacity);
        var cold=await f.ColdMySqlStoreAsync();
        var saved=await cold.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.True(LocalItemRules.SameAssets(committed,saved));Check.Equal(committed.Revision,saved.Revision);
        string facts=await f.ReadFactsAsync();
        fail=false;await handler.HandleAsync(packet,context,default);Check.Equal(3,frames.Count);
        Check.Equal((ushort)160,frames[0].Opcode);Check.Equal(18,frames[0].Body.Length);Check.Equal((ushort)13,frames[1].Opcode);Check.Equal((ushort)13,frames[2].Opcode);
        Check.Equal(1u,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single(x=>x.Template.TemplateId==LocalCargoStageGiftRules.SourceId).Count);
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
    }
    private static Task ActualClient110()
    {
        const string pvfPath=@"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath=@"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if(!File.Exists(pvfPath)||!File.Exists(profilePath))
            return Task.CompletedTask;
        using var provider=new PvfResourceProvider(pvfPath,profilePath,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalPvfCargoStageGiftCatalog(provider);
        catalog.Prepare();
        var ticket=catalog.Source!;
        Check.Equal(LocalCargoStageGiftRules.SourceId,ticket.TemplateId);
        Check.Equal(LocalPvfCargoStageGiftCatalog.Client110SourceHash,ticket.ResourceHash);
        string source=provider.ReadText("stackable/cash/chn_490709682.stk",1024*1024);
        long expiry=new DateTimeOffset(2021,10,14,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        Check.Equal(LocalFixedExpirationPolicy.DisableFixedExpirations?(long?)null:expiry,ticket.ResourceExpiration);
        Check.Throws<InvalidDataException>(()=>LocalPvfCargoStageGiftCatalog.Parse(source,ticket.ResourceHash));
        return Task.CompletedTask;
    }

    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPvfCargoStageGiftCatalog(provider);catalog.Prepare();Check.True(catalog.Source is not null);
        Check.Equal(LocalCargoStageGiftRules.SourceId,catalog.Source!.TemplateId);Check.True(catalog.Source.ResourceExpiration>0);
        Check.Equal((ushort)65,catalog.Source.FirstBagSlot);Check.Equal((ushort)120,catalog.Source.LastBagSlot);return Task.CompletedTask;
    }
}
