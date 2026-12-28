using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static LocalDungeonRoom JungleBossRoom()=>new(0,0,53371,[
        new(109014990,23,0),new(109014990,23,0),new(109014990,23,0),new(109014990,23,0),
        new(61103,23,3),new(109015474,23,0,false),new(109015585,23,0,false),
        new(63821,23,3,false){Dummy=true},new(109015630,23,3,false)]);

    private static Task JungleCleanupDependencies()
    {
        var room=JungleBossRoom();
        var def=new LocalDungeonDefinition(22,23,1,0,0,room){Client110RelaxedStory=true,QuestConnections=[3199]};
        bool Required(LocalDungeonDefinition definition,LocalDungeonRoom scene,int add=0)=>
            LocalDungeonCombatRules.RequiresCleanupBoss(definition,scene,8,add);
        Check.True(LocalDungeonCombatRules.RequiresCleanupBoss(def,room,4,0));
        Check.True(!Required(def,room)&&!Required(def,room,3));
        Check.True(Required(def,room,5));
        Check.True(Required(def with {QuestConnections=[7943]},room));
        Check.True(Required(def with {Client110RelaxedStory=false},room));
        Check.True(Required(def with {MazeIndex=0},room));
        Check.True(Required(def with {Id=164},room));
        Check.True(Required(def,room with {MapId=53370}));
        Check.True(Required(def,room with {Monsters=room.Monsters.SetItem(8,room.Monsters[8] with {BlocksRoom=true})}));
        Check.True(Required(def,room with {Monsters=room.Monsters.SetItem(8,new(61103,23,3,false))}));
        Check.True(Required(def,room with {Monsters=room.Monsters.SetItem(4,new(61103,23,3){Dummy=true})}));
        Check.True(Required(def,room with {Monsters=room.Monsters.SetItem(0,new(109014985,23,0))}));
        return Task.CompletedTask;
    }

    private static async Task JungleBossCleanup(int remaining,bool early=false)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token=deadline.Token;
        var quest=LocalQuestCatalog.Parse(3199,LocalGameplayRulesTests.MeetNpc) with
            {Kind=LocalQuestKind.ClearMap,Data=[53371],DestinationDungeons=[22]};
        var quests=new LocalGameplayRulesTests.QuestCatalog(quest);
        var room=JungleBossRoom();
        var bootstrap=new SyntheticBootstrapExecutor();
        await using var session=new GameSession(16,bootstrap);
        await using var f=await Seed("jungle-3199",room,quests:quests,owner:session.Id,token:token,dungeonId:22);
        f.Run=f.Run with {Gate=4,Definition=f.Run.Definition! with
            {MazeIndex=1,QuestConnections=[3199],Client110RelaxedStory=true}};
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),true)));
        await session.SubmitAsync(new SyntheticBootstrapCommand(),token);
        var routes=Client110DungeonModule.Routes([],quests).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var notices=new List<(ushort Opcode,byte[] Body)>();
        var context=new RouteContext(session,(raw,_)=>
        {
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient,65536);
            notices.Add((packet.Opcode,packet.Body));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){Client110Bridge=true};
        ushort sequence=1;
        async Task<string> Send(ushort op,ImmutableArray<byte> body)
        {
            var bytes=body.ToArray();
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,op,sequence++,false,bytes,bytes);
            return (await routes[op].HandleAsync(packet,context,token)).Outcome;
        }
        LocalDungeonState Run()=>session.Snapshot.Get<LocalDungeonState>()!;
        LocalAccountSnapshot Account()=>session.Snapshot.Get<LocalAccountSnapshot>()!;
        ushort first=LocalDungeonNavigation.ActorBase(f.Run),player=f.Account.Selected!.Id;
        ushort Actor(int index)=>checked((ushort)(first+index));
        var boss=Actor(4);
        int[] order=[0,1,3,2];
        foreach(int index in order.Take(4-remaining))
            Check.Equal("LocalDungeonCombatAccepted",await Send(39,Death(Actor(index),player).CompleteBody));
        await Send(117,Confirmation(boss,player).CompleteBody);
        Check.True(session.Snapshot.Get<LocalDungeonPendingConfirmationState>()!.Current(Account(),Run()));
        var cleanup=order.Skip(4-remaining).Select(i=>Report(Actor(i),ushort.MaxValue,(byte)(i%2==0?7:0))).ToArray();
        notices.Clear();
        if(early)
        {
            // One add reports before the real boss. Retrying it must not commit a death.
            for(int attempt=0;attempt<2;attempt++)
                Check.Equal("LocalDungeonCombatDeferred",await Send(39,cleanup[0].CompleteBody));
            Check.True(Run().PendingBossCleanup.Count==1&&Run().DeadActors.IsEmpty&&notices.Count==0);
        }
        Check.Equal("LocalDungeonCombatAccepted",await Send(39,Death(boss,player).CompleteBody));
        Check.True(Run().PendingBossCleanup.IsEmpty,"The real boss must release early cleanup without the cinematic actor");
        if(remaining!=0)
        {
            Check.True(!Run().DungeonCleared);
            Check.Equal(1U,Account().Selected!.Gameplay.Quests.Active[3199].Remaining.Single());
            foreach(var report in cleanup.Skip(early?1:0))
                Check.Equal("LocalDungeonCombatAccepted",await Send(39,report.CompleteBody));
        }
        var run=Run();
        Check.True(run.DungeonCleared&&run.ClearedRooms.Contains((0,0))&&run.PendingBossCleanup.IsEmpty);
        Check.True(run.DeadActors.SetEquals(Enumerable.Range(0,5).Select(Actor)));
        Check.Equal(0U,Account().Selected!.Gameplay.Quests.Active[3199].Remaining.Single());
        Check.Equal(1,notices.Count(n=>n.Opcode==31));
        Check.True(notices.All(n=>n.Opcode!=39));
        var cold=await (await f.ColdStoreAsync()).ReadAssetsAsync(Account(),token);
        Check.True(cold.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(run)));
        foreach(var report in cleanup)
        {
            ushort actor=checked((ushort)report.ActorKey);
            var proof=LocalDungeonCombatRules.ReadCommittedDeath(Account(),cold,run,room,actor);
            Check.Equal(boss,proof.CleanupBossActor);
            Check.True(proof.ExperienceAward==0&&proof.Drops.IsEmpty);
            var notice=notices.Single(n=>n.Opcode==38&&BinaryPrimitives.ReadUInt16LittleEndian(n.Body)==actor);
            Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0,0],notice.Body);
        }
        if(remaining>0)
        {
            var before=Account().Selected!.Revision;
            await Send(39,cleanup[^1].CompleteBody);
            Check.Equal(before,Account().Selected!.Revision);
            Check.Equal(1,notices.Count(n=>n.Opcode==31));
            Check.True(notices.All(n=>n.Opcode!=39));
        }
        var play=await session.SubmitAsync(Play(),token);
        Check.Equal(LocalDungeonSettlementStatus.Completed,((LocalDungeonSettlementOutcome)play.Outcome!).Result);
    }
}
