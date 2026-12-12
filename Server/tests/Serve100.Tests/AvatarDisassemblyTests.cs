using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static class AvatarDisassemblyTests
{
    private sealed class Catalog:ILocalAvatarDisassemblyCatalog
    {
        public LocalAvatarDisassemblyDefinition Definition;
        public Catalog(ushort part=1)
        {
            var leaf=new LocalItemTemplate(201,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('B',64)){PvfGiftItem=true};
            Definition=new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,part,100),120,ImmutableDictionary<uint,int>.Empty,
                [new(10,180,[1000])],ImmutableDictionary<uint,LocalAvatarDisassemblyNode>.Empty.Add(201,new(leaf,[])).Add(1000,
                    new(null,[new(3,[new(1,new(201,1,leaf))])])));
        }
        public LocalAvatarDisassemblyDefinition? Get(uint id)=>id==100?Definition:null;
    }
    private static LocalAvatarDisassemblyCommand Request()=>new(202,0,100);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Avatar disassembly independent C202 ACK vectors and every avatar part",Rules);
        yield return("110CN PVF disassembly accepts repeated matching grades and ignores gift-only option tables",Client110AvatarResources);
    }
    private static Task Client110AvatarResources()
    {
        string? pvf = Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        string? profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if (!File.Exists(pvf) || !File.Exists(profile)) return Task.CompletedTask;
        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new LocalAvatarDisassemblyCatalog(provider, new LocalPlayerMailPolicy(provider, new LocalPvfItemTemplates(provider)));
        foreach (uint id in new uint[] { 405600035, 108502046, 52757 })
        {
            catalog.Prepare(0, id, []);
            Check.Equal(20, catalog.Get(id)!.Points);
        }
        Check.Throws<InvalidDataException>(() => catalog.Prepare(0, 404510118, []));
        Check.Throws<InvalidDataException>(() => catalog.Prepare(0, 106580486, []));
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Disassembly emblem projection covers slots345 through360 and cold login without deleting rewards",EmblemProjection);
        yield return("Avatar disassembly atomic removal rewards rollback forgery and cold recovery",Storage);
        yield return("Avatar disassembly real TCP result absolute counts authoritative bags and replay",()=>Tcp(false));
        yield return("Avatar disassembly real TCP high emblem slot345 preserves committed rewards and the connection",()=>Tcp(true));
        yield return("110CN avatar disassembly replay refreshes both bags without another grant",Client110Replay);
        yield return("Avatar disassembly unknown COMMIT retires owner and retains actual facts",Unknown);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual avatar disassembly CHN grade points tier boosters and emblem leaves",Actual);}
    private static LocalGameplayProfile GrantAvatar(LocalGameplayProfile profile,Catalog catalog)
    {
        var product=new LocalAvatarBoxProduct(catalog.Definition.Template,ImmutableDictionary<byte,ushort>.Empty.Add(0,ushort.MaxValue));
        return LocalSpecialAssetsRules.PlanGrant(profile,[LocalGiftSpecialRewards.Avatar(product,0,DateTimeOffset.UtcNow,1234567)]);
    }
    private static async Task<(QuestCinematicTests.Fixture,Catalog)> Create()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();var c=new Catalog();
        try
        {
            var selected=f.Account.Selected!;
            await f.Save(selected with {Gameplay=GrantAvatar(selected.Gameplay,c)});
            return(f,c);
        }
        catch { await f.DisposeAsync();throw; }
    }
    private static LocalAvatarDisassemblyPlan Plan(QuestCinematicTests.Fixture f,Catalog c)=>LocalAvatarDisassemblyRules.Plan(f.Account,f.Assets,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),123);
    private static Task Rules()
    {
        var dto=LocalAvatarDisassemblyPackets.Read(Convert.FromHexString("18009FC91900"));Check.Equal((ushort)24,dto.Slot);Check.Equal(1690015u,dto.Template);
        Check.Bytes(Convert.FromHexString("01180001004100C900000003000000"),LocalAvatarDisassemblyPackets.Accepted(24,[(65,201,3)]));
        Check.Bytes([0,0,0],LocalAvatarDisassemblyPackets.Rejected());
        foreach(var b in new[]{new byte[5],new byte[7],Convert.FromHexString("E00101000000"),new byte[6]})Check.Throws<ProtocolException>(()=>LocalAvatarDisassemblyPackets.Read(b));
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var profile=new LocalGameplayProfile([],new(0,13,0,0,156,156,0,100,80),
            LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3156,1)},true);
        for(ushort part=0;part<12;part++)
        {
            var c=new Catalog(part);
            var avatar=GrantAvatar(profile,c).MaterializeSpecialAssets(Guid.NewGuid,()=>throw new InvalidOperationException("Unexpected pet grant."));
            var selected=new LocalCharacter(1,0,"Cinema",0,22,1,3,template.Stats,39,0,2000,240,5,0,template.SourceHash){Gameplay=avatar};
            var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[selected],selected);
            var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,selected.Id,selected.Revision,[]){Coin=LocalEntryRules.InitialRevivalCoins};
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            LocalAvatarDisassemblyPlan PlanRule(LocalAccountSnapshot a)=>LocalAvatarDisassemblyRules.Plan(a,assets,Request(),c,now,123);
            var plan=PlanRule(account);Check.Equal(0,plan.Character.Gameplay.SpecialAssets.Items.Length);Check.Equal(3u,plan.Assets.Items.Single().Count);
            LocalAvatarDisassemblyRules.ValidatePlan(account,assets,plan);
            if(part==0)
            {
                var filler=c.Definition.Nodes[201].Leaf! with {TemplateId=202};
                // Upstream acquisition also has six ordinary quick positions before the bag.
                int count=6+LocalItemRules.BagLastSlot(filler,assets)-filler.FirstBagSlot+1;
                var filled=LocalAssetsRules.PlanGrant(account,assets,LocalGiftBoxRules.Grant(filler,checked((uint)count*filler.StackLimit),DateTimeOffset.UtcNow));
                var full=LocalItemRules.WithItems(filled,LocalItemRules.All(filled).Select(row=>row with {InstanceId=Guid.NewGuid()}));
                LocalAssetsRules.Validate(full,account);
                Check.Throws<InvalidDataException>(()=>LocalAvatarDisassemblyRules.Plan(account,full,Request(),c,now,123));
                Check.Equal(1,account.Selected!.Gameplay.SpecialAssets.Items.Length);
            }
            var item=selected.Gameplay.SpecialAssets.Items.Single();
            foreach(var altered in new[]{item with {Attributes=item.Attributes with {Locked=true}},item with {Attributes=item.Attributes with {ExpiresAt=1}},item with {Location=2},item with {Template=item.Template with {ResourceHash=new('C',64)}}})
            {
                var invalid=account with {Selected=selected with {Gameplay=avatar with {SpecialAssets=avatar.SpecialAssets with {Items=[altered]}}}};
                Check.Throws<InvalidDataException>(()=>PlanRule(invalid));
            }
            Check.Throws<InvalidDataException>(()=>LocalAvatarDisassemblyRules.Plan(account,assets,Request() with {Template=101},c,1,1));
        }
        return Task.CompletedTask;
    }
    private static async Task EmblemProjection()
    {
        foreach(uint id in new uint[]{2550008,2550037,490706383})foreach(ushort slot in new ushort[]{345,346,347,360})
        {
            var(f,c)=await Create();await using var cleanup=f;
            var template=c.Definition.Nodes[201].Leaf! with {TemplateId=id,FirstBagSlot=289,LastBagSlot=360,PvfGiftItem=true};
            Check.True(LocalEmblemRules.IsEmblem(template));
            var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow);
            var planned=LocalAssetsRules.PlanGrant(f.Account,f.Assets,grant);
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,planned,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            // Move this valid saved emblem into the high native page, using a real inventory move transaction.
            var item=f.Assets.Items.Single();
            var moved=LocalItemRules.WithItems(f.Assets,[item with {Slot=slot}]);
            using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,moved,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
            var saved=(await cold.ReadAssetsAsync(f.Account,default)).Items.Single();
            Check.Equal(slot,saved.Slot);Check.Equal(id,saved.Template.TemplateId);
            Check.True(LocalItemRules.Same(item with {Slot=slot},saved));
            var view=LocalAssetsModule.ItemView(saved);Check.True(view.Emblem);
            var bag=LocalAssetsModule.BagPacket(f.Assets);Check.Equal(464,bag.Length);
            var update=LocalAssetsPackets.OrdinaryBagUpdate(null,[view]);Check.Equal(156,update.Length);
            Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBag(0,0,[view with {Emblem=false}]));
            Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBag(0,0,[view with {Equipment=true}]));
        }
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();await using var cleanup=f;var plan=Plan(f,c);string facts=await f.ReadFactsAsync();
        var store=f.AssetsStore;
        using(await store.PrepareAvatarDisassemblyAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(f.Assets,await store.ReadAssetsAsync(f.Account,default)));
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_disassembly BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback disassembly'");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {
                try { using var ignored=await store.PrepareAvatarDisassemblyAsync(f.Account,f.Assets,plan,default); }
                catch(LocalEntryPersistenceException error)
                {
                    Check.True(error.InnerException is MySqlException {Number:1644} fault&&fault.Message=="rollback disassembly");
                    throw;
                }
            });
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_disassembly");}
        Check.Equal(facts,await f.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(f.Assets,await store.ReadAssetsAsync(f.Account,default)));
        var forged=plan with {Character=f.Account.Selected!};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await store.PrepareAvatarDisassemblyAsync(f.Account,f.Assets,forged,default);});
        using(var write=await store.PrepareAvatarDisassemblyAsync(f.Account,f.Assets,plan,default)){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(0,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);Check.Equal(3u,f.Assets.Items.Single().Count);
        var reward=f.Assets.Items.Single();
        await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
        var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(0,saved.Selected!.Gameplay.SpecialAssets.Items.Length);
        Check.True(LocalItemRules.Same(reward,(await cold.ReadAssetsAsync(saved,default)).Items.Single()));
        Check.Throws<InvalidDataException>(()=>Plan(f,c));
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"DisassemblyBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)=>c is ObserveFrameCommand {Name:"DisassemblyBoot"}
        ?ValueTask.FromResult(new CommandEffect("DisassemblyBoot",new Boot(f))):inner.ExecuteAsync(c,context,token);}
    private static async Task Tcp(bool highEmblem)
    {
        var(f,c)=await Create();await using var cleanup=f;using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var leaf=c.Definition.Nodes[201].Leaf!;
        if(highEmblem)
        {
            leaf=leaf with {TemplateId=2550037,FirstBagSlot=289,LastBagSlot=360};
            c.Definition=c.Definition with {Nodes=ImmutableDictionary<uint,LocalAvatarDisassemblyNode>.Empty
                .Add(leaf.TemplateId,new(leaf,[])).Add(1000,new(null,[new(3,[new(1,new(leaf.TemplateId,1,leaf))])]))};
        }
        // Fill the first56 native emblem slots. The partial stack in345 is
        // then updated by a real C202 transaction, rather than a forged view.
        var initial=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(leaf,highEmblem?56007u:7u,DateTimeOffset.UtcNow));
        using(var saved=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,initial,default)){saved.Commit();f.Account=saved.ProposedAccount;f.Assets=saved.ProposedAssets;}
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDisassemblyExecutor(f.AssetsStore,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DisassemblyBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalAvatarDisassemblyModule.Routes((_,_,_)=>{})),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,202,Convert.FromHexString("000064000000"),202);
        Check.Bytes(Convert.FromHexString(highEmblem?"0100000100590115E926000A000000":"01000001000300C90000000A000000"),
            (await LocalEntryTests.ReadExpected(socket,1,202,202)).Body);
        var bag=await LocalEntryTests.ReadExpected(socket,0,13,202);
        Check.Equal(highEmblem?9032:464,bag.Body.Length);
        if(highEmblem)Check.Bytes(Convert.FromHexString("590115E926000A000000"),bag.Body.AsSpan(bag.Body.Length-153,10).ToArray());
        await LocalEntryTests.ReadExpected(socket,0,13,202);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        await LocalEntryTests.Send(socket,202,Convert.FromHexString("000064000000"),202);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,202,202)).Body);
        var reward=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(x=>x.Count<1000);
        Check.Equal(10u,reward.Count);Check.Equal(highEmblem?(ushort)345:(ushort)3,reward.Slot);
        Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        var cold=await f.ColdMySqlStoreAsync();
        Check.True(LocalItemRules.SameAssets(committed,await cold.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
    }
    private static async Task Client110Replay()
    {
        var (fixture, catalog) = await Create();
        await using var cleanup = fixture;
        await using var owner = new GameSession(8, new Bootstrap(fixture,
            new LocalAvatarDisassemblyExecutor(fixture.AssetsStore, catalog, new FoundationExecutor())));
        await fixture.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("DisassemblyBoot"));

        int preparations = 0;
        var handler = Client110ConsumablesModule.BuildCommandHandlers(
            prepareAvatarDisassembly: (_, _, _) => preparations++)[202];
        var frames = new List<WirePacket>();
        var context = new RouteContext(owner, (bytes, _) =>
        {
            frames.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        byte[] body = Convert.FromHexString("000064000000");
        var request = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 202, 202, false, body, body);

        var result = await handler.HandleAsync(request, context, default);
        Check.Equal("Client110AvatarDisassemblyUsed", result.Outcome);
        // A successful ACK removes the costume. Only the granted item needs a delta.
        // Replaying that ACK could reward twice, so a replay uses absolute bags.
        Check.True(frames.Select(frame => (frame.Class, frame.Opcode))
            .SequenceEqual(new (byte, ushort)[] { (1, 202), (0, 14) }));
        Check.Equal((byte)1, frames[0].Body[0]);
        var committed = owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        var account = owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(0, account.Selected!.Gameplay.SpecialAssets.Items.Length);
        Check.Equal(3u, committed.Items.Single().Count);
        Check.Bytes(Client110AssetsPackets.OrdinaryBagDelta(0, [LocalAssetsModule.ItemView(committed.Items.Single())], []),
            frames[1].Body);

        frames.Clear();
        result = await handler.HandleAsync(request, context, default);
        Check.Equal("Client110AvatarDisassemblyReplay", result.Outcome);
        Check.Equal(3, frames.Count);
        Check.Bytes([0, 19, 0], frames[0].Body);
        Check.True(frames.Skip(1).All(frame => frame is { Class: 0, Opcode: 13 }));
        Check.Bytes(Client110FestivalItemsModule.OrdinaryBagPacket188(committed), frames[1].Body);
        Check.Bytes(Client110FestivalItemsModule.AvatarBagPacket188(account.Selected!), frames[2].Body);
        Check.Equal(1, preparations);

        frames.Clear();
        result = await handler.HandleAsync(request with { Sequence = 203 }, context, default);
        Check.Equal("Client110AvatarDisassemblyRejected", result.Outcome);
        Check.Equal(1, frames.Count);
        Check.Bytes([0, 19, 0], frames[0].Body);
        Check.True(LocalItemRules.SameAssets(committed, owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        var cold = await fixture.ColdMySqlStoreAsync();
        Check.True(LocalItemRules.SameAssets(committed, await cold.ReadAssetsAsync(account, default)));
    }

    private static async Task Unknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();await using var cleanup=f;var store=new PotionTests.FaultStore(f.AssetsStore){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDisassemblyExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DisassemblyBoot"));
            var avatar=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();var before=f.Assets;
            Exception? observed=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!owner.Snapshot.Active);
            Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
            var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
            var assets=await cold.ReadAssetsAsync(saved,default);
            bool after=fault==PotionTests.Fault.After;
            Check.Equal(after?0:1,saved.Selected!.Gameplay.SpecialAssets.Items.Length);
            Check.Equal(after?3L:0L,assets.Items.Sum(x=>(long)x.Count));
            if(!after)Check.True(LocalSpecialAssetsRules.Same(avatar,saved.Selected.Gameplay.SpecialAssets.Items.Single()));
        }
    }
    private static Task Actual()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var carrying=new LocalPlayerMailPolicy(pvf,new LocalPvfItemTemplates(pvf));var catalog=new LocalAvatarDisassemblyCatalog(pvf,carrying);
        catalog.Prepare(5,1690015,[]);var d=catalog.Get(1690015)!;Check.Equal(120,d.Points);Check.Equal(6,d.Tiers.Length);
        Check.True(d.Tiers.Single(x=>x.Minimum==120).Boosters.SequenceEqual(new uint[]{490701275,490706412,490701277}));
        Check.True(d.Nodes.Values.Where(x=>x.Leaf is not null).All(x=>x.Leaf!.Kind==LocalItemKind.Stackable));
        foreach(uint id in d.Nodes.Keys.Where(x=>d.Nodes[x].Leaf is not null))Check.True(carrying.ItemWeight(id)>=0);
        foreach(var (id,slot) in new (uint,ushort)[]{(42700,9),(401580062,8),(401600042,10)})
        {catalog.Prepare(0,id,[]);Check.Equal(slot,catalog.Get(id)!.Template.WornSlot);Check.Equal(20,catalog.Get(id)!.Points);}
        return Task.CompletedTask;
    }
}
