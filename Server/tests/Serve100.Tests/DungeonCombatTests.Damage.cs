using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class DungeonCombatTests
{
    private static Task SummonProjection(bool direct,byte partySize)
    {
        var run=LocalDungeonState.Empty with {RunId=Guid.NewGuid(),CharacterId=12,PartyMemberCount=partySize,
            Phase=LocalDungeonPhase.Ready,StartedAtTimestamp=Stopwatch.GetTimestamp()};
        byte[] body=new byte[74+(direct?2:1)*14];
        BinaryPrimitives.WriteUInt32LittleEndian(body,402);
        body[30]=direct?(byte)2:(byte)1;
        void Row(int i,ushort kind,ushort id,ulong damage)
        {
            var row=body.AsSpan(31+i*14,14);
            BinaryPrimitives.WriteUInt16LittleEndian(row,kind);
            BinaryPrimitives.WriteUInt16LittleEndian(row[2..],id);
            BinaryPrimitives.WriteUInt64LittleEndian(row[4..],damage);
            BinaryPrimitives.WriteUInt16LittleEndian(row[12..],1);
        }
        Row(0,direct?(ushort)0xF111:(ushort)0x0211,105,650);
        if(direct)Row(1,0x0111,12,350);
        LocalDungeonDamage Project(ushort owner)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);
            return LocalDungeonDamage.AfterKill(run with {CharacterId=owner},new(402,owner,[..body]))
                ?? throw new InvalidDataException("Missing summon projection");
        }
        var first=Project(12);
        if(partySize==1)
            Check.True(first.Totals[12]==1000 && first.SummonTotals is null);
        else
        {
            var combined=LocalDungeonDamage.ForRun(run.RunId,[first,Project(23),first])!;
            Check.True(combined.Totals.Count==(direct?1:0) && (!direct || combined.Totals[12]==350));
            Check.True(combined.SummonTotals is {Count:1} && combined.SummonTotals[105]==650);
        }
        return Task.CompletedTask;
    }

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
        var names = new Dictionary<ushort,string>{{12,"甲"},{23,"乙"}};
        var jobs = new Dictionary<ushort,byte>{{12,0},{23,1}};
        long AtSecond(int seconds) => run.StartedAtTimestamp + Stopwatch.Frequency * seconds;
        var beforeKill = Host.DungeonDamageService.CurrentView(run, null, names, jobs, AtSecond(30));
        Check.True(beforeKill is { ElapsedMs: 30000, Cleared: false, Rows.Length: 0 });
        var atKill = first with { ElapsedMs = 35000 };
        var later = Host.DungeonDamageService.CurrentView(run, atKill, names, jobs, AtSecond(45));
        Check.True(later.ElapsedMs == 45000 && later.Rows[0].Dps == 200000000 && atKill.ElapsedMs == 35000);
        var cleared = Host.DungeonDamageService.CurrentView(run with { DungeonCleared = true, ClearElapsedMilliseconds = 50000 },
            atKill, names, jobs, AtSecond(70));
        Check.True(cleared is { Cleared: true, ElapsedMs: 50000 } && cleared.Rows[0].Dps == 180000000);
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

        // 单人副本：召唤师/混沌魔灵召唤物(0x0211 非副本原生怪)与人偶(0xF111)直接归入唯一玩家，排除副本原生怪与死者自伤。
        var soloRun = active with { CharacterId = 12, PartyCombatMembers = [], RunId = Guid.NewGuid() };
        byte[] soloBody = new byte[74 + 5 * 14];
        BinaryPrimitives.WriteUInt32LittleEndian(soloBody, firstId);
        BinaryPrimitives.WriteUInt16LittleEndian(soloBody.AsSpan(4), 12); // 客户端已由 vtable[0x7c0] 填好主人 ID
        soloBody[30] = 5;
        void WriteRow(byte[] buf, int index, ushort kind, ushort id, ulong amount, ushort hits)
        {
            var r = buf.AsSpan(31 + index * 14, 14);
            BinaryPrimitives.WriteUInt16LittleEndian(r, kind);
            BinaryPrimitives.WriteUInt16LittleEndian(r[2..], id);
            BinaryPrimitives.WriteUInt64LittleEndian(r[4..], amount);
            BinaryPrimitives.WriteUInt16LittleEndian(r[12..], hits);
        }
        WriteRow(soloBody, 0, 0x0211, 105, 6000000000, 12);          // 召唤兽
        WriteRow(soloBody, 1, 0xF111, 106, 2000000000, 4);           // 恶魔/人偶
        WriteRow(soloBody, 2, 0x0111, 12, 1000000000, 1);            // 玩家本体
        WriteRow(soloBody, 3, 0x0211, (ushort)(firstId + 1), 999, 3);// 同图敌怪互伤，必须忽略
        WriteRow(soloBody, 4, 0x0211, firstId, 888, 2);              // 死者自身，必须忽略
        var soloDeath = new LocalDungeonDeathCommand(firstId, 12, [.. soloBody]);
        var soloDamage = LocalDungeonDamage.AfterKill(soloRun, soloDeath) ?? throw new Exception("missing solo summon damage");
        Check.True(soloDamage.Totals.Count == 1 && soloDamage.Totals[12] == 9000000000 && soloDamage.SummonTotals is null);

        // 单人纯敌怪互伤(owner=FFFF 且无玩家行)不得误计入玩家伤害。
        byte[] enemyOnlyBody = new byte[74 + 14];
        BinaryPrimitives.WriteUInt32LittleEndian(enemyOnlyBody, firstId);
        BinaryPrimitives.WriteUInt16LittleEndian(enemyOnlyBody.AsSpan(4), ushort.MaxValue);
        enemyOnlyBody[30] = 1;
        WriteRow(enemyOnlyBody, 0, 0x0211, 105, 5000, 1);
        Check.True(LocalDungeonDamage.AfterKill(soloRun, new LocalDungeonDeathCommand(firstId, ushort.MaxValue, [.. enemyOnlyBody])) is null);

        // 多人组队：纯召唤物击杀(无 0x0111 行但 ReportedOwnerKey 为队内成员)按召唤物编号聚合到 SummonTotals / View.Summons，且 ForRun 取 Max 去重。
        var partyRun = active with { CharacterId = 12, PartyCombatMembers = [12, 23], RunId = Guid.NewGuid() };
        byte[] partyBody = new byte[74 + 2 * 14];
        BinaryPrimitives.WriteUInt32LittleEndian(partyBody, firstId);
        BinaryPrimitives.WriteUInt16LittleEndian(partyBody.AsSpan(4), 12);
        partyBody[30] = 2;
        WriteRow(partyBody, 0, 0x0211, 201, 7000000000, 15);
        WriteRow(partyBody, 1, 0xF111, 202, 3000000000, 8);
        var partyDeath = new LocalDungeonDeathCommand(firstId, 12, [.. partyBody]);
        var partyA = LocalDungeonDamage.AfterKill(partyRun, partyDeath) ?? throw new Exception("missing party summon damage");
        var partyB = LocalDungeonDamage.AfterKill(partyRun with { CharacterId = 23 }, partyDeath);
        var merged = LocalDungeonDamage.ForRun(partyRun.RunId, [partyA, partyB]) ?? throw new Exception("missing merged summon damage");
        Check.True(merged.Totals.IsEmpty && merged.SummonTotals is { Count: 2 }
            && merged.SummonTotals[201] == 7000000000 && merged.SummonTotals[202] == 3000000000);
        var partyView = merged.View(new Dictionary<ushort, string> { { 12, "甲" }, { 23, "乙" } }, 2000, true);
        var roundTrip = JsonSerializer.Deserialize<DungeonDamageView>(JsonSerializer.Serialize(partyView))!;
        Check.True(roundTrip.Rows.Length == 0 && roundTrip.Summons is { Count: 2 }
            && roundTrip.Summons[201] == 7000000000 && roundTrip.Summons[202] == 3000000000);
        return Task.CompletedTask;
    }
}
