using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalDungeonResourceIssue(uint Dungeon,int Maze,string Reason);
public sealed record LocalDungeonQuestOnlyMaze(uint Dungeon,int Maze,string DeclarationHash,ImmutableArray<ushort> SelectorQuests);

/// <summary>Resource-owned mainline admission. Worldmap conditions, accepted quest hashes and
/// complete maze resources are independent requirements; a client hint grants none of them.</summary>
internal sealed partial class LocalMainlineDungeonCatalog
{
    private const int Budget=1024*1024;
    private sealed record StoryRoute(int Gate,uint Dungeon,ushort Quest,string Grade,int ClearMap);
    private static readonly ImmutableArray<StoryRoute> StoryRoutes=[
        new(100,100000005,6069,"episode",100000155),new(100,100000005,6070,"episode",100000156),
        new(100,100000005,6071,"episode",100000157),new(191,100000556,12376,"episode",100002027),
        new(162,400001383,12430,"side",400004001)];
    private static readonly JsonSerializerOptions SnapshotJson=new(){IncludeFields=true,MaxDepth=128};
    private sealed record BlockedMaze(uint Dungeon,ushort Quest,string Reason);
    private sealed record PreparedMainline(ImmutableDictionary<int,ImmutableArray<LocalDungeonCatalog.SelectorRow>> Gates,
        ImmutableArray<LocalDungeonDefinition> Definitions,ImmutableArray<LocalDungeonResourceIssue> Issues,
        ImmutableArray<BlockedMaze> Blocked,ImmutableArray<LocalDungeonQuestOnlyMaze> QuestOnly)
    {
        internal LocalMainlineDungeonCatalog Bind(ILocalQuestCatalog quests)
            =>new(quests,Gates,Definitions,Issues,Blocked.ToImmutableDictionary(row=>(row.Dungeon,row.Quest),row=>row.Reason),QuestOnly);
    }
    private sealed record CachedMainline([property:JsonConverter(typeof(PreparedMainlineConverter))] PreparedMainline Value);
    private sealed class PreparedMainlineConverter : JsonConverter<PreparedMainline>
    {
        public PreparedMainlineConverter(){ }
        public override PreparedMainline? Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
        {
            var snapshot=JsonSerializer.Deserialize<PreparedMainline>(ref reader,SnapshotJson);
            if(snapshot is null)return null;
            // The ordinary parser shares Start with its room in the grid. Room
            // equality relies on that sharing for immutable monster collections.
            return snapshot with {Definitions=snapshot.Definitions.Select(definition=>definition with
                {Start=definition.Rooms.Single(room=>room.X==definition.Start.X&&room.Y==definition.Start.Y)}).ToImmutableArray()};
        }
        public override void Write(Utf8JsonWriter writer,PreparedMainline value,JsonSerializerOptions options)
            =>JsonSerializer.Serialize(writer,value,SnapshotJson);
    }
    private readonly ILocalQuestCatalog _quests;
    private readonly ImmutableDictionary<int,ImmutableArray<LocalDungeonCatalog.SelectorRow>> _gates;
    private readonly ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>> _dungeons;
    private readonly ImmutableDictionary<ushort,string> _questHashes;
    private readonly ImmutableDictionary<(uint,ushort),string> _blocked;
    internal ImmutableArray<LocalDungeonDefinition> Definitions {get;}
    internal ImmutableArray<LocalDungeonResourceIssue> Issues {get;}
    internal ImmutableArray<LocalDungeonQuestOnlyMaze> QuestOnlyMazes {get;}
    internal LocalMainlineDungeonCatalog BindCinematics(LocalDungeonCinematicBindings bindings)
        =>new(_quests,_gates,Definitions.Select(bindings.Bind).Where(HasSideStoryCinematicSources).ToImmutableArray(),Issues,_blocked,QuestOnlyMazes);
    private LocalMainlineDungeonCatalog(ILocalQuestCatalog quests,
        ImmutableDictionary<int,ImmutableArray<LocalDungeonCatalog.SelectorRow>> gates,
        ImmutableArray<LocalDungeonDefinition> definitions,ImmutableArray<LocalDungeonResourceIssue> issues,
        ImmutableDictionary<(uint,ushort),string> blocked,ImmutableArray<LocalDungeonQuestOnlyMaze> questOnly)
    {
        _quests=quests;_gates=gates;Definitions=definitions;Issues=issues;_blocked=blocked;QuestOnlyMazes=questOnly;
        _dungeons=definitions.GroupBy(d=>d.Id).ToImmutableDictionary(g=>g.Key,g=>g.OrderBy(d=>d.MazeIndex).ToImmutableArray());
        _questHashes=quests.All.ToImmutableDictionary(q=>q.Id,q=>q.Hash);
    }
    internal bool Contains(int gate,uint id)=>_gates.TryGetValue(gate,out var rows)&&rows.Any(row=>row.Dungeon==id);
    // Quest 12430 supplies only its clear-map target. Its gate and maze supply the dungeon.
    internal bool IsRoarCanyonQuestDestination(int gate,uint dungeon,LocalQuestDefinition quest)
        =>gate==162&&dungeon==400001383&&quest.Id==12430&&_questHashes.GetValueOrDefault(quest.Id)==quest.Hash
            &&quest.Data.SequenceEqual([400004001])&&Contains(gate,dungeon)&&_dungeons.TryGetValue(dungeon,out var mazes)
            &&mazes.Any(maze=>maze.QuestConnections.Contains(quest.Id)&&maze.Rooms.Any(room=>room.MapId==400004001));
    private bool Qualified(ushort id,LocalCharacter character)=>_quests.Get(id) is {} quest
        &&_questHashes.GetValueOrDefault(id)==quest.Hash&&LocalQuestsRules.IsCurrentDungeonCandidate(character,quest,_quests);
    private bool IsClient110SelfTargetingSelector(LocalDungeonCatalog.SelectorRow row)
        =>!row.InProgress&&row.Quest is >0 and <40000
            &&_quests.Get((ushort)row.Quest) is {Client110Verified:true} quest
            &&quest.DestinationDungeons.Contains(checked((int)row.Dungeon));
    private bool GateAllowed(int gate,uint id,LocalCharacter character)=>character.Gameplay.Initialized
        &&_gates.TryGetValue(gate,out var rows)&&rows.Any(row=>row.Dungeon==id&&(row.InProgress
            ?Qualified((ushort)row.Quest,character)
            :row.Quest==-1||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)row.Quest)!=0
                ||IsClient110SelfTargetingSelector(row)&&Qualified((ushort)row.Quest,character)));
    internal byte? MinimumEntryLevel(int gate,uint id,LocalCharacter character)=>
        !GateAllowed(gate,id,character)||!_dungeons.TryGetValue(id,out var mazes)?null:
        mazes.Where(d=>d.QuestConnections.IsEmpty||d.QuestConnections.Any(q=>Qualified(q,character)))
            .Select(d=>(byte?)d.MinimumLevel).Min();
    internal ImmutableArray<uint> Available(int gate,LocalCharacter character)=>!_gates.TryGetValue(gate,out var rows)?[]:
        rows.Select(row=>row.Dungeon).Distinct().Where(id=>GateAllowed(gate,id,character)&&_dungeons.TryGetValue(id,out var mazes)
            &&mazes.Any(d=>character.Level>=d.MinimumLevel&&(d.QuestConnections.IsEmpty||d.QuestConnections.Any(q=>Qualified(q,character)))))
        .Order().ToImmutableArray();
    internal LocalDungeonDefinition? Get(int gate,uint id,LocalCharacter character,uint hint,ImmutableArray<ushort> eligible)
    {
        if(!GateAllowed(gate,id,character)||!_dungeons.TryGetValue(id,out var mazes))return null;
        if(eligible.IsDefault||hint!=0&&(hint>ushort.MaxValue||!eligible.Contains((ushort)hint)))
            throw new InvalidDataException("Mainline maze hint has no server-qualified accepted quest");
        // The native scenario card can send the parent while the PVF maze is
        // connected to its child. Only already accepted, qualified children
        // may follow that preference; the hint cannot grant child acceptance.
        var candidates=(hint==0?eligible.Distinct().Order():eligible.Where(q=>q==hint||_quests.Get(q)?.Parent==hint)
            .OrderBy(q=>q==hint?0:1).ThenBy(q=>q)).Where(q=>Qualified(q,character));
        foreach(ushort quest in candidates)
        {
            if(_blocked.TryGetValue((id,quest),out string? reason))throw new InvalidDataException("Mainline quest maze unavailable: "+reason);
            var branch=mazes.FirstOrDefault(d=>d.QuestConnections.Contains(quest)&&character.Level>=d.MinimumLevel);
            if(branch is not null)return branch;
        }
        return mazes.FirstOrDefault(d=>d.QuestConnections.IsEmpty&&character.Level>=d.MinimumLevel);
    }
    internal LocalDungeonDefinition? Get(int gate,uint id,LocalCharacter character,uint hint,ImmutableArray<ushort> eligible,byte difficulty)
    {
        var selected=Get(gate,id,character,hint,eligible);
        if(selected is null)return null;
        if(id==233&&hint==3778&&difficulty==0)return selected;
        // A quest maze keeps its own fixed difficulty and cannot fall back to
        // an ordinary maze merely because a requested difficulty differs.
        if(selected.SelectableDifficulties.IsEmpty)return selected.Difficulty==difficulty?selected:null;
        if(!selected.SelectableDifficulties.Contains(difficulty))return null;
        // The story-mode EXP table only declares [difficulty size] slots. A freely
        // selected native difficulty outside those slots has no story bonus:
        // freezing that here matches LocalDungeonDefinition.SelectDifficulty and
        // keeps combat from indexing a missing rate (which used to close the
        // connection on the first monster kill).
        return LocalDungeonExperienceCatalog.ScopeStoryExperience(selected with {Difficulty=difficulty});
    }
    private static ImmutableArray<byte> OrdinaryDifficulties(string text)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,"difficulty level");
        if(blocks.Length==0)return [];
        var rows=blocks.Select(LocalGameplayResourceText.Integers).ToArray();
        if(rows.Any(flags=>flags.Length!=5||flags.Any(value=>value is not (0 or 1))))
            throw new InvalidDataException("Mainline ordinary difficulty flags require five native entries");
        var flags=rows[0];
        // Matched dungeon151/291100319 repeat identical flags around their mazes.
        // Preserve that one declaration; contradictory values grant no fallback.
        if(rows.Skip(1).Any(row=>!row.SequenceEqual(flags)))
            throw new InvalidDataException("Mainline ordinary difficulty flags conflict");
        var selected=flags.Select((value,index)=>(value,index)).Where(row=>row.value==1).Select(row=>(byte)row.index).ToImmutableArray();
        if(selected.IsEmpty)throw new InvalidDataException("Mainline ordinary difficulty flags enable no selectable mode");
        return selected;
    }
    internal static LocalMainlineDungeonCatalog Prepare(PvfResourceProvider resources,ILocalQuestCatalog quests,HashSet<uint> legacy,
        IReadOnlySet<(uint Dungeon,ushort Quest)>? existingQuestMazes=null)
    {
        var questRows=quests.All;
        bool isClient110=resources.BudgetPolicy.IsClient110;
        if(quests is not LocalQuestCatalog)return PrepareCore(resources,quests,legacy,questRows,isClient110,existingQuestMazes).Bind(quests);
        // Explicit quest subsets and legacy exclusions change the prepared gates
        // and maze graph even when the archive itself is the same.
        uint[] exclusions=legacy.Order().ToArray();
        // 110v21 includes native special passive material tables/placements in
        // ordinary rooms. Older prepared graphs deserialize into missing/empty
        // collections instead of reparsing the same PVF, silently suppressing N29.
        // Only invalidate this 110CN prepared graph, not global PVF caches.
        byte[] identity=isClient110
            ?JsonSerializer.SerializeToUtf8Bytes(new {Version="110v22",Quests=questRows,Legacy=exclusions,
                ExistingQuestMazes=existingQuestMazes?.Order().ToArray()},SnapshotJson)
            :JsonSerializer.SerializeToUtf8Bytes(new {Version="100v1",Quests=questRows,Legacy=exclusions},SnapshotJson);
        string key=Convert.ToHexString(SHA256.HashData(identity));
        return resources.Cached("mainline-dungeon-catalog",key,()=>new CachedMainline(PrepareCore(resources,quests,legacy,questRows,isClient110,existingQuestMazes)))
            .Value.Bind(quests);
    }

    private static PreparedMainline PrepareCore(PvfResourceProvider resources,ILocalQuestCatalog quests,HashSet<uint> legacy,
        ImmutableArray<LocalQuestDefinition> questRows,bool isClient110=false,IReadOnlySet<(uint Dungeon,ushort Quest)>? existingQuestMazes=null)
    {
        int listBudget=isClient110?resources.BudgetPolicy.MaxListBytes:Budget;
        int scriptBudget=isClient110?resources.BudgetPolicy.MaxScriptBytes:Budget;
        var worlds=resources.ReadIndex("worldmap",listBudget);var dungeons=resources.ReadIndex("dungeon",listBudget);
        var maps=resources.ReadIndex("map",listBudget);var monsters=resources.ReadIndex("monster",listBudget);
        var aics=resources.ReadIndex("aicharacter",listBudget);
        var mainline=(isClient110?questRows.Where(q=>q.UnsupportedReason is null):questRows.Where(q=>q.Grade=="epic"))
            .SelectMany(q=>q.DestinationDungeons).Where(id=>id>0).Select(id=>(uint)id).ToHashSet();
        var mainlineQuests=(isClient110?questRows.Where(q=>q.UnsupportedReason is null):questRows.Where(q=>q.Grade=="epic"))
            .Select(q=>q.Id).ToHashSet();
        // Unsupported() deliberately clears executable metadata. Read only its original grade
        // and destination declarations for coverage reporting, never to grant quest acceptance.
        var questIndex=resources.ReadIndex("quest",listBudget);
        foreach(var quest in questRows.Where(q=>q.UnsupportedReason is not null))
        {
            if(!questIndex.Entries.TryGetValue(quest.Id,out string? path))continue;
            string script=resources.ReadText(path,scriptBudget);
            if(!Regex.IsMatch(script,@"(?m)^\[grade\]\s*`\[epic\]`"))continue;
            mainlineQuests.Add(quest.Id);
            foreach(Match block in Regex.Matches(script,@"(?ms)^\[dungeon info\]\s*(.*?)^\[/dungeon info\]"))
            {
                var values=Regex.Matches(block.Groups[1].Value,@"-?\d+").Select(m=>int.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();
                for(int at=0;at+1<values.Length;at+=2)if(values[at]>0)mainline.Add((uint)values[at]);
            }
        }
        // Mainline parents can connect a maze through a non-epic child (3511).
        // Include the prepared dependency closure; never promote arbitrary side quests.
        var pending=new Queue<ushort>(mainlineQuests);
        while(pending.TryDequeue(out ushort id))
        {
            if(quests.Get(id) is not {} quest)continue;
            mainline.UnionWith(quest.DestinationDungeons.Select(value=>(uint)value));
            foreach(ushort dependency in quest.Children.Concat(quest.Required.SelectMany(group=>group)).Concat(quest.Answers.Select(answer=>answer.Quest)))
                if(mainlineQuests.Add(dependency))pending.Enqueue(dependency);
        }
        var worldTexts=worlds.Entries.ToDictionary(row=>checked((int)row.Key),row=>resources.ReadText(row.Value,scriptBudget));
        foreach(var route in StoryRoutes)
        {
            if(quests.Get(route.Quest) is not {UnsupportedReason:null,Kind:LocalQuestKind.ClearMap,Subtype:-1} quest
                ||quest.Grade!=route.Grade||!quest.Data.SequenceEqual([route.ClearMap])
                ||!(quest.DestinationDungeons.SequenceEqual([checked((int)route.Dungeon)])
                    ||route.Quest==12430&&quest.DestinationDungeons.IsEmpty))continue;
            mainline.Add(route.Dungeon);
            mainlineQuests.Add(route.Quest);
        }
        if(isClient110)IncludeClient110SideStories(worldTexts,quests,mainline,mainlineQuests);
        IncludeWisdomIntroduction(quests,mainline,mainlineQuests);
        IncludeStormIntroduction(quests,mainline,mainlineQuests);
        IncludeWeiyangIntroduction(worldTexts,quests,mainline,mainlineQuests);
        IncludeMissionCollectionSources(worldTexts,quests,mainline,mainlineQuests);
        IncludeKunlun(worldTexts,mainline);
        if(isClient110)IncludeClient110LukeNormal(worldTexts,dungeons.Entries,mainline);
        if(isClient110)IncludeClient110TayberrsAndAssault(worldTexts,dungeons.Entries,mainline);
        mainline.ExceptWith(legacy);
        if(mainline.Count==0)return new(ImmutableDictionary<int,ImmutableArray<LocalDungeonCatalog.SelectorRow>>.Empty,[],[],[],[]);
        // Native [is clear quest] selector rows are the region's post-clear repeatable loop
        // dungeons (Abnoba 7147 精灵之森 unlocks after epic 3440 is cleared). Include them
        // only for worlds that already own a mainline destination so unrelated hidden
        // dungeons stay outside this admission catalog.
        var optionalLoop=ExpandClearedLoopDungeons(worldTexts,mainline,mainlineQuests,legacy,
            id=>dungeons.Entries.TryGetValue(id,out string? path)?path:null);
        return ParseCore(worldTexts,mainline,mainlineQuests,quests,
            id=>dungeons.Entries.TryGetValue(id,out string? path)?resources.ReadText(path,scriptBudget):throw new InvalidDataException("Mainline dungeon index entry is missing"),
            id=>maps.Entries.TryGetValue(id,out string? path)?resources.ReadDungeonMapText(path,scriptBudget):throw new InvalidDataException("Mainline map index entry is missing: "+id),
            id=>monsters.Entries.ContainsKey(id),id=>aics.Entries.ContainsKey(id),
            new LocalMonsterObjectTypes(resources,monsters.Entries).Lookup,optionalLoop,isClient110,existingQuestMazes);
    }
    // The three Kunlun dungeons are ordinary world30 rows, not epic quest
    // destinations. Admit only their explicit no-quest rows; the other world30
    // story mazes and copied rows in unrelated worlds retain their own owners.
    internal static void IncludeKunlun(IReadOnlyDictionary<int,string> worlds,ISet<uint> destinations)
    {
        if(!worlds.TryGetValue(30,out string? world))return;
        foreach(var row in LocalDungeonCatalog.ParseSkySelector(world))
            if(row.Dungeon is >=3200 and <=3202&&!row.InProgress&&row.Quest==-1)
                destinations.Add(row.Dungeon);
    }
    private static void IncludeClient110LukeNormal(IReadOnlyDictionary<int,string> worlds,IReadOnlyDictionary<long,string> dungeonIndex,ISet<uint> destinations)
    {
        if(!worlds.TryGetValue(42,out string? world))return;
        foreach(var row in LocalDungeonCatalog.ParseSkySelector(world,true))
            if(row.Dungeon is >=5054 and <=5065&&!row.InProgress&&row.Quest==-1&&dungeonIndex.ContainsKey(row.Dungeon))
                destinations.Add(row.Dungeon);
    }
    // 95 版本泰波尔斯-崩坏的乐园 (Gate 45: 常规 291100320 / 单人 291100322 / 引导 5349) 与
    // 哈林强袭模式 11 张实际副本 (Gate 49: 普通 7328..7336 / 隐藏搏击俱乐部 7320..7326)。
    // 泰波尔斯在 WorldMap/Legend.wdm 为 [is clear quest] 6116，强袭 11 张实际图不在 Harlem.wdm，需显式收录。
    internal static void IncludeClient110TayberrsAndAssault(IReadOnlyDictionary<int,string> worlds,IReadOnlyDictionary<long,string> dungeonIndex,ISet<uint> destinations)
    {
        if(worlds.TryGetValue(LocalHarlemHellRules.TayberrsGateId,out string? legendWorld))
        {
            foreach(var row in LocalDungeonCatalog.ParseSkySelector(legendWorld,true))
                if(LocalHarlemHellRules.IsTayberrsDungeon(row.Dungeon)&&dungeonIndex.ContainsKey(row.Dungeon))
                    destinations.Add(row.Dungeon);
        }
        if(worlds.ContainsKey(LocalHarlemHellRules.HarlemGateId))
        {
            foreach(uint assaultId in LocalHarlemHellRules.AllAssaultDungeonIds)
                if(dungeonIndex.ContainsKey(assaultId))
                    destinations.Add(assaultId);
        }
    }
    internal static void IncludeWisdomIntroduction(ILocalQuestCatalog quests,ISet<uint> destinations,ISet<ushort> connections)
    {
        // This episode is not in the epic dependency closure. Its native
        // world17 in-progress row and maze connection still own admission.
        foreach(var (id,dungeon,map,previous) in new (ushort,uint,int,ushort)[]{(12174,100000195,100000482,12173),(12176,100000197,100000656,12175)})
        {
            if(quests.Get(id) is not {UnsupportedReason:null,Grade:"episode",Kind:LocalQuestKind.ClearMap,Subtype:-1,MinimumLevel:96} quest
                ||!quest.Data.SequenceEqual([map])||!quest.DestinationDungeons.SequenceEqual([checked((int)dungeon)])
                ||quest.Required.Length!=1||!quest.Required[0].SequenceEqual(new ushort[]{previous}))continue;
            destinations.Add(dungeon);connections.Add(id);
        }
    }
    internal static void IncludeStormIntroduction(ILocalQuestCatalog quests,ISet<uint> destinations,ISet<ushort> connections)
    {
        // This episode has its own world182 in-progress selector, outside the
        // epic closure and the repeatable Storm Lane route owner.
        if(quests.Get(12171) is not {UnsupportedReason:null,Grade:"episode",Kind:LocalQuestKind.ClearMap,Subtype:-1,MinimumLevel:96} quest
            ||!quest.Data.SequenceEqual([100000548])||!quest.DestinationDungeons.SequenceEqual([100000196])
            ||quest.Required.Length!=1||!quest.Required[0].SequenceEqual(new ushort[]{12170}))return;
        destinations.Add(100000196);connections.Add(12171);
    }
    private static void RequireStormIntroduction(LocalDungeonDefinition definition)
    {
        if(definition is not {Id:100000196,MazeIndex:0,MinimumLevel:96,BasisLevel:135,Difficulty:0,MaximumPartyMembers:1,DisableDrops:false,BossX:2,BossY:0}
            ||!definition.QuestConnections.SetEquals([12171])||definition.Start.MapId!=100000486
            ||!definition.Rooms.OrderBy(room=>room.X).Select(room=>(room.X,room.Y,room.MapId))
                .SequenceEqual(new (byte,byte,uint)[]{(0,0,100000486),(1,0,100000487),(2,0,100000548)})
            ||!definition.Start.Monsters.Select(monster=>monster.Code).SequenceEqual(new uint[]{210,211,211,211,210,210,210,107001260})
            ||definition.Start.Monsters.Take(7).Any(monster=>!monster.BlocksRoom||monster.Type!=0||monster.Dummy)
            ||definition.Start.Monsters[7] is not {BlocksRoom:false,Type:0,Dummy:false}
            ||!LocalStormLaneStory.Layer(definition,definition.Rooms.Single(room=>room.X==1))
            ||definition.Rooms.Single(room=>room.X==2).Monsters is not [ {Code:109010261,Level:135,Type:3,Dummy:false,BlocksRoom:true} ]
            ||LocalDungeonNavigation.Scenes(definition.Rooms).Any(room=>!room.Companions.IsEmpty||!room.MapAliases.IsEmpty
                ||room.Monsters.Any(monster=>monster.Level!=135)))
            throw new InvalidDataException("Storm introduction quest maze declaration changed");
    }
    internal static void IncludeWeiyangIntroduction(IReadOnlyDictionary<int,string> worlds,ILocalQuestCatalog quests,
        ISet<uint> destinations,ISet<ushort> connections)
    {
        // This side quest owns one native in-progress selector, not the
        // separate compass-based Miang admission or arbitrary side quests.
        if(!WeiyangIntroductionQuest(quests.Get(8720))||!worlds.TryGetValue(246,out string? world))return;
        var rows=LocalDungeonCatalog.ParseSkySelector(world);
        if(rows.Length!=1||rows[0] is not {Dungeon:400000186,Quest:8720,InProgress:true})
            throw new InvalidDataException("Weiyang introduction selector differs from its accepted quest");
        destinations.Add(400000186);connections.Add(8720);
    }
    private static bool WeiyangIntroductionQuest(LocalQuestDefinition? quest)
        =>quest is {Id:8720,UnsupportedReason:null,Grade:"side",Kind:LocalQuestKind.ClearMap,Subtype:-1,MinimumLevel:100}
            &&quest.Data.SequenceEqual([400000708])&&quest.DestinationDungeons.SequenceEqual([400000186])
            &&quest.Required.Length==1&&quest.Required[0].SequenceEqual(new ushort[]{8719});
    private static LocalDungeonDefinition BindWeiyangIntroduction(LocalDungeonDefinition definition,ILocalQuestCatalog quests)
    {
        var quest=quests.Get(8720)??throw new InvalidDataException("Weiyang introduction quest is missing");
        if(!WeiyangIntroductionQuest(quest)||definition.MazeIndex!=0||definition.MinimumLevel!=95||definition.BasisLevel!=95||definition.Difficulty!=1
            ||!definition.QuestConnections.SetEquals([8720])||definition.Start.MapId!=400000710||definition.BossX!=6||definition.BossY!=1
            ||!definition.Rooms.OrderBy(room=>room.Y).ThenBy(room=>room.X).Select(room=>(room.X,room.Y,room.MapId))
                .SequenceEqual(new (byte,byte,uint)[]{(4,0,400000715),(5,0,400000716),(0,1,400000710),(1,1,400000713),
                    (2,1,400000712),(3,1,400000711),(4,1,400000714),(5,1,400000717),(6,1,400000709)}))
            throw new InvalidDataException("Weiyang introduction fixed maze declaration changed");
        definition=definition with {QuestConnections=ImmutableHashSet.Create((ushort)8720),
            ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(definition.ResourceHash+"\nweiyang-introduction8720/v1\n"+quest.Hash)))};
        if(!LocalWeiyangStory.Layer(definition,definition.Rooms.Single(room=>room.X==6&&room.Y==1)))
            throw new InvalidDataException("Weiyang introduction lacks its separate cinematic terminal");
        return definition;
    }
    private static void RequireWisdomIntroduction(LocalDungeonDefinition definition)
    {
        // Keep the resource's level135 actors and disabled drops without
        // opening every high-level episode or adding it to ordinary loot pools.
        bool sequel=definition.Id==100000197;
        uint start=sequel?100000483U:100000480U;
        if(definition.MazeIndex!=0||definition.MinimumLevel!=96||definition.BasisLevel!=135||definition.Difficulty!=0
            ||!definition.QuestConnections.SetEquals([sequel?(ushort)12176:(ushort)12174])||!definition.DisableDrops
            ||definition.Start.MapId!=start||definition.BossX!=2||definition.BossY!=0
            ||!definition.Rooms.OrderBy(room=>room.X).Select(room=>(room.X,room.Y,room.MapId))
                .SequenceEqual(new (byte,byte,uint)[]{(0,0,start),(1,0,start+1),(2,0,start+2)})
            ||sequel&&!LocalWisdomStory.Layer(definition,definition.Rooms.Single(room=>room.X==2))
            ||definition.Rooms.SelectMany(room=>room.Monsters).Any(monster=>monster.Level!=135))
            throw new InvalidDataException("Wisdom introduction quest maze declaration changed");
    }
    internal static void IncludeMissionCollectionSources(IReadOnlyDictionary<int,string> worlds,ILocalQuestCatalog quests,
        ISet<uint> destinations,ISet<ushort> connections)
    {
        // A prepared ordinary mission may own its own explicit in-progress
        // selector without belonging to an epic dependency tree (6394).
        // Destination metadata alone never grants a new dungeon entrance.
        foreach(string world in worlds.Values)
        {
            ImmutableArray<LocalDungeonCatalog.SelectorRow> rows;
            try{rows=LocalDungeonCatalog.ParseSkySelector(world);}
            catch(InvalidDataException){continue;} // Parse still records unsupported world selectors.
            foreach(var row in rows.Where(row=>row.InProgress))
            {
                if(quests.Get((ushort)row.Quest) is not {UnsupportedReason:null,Grade:"mission",Kind:LocalQuestKind.Seeking} quest
                    ||!quest.DestinationDungeons.Contains(checked((int)row.Dungeon))
                    ||!quest.DropRules.Any(source=>source.Dungeon==-1||source.Dungeon==row.Dungeon))continue;
                destinations.Add(row.Dungeon);connections.Add(quest.Id);
            }
        }
    }
    internal static LocalMainlineDungeonCatalog Parse(IReadOnlyDictionary<int,string> worlds,IEnumerable<uint> ids,
        IReadOnlySet<ushort> mainlineQuests,ILocalQuestCatalog quests,Func<uint,string> readDungeon,Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic=null,
        Func<uint,string?>? objectTypes=null,IReadOnlySet<uint>? optionalLoop=null,bool isClient110=false)
        =>ParseCore(worlds,ids,mainlineQuests,quests,readDungeon,readMap,knownMonster,knownAic,objectTypes,optionalLoop,isClient110).Bind(quests);

    private static PreparedMainline ParseCore(IReadOnlyDictionary<int,string> worlds,IEnumerable<uint> ids,
        IReadOnlySet<ushort> mainlineQuests,ILocalQuestCatalog quests,Func<uint,string> readDungeon,Func<uint,string> readMap,Func<uint,bool> knownMonster,Func<uint,bool>? knownAic,
        Func<uint,string?>? objectTypes,IReadOnlySet<uint>? optionalLoop,bool isClient110=false,
        IReadOnlySet<(uint Dungeon,ushort Quest)>? existingQuestMazes=null)
    {
        var wanted=ids.ToHashSet();var gates=ImmutableDictionary.CreateBuilder<int,ImmutableArray<LocalDungeonCatalog.SelectorRow>>();
        var issues=ImmutableArray.CreateBuilder<LocalDungeonResourceIssue>();
        foreach(var (gate,text) in worlds.OrderBy(row=>row.Key))
        {
            if(!Regex.IsMatch(text,@"(?m)^\[dungeon\]"))continue;
            bool emptyMain=Regex.IsMatch(text.Split("[extra map]",StringSplitOptions.None)[0],@"(?ms)^\[dungeon\]\s*^\[/dungeon\]")
                ||!Regex.IsMatch(text.Split("[extra map]",StringSplitOptions.None)[0],@"(?m)^\[dungeon\]");
            try
            {
                var sourceRows=emptyMain?ImmutableArray<LocalDungeonCatalog.SelectorRow>.Empty:LocalDungeonCatalog.ParseSkySelector(text,isClient110);
                if(isClient110)sourceRows=sourceRows.AddRange(LocalDungeonCatalog.ParseExtraMapSelectors(text,isClient110:true));
                if(sourceRows.IsEmpty)continue;
                var rows=sourceRows.Where(row=>wanted.Contains(row.Dungeon)
                    &&(isClient110||!StoryRoutes.Any(route=>route.Dungeon==row.Dungeon)||row.InProgress&&mainlineQuests.Contains((ushort)row.Quest)
                        &&StoryRoutes.Any(route=>route.Gate==gate&&route.Dungeon==row.Dungeon&&route.Quest==row.Quest))
                    &&(row.Dungeon is <3200 or >3202||gate==30&&!row.InProgress&&row.Quest==-1)
                    &&(row.Dungeon!=400000186||gate==246&&row.InProgress&&row.Quest==8720&&mainlineQuests.Contains(8720))).Distinct().ToImmutableArray();
                if(!rows.IsEmpty)gates.Add(gate,rows);
            }
            catch(InvalidDataException e){issues.Add(new(0,-1,"worldmap"+gate+": "+e.Message));}
        }
        var definitions=ImmutableArray.CreateBuilder<LocalDungeonDefinition>();var blocked=ImmutableDictionary.CreateBuilder<(uint,ushort),string>();
        var questOnly=ImmutableArray.CreateBuilder<LocalDungeonQuestOnlyMaze>();
        var selected=gates.Values.SelectMany(rows=>rows).Select(row=>row.Dungeon).ToHashSet();
        if(isClient110)
        {
            // 哈林强袭模式 11 张实际副本不在 WorldMap/Harlem.wdm 选图列表中，而是由 C1539/ACK1539 路由到 Gate 49 后由客户端自动发起 C15/C16。
            var assaultMissing=LocalHarlemHellRules.AllAssaultDungeonIds.Where(id=>wanted.Contains(id)&&!selected.Contains(id)).ToArray();
            if(assaultMissing.Length>0&&worlds.ContainsKey(LocalHarlemHellRules.HarlemGateId))
            {
                var harlemRows=gates.TryGetValue(LocalHarlemHellRules.HarlemGateId,out var existingHarlem)
                    ?existingHarlem
                    :ImmutableArray<LocalDungeonCatalog.SelectorRow>.Empty;
                var appended=assaultMissing.Select(id=>new LocalDungeonCatalog.SelectorRow(id,-1,InProgress:false)).ToImmutableArray();
                gates[LocalHarlemHellRules.HarlemGateId]=harlemRows.AddRange(appended).Distinct().ToImmutableArray();
                foreach(uint id in assaultMissing)selected.Add(id);
            }

            var directRows=ImmutableArray.CreateBuilder<LocalDungeonCatalog.SelectorRow>();
            foreach(uint id in wanted.Except(selected).Order())
            {
                var ownerQuests=quests.All.Where(q=>q.UnsupportedReason is null&&q.DestinationDungeons.Contains(checked((int)id))).Select(q=>q.Id).ToArray();
                if(ownerQuests.Length==0)continue;
                foreach(ushort qid in ownerQuests)directRows.Add(new(id,qid,true));
                selected.Add(id);
            }
            if(directRows.Count>0)gates[-1]=directRows.ToImmutable();
        }
        foreach(uint id in wanted.Except(selected).Order())issues.Add(new(id,-1,"Mainline dungeon has no main worldmap selector"));
        int maxQuestId=isClient110?40000:30000;
        int maxDifficulty=isClient110?9:4;
        foreach(uint id in gates.Values.SelectMany(rows=>rows).Select(row=>row.Dungeon).Distinct().Order())
        {
            string text;
            try{text=readDungeon(id);}catch(InvalidDataException e){if(optionalLoop?.Contains(id)!=true&&!isClient110)issues.Add(new(id,-1,e.Message));continue;}
            var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();bool ordinary=false;
            for(int maze=0;maze<mazes.Length;maze++)
            {
                string connection=Regex.Match(mazes[maze],@"(?ms)^\[quest connection\]\s*(.*?)(?=^\[|\z)").Groups[1].Value;
                var values=Regex.Matches(connection,@"-?\d+").Select(m=>int.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();
                var linked=values.Skip(1).Where((_,at)=>at%2==0)
                    .Where(q=>q>0&&q<maxQuestId&&mainlineQuests.Contains((ushort)q)&&(!isClient110||quests.Get((ushort)q) is not null))
                    .Select(q=>(ushort)q).ToArray();
                if(values.Length==0&&ordinary||values.Length>0&&linked.Length==0)continue;
                if(linked.Length>0&&existingQuestMazes is not null&&linked.All(q=>existingQuestMazes.Contains((id,q))))continue;
                if(isClient110&&values.Length==0&&!Regex.IsMatch(mazes[maze],@"(?m)^\[map specification\]"))continue;
                if(maze==0&&values.Length==0&&mazes.Length>1&&QuestOnlyPlaceholderHash(id,mazes[maze]) is {} declarationHash)
                {
                    // Gates retain every row for this dungeon, including ordinary selectors.
                    // Only the three frozen maze0 declarations need this cross-world query.
                    var selectors=gates.Values.SelectMany(rows=>rows).Where(row=>row.Dungeon==id).ToArray();
                    if(selectors.Length>0&&selectors.All(row=>row.InProgress))
                    {
                        questOnly.Add(new(id,maze,declarationHash,selectors.Select(row=>(ushort)row.Quest).Distinct().Order().ToImmutableArray()));
                        continue;
                    }
                }
                try
                {
                    foreach(ushort q in linked)if(quests.Get(q) is not {} task||task.UnsupportedReason is not null)
                        throw new InvalidDataException("Quest"+q+": "+(quests.Get(q)?.UnsupportedReason??"quest is unprepared"));
                    var definition=LocalDungeonCatalog.ParseDefinition(id,text,readMap,knownMonster,maze,mainline:true,knownAic:knownAic,objectTypes:objectTypes,optionalRank:isClient110,isClient110:isClient110)
                        ??throw new InvalidDataException("Mainline maze is missing");
                    if(id==400000186)definition=BindWeiyangIntroduction(definition,quests);
                    if(!(isClient110&&values.Length==0&&id is 4000 or >=100000610 and <=100000612))
                        RequireReachable(definition);
                    if(definition.Difficulty>maxDifficulty)throw new InvalidDataException("Mainline dungeon difficulty exceeds the native range");
                    if(definition.QuestConnections.IsEmpty&&definition.Difficulty==0)
                    {
                        if(isClient110){try{definition=definition with {SelectableDifficulties=OrdinaryDifficulties(text)};}catch(InvalidDataException){}}
                        else definition=definition with {SelectableDifficulties=OrdinaryDifficulties(text)};
                    }
                    // Fixed designated mazes keep their separate clear/card scope.
                    // Ordinary selectable variants use the prepared ordinary owner;
                    // monster drops retain the PVF disable marker in either path.
                    if(definition.Difficulty!=0)
                        definition=definition with {UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=!definition.DisableDrops};
                    int minMonsterLevel=isClient110?1:3;
                    int maxMonsterLevel=isClient110?150:100;
                    if(id==100000196&&!isClient110)RequireStormIntroduction(definition);
                    else if(id is 100000195 or 100000197&&!isClient110)RequireWisdomIntroduction(definition);
                    else if(definition.Rooms.SelectMany(r=>r.Monsters).Any(m=>m.Level<minMonsterLevel||m.Level>maxMonsterLevel))
                        throw new InvalidDataException("Mainline monster level is outside prepared rewards");
                    if(definitions.Count>=8192)throw new InvalidDataException("Mainline prepared maze capacity is exceeded");
                    definitions.Add(definition);if(values.Length==0)ordinary=true;
                }
                catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException)
                {
                    string reason=KnownOrdinaryGap(id,maze,mazes[maze],values,e.Message)??e.Message;
                    if(optionalLoop?.Contains(id)!=true&&!(isClient110&&values.Length==0&&mazes.Length>1))issues.Add(new(id,maze,reason));
                    foreach(ushort q in linked)blocked[(id,q)]=reason;
                }
            }
        }
        if(isClient110)
        {
            // 110CN worldmap 中部分主线副本采用裸写法 `dungeonId questId`（未显式写 [in progress] 或 [is clear quest]），
            // 例如天帷巨兽 worldmap4 的 `100003313 3201`（美神维纳斯）。当该 questId 本身即挂在该副本的 [quest connection]
            // 迷宫上时，若仅按已完成校验会形成"不完成 3201 不让进 100003313、不进图又无法完成 3201"死锁；
            // 为这类非显式 [is clear quest] 的裸任务行补入一条 InProgress=true 准入规则，既支持任务进行中进入剧情迷宫，
            // 又保留任务完成后进入普通迷宫的原有行为。
            var questsByDungeon=definitions.GroupBy(d=>d.Id)
                .ToDictionary(g=>g.Key,g=>g.SelectMany(d=>d.QuestConnections).ToHashSet());
            foreach(int gate in gates.Keys.ToArray())
            {
                var current=gates[gate];
                List<LocalDungeonCatalog.SelectorRow>? added=null;
                foreach(var row in current)
                {
                    if(row.InProgress||row.ExplicitClear||row.Quest<=0)continue;
                    if(!questsByDungeon.TryGetValue(row.Dungeon,out var linkedQuests)||!linkedQuests.Contains((ushort)row.Quest))continue;
                    if(current.Any(existing=>existing.Dungeon==row.Dungeon&&existing.Quest==row.Quest&&existing.InProgress))continue;
                    added??=[];
                    added.Add(new(row.Dungeon,row.Quest,InProgress:true));
                }
                if(added is not null)gates[gate]=current.AddRange(added).Distinct().ToImmutableArray();
            }
        }
        return new(gates.ToImmutable(),definitions.ToImmutable(),issues.ToImmutable(),
            blocked.Select(row=>new BlockedMaze(row.Key.Item1,row.Key.Item2,row.Value)).ToImmutableArray(),questOnly.ToImmutable());
    }
    // Frozen legacy maze0 declarations have no ordinary worldmap selector in matching100.
    // Only whitespace is canonicalized. Changed content, added ordinary selectors or a removed
    // task-maze section return to normal parsing; task branches keep all existing validation.
    private static string? QuestOnlyPlaceholderHash(uint id,string declaration)
    {
        string? expected=id switch
        {
            45=>"C179EFD9221A0EA63B072F45BD18BB1A00617EF1CA4881CE99FB0C807BFA18B1",
            233=>"694C3AB0867BB15EDAD1E815C928B7523C7ACF311BAADC009FE9145383498CBC",
            517=>"E4CF8623684BD5487A4F5860C4AA11D7C1D6B5929DCC91387D09444D461B15BB",
            _=>null
        };
        if(expected is null)return null;
        string canonical=Regex.Replace(declaration,@"\s+"," ").Trim();
        string actual=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return actual==expected?actual:null;
    }
    private static string? KnownOrdinaryGap(uint id,int maze,string text,int[] connections,string failure)
    {
        if(maze!=0||connections.Length!=0)return null;
        string Block(string name)=>Regex.Match(text,@"(?ms)^\["+Regex.Escape(name)+@"\]\s*(.*?)^\[/"+Regex.Escape(name)+@"\]").Groups[1].Value;
        string Compact(string value)=>Regex.Replace(value,@"\s+"," ").Trim();
        string maps=Compact(Block("map specification")),start=Compact(Block("start map")),boss=Compact(Block("boss map"));
        // These exact ordinary declarations are incomplete in the matched PVF.
        // Keep a visible unsupported-content gap and all qualified quest branches;
        // a missing start/index entry grants no inferred room or ordinary fallback.
        string? detail=(id, maps, start, boss, failure) switch
        {
            (45,"`boss` 0 0 9310","1 3 0 3","0 0","Ordinary dungeon start map is missing")
                =>"start coordinates (1,3) and (0,3) have no map specification",
            (517,"`map` 1 0 15347 `map` 1 1 15348 `map` 2 1 15350 `boss` 3 1 15351","0 0","3 1","Ordinary dungeon start map is missing")
                =>"start coordinate (0,0) has no map specification",
            (233,"`map` 0 0 17244 `boss` 1 0 17245","0 0","1 0","Mainline map index entry is missing: 17244")
                =>"map index entry 17244 is absent; ordinary branch also references 17245",
            _=>null
        };
        return detail is null?null:"Unsupported ordinary PVF maze: "+detail+"; quest mazes require their own accepted quest";
    }
    private static ImmutableHashSet<uint> ExpandClearedLoopDungeons(IReadOnlyDictionary<int,string> worlds,HashSet<uint> mainline,
        IReadOnlySet<ushort> mainlineQuests,HashSet<uint> legacy,Func<uint,string?> dungeonPath)
    {
        var added=ImmutableHashSet.CreateBuilder<uint>();
        foreach(string text in worlds.Values)
        {
            ImmutableArray<LocalDungeonCatalog.SelectorRow> rows;
            try{rows=LocalDungeonCatalog.ParseSkySelector(text);}
            catch(InvalidDataException){continue;}
            if(!rows.Any(row=>mainline.Contains(row.Dungeon)))continue;
            foreach(var row in rows)
                if(!row.InProgress&&row.Quest is >0 and <30000&&mainlineQuests.Contains((ushort)row.Quest)&&!legacy.Contains(row.Dungeon)
                    &&dungeonPath(row.Dungeon)?.Contains("RingOfCirculation",StringComparison.OrdinalIgnoreCase)==true
                    &&mainline.Add(row.Dungeon))
                    added.Add(row.Dungeon);
        }
        return added.ToImmutable();
    }
    internal static void RequireReachable(LocalDungeonDefinition definition)
    {
        var rooms=LocalDungeonNavigation.OrderedRooms(definition).ToDictionary(r=>((int)r.X,(int)r.Y));
        var visited=new HashSet<(int,int)>{(definition.Start.X,definition.Start.Y)};var queue=new Queue<LocalDungeonRoom>();queue.Enqueue(definition.Start);
        while(queue.TryDequeue(out var room))
        {
            foreach(var (x,y,exit,entry) in new[]{(1,0,1,4),(0,-1,2,8),(-1,0,4,1),(0,1,8,2)})
            {
                var key=(room.X+x,room.Y+y);
                if((room.Gates&exit)!=0&&rooms.TryGetValue(key,out var target)&&(target.Gates&entry)!=0&&visited.Add(key))queue.Enqueue(target);
            }
            foreach(var warp in definition.Warps)
                if((warp.SourceX==room.X||warp.SourceX==byte.MaxValue)&&(warp.SourceY==room.Y||warp.SourceY==byte.MaxValue)
                    &&rooms.TryGetValue((warp.DestinationX,warp.DestinationY),out var warpTarget)
                    &&visited.Add((warp.DestinationX,warp.DestinationY)))
                    queue.Enqueue(warpTarget);
        }
        if(visited.Count!=rooms.Count)throw new InvalidDataException("Mainline maze contains rooms unreachable through reciprocal gates");
    }
}
