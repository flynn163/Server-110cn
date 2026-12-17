using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalScriptTerminalProof(ushort QuestId,string QuestHash,ImmutableArray<ushort> PrerequisiteActors)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Watcher {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonCinematicDestroyRule? Cinematic {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Client110WeiyangKill {get;init;}
}

// Narrow local delegation policy for resource-bound cinematic/ACT DESTROY actions.
// Cinematic DESTROY uses reason7, while the ACT terminal uses reason0 and the
// current player owner. Aganzo's SET HP terminal retains the preceding combat
// statistics; these are not evidence of an attributed kill or combat rewards.
public static class LocalDungeonScriptTerminal
{
    public const string Version="TrustedLocalClientScriptTerminal/v1";
    public const string AganzoVersion="TrustedLocalClientAganzoTerminal/v1";
    public static string SourceVersion(LocalScriptTerminalProof proof)=>proof.Watcher?LocalWatcherTerminalRules.Version:proof.Cinematic is not null?LocalDungeonCinematicDestroy.Version
        :proof.QuestId==3213?AganzoVersion:Version;
    private static readonly uint[] Prerequisites=[25437,5449,10456];
    // Both resource scenes declare the same logical terminal at monster index0.
    // Reproject its existing identity; it must retain one receipt across scenes.
    public static bool SharedAwakeningLayer(LocalDungeonDefinition? definition,LocalDungeonRoom room)
        =>definition is {Id:100000194,MazeIndex:0}&&definition.QuestConnections.SetEquals([6422])
            &&room is {MapId:100000355,X:1,Y:0}&&room.MapAliases.SetEquals([100000442])
            &&room.Monsters.Length>0&&room.Monsters[0] is {Code:107009972,Level:100,Type:3,Dummy:true,BlocksRoom:true,AiScriptIndex:null}
            &&room.CinematicLayer is {MapId:100000442,X:1,Y:0} layer&&layer.Companions.IsEmpty
            &&layer.Monsters.SequenceEqual(room.Monsters.Take(1));
    public static bool AwakeningLayerLoaded(LocalDungeonState run)=>run.InCinematicLayer&&run.Room is {} room
        &&SharedAwakeningLayer(run.Definition,room)&&run.InitializedLayers.Contains((room.X,room.Y));
    public static bool AwakeningBattleEnded(LocalDungeonState run,LocalDungeonRoom room)
        =>room.Monsters.Length==4&&room.Monsters.Skip(1).Select(m=>m.Code).SequenceEqual(Prerequisites)
            &&Enumerable.Range(0,3).All(i=>room.Monsters[i+1].AiScriptIndex==(byte)i
                &&run.DeadActors.Contains(checked((ushort)(LocalDungeonNavigation.ActorBase(run)+i+1))));
    public static bool IsTarget(LocalDungeonState run,LocalDungeonRoom room,LocalDungeonMonster monster)
        =>LocalWatcherTerminalRules.IsTarget(run,room,monster)||monster.Code==107009972&&run.Definition?.Id is 100000325 or 100000194
            ||monster.Code==107002770&&run.Definition?.Id==100000197&&room.MapId==100000656
            ||monster.Code==107000909&&run.Definition?.Id==9
            ||monster.Code==2004&&run.Definition is {Id:26} definition&&definition.QuestConnections.Contains(3213);

    public static bool ReportMatches(LocalDungeonDeathCommand report,LocalDungeonState run)
        =>LocalWatcherRules.Supported(run.Definition?.Id??0)
            ?LocalWatcherTerminalRules.ReportMatches(report,run.CharacterId)
            :ReportMatches(report,run.Definition?.Id switch {100000325=>12301,9=>3148,26=>3213,100000197=>12176,_=>(ushort)6422},run.CharacterId);
    private static bool ReportMatches(LocalDungeonDeathCommand report,ushort quest,ushort character)=>quest==12176
        ?!report.GmAuthorized&&LocalDungeonCombatRules.BodyMatches(report)&&report.CompleteBody.Length==74&&report.CompleteBody[30]==0
            &&(report.ReportedOwnerKey==ushort.MaxValue||report.ReportedOwnerKey==character)&&report.CompleteBody[68] is 0 or 7
        :!report.GmAuthorized
        &&LocalDungeonCombatRules.BodyMatches(report)
        // The two DESTROY terminals require the uncredited owner; Aganzo (3213)
        // also accepts the current player owner, which is what the client sent
        // for an ordinary kill (102-byte N2 report captured 2026-10-25), while
        // the spice-set-HP terminal still uses FFFF.
        &&(quest is 12301 or 3148?report.ReportedOwnerKey==ushort.MaxValue
            :report.ReportedOwnerKey==character||quest==3213&&report.ReportedOwnerKey==ushort.MaxValue)
        &&character is >0 and <ushort.MaxValue&&(quest==3213||report.CompleteBody.Length==74&&report.CompleteBody[30]==0)
        &&report.CompleteBody[68+14*report.CompleteBody[30]]==(quest is 12301 or 3148?7:0);

    // In the verified 110CN variant of Q12301 the scripted dummy is level 96.
    // Preserve the legacy level-100 policy for any other resource.
    private static bool TerminalLevelMatches(ushort quest,byte legacy,byte actual,string resourceHash)
        =>actual==legacy||quest==12301&&actual==96&&resourceHash=="D843038D2B7C4A219BFE3AFDA7FAB90271FCC77C21EEF0A7F9529DD2008D42E2";
    private static bool SpawnMatches(ushort quest,LocalDungeonMonster monster)=>quest==3213
        ?monster is {Type:3,Dummy:false,BlocksRoom:true,AiScriptIndex:0}
        :monster is {Type:3,Dummy:true,BlocksRoom:true,AiScriptIndex:null};

    private static (ushort Quest,uint Target,uint Code,byte Level) Binding(uint dungeon,byte maze,byte x,byte y,uint map,ImmutableArray<uint> maps)
    {
        if(maze==0&&x==0&&y==0&&dungeon==100000325&&map==100001118&&maps.SequenceEqual(new uint[]{100001118}))
            return(12301,100001118,107009972,100);
        if(maze==0&&x==1&&y==0&&dungeon==100000194&&map==100000355&&maps.SequenceEqual(new uint[]{100000355,100000442}))
            return(6422,100000442,107009972,100);
        if(dungeon==9&&maze==1&&x==2&&y==1&&map==76155&&maps.SequenceEqual(new uint[]{76155}))
            return(3148,76156,107000909,11);
        if(dungeon==26&&maze==2&&x==3&&y==0&&map==53529&&maps.SequenceEqual(new uint[]{53529}))
            return(3213,53529,2004,32);
        if(dungeon==100000197&&maze==0&&x==2&&y==0&&map==100000656&&maps.SequenceEqual(new uint[]{100000656}))
            return(12176,100000656,107002770,135);
        throw new InvalidDataException("Script terminal is outside its exact resource-bound room");
    }
    private static void Quest(LocalQuestDefinition quest,ushort id,uint target,uint dungeon,string hash)
    {
        if(quest.Id!=id||quest.Hash!=hash||hash.Length!=64||!hash.All(Uri.IsHexDigit)||quest.Kind!=LocalQuestKind.ClearMap
            ||quest.Data.Length!=1||quest.Data[0]!=target||!quest.DestinationDungeons.Contains(checked((int)dungeon)))
            throw new InvalidDataException("Script terminal quest differs from its frozen objective");
    }
    public static LocalScriptTerminalProof Prepare(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,ushort actor,LocalDungeonMonster monster,LocalDungeonDeathCommand report,ILocalQuestCatalog quests)
    {
        if(LocalWatcherTerminalRules.IsTarget(run,room,monster))
            return LocalWatcherTerminalRules.Prepare(account,assets,run,room,actor,report,quests);
        var definition=run.Definition??throw new InvalidDataException("No script terminal run");
        var binding=Binding(definition.Id,definition.MazeIndex,room.X,room.Y,room.MapId,LocalDungeonCombatRules.RoomMaps(room));
        if(!LocalEntryRules.Owns(account,run.Owner)||!run.Current(account)||!assets.Current(account)||run.RunId==Guid.Empty
            ||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null||!run.InitializedRooms.Contains((room.X,room.Y))
            ||account.Selected is not {Gameplay.Initialized:true} character||character.Gameplay.Progression.Hp==0
            ||!definition.QuestConnections.Contains(binding.Quest)||binding.Quest is not (3148 or 3213 or 12176)&&definition.UsesOrdinaryRewards
            ||definition.ResourceHash.Length!=64||!definition.ResourceHash.All(Uri.IsHexDigit)
            ||monster.Code!=binding.Code||!TerminalLevelMatches(binding.Quest,binding.Level,monster.Level,definition.ResourceHash)||!SpawnMatches(binding.Quest,monster)
            ||actor!=LocalDungeonNavigation.ActorBase(run with {Room=room})||room.Monsters.IsEmpty||room.Monsters[0]!=monster
            ||report.ActorKey!=actor||!ReportMatches(report,binding.Quest,character.Id))
            throw new InvalidDataException("Script terminal requires the current loaded actor and its exact native report");
        var quest=quests.Get(binding.Quest)??throw new InvalidDataException("Script terminal quest is unavailable");
        if(!character.Gameplay.Quests.Active.TryGetValue(binding.Quest,out var active)||active.ObjectiveHash!=quest.Hash
            ||character.Gameplay.Quests.Cleared.GetValueOrDefault(binding.Quest)!=0
            ||!LocalQuestsRules.IsCurrentDungeonCandidate(character,quest,quests))
            throw new InvalidDataException("Script terminal requires its accepted current objective");
        Quest(quest,binding.Quest,binding.Target,definition.Id,quest.Hash);
        var actors=ImmutableArray.CreateBuilder<ushort>(binding.Quest==6422?3:binding.Quest==12176?1:0);
        if(binding.Quest==12176)
        {
            if(!LocalWisdomStory.Loaded(run))throw new InvalidDataException("Wisdom story terminal requires its loaded layer");
            var battle=run.Room!;ushort dependency=LocalDungeonNavigation.ActorBase(run);
            var result=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,battle,dependency);
            var receipt=assets.Receipts[LocalDungeonCombatRules.DeathKey(run,battle,dependency)];
            var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
            RequireWisdomBattle(input,result,receipt,run.RunId,run.Owner,run.Epoch,run.CharacterId,definition.ResourceHash,long.MaxValue);
            actors.Add(dependency);
        }
        if(binding.Quest==6422)
        {
            if(room.CinematicLayer is not null&&!AwakeningLayerLoaded(run))
                throw new InvalidDataException("Awakening terminal requires its loaded layer scene");
            for(int i=0;i<Prerequisites.Length;i++)
            {
                var matches=room.Monsters.Select((m,index)=>(m,index)).Where(row=>row.m.Code==Prerequisites[i]&&row.m.AiScriptIndex==(byte)i).ToArray();
                if(matches.Length!=1)throw new InvalidDataException("Script terminal APC prerequisite is not uniquely generated");
                ushort dependency=checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room=room})+matches[0].index));
                var result=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,dependency);
                var receipt=assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,dependency)];
                var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)
                    ??throw new InvalidDataException("Script terminal APC receipt is malformed");
                RequireDependency(input,result,receipt,i,definition.Id,run.RunId,run.Owner,run.Epoch,run.CharacterId,room.MapId,
                    LocalDungeonCombatRules.RoomMaps(room),definition.ResourceHash,long.MaxValue);
                actors.Add(dependency);
            }
        }
        return new(binding.Quest,quest.Hash,actors.MoveToImmutable());
    }
    public static void ValidateHistorical(LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,
        LocalRewardReceipt receipt,LocalQuestDefinition quest,
        Func<ushort,(LocalDungeonDeathReceiptInput Input,LocalDungeonDeathReceiptResult Result,LocalRewardReceipt Receipt)> readDependency)
    {
        var proof=input.ScriptTerminal??throw new InvalidDataException("Script terminal receipt omits its qualification");
        if(proof.Watcher){LocalWatcherTerminalRules.ValidateHistorical(input,result,receipt,readDependency);return;}
        if(proof.Cinematic is not null)
        {
            LocalDungeonCinematicDestroy.ValidateQuest(quest,proof.QuestId,proof.QuestHash,input.Dungeon);
            ValidateCommitted(input,result,receipt,readDependency);return;
        }
        var binding=Binding(input.Dungeon,input.MazeIndex,input.RoomX,input.RoomY,input.MapId,input.Maps);
        Quest(quest,binding.Quest,binding.Target,input.Dungeon,proof.QuestHash);
        ValidateCommitted(input,result,receipt,readDependency);
    }
    public static void ValidateCommitted(LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,
        LocalRewardReceipt receipt,
        Func<ushort,(LocalDungeonDeathReceiptInput Input,LocalDungeonDeathReceiptResult Result,LocalRewardReceipt Receipt)> readDependency)
    {
        var proof=input.ScriptTerminal??throw new InvalidDataException("Script terminal receipt omits its qualification");
        if(proof.Watcher){LocalWatcherTerminalRules.ValidateHistorical(input,result,receipt,readDependency);return;}
        if(proof.Cinematic is not null){LocalDungeonCinematicDestroy.ValidateCommitted(input,result,receipt,readDependency);return;}
        var binding=Binding(input.Dungeon,input.MazeIndex,input.RoomX,input.RoomY,input.MapId,input.Maps);
        var body=Convert.FromBase64String(input.Body).ToImmutableArray();
        if(body.Length<6)throw new InvalidDataException("Script terminal receipt has no complete identity");
        var report=new LocalDungeonDeathCommand(input.Actor,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]),body);
        if(input.Source!=LocalDungeonCombatRules.Source||input.Version!=SourceVersion(proof)||input.Class!=1||input.Opcode!=39
            ||input.Code!=binding.Code||!TerminalLevelMatches(binding.Quest,binding.Level,input.Level,input.ResourceHash)||!SpawnMatches(binding.Quest,
                new(input.Code,input.Level,input.Type,input.BlocksRoom){Dummy=input.Dummy,AiScriptIndex=input.AiScriptIndex})
            ||input.CleanupBossActor!=0||input.CompanionActor!=0||input.ExperienceAward!=0||result.ExperienceAward!=0
            ||!result.Drops.IsEmpty||result.DropRuleHash.Length!=0||result.QuestDrop is not null||!ReportMatches(report,binding.Quest,input.Character)||proof.QuestId!=binding.Quest
            ||proof.QuestHash.Length!=64||!proof.QuestHash.All(Uri.IsHexDigit)
            ||proof.PrerequisiteActors.IsDefault||proof.PrerequisiteActors.Length!=(binding.Quest==6422?3:binding.Quest==12176?1:0)
            ||proof.PrerequisiteActors.Any(actor=>actor is <402 or ushort.MaxValue||actor==input.Actor)
            ||proof.PrerequisiteActors.Distinct().Count()!=proof.PrerequisiteActors.Length)
            throw new InvalidDataException("Script terminal receipt differs from its strict zero-reward source");
        for(int i=0;i<proof.PrerequisiteActors.Length;i++)
        {
            var dependency=readDependency(proof.PrerequisiteActors[i]);
            if(dependency.Input.Actor!=proof.PrerequisiteActors[i])throw new InvalidDataException("Script terminal dependency actor differs from its proof");
            if(binding.Quest==12176)
            {
                RequireWisdomBattle(dependency.Input,dependency.Result,dependency.Receipt,input.RunId,input.OwnerGuid,input.Epoch,input.Character,input.ResourceHash,receipt.Revision);
                continue;
            }
            RequireDependency(dependency.Input,dependency.Result,dependency.Receipt,i,input.Dungeon,input.RunId,input.OwnerGuid,
                input.Epoch,input.Character,input.MapId,input.Maps,input.ResourceHash,receipt.Revision);
        }
    }
    private static void RequireWisdomBattle(LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,LocalRewardReceipt receipt,
        Guid run,Guid owner,long epoch,ushort character,string hash,long beforeRevision)
    {
        if(!LocalDungeonCombatRules.SupportedDeathSource(input)||input.Dungeon!=100000197||input.MazeIndex!=0
            ||input.RoomX!=2||input.RoomY!=0||input.MapId!=100000485||!input.Maps.SequenceEqual([100000485U])
            ||input.Code!=109011083||input.Level!=135||input.Type!=0||input.Dummy||!input.BlocksRoom||input.AiScriptIndex is not null
            ||input.RunId!=run||input.OwnerGuid!=owner||input.Epoch!=epoch||input.Character!=character||input.ResourceHash!=hash
            ||input.ScriptTerminal is not null||input.CleanupBossActor!=0||input.StormCleanup is not null
            ||result.Actor!=input.Actor||!result.RoomCleared||result.DungeonCleared||!result.Maps.SequenceEqual(input.Maps)
            ||receipt.Revision<=0||receipt.Revision>=beforeRevision)
            throw new InvalidDataException("Wisdom story terminal lacks an earlier committed battle clear");
    }
    private static void RequireDependency(LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,LocalRewardReceipt receipt,
        int index,uint dungeon,Guid run,Guid owner,long epoch,ushort character,uint map,ImmutableArray<uint> maps,string hash,long beforeRevision)
    {
        if(!LocalDungeonCombatRules.SupportedDeathSource(input)||input.Code!=Prerequisites[index]||input.AiScriptIndex!=(byte)index||input.Type!=0||input.Dummy||!input.BlocksRoom
            ||input.Dungeon!=dungeon||input.RunId!=run||input.OwnerGuid!=owner||input.Epoch!=epoch||input.Character!=character
            ||input.MazeIndex!=0||input.RoomX!=1||input.RoomY!=0||input.MapId!=map||!input.Maps.SequenceEqual(maps)
            ||input.ResourceHash!=hash||input.CleanupBossActor!=0||input.ScriptTerminal is not null
            ||input.ExperienceAward!=0||result.ExperienceAward!=0||!result.Drops.IsEmpty||result.DropRuleHash.Length!=0
            ||result.Actor!=input.Actor||!result.Maps.SequenceEqual(maps)
            ||receipt.Revision<=0||receipt.Revision>=beforeRevision||!receipt.Grants.IsEmpty)
            throw new InvalidDataException("Script terminal lacks an earlier matching APC death");
    }
}
