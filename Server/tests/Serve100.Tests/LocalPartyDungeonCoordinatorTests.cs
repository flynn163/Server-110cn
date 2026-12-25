using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalPartyDungeonCoordinatorTests
{
    private static Task ProtocolIsolation()
    {
        var legacy=PartyDungeonWire.Client100;
        var bridge=PartyDungeonWire.Client110;
        Check.Bytes([0,4],legacy.SelectFailure());
        Check.Bytes([0,4,0],bridge.SelectFailure());
        var enter=new byte[21];
        BinaryPrimitives.WriteUInt32LittleEndian(enter,100003126);
        enter[5]=61;
        Check.True(bridge.Enter(enter) is LocalDungeonEnterCommand {NormalOptions:true,ChallengeStage:61});
        Check.True(legacy.Enter(enter) is LocalDungeonEnterCommand {NormalOptions:false});
        foreach(int length in new[]{64,100,118})
        {
            var body=new byte[length];
            body[0]=3;body[1]=4;body[10]=1;
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,45,77,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            var valid=length==118?bridge:legacy;
            var other=length==118?legacy:bridge;
            Check.True(valid.Move(packet) is LocalDungeonMoveCommand {X:3,Y:4,Layer:true,Sequence:77});
            Check.Throws<ProtocolException>(()=>other.Move(packet));
        }
        return Task.CompletedTask;
    }

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Party 100 and 110 selectors, entry options and movement lengths stay isolated",ProtocolIsolation);
        yield return ("Ordinary party rollback never leaks a draft kill or rerolls a frozen settlement",()=>OrdinaryCombat(4,rollback:true));
        yield return ("Party load two teams share the world but never kills, loot or settlement",()=>MeasureTeams(2,1));
        yield return ("Party dungeon equal count coordinate drift cannot advance loading",RejectCoordinateDrift);
        yield return ("Ordinary party simultaneous death and settlement replays keep one shared world",()=>OrdinaryCombat(4,raceReports:true));
        yield return ("110CN Wisdom gate350 party admission preserves personal tickets shared reward plans and replay",()=>WisdomAdmission(LocalWisdomRules.Client110Gate));
        yield return ("Ordinary party combat shares deaths drops and settlement without special dungeon identity",()=>OrdinaryCombat(2));
        yield return ("Grandine gate 19 admits a pair and shares ordinary combat through settlement",()=>OrdinaryCombat(2,grandine:true));
        yield return ("Grandine four-player party shares the ordinary boss and retains separate card claims",()=>OrdinaryCombat(4,grandine:true));
        yield return ("Arbitrator party validates each mist payment and settles both pillar phases once",()=>ArbitratorParty(350,2));
        yield return ("Arbitrator four-player party keeps each gauge independent",()=>ArbitratorParty(351,4));
        if(Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is {Length:>0} path
            &&Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") is {Length:>0} profile)
            yield return ("Arbitrator actual PVF party selectors, material cost and shared entry",()=>ArbitratorPartyResources(path,profile));
        yield return ("Party dungeon Storm Wrath normal variants preserve member fame costs and shared loading",StormWrathParty);
        yield return ("Party dungeon Storm Wrath early peer score waits for boss confirmation without notice or duplicate settlement",()=>OrdinaryCombat(2,storm:true));
        yield return ("Ordinary party combat captain disconnect releases loading and survivor keeps card and loot rights",()=>OrdinaryCombat(2,departure:true));
        yield return ("Ordinary party combat C42 removes one fighter and three finish in their original slots",()=>OrdinaryCombat(4,departure:true));
        yield return ("Ordinary party combat simultaneous captain and member exits preserve remaining run",()=>OrdinaryCombat(4,departure:true,concurrent:true));
        yield return ("Ordinary party combat explicit C13 leaves and survivors finish",()=>OrdinaryCombat(4,departure:true,opcode:13));
        yield return ("Ordinary party combat C14 leader may remove a teammate but cannot kick self",()=>OrdinaryCombat(4,departure:true,opcode:14));
        yield return ("Ordinary party combat last explicit C13 removes the singleton party",()=>OrdinaryCombat(2,departure:true,last:13));
        yield return ("Ordinary party combat last C42 returns to town keeping the singleton party",()=>OrdinaryCombat(2,departure:true,last:42));
        yield return ("Ordinary party combat four members preserve individual card slots and shared completion",()=>OrdinaryCombat(4));
        yield return ("Wisdom party admission preserves member ticket choice, difficulty, personal rewards and replay",WisdomAdmission);
        yield return ("Wisdom party four members must all qualify and receive their own costs, map and receipt",WisdomFourMembers);
        yield return ("Party dungeon two members share one run seed room and actor allocation in one commit",()=>Entry(2));
        yield return ("Party dungeon defers unprepared luck resources and resolves one policy for each cohort command",DeferredLuck);
        yield return ("Party dungeon four members share one run and every account is charged once",()=>Entry(4));
        yield return ("Party dungeon rejects nonleader and missing current peer registration without writes",Authority);
        yield return ("Party dungeon last member fatigue rejection never charges another member",LastMemberFailure);
        yield return ("Party dungeon stale peer lease retires only that peer and returns the valid requester",PeerLeaseLost);
        yield return ("Party dungeon default admission requires real owner bound peer endpoint state",DefaultPeerReadiness);
        yield return ("Party dungeon complete transaction rollback publishes no run or member revision",Rollback);
        yield return ("Party dungeon uncertain commit preserves original exception and retires all owners",UnknownCommit);
        yield return ("Party dungeon cancelled preparation resumes every original owner without publication",Cancelled);
        yield return ("Party dungeon cancelled reservation acquisition releases every earlier owner barrier",CancelledReservation);
        yield return ("Party dungeon concurrent repeated entry commits the complete cohort once",ConcurrentEntry);
        yield return ("Party dungeon loading releases everyone only after the last member and never twice",Loading);
        yield return ("Party dungeon room transition charges first visits together and replays without charging",Movement);
        yield return ("Party dungeon rejects resource scene divergence and explicit solo limits",Resources);
        yield return ("Party dungeon selects Storm Lane with its fixed difficulty for every member",StormLaneSelection);
        yield return ("Party dungeon selector keeps ordinary maps with nonzero fixed difficulty and challenge stage",FixedDifficultySelection);
        yield return ("Party dungeon Storm Lane chooses a route outside every member's recent history",StormLaneRecentHistory);
        yield return ("Party dungeon frozen cohort rejects membership drift and closes survivor views",CohortDrift);
        yield return ("Party dungeon disconnect retires shared state and returns remaining original owners",Disconnected);
        yield return ("Party dungeon bounded loading timeout is fenced by run and room generation",Timeout);
        yield return ("Party dungeon loading command past deadline returns the whole cohort",ExpiredCommand);
        yield return ("Party dungeon direct solo combat pickup and settlement cannot mutate member projections",Guard);
        yield return ("Shared dungeon allows personal queries while pass claims and town travel keep native refusals",GuardSideActions);
        yield return ("Party dungeon scene control echoes kind0 kind1 and kind3 without writes and rejects unsupported kinds",PartySceneControl);
    }
    private static async Task PartySceneControl()
    {
        await using var f=await Fixture.Create(2);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSceneControlCommand(0,1))).Accepted);
        Check.True((await f.Enter()).Accepted);
        int commits=f.Store.Commits;
        foreach(bool ready in new[]{false,true})
        {
            if(ready)foreach(var p in f.Players)Check.True((await f.Coordinator.ExecuteAsync(p.Identity,new LocalDungeonLoadedCommand())).Accepted);
            foreach(byte kind in new byte[]{0,1,3})
            foreach(byte state in new byte[]{0,1})
            {
                var result=await f.Coordinator.ExecuteAsync(f.Players[1].Identity,new LocalDungeonSceneControlCommand(state,kind));
                Check.True(result.Accepted,result.Reason??"Party scene control rejected");
                Check.Equal(2,result.Members.Length);
                foreach(var member in result.Members)
                {
                    var outcome=(LocalDungeonOutcome)member.Outcome;
                    Check.Equal(LocalDungeonStatus.SceneControl,outcome.Result);
                    Check.Equal(state,outcome.SceneControlState);
                    Check.Equal(kind,outcome.SceneControlKind);
                }
            }
            Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSceneControlCommand(2,1))).Accepted);
            Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonSceneControlCommand(1,2))).Accepted);
        }
        Check.Equal(commits,f.Store.Commits);
    }
    private static async Task DeferredLuck()
    {
        await using var f=await Fixture.Create(2);bool ready=false;int reads=0;
        var coordinator=new LocalPartyDungeonCoordinator(f.World,f.Store,f.Store,f.Store,new Towns(),f.Catalog,
            peerReady:_=>true,luckProvider:()=>{if(!ready)throw new InvalidOperationException("Resource warmup has not completed");reads++;return null;});
        Check.Equal(0,reads);ready=true;
        Check.True((await coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0))).Accepted);
        Check.Equal(1,reads);
        Check.True((await coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(42,true,0))).Accepted);
        Check.Equal(2,reads);Check.Equal(1,f.Store.Commits);
    }
    private static async Task Entry(int count)
    {
        await using var f=await Fixture.Create(count);
        var result=await f.Enter();Check.True(result.Accepted,result.Reason??"entry failed");
        Check.Equal(count,result.Members.Length);Check.Equal(1,f.Store.Commits);
        var canonical=f.Coordinator.For(f.Leader)!.Run;
        Check.True(canonical.RunId!=Guid.Empty);Check.Equal((byte)count,canonical.PartyMemberCount);
        Check.Equal((ushort)5000,canonical.ActorFirst);
        foreach(var player in f.Players)
        {
            var run=player.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.Equal(canonical.RunId,run.RunId);Check.Equal(canonical.Seed,run.Seed);
            Check.True(ReferenceEquals(canonical.Definition,run.Definition));
            Check.Equal(canonical.ActorFirst,run.ActorFirst);Check.Equal(player.Account.OwnerGuid,run.Owner);
            Check.Equal(player.Identity.Character,run.CharacterId);Check.Equal(LocalDungeonPhase.Loading,run.Phase);
            Check.Equal((ushort)155,player.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(2L,player.Account.Selected.Revision);
            Check.True(player.Session.Snapshot.Get<LocalDungeonActorSpace>()!.NextActor>5000);
            Check.True(run.Current(player.Account));
        }
        var replay=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(42,true,0));
        Check.True(replay.Accepted);Check.Equal("EntryReplay",replay.Status);Check.Equal(1,f.Store.Commits);
    }
    private static async Task Authority()
    {
        await using var f=await Fixture.Create(2);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Players[1].Identity,new LocalDungeonSelectCommand(0))).Accepted);
        Check.True((await f.Select()).Accepted);f.PeerReady=false;
        var entry=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(42,true,0));
        Check.True(!entry.Accepted);Check.Equal(0,f.Store.Prepares);
        Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Selecting));
    }
    private static async Task LastMemberFailure()
    {
        await using var f=await Fixture.Create(4);await f.Players[^1].Change(c=>c with
            {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=0}}},f.Store);
        await f.Select();var before=f.Players.Select(p=>p.Account).ToArray();
        var entry=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(42,true,0));
        Check.True(!entry.Accepted);Check.Equal(0,f.Store.Prepares);Check.Equal(0,f.Store.Commits);
        for(int i=0;i<before.Length;i++)Check.True(ReferenceEquals(before[i],f.Players[i].Account));
    }
    private static async Task PeerLeaseLost()
    {
        await using var f=await Fixture.Create(2);await f.Select();
        var peer=f.Players[1];var durable=f.Store.Accounts[peer.Account.Account];
        f.Store.Accounts[peer.Account.Account]=durable with {Account=durable.Account with {Epoch=2}};
        var entry=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(42,true,0));
        Check.True(!entry.Accepted);Check.Equal("PeerLeaseLost",entry.Status);Check.Equal(1,entry.Members.Length);
        Check.True(!peer.Session.Snapshot.Active&&f.Leader.Session.Snapshot.Active);
        Check.True(f.Coordinator.For(f.Leader) is null);Check.Equal(0,f.Store.Commits);
        Check.Equal(LocalDungeonPhase.Idle,f.Leader.Session.Snapshot.Get<LocalDungeonState>()!.Phase);
        await f.Players[0].Publish(f.Players[0].Account);
    }
    private static async Task DefaultPeerReadiness()
    {
        await using var f=await Fixture.Create(2);await f.Select();
        var coordinator=new LocalPartyDungeonCoordinator(f.World,f.Store,f.Store,f.Store,new Towns(),f.Catalog);
        var command=new LocalDungeonEnterCommand(42,true,0);
        Check.True(!(await coordinator.ExecuteAsync(f.Leader,command)).Accepted);
        foreach(var player in f.Players)
            await player.Publish(new LocalPartyPeerState(player.Account.OwnerGuid,player.Account.Epoch,
                new(0x0100007F,0x0100007F,7000,0,1500),1));
        Check.True((await coordinator.ExecuteAsync(f.Leader,command)).Accepted);Check.Equal(1,f.Store.Commits);
    }
    private static async Task Rollback()
    {
        await using var f=await Fixture.Create(2);await f.Select();
        f.Store.CommitError=new LocalEntryPersistenceException("TestRollback",new IOException("confirmed rollback"));
        var entry=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(42,true,0));
        Check.True(!entry.Accepted);Check.True(f.Players.All(p=>p.Session.Snapshot.Active));
        Check.Equal(LocalDungeonPhase.Selecting,f.Coordinator.For(f.Leader)!.Run.Phase);
        Check.True(f.Players.All(p=>p.Account.Selected!.Revision==1&&p.Account.Selected.Gameplay.Progression.Fatigue==156));
    }
    private static async Task UnknownCommit()
    {
        await using var f=await Fixture.Create(2);await f.Select();var error=new IOException("unknown commit");f.Store.CommitError=error;
        try {await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(42,true,0));throw new InvalidOperationException("Missing uncertain commit");}
        catch(IOException actual){Check.True(ReferenceEquals(error,actual));}
        Check.True(f.Players.All(p=>!p.Session.Snapshot.Active));
        Check.True(f.Players.All(p=>p.Session.UncertainCommit?.Cause==error));
        Check.True(f.Players.All(p=>p.Account.Selected!.Revision==1));
        await Check.ThrowsAsync<OperationCanceledException>(()=>f.World.PruneAsync());
    }
    private static async Task Cancelled()
    {
        await using var f=await Fixture.Create(2);await f.Select();using var cancellation=new CancellationTokenSource();
        f.Store.Prepared=()=>cancellation.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(()=>f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(42,true,0),cancellation.Token));
        Check.Equal(0,f.Store.Commits);Check.True(f.Players.All(p=>p.Account.Selected!.Revision==1));
        foreach(var player in f.Players)await player.Publish(player.Account);
        Check.True(f.Players.All(p=>p.Session.Snapshot.Active));
    }
    private static async Task CancelledReservation()
    {
        await using var f=await Fixture.Create(2);await f.Select();
        await using var held=await f.Players[1].Session.ReserveAsync();
        using var cancellation=new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Check.ThrowsAsync<OperationCanceledException>(()=>f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(42,true,0),cancellation.Token));
        await held.DisposeAsync();Check.Equal(0,f.Store.Prepares);
        Check.True((await f.World.PruneAsync()).Accepted);
        foreach(var player in f.Players)await player.Publish(player.Account);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(42,true,0))).Accepted);
    }
    private static async Task ConcurrentEntry()
    {
        await using var f=await Fixture.Create(4);await f.Select();
        var command=new LocalDungeonEnterCommand(42,true,0);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var entries=await Task.WhenAll(f.Coordinator.ExecuteAsync(f.Leader,command,deadline.Token),f.Coordinator.ExecuteAsync(f.Leader,command,deadline.Token));
        Check.True(entries.All(e=>e.Accepted));Check.Equal(1,entries.Count(e=>e.Status=="EntryStarted"));
        Check.Equal(1,entries.Count(e=>e.Status=="EntryReplay"));Check.Equal(1,f.Store.Commits);
        Check.True(f.Players.All(p=>p.Account.Selected!.Revision==2));
    }
    private static async Task Loading()
    {
        await using var f=await Fixture.Create(4);Check.True((await f.Enter()).Accepted);
        for(int i=0;i<3;i++)
        {
            var pending=await f.Coordinator.ExecuteAsync(f.Players[i].Identity,new LocalDungeonLoadedCommand());
            Check.True(pending.Accepted&&!pending.LoadingReleased);Check.Equal(1,pending.Members.Length);
            Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Loading));
        }
        var duplicate=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonLoadedCommand());Check.True(!duplicate.LoadingReleased);
        var release=await f.Coordinator.ExecuteAsync(f.Players[3].Identity,new LocalDungeonLoadedCommand());
        Check.True(release.Accepted&&release.LoadingReleased);Check.Equal(4,release.Members.Length);
        Check.True(release.Members.All(p=>p.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Loaded}));
        Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Ready));
        await LocalPartyDungeonPersonalActionsTests.Verify(f.Players[0].Session);
        var replay=await f.Coordinator.ExecuteAsync(f.Players[3].Identity,new LocalDungeonLoadedCommand());
        Check.True(replay.Accepted&&!replay.LoadingReleased);Check.Equal(1,f.Store.Commits);
    }
    private static async Task Movement()
    {
        await using var f=await Fixture.Create(2);Check.True((await f.Enter()).Accepted);await f.Load();
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Players[1].Identity,new LocalDungeonMoveCommand(1,0))).Accepted);
        var next=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(1,0));Check.True(next.Accepted,next.Reason??"move failed");
        Check.Equal(2,next.Members.Length);Check.Equal(2,f.Store.Commits);
        Check.True(f.Players.All(p=>p.Account.Selected!.Gameplay.Progression.Fatigue==154));
        var replay=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(1,0));
        Check.True(replay.Accepted);Check.Equal("RoomReplay",replay.Status);Check.Equal(2,f.Store.Commits);
        await f.Load();Check.True((await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(0,0))).Accepted);
        Check.Equal(2,f.Store.Commits);Check.True(f.Players.All(p=>p.Account.Selected!.Gameplay.Progression.Fatigue==154));
    }
    private static async Task Resources()
    {
        foreach(var definition in new LocalDungeonDefinition[]{
            new(42,1,0,1,0,new(0,0,101,[])){HellDungeon=true},
            new(100003305,1,0,1,0,new(0,0,101,[])){HellDungeon=true},
            new(100003297,1,0,1,0,new(0,0,101,[])){HellDungeon=true,IsTrainingRoom=true},
            new(100003306,1,0,1,0,new(0,0,101,[])){HellDungeon=true,QuestConnections=[123]},
            new(100003295,1,0,1,0,new(0,0,101,[])){HellDungeon=true,MaximumPartyMembers=1},
            new(104,1,0,1,0,new(0,0,101,[])){HellDungeon=true,QuestConnections=[123]},
            new(104,1,0,1,0,new(0,0,101,[])){HellDungeon=true,MaximumPartyMembers=1}})
        {
            await using var f=await Fixture.Create(2);
            f.Catalog.Definition=definition;
            Check.True(!(await f.Select()).Accepted);Check.Equal(0,f.Store.Prepares);
        }
        await using(var f=await Fixture.Create(2))
        {
            f.Catalog.Definition=f.Catalog.Definition with {MaximumPartyMembers=1};
            Check.True(!(await f.Select()).Accepted);Check.Equal(0,f.Store.Prepares);
        }
        await using(var f=await Fixture.Create(2))
        {
            await f.Select();f.Catalog.Divergent=true;
            Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(42,true,0))).Accepted);
            Check.Equal(0,f.Store.Prepares);
        }
    }
    private static async Task StormLaneSelection()
    {
        await using var f=await Fixture.Create(2);
        string[] stats=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance",
            "dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed",
            "cast_speed","hit_recovery","jump_power","weight"];
        foreach(var player in f.Players)
            await player.Change(character=>character with {Stats=new(stats.ToImmutableDictionary(k=>k,k=>k is "hp_max" or "mp_max"?100L:1L)),
                Gameplay=character.Gameplay with
                {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12172,1)}}},f.Store);
        var towns=new StormLaneTowns();
        var catalog=StormLaneTests.Catalog();
        var quests=new LocalGuildPartyDungeonTests.Quests();
        ICommandExecutor Planner(ILocalAssetsStore assets,ILocalGuildDungeonStore guild)
        {
            var entry=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),assets,quests,true);
            return new LocalDungeonCombatExecutor(assets,quests,new LocalGuildPartyDungeonTests.Progression(),
                new LocalGuildPartyDungeonTests.Experience(),entry,true);
        }
        var coordinator=new LocalPartyDungeonCoordinator(f.World,f.Store,f.Store,f.Store,towns,catalog,quests,peerReady:_=>true,
            guildEventPlannerFactory:Planner,seedSource:()=>10);
        var selected=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0));
        Check.True(selected.Accepted,selected.Reason??"Storm Lane party selector rejected");
        Check.Equal(144,coordinator.For(f.Leader)!.Run.Permissions.Length);
        var entered=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(100000003,true,0){Difficulty=4});
        Check.True(entered.Accepted,entered.Reason??"Storm Lane party entry rejected");
        Check.Equal(LocalDungeonPhase.Loading,coordinator.For(f.Leader)!.Run.Phase);
        foreach(var player in f.Players)
            Check.True((await coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand())).Accepted);
        var run=coordinator.For(f.Leader)!.Run;
        ushort actor=checked((ushort)LocalDungeonNavigation.ActorBase(run));
        var follower=f.Players[1].Identity;
        await using(var host=new LocalPartyDungeonHost(f.World,coordinator))
        {
            var output=new List<ushort>();
            void Capture(byte[] raw)=>output.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Opcode);
            var peer=new RouteContext(follower.Session,(raw,_)=>{Capture(raw);return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask)
            {
                Client110Bridge=true,ChannelId=follower.Channel,
                TrySendBatch=(frames,current)=>{Check.True(current());foreach(var raw in frames)Capture(raw);return true;}
            };
            foreach(ushort opcode in new ushort[]{42,72})
            {
                output.Clear();
                var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,opcode==42?[]:[1,2,0],[]);
                var denied=await host.HandleAsync(packet,peer,default);
                Check.Equal("LocalPartyDungeonExitDenied",denied?.Outcome);
                Check.True(output.SequenceEqual(opcode==42?new ushort[]{488}:new ushort[]{72,488}));
                Check.Equal(run.RunId,coordinator.For(follower)!.Run.RunId);
                Check.Equal(2,coordinator.For(f.Leader)!.Roster.Members.Length);
            }
        }
        var death=LocalGuildPartyDungeonTests.Death(actor,follower.Character);
        Check.True(!(await coordinator.ExecuteAsync(follower,LocalGuildPartyDungeonTests.Death(actor,65534))).Accepted);
        var kill=await coordinator.ExecuteAsync(follower,death);
        Check.True(kill.Accepted,kill.Reason??"Follower kill rejected");
        int commits=f.Store.Commits;
        Check.True((await coordinator.ExecuteAsync(f.Leader,death)).Accepted);
        Check.Equal(commits,f.Store.Commits);
        foreach(var player in f.Players)
        {
            var view=player.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.True(view.DeadActors.Contains(actor)&&view.ClearedRooms.Contains((run.Room!.X,run.Room.Y)));
        }
        var moved=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(1,0));
        Check.True(moved.Accepted,moved.Reason??"Shared Storm Lane move rejected");
        foreach(var player in f.Players)
            Check.True((await coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand())).Accepted);
        run=coordinator.For(f.Leader)!.Run;
        ushort first=LocalDungeonNavigation.ActorBase(run),dummy=checked((ushort)(first+1));
        var module=new LocalGuildDungeonModule(coordinator,new LocalGuildPartyDungeonTests.Store(f.Store),
            new LocalGuildPartyDungeonTests.Catalog(),quests);
        var handler=module.Routes(LocalDungeonCombatModule.Routes([],quests)).Single().Value;
        var notified=f.Players.ToDictionary(p=>p.Session.Id,_=>new List<ushort>());
        RouteContext[] peers=[];
        peers=f.Players.Select(p=>new RouteContext(p.Session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
            {ChannelId=p.Identity.Channel,OnlinePeers=()=>peers,TrySendBatch=(frames,current)=>
            {
                Check.True(current());
                foreach(var frame in frames)
                {
                    var packet=PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
                    if(packet is {Class:0,Opcode:38})notified[p.Session.Id].Add(BitConverter.ToUInt16(packet.Body));
                }
                return true;
            }}).ToArray();
        async Task Report(LocalDungeonDeathCommand report)
        {
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,39,12,report.CompleteBody.ToArray());
            var result=await handler.HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),peers[1],default);
            Check.True(!result.Outcome.EndsWith("Rejected"),result.Detail??result.Outcome);
        }
        LocalDungeonDeathCommand MixedCleanup(ushort targetStatistic,ushort teammate,ushort lastAttacker)
        {
            byte[] body=new byte[74+3*14];
            BinaryPrimitives.WriteUInt32LittleEndian(body,dummy);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),follower.Character);
            body[30]=3;
            void Row(int index,ushort kind,ushort id,uint damage,ushort hits)
            {
                var row=body.AsSpan(31+14*index,14);
                BinaryPrimitives.WriteUInt16LittleEndian(row,kind);
                BinaryPrimitives.WriteUInt16LittleEndian(row[2..],id);
                BinaryPrimitives.WriteUInt64LittleEndian(row[4..],damage);
                BinaryPrimitives.WriteUInt16LittleEndian(row[12..],hits);
            }
            Row(0,0x0211,targetStatistic,90,2);
            Row(1,0x0111,teammate,2400,3);
            Row(2,0x0111,lastAttacker,1250,4);
            return new(dummy,follower.Character,body.ToImmutableArray());
        }
        var cleanup=MixedCleanup(dummy,f.Leader.Character,follower.Character);
        foreach(var invalid in new[]{MixedCleanup(first,f.Leader.Character,follower.Character),
            MixedCleanup(dummy,ushort.MaxValue,follower.Character),MixedCleanup(dummy,f.Leader.Character,f.Leader.Character)})
            Check.True(!(await coordinator.ExecuteAsync(follower,invalid)).Accepted);
        Check.True(coordinator.For(f.Leader)!.Run.PendingBossCleanup.IsEmpty);
        await Report(cleanup);
        Check.True(coordinator.For(f.Leader)!.Run.PendingBossCleanup.ContainsKey(dummy));
        await Report(LocalGuildPartyDungeonTests.Death(first,follower.Character));
        foreach(var player in f.Players)
        {
            var view=player.Session.Snapshot.Get<LocalDungeonState>()!;
            Check.True(view.PendingBossCleanup.IsEmpty&&view.ClearedRooms.Contains((1,0))&&view.DeadActors.Contains(dummy));
            Check.True(notified[player.Session.Id].SequenceEqual(new[]{first,dummy}));
            var receipt=LocalDungeonCombatRules.ReadCommittedDeath(player.Account,player.Session.Snapshot.Get<LocalAssetsSnapshot>()!,view,view.Room!,dummy);
            Check.True(receipt.ScriptedRemoval&&receipt.ExperienceAward==0&&receipt.Drops.IsEmpty);
        }
        int clearedCommits=f.Store.Commits;
        await Report(cleanup);
        Check.Equal(clearedCommits,f.Store.Commits);
        Check.True((await coordinator.ExecuteAsync(f.Leader,new LocalDungeonMoveCommand(2,0))).Accepted);
    }
    private static async Task FixedDifficultySelection()
    {
        await using var f=await Fixture.Create(2);
        var catalog=new FixedDifficultyCatalog(f.Catalog.Definition);
        var coordinator=new LocalPartyDungeonCoordinator(f.World,f.Store,f.Store,f.Store,new Towns(),catalog,peerReady:_=>true);
        var opened=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0));
        Check.True(opened.Accepted,opened.Reason??"Shared selector rejected ordinary fixed-difficulty maps");
        Check.True(coordinator.For(f.Leader)!.Run.Permissions.SequenceEqual(new uint[]{4201,4202,4203}));
        var chosen=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(4202));
        Check.True(chosen.Accepted,chosen.Reason??"Shared map choice was rejected");
        var entered=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(4202,true,0){Difficulty=4});
        Check.True(entered.Accepted,entered.Reason??"Shared fixed-difficulty entry was rejected");
        Check.Equal((uint)4202,coordinator.For(f.Leader)!.Run.Definition!.Id);
    }
    private sealed class FixedDifficultyCatalog
        (LocalDungeonDefinition source):ILocalDungeonCatalog
    {
        private readonly LocalDungeonDefinition[] _rows=
        [source with {Id=4201,Difficulty=1,SelectableDifficulties=[1]},
         source with {Id=4202,Difficulty=4,SelectableDifficulties=[4]},
         source with {Id=4203,Difficulty=4,ChallengeStage=2,SelectableDifficulties=[4],ChallengeStages=[2]}];
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==1?[4201,4202,4203]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==1?_rows.FirstOrDefault(row=>row.Id==id):null;
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,
            ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed,ushort challengeStage)
            =>Get(gate,id,character.Level) is {} row&&row.Difficulty==difficulty&&row.ChallengeStage==challengeStage?row:null;
    }
    private static async Task StormLaneRecentHistory()
    {
        await using var f=await Fixture.Create(2);
        foreach(var player in f.Players)
            await player.Change(character=>character with {Gameplay=character.Gameplay with
                {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12172,1)}}},f.Store);
        var follower=f.Players[1];var account=follower.Account;
        var assets=f.Store.Accounts[account.Account].Assets;
        var oldRun=Guid.NewGuid();var key=LocalStormLaneRules.EntryKey(oldRun);
        var history=new LocalStormLaneEntryInput(LocalStormLaneRules.Policy,account.Selected!.Id,oldRun,100000003,100000139,0,new('A',64));
        assets=assets with {Receipts=assets.Receipts.Add(key,new(key,JsonSerializer.Serialize(history),"admitted",assets.Revision))};
        f.Store.Accounts[account.Account]=new(account,assets);await follower.Publish(assets);
        var coordinator=new LocalPartyDungeonCoordinator(f.World,f.Store,f.Store,f.Store,new StormLaneTowns(),StormLaneTests.Catalog(),
            peerReady:_=>true,seedSource:()=>0);
        Check.True((await coordinator.ExecuteAsync(f.Leader,new LocalDungeonSelectCommand(0))).Accepted);
        var entered=await coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(100000003,true,0){Difficulty=4});
        Check.True(entered.Accepted,entered.Reason??"Storm Lane party entry rejected");
        Check.Equal((uint)100000140,coordinator.For(f.Leader)!.Run.Definition!.Id);
        Check.Equal(1,f.Store.Commits);
    }
    private sealed class StormLaneTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>town==1&&area==0?LocalStormLaneRules.Gate:null;
    }
    private static async Task CohortDrift()
    {
        await using var f=await Fixture.Create(2);await f.Select();await f.World.CloseAsync(f.Players[1].Session.Id);
        Check.True(!(await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonEnterCommand(42,true,0))).Accepted);
        var closed=await f.Coordinator.CloseAsync(f.Players[1].Session.Id);Check.True(closed.Accepted);
        Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Idle));
        Check.True(f.Coordinator.For(f.Leader) is null);Check.Equal(0,f.Store.Commits);
    }
    private static async Task Disconnected()
    {
        await using var f=await Fixture.Create(2);Check.True((await f.Enter()).Accepted);f.Players[1].Session.Cancel();
        var closed=await f.Coordinator.CloseAsync(f.Players[1].Session.Id);Check.True(closed.Accepted);Check.Equal(1,closed.Members.Length);
        Check.True(closed.Members[0].Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned,Recovery:not null});
        Check.Equal(LocalDungeonPhase.Idle,f.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(f.Players[0].Session.Snapshot.Get<LocalTownRecovery>()!.Current(f.Players[0].Account));
        Check.Equal(1,f.Store.Commits);Check.True(f.Coordinator.For(f.Leader) is null);
    }
    private static async Task Timeout()
    {
        await using var f=await Fixture.Create(2);Check.True((await f.Enter()).Accepted);var cohort=f.Coordinator.For(f.Leader)!;
        f.Clock.Advance(TimeSpan.FromSeconds(44));Check.Equal(0,(await f.Coordinator.ExpireAsync(cohort.Run.RunId,cohort.RoomGeneration)).Members.Length);
        f.Clock.Advance(TimeSpan.FromSeconds(1));Check.Equal(0,(await f.Coordinator.ExpireAsync(cohort.Run.RunId,cohort.RoomGeneration+1)).Members.Length);
        var expired=await f.Coordinator.ExpireAsync(cohort.Run.RunId,cohort.RoomGeneration);
        Check.Equal("LoadingExpired",expired.Status);Check.Equal(2,expired.Members.Length);Check.Equal(1,f.Store.Commits);
        Check.True(f.Coordinator.For(f.Leader) is null);
    }
    private static async Task ExpiredCommand()
    {
        await using var f=await Fixture.Create(2);Check.True((await f.Enter()).Accepted);f.Clock.Advance(TimeSpan.FromSeconds(45));
        var command=await f.Coordinator.ExecuteAsync(f.Leader,new LocalDungeonLoadedCommand());
        Check.True(!command.Accepted);Check.Equal("LoadingExpired",command.Status);Check.Equal(2,command.Members.Length);
        Check.True(f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>()!.Phase==LocalDungeonPhase.Idle));
    }
    private static async Task Guard()
    {
        await using var f=await Fixture.Create(2);Check.True((await f.Enter()).Accepted);
        var context=new CommandContext(f.Leader.Session.Id,f.Leader.Session.Snapshot);
        var guard=new LocalPartyDungeonGuardExecutor(new FoundationExecutor());
        foreach(SessionCommand command in new SessionCommand[]{new LocalDungeonDeathCommand(5000,1,[]),new LocalDungeonPickupCommand(1,[]),
            new LocalDungeonPickupBatchCommand([new(1,[]),new(2,[])]),
            new LocalDungeonBossConfirmationCommand(5000,1,[]),new LocalDungeonFreeCardCommand(),new LocalDungeonMoveCommand(1,0)})
        {
            var result=await guard.ExecuteAsync(command,context,CancellationToken.None);Check.Equal("Rejected",result.Outcome!.Status);
            Check.True(result.Outcome.StateChanges.IsEmpty&&result.Prepared is null);
            if(command is LocalDungeonPickupBatchCommand)
                Check.True(result.Outcome is LocalDungeonPickupBatchOutcome {Items.Length:2} batch
                    &&batch.Items.All(item=>item.Result==LocalDungeonPickupStatus.Rejected));
        }
        Check.Equal(1,f.Store.Commits);Check.True(f.Players.All(p=>p.Account.Selected!.Revision==2));
    }

    private static async Task GuardSideActions()
    {
        var catalog=new WeaponRentalTests.Catalog();
        var definition=new LocalBattlePassDefinition(new string('A',64),1,2,3,
            ImmutableDictionary<int,ImmutableArray<LocalBattlePassReward>>.Empty,Enumerable.Repeat(1000,100).ToImmutableArray())
            {Schedule=new(1,int.MaxValue)};
        await using var party=await Fixture.Create(2,decorate:(store,inner)=>new LocalPartyDungeonGuardExecutor(
            new LocalWeaponRentalExecutor(store,catalog,new LocalBattlePassExecutor(store,definition,catalog,inner,
                clock:()=>DateTimeOffset.FromUnixTimeSeconds(1800000000)))));
        Check.True((await party.Enter()).Accepted);await party.Load();
        var session=party.Leader.Session;var before=session.Snapshot;
        Check.True((await session.SubmitAsync(new LocalBattlePassSocialReadCommand(QueryOnly:true))).Outcome
            is LocalBattlePassOutcome {Status:"SocialRead",StateChanges.IsEmpty:true});
        Check.True((await session.SubmitAsync(new LocalWeaponRentalReadCommand())).Outcome
            is LocalWeaponRentalOutcome {Result:LocalWeaponRentalStatus.Replay,Assets:{} held}
            && held==party.Store.Accounts[party.Players[0].Account.Account].Assets);
        SessionCommand[] pass=[new LocalBattlePassSocialReadCommand(),new LocalBattlePassClaimCommand(new(0,0,1)),
            new LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup.Daily,1),new LocalBattlePassShopVisitCommand()];
        foreach(var command in pass)
            Check.True((await session.SubmitAsync(command)).Outcome is LocalBattlePassOutcome {Status:"Rejected",StateChanges.IsEmpty:true},command.GetType().Name);
        Check.True((await session.SubmitAsync(new LocalBattlePassExperienceItemCommand(1,65,0))).Outcome
            is LocalBattlePassExperienceItemOutcome {Result:LocalBattlePassExperienceItemStatus.Rejected,StateChanges.IsEmpty:true});
        foreach(var command in new SessionCommand[]{new LocalTownChangeCommand(38,1,0,0,0,38,1),new LocalRoomReturnCommand()})
            Check.True((await session.SubmitAsync(command)).Outcome is LocalEntryOutcome {Status:LocalEntryStatus.InvalidPhase,ApplyState:false});
        Check.True(before.Modules!.SequenceEqual(session.Snapshot.Modules!));
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        public LocalPartyWorld World {get;}
        private readonly bool _ownsWorld;
        public MemoryStore Store {get;}=new();
        public DungeonCatalog Catalog {get;}=new();
        public ManualClock Clock {get;}=new();
        public List<Player> Players {get;}=[];
        public bool PeerReady {get;set;}=true;
        public LocalPartyIdentity Leader=>Players[0].Identity;
        public LocalPartyDungeonCoordinator Coordinator {get;}
        private Fixture(LocalPartyWorld? world)
        {
            _ownsWorld=world is null;
            World=world??new();
            Coordinator=new(World,Store,Store,Store,new Towns(),Catalog,peerReady:_=>PeerReady,timeProvider:Clock);
        }
        public static async Task<Fixture> Create(int count,int channel=1,Func<MemoryStore,ICommandExecutor,ICommandExecutor>? decorate=null,
            LocalPartyWorld? world=null,int idOffset=0)
        {
            var fixture=new Fixture(world);
            for(int i=1;i<=count;i++)fixture.Players.Add(await Player.Create(i+idOffset,fixture.Store,channel,
                decorate is null?null:inner=>decorate(fixture.Store,inner)));
            foreach(var player in fixture.Players.Skip(1))
            {
                Check.True((await fixture.World.InviteAsync(fixture.Leader,player.Identity,1)).Accepted);
                Check.True((await fixture.World.AnswerAsync(player.Identity,fixture.Leader.Character,true)).Accepted);
            }
            return fixture;
        }
        public Task<LocalPartyDungeonResult> Select()=>Coordinator.ExecuteAsync(Leader,new LocalDungeonSelectCommand(0));
        public async Task<LocalPartyDungeonResult> Enter()
        {var selected=await Select();Check.True(selected.Accepted,selected.Reason??"selector failed");return await Coordinator.ExecuteAsync(Leader,new LocalDungeonEnterCommand(42,true,0));}
        public async Task Load(){foreach(var player in Players)Check.True((await Coordinator.ExecuteAsync(player.Identity,new LocalDungeonLoadedCommand())).Accepted);}
        public async ValueTask DisposeAsync(){foreach(var player in Players)await player.Session.DisposeAsync();if(_ownsWorld)await World.DisposeAsync();}
    }
    internal sealed class Player(GameSession session,int channel=1)
    {
        public GameSession Session {get;}=session;
        public LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalPartyIdentity Identity=>LocalPartyIdentity.CaptureSelection(Session,channel)!;
        public static async Task<Player> Create(int id,MemoryStore store,int channel=1,Func<ICommandExecutor,ICommandExecutor>? decorate=null)
        {
            ICommandExecutor executor=new Publisher();var session=new GameSession(16,decorate?.Invoke(executor)??executor);var player=new Player(session,channel);
            var profile=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with
                {Hp=100,Mp=100,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)}};
            var character=new LocalCharacter((ushort)id,0,"Player"+id,0,100,0,1,
                new(ImmutableDictionary<string,long>.Empty.Add("hp_max",100).Add("mp_max",100)),1,0,10,10,0,0,""){Gameplay=profile};
            var account=new LocalAccountSnapshot("cloud:"+id,session.Id,1,LocalEntryPhase.TownReady,[character],character);
            var assets=new LocalAssetsSnapshot(session.Id,1,(ushort)id,1,[]);
            await player.Publish(account,assets,new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=1},
                new LocalDungeonActorSpace(session.Id,id==2?5000:402));store.Accounts.Add(account.Account,new(account,assets));return player;
        }
        public Task Publish(params IModuleState[] states)=>Session.SubmitAsync(new PublishCommand(states.ToImmutableArray()));
        public async Task Change(Func<LocalCharacter,LocalCharacter> change,MemoryStore store)
        {
            var changed=change(Account.Selected!);var account=Account with {Selected=changed,Characters=[changed]};
            store.Accounts[account.Account]=new(account,store.Accounts[account.Account].Assets);await Publish(account);
        }
    }
    private sealed record PublishCommand(ImmutableArray<IModuleState> StateChanges) : SessionCommand;
    private sealed record Published(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome {public string Status=>"Published";}
    internal sealed class Publisher : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {token.ThrowIfCancellationRequested();return ValueTask.FromResult(new CommandEffect("TestPublish",new Published(((PublishCommand)command).StateChanges)));}
    }
    internal sealed class DungeonCatalog : ILocalDungeonCatalog
    {
        public LocalDungeonDefinition Definition {get;set;}=CreateDefinition();
        private static LocalDungeonDefinition CreateDefinition()
        {
            var start=new LocalDungeonRoom(0,0,101,[new(200,100,0,false)]);
            return new(42,1,0,1,0,start){ResourceHash="synthetic-party",Rooms=[start,new(1,0,102,[new(201,100,3,false)])]};
        }
        public bool Divergent {get;set;}
        public ImmutableArray<uint> Available(int gate,byte level)=>level>=Definition.MinimumLevel?[Definition.Id]:[];
        public byte? MinimumEntryLevel(int gate,uint id,LocalCharacter character)=>id==Definition.Id?Definition.MinimumLevel:null;
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>id==Definition.Id?Definition:null;
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint hint,ImmutableArray<ushort> eligible)
            =>Divergent&&character.Id==2?Definition with {ResourceVariant=99}:Get(gate,id,character.Level);
    }
    internal sealed class Towns(int gate=1) : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>town==1&&area==0?gate:null;
    }
    internal sealed class ManualClock : TimeProvider
    {
        private long _now;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>_now;
        public void Advance(TimeSpan interval)=>_now+=interval.Ticks;
    }
    internal sealed class MemoryStore : ILocalEntryStore,ILocalAssetsStore,ILocalPartyDungeonStore
    {
        public Dictionary<string,LocalPartyDungeonMemberResult> Accounts {get;}=[];
        public int Prepares {get;private set;}
        public int Commits {get;private set;}
        public Exception? CommitError {get;set;}
        public Action? Prepared {get;set;}
        public Func<CancellationToken,Task>? Preparing {get;set;}
        public Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(!Accounts.TryGetValue(expected.Account,out var actual)||actual.Account.OwnerGuid!=expected.OwnerGuid
                ||actual.Account.Epoch!=expected.Epoch||actual.Account.Selected?.Id!=expected.Selected?.Id
                ||actual.Account.Selected?.Revision!=expected.Selected?.Revision)throw new LocalEntryLeaseException();
            return Task.CompletedTask;
        }
        public async Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {await ValidateLocalCharacterAsync(expected,token);return Accounts[expected.Account].Assets;}
        public ValueTask<IPreparedLocalPartyDungeonWrite> PreparePartyEndgameEntryAsync(Client110PartyEndgameAdmission admission,
            ImmutableArray<LocalPartyDungeonMemberCommit> members,CancellationToken token)
        {
            admission.Validate(members);
            return PreparePartyDungeonAsync(members,token);
        }
        public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareSharedPartyGameplayAsync(LocalPartyRoster roster,SessionCommand command,
            ImmutableArray<LocalGuildPartyDungeonMemberCommit> members,CancellationToken token)
        {
            LocalOperationHopePartyWrites.Validate(roster,command,members);
            return PreparePartyDungeonAsync(members.Select(m=>new LocalPartyDungeonMemberCommit(m.Expected,m.Before,m.Character,m.Assets)).ToImmutableArray(),token);
        }
        public async ValueTask<IPreparedLocalPartyDungeonWrite> PreparePartyDungeonAsync(ImmutableArray<LocalPartyDungeonMemberCommit> members,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Prepares++;
            if(Preparing is {} preparing)await preparing(token);
            var results=members.Select(m=>
            {
                long revision=m.Before.Revision+1;
                var assets=LocalItemRules.WithItems(m.Assets,LocalItemRules.All(m.Assets).Select(i=>
                    i.InstanceId==Guid.Empty?i with {InstanceId=Guid.NewGuid()}:i)) with {Revision=revision};
                var grants=LocalAssetMutations.Granted(m.Before,assets);
                assets=LocalReceiptChanges.MapNewReceipts(m.Before,assets,r=>r with {Revision=revision,
                    Grants=LocalReceiptChanges.MaterializedGrants(r,assets,grants)});
                return new LocalPartyDungeonMemberResult(LocalAssetsRules.ProposedGameplayAccount(m.Expected,m.Before,m.Character,assets),assets);
            }).ToImmutableArray();Prepared?.Invoke();
            return new Write(this,results);
        }
        private sealed class Write(MemoryStore store,ImmutableArray<LocalPartyDungeonMemberResult> members) : IPreparedLocalPartyDungeonWrite
        {
            public ImmutableArray<LocalPartyDungeonMemberResult> ProposedMembers=>members;
            public void Commit()
            {
                if(store.CommitError is {} error)throw error;
                foreach(var member in members)store.Accounts[member.Account.Account]=member;
                store.Commits++;
            }
            public void Dispose() { }
        }
        public Task InitializeLocalEntryAsync(CancellationToken token)=>throw new NotSupportedException();
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
            =>Task.FromResult(Accounts.Values.Single(a=>a.Account.OwnerGuid==owner&&a.Account.Epoch==epoch).Account);
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new InvalidOperationException("A shared plan opened a solo transaction");
    }
}
