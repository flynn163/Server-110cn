using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalRaidSharedRuntimePhase { DebitPending,Running,Ended }
public enum LocalRaidSharedMemberLife { Waiting,Loading,Ready,Dead,Exited }
public enum LocalRaidSharedRuntimeStatus { Reserved,ReservationReplay,Activated,ActivationReplay,Aborted,Selected,SelectionReplay,
    Entered,EntryReplay,Loaded,LoadReplay,Moved,MoveReplay,MonsterDied,DeathReplay,PlayerDied,Returned,ReturnReplay,
    Retired,RetireReplay,ClockAdvanced,ClockSkipped,SourceSymbolApplied,Read,Rejected,RevivalReserved,RevivalReservationReplay,
    RevivalReplay,Revived,RevivalAborted,RewardSettled,RewardReplay,AttemptClosed,AttemptCloseReplay,
    Rejoined,RejoinReplay,PhaseBreakSkipped,PreyTargetUpdated,PreyTargetReplay,FiendwarAreaMoved,FiendwarAreaMoveReplay }
public enum LocalRaidSharedRuntimeEventKind { Activation,Enter,MapEntered,MonsterDeath,Clear,PlayerDeath,Return,Retire,Clock,SourceSymbol,Revival,PersonalScene,SirocoTerminal,MemberLoaded,MemberDisconnected,MemberRejoined,PhaseBreakSkipped,FiendwarMoveArea }
public sealed record LocalRaidDisconnectedMember(LocalPlayerIdentity LastIdentity,ushort Uid,byte GroupNumber,byte PreySlotCode,
    long DisconnectedAtTick,long DeadlineTick,DateTimeOffset DisconnectedAtUtc,DateTimeOffset DeadlineUtc);
public sealed record LocalRaidDisconnectedSlotView(Guid RaidId,ushort RaidIndex,int ChannelId,byte ChannelType,byte RaidType,ushort RemainSeconds);
public sealed record LocalRaidSharedRunFence(Guid RaidId,long RuntimeGeneration,long PhaseGeneration,Guid PartyId,
    Guid RunId,long RoomGeneration,string SourceIdentity,string LayoutHash);
public abstract record LocalRaidSharedRuntimeInput
{
    private protected LocalRaidSharedRuntimeInput() { }
    // Supplied by the actual player GameSession dispatcher, never decoded from wire bytes.
    public long DispatchOrdinal {get;init;}
}
public sealed record LocalRaidSharedSelectInput(Guid RaidId,long RuntimeGeneration,uint Dungeon,ushort Sequence):LocalRaidSharedRuntimeInput;
public sealed record LocalRaidSharedPreyTargetInput(Guid RaidId,long RuntimeGeneration,uint Action,uint PartySlot,uint AreaKey,ushort Sequence):LocalRaidSharedRuntimeInput;
public sealed record LocalRaidSharedFiendwarMoveAreaInput(Guid RaidId,long RuntimeGeneration,int ToArea,ushort Sequence):LocalRaidSharedRuntimeInput;
public sealed record LocalRaidSharedEnterInput(LocalRaidSharedRunFence Fence,ushort Sequence):LocalRaidSharedRuntimeInput;
public sealed record LocalRaidSharedLoadedInput(LocalRaidSharedRunFence Fence,ushort Sequence):LocalRaidSharedRuntimeInput;
public sealed record LocalRaidSharedMoveInput(LocalRaidSharedRunFence Fence,byte X,byte Y,ushort Sequence):LocalRaidSharedRuntimeInput
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<byte> RoomExtension {get;init;}
}
public sealed record LocalRaidSharedDeathReport(ushort Owner,ImmutableArray<byte> CompleteBody);
public sealed record LocalRaidSharedMonsterDeathInput(LocalRaidSharedRunFence Fence,ushort Actor,ushort Sequence):LocalRaidSharedRuntimeInput
{
    public LocalRaidSharedDeathReport? Report {get;init;}
    public uint RawActorKey {get;init;}
    public bool IsObjectDestroy {get;init;}
}
public sealed record LocalRaidSharedSourceSymbolInput(LocalRaidSharedRunFence Fence,uint Key,uint Value,byte Mode,ushort Sequence):LocalRaidSharedRuntimeInput;
public sealed record LocalRaidSharedPlayerDeathInput(LocalRaidSharedRunFence Fence,ushort Sequence):LocalRaidSharedRuntimeInput;
public sealed record LocalRaidBoardWarp(uint Dungeon,int X,int Y,ImmutableArray<byte> Spawn,bool KeepState);
public sealed record LocalRaidSharedReturnInput(LocalRaidSharedRunFence Fence,ushort Sequence):LocalRaidSharedRuntimeInput
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ConfirmedRetreat {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AreaTransition {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalRaidBoardWarp? BoardWarp {get;init;}
}
public sealed record LocalRaidSharedRunMember(LocalPlayerIdentity Identity,byte Slot,LocalRaidSharedMemberLife Life)
{
    public long? DeathAtTick {get;init;}
    public uint DeathCycle {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalRaidSharedPersonalScene? PersonalScene {get;init;}
}
public sealed record LocalRaidSharedRun(Guid PartyId,ushort PartyIndex,byte GroupNumber,LocalPlayerIdentity Leader,Guid RunId,
    LocalRaidDungeonDefinition Prepared,uint Seed,ushort ActorFirst,int ActorHighWater,LocalDungeonPhase Phase,
    LocalDungeonRoom Room,long RoomGeneration,bool Entered,bool Cleared,
    ImmutableArray<LocalRaidSharedRunMember> Members,ImmutableHashSet<ushort> DeadActors,
    ImmutableHashSet<(byte X,byte Y)> Visited)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableArray<byte> DoorSpawn {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalRaidBoardWarp? BoardWarp {get;init;}
    public bool Occupies=>Entered&&Members.Any(member=>member.Life!=LocalRaidSharedMemberLife.Exited);
    public long StartedAtTick {get;init;}
    public long RoomEnteredAtTick {get;init;}
    public byte PreyBoardingSide {get;init;}
    public long? ClearedAtTick {get;init;}
    public LocalRaidSharedRunSourceState? Source {get;init;}
    public LocalRaidSharedSirocoTerminalWitness? SourceQualifiedTerminal {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalRaidSharedPendingSirocoTerminal? PendingSirocoTerminal {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableDictionary<ushort,LocalChannelState> EnteredScenes {get;init;}=ImmutableDictionary<ushort,LocalChannelState>.Empty;
    public LocalRaidSharedRevivalBudget? RevivalBudget {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AreaTransition {get;init;}
}
public sealed record LocalRaidSharedRuntimeEvent(long Cursor,LocalRaidSharedRuntimeEventKind Kind,Guid? RunId,
    LocalPlayerIdentity? Actor,ushort? Monster,ImmutableArray<StageExecutionPlan> Plans)
{
    public ImmutableArray<LocalRaidSharedSourceEffect> SourceEffects {get;init;}=[];
    public LocalRaidSharedRun? RunAfter {get;init;}
    public ImmutableArray<LocalRaidSharedRun> RunsAfter {get;init;}=[];
    public long RoomGeneration {get;init;}
    public long PhaseGeneration {get;init;}
    public LocalRaidSharedDeathReport? NativeDeathReport {get;init;}
    public LocalRaidSharedSirocoTerminalWitness? SourceQualifiedTerminal {get;init;}
    public LocalRaidSharedPersonalScene? PersonalScene {get;init;}
}
public sealed record LocalRaidSharedInputCursor(ushort Sequence,string Fingerprint)
{
    public long DispatchOrdinal {get;init;}
}
public sealed record LocalRaidSharedRuntimeReservation(Guid ReservationId,Guid RequestId,LocalSharedRaid Raid,
    ImmutableArray<LocalSharedRaidParty> Parties,LocalRaidLobbyDefinition Lobby,StageProgram Program,
    LocalRaidInitializationImage InitializationImage,StageExecutionState InitialStage,LocalRaidMechanicsSnapshot InitialMechanics);
public sealed record LocalRaidSharedRuntime(Guid RaidId,long Generation,long Version,LocalRaidSharedRuntimePhase Phase,
    LocalRaidSharedRuntimeReservation Reservation,StageExecutionState Stage,LocalRaidMechanicsSnapshot Mechanics,
    LocalRaidRuntimeOrigin Origin,LocalRaidSharedAdmissionReceipt? Admission,
    ImmutableDictionary<Guid,LocalRaidSharedRun> Runs,ImmutableHashSet<LocalPlayerIdentity> RetiredBindings,
    ImmutableArray<LocalRaidSharedRuntimeEvent> History,long NextCursor)
{
    public LocalRaidSharedParticipation Participation {get;init;}=LocalRaidSharedParticipation.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    internal ImmutableArray<(LocalPlayerIdentity Identity,byte Side)> PreyBoarders {get;init;}=[];
    // The admission proof stays immutable. Camp changes only replace the
    // formation for future attempts and team-count-dependent mechanics.
    internal ImmutableArray<LocalSharedRaidParty> CampParties {get;init;}
    internal ImmutableArray<LocalSharedRaidParty> CombatParties=>CampParties.IsDefault?Reservation.Parties:CampParties;
    internal LocalRaidSharedRun? RunFor(LocalPlayerIdentity player)
    {
        // A member can board a different party after returning from an earlier attempt.
        var attempts=Runs.Values.Where(run=>run.Members.Any(row=>row.Identity==player));
        return attempts.OrderByDescending(run=>run.Members.Any(row=>row.Identity==player&&row.Life!=LocalRaidSharedMemberLife.Exited))
            .ThenByDescending(run=>run.StartedAtTick).ThenByDescending(run=>run.ActorFirst).FirstOrDefault();
    }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool TimedOut=>Phase==LocalRaidSharedRuntimePhase.Ended
        &&History.Any(row=>row.SourceEffects.Any(effect=>effect is LocalRaidSharedEndedEffect
            {Reason:LocalRaidSharedEndReason.PhaseTimeLimit or LocalRaidSharedEndReason.TotalTimeLimit}));
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalTownPoint? OpenPreyDeck=>Phase==LocalRaidSharedRuntimePhase.Running&&Stage.Scope.RaidType==3
        &&(Stage.Scope.StageIndex>0||Mechanics.SharedSource is {PreparationStarted:true})?Reservation.Lobby.PreyDeck:null;
    public ImmutableDictionary<byte,LocalRaidSharedPhaseCompletion> CompletedPhases {get;init;}
        =ImmutableDictionary<byte,LocalRaidSharedPhaseCompletion>.Empty;
    public ImmutableDictionary<byte,string> SettledRewardPhases {get;init;}=ImmutableDictionary<byte,string>.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableDictionary<byte,LocalRaidRewardCompletion> SettledCompletions {get;init;}
        =ImmutableDictionary<byte,LocalRaidRewardCompletion>.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableDictionary<string,LocalRaidDisconnectedMember> DisconnectedMembers {get;init;}
        =ImmutableDictionary<string,LocalRaidDisconnectedMember>.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableDictionary<byte,int> PreyPartyTargets {get;init;}=ImmutableDictionary<byte,int>.Empty;
    public string? AttemptCloseManifest {get;init;}
    public ImmutableDictionary<LocalPlayerIdentity,LocalRaidSharedInputCursor> InputCursors {get;init;}
        =ImmutableDictionary<LocalPlayerIdentity,LocalRaidSharedInputCursor>.Empty;
    public int PhaseCoinsUsed {get;init;}
}
public sealed record PreyDeckEntryDecision(Guid PartyId,int FromArea,int ToArea,long ArrivalUnixSeconds,
    int Waypoint,int Dungeon,int? Target,string Positions,string Reason);

public sealed record LocalRaidSharedRuntimeOutcome(LocalRaidSharedRuntimeStatus Result,bool Changed,long SharedVersion,
    LocalRaidSharedRuntime? Runtime,LocalRaidSharedRuntimeReservation? Reservation=null,LocalRaidSharedRun? Run=null,
    ImmutableArray<LocalPlayerIdentity> Recipients=default,string? Reason=null)
{
    public ImmutableArray<PreyDeckEntryDecision> DeckDecisions {get;init;}=[];
    public LocalSharedRaid? Raid {get;init;}
    public LocalSharedRaidParty? Party {get;init;}
    public ImmutableArray<LocalSharedRaidParty> Parties {get;init;}=[];
    public LocalRaidSharedRevivalClaim? RevivalClaim {get;init;}
}

/// <summary>Source adapters are required consumers, not a readiness flag supplied by a client.</summary>
public interface ILocalRaidSharedRuntimeServices
{
    TimeProvider Time {get;}
    StageProgram GetProgram(byte raidType);
    StageProgram GetProgram(byte raidType,LocalRaidMode mode)=>mode==LocalRaidMode.Normal?GetProgram(raidType)
        :throw new InvalidDataException("This runtime service does not support the requested mode");
    LocalRaidDungeonDefinition GetDungeon(byte raidType,byte stage,uint dungeon);
    LocalRaidDungeonDefinition GetDungeon(byte raidType,byte stage,uint dungeon,uint seed)=>GetDungeon(raidType,stage,dungeon).ForSeed(seed);
    LocalRaidDungeonDefinition GetDungeon(byte raidType,LocalRaidMode mode,byte stage,uint dungeon)=>mode==LocalRaidMode.Normal?GetDungeon(raidType,stage,dungeon)
        :throw new InvalidDataException("This runtime dungeon service does not support the requested mode");
    LocalRaidDungeonDefinition GetDungeon(byte raidType,LocalRaidMode mode,byte stage,uint dungeon,uint seed)
        =>mode==LocalRaidMode.Normal?GetDungeon(raidType,stage,dungeon,seed):GetDungeon(raidType,mode,stage,dungeon).ForSeed(seed);
    bool Supports(LocalRaidSharedRuntimeEventKind kind,StageProgram program,LocalRaidDungeonDefinition? dungeon);
    LocalRaidMechanicsPlanner CreatePlanner(LocalRaidSharedPlanningContext context);
    ImmutableArray<StageOwnerFact> Facts(LocalRaidSharedPlanningContext context);
    bool Consumes(StageRuntimeRequest request);
    LocalRaidSharedSourceMaterialization MaterializeExternal(LocalRaidSharedPlanningContext context,StageExecutionPlan plan,
        LocalRaidMechanicsSnapshot materializedMechanics);
    long? NextDue(LocalRaidSharedRuntime runtime);
}
public sealed record LocalRaidSharedPlanningContext(LocalRaidSharedRuntimeEventKind Kind,StageProgram Program,
    StageExecutionState Stage,LocalRaidMechanicsSnapshot Mechanics,LocalRaidSharedRuntime? Runtime,
    LocalRaidSharedRun? BeforeRun,LocalRaidSharedRun? ProposedRun,LocalPlayerIdentity? Member,ushort? Monster,
    Guid EvidenceId,long Tick,DateTimeOffset Utc,long TimestampFrequency)
{
    public LocalRaidSharedSourceSymbolInput? SourceSymbol {get;init;}
    public LocalRaidSharedSirocoTerminalWitness? SirocoTerminal {get;init;}
    public LocalRaidSharedDeathReport? NativeDeathReport {get;init;}
    public ImmutableArray<int> FiendwarChangedAreas {get;init;}
}

/// <summary>Only a successful outer Commit or an exact durable all-member read constructs this confirmation.</summary>
public sealed class LocalRaidSharedCommittedAdmission
{
    private LocalRaidSharedCommittedAdmission(LocalRaidSharedAdmissionRequest request,LocalRaidSharedAdmissionReceipt receipt)
    {Request=request;Receipt=receipt;}
    public LocalRaidSharedAdmissionRequest Request {get;}
    public LocalRaidSharedAdmissionReceipt Receipt {get;}
    public static LocalRaidSharedCommittedAdmission Commit(LocalRaidSharedAdmissionRequest request,IPreparedLocalRaidSharedAdmissionWrite write)
        =>Commit(request,write,null);
    internal static LocalRaidSharedCommittedAdmission Commit(LocalRaidSharedAdmissionRequest request,IPreparedLocalRaidSharedAdmissionWrite write,Action? committing)
    {
        ArgumentNullException.ThrowIfNull(write);
        LocalRaidSharedAdmissionRules.ValidateReceipt(request,write.Receipt);
        committing?.Invoke();
        try{write.Commit();return new(request,write.Receipt);}
        catch(LocalEntryPersistenceException error){throw new LocalRaidSharedAdmissionRolledBackException(new(request,write.Receipt),error);}
    }
    internal static LocalRaidSharedCommittedAdmission Commit(LocalRaidSharedAdmissionPlan plan,IPreparedLocalRaidSharedAdmissionWrite write,Action? committing)
    {
        ArgumentNullException.ThrowIfNull(plan);ArgumentNullException.ThrowIfNull(write);
        LocalRaidSharedAdmissionRules.ValidateReceipt(plan,write.Receipt);
        committing?.Invoke();
        try{write.Commit();return new(plan.Request,write.Receipt);}
        catch(LocalEntryPersistenceException error){throw new LocalRaidSharedAdmissionRolledBackException(new(plan.Request,write.Receipt),error);}
    }
    public static async Task<LocalRaidSharedCommittedAdmission?> ResolveAsync(ILocalRaidSharedAdmissionStore store,
        LocalRaidSharedAdmissionRequest request,CancellationToken token=default)
    {
        var receipt=store is ILocalRaidSharedDurableReceiptReader historical
            ?await historical.ReadCommittedAdmissionAsync(request,token):await store.ReadSharedRaidAdmissionAsync(request,token);
        if(receipt is null)return null;
        LocalRaidSharedAdmissionRules.ValidateReceipt(request,receipt,token);return new(request,receipt);
    }
}
/// <summary>Only an actually executed outer Commit's proved rollback releases its matching reservation.</summary>
public sealed class LocalRaidSharedAdmissionRollback
{
    internal LocalRaidSharedAdmissionRollback(LocalRaidSharedAdmissionRequest request,LocalRaidSharedAdmissionReceipt receipt)
    {Request=request;Receipt=receipt;}
    private LocalRaidSharedAdmissionRollback(LocalRaidSharedRuntimeReservation reservation)=>UncommittedReservation=reservation;
    internal static LocalRaidSharedAdmissionRollback Uncommitted(LocalRaidSharedRuntimeReservation reservation)=>new(reservation);
    internal LocalRaidSharedRuntimeReservation? UncommittedReservation {get;}
    public LocalRaidSharedAdmissionRequest? Request {get;}
    public LocalRaidSharedAdmissionReceipt? Receipt {get;}
}
public sealed class LocalRaidSharedAdmissionRolledBackException:Exception
{
    internal LocalRaidSharedAdmissionRolledBackException(LocalRaidSharedAdmissionRollback proof,Exception cause)
        :base("The outer shared admission write proved rollback",cause)=>Proof=proof;
    public LocalRaidSharedAdmissionRollback Proof {get;}
}
