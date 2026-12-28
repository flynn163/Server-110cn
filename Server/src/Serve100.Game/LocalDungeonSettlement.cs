using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalDungeonSettlementState(Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    ushort BossActor,bool ResultSent=false,bool LayoutSent=false,bool EmptyCardRevealed=false) : IModuleState
{
    public static LocalDungeonSettlementState Empty { get; }=new(Guid.Empty,0,0,Guid.Empty,0);
    public byte? ExitOption { get; init; }
    public string? ExitBody { get; init; }
    public uint ExitDungeon { get; init; }
    public int ExitGate { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte ExitDifficulty { get; init; }
    // 结算界面按空格(Next-Task)会在 C72(1,1,1) 后紧跟发送外层确认 C72(1,3,1)；
    // 使用进程内一次性标记记录，既不改变 ExitConfirmed 的只读 StateChanges 契约，又能准确区分空格进图与 F11 手动选图。
    [JsonIgnore] private int _nextTaskConfirmed;
    internal void MarkNextTaskConfirmed() => Interlocked.Exchange(ref _nextTaskConfirmed, 1);
    internal bool ConsumeNextTaskConfirmed() => Interlocked.Exchange(ref _nextTaskConfirmed, 0) == 1;
    public bool PaidCardRevealed { get; init; }
    public bool TournamentExit {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool WeiyangExit {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool WeiyangReservedReturn {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool WeiyangSelectorPrepared {get;init;}
    public bool OculusMovieCompleted {get;init;}
    public long? FreeCardOpenedAt {get;init;}
    public bool FreeCardTimeoutBlocked {get;init;}
    public bool CardSkipReported {get;init;}
    // Entry recovery can set ResultSent from a durable receipt before this session receives C46.
    [JsonIgnore] internal bool PlayResultReported {get;init;}
    public bool Current(LocalAccountSnapshot account,LocalDungeonState run)=>Owner==account.OwnerGuid && Epoch==account.Epoch
        && CharacterId==account.Selected?.Id && RunId==run.RunId && run.Current(account);
    public bool Exited(LocalAccountSnapshot account,LocalDungeonState run)=>Owner==account.OwnerGuid && Epoch==account.Epoch
        && CharacterId==account.Selected?.Id && ExitOption is not null && run.Phase==LocalDungeonPhase.Idle;
}
public sealed record LocalDungeonBossConfirmationCommand(ushort Actor,ushort ReportedOwnerKey,ImmutableArray<byte> CompleteBody) : SessionCommand
{public ushort Sequence {get;init;} internal bool PartyMirror {get;init;}}
public sealed record LocalDungeonCinematicClearCommand : SessionCommand;
public sealed record LocalDungeonTryConfirmPendingCommand : SessionCommand;
public sealed record LocalDungeonDrainWeiyangResultCommand(Guid RunId) : SessionCommand;
public sealed record LocalDungeonPendingConfirmation(ushort Actor,ImmutableArray<byte> CompleteBody)
{public ushort Sequence {get;init;} internal bool PartyMirror {get;init;}}
public sealed record LocalDungeonPendingConfirmationState(Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    byte RoomX,byte RoomY,uint MapId,string ResourceHash,uint DeathCycle,ImmutableArray<LocalDungeonPendingConfirmation> Confirmations) : IModuleState
{
    public static LocalDungeonPendingConfirmationState Empty { get; }=new(Guid.Empty,0,0,Guid.Empty,0,0,0,"",0,[]);
    public LocalDungeonPlayResultCommand? WeiyangResult {get;init;}
    public bool Current(LocalAccountSnapshot account,LocalDungeonState run,bool allowLoading=false)=>(!Confirmations.IsDefaultOrEmpty
            ||WeiyangResult is not null&&run.WeiyangEntry is not null)
        && !Confirmations.IsDefault && Confirmations.Length<=byte.MaxValue && Owner==account.OwnerGuid && Epoch==account.Epoch
        && CharacterId==account.Selected?.Id && RunId==run.RunId && RunId!=Guid.Empty && run.Current(account)
        && (run.Phase==LocalDungeonPhase.Ready||allowLoading&&run.Phase==LocalDungeonPhase.Loading) && DeathCycle==run.DeathCycle
        && account.Selected is {Gameplay.Initialized:true} selected && (run.Death is null&&selected.Gameplay.Progression.Hp>0
            ||run.Death is not null&&LocalGuildPartyDungeonCombatRules.Member(run,selected.Id))
        && run.Definition?.ResourceHash==ResourceHash && (run.Definition is null?null:LocalDungeonSettlementRules.EffectiveSettlementRoom(run)) is {} room
        && room.X==RoomX && room.Y==RoomY && room.MapId==MapId;
}
public sealed record LocalDungeonPlayResultCommand(byte RankPoint,ImmutableArray<byte> CompleteBody) : SessionCommand
{public ushort Sequence {get;init;}}
public sealed record LocalOculusMovieCompletedCommand : SessionCommand;
public sealed record LocalDungeonCardScrollCommand : SessionCommand
{
    public bool Client110Bridge { get; init; }
}
public sealed record LocalDungeonCardLayoutCommand : SessionCommand
{
    public bool Client110Bridge { get; init; }
}
public sealed record LocalDungeonCardSkipCommand : SessionCommand
{
    public bool Client110Bridge { get; init; }
}
public sealed record LocalDungeonFreeCardCommand(byte Member=0,bool Automatic=false,ImmutableArray<byte> CompleteBody=default) : SessionCommand
{
    public bool Client110Bridge { get; init; }
}
public sealed record LocalDungeonCardTimeoutCommand(Guid RunId,long OpenedAt) : SessionCommand
{
    public bool Client110Bridge { get; init; }
}
public sealed record LocalDungeonPaidCardCommand(byte Member,ImmutableArray<byte> CompleteBody) : SessionCommand;
public sealed record LocalDungeonSettlementExitCommand(byte Action,byte Option,ImmutableArray<byte> CompleteBody) : SessionCommand
{
    public bool WeiyangReservedReturn {get;init;}
}
public enum LocalDungeonSettlementStatus { Entered,EntryReplay,Completed,ResultReplay,Scroll,Layout,FreeCard,EmptyPaidCard,ChoicePreview,Exited,ExitReplay,Rejected,LeaseLost,PersistenceFailure,ObjectConfirmed,PendingConfirmation,ConfirmationSkipped,PaidCard,ExitConfirmed,MovieCompleted,MovieReplay,CardTimeoutSkipped,RetiredWindow,NoResult,CardTimeoutBlocked,CardSkipObserved,WeiyangCompleted,ResultDeferred }
public sealed record LocalDungeonSettlementReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    uint Dungeon,byte Maze,uint BossMap,ushort BossActor,string ResourceHash,uint ElapsedMilliseconds,
    ImmutableArray<uint> MonsterExperienceTotals,string Body)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<LocalDungeonNamedExperience>? NamedExperience {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalOculusClearQualification? Oculus { get; init; }
}
public sealed record LocalDungeonSettlementReceiptResult(uint ElapsedMilliseconds,byte RankPoint,ImmutableArray<uint> MonsterExperienceTotals,
    uint ClearExperienceAward=0,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]LocalDungeonCardRewardPlan? FreeCardReward=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]LocalDungeonPaidCardRewardPlan? PaidCardReward=null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalGuildDungeonSettlementReward? GuildReward {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAdventureExperienceCredit? AdventureCredit {get;init;}

    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint RankExperienceAward {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint BlackDiamondClearExperienceAward {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint GuildClearExperienceAward {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint RentalPointsAward {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<LocalDungeonNamedExperience>? NamedExperience {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonSpecialRewardPlan? SpecialReward { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalOculusClearRewardPlan? OculusReward { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonCompletionRewardPlan? CompletionReward { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonClearExperienceProof? ClearExperience { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAbaddonFixedReward? AbaddonReward {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAbaddonMail? AbaddonMail {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAbaddonClearTimes? AbaddonTimes {get;init;}
}
public sealed record LocalDungeonFreeCardReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    string ResultKey,byte Member,LocalDungeonCardRewardPlan Reward)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonSpecialRewardPlan? SpecialReward { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonCompletionRewardPlan? CompletionReward { get; init; }
}
public sealed record LocalDungeonFreeCardReceiptResult(uint Gold)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonCardLuckClaim? Luck {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public long? OverflowMailId {get;init;}
}
public sealed record LocalDungeonPaidCardReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    string ResultKey,byte Member,string Body);
public sealed record LocalDungeonPaidCardReceiptResult(uint Cost,uint Gold,uint ItemCount)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonCardLuckClaim? Luck {get;init;}
}
public sealed record LocalDungeonPaidRewardReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    string ResultKey,byte Member,string Body,LocalDungeonPaidCardRewardPlan Reward);
public sealed record LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus Result,LocalAccountSnapshot Account,
    LocalDungeonState Run,LocalDungeonSettlementState? Settlement,[property:JsonIgnore]LocalAssetsSnapshot? Assets=null,
    LocalDungeonSettlementReceiptResult? Receipt=null,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public byte NoResultRankPoint {get;init;}
    [JsonIgnore] public bool RepeatedPlayResult {get;init;}
    public LocalDungeonRechallengeStatus? Rechallenge {get;init;}
    public ushort? MenuFatigue { get; init; }
    public bool HopeMissionClaimed {get;init;}
    public LocalRevivalOutcome? Return { get; init; }
    public ushort ConfirmationActor { get; init; }
    public LocalDungeonPendingConfirmationState? PendingConfirmation { get; init; }
    public LocalOculusState? Oculus { get; init; }
    public ImmutableArray<(uint DungeonId, sbyte WireLevel)> UnlockedDungeonPermissions { get; init; } = [];
    public string Status=>Result.ToString();
    [JsonIgnore]
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            // Successful read-only replies may refresh a verified receipt memo.
            // Failures never publish snapshots or alter the settlement state.
            if(!Apply)return Assets is not null&&Result is LocalDungeonSettlementStatus.ChoicePreview
                or LocalDungeonSettlementStatus.Scroll or LocalDungeonSettlementStatus.Layout
                or LocalDungeonSettlementStatus.ObjectConfirmed or LocalDungeonSettlementStatus.NoResult
                or LocalDungeonSettlementStatus.ExitReplay or LocalDungeonSettlementStatus.ExitConfirmed
                or LocalDungeonSettlementStatus.RetiredWindow or LocalDungeonSettlementStatus.CardSkipObserved
                or LocalDungeonSettlementStatus.PendingConfirmation or LocalDungeonSettlementStatus.EntryReplay
                or LocalDungeonSettlementStatus.WeiyangCompleted or LocalDungeonSettlementStatus.ResultDeferred
                or LocalDungeonSettlementStatus.MovieReplay?[Assets]:[];
            ImmutableArray<IModuleState> changes=Settlement is null
                ?Assets is not null&&Result is LocalDungeonSettlementStatus.PendingConfirmation or LocalDungeonSettlementStatus.ResultDeferred?[Assets]:[]
                :Return is {} returned
                ? (Settlement.ExitOption is 0 or 1 ? returned.StateChanges.Add(LocalTownRecovery.Empty) : returned.StateChanges).Add(Settlement)
                : Assets is null?[Settlement]:[Account,Assets,Settlement];
            if(PendingConfirmation is {} pending)changes=changes.Add(pending);
            return Oculus is {} oculus?changes.Add(oculus):changes;
        }
    }
}
