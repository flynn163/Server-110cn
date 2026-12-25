using System.Text;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class AwakeningMaterialResourceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Awakening seals preserve exact world-drop keys without inventing a probability",Rows);
        yield return("A21 seal channels preserve replayable actor qualification",Roll);
        yield return("A21 material drops accept the frozen Watcher runtime definition",WatcherFrozen);
        yield return("A21 material drops accept only the frozen classic-hell room replacement",ClassicHellFrozen);
        yield return("A21 seal sampling preserves thresholds, competition and independent channels",Sampling);
        yield return("Independent seal parser consumes replacement pools and rejects unsupported seal shapes",Independent);
        yield return("Awakening seal templates admit only the pinned subtype ten material cores",Templates);
    }
    private static Task Templates()
    {
        const string source="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[stackable type]\n`[material]` 10\n[item group name]\n`cloth stuff`\n";
        foreach(uint id in LocalAwakeningMaterialDropCatalog.PrepareIds)
        {
            var template=LocalPvfItemTemplates.Parse(id,false,source,new('A',64));
            Check.True(LocalAwakeningMaterialDropRules.IsSealReward(new(0,template)));
            foreach(string invalid in new[]{source.Replace("cloth stuff","cube stuff",StringComparison.Ordinal),
                source.Replace("[free]","[account]",StringComparison.Ordinal),source.Replace("[material]` 10","[material]` 0",StringComparison.Ordinal),
                source.Replace("[all]","[swordman]",StringComparison.Ordinal),source.Replace("[minimum level]\n1","[minimum level]\n2",StringComparison.Ordinal)})
                Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(id,false,invalid,new('A',64)));
        }
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(3053,false,source,new('A',64)));
        return Task.CompletedTask;
    }
    internal static string Source(uint competition=0)
    {
        var text=new StringBuilder("[world drop]\n");
        for(int level=1;level<=200;level++)
        {
            text.Append(level).Append(" 0 ");
            text.Append(level<31?"3176 0 ":level<=40?"3051 1000 ":"3052 1000 ");
            text.Append("9999 ").Append(competition).Append(' ');
            for(int pair=2;pair<111;pair++)text.Append("0 0 ");
            text.Append("-1\n");
        }
        text.Append("[/world drop]\n");return text.ToString();
    }
    private static Task Rows()
    {
        string source=Source();
        var parsed=LocalAwakeningMaterialDropCatalog.Parse(source);
        Check.Equal(170,parsed.Rows.Length);Check.Equal((byte)31,parsed.Rows[0].IndexKey);
        Check.Equal(3051U,parsed.Rows[9].Item);Check.Equal(3052U,parsed.Rows[10].Item);
        Check.Equal((byte)200,parsed.Rows[^1].IndexKey);Check.Equal(1000U,parsed.Rows[^1].RawValue);
        Check.Equal(224,parsed.Rows[0].Columns.Length);
        // Native initial values, item identities and weights are source data,
        // rather than fixed seal-only constants from this synthetic fixture.
        var changed=LocalAwakeningMaterialDropCatalog.Parse(source.Replace("31 0 3051","31 1 3051",StringComparison.Ordinal)
            .Replace("3051 1000","3051 1001",StringComparison.Ordinal).Replace("41 0 3052","41 0 3051",StringComparison.Ordinal));
        Check.Equal(1U,changed.AllRows[30].Columns[1]);Check.Equal(1001U,changed.Rows[0].RawValue);
        Check.Equal(3051U,changed.AllRows[40].Item);
        foreach(string bad in new[]{source.Replace("32 0 3051","31 0 3051",StringComparison.Ordinal),
            source.Replace("3051 1000","3051 -2",StringComparison.Ordinal),source.Replace("-1\n","-2\n",StringComparison.Ordinal),
            source.Replace("3051 1000","3051 2147483648",StringComparison.Ordinal),source+"trailing"})
            Check.Throws<InvalidDataException>(()=>LocalAwakeningMaterialDropCatalog.Parse(bad));
        return Task.CompletedTask;
    }
    private static Task Roll()
    {
        LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('B',64));
        var templates=new[]{Template(3051),Template(3052)};
        var monster=new LocalDungeonMonster(12345,31,0);var room=new LocalDungeonRoom(0,0,77,[monster]);
        var definition=new LocalDungeonDefinition(99,1,0,0,0,room){Rooms=[room],ResourceHash=new('A',64),UsesOrdinaryRewards=false};
        LocalDungeonState Run(LocalDungeonDefinition d)=>new(Guid.Parse("00000000-0000-0000-0000-000000000001"),1,1,
            LocalDungeonPhase.Ready,1,[],d){RunId=Guid.Parse("00000000-0000-0000-0000-000000000002"),Room=d.Start};
        var catalog=LocalAwakeningMaterialDropCatalog.Parse(Source(),templates,[definition]);
        var run=Run(definition);int hits=0;
        for(uint seed=0;seed<1000;seed++)
        {
            var current=run with {Seed=seed};var rewards=catalog.Roll(current,402,monster);
            Check.True(rewards.SequenceEqual(catalog.Roll(current,402,monster)));
            if(!rewards.IsEmpty){hits++;Check.Equal(1,rewards.Length);Check.Equal(3051U,rewards[0].Template!.TemplateId);}
        }
        Check.True(hits is >0 and <40,"World-only seal weight1000 uses A21 denominator100000");
        foreach(byte level in new byte[]{30,31,40,41,100,101})
            Check.Equal(level is >=31 and <=40?3051U:level is >=41 and <=100?3052U:0U,LocalAwakeningMaterialDropRules.ItemForLevel(level));
        foreach(var excluded in new[]{monster with {AiScriptIndex=0},monster with {Dummy=true},monster with {BlocksRoom=false},monster with {Type=5},monster with {Level=200}})
        {
            var otherRoom=room with {Monsters=[excluded]};var other=definition with {Start=otherRoom,Rooms=[otherRoom]};
            var denied=LocalAwakeningMaterialDropCatalog.Parse(Source(),templates,[other]);
            Check.True(denied.Roll(Run(other),402,excluded).IsEmpty);
        }
        foreach(var excluded in new[]{definition with {DisableDrops=true},definition with {Tournament=new(77,75,[],3329)}})
        {
            var denied=LocalAwakeningMaterialDropCatalog.Parse(Source(),templates,[excluded]);
            Check.True(denied.Roll(Run(excluded),402,monster).IsEmpty);
        }
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run,403,monster));
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run with {Definition=definition with {ResourceHash=new('C',64)}},402,monster));
        Check.True(!LocalAwakeningMaterialDropRules.IsSealReward(new(0,Template(3051) with {FirstBagSlot=65})));
        Check.Equal(new string('A',64),LocalAwakeningMaterialDropRules.CombineHash(new('A',64),""));
        Check.True(LocalAwakeningMaterialDropRules.CombineHash(new('A',64),catalog.Hash)!=LocalAwakeningMaterialDropRules.CombineHash("",catalog.Hash));
        return Task.CompletedTask;
    }
    private static Task ClassicHellFrozen()
    {
        var source=new LocalDungeonMonster(12345,81,0);
        var start=new LocalDungeonRoom(0,0,100,[],1);
        var ordinary=new LocalDungeonRoom(1,0,101,[source],4);
        var def=new LocalDungeonDefinition(99,1,0,1,0,start)
            {Rooms=[start,ordinary],ResourceHash=new('A',64),HellDungeon=true,SelectableDifficulties=[0,3]};
        var phase=source with {Code=1051,HellPhase=1};
        var replacement=ordinary with {MapId=60070,Monsters=[source,phase]};
        var plan=new LocalClassicHellPlan(new(3330,24,"ticket","classic",[]),1,0,replacement,1);
        var active=LocalClassicHellRules.Activate(def.SelectDifficulty(3)!,plan);
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,19,[99],active)
            {RunId=Guid.NewGuid(),Room=replacement,ActorFirst=402};
        var catalog=LocalAwakeningMaterialDropCatalog.Parse(Source(),[
            DungeonDropIntegrationTests.SealTemplate(3051),DungeonDropIntegrationTests.SealTemplate(3052)],[def]);
        ushort first=LocalDungeonNavigation.ActorBase(run);
        Check.True(catalog.Roll(run,first,source).Length<=3);
        Check.True(catalog.Roll(run,checked((ushort)(first+1)),phase).Length<=3);
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run,first,phase));
        var forged=active with {ResourceHash=new('B',64)};
        Check.Throws<InvalidDataException>(()=>catalog.Roll(run with {Definition=forged},first,source));
        return Task.CompletedTask;
    }

    private static Task WatcherFrozen()
    {
        LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('B',64));
        var templates=new[]{Template(3051),Template(3052)};
        var tickets=new LocalWatcherTickets(27,new(10312874,new('D',64),false),[],new('E',64));
        var source=new LocalWatcherResources(new('B',64),tickets,100000,300000,
            ImmutableDictionary<uint,int>.Empty.Add(109013264,1800),
            [new(109013261,0,150000),new(109013271,0,5500)]);
        var plan=new LocalWatcherReward(LocalWatcherRules.Policy,new('C',64),source.Hash,155500,null,null);
        var monster=new LocalDungeonMonster(109013264,135,0);
        var room=new LocalDungeonRoom(0,0,100003443,[monster]);
        var prepared=new LocalDungeonDefinition(LocalWatcherRules.Dungeon,100,0,0,0,room)
            {Rooms=[room],ResourceHash=new('6',64),BasisLevel=135,EntryTicketCount=27,SelectableDifficulties=[0],
                DisableClearReward=true,Watcher=source};
        var frozen=LocalWatcherRules.Freeze(prepared,plan);
        Check.True(prepared.MatchesPreparedVariant(frozen));
        var run=new LocalDungeonState(Guid.Parse("00000000-0000-0000-0000-000000000001"),1,1,LocalDungeonPhase.Ready,
            LocalWatcherRules.Gate,[],frozen,7){RunId=Guid.Parse("00000000-0000-0000-0000-000000000002"),Room=room};
        var catalog=LocalAwakeningMaterialDropCatalog.Parse(Source(),templates,[prepared]);
        ushort actor=LocalDungeonNavigation.ActorBase(run);
        var rewards=catalog.Roll(run,actor,monster);
        Check.True(rewards.Length<=3);
        Check.True(!rewards.Any(reward=>reward.Template is null||reward.Gold!=0));
        Check.True(catalog.Roll(run,actor,monster).SequenceEqual(rewards));
        return Task.CompletedTask;
    }
    private static string Direct(uint item,string probabilities="1000000 1000000 1000000 1000000 1000000",int difficulty=-1)
        =>$"0 56107 {item} {probabilities} 1 1 1 1 1 0 0 {difficulty} 0\n";
    private static string IndependentSource(string rows)=>"[independent drop]\n"+rows+"[/independent drop]";
    private static Task Sampling()
    {
        var random=new LocalAwakeningLcg(1);
        foreach(int expected in new[]{707713,278907,671508,716191,145377,825599,265238,859463})Check.Equal(expected,random.Next(1000000));
        var world=LocalAwakeningMaterialDropCatalog.Parse(Source());
        var empty=LocalAwakeningMaterialDropCatalog.ParseIndependent(IndependentSource(""));
        ImmutableArray<uint> Sample(LocalAwakeningIndependentResource entries,byte level,byte difficulty,uint seed)
            =>LocalAwakeningMaterialDropCatalog.Sample(world,entries,56107,level,difficulty,seed);
        Check.True(Sample(empty,31,0,25368).SequenceEqual(new uint[]{3051})); // Next(100000)=999.
        Check.True(Sample(empty,31,0,99709).IsEmpty); // Exactly1000 must fail the strict comparison.
        Check.True(Sample(empty,199,0,25368).SequenceEqual(new uint[]{3052}));
        Check.True(Sample(empty,200,0,25368).IsEmpty);Check.True(Sample(empty,0,0,25368).IsEmpty);
        var competitive=LocalAwakeningMaterialDropCatalog.Parse(Source(99000));
        Check.True(LocalAwakeningMaterialDropCatalog.Sample(competitive,empty,56107,31,0,25368).IsEmpty,
            "A trigger must retain the non-seal competitor (second draw exceeds the first1000), without reroll");
        var both=LocalAwakeningMaterialDropCatalog.ParseIndependent(IndependentSource(Direct(3051)+Direct(3052)));
        Check.True(Sample(both,31,0,66).SequenceEqual(new uint[]{3051,3052,3051}),"Two independent hits and one world hit must coexist");
        Check.True(Sample(both,200,0,66).SequenceEqual(new uint[]{3051,3052}),"Level200 only suppresses the world channel");
        var zero=LocalAwakeningMaterialDropCatalog.ParseIndependent(IndependentSource(Direct(3051,"0 0 0 0 0")));
        Check.True(Sample(zero,31,0,25368).SequenceEqual(Sample(empty,31,0,25368)),"Zero probability does not consume a draw");
        var edge=LocalAwakeningMaterialDropCatalog.ParseIndependent(IndependentSource(Direct(3051,"707713 707714 0 0 1000000")));
        Check.True(Sample(edge,200,0,1).IsEmpty);Check.True(Sample(edge,200,1,1).SequenceEqual(new uint[]{3051}));
        Check.True(Sample(edge,200,2,1).IsEmpty);Check.True(Sample(edge,200,255,1).SequenceEqual(new uint[]{3051}));
        var restricted=LocalAwakeningMaterialDropCatalog.ParseIndependent(IndependentSource(Direct(3051,difficulty:2)));
        Check.True(Sample(restricted,200,1,1).IsEmpty);Check.True(Sample(restricted,200,2,1).SequenceEqual(new uint[]{3051}));
        return Task.CompletedTask;
    }
    private static Task Independent()
    {
        const string replacement="0 999 0 40 40 40 40 40 1 1 1 1 1 0 0 -1 5\n[list]\n9000 100 9001 100\n[/list]\n"
            +"[replace list]\n[dungeon condition]\n2 100000209 100000211 1 2 9002 100 9003 100\n[/replace list]\n";
        string source=IndependentSource(replacement+Direct(3051)+Direct(3052));
        var resource=LocalAwakeningMaterialDropCatalog.ParseIndependent(source);
        Check.Equal(3,resource.RecordCount);Check.Equal(1,resource.ReplacementCount);Check.Equal(2,resource.Seals.Length);
        foreach(string bad in new[]{source+"garbage",source.Replace("[/replace list]","",StringComparison.Ordinal),
            source.Replace("9002 100","3051 100",StringComparison.Ordinal),source.Replace("9003 100","9003",StringComparison.Ordinal),
            source.Replace("0 0 -1 0","1 100 -1 0",StringComparison.Ordinal),source.Replace("1 1 1 1 1 0 0 -1 0","2 1 1 1 1 0 0 -1 0",StringComparison.Ordinal),
            IndependentSource(Direct(3051)+Direct(3051)),IndependentSource(Direct(3051,"1000001 0 0 0 0"))})
            Check.Throws<InvalidDataException>(()=>LocalAwakeningMaterialDropCatalog.ParseIndependent(bad));
        return Task.CompletedTask;
    }
    internal static void ActualResources(PvfResourceProvider provider)
    {
        var items=new LocalPvfItemTemplates(provider);
        items.Prepare(LocalAwakeningMaterialDropCatalog.PrepareIds);
        foreach(uint id in LocalAwakeningMaterialDropCatalog.PrepareIds)
        {
            var template=items.Get(id)??throw new InvalidDataException("Actual awakening seal template is unsupported: "+id);
            Check.True(LocalAwakeningMaterialDropRules.IsSealReward(new(0,template)));
        }
        var parsed=LocalAwakeningMaterialDropCatalog.Parse(provider.ReadText("etc/worlddrop.etc",1024*1024));
        Check.Equal(10,parsed.Rows.Count(row=>row.Item==3051));
        Check.Equal(160,parsed.Rows.Count(row=>row.Item==3052));
        Check.True(parsed.Rows.All(row=>row.RawValue==1000));
        Check.Equal(200,parsed.AllRows.Length);
        var independent=LocalAwakeningMaterialDropCatalog.ParseIndependent(provider.ReadText("etc/independent_drop.etc",1024*1024));
        Check.Equal(2000,independent.RecordCount);Check.Equal(9,independent.ReplacementCount);Check.Equal(24,independent.Seals.Length);
        Check.Equal(12,independent.Seals.Select(row=>row.Monster).Distinct().Count());
        Check.True(independent.Seals.All(row=>row.Probabilities.All(value=>value==20000)&&row.Difficulty==-1));
    }
}
