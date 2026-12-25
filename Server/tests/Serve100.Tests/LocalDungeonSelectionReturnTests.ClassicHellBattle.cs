using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSelectionReturnTests
{
    private sealed class GrandineFixture(LocalDungeonDefinition ordinary,LocalClassicHellPlan plan) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==19?[104u]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==19&&id==104?ordinary:null;
        public LocalClassicHellPlan? PrepareClassicHell(int gate,LocalDungeonDefinition definition,uint seed)
            =>plan with {HellType=2};
    }

    private sealed class ClassicHellExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('B',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>1;
    }

    private static async Task ClassicHell60070(string pvf,string profile)
    {
        using var resources=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalDungeonCatalog(resources);
        var budget=resources.BudgetPolicy;
        var dungeons=resources.ReadIndex("dungeon",budget.MaxListBytes);
        var maps=resources.ReadIndex("map",budget.MaxListBytes);
        var monsters=resources.ReadIndex("monster",budget.MaxListBytes);
        var aics=resources.ReadIndex("aicharacter",budget.MaxListBytes);
        var ordinary=LocalDungeonCatalog.ParseDefinition(104,resources.ReadText(dungeons.Entries[104],budget.MaxScriptBytes),
            id=>resources.ReadDungeonMapText(maps.Entries[id],budget.MaxScriptBytes),id=>monsters.Entries.ContainsKey(id),
            0,true,id=>aics.Entries.ContainsKey(id),optionalRank:true,isClient110:true)!;
        var plan=catalog.PrepareClassicHell(19,ordinary,0)!;
        Check.Equal(60070u,plan.Room.MapId);
        Check.True(plan.FinalReward is {Difficulty:'A',Rolls:8,Phase:2});
        var initial=plan.Room.Monsters.Where(m=>m.HellPhase==0).ToArray();
        Check.True(initial.Length is 8 or 12);
        Check.True(initial.Take(8).All(m=>m.Code==64016));
        Check.True(initial.Skip(8).All(m=>m.Code==1006));
        Check.True(plan.Room.Monsters.Where(m=>m.HellPhase>0).Select(m=>m.HellPhase).Distinct().SequenceEqual(new ushort[]{1,2}));
        var fixture=new GrandineFixture(ordinary,plan);
        var store=new SqliteStateStore(Path.Combine(Program.Work,"classic-hell-battle-"+Guid.NewGuid().ToString("N")+".sqlite"));
        await store.InitializeLocalEntryAsync(default);
        uint epic=999000104;
        var drops=DungeonDropResourceTests.ClassicHellBattleDrops(ordinary,plan.Room.Monsters.First(m=>m.HellPhase!=0).Level,epic);
        var materials=LocalAwakeningMaterialDropCatalog.Parse(AwakeningMaterialResourceTests.Source(),
            [DungeonDropIntegrationTests.SealTemplate(3051),DungeonDropIntegrationTests.SealTemplate(3052)],[ordinary]);
        await using var session=new GameSession(8,new Executor(store,resume:true,catalog:fixture,gate:19,
            extend:inner=>new LocalDungeonSettlementExecutor(store,store,new LocalDungeonCombatExecutor(store,Quests,
                new LocalGameplayRulesTests.ProgressionCatalog(),new ClassicHellExperience(),inner,true,drops,
                materialDrops:materials))));
        await Initialize(session,plan.Cost.MaterialCount);
        Check.Equal("SelectorOpened",(await session.SubmitAsync(new LocalDungeonSelectCommand(0))).Status);
        var entry=(LocalDungeonOutcome)(await session.SubmitAsync(new LocalDungeonEnterCommand(104,true,0){ClassicHellRequested=true,Difficulty=3})).Outcome!;
        Check.True(entry.Result==LocalDungeonStatus.EntryStarted,entry.Reason??entry.Status);
        Check.Bytes([2,1,2],Client110DungeonPackets.DungeonStateN28(Client110DungeonModule.BuildEntryWireRun(entry.Run)).AsSpan(10,3).ToArray());
        LocalDungeonState Current()=>session.Snapshot.Get<LocalDungeonState>()!;
        ushort owner=session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
        async Task Expect(SessionCommand command,string status)
        {
            var result=await session.SubmitAsync(command);
            Check.True(result.Status==status,$"{command.GetType().Name}: {result.Status}, {result.Outcome}");
        }
        LocalDungeonDeathCommand Report(ushort actor)
        {
            var body=new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
            return new(actor,owner,body.ToImmutableArray());
        }
        async Task<LocalDungeonCombatOutcome> Kill(ushort actor)
        {
            var outcome=(LocalDungeonCombatOutcome)(await session.SubmitAsync(Report(actor))).Outcome!;
            Check.True(outcome.Result==LocalDungeonCombatStatus.Accepted,outcome.Reason??outcome.Status);
            Check.True(Current().DeadActors.Contains(actor));
            return outcome;
        }
        async Task ClearOrdinaryPathRoom()
        {
            var run=Current();var room=run.Room!;
            ushort first=LocalDungeonNavigation.ActorBase(run);
            for(int i=0;i<room.Monsters.Length;i++)
                await Kill(checked((ushort)(first+i)));
        }
        await Expect(new LocalDungeonLoadedCommand(),"Loaded");
        foreach(var (x,y) in new (byte,byte)[]{(1,0),(2,0),(2,1)})
        {
            await ClearOrdinaryPathRoom();
            await Expect(new LocalDungeonMoveCommand(x,y),"RoomStarted");
            await Expect(new LocalDungeonLoadedCommand(),"Loaded");
        }
        var abyss=Current().Room!;
        var actualWire=Client110DungeonModule.BuildRoomWireRun(Current(),true);
        Check.Equal((byte)2,actualWire.HellType);
        var wire=Client110DungeonPackets.RoomStateN29(actualWire);
        Check.Equal(60070u,BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(32)));
        Check.Equal((byte)1,wire[^3]);
        var control=Client110DungeonPackets.RoomStateN29(Client110DungeonModule.BuildRoomWireRun(Current(),true) with {HellType=3});
        Check.Equal((byte)0,control[^3]);
        Check.Equal(wire.Length,control.Length);
        Check.True(Enumerable.Range(0,wire.Length).All(i=>i==wire.Length-3||wire[i]==control[i]));

        Check.Equal(abyss.Monsters.Length,(int)wire[36]);
        for(int i=0;i<abyss.Monsters.Length;i++)
        {
            int offset=37+22*i;
            bool wave=abyss.Monsters[i].HellPhase>0;
            Check.Equal((byte)255,wire[offset+16]);
            if(wave)Check.Equal((byte)1,wire[offset+15]);
        }
        ushort start=LocalDungeonNavigation.ActorBase(Current());
        var normal=Enumerable.Range(0,8).Select(i=>Report(checked((ushort)(start+i)))).ToImmutableArray();
        var batch=(LocalDungeonDeathBatchOutcome)(await session.SubmitAsync(new LocalDungeonDeathBatchCommand(normal))).Outcome!;
        Check.True(batch.Apply&&batch.Items.Length==8,string.Join("; ",batch.Items.Select(r=>r.Reason??r.Status)));
        Check.True(normal.All(report=>Current().DeadActors.Contains((ushort)report.ActorKey)));
        for(int i=8;i<initial.Length;i++)
        {
            Check.Equal(1006u,abyss.Monsters[i].Code);
            Check.Equal((byte)0,wire[37+22*i+15]);
            await Kill(checked((ushort)(start+i)));
        }
        Check.True(!Current().ClearedRooms.Contains((2,1)));
        // The unmodified client owns the pillar animation and the moment it reports
        // each spawn. This test drives the server with those two waves in order.
        int epicDrops=0;
        ushort prematureActor=checked((ushort)(start+Enumerable.Range(0,abyss.Monsters.Length).First(i=>abyss.Monsters[i].HellPhase==2)));
        var premature=(LocalDungeonCombatOutcome)(await session.SubmitAsync(Report(prematureActor))).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Rejected,premature.Result);
        Check.True(!Current().DeadActors.Contains(prematureActor)&&premature.Drops.IsEmpty);
        ushort finalActor=0;
        foreach(ushort phase in new ushort[]{1,2})
        {
            for(int i=0;i<abyss.Monsters.Length;i++)
            {
                if(abyss.Monsters[i].HellPhase!=phase)continue;
                var actor=checked((ushort)(start+i));
                var outcome=await Kill(actor);
                bool final=abyss.Monsters.Select((m,index)=>(m,index)).All(row=>row.m.HellPhase==0||Current().DeadActors.Contains(checked((ushort)(start+row.index))));
                var equipment=outcome.Drops.Where(d=>d.Reward.Template?.TemplateId==epic).ToArray();
                Check.Equal(final?8:0,equipment.Length);
                if(final)finalActor=actor;
                foreach(var drop in equipment)
                {
                    Check.True(drop.Reward.Durability>0);
                    epicDrops++;
                }
            }
            Check.Equal(phase==2,Current().ClearedRooms.Contains((2,1)));
        }
        Check.Equal(8,epicDrops); // Deterministic 1000/1001 chance and rarity-4 fixture; no production guarantee.
        Check.True(finalActor!=0);
        var replay=(LocalDungeonCombatOutcome)(await session.SubmitAsync(Report(finalActor))).Outcome!;
        Check.True(replay.Result is LocalDungeonCombatStatus.Replay or LocalDungeonCombatStatus.Accepted);
        Check.Equal(epicDrops,Current().GroundDrops.Values.Count(d=>d.Reward.Template?.TemplateId==epic));
        var definition=Current().Definition!;
        var route=new Queue<(LocalDungeonRoom Room,ImmutableArray<(byte X,byte Y)> Path)>();
        route.Enqueue((abyss,[]));
        var seen=new HashSet<(byte,byte)>{(abyss.X,abyss.Y)};
        ImmutableArray<(byte X,byte Y)> toBoss=default;
        while(route.TryDequeue(out var step))
        {
            if(step.Room.X==definition.BossX&&step.Room.Y==definition.BossY)
            {toBoss=step.Path;break;}
            foreach(var neighbor in definition.Rooms.Where(r=>Math.Abs(r.X-step.Room.X)+Math.Abs(r.Y-step.Room.Y)==1))
            {
                var point=(neighbor.X,neighbor.Y);
                if(seen.Contains(point))continue;
                try{LocalDungeonNavigation.Destination(Current() with {Room=step.Room,
                    ClearedRooms=Current().ClearedRooms.Add((step.Room.X,step.Room.Y))},point.X,point.Y);}
                catch(InvalidDataException){continue;}
                seen.Add(point);route.Enqueue((neighbor,step.Path.Add(point)));
            }
        }
        Check.True(!toBoss.IsDefault,"Could not find a legal route from the abyss to the boss");
        foreach(var (x,y) in toBoss)
        {
            bool visited=Current().InitializedRooms.Contains((x,y));
            await Expect(new LocalDungeonMoveCommand(x,y),"RoomStarted");
            await Expect(new LocalDungeonLoadedCommand(),"Loaded");
            if(!visited)await ClearOrdinaryPathRoom();
        }
        Check.True(Current().DungeonCleared);
        var boss=Current().Room!;
        int index=Enumerable.Range(0,boss.Monsters.Length).First(i=>boss.Monsters[i].Type==3);
        ushort bossActor=checked((ushort)(LocalDungeonNavigation.ActorBase(Current())+index));
        await Expect(LocalDungeonSettlementTests.Confirmation(bossActor,owner),"Entered");
        await Expect(LocalDungeonSettlementTests.Play(),"Completed");
    }
}
