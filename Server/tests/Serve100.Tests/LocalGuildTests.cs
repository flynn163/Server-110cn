using Serve100.Host;
using Serve100.Protocol;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;

namespace Serve100.Tests;

internal static class LocalGuildTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in LocalGuildProgressPacketTests.Cases())yield return test;
        yield return("Native100 guild verified entry routes exist without obsolete90 search opcodes",Registration);
        yield return("Native100 guild request exact widths names and complete info member boundaries",Wire);
        yield return("Guild C339 and C1761 send hall state without enumerating online members",QueryChannels);
        yield return("Guild selected character read-only info does not require a ready town",SelectedReadOnly);
        yield return("Guild management roster uses native C1447 with durable grades and bounded continuation pages",ManagementRoster);
        yield return("Guild PVF creation gold and single founder proof preserve unrelated assets",Rules);
        yield return("110CN guild C824 projects recommended server group and channel into N70 segment 7",GuildRecommendedChannelProjection);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Guild MySQL creation fee member index rollback read-only replay and cold owner recovery",Lifecycle);
        yield return("Guild MySQL exact old-schema upgrade resumes creation prefix and rejects missing marked tables",SchemaUpgrade);
        yield return("Guild MySQL active published raid database upgrade preserves raid schemas and account facts",ActiveRaidUpgrade);
        yield return("Guild MySQL published78310 guild-v1 and five raid ledgers upgrade preserves old facts and retries idempotently",PublishedRaidUpgrade);
        yield return("Guild native real TCP opening and checked names never fabricate certification or permit unapproved creation",Tcp);
        yield return("PreGuild pristine first writer cloud authentication preflights old tables before upgrading guild schema",PreGuildAuthentication);
    }
    private static Task Registration()
    {
        var routes=LocalGuildModule.Routes().Select(r=>r.Key).ToHashSet();
        Check.True(routes.SetEquals(new ushort[]{67,140,156,158,339,348,349,351,352,365,736,737,1445,1446,1447,1761}.Select(op=>new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,op))));
        Check.True(!routes.Any(r=>r.Opcode is 1452 or 1453));
        return Task.CompletedTask;
    }
    private static Task Wire()
    {
        foreach(ushort op in new ushort[]{67,158,339})
        {Check.Equal(op,LocalGuildPackets.Read(op,[]).Opcode);Check.Throws<ProtocolException>(()=>LocalGuildPackets.Read(op,[0]));}
        Check.Equal(1U,LocalGuildPackets.Read(68,[1,0,0,0]).Argument);
        foreach(ushort op in new ushort[]{68,140})
        {Check.Throws<ProtocolException>(()=>LocalGuildPackets.Read(op,[0,0,0]));Check.Throws<ProtocolException>(()=>LocalGuildPackets.Read(op,new byte[5]));}
        Check.Equal("Alpha",LocalGuildPackets.Read(156,Convert.FromHexString("05000000416C706861")).Name);
        foreach(string invalid in new[]{"", "03", "0200000000", "02000000000000", "000500000041", "0101000000FF"})
            Check.Throws<ProtocolException>(()=>LocalGuildPackets.Read(1445,Convert.FromHexString(invalid)));
        foreach(ushort query in new ushort[]{1446,1447})Check.Throws<ProtocolException>(()=>LocalGuildPackets.Read(query,[0]));
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.Read(737,new PacketWriter().Block("Alpha"u8).Bytes()));
        foreach(string bad in new[]{"05000000416C7068","05000000416C70686100","0100000000","41000000"})
            Check.Throws<ProtocolException>(()=>LocalGuildPackets.Read(156,Convert.FromHexString(bad)));
        Check.Bytes([0,107,0],LocalGuildPackets.Rejected(107));Check.Bytes([1],LocalGuildPackets.Accepted());
        var guild=new LocalGuildView(7,"Alpha",1,[new(2,"Cinema",0,1,22,1,19)]);
        Check.Bytes(Convert.FromHexString("0700000005000000416C706861"),LocalGuildPackets.Created(guild));
        var offline=guild with{Members=[guild.Members[0] with{Channel=255}]};
        Check.Bytes(LocalGuildPackets.Created(guild),LocalGuildPackets.Created(offline));
        Check.Bytes(LocalGuildPackets.Info(guild,1),LocalGuildPackets.Info(offline,1));
        var r=new PacketReader(LocalGuildPackets.Info(guild,1));
        Check.Bytes("Alpha"u8.ToArray(),r.Block(49).ToArray());Check.Equal((byte)1,r.U8());Check.Equal((byte)0,r.U8());Check.Equal((ushort)1,r.U16());Check.Equal((byte)0,r.U8());
        Check.Equal(0,r.Block(255).Length);r.Raw(3);Check.Equal(1U,r.U32());Check.Equal(0U,r.U32());
        Check.Equal(0,r.Block(1023).Length);Check.Equal(0,r.Block(16).Length);Check.Equal((ushort)0,r.U16());Check.Equal(0,r.Block(255).Length);
        Check.Equal(168,r.Raw(168).Length);Check.Equal((byte)0,r.U8());r.U32();r.U8();r.U32();r.U8();r.Raw(16);r.U16();r.U8();r.U8();r.U32();r.U8();r.U32();
        Check.Equal(29,r.Remaining);Check.True(r.Raw(29).IndexOfAnyExcept((byte)0)<0);r.End();
        foreach(bool all in new[]{false,true})
        {
            var m=new PacketReader(LocalGuildPackets.Members(guild,all));Check.Equal((byte)1,m.U8());Check.Equal(7U,m.U32());m.Block(30);
            Check.Equal((ushort)1,m.U16());Check.Equal((ushort)1,m.U16());Check.Equal(2U,m.U32());Check.Bytes("Cinema"u8.ToArray(),m.Block(30).ToArray());
            Check.Equal(0,m.Block(20).Length);Check.Equal((ushort)22,m.U16());m.Raw(8);m.Raw(8);m.U8();m.Block(30);m.Raw(4);m.Raw(12);m.Raw(2);
            if(all)Check.Equal(0U,m.U32());m.End();
        }
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.Info(guild with{Mark=0},1));
        return Task.CompletedTask;
    }
    private sealed record SeedQueryAccount(LocalAccountSnapshot Account):SessionCommand;
    private sealed class QueryExecutor(LocalGuildSnapshot guild):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is SeedQueryAccount seed)
                return ValueTask.FromResult(new CommandEffect("Seed",new LocalSocialOutcome("Seed",[seed.Account])));
            var status=((LocalGuildCommand)command).Opcode is 339 or 1761?LocalGuildStatus.Info:LocalGuildStatus.Members;
            return ValueTask.FromResult(new CommandEffect("Guild",new LocalGuildOutcome(status,context.Snapshot.Get<LocalAccountSnapshot>()!,guild)));
        }
    }
    private static async Task QueryChannels()
    {
        var guild=new LocalGuildSnapshot(7,"Alpha",1,[new(2,"Cinema",0,0,22,1),new(3,"Peer",0,0,22,4),new(4,"Offline",0,0,22,4)])
        {
            Notice="News",MemberMemos=ImmutableDictionary<ushort,string>.Empty.Add(3,"Hello"),
            Hall=new(2,4,23,[..Enumerable.Range(0,8).Select(i=>new LocalGuildHallNpcView(400001060U+(uint)i,1,0))])
        };
        var executor=new QueryExecutor(guild);
        await using var requester=new GameSession(8,executor);
        await using var peer=new GameSession(8,executor);
        var (account,_,_)=LocalGuildGrowthHostTests.Fixture(requester.Id);
        var member=account.Selected! with{Id=3,Name="Peer",Gameplay=account.Selected.Gameplay with{Guild=new(7,"Alpha",4,1)}};
        await requester.SubmitAsync(new SeedQueryAccount(account));
        await peer.SubmitAsync(new SeedQueryAccount(account with{Account="cloud:3",OwnerGuid=peer.Id,Selected=member,Characters=[member]}));
        var frames=new List<WirePacket>();int scans=0;
        var remote=LocalGuildGrowthHostTests.Context(peer,[]) with{ChannelId=63};
        var context=LocalGuildGrowthHostTests.Context(requester,frames) with{ChannelId=19,OnlinePeers=()=>{scans++;return [remote];}};
        var routes=LocalGuildModule.Routes().ToDictionary(p=>p.Key.Opcode,p=>p.Value);
        var view=new LocalGuildView(7,"Alpha",1,[new(2,"Cinema",0,0,22,1,19),new(3,"Peer",0,0,22,4,63){Memo="Hello"},new(4,"Offline",0,0,22,4,255)])
            {Notice="News",Reform=new(2,4,0,GuildCrystal:23)};
        foreach(ushort opcode in new ushort[]{339,1761})
        {
            frames.Clear();
            await routes[opcode].HandleAsync(LocalGuildGrowthHostTests.Packet(opcode,21,[]),context,default);
            Check.Equal(0,scans);
            Check.True(frames.Select(f=>(f.Class,f.Opcode,f.Sequence)).SequenceEqual(new (byte,ushort,ushort)[]{(0,70,21),(0,127,21),(0,1819,21)}));
            Check.Bytes(LocalGuildPackets.Info(view,1),frames[0].Body);Check.Bytes([1],frames[1].Body);
            Check.Equal(128,frames[2].Body.Length);
            Check.Bytes(Convert.FromHexString("2488D717010000000000000000000000"),frames[2].Body[..16]);
        }
        foreach(ushort opcode in new ushort[]{67,140})
        {
            frames.Clear();int before=scans;
            await routes[opcode].HandleAsync(LocalGuildGrowthHostTests.Packet(opcode,22,opcode==140?[7,0,0,0]:[]),context,default);
            var frame=frames.Single();Check.Equal(before+1,scans);Check.Equal(((byte)1,opcode,(ushort)22),(frame.Class,frame.Opcode,frame.Sequence));
            Check.Bytes(LocalGuildPackets.Members(view,opcode==140),frame.Body);
        }
    }
    private sealed class SelectedGuildStore(LocalGuildSnapshot? guild):ILocalGuildPanelStore
    {
        public ValueTask<LocalGuildApplicationView> ReadApplicationsAsync(LocalAccountSnapshot account,ushort opcode,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedGuildApplication> PrepareApplicationAsync(LocalAccountSnapshot account,LocalGuildApplicationCommand command,CancellationToken token,LocalAssetsSnapshot? expectedAssets=null)=>throw new NotSupportedException();
        public ValueTask<LocalGuildDirectoryDetail?> FindGuildDetailAsync(LocalAccountSnapshot expected,string name,CancellationToken token)
            =>throw new InvalidOperationException("This fixture only exercises membership queries");
        public ValueTask<LocalGuildDirectoryPage> ReadGuildDirectoryAsync(LocalAccountSnapshot expected,LocalGuildSearch? search,CancellationToken token)
            =>throw new InvalidOperationException("This fixture only exercises membership queries");
        public ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot expected,CancellationToken token)
            =>ValueTask.FromResult(guild);
        public ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token)
            =>ValueTask.FromResult(true);
        public ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            string name,LocalGuildDefinition definition,CancellationToken token)
            =>throw new InvalidOperationException("Read-only guild test cannot prepare a write");
    }
    private static async Task ManagementRoster()
    {
        var members=Enumerable.Range(1,130).Select(i=>new LocalGuildMember((ushort)i,$"Hero{i}",0,0,22,i==1?(byte)1:(byte)4)).ToImmutableArray();
        var guild=new LocalGuildSnapshot(7,"Alpha",1,members);
        var frames=new List<WirePacket>();
        await using var session=new GameSession(8,new QueryExecutor(guild));
        var (account,_,_)=LocalGuildGrowthHostTests.Fixture(session.Id);
        await session.SubmitAsync(new SeedQueryAccount(account));
        var context=LocalGuildGrowthHostTests.Context(session,frames);
        var route=LocalGuildModule.Routes().Single(r=>r.Key.Opcode==1447).Value;
        await route.HandleAsync(LocalGuildGrowthHostTests.Packet(1447,29,[]),context,default);
        Check.Equal(2,frames.Count);
        for(int page=0;page<frames.Count;page++)
        {
            var frame=frames[page];Check.Equal((byte)1,frame.Class);Check.Equal((ushort)(1447+page),frame.Opcode);Check.Equal((ushort)29,frame.Sequence);
            var reader=new PacketReader(frame.Body);
            Check.Equal((byte)1,reader.U8());Check.Equal(7U,reader.U32());
            if(page==0)Check.Equal((ushort)130,reader.U16());
            int count=reader.U16();Check.Equal(page==0?128:2,count);
            foreach(var member in members.Skip(page*128).Take(count))
            {
                Check.Equal((byte)1,reader.U8());Check.Bytes(System.Text.Encoding.ASCII.GetBytes(member.Name),reader.Block(49).ToArray());
                Check.Equal(member.Grade,reader.U8());Check.Bytes([0,0],reader.Raw(2).ToArray());
            }
            reader.End();
        }
        Check.Throws<ProtocolException>(()=>LocalGuildPackets.Read(1447,[1]));
    }
    private static async Task SelectedReadOnly()
    {
        await using var f=await QuestCinematicTests.Fixture.Create("guild-selected");
        var account=f.Account with {Phase=LocalEntryPhase.Selected};
        var guild=new LocalGuildSnapshot(7,"Alpha",1,[new(account.Selected!.Id,"Selected",0,0,1,1)]);
        var executor=new LocalGuildExecutor(new SelectedGuildStore(guild),null!,new Catalog(new(300000,new string('A',64))),new FoundationExecutor());
        var context=new CommandContext(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account)));
        var info=(LocalGuildOutcome)(await executor.ExecuteAsync(new LocalGuildCommand(339),context,default)).Outcome!;
        Check.Equal(LocalGuildStatus.Info,info.Result);Check.Equal("Alpha",info.Guild!.Name);
        var noGuild=new LocalGuildExecutor(new SelectedGuildStore(null),null!,new Catalog(new(300000,new string('A',64))),new FoundationExecutor());
        var empty=(LocalGuildOutcome)(await noGuild.ExecuteAsync(new LocalGuildCommand(140),context,default)).Outcome!;
        Check.Equal(LocalGuildStatus.EmptyMembers,empty.Result);Check.True(empty.Guild is null&&empty.StateChanges.IsEmpty);
        var write=(LocalGuildOutcome)(await executor.ExecuteAsync(new LocalGuildCommand(158),context,default)).Outcome!;
        Check.Equal(LocalGuildStatus.Rejected,write.Result);
        Check.Equal("Guild requires a selected ready town character",write.Reason);
    }
    private static async Task Rules()
    {
        var definition=LocalGuildCatalog.Parse("[guild create cost]\n300000 \n[guild mail]\n50000\n");Check.Equal(300000U,definition.CreationGold);
        foreach(string invalid in new[]{"","[guild create cost]\n0\n","[guild create cost]\n1\n[guild create cost]\n2\n"})
            Check.Throws<InvalidDataException>(()=>LocalGuildCatalog.Parse(invalid));
        foreach(string name in new[]{""," "," leading","line\nbreak",new string('A',15)})Check.True(!LocalGuildRules.ValidName(name));
        Check.True(LocalGuildRules.ValidName("测试公会"));
        await using var f=await QuestCinematicTests.Fixture.Create("guild-rules");
        Check.Throws<InvalidDataException>(()=>LocalGuildRules.Create(f.Account,f.Assets,"Alpha",definition,1));
        await SeedGold(f);var plan=LocalGuildRules.Create(f.Account,f.Assets,"Alpha",definition,1);
        Check.Equal(700000L,plan.Assets.Gold);Check.Equal(new LocalGuildMembership(1,"Alpha",1,1),plan.Character.Gameplay.Guild);
        Check.True(LocalItemRules.SameAssets(f.Assets,plan.Assets with{Gold=f.Assets.Gold}));LocalGuildRules.Validate(f.Account,f.Assets,plan);
        Check.Throws<InvalidDataException>(()=>LocalGuildRules.Validate(f.Account,f.Assets,plan with{Assets=plan.Assets with{Gold=700001}}));
        Check.Throws<InvalidDataException>(()=>LocalGuildRules.RequireUnchanged(f.Account.Selected!.Gameplay,plan.Character.Gameplay));
        var view=LocalEntryModule.View(plan.Character);var plain=LocalEntryModule.View(f.Account.Selected!);
        byte[] body=LocalEntryPackets.Mode0(view),old=LocalEntryPackets.Mode0(plain);
        Check.Equal(1U,ActorGuildId(body));
        Check.Equal(old.Length+5,body.Length);Check.Equal("Alpha",view.Guild!.Name);
    }
    private static uint ActorGuildId(byte[] body)
    {
        var r=new PacketReader(body);r.Raw(5+71);r.U16();r.Block(30);r.Raw(6);int count=r.U8();
        for(int i=0;i<count;i++)
        {
            byte slot=r.U8();r.U32();r.Block(4);r.U8();uint linked=r.U32();
            if(slot==9&&linked>0)r.Block(30);r.U32();r.U8();
        }
        r.Raw(17);return r.U32();
    }
    private static async Task SeedGold(QuestCinematicTests.Fixture f)
    {
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:1000000));
        using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private sealed record Catalog(LocalGuildDefinition Definition):ILocalGuildCatalog;
    private static async Task Lifecycle()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();await SeedGold(f);
        var store=(MySqlStateStore)f.EntryStore;var catalog=new Catalog(new(300000,new string('A',64)));store.BindGuildDefinition(catalog.Definition);
        var executor=new LocalGuildExecutor(store,f.AssetsStore,catalog,new FoundationExecutor());LocalGuildPending? pending=null;
        CommandContext Context(LocalAccountSnapshot? account=null)
        {
            var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account??f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets);
            if(pending is not null)states=states.Add(typeof(LocalGuildPending),pending);
            return new((account??f.Account).OwnerGuid,new(true,0,null,states));
        }
        async Task<LocalGuildOutcome> Execute(LocalGuildCommand command)
        {
            var effect=await executor.ExecuteAsync(command,Context(),default);using var write=effect.Prepared;
            var publication=write?.Success??effect;Check.True(write?.Commit() is null);
            var result=(LocalGuildOutcome)publication.Outcome!;
            if(result.Apply){f.Account=result.Account;if(result.Assets is not null)f.Assets=result.Assets;pending=result.Pending??pending;}
            return result;
        }
        Check.Equal(LocalGuildStatus.Rejected,(await Execute(new(68,Argument:1))).Result);
        Check.Equal(LocalGuildStatus.Opened,(await Execute(new(158))).Result);
        Check.Equal(LocalGuildStatus.NameAvailable,(await Execute(new(156,"Alpha"))).Result);
        string facts=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("CREATE TRIGGER guild_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='guild rollback probe'");
        try{Check.Equal(LocalGuildStatus.PersistenceFailure,(await Execute(new(68,Argument:1))).Result);}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER guild_failure");}
        Check.Equal(facts,await f.ReadFactsAsync());Check.Equal(0L,Convert.ToInt64(await f.ReadMySqlScalarAsync("SELECT COUNT(*) FROM local_guilds")));
        Check.Equal(0L,Convert.ToInt64(await f.ReadMySqlScalarAsync("SELECT high_water FROM local_guild_state WHERE singleton=1")));
        var created=await Execute(new(68,Argument:1));Check.Equal(LocalGuildStatus.Created,created.Result);Check.Equal(700000L,f.Assets.Gold);
        Check.Equal(1U,created.Guild!.Id);Check.Equal(1,created.Guild.Members.Length);
        Check.Equal(1L,Convert.ToInt64(await f.ReadMySqlScalarAsync("SELECT COUNT(*) FROM local_guild_members")));
        facts=await f.ReadFactsAsync();Check.Equal(LocalGuildStatus.Info,(await Execute(new(339))).Result);Check.Equal(LocalGuildStatus.Members,(await Execute(new(67))).Result);
        foreach(uint requested in new[]{0U,created.Guild.Id})
        {
            var members=await Execute(new(140,Argument:requested));
            Check.Equal(LocalGuildStatus.Members,members.Result);Check.Equal(created.Guild.Id,members.Guild!.Id);
            Check.Equal(f.Account.Selected!.Id,members.Guild.Members.Single().Id);
        }
        Check.Equal(LocalGuildStatus.Rejected,(await Execute(new(140,Argument:created.Guild.Id+1))).Result);
        Check.Equal(LocalGuildStatus.Rejected,(await Execute(new(68,Argument:1))).Result);Check.Equal(facts,await f.ReadFactsAsync());
        var oldContext=Context();await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
        Check.Equal("Alpha",(await cold.ReadGuildAsync(f.Account,default))!.Name);Check.Equal(700000L,f.Assets.Gold);
        var stale=await executor.ExecuteAsync(new LocalGuildCommand(339),oldContext,default);Check.Equal(LocalGuildStatus.LeaseLost,((LocalGuildOutcome)stale.Outcome!).Result);
        stale=await executor.ExecuteAsync(new LocalGuildCommand(140),oldContext,default);Check.Equal(LocalGuildStatus.LeaseLost,((LocalGuildOutcome)stale.Outcome!).Result);
        Check.Equal(700000L,(await f.AssetsStore.ReadAssetsAsync(f.Account,default)).Gold);
    }
    private static async Task ActiveRaidUpgrade()
    {
        await using var f=await MySqlTestDatabase.CreateAsync();
        var state=await MySqlSchemaMigrations.PrepareAsync(f.Factory,["foundation","local-entry"],default);
        await using var db=await f.Factory.OpenAsync(default);
        using var command=db.CreateCommand();
        command.CommandText=RemoveGuildExtensions+"""
            INSERT INTO local_entry_accounts(account,phase,cera) VALUES('cloud:17',5,17);
            UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,writer_generation=17 WHERE singleton=1;
            ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_23,DROP COLUMN guild_format;
            DROP TABLE local_guild_members;DROP TABLE local_guilds;DROP TABLE local_guild_state;
            """;
        await command.ExecuteNonQueryAsync();
        command.CommandText="ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_1, ADD CONSTRAINT local_entry_accounts_chk_1 "+MySqlSchemaDefinition.CloudAccountCheck;
        await command.ExecuteNonQueryAsync();
        var active=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default))!;
        var upgraded=await MySqlSchemaMigrations.PrepareAsync(f.Factory,["foundation","local-entry"],default,active.DatabaseId,activeCloudOnly:true);
        Check.Equal(active,upgraded);
        command.CommandText="SELECT cera FROM local_entry_accounts WHERE account='cloud:17'";
        Check.Equal(17L,Convert.ToInt64(await command.ExecuteScalarAsync()));
        foreach(var table in MySqlSchemaDefinition.RaidTables)
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.RaidTableWithIdentity(table),default);
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,upgraded.Modules,default);
        Check.Equal(upgraded,await MySqlSchemaMigrations.PrepareAsync(f.Factory,["foundation","local-entry"],default,active.DatabaseId,activeCloudOnly:true));
    }
    // The published78310 catalog has guild-v1 and all five raid ledgers, but
    // neither cargo/services tables nor their account markers. Keep the older
    // pre-guild ActiveRaidUpgrade case separate from this actual upgrade source.
    private static readonly string RemoveGuildApplications="DROP TABLE local_guild_applications; UPDATE s9a1_storage_state SET format_version=4 WHERE singleton=1;"
        +LocalGuildGrowthMySqlTests.RestoreOldItemSlots;
    private static readonly string RemoveGuildExtensions=RemoveGuildApplications+LocalGuildGrowthMySqlTests.RemoveProgressSql+"""
        DROP TABLE local_guild_services;
        ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_25,DROP COLUMN guild_services_format;
        DROP TABLE local_guild_cargo_items;DROP TABLE local_guild_cargo_state;
        ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_24,DROP COLUMN guild_cargo_format;
        """;
    private static async Task PublishedRaidUpgrade()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();ushort character;uint guild;
        await using(var player=await QuestCinematicTests.Fixture.CreateMySql(database:database))
        {
            await SeedGold(player);var store=(MySqlStateStore)player.EntryStore;
            var definition=new LocalGuildDefinition(300000,new string('A',64));store.BindGuildDefinition(definition);
            using var created=await store.PrepareGuildCreateAsync(player.Account,player.Assets,"Published",definition,default);
            created.Commit();character=created.ProposedAccount.Selected!.Id;guild=created.Guild.Id;
        }
        await using var db=await database.Factory.OpenAsync(default);using var command=db.CreateCommand();
        command.CommandText=RemoveGuildExtensions;await command.ExecuteNonQueryAsync();
        await RestoreEmptyLegacyWeapons(db);
        command.CommandText="""
            ALTER TABLE local_entry_characters DROP CHECK local_entry_characters_chk_28,DROP COLUMN extended_cargo_capacity;
            """+LocalGuildGrowthMySqlTests.LegacyCheck("local_asset_position_registry","local_asset_position_registry_chk_2")
            +LocalGuildGrowthMySqlTests.LegacyCheck("local_account_premium","local_account_premium_chk_1");
        await command.ExecuteNonQueryAsync();
        await MySqlLocalEntryTests.RestoreOriginalRaidReferences(db);
        command.CommandText="DROP TRIGGER next_raid_character_identity_insert; DROP TABLE local_raid_character_identities;";
        await command.ExecuteNonQueryAsync();
        foreach(var table in MySqlSchemaDefinition.PreGuildCargoLocalEntry)
            await MySqlSchemaValidator.ValidateTableAsync(db,table,default);
        foreach(var table in MySqlSchemaDefinition.RaidTables)
            await MySqlSchemaValidator.ValidateTableAsync(db,table,default);
        var oldTables=await MySqlSchemaValidator.ReadTablesAsync(db,default);
        Check.True(MySqlSchemaDefinition.GuildCargoTables.Concat(MySqlSchemaDefinition.GuildServicesTables)
            .Concat(MySqlSchemaDefinition.GuildProgressTables).All(t=>!oldTables.ContainsKey(t.Name)));
        command.CommandText="""
            INSERT INTO local_raid_attempts(raid_id,character_id,account,raid_type,source_identity,admission_manifest,
                admission_receipt,runtime_lease,retry_policy_json,policy_json,admitted_day_start,admitted_week_start,
                day_start,week_start,state,credited)
            VALUES(@raid,@character,'local',6,REPEAT('A',64),REPEAT('B',64),'{"preserved":78310}',@lease,'{}','{}',1,0,1,0,1,0)
            """;
        command.Parameters.AddWithValue("@raid",Guid.NewGuid().ToString("N"));command.Parameters.AddWithValue("@character",character);
        command.Parameters.AddWithValue("@lease",Guid.NewGuid().ToString("N"));await command.ExecuteNonQueryAsync();command.Parameters.Clear();
        var active=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default))!;
        Check.Equal(MySqlStoragePhase.Active,active.Phase);Check.True(active.WriteAdmissionOpened);
        string before=await Facts();
        var upgraded=await MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],default,active.DatabaseId,activeCloudOnly:true);
        Check.Equal(active,upgraded);Check.Equal(before,await Facts());
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,upgraded.Modules,default);
        command.CommandText="SELECT c.gold FROM local_entry_characters c JOIN local_guild_members m ON m.character_id=c.id WHERE m.guild_id=@guild";
        command.Parameters.AddWithValue("@guild",guild);Check.Equal(700000L,Convert.ToInt64(await command.ExecuteScalarAsync()));command.Parameters.Clear();
        command.CommandText="SELECT guild_format+guild_cargo_format+guild_services_format+guild_progress_format FROM local_entry_accounts WHERE account='local'";
        Check.Equal(4L,Convert.ToInt64(await command.ExecuteScalarAsync()));
        Check.Equal(upgraded,await MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],default,active.DatabaseId,activeCloudOnly:true));
        Check.Equal(before,await Facts());

        async Task<string> Facts()
        {
            // Exclude only the newly introduced account markers. Persisted
            // profile/receipt bytes, guild identities and every old raid row
            // remain comparable across both the upgrade and its second call.
            command.CommandText="""
                SELECT account,owner,epoch,phase,cera,asset_revision FROM local_entry_accounts ORDER BY account;
                SELECT id,account,revision,gold,gameplay_json FROM local_entry_characters ORDER BY id;
                SELECT * FROM local_character_receipts ORDER BY character_id;
                SELECT * FROM local_character_receipt_appends ORDER BY character_id,append_no;
                SELECT * FROM local_character_receipt_generations ORDER BY character_id;
                SELECT * FROM local_guild_state ORDER BY singleton;
                SELECT * FROM local_guilds ORDER BY id;
                SELECT * FROM local_guild_members ORDER BY character_id;
                """+string.Join(";",MySqlSchemaDefinition.RaidTables.Select(t=>$"SELECT * FROM `{t.Name}` ORDER BY 1,2"));
            var facts=new List<string>();await using var rows=await command.ExecuteReaderAsync();
            do
            {
                while(await rows.ReadAsync())facts.Add(System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(0,rows.FieldCount)
                    .Select(i=>rows.IsDBNull(i)?null:rows.GetValue(i)).ToArray()));
                facts.Add("next-table");
            }while(await rows.NextResultAsync());
            return string.Join('\n',facts);
        }
    }
    private static async Task SchemaUpgrade()
    {
        await using var f=await MySqlTestDatabase.CreateAsync();
        var state=await MySqlSchemaMigrations.PrepareAsync(f.Factory,["foundation","local-entry"],default);
        await using(var db=await f.Factory.OpenAsync(default))
        {
            using var command=db.CreateCommand();command.CommandText=RemoveGuildApplications+LocalGuildGrowthMySqlTests.RemoveProgressSql+"""
                INSERT INTO local_entry_accounts(account,phase,cera) VALUES('local',5,17);
                DROP TABLE local_guild_services;
                ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_25,DROP COLUMN guild_services_format;
                DROP TABLE local_guild_cargo_items;DROP TABLE local_guild_cargo_state;
                ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_24,DROP COLUMN guild_cargo_format,
                    DROP CHECK local_entry_accounts_chk_23,DROP COLUMN guild_format;
                DROP TABLE local_guild_members;
                DROP TABLE local_guilds;
                DROP TABLE local_guild_state;
                """;await command.ExecuteNonQueryAsync();
            // Reconstruct the exact published pre-guild CHECK rather than
            // treating ALTER's ASCII-normalized output as the old baseline.
            command.CommandText="ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_1, ADD CONSTRAINT local_entry_accounts_chk_1 "+MySqlSchemaDefinition.CloudAccountCheck;
            await command.ExecuteNonQueryAsync();
            command.CommandText=MySqlSchemaDefinition.GuildTables[0].CreateSql;await command.ExecuteNonQueryAsync();
        }
        var upgraded=await MySqlSchemaMigrations.PrepareAsync(f.Factory,["foundation","local-entry"],default,state.DatabaseId);
        Check.Equal(state,upgraded);await MySqlSchemaMigrations.PrepareAsync(f.Factory,["foundation","local-entry"],default,state.DatabaseId);
        await using(var db=await f.Factory.OpenAsync(default))
        {
            using var command=db.CreateCommand();command.CommandText="SELECT cera FROM local_entry_accounts WHERE account='local'";Check.Equal(17L,Convert.ToInt64(await command.ExecuteScalarAsync()));
            command.CommandText="DROP TABLE local_guild_members";await command.ExecuteNonQueryAsync();
        }
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(f.Factory,["foundation","local-entry"],default,state.DatabaseId));
    }
    private sealed record BootstrapOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"SyntheticGuildBootstrap";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    internal static async Task RestoreEmptyLegacyWeapons(MySqlConnector.MySqlConnection db)
    {
        // The test starts from a newly seeded schema. ALTER alone normalises
        // regexp literals to ASCII, unlike the originally published CREATE.
        using var command=db.CreateCommand();
        command.CommandText="SELECT COUNT(*) FROM local_weapon_assets";
        Check.Equal(0L,Convert.ToInt64(await command.ExecuteScalarAsync()));
        var weapons=MySqlSchemaDefinition.PreGuildLocalEntry.Single(t=>t.Name=="local_weapon_assets");
        command.CommandText="DROP TABLE local_weapon_assets;"+weapons.CreateSql;
        await command.ExecuteNonQueryAsync();
        await MySqlSchemaValidator.ValidateTableAsync(db,weapons,default);
    }

    private static async Task PreGuildAuthentication()
    {
        await using var f=await MySqlTestDatabase.CreateAsync();
        var state=await MySqlSchemaMigrations.PrepareAsync(f.Factory,["foundation","local-entry"],default);
        await MySqlReleaseInitialization.InitializeAsync(f.Factory,state.DatabaseId,default);
        await MySqlStorageActivation.ActivateFreshCloudAsync(f.Factory,state.DatabaseId,default);
        await using(var db=await f.Factory.OpenAsync(default))
        {
            using var command=db.CreateCommand();command.CommandText=RemoveGuildApplications+LocalGuildGrowthMySqlTests.RemoveProgressSql+"""
                DROP TABLE local_guild_services;
                ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_25,DROP COLUMN guild_services_format;
                DROP TABLE local_guild_cargo_items;DROP TABLE local_guild_cargo_state;
                ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_24,DROP COLUMN guild_cargo_format,
                    DROP CHECK local_entry_accounts_chk_23,DROP COLUMN guild_format;
                DROP TABLE local_guild_members;DROP TABLE local_guilds;DROP TABLE local_guild_state;
                """;await command.ExecuteNonQueryAsync();
            command.CommandText="ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_1, ADD CONSTRAINT local_entry_accounts_chk_1 "+MySqlSchemaDefinition.CloudAccountCheck;
            await command.ExecuteNonQueryAsync();
            await RestoreEmptyLegacyWeapons(db);
            command.CommandText="UPDATE local_entry_accounts SET cera=999999 WHERE account='local'";await command.ExecuteNonQueryAsync();
        }
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.EnableCloudAuthenticationAsync(f.Factory,state.DatabaseId,default));
        await using(var db=await f.Factory.OpenAsync(default))
        {
            using var command=db.CreateCommand();command.CommandText="SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='local_guild_state'";
            Check.Equal(0L,Convert.ToInt64(await command.ExecuteScalarAsync()));
            command.CommandText="SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='local_entry_accounts' AND COLUMN_NAME='guild_format'";
            Check.Equal(0L,Convert.ToInt64(await command.ExecuteScalarAsync()));
            command.CommandText="UPDATE local_entry_accounts SET cera=1000000 WHERE account='local'";await command.ExecuteNonQueryAsync();
        }
        var extended=await MySqlSchemaMigrations.EnableCloudAuthenticationAsync(f.Factory,state.DatabaseId,default);
        Check.Equal(CloudAccountSchema.Manifest,extended.Modules);Check.Equal(1L,extended.WriterGeneration);
        // Enabling authentication registers the credentials module. The explicit stopped
        // upgrade publishes the new application table before the first writer is admitted.
        await Check.ThrowsAsync<InvalidDataException>(async()=>{await using var denied=await MySqlWriteLease.AcquireAsync(f.Factory,state.DatabaseId,default);});
        Check.Equal(extended,await MySqlSchemaMigrations.PrepareAsync(f.Factory,extended.Modules.Split(','),default,state.DatabaseId,activeCloudOnly:true));
        await using var writer=await MySqlWriteLease.AcquireAsync(f.Factory,state.DatabaseId,default);Check.Equal(2L,writer.Generation);
    }
    private sealed class Bootstrap:ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture {get;set;}=null!;
        public ICommandExecutor Inner {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticGuildBootstrap"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticGuildBootstrap",new BootstrapOutcome(Fixture.Account,Fixture.Assets)))
                :Inner.ExecuteAsync(command,context,token);
    }
    private static async Task Tcp()
    {
        var bootstrap=new Bootstrap();await using var owner=new GameSession(8,bootstrap);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id);await SeedGold(f);
        var store=(MySqlStateStore)f.EntryStore;var catalog=new Catalog(new(300000,new string('A',64)));store.BindGuildDefinition(catalog.Definition);
        bootstrap.Fixture=f;bootstrap.Inner=new LocalGuildExecutor(store,f.AssetsStore,catalog,new FoundationExecutor());
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticGuildBootstrap"));
        var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(new LocalGuildCreationModule(store,store,store,catalog).Routes(LocalGuildModule.Routes())),sink,NullLogger.Instance,()=>owner);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancellation=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,158,[],1);
        await LocalEntryTests.Send(socket,156,Convert.FromHexString("05000000416C706861"),2);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,156,2)).Body);
        await LocalEntryTests.Send(socket,68,[1,0,0,0],3);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,68,3)).Body);
        Check.Equal(1000000L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Guild is null);
        await LocalEntryTests.Send(socket,68,[1,0,0,0],4);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,68,4)).Body);
        await LocalEntryTests.Send(socket,67,[],5);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,67,5)).Body);
        await LocalEntryTests.Send(socket,140,[0,0,0,0],6);
        Check.Bytes(Convert.FromHexString("01 00000000 00000000 0000 0000 00000000".Replace(" ","")),
            (await LocalEntryTests.ReadExpected(socket,1,140,6)).Body);
        await LocalEntryTests.Send(socket,140,[7,0,0,0],7);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,140,7)).Body);
        Check.Equal(1000000L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);await server.StopAsync();
    }
    private static async Task GuildRecommendedChannelProjection()
    {
        static (uint ServerGroup, uint ChannelId) ReadN70RecommendedChannel(byte[] n70)
        {
            // N70 尾部固定 63B = 段 7(23B) + 段 8(11B) + 段 9(29B)
            // 段 7 = U32(0) + U8(0) + U32(serverGroup) + U32(channelId) + U32 + U32 + U16
            int seg7Start = n70.Length - (23 + 11 + 29);
            uint serverGroup = BinaryPrimitives.ReadUInt32LittleEndian(n70.AsSpan(seg7Start + 5, 4));
            uint channelId = BinaryPrimitives.ReadUInt32LittleEndian(n70.AsSpan(seg7Start + 9, 4));
            return (serverGroup, channelId);
        }

        var guild = new LocalGuildSnapshot(7, "Alpha", 1, [new(2, "Cinema", 0, 0, 22, 1)]);
        var fixedNow = new DateTimeOffset(2026, 12, 24, 2, 50, 0, TimeSpan.Zero);
        string tempPath = Path.Combine(Path.GetTempPath(), $"s9a1-guild-rec-ch-{Guid.NewGuid():N}.json");
        try
        {
            var extStore = new Client110GuildStateStore(tempPath);
            var executor = new QueryExecutor(guild);
            await using var session = new GameSession(8, executor);
            var (account, _, _) = LocalGuildGrowthHostTests.Fixture(session.Id);
            await session.SubmitAsync(new SeedQueryAccount(account));

            var frames = new List<WirePacket>();
            var context = LocalGuildGrowthHostTests.Context(session, frames) with { Client110Bridge = true, ChannelId = 19 };
            var handler = Client110GuildManageModule.Routes(extStore, new SelectedGuildStore(guild), () => fixedNow)
                .Single(r => r.Key.Opcode == Client110GuildManagePackets.RecommendChannelOpcode).Value;

            // 1) 未设置推荐频道时 N70 段 7 应输出 (0, 0)
            var view = LocalGuildModule.InfoView(guild);
            byte[] initialN70 = extStore.Read(7, fixedNow, rec => Client110GuildHallModule.BuildGuildInfo110(view, 1, rec));
            Check.Equal((0u, 0u), ReadN70RecommendedChannel(initialN70));

            // 2) 在频道 19 发送 C824，确认 ACK824([1])、持久化与 N70 段 7 输出 (1, 19)
            await handler.HandleAsync(
                LocalGuildGrowthHostTests.Packet(Client110GuildManagePackets.RecommendChannelOpcode, 11, []),
                context,
                default);
            Check.Bytes([1], frames.Single(f => f.Class == 1 && f.Opcode == Client110GuildManagePackets.RecommendChannelOpcode).Body);
            Check.Equal(19u, extStore.Read(7, fixedNow, rec => rec.RecommendedChannel));
            byte[] n70After19 = frames.Single(f => f.Class == 0 && f.Opcode == 70).Body;
            Check.Equal((Client110ChannelDirectoryPackets.DefaultServerGroup, 19u), ReadN70RecommendedChannel(n70After19));

            // 3) 切换至频道 42 再次发送 C824，N70 段 7 应更新为 (1, 42)
            frames.Clear();
            context = context with { ChannelId = 42 };
            await handler.HandleAsync(
                LocalGuildGrowthHostTests.Packet(Client110GuildManagePackets.RecommendChannelOpcode, 12, []),
                context,
                default);
            Check.Equal(42u, extStore.Read(7, fixedNow, rec => rec.RecommendedChannel));
            byte[] n70After42 = frames.Single(f => f.Class == 0 && f.Opcode == 70).Body;
            Check.Equal((Client110ChannelDirectoryPackets.DefaultServerGroup, 42u), ReadN70RecommendedChannel(n70After42));
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            try { if (File.Exists(tempPath + ".tmp")) File.Delete(tempPath + ".tmp"); } catch { }
        }
    }
}
