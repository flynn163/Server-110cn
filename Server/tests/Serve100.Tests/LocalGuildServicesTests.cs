using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildServicesTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Guild services native notice and own memo complete text and projection boundaries",Wire);
        yield return("Guild services enforce notice privilege own memo exact state and no-op",Rules);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Guild services MySQL atomic notice memo rollback no-op stale plan and cold recovery",Persistence);
        yield return("Guild services exact cargo-schema upgrade resumes empty prefix and rejects missing marked table",Schema);
        yield return("Guild services real TCP notice memo and query recovery leave player assets untouched",Tcp);
    }
    private static Task Wire()
    {
        Check.Equal("Alpha",LocalGuildServicesPackets.Read(154,Convert.FromHexString("05000000416C706861")));
        Check.Equal("",LocalGuildServicesPackets.Read(224,new byte[4]));
        Check.Bytes(Convert.FromHexString("05000000416C706861"),LocalGuildServicesPackets.Notice("Alpha"));
        Check.Bytes(Convert.FromHexString("0400000042657461020000004869"),LocalGuildServicesPackets.Memo("Beta","Hi"));
        Check.Equal("A\nB",LocalGuildServicesPackets.Read(154,[3,0,0,0,65,10,66]));
        foreach(var bad in new byte[][]{[1,0,0,0],[0,0,0,0,0],[1,0,0,0,0],[21,0,0,0]})
            Check.Throws<ProtocolException>(()=>LocalGuildServicesPackets.Read(224,bad));
        Check.Throws<ProtocolException>(()=>LocalGuildServicesPackets.Read(224,[1,0,0,0,10]));
        Check.Throws<ProtocolException>(()=>LocalGuildServicesPackets.Notice(new string('A',256)));
        var member=new LocalGuildMemberView(2,"Beta",0,1,22,1){Memo="Hi"};
        var guild=new LocalGuildView(7,"Alpha",1,[member]){Notice="News"};
        var info=new PacketReader(LocalGuildPackets.Info(guild,1));info.Block(49);info.Raw(5);
        Check.Bytes("News"u8.ToArray(),info.Block(255).ToArray());
        var page=new PacketReader(LocalGuildPackets.Members(guild,false));page.U8();page.U32();page.Block(30);page.Raw(4);page.U32();page.Block(30);
        Check.Bytes("Hi"u8.ToArray(),page.Block(20).ToArray());
        Check.True(LocalGuildServicesModule.Routes().Select(r=>r.Key.Opcode).ToHashSet().SetEquals(new ushort[]{154,224,732}));
        return Task.CompletedTask;
    }
    private static async Task Rules()
    {
        await using var f=await QuestCinematicTests.Fixture.Create("guild-services-rules");
        var actor=f.Account.Selected!;var membership=new LocalGuildMembership(7,"Alpha",1,1);
        actor=actor with{Gameplay=actor.Gameplay with{Guild=membership}};
        var account=f.Account with{Selected=actor,Characters=[actor]};
        var guild=new LocalGuildSnapshot(7,"Alpha",1,[new(actor.Id,actor.Name,actor.Job,0,actor.Level,1),new(99,"Other",0,0,1,4)])
            {MemberMemos=ImmutableDictionary<ushort,string>.Empty.Add(99,"Keep")};
        Check.Throws<InvalidDataException>(()=>LocalGuildServicesRules.Plan(account,guild,new(732,"",new(1u<<17,false,127,0))));
        var free=LocalGuildServicesRules.Plan(account,guild,new(732,"",new(2,false,0,1)));
        Check.True(free.Changed);Check.Equal(new LocalGuildRecruitment("",0,1),free.Recruitment);
        Check.Throws<LocalGuildRecruitmentException>(()=>LocalGuildServicesRules.Plan(account,guild,new(732,"",new(2,false,0,2))));
        var notice=LocalGuildServicesRules.Plan(account,guild,new(154,"News"));
        Check.Equal("News",notice.State.Notice);Check.Equal("Keep",notice.State.Memos[99]);Check.True(notice.Changed);Check.Equal(1L,notice.State.Revision);
        var projected=LocalGuildServicesRules.Project(guild,notice.State);
        Check.True(!LocalGuildServicesRules.Plan(account,projected,new(154,"News")).Changed);
        var memo=LocalGuildServicesRules.Plan(account,guild,new(224,"Hello"));
        Check.Equal("Hello",memo.State.Memos[actor.Id]);Check.Equal("Keep",memo.State.Memos[99]);Check.Equal("",memo.State.Notice);
        Check.Throws<InvalidDataException>(()=>LocalGuildServicesRules.Plan(account,guild,new(224,new string('X',21))));
        var ordinary=actor with{Gameplay=actor.Gameplay with{Guild=membership with{Grade=4}}};
        var ordinaryAccount=account with{Selected=ordinary,Characters=[ordinary]};
        var ordinaryGuild=guild with{Members=guild.Members.Select(m=>m.Id==actor.Id?m with{Grade=4}:m).ToImmutableArray()};
        Check.Throws<LocalGuildRecruitmentException>(()=>LocalGuildServicesRules.Plan(ordinaryAccount,ordinaryGuild,new(732,"Forbidden",new(32,false,0,0))));
        Check.Throws<InvalidDataException>(()=>LocalGuildServicesRules.Plan(ordinaryAccount,ordinaryGuild,new(154,"Forbidden")));
        Check.Equal("Own",LocalGuildServicesRules.Plan(ordinaryAccount,ordinaryGuild,new(224,"Own")).State.Memos[actor.Id]);
        Check.True(LocalGuildServicesRules.TextFits(new string('中',10),20));Check.True(!LocalGuildServicesRules.TextFits(new string('中',11),20));
    }
    private static async Task<QuestCinematicTests.Fixture> Ready(Guid? owner=null,MySqlTestDatabase? database=null)
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql(owner,database:database);
        try
        {
            var seed=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:1000000));
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seed,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var store=(MySqlStateStore)f.EntryStore;var definition=new LocalGuildDefinition(300000,new string('A',64));store.BindGuildDefinition(definition);
            using(var create=await store.PrepareGuildCreateAsync(f.Account,f.Assets,"Services",definition,default))
            {create.Commit();f.Account=create.ProposedAccount;f.Assets=create.ProposedAssets;}
            return f;
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static async Task Persistence()
    {
        await using var f=await Ready();var store=(MySqlStateStore)f.EntryStore;
        var guild=(await store.ReadGuildAsync(f.Account,default))!;string facts=await f.ReadFactsAsync();
        Check.Equal(0L,Convert.ToInt64(await f.ReadMySqlScalarAsync("SELECT COUNT(*) FROM local_guild_services")));
        var noChange=LocalGuildServicesRules.Plan(f.Account,guild,new(154,""));
        using(var noOp=await store.PrepareGuildServicesAsync(f.Account,noChange,default))noOp.Commit();
        Check.Equal(0L,Convert.ToInt64(await f.ReadMySqlScalarAsync("SELECT COUNT(*) FROM local_guild_services")));
        var plan=LocalGuildServicesRules.Plan(f.Account,guild,new(154,"News"));
        using(var rollback=await store.PrepareGuildServicesAsync(f.Account,plan,default))Check.Equal("News",rollback.Guild.Notice);
        Check.Equal("",(await store.ReadGuildAsync(f.Account,default))!.Notice);
        using(var write=await store.PrepareGuildServicesAsync(f.Account,plan,default))write.Commit();
        var saved=(await store.ReadGuildAsync(f.Account,default))!;Check.Equal("News",saved.Notice);Check.Equal(1L,saved.ServicesRevision);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await store.PrepareGuildServicesAsync(f.Account,plan,default);});
        var memo=LocalGuildServicesRules.Plan(f.Account,saved,new(224,"Own"));
        await f.ExecuteMySqlAsync("CREATE TRIGGER guild_services_fail BEFORE UPDATE ON local_guild_services FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic services rollback'");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failure=await store.PrepareGuildServicesAsync(f.Account,memo,default);});
        Check.Equal(0,(await store.ReadGuildAsync(f.Account,default))!.MemberMemos.Count);
        await f.ExecuteMySqlAsync("DROP TRIGGER guild_services_fail");
        using(var write=await store.PrepareGuildServicesAsync(f.Account,memo,default))write.Commit();
        var cold=await f.ColdMySqlStoreAsync();var restored=(await cold.ReadGuildAsync(f.Account,default))!;
        Check.Equal("News",restored.Notice);Check.Equal("Own",restored.MemberMemos[f.Account.Selected!.Id]);
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
    }
    private static async Task Schema()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        LocalAccountSnapshot account;LocalAssetsSnapshot assets;LocalGuildCargoSnapshot cargo;
        await using(var f=await Ready(database:database))
        {
            var store=(MySqlStateStore)f.EntryStore;var policy=new CargoPolicy();store.BindGuildCargoPolicy(policy);
            var template=new LocalItemTemplate(110,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new string('A',64))
                {WeaponQualification=LocalWeaponQualification.None};
            var seed=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(template,10,new(0,0))],new());
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seed,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            cargo=await store.ReadGuildCargoAsync(f.Account,default);var row=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==110);
            var plan=LocalGuildCargoRules.Plan(f.Account,f.Assets,cargo,new(247,0,row.Slot,110,10,0),policy);
            using(var write=await store.PrepareGuildCargoAsync(f.Account,f.Assets,cargo,plan,policy,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;cargo=write.Cargo;}
            account=f.Account;assets=f.Assets;
        }
        await using(var db=await database.Factory.OpenAsync(default))
        {
            using var command=db.CreateCommand();command.CommandText=LocalGuildGrowthMySqlTests.RemoveProgressSql
                +LocalGuildGrowthMySqlTests.RestoreOldItemSlots+"""
                UPDATE s9a1_storage_state SET format_version=13 WHERE singleton=1;
                DROP TABLE local_guild_services;
                ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_25,DROP COLUMN guild_services_format;
                """;await command.ExecuteNonQueryAsync();command.CommandText=MySqlSchemaDefinition.GuildServicesTables.Single().CreateSql;await command.ExecuteNonQueryAsync();
        }
        Guid databaseId;
        await using(var db=await database.Factory.OpenAsync(default))
            databaseId=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default))!.DatabaseId;
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],default,databaseId));
        var state=await MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],default,databaseId,activeCloudOnly:true);
        await using(var lease=await MySqlWriteLease.AcquireAsync(database.Factory,state.DatabaseId,default))
        {
            var store=new MySqlStateStore(lease);store.BindGuildCargoPolicy(new CargoPolicy());
            Check.True(LocalItemRules.SameAssets(assets,await store.ReadAssetsAsync(account,default)));
            Check.True(LocalGuildCargoRules.Same(cargo,await store.ReadGuildCargoAsync(account,default)));
            var guild=(await store.ReadGuildAsync(account,default))!;
            var notice=LocalGuildServicesRules.Plan(account,guild,new(154,"Preserved"));
            using(var write=await store.PrepareGuildServicesAsync(account,notice,default)){write.Commit();guild=write.Guild;}
            var memo=LocalGuildServicesRules.Plan(account,guild,new(224,"Saved"));
            using(var write=await store.PrepareGuildServicesAsync(account,memo,default))write.Commit();
        }
        await MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],default,state.DatabaseId);
        await using(var db=await database.Factory.OpenAsync(default))
        {
            using var command=db.CreateCommand();command.CommandText="SELECT notice FROM local_guild_services";Check.Equal("Preserved",(string)(await command.ExecuteScalarAsync())!);
            command.CommandText="SELECT memos_json FROM local_guild_services";
            Check.Equal("Saved",System.Text.Json.JsonSerializer.Deserialize<ImmutableDictionary<ushort,string>>((byte[])(await command.ExecuteScalarAsync())!)![account.Selected!.Id]);
            command.CommandText=LocalGuildGrowthMySqlTests.RemoveProgressSql+LocalGuildGrowthMySqlTests.RestoreOldMemoCheck
                +LocalGuildGrowthMySqlTests.RestoreOldItemSlots+"UPDATE s9a1_storage_state SET format_version=13 WHERE singleton=1;"+
                "ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_25,DROP COLUMN guild_services_format";await command.ExecuteNonQueryAsync();
        }
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],default,state.DatabaseId,activeCloudOnly:true));
        await using(var db=await database.Factory.OpenAsync(default))
        {
            using var command=db.CreateCommand();command.CommandText="SELECT notice FROM local_guild_services";Check.Equal("Preserved",(string)(await command.ExecuteScalarAsync())!);
            command.CommandText="ALTER TABLE local_entry_accounts ADD COLUMN guild_services_format tinyint NOT NULL DEFAULT '1' AFTER guild_cargo_format, ADD CONSTRAINT local_entry_accounts_chk_25 CHECK ((guild_services_format = 1));DROP TABLE local_guild_services";
            await command.ExecuteNonQueryAsync();
        }
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],default,state.DatabaseId,activeCloudOnly:true));
    }
    private sealed class CargoPolicy:ILocalGuildCargoPolicy
    {
        public ushort InitialCapacity=>8;public ushort MaximumCapacity=>56;
        public void Prepare(IEnumerable<LocalItemAsset> rows){}
        public bool CanStore(LocalItemAsset row)=>true;
    }
    private sealed record BootstrapOutcome(QuestCinematicTests.Fixture Fixture):IModuleOutcome
    {
        public string Status=>"SyntheticGuildServicesBootstrap";
        public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets];
    }
    private sealed class Bootstrap:ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture {get;set;}=null!;
        public ICommandExecutor Inner {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand{Name:"SyntheticGuildServicesBootstrap"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticGuildServicesBootstrap",new BootstrapOutcome(Fixture)))
                :Inner.ExecuteAsync(command,context,token);
    }
    private static async Task Tcp()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(8,bootstrap);await using var f=await Ready(owner.Id);
        var store=(MySqlStateStore)f.EntryStore;bootstrap.Fixture=f;
        bootstrap.Inner=new LocalGuildServicesExecutor(store,new LocalGuildExecutor(store,f.AssetsStore,new Catalog(new(300000,new string('A',64))),new FoundationExecutor()));
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticGuildServicesBootstrap"));string facts=await f.ReadFactsAsync();
        var sink=new MemorySink();await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(LocalGuildServicesModule.Routes().Concat(LocalGuildModule.Routes())),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,154,LocalGuildServicesPackets.Notice("News"),1);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,154,1)).Body);
        Check.Bytes(LocalGuildServicesPackets.Notice("News"),(await LocalEntryTests.ReadExpected(socket,0,141,1)).Body);
        await LocalEntryTests.Send(socket,224,new PacketWriter().Block("Own"u8).Bytes(),2);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,224,2)).Body);
        Check.Bytes(LocalGuildServicesPackets.Memo(f.Account.Selected!.Name,"Own"),(await LocalEntryTests.ReadExpected(socket,0,197,2)).Body);
        await LocalEntryTests.Send(socket,339,[],3);
        var info=new PacketReader((await LocalEntryTests.ReadExpected(socket,0,70,3)).Body);info.Block(49);info.Raw(5);Check.Bytes("News"u8.ToArray(),info.Block(255).ToArray());
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,0,127,3)).Body);
        byte[] settings=new PacketWriter().U32((1u<<17)|34).Block("Join us"u8).U8(0).U32(5).U8(1).Bytes();
        await LocalEntryTests.Send(socket,732,settings,4);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,732,4)).Body);
        var changed=new PacketReader((await LocalEntryTests.ReadExpected(socket,0,70,4)).Body);
        changed.Block(49);changed.Raw(5);changed.Block(255);changed.Raw(11);changed.Block(1023);changed.Block(16);changed.U16();
        Check.Bytes("Join us"u8.ToArray(),changed.Block(255).ToArray());
        await LocalEntryTests.Send(socket,1445,new PacketWriter().U8(2).U32(5).U8(0).Bytes(),5);
        var found=new PacketReader((await LocalEntryTests.ReadExpected(socket,1,1445,5)).Body);
        Check.Equal((byte)1,found.U8());Check.Equal(1u,found.U32());found.Raw(2);found.U32();Check.Equal((byte)1,found.U8());Check.Equal(5u,found.U32());
        found.Raw(6);found.Block(255);found.Block(255);Check.Bytes("Join us"u8.ToArray(),found.Block(255).ToArray());
        await LocalEntryTests.Send(socket,732,new PacketWriter().U32(34).Block("Overwrite"u8).U8(0).U32(0).U8(2).Bytes(),6);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,732,6)).Body);
        Check.Bytes(LocalServerNoticePackets.Announcement("请选择审批入会或自由入会。"),
            (await LocalEntryTests.ReadExpected(socket,0,488,0)).Body);
        var cold=await f.ColdMySqlStoreAsync();
        var saved=(await cold.ReadGuildAsync(f.Account,default))!;
        Check.Equal(new LocalGuildRecruitment("Join us",5,1),saved.Progress.Recruitment);
        var detail=(await cold.FindGuildDetailAsync(f.Account,saved.Name,default))!;
        Check.Equal((byte)1,detail.Guild.RecruitmentMode);Check.Equal(5u,detail.Guild.Tags);Check.Equal("Join us",detail.Guild.Promotion);
        await LocalEntryTests.Send(socket,67,[],7);
        var members=new PacketReader((await LocalEntryTests.ReadExpected(socket,1,67,7)).Body);members.U8();members.U32();members.Block(30);members.Raw(4);members.U32();members.Block(30);
        Check.Bytes("Own"u8.ToArray(),members.Block(20).ToArray());Check.Equal(facts,await f.ReadFactsAsync());await server.StopAsync();
    }
    private sealed record Catalog(LocalGuildDefinition Definition):ILocalGuildCatalog;
}
