using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Infrastructure.Storage;
using Serve100.Host;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;

namespace Serve100.Tests;

internal static class LocalGuildCargoTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B92 cargo rejects whole deposit from an unopened bag slot",()=>Deposit(153,0,false));
        yield return("110CN B92 cargo rejects merging a split from an unopened bag slot",()=>Deposit(153,0,true));
        yield return("110CN B92 cargo rechecks actual source capacity before the write",()=>Deposit(153,0,false,true));
        yield return("110CN B92 cargo expanded slot can merge without replacing either UID",()=>Deposit(153,8,true));
        yield return("110CN B92 cargo quick slot deposit and warehouse withdrawal preserve the item",()=>Deposit(3,0,false));
        yield return("Guild cargo native exact requests and independent153 byte snapshots",Wire);
        yield return("Guild cargo conserves complete identities across push pop split and swap",Rules);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Guild cargo MySQL atomic full stack split rollback stale snapshot and cold read",Persistence);
        yield return("Guild cargo exact v1 migration preserves the legacy account balance",Schema);
        yield return("Guild cargo real TCP query push pop commit and complete153 projection",Tcp);
    }
    private static Task Wire()
    {
        Check.Equal((ushort)261,LocalGuildCargoPackets.Read(261,[]).Opcode);
        var push=LocalGuildCargoPackets.Read(247,Convert.FromHexString("000900D2040000030000000100"));
        Check.Equal((ushort)9,push.SourceSlot);Check.Equal(1234U,push.TemplateId);Check.Equal(3U,push.Count);Check.Equal((ushort)1,push.DestinationSlot);
        var pop=LocalGuildCargoPackets.Read(248,Convert.FromHexString("0100D20400000300000000"));
        Check.Equal((ushort)1,pop.SourceSlot);Check.Equal((byte)0,pop.List);
        var swap=LocalGuildCargoPackets.Read(249,Convert.FromHexString("0100D2040000020000000000"));
        Check.Equal((ushort)2,swap.DestinationSlot);Check.Equal(0U,swap.DestinationTemplateId);
        foreach(ushort opcode in new ushort[]{247,248,249,261})
            Check.Throws<ProtocolException>(()=>LocalGuildCargoPackets.Read(opcode,[0]));
        Check.Throws<ProtocolException>(()=>LocalGuildCargoPackets.Read(247,new byte[14]));
        var raw=new byte[119];raw[40]=123;
        var body=LocalGuildCargoPackets.Snapshot(8,[new(1,1234,3,0,raw)],true);
        var r=new PacketReader(body);Check.Equal((byte)1,r.U8());Check.Equal(8U,r.U32());Check.Equal((ushort)1,r.U16());
        var core=r.Raw(153);Check.Equal((byte)123,core[40]);Check.True(core[119..].IndexOfAnyExcept((byte)0)<0);r.End();
        Check.Bytes(Convert.FromHexString("01000900030000000100"),LocalGuildCargoPackets.PushAccepted(push));
        Check.Bytes(Convert.FromHexString("01010000090003000000"),LocalGuildCargoPackets.PopAccepted(pop,9));
        return Task.CompletedTask;
    }
    private static Task Deposit(ushort slot,ushort expansion,bool merge,bool recheck=false)
    {
        var source=LocalPlayerTradeTests.Item(10,slot);
        var member=LocalPlayerTradeTests.Participant(1,"member",0,source);
        var selected=member.Account.Selected!;
        var character=selected with {Gameplay=selected.Gameplay with {Initialized=true,
            Progression=selected.Gameplay.Progression with {Hp=1000},Guild=new LocalGuildMembership(7,"Alpha",1,1)}};
        var account=member.Account with {Characters=[character],Selected=character};
        var before=member.Assets! with {BagExpansion=expansion};
        var existing=LocalPlayerTradeTests.Item(5,1);
        var cargo=new LocalGuildCargoSnapshot(7,2,8,merge?[existing]:[]);
        var policy=new Policy(source.Template.ResourceHash);
        var request=new LocalGuildCargoCommand(247,0,slot,110,merge?3u:10u,1);
        LocalAssetsRules.Validate(before,account);
        LocalGuildCargoRules.RequireMember(account,cargo.GuildId);
        if(recheck)
        {
            var expanded=LocalGuildCargoRules.Plan(account,before with {BagExpansion=8},cargo,request,policy);
            var stale=expanded with {Assets=expanded.Assets with {BagExpansion=0}};
            Check.Throws<InvalidDataException>(()=>LocalGuildCargoRules.ValidatePlan(account,before,cargo,stale,policy));
        }
        else if(expansion==0&&slot==153)
        {
            Check.Throws<InvalidDataException>(()=>LocalGuildCargoRules.Plan(account,before,cargo,request,policy));
            Check.Equal(2L,cargo.Revision);
            Check.True(LocalItemRules.Same(source,before.Items.Single()));
            if(merge)Check.True(LocalItemRules.Same(existing,cargo.Items.Single()));
        }
        else
        {
            var pushed=LocalGuildCargoRules.Plan(account,before,cargo,request,policy);
            LocalGuildCargoRules.ValidatePlan(account,before,cargo,pushed,policy);
            Check.Equal(3L,pushed.Cargo.Revision);
            if(merge)
            {
                Check.True(LocalItemRules.Same(existing with {Count=8},pushed.Cargo.Items.Single()));
                Check.True(LocalItemRules.Same(source with {Count=7},pushed.Assets.Items.Single()));
            }
            else
            {
                Check.True(pushed.Assets.Items.IsEmpty);
                Check.Equal(source.InstanceId,pushed.Cargo.Items.Single().InstanceId);
                var pop=LocalGuildCargoRules.Plan(account,pushed.Assets,pushed.Cargo,new(248,0,1,110,10),policy);
                Check.True(pop.Cargo.Items.IsEmpty);
                Check.True(LocalItemRules.Same(source with {Slot=121},pop.Assets.Items.Single()));
            }
        }
        return Task.CompletedTask;
    }
    private static async Task Rules()
    {
        await using var f=await QuestCinematicTests.Fixture.Create("guild-cargo-rules");
        var guild=new LocalGuildMembership(7,"Alpha",1,1);
        var character=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Guild=guild}};
        var account=f.Account with {Selected=character,Characters=f.Account.Characters.Select(c=>c.Id==character.Id?character:c).ToImmutableArray()};
        var cargo=new LocalGuildCargoSnapshot(7,0,8,[]);
        var source=Source;
        var assets=f.Assets with{Items=f.Assets.Items.Add(source)};
        var policy=new Policy(source.Template.ResourceHash);
        var command=new LocalGuildCargoCommand(247,0,source.Slot,source.Template.TemplateId,source.Count,1);
        var push=LocalGuildCargoRules.Plan(account,assets,cargo,command,policy);
        Check.Equal(source.InstanceId,push.Cargo.Items.Single().InstanceId);
        Check.Equal(0,LocalItemRules.All(push.Assets).Count(r=>r.InstanceId==source.InstanceId));
        var pop=LocalGuildCargoRules.Plan(account,push.Assets,push.Cargo,new(248,0,1,source.Template.TemplateId,source.Count),policy);
        var restored=LocalItemRules.All(pop.Assets).Single(r=>r.InstanceId==source.InstanceId);
        Check.True(LocalItemRules.Same(source,restored));Check.Equal(0,pop.Cargo.Items.Length);
        Check.Throws<InvalidDataException>(()=>LocalGuildCargoRules.Plan(account,assets,cargo,command with{Count=0},policy));
        Check.Throws<InvalidDataException>(()=>LocalGuildCargoRules.Plan(account,assets,cargo,command with{DestinationSlot=8},policy));
        Check.Throws<InvalidDataException>(()=>LocalGuildCargoRules.Plan(account,assets,cargo with{GuildId=8},command,policy));
        LocalGuildCargoRules.ValidatePlan(account,assets,cargo,push,policy);
        Check.Throws<InvalidDataException>(()=>LocalGuildCargoRules.ValidatePlan(account,assets,cargo,push with{Assets=push.Assets with{Gold=1}},policy));
        var split=LocalGuildCargoRules.Plan(account,assets,cargo,command with{Count=3},policy);
        Check.Equal(Guid.Empty,split.Cargo.Items.Single().InstanceId);
        Check.Equal(source.InstanceId,LocalItemRules.All(split.Assets).Single(i=>i.Template.TemplateId==110).InstanceId);
        Check.Equal(7U,LocalItemRules.All(split.Assets).Single(i=>i.Template.TemplateId==110).Count);
        Check.True(LocalItemRules.Bytes(source.Raw119,split.Cargo.Items.Single().Raw119));
        var finite=source with{Template=source.Template with{TradePolicy=new(3,false,source.Template.ResourceHash)},
            Attributes=source.Attributes with{TradeState=new(0,3,false,source.Template.ResourceHash)}};
        var finiteAssets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row.InstanceId==source.InstanceId?finite:row));
        Check.Throws<InvalidDataException>(()=>LocalGuildCargoRules.Plan(account,finiteAssets,cargo,command,policy));
        var exhausted=finite with{Attributes=finite.Attributes with{TradeState=finite.Attributes.TradeState! with{Completed=3}}};
        Check.Throws<InvalidDataException>(()=>LocalGuildCargoRules.Plan(account,LocalItemRules.WithItems(assets,
            LocalItemRules.All(assets).Select(row=>row.InstanceId==source.InstanceId?exhausted:row)),cargo,command,policy));
        var memory=new ReadStore(cargo);var executor=new LocalGuildCargoExecutor(memory,f.AssetsStore,policy,new FoundationExecutor());
        CommandContext Context(LocalGuildCargoViewing? viewing=null)
        {
            var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account);
            if(viewing is not null)states=states.Add(typeof(LocalGuildCargoViewing),viewing);
            return new(account.OwnerGuid,new(true,0,null,states));
        }
        var query=await executor.ExecuteAsync(new LocalGuildCargoCommand(261),Context(),default);
        var seen=((LocalGuildCargoOutcome)query.Outcome!).Viewing!;
        Check.Equal(LocalGuildCargoStatus.Read,((LocalGuildCargoOutcome)query.Outcome!).Result);
        memory.Cargo=cargo with{Revision=1};
        var stale=await executor.ExecuteAsync(command,Context(seen),default);
        Check.Equal(LocalGuildCargoStatus.Rejected,((LocalGuildCargoOutcome)stale.Outcome!).Result);
        Check.True(stale.Prepared is null);Check.Equal(1L,((LocalGuildCargoOutcome)stale.Outcome!).Viewing!.Cargo.Revision);
        var history=LocalGuildCargoReplay.Empty(account,7);
        for(ushort sequence=1;sequence<=65;sequence++)history=history.Added(command with{Sequence=sequence},1);
        Check.Equal(64,history.Receipts.Length);Check.Equal((ushort)65,history.LatestSequence);
        Check.True(!history.CanAdvance(command with{Sequence=1}));Check.True(!history.CanAdvance(command with{Sequence=65}));Check.True(history.CanAdvance(command with{Sequence=66}));
        var wrapped=LocalGuildCargoReplay.Empty(account,7).Added(command with{Sequence=ushort.MaxValue},1);
        Check.True(wrapped.CanAdvance(command with{Sequence=0}));Check.True(!wrapped.CanAdvance(command with{Sequence=ushort.MaxValue-1}));
        var extended=LocalGuildCargoReplay.Empty(account,7).Added(command with{Sequence=7,NativeRequestPosition=7},1);
        var nextCycle=command with{Sequence=7,NativeRequestPosition=65543};
        Check.True(extended.Find(nextCycle) is null);Check.True(extended.CanAdvance(nextCycle));
        extended=extended.Added(nextCycle,1);Check.Equal(nextCycle,extended.Find(nextCycle)!.Request);
        Check.True(!extended.CanAdvance(command with{Sequence=8,NativeRequestPosition=8}));
        Check.True(!LocalGuildCargoReplay.Empty(account,7).CanAdvance(command with{Sequence=1,NativeRequestPosition=2}));
        Check.True(!LocalGuildCargoReplay.Empty(account,7).CanAdvance(command with{Sequence=2,NativeRequestPosition=2,NativeRequestIsNew=false}));
        Check.True(LocalGuildCargoReplay.SameRequest(nextCycle,nextCycle with{NativeRequestIsNew=false}));
    }
    private static LocalItemAsset Source
    {
        get
        {
            var template=new LocalItemTemplate(110,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new string('A',64))
                {WeaponQualification=LocalWeaponQualification.None};
            var raw=new byte[119];raw[40]=121;
            return new(Guid.NewGuid(),template,10,0,57,new(0,0),raw.ToImmutableArray(),[]);
        }
    }
    private sealed record Catalog(LocalGuildDefinition Definition):ILocalGuildCatalog;
    private static async Task Persistence()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var store=(MySqlStateStore)f.EntryStore;
        var source=Source;var plain=source with{Raw119=new byte[119].ToImmutableArray()};
        var seed=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(plain.Template,plain.Count,plain.Attributes)],new(Gold:1000000));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seed,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var definition=new LocalGuildDefinition(300000,new string('A',64));store.BindGuildDefinition(definition);
        using(var create=await store.PrepareGuildCreateAsync(f.Account,f.Assets,"Cargo",definition,default))
        {create.Commit();f.Account=create.ProposedAccount;f.Assets=create.ProposedAssets;}
        var policy=new Policy(new string('A',64));store.BindGuildCargoPolicy(policy);
        var cargo=await store.ReadGuildCargoAsync(f.Account,default);Check.Equal(8U,(uint)cargo.Capacity);
        var bag=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==110);
        var request=new LocalGuildCargoCommand(247,0,bag.Slot,110,3,0);
        var plan=LocalGuildCargoRules.Plan(f.Account,f.Assets,cargo,request,policy);
        using(var rollback=await store.PrepareGuildCargoAsync(f.Account,f.Assets,cargo,plan,policy,default))
            Check.Equal(3U,rollback.Cargo.Items.Single().Count);
        Check.True(LocalGuildCargoRules.Same(cargo,await store.ReadGuildCargoAsync(f.Account,default)));
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        using(var write=await store.PrepareGuildCargoAsync(f.Account,f.Assets,cargo,plan,policy,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;cargo=write.Cargo;}
        Check.True(cargo.Items.Single().InstanceId!=bag.InstanceId);Check.True(cargo.Items.Single().InstanceId!=Guid.Empty);
        Check.Equal(7U,LocalItemRules.All(f.Assets).Single(i=>i.InstanceId==bag.InstanceId).Count);
        var cold=await f.ColdMySqlStoreAsync();cold.BindGuildCargoPolicy(policy);
        Check.True(LocalGuildCargoRules.Same(cargo,await cold.ReadGuildCargoAsync(f.Account,default)));
        var staleCargo=cargo;
        var pop=LocalGuildCargoRules.Plan(f.Account,f.Assets,cargo,new(248,0,0,110,3),policy);
        using(var write=await store.PrepareGuildCargoAsync(f.Account,f.Assets,cargo,pop,policy,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;cargo=write.Cargo;}
        Check.Equal(0,cargo.Items.Length);Check.Equal(10U,LocalItemRules.All(f.Assets).Single(i=>i.InstanceId==bag.InstanceId).Count);
        var stalePlan=LocalGuildCargoRules.Plan(f.Account,f.Assets,staleCargo,new(247,0,bag.Slot,110,1,1),policy);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var rejected=await store.PrepareGuildCargoAsync(f.Account,f.Assets,staleCargo,stalePlan,policy,default);});
        var executor=new LocalGuildCargoExecutor(store,f.AssetsStore,policy,new FoundationExecutor());
        var history=LocalGuildCargoReplay.Empty(f.Account,cargo.GuildId);
        async Task<LocalGuildCargoOutcome> Execute(LocalGuildCargoCommand operation)
        {
            var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account)
                .Add(typeof(LocalAssetsSnapshot),f.Assets).Add(typeof(LocalGuildCargoViewing),new LocalGuildCargoViewing(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,cargo))
                .Add(typeof(LocalGuildCargoReplay),history);
            var effect=await executor.ExecuteAsync(operation,new(f.Account.OwnerGuid,new(true,0,null,states)),default);
            using var prepared=effect.Prepared;
            if(prepared is not null){Check.True(prepared.Commit() is null);effect=prepared.Success;}
            var outcome=(LocalGuildCargoOutcome)effect.Outcome!;
            if(outcome.Apply)
            {
                f.Account=outcome.Account;if(outcome.Assets is not null)f.Assets=outcome.Assets;
                if(outcome.Cargo is not null)cargo=outcome.Cargo;if(outcome.Replay is not null)history=outcome.Replay;
            }
            return outcome;
        }
        var first=new LocalGuildCargoCommand(247,0,bag.Slot,110,1,0,Sequence:5,NativeRequestPosition:5,NativeRequestIsNew:true);
        Check.Equal(LocalGuildCargoStatus.Changed,(await Execute(first)).Result);
        var nextCycle=first with{NativeRequestPosition=65541};
        Check.Equal(LocalGuildCargoStatus.Changed,(await Execute(nextCycle)).Result);
        long positionRevision=f.Assets.Revision;
        Check.Equal(LocalGuildCargoStatus.Replayed,(await Execute(nextCycle with{NativeRequestIsNew=false})).Result);
        Check.Equal(LocalGuildCargoStatus.Replayed,(await Execute(first with{NativeRequestIsNew=false})).Result);
        Check.Equal(positionRevision,f.Assets.Revision);Check.Equal(2U,cargo.Items.Single().Count);
        Check.Equal(8U,LocalItemRules.All(f.Assets).Single(i=>i.InstanceId==bag.InstanceId).Count);
        Check.Equal(LocalGuildCargoStatus.Rejected,(await Execute(nextCycle with{Count=2,NativeRequestIsNew=false})).Result);
        Check.Equal(LocalGuildCargoStatus.Rejected,(await Execute(nextCycle with{NativeRequestPosition=65542,Sequence=6,NativeRequestIsNew=false})).Result);
        await f.ExecuteMySqlAsync("CREATE TRIGGER guild_cargo_fail BEFORE INSERT ON local_guild_cargo_items FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic guild cargo rollback'");
        var failure=LocalGuildCargoRules.Plan(f.Account,f.Assets,cargo,new(247,0,bag.Slot,110,1,1),policy);
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
        {using var rejected=await store.PrepareGuildCargoAsync(f.Account,f.Assets,cargo,failure,policy,default);});
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        Check.True(LocalGuildCargoRules.Same(cargo,await store.ReadGuildCargoAsync(f.Account,default)));
    }
    private static async Task Schema()
    {
        await using var f=await MySqlTestDatabase.CreateAsync();
        var state=await MySqlSchemaMigrations.PrepareAsync(f.Factory,["foundation","local-entry"],default);
        await using(var db=await f.Factory.OpenAsync(default))
        {
            using var command=db.CreateCommand();command.CommandText=LocalGuildGrowthMySqlTests.RemoveProgressSql+"""
                DROP TABLE local_guild_services;
                ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_25,DROP COLUMN guild_services_format;
                DROP TABLE local_guild_cargo_items;DROP TABLE local_guild_cargo_state;
                ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_24,DROP COLUMN guild_cargo_format;
                INSERT INTO local_entry_accounts(account,phase,cera) VALUES('local',5,17);
                """;await command.ExecuteNonQueryAsync();
        }
        // Restoring only the guardian CHECK leaves current account-material and expanded cargo
        // rules under a current format marker. That mixed inventory must still be rejected.
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(
            f.Factory,["foundation","local-entry"],default,state.DatabaseId));
        await using(var db=await f.Factory.OpenAsync(default))
        {
            var legacy=MySqlSchemaDefinition.PreGuildCargoLocalEntry;
            var items=legacy.Single(t=>t.Name=="local_item_assets");
            foreach(string check in new[]{"local_item_assets_chk_5","local_item_assets_chk_11"})
            {
                string expression=MySqlSchemaDefinition.AccountMaterialCheck(items,check);
                using var alter=db.CreateCommand();
                alter.CommandText=$"ALTER TABLE local_item_assets DROP CHECK {check}, ADD CONSTRAINT {check} CHECK ({expression})";
                await alter.ExecuteNonQueryAsync();
            }
            // The v1 guild has no cargo items table or asset identity triggers on that table.
            // Resume from before format 6 so the upgrade installs and verifies those triggers too.
            using var version=db.CreateCommand();
            version.CommandText="UPDATE s9a1_storage_state SET format_version=5 WHERE singleton=1";
            Check.Equal(1,await version.ExecuteNonQueryAsync());
            await MySqlSchemaValidator.ValidateTableAsync(db,items,default);
            await MySqlSchemaValidator.ValidateTableAsync(db,legacy.Single(t=>t.Name=="local_entry_accounts"),default);
        }
        await MySqlSchemaMigrations.PrepareAsync(f.Factory,["foundation","local-entry"],default,state.DatabaseId);
        // A second prepare must validate the installed tables and guards as current.
        await MySqlSchemaMigrations.PrepareAsync(f.Factory,["foundation","local-entry"],default,state.DatabaseId);
        await using(var db=await f.Factory.OpenAsync(default))
        {
            foreach(var table in MySqlSchemaDefinition.GuildCargoTables)
                await MySqlSchemaValidator.ValidateTableAsync(db,table,default);
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.ForModule("local-entry").Single(t=>t.Name=="local_item_assets"),default);
            using var command=db.CreateCommand();command.CommandText="SELECT cera FROM local_entry_accounts WHERE account='local'";
            Check.Equal(17L,Convert.ToInt64(await command.ExecuteScalarAsync()));
        }
    }
    private sealed record BootstrapOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"SyntheticGuildCargoBootstrap";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class Bootstrap:ICommandExecutor
    {
        public LocalAccountSnapshot Account {get;set;}=null!;
        public LocalAssetsSnapshot Assets {get;set;}=null!;
        public ICommandExecutor Inner {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand{Name:"SyntheticGuildCargoBootstrap"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticGuildCargoBootstrap",new BootstrapOutcome(Account,Assets)))
                :Inner.ExecuteAsync(command,context,token);
    }
    private static async Task Tcp()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(8,bootstrap);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id);var store=(MySqlStateStore)f.EntryStore;
        var source=Source with{Raw119=new byte[119].ToImmutableArray()};
        var seed=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(source.Template,10,source.Attributes)],new(Gold:1000000));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seed,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var definition=new LocalGuildDefinition(300000,new string('A',64));store.BindGuildDefinition(definition);
        using(var create=await store.PrepareGuildCreateAsync(f.Account,f.Assets,"CargoTCP",definition,default))
        {create.Commit();f.Account=create.ProposedAccount;f.Assets=create.ProposedAssets;}
        var policy=new Policy(new string('A',64));store.BindGuildCargoPolicy(policy);
        bootstrap.Account=f.Account;bootstrap.Assets=f.Assets;bootstrap.Inner=new LocalGuildCargoExecutor(store,f.AssetsStore,policy,new FoundationExecutor());
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticGuildCargoBootstrap"));
        var sink=new MemorySink();await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(LocalGuildCargoModule.Routes()),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,261,[],1);
        Check.Bytes([1,8,0,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,1,261,1)).Body);
        var item=LocalItemRules.All(f.Assets).Single(r=>r.Template.TemplateId==110);
        var push=new PacketWriter().U8(0).U16(item.Slot).U32(110).U32(3).U16(0).Bytes();
        await LocalEntryTests.Send(socket,247,push,2);
        Check.Bytes(LocalGuildCargoPackets.PushAccepted(new(247,0,item.Slot,110,3,0)),(await LocalEntryTests.ReadExpected(socket,1,247,2)).Body);
        var cargo=(await LocalEntryTests.ReadExpected(socket,0,237,2)).Body;Check.Equal(159,cargo.Length);
        await LocalEntryTests.ReadExpected(socket,0,13,2);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal(7U,LocalItemRules.All(committed).Single(r=>r.InstanceId==item.InstanceId).Count);
        var revision=committed.Revision;
        await LocalEntryTests.Send(socket,247,push,2);
        Check.Bytes(LocalGuildCargoPackets.PushAccepted(new(247,0,item.Slot,110,3,0)),(await LocalEntryTests.ReadExpected(socket,1,247,2)).Body);
        await LocalEntryTests.ReadExpected(socket,0,237,2);await LocalEntryTests.ReadExpected(socket,0,13,2);
        Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        Check.Equal(7U,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single(r=>r.InstanceId==item.InstanceId).Count);
        var changedRequest=new PacketWriter().U8(0).U16(item.Slot).U32(110).U32(1).U16(0).Bytes();
        await LocalEntryTests.Send(socket,247,changedRequest,2);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,247,2)).Body);
        await LocalEntryTests.Send(socket,261,[],3);await LocalEntryTests.ReadExpected(socket,1,261,3);
        await LocalEntryTests.Send(socket,247,push,2);await LocalEntryTests.ReadExpected(socket,1,247,2);
        await LocalEntryTests.ReadExpected(socket,0,237,2);await LocalEntryTests.ReadExpected(socket,0,13,2);
        Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        var pop=new PacketWriter().U16(0).U32(110).U32(3).U8(0).Bytes();
        await LocalEntryTests.Send(socket,248,pop,4);
        Check.Bytes(LocalGuildCargoPackets.PopAccepted(new(248,0,0,110,3),item.Slot),(await LocalEntryTests.ReadExpected(socket,1,248,4)).Body);
        Check.Bytes([8,0,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,237,4)).Body);await LocalEntryTests.ReadExpected(socket,0,13,4);
        revision=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
        await LocalEntryTests.Send(socket,248,pop,4);await LocalEntryTests.ReadExpected(socket,1,248,4);
        await LocalEntryTests.ReadExpected(socket,0,237,4);await LocalEntryTests.ReadExpected(socket,0,13,4);
        Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        await LocalEntryTests.Send(socket,247,push,5);await LocalEntryTests.ReadExpected(socket,1,247,5);
        await LocalEntryTests.ReadExpected(socket,0,237,5);await LocalEntryTests.ReadExpected(socket,0,13,5);
        var swap=new PacketWriter().U16(0).U32(110).U16(1).U32(0).Bytes();
        await LocalEntryTests.Send(socket,249,swap,6);await LocalEntryTests.ReadExpected(socket,1,249,6);await LocalEntryTests.ReadExpected(socket,0,237,6);
        revision=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
        await LocalEntryTests.Send(socket,249,swap,6);await LocalEntryTests.ReadExpected(socket,1,249,6);await LocalEntryTests.ReadExpected(socket,0,237,6);
        Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        Check.Equal((ushort)1,owner.Snapshot.Get<LocalGuildCargoViewing>()!.Cargo.Items.Single().Slot);
        await LocalEntryTests.Send(socket,248,new PacketWriter().U16(1).U32(110).U32(3).U8(0).Bytes(),7);
        await LocalEntryTests.ReadExpected(socket,1,248,7);await LocalEntryTests.ReadExpected(socket,0,237,7);await LocalEntryTests.ReadExpected(socket,0,13,7);
        await f.ExecuteMySqlAsync("CREATE TRIGGER guild_cargo_tcp_fail BEFORE INSERT ON local_guild_cargo_items FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic cargo receipt rollback'");
        await LocalEntryTests.Send(socket,247,push,8);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,247,8)).Body);
        Check.True(owner.Snapshot.Get<LocalGuildCargoReplay>()!.Receipts.All(r=>r.Request.Sequence!=8));
        await f.ExecuteMySqlAsync("DROP TRIGGER guild_cargo_tcp_fail");
        await LocalEntryTests.Send(socket,247,push,8);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,247,8)).Body);
        Check.True(owner.Snapshot.Get<LocalGuildCargoReplay>()!.Receipts.All(r=>r.Request.Sequence!=8));
        await LocalEntryTests.Send(socket,247,push,9);await LocalEntryTests.ReadExpected(socket,1,247,9);
        await LocalEntryTests.ReadExpected(socket,0,237,9);await LocalEntryTests.ReadExpected(socket,0,13,9);
        await LocalEntryTests.Send(socket,248,pop,10);await LocalEntryTests.ReadExpected(socket,1,248,10);
        await LocalEntryTests.ReadExpected(socket,0,237,10);await LocalEntryTests.ReadExpected(socket,0,13,10);
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;var restored=await f.AssetsStore.ReadAssetsAsync(account,default);
        Check.Equal(10U,LocalItemRules.All(restored).Single(r=>r.InstanceId==item.InstanceId).Count);
        Check.Equal(0,(await store.ReadGuildCargoAsync(account,default)).Items.Length);await server.StopAsync();
    }
    private sealed class Policy(string hash):ILocalGuildCargoPolicy
    {
        public ushort InitialCapacity=>8;
        public ushort MaximumCapacity=>56;
        public void Prepare(IEnumerable<LocalItemAsset> rows){}
        public bool CanStore(LocalItemAsset row)=>row.Template.ResourceHash==hash;
    }
    private sealed class ReadStore(LocalGuildCargoSnapshot cargo):ILocalGuildCargoStore
    {
        public LocalGuildCargoSnapshot Cargo {get;set;}=cargo;
        public ValueTask<LocalGuildCargoSnapshot> ReadGuildCargoAsync(LocalAccountSnapshot account,CancellationToken token)=>ValueTask.FromResult(Cargo);
        public ValueTask<IPreparedLocalGuildCargoWrite> PrepareGuildCargoAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalGuildCargoSnapshot source,LocalGuildCargoPlan plan,ILocalGuildCargoPolicy policy,CancellationToken token)
            =>throw new Exception("Stale displayed cargo must be rejected before acquiring a writer");
    }
}
