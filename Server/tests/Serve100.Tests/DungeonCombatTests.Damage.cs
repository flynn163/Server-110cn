using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonCombatTests
{
    private static Task DamageFeedProjection()
    {
        var run = LocalDungeonState.Empty with { CharacterId=12, PartyCombatMembers=[12,23], RunId=Guid.NewGuid(),
            StartedAtTimestamp=Stopwatch.GetTimestamp(), Phase=LocalDungeonPhase.Ready };
        var room=new LocalDungeonRoom(0,0,100,[new(1,20,0),new(2,20,0)]);
        var active=run with {Definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room]},Room=room};
        var firstId=LocalDungeonNavigation.SceneActorBase(active);
        var alive=DungeonDamageView.LiveActors(active);
        Check.True(alive.Length==2 && alive[0]==firstId && alive[1]==firstId+1);
        Check.True(DungeonDamageView.LiveActors(active with {DeadActors=[firstId]}).SequenceEqual(alive.Skip(1)));
        Check.True(DungeonDamageView.LiveActors(active with {Phase=LocalDungeonPhase.Loading}).Length==0);
        Check.True(DungeonDamageView.LiveActors(active with {DungeonCleared=true}).Length==0);
        var packet=new DungeonDamageView(0,false,[]){RunId=run.RunId,Alive=alive,Members=[new(12,"甲",0),new(23,"乙",1)]};
        var received=JsonSerializer.Deserialize<DungeonDamageView>(JsonSerializer.Serialize(packet))!;
        Check.True(received.Members!.SequenceEqual(packet.Members) && received.Alive!.SequenceEqual(alive) && received.RunId==run.RunId);
        byte[] body = new byte[74 + 5 * 14];
        body[0]=45; body[4]=12; body[30]=5;
        void Row(int index, ushort kind, ushort id, ulong amount, ushort hits)
        {
            var row=body.AsSpan(31+index*14,14);
            BinaryPrimitives.WriteUInt16LittleEndian(row,kind);
            BinaryPrimitives.WriteUInt16LittleEndian(row[2..],id);
            BinaryPrimitives.WriteUInt64LittleEndian(row[4..],amount);
            BinaryPrimitives.WriteUInt16LittleEndian(row[12..],hits);
        }
        Row(0,0x111,12,9000000000,1);
        Row(1,0x111,23,3000000000,2);
        Row(2,0xf111,12,888,5);
        Row(3,0x111,99,777,5);
        Row(4,0x111,12,666,0);
        var death = new LocalDungeonDeathCommand(45,12,[..body]);
        var first = LocalDungeonDamage.AfterKill(run,death) ?? throw new Exception("missing damage");
        var view = first.View(new Dictionary<ushort,string>{{12,"甲"},{23,"乙"}}, 2000,true);
        if (view.Rows.Length!=2 || view.Rows[0]!=new DungeonDamageRow("甲",9000000000,75,4500000000)
            || view.Rows[1]!=new DungeonDamageRow("乙",3000000000,25,1500000000)) throw new Exception("damage projection");
        var named = first.View(new Dictionary<ushort,string>{{12,"甲"}},2000,true,
            new Dictionary<ushort,byte>{{12,0},{99,16}});
        if (named.Rows[0] != (view.Rows[0] with { Job=0 }) || named.Rows[1] != (view.Rows[1] with { Name="已离队" })
            || !JsonSerializer.Deserialize<DungeonDamageView>(JsonSerializer.Serialize(named))!.Rows.SequenceEqual(named.Rows))
            throw new Exception("damage feed must preserve job zero, distinguish absent participants and retain the counters");
        var self=LocalDungeonDamage.AfterKill(run with {PartyCombatMembers=[]},death);
        var peer=LocalDungeonDamage.AfterKill(run with {CharacterId=23,PartyCombatMembers=[]},death);
        var unrelated=first with { RunId=Guid.NewGuid(), Totals=first.Totals.Add(99,99999999999) };
        var joined=LocalDungeonDamage.ForRun(run.RunId,[self,peer,self,unrelated]);
        if (joined is null || !joined.View(new Dictionary<ushort,string>{{12,"甲"},{23,"乙"}},2000,true).Rows.SequenceEqual(view.Rows)
            || LocalDungeonDamage.ForRun(run.RunId,[null,unrelated])!=null) throw new Exception("party report fan-out");
        if (JsonSerializer.Serialize(run)!=JsonSerializer.Serialize(run with {Damage=first})) throw new Exception("damage persisted");
        var done=run with {Damage=first, DeadActors=run.DeadActors.Add(45)};
        if (LocalDungeonDamage.AfterKill(done,death)!=first || LocalDungeonDamage.AfterKill(run,death with {CompleteBody=[]})!=null)
            throw new Exception("replay or invalid");
        if (LocalDungeonDamage.AfterKill(run with {Damage=first},death)?.Totals[12]!=18000000000
            || LocalDungeonDamage.AfterKill(run with {RunId=Guid.NewGuid(),Damage=first,PartyCombatMembers=[]},death)?.Totals.Count!=1)
            throw new Exception("accumulation or reset");
        return Task.CompletedTask;
    }
}
