using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Gran selector permissions remain ordinary worldmap rows. A supported
/// quest maze requires an accepted server-qualified quest in the same dungeon.</summary>
public sealed partial class LocalDungeonCatalog(PvfResourceProvider resources,ILocalQuestCatalog? quests=null,
    ILocalWisdomEquipmentCatalog? wisdomEquipment=null,LocalPvfItemTemplates? itemTemplates=null,ILocalTutorialCatalog? tutorials=null,
    ILocalGuildDungeonCatalog? guildDungeons=null,uint? client110StormCastleAdventureFame=null) : ILocalDungeonCatalog
{
    private const int Budget=1024*1024;
    private const int TrainingGate=102;
    private readonly object _gate=new();
    private sealed record SkyBranch(LocalQuestDefinition Quest,LocalDungeonDefinition Dungeon);
    private sealed record Snapshot(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>> Gran,
        ImmutableDictionary<ushort,SkyBranch> Sky)
    {
        public ImmutableDictionary<uint,LocalDungeonDefinition> PassOrdinary {get;init;}=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
        public LocalMainlineDungeonCatalog? Mainline {get;init;}
        public ImmutableArray<AdvancementBranch> Advancement {get;init;}=[];
        public ImmutableArray<DailyTournamentBranch> DailyTournament {get;init;}=[];
        public ImmutableArray<FarmingBranch> Farming {get;init;}=[];
        public ImmutableDictionary<uint,LocalDungeonDefinition> Training {get;init;}=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
        public ImmutableArray<LocalDungeonDefinition> Wisdom {get;init;}=[];
        public bool Client110WisdomGate {get;init;}
        public ImmutableArray<LocalDungeonDefinition> StormLane {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> OperationHope {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> Ruby {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> Abaddon {get;init;}=[];
        public ImmutableArray<LocalDungeonDefinition> Watcher {get;init;}=[];
        public WatcherStoryBranch? WatcherStory {get;init;}
        public ImmutableDictionary<uint,LocalDungeonDefinition> BakalRaid {get;init;}=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
        public ImmutableDictionary<int,ImmutableDictionary<uint,LocalDungeonDefinition>> LegionPreBakal {get;init;}=ImmutableDictionary<int,ImmutableDictionary<uint,LocalDungeonDefinition>>.Empty;
        public ImmutableDictionary<int,ImmutableDictionary<uint,LocalDungeonDefinition>> AdvancedDungeons {get;init;}=ImmutableDictionary<int,ImmutableDictionary<uint,LocalDungeonDefinition>>.Empty;
        public ImmutableDictionary<uint,LocalDungeonDefinition> NightmareCloister {get;init;}=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
        public LocalDungeonDefinition? GaeBolgF4Phase4 {get;init;}
        public ImmutableArray<LocalDungeonDefinition> ArbitratorVariants {get;init;}=[];
        public ImmutableDictionary<int,ImmutableDictionary<uint,Client110NormalDungeon>> Client110NormalDungeons {get;init;}=ImmutableDictionary<int,ImmutableDictionary<uint,Client110NormalDungeon>>.Empty;
        public ImmutableDictionary<int,ImmutableArray<LocalDungeonDefinition>> WeeklyDungeons {get;init;}=ImmutableDictionary<int,ImmutableArray<LocalDungeonDefinition>>.Empty;
    }
    private sealed record PreparedRuby([property:JsonConverter(typeof(RubyDefinitionsConverter))] ImmutableArray<LocalDungeonDefinition> Values);
    private sealed class RubyDefinitionsConverter : JsonConverter<ImmutableArray<LocalDungeonDefinition>>
    {
        private static readonly JsonSerializerOptions Options=new(){IncludeFields=true,MaxDepth=128};
        private sealed record Row(LocalDungeonDefinition Definition,ImmutableArray<int> Rooms,int Start);
        private sealed record Table(ImmutableArray<LocalDungeonRoom> Rooms,ImmutableArray<Row> Definitions);
        public RubyDefinitionsConverter(){ }
        public override ImmutableArray<LocalDungeonDefinition> Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
        {
            var table=JsonSerializer.Deserialize<Table>(ref reader,Options)??throw new JsonException("Missing Ruby room table");
            return table.Definitions.Select(row=>
            {
                if(row.Rooms.IsDefaultOrEmpty||row.Start<0||row.Start>=row.Rooms.Length
                    ||row.Rooms.Any(index=>index<0||index>=table.Rooms.Length))throw new JsonException("Invalid Ruby room reference");
                var rooms=row.Rooms.Select(index=>table.Rooms[index]).ToImmutableArray();
                return row.Definition with {Rooms=rooms,Start=rooms[row.Start]};
            }).ToImmutableArray();
        }
        public override void Write(Utf8JsonWriter writer,ImmutableArray<LocalDungeonDefinition> value,JsonSerializerOptions options)
        {
            // The 600 floor variants share a few hundred immutable room definitions.
            // Only the cold writer compares complete serialized room contents; no
            // hash-only deduplication or player/run state enters this table.
            var lookup=new Dictionary<string,int>(StringComparer.Ordinal);
            var rooms=ImmutableArray.CreateBuilder<LocalDungeonRoom>();
            var rows=ImmutableArray.CreateBuilder<Row>();
            foreach(var definition in value)
            {
                var indices=ImmutableArray.CreateBuilder<int>();int start=-1;
                foreach(var room in definition.Rooms)
                {
                    string key=JsonSerializer.Serialize(room,Options);
                    if(!lookup.TryGetValue(key,out int index)){index=rooms.Count;lookup.Add(key,index);rooms.Add(room);}
                    if(room.X==definition.Start.X&&room.Y==definition.Start.Y)start=indices.Count;
                    indices.Add(index);
                }
                if(start<0)throw new JsonException("Ruby start room is absent");
                rows.Add(new(definition with {Rooms=[],Start=null!},indices.ToImmutable(),start));
            }
            JsonSerializer.Serialize(writer,new Table(rooms.ToImmutable(),rows.ToImmutable()),Options);
        }
    }
    private Snapshot? _snapshot;
    public LocalRubyResources? RubyResources=>Current().Ruby.FirstOrDefault()?.RubyResources;
    internal sealed record SelectorRow(uint Dungeon,int Quest,bool InProgress,bool ExplicitClear=false);
    // These 110CN DGN files carry both the existing owner and additional
    // worldmap-selected quest mazes. Each quest maze keeps its own connection.
    private static bool Client110SharedQuestDungeon(uint id)=>id is 291100434 or 100000006 or 100000156 or 100003395;
    public ImmutableArray<LocalDungeonDefinition> PreparedDefinitions()
    {
        var snapshot=Current();
        IEnumerable<LocalDungeonDefinition> guildDefs=[];
        if(guildDungeons is not null)
        {
            if(resources?.BudgetPolicy.IsClient110==true)
            {
                try{guildDefs=guildDungeons.Definitions;}
                catch(InvalidDataException){guildDefs=[];}
            }
            else guildDefs=guildDungeons.Definitions;
        }
        return snapshot.Gran.Values.SelectMany(rows=>rows).Concat(snapshot.Sky.Values.Select(row=>row.Dungeon))
            .Concat(snapshot.PassOrdinary.Values).Concat(snapshot.Advancement.Select(row=>row.Dungeon)).Concat(snapshot.DailyTournament.Select(row=>row.Dungeon)).Concat(snapshot.Mainline?.Definitions??[])
            .Concat(snapshot.Farming.Select(row=>row.Dungeon)).Concat(snapshot.Training.Values)
            .Concat(snapshot.Wisdom).Concat(snapshot.StormLane).Concat(snapshot.OperationHope).Concat(snapshot.Ruby).Concat(snapshot.Abaddon)
            .Concat(snapshot.Watcher).Concat(snapshot.WatcherStory is {} story?[story.Dungeon]:[]).Concat(snapshot.BakalRaid.Values)
            .Concat(snapshot.LegionPreBakal.Values.SelectMany(map=>map.Values))
            .Concat(snapshot.AdvancedDungeons.Values.SelectMany(map=>map.Values).DistinctBy(d=>d.Id))
            .Concat(snapshot.NightmareCloister.Values)
            .Concat(snapshot.ArbitratorVariants.Skip(1))
            .Concat(snapshot.Client110NormalDungeons.Values.SelectMany(map=>map.Values).DistinctBy(d=>d.Default.Id)
                .SelectMany(d=>d.Mazes.OrderBy(row=>row.Key).Select(row=>row.Value)))
            .Concat(snapshot.WeeklyDungeons.Values.SelectMany(rows=>rows)).Concat(guildDefs).ToImmutableArray();
    }
    public ImmutableArray<LocalDungeonResourceIssue> UnavailableMainlineMazes=>Current().Mainline?.Issues??[];
    public ImmutableArray<LocalDungeonQuestOnlyMaze> QuestOnlyMainlineMazes=>Current().Mainline?.QuestOnlyMazes??[];
    public ImmutableArray<uint> Available(int gate,byte level)=>gate==TrainingGate
        ?Current().Training.Values.Where(d=>level>=d.MinimumLevel).OrderBy(d=>d.Id).Select(d=>d.Id).ToImmutableArray()
        :gate==Client110WeeklyDungeonGate
        ?(Current().WeeklyDungeons.ContainsKey(gate)&&level>=Client110WeeklyMinimumLevel?[Client110WeeklyDungeonId]:Array.Empty<uint>()).ToImmutableArray()
        :gate==2
        ?Current().Gran.Values.Select(rows=>rows.Single(d=>d.QuestConnections.IsEmpty)).Where(d=>level>=d.MinimumLevel)
            .OrderBy(d=>d.Id).Select(d=>d.Id).ToImmutableArray():[];
    public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==TrainingGate
        ?Current().Training.TryGetValue(id,out var training)&&level>=training.MinimumLevel?training:null
        :gate==Client110WeeklyDungeonGate
        ?(id==Client110WeeklyDungeonId&&level>=Client110WeeklyMinimumLevel
            &&Current().WeeklyDungeons.TryGetValue(gate,out var weekly)&&weekly.Length>0?weekly[0]:null)
        :gate==2
        &&Current().Gran.TryGetValue(id,out var rows)&&rows.Single(d=>d.QuestConnections.IsEmpty) is {} value&&level>=value.MinimumLevel?value:null;
    private bool IsClient110=>resources?.BudgetPolicy.IsClient110==true;
    public byte? MinimumEntryLevel(int gate,uint id,LocalCharacter character)
    {
        if(gate==LocalGuildDungeonRules.Gate)return guildDungeons?.MinimumEntryLevel(id,character);
        var snapshot=Current();
        if(id==LocalOperationHopeLayout.Dungeon)
            return gate==LocalOperationHopeLayout.Gate&&OperationHopeUnlocked(character)&&!snapshot.OperationHope.IsEmpty
                ?snapshot.OperationHope[0].MinimumLevel:null;
        if(WatcherGateMatch(snapshot,gate)&&id is WatcherDungeon or WatcherTerminalDungeon)return WatcherAllowed(character)&&!snapshot.Watcher.IsEmpty?(byte)100:null;
        if(WatcherGateMatch(snapshot,gate)&&id==WatcherStoryDungeon)return snapshot.WatcherStory is {} story&&WatcherStoryAllowed(story,character)?(byte)100:null;
        if(id is WatcherDungeon or WatcherStoryDungeon or WatcherTerminalDungeon)return null;
        if(BakalRaidGates.Contains(gate)&&snapshot.BakalRaid.TryGetValue(id,out var bakal))return bakal.MinimumLevel;
        if(snapshot.LegionPreBakal.TryGetValue(gate,out var legionGate)&&legionGate.TryGetValue(id,out var legionDef))return legionDef.MinimumLevel;
        if(snapshot.AdvancedDungeons.TryGetValue(gate,out var advGate)&&advGate.TryGetValue(id,out var advDef))return advDef.MinimumLevel;
        if(gate==NightmareCloisterGate&&snapshot.NightmareCloister.TryGetValue(id,out var nmcDef))return nmcDef.MinimumLevel;
        if(snapshot.Client110NormalDungeons.TryGetValue(gate,out var normal110Gate)&&normal110Gate.TryGetValue(id,out var normal110Def))
            return character.Gameplay.Initialized?normal110Def.Default.MinimumLevel:null;
        if(gate==Client110WeeklyDungeonGate&&id==Client110WeeklyDungeonId)
            return character.Gameplay.Initialized&&snapshot.WeeklyDungeons.ContainsKey(gate)?Client110WeeklyMinimumLevel:(byte?)null;
        if(gate==16&&snapshot.DailyTournament.FirstOrDefault(row=>row.Dungeon.Id==id) is {} dailyTour)
            return DailyTournamentAllowed(dailyTour,character)?dailyTour.Dungeon.MinimumLevel:null;
        if(gate==185 && snapshot.PassOrdinary.TryGetValue(id,out var pass))
            return character.Gameplay.Initialized && (IsClient110 || character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3167)!=0)
                ?pass.MinimumLevel:null;
        if(snapshot.Mainline?.Contains(gate,id)==true)return snapshot.Mainline.MinimumEntryLevel(gate,id,character);
        if(resources?.BudgetPolicy.IsClient110==true&&snapshot.Mainline?.Contains(-1,id)==true)return snapshot.Mainline.MinimumEntryLevel(-1,id,character);
        // Gran/training ordinary definitions have no separate quest unlock here.
        byte maxEntryLevel=(byte)Math.Min(resources?.BudgetPolicy.MaxLevel??(ushort)100,(ushort)byte.MaxValue);
        return Get(gate,id,maxEntryLevel)?.MinimumLevel;
    }
    public ImmutableArray<uint> AvailableForCharacter(int gate,LocalCharacter character)
    {
        if(gate==LocalGuildDungeonRules.Gate)return guildDungeons?.Available(character)??[];
        if(gate==LocalTutorialRules.Gate)return LocalTutorialRules.Match(character,tutorials) is {} opening?[opening.Dungeon.Id]:[];
        var snapshot=Current();
        var ids=Available(gate,character.Level).ToBuilder();
        if(gate==185)
        {
            if(snapshot.Sky.Any(row=>row.Value.Dungeon.Id==11&&QualifiedSky(snapshot,row.Key,character)))ids.Add(11);
            foreach(uint id in snapshot.PassOrdinary.Keys.Order())if(PassAllowed(snapshot,id,character))ids.Add(id);
        }
        ids.AddRange(snapshot.Advancement.Where(row=>row.Gate==gate&&QualifiedAdvancement(row,character)).Select(row=>row.Dungeon.Id));
        ids.AddRange(snapshot.DailyTournament.Where(row=>row.Gate==gate&&DailyTournamentAllowed(row,character)).Select(row=>row.Dungeon.Id));
        ids.AddRange(snapshot.Mainline?.Available(gate,character)??[]);
        if(resources?.BudgetPolicy.IsClient110==true)ids.AddRange(snapshot.Mainline?.Available(-1,character)??[]);
        if(gate==LocalOperationHopeLayout.Gate&&!snapshot.OperationHope.IsEmpty&&OperationHopeUnlocked(character)
            &&character.Level>=snapshot.OperationHope[0].MinimumLevel)ids.Add(LocalOperationHopeLayout.Dungeon);
        ids.AddRange(snapshot.Farming.Where(row=>row.Gate==gate&&FarmingAllowed(row,character)).Select(row=>row.Dungeon.Id));
        if(WatcherGateMatch(snapshot,gate)&&!snapshot.Watcher.IsEmpty&&WatcherAllowed(character))ids.AddRange(snapshot.Watcher.Select(d=>d.Id));
        if(WatcherGateMatch(snapshot,gate)&&snapshot.WatcherStory is {} watcherStory&&WatcherStoryAllowed(watcherStory,character))ids.Add(WatcherStoryDungeon);
        if(WisdomGate(snapshot,gate)&&!snapshot.Wisdom.IsEmpty&&WisdomAllowed(character))ids.Add(LocalWisdomRules.Dungeon);
        if(StormLaneGateMatch(snapshot,gate)&&LocalStormLaneRules.Allowed(character,IsClient110))ids.AddRange(snapshot.StormLane.Select(row=>row.Id));
        if(gate==LocalRubyCurse.Gate&&LocalRubyCurse.Allowed(character))ids.AddRange(snapshot.Ruby.Select(row=>row.Id));
        if(gate==LocalAbaddonRules.Gate)ids.AddRange(snapshot.Abaddon.Where(row=>LocalAbaddonRules.Allowed(character,row.Id,IsClient110)).Select(row=>row.Id));
        if(BakalRaidGates.Contains(gate)&&character.Gameplay.Initialized)ids.AddRange(snapshot.BakalRaid.Keys);
        if(snapshot.LegionPreBakal.TryGetValue(gate,out var legionAvailable)&&character.Gameplay.Initialized)ids.AddRange(legionAvailable.Keys);
        if(snapshot.AdvancedDungeons.TryGetValue(gate,out var advAvailable)&&character.Gameplay.Initialized)
            ids.AddRange(advAvailable.Values.Where(d=>character.Level>=d.MinimumLevel).Select(d=>d.Id));
        if(gate==NightmareCloisterGate&&!snapshot.NightmareCloister.IsEmpty&&character.Gameplay.Initialized)
            ids.AddRange(snapshot.NightmareCloister.Values.Where(d=>character.Level>=d.MinimumLevel).Select(d=>d.Id));
        if(snapshot.Client110NormalDungeons.TryGetValue(gate,out var normal110Available)&&character.Gameplay.Initialized)
            ids.AddRange(normal110Available.Values.Select(d=>d.Default).Where(d=>character.Level>=d.MinimumLevel).Select(d=>d.Id));
        if(gate==Client110WeeklyDungeonGate&&character.Gameplay.Initialized
            &&character.Level>=Client110WeeklyMinimumLevel&&snapshot.WeeklyDungeons.ContainsKey(gate))
            ids.Add(Client110WeeklyDungeonId);
        return ids.Distinct().Order().ToImmutableArray();
    }
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests,0);
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty,0);
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed)
        =>GetForCharacter(gate,id,character,questHint,eligibleQuests,difficulty,seed,0);
    public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> eligibleQuests,byte difficulty,uint seed,ushort challengeStage)
    {
        if(gate==LocalGuildDungeonRules.Gate)return challengeStage==0?guildDungeons?.Get(id,character,difficulty,seed):null;
        if(gate==LocalTutorialRules.Gate)return difficulty==0&&challengeStage==0&&LocalTutorialRules.Match(character,tutorials) is {} opening&&opening.Dungeon.Id==id?opening.Dungeon:null;
        if(BakalRaidGates.Contains(gate)&&Current().BakalRaid.TryGetValue(id,out var bakal))
            return challengeStage==0&&character.Gameplay.Initialized?bakal.SelectDifficulty(difficulty):null;
        if(Current().LegionPreBakal.TryGetValue(gate,out var legionDefs)&&legionDefs.TryGetValue(id,out var legionDungeon))
            return challengeStage==0&&character.Gameplay.Initialized?legionDungeon.SelectDifficulty(difficulty):null;
        if(gate==NightmareCloisterGate&&Current().NightmareCloister.TryGetValue(id,out var nmcDungeon))
            return challengeStage==0&&difficulty==0&&character.Gameplay.Initialized&&character.Level>=nmcDungeon.MinimumLevel
                ?nmcDungeon:null;
        if(Current().AdvancedDungeons.TryGetValue(gate,out var advDefs)&&advDefs.TryGetValue(id,out var advDungeon))
        {
            bool elvenmereStage=id==ElvenmereDungeonId&&challengeStage<=100;
            if((challengeStage!=0&&!elvenmereStage)||!character.Gameplay.Initialized||character.Level<advDungeon.MinimumLevel)
                return null;
            if(id==100003395)
            {
                if(eligibleQuests.IsDefault||questHint!=0&&(questHint>ushort.MaxValue||!eligibleQuests.Contains((ushort)questHint)))
                    throw new InvalidDataException("Arbitrator story maze hint is not a current server-qualified quest");
                bool existing=quests is not null&&advDungeon.QuestConnections.Any(q=>(questHint==0||questHint==q)
                    &&eligibleQuests.Contains(q)&&quests.Get(q) is {} quest&&LocalQuestsRules.IsCurrentDungeonCandidate(character,quest,quests));
                if(!existing)return Current().Mainline?.Get(gate,id,character,questHint,eligibleQuests,difficulty);
            }
            if(Client110StormGuide.Resolve(id,difficulty) is not {} target)return null;
            if(target!=id)return advDefs.GetValueOrDefault(target)?.SelectDifficulty(difficulty);
            if(id==GaeBolgF4DungeonId&&difficulty>=3&&Current().GaeBolgF4Phase4 is {} phase4)
                advDungeon=phase4;
            else if(id==ArbitratorDungeonId&&Current().ArbitratorVariants is {IsDefaultOrEmpty:false} arbVariants)
                advDungeon=arbVariants[(int)(seed%(uint)arbVariants.Length)];
            var selectedAdv=advDungeon.SelectDifficulty(difficulty);
            if(selectedAdv is null||!elvenmereStage)return selectedAdv;
            // DNF.exe 0xeb9280 + Script.pvf 实证：仅 100007201_Start.map 声明了完整 [phase shift map]（4个等候室+全部100层战斗图），
            // 100007203/205/207 均不含 [phase shift map]；进图 N29 必须始终加载 100007201，由客户端 0xeb9787 本地切 phase 至对应区等候室。
            return selectedAdv with {ChallengeStage=challengeStage};
        }
        if(Current().Client110NormalDungeons.TryGetValue(gate,out var normal110Defs)&&normal110Defs.TryGetValue(id,out var normal110Dungeon))
        {
            if(challengeStage!=0||!character.Gameplay.Initialized||character.Level<normal110Dungeon.Default.MinimumLevel)
                return null;
            return normal110Dungeon.Select(difficulty,seed);
        }
        if(gate==Client110WeeklyDungeonGate&&id==Client110WeeklyDungeonId)
        {
            if(!character.Gameplay.Initialized||character.Level<Client110WeeklyMinimumLevel
                ||!Current().WeeklyDungeons.TryGetValue(gate,out var weekly)||weekly.IsDefaultOrEmpty)
                return null;
            var chosen=weekly[(int)(challengeStage<weekly.Length?challengeStage:0)];
            return chosen with { Difficulty=difficulty, ChallengeStage=challengeStage };
        }
        if(id==LocalOperationHopeLayout.Dungeon)
        {
            var mazes=Current().OperationHope;
            if(gate!=LocalOperationHopeLayout.Gate||!OperationHopeUnlocked(character)||mazes.IsEmpty
                ||character.Level<mazes[0].MinimumLevel||difficulty!=mazes[0].Difficulty||challengeStage!=0)return null;
            var hope=mazes[0].OperationHope!;
            return seed%hope.HiddenDenominator<hope.HiddenChance
                ?mazes[1+(int)((seed/hope.HiddenDenominator)%(uint)(mazes.Length-1))]:mazes[0];
        }
        if(id is WatcherDungeon or WatcherStoryDungeon or WatcherTerminalDungeon)
        {
            var watcher=Current();
            if(!WatcherGateMatch(watcher,gate)||difficulty!=0||challengeStage!=0)return null;
            if(id is WatcherDungeon or WatcherTerminalDungeon)return WatcherAllowed(character)&&!watcher.Watcher.IsEmpty
                ?SelectWatcher(watcher.Watcher.Where(d=>d.Id==id).ToImmutableArray(),seed):null;
            return id==WatcherStoryDungeon&&watcher.WatcherStory is {} story&&WatcherStoryAllowed(story,character)
                &&!eligibleQuests.IsDefault&&eligibleQuests.Contains((ushort)12483)&&questHint is 0 or 12483?story.Dungeon:null;
        }
        if(LocalAbaddonRules.Supported(id))
        {
            var prison=Current().Abaddon.SingleOrDefault(row=>row.Id==id);
            return gate==LocalAbaddonRules.Gate&&LocalAbaddonRules.Allowed(character,id,IsClient110)
                &&prison?.SelectableDifficulties.Contains(difficulty)==true?prison with {Difficulty=difficulty}:null;
        }
        if(LocalRubyCurse.Supported(id))
        {
            var floors=Current().Ruby.Where(row=>row.Id==id).ToArray();
            return gate==LocalRubyCurse.Gate&&LocalRubyCurse.Allowed(character)&&difficulty==2&&floors.Length!=0
                ?floors[seed%(uint)floors.Length]:null;
        }
        if(LocalStormLaneRules.Supported(id))
            return StormLaneGateMatch(Current(),gate)&&LocalStormLaneRules.Allowed(character,IsClient110)&&difficulty==4
                ?Current().StormLane.SingleOrDefault(row=>row.Id==id):null;
        if(id==LocalWisdomRules.Dungeon&&WisdomGate(Current(),gate))
            return challengeStage==0?WisdomForCharacter(gate,character,difficulty,seed,false,false):null;
        var farmingRows=Current().Farming.Where(row=>row.Gate==gate&&row.Dungeon.Id==id).ToArray();
        if(farmingRows.Length!=0)
        {
            var farming=farmingRows[seed%(uint)farmingRows.Length];
            return FarmingAllowed(farming,character)
                &&farming.Dungeon.SelectableDifficulties.Contains(difficulty)
                &&(farming.Dungeon.ChallengeStages.IsEmpty?challengeStage==0:farming.Dungeon.ChallengeStages.Contains(challengeStage))
                ?farming.Dungeon with {Difficulty=difficulty,ChallengeStage=challengeStage}:null;
        }
        if(challengeStage!=0)return null;
        var advancement=Current().Advancement.Where(row=>row.Gate==gate&&row.Dungeon.Id==id).ToArray();
        if(advancement.Length!=0)
        {
            if(eligibleQuests.IsDefault||questHint!=0&&(questHint>ushort.MaxValue||!eligibleQuests.Contains((ushort)questHint)))
                throw new InvalidDataException("Advancement maze hint is not a current server-qualified quest");
            var existing=advancement.Where(row=>(questHint==0||questHint==row.Quest.Id)&&eligibleQuests.Contains(row.Quest.Id)&&QualifiedAdvancement(row,character))
                .OrderByDescending(row=>questHint==row.Quest.Id).ThenBy(row=>row.Quest.Id).Select(row=>row.Dungeon).FirstOrDefault();
            if(existing is not null||resources?.BudgetPolicy.IsClient110!=true||!Client110SharedQuestDungeon(id))return existing;
        }
        if(gate==16&&Current().DailyTournament.FirstOrDefault(row=>row.Dungeon.Id==id) is {} dailyTournament)
            return DailyTournamentAllowed(dailyTournament,character)?dailyTournament.Dungeon:null;
        if(Current().Mainline is {} mainline&&mainline.Contains(gate,id))return mainline.Get(gate,id,character,questHint,eligibleQuests,difficulty);
        if(resources?.BudgetPolicy.IsClient110==true&&Current().Mainline is {} mainlineFallback&&mainlineFallback.Contains(-1,id))
            return mainlineFallback.Get(-1,id,character,questHint,eligibleQuests,difficulty);
        if(gate==185)
        {
            if(id is not (11 or 12 or 13))return null;
            var snapshot=Current();
            if(id!=11&&!PassAllowed(snapshot,id,character))return null;
            if(eligibleQuests.IsDefault||questHint!=0&&(questHint>ushort.MaxValue||!eligibleQuests.Contains((ushort)questHint)))
                throw new InvalidDataException("Sky quest hint is not in the current server-qualified selection");
            var skyCandidates=questHint==0?eligibleQuests.Distinct().Order():Enumerable.Repeat((ushort)questHint,1);
            foreach(ushort quest in skyCandidates)
                if(snapshot.Sky.TryGetValue(quest,out var branch)&&branch.Dungeon.Id==id&&QualifiedSky(snapshot,quest,character))return branch.Dungeon;
            return snapshot.PassOrdinary.GetValueOrDefault(id);
        }
        if(gate==TrainingGate)return Get(gate,id,character.Level);
        if(gate!=2||!Current().Gran.TryGetValue(id,out var rows))return null;
        if(eligibleQuests.IsDefault||questHint!=0&&(questHint>ushort.MaxValue||!eligibleQuests.Contains((ushort)questHint)))
            throw new InvalidDataException("Quest maze selection has no current server-qualified quest");
        var candidates=(questHint==0?eligibleQuests:eligibleQuests.Prepend((ushort)questHint)).Distinct();
        foreach(ushort quest in candidates)
        {
            var branch=rows.FirstOrDefault(d=>d.QuestConnections.Contains(quest));
            if(branch is null)continue;
            // A stale selector or hint alone must not open an adventure branch.
            if(id==3 && quest is 7939 or 7940 &&
                (!character.Gameplay.Quests.Active.ContainsKey(quest)
                 || character.Gameplay.Quests.Cleared.GetValueOrDefault(quest)!=0
                 || quests is not null && (quests.Get(quest) is not {} current
                     || !LocalQuestsRules.IsCurrentDungeonCandidate(character,current,quests))))continue;
            return character.Level>=branch.MinimumLevel?branch:null;
        }
        return Get(gate,id,character.Level);
    }
    private bool PassAllowed(Snapshot snapshot,uint id,LocalCharacter character)=>snapshot.PassOrdinary.TryGetValue(id,out var ordinary)
        &&character.Gameplay.Initialized&&character.Level>=ordinary.MinimumLevel&&(IsClient110||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3167)!=0);
    private bool DailyTournamentAllowed(DailyTournamentBranch branch,LocalCharacter character)
        =>character.Gameplay.Initialized&&character.Level>=branch.Dungeon.MinimumLevel
            &&(IsClient110||character.Gameplay.Quests.Cleared.GetValueOrDefault(branch.RequiredClearQuest)!=0);
    private bool QualifiedSky(Snapshot snapshot,ushort id,LocalCharacter character)
    {
        if(quests is null||!snapshot.Sky.TryGetValue(id,out var branch)||quests.Get(id)!=branch.Quest
            ||LocalQuestsRules.CountOrdinaryActive(character,quests)>LocalQuestsRules.MaximumOrdinaryActive||character.Level<branch.Dungeon.MinimumLevel
            ||!character.Gameplay.Quests.Active.TryGetValue(id,out var active)||active.ObjectiveHash!=branch.Quest.Hash
            ||active.Remaining.IsDefault||active.Remaining.Length!=1||active.Remaining[0]>1||active.Receipts is null)
            return false;
        return LocalQuestsRules.AcceptanceIssue(character,branch.Quest,quests) is null;
    }
    public LocalDungeonDefinition? GetPartyWisdomForCharacter(int gate,LocalCharacter character,byte difficulty,uint seed)
        =>WisdomForCharacter(gate,character,difficulty,seed,true,false);
    public LocalDungeonDefinition? GetWisdomForCharacter(int gate,LocalCharacter character,byte difficulty,uint seed,bool potionBoost)
        =>WisdomForCharacter(gate,character,difficulty,seed,false,potionBoost);

    private LocalDungeonDefinition? WisdomForCharacter(int gate,LocalCharacter character,byte difficulty,uint seed,bool party,bool potionBoost)
    {
        if(!WisdomGate(Current(),gate)||!WisdomAllowed(character)||difficulty>1||wisdomEquipment is null||party&&potionBoost)return null;
        var definitions=Current().Wisdom;
        if(definitions.IsEmpty)return null;
        var reward=party?wisdomEquipment.PlanForMember(seed,character.Id):wisdomEquipment.Plan(seed,potionBoost);
        LocalWisdomRules.Validate(reward);
        var variants=definitions.Where(row=>row.Rooms.SelectMany(room=>room.Monsters)
            .Any(monster=>monster.HellPhase==3&&monster.Code==(reward.Pool==3?109010633U:109010632U))).ToArray();
        return variants.Length==0?null:variants[seed%(uint)variants.Length] with {Difficulty=difficulty,WisdomReward=reward};
    }

    private Snapshot Current()
    {
        lock(_gate)
        {
            if(_snapshot is not null)return _snapshot;
            bool isClient110=resources.BudgetPolicy.IsClient110;
            int listBudget=isClient110?resources.BudgetPolicy.MaxListBytes:Budget;
            int scriptBudget=isClient110?resources.BudgetPolicy.MaxScriptBytes:Budget;
            var worlds=resources.ReadIndex("worldmap",listBudget);
            if(!worlds.Entries.TryGetValue(2,out var worldPath))throw new InvalidDataException("Gran worldmap2 is missing");
            string world=resources.ReadText(worldPath,scriptBudget);
            long[] values=Numbers(Block(world,"dungeon").Split("[in progress]",StringSplitOptions.None)[0]);
            var ids=values.Chunk(2).Where(r=>r.Length==2&&r[0]>0&&r[0]<=int.MaxValue&&r[1]==-1)
                .Select(r=>(uint)r[0]).Distinct().ToArray();
            if(ids.Length==0)throw new InvalidDataException("Gran worldmap has no ordinary dungeon entries");
            var dungeons=resources.ReadIndex("dungeon",listBudget);var maps=resources.ReadIndex("map",listBudget);
            var monsters=resources.ReadIndex("monster",listBudget);
            var objectTypes=new LocalMonsterObjectTypes(resources,monsters.Entries);
            var result=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<LocalDungeonDefinition>>();
            foreach(uint id in ids)
            {
                if(!dungeons.Entries.TryGetValue(id,out var path))throw new InvalidDataException("Gran dungeon definition is missing");
                string text=resources.ReadText(path,scriptBudget);
                var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
                var branches=ImmutableArray.CreateBuilder<LocalDungeonDefinition>();
                bool ordinaryAdded=false;
                for(int maze=0;maze<mazes.Length;maze++)
                {
                    var connections=QuestConnections(mazes[maze]);
                    if(connections.IsEmpty&&ordinaryAdded)continue;
                    var parsed=ParseDefinition(id,text,map=>maps.Entries.TryGetValue(map,out var mapPath)
                        ?resources.ReadText(mapPath,scriptBudget):throw new InvalidDataException("Dungeon room resource is missing"),
                        code=>monsters.Entries.ContainsKey(code),maze,objectTypes:objectTypes.Lookup,isClient110:isClient110)!;
                    parsed=PrepareFrostGate(resources,parsed,maps,monsters);
                    branches.Add(parsed);if(connections.IsEmpty)ordinaryAdded=true;
                }
                if(ordinaryAdded)result.Add(id,branches.ToImmutable());
            }
            var sky=ImmutableDictionary<ushort,SkyBranch>.Empty;
            var ordinary=ImmutableDictionary.CreateBuilder<uint,LocalDungeonDefinition>();
            if(quests is not null)
            {
                if(!worlds.Entries.TryGetValue(185,out var skyWorld)||!dungeons.Entries.TryGetValue(11,out var skyDungeon))
                {
                    if(!isClient110)throw new InvalidDataException("Sky gate185 worldmap or dungeon11 is missing");
                }
                else
                {
                    void LoadSky()
                    {
                        sky=BuildSky(resources.ReadText(skyWorld,scriptBudget),resources.ReadText(skyDungeon,scriptBudget),
                            map=>maps.Entries.TryGetValue(map,out var mapPath)?resources.ReadText(mapPath,scriptBudget)
                                :throw new InvalidDataException("Sky quest room resource is missing"),code=>monsters.Entries.ContainsKey(code),quests);
                    }
                    if(isClient110){try{LoadSky();}catch(InvalidDataException){}}
                    else LoadSky();
                    foreach(uint id in new uint[]{12,13})
                    {
                        void LoadPass()
                        {
                            if(!dungeons.Entries.TryGetValue(id,out var path))throw new InvalidDataException("Pass-qualified Sky dungeon is missing");
                            var prepared=BuildPassDungeon(id,resources.ReadText(skyWorld,scriptBudget),resources.ReadText(path,scriptBudget),
                                map=>maps.Entries.TryGetValue(map,out var mapPath)?resources.ReadText(mapPath,scriptBudget)
                                    :throw new InvalidDataException("Pass-qualified Sky room resource is missing"),code=>monsters.Entries.ContainsKey(code),quests);
                            ordinary.Add(id,prepared.Ordinary);sky=sky.AddRange(prepared.Quests);
                        }
                        if(isClient110){try{LoadPass();}catch(InvalidDataException){}}
                        else LoadPass();
                    }
                }
            }
            var advancement=ImmutableArray<AdvancementBranch>.Empty;
            var dailyTournament=ImmutableArray<DailyTournamentBranch>.Empty;
            if(quests is not null)
            {
                if(isClient110)
                {
                    try{advancement=BuildAdvancement(worlds,dungeons,maps,monsters);}catch(InvalidDataException){}
                    try{advancement=advancement.AddRange(BuildTournament(worlds,dungeons,maps,monsters)
                        .Select(row=>new AdvancementBranch(row.Gate,row.Quest,row.Dungeon with {Tournament=row.Tournament})));}catch(InvalidDataException){}
                    try{dailyTournament=BuildDailyTournament(worlds,dungeons,maps,monsters);}catch(InvalidDataException){}
                }
                else
                {
                    advancement=BuildAdvancement(worlds,dungeons,maps,monsters);
                    advancement=advancement.AddRange(BuildTournament(worlds,dungeons,maps,monsters)
                        .Select(row=>new AdvancementBranch(row.Gate,row.Quest,row.Dungeon with {Tournament=row.Tournament})));
                }
            }
            var training=ImmutableDictionary.CreateBuilder<uint,LocalDungeonDefinition>();
            if(worlds.Entries.TryGetValue(TrainingGate,out var trainingWorld))
                foreach(uint id in Numbers(Block(resources.ReadText(trainingWorld,scriptBudget),"dungeon")
                    .Split("[in progress]",StringSplitOptions.None)[0]).Chunk(2)
                    .Where(row=>row.Length==2&&row[0]>0&&row[0]<=int.MaxValue&&row[1]==-1).Select(row=>(uint)row[0]).Distinct())
                {
                    if(!dungeons.Entries.TryGetValue(id,out var trainingDungeon))
                        throw new InvalidDataException("Training dungeon definition is missing");
                    var parsed=ParseDefinition(id,resources.ReadText(trainingDungeon,scriptBudget),
                        map=>maps.Entries.TryGetValue(map,out var mapPath)?resources.ReadText(mapPath,scriptBudget)
                            :throw new InvalidDataException("Training room resource is missing"),
                        code=>monsters.Entries.ContainsKey(code),0)!;
                    training.Add(id,parsed with {IsTrainingRoom=true,EntryFatigueCost=0,RoomFatigueCost=0,DisableDrops=true,
                        DisableClearReward=true,DisableExperience=true,UsesOrdinaryRewards=false,ExperienceMultiplier=0});
                }
            var farmingAics=quests is null?null:resources.ReadIndex("aicharacter",listBudget);
            var farming=ImmutableArray<FarmingBranch>.Empty;
            if(quests is not null)
                foreach(uint id in FarmingIds)
                {
                    int gate=LocalFarmingDungeonRules.Gate(id);
                    void LoadFarming()
                    {
                        farming=farming.AddRange(BuildFarming(resources.ReadText(worlds.Entries[gate],scriptBudget),
                            resources.ReadText("etc/guidesystem/100lvfarmingguideregulartab.etc",scriptBudget),
                            resources.ReadText(dungeons.Entries[id],scriptBudget),
                            map=>maps.Entries.TryGetValue(map,out string? path)?resources.ReadDungeonMapText(path,scriptBudget)
                                :throw new InvalidDataException("Farming map index entry is missing"),
                            code=>monsters.Entries.ContainsKey(code),code=>farmingAics!.Entries.ContainsKey(code),id,gate));
                    }
                    if(isClient110){try{LoadFarming();}catch(InvalidDataException){}}
                    else LoadFarming();
                }
            if(quests is not null)
            {
                if(isClient110){try{farming=farming.AddRange(BuildBlackPurgatoryDaily(worlds,dungeons,maps,monsters,farmingAics!));}catch(InvalidDataException){}}
                else farming=farming.AddRange(BuildBlackPurgatoryDaily(worlds,dungeons,maps,monsters,farmingAics!));
            }
            ImmutableArray<LocalDungeonDefinition> wisdom=[];
            bool client110WisdomGate=false;
            if(wisdomEquipment is not null)
            {
                ImmutableArray<LocalDungeonDefinition> LoadWisdom()
                {
                    ImmutableArray<LocalWisdomMaterial> materials=default;
                    ImmutableArray<uint> extraMaterials=default;
                    if(isClient110)
                    {
                        try{materials=LocalWisdomMaterialCatalog.Prepare(resources);}catch(InvalidDataException){}
                        try{extraMaterials=LocalWisdomMaterialCatalog.PrepareClient110ExtraStones(resources);}catch(InvalidDataException){}
                    }
                    else materials=LocalWisdomMaterialCatalog.Prepare(resources);
                    var built=BuildWisdom(resources.ReadText(worlds.Entries[LocalWisdomRules.Gate],scriptBudget),resources.ReadText(dungeons.Entries[LocalWisdomRules.Dungeon],scriptBudget),
                        resources.ReadText("etc/hellparty.etc",scriptBudget),
                        map=>resources.ReadDungeonMapText(maps.Entries[map],scriptBudget),code=>monsters.Entries.ContainsKey(code),wisdomEquipment.Hash,
                        resources.ReadText("etc/freepassitem.etc",scriptBudget),materials);
                    return extraMaterials.IsDefaultOrEmpty?built:built.Select(d=>d with {ExtraWisdomMaterialIds=extraMaterials}).ToImmutableArray();
                }
                if(isClient110){try{wisdom=LoadWisdom();}catch(InvalidDataException){}}
                else wisdom=LoadWisdom();
                if(isClient110&&!wisdom.IsEmpty&&worlds.Entries.TryGetValue(LocalWisdomRules.Client110Gate,out string? wisdomGatePath))
                {
                    try{client110WisdomGate=Client110WisdomSelector(resources.ReadText(wisdomGatePath,scriptBudget));}
                    catch(InvalidDataException){}
                }
            }
            ImmutableArray<LocalDungeonDefinition> storm=[];
            if(quests is not null)
            {
                ImmutableArray<LocalDungeonDefinition> LoadStorm()=>BuildStormLane(resources.ReadText(worlds.Entries[LocalStormLaneRules.Gate],scriptBudget),resources.ReadText("etc/dungeonetc/stormlane.etc",scriptBudget),
                    id=>resources.ReadText(dungeons.Entries[id],scriptBudget),id=>resources.ReadDungeonMapText(maps.Entries[id],scriptBudget),code=>monsters.Entries.ContainsKey(code),
                    map=>{string path=maps.Entries[map];return resources.ReadText(path[..(path.LastIndexOf('/')+1)]+"Action/Dummy_Boss_Kill.act",scriptBudget);},
                    path=>resources.ReadText(path,scriptBudget));
                if(isClient110){try{storm=LoadStorm();}catch(InvalidDataException){}}
                else storm=LoadStorm();
            }
            ImmutableArray<LocalDungeonDefinition> ruby=[];
            if(quests is not null)
            {
                ImmutableArray<LocalDungeonDefinition> LoadRuby()
                {
                    string rubyParameters=resources.ReadText("etc/curseofbloodyfruit/curseofbloodyfruitparameter.etc",scriptBudget);
                    var rubyRules=ParseRubyRules(rubyParameters);
                    return resources.Cached("ruby-dungeon-catalog","all",()=>new PreparedRuby(
                        BuildRuby(resources.ReadText(worlds.Entries[180],scriptBudget),
                            rubyParameters,id=>resources.ReadText(dungeons.Entries[id],scriptBudget),id=>resources.ReadDungeonMapText(maps.Entries[id],scriptBudget),code=>monsters.Entries.ContainsKey(code))
                        .AddRange(BuildRubyHidden(rubyParameters,id=>resources.ReadText(dungeons.Entries[id],scriptBudget),id=>resources.ReadDungeonMapText(maps.Entries[id],scriptBudget),code=>monsters.Entries.ContainsKey(code)))
                        .ToImmutableArray())).Values.Select(row=>row with {RubyResources=rubyRules}).ToImmutableArray();
                }
                if(isClient110){try{ruby=LoadRuby();}catch(InvalidDataException){}}
                else ruby=LoadRuby();
            }
            var abaddonItems=itemTemplates??new LocalPvfItemTemplates(resources);
            if(quests is not null)abaddonItems.Prepare([10313060,490014289]);
            ImmutableArray<LocalDungeonDefinition> abaddon=[];
            if(quests is not null)
            {
                ImmutableArray<LocalDungeonDefinition> LoadAbaddon()=>BuildAbaddon(resources.ReadText(worlds.Entries[100],scriptBudget),
                    resources.ReadText("etc/abaddonimprisoned/abaddonimprisonedinfo.etc",scriptBudget),id=>resources.ReadText(dungeons.Entries[id],scriptBudget),
                    id=>resources.ReadDungeonMapText(maps.Entries[id],scriptBudget),code=>monsters.Entries.ContainsKey(code),
                    resources.ReadText("etc/itemdropinfo_clearreward.etc",scriptBudget),abaddonItems.Get);
                if(isClient110){try{abaddon=LoadAbaddon();}catch(InvalidDataException){}}
                else abaddon=LoadAbaddon();
            }
            (ImmutableArray<LocalDungeonDefinition> Normal,WatcherStoryBranch? Story) watcher=([],null);
            if(isClient110){try{watcher=PrepareWatcher(worlds,dungeons,maps,monsters);}catch(InvalidDataException){}}
            else watcher=PrepareWatcher(worlds,dungeons,maps,monsters);
            ImmutableArray<LocalDungeonDefinition> hope=[];
            if(quests is not null)
            {
                if(isClient110){try{hope=PrepareOperationHope(worlds,dungeons,maps,monsters,objectTypes);}catch(InvalidDataException){}}
                else hope=PrepareOperationHope(worlds,dungeons,maps,monsters,objectTypes);
            }
            var bakalRaid=isClient110?PrepareBakalRaid(worlds,dungeons,maps,monsters,objectTypes,scriptBudget)
                :ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
            var legionPreBakal=isClient110?PrepareLegionPreBakal(dungeons,maps,monsters,objectTypes,scriptBudget)
                :ImmutableDictionary<int,ImmutableDictionary<uint,LocalDungeonDefinition>>.Empty;
            var (advancedDungeons,gaeBolgF4Phase4,arbitratorVariants)=isClient110?PrepareAdvancedDungeons(dungeons,maps,monsters,objectTypes,scriptBudget)
                :(ImmutableDictionary<int,ImmutableDictionary<uint,LocalDungeonDefinition>>.Empty,(LocalDungeonDefinition?)null,ImmutableArray<LocalDungeonDefinition>.Empty);
            var client110NormalDungeons=isClient110?PrepareClient110NormalDungeons(dungeons,maps,monsters,farmingAics,objectTypes,scriptBudget)
                :ImmutableDictionary<int,ImmutableDictionary<uint,Client110NormalDungeon>>.Empty;
            var weeklyDungeons=isClient110?PrepareClient110WeeklyDungeons(dungeons,maps,monsters,objectTypes,scriptBudget)
                :ImmutableDictionary<int,ImmutableArray<LocalDungeonDefinition>>.Empty;
            var nightmareCloister=isClient110?PrepareNightmareCloister(dungeons,maps,monsters,objectTypes,scriptBudget)
                :ImmutableDictionary<uint,LocalDungeonDefinition>.Empty;
            HashSet<uint> legacy;
            if(!isClient110)
            {
                legacy=result.Keys.Concat(sky.Values.Select(row=>row.Dungeon.Id)).Concat(ordinary.Keys)
                    .Concat(advancement.Select(row=>row.Dungeon.Id)).Concat(FarmingIds).Concat(training.Keys)
                    .Concat(LocalStormLaneRules.NormalIds).Concat(Enumerable.Range(100000139,12).Select(id=>(uint)id))
                    .Concat(LocalRubyCurse.Ids).Concat(Enumerable.Range(100000640,11).Select(id=>(uint)id))
                    .Concat(LocalAbaddonRules.Ids)
                    .Concat(new uint[]{7123,5100,100000194,100000325,291100433,291100434,100000006,100000156,123,124,LocalWisdomRules.Dungeon,
                        WatcherDungeon,WatcherStoryDungeon,WatcherTerminalDungeon,LocalOperationHopeLayout.Dungeon}).ToHashSet();
            }
            else
            {
                legacy=result.Keys.Concat(sky.Values.Select(row=>row.Dungeon.Id)).Concat(ordinary.Keys)
                    .Concat(advancement.Select(row=>row.Dungeon.Id)).Concat(farming.Select(row=>row.Dungeon.Id)).Concat(training.Keys)
                    .Concat(wisdom.Select(d=>d.Id)).Concat(storm.Select(d=>d.Id)).Concat(ruby.Select(d=>d.Id)).Concat(abaddon.Select(d=>d.Id))
                    .Concat(watcher.Normal.Select(d=>d.Id)).Concat(watcher.Story is {} ws?[ws.Dungeon.Id]:[])
                    .Concat(hope.Select(d=>d.Id)).Concat(bakalRaid.Keys)
                    .Concat(legionPreBakal.Values.SelectMany(m=>m.Keys))
                    .Concat(advancedDungeons.Values.SelectMany(m=>m.Keys))
                    .Concat(nightmareCloister.Keys)
                    .Concat(client110NormalDungeons.Values.SelectMany(m=>m.Keys))
                    .Concat(new uint[]{120,121,123,124,100003298,100003299}).ToHashSet();
                legacy.RemoveWhere(Client110SharedQuestDungeon);
            }
            LocalMainlineDungeonCatalog? mainline=null;
            if(quests is not null)
            {
                if(isClient110)
                {
                    var existingQuestMazes=advancement.Where(row=>Client110SharedQuestDungeon(row.Dungeon.Id))
                        .Select(row=>(row.Dungeon.Id,row.Quest.Id))
                        .Concat(advancedDungeons.Values.SelectMany(gate=>gate.Values).Where(d=>Client110SharedQuestDungeon(d.Id))
                            .SelectMany(d=>d.QuestConnections.Select(q=>(d.Id,q)))).ToHashSet();
                    try{mainline=LocalMainlineDungeonCatalog.Prepare(resources,quests,legacy,existingQuestMazes);}
                    catch(InvalidDataException){}
                }
                else mainline=LocalMainlineDungeonCatalog.Prepare(resources,quests,legacy);
            }
            var cinematics=new LocalDungeonCinematicBindings(resources);
            foreach(uint id in result.Keys.ToArray())result[id]=result[id].Select(cinematics.Bind).ToImmutableArray();
            sky=sky.ToImmutableDictionary(pair=>pair.Key,pair=>pair.Value with {Dungeon=cinematics.Bind(pair.Value.Dungeon)});
            foreach(uint id in ordinary.Keys.ToArray())ordinary[id]=cinematics.Bind(ordinary[id]);
            advancement=advancement.Select(row=>row with {Dungeon=cinematics.Bind(row.Dungeon)}).ToImmutableArray();
            mainline=mainline?.BindCinematics(cinematics);
            farming=farming.Select(row=>row with {Dungeon=cinematics.Bind(row.Dungeon)}).ToImmutableArray();
            foreach(uint id in training.Keys.ToArray())training[id]=cinematics.Bind(training[id]);
            _snapshot=new(result.ToImmutable(),sky){PassOrdinary=ordinary.ToImmutable(),Mainline=mainline,Advancement=advancement,DailyTournament=dailyTournament,Farming=farming,
                Training=training.ToImmutable(),Wisdom=wisdom,Client110WisdomGate=client110WisdomGate,StormLane=storm,OperationHope=hope,Ruby=ruby,Abaddon=abaddon,Watcher=watcher.Normal,WatcherStory=watcher.Story,BakalRaid=bakalRaid,LegionPreBakal=legionPreBakal,AdvancedDungeons=advancedDungeons,NightmareCloister=nightmareCloister,GaeBolgF4Phase4=gaeBolgF4Phase4,ArbitratorVariants=arbitratorVariants,Client110NormalDungeons=client110NormalDungeons,WeeklyDungeons=weeklyDungeons};return _snapshot;
        }
    }
    internal static ImmutableArray<SelectorRow> ParseSkySelector(string text)=>ParseSkySelector(text,false);
    internal static ImmutableArray<SelectorRow> ParseSkySelector(string text,bool isClient110)
    {
        int maxText=isClient110?4*1024*1024:Budget;
        if(text.Length>maxText)throw new InvalidDataException("Sky worldmap exceeds its parser budget");
        // Extra maps have a separate selector owner; only the main world185 block qualifies this gate.
        var extra=Match(text,@"^\[extra map\]");string main=extra.Success?text[..extra.Index]:text;
        var blocks=Matches(main,@"^\[dungeon\]\s*(.*?)^\[/dungeon\]").ToArray();
        if(blocks.Length!=1||Matches(main,@"^\[dungeon\]").Count()!=1||Matches(main,@"^\[/dungeon\]").Count()!=1)
            throw new InvalidDataException("Sky worldmap requires one complete main dungeon block");
        return ParseSelectorBody(blocks[0].Groups[1].Value,isClient110);
    }
    internal static ImmutableArray<SelectorRow> ParseExtraMapSelectors(string text,bool isClient110=false)
    {
        var extra=Match(text,@"^\[extra map\]");
        if(!extra.Success)return [];
        var rows=ImmutableArray.CreateBuilder<SelectorRow>();
        foreach(var block in Matches(text[extra.Index..],@"^\[dungeon\]\s*(.*?)^\[/dungeon\]"))
        {
            if(string.IsNullOrWhiteSpace(block.Groups[1].Value))continue;
            try{rows.AddRange(ParseSelectorBody(block.Groups[1].Value,isClient110));}
            catch(InvalidDataException){/* Skip unrecognized extra-map sub-blocks. */}
        }
        return rows.ToImmutable();
    }
    private static ImmutableArray<SelectorRow> ParseSelectorBody(string body,bool isClient110)
    {
        int maxQuest=isClient110?40000:30000;
        var tokens=Regex.Matches(body,@"\G\s*(?<token>\[in progress\]|\[is clear quest\]|-?\d+)\s*",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(tokens.Count==0||tokens[^1].Index+tokens[^1].Length!=body.Length)
            throw new InvalidDataException("Sky worldmap contains unsupported selector syntax");
        if(isClient110&&tokens.All(m=>long.TryParse(m.Groups["token"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out long v)&&v>0&&v<=int.MaxValue))
            return tokens.Select(m=>new SelectorRow(uint.Parse(m.Groups["token"].Value,CultureInfo.InvariantCulture),-1,false)).ToImmutableArray();
        var rows=ImmutableArray.CreateBuilder<SelectorRow>();int at=0;
        long Integer()=>at<tokens.Count&&long.TryParse(tokens[at++].Groups["token"].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value)
            ?value:throw new InvalidDataException("Sky selector requires complete integer qualification rows");
        while(at<tokens.Count)
        {
            long dungeon=Integer();bool inProgress=at<tokens.Count&&tokens[at].Groups["token"].Value.Equals("[in progress]",StringComparison.OrdinalIgnoreCase);
            bool explicitClear=at<tokens.Count&&tokens[at].Groups["token"].Value.Equals("[is clear quest]",StringComparison.OrdinalIgnoreCase);
            if(inProgress||explicitClear)at++;
            long quest=Integer();
            if(dungeon is <=0 or >int.MaxValue||quest<-1||quest==0||quest>=maxQuest||(inProgress||explicitClear)&&quest==-1)
                throw new InvalidDataException("Sky selector dungeon or quest qualification is out of range");
            rows.Add(new((uint)dungeon,(int)quest,inProgress,explicitClear));
        }
        return rows.ToImmutable();
    }
    private static ImmutableDictionary<ushort,SkyBranch> BuildSky(string world,string dungeon,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,ILocalQuestCatalog quests)
    {
        var selectors=ParseSkySelector(world);
        var result=ImmutableDictionary.CreateBuilder<ushort,SkyBranch>();
        foreach(var (id,maze,start,boss,count,prerequisite) in new (ushort,int,uint,uint,int,ushort)[]
            {(3163,2,57879,57887,9,3162),(3164,3,57888,57894,7,3163)})
        {
            if(selectors.Count(row=>row.Dungeon==11&&row.InProgress&&row.Quest==id)!=1)
                throw new InvalidDataException("Sky world185 requires one exact in-progress qualification for quest"+id);
            var quest=quests.Get(id)??throw new InvalidDataException("Sky task has no prepared quest definition");
            if(quest.UnsupportedReason is not null||quest.Kind!=LocalQuestKind.ClearMap||quest.Subtype!=-1||quest.Grade!="epic"
                ||quest.MinimumLevel!=17||quest.Data.IsDefault||!quest.Data.SequenceEqual(new[]{checked((int)boss)})
                ||quest.DestinationDungeons.IsDefault||!quest.DestinationDungeons.SequenceEqual(new[]{11})
                ||quest.Required.IsDefault||quest.Required.Length!=1||quest.Required[0].IsDefault||!quest.Required[0].SequenceEqual(new[]{prerequisite})
                ||quest.Hash is not {Length:64}||!quest.Hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Sky task metadata differs from the confirmed quest maze");
            var definition=ParseDefinition(11,dungeon,readMap,knownMonster,maze)
                ??throw new InvalidDataException("Sky task maze is missing");
            if(definition.MinimumLevel!=17||definition.Start.MapId!=start||definition.Rooms.Length!=count
                ||!definition.QuestConnections.SetEquals(new[]{id})
                ||definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY).MapId!=boss
                ||!definition.Rooms.Select(room=>room.MapId).Order().SequenceEqual(Enumerable.Range((int)start,count).Select(map=>(uint)map)))
                throw new InvalidDataException("Sky task maze does not contain the complete confirmed start and objective rooms");
            result.Add(id,new(quest,definition));
        }
        return result.ToImmutable();
    }
    internal static LocalDungeonCatalog ParseSkyResources(string world,string dungeon,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,ILocalQuestCatalog quests,IEnumerable<LocalDungeonDefinition>? gran=null)
    {
        var catalog=new LocalDungeonCatalog(null!,quests);
        catalog._snapshot=new((gran??[]).GroupBy(row=>row.Id).ToImmutableDictionary(group=>group.Key,group=>group.ToImmutableArray()),
            BuildSky(world,dungeon,readMap,knownMonster,quests));
        return catalog;
    }
    private static (LocalDungeonDefinition Ordinary,ImmutableDictionary<ushort,SkyBranch> Quests) BuildPassDungeon(
        uint dungeonId,string world,string dungeon,Func<uint,string> readMap,Func<uint,bool> knownMonster,ILocalQuestCatalog quests)
    {
        if(ParseSkySelector(world).Count(row=>row.Dungeon==dungeonId&&!row.InProgress&&row.Quest==3167)!=1)
            throw new InvalidDataException("Sky entrance requires the completed quest3167 selector row");
        byte minimum=dungeonId==12?(byte)19:(byte)20;
        (ushort Id,int Maze,uint Start,uint Boss,int Count)[] expected=dungeonId switch
        {
            12=>[(0,0,58606,58613,8),(3168,3,57895,57901,7),(3169,4,57903,57911,9)],
            13=>[(0,0,58614,58630,9),(3170,2,57912,57918,7),(3171,3,57919,57926,8)],
            _=>throw new InvalidDataException("Unsupported pass-qualified Sky dungeon")
        };
        var branches=ImmutableDictionary.CreateBuilder<ushort,SkyBranch>();
        LocalDungeonDefinition? ordinary=null;
        foreach(var (id,maze,start,boss,count) in expected)
        {
            var definition=ParseDefinition(dungeonId,dungeon,readMap,knownMonster,maze)
                ??throw new InvalidDataException("Pass-qualified Sky maze is missing");
            var expectedMaps=dungeonId==13&&id==0?Enumerable.Range(58614,8).Select(map=>(uint)map).Append(58630U)
                :Enumerable.Range((int)start,count).Select(map=>(uint)map);
            if(definition.MinimumLevel!=minimum||definition.Start.MapId!=start||definition.Rooms.Length!=count
                ||!definition.QuestConnections.SetEquals(id==0?Array.Empty<ushort>():new[]{id})
                ||definition.Rooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY).MapId!=boss
                ||!definition.Rooms.Select(room=>room.MapId).Order().SequenceEqual(expectedMaps))
                throw new InvalidDataException("Pass-qualified Sky maze differs from its complete confirmed room graph");
            if(id==0){ordinary=definition;continue;}
            var quest=quests.Get(id)??throw new InvalidDataException("Sky task has no prepared definition");
            if(quest.UnsupportedReason is not null||quest.Kind!=LocalQuestKind.ClearMap||quest.Subtype!=-1||quest.Grade!="epic"
                ||quest.MinimumLevel!=minimum||quest.Data.IsDefault||!quest.Data.SequenceEqual(new[]{checked((int)boss)})
                ||quest.DestinationDungeons.IsDefault||!quest.DestinationDungeons.SequenceEqual(new[]{(int)dungeonId})
                ||quest.Required.IsDefault||quest.Required.Length!=1||quest.Required[0].IsDefault||!quest.Required[0].SequenceEqual(new[]{(ushort)(id-1)})
                ||quest.Hash is not {Length:64}||!quest.Hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Sky task metadata differs from its confirmed maze");
            branches.Add(id,new(quest,definition));
        }
        return (ordinary!,branches.ToImmutable());
    }
    internal static LocalDungeonCatalog ParsePuppetResources(string world,string dungeon,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,ILocalQuestCatalog quests)
        =>ParsePassResources(12,world,dungeon,readMap,knownMonster,quests);
    internal static LocalDungeonCatalog ParsePassResources(uint id,string world,string dungeon,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,ILocalQuestCatalog quests)
    {
        var prepared=BuildPassDungeon(id,world,dungeon,readMap,knownMonster,quests);
        return new(null!,quests){_snapshot=new(ImmutableDictionary<uint,ImmutableArray<LocalDungeonDefinition>>.Empty,prepared.Quests)
            {PassOrdinary=ImmutableDictionary<uint,LocalDungeonDefinition>.Empty.Add(id,prepared.Ordinary)}};
    }
    // Pure parser shares the production grammar with independent synthetic tests.
    public static LocalDungeonDefinition? ParseDefinition(uint id,string text,Func<uint,string> readMap,Func<uint,bool> knownMonster,int? mazeIndex=null,bool mainline=false,Func<uint,bool>? knownAic=null,Func<uint,string?>? objectTypes=null,bool optionalRank=false,bool isClient110=false)
    {
        var mazes=Regex.Split(text,@"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
        int maze=mazeIndex??Array.FindIndex(mazes,m=>!m.Contains("[quest connection]",StringComparison.OrdinalIgnoreCase));
        if(maze<0)return null;
        if(maze>=mazes.Length)throw new InvalidDataException("Requested maze is absent from the server resource");
        string selected=mazes[maze];
        return ParseMazeDefinition(id,text,selected,maze,readMap,knownMonster,mainline,knownAic,objectTypes,optionalRank:optionalRank,isClient110:isClient110);
    }
    // Raid layout grammar is explicit and separate from ordinary admission.
    // Siroco places one layout at the root without a maze-info marker. Preserve
    // the original text for source hashing; never prepend a synthetic marker.
    public static LocalDungeonDefinition ParseRaidDefinition(byte raidType,uint id,string text,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,Func<uint,bool>? knownAic=null,Func<uint,string?>? objectTypes=null)
        =>ParseRaidDefinition(raidType,id,text,readMap,knownMonster,LocalRaidMode.Normal,null,knownAic,objectTypes);
    public static LocalDungeonDefinition ParseRaidDefinition(byte raidType,uint id,string text,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,LocalRaidMode mode,LocalRaidRoomMapSelection? mapSelection,
        Func<uint,bool>? knownAic=null,Func<uint,string?>? objectTypes=null)
    {
        if(raidType is not (0 or 1 or 2 or 3 or 6 or 7)||text.Length>Budget)
            throw new InvalidDataException("Unsupported or oversized ordinary raid layout");
        if(Match(text,@"(?i)^\s*\[/?random boss map\]").Success)
            throw new InvalidDataException("Raid dynamic boss layout requires its explicit placement owner");
        if(mapSelection is not null)LocalRaidOzmaGuideMapSelection.Validate(raidType,id,mode,text,mapSelection);
        bool optionalRank=raidType is 0 or 1 or 2;
        LocalDungeonDefinition definition;
        if(mapSelection is not null)
            definition=ParseMazeDefinition(id,text,Regex.Split(text,@"(?im)^\[maze info\]\s*$")[1],0,
                readMap,knownMonster,true,knownAic,objectTypes,mapSelection:mapSelection,optionalRank:optionalRank);
        else if(Match(text,@"(?i)^\[maze info\]\s*$").Success)
            definition=ParseDefinition(id,text,readMap,knownMonster,mainline:true,knownAic:knownAic,objectTypes:objectTypes,optionalRank:optionalRank)
                ??throw new InvalidDataException("Raid ordinary maze is missing");
        else
        {
            if(raidType!=6)throw new InvalidDataException("Only Siroco supports the observed top-level raid layout");
            foreach(string tag in new[]{"size","greed","map specification","/map specification","start map","/start map","boss map","/boss map"})
                if(Matches(text,@"^\["+Regex.Escape(tag)+@"\]\s*$").Count()!=1)
                    throw new InvalidDataException("Raid top-level layout requires one complete declaration: "+tag);
            definition=ParseMazeDefinition(id,text,text,0,readMap,knownMonster,true,knownAic,objectTypes,optionalRank:optionalRank);
        }
        if(raidType==0&&id==220&&objectTypes?.Invoke(65671)=="[change action]")
        {
            // Heart_of_Anton.mob (65671) declares `[monster object type] [change action]` solely for HP-threshold form animations;
            // it is the sole killable terminal boss entity in Anton heart dungeon 220 rather than a non-combat map object.
            var updatedRooms=definition.Rooms.Select(room=>room.X==definition.BossX&&room.Y==definition.BossY
                ?room with
                {
                    Monsters=room.Monsters.Select(monster=>monster is {Code:65671,Type:3,Dummy:false}
                        ?monster with {BlocksRoom=true}:monster).ToImmutableArray()
                }:room).ToImmutableArray();
            var updatedStart=definition.Start.X==definition.BossX&&definition.Start.Y==definition.BossY
                ?updatedRooms.Single(room=>room.X==definition.BossX&&room.Y==definition.BossY):definition.Start;
            definition=definition with {Start=updatedStart,Rooms=updatedRooms};
        }
        LocalEvildomClearCondition? raidClear=null;
        if(raidType is 0 or 1 or 2)
        {
            var clearMatch=Match(text,@"(?ims)^\[clear condition\]\s*\[destroy object\]\s*(\d+)\s+(\d+)\s*\[/clear condition\]");
            if(clearMatch.Success)
                raidClear=new(true,checked((uint)Number(clearMatch.Groups[1].Value)),checked((ushort)Number(clearMatch.Groups[2].Value)));
        }
        if(raidType==7&&(mode==LocalRaidMode.Guide&&id==400001555
            ||mode==LocalRaidMode.Normal&&id is 100000610 or 100000611 or 100000612))
        {
            var hunt=Match(text,@"(?ims)^\[clear condition\]\s*\[hunt boss\]\s*(\d+)\s+(\d+)\s*\[/clear condition\]");
            if(!hunt.Success||Number(hunt.Groups[2].Value)!=1)
                throw new InvalidDataException("Ozma throne requires its single source-declared final boss");
            uint boss=checked((uint)Number(hunt.Groups[1].Value));
            var room=definition.Rooms.Single(r=>r.X==definition.BossX&&r.Y==definition.BossY);
            if(room.Monsters.Count(m=>m.Code==boss&&m.Type==3&&!m.Dummy)!=1)
                throw new InvalidDataException("Ozma throne hunt does not identify one real boss in its final room");
            raidClear=new(false,boss,1);
        }
        if(raidClear is {DestroyObject:true} obj)
        {
            if(obj.Count==0||definition.Rooms.Sum(room=>room.PassiveObjectCodes.Count(code=>code==obj.Code))<obj.Count)
                throw new InvalidDataException("Raid destroy-object layout lacks its declared passive object");
        }
        else if(!definition.Rooms.Any(room=>room.X==definition.BossX&&room.Y==definition.BossY
            &&room.Monsters.Any(monster=>monster.Type==3&&monster.BlocksRoom)))
            throw new InvalidDataException("Raid static layout requires a blocking terminal boss");
        return definition with {UsesOrdinaryRewards=false,UsesOrdinaryMonsterDrops=false,
            EntryFatigueCost=0,RoomFatigueCost=0,RaidClearCondition=raidClear};
    }
    private static LocalDungeonDefinition ParseMazeDefinition(uint id,string text,string selected,int maze,Func<uint,string> readMap,
        Func<uint,bool> knownMonster,bool mainline,Func<uint,bool>? knownAic,Func<uint,string?>? objectTypes,SirocoMazePlacement? raidPlacement=null,LocalRaidRoomMapSelection? mapSelection=null,bool optionalRank=false,bool isClient110=false)
    {
        var questConnections=QuestConnections(selected,mainline&&id==100000196&&maze==0,isClient110);
        ushort stoneRate=GrandineStoneRate(id,text,isClient110);
        long[] start=Numbers(Block(selected,"start map")),boss=Numbers(Block(selected,"boss map"));
        if((mainline?(start.Length<2||start.Length%2!=0||boss.Length<2||boss.Length%2!=0):(start.Length!=2||boss.Length!=2))
            ||id is 0 or >int.MaxValue)throw new InvalidDataException("Invalid ordinary maze identity");
        if(raidPlacement is {} placed)
        {
            if(!mainline||maze!=0||id!=placed.Dungeon||!SirocoRandomSource(id))
                throw new InvalidDataException("Typed raid placement cannot change an ordinary maze");
            start=[placed.Raw.RawA,placed.Raw.RawB];boss=[placed.Raw.RawC,placed.Raw.RawD];
        }
        // Explicit local deterministic placement policy: use the first listed start/boss pair.
        // Additional native random candidates are not additional simultaneous bosses.
        // A layered placement lists every alias after X/Y. Map/boss alternatives
        // retain the existing deterministic first-map policy.
        string? lostLandMaps=isClient110&&id==4000&&maze==0?Client110LostLandMaps(text,selected):null;
        string mapSpecBlock=lostLandMaps??NonEmptyBlock(selected,"map specification");
        var specs=Matches(mapSpecBlock,"`(map|boss|layered)`\\s+(\\d+)\\s+(\\d+)\\s+(\\d+(?:\\s+\\d+)*)")
            .SelectMany(m=>Numbers(m.Groups[4].Value).Take(m.Groups[1].Value=="layered"?int.MaxValue:1)
                .Select(map=>(Kind:m.Groups[1].Value,X:Number(m.Groups[2].Value),Y:Number(m.Groups[3].Value),Map:checked((uint)map)))).ToArray();
        var probBossCandidates=new List<(long X,long Y,uint Map,uint Weight)>();
        foreach(Match pm in Matches(mapSpecBlock,"`boss_selection_probability`\\s+(\\d+)\\s+(\\d+)\\s+(\\d+(?:\\s+\\d+)*)"))
        {
            long px=Number(pm.Groups[1].Value),py=Number(pm.Groups[2].Value);
            long[] pairs=Numbers(pm.Groups[3].Value);
            for(int pi=0;pi+1<pairs.Length;pi+=2)
            {
                uint candidateMap=checked((uint)pairs[pi]);
                uint weight=checked((uint)Math.Max(1,pairs[pi+1]));
                probBossCandidates.Add((px,py,candidateMap,weight));
            }
            if(pairs.Length>=2&&!specs.Any(row=>row.Kind!="layered"&&row.X==px&&row.Y==py))
                specs=[..specs,("boss",px,py,checked((uint)pairs[0]))];
        }
        if(mainline&&id==219&&maze==0&&start.Length>=2&&start[0]==0&&start[1]==1
            &&!specs.Any(row=>row.Kind!="layered"&&row.X==0&&row.Y==1))
        {
            // Native blackvolcano.dgn (219) omits `(0,1) -> 19206` in [map specification]
            // even though `[start map] 0 1` and `19206(6,0)s.map` exist.
            try{_=readMap(19206);specs=[("map",0L,1L,19206U),..specs];}
            catch(InvalidDataException){}
        }
        var groups=specs.Where(row=>row.Kind!="layered").GroupBy(row=>(row.X,row.Y)).ToArray();
        if(groups.Length is 0 or >256)throw new InvalidDataException("Dungeon room count exceeds capacity");
        if(specs.Any(row=>row.Kind=="layered"&&!groups.Any(g=>g.Key==(row.X,row.Y))))
            throw new InvalidDataException("Layered map has no materialized room");
        long[] size=Numbers(isClient110?LastSectionInMaze(selected,"size"):Section(selected,"size"));
        string grid=Regex.Replace(isClient110?LastSectionInMaze(selected,"greed"):Section(selected,"greed"),@"[\s`,]","");
        if(size.Length<2||size[0]<=0||size[1]<=0||size[0]*size[1]>65536)throw new InvalidDataException("Invalid ordinary maze size");
        int width=checked((int)size[0]),height=checked((int)size[1]);
        if(isClient110&&grid.Length>0&&grid.Length<width*height*2&&grid.Length%(width*2)==0)
            grid=grid.PadRight(width*height*2,'A');
        int stride=grid.Length==width*height*2?2:1;
        if(grid.Length!=width*height*stride)throw new InvalidDataException("Invalid ordinary maze gates");
        int basis=checked((int)Scalar(text,"basis level",1));decimal multiplier=DecimalScalar(text,"experience increasing point",1);
        // Native [difficulty level] declares which of the five difficulty slots
        // this dungeon exposes (1=enabled). Ordinary free entry uses these flags.
        var difficultyFlags=Numbers(Section(text,"difficulty level",optional:true));
        if(difficultyFlags.Length!=0&&(difficultyFlags.Length!=5||difficultyFlags.Any(value=>value is not (0 or 1))))
            throw new InvalidDataException("Dungeon difficulty flags require five native entries");
        var selectableDifficulties=difficultyFlags.Length==0?ImmutableArray<byte>.Empty
            :Enumerable.Range(0,5).Where(index=>difficultyFlags[index]==1).Select(index=>(byte)index).ToImmutableArray();
        if(multiplier<0)throw new InvalidDataException("Negative dungeon experience multiplier");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        if(raidPlacement is not null)hash.AppendData(raidPlacement.IdentityBytes);
        if(mapSelection is not null)hash.AppendData(Encoding.UTF8.GetBytes(mapSelection.Identity));
        int selectedCells=0;
        var lostLandTables=id==4000&&isClient110?ParseLostLandItemTables(text):[];
        var nativeMaterialTables=isClient110&&id!=4000&&!Match(text,@"^\[disable drop item\]").Success
            ?NativeSpecialMaterialTables(text,selected):[];
        var rooms=ImmutableArray.CreateBuilder<LocalDungeonRoom>();
        foreach(var group in groups)
        {
            var firstSpec=group.First();var specification=firstSpec;
            if(group.Key.X==boss[0]&&group.Key.Y==boss[1])
            {var bosses=group.Where(row=>row.Kind=="boss").ToArray();if(bosses.Length>0)specification=bosses[^1];}
            bool selectedCell=mapSelection is not null&&group.Key==(mapSelection.X,mapSelection.Y);
            if(selectedCell)
            {
                if(!group.Select(row=>row.Map).SequenceEqual(mapSelection!.Candidates))
                    throw new InvalidDataException("Guide map candidate set differs from its source-bound selection");
                specification=group.Single(row=>row.Map==mapSelection!.Selected);selectedCells++;
            }
            uint map=specification.Map;string mapText=readMap(map);
            if(selectedCell&&LocalRaidOzmaGuideMapSelection.Hash(mapText)!=mapSelection!.MapTextSha256)
                throw new InvalidDataException("Guide selected map text changed after source preparation");
            hash.AppendData(BitConverter.GetBytes(map));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(mapText)));
            var actors=ImmutableArray.CreateBuilder<LocalDungeonMonster>();long[] teams=Numbers(Section(mapText,"monster team",optional:true));
            string monsterBody=Block(mapText,"monster",optional:true);
            string numericRow="(\\d+)\\s+(\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(\\d+)\\s+(\\d+)\\s+";
            // Map-owned modifiers precede rank and do not change the network category.
            // Only the zero-effect champion form is implemented; unknown effects fail closed.
            string baseRank=isClient110?"normal|boss|named":"normal|boss";
            string rankSpec=optionalRank?$@"(?:`(?<rank>\[(?:{baseRank})\])`|`(?<rank>\[(?:champion|super champion)\])`\s+0(?=\s|\z))?"
                :$@"(?:`(?<rank>\[(?:{baseRank})\])`|`(?<rank>\[(?:champion|super champion)\])`\s+0(?=\s|\z))";
            // 110CN adds the [cinematic] modifier before [dummy]/[displayhuntdummy]/rank on story/ordinary maps.
            string nativeTail=@"`\[fixed\]`\s+(?:`\[NPC\]`\s+(?<npc>\d+)\s+)?(?<cinematic>`\[cinematic\]`\s+)?(?<dummy>`\[dummy\]`\s+)?(?<displaydummy>`\[displayhuntdummy\]`\s+)?"
                +rankSpec+@"\s*";
            string nonMainlineTail=@"`([^`]+)`\s+(?<cinematic>`\[cinematic\]`\s+)?(?:(?<dummy>`\[dummy\]`)|(?<displaydummy>`\[displayhuntdummy\]`))?\s*`(?<rank>[^`]+)`(?:\s+`(?<extra>[^`]+)`)?";
            var monsterRows=Matches(monsterBody,mainline?@"\G\s*"+numericRow+nativeTail
                :numericRow+nonMainlineTail).ToArray();
            if(mainline&&!string.IsNullOrWhiteSpace(monsterBody[(monsterRows.Length==0?0:monsterRows[^1].Index+monsterRows[^1].Length)..]))
                throw new InvalidDataException("Mainline monster placement has unsupported conditional syntax");
            var cinematicActorFlags=isClient110?new List<bool>(monsterRows.Length):null;
            foreach(Match row in monsterRows)
            {
                if(mainline&&row.Groups["npc"].Success&&!int.TryParse(row.Groups["npc"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out _))
                    throw new InvalidDataException("Map monster NPC reference exceeds native integer width");
                uint code=checked((uint)Number(row.Groups[1].Value));
                if(!knownMonster(code))throw new InvalidDataException("Dungeon actor code is not in the server monster index");
                long level=Number(row.Groups[3].Value)+(Number(row.Groups[2].Value)==0?0:basis);
                string tag=mainline?(row.Groups["rank"].Success?row.Groups["rank"].Value.Trim('[',']'):"normal"):row.Groups["rank"].Value.Trim('[',']');
                bool dummy=row.Groups["dummy"].Success||row.Groups["displaydummy"].Success;
                // displayhuntdummy 是原生显示用锚点（Boss 血条/登场展示），客户端从不击杀它；
                // 若按阻塞行计算，Boss 房永远清不掉（100000623 map100002318 的 75099，
                // 110CN 剧情重制后全主线含 id<100000000 亦大量使用 75099/Boss displayhuntdummy）。
                bool displayDummy=row.Groups["displaydummy"].Success;
                if(!mainline)
                {
                    if(dummy)
                    {
                        if(tag is not ("normal" or "boss" or "champion" or "super champion"))
                            throw new InvalidDataException("Dummy monster lacks its native classification tail");
                        if(row.Groups["extra"].Success)
                            throw new InvalidDataException("Monster has an unsupported trailing classification");
                    }
                    else if(tag is "dummy" or "displayhuntdummy")
                        throw new InvalidDataException("Dummy monster lacks its native classification tail");
                    else if(row.Groups["extra"].Success)
                        throw new InvalidDataException("Monster has an unsupported trailing classification");
                }
                byte type=tag switch {"boss"=>3,"champion" or "named"=>1,"super champion"=>2,_=>0};
                // A monster template that declares [monster object type] is a map object
                // (for example the [ridable object] AT-5T walker). It is never killed, so it
                // must not be required by the room's blocking clear contract.
                bool blocks=!(displayDummy&&(isClient110||id>=100000000))&&objectTypes?.Invoke(code) is null&&(actors.Count>=teams.Length||teams[actors.Count]!=0);
                actors.Add(new(code,Width(level<=0?basis:level),type,blocks){Dummy=dummy});
                cinematicActorFlags?.Add(row.Groups["cinematic"].Success);
            }
            // 110CN 剧情重制混合房（既有真实战斗怪又有 [cinematic] 演出演员，如 57979 赛丽亚/63821、
            // 57926 画面外石巨人操控师）中，演出演员仍下发给客户端播放剧情，但不应阻塞清房结算。
            // 纯 [cinematic] 房间（无普通非剧情阻塞怪）保留原阻塞判定。
            if(cinematicActorFlags is not null&&id!=LocalAventusStory.Dungeon&&actors.Count==cinematicActorFlags.Count)
            {
                bool hasRealBlocker=false;
                for(int i=0;i<actors.Count;i++)
                    if(!cinematicActorFlags[i]&&actors[i].BlocksRoom){hasRealBlocker=true;break;}
                if(hasRealBlocker)
                    for(int i=0;i<actors.Count;i++)
                        if(cinematicActorFlags[i]&&actors[i].BlocksRoom)
                            actors[i]=actors[i] with {BlocksRoom=false};
            }
            // 110CN 盖波加多部件战（主线《巨人的对决》100003134 map100007236、机械七战神 1 阶段 400001561 map400004251）：
            // 407003400(盖波加身体) 与 407003401(核心)/407003402(左臂)/407003403(右臂) 为原生 [multipart] 同体多部件，
            // 客户端击杀后仅上报主体 407003400 的死亡回执，其余附属部件保留下发供渲染交互，但不阻塞清房。
            if(isClient110&&actors.Any(actor=>actor.Code==407003400u&&actor.BlocksRoom))
                for(int i=0;i<actors.Count;i++)
                    if(actors[i].Code is 407003401u or 407003402u or 407003403u&&actors[i].BlocksRoom)
                        actors[i]=actors[i] with {BlocksRoom=false};
            // 110CN 机械七战神 2 阶段（400001392 map400004387）GB-2 伊甸泰特战：
            // 407003281(记忆)/407003282(神像)/407003283(叹息)/407003284(钢铁)/407003285(破灭之形象) 刷在地图边界外，
            // 仅作机制分身，客户端击杀本体 407003280 即判定清房开门且不上报分身死亡；保留下发供渲染交互，但不阻塞清房。
            if(isClient110&&actors.Any(actor=>actor.Code==407003280u&&actor.BlocksRoom))
                for(int i=0;i<actors.Count;i++)
                    if(actors[i].Code is >=407003281u and <=407003285u&&actors[i].BlocksRoom)
                        actors[i]=actors[i] with {BlocksRoom=false};
            // 中央竞技场(9610/9611) Boss 房的结尾电影 dummy 占位（63821）不参与阻塞：
            // 真 Boss 死亡后客户端播结尾电影、在电影里销毁它，若仍算阻塞则房间永远
            // 清不掉、早到的 C117 无法确认，结算卡死。房间仍保留该生成行（收据/展示
            // 需要），只是不再要求它死亡。
            if(id is 9610 or 9611&&maze==0&&map==(id==9610?655507U:655571U))
                for(int i=0;i<actors.Count;i++)
                    if(actors[i] is {Type:3,Dummy:true,BlocksRoom:true})
                        actors[i]=actors[i] with {BlocksRoom=false};
            if(id==100002476&&maze==0&&map==100003288)
                actors[0]=actors[0] with {BlocksRoom=false};
            // 110CN 机械七战神剧情房 (100003134 / Map 100007236, [all skill level zero] + [event monster position])：
            // 4 只剧情演出怪不会上报死亡，置为非阻塞避免 C45 切房被拦。
            if(id==100003134&&maze==0&&map==100007236)
                for(int i=0;i<actors.Count;i++)
                    actors[i]=actors[i] with {BlocksRoom=false};
            // 110CN 索利达里斯 (100003318 / Map 100009727 起点房)：
            // 109015819 (Dummy.mob 庭院助手) 无受击与死亡逻辑，纯脚本占位假人，不可阻塞清房。
            if(id==100003318u&&maze==0&&map==100009727u)
                for(int i=0;i<actors.Count;i++)
                    if(actors[i].Code==109015819u&&actors[i].BlocksRoom)
                        actors[i]=actors[i] with {BlocksRoom=false};
            // 疑惑之村的普通入口和任务 3352 第二间房共用电梯召唤器 1112。
            if(isClient110&&id==53&&map is 16408 or 76384)
            {
                // 仅 76384 有屏幕外的布景哥布林，保留它的出生槽。
                if(map==76384)
                    for(int i=0;i<actors.Count;i++)
                        if(actors[i].Code==1u)actors[i]=actors[i] with {BlocksRoom=false};
                string summon=Block(mapText,"special passive object",optional:true);
                if(!actors.Any(m=>m.Code==56716)&&knownMonster(56716)
                    &&Match(summon,@"\A1112\s+200\s+197\s+0\s+1\s+`\[monster\]`\s+56716\s+49\s+5\s+5\s+-1\s*\z").Success
                    &&Numbers(Block(mapText,"passive object",optional:true)) is [1111,_,_,_,1113,_,_,_,..])
                {
                    // 首个特殊对象 1112 在三波小怪死亡后释放这个 actor。
                    actors.Add(new LocalDungeonMonster(56716,49,0){SpecialPassiveObjectIndex=0});
                    hash.AppendData("SuspiciousVillageElevator/v2"u8);
                }
            }
            var companions=mainline?MainlineCompanions(mapText,basis,actors,knownAic,isClient110):SkyCompanions(id,maze,map,mapText,basis);
            if(raidPlacement is {} placedBoss&&group.Key.X==placedBoss.Raw.RawC&&group.Key.Y==placedBoss.Raw.RawD)
            {
                if(actors.Any(actor=>actor.Code==placedBoss.Monster)||!knownMonster(placedBoss.Monster)
                    ||objectTypes is null||objectTypes(placedBoss.Monster) is not null)
                    throw new InvalidDataException("Local declared boss is duplicated, unknown or a map-object template");
                // Named local append policy preserves every existing static actor.
                // The caller returns explicit existing/final Type3 counts.
                actors.Add(new(placedBoss.Monster,Width(basis),3,true));
            }
            if(actors.Count+companions.Length>byte.MaxValue||maze>byte.MaxValue)throw new InvalidDataException("Dungeon projection exceeds native width");
            int x=checked((int)group.Key.X),y=checked((int)group.Key.Y);
            if(x>=width||y>=height)throw new InvalidDataException("Room leaves the ordinary maze grid");
            int at=(y*width+x)*stride;char gate=grid[at];
            if(gate is <'A' or >'P'||stride==2&&grid[at+1]!=gate)throw new InvalidDataException("Unsupported ordinary maze gate shape");
            var aliases=specs.Where(row=>row.Kind=="layered"&&row.X==x&&row.Y==y).Select(row=>row.Map).ToImmutableHashSet();
            LocalDungeonRoom? cinematic=null,cinematicInterlude=null;
            if(mainline&&id==100000196&&maze==0&&map==100000487&&x==1&&y==0)
            {
                if(!aliases.SetEquals([100000488]))throw new InvalidDataException("Storm introduction battle layer differs from its native map");
                string layerText=readMap(100000488);
                if(!Regex.IsMatch(Block(layerText,"monster"),@"\A\s*(?:1088\s+1\s+0\s+-?\d+\s+-?\d+\s+-?\d+\s+1\s+1\s+`\[fixed\]`\s+`\[normal\]`\s*){5}\z")
                    ||!string.IsNullOrWhiteSpace(Block(layerText,"ai character",optional:true))
                    ||Numbers(Section(layerText,"monster team",optional:true)).Length!=0)
                    throw new InvalidDataException("Storm introduction layer requires its five ordinary native monsters");
                hash.AppendData(BitConverter.GetBytes(100000488U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000488,ParseCombatLayerActors(layerText,knownMonster,objectTypes,basis),(byte)(gate-'A'))
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100000488);
            }
            if(mainline&&id==100000197&&maze==0&&map==100000485&&x==2&&y==0)
            {
                if(!aliases.SetEquals([100000656])||actors.Count!=1||actors[0] is not {Code:109011083,Level:135,Type:0,Dummy:false})
                    throw new InvalidDataException("Wisdom story battle declaration changed");
                string layerText=readMap(100000656);
                if(!knownMonster(107002770)||!Regex.IsMatch(Block(layerText,"monster"),@"\A\s*107002770\s+1\s+0\s+-?\d+\s+-?\d+\s+-?\d+\s+1\s+1\s+`\[fixed\]`\s+`\[dummy\]`\s+`\[boss\]`\s*\z")
                    ||!string.IsNullOrWhiteSpace(Block(layerText,"ai character",optional:true)))
                    throw new InvalidDataException("Wisdom story layer terminal declaration changed");
                hash.AppendData(BitConverter.GetBytes(100000656U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000656,[new(107002770,135,3){Dummy=true}],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100000656);
            }
            if(mainline&&id==239&&maze==2&&map==70168&&x==5&&y==0
                &&(!isClient110||(aliases.SetEquals([70171])&&actors.Count==1&&actors[0] is {Code:70150,Type:3,Dummy:true,BlocksRoom:true,AiScriptIndex:null})))
            {
                if(!aliases.SetEquals([70171])||actors.Count!=1
                    ||actors[0] is not {Code:70150,Type:3,Dummy:true,BlocksRoom:true,AiScriptIndex:null})
                    throw new InvalidDataException("Noire cinematic base actor declaration changed");
                string layerText=readMap(70171);
                if(Regex.Matches(layerText,@"(?m)^\[/?monster\]\s*$").Count!=2
                    ||!Regex.IsMatch(Block(layerText,"monster"),@"\A\s*70150\s+1\s+0\s+-?\d+\s+-?\d+\s+-?\d+\s+1\s+1\s+`\[fixed\]`\s+`\[boss\]`\s*\z"))
                    throw new InvalidDataException("Noire layer must contain its shared Direzie actor");
                var layerActors=ImmutableArray.CreateBuilder<LocalDungeonMonster>();
                var layerCompanions=MainlineCompanions(layerText,basis,layerActors,knownAic,isClient110);
                if(layerActors.Count!=0||layerCompanions.Length!=1||layerCompanions[0].Code!=6517)
                    throw new InvalidDataException("Noire layer companion declaration changed");
                hash.AppendData(BitConverter.GetBytes(70171U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),70171,[actors[0] with {Dummy=false}],0)
                    {Companions=layerCompanions.Select(c=>c with {CreditsPlayerKills=false}).ToImmutableArray(),
                        PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
            }
            if(id==100000194&&maze==0&&map==100000355&&x==1&&y==0)
            {
                if(!aliases.SetEquals([100000442])||actors.Count!=1
                    ||actors[0] is not {Code:107009972,Level:100,Type:3,Dummy:true,BlocksRoom:true})
                    throw new InvalidDataException("Awakening layer terminal declaration changed");
                string layerText=readMap(100000442);
                if(Regex.Matches(layerText,@"(?m)^\[/?monster\]\s*$").Count!=2
                    ||!Regex.IsMatch(Block(layerText,"monster"),@"\A\s*107009972\s+1\s+0\s+-?\d+\s+-?\d+\s+-?\d+\s+1\s+1\s+`\[fixed\]`\s+`\[dummy\]`\s+`\[boss\]`\s*\z")
                    ||!string.IsNullOrWhiteSpace(Block(layerText,"ai character",optional:true)))
                    throw new InvalidDataException("Awakening layer must contain only the shared script terminal");
                hash.AppendData(BitConverter.GetBytes(100000442U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000442,[actors[0]],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
            }
            // Matched White Night quest3204: CHANGE MAP enters53501 then returns
            // to the cached53480. Other layered combat/script rules remain unsupported.
            if(mainline&&id==24&&maze==2&&map==53480)
            {
                if(!aliases.SetEquals(new uint[]{53501}))throw new InvalidDataException("White Night cinematic layer declaration changed");
                string layerText=readMap(53501);
                hash.AppendData(BitConverter.GetBytes(53501U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                var layerActors=ImmutableArray.CreateBuilder<LocalDungeonMonster>();
                var layerCompanions=MainlineCompanions(layerText,basis,layerActors,knownAic,isClient110);
                if(!string.IsNullOrWhiteSpace(Block(layerText,"monster",optional:true))||layerActors.Count!=0
                    ||!layerCompanions.Select(c=>c.Code).SequenceEqual(new uint[]{55423,2010}))
                    throw new InvalidDataException("White Night cinematic must contain only its two friendly APCs");
                cinematic=new(Width(x),Width(y),53501,[],0)
                    {Companions=layerCompanions.Select(c=>c with {CreditsPlayerKills=false}).ToImmutableArray(),
                        PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(53501); // Cinematic loading is not a combat clear fact.
            }
            // 疑惑之村(53) room(1,2)：基座76383无怪且无出口，客户端进房后按原生流程
            // MOVE_MAP mode1 切到剧情电影617的舞台层76384；不给 CinematicLayer 就会
            // 拒绝切层，把人锁死在无门基座场景。
            if(mainline&&id==53&&maze==2&&map==76383&&x==1&&y==2)
            {
                if(!aliases.SetEquals(new uint[]{76384}))throw new InvalidDataException("Suspicious Village cinematic layer declaration changed");
                string layerText=readMap(76384);
                hash.AppendData(BitConverter.GetBytes(76384U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                // 舞台层只承载电影617的布景：地图内固定哥布林属场景道具，不当战斗怪下发。
                cinematic=new(Width(x),Width(y),76384,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(76384); // Cinematic loading is not a combat clear fact.
            }
            // 第一次觉醒剧情副本(7123)：房间(3,0)的 layered 层统一是 53663，其 ACT 延迟
            // 5 秒后 MOVE MAP 到(3,1)。不配置 CinematicLayer 就拒绝切层，剧情电影与过场
            // 移动全部卡死（实测 2026-10-27 痛苦之村列瑟芬任务3409）。
            // 注意：(1,0)/map57792 那间由 FirstAwakeningTransfer 统一处理（它会校验
            // 该房间传入时不得已有 CinematicLayer），这里只管 map57792 以外的房间。
            if(id==7123&&(x,y)==(3,0)&&map!=57792&&aliases.Count==1)
            {
                uint layerMap=aliases.Single();
                if(layerMap!=53663)
                    throw new InvalidDataException("First awakening transition layer declaration changed");
                string layerText=readMap(layerMap);
                hash.AppendData(BitConverter.GetBytes(layerMap));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                // 剧情/过场层只承载电影布景与脚本，层地图里的怪物/AI 不采信。
                cinematic=new(Width(x),Width(y),layerMap,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(layerMap); // Cinematic loading is not a combat clear fact.
            }
            // 遗忘之森(7157)：基座 70192 有 4 只 Type0 脚本怪，剧情层 70350 只有一个清场
            // 条件被动对象 69292。客户端不会为这间房发普通 Boss 的 C117，需要服务端
            // 按整间脚本场判定通关。
            if(id==7157&&maze==0&&map==70192&&x==6&&y==0)
            {
                if(!QuestConnections(selected).SetEquals([3449])||!aliases.SetEquals([70350])
                    ||!Numbers(Block(selected,"clear condition")).SequenceEqual(new long[]{69292,1})
                    ||!actors.Select(actor=>actor.Code).SequenceEqual(new uint[]{61251,61254,61253,61252})
                    ||actors.Any(actor=>actor is not {Type:0,Dummy:false,BlocksRoom:true,AiScriptIndex:null}))
                    throw new InvalidDataException("Forgotten Forest terminal declaration changed");
                string layerText=readMap(70350);
                if(!string.IsNullOrWhiteSpace(Block(layerText,"monster",optional:true))
                    ||PassiveObjects(layerText,allowZero:true).Count(code=>code==69292)!=1)
                    throw new InvalidDataException("Forgotten Forest terminal layer declaration changed");
                hash.AppendData(BitConverter.GetBytes(70350U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(6,0,70350,[],0){PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(70350);
            }
            // 能源熔炉(193) maze3 Boss 房(3,1) map70484：钢铁意志-耐梅盖特(70201)死亡后，
            // 客户端按原生流程 MOVE_MAP mode1 切到剧情舞台层70487播放电影2710
            // （quest3858「破坏钢铁意志」[look cinematic]，电影2710 的 [MAP] 即70487）。
            // 不配置 CinematicLayer 就会拒绝切层：电影不播、任务永远差1（I-0122）。
            if(mainline&&id==193&&maze==3&&map==70484&&(x,y)==(3,1))
            {
                if(!QuestConnections(selected).SetEquals([3858])||!aliases.SetEquals([70487])
                    ||actors.Count!=1||actors[0] is not {Code:70201,Type:3,Dummy:false,BlocksRoom:true,AiScriptIndex:null}
                    ||companions.Length!=1||companions[0].Code!=56501)
                    throw new InvalidDataException("Brazier of Salamander cinematic layer declaration changed");
                string layerText=readMap(70487);
                if(!string.IsNullOrWhiteSpace(Block(layerText,"monster",optional:true))
                    ||!PassiveObjects(layerText,allowZero:true).Contains(69292))
                    throw new InvalidDataException("Brazier of Salamander cinematic layer changed");
                hash.AppendData(BitConverter.GetBytes(70487U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                // 舞台层只承载电影2710的布景（基础房AI角色在层内由客户端脚本摆放）。
                cinematic=new(Width(x),Width(y),70487,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:true),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(70487);
            }
            // 中央竞技场(9609) quest6302：起始房(1,0) map655500 的 layered 层 655501 是
            // 开场剧情舞台（ACT 里的开场演出）。不配置 CinematicLayer 客户端切层会被
            // 拒绝「No new qualified cinematic layer transition」，剧情不播、无法继续。
            if(id==9609&&maze==0&&map==655500&&(x,y)==(1,0)&&aliases.Contains(655501U))
            {
                string layerText=readMap(655501);
                hash.AppendData(BitConverter.GetBytes(655501U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                // 舞台层只承载开场演出的布景与电影演员，层地图里的战斗怪不采信。
                cinematic=new(Width(x),Width(y),655501,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(655501);
            }
            // 中央竞技场后续副本：Boss 死亡后客户端切到结尾电影舞台层播放结算电影
            // （9610 (1,0) map655507 → 655508；9611 (2,0) map655571 → 655572）。
            // 不配置 CinematicLayer 会被拒「No new qualified cinematic layer transition」，
            // 结尾电影不播、Boss 房的 dummy 占位也不清理，导致不结算。
            uint arenaLayerMap=0;
            if(id==9610&&maze==0&&map==655507&&(x,y)==(1,0)&&aliases.SetEquals(new uint[]{655508U}))arenaLayerMap=655508;
            else if(id==9611&&maze==0&&map==655571&&(x,y)==(2,0)&&aliases.SetEquals(new uint[]{655572U}))arenaLayerMap=655572;
            if(arenaLayerMap!=0)
            {
                string layerText=readMap(arenaLayerMap);
                hash.AppendData(BitConverter.GetBytes(arenaLayerMap));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),arenaLayerMap,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(arenaLayerMap);
            }
            // 先遣队入口在电影后进入同格的四怪战斗层，必须保留怪物和普通出口。
            if(id==100000326&&maze==0&&map==100001120&&(x,y)==(0,1))
            {
                if(!QuestConnections(selected).SetEquals([12303])||!aliases.SetEquals([100001121]))
                    throw new InvalidDataException("Sky tower opening layer declaration changed");
                string layerText=readMap(100001121);
                hash.AppendData(BitConverter.GetBytes(100001121U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(0,1,100001121,ParseCombatLayerActors(layerText,knownMonster,objectTypes,basis,unconditional:true),(byte)(gate-'A'))
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                var opening=new LocalDungeonRoom(0,1,map,actors.ToImmutable(),(byte)(gate-'A')){CinematicLayer=cinematic,Companions=companions};
                var proof=new LocalDungeonDefinition(id,Width(basis),0,0,0,opening){QuestConnections=QuestConnections(selected)};
                if(!LocalSkyTowerOpeningStory.Layer(proof,opening))throw new InvalidDataException("Sky tower opening battle spawns changed");
                aliases=aliases.Remove(100001121);
            }
            // 魔枪士12320：电影13929清除基座演员后，100001310仍需实际战斗。
            if(id==100000336&&maze==5&&map==100001309&&(x,y)==(2,0))
            {
                if(!QuestConnections(selected).SetEquals([12320])||!aliases.SetEquals([100001310]))
                    throw new InvalidDataException("Sky tower finale layer declaration changed");
                string layerText=readMap(100001310);
                hash.AppendData(BitConverter.GetBytes(100001310U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(2,0,100001310,ParseCombatLayerActors(layerText,knownMonster,objectTypes,basis,unconditional:true),(byte)(gate-'A'))
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                var finale=new LocalDungeonRoom(2,0,map,actors.ToImmutable(),(byte)(gate-'A')){CinematicLayer=cinematic,Companions=companions};
                var proof=new LocalDungeonDefinition(id,Width(basis),5,2,0,finale){QuestConnections=QuestConnections(selected)};
                if(!LocalSkyTowerFinaleStory.Layer(proof,finale))throw new InvalidDataException("Sky tower finale battle spawns changed");
                aliases=aliases.Remove(100001310);
            }
            // 天空之城下层(100000326) maze4/maze5 Boss 房：boss 地图带 layered 舞台
            // 100001168 / 100001178（Boss 登场/死亡过场）。不配置 CinematicLayer 时
            // 客户端过场被拒、Boss 无法击杀、房间不开门（任务 无之轨迹）。
            if(id==100000326&&map==100001167&&(x,y)==(0,0)&&aliases.Contains(100001168U))
            {
                string layerText=readMap(100001168);
                hash.AppendData(BitConverter.GetBytes(100001168U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100001168,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100001168);
            }
            if(id==100000326&&map==100001177&&((x,y)==(2,0)||isClient110&&(x,y)==(3,0))&&aliases.Contains(100001178U))
            {
                string layerText=readMap(100001178);
                hash.AppendData(BitConverter.GetBytes(100001178U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100001178,ParseCombatLayerActors(layerText,knownMonster,objectTypes,basis),0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100001178);
            }
            // 100000xxx 新副本的剧情/Boss收尾舞台层统一按地图 [map specification] 的
            // `layered` 行自动配置为过场层（Boss 已在本房正常死亡，层内只播电影）。
            // 特例 100000326 颠倒的世界已在上方按战斗层单独配置。
            if(isClient110&&id==100000006&&maze==5&&map==100008522&&(x,y)==(0,0)
                &&questConnections.SetEquals([21084])&&aliases.SetEquals([100008528U,100008529U]))
            {
                LocalDungeonRoom ReadScene(uint scene)
                {
                    string layerText=readMap(scene);
                    hash.AppendData(BitConverter.GetBytes(scene));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                    var sceneActors=TryParseCombatLayerActors(layerText,knownMonster,objectTypes,basis);
                    if(scene==100008529)sceneActors=OculusTerminalActors(sceneActors,2);
                    return new(0,0,scene,sceneActors,0)
                        {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                }
                cinematicInterlude=ReadScene(100008528);
                cinematic=ReadScene(100008529);
                aliases=aliases.Remove(cinematicInterlude.MapId).Remove(cinematic.MapId);
            }
            if(isClient110&&id==100000006&&maze==7&&map==100008567&&(x,y)==(2,2)
                &&questConnections.SetEquals([21087])&&aliases.SetEquals([100000295U,100008568U]))
            {
                const uint terminalMap=100008568;
                string layerText=readMap(terminalMap);
                hash.AppendData(BitConverter.GetBytes(terminalMap));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                var terminalActors=OculusTerminalActors(TryParseCombatLayerActors(layerText,knownMonster,objectTypes,basis),3);
                cinematic=new(2,2,terminalMap,terminalActors,0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(terminalMap);
            }
            if(isClient110&&id==291100434&&maze==3&&map==100008537&&(x,y)==(6,1)
                &&questConnections.SetEquals([21086])&&aliases.SetEquals([100008538U]))
            {
                const uint terminalMap=100008538;
                string layerText=readMap(terminalMap);
                hash.AppendData(BitConverter.GetBytes(terminalMap));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                var terminalActors=OculusTerminalActors(TryParseCombatLayerActors(layerText,knownMonster,objectTypes,basis),1);
                cinematic=new(6,1,terminalMap,terminalActors,0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(terminalMap);
            }
            if(id==400000186&&maze==0&&map==400000709&&(x,y)==(6,1))
            {
                if(actors.Count!=0||!aliases.SetEquals(new uint[]{400000708}))
                    throw new InvalidDataException("Weiyang introduction base cinematic scene changed");
                string layerText=readMap(400000708);
                hash.AppendData(BitConverter.GetBytes(400000708U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                var layerActors=ParseCombatLayerActors(layerText,knownMonster,objectTypes,basis);
                if(layerActors.Length!=1||layerActors[0] is not {Code:407000676,Level:95,Type:3,Dummy:false,BlocksRoom:true,AiScriptIndex:null})
                    throw new InvalidDataException("Weiyang introduction movie terminal differs from its native spawn");
                cinematic=new(6,1,400000708,layerActors,0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(400000708);
            }
            // Movie12974 destroys this noncombat proxy before entering the inner
            // battle. Its late native C39 can arrive during layer loading; it is
            // never a required final blocker (the four companions remain so).
            if(id==LocalAventusStory.Dungeon&&maze==0&&map==100003323&&(x,y)==(0,0))
            {
                if(!QuestConnections(selected,isClient110:isClient110).SetEquals([12424])||!aliases.SetEquals([100003348])
                    ||actors.Count!=7||actors[5] is not {Code:109013064,Type:0,Dummy:false}||!isClient110&&!actors[5].BlocksRoom)
                    throw new InvalidDataException("Aventus battle proxy declaration changed");
                actors[5]=actors[5] with {BlocksRoom=false};
            }
            // 110CN 重制主线「消灭长脚罗特斯」(Quest 3215, Dungeon 26 Maze 3, Boss 房 53543)：
            // 挂载双层 layered：中间过场层 100008786 (Movie 14947, 0 怪) + 镜像罗特斯层 100008697 (Movie 14948/14949, 4 怪含 70160)。
            if(isClient110&&id==26&&maze==3&&map==53543&&(x,y)==(3,0)
                &&questConnections.SetEquals([3215])&&aliases.SetEquals([100008786U,100008697U]))
            {
                string interludeText=readMap(100008786);
                hash.AppendData(BitConverter.GetBytes(100008786U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(interludeText)));
                cinematicInterlude=new(3,0,100008786,[],0)
                    {PassiveObjectCodes=PassiveObjects(interludeText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(interludeText)};
                string mirrorText=readMap(100008697);
                hash.AppendData(BitConverter.GetBytes(100008697U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(mirrorText)));
                cinematic=new(3,0,100008697,TryParseCombatLayerActors(mirrorText,knownMonster,objectTypes,basis),0)
                    {PassiveObjectCodes=PassiveObjects(mirrorText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(mirrorText)};
                aliases=aliases.Remove(100008786U).Remove(100008697U);
            }
            // 110CN 神界主线「击垮钢铁意志的伤口」(Quest 21234, Dungeon 100003401 Maze 0, Boss 房 100009837)：
            // 挂载双层 layered：甲板一阶段 100009843 (CinematicInterlude) + 飞天二阶段 100009841 (CinematicLayer, 含真 Boss 109016098 Type3)。
            if(isClient110&&id==100003401u&&maze==0&&map==100009837u&&(x,y)==(0,0)
                &&questConnections.SetEquals([21234])&&aliases.SetEquals([100009843u,100009841u]))
            {
                string interludeText=readMap(100009843u);
                hash.AppendData(BitConverter.GetBytes(100009843u));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(interludeText)));
                cinematicInterlude=new(0,0,100009843u,TryParseCombatLayerActors(interludeText,knownMonster,objectTypes,basis),0)
                    {PassiveObjectCodes=PassiveObjects(interludeText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(interludeText)};
                string bossLayerText=readMap(100009841u);
                hash.AppendData(BitConverter.GetBytes(100009841u));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(bossLayerText)));
                cinematic=new(0,0,100009841u,TryParseCombatLayerActors(bossLayerText,knownMonster,objectTypes,basis),0)
                    {PassiveObjectCodes=PassiveObjects(bossLayerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(bossLayerText)};
                aliases=aliases.Remove(100009843u).Remove(100009841u);
            }
            if(id>=100000326&&cinematic is null)
            {
                var layerMaps=specs.Where(row=>row.Kind=="layered"&&row.X==x&&row.Y==y&&aliases.Contains(row.Map))
                    .Select(row=>row.Map).ToArray();
                if(layerMaps.Length>0)
                {
                    uint value=layerMaps[0];
                    string layerText=readMap(value);
                    hash.AppendData(BitConverter.GetBytes(value));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                    cinematic=new(Width(x),Width(y),value,TryParseCombatLayerActors(layerText,knownMonster,objectTypes,basis),0)
                        {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                    aliases=aliases.Remove(value);
                }
            }            // 巡视者的安息处(100000006) maze3 Boss 房(4,2)（110CN 为 (2,2)）：boss 地图 292106929 带
            // layered 舞台 100000295（Boss 登场/死亡过场）。不配置 CinematicLayer 时
            // 客户端过场被拒、Boss 无法进入可击杀流程，任务12165 不结算。
            if(id==100000006&&map==292106929&&((x,y)==(4,2)||isClient110&&(x,y)==(2,2))&&aliases.Contains(100000295U))
            {
                string layerText=readMap(100000295);
                hash.AppendData(BitConverter.GetBytes(100000295U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000295,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100000295);
            }            // 悲鸣洞穴(291100432) Boss 房(1,2)：boss 地图 292106830 带 layered 舞台
            // Quest3452 蘑菇庄园(156) story maze start room(0,4)=70193 carries two
            // layered cutscene maps (70202/70351). Native client asks MOVE_MAP mode1
            // here; without a CinematicLayer the transition is rejected and the
            // player scene freezes with an invisible character. Both maps are script
            // scenery: merge their frozen passive/NPC declarations and never generate
            // combat actors for the layer.
            if(mainline&&id==156&&maze==1&&map==70193&&(x,y)==(0,4))
            {
                if(!aliases.SetEquals(new uint[]{70202,70351}))
                    throw new InvalidDataException("Mushroom Garden cinematic layer declaration changed");
                var layerPassive=ImmutableHashSet.CreateBuilder<uint>();
                var layerNpcs=ImmutableHashSet.CreateBuilder<uint>();
                foreach(uint layerMap in new uint[]{70202,70351})
                {
                    string layerText=readMap(layerMap);
                    hash.AppendData(BitConverter.GetBytes(layerMap));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                    layerPassive.UnionWith(PassiveObjects(layerText,allowZero:true));
                    layerNpcs.UnionWith(UnconditionalNpcs(layerText));
                }
                cinematic=new(Width(x),Width(y),70202,[],0)
                    {PassiveObjectCodes=layerPassive.Order().ToImmutableArray(),NpcTemplates=layerNpcs.ToImmutable()};
                aliases=aliases.Remove(70202).Remove(70351); // Cinematic loading is not a combat clear fact.
            }
            // 悲鸣洞穴(291100432) Boss 房(1,2)：boss 地图 292106830 带 layered 舞台
            // 100000294（Boss 登场/死亡过场）。不配置 CinematicLayer 时客户端过场被拒、
            // Boss 无法进入可击杀流程，ClearMap 292106830 的任务12147 永远不结算。
            if(id==291100432&&map==292106830&&(x,y)==(1,2)&&aliases.Contains(100000294U))
            {
                string layerText=readMap(100000294);
                hash.AppendData(BitConverter.GetBytes(100000294U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000294,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100000294);
            }            // 暗黑神殿(291100429) 房间(4,1)：map100000489 带 layered 舞台变体
            // 100000446(_S) / 292106782(_E)（ACT 串联的多段过场）。不配置
            // CinematicLayer 客户端切层被拒、过场中角色消失（任务12139）。
            if(id==291100429&&map==100000489&&(x,y)==(4,1)&&aliases.Contains(100000446U))
            {
                string layerText=readMap(100000446);
                hash.AppendData(BitConverter.GetBytes(100000446U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000446,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100000446).Remove(292106782);
            }            // 痛苦地下室(291100428) 起始房(0,0) map292106756：layered 变体
            // 100000506(_S) / 100000507(_E) 是同一房间的剧情 Start/End 舞台（ACT
            // 12137_1 / 12137_2 串联）。不配置 CinematicLayer 客户端切层被拒、角色
            // 在过场中消失（实测 07:40:15 op45 被拒）。
            if(id==291100428&&map==292106756&&(x,y)==(0,0)&&aliases.Contains(100000506U))
            {
                string layerText=readMap(100000506);
                hash.AppendData(BitConverter.GetBytes(100000506U));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                cinematic=new(Width(x),Width(y),100000506,[],0)
                    {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                aliases=aliases.Remove(100000506).Remove(100000507);
            }
            // 110CN 剧情/任务迷宫通用单层与多段 layered 兜底（须位于全部特例之后，避免抢先消费 156/291100428 等多变体别名）：
            // 1) 首层：当基座无真实阻塞非-Dummy Boss 且层地图包含真实阻塞非-Dummy Boss 时（如光之舞会 194/70528->70530、
            //    幽灵列车 91/70077->70078、城主宫殿 15/100008324->57962、王的书库 195/70575->70574），按战斗层解析层内怪物；
            //    其余纯演出/一觉/职业试炼过场层保留空怪表防止误阻塞；
            // 2) 多段后续层（第 2..N 层，如 15/3191 4层、193/3851 70485->70486、100003269/21055 4层等）：顺序挂入 ExtraCinematicLayers。
            var extraCinematicLayers=ImmutableArray<LocalDungeonRoom>.Empty;
            if(isClient110&&(mainline||!questConnections.IsEmpty))
            {
                var remainingLayers=specs.Where(row=>row.Kind=="layered"&&row.X==x&&row.Y==y&&aliases.Contains(row.Map)
                        &&row.Map!=cinematic?.MapId&&row.Map!=cinematicInterlude?.MapId)
                    .Select(row=>row.Map).Distinct().ToArray();
                int startIdx=0;
                if(cinematic is null&&remainingLayers.Length>0)
                {
                    uint value=remainingLayers[0];
                    string layerText=readMap(value);
                    hash.AppendData(BitConverter.GetBytes(value));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                    var parsedLayerActors=TryParseCombatLayerActors(layerText,knownMonster,objectTypes,basis);
                    var parsedLayerCompanions=ImmutableArray<LocalDungeonCompanion>.Empty;
                    // 分层战斗图可能只有敌对 AIC、没有 [monster] 行。王的书库冒险任务
                    // 7903 的秘密房间 655567 就是这种形状：Boss 是 [ai character]
                    // 6111 `[monster]` `[boss]`。只读 [monster] 会把战斗层当成空演出层，
                    // 加载后既不生成 6111，也不写入 655567 清房事实。
                    // 已有 [monster] 真 Boss 的层保持原解析，避免改写其他副本的演员表。
                    if(mainline&&knownAic is not null
                        &&!parsedLayerActors.Any(actor=>actor is {Type:3,BlocksRoom:true,Dummy:false})
                        &&Match(layerText,@"^\[ai character\]").Success)
                    {
                        var layerActorBuilder=parsedLayerActors.ToBuilder();
                        parsedLayerCompanions=MainlineCompanions(layerText,basis,layerActorBuilder,knownAic,isClient110);
                        parsedLayerActors=layerActorBuilder.ToImmutable();
                    }
                    bool baseHasRealBoss=actors.Any(actor=>actor is {Type:3,BlocksRoom:true,Dummy:false});
                    bool layerHasRealBoss=parsedLayerActors.Any(actor=>actor is {Type:3,BlocksRoom:true,Dummy:false});
                    bool promoteCombatLayer=!baseHasRealBoss&&layerHasRealBoss;
                    var layerActors=promoteCombatLayer?parsedLayerActors:ImmutableArray<LocalDungeonMonster>.Empty;
                    cinematic=new(Width(x),Width(y),value,layerActors,0)
                        {Companions=promoteCombatLayer?parsedLayerCompanions:[],
                            PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)};
                    aliases=aliases.Remove(value);
                    startIdx=1;
                }
                if(cinematic is not null&&startIdx<remainingLayers.Length)
                {
                    var extras=ImmutableArray.CreateBuilder<LocalDungeonRoom>(remainingLayers.Length-startIdx);
                    for(int li=startIdx;li<remainingLayers.Length;li++)
                    {
                        uint value=remainingLayers[li];
                        string layerText=readMap(value);
                        hash.AppendData(BitConverter.GetBytes(value));hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(layerText)));
                        extras.Add(new(Width(x),Width(y),value,[],0)
                            {PassiveObjectCodes=PassiveObjects(layerText,allowZero:mainline),NpcTemplates=UnconditionalNpcs(layerText)});
                        aliases=aliases.Remove(value);
                    }
                    extraCinematicLayers=extras.ToImmutable();
                }
            }
            if(specification.Kind=="boss"&&firstSpec.Map!=map)aliases=aliases.Add(firstSpec.Map);
            var passives=PassiveObjects(mapText,allowZero:mainline);
            var stones=stoneRate>0?GrandineStonePlacements(mapText):ImmutableArray<LocalGrandinePlacement>.Empty;
            // A normal decoration with the same template would be indistinguishable on C39.
            if(passives.Any(LocalDungeonCombatRules.IsGrandineStoneCode))stones=[];
            var built=new LocalDungeonRoom(Width(x),Width(y),map,actors.ToImmutable(),(byte)(gate-'A'))
                {MapAliases=aliases.Remove(map),PassiveObjectCodes=passives.AddRange(stones.Select(s=>s.Code)),
                    GrandineStones=stones.IsEmpty?default:stones,GrandineStonePer10000=stones.IsEmpty?(ushort)0:stoneRate,
                    NpcTemplates=UnconditionalNpcs(mapText),
                    Companions=companions,CinematicLayer=cinematic,CinematicInterlude=cinematicInterlude,ExtraCinematicLayers=extraCinematicLayers};
            if(!lostLandTables.IsDefaultOrEmpty)
                built=AttachLostLandObjects(built,mapText,lostLandTables);
            else if(!nativeMaterialTables.IsDefaultOrEmpty)
                built=AttachNativeSpecialMaterials(built,mapText,nativeMaterialTables);
            rooms.Add(built);
        }
        if(mapSelection is not null&&selectedCells!=1)throw new InvalidDataException("Guide selection did not materialize exactly one source cell");
        var first=rooms.SingleOrDefault(r=>r.X==start[0]&&r.Y==start[1])??throw new InvalidDataException("Ordinary dungeon start map is missing");
        if(!rooms.Any(r=>r.X==boss[0]&&r.Y==boss[1]))
        {
            // Its declared boss cell (9,0) is empty. The extension does not change
            // the existing ordinary fallback from the last cell of the primary block.
            if(lostLandMaps is not null)boss=[1,9];
            else if(isClient110)boss=[rooms[^1].X,rooms[^1].Y];
            else throw new InvalidDataException("Ordinary dungeon boss room is missing");
        }
        ushort entryFatigue=lostLandMaps is null?(ushort)1:(ushort)0,roomFatigue=entryFatigue;
        if(Match(text,@"^\[no fatigue\]").Success)
        {
            entryFatigue=0;roomFatigue=0;
        }
        else if(Match(text,@"^\[use fatigue only start dungeon\]").Success)
        {
            long[] costs=Numbers(Block(text,"use fatigue only start dungeon"));
            if(costs.Length!=1||costs[0] is <0 or >ushort.MaxValue)
                throw new InvalidDataException("Entry-only dungeon fatigue cost is invalid");
            entryFatigue=(ushort)costs[0];roomFatigue=0;
        }
        byte maximumParty=4;
        if(Match(text,@"^\[limit party count\]").Success)
        {
            var limits=Numbers(Section(text,"limit party count",optional:true));
            // An unrecognized declaration keeps solo resource parsing intact,
            // but cannot grant a shared admission.
            maximumParty=limits is [>=1 and <=4]?(byte)limits[0]:(byte)0;
        }
        var immutableRooms=rooms.ToImmutable();
        var harlemHell=LocalHarlemHellRules.IsSupportedDungeon(id)&&questConnections.IsEmpty
            ?ParseHarlemHellConfig(id,text,selected,basis,immutableRooms,probBossCandidates,readMap,knownMonster,objectTypes,hash)
            :null;
        bool nativeMaterials=!nativeMaterialTables.IsDefaultOrEmpty
            &&immutableRooms.Any(room=>!room.LostLandObjectDrops.IsDefaultOrEmpty);
        string nativeMaterialHash=nativeMaterials?NativeSpecialMaterialHash(nativeMaterialTables):"";
        if(nativeMaterials)hash.AppendData(Encoding.UTF8.GetBytes(nativeMaterialHash));
        bool nativeInferno=isClient110&&Match(text,@"^\[inferno dungeon\]").Success;
        var infernoTickets=nativeInferno?Numbers(Section(text,"hell party required item count",optional:true)):[];
        if(nativeInferno&&infernoTickets is not [>0 and <=uint.MaxValue])
            throw new InvalidDataException("Native Inferno requires an explicit PVF invitation count");
        var definition=new LocalDungeonDefinition(id,Width(Scalar(text,"minimum required level",1)),(byte)maze,Width(boss[0]),Width(boss[1]),first)
            {Rooms=immutableRooms,ExperienceMultiplier=multiplier,ResourceHash=Convert.ToHexString(hash.GetHashAndReset()),QuestConnections=questConnections,
                BasisLevel=Width(basis),Difficulty=Width(Scalar(text,"designate dungeon difficulty",0)),SelectableDifficulties=selectableDifficulties,
                StoryExperience=ParseStoryExperience(text,questConnections,isClient110),
                NamedMonsterCodes=ParseNamedMonsters(text,knownMonster),
                DisableDrops=Match(text,@"^\[disable drop item\]").Success,
                DisableClearReward=Match(text,@"^\[disable clear reward\]").Success,
                DisableBlackDiamondCardReward=Match(text,@"^\[disable black diamond card reward\]").Success,
                DisableExperience=Match(text,@"^\[no experience monster and result\]").Success,
                HellDungeon=HellDungeonFlag(text),
                TowerOfGrief=Match(text,@"(?im)^\[(?:tower of grief|towerofgrief)\]").Success
                    ||text.Contains("tower of grief",StringComparison.OrdinalIgnoreCase),
                EntryFatigueCost=entryFatigue,RoomFatigueCost=roomFatigue,MaximumPartyMembers=maximumParty,
                DifficultyDropItems=DifficultyDropItems(text),
                HasClient110DropGroups=!string.IsNullOrWhiteSpace(Block(text,"difficulty dropitem group list",optional:true)),
                DifficultyDropGroupIds=isClient110?DifficultyDropGroupIds(text):default,
                Warps=isClient110?ParseMazeWarpsOrGlobal(selected,text,width,height):[],
                AllowMoveWithLivingMonsters=isClient110&&Match(selected,@"^\[move map even enemy\]\s*1").Success,
                IndividualMapMovement=isClient110&&Match(selected,@"^\[individual map movement\]\s*[12]").Success,
                HarlemHell=harlemHell,
                NativeInferno=nativeInferno,
                MaterialEntryCost=nativeInferno
                    ?new LocalMaterialEntryCost(3330,(uint)infernoTickets[0],"深渊派对邀请函","时空裂缝",[])
                    :(isClient110?LocalHarlemHellRules.TayberrsMaterialEntryCost(id):null),
                Client110RelaxedStory=isClient110&&(mainline||!questConnections.IsEmpty||id==400000186),
                NativeSpecialObjectMaterials=nativeMaterials,
                LostLandItemTables=nativeMaterials?nativeMaterialTables:lostLandTables,
                LostLandDropHash=nativeMaterials?nativeMaterialHash:lostLandTables.IsDefaultOrEmpty?"":LostLandDropHash(text)};
        // The native story selector carries this link; its DGN has no
        // [quest connection]. Mainline admission validates the matching
        // world246/quest8720 metadata before publishing this definition.
        if(id==400000186)
        {
            if(!definition.QuestConnections.IsEmpty)throw new InvalidDataException("Weiyang introduction has an unexpected DGN quest connection");
            definition=definition with {QuestConnections=ImmutableHashSet.Create((ushort)8720)};
        }
        LocalDungeonNavigation.OrderedRooms(definition);return LocalEvildomChallengeCatalog.Bind(definition,text);
    }
    private static LocalHarlemHellConfig? ParseHarlemHellConfig(
        uint id,
        string text,
        string selected,
        int basis,
        ImmutableArray<LocalDungeonRoom> rooms,
        List<(long X,long Y,uint Map,uint Weight)> probBossCandidates,
        Func<uint,string> readMap,
        Func<uint,bool> knownMonster,
        Func<uint,string?>? objectTypes,
        IncrementalHash hash)
    {
        bool isCosmo=LocalHarlemHellRules.IsSuperCelestialRift(id)||Match(text,@"(?im)^\[cosmo dungeon\]").Success;
        long[] sealPos=Numbers(Section(selected,"seal door pos",optional:true));
        if(sealPos.Length<2)sealPos=Numbers(Section(text,"seal door pos",optional:true));
        byte sealX=sealPos.Length>=2&&sealPos[0] is >=0 and <=254?(byte)sealPos[0]:(byte)0xFF;
        byte sealY=sealPos.Length>=2&&sealPos[1] is >=0 and <=254?(byte)sealPos[1]:(byte)0xFF;

        long[] ordinaryMapNums=Numbers(Section(selected,"seal door map index",optional:true));
        if(ordinaryMapNums.Length==0)ordinaryMapNums=Numbers(Section(text,"seal door map index",optional:true));
        uint ordinaryMapId=ordinaryMapNums.Length>0&&ordinaryMapNums[0] is >0 and <=uint.MaxValue?(uint)ordinaryMapNums[0]:0u;

        long[] legendMapNums=Numbers(Section(selected,"seal door legend map index",optional:true));
        if(legendMapNums.Length==0)legendMapNums=Numbers(Section(text,"seal door legend map index",optional:true));
        uint legendMapId=legendMapNums.Length>0&&legendMapNums[0] is >0 and <=uint.MaxValue?(uint)legendMapNums[0]:0u;

        long[] reqInvNums=Numbers(Section(text,"hell party required item count",optional:true));
        uint reqInv=reqInvNums.Length>0&&reqInvNums[0] is >0 and <=uint.MaxValue?(uint)reqInvNums[0]:(isCosmo?40u:30u);

        uint reqStone=0u;
        if(isCosmo)
        {
            long[] addNums=Numbers(Section(text,"hell party required item count add",optional:true));
            reqStone=addNums.Length>=2&&addNums[1] is >0 and <=uint.MaxValue?(uint)addNums[1]:4u;
        }
        else
        {
            long[] legendReqNums=Numbers(Section(text,"hell legend party required item count",optional:true));
            reqStone=legendReqNums.Length>0&&legendReqNums[0] is >0 and <=uint.MaxValue?(uint)legendReqNums[0]:2u;
        }

        LocalDungeonRoom? ParseHarlemMapRoom(uint mapId,byte x,byte y,byte gates)
        {
            if(mapId==0)return null;
            string mapText;
            try{mapText=readMap(mapId);}
            catch(InvalidDataException){return null;}
            catch(FileNotFoundException){return null;}
            hash.AppendData(BitConverter.GetBytes(mapId));
            hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(mapText)));
            var parsedActors=TryParseCombatLayerActors(mapText,knownMonster,objectTypes,basis);
            return new LocalDungeonRoom(x,y,mapId,parsedActors,gates)
            {
                PassiveObjectCodes=PassiveObjects(mapText,allowZero:true),
                NpcTemplates=UnconditionalNpcs(mapText)
            };
        }

        LocalDungeonRoom? ordinaryRoom=null;
        LocalDungeonRoom? legendRoom=null;
        if(!isCosmo&&sealX!=0xFF&&sealY!=0xFF)
        {
            byte gates=rooms.FirstOrDefault(r=>r.X==sealX&&r.Y==sealY)?.Gates??0;
            ordinaryRoom=ParseHarlemMapRoom(ordinaryMapId,sealX,sealY,gates);
            legendRoom=ParseHarlemMapRoom(legendMapId,sealX,sealY,gates);
        }

        var bossPool=ImmutableArray.CreateBuilder<LocalDungeonRoom>();
        var bossWeights=ImmutableArray.CreateBuilder<uint>();
        foreach(var (px,py,candidateMap,weight) in probBossCandidates)
        {
            byte bx=Width(px),by=Width(py);
            byte gates=rooms.FirstOrDefault(r=>r.X==bx&&r.Y==by)?.Gates??0;
            if(rooms.FirstOrDefault(r=>r.X==bx&&r.Y==by&&r.MapId==candidateMap) is {} existing)
            {
                bossPool.Add(existing);
                bossWeights.Add(weight);
            }
            else if(ParseHarlemMapRoom(candidateMap,bx,by,gates) is {} parsedBoss)
            {
                bossPool.Add(parsedBoss);
                bossWeights.Add(weight);
            }
        }

        if(!isCosmo&&ordinaryRoom is null&&legendRoom is null&&bossPool.Count==0)
            return null;

        return new LocalHarlemHellConfig
        {
            SealDoorX=sealX,
            SealDoorY=sealY,
            OrdinaryMapId=ordinaryMapId,
            LegendMapId=legendMapId,
            RequiredInvitationCount=reqInv,
            RequiredStoneCount=reqStone,
            IsCosmoDungeon=isCosmo,
            OrdinaryHellRoom=ordinaryRoom,
            LegendHellRoom=legendRoom,
            BossPool=bossPool.ToImmutable(),
            BossPoolWeights=bossWeights.ToImmutable()
        };
    }
    private static bool HellDungeonFlag(string text)
    {
        // Native 0580E50D..0580E529 reads I32, compares with zero and writes
        // the original dungeon resource at +594. It is a global resource
        // field even when declared between maze sections; later values win.
        bool enabled=false;
        foreach(var declaration in Matches(text,@"^\[hell dungeon\]\s*(.*?)(?=^\[|\z)"))
        {
            if(!int.TryParse(declaration.Groups[1].Value.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int value))
                throw new InvalidDataException("Dungeon hell capability requires one native integer");
            enabled=value!=0;
        }
        return enabled;
    }
    private static ImmutableArray<ImmutableArray<uint>> DifficultyDropItems(string text)
    {
        string body=Block(text,"difficulty dropitem list",optional:true);
        if(string.IsNullOrWhiteSpace(body))return [];
        long[] enabled=Numbers(Section(text,"difficulty level",optional:true));
        // These two fixed-difficulty PVF families carry an item-info row but
        // omit the generic five-slot difficulty-level declaration. Preserve
        // that native slot selection without inventing a probability rule.
        if(enabled.Length==0&&Match(text,@"^\[storm lane dungeon\]").Success&&Scalar(text,"designate dungeon difficulty",-1)==4)
            enabled=[0,0,0,0,1];
        if(enabled.Length==0&&Match(text,@"^\[curse of bloodyfruit dungeon\]").Success&&Scalar(text,"designate dungeon difficulty",-1)==2)
            enabled=[0,0,1,0,0];
        if(enabled.Length!=5||enabled.Any(value=>value is not (0 or 1)))
            throw new InvalidDataException("Dungeon difficulty drop list requires five native difficulty flags");
        var rows=LocalGameplayResourceText.Blocks(body,"item info");
        int expected=enabled.Count(value=>value==1);
        if(rows.Length!=expected||rows.Length>5)
            throw new InvalidDataException("Dungeon difficulty drop list rows do not match enabled difficulties");
        var result=Enumerable.Range(0,5).Select(_=>ImmutableArray<uint>.Empty).ToArray();
        int rowIndex=0;
        for(int difficulty=0;difficulty<enabled.Length;difficulty++)
        {
            if(enabled[difficulty]==0)continue;
            var values=LocalGameplayResourceText.Integers(rows[rowIndex++]);
            if(values.IsEmpty||values.Length>256||values.Any(value=>value<=0))
                throw new InvalidDataException("Dungeon difficulty drop list contains an invalid item row");
            var items=values.Select(value=>checked((uint)value)).ToImmutableArray();
            if(items.Distinct().Count()!=items.Length)
                throw new InvalidDataException("Dungeon difficulty drop list repeats an item");
            result[difficulty]=items;
        }
        return result.ToImmutableArray();
    }
    private static ImmutableArray<ImmutableArray<int>> DifficultyDropGroupIds(string text)
    {
        string body=Block(text,"difficulty dropitem group list",optional:true);
        if(string.IsNullOrWhiteSpace(body))return default;
        var rows=LocalGameplayResourceText.Blocks(body,"group info");
        if(rows.Length==0)return default;
        var parsedRows=new ImmutableArray<int>[rows.Length];
        bool any=false;
        for(int i=0;i<rows.Length;i++)
        {
            string normalBlock=Section(rows[i],"normal group index",optional:true);
            if(string.IsNullOrWhiteSpace(normalBlock))
            {
                parsedRows[i]=[];
                continue;
            }
            var nums=LocalGameplayResourceText.Integers(normalBlock);
            var ids=ImmutableArray.CreateBuilder<int>();
            int pos=0;
            while(pos<nums.Length)
            {
                long count=nums[pos++];
                if(count<=0)continue;
                int take=(int)Math.Min(count,nums.Length-pos);
                for(int k=0;k<take;k++)
                {
                    long raw=nums[pos++];
                    if(raw>0&&raw<=int.MaxValue)
                    {
                        int gid=(int)raw;
                        if(!ids.Contains(gid))ids.Add(gid);
                    }
                }
            }
            parsedRows[i]=ids.ToImmutable();
            if(!parsedRows[i].IsEmpty)any=true;
        }
        if(!any)return default;
        long[] enabled=Numbers(Section(text,"difficulty level",optional:true));
        if(enabled.Length==5&&enabled.All(v=>v is 0 or 1)&&enabled.Count(v=>v==1)==rows.Length)
        {
            var aligned=Enumerable.Range(0,5).Select(_=>ImmutableArray<int>.Empty).ToArray();
            int rowIndex=0;
            for(int difficulty=0;difficulty<5;difficulty++)
            {
                if(enabled[difficulty]==0)continue;
                aligned[difficulty]=parsedRows[rowIndex++];
            }
            return aligned.ToImmutableArray();
        }
        return parsedRows.ToImmutableArray();
    }
    internal static LocalDungeonStoryExperience? ParseStoryExperience(string text,ImmutableHashSet<ushort> connections,bool isClient110=false)
    {
        string story=Block(text,"story mode",optional:true);
        if(story.Length==0||connections.IsEmpty)return null;
        long[] quests=Numbers(Block(story,"quest list",optional:true));
        int maxQuestId=isClient110?40000:30000;
        if(!quests.Any(id=>id>0&&id<maxQuestId&&connections.Contains((ushort)id)))return null;
        long size=Scalar(story,"difficulty size",0);
        long[] rates=LocalGameplayResourceText.Integers(Section(story,"increase exp rate")).Select(n=>(long)n).ToArray();
        if(size is <1 or >5||rates.Any(n=>n is <0 or >100000))
            throw new InvalidDataException("Invalid story experience difficulty/rate table");
        if(isClient110&&rates.Length==size*2)
        {
            var bonus=Enumerable.Range(0,(int)size).Select(i=>(uint)rates[i*2]).ToImmutableArray();
            var (named,boss)=ParseStoryMonsterExpRates(story,(int)size);
            return new(bonus){NamedPercents=named,BossPercents=boss};
        }
        if(rates.Length<size||rates.Length>size+1)
            throw new InvalidDataException("Invalid story experience difficulty/rate table");
        if(isClient110)
        {
            var (named,boss)=ParseStoryMonsterExpRates(story,(int)size);
            return new(rates.Take((int)size).Select(n=>(uint)n).ToImmutableArray()){NamedPercents=named,BossPercents=boss};
        }
        return new(rates.Take((int)size).Select(n=>(uint)n).ToImmutableArray());
    }
    private static (ImmutableArray<uint> Named,ImmutableArray<uint> Boss) ParseStoryMonsterExpRates(string story,int size)
    {
        ImmutableArray<uint> named=default,boss=default;
        foreach(string block in LocalGameplayResourceText.Blocks(story,"monster exp rate"))
        {
            ImmutableArray<uint> ParseTag(string tag)
            {
                string sec=Section(block,tag,optional:true);
                if(sec.Length==0)return default;
                var vals=LocalGameplayResourceText.Integers(sec);
                if(vals.IsDefaultOrEmpty||vals.Any(v=>v is <0 or >100000))return default;
                if(vals.Length==size*2)
                    return Enumerable.Range(0,size).Select(i=>(uint)vals[i*2]).ToImmutableArray();
                return vals.Length>=size?vals.Take(size).Select(v=>(uint)v).ToImmutableArray():default;
            }
            var n=ParseTag("NAMED");
            if(!n.IsDefault)named=n;
            var b=ParseTag("BOSS");
            if(!b.IsDefault)boss=b;
        }
        return (named,boss);
    }
    internal static ImmutableArray<uint>? ParseNamedMonsters(string text,Func<uint,bool> knownMonster)
    {
        var ids=LocalGameplayResourceText.Integers(Section(text,"named monster",optional:true));
        if(ids.Length==0)return null;
        if(ids.Length>256||ids.Any(n=>n<=0||!knownMonster((uint)n))||ids.Distinct().Count()!=ids.Length)
            throw new InvalidDataException("Invalid named monster declaration");
        return ids.Select(n=>(uint)n).Order().ToImmutableArray();
    }
    private static byte Width(long value)=>value is >=0 and <=byte.MaxValue?(byte)value:throw new InvalidDataException("Dungeon value exceeds native U8");
    private static ImmutableArray<LocalDungeonCompanion> MainlineCompanions(string text,int basis,
        ImmutableArray<LocalDungeonMonster>.Builder actors,Func<uint,bool>? knownAic,bool isClient110=false)
    {
        if(!Match(text,@"^\[ai character\]").Success)return [];
        var blocks=Matches(text,@"^\[ai character\]\s*(.*?)^\[/ai character\]").ToArray();
        if(blocks.Length!=1||Matches(text,@"^\[ai character\]").Count()!=1||Matches(text,@"^\[/ai character\]").Count()!=1)
            throw new InvalidDataException("Mainline AIC requires one complete placement block");
        var body=blocks[0].Groups[1].Value;
        if(string.IsNullOrWhiteSpace(body))return [];
        string pattern=isClient110
            ?@"\G\s*(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+`\[(character|monster)\]`\s+(?:`\[cinematic\]`\s+)?`\[(normal|boss)\]`\s+(-?\d+)\s+(-?\d+)\s*"
            :@"\G\s*(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+`\[(character|monster)\]`\s+`\[(normal|boss)\]`\s+(-?\d+)\s+(-?\d+)\s*";
        var rows=Matches(body,pattern).ToArray();
        if(rows.Length is 0 or >64||rows[^1].Index+rows[^1].Length!=body.Length)
            throw new InvalidDataException("Mainline AIC has unsupported placement semantics");
        if(basis is <1 or >255)throw new InvalidDataException("Mainline AIC level is invalid");
        var companions=ImmutableArray.CreateBuilder<LocalDungeonCompanion>();
        for(int index=0;index<rows.Length;index++)
        {
            var row=rows[index];
            if(!uint.TryParse(row.Groups[1].Value,out uint code)||code==0||knownAic?.Invoke(code)!=true
                ||Enumerable.Range(2,3).Any(group=>!int.TryParse(row.Groups[group].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))
                ||Enumerable.Range(7,2).Any(group=>!byte.TryParse(row.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture,out _)))
                throw new InvalidDataException("Mainline AIC identity, coordinates or native byte fields are invalid");
            // Native map parser stores team separately from category. The two trailing
            // bytes remain map-owned: creation reads this original 128-byte AIC row.
            bool enemy=row.Groups[5].Value=="monster",boss=row.Groups[6].Value=="boss";
            if(enemy)actors.Add(new(code,(byte)basis,boss?(byte)3:(byte)0){AiScriptIndex=(byte)index});
            else if(boss&&!isClient110)throw new InvalidDataException("Friendly boss AIC semantics are not supported");
            else companions.Add(new(code,(byte)basis,5,(byte)index){CreditsPlayerKills=true});
        }
        return companions.ToImmutable();
    }
    // 天空之城下层剧情舞台层（颠倒的世界 100001178 等）是真实战斗地图：
    // 客户端进入后按服务器下发的 actor 生成怪物，必须把层地图的怪物行解析出来，
    // 否则层内无 actor、无法击杀/结算。team 值 0 保留为非阻塞。
    private static ImmutableArray<LocalDungeonMonster> ParseCombatLayerActors(string mapText,
        Func<uint,bool> knownMonster,Func<uint,string?>? objectTypes,long basis,bool unconditional=false)
    {
        var actors=ImmutableArray.CreateBuilder<LocalDungeonMonster>();
        long[] teams=Numbers(Section(mapText,"monster team",optional:true));
        string body=Block(mapText,"monster",optional:true);
        string row="(\\d+)\\s+(\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(\\d+)\\s+(\\d+)\\s+";
        string tail=@"`\[fixed\]`\s+(?:`\[NPC\]`\s+\d+\s+)?(?:`\[dummy\]`\s+)?(?:`\[displayhuntdummy\]`\s+)?`(?<rank>\[(?:normal|boss)\])`\s*";
        if(unconditional)
        {
            // These registered battle layers use only unconditional real monsters.
            // Do not silently discard dummy tags, unsupported rows or AIC placement.
            string strictTail=@"`\[fixed\]`\s+`\[(?:normal|boss)\]`\s*";
            if(Matches(mapText,@"^\[monster\]").Count()!=1||Matches(mapText,@"^\[/monster\]").Count()!=1
                ||Match(mapText,@"^\[(?:ai character|monster team)\]").Success
                ||!Regex.IsMatch(body,@"\A(?:\s*"+row+strictTail+@")+\z"))
                throw new InvalidDataException("Registered battle layer requires complete unconditional real monster rows");
        }
        foreach(Match match in Regex.Matches(body,row+tail))
        {
            uint code=checked((uint)Number(match.Groups[1].Value));
            if(!knownMonster(code))throw new InvalidDataException("Dungeon story-layer actor code is not in the server monster index");
            long level=Number(match.Groups[3].Value)+(Number(match.Groups[2].Value)==0?0:basis);
            string tag=match.Groups["rank"].Value.Trim('[',']');
            int index=actors.Count;
            bool blocks=objectTypes?.Invoke(code) is null&&(index>=teams.Length||teams[index]!=0);
            actors.Add(new(code,checked((byte)level),(byte)(tag=="boss"?3:0),blocks));
        }
        if(actors.Count==0)throw new InvalidDataException("Dungeon story layer has no monsters");
        return actors.ToImmutable();
    }
    private static ImmutableArray<LocalDungeonMonster> OculusTerminalActors(ImmutableArray<LocalDungeonMonster> actors,int count)
    {
        if(actors.Length!=count||actors[^1] is not {Code:75099,Type:3,Dummy:true}
            ||actors.Take(count-1).Any(actor=>actor.BlocksRoom))
            throw new InvalidDataException("Oculus final cinematic must have its exact hidden clear actor");
        return actors.SetItem(count-1,actors[^1] with {BlocksRoom=true});
    }

    private static ImmutableArray<LocalDungeonMonster> TryParseCombatLayerActors(string mapText,
        Func<uint,bool> knownMonster,Func<uint,string?>? objectTypes,long basis)
    {
        var actors=ImmutableArray.CreateBuilder<LocalDungeonMonster>();
        long[] teams=Numbers(Section(mapText,"monster team",optional:true));
        string body=Block(mapText,"monster",optional:true);
        if(string.IsNullOrWhiteSpace(body))return [];
        string row="(\\d+)\\s+(\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(-?\\d+)\\s+(\\d+)\\s+(\\d+)\\s+";
        string tail=@"`\[fixed\]`\s+(?:`\[NPC\]`\s+\d+\s+)?(?:`\[cinematic\]`\s+)?(?<dummy>`\[dummy\]`\s+)?(?<displaydummy>`\[displayhuntdummy\]`\s+)?`(?<rank>\[(?:normal|boss|named|champion|super champion)\])`(?:\s+0)?\s*";
        foreach(Match match in Regex.Matches(body,row+tail))
        {
            uint code=checked((uint)Number(match.Groups[1].Value));
            if(!knownMonster(code))continue;
            long level=Number(match.Groups[3].Value)+(Number(match.Groups[2].Value)==0?0:basis);
            string tag=match.Groups["rank"].Value.Trim('[',']');
            bool dummy=match.Groups["dummy"].Success||match.Groups["displaydummy"].Success;
            int index=actors.Count;
            bool blocks=!dummy&&objectTypes?.Invoke(code) is null&&(index>=teams.Length||teams[index]!=0);
            byte type=tag switch {"boss"=>3,"champion" or "named"=>1,"super champion"=>2,_=>0};
            actors.Add(new(code,Width(level<=0?basis:level),type,blocks){Dummy=dummy});
        }
        return actors.ToImmutable();
    }    private static long Number(string value)=>long.Parse(value,CultureInfo.InvariantCulture);
    private static long[] Numbers(string value)=>Matches(value,@"-?\d+").Select(m=>Number(m.Value)).ToArray();
    private static long Scalar(string value,string tag,long fallback)
    {var m=Match(value,@"^\["+Regex.Escape(tag)+@"\]\s*(-?\d+)");return m.Success?Number(m.Groups[1].Value):fallback;}
    private static decimal DecimalScalar(string value,string tag,decimal fallback)
    {var m=Match(value,@"^\["+Regex.Escape(tag)+@"\]\s*(-?\d+(?:\.\d+)?)");return m.Success?decimal.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture):fallback;}
    private static ImmutableArray<LocalDungeonCompanion> SkyCompanions(uint dungeon,int maze,uint map,string text,int basis)
    {
        ImmutableArray<uint> codes=(dungeon,maze,map) switch
        {
            (11,2,57879) or (11,3,57894)=>[65006],(12,4,57911)=>[55417],
            (13,2,57912) or (13,2,57918)=>[2012],(13,3,57926)=>[6114,2012],_=>[]
        };
        if(codes.IsEmpty)return [];
        RequireSkyCompanions(text,codes);
        if(basis is <1 or >byte.MaxValue)throw new InvalidDataException("Sky companion basis level exceeds its positive native width");
        // LocalDungeonBasisLevel/v1: this server generates the appearance level
        // from the frozen dungeon basis. This is not the native APC level algorithm.
        return codes.Select((code,index)=>new LocalDungeonCompanion(code,(byte)basis,5,checked((byte)index))).ToImmutableArray();
    }
    private static void RequireSkyCompanions(string map,ImmutableArray<uint> codes)
    {
        var blocks=Matches(map,@"^\[ai character\]\s*(.*?)^\[/ai character\]").ToArray();
        if(blocks.Length!=1||Matches(map,@"^\[ai character\]").Count()!=1||Matches(map,@"^\[/ai character\]").Count()!=1)
            throw new InvalidDataException("Sky companion requires one complete explicit AIC placement block");
        string body=blocks[0].Groups[1].Value;
        var rows=Matches(body,@"\G\s*(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+`\[character\]`\s+`\[normal\]`\s+0\s+0\s*").ToArray();
        if(rows.Length!=codes.Length||rows[^1].Index+rows[^1].Length!=body.Length
            ||rows.Where((row,index)=>row.Groups[1].Value!=codes[index].ToString(CultureInfo.InvariantCulture)
                ||Enumerable.Range(2,3).Any(group=>!int.TryParse(row.Groups[group].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))).Any())
            throw new InvalidDataException("Sky AIC rows must match the confirmed unconditional normal templates and script order");
    }
    private static ImmutableHashSet<ushort> QuestConnections(string maze,bool stormIntroduction=false,bool isClient110=false)
    {
        string section=Section(maze,"quest connection",optional:true);
        if(string.IsNullOrWhiteSpace(section))return ImmutableHashSet<ushort>.Empty;
        long[] values=Numbers(section);
        // The native Storm episode alone declares 0 12171 0. Admission still
        // requires the accepted, hash-matched quest and completed predecessor;
        // this exact resource form does not widen other quest qualifications.
        if(stormIntroduction)
            return values.SequenceEqual(new long[]{0,12171,0})?ImmutableHashSet.Create((ushort)12171)
                :throw new InvalidDataException("Storm introduction quest connection declaration changed");
        int maxQuest=isClient110?40000:30000;
        if(values.Length<3||values[0]!=0||(values.Length-1)%2!=0
            ||values.Skip(1).Chunk(2).Any(row=>row[0]<=0||row[0]>=maxQuest||row[1]!=-1))
            throw new InvalidDataException("Unsupported quest-maze connection qualification");
        return values.Skip(1).Chunk(2).Select(row=>(ushort)row[0]).ToImmutableHashSet();
    }
    private static string LastSectionInMaze(string text,string tag)
    {
        string open="["+tag+"]";
        int search=0,lastContent=-1,lastEnd=-1;
        while(true)
        {
            int start=FindLinePrefix(text,open,search);
            if(start<0)break;
            int content=start+open.Length;
            while(content<text.Length&&char.IsWhiteSpace(text[content]))content++;
            int end=FindLinePrefix(text,"[",content);
            lastContent=content;lastEnd=end<0?text.Length:end;
            search=lastEnd;
        }
        if(lastContent<0)throw new InvalidDataException("Maze section missing: "+tag);
        return text[lastContent..lastEnd];
    }
    internal static ImmutableArray<LocalDungeonWarp> ParseMazeWarpsOrGlobal(string selected,string fullText,int width,int height)
    {
        var local=ParseMazeWarps(selected,width,height);
        return local.IsEmpty?ParseMazeWarps(fullText,width,height):local;
    }
    private static ImmutableArray<LocalDungeonWarp> ParseMazeWarps(string source,int width,int height)
    {
        var warps=ImmutableArray.CreateBuilder<LocalDungeonWarp>();
        foreach(Match blockMatch in Regex.Matches(source,@"(?ims)^\[warp map condition\](.*?)\[/warp map condition\]",RegexOptions.CultureInvariant))
        {
            string block=blockMatch.Groups[1].Value;
            foreach(Match m in Regex.Matches(block,@"\[source grid pos\]\s*(-1|\d+)\s+(-1|\d+)\s*\[dest grid pos\]\s*(\d+)\s+(\d+)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            {
                byte sx=m.Groups[1].Value=="-1"?byte.MaxValue:byte.TryParse(m.Groups[1].Value,out byte parsedSx)?parsedSx:(byte)254;
                byte sy=m.Groups[2].Value=="-1"?byte.MaxValue:byte.TryParse(m.Groups[2].Value,out byte parsedSy)?parsedSy:(byte)254;
                if((sx==byte.MaxValue||sx<width)&&(sy==byte.MaxValue||sy<height)
                    &&byte.TryParse(m.Groups[3].Value,out byte dx)&&byte.TryParse(m.Groups[4].Value,out byte dy)
                    &&dx<width&&dy<height)
                    warps.Add(new(sx,sy,dx,dy));
            }
        }
        return warps.ToImmutable();
    }
    internal static ushort GrandineStoneRate(uint dungeon,string text,bool isClient110)
    {
        if(!isClient110||dungeon is not (104 or 7136 or 7137))return 0;
        var table=Numbers(Block(text,"special passive object item",optional:true));
        return table is [0,-1,1,3341,>0 and <=10000,..]?(ushort)table[4]:(ushort)0;
    }

    internal static ImmutableArray<LocalGrandinePlacement> GrandineStonePlacements(string map)
    {
        var block=Block(map,"special passive object",optional:true);
        // N29 numbers item-bearing parents, including group 1 (49013), but
        // not scenery (16145). Each such parent in these maps has one action.
        var matches=Regex.Matches(block,@"(?<!\S)(\d+)\s+-?\d+\s+-?\d+\s+-?\d+\s+1\s+`\[item\]`\s+(?:(0\s+1\s+-1\s+-1\s+-1)|(?:-?\d+\s+){4}-?\d+)(?=\s|$)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(matches.Count>byte.MaxValue||matches.Count!=Regex.Count(block,@"`\[item\]`"))
            throw new InvalidDataException("Unsupported Grandine item association table");
        var stones=ImmutableArray.CreateBuilder<LocalGrandinePlacement>();
        for(int i=0;i<matches.Count;i++)
            if(matches[i].Groups[2].Success
                &&uint.TryParse(matches[i].Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint code)
                &&LocalDungeonCombatRules.IsGrandineStoneCode(code))
                stones.Add(new(code,(byte)i));
        return stones.ToImmutable();
    }

    private static ImmutableArray<uint> PassiveObjects(string map,bool allowZero=false)
    {
        bool declared=Match(map,@"^\[passive object\]").Success;
        string[] tokens=Block(map,"passive object",optional:!declared).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length%4!=0||tokens.Length>4*1024)
            throw new InvalidDataException("Passive objects require complete bounded code/x/y/z rows");
        var codes=ImmutableArray.CreateBuilder<uint>(tokens.Length/4);
        for(int at=0;at<tokens.Length;at+=4)
        {
            if(!uint.TryParse(tokens[at],NumberStyles.None,CultureInfo.InvariantCulture,out uint code)||code==0&&!allowZero
                ||!int.TryParse(tokens[at+1],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _)
                ||!int.TryParse(tokens[at+2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _)
                ||!int.TryParse(tokens[at+3],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))
                throw new InvalidDataException("Passive object identity or coordinate exceeds its integer range");
            // Multiple decorations can share a template code. Retain each
            // declaration in order so event owners can reject ambiguous targets.
            codes.Add(code);
        }
        return codes.MoveToImmutable();
    }
    internal static ImmutableHashSet<uint> UnconditionalNpcs(string map)
    {
        var blocks=Regex.Matches(map,@"^\[NPC\]\s*(.*?)^\[/NPC\]",RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(blocks.Count!=1)return ImmutableHashSet<uint>.Empty;
        string block=blocks[0].Groups[1].Value;
        var rows=Regex.Matches(block,@"\G\s*(\d+)\s+`\[(?:left|right)\]`\s+-?\d+\s+-?\d+\s+-?\d+",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        // A conditional/unknown placement is not permission to interact with a shop.
        if(!string.IsNullOrWhiteSpace(block[consumed..]))return ImmutableHashSet<uint>.Empty;
        return rows.Cast<Match>().Select(row=>uint.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture)).ToImmutableHashSet();
    }
    private static int FindLinePrefix(string text,string prefix,int startIndex)
    {
        int at=startIndex;
        while(at<=text.Length-prefix.Length)
        {
            int found=text.IndexOf(prefix,at,StringComparison.Ordinal);
            if(found<0)return -1;
            if(found==0||text[found-1]=='\n')return found;
            at=found+1;
        }
        return -1;
    }
    private static string Section(string text,string tag,bool optional=false)
    {
        string open="["+tag+"]";
        int start=FindLinePrefix(text,open,0);
        if(start<0)return optional?"":throw new InvalidDataException("Maze section missing: "+tag);
        int content=start+open.Length;
        while(content<text.Length&&char.IsWhiteSpace(text[content]))content++;
        int end=FindLinePrefix(text,"[",content);
        return end<0?text[content..]:text[content..end];
    }
    private static string Block(string text,string tag,bool optional=false)
    {
        string open="["+tag+"]";
        int start=FindLinePrefix(text,open,0);
        if(start<0)return optional?"":throw new InvalidDataException("Dungeon resource block is missing: "+tag);
        int content=start+open.Length;
        while(content<text.Length&&char.IsWhiteSpace(text[content]))content++;
        int close=FindLinePrefix(text,"[/"+tag+"]",content);
        if(close<0)return optional?"":throw new InvalidDataException("Dungeon resource block is missing: "+tag);
        return text[content..close];
    }
    // 110CN 部分剧情副本（如 100003141_Q12_Laboratory.dgn）在真实 [map specification] 前附带一对空块，跳过空块取首个非空声明。
    private static string NonEmptyBlock(string text,string tag)
    {
        string open="["+tag+"]",closeTag="[/"+tag+"]";
        int search=0;bool seen=false;
        while(true)
        {
            int start=FindLinePrefix(text,open,search);
            if(start<0)return seen?"":throw new InvalidDataException("Dungeon resource block is missing: "+tag);
            int content=start+open.Length;
            while(content<text.Length&&char.IsWhiteSpace(text[content]))content++;
            int close=FindLinePrefix(text,closeTag,content);
            if(close<0)throw new InvalidDataException("Dungeon resource block is missing: "+tag);
            seen=true;
            string body=text[content..close];
            if(!string.IsNullOrWhiteSpace(body))return body;
            search=close+closeTag.Length;
        }
    }
    private static readonly ResourceReadCache<string,Regex> GrammarPatterns=new(128,128,4,static _=>1);
    private static Regex Grammar(string expression)=>GrammarPatterns.Get(expression,()=>new Regex(expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)));
    private static Match Match(string text,string expression)=>Grammar(expression).Match(text);
    private static IEnumerable<Match> Matches(string text,string expression)=>Grammar(expression).Matches(text).Cast<Match>();
}
