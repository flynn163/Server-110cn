using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalAradRuntimeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Arad real region catalog, map gates, daily limits and settlement replays",Regions);
        yield return ("Arad native battle packets use the revision-specific layouts",Packets);
        yield return ("Arad non-limited battle ignores stale limited grade and keeps uncleared progress at zero",NonLimitedGradeAndZeroProgress);
        yield return ("Arad background settlement and auto-continue succeed during active solo and party dungeons",()=>DungeonBackgroundRuntimeAndPartyGuard());
        if(Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is not null)
        {
            yield return ("110CN B25 Arad same-position settlement retry never rolls Gabriel twice",()=>DungeonBackgroundRuntimeAndPartyGuard(false));
            yield return ("110CN B25 Arad restored battle end never rolls Gabriel again",()=>DungeonBackgroundRuntimeAndPartyGuard(true));
        }
        yield return ("Arad native TCP opens the roster, recovers a failed settlement and reloads MySQL progress",()=>RoundTrip(false));
        if(Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is not null)
            yield return ("110CN Arad C1800 projects the native roster, handles rejection and replay, and reloads MySQL",()=>RoundTrip(true));
    }

    private static Task Regions()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=LocalAradRuntimeResources.Read(pvf);
        var economy=LocalAradEconomyResources.Read(pvf);
        var now=new DateTimeOffset(2026,11,19,5,59,59,TimeSpan.FromHours(8));
        var empty=catalog.Refresh(new(),now,123);
        Check.Equal(8,catalog.Regions.Count);Check.Equal(816,catalog.DungeonExperience.Count);
        Check.Equal(1156,catalog.DungeonExperience[1]);Check.Equal(1592,catalog.DungeonExperience[10001]);
        Check.True(catalog.CharacterAttributes.ContainsKey((0,1)));
        Check.True(empty.Regions.Attributes.Values.All(attrs=>attrs.Distinct().Count()==3));
        var first=catalog.Regions[1];var second=catalog.Regions[2];
        Check.True(catalog.Unlocked(empty,first,0));Check.True(!catalog.Unlocked(empty,first,1));
        Check.True(!catalog.Unlocked(empty,second,0));
        var normal=empty with {Regions=empty.Regions with {Progress=empty.Regions.Progress.Add(1,new(first.NormalLast,first.HardFirst-1))}};
        Check.True(catalog.Unlocked(normal,first,1));Check.True(catalog.Unlocked(normal,second,0));
        Check.True(!catalog.Unlocked(normal,second,1));
        // At 06:00 China time, reset limited entries and preserve cleared maps.
        var limited=normal with {Regions=normal.Regions with {LimitedClears=1}};
        Check.True(ReferenceEquals(limited,catalog.Refresh(limited,now,845)));
        var tomorrow=catalog.Refresh(limited,now.AddSeconds(1),845);
        Check.Equal(0u,tomorrow.Regions.LimitedClears);Check.Equal(first.NormalLast,tomorrow.Regions.Progress[1].Normal);
        var reward=catalog.Reward(new(Guid.NewGuid(),1,1,1,0,0,now,now,[],0,0,0,0,0));
        Check.True(reward.Total>=1&&reward.Remainder>=0&&reward.Remainder<1);
        Check.True(economy.Level((uint)catalog.DungeonExperience[1])==1);
        return Task.CompletedTask;
    }

    private static byte[] Start(uint character,int map=1,int mode=0,int difficulty=0,int grade=0)=>
        new PacketWriter().I32(1).I32(map).I32(mode).I32(difficulty).I32(grade)
            .U32(1).U32(character).U32(0).Raw(new byte[36]).Bytes();

    private static Task Packets()
    {
        byte[] start=Start(18);Check.Equal(68,start.Length);
        Check.Equal(18u,LocalAradRuntimePackets.Start([..start,0,0,0,0]).Members[0].Character);
        Check.Equal(2,LocalAradRuntimePackets.Start(Start(18,20001,0,2,0),client110:false).Difficulty);
        Check.Equal(2,LocalAradRuntimePackets.Start(Start(18,20001,0,3,0),client110:true).Difficulty);
        Check.Equal(3,LocalAradRuntimePackets.Start(Start(18,100001,0,2,0),client110:true).Difficulty);
        Check.Equal(0,LocalAradRuntimePackets.Start(Start(18,1,0,0,0),client110:true).Difficulty);
        Check.Equal(1,LocalAradRuntimePackets.Start(Start(18,10001,0,1,0),client110:true).Difficulty);
        Check.Throws<ProtocolException>(()=>LocalAradRuntimePackets.Start([..start,0,0,0,1]));
        Check.Throws<ProtocolException>(()=>LocalAradRuntimePackets.Start(new byte[80]));
        Check.Equal(1u,LocalAradRuntimePackets.Value(1794,[1,0,0,0,..new byte[12]]));
        Check.Throws<ProtocolException>(()=>LocalAradRuntimePackets.Value(1876,new byte[8]));
        Check.Equal(1u,LocalAradRuntimePackets.Value(1800,[1,0,0,0,0,0,0,0]));
        Check.Equal(0u,LocalAradRuntimePackets.Value(1800,[0,0x5A,0,0,0x12,0,0,0xFF]));
        Check.Throws<ProtocolException>(()=>LocalAradRuntimePackets.Value(1800,new byte[4]));
        Check.Equal(77,LocalAradRuntimePackets.Units([new(1,18,0,"冒险",4,0,1,1,0,1500,0,0)],0).Length);
        Check.Equal(19,LocalAradRuntimePackets.End(true,10,1,10,0).Length);
        return Task.CompletedTask;
    }

    private sealed record Initial(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {
        public string Status=>"Ready";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(LocalChannelKind.Town,Ready:true){SelectionGeneration=1}];
    }
    private sealed class Bootstrap(QuestCinematicTests.Fixture fixture,ICommandExecutor next):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>
            command is ObserveFrameCommand {Name:"AradTestReady"}
                ?ValueTask.FromResult(new CommandEffect("AradTestReady",new Initial(fixture.Account,fixture.Assets)))
                :next.ExecuteAsync(command,context,token);
    }

    private static void VerifyTour(LocalAccountSnapshot account,ILocalAradRosterProvider provider,LocalAradRuntimeCatalog catalog,LocalAradEconomyCatalog economy)
    {
        var now=new DateTimeOffset(2026,11,18,12,0,0,TimeSpan.FromHours(8));
        var adventure=account.Adventure with {Arad=catalog.Refresh(new(TutorialCompleted:true),now,117)};
        var source=provider.Freeze(account);
        var member=new LocalAradMember(LocalAdventureRules.CandidateGroup,account.Selected!.Id,0);
        var first=catalog.Regions[1];
        for(int difficulty=0;difficulty<=1;difficulty++)
        {
            var (start,last)=first.Range(difficulty);
            for(int map=start;map<=last;map++)
            {
                var roster=source.Build(account,adventure.Arad);
                var entry=new LocalAradRuntimeRequest(1793,Region:1,Dungeon:map,Mode:map==start?0:2,Difficulty:difficulty,
                    Members:[member,default,default,default]);
                adventure=LocalAradCombat.Apply(account,adventure,entry,roster,catalog,economy,now).Adventure;
                now=now.AddSeconds(30);
                var end=LocalAradCombat.Apply(account,adventure,new(1794,1),roster,catalog,economy,now);
                Check.True(end.End!.NewRecord);Check.Equal((uint)((map-start+1)*30),end.End.Seconds);
                adventure=end.Adventure;
            }
        }
        var progress=adventure.Arad.Regions.Progress[1];
        Check.Equal(first.NormalLast,progress.Normal);Check.Equal(first.HardLast,progress.Hard);
        Check.True(catalog.Unlocked(adventure.Arad,catalog.Regions[2],0));Check.True(catalog.Unlocked(adventure.Arad,first,1));
        Check.True(!catalog.Unlocked(adventure.Arad,catalog.Regions[2],1));
    }

    private sealed class Client110Channel : IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            if(transport!=TransportKind.Game)return ValueTask.CompletedTask;
            var body=LocalChannelInformationPackets.Create(19,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                System.Security.Cryptography.RandomNumberGenerator.GetBytes(LocalChannelInformationPackets.CodecMaterialLength),client110:true);
            return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1,0,body),token);
        }
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }

    private static async Task RoundTrip(bool client110)
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(
            client110?Environment.GetEnvironmentVariable("DNF110_PVF_PATH")!:config.PvfPath,
            client110?Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH"):config.ClientProfilePath,
            budgetPolicy:client110?ResourceBudgetPolicy.Client110:ResourceBudgetPolicy.Default100);
        var catalog=LocalAradRuntimeResources.Read(pvf);var economy=LocalAradEconomyResources.Read(pvf);
        var directory=LocalAdventureDirectoryCatalog.Read(pvf);var conquest=LocalAradConquestResources.Load(pvf);
        var roster=new LocalAradRosterProvider(pvf,directory,catalog,economy);
        await using var db=await MySqlTestDatabase.CreateAsync();
        await using var fixture=await QuestCinematicTests.Fixture.CreateMySql(database:db);
        var store=(MySqlStateStore)fixture.AssetsStore;
        var shop=LocalAdventureEconomyResources.Read(pvf);
        var items=new LocalPvfItemTemplates(pvf);
        if(client110)LocalAradConquestResources.PrepareRewards(pvf,items,conquest);
        else
        {
            LocalAdventureEconomyResources.PrepareProducts(pvf,shop,items);
            Check.True(shop.AccountRubies.Contains(10316361u));
        }
        var character=fixture.Account.Selected!;
        await fixture.Save(character with {Level=90,Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {GrowType=0x21}}});
        store.BindAdventureEconomy(shop);
        const string name="AradTeam";
        await using(var connection=await db.Factory.OpenAsync(default))
        {
            using var seed=connection.CreateCommand();
            seed.CommandText="INSERT INTO local_account_adventure(account,name_key,state_json) VALUES(@account,@key,@state)";
            seed.Parameters.AddWithValue("@account",fixture.Account.Account);
            seed.Parameters.AddWithValue("@key",Encoding.UTF8.GetBytes(LocalEntryRules.NameKey(name)));
            seed.Parameters.AddWithValue("@state",JsonSerializer.SerializeToUtf8Bytes(new LocalAdventureState {Name=name,CreatedDate=20261119,
                Arad=client110?new(){Items=ImmutableDictionary<uint,uint>.Empty.Add(10316361,2)}:new()}));
            await seed.ExecuteNonQueryAsync();
        }
        var purchases=new LocalAdventurePurchaseExecutor(store,store,new(items,new LocalGameplayRulesTests.ProgressionCatalog(),
            new LocalGameplayRulesTests.SkillsCatalog()),new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates()));
        var executor=new LocalAradRuntimeExecutor(store,store,roster,catalog,economy,conquest,purchases);
        await using var owner=new GameSession(8,new Bootstrap(fixture,executor));
        await fixture.Reconnect(owner.Id);
        if(!client110)VerifyTour(fixture.Account,roster,catalog,economy);
        await owner.SubmitAsync(new ObserveFrameCommand("AradTestReady"));
        var routes=LocalAradRuntimeModule.Routes(directory,catalog,conquest,client110).Concat(LocalAdventureEconomyModule.Routes(directory,fixture.Catalog))
            .Concat(LocalAradEconomyModule.Routes(directory,economy,account=>roster.Freeze(account).Build));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,Client110BridgeEnabled=client110},new RouteRegistry(LocalRevivalModule.Routes(routes)),new MemorySink(),NullLogger.Instance,()=>owner,client110?new Client110Channel():null);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        async Task<Client110PacketCrypto> ReadKeyAsync()
        {
            var frame=await Client110HostM8Tests.Read110GameFrameAsync(socket);
            Check.Equal((byte)0,frame.Class);
            Check.Equal((ushort)1,frame.Opcode);
            Check.True(Client110PacketCodec.TryExtractN1CodecMaterial(Client110PacketCrypto.DecryptN1(frame.EncryptedBody),out var keys));
            return new(keys);
        }
        using var crypto=client110?await ReadKeyAsync():null;
        var bootstrap=LocalAradConquestModule.Frames(new(),conquest,DateTimeOffset.UnixEpoch,client110)[0];
        Check.Equal((ushort)1969,bootstrap.Opcode);Check.Equal(client110?12028:8020,bootstrap.Body.Length);
        var onEntry=new List<WirePacket>();
        var context=new RouteContext(owner,(frame,_)=>{onEntry.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask);
        if(!client110)
        {
            await LocalAdventureModule.SynchronizeAsync(context,fixture.Account,directory,4,default,bootstrap.Body);
            Check.True(onEntry.TakeLast(2).Select(p=>p.Opcode).SequenceEqual(new ushort[]{1883,1969}));
            Check.Bytes(bootstrap.Body,onEntry[^1].Body);
        }
        LocalAdventureState Current()=>owner.Snapshot.Get<LocalAccountSnapshot>()!.Adventure;
        async Task<byte[]> Request(ushort opcode,ushort sequence,byte[] body,params ushort[] notices)
        {
            if(crypto is null)await LocalEntryTests.Send(socket,opcode,body,sequence);
            else await CounterTests.Write(socket,Client110PacketCodec.EncodeGameC2S(1,opcode,sequence,body,crypto));
            async Task<byte[]> ReadBodyAsync(byte kind,ushort expected,int? size=null)
            {
                if(crypto is null)return (await LocalEntryTests.ReadExpected(socket,kind,expected,sequence)).Body;
                var frame=await Client110HostM8Tests.Read110GameFrameAsync(socket);
                Check.Equal(kind,frame.Class);
                Check.Equal(expected,frame.Opcode);
                Check.Equal(frame.Crc,PacketCodec.Checksum(frame.EncryptedBody));
                byte[] plain=crypto.Decrypt(frame.Opcode,frame.EncryptedBody);
                if(frame.Compressed)plain=Compression.Expand(plain);
                if(size is not {} length)return plain;
                Check.Equal(frame.Compressed?length:Client110PacketCrypto.PaddedLength(expected,length),plain.Length);
                Check.True(plain.AsSpan(length).IndexOfAnyExcept((byte)0)==-1);
                return plain[..length];
            }
            foreach(var notice in notices)
            {
                int? size=client110?notice switch {1880=>77,1881=>176,1882=>8,1879=>4,1878=>12,1969=>12028,1970=>2048,13=>191,1883=>11,_=>null}:null;
                var bodyBytes=await ReadBodyAsync(0,notice,size);
                if(notice==1880)
                {
                    Check.Equal(77,bodyBytes.Length);
                    Check.Equal((byte)(client110?5:4),bodyBytes[47]);
                }
                if(notice==1881)Check.Equal(client110?176:140,bodyBytes.Length);
                if(notice==1969)Check.Equal(client110?12028:8020,bodyBytes.Length);
            }
            var ack=await ReadBodyAsync(1,opcode);
            if(!client110)return ack;
            int ackLength=ack[0]==1?1:3;
            Check.True(ack.AsSpan(ackLength).IndexOfAnyExcept((byte)0)==-1);
            return ack[..ackLength];
        }
        async Task Sql(string sql)
        {
            await using var connection=await db.Factory.OpenAsync(default);
            using var command=connection.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync();
        }
        if(client110)
        {
            Check.Equal(8,catalog.Regions.Count);
            Check.Equal(3,conquest.Zones.Count);
            Check.Equal(5,economy.GradeWeights.Length);
            Check.True(catalog.Regions[1].LimitedMaps.SequenceEqual(new[]{20001,20002,20003,20004,20040}));
            Check.Equal(100001,catalog.Regions[1].KingFirst);
            // A single native block may contain a non-zero tail. An extra
            // block remains invalid and must not open the panel.
            Check.Bytes([0,3,0],await Request(1800,1,new byte[9]));
            Check.Bytes([0,195,0],await Request(1800,2,[255]));
            await Sql("CREATE TRIGGER arad_test_fail BEFORE UPDATE ON local_account_adventure FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='test opening rollback'");
            Check.Bytes([0,3,0],await Request(1800,3,[0]));
            Check.True(!Current().Arad.TutorialCompleted);
            await Sql("DROP TRIGGER arad_test_fail");
        }
        ushort[] rosterNotices=[1881,1880,1882,1969,1970,1879,1878,13,1883,1331];
        Check.Bytes([1],await Request(1800,client110?(ushort)4:(ushort)5,[0],rosterNotices));
        Check.True(Current().Arad.TutorialCompleted);
        if(client110)
        {
            var saved=Current();
            // The session was initialized by the first committed opening.
            // An echo must only receive its ACK, not another roster burst.
            Check.Bytes([1],await Request(1800,4,[0]));
            Check.True(saved.Same(Current()));
            Check.Bytes([1],await Request(1800,5,[0,1]));
            Check.True(saved.Same(Current()));
            socket.Close();
            await fixture.Reconnect(Guid.NewGuid());
            Check.True(saved.Same(fixture.Account.Adventure));
            return;
        }
        Check.Equal((byte)0,(await Request(1793,6,Start(character.Id,2)))[0]);
        Check.Bytes([1],await Request(1793,7,Start(character.Id)));
        Check.Bytes([1],await Request(1876,8,[1,0,0,0]));
        Check.Equal((byte)0,(await Request(1876,9,[2,0,0,0]))[0]);
        var balance=Current().Points3;
        await Sql("CREATE TRIGGER arad_test_fail BEFORE UPDATE ON local_account_adventure FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='test settlement rollback'");
        Check.Equal((byte)0,(await Request(1794,10,[1,0,0,0]))[0]);Check.True(Current().Arad.Battle!=null);
        Check.Equal(balance,Current().Points3);
        await Sql("DROP TRIGGER arad_test_fail");
        ushort[] settled=[1881,1880,1882,1878,13,1883,1331];
        var first=await Request(1794,11,[1,0,0,0],settled);
        Check.Equal((byte)1,first[0]);Check.Equal((byte)1,first[1]);Check.Equal(19,first.Length);
        var paid=Current();Check.True(paid.Points3>balance);Check.Equal(1156u,paid.Arad.CharacterExperience[character.Id]);
        Check.Equal(1,paid.Arad.Regions.Progress[1].Normal);
        Check.Bytes(first,await Request(1794,12,[1,0,0,0],settled));
        Check.True(paid.Same(Current()));
        Check.Bytes([1],await Request(1793,13,Start(character.Id,2,2)));
        var exit=await Request(1794,14,[0,0,0,0],settled);
        Check.Equal((byte)1,exit[0]);Check.Equal(paid.Points3,Current().Points3);
        Check.Bytes([1],await Request(1793,15,Start(character.Id,20001,0,2)));
        await Request(1794,16,[1,0,0,0],settled);
        var persisted=Current();
        Check.Equal(1u,persisted.Arad.Regions.LimitedClears);
        Check.Equal((uint)catalog.LimitedItems[0],persisted.Arad.Items[catalog.LimitedRewardItem]);
        Check.True(persisted.Points3>paid.Points3);
        if(catalog.DailyLimitedClears==1)Check.Equal((byte)0,(await Request(1793,17,Start(character.Id,20001,0,2)))[0]);
        const uint ruby=10316361;
        var product=shop.Offers.Values.Single(offer=>offer.ItemId==ruby);
        var purchase=new PacketWriter().U8(product.Category).U32(ruby).U32(1).Bytes();
        Check.Bytes([1],await Request(1406,18,purchase,13,1331,1337));
        Check.Equal(1u,Current().Arad.Items[ruby]);
        Check.True(!LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Any(item=>item.Template.TemplateId==ruby));
        int picks=checked((int)Current().Arad.Items[catalog.LimitedRewardItem]+1);
        for(int i=0;i<picks;i++)
            Check.Equal((byte)1,(await Request(1801,(ushort)(19+i),[0,0,0,0],1880,1882,13,1883,14))[0]);
        persisted=Current();
        Check.Equal(0u,persisted.Arad.Items.GetValueOrDefault(ruby));Check.True(persisted.Arad.Mercenaries.Count>0);
        socket.Close();
        await fixture.Reconnect(Guid.NewGuid());
        Check.True(persisted.Same(fixture.Account.Adventure));
    }

    private sealed class MemoryAradStore(LocalAssetsSnapshot assets) : ILocalAradStore, ILocalAssetsStore
    {
        public LocalAccountSnapshot? CommittedAccount { get; private set; }
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account, CancellationToken token)
            => Task.FromResult(assets with { Owner = account.OwnerGuid, Epoch = account.Epoch, CharacterId = account.Selected!.Id, Revision = account.Selected!.Revision });
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAradAsync(LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalAradMutation plan, CancellationToken token)
        {
            var nextChar = plan.Character with { Revision = plan.Character.Revision + 1 };
            var proposed = account with
            {
                Selected = nextChar,
                Characters = [..account.Characters.Select(c => c.Id == nextChar.Id ? nextChar : c)],
                Adventure = plan.Adventure
            };
            var proposedAssets = before with { Revision = nextChar.Revision };
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Prepared(proposed, proposedAssets, () => CommittedAccount = proposed));
        }
        private sealed class Prepared(LocalAccountSnapshot account, LocalAssetsSnapshot assets, Action onCommit) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => account;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit() => onCommit();
            public void Dispose() { }
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StateSeedOutcome(params IModuleState[] states) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [..states];
    }

    private sealed class SeedExecutor(ICommandExecutor next) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedStatesCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new StateSeedOutcome(seed.States)))
                : next.ExecuteAsync(command, context, token);
    }

    private sealed record SeedStatesCommand(params IModuleState[] States) : SessionCommand;

    private sealed class ProbeExecutor : ICommandExecutor
    {
        public List<SessionCommand> Passed { get; } = [];
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            Passed.Add(command);
            return ValueTask.FromResult(new CommandEffect("Probe"));
        }
    }

    private static async Task DungeonBackgroundRuntimeAndPartyGuard(bool? repeatAtNewPosition=null)
    {
        using var config = EffectiveConfiguration.Load(Program.Root);
        var pvfPath = Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? config.PvfPath;
        var profilePath = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") ?? config.ClientProfilePath;
        using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = LocalAradRuntimeResources.Read(pvf);
        var economy = LocalAradEconomyResources.Read(pvf);
        var directory = LocalAdventureDirectoryCatalog.Read(pvf);
        var conquest = LocalAradConquestResources.Load(pvf);
        var shop = LocalAdventureEconomyResources.Read(pvf);
        var roster = new LocalAradRosterProvider(pvf, directory, catalog, economy);

        var now = new DateTimeOffset(2026, 12, 17, 10, 43, 49, TimeSpan.Zero);
        var (baseAcc, baseAssets) = AvatarServiceTestSeed.Empty();
        var baseChar = baseAcc.Selected!;
        var character = baseChar with
        {
            Level = 110,
            Gameplay = baseChar.Gameplay with { Progression = baseChar.Gameplay.Progression with { GrowType = 0x21 } }
        };
        var member = new LocalAradMember(LocalAdventureRules.CandidateGroup, character.Id, 0);
        ImmutableArray<LocalAradMember> members = [member, default, default, default];

        var store = new MemoryAradStore(baseAssets);
        var triggers = new ProbeExecutor();
        var executor = new LocalAradRuntimeExecutor(store, store, roster,
            catalog, economy, conquest, triggers, new FixedTimeProvider(now));
        await using var session = new GameSession(8, new SeedExecutor(executor));

        var battle = new LocalAradBattle(session.Id, character.Id, 1, 1, 0, 0, now.AddSeconds(-30), now.AddSeconds(-30), members, 1, 0, 0, 0, 0);
        var arad = catalog.Refresh(new(TutorialCompleted: true), now, 17) with { Battle = battle };
        var account = baseAcc with
        {
            Phase = LocalEntryPhase.TownReady,
            OwnerGuid = session.Id,
            Selected = character,
            Characters = [character],
            Adventure = baseAcc.Adventure with { Name = "TestTeam", CreatedDate = 20261217, Arad = arad },
            AdventureEconomy = shop
        };
        var assets = baseAssets with { Owner = session.Id, Epoch = account.Epoch, CharacterId = character.Id, Revision = character.Revision };
        var activeRun = new LocalDungeonState(session.Id, account.Epoch, character.Id, LocalDungeonPhase.Ready, 28, [], Seed: 123)
        {
            RunId = Guid.NewGuid()
        };

        await session.SubmitAsync(new SeedStatesCommand(account, assets, activeRun, new LocalChannelState(LocalChannelKind.Town, Ready: true)), default);

        var snap = session.Snapshot;
        var currentAccount = snap.Get<LocalAccountSnapshot>()!;
        Check.True(LocalAradDailyRules.CanUseAradInDungeonBackground(currentAccount, snap));
        Check.True(!LocalAradDailyRules.CanUseAradInLobby(currentAccount, snap));

        if(repeatAtNewPosition is bool fresh)
        {
            var handler=LocalAradRuntimeModule.Routes(directory,catalog,conquest,client110:true,gabrielEnabled:true)
                .Single(route=>route.Key.Opcode==1794).Value;
            var acks=new List<WirePacket>();
            var context=new RouteContext(session,(frame,_)=>
            {
                var packet=PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
                if(packet.Class==1 && packet.Opcode==1794)acks.Add(packet);
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){Client110Bridge=true,AradOnlineSince=now.AddMinutes(-5)};
            async Task Finish(ushort position,bool isNew)
            {
                var command=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,1794,position,false,[1,0,0,0],[]);
                var result=await handler.HandleAsync(command,context with {NativeRequestPosition=position,NativeRequestIsNew=isNew},default);
                Check.Equal("LocalAradRuntimeAccepted",result.Outcome);
            }
            await Finish(10,true);
            var earned=store.CommittedAccount!.Adventure.Points3;
            Check.True(earned>0 && triggers.Passed.OfType<LocalAradGabrielTriggerCommand>().Count()==1);
            await Finish(fresh?(ushort)11:(ushort)10,fresh);
            Check.Equal(2,acks.Count);
            Check.True(acks[0].Body.SequenceEqual(acks[1].Body));
            Check.Equal(earned,session.Snapshot.Get<LocalAccountSnapshot>()!.Adventure.Points3);
            Check.Equal(1,triggers.Passed.OfType<LocalAradGabrielTriggerCommand>().Count());
            return;
        }

        // 活跃副本中：C1794 后台结算应成功，不返回错误码 3（玩家不存在）
        var finishEffect = await session.SubmitAsync(new LocalAradRuntimeCommand(new(1794, 1), 10, true, now.AddMinutes(-5)), default);
        var finishOutcome = (LocalAradRuntimeOutcome)finishEffect.Outcome!;
        Check.Equal((ushort)0, finishOutcome.Error);
        Check.True(finishOutcome.End is { Reason: 1 });
        Check.True(store.CommittedAccount is not null && store.CommittedAccount.Adventure.Arad.Battle is null);
        Check.True(store.CommittedAccount!.Adventure.Points3 > 0);

        // 活跃副本中：C1793 后台巡回续刷（Mode=2）应成功
        var nextEffect = await session.SubmitAsync(new LocalAradRuntimeCommand(
            new(1793, Region: 1, Dungeon: 2, Mode: 2, Difficulty: 0, LimitedGrade: 0, Members: members), 11, true, now.AddMinutes(-5)), default);
        var nextOutcome = (LocalAradRuntimeOutcome)nextEffect.Outcome!;
        Check.Equal((ushort)0, nextOutcome.Error);
        Check.True(store.CommittedAccount.Adventure.Arad.Battle is { Dungeon: 2 });

        // 活跃副本中：C1800/C1876 允许在地下城期间后台执行
        var openOutcome = (LocalAradRuntimeOutcome)(await session.SubmitAsync(new LocalAradRuntimeCommand(new(1800, 0), 12, true, now), default)).Outcome!;
        Check.Equal((ushort)0, openOutcome.Error);
        var watchOutcome = (LocalAradRuntimeOutcome)(await session.SubmitAsync(new LocalAradRuntimeCommand(new(1876, 2), 13, true, now), default)).Outcome!;
        Check.Equal((ushort)0, watchOutcome.Error);

        // 共享组队副本守卫：放行 C1794 / C1793 / C1800 / C1876 / C1805 每日领取 / 加百利触发
        var probe = new ProbeExecutor();
        var guard = new LocalPartyDungeonGuardExecutor(probe);
        await using var partySession = new GameSession(8, new SeedExecutor(guard));
        var partyRun = new LocalDungeonState(partySession.Id, account.Epoch, character.Id, LocalDungeonPhase.Ready, 28, [], Seed: 456)
        {
            RunId = Guid.NewGuid(),
            SharedPartyGeneration = Guid.NewGuid()
        };
        await partySession.SubmitAsync(new SeedStatesCommand(
            account with { OwnerGuid = partySession.Id },
            assets with { Owner = partySession.Id },
            partyRun,
            new LocalChannelState(LocalChannelKind.Town, Ready: true)), default);

        await partySession.SubmitAsync(new LocalAradRuntimeCommand(new(1794, 1), 20, true, now), default);
        await partySession.SubmitAsync(new LocalAradRuntimeCommand(new(1793, Region: 1, Dungeon: 2, Mode: 2, Members: members), 21, true, now), default);
        await partySession.SubmitAsync(new LocalAradGabrielTriggerCommand(), default);
        await partySession.SubmitAsync(new LocalAradRuntimeCommand(new(1800, 0), 22, true, now), default);
        await partySession.SubmitAsync(new LocalAradRuntimeCommand(new(1876, 2), 23, true, now), default);
        await partySession.SubmitAsync(new LocalAradDailyCommand(100, 24, true, now), default);
        Check.Equal(6, probe.Passed.Count);
    }

    private static Task NonLimitedGradeAndZeroProgress()
    {
        var region1 = new LocalAradRegion(1, -1, 1, 50, 10001, 10050, 20001, 20040)
        {
            KingFirst = 100001,
            KingLast = 100050,
            LimitedMaps = [20001, 20002, 20003, 20004, 20040]
        };
        var region2 = new LocalAradRegion(2, 1, 51, 100, 10051, 10100, 20005, 20041)
        {
            KingFirst = 100051,
            KingLast = 100100,
            LimitedMaps = [20005, 20006, 20007, 20008, 20041]
        };
        var exp = ImmutableDictionary.CreateBuilder<int, int>();
        foreach (int id in new[] { 1, 50, 51, 10001, 10051 }) exp.Add(id, 1000);
        var catalog = new LocalAradRuntimeCatalog(
            ImmutableDictionary<int, LocalAradRegion>.Empty.Add(1, region1).Add(2, region2),
            InitialRegion: 1,
            Attributes: [1, 2, 3, 4],
            CharacterAttributes: ImmutableDictionary<(byte, byte), ImmutableArray<byte>>.Empty.Add((0, 0), [1]),
            DungeonExperience: exp.ToImmutable(),
            RegionWeights: ImmutableDictionary<int, (decimal, decimal)>.Empty.Add(1, (1m, 2m)).Add(2, (1m, 2m)),
            StageWeight: 0.1m,
            AttributeWeights: [1.1m, 1.2m, 1.3m, 1.4m],
            StageBonus: ImmutableDictionary<int, int>.Empty,
            LimitedTokens: [100, 150, 200, 250, 300],
            LimitedItems: [1, 2, 3, 4, 5],
            LimitedRewardItem: 10316385u,
            DailyLimitedClears: 1,
            GradePower: [100, 200, 300, 400, 500],
            LevelPower: 10,
            AvatarPower: 10)
        {
            KingWeights = ImmutableDictionary<int, decimal>.Empty.Add(1, 3m).Add(2, 3m)
        };
        var economy = new LocalAradEconomyCatalog(
            ExperienceTables: [[1000u], [1000u]],
            GradeWeights: [100],
            DuplicateCapsules: [1u],
            Normal: [],
            Special: [],
            Choices: [],
            WeeklyGoldPicks: 1u,
            CapsuleMaximum: 1000u,
            CapsuleExperience: 100u,
            Rewards: []);

        var (baseAcc, _) = AvatarServiceTestSeed.Empty();
        var character = baseAcc.Selected!;
        var member = new LocalAradMember(LocalAdventureRules.CandidateGroup, character.Id, 0);
        var unit = new LocalAradUnit(member, character.Name, 5, 0, 0, 1, 0, 1000, 0, 0);
        var roster = new LocalAradRoster([unit], []);
        var now = new DateTimeOffset(2026, 12, 20, 3, 0, 0, TimeSpan.Zero);

        // Existing corrupted progress (Hard=10000 sentinel) should sanitize to 0 and still allow Hard 10001 and Region 2 Normal 51
        var arad = catalog.Refresh(new LocalAradAccountState(TutorialCompleted: true), now, 9);
        arad = arad with { Regions = arad.Regions with { Progress = arad.Regions.Progress.Add(1, new(50, 10000)) } };
        Check.Equal(50, region1.SanitizeProgress(0, arad.Regions.Progress[1].Normal));
        Check.Equal(0, region1.SanitizeProgress(1, arad.Regions.Progress[1].Hard));
        Check.Equal(0, region1.SanitizeProgress(3, arad.Regions.Progress[1].King));
        Check.Equal(50, region1.ClearedStage(0, arad.Regions.Progress[1].Normal));
        Check.Equal(0, region1.ClearedStage(1, arad.Regions.Progress[1].Hard));
        Check.Equal(0, region1.ClearedStage(3, arad.Regions.Progress[1].King));
        Check.Equal(11, region2.ClearedStage(0, 61));
        Check.Equal(50, region2.ClearedStage(0, 100));
        Check.Equal(1, region1.ClearedStage(1, 10001));
        Check.Equal(1, region1.ClearedStage(3, 100001));

        var adventure = baseAcc.Adventure with { Name = "TestTeam", CreatedDate = 20261220, Arad = arad };
        var account = baseAcc with { Adventure = adventure };
        ImmutableArray<LocalAradMember> team = [member, default, default, default];

        // Client carries stale LimitedGrade=1 from prior Limited run into Region 2 Normal (51)
        var startR2 = LocalAradCombat.Apply(account, adventure,
            new(1793, Region: 2, Dungeon: 51, Mode: 0, Difficulty: 0, LimitedGrade: 1, Members: team),
            roster, catalog, economy, now);
        Check.Equal(0, startR2.Adventure.Arad.Battle!.LimitedGrade);
        var endR2 = LocalAradCombat.Apply(account, startR2.Adventure,
            new(1794, Value: 1), roster, catalog, economy, now.AddSeconds(10));
        Check.Equal(51, endR2.Adventure.Arad.Regions.Progress[2].Normal);
        Check.Equal(0, endR2.Adventure.Arad.Regions.Progress[2].Hard);
        Check.Equal(0, endR2.Adventure.Arad.Regions.Progress[2].King);

        // Region 1 Hard stage 1 (10001) with stale LimitedGrade=1 also succeeds and records 10001
        var startR1Hard = LocalAradCombat.Apply(account, endR2.Adventure,
            new(1793, Region: 1, Dungeon: 10001, Mode: 0, Difficulty: 1, LimitedGrade: 1, Members: team),
            roster, catalog, economy, now.AddSeconds(20));
        var endR1Hard = LocalAradCombat.Apply(account, startR1Hard.Adventure,
            new(1794, Value: 1), roster, catalog, economy, now.AddSeconds(30));
        Check.Equal(10001, endR1Hard.Adventure.Arad.Regions.Progress[1].Hard);
        Check.Equal(0, endR1Hard.Adventure.Arad.Regions.Progress[1].King);
        return Task.CompletedTask;
    }
}
