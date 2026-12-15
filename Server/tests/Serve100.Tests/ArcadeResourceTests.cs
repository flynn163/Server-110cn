using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class ArcadeResourceTests
{
    private const string Root="etc/pvparcade/";
    private const string DefaultPool="100 101 102 103 104 105 106";
    private const string SpecificPool="2001 2002 2003 2004 2005 2006 2007";
    private const string JobRules="""
        [Arcade ApcInfo]
        [growType]
        1
        [Arcade index]
        0
        [APC Index]
        1 1001 1 1099
        [/APC Index]
        [Random APC Index]
        2001 2002 2003 2004 2005 2006 2007
        [/Random APC Index]
        [Arcade index]
        1
        [APC Index]
        1 1002
        [/APC Index]
        [Arcade index]
        2
        [APC Index]
        1 1003
        [/APC Index]
        [Random APC Index]
        [/Random APC Index]
        [/Arcade ApcInfo]
        """;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Arcade catalog uses native three mode rounds revives and effective character opponent pools",Modes);
        yield return("Arcade catalog falls back for empty and absent character rules and keeps first duplicate round",Fallback);
        yield return("Arcade catalog checks default vector capacity before specific random override",Capacity);
        yield return("Arcade catalog rejects malformed pairs indices and missing APC definitions",Malformed);
        yield return("Arcade catalog freezes its resource identity before handler queries",Identity);
        foreach(var test in TrainingCases())yield return test;
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Arcade actual PVF freezes three difficulties and all native opponent definitions",ActualResources);}
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalArcadeCatalog(resources);Check.Equal(306,catalog.Prepare());
        var opponents=new HashSet<uint>();
        foreach(byte job in Enumerable.Range(0,17).Select(i=>(byte)i))
        foreach(byte grow in Enumerable.Range(0,6).Select(i=>(byte)i))
        foreach(byte difficulty in new byte[]{0,1,2})
        {
            var definition=catalog.Get(Character(job,grow),difficulty)!;
            Check.Equal(5+difficulty,definition.Rounds);
            Check.Equal(new[]{99,6,3}[difficulty],definition.MaximumRevives);
            Check.True(definition.Opponents.Count>=definition.Rounds);
            Check.Equal(64,definition.SourceHash.Length);opponents.UnionWith(definition.Opponents);
        }
        Check.Equal(149,opponents.Count);
        VerifyActualTraining(catalog);
        VerifyActualTrainingQuests(resources);
        var maps=resources.ReadIndex("map",1024*1024);
        Check.True(maps.Entries.TryGetValue(50036,out var path));
        Check.True(resources.ReadText(path!,1024*1024).Length>0);
        var towns=new LocalTownRoutes(resources);towns.Prepare();
        Check.True(towns.AllowsPosition(Character() with {Level=100},LocalDuelEntryRules.ArcadeEntrance));
        return Task.CompletedTask;
    }
    private static string Mode(int index,int rounds,int coins,string pool=DefaultPool)=>$"""
        [Arcade Info]
        [index]
        {index}
        [difficulty]
        {index}
        [max round]
        {rounds}
        [max UsebleCoin]
        {coins}
        [Random APC Index]
        {pool}
        [/Random APC Index]
        [/Arcade Info]

        """;
    private static Dictionary<string,string> Texts(string rules=JobRules,string? info=null)
    {
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            [Root+"arcadeinfo.etc"]=info??Mode(0,5,99)+Mode(1,6,6)+Mode(2,7,3),
            [Root+"arcadeapcinfolist.etc"]="0 `sword.etc` 9 `empty.etc` 15 `gunblade.etc`",
            [Root+"arcadeapclist/sword.etc"]=rules,
            [Root+"arcadeapclist/empty.etc"]="",
            [Root+"arcadeapclist/gunblade.etc"]="[Arcade ApcInfo]\n[growType]\n1\n[Arcade index]\n0\n[APC Index]\n[/APC Index]\n[/Arcade ApcInfo]"
        };
        foreach(int id in KnownIds())result[$"aicharacter/synthetic_{id}.aic"]="[minimum info]\n`SYNTHETIC` "+id;
        return result;
    }
    private static IEnumerable<int> KnownIds()=>Enumerable.Range(100,7).Concat([1001,1002,1003]).Concat(Enumerable.Range(2001,7));
    private static Dictionary<long,string> Aics()=>KnownIds().ToDictionary(id=>(long)id,id=>$"aicharacter/synthetic_{id}.aic");
    private static LocalArcadeCatalog Catalog(string rules=JobRules,string? info=null)=>new(Texts(rules,info),Aics());
    private static LocalCharacter Character(byte job=0,byte grow=1)=>
        new(1,0,"SYNTHETIC",job,100,0,1,new(ImmutableDictionary<string,long>.Empty),38,1,450,234,5,0,"SYNTHETIC")
        {Gameplay=LocalGameplayProfile.Empty with {Progression=LocalProgressionState.Empty with {GrowType=grow}}};
    private static Task Modes()
    {
        var catalog=Catalog();Check.Throws<InvalidOperationException>(()=>catalog.Get(Character(),0));
        Check.Equal(306,catalog.Prepare());
        var normal=catalog.Get(Character(),0)!;Check.Equal((byte)0,normal.Difficulty);Check.Equal(5,normal.Rounds);Check.Equal(99,normal.MaximumRevives);
        Check.True(normal.Opponents.SetEquals(Enumerable.Range(2001,7).Select(value=>(uint)value).Append(1001u)));
        Check.True(!normal.Opponents.Contains(100)&&!normal.Opponents.Contains(1099)&&!normal.Opponents.Contains(1002));
        foreach(var (difficulty,rounds,coins,fixedApc) in new(byte,int,int,uint)[]{(1,6,6,1002),(2,7,3,1003)})
        {
            var mode=catalog.Get(Character(),difficulty)!;Check.Equal(rounds,mode.Rounds);Check.Equal(coins,mode.MaximumRevives);
            Check.True(mode.Opponents.SetEquals(Enumerable.Range(100,7).Select(value=>(uint)value).Append(fixedApc)));
        }
        Check.Equal(normal,catalog.Get(Character(grow:0x21),0));
        foreach(var c in new[]{Character(job:17),Character(grow:6),Character(grow:0x41)})Check.True(catalog.Get(c,0) is null);
        Check.True(catalog.Get(Character(),3) is null);return Task.CompletedTask;
    }
    private static Task Fallback()
    {
        var catalog=Catalog();catalog.Prepare();var expected=Enumerable.Range(100,7).Select(value=>(uint)value);
        foreach(var c in new[]{Character(job:9),Character(job:15),Character(job:16),Character(job:1),Character(grow:2)})
            foreach(byte difficulty in new byte[]{0,1,2})Check.True(catalog.Get(c,difficulty)!.Opponents.SetEquals(expected));
        var lower=Catalog(JobRules.Replace("Random APC Index","random apc index",StringComparison.Ordinal));lower.Prepare();
        Check.True(lower.Get(Character(),0)!.Opponents.SetEquals(catalog.Get(Character(),0)!.Opponents));
        var unmatched=Catalog(JobRules.Replace("[growType]\n1","[growType]\n45",StringComparison.Ordinal));unmatched.Prepare();
        Check.True(unmatched.Get(Character(grow:5),0)!.Opponents.SetEquals(expected),"Raw key45 must not be interpreted as base grow5");
        return Task.CompletedTask;
    }
    private static Task Capacity()
    {
        var catalog=Catalog(info:Mode(0,5,99,"100 101 102 103")+Mode(1,6,6)+Mode(2,7,3));catalog.Prepare();
        Check.True(catalog.Get(Character(),0) is not null&&catalog.Get(Character(job:9),0) is null);
        var rejected=Catalog(info:Mode(0,5,99,"100 101 102")+Mode(1,6,6)+Mode(2,7,3));rejected.Prepare();
        Check.True(rejected.Get(Character(),0) is null,"A large specific pool cannot bypass native default capacity");
        var repeats=Catalog(info:Mode(0,5,99,"100 100 100 100 100")+Mode(1,6,6)+Mode(2,7,3));repeats.Prepare();
        Check.True(repeats.Get(Character(job:9),0) is not null,"Native capacity counts vector rows before set projection");
        return Task.CompletedTask;
    }
    private static Task Malformed()
    {
        foreach(string rules in new[]{JobRules.Replace("1 1001 1 1099","1 1001 1",StringComparison.Ordinal),
            JobRules.Replace("1 1001 1 1099","0 1001",StringComparison.Ordinal),
            JobRules.Replace("1 1001 1 1099","6 1001",StringComparison.Ordinal),
            JobRules.Replace("1 1001 1 1099","1 0",StringComparison.Ordinal),
            JobRules.Replace(SpecificPool,"2001 2002 2003 2004 2005 2006 9999",StringComparison.Ordinal),
            JobRules.Replace("[/APC Index]","",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Catalog(rules).Prepare());
        foreach(string info in new[]{Mode(0,5,99)+Mode(1,6,6),Mode(0,5,99)+Mode(0,5,99)+Mode(1,6,6)+Mode(2,7,3),
            Mode(0,5,99).Replace("[difficulty]\n0","[difficulty]\n1",StringComparison.Ordinal)+Mode(1,6,6)+Mode(2,7,3),
            Mode(0,0,99)+Mode(1,6,6)+Mode(2,7,3),Mode(0,5,-1)+Mode(1,6,6)+Mode(2,7,3)})
            Check.Throws<InvalidDataException>(()=>Catalog(info:info).Prepare());
        var texts=Texts();texts.Remove("aicharacter/synthetic_1001.aic");
        Check.Throws<FileNotFoundException>(()=>new LocalArcadeCatalog(texts,Aics()).Prepare());
        var aics=Aics();aics.Remove(1001);Check.Throws<InvalidDataException>(()=>new LocalArcadeCatalog(Texts(),aics).Prepare());
        texts=Texts();texts[Root+"arcadeapcinfolist.etc"]="0 `../sword.etc`";
        Check.Throws<InvalidDataException>(()=>new LocalArcadeCatalog(texts,Aics()).Prepare());
        return Task.CompletedTask;
    }
    private static Task Identity()
    {
        var texts=Texts();var catalog=new LocalArcadeCatalog(texts,Aics());Check.Equal(306,catalog.Prepare());
        var before=catalog.Get(Character(),0)!;Check.Equal(64,before.SourceHash.Length);
        texts[Root+"arcadeapclist/sword.etc"]+="\n";Check.Equal(306,catalog.Prepare());
        Check.Equal(before,catalog.Get(Character(),0));
        var changed=new LocalArcadeCatalog(texts,Aics());changed.Prepare();
        Check.True(before.SourceHash!=changed.Get(Character(),0)!.SourceHash);
        return Task.CompletedTask;
    }
}
