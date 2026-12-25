using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;
internal static partial class LocalDungeonSelectionReturnTests
{
    private static Task ClassicHellAllResourceRoutes(string pvf,string profile)
    {
        using var resources=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalDungeonCatalog(resources);var budget=resources.BudgetPolicy;
        var dungeons=resources.ReadIndex("dungeon",budget.MaxListBytes);
        var maps=resources.ReadIndex("map",budget.MaxListBytes);
        var mons=resources.ReadIndex("monster",budget.MaxListBytes);
        var aics=resources.ReadIndex("aicharacter",budget.MaxListBytes);
        LocalDungeonDefinition Read(uint id)=>LocalDungeonCatalog.ParseDefinition(id,resources.ReadText(dungeons.Entries[id],budget.MaxScriptBytes),
            mid=>resources.ReadDungeonMapText(maps.Entries[mid],budget.MaxScriptBytes),mid=>mons.Entries.ContainsKey(mid),0,true,
            mid=>aics.Entries.ContainsKey(mid),optionalRank:true,isClient110:true)!;
        var routes=new (uint Id,int Gate)[]{(85,12),(86,15),(87,15),(92,15),(93,15),(70,17),(71,17),(72,17),(74,17),(75,17),(76,17),(77,17),(101,19),(102,19),(103,19),(104,19),(190,32),(191,32),(192,32),(193,32),(194,32),(310,39),(311,39),(312,39),(313,39),(314,39),(9611,39),(9612,39),(9613,39)};
        int admitted=0;
        foreach(var (id,gate) in routes)
        {
            var def=Read(id);var plan=catalog.PrepareClassicHell(gate,def,42);
            if(plan is null)
            {
                // Never invent a native ticket count absent from the resource.
                var script=resources.ReadText(dungeons.Entries[id],budget.MaxScriptBytes);
                Check.True(!script.Contains("[hell party required item count]",StringComparison.OrdinalIgnoreCase)&&!script.Contains("[hell party required item count add]",StringComparison.OrdinalIgnoreCase));
                continue;
            }
            admitted++;
            Check.True(plan.FinalReward is {Difficulty:'A',Rolls:8}&&plan.Cost.MaterialCount>0);
            Check.True(def.MatchesPreparedVariant(LocalClassicHellRules.Activate(def,plan)));
        }
        Check.True(admitted>0);
        int infernos=0;
        foreach(uint id in new uint[]{7527,7528,7529,7530,7531,7532,7533,7534,7535,7539,7540,7541,7542})
        {
            var def=Read(id);Check.True(def.NativeInferno&&def.RunEntryCost is {MaterialItemId:3330,MaterialCount:>0});
            Check.True(def.Rooms.Single(r=>r.X==def.BossX&&r.Y==def.BossY).Monsters.Any(m=>m.Type==3));
            Check.True(catalog.PrepareClassicHell(19,def,42) is null);infernos++;
        }
        Console.WriteLine($"Native classic resource admission {admitted}/{routes.Length}, missing-ticket rejected {routes.Length-admitted}, Inferno {infernos}/13");
        return Task.CompletedTask;
    }
    private static Task ClassicHellActualDrops(string pvf,string profile)
    {
        using var resources=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalDungeonCatalog(resources);
        var budget=resources.BudgetPolicy;
        var dungeons=resources.ReadIndex("dungeon",budget.MaxListBytes);
        var maps=resources.ReadIndex("map",budget.MaxListBytes);
        var monsters=resources.ReadIndex("monster",budget.MaxListBytes);
        var aics=resources.ReadIndex("aicharacter",budget.MaxListBytes);
        var equipment=resources.ReadCommerceIndex("equipment");
        var source=LocalDungeonSecondaryDropSource.Prepare(resources).Sources.Single(x=>x.Kind==LocalDungeonSecondaryDropSource.SourceKind.MonsterHell);
        var definitions=new List<(int Gate,LocalDungeonDefinition Definition)>();
        foreach(var (id,gate) in new (uint,int)[]{(86,15),(93,15),(104,19),(311,39)})
        {
            var ordinary=LocalDungeonCatalog.ParseDefinition(id,resources.ReadText(dungeons.Entries[id],budget.MaxScriptBytes),
                mid=>resources.ReadDungeonMapText(maps.Entries[mid],budget.MaxScriptBytes),mid=>monsters.Entries.ContainsKey(mid),
                0,true,mid=>aics.Entries.ContainsKey(mid),optionalRank:true,isClient110:true)!;
            var selected=ordinary.SelectEnterDifficulty(0,2)??ordinary;
            Check.Equal((byte)2,selected.Difficulty);
            definitions.Add((gate,selected));
        }
        var drops=new LocalDungeonDropCatalog(resources,new LocalPvfItemTemplates(resources));
        Console.WriteLine($"CLASSIC AUTH CATALOG prepared={drops.Prepare(definitions.Select(row=>row.Definition))} hash={drops.Hash}");
        var metadata=new Dictionary<uint,LocalDungeonDropCandidate>();
        foreach(var (gate,ordinary) in definitions)
        {
            var plan=catalog.PrepareClassicHell(gate,ordinary,42)!;
            Check.True(plan.FinalReward is {Difficulty:'A',Rolls:8,Phase:2});
            var active=LocalClassicHellRules.Activate(ordinary,plan);
            var room=plan.Room;
            int final=Enumerable.Range(0,room.Monsters.Length).Last(i=>room.Monsters[i].HellPhase==plan.FinalReward!.Phase);
            var monster=room.Monsters[final];
            var window=source.ItemDropWindows.Single(w=>w.Level==monster.Level);
            int minimum=Math.Max(1,window.Level-window.Down),maximum=Math.Min(201,window.Level+window.Up);
            var histogram=new int[9];var qualities=new int[8];int nonDurable=0;
            var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,gate,[ordinary.Id],active)
                {Room=room,ActorFirst=402,RunId=Guid.NewGuid()};
            ushort first=LocalDungeonNavigation.ActorBase(run),actor=checked((ushort)(first+final));
            Check.True(LocalClassicHellRules.HasLivingEarlierPhase(run,room,actor));
            Check.True(drops.Roll(run,actor,monster).IsEmpty);
            var dead=Enumerable.Range(0,room.Monsters.Length).Where(i=>i!=final&&room.Monsters[i].HellPhase>0)
                .Select(i=>checked((ushort)(first+i))).ToImmutableHashSet();
            for(int i=0;i<512;i++)
            {
                Guid identity=new(i+1,0,0,new byte[8]);
                var ready=run with {RunId=identity,Seed=(uint)(i+1),DeadActors=dead};
                var reward=drops.Roll(ready,actor,monster);
                Check.True(reward.Length<=8);histogram[reward.Length]++;
                Check.True(reward.SequenceEqual(drops.Roll(ready,actor,monster)));
                Check.True(drops.Roll(ready with {DeadActors=dead.Add(actor)},actor,monster).IsEmpty);
                foreach(var row in reward)
                {
                    LocalDungeonDropRules.ValidateReward(row);
                    uint id=row.Template?.TemplateId??row.Artifact!.TemplateId;
                    if(!metadata.TryGetValue(id,out var actual))
                    {
                        string path=equipment.Entries[id];
                        actual=LocalDungeonDropCatalog.ReadEquipmentCandidate(resources,id,path,resources.ReadText(path,budget.MaxScriptBytes));
                        metadata.Add(id,actual);
                    }
                    Check.True(actual.Grade>=minimum&&actual.Grade<maximum&&actual.CreationWeight>0);
                    Check.Equal(row.Template?.MaximumDurability??row.Artifact!.MaximumDurability,row.Durability);
                    if(row.Durability==0)nonDurable++;
                    qualities[actual.Rarity]++;
                }
            }
            Check.True(histogram.Skip(2).Sum()>0,"Actual final group never produced multiple equipment rewards");
            Console.WriteLine($"CLASSIC REAL {ordinary.Id} map={room.MapId} lv={monster.Level} group={plan.FinalReward!.GroupId} window=[{minimum},{maximum}) equipPools={string.Join(',',Enumerable.Range(0,7).Select(r=>drops.ClassicHellPoolCount(monster.Level,r)))} histogram={string.Join(',',histogram)} rarity={string.Join(',',qualities)} zeroDurability={nonDurable}");
        }
        return Task.CompletedTask;
    }
}
