using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSelectionReturnTests
{
    private sealed class ClassicHellFixture(uint dungeon=3,byte hellType=2,bool hasReplacement=true) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2?[dungeon]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)
        {
            if(gate!=2||id!=dungeon)return null;
            var start=new LocalDungeonRoom(0,0,100,[],0);
            var middle=new LocalDungeonRoom(1,0,101,[],0);
            var boss=new LocalDungeonRoom(2,0,102,[new(777,50,3)],0);
            return new(id,1,0,2,0,start){Rooms=[start,middle,boss],HellDungeon=true,ResourceHash=new('A',64)};
        }
        public LocalClassicHellPlan? PrepareClassicHell(int gate,LocalDungeonDefinition definition,uint seed)
            =>!hasReplacement?null:new(new(3330,24,"深渊派对邀请函","旧深渊",[]),1,0,
                definition.Rooms[1] with {MapId=103,Monsters=[new(785,50,0){HellPhase=1},new(786,50,0){HellPhase=2,ClassicHellApc=true}]},hellType);
    }

    private static async Task ClassicHellEntry(bool requested,uint tickets,byte hellType=2)
    {
        string path=Path.Combine(Program.Work,"classic-hell-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        var catalog=new ClassicHellFixture(hellType:hellType);
        await using var session=new GameSession(8,new Executor(store,resume:true,catalog:catalog));
        await Initialize(session,tickets);
        Check.Equal("SelectorOpened",(await session.SubmitAsync(new LocalDungeonSelectCommand(0))).Status);
        var command=new LocalDungeonEnterCommand(3,true,0){ClassicHellRequested=requested};
        var outcome=(LocalDungeonOutcome)(await session.SubmitAsync(command)).Outcome!;
        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var assets=await store.ReadAssetsAsync(account,default);
        uint Count(LocalAssetsSnapshot a)=>checked((uint)LocalItemRules.All(a).Where(r=>r.Template.TemplateId==3330).Sum(r=>(long)r.Count));
        if(requested&&hellType==0)
        {
            Check.Equal(LocalDungeonStatus.Rejected,outcome.Result);
            Check.True(outcome.Reason!.Contains("未扣除邀请函"));
            Check.Equal(tickets,Count(assets));
            return;
        }
        if(requested&&tickets<24)
        {
            Check.Equal(LocalDungeonStatus.Rejected,outcome.Result);
            Check.Equal(LocalDungeonRejection.WisdomTicketUnavailable,outcome.Rejection);
            Check.Equal(24u,outcome.RequiredEntryTickets);
            Check.True(outcome.EntryCostMessage!.Contains("深渊派对邀请函"));
            Check.Equal(tickets,Count(assets));
            return;
        }
        Check.Equal(LocalDungeonStatus.EntryStarted,outcome.Result);
        Check.Equal(requested,outcome.Run.Definition!.ClassicHellActive);
        Check.Equal(requested?103u:101u,outcome.Run.Definition.Rooms[1].MapId);
        Check.Equal(requested?0u:tickets,Count(assets));
        AssertClassicHellEntryFlag(outcome.Run,requested);
        if(!requested)return;
        var replay=(LocalDungeonOutcome)(await session.SubmitAsync(command)).Outcome!;
        Check.Equal(LocalDungeonStatus.EntryReplay,replay.Result);
        Check.Equal(outcome.Run.RunId,replay.Run.RunId);
        AssertClassicHellEntryFlag(replay.Run,true);
        Check.Equal(0u,Count(await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default)));
        var restored=account.Selected!.Gameplay.DungeonCheckpoint!.Restore(account,catalog);
        Check.Equal(outcome.Run.RunId,restored.RunId);
        Check.Equal(103u,restored.Definition!.Rooms[1].MapId);
        AssertClassicHellEntryFlag(restored,true);
    }

    private static void AssertClassicHellEntryFlag(LocalDungeonState run,bool active)
    {
        var entry=Client110DungeonModule.BuildEntryWireRun(run);
        var n29=Client110DungeonPackets.RoomStateN29(entry);
        Check.Equal(active?(byte)1:(byte)0,n29[^3]);
        Check.Equal((byte)0,n29[^2]); // group count, unchanged
        Check.Equal((byte)255,n29[^1]); // recipient slot, unchanged
    }

    private static async Task ClassicHellNativeRift()
    {
        const uint rift=7530;
        string path=Path.Combine(Program.Work,"classic-hell-rift-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        var source=new ClassicHellFixture(rift,hasReplacement:false);
        await using var session=new GameSession(8,new Executor(store,resume:true,catalog:source));
        await Initialize(session,26);
        Check.Equal("SelectorOpened",(await session.SubmitAsync(new LocalDungeonSelectCommand(0))).Status);
        var outcome=(LocalDungeonOutcome)(await session.SubmitAsync(new LocalDungeonEnterCommand(rift,true,0){ClassicHellRequested=true})).Outcome!;
        Check.Equal(LocalDungeonStatus.EntryStarted,outcome.Result);
        Check.Equal(rift,outcome.Run.Definition!.Id);
        Check.True(!outcome.Run.Definition.ClassicHellActive);
        Check.Equal(101u,outcome.Run.Definition.Rooms[1].MapId);
        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var restored=account.Selected!.Gameplay.DungeonCheckpoint!.Restore(account,source);
        Check.Equal(rift,restored.Definition!.Id);
        Check.True(!restored.Definition.ClassicHellActive);
    }

    private static Task ClassicHellNativeModern()
    {
        foreach(uint id in new[]{LocalWisdomRules.Dungeon,LocalDungeonCombatRules.ArbitratorDungeonId})
        {
            // Deliberately supply an otherwise valid legacy replacement to
            // catch accidental takeover of a reserved modern route.
            var source=new ClassicHellFixture(id);
            var modern=source.Get(2,id,1)!;
            Check.True(ReferenceEquals(modern,LocalClassicHellRules.PrepareForEntry(source,2,modern,1,true,true)));
            var run=new LocalDungeonWireRun(id,0,2,0,0,0,100,1,[]){Wisdom=id==LocalWisdomRules.Dungeon,HellType=0};
            Check.Bytes([2,0,0],Client110DungeonPackets.DungeonStateN28(run).AsSpan(10,3).ToArray());
        }
        return Task.CompletedTask;
    }

    private static Task ClassicHellActualPvf(string pvf,string profile)
    {
        using var resources=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalDungeonCatalog(resources);
        var budget=resources.BudgetPolicy;
        var dungeons=resources.ReadIndex("dungeon",budget.MaxListBytes);
        var maps=resources.ReadIndex("map",budget.MaxListBytes);
        var monsters=resources.ReadIndex("monster",budget.MaxListBytes);
        var aics=resources.ReadIndex("aicharacter",budget.MaxListBytes);
        var infernoText=resources.ReadText(dungeons.Entries[7530],budget.MaxScriptBytes);
        Check.True(infernoText.Contains("[inferno dungeon]",StringComparison.Ordinal));
        var inferno=new ClassicHellFixture(7530).Get(2,7530,82)!;
        Check.True(catalog.PrepareClassicHell(19,inferno,0) is null);
        // PVF geometry and monster groups are real. The nonzero type below is
        // only a controlled serializer fixture, not a native enum assumption.
        foreach(var (id,gate,map,ix,iy) in new (uint,int,uint,byte,byte)[]
            {(86,15,60050,3,0),(93,15,60057,2,1),(104,19,60070,2,1),(310,39,60083,3,0)})
        {
            var ordinary=LocalDungeonCatalog.ParseDefinition(id,resources.ReadText(dungeons.Entries[id],budget.MaxScriptBytes),
                mid=>resources.ReadDungeonMapText(maps.Entries[mid],budget.MaxScriptBytes),
                mid=>monsters.Entries.ContainsKey(mid),0,true,mid=>aics.Entries.ContainsKey(mid),optionalRank:true,isClient110:true)!;
            var plan=catalog.PrepareClassicHell(gate,ordinary,0)!;
            Check.Equal(map,plan.Room.MapId);Check.Equal(ix,plan.X);Check.Equal(iy,plan.Y);
            Check.True(plan.FinalReward is {Difficulty:'A',Rolls:8,Phase:2});
            Check.Throws<InvalidDataException>(()=>LocalClassicHellRules.Activate(ordinary,plan with {HellType=0}));
            var active=LocalClassicHellRules.Activate(ordinary,plan with {HellType=2});
            var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Loading,gate,[id],active)
                {Room=active.Start,ActorFirst=402};
            var n28=Client110DungeonPackets.DungeonStateN28(Client110DungeonModule.BuildEntryWireRun(run));
            Check.Bytes([ix,iy,2],n28.AsSpan(10,3).ToArray());
            AssertClassicHellEntryFlag(run,true);
            foreach(var realRoom in active.Rooms)
            {
                var realWire=Client110DungeonModule.BuildRoomWireRun(run with {Room=realRoom},true);
                var realN29=Client110DungeonPackets.RoomStateN29(realWire);
                Check.Equal((byte)1,realN29[^3]);
                Check.Equal(realRoom.MapId,BinaryPrimitives.ReadUInt32LittleEndian(realN29.AsSpan(32)));
                // Non-encounter room retains ordinary actors without deferred hell phases.
                if(realRoom.X!=ix||realRoom.Y!=iy)
                    for(int j=0;j<realN29[36];j++)
                        Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(realN29.AsSpan(37+22*j)));
            }
            foreach(var normalRoom in ordinary.Rooms)
            {
                var normalWire=Client110DungeonModule.BuildRoomWireRun(run with {Definition=ordinary,Room=normalRoom},true);
                Check.Equal((byte)0,Client110DungeonPackets.RoomStateN29(normalWire)[^3]);
            }
            var next=run with {Room=active.Rooms.Single(room=>room.X==ix&&room.Y==iy)};
            var n29=Client110DungeonPackets.RoomStateN29(Client110DungeonModule.BuildRoomWireRun(next,true));
            Check.Equal(map,BinaryPrimitives.ReadUInt32LittleEndian(n29.AsSpan(32)));
            Check.Equal(plan.Room.Monsters.Length,(int)n29[36]);
            int phases=0;
            for(int i=0;i<plan.Room.Monsters.Length;i++)
            {
                var actor=plan.Room.Monsters[i];var wire=n29.AsSpan(37+22*i,22);
                Check.Equal(actor.Code,BinaryPrimitives.ReadUInt32LittleEndian(wire[8..]));
                Check.Equal(actor.HellPhase,BinaryPrimitives.ReadUInt16LittleEndian(wire));
                if(actor.HellPhase>0)
                {
                    Check.Equal<byte?>(null,actor.SpecialPassiveObjectIndex);
                    Check.Equal((byte)1,wire[15]);
                    Check.Equal((byte)255,wire[16]);
                    Check.Equal(actor.ClassicHellApc?(byte)5:(byte)0,wire[13]);
                    Check.Equal(100u,BinaryPrimitives.ReadUInt32LittleEndian(wire[17..]));
                    Check.Equal((uint)i,BinaryPrimitives.ReadUInt32LittleEndian(wire[2..]));
                    phases++;
                }
                else Check.Equal((byte)255,wire[16]);
            }
            Check.True(phases>0);
        }
        return Task.CompletedTask;
    }

    private static Task ClassicHellWire()
    {
        var catalog=new ClassicHellFixture();
        var normal=catalog.Get(2,3,1)!;
        var active=LocalClassicHellRules.Activate(normal,catalog.PrepareClassicHell(2,normal,1)!);
        Check.True(normal.MatchesPreparedVariant(active));
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Loading,2,[3],active)
            {Room=active.Rooms[1],ActorFirst=402};
        var room=Client110DungeonModule.BuildRoomWireRun(run,true);
        var entry=Client110DungeonModule.BuildEntryWireRun(run with {Room=active.Start});
        var n28=Client110DungeonPackets.DungeonStateN28(entry);
        Check.Throws<ProtocolException>(()=>Client110DungeonPackets.DungeonStateN28(entry with {HellType=0}));
        Check.Bytes([2,0,1,0,2],n28.AsSpan(8,5).ToArray());
        foreach(var scene in active.Rooms)
        {
            var full=Client110DungeonModule.BuildRoomWireRun(run with {Room=scene},true);
            var body=Client110DungeonPackets.RoomStateN29(full);
            Check.Equal((byte)1,body[^3]);
            Check.Equal((byte)0,body[^2]);
            Check.Equal((byte)255,body[^1]);
            Check.Equal(scene.MapId,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(32)));
            var shared=Client110DungeonPackets.RoomStateSharedN29(full,2);
            Check.Equal((byte)1,shared[^3]);Check.Equal((byte)2,shared[^1]);
            var ordinaryRoom=normal.Rooms.Single(row=>row.X==scene.X&&row.Y==scene.Y);
            var normalWire=Client110DungeonModule.BuildRoomWireRun(run with {Definition=normal,Room=ordinaryRoom},true);
            Check.Equal((byte)0,Client110DungeonPackets.RoomStateN29(normalWire)[^3]);
            if(scene.X!=1)
                for(int i=0;i<body[36];i++)Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(37+22*i)));
            // Cached room packets never carry the hell flag and must retain their 34-byte shape.
            var cached=Client110DungeonPackets.RoomStateN29(full with {CreateRoom=false});
            Check.Equal(34,cached.Length);Check.Bytes([0,0,255],cached.AsSpan(31).ToArray());
        }
        Check.Equal((byte)1,Client110DungeonPackets.RoomStateN29(entry)[^3]);
        Check.Equal((byte)1,Client110DungeonPackets.RoomStateN29(entry)[^3]); // same entry replay
        foreach(var unrelated in new[]{ entry with {ClassicHellX=null,ClassicHellY=null},entry with {ClassicHellX=255},entry with {ClassicHellY=null},entry with {HellType=0},entry with {HellType=1},entry with {HellType=3} })
            Check.Equal((byte)0,Client110DungeonPackets.RoomStateN29(unrelated)[^3]);
        foreach(uint modernId in new[]{LocalWisdomRules.Dungeon,LocalDungeonCombatRules.ArbitratorDungeonId,7191u,291100268u})
        {
            var modern=entry with {Dungeon=modernId,ClassicHellX=null,ClassicHellY=null};
            Check.Equal((byte)0,Client110DungeonPackets.RoomStateN29(modern)[^3]);
        }
        var n29=Client110DungeonPackets.RoomStateN29(room);
        Check.Equal((byte)2,n29[36]);
        Check.Equal(103u,BinaryPrimitives.ReadUInt32LittleEndian(n29.AsSpan(32)));
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(n29.AsSpan(37)));
        Check.Equal(785u,BinaryPrimitives.ReadUInt32LittleEndian(n29.AsSpan(45)));
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(n29.AsSpan(59)));
        Check.Equal(786u,BinaryPrimitives.ReadUInt32LittleEndian(n29.AsSpan(67)));
        Check.Equal((byte)5,n29[72]);
        Check.Equal((byte)1,n29[^3]);
        Check.Equal((byte)1,Client110DungeonPackets.RoomStateN29(Client110DungeonModule.BuildRoomWireRun(run with {Room=active.Rooms[2]},true))[^3]);
        Check.Throws<ProtocolException>(()=>Client110DungeonPackets.RoomStateN29(room with {X=0}));
        Check.Throws<ProtocolException>(()=>Client110DungeonPackets.RoomStateN29(room with
            {Monsters=[room.Monsters[0] with {SpecialPassiveObjectIndex=0}]}));
        var summon=Client110DungeonPackets.RoomStateN29(room with
            {Monsters=[room.Monsters[0] with {HellPhase=0,SpecialPassiveObjectIndex=0}]});
        Check.Bytes([1,0],summon.AsSpan(37+15,2).ToArray());
        var nohell=Client110DungeonPackets.DungeonStateN28(room with {ClassicHellX=null,ClassicHellY=null});
        Check.Bytes([255,255,0],nohell.AsSpan(10,3).ToArray());
        return Task.CompletedTask;
    }
}
