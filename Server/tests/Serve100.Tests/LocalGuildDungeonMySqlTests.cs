using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildDungeonMySqlTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Guild dungeon real MySQL solo native events persist gift UID clear gauge and cold replay",()=>Flow(1,false));
        yield return("Guild dungeon real MySQL two-member native events roll back one trigger and cold-recover one joint clear",()=>Flow(2,true));
        yield return("Guild dungeon real MySQL solo and party lost COMMIT cold-read committed versus uncommitted gifts and gauge",UnknownCommit);
        yield return("Guild dungeon real MySQL progress change between read and locked prepare preserves frozen party clear",ProgressRace);
        yield return("Guild dungeon real MySQL TCP same-guild party enters fights moves and settles once with native packets",()=>Tcp());
        yield return("Guild dungeon real MySQL TCP late native C41 returns every cohort owner and projects both town transitions",()=>Tcp(true));
    }
    private sealed record Seed(LocalSocialParticipant Participant):SessionCommand;
    private sealed record AgeDeath:SessionCommand;
    private sealed class Executor(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Seed seed)return ValueTask.FromResult(new CommandEffect("GuildDungeonSeed",new LocalSocialOutcome("Seeded",
                [seed.Participant.Account,seed.Participant.Assets!,new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=1},new LocalDungeonActorSpace(context.SessionId,5000)])));
            if(command is AgeDeath)
            {
                var run=context.Snapshot.Get<LocalDungeonState>()!;
                return ValueTask.FromResult(new CommandEffect("GuildDeathTestClock",new LocalSocialOutcome("Aged",[run with
                    {Death=run.Death! with{Started=Stopwatch.GetTimestamp()-60*Stopwatch.Frequency}}])));
            }
            return inner.ExecuteAsync(command,context,token);
        }
    }
    private static ICommandExecutor Graph(ILocalEntryStore entry,ILocalAssetsStore assets,ILocalGuildDungeonStore guild,LocalGuildPartyDungeonTests.Catalog catalog)
    {
        ICommandExecutor executor=new LocalDungeonExecutor(entry,new LocalGuildPartyDungeonTests.Towns(),catalog,new FoundationExecutor(),assets,
            clientDelegatedCombat:false,guildStore:guild,guildCatalog:catalog);
        executor=new LocalDungeonCombatExecutor(assets,new LocalGuildPartyDungeonTests.Quests(),new LocalGuildPartyDungeonTests.Progression(),
            new LocalGuildPartyDungeonTests.Experience(),executor,true,new LocalGuildPartyDungeonTests.Drops(),enableServerQuestDropRolls:false,nativeDropOnly:true);
        executor=new LocalDungeonPickupExecutor(assets,executor);executor=new LocalRevivalExecutor(assets,executor);
        return new LocalDungeonSettlementExecutor(entry,assets,executor,guildStore:guild,guildCatalog:catalog,
            guildGrowth:new LocalGuildPartyDungeonTests.Growth(),guildItems:new LocalGuildPartyDungeonTests.Items());
    }
    private sealed class Fixture(MySqlTestDatabase database,MySqlWriteLease lease,CancellationToken token):IAsyncDisposable
    {
        public MySqlTestDatabase Database=>database;
        public LocalGuildPartyDungeonTests.Catalog Catalog {get;}=new();
        public LocalPartyWorld World {get;}=new();
        public MySqlStateStore Store=null!;
        public FaultingGuildStore Gateway=null!;
        public List<GameSession> Sessions {get;}=[];
        public GameSession? Contributor;
        public LocalPartyDungeonCoordinator Coordinator=null!;
        public LocalPartyIdentity Identity(int index)=>LocalPartyIdentity.CaptureSelection(Sessions[index],19)!;
        public LocalAccountSnapshot Account(int index)=>Sessions[index].Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalAssetsSnapshot Assets(int index)=>Sessions[index].Snapshot.Get<LocalAssetsSnapshot>()!;
        public LocalDungeonState Run(int index)=>Sessions[index].Snapshot.Get<LocalDungeonState>()!;
        public MySqlStateStore Cold()
        {
            var store=LocalGuildMembershipMySqlTests.Store(lease);store.BindGuildGrowthDefinition(new LocalGuildPartyDungeonTests.Growth().Definition);
            store.BindGuildDungeonResources(Catalog.Resources);return store;
        }
        public async Task Sql(string sql)
        {await using var db=await database.Factory.OpenAsync(token);using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync(token);}
        public async Task<string> Facts()
        {
            var people=new List<LocalSocialParticipant>();foreach(var session in Sessions)people.Add(await Store.ReadSocialParticipantAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,token));
            return JsonSerializer.Serialize(new{People=people,Guild=await Store.ReadGuildAsync(Account(0),token)});
        }
        public async Task<IModuleOutcome> Call(int index,SessionCommand command)
        {
            if(Sessions.Count==1)
            {
                var outcome=(await Sessions[index].SubmitAsync(command,token)).Outcome??throw new InvalidDataException("No solo outcome");
                Check.True(outcome.Status is not ("Rejected" or "PersistenceFailure" or "LeaseLost"),$"{command.GetType().Name}: {outcome.Status}");return outcome;
            }
            var result=await Coordinator.ExecuteAsync(Identity(index),command,token);Check.True(result.Accepted,result.Reason??result.Status);
            return result.Members.FirstOrDefault(p=>p.Identity.Character==Identity(index).Character)?.Outcome
                ??result.Members.FirstOrDefault()?.Outcome??new LocalSocialOutcome(result.Status,[]);
        }
        public async Task Enter()
        {
            await Call(0,new LocalDungeonSelectCommand(0));await Call(0,new LocalDungeonEnterCommand(8500,true,0){Difficulty=2});
            for(int i=0;i<Sessions.Count;i++)await Call(i,new LocalDungeonLoadedCommand());
        }
        public async Task Boss()
        {
            await Call(Sessions.Count-1,LocalGuildPartyDungeonTests.Death(Run(0).ActorFirst,Identity(0).Character));
            var body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,LocalDungeonDropRules.ObjectKey(Run(0).ActorFirst,0));
            await Call(0,new LocalDungeonPickupCommand(BinaryPrimitives.ReadUInt32LittleEndian(body),body.ToImmutableArray()));
            await Call(0,new LocalDungeonMoveCommand(1,0));for(int i=0;i<Sessions.Count;i++)await Call(i,new LocalDungeonLoadedCommand());
            ushort actor=LocalDungeonNavigation.ActorBase(Run(0));await Call(0,LocalGuildPartyDungeonTests.Death(actor,Identity(0).Character));
            byte[] confirmation=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmation,Identity(0).Character);BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),actor);
            await Call(0,new LocalDungeonBossConfirmationCommand(actor,Identity(0).Character,confirmation.ToImmutableArray()));
        }
        public async Task ContributorClear()
        {
            var session=Contributor??throw new InvalidOperationException("No independent guild contributor");
            async Task Apply(SessionCommand command){var result=await session.SubmitAsync(command,token);Check.True(result.Outcome?.Status is not ("Rejected" or "PersistenceFailure"),result.Outcome?.Status??"Missing contributor result");}
            await Apply(new LocalDungeonSelectCommand(0));await Apply(new LocalDungeonEnterCommand(8500,true,0){Difficulty=2});await Apply(new LocalDungeonLoadedCommand());
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;var run=session.Snapshot.Get<LocalDungeonState>()!;
            await Apply(LocalGuildPartyDungeonTests.Death(run.ActorFirst,account.Selected!.Id));await Apply(new LocalDungeonMoveCommand(1,0));await Apply(new LocalDungeonLoadedCommand());
            run=session.Snapshot.Get<LocalDungeonState>()!;ushort boss=LocalDungeonNavigation.ActorBase(run);await Apply(LocalGuildPartyDungeonTests.Death(boss,account.Selected!.Id));
            byte[] confirmation=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmation,account.Selected.Id);BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),boss);
            await Apply(new LocalDungeonBossConfirmationCommand(boss,account.Selected.Id,confirmation.ToImmutableArray()));await Apply(Result());
        }
        public static LocalDungeonPlayResultCommand Result(){var body=new byte[42];body[10]=5;return new(5,body.ToImmutableArray());}
        public async ValueTask DisposeAsync()
        {foreach(var session in Sessions)await session.DisposeAsync();if(Contributor is not null)await Contributor.DisposeAsync();await World.DisposeAsync();await lease.DisposeAsync();await database.DisposeAsync();}
        public static async Task<Fixture> Create(int count,CancellationToken token,bool contributor=false)
        {
            var database=await MySqlTestDatabase.CreateAsync(token);var lease=await MySqlLocalEntryTests.Activate(database);var f=new Fixture(database,lease,token);
            f.Store=f.Cold();f.Gateway=new(f.Store);var people=new List<LocalSocialParticipant>();
            for(int i=0;i<count+(contributor?1:0);i++)
            {
                var session=new GameSession(32,new Executor(Graph(f.Store,f.Store,f.Gateway,f.Catalog)));if(i<count)f.Sessions.Add(session);else f.Contributor=session;
                var person=await LocalGuildMembershipMySqlTests.Create(f.Store,session.Id,"cloud:"+(610+i),"GdSql"+i,token);
                var character=person.Account.Selected! with{Level=100,Gameplay=person.Account.Selected!.Gameplay with
                    {Progression=person.Account.Selected.Gameplay.Progression with{FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}}};
                using(var ready=await f.Store.PrepareGameplayChangeAsync(person.Account,person.Assets!,character,person.Assets!,token))
                {ready.Commit();person=new(ready.ProposedAccount,ready.ProposedAssets);}
                character=person.Account.Selected! with{Town=8,Area=2,Revision=checked(person.Account.Selected!.Revision+1)};
                using(var location=await f.Store.PrepareSaveAsync(person.Account,person.Account with{Selected=character,Characters=[character]},false,token))
                {location.Commit();person=new(location.Proposed,await f.Store.ReadAssetsAsync(location.Proposed,token));}people.Add(person);
            }
            using(var guild=await f.Store.PrepareGuildCreateAsync(people[0].Account,people[0].Assets!,"GdSql",LocalGuildMembershipMySqlTests.Definition,token))
            {guild.Commit();people[0]=new(guild.ProposedAccount,guild.ProposedAssets);}
            for(int i=1;i<people.Count;i++)
            {
                var guild=(await f.Store.ReadGuildAsync(people[0].Account,token))!;
                using var joined=await f.Store.PrepareGuildLifecycleAsync(new(guild,people[0].Account.Selected!.Id,people[i].Account.Selected!.Id,
                    LocalGuildLifecycleOperation.Join,0,people.ToImmutableArray()),token);joined.Commit();
                people=joined.ProposedParticipants.ToList();
            }
            for(int i=0;i<count;i++)await f.Sessions[i].SubmitAsync(new Seed(people.Single(p=>p.Account.OwnerGuid==f.Sessions[i].Id)),token);
            if(f.Contributor is not null)await f.Contributor.SubmitAsync(new Seed(people.Single(p=>p.Account.OwnerGuid==f.Contributor.Id)),token);
            for(int i=1;i<count;i++)
            {Check.True((await f.World.InviteAsync(f.Identity(0),f.Identity(i),1,token)).Accepted);Check.True((await f.World.AnswerAsync(f.Identity(i),f.Identity(0).Character,true,token)).Accepted);}
            f.Coordinator=new(f.World,f.Store,f.Store,f.Store,new LocalGuildPartyDungeonTests.Towns(),f.Catalog,peerReady:_=>true,
                guildEventPlannerFactory:(assets,guild)=>Graph(f.Store,assets,guild,f.Catalog),guildPartyStore:f.Gateway,guildStore:f.Gateway,guildCatalog:f.Catalog);
            return f;
        }
    }
    private static async Task Flow(int count,bool rollback)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;await using var f=await Fixture.Create(count,token,contributor:rollback);
        await f.Enter();await f.Boss();string before=await f.Facts();
        if(rollback)
        {
            await f.Sql("CREATE TRIGGER guild_dungeon_fail BEFORE INSERT ON local_guild_progress_receipts FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='guild clear rollback'");
            try
            {
                var rejected=await f.Coordinator.ExecuteAsync(f.Identity(0),Fixture.Result(),token);Check.True(!rejected.Accepted);
                Check.Equal(before,await f.Facts());Check.True(f.Sessions.All(s=>s.Snapshot.Active));
            }
            finally{await f.Sql("DROP TRIGGER guild_dungeon_fail");}
            // A different real member clears while the party retains its
            // frozen C46 after rollback. Retry must credit current progress
            // while preserving the first party's original reward and body.
            await f.ContributorClear();
        }
        await f.Call(0,Fixture.Result());var guild=(await f.Store.ReadGuildDungeonAsync(f.Account(0),token)).Progress;
        Check.Equal((uint)((count+(rollback?1:0))*150),guild.DungeonGauges[8500]);Check.Equal((uint)((count+(rollback?1:0))*10),guild.GuildPoints);Check.Equal(rollback?2L:1L,guild.Revision);
        for(int i=0;i<count;i++)
        {Check.Equal(1U,f.Assets(i).Items.Single(item=>item.Template.TemplateId==500).Count);Check.True(f.Assets(i).Items.All(item=>item.InstanceId!=Guid.Empty));}
        string facts=await f.Facts();await f.Call(count-1,Fixture.Result());Check.Equal(facts,await f.Facts());
        await f.Database.Factory.ClearPoolAsync();var cold=f.Cold();
        Check.True(LocalGuildGrowthRules.Same(guild,(await cold.ReadGuildDungeonAsync(f.Account(0),token)).Progress));
        for(int i=0;i<count;i++)Check.True(LocalItemRules.SameAssets(f.Assets(i),await cold.ReadAssetsAsync(f.Account(i),token)));
    }
    private static async Task UnknownCommit()
    {
        foreach(int count in new[]{1,2})foreach(bool committed in new[]{false,true})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;await using var f=await Fixture.Create(count,token);
            await f.Enter();await f.Boss();var accounts=Enumerable.Range(0,count).Select(f.Account).ToArray();var assets=Enumerable.Range(0,count).Select(f.Assets).ToArray();f.Gateway.UnknownCommit=committed;
            Exception? observed=null;try{await f.Call(0,Fixture.Result());}catch(Exception error){observed=error;}
            Check.True(observed is not null&&observed is not LocalEntryPersistenceException);Check.True(f.Sessions.All(s=>!s.Snapshot.Active));
            var original=typeof(MySqlWriteTransaction).GetField("_commitFailure",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.Gateway.Transaction!);
            Check.True(ReferenceEquals(original,observed));await f.Database.Factory.ClearPoolAsync();var cold=f.Cold();
            for(int i=0;i<count;i++)
            {
                var latest=await cold.ReadLocalEntryAsync(accounts[i].OwnerGuid,accounts[i].Epoch,token);
                var restored=await cold.ReadSocialParticipantAsync(latest,token);var progress=(await cold.ReadGuildDungeonAsync(restored.Account,token)).Progress;
                Check.Equal(committed?(uint)(count*150):0U,progress.DungeonGauges.GetValueOrDefault(8500U));
                Check.Equal(committed?1U:0U,restored.Assets!.Items.Where(item=>item.Template.TemplateId==500).Aggregate(0U,(sum,row)=>sum+row.Count));
                Check.Equal(assets[i].Gold,restored.Assets.Gold);
            }
        }
    }
    private static async Task ProgressRace()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var f=await Fixture.Create(2,token,contributor:true);await f.Enter();await f.Boss();
        f.Gateway.BeforePartyClearPrepare=f.ContributorClear;
        var rejected=await f.Coordinator.ExecuteAsync(f.Identity(0),Fixture.Result(),token);
        Check.True(!rejected.Accepted);Check.True(f.Sessions.All(s=>s.Snapshot.Active));
        Check.True(f.Sessions.All(s=>s.Snapshot.Get<LocalAssetsSnapshot>()!.Items.All(item=>item.Template.TemplateId!=500)));
        Check.Equal(150U,(await f.Store.ReadGuildDungeonAsync(f.Account(0),token)).Progress.DungeonGauges[8500]);
        await f.Call(0,Fixture.Result());var progress=(await f.Store.ReadGuildDungeonAsync(f.Account(0),token)).Progress;
        Check.Equal(450U,progress.DungeonGauges[8500]);Check.Equal(30U,progress.GuildPoints);Check.Equal(2L,progress.Revision);
        Check.True(f.Sessions.All(s=>s.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(item=>item.Template.TemplateId==500).Count==1));
        string facts=await f.Facts();await f.Call(1,Fixture.Result());Check.Equal(facts,await f.Facts());
        await f.Database.Factory.ClearPoolAsync();var cold=f.Cold();
        Check.True(LocalGuildGrowthRules.Same(progress,(await cold.ReadGuildDungeonAsync(f.Account(0),token)).Progress));
    }
    private sealed class FaultingGuildStore(MySqlStateStore store):ILocalGuildDungeonStore,ILocalGuildPartyDungeonStore
    {
        public bool? UnknownCommit;public MySqlWriteTransaction? Transaction;public Func<Task>? BeforePartyClearPrepare;
        private void CorruptCommit(object prepared)
        {
            if(UnknownCommit is not {} commit)return;
            Transaction=(MySqlWriteTransaction)prepared.GetType().GetFields(BindingFlags.Instance|BindingFlags.NonPublic).Single(f=>f.FieldType==typeof(MySqlWriteTransaction)).GetValue(prepared)!;
            if(commit)Transaction.Transaction.Commit();else Transaction.Transaction.Rollback();
        }
        public ValueTask<LocalGuildDungeonSnapshot> ReadGuildDungeonAsync(LocalAccountSnapshot a,CancellationToken t)=>store.ReadGuildDungeonAsync(a,t);
        public ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot a,CancellationToken t)=>store.ReadGuildAsync(a,t);
        public ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot a,string n,CancellationToken t)=>store.GuildNameAvailableAsync(a,n,t);
        public ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,string n,LocalGuildDefinition d,CancellationToken t)=>store.PrepareGuildCreateAsync(a,b,n,d,t);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonEntryAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalCharacter c,LocalAssetsSnapshot n,LocalGuildDungeonEntryPlan p,CancellationToken t)=>store.PrepareGuildDungeonEntryAsync(a,b,c,n,p,t);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonClearAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalCharacter c,LocalAssetsSnapshot n,LocalGuildDungeonClearPlan p,CancellationToken t)
        {var write=await store.PrepareGuildDungeonClearAsync(a,b,c,n,p,t);CorruptCommit(write);return write;}
        public async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareGuildPartyDungeonAsync(LocalGuildPartyDungeonWritePlan p,CancellationToken t)
        {
            if(p.Members.Any(m=>m.Clear is not null)&&BeforePartyClearPrepare is {} before)
            {BeforePartyClearPrepare=null;await before();}
            var write=await store.PrepareGuildPartyDungeonAsync(p,t);if(p.Members.Any(m=>m.Clear is not null))CorruptCommit(write);return write;
        }
    }
    private static async Task Tcp(bool lateCoin=false)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;await using var f=await Fixture.Create(2,token);
        await using var partyHost=new LocalPartyDungeonHost(f.World,f.Coordinator);
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes=new ushort[]{15,16,37,40,41,45}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Entry(partyHost)));
        routes=LocalDungeonCombatModule.Routes(routes,new LocalGuildPartyDungeonTests.Quests());routes=LocalDungeonDropsModule.Routes(routes);routes=LocalDungeonSettlementModule.Routes(routes);
        routes=new LocalGuildDungeonModule(f.Coordinator,f.Gateway,f.Catalog,new LocalGuildPartyDungeonTests.Quests()).Routes(routes);
        var sessions=new Queue<GameSession>(f.Sessions);var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,MaximumConnections=2,ReceiveQueueCapacity=32,SendQueueCapacity=128,SessionQueueCapacity=32},
            new RouteRegistry(routes),sink,NullLogger.Instance,()=>sessions.Dequeue(),socialTownPresence:false);
        await server.StartAsync(token);using var left=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var right=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        await left.ConnectAsync(IPAddress.Loopback,server.GamePort,token);await right.ConnectAsync(IPAddress.Loopback,server.GamePort,token);
        await Check.Eventually(()=>server.ActiveConnections==2);ushort sequence=1;
        async Task Send(Socket socket,ushort opcode,byte[] body){byte[] bytes=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence++,body);int at=0;while(at<bytes.Length)at+=await socket.SendAsync(bytes.AsMemory(at),SocketFlags.None,token);}
        async Task<WirePacket> Until(Socket socket,ushort opcode)
        {
            using var waiting=CancellationTokenSource.CreateLinkedTokenSource(token);waiting.CancelAfter(TimeSpan.FromSeconds(15));var seen=new List<ushort>();
            try{for(int i=0;i<64;i++)
            {
                var head=new byte[16];await Exact(socket,head,waiting.Token);int length=BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(3));Check.True(length is >=16 and <=1048576);
                var bytes=new byte[length];head.CopyTo(bytes,0);await Exact(socket,bytes.AsMemory(16),waiting.Token);var packet=PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);seen.Add(packet.Opcode);
                if(lateCoin&&socket==left)Check.True(packet is not {Class:1,Opcode:41},"A nonrequesting guild member received another player's revival ACK");
                if(packet.Opcode==opcode)return packet;
            }}catch(Exception error)when(error is OperationCanceledException or EndOfStreamException)
            {throw new InvalidDataException($"Waiting for guild TCP opcode {opcode}; received {string.Join(',',seen)}; failures {string.Join(';',sink.Traces.Where(t=>t.Outcome=="ConnectionFailure").Select(t=>t.Detail))}",error);}
            throw new InvalidDataException("Expected guild TCP notification "+opcode);
        }
        async Task Exact(Socket socket,Memory<byte> bytes,CancellationToken waiting){int at=0;while(at<bytes.Length){int n=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,waiting);if(n==0)throw new EndOfStreamException();at+=n;}}
        await Send(left,15,new byte[4]);await Until(left,27);await Until(right,27);
        var enter=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(enter,8500);enter[4]=2;await Send(left,16,enter);await Until(left,120);await Until(right,120);
        await Send(left,37,new byte[8]);await Until(left,37);await Send(right,37,new byte[8]);await Until(right,37);
        await Check.Eventually(()=>f.Run(0).Phase==LocalDungeonPhase.Ready&&f.Run(1).Phase==LocalDungeonPhase.Ready);
        if(lateCoin)
        {
            var death=new byte[6];BinaryPrimitives.WriteUInt16LittleEndian(death,1);BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(2),1);BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),f.Identity(1).Character);
            await Send(right,40,death);await Until(right,32);await Check.Eventually(()=>f.Run(1).Death is not null);
            await f.Sessions[1].SubmitAsync(new AgeDeath(),token);var coins=f.Sessions.Select(s=>s.Snapshot.Get<LocalAssetsSnapshot>()!.Coin).ToArray();
            var revive=new byte[2];BinaryPrimitives.WriteUInt16LittleEndian(revive,f.Identity(1).Character);await Send(right,41,revive);
            // One expired member cannot withdraw a surviving party. Only the
            // requester receives the failed C41, and no coin is spent.
            var denied=await Until(right,41);
            Check.Equal((byte)1,denied.Class);
            Check.Bytes(LocalRevivalPackets.Rejected(),denied.Body);
            Check.True(f.Run(0).Death is null && f.Run(1).Death is not null && f.Coordinator.For(f.Identity(0)) is not null);
            for(int i=0;i<2;i++)Check.Equal(coins[i],f.Assets(i).Coin);
            BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),f.Identity(0).Character);
            await Send(left,40,death);
            await Check.Eventually(()=>f.Run(0).Death is not null);
            await f.Sessions[0].SubmitAsync(new AgeDeath(),token);
            await Send(right,41,revive);
            await Until(left,23);await Until(left,24);await Until(right,23);await Until(right,24);
            Check.True(f.Sessions.All(s=>s.Snapshot.Active&&s.Snapshot.Get<LocalDungeonState>()?.Phase==LocalDungeonPhase.Idle));
            Check.True(f.Coordinator.For(f.Identity(0)) is null);for(int i=0;i<2;i++)Check.Equal(coins[i],f.Assets(i).Coin);
            await f.Database.Factory.ClearPoolAsync();var cold=f.Cold();for(int i=0;i<2;i++)Check.True(LocalItemRules.SameAssets(f.Assets(i),await cold.ReadAssetsAsync(f.Account(i),token)));
            Check.Equal(0,sink.Count("ConnectionFailure"));await server.StopAsync();return;
        }
        await Send(right,39,LocalGuildPartyDungeonTests.Death(f.Run(0).ActorFirst,f.Identity(0).Character).CompleteBody.ToArray());await Until(left,38);await Until(right,38);
        var move=new byte[64];move[0]=1;await Send(left,45,move);await Until(left,29);await Until(right,29);
        await Send(left,37,new byte[8]);await Until(left,37);await Send(right,37,new byte[8]);await Until(right,37);
        await Check.Eventually(()=>f.Run(0).Phase==LocalDungeonPhase.Ready&&f.Run(1).Phase==LocalDungeonPhase.Ready);
        ushort boss=LocalDungeonNavigation.ActorBase(f.Run(0));await Send(left,39,LocalGuildPartyDungeonTests.Death(boss,f.Identity(0).Character).CompleteBody.ToArray());await Until(left,38);await Until(right,38);
        byte[] confirmation=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmation,f.Identity(0).Character);BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),boss);
        await Send(left,117,confirmation);await Until(left,31);await Until(right,31);await Send(left,46,Fixture.Result().CompleteBody.ToArray());
        await Until(left,35);await Until(right,35);await Until(left,731);await Until(right,731);
        Check.Equal(300U,(await f.Store.ReadGuildDungeonAsync(f.Account(0),token)).Progress.DungeonGauges[8500]);
        Check.True(f.Sessions.All(s=>s.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Any(i=>i.Template.TemplateId==500&&i.InstanceId!=Guid.Empty)));
        Check.Equal(0,sink.Count("ConnectionFailure"));await server.StopAsync();
    }
    private sealed class Entry(LocalPartyDungeonHost host):IFrameHandler
    {public async ValueTask<RouteResult> HandleAsync(WirePacket p,RouteContext c,CancellationToken t)=>await host.HandleAsync(p,c,t)??throw new InvalidDataException("Shared guild entry was not routed");}
}
