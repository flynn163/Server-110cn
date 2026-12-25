using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110AdventureQuestMazeTests
{
    private const ushort Quest7939=7939,Quest7940=7940;
    private const uint OrdinaryMap=58548,Quest7939Start=655811,Quest7939Boss=655814,Quest7940Start=655821,Quest7940Boss=655824;
    private const uint AdventureMonster=107012150,DummyBoss=5,CinematicDummy=63821;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Adventure quest mazes parse dummy boss rows and keep ordinary Mirkwood selectable",SyntheticCatalog);
        yield return ("Adventure clear-map objectives complete only after the dedicated boss map is cleared",ClearMapProgress);
        yield return ("Adventure dummy boss rooms clear from committed dummy deaths",DummyBossClear);
        string? pvf=ActualPvfPath(),profile=ActualProfilePath();
        if(pvf is not null&&profile is not null)
            yield return ("110CN actual PVF quests 7939 and 7940 enter dedicated Mirkwood mazes and clear their maps",ActualResources);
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

    private static Task SyntheticCatalog()
    {
        string source=ResourceCacheTests.Write("adventure-quest-mirkwood",
            Entry("list/worldmap.lst","2 `worldmap/gran.wmp`\n"),
            Entry("worldmap/gran.wmp","[dungeon]\n3 -1\n[/dungeon]\n"),
            Entry("list/dungeon.lst","3 `dungeon/mirkwood.dgn`\n"),
            Entry("dungeon/mirkwood.dgn",Dungeon()),
            Entry("list/map.lst",$"{OrdinaryMap} `map/{OrdinaryMap}.map`\n{Quest7939Start} `map/{Quest7939Start}.map`\n{Quest7939Boss} `map/{Quest7939Boss}.map`\n{Quest7940Start} `map/{Quest7940Start}.map`\n{Quest7940Boss} `map/{Quest7940Boss}.map`\n"),
            Entry($"map/{OrdinaryMap}.map",OrdinaryRoom()),
            Entry($"map/{Quest7939Start}.map",AdventureRoom(false)),
            Entry($"map/{Quest7939Boss}.map",AdventureRoom(true)),
            Entry($"map/{Quest7940Start}.map",AdventureRoom(false)),
            Entry($"map/{Quest7940Boss}.map",AdventureRoom(true)),
            Entry("list/monster.lst",$"{AdventureMonster} `monster/adventure.mob`\n{DummyBoss} `monster/dummy.mob`\n{CinematicDummy} `monster/cinematic.mob`\n1 `monster/goblin.mob`\n"),
            Entry("monster/adventure.mob","[name]\n`Adventure`\n"),
            Entry("monster/dummy.mob","[name]\n`Dummy`\n"),
            Entry("monster/cinematic.mob","[name]\n`Cinematic`\n"),
            Entry("monster/goblin.mob","[name]\n`Goblin`\n"),
            Entry("list/cinematic.lst","1 `cinematic/dummy.cmt`\n"),
            Entry("cinematic/dummy.cmt","[SCENARIO]\n[/SCENARIO]\n"));
        using var resources=new PvfResourceProvider(source);
        var catalog=new LocalDungeonCatalog(resources);
        var ordinary=catalog.Get(2,3,75)!;
        Check.Equal((byte)0,ordinary.MazeIndex);Check.True(ordinary.QuestConnections.IsEmpty);
        Check.Equal(OrdinaryMap,ordinary.Start.MapId);

        var idle=Character(75);
        Check.Equal(ordinary,catalog.GetForCharacter(2,3,idle,0,[],0));
        Check.Throws<InvalidDataException>(()=>catalog.GetForCharacter(2,3,idle,Quest7939,[],0));

        foreach(ushort quest in new[]{Quest7939,Quest7940})
        {
            var actor=Character(75,quest);
            uint hintMap=quest==Quest7939?Quest7939Boss:Quest7940Boss;
            uint startMap=quest==Quest7939?Quest7939Start:Quest7940Start;
            foreach(uint hint in new uint[]{quest,0})
            {
                var maze=catalog.GetForCharacter(2,3,actor,hint,[quest],0);
                Check.True(maze is not null&&maze.QuestConnections.SetEquals([quest]),
                    $"Q{quest} hint {hint} did not select its dedicated maze");
                Check.Equal(startMap,maze!.Start.MapId);
                Check.True(maze.Start.Monsters.Any(monster=>monster.Code==AdventureMonster&&!monster.Dummy&&monster.BlocksRoom));
                var boss=maze.Rooms.Single(room=>room.X==maze.BossX&&room.Y==maze.BossY);
                Check.Equal(hintMap,boss.MapId);
                Check.True(boss.Monsters.Any(monster=>monster is {Code:DummyBoss,Type:3,Dummy:true,BlocksRoom:true}));
                Check.True(boss.Monsters.Any(monster=>monster is {Code:CinematicDummy,Dummy:true}));
                Check.True(LocalDungeonCombatRules.DungeonClearPlaceholderRoom(maze,boss)
                    ||boss.Monsters.Any(monster=>monster.Type==3));
            }
            Check.Throws<InvalidDataException>(()=>catalog.GetForCharacter(2,3,idle,quest,[],0));
            var ordinaryHint=catalog.GetForCharacter(2,3,idle,0,[],0);
            Check.True(ordinaryHint is not null&&ordinaryHint.QuestConnections.IsEmpty,
                $"Q{quest} leaked into ordinary Mirkwood without a qualified quest");
        }
        return Task.CompletedTask;
    }

    private static Task ClearMapProgress()
    {
        var quest=ClearMapQuest(Quest7939,Quest7939Boss);
        var catalog=new StubQuests(quest);
        var actor=Character(75,Quest7939);
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
        Check.Equal(1u,LocalQuestsRules.Remaining(actor,assets,quest,catalog));
        var ordinary=LocalQuestsRules.AdvanceDungeon(actor,assets,
            new("ordinary-clear",3,LocalQuestDungeonEventKind.RoomCleared,MapId:OrdinaryMap),catalog);
        Check.Equal(1u,LocalQuestsRules.Remaining(ordinary,assets,quest,catalog));
        var wrongDungeon=LocalQuestsRules.AdvanceDungeon(actor,assets,
            new("other-dungeon",4,LocalQuestDungeonEventKind.RoomCleared,MapId:Quest7939Boss),catalog);
        Check.Equal(1u,LocalQuestsRules.Remaining(wrongDungeon,assets,quest,catalog));
        var cleared=LocalQuestsRules.AdvanceDungeon(actor,assets,
            new("adventure-clear",3,LocalQuestDungeonEventKind.RoomCleared,MapId:Quest7939Boss),catalog);
        Check.Equal(0u,LocalQuestsRules.Remaining(cleared,assets,quest,catalog));
        var maze=new LocalDungeonDefinition(3,1,3,1,0,new(0,0,Quest7939Start,[]))
        {
            Rooms=[new(0,0,Quest7939Start,[]),new(1,0,Quest7939Boss,[new(DummyBoss,75,3){Dummy=true}])],
            QuestConnections=[Quest7939]
        };
        LocalQuestsRules.RequireDungeonObjective(quest,LocalDungeonState.Empty with {Definition=maze},catalog);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(quest,
            LocalDungeonState.Empty with {Definition=maze with {Rooms=[new(0,0,OrdinaryMap,[])],Start=new(0,0,OrdinaryMap,[])}},catalog));
        return Task.CompletedTask;
    }

    private static Task DummyBossClear()
    {
        var start=new LocalDungeonRoom(0,0,Quest7939Start,[new(AdventureMonster,75,0)]);
        var boss=new LocalDungeonRoom(1,0,Quest7939Boss,
        [
            new(DummyBoss,75,3){Dummy=true},
            new(CinematicDummy,75,3){Dummy=true}
        ]);
        var definition=new LocalDungeonDefinition(3,1,3,1,0,start)
        {
            Rooms=[start,boss],QuestConnections=[Quest7939],ResourceHash=new('A',64)
        };
        Check.True(LocalDungeonCombatRules.DungeonClearPlaceholderRoom(definition,boss));
        var run=LocalDungeonState.Empty with
        {
            RunId=Guid.NewGuid(),Definition=definition,Room=boss,Phase=LocalDungeonPhase.Ready
        };
        Check.True(!LocalDungeonCombatRules.RoomCleared(run,boss));
        Check.True(!LocalDungeonCombatRules.DungeonClearEvidence(run,boss,false));
        ushort first=LocalDungeonNavigation.ActorBase(run);
        var oneDead=run with {DeadActors=run.DeadActors.Add(first)};
        Check.True(!LocalDungeonCombatRules.RoomCleared(oneDead,boss));
        var allDead=oneDead with {DeadActors=oneDead.DeadActors.Add(checked((ushort)(first+1)))};
        Check.True(LocalDungeonCombatRules.RoomCleared(allDead,boss));
        Check.True(LocalDungeonCombatRules.DungeonClearEvidence(allDead,boss,false));
        return Task.CompletedTask;
    }

    private static Task ActualResources()
    {
        string pvf=ActualPvfPath()!,profile=ActualProfilePath()!;
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var quests=new LocalQuestCatalog(provider);
        quests.Prepare([Quest7939,Quest7940,3678]);
        var dungeons=new LocalDungeonCatalog(provider,quests);
        var maps=provider.ReadIndex("map",provider.BudgetPolicy.MaxListBytes);
        var monsters=provider.ReadIndex("monster",provider.BudgetPolicy.MaxListBytes);
        Check.True(monsters.Entries.ContainsKey(AdventureMonster),"Monster 107012150 is missing from the 110CN monster index");
        Check.True(monsters.Entries.ContainsKey(DummyBoss),"Dummy monster 5 is missing from the 110CN monster index");
        Check.True(monsters.Entries.ContainsKey(CinematicDummy),"Monster 63821 is missing from the 110CN monster index");

        foreach(var (id,expectedMap) in new (ushort Id,uint? Map)[]{(Quest7939,Quest7939Boss),(Quest7940,null)})
        {
            var quest=quests.Get(id);
            Check.True(quest is {UnsupportedReason:null,HasUnsupportedEligibility:false},
                $"Q{id} failed preparation: {quest?.UnsupportedReason}");
            Check.Equal(LocalQuestKind.ClearMap,quest!.Kind);
            Check.True(quest.DestinationDungeons.Contains(3),$"Q{id} does not declare dungeon 3");
            uint target=checked((uint)quest.Data[0]);
            if(expectedMap is {} map)Check.Equal(map,target);
            Check.True(maps.Entries.ContainsKey(target),$"Q{id} clear-map target {target} is missing");
            Check.True(quest.MinimumLevel<=75&&quest.MaximumLevel>=75,$"Q{id} rejects a level 75 character");

            var flags=quest.Required.SelectMany(group=>group).Distinct()
                .ToImmutableDictionary(previous=>previous,_=>(byte)1);
            var actor=Character(75) with
            {
                Gameplay=LocalGameplayProfile.Empty with
                {
                    Initialized=true,
                    Progression=LocalProgressionState.Empty with {GrowType=1},
                    Quests=LocalQuestState.Empty with {Cleared=flags}
                }
            };
            var unaccepted=dungeons.GetForCharacter(2,3,actor,id,[id],0);
            Check.True(unaccepted is null||!unaccepted.QuestConnections.Contains(id),
                $"Q{id} selected a maze without an active quest");
            var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,actor.Id,actor.Revision,[]);
            actor=LocalQuestsRules.Accept(actor,assets,quest,quests);
            Check.True(dungeons.AvailableForCharacter(2,actor).Contains(3),$"Q{id} lost the dungeon 3 selector");
            var state=actor.Gameplay.Quests;
            var stale=state.Active[id] with {ObjectiveHash="stale"};
            foreach(var invalid in new[]{state with {Active=state.Active.SetItem(id,stale)},
                state with {Cleared=state.Cleared.SetItem(id,1)}})
            {
                var rejected=actor with {Gameplay=actor.Gameplay with {Quests=invalid}};
                Check.True(dungeons.GetForCharacter(2,3,rejected,id,[id],0) is {MazeIndex:0,QuestConnections.IsEmpty:true},
                    $"Q{id} stale or cleared selector should fall back to ordinary Mirkwood");
            }
            foreach(uint hint in new uint[]{id,0})
            {
                LocalDungeonDefinition? definition=null;
                try{definition=dungeons.GetForCharacter(2,3,actor,hint,[id],0);}
                catch(InvalidDataException error)
                {
                    throw new InvalidOperationException($"Q{id} hint {hint} was rejected: {error.Message}",error);
                }
                Check.True(definition is not null&&definition.QuestConnections.Contains(id),
                    $"Q{id} hint {hint} did not select its dedicated maze");
                Check.True(definition!.Rooms.Any(room=>room.MapId==target||room.CinematicLayer?.MapId==target
                    ||room.MapAliases.Contains(target)||(!room.ExtraCinematicLayers.IsDefaultOrEmpty&&room.ExtraCinematicLayers.Any(layer=>layer.MapId==target))),
                    $"Q{id} maze does not contain clear-map target {target}");
                LocalQuestsRules.RequireDungeonObjective(quest,LocalDungeonState.Empty with {Definition=definition},quests);
                var boss=definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY);
                Check.True(HasClearPath(definition,boss),$"Q{id} boss room {boss.MapId} has no supported clear path");
                if(id==Quest7939)
                {
                    Check.True(definition.Rooms.SelectMany(room=>room.Monsters).Any(monster=>monster.Code==AdventureMonster),
                        "Q7939 maze is missing monster 107012150");
                    Check.True(boss.Monsters.Any(monster=>monster is {Code:DummyBoss,Dummy:true}),
                        "Q7939 boss room is missing dummy boss 5");
                    Check.True(boss.Monsters.Any(monster=>monster.Code==CinematicDummy),
                        "Q7939 boss room is missing monster 63821");
                }
                var remaining=actor;
                remaining=LocalQuestsRules.AdvanceDungeon(remaining,assets,
                    new($"clear-{id}-{target}",3,LocalQuestDungeonEventKind.RoomCleared,MapId:target),quests);
                Check.Equal(0u,LocalQuestsRules.Remaining(remaining,assets,quest,quests));
            }
        }
        var ordinary=dungeons.GetForCharacter(2,3,Character(75),0,[],0);
        Check.True(ordinary is not null&&ordinary.QuestConnections.IsEmpty&&ordinary.MazeIndex==0,
            "Ordinary Mirkwood entry changed after enabling adventure quest mazes");
        return Task.CompletedTask;
    }

    private static bool HasClearPath(LocalDungeonDefinition definition,LocalDungeonRoom bossRoom)
        =>bossRoom.Monsters.Any(monster=>monster.Type==3)
            ||bossRoom.Monsters.All(monster=>!monster.BlocksRoom)
            ||LocalDungeonCombatRules.DungeonClearPlaceholderRoom(definition,bossRoom)
            ||(bossRoom.CinematicLayer is {} layer&&layer.Monsters.Length>0);

    private static LocalCharacter Character(byte level,ushort? active=null)
    {
        var actor=TownRouteCatalogTests.Character(level) with {Level=level};
        var quests=LocalQuestState.Empty;
        if(active is {} id)
            quests=quests with {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,new(new('A',64),[1],[]))};
        return actor with
        {
            Gameplay=actor.Gameplay with
            {
                Initialized=true,
                Progression=actor.Gameplay.Progression with {GrowType=1},
                Quests=quests
            }
        };
    }

    private static LocalQuestDefinition ClearMapQuest(ushort id,uint map)=>
        new(id,LocalQuestKind.ClearMap,-1,[(int)map],new('A',64),75,255,-1,-1,-1,"mission",0,
            [[3678]],[],[],[],[],[],[],[],null)
        {DestinationDungeons=[3],Client110Verified=true};

    private static string Dungeon()=>
        "[minimum required level]\n1\n[basis level]\n5\n"
        +Maze(OrdinaryMap,null)
        +Maze(Quest7939Start,Quest7939,Quest7939Boss)
        +Maze(Quest7940Start,Quest7940,Quest7940Boss);

    private static string Maze(uint start,ushort? quest,uint? boss=null)
    {
        uint end=boss??start;
        string connection=quest is {} id?$"[quest connection]\n0 {id} -1\n":"";
        return "[maze info]\n"+connection+"[size]\n2 1\n[greed]\n`BBEE`\n[map specification]\n"
            +$"`map` 0 0 {start}\n`boss` 1 0 {end}\n[/map specification]\n[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";
    }

    private static string OrdinaryRoom()=>
        "[monster]\n1 1 0 100 200 0 1 1 `[fixed]` `[normal]`\n[/monster]\n";

    private static string AdventureRoom(bool boss)=>boss
        ?$"[monster]\n{DummyBoss} 1 0 120 200 0 1 1 `[fixed]` `[dummy]` `[boss]`\n{CinematicDummy} 1 0 140 200 0 1 1 `[fixed]` `[dummy]` `[boss]`\n[/monster]\n"
        :$"[monster]\n{AdventureMonster} 1 0 100 200 0 1 1 `[fixed]` `[normal]`\n[/monster]\n";

    private static (string Path,byte[] Body,int Type) Entry(string path,string text)
        =>(path,Encoding.ASCII.GetBytes(text),0);

    private sealed class StubQuests(LocalQuestDefinition quest) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>id==quest.Id?quest:null;
        public ImmutableArray<LocalQuestDefinition> All=>[quest];
        public uint ExperienceReward(LocalQuestDefinition definition,byte level)=>0;
        public bool TolerateCrossVersionActive=>true;
    }
}
