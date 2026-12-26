using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public interface ILocalDungeonExperienceCatalog
{
    uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier);
    uint Reward(LocalDungeonDefinition dungeon,uint monsterLevel,uint playerLevel,uint type)
        =>Reward(monsterLevel,playerLevel,type,dungeon.ExperienceMultiplier);
    uint Reward(LocalDungeonDefinition dungeon,LocalDungeonMonster monster,uint playerLevel)
        =>Reward(dungeon,monster.Level,playerLevel,LocalDungeonNamedExperienceRules.IsNamed(dungeon,monster)?2U:monster.Type);
    string Hash { get; }
}
public sealed record LocalDungeonDeathCommand(uint ActorKey,ushort ReportedOwnerKey,ImmutableArray<byte> CompleteBody) : SessionCommand
{
    // All members of a shared run plan the same report, even across a time limit.
    internal DateTimeOffset ReceivedAt { get; } = DateTimeOffset.UtcNow;
    // Only Game's authorized GM wrapper may synthesize this separate event source.
    internal bool GmAuthorized { get; init; }
    internal LocalEvildomWarCombatWitness? EvildomParty {get;init;}
}
public sealed record LocalDungeonDeathBatchCommand(ImmutableArray<LocalDungeonDeathCommand> Items) : SessionCommand;
public sealed record LocalDungeonDeathBatchOutcome(
    ImmutableArray<LocalDungeonCombatOutcome> Items,
    LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,
    LocalDungeonState Run,
    bool Apply=false) : IModuleOutcome
{
    public string Status=>Apply?"Accepted":Items.IsDefaultOrEmpty?"Empty":Items[0].Status;
    public ImmutableArray<IModuleState> StateChanges=>!Apply?[]
        :Items.Length==1?Items[0].StateChanges
        :Assets is null?[]:[Account,Assets,Run];
}
public sealed record LocalDungeonPendingCleanup(byte X,byte Y,uint MapId,ImmutableArray<byte> CompleteBody);
public sealed record LocalDungeonDrainCleanupCommand(Guid RunId,ushort Actor) : SessionCommand;
public sealed record LocalDungeonDeathReceiptInput(string Source,string Version,string Account,Guid OwnerGuid,long Epoch,
    ushort Character,Guid RunId,uint Dungeon,byte MazeIndex,byte RoomX,byte RoomY,uint MapId,ImmutableArray<uint> Maps,
    ushort Actor,uint Code,byte Level,byte Type,bool BlocksRoom,string ResourceHash,decimal ExperienceMultiplier,
    byte RewardLevel,string ExperienceHash,uint ExperienceAward,byte Class,ushort Opcode,string Body)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalEvildomWarCombatWitness? EvildomParty {get;init;}
    // Omitted for ordinary v1 receipts so their original complete input remains stable.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort CleanupBossActor { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort CompanionActor { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonSummonKill? SummonedActor {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public byte? AiScriptIndex {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Dummy {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalScriptTerminalProof? ScriptTerminal {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalStormLaneCleanupProof? StormCleanup {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangAltarObservation? WeiyangAltar {get;init;}
}
public sealed record LocalDungeonDeathReceiptResult(ushort Actor,uint ExperienceAward,bool RoomCleared,bool DungeonCleared,
    ImmutableArray<uint> Maps,uint ClearElapsedMilliseconds,ImmutableArray<uint> Totals)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalWatcherGaugeProof? WatcherGauge {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAdventureExperienceCredit? AdventureCredit {get;init;}

    public ImmutableArray<LocalDungeonGroundDrop> Drops { get; init; }=[];
    public string DropRuleHash { get; init; }="";
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangStaticChestProof? WeiyangStaticChest {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalQuestDropReceipt? QuestDrop {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAwakeningMaterialDropProof? MaterialPolicy {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalOculusBossDropProof? OculusBossPolicy {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonLuckProof? Luck {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonApcDropProof? ApcIndependentPolicy {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonFirstHuntProof? FirstHunt {get;init;}
    // Only the validated receipt reader supplies this provenance. Keep the
    // original durable result grammar stable for ordinary and cleanup deaths.
    [JsonIgnore]
    public ushort CleanupBossActor { get; init; }
    [JsonIgnore]
    public bool ScriptedRemoval {get;init;}
    [JsonIgnore]
    public bool UnattributedDeath {get;init;}
}
public enum LocalDungeonCombatStatus { Accepted,Replay,Rejected,Deferred,Observed }
public sealed record LocalDungeonDeathConflict(string ReceiptKey,string CommittedInput,string AttemptedInput,bool ActorWasDead);
public sealed record LocalDungeonCombatOutcome(LocalDungeonCombatStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,LocalDungeonState Run,ushort Actor=0,uint ExperienceAward=0,
    bool QuestChanged=false,bool LeveledUp=false,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public bool QuestItemsChanged {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonDeathConflict? DeathConflict {get;init;}
    public LocalPetGrowthNotification? PetGrowth {get;init;}
    public bool DungeonClearCommitted {get;init;}
    public uint? PassiveObjectCode {get;init;}
    public ImmutableArray<LocalDungeonGroundDrop> Drops { get; init; }=[];
    public string DropRuleHash { get; init; }="";
    public string ProvenanceVersion { get; init; }=LocalDungeonCombatRules.Version;
    public LocalOculusState? Oculus { get; init; }
    public long AbaddonMailId {get;init;}
    public LocalSuddenDungeonMissionRewardOutcome? SuddenMissionReward {get;init;}
    public LocalRaidExecutionState? RaidExecution {get;init;}
    public ImmutableArray<StageExecutionPlan> RaidPlans {get;init;}=[];
    public LocalRaidDungeonState? RaidDungeon {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Result==LocalDungeonCombatStatus.Deferred?[Run]:!Apply||Assets is null?[]
        :Oculus is {} party?[Account,Assets,Run,party]:RaidExecution is {} raidExecution
            ?RaidDungeon is {} raidDungeon?[Account,Assets,Run,raidExecution,raidDungeon]:[Account,Assets,Run,raidExecution]:[Account,Assets,Run];
}
public sealed class LocalDungeonPreparedEffect(IPreparedLocalAssetsWrite write,CommandEffect success,CommandEffect rolledBack) : IPreparedCommandEffect
{
    public CommandEffect Success { get; }=success;
    public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){write.Dispose();return rolledBack;}}
    public void Dispose()=>write.Dispose();
}
