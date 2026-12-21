using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110AdventureQuestNpcRangeTests
{
    private const ushort Quest7978=7978,Quest7979=7979,QuestBoard=8662;
    private const uint PilotNpc=11,GiverNpc=100000115,TurnInNpc=100000129,OtherNpc=77,BoardNpc=15;
    private const uint OtherGiverNpc=200,OtherTurnInNpc=201;
    private const ushort WestTown=40,WestArea=1,WestX=1557,WestY=149;
    private const ushort WestAltArea=4,WestAltX=885,WestAltY=238,WestFarArea=6;
    private const ushort BehemothTown=4,BehemothArea=1,BehemothX=449,BehemothY=205;
    private const ushort BoardTown=39,BoardArea=0,BoardX=838,BoardY=156;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN adventure quest 7978 binds Magata pilot Kagon at West Coast and remaining becomes 0 nearby",SyntheticWestCoastArrival);
        string? pvf=ActualPvfPath(),profile=ActualProfilePath();
        if(pvf is not null&&profile is not null)
            yield return ("110CN actual PVF quest 7978 reaches remaining 0 beside Kagon at West Coast 1557,149",ActualWestCoastArrival);
    }

    private static string? ActualPvfPath()
    {
        foreach(string? path in new[]
        {
            Environment.GetEnvironmentVariable("DNF110_PVF_PATH"),
            Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            @"C:\Games\110CN\110CN\Script.pvf"
        })
            if(!string.IsNullOrWhiteSpace(path)&&File.Exists(path))return path;
        return null;
    }

    private static string? ActualProfilePath()
    {
        foreach(string? path in new[]
        {
            Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH"),
            Path.Combine(Program.Root,"Data","Client110Profile.json"),
            Path.Combine(Program.Root,"Data","Pvf","Client110Profile.json"),
            @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json"
        })
            if(!string.IsNullOrWhiteSpace(path)&&File.Exists(path))return path;
        return null;
    }

    private static Task SyntheticWestCoastArrival()
    {
        // Real 110CN PVF: quest 7978 has no [go guide], and giver 100000115 /
        // turn-in 100000129 are absent from every town [NPC] section. Kagon 11
        // still appears in Behemoth town 4 and three West Coast areas.
        string source=ResourceCacheTests.Write("adventure-quest-7978-npc-range",
            Entry("list/quest.lst",$"{Quest7978} `n_quest/adventure_7978.qst`\n{Quest7979} `n_quest/adventure_7979.qst`\n{QuestBoard} `n_quest/board_8662.qst`\n"),
            Entry("n_quest/adventure_7978.qst",ReachQuest(Quest7978,PilotNpc,GiverNpc,TurnInNpc,goGuide:false)),
            Entry("n_quest/adventure_7979.qst",ReachQuest(Quest7979,OtherNpc,OtherGiverNpc,OtherTurnInNpc,goGuide:false)),
            Entry("n_quest/board_8662.qst",ReachQuest(QuestBoard,BoardNpc,GiverNpc,TurnInNpc,goGuide:false)),
            Entry("n_quest/questparameter.etc",ExperienceTable()),
            Entry("list/town.lst",$"{BehemothTown} `town/behemoth.twn`\n{BoardTown} `town/hendon.twn`\n{WestTown} `town/westcoast.twn`\n"),
            Entry("town/behemoth.twn",TownArea(BehemothArea,"behemoth.map")),
            Entry("town/hendon.twn",TownArea(BoardArea,"hendon.map")),
            Entry("town/westcoast.twn",TownAreas((WestArea,"westcoast_dock.map"),(WestAltArea,"westcoast_alt.map"),(WestFarArea,"westcoast_far.map"))),
            Entry("map/behemoth.map",NpcMap((PilotNpc,BehemothX,BehemothY),(OtherNpc,500,210),(BoardNpc,400,200))),
            Entry("map/hendon.map",NpcMap((BoardNpc,BoardX,BoardY))),
            Entry("map/westcoast_dock.map",NpcMap((PilotNpc,WestX,WestY),(OtherNpc,1500,180),(OtherGiverNpc,1400,160),(OtherTurnInNpc,1420,160))),
            Entry("map/westcoast_alt.map",NpcMap((PilotNpc,WestAltX,WestAltY))),
            Entry("map/westcoast_far.map",NpcMap((PilotNpc,WestX,WestY))));
        using var provider=new PvfResourceProvider(source,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalQuestCatalog(provider);
        Check.Equal(3,catalog.Prepare([Quest7978,Quest7979,QuestBoard]));

        var quest=catalog.Get(Quest7978)!;
        Check.True(quest is {UnsupportedReason:null,Kind:LocalQuestKind.ReachRange,Subtype:0,Client110Verified:true});
        Check.True(quest.Data.SequenceEqual(new[]{11,50,50}));
        Check.True(quest.NpcRangeTarget is {NpcId:PilotNpc,Town:WestTown,Area:WestArea,X:WestX,Y:WestY,Client110Dynamic:true},
            "Quest 7978 must bind Kagon at West Coast dock 1557,149 even when giver and turn-in NPCs are absent from town maps");

        var other=catalog.Get(Quest7979)!;
        Check.True(other.NpcRangeTarget is {NpcId:OtherNpc,Town:WestTown,Area:WestArea,X:1500,Y:180,Client110Dynamic:true},
            "A second multi-town NPC must still follow the giver/turn-in town when those NPCs are on the map");

        var board=catalog.Get(QuestBoard)!;
        Check.True(board.NpcRangeTarget is {NpcId:BoardNpc,Town:BoardTown,Area:BoardArea,X:BoardX,Y:BoardY,Client110Dynamic:true},
            "Confirmed NPC 15 town preference must stay on HendonMyre");

        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        var routes=new AllowTownRoutes();
        var nearby=CharacterAt(WestTown,WestArea,WestX,WestY,quest);
        Check.Equal(1u,LocalQuestsRules.Remaining(nearby,assets,quest,catalog));
        var arrived=LocalQuestTownRange.Advance(nearby,nearby,[quest],routes);
        Check.Equal(0u,arrived.Gameplay.Quests.Active[Quest7978].Remaining[0]);
        Check.Equal(0u,LocalQuestsRules.Remaining(arrived,assets,quest,catalog));
        Check.True(LocalQuestTownRange.HasArrival(arrived.Gameplay.Quests.Active[Quest7978],quest));

        var liveNearby=CharacterAt(WestTown,WestArea,1555,167,quest);
        var liveArrived=LocalQuestTownRange.Advance(liveNearby,liveNearby,[quest],routes);
        Check.Equal(0u,LocalQuestsRules.Remaining(liveArrived,assets,quest,catalog));

        var wrongTown=CharacterAt(BehemothTown,BehemothArea,BehemothX,BehemothY,quest);
        var stayed=LocalQuestTownRange.Advance(wrongTown,wrongTown,[quest],routes);
        Check.Equal(1u,LocalQuestsRules.Remaining(stayed,assets,quest,catalog));
        Check.True(!LocalQuestTownRange.HasArrival(stayed.Gameplay.Quests.Active[Quest7978],quest));
        return Task.CompletedTask;
    }

    private static Task ActualWestCoastArrival()
    {
        string pvf=ActualPvfPath()!,profile=ActualProfilePath()!;
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalQuestCatalog(provider);
        catalog.Prepare();
        var quest=catalog.Get(Quest7978);
        Check.True(quest is {UnsupportedReason:null,Kind:LocalQuestKind.ReachRange,Subtype:0},
            $"Q7978 failed preparation: {quest?.UnsupportedReason}");
        Check.True(quest!.Data.SequenceEqual(new[]{11,50,50}));
        Check.True(quest.NpcRangeTarget is {NpcId:PilotNpc,Town:WestTown,Area:WestArea,X:WestX,Y:WestY},
            $"Q7978 target is town {quest.NpcRangeTarget?.Town} area {quest.NpcRangeTarget?.Area} at {quest.NpcRangeTarget?.X},{quest.NpcRangeTarget?.Y}");

        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);
        var routes=new AllowTownRoutes();
        var nearby=CharacterAt(WestTown,WestArea,WestX,WestY,quest);
        var arrived=LocalQuestTownRange.Advance(nearby,nearby,[quest],routes);
        Check.Equal(0u,arrived.Gameplay.Quests.Active[Quest7978].Remaining[0]);
        Check.Equal(0u,LocalQuestsRules.Remaining(arrived,assets,quest,catalog));

        var placements=IndexTownNpcs(provider);
        var quests=provider.ReadIndex("quest",provider.BudgetPolicy.MaxListBytes);
        foreach(var other in catalog.All.Where(q=>q.UnsupportedReason is null&&q.Kind==LocalQuestKind.ReachRange&&q.Subtype==0
            &&q.NpcRangeTarget is {Client110Dynamic:true}))
        {
            uint npc=(uint)other.Data[0];
            if(!placements.TryGetValue(npc,out var hits)||hits.Select(h=>h.Town).Distinct().Count()<2)continue;
            if(!quests.Entries.TryGetValue(other.Id,out string? questPath))continue;
            string text=provider.ReadText(questPath,provider.BudgetPolicy.MaxScriptBytes);
            if(UniqueContextTown(text,hits,placements) is not ushort expectedTown)continue;
            Check.True(other.NpcRangeTarget!.Town==expectedTown,
                $"Q{other.Id} NPC {npc} appears in multiple towns and quest context uniquely selects town {expectedTown}, got {other.NpcRangeTarget.Town}");
        }
        return Task.CompletedTask;
    }

    private static ushort? UniqueContextTown(string text,List<(ushort Town,ushort Area,ushort X,ushort Y)> hits,
        Dictionary<uint,List<(ushort Town,ushort Area,ushort X,ushort Y)>> placements)
    {
        var npcTowns=hits.Select(h=>h.Town).ToHashSet();
        if(TryGuideTown(text) is ushort guideTown&&npcTowns.Contains(guideTown))return guideTown;
        var giverTowns=NpcTowns(ReadNpcIndex(text,"npc index"),placements);
        var completeTowns=NpcTowns(ReadNpcIndex(text,"complete npc index"),placements);
        HashSet<ushort> context;
        if(giverTowns.Count>0&&completeTowns.Count>0)
        {
            var shared=giverTowns.Intersect(completeTowns).ToHashSet();
            context=shared.Count>0?shared:giverTowns.Union(completeTowns).ToHashSet();
        }
        else
        {
            context=giverTowns;
            context.UnionWith(completeTowns);
        }
        var matched=npcTowns.Intersect(context).ToArray();
        return matched.Length==1?matched[0]:null;
    }

    private static HashSet<ushort> NpcTowns(uint npcId,Dictionary<uint,List<(ushort Town,ushort Area,ushort X,ushort Y)>> placements)=>
        npcId==0||!placements.TryGetValue(npcId,out var hits)?[]:hits.Select(h=>h.Town).ToHashSet();

    private static uint ReadNpcIndex(string text,string tag)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,tag);
        if(blocks.Length==0)return 0;
        try
        {
            var values=LocalGameplayResourceText.Integers(blocks[^1]);
            return values.Length==1&&values[0]>0?(uint)values[0]:0;
        }
        catch(InvalidDataException){return 0;}
    }

    private static ushort? TryGuideTown(string text)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,"go guide");
        if(blocks.Length==0)return null;
        string[] tokens=blocks[^1].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        return tokens.Length>=2&&ushort.TryParse(tokens[0],out ushort town)&&town>0?town:null;
    }

    private static Dictionary<uint,List<(ushort Town,ushort Area,ushort X,ushort Y)>> IndexTownNpcs(PvfResourceProvider resources)
    {
        var result=new Dictionary<uint,List<(ushort Town,ushort Area,ushort X,ushort Y)>>();
        var towns=resources.ReadIndex("town",resources.BudgetPolicy.MaxListBytes);
        foreach(var entry in towns.Entries.OrderBy(e=>e.Key))
        {
            if(entry.Key is <=0 or >ushort.MaxValue)continue;
            ushort townId=(ushort)entry.Key;
            string townText;
            try{townText=resources.ReadText(LocalGameplayResourceText.Path(entry.Value,"town"),resources.BudgetPolicy.MaxScriptBytes);}
            catch(Exception ex) when(ex is InvalidDataException or FileNotFoundException){continue;}
            foreach(Match areaMatch in Regex.Matches(townText,@"(?ims)^[ \t]*\[area\]\s*(\d+)(.*?)^[ \t]*\[/area\]"))
            {
                if(!ushort.TryParse(areaMatch.Groups[1].Value,out ushort areaId))continue;
                foreach(Match mapMatch in Regex.Matches(areaMatch.Groups[2].Value,@"`([^`]+\.map)`",RegexOptions.IgnoreCase))
                {
                    string rawMap=mapMatch.Groups[1].Value.Replace('\\','/');
                    string mapText;
                    try
                    {
                        string path=rawMap.StartsWith("Contents/",StringComparison.OrdinalIgnoreCase)||rawMap.StartsWith("CommonMap/",StringComparison.OrdinalIgnoreCase)
                            ?rawMap:LocalGameplayResourceText.Path(rawMap,"map");
                        mapText=resources.ReadText(path,resources.BudgetPolicy.MaxScriptBytes);
                    }
                    catch(Exception ex) when(ex is InvalidDataException or FileNotFoundException){continue;}
                    foreach(Match npcBlock in Regex.Matches(mapText,@"(?ims)\[NPC\](.*?)\[/NPC\]"))
                    foreach(Match row in Regex.Matches(npcBlock.Groups[1].Value,@"(\d+)\s+`\[(?:left|right)\]`\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)",RegexOptions.IgnoreCase))
                    {
                        if(!uint.TryParse(row.Groups[1].Value,out uint npcId)||npcId==0
                            ||!ushort.TryParse(row.Groups[2].Value,out ushort x)
                            ||!ushort.TryParse(row.Groups[3].Value,out ushort y))continue;
                        if(!result.TryGetValue(npcId,out var list))result[npcId]=list=[];
                        list.Add((townId,areaId,x,y));
                    }
                }
            }
        }
        return result;
    }

    private static LocalCharacter CharacterAt(ushort town,ushort area,ushort x,ushort y,LocalQuestDefinition quest)=>
        new(1,0,"WestCoast",0,80,1,0,new(ImmutableDictionary<string,long>.Empty),town,area,x,y,5,0,"HASH")
        {
            Gameplay=LocalGameplayProfile.Empty with
            {
                Initialized=true,
                Quests=LocalQuestState.Empty with
                {
                    Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(quest.Id,
                        new(quest.Hash,[1],ImmutableHashSet<string>.Empty))
                }
            }
        };

    private static string ReachQuest(ushort id,uint npc,uint giver,uint complete,bool goGuide)=>
        "[grade]\n`[mission]`\n[npc index]\n"+giver+"\n[complete npc index]\n"+complete
        +"\n[job]\n`[all]`\n[grow type]\n-1\n[level]\n78 10000\n[type]\n`[reach the range]`\n[sub type]\n0\n[int data]\n"
        +npc+" 50 50\n[/int data]\n[reward type]\n`[item]`\n[reward int data]\n0 0\n[/reward int data]\n"
        +(goGuide?"[go guide]\n40 1 "+npc+" -1 `[bottom]`\n":"")
        +"[pre required quest]\n7977\n[/pre required quest]\n";

    private static string ExperienceTable()
    {
        string table="[difficulty]\n`10` 100\n[/difficulty]\n[exp reward table]\n100 -1\n200 -1\n[/exp reward table]\n";
        foreach(string name in new[]{"green","grey","epic green","epic grey"})table+=$"[{name} level penalty]\n10 20 50\n";
        return table+"[gold reward table]\n"+string.Join(' ',Enumerable.Repeat(100,200))+"\n";
    }

    private static string TownArea(ushort area,string map)=>TownAreas((area,map));

    private static string TownAreas(params (ushort Area,string Map)[] areas)=>
        string.Concat(areas.Select(a=>$"[area]\n{a.Area} `{a.Map}`\n[permission]\n[need level]\n1\n[/permission]\n`[normal]`\n[/area]\n"));

    private static string NpcMap(params (uint Id,ushort X,ushort Y)[] npcs)=>
        "[NPC]\n"+string.Join('\n',npcs.Select(n=>$"{n.Id} `[right]` {n.X} {n.Y} 0"))+"\n[/NPC]\n[town movable area]\n0 0 2000 400 40 1\n[/town movable area]\n";

    private static (string Path,byte[] Body,int Type) Entry(string path,string text)
        =>(path,Encoding.ASCII.GetBytes(text),0);

    private sealed class AllowTownRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
}
