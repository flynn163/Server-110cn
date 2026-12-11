using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private const uint WatcherDungeon=100002511,WatcherStoryDungeon=100002576,WatcherTerminalDungeon=100002512,WatcherDummy=109013272;
    private const int WatcherGate=182;
    private bool WatcherGateMatch(Snapshot snapshot,int gate)=>gate==WatcherGate
        ||gate==ArbitratorGate&&(snapshot.Client110WisdomGate||resources?.BudgetPolicy.IsClient110==true);
    private bool StormLaneGateMatch(Snapshot snapshot,int gate)=>gate==LocalStormLaneRules.Gate
        ||gate==ArbitratorGate&&(snapshot.Client110WisdomGate||resources?.BudgetPolicy.IsClient110==true);
    private static readonly uint[] WatcherMazeWeights=[303704,303704,303703,88889];
    private sealed record WatcherStoryBranch(LocalQuestDefinition Quest,LocalDungeonDefinition Dungeon);
    private bool WatcherAllowed(LocalCharacter c)=>c.Gameplay.Initialized&&c.Level>=100
        &&(IsClient110||c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12483)!=0);
    private bool WatcherStoryAllowed(WatcherStoryBranch branch,LocalCharacter c)=>quests is not null&&c.Gameplay.Initialized&&c.Level>=100
        &&c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12196)!=0&&c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12483)==0
        &&branch.Quest is {Id:12483,Kind:LocalQuestKind.ClearCondition,UnsupportedReason:null}&&quests.Get(12483)==branch.Quest
        &&LocalQuestsRules.CountOrdinaryActive(c,quests)<=LocalQuestsRules.MaximumOrdinaryActive&&c.Gameplay.Quests.Active.TryGetValue(12483,out var active)
        &&active.ObjectiveHash==branch.Quest.Hash&&!active.Remaining.IsDefault&&active.Remaining.Length==1&&active.Remaining[0]<=1
        &&active.Receipts is not null&&LocalQuestsRules.AcceptanceIssue(c,branch.Quest,quests) is null;
    private bool WatcherQuestDestination(int gate,uint dungeon,LocalQuestDefinition quest)=>WatcherGateMatch(Current(),gate)&&dungeon==WatcherStoryDungeon
        &&Current().WatcherStory is {} branch&&quest==branch.Quest&&quest is {Id:12483,Kind:LocalQuestKind.ClearCondition,UnsupportedReason:null};

    private (ImmutableArray<LocalDungeonDefinition> Normal,WatcherStoryBranch? Story) PrepareWatcher(
        ResourceIndex worlds,ResourceIndex dungeons,ResourceIndex maps,ResourceIndex monsters)
    {
        if(quests is null||!dungeons.Entries.ContainsKey(WatcherDungeon)&&!dungeons.Entries.ContainsKey(WatcherStoryDungeon))return ([],null);
        if(!worlds.Entries.TryGetValue(WatcherGate,out string? worldPath)
            ||!dungeons.Entries.TryGetValue(WatcherDungeon,out string? normalPath)||!dungeons.Entries.TryGetValue(WatcherStoryDungeon,out string? storyPath)
            ||!monsters.Entries.TryGetValue(WatcherDummy,out string? dummyPath))throw new InvalidDataException("Watcher catalog resources are incomplete");
        const string parametersPath="contents/2021/thewatcherofcrack/etc/thewatcherofcrack.etc";
        string world=resources.ReadText(worldPath,Budget),normal=resources.ReadText(normalPath,Budget),parameters=resources.ReadText(parametersPath,Budget);
        dummyPath=dummyPath.Replace('\\','/');
        string dummy=resources.ReadText(dummyPath,Budget),proc=LocalGameplayResourceText.Section(dummy,"proc action").Trim('`',' ','\r','\n','\t');
        if(!proc.Equals("Action/Proc.act",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Watcher dummy proc source differs");
        string procPath=LocalGameplayResourceText.Path(dummyPath[..(dummyPath.LastIndexOf('/')+1)]+proc,"contents");
        string procText=resources.ReadText(procPath,Budget);ValidateWatcherDummy(dummy,procText);
        var tickets=LocalWatcherTicketCatalog.Prepare(resources,WatcherDungeon);
        string normalHash=WatcherHash(string.Join('\n',"LocalWatcherCatalog/v1",resources.Probe(worldPath).Sha256,
            resources.Probe(normalPath).Sha256,resources.Probe(parametersPath).Sha256,tickets.Hash,
            resources.Probe(dummyPath).Sha256,resources.Probe(procPath).Sha256));
        var mapCache=new Dictionary<uint,(string Text,string Hash)>();
        (string Text,string Hash) Map(uint id)
        {
            if(!mapCache.TryGetValue(id,out var value))
            {
                if(!maps.Entries.TryGetValue(id,out string? path))throw new InvalidDataException("Watcher map index source is absent");
                value=(resources.ReadDungeonMapText(path,Budget),resources.Probe(path).Sha256);mapCache.Add(id,value);
            }
            return value;
        }
        var definitions=BuildWatcher(world,normal,parameters,tickets,Map,id=>monsters.Entries.ContainsKey(id),normalHash,dummy,procText);
        // A caller may prepare only another region's quest subset. That does
        // not make its existing dungeon catalog depend on Watcher story data.
        definitions=definitions.AddRange(PrepareEndGuide(worlds,dungeons,maps,monsters));
        if(quests.Get(12483) is not {UnsupportedReason:null,Kind:LocalQuestKind.ClearCondition} quest)return (definitions,null);
        string story=resources.ReadText(storyPath,Budget);
        string storyHash=WatcherHash(string.Join('\n',"LocalWatcherStory/v1",resources.Probe(worldPath).Sha256,resources.Probe(storyPath).Sha256,quest.Hash));
        return (definitions,new(quest,BuildWatcherStory(world,story,Map,id=>monsters.Entries.ContainsKey(id),storyHash)));
    }

    internal static LocalWatcherResources ParseWatcherResources(string dungeon,string parameters,LocalWatcherTickets tickets,
        string hash,Func<uint,bool> knownMonster,bool endGuide=false)
    {
        if(!WatcherHashValid(hash)||tickets.Count!=27||tickets.Stone.Item!=10312874||tickets.Stone.Reusable||!WatcherHashValid(tickets.Hash)
            ||Scalar(dungeon,"minimum required level",0)!=100||Scalar(dungeon,"basis level",0)!=135
            ||!Numbers(Section(dungeon,"hell party required item count add")).SequenceEqual(new long[]{-2,27})
            ||Scalar(dungeon,"designate dungeon difficulty",-1)!=0||Scalar(dungeon,"minimum enter fatigue",0)!=1
            ||!Numbers(Section(dungeon,"difficulty level")).SequenceEqual(new long[]{1,0,0,0,0})
            ||!Numbers(Block(dungeon,"use fatigue only start dungeon")).SequenceEqual(new long[]{8})
            ||Scalar(dungeon,"reward card",-1)!=0||Scalar(dungeon,"result board",-1)!=0||!Match(dungeon,@"^\[disable clear reward\]").Success
            ||LocalGameplayResourceText.Tag(Section(dungeon,"dungeon type"))!="guidance of wisdom")
            throw new InvalidDataException("Watcher ordinary admission or result resources differ");
        int required=checked((int)Scalar(parameters,"watcher gauge required",0)),maximum=checked((int)Scalar(parameters,"watcher gauge max",0));
        if(required!=100000||maximum!=300000||Scalar(parameters,"quest index",0)!=12483||Scalar(parameters,"town index",0)!=78)
            throw new InvalidDataException("Watcher gauge or prerequisite metadata differs");
        long[] awards=Numbers(Block(parameters,"watcher gauge earning value"));var gauge=ImmutableDictionary.CreateBuilder<uint,int>();
        if(awards.Length!=16)throw new InvalidDataException("Watcher gauge requires all eight monster/value pairs");
        foreach(var row in awards.Chunk(2))
            if(row[0] is <=0 or >uint.MaxValue||!knownMonster((uint)row[0])||row[1] is <=0 or >int.MaxValue
                ||!gauge.TryAdd((uint)row[0],(int)row[1]))throw new InvalidDataException("Watcher gauge source is invalid or repeated");
        long[] create=Numbers(Block(parameters,"break in monster create info"));var kinds=new Dictionary<uint,byte>();
        if(create.Length!=42)throw new InvalidDataException("Watcher intruder creation requires seven complete six-column rows");
        foreach(var row in create.Chunk(6))
            if(row[0] is <=0 or >uint.MaxValue||!knownMonster((uint)row[0])||row[1]!=0||row[2]!=135
                ||row.Skip(3).Any(value=>value is <0 or >int.MaxValue)||!kinds.TryAdd((uint)row[0],0))
                throw new InvalidDataException("Watcher intruder kind, level or creation source is unsupported");
        long[] weights=Numbers(Block(parameters,endGuide?"break in monster prob reward dungeon":"break in monster prob basic dungeon"));var intruders=ImmutableArray.CreateBuilder<LocalWatcherIntruder>();
        if(endGuide?!weights.SequenceEqual(LocalWatcherRules.EndGuideIntruders.SelectMany(row=>new long[]{row.Code,row.Weight}))
            :weights.Length!=4||weights[0]!=109013261||weights[2]!=109013271)
            throw new InvalidDataException("Watcher basic intruder sources differ");
        foreach(var row in weights.Chunk(2))
        {
            if(row[1] is <=0 or >uint.MaxValue||!kinds.TryGetValue((uint)row[0],out byte kind))throw new InvalidDataException("Watcher intruder weight or creation source is absent");
            intruders.Add(new((uint)row[0],kind,(uint)row[1]));
        }
        return new(hash,tickets,required,maximum,gauge.ToImmutable(),intruders.ToImmutable()){EndGuide=endGuide};
    }

    internal static ImmutableArray<LocalDungeonDefinition> BuildWatcher(string world,string dungeon,string parameters,LocalWatcherTickets tickets,
        Func<uint,(string Text,string Hash)> readMap,Func<uint,bool> knownMonster,string sourceHash,string dummy,string proc)
    {
        var selector=ParseSkySelector(world).Where(row=>row.Dungeon==WatcherDungeon).ToArray();
        if(selector.Length!=1||selector[0].InProgress||selector[0].Quest!=12483)throw new InvalidDataException("Watcher ordinary selector requires cleared12483");
        ValidateWatcherDummy(dummy,proc);
        var metadata=ParseWatcherResources(dungeon,parameters,tickets,sourceHash,knownMonster);
        var mazes=Regex.Split(dungeon,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
        if(mazes.Length!=4||!mazes.Select(maze=>Scalar(maze,"maze chance rate",-1)).SequenceEqual(WatcherMazeWeights.Select(value=>(long)value)))
            throw new InvalidDataException("Watcher maze weights require all four original source rows");
        var mapHashes=new SortedDictionary<uint,string>();
        string Map(uint id){var map=readMap(id);if(!WatcherHashValid(map.Hash))throw new InvalidDataException("Watcher map source hash is absent");mapHashes[id]=map.Hash;return map.Text;}
        var definitions=ImmutableArray.CreateBuilder<LocalDungeonDefinition>();
        for(int maze=0;maze<4;maze++)
        {
            var definition=ParseDefinition(WatcherDungeon,dungeon,Map,knownMonster,maze,mainline:true)
                ??throw new InvalidDataException("Watcher ordinary maze is absent");
            LocalMainlineDungeonCatalog.RequireReachable(definition);
            if(definition.Rooms.Length!=(maze==3?4:2)||definition.Start.Monsters.Length!=0||!definition.QuestConnections.IsEmpty
                ||definition.EntryFatigueCost!=8||definition.RoomFatigueCost!=0||!definition.HellDungeon
                ||definition.Rooms.Sum(room=>room.Monsters.Count(monster=>monster.Code==WatcherDummy))!=1)
                throw new InvalidDataException("Watcher ordinary room layout or terminal dummy differs");
            var rooms=definition.Rooms.Select(room=>room with {Monsters=room.Monsters.Select(monster=>monster.Code==WatcherDummy
                ?monster with {Dummy=true}:monster).ToImmutableArray()}).ToImmutableArray();
            if(rooms.SelectMany(room=>room.Monsters).Any(monster=>monster.Code==WatcherDummy&&!monster.BlocksRoom))
                throw new InvalidDataException("Watcher dummy must retain its blocking-room identity");
            definitions.Add(definition with {Rooms=rooms,Start=rooms.Single(room=>room.X==definition.Start.X&&room.Y==definition.Start.Y),EntryTicketCount=27});
        }
        string combined=WatcherHash(string.Join('\n',sourceHash,tickets.Hash,WatcherHash(dummy),WatcherHash(proc),
            string.Join('\n',mapHashes.Select(row=>$"{row.Key}:{row.Value}")),string.Join('\n',definitions.Select(row=>row.ResourceHash))));
        metadata=metadata with {Hash=combined};
        return definitions.Select(definition=>definition with {Watcher=metadata,ResourceHash=WatcherHash(combined+"\n"+definition.ResourceHash)}).ToImmutableArray();
    }

    internal static LocalDungeonDefinition BuildWatcherStory(string world,string dungeon,Func<uint,(string Text,string Hash)> readMap,
        Func<uint,bool> knownMonster,string sourceHash)
    {
        var selector=ParseSkySelector(world).Where(row=>row.Dungeon==WatcherStoryDungeon).ToArray();
        if(!WatcherHashValid(sourceHash)||selector.Length!=1||!selector[0].InProgress||selector[0].Quest!=12483
            ||Scalar(dungeon,"minimum required level",0)!=100||Scalar(dungeon,"basis level",0)!=100
            ||Scalar(dungeon,"designate dungeon difficulty",-1)!=0||Scalar(dungeon,"reward card",-1)!=1||Scalar(dungeon,"result board",-1)!=1
            ||Match(dungeon,@"^\[disable clear reward\]").Success||Section(dungeon,"hell party required item count add",optional:true).Length!=0
            ||Regex.Split(dungeon,@"(?im)^\[maze info\]\s*$").Length!=2)
            throw new InvalidDataException("Watcher story selector or ordinary reward resources differ");
        var hashes=new List<string>();
        string Map(uint id){var map=readMap(id);if(!WatcherHashValid(map.Hash))throw new InvalidDataException("Watcher story map has no source identity");hashes.Add($"{id}:{map.Hash}");return map.Text;}
        var definition=ParseDefinition(WatcherStoryDungeon,dungeon,Map,knownMonster,0,mainline:true)
            ??throw new InvalidDataException("Watcher story maze is absent");
        LocalMainlineDungeonCatalog.RequireReachable(definition);
        if(!definition.QuestConnections.SetEquals(new ushort[]{12483})||definition.Rooms.Length!=2
            ||definition.Start.MapId!=100003453||definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY).MapId!=100003512)
            throw new InvalidDataException("Watcher story rooms or quest connection differ");
        return definition with {ResourceHash=WatcherHash(sourceHash+"\n"+definition.ResourceHash+"\n"+string.Join('\n',hashes))};
    }

    internal static byte WatcherMaze(uint draw)
    {
        if(draw>=1000000)throw new InvalidDataException("Watcher maze draw is outside the local sampling bound");
        uint cumulative=0;for(byte index=0;index<WatcherMazeWeights.Length;index++){cumulative+=WatcherMazeWeights[index];if(draw<cumulative)return index;}
        throw new InvalidDataException("Watcher maze source weights are incomplete");
    }
    private static LocalDungeonDefinition SelectWatcher(ImmutableArray<LocalDungeonDefinition> definitions,uint seed)
    {
        if(definitions.Length==8&&definitions.All(d=>d.Id==WatcherTerminalDungeon))return SelectEndGuide(definitions,seed);
        if(definitions.Length!=4||definitions[0].Watcher is not {} source)throw new InvalidDataException("Watcher maze sources are not prepared");
        // Local deterministic server policy over the original weights; this is not a recovered native RNG.
        const ulong bound=1000000;ulong threshold=unchecked(0UL-bound)%bound;
        for(uint counter=0;counter<128;counter++)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(FormattableString.Invariant($"LocalWatcherMaze/v1\n{source.Hash}\n{seed}\n{counter}"));
            ulong value=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(bytes));
            if(value>=threshold)return definitions[WatcherMaze((uint)(value%bound))];
        }
        throw new InvalidDataException("Watcher maze sampling exhausted its bounded attempts");
    }
    private static void ValidateWatcherDummy(string dummy,string proc)
    {
        string category=Block(dummy,"category"),restriction=Block(dummy,"drop restriction");
        var indices=Regex.Matches(proc,@"(?ims)^\[IS INDEX\]\s*(.*?)^\[/IS INDEX\]").Select(match=>Numbers(match.Groups[1].Value)).ToArray();
        bool hasBreakInCheck=proc.Contains("`BREAK_IN_MONSTER`",StringComparison.Ordinal)
            ||(proc.Contains("[COMPARE VAR]",StringComparison.Ordinal)&&proc.Contains("[==]",StringComparison.Ordinal)&&proc.Contains("[!=]",StringComparison.Ordinal));
        if(!category.Contains("`[unbeatable]`",StringComparison.Ordinal)||!category.Contains("`[fixture]`",StringComparison.Ordinal)
            ||!restriction.Contains("`item`",StringComparison.Ordinal)||!restriction.Contains("`gold`",StringComparison.Ordinal)||!restriction.Contains("`exp`",StringComparison.Ordinal)
            ||indices.Length!=2||!indices[0].SequenceEqual(new long[]{109013264,109013263})||!indices[1].SequenceEqual(new long[]{109013271,109013261})
            ||!hasBreakInCheck||!proc.Contains("`BEHAVIOR_STATE`",StringComparison.Ordinal)
            ||Regex.Matches(proc,@"(?im)^\[DESTROY\]\s*$").Count!=1)
            throw new InvalidDataException("Watcher terminal dummy or script cleanup source is unsupported");
    }
    private static string WatcherHash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static bool WatcherHashValid(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}
