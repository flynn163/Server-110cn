using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalRaidApplyCommand(ushort TargetLeaderUid,uint SummaryRaw,ushort AuxiliaryRaw):SessionCommand;
public sealed record LocalRaidApproveCommand(ushort ApplicantUid):SessionCommand;
public enum LocalRaidRecruitStatus
{Created,CreateReplay,Modified,ModifyReplay,List,Applied,ApplyReplay,Approved,ApprovalReplay,Left,LeaveReplay,Retired,RetireReplay,Rejected,
 GroupChanged,GroupReplay,PartyCreated,PartyReplay,PartyConfirmed,PartyLeft,PartyLeaveReplay}

/// <summary>Limited display data and a real binding; never a writable character or asset copy.</summary>
public sealed record LocalSharedRaidMember(LocalPlayerIdentity Identity,string Name,byte Job,byte GrowType,
    byte Level,byte GroupNumber,byte PreySlotCode,Guid ApprovalId,long CharacterRevision)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ushort PreyLocation {get;init;}
}
public sealed record LocalSharedRaid(Guid RaidId,ushort Index,int ChannelId,byte ChannelType,byte RaidType,
    LocalRaidPhase Phase,ImmutableArray<byte> TitleBytes,byte RecruitRoles,string SourceHash,long Version,
    LocalPlayerIdentity Leader,ImmutableArray<LocalSharedRaidMember> Members)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public LocalRaidMode Mode {get;init;}
}
public sealed record LocalSharedRaidMembership(LocalPlayerIdentity Identity,Guid RaidId,long Version);
public sealed record LocalRaidRecruitPending(Guid RequestId,LocalPlayerIdentity Applicant,LocalPlayerIdentity Leader,
    Guid RaidId,long RaidVersion,string SourceHash,long ApplicantMembershipVersion,uint SummaryRaw,ushort AuxiliaryRaw,
    bool IsInvite=false);
public sealed record LocalRaidRecruitingState(long Version,ImmutableDictionary<Guid,LocalSharedRaid> Raids,
    ImmutableDictionary<string,LocalSharedRaidMembership> Memberships,
    ImmutableDictionary<string,LocalRaidRecruitPending> Pending,ImmutableDictionary<int,ushort> ChannelIndices):IModuleState
{
    public ImmutableDictionary<Guid,LocalSharedRaidParty> Parties {get;init;}=ImmutableDictionary<Guid,LocalSharedRaidParty>.Empty;
    public ImmutableDictionary<int,ushort> ChannelPartyIndices {get;init;}=ImmutableDictionary<int,ushort>.Empty;
    public ImmutableDictionary<Guid,LocalRaidSharedRuntime> Runtimes {get;init;}=ImmutableDictionary<Guid,LocalRaidSharedRuntime>.Empty;
    public ImmutableDictionary<Guid,LocalRaidBiddingAuction> Auctions {get;init;}=ImmutableDictionary<Guid,LocalRaidBiddingAuction>.Empty;
    public ImmutableDictionary<Guid,LocalRaidBiddingReservation> BiddingPending {get;init;}=ImmutableDictionary<Guid,LocalRaidBiddingReservation>.Empty;
    public ImmutableDictionary<int,int> ChannelRuntimeActorIndices {get;init;}=ImmutableDictionary<int,int>.Empty;
    public long RuntimeGeneration {get;init;}
    public ImmutableDictionary<LocalPlayerIdentity,Guid> RuntimeProjectionBindings {get;init;}=ImmutableDictionary<LocalPlayerIdentity,Guid>.Empty;
    public static LocalRaidRecruitingState Empty {get;}=new(0,ImmutableDictionary<Guid,LocalSharedRaid>.Empty,
        ImmutableDictionary.Create<string,LocalSharedRaidMembership>(StringComparer.Ordinal),
        ImmutableDictionary.Create<string,LocalRaidRecruitPending>(StringComparer.Ordinal),ImmutableDictionary<int,ushort>.Empty);
}
public sealed record LocalRaidRecruitingOutcome(LocalRaidRecruitStatus Status,bool Changed,long Version,
    LocalSharedRaid? Raid,LocalRaidRecruitPending? Pending,ImmutableArray<LocalPlayerIdentity> Recipients,
    ImmutableArray<LocalSharedRaid> Directory,string? Reason=null,LocalSharedRaid? PreviousRaid=null)
{
    public LocalSharedRaidParty? Party {get;init;}
    public ImmutableArray<LocalSharedRaidParty> Parties {get;init;}=[];
    public ImmutableArray<LocalSharedRaidParty> PreviousParties {get;init;}=[];
}

/// <summary>One bounded GameSession owns recruiting authority. It never waits for
/// another player queue, storage or network. Caller executors first check their durable lease.</summary>
public sealed partial class LocalRaidRecruiting:IAsyncDisposable
{
    private enum Operation {Create,Modify,List,Apply,Approve,Leave,Retire,Manage,CreateParty,AutoConfirm,LeaveParty}
    private sealed record Command(Operation Operation,LocalPlayerIdentity Player,LocalRaidCreateCommand? Create=null,
        ushort TargetUid=0,uint SummaryRaw=0,ushort AuxiliaryRaw=0,LocalRaidManageCommand? Manage=null,
        LocalRaidPartyCreateCommand? PartyCreate=null,LocalPartyLeaveCommand? PartyLeave=null,
        LocalRaidModifyCommand? Modify=null):SessionCommand;
    private sealed record Publication(LocalRaidRecruitingOutcome Result,LocalRaidRecruitingState? Next):IModuleOutcome
    {
        public string Status=>Result.Status.ToString();
        public ImmutableArray<IModuleState> StateChanges=>Next is {} next?[next]:[];
    }
    private sealed class Prepared(CommandEffect success,CommandEffect failure,Func<bool> validate):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit()=>validate()?null:failure;
        public void Dispose() { }
    }
    private sealed class Executor(LocalRaidRecruiting owner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var state=context.Snapshot.Get<LocalRaidRecruitingState>()??LocalRaidRecruitingState.Empty;
            return ValueTask.FromResult(command is BiddingCommand bidding?owner.ExecuteBidding(state,bidding)
                :command is RuntimeCommand runtime?owner.ExecuteRuntime(state,runtime)
                :command is Command request?owner.Execute(state,request):throw new NotSupportedException("Unknown shared raid command"));
        }
    }
    private readonly ILocalRaidLobbyCatalog _catalog;
    private readonly ILocalRaidParticipants _participants;
    private readonly int _maximumParticipants;
    private readonly GameSession _owner;
    private readonly ILocalRaidSharedRuntimeServices? _runtimeServices;
    public LocalRaidRecruiting(ILocalRaidLobbyCatalog catalog,ILocalRaidParticipants participants,
        int maximumParticipants,int queueCapacity=128)
        :this(catalog,participants,maximumParticipants,queueCapacity,null) { }
    public LocalRaidRecruiting(ILocalRaidLobbyCatalog catalog,ILocalRaidParticipants participants,
        int maximumParticipants,int queueCapacity,ILocalRaidSharedRuntimeServices? runtimeServices)
    {
        ArgumentNullException.ThrowIfNull(catalog);ArgumentNullException.ThrowIfNull(participants);
        if(maximumParticipants<1)throw new ArgumentOutOfRangeException(nameof(maximumParticipants));
        _catalog=catalog;_participants=participants;_maximumParticipants=maximumParticipants;
        _runtimeServices=runtimeServices;
        _owner=new(queueCapacity,new Executor(this));
    }
    public Task Completion=>_owner.Completion;
    public LocalRaidRecruitingState Snapshot=>_owner.Snapshot.Get<LocalRaidRecruitingState>()??LocalRaidRecruitingState.Empty;
    public bool TryGetIdentity(Guid sessionId,out LocalPlayerIdentity identity)
        =>_participants.TryGetIdentity(sessionId,out identity)&&identity.Session.Id==sessionId&&_participants.IsCurrent(identity);
    public Task<LocalRaidRecruitingOutcome> CreateAsync(LocalPlayerIdentity player,LocalRaidCreateCommand request,CancellationToken token=default)
        =>Submit(new(Operation.Create,player,request),token);
    public Task<LocalRaidRecruitingOutcome> ModifyAsync(LocalPlayerIdentity leader,LocalRaidModifyCommand request,CancellationToken token=default)
        =>Submit(new(Operation.Modify,leader,Modify:request),token);
    public Task<LocalRaidRecruitingOutcome> ListAsync(LocalPlayerIdentity player,CancellationToken token=default)
        =>Submit(new(Operation.List,player),token);
    public Task<LocalRaidRecruitingOutcome> ApplyAsync(LocalPlayerIdentity player,ushort targetLeaderUid,uint summaryRaw,
        ushort auxiliaryRaw,CancellationToken token=default)=>Submit(new(Operation.Apply,player,TargetUid:targetLeaderUid,SummaryRaw:summaryRaw,AuxiliaryRaw:auxiliaryRaw),token);
    public Task<LocalRaidRecruitingOutcome> ApproveAsync(LocalPlayerIdentity leader,ushort applicantUid,CancellationToken token=default)
        =>Submit(new(Operation.Approve,leader,TargetUid:applicantUid),token);
    public Task<LocalRaidRecruitingOutcome> LeaveAsync(LocalPlayerIdentity player,CancellationToken token=default)
        =>LeaveAsync(player,player.Uid,token);
    public Task<LocalRaidRecruitingOutcome> LeaveAsync(LocalPlayerIdentity player,ushort targetUid,CancellationToken token=default)
        =>Submit(new(Operation.Leave,player,TargetUid:targetUid),token);
    public Task<LocalRaidRecruitingOutcome> RetireAsync(LocalPlayerIdentity exactBinding,CancellationToken token=default)
        =>Submit(new(Operation.Retire,exactBinding),token);
    public LocalSharedRaid? FindRaid(LocalPlayerIdentity player)=>FindRaid(Snapshot,player);
    public bool IsPendingCurrent(LocalRaidRecruitPending request)
    {
        var state=Snapshot;
        return _participants.IsCurrent(request.Applicant)&&_participants.IsCurrent(request.Leader)
            &&state.Pending.TryGetValue(request.Applicant.Account,out var current)&&current.RequestId==request.RequestId
            &&FindRaid(state,request.Leader) is {} raid&&raid.RaidId==current.RaidId&&raid.Leader==current.Leader&&raid.SourceHash==current.SourceHash;
    }
    public ImmutableArray<LocalSharedRaid> Directory(LocalPlayerIdentity player)=>Directory(Snapshot,player);
    public LocalRaidState? Project(LocalPlayerIdentity player)
    {
        var state=Snapshot;var raid=FindRaid(state,player);
        return Project(player,raid,state.Version);
    }
    public LocalRaidState? Project(LocalPlayerIdentity player,LocalRaidRecruitingOutcome outcome)
    {
        var raid=outcome.Raid?.Members.Any(member=>member.Identity==player)==true?outcome.Raid
            :outcome.Directory.SingleOrDefault(candidate=>candidate.Members.Any(member=>member.Identity==player));
        return Project(player,raid,outcome.Version);
    }
    private LocalRaidState? Project(LocalPlayerIdentity player,LocalSharedRaid? raid,long version)
    {
        if(!Qualify(player,out _,out _,out var rules))return null;
        if(raid is not null&&!ValidRaid(raid))return null;
        if(raid is null)return new(player.OwnerGuid,player.Epoch,player.Uid,player.SelectionGeneration,
            Guid.Empty,0,rules.RaidType,LocalRaidMode.Normal,LocalRaidPhase.None,[],0,0,[],rules.SourceHash){SharedVersion=version,ChannelType=LocalRaidLobbyRules.ProjectionChannel(rules.ChannelType)};
        var member=raid.Members.Single(row=>row.Identity==player);
        return new(player.OwnerGuid,player.Epoch,player.Uid,player.SelectionGeneration,raid.RaidId,raid.Index,raid.RaidType,
            raid.Mode,raid.Phase,raid.TitleBytes,raid.RecruitRoles,raid.Leader.Uid,
            raid.Members.Select(row=>row.Identity.Uid).ToImmutableArray(),raid.SourceHash)
            {SharedVersion=raid.Version,ChannelType=LocalRaidLobbyRules.ProjectionChannel(raid.ChannelType),GroupNumber=member.GroupNumber,PreySlotCode=member.PreySlotCode};
    }
    private async Task<LocalRaidRecruitingOutcome> Submit(Command command,CancellationToken token)
    {
        var result=await _owner.SubmitAsync(command,token);
        return result.Outcome is Publication publication?publication.Result:throw new InvalidOperationException("Shared raid owner returned no result");
    }
    private bool Qualify(LocalPlayerIdentity player,out LocalAccountSnapshot account,out LocalChannelState channel,out LocalRaidLobbyDefinition rules)
    {
        account=null!;channel=null!;rules=null!;
        if(!_participants.IsCurrent(player))return false;
        var snapshot=player.Session.Snapshot;
        if(!snapshot.Active||snapshot.Get<LocalAccountSnapshot>() is not {} found||snapshot.Get<LocalChannelState>() is not {} scene
            ||found.Account!=player.Account||found.OwnerGuid!=player.OwnerGuid||player.Session.Id!=player.OwnerGuid
            ||found.Epoch!=player.Epoch||found.Selected is not {} actor||actor.Id!=player.Uid
            ||scene.SelectionGeneration!=player.SelectionGeneration||player.SelectionGeneration<=0||player.BindingGeneration<=0
            ||found.Phase!=LocalEntryPhase.TownReady||!LocalEntryRules.Owns(found,player.OwnerGuid)||!scene.Ready
            ||LocalRaidLobbyRules.ForChannel(_catalog,scene.Kind) is not {} definition||!LocalRaidLobbyRules.Valid(definition)
            ||definition.ChannelType!=player.ChannelType||!LocalRaidLobbyRules.Eligible(actor,definition,scene.RelaxedClient110Admission)||actor.Gameplay.Progression.Hp==0
            ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalRaidState>() is {Phase:LocalRaidPhase.Preparing or LocalRaidPhase.Running}
            ||snapshot.Get<LocalTownRecovery>()?.Current(found)==true||snapshot.Get<LocalFateState>()?.Current(found)==true
            ||snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(found)
            ||!LocalRaidLobbyRules.SameArea(scene.Position,definition.RecruitingPoint)
                &&!LocalRaidLobbyRules.IsWaitingPoint(scene.Position,definition))return false;
        account=found;channel=scene;rules=definition;return true;
    }
    private bool MemberBindingCurrent(LocalPlayerIdentity player,LocalSharedRaid raid)
    {
        if(!_participants.IsCurrent(player)||player.ChannelId!=raid.ChannelId||player.ChannelType!=raid.ChannelType)return false;
        var snapshot=player.Session.Snapshot;
        return snapshot.Active&&snapshot.Get<LocalAccountSnapshot>() is {} found&&snapshot.Get<LocalChannelState>() is {} scene
            &&found.Account==player.Account&&found.OwnerGuid==player.OwnerGuid&&player.Session.Id==player.OwnerGuid
            &&found.Epoch==player.Epoch&&found.Selected is {} actor&&actor.Id==player.Uid
            &&scene.SelectionGeneration==player.SelectionGeneration&&player.SelectionGeneration>0&&player.BindingGeneration>0
            &&found.Phase==LocalEntryPhase.TownReady&&LocalEntryRules.Owns(found,player.OwnerGuid)&&scene.Ready
            &&LocalRaidLobbyRules.ForChannel(_catalog,scene.Kind) is {} rules&&LocalRaidLobbyRules.Valid(rules)
            &&rules.ChannelType==player.ChannelType&&rules.RaidType==raid.RaidType&&rules.SourceHash==raid.SourceHash;
    }
    private bool ValidMemberships(LocalSharedRaid raid)=>raid.Phase==LocalRaidPhase.Recruiting&&!raid.Members.IsDefaultOrEmpty
        &&raid.Members.Any(member=>member.Identity==raid.Leader)
        &&raid.Leader.ChannelId==raid.ChannelId&&raid.Leader.ChannelType==raid.ChannelType
        &&Qualify(raid.Leader,out _,out _,out var leaderRules)&&leaderRules.RaidType==raid.RaidType&&leaderRules.SourceHash==raid.SourceHash
        &&raid.Members.All(member=>member.Identity==raid.Leader||MemberBindingCurrent(member.Identity,raid));
    private static LocalSharedRaid? FindManagedRaid(LocalRaidRecruitingState state,LocalPlayerIdentity leader,LocalRaidLobbyDefinition rules)
        =>state.Memberships.TryGetValue(leader.Account,out var membership)&&membership.Identity==leader
            &&state.Raids.TryGetValue(membership.RaidId,out var raid)
            &&raid.Phase==LocalRaidPhase.Recruiting&&raid.Leader==leader&&!raid.Members.IsDefaultOrEmpty
            &&raid.ChannelId==leader.ChannelId&&raid.ChannelType==leader.ChannelType
            &&raid.RaidType==rules.RaidType&&raid.SourceHash==rules.SourceHash?raid:null;
    private bool ValidRaid(LocalSharedRaid raid)=>ValidMemberships(raid)&&raid.Members.All(DisplayCurrent);
    private static bool DisplayCurrent(LocalSharedRaidMember member)
    {
        var subject=member.Identity.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
        return subject is not null&&subject.Id==member.Identity.Uid
            &&subject.Name==member.Name&&subject.Job==member.Job&&subject.Level==member.Level
            &&subject.Gameplay.Progression.GrowType==member.GrowType;
    }
    private LocalSharedRaid? FindRaid(LocalRaidRecruitingState state,LocalPlayerIdentity player)
        =>state.Memberships.TryGetValue(player.Account,out var membership)&&membership.Identity==player
            &&state.Raids.TryGetValue(membership.RaidId,out var raid)&&ValidRaid(raid)?raid:null;
    private ImmutableArray<LocalSharedRaid> Directory(LocalRaidRecruitingState state,LocalPlayerIdentity player)
        =>!Qualify(player,out _,out _,out _)?[]:state.Raids.Values.Where(raid=>raid.ChannelId==player.ChannelId
            &&raid.ChannelType==player.ChannelType&&ValidRaid(raid)).OrderBy(raid=>raid.Index).ToImmutableArray();
    private static LocalSharedRaidMember Display(LocalPlayerIdentity player,Guid approvalId)
    {
        var actor=player.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        return new(player,actor.Name,actor.Job,actor.Gameplay.Progression.GrowType,actor.Level,0,0,approvalId,actor.Revision);
    }
    private CommandEffect Effect(LocalRaidRecruitingState before,LocalRaidRecruitingState? next,LocalRaidRecruitStatus status,
        LocalPlayerIdentity actor,LocalSharedRaid? raid=null,LocalRaidRecruitPending? pending=null,
        ImmutableArray<LocalPlayerIdentity> recipients=default,string? reason=null,LocalSharedRaid? previous=null,
        ImmutableArray<LocalPlayerIdentity> validate=default,string? sourceHash=null,
        ImmutableArray<LocalSharedRaidMember> validateDisplay=default,LocalRaidSharedRuntime? camp=null)
    {
        if(next is not null)next=PruneEndedRuntimes(next);
        var state=next??before;
        var result=new LocalRaidRecruitingOutcome(status,next is not null,state.Version,raid,pending,
            recipients.IsDefault?[]:recipients,Directory(state,actor),reason,previous)
            {Party=FindParty(state,actor),Parties=PartyDirectory(state,actor),
            PreviousParties=before.Parties.Values.Where(old=>!state.Parties.TryGetValue(old.PartyId,out var current)
                ||!ReferenceEquals(old,current)).OrderBy(old=>old.Index).ToImmutableArray()};
        var success=new CommandEffect("LocalRaidRecruiting",new Publication(result,next));
        if(next is null)return success;
        var failure=new CommandEffect("LocalRaidRecruiting",new Publication(new(LocalRaidRecruitStatus.Rejected,false,before.Version,
            null,null,[],[],"Shared raid binding source or publication invariant changed before publication"),null));
        return new("LocalRaidRecruiting",Prepared:new Prepared(success,failure,()=>(validate.IsDefaultOrEmpty
            ||validate.All(identity=>camp is not null?InCamp(before,camp,identity)
                :Qualify(identity,out _,out _,out var rules)&&(sourceHash is null||rules.SourceHash==sourceHash)))
            &&(validateDisplay.IsDefaultOrEmpty||validateDisplay.All(DisplayCurrent))&&ValidPartyPublication(before,next)&&ValidRuntimePublication(before,next)));
    }
    private CommandEffect Reject(LocalRaidRecruitingState state,LocalPlayerIdentity actor,string reason)
        =>Effect(state,null,LocalRaidRecruitStatus.Rejected,actor,reason:reason);
    private static bool HasActiveDisconnectedSlot(LocalRaidRecruitingState state,string account)
        =>state.Runtimes.Values.Any(runtime=>runtime.Phase==LocalRaidSharedRuntimePhase.Running
            &&runtime.DisconnectedMembers.ContainsKey(account));
    private CommandEffect Execute(LocalRaidRecruitingState state,Command command)
    {
        var actor=command.Player;
        if(state.Memberships.TryGetValue(actor.Account,out var bound)&&bound.Identity==actor
            &&state.Runtimes.TryGetValue(bound.RaidId,out var active))
        {
            if(active is {Phase:LocalRaidSharedRuntimePhase.Running,Admission:not null}
                &&state.Raids.TryGetValue(active.RaidId,out var camp)&&SupportsCampParties(camp))
            {
                if(command.Operation==Operation.Manage)
                    return ManageParty(state,actor,command.Manage!,active.Reservation.Lobby,camp,active);
                if(command.Operation==Operation.LeaveParty&&command.PartyLeave is {Raw:0})
                    return ManageParty(state,actor,new(0,actor.Uid,0,true),active.Reservation.Lobby,camp,active,leaving:true);
            }
            if(command.Operation is Operation.AutoConfirm or Operation.CreateParty
                &&ConfirmedCombatParty(state,actor,active) is {} confirmed
                &&actor.Session.Snapshot.Get<LocalChannelState>() is {Ready:true} scene)
            {
                var raid=state.Raids[active.RaidId];
                return command.Operation==Operation.AutoConfirm
                    ?ConfirmParty(state,actor,command.TargetUid,scene,active.Reservation.Lobby,raid,confirmed)
                    :ConfirmPartyCreate(state,actor,command.PartyCreate!,scene,active.Reservation.Lobby,raid,confirmed);
            }
            if(command.Operation==Operation.Retire
                ||active.Phase==LocalRaidSharedRuntimePhase.Ended&&command.Operation==Operation.Leave&&command.TargetUid==actor.Uid)
                return RetireActiveRuntime(state,actor,active,command.Operation==Operation.Retire);
            if(active.Phase==LocalRaidSharedRuntimePhase.Running&&command.Operation==Operation.Leave&&command.TargetUid==actor.Uid)
            {
                if(LocalRaidSharedSettlementGate.Pending(active)||PendingRevival(active))
                    return Reject(state,actor,"Pending reward settlement or coin revival must finish before leaving");
                return LeaveActiveRuntime(state,actor,active);
            }
            return Reject(state,actor,"Shared runtime owns this roster and phase; use its runtime commands");
        }
        if(!state.Memberships.ContainsKey(actor.Account))
        {
            if(command.Operation==Operation.Retire&&state.Runtimes.Values.FirstOrDefault(runtime=>
                runtime.Phase==LocalRaidSharedRuntimePhase.Running
                &&runtime.DisconnectedMembers.TryGetValue(actor.Account,out var slot)&&slot.LastIdentity==actor) is {} disconnectedRuntime)
                return Effect(state,null,LocalRaidRecruitStatus.RetireReplay,actor,state.Raids.GetValueOrDefault(disconnectedRuntime.RaidId));
            if(FindEndedRuntime(state,actor) is {} ended
                &&(command.Operation==Operation.Retire||command.Operation==Operation.Leave&&command.TargetUid==actor.Uid))
                return RetireActiveRuntime(state,actor,ended,command.Operation==Operation.Retire);
        }
        if(command.Operation==Operation.Retire)return Depart(state,actor,true);
        if(command.Operation is not (Operation.List or Operation.Leave)
            &&LocalRaidSharedSettlementGate.ForIdentity(state,actor) is not null)
            return Reject(state,actor,"The previous source phase must finish its permanent all-member settlement before a new membership");
        if(!Qualify(actor,out var account,out var channel,out var rules))return Reject(state,actor,"Current qualified real raid participant is required");
        if(state.Version==long.MaxValue)return Reject(state,actor,"Shared raid version is exhausted");
        switch(command.Operation)
        {
            case Operation.List:return Refresh(state,actor,rules);
            case Operation.Create:return Create(state,actor,command.Create!,channel,rules);
            case Operation.Modify:return Modify(state,actor,command.Modify!,rules);
            case Operation.Apply:return Apply(state,actor,command.TargetUid,command.SummaryRaw,command.AuxiliaryRaw);
            case Operation.Approve:return Approve(state,actor,command.TargetUid,rules);
            case Operation.Leave:return command.TargetUid==actor.Uid?Depart(state,actor,false):Kick(state,actor,command.TargetUid,rules);
            case Operation.Manage:return command.Manage!.Invitation is null?ManageParty(state,actor,command.Manage,rules)
                :Reject(state,actor,"The combat party invitation has expired");
            case Operation.CreateParty:return ConfirmPartyCreate(state,actor,command.PartyCreate!,channel,rules,FindRaid(state,actor),FindParty(state,actor));
            case Operation.AutoConfirm:return ConfirmParty(state,actor,command.TargetUid,channel,rules,FindRaid(state,actor),FindParty(state,actor));
            case Operation.LeaveParty:return LeaveParty(state,actor,command.PartyLeave!,rules);
            default:throw new InvalidOperationException("Unknown shared raid operation");
        }
    }
    private CommandEffect Create(LocalRaidRecruitingState state,LocalPlayerIdentity actor,LocalRaidCreateCommand request,
        LocalChannelState channel,LocalRaidLobbyDefinition rules)
    {
        if(!LocalRaidModeRules.TryCreate(request,rules,out var mode)
            ||request.TitleBytes.IsDefaultOrEmpty||request.TitleBytes.Length>255||request.TitleBytes.Contains((byte)0)
            ||!LocalRaidLobbyRules.SameArea(channel.Position,rules.RecruitingPoint))
            return Reject(state,actor,"Only a valid normal, hard or guide raid in its recruiting area may be created");
        if(HasActiveDisconnectedSlot(state,actor.Account))
            return Reject(state,actor,"An existing disconnected raid slot is still reserved; rejoin or wait for expiry");
        if(state.Memberships.ContainsKey(actor.Account))
        {
            var old=FindRaid(state,actor);
            return old is not null&&old.Leader==actor&&old.Mode==mode&&old.RecruitRoles==request.RecruitRoles
                &&old.TitleBytes.AsSpan().SequenceEqual(request.TitleBytes.AsSpan())
                ?Effect(state,null,LocalRaidRecruitStatus.CreateReplay,actor,old):Reject(state,actor,"An existing membership must leave or retire first");
        }
        if(state.Memberships.Count>=_maximumParticipants||state.Raids.Count>=_maximumParticipants)
            return Reject(state,actor,"Shared raid participant capacity is reached");
        ushort high=state.ChannelIndices.GetValueOrDefault(actor.ChannelId);
        if(high==ushort.MaxValue)return Reject(state,actor,"Shared raid channel indices are exhausted");
        long version=state.Version+1;
        var raid=new LocalSharedRaid(Guid.NewGuid(),(ushort)(high+1),actor.ChannelId,actor.ChannelType,rules.RaidType,
            LocalRaidPhase.Recruiting,request.TitleBytes,request.RecruitRoles,rules.SourceHash,version,actor,[Display(actor,Guid.Empty)]){Mode=mode};
        var next=state with {Version=version,Raids=state.Raids.Add(raid.RaidId,raid),
            Memberships=state.Memberships.Add(actor.Account,new(actor,raid.RaidId,version)),Pending=state.Pending.Remove(actor.Account),
            ChannelIndices=state.ChannelIndices.SetItem(actor.ChannelId,raid.Index)};
        return Effect(state,next,LocalRaidRecruitStatus.Created,actor,raid,recipients:[actor],validate:[actor],sourceHash:raid.SourceHash,validateDisplay:raid.Members);
    }
    private CommandEffect Apply(LocalRaidRecruitingState state,LocalPlayerIdentity actor,ushort targetUid,uint summaryRaw,ushort auxiliaryRaw)
    {
        if(HasActiveDisconnectedSlot(state,actor.Account))
            return Reject(state,actor,"A current member cannot apply to another raid");
        if(state.Memberships.ContainsKey(actor.Account))
            return Invite(state,actor,targetUid,summaryRaw,auxiliaryRaw);
        var candidates=state.Raids.Values.Where(raid=>raid.ChannelId==actor.ChannelId&&raid.ChannelType==actor.ChannelType
            &&raid.Leader.Uid==targetUid&&raid.Mode is LocalRaidMode.Normal or LocalRaidMode.Hard&&ValidRaid(raid)).Take(2).ToArray();
        if(candidates.Length!=1)return Reject(state,actor,"Recruit leader UID has no unique current raid on this channel");
        var raid=candidates[0];var rules=LocalRaidLobbyRules.ForChannel(_catalog,raid.RaidType,raid.ChannelType)!;
        int maxMembers=raid.Mode==LocalRaidMode.Guide?1:rules.MaximumMembers;
        if(raid.Members.Length>=maxMembers)return Reject(state,actor,"The recruiting raid is full");
        if(state.Pending.TryGetValue(actor.Account,out var old)&&!old.IsInvite&&old.Applicant==actor&&old.Leader==raid.Leader
            &&old.RaidId==raid.RaidId&&old.SourceHash==raid.SourceHash
            &&old.SummaryRaw==summaryRaw&&old.AuxiliaryRaw==auxiliaryRaw)
            return Effect(state,null,LocalRaidRecruitStatus.ApplyReplay,actor,raid,old);
        if(!state.Pending.ContainsKey(actor.Account)&&state.Pending.Count>=_maximumParticipants)
            return Reject(state,actor,"Shared raid pending capacity is reached");
        var pending=new LocalRaidRecruitPending(Guid.NewGuid(),actor,raid.Leader,raid.RaidId,raid.Version,raid.SourceHash,
            state.Memberships.GetValueOrDefault(actor.Account)?.Version??0,summaryRaw,auxiliaryRaw);
        var next=state with {Version=state.Version+1,Pending=state.Pending.SetItem(actor.Account,pending)};
        return Effect(state,next,LocalRaidRecruitStatus.Applied,actor,raid,pending,[raid.Leader],
            validate:raid.Members.Select(member=>member.Identity).Append(actor).ToImmutableArray(),sourceHash:raid.SourceHash,validateDisplay:raid.Members);
    }
    private CommandEffect Invite(LocalRaidRecruitingState state,LocalPlayerIdentity leader,ushort targetUid,uint summaryRaw,ushort auxiliaryRaw)
    {
        var raid=FindRaid(state,leader);
        if(raid is null||raid.Leader!=leader||raid.Mode is not (LocalRaidMode.Normal or LocalRaidMode.Hard))
            return Reject(state,leader,"Only the exact current normal or hard recruiting leader may invite");
        var rules=LocalRaidLobbyRules.ForChannel(_catalog,raid.RaidType,raid.ChannelType)!;
        if(raid.Members.Length>=rules.MaximumMembers)return Reject(state,leader,"The recruiting raid is full");
        if(targetUid==0||targetUid==leader.Uid||!_participants.TryFindUid(targetUid,leader.ChannelId,out var invitee)
            ||invitee.ChannelId!=raid.ChannelId||invitee.ChannelType!=raid.ChannelType
            ||!Qualify(invitee,out _,out _,out var inviteeRules)||inviteeRules.SourceHash!=raid.SourceHash)
            return Reject(state,leader,"Invited target must be a qualified current player on this raid channel");
        if(state.Memberships.ContainsKey(invitee.Account)||HasActiveDisconnectedSlot(state,invitee.Account))
            return Reject(state,leader,"Invited player already belongs to a raid or reserved slot");
        if(state.Pending.TryGetValue(invitee.Account,out var old)&&old.IsInvite&&old.Applicant==invitee&&old.Leader==leader
            &&old.RaidId==raid.RaidId&&old.SourceHash==raid.SourceHash
            &&old.SummaryRaw==summaryRaw&&old.AuxiliaryRaw==auxiliaryRaw)
            return Effect(state,null,LocalRaidRecruitStatus.ApplyReplay,leader,raid,old);
        if(!state.Pending.ContainsKey(invitee.Account)&&state.Pending.Count>=_maximumParticipants)
            return Reject(state,leader,"Shared raid pending capacity is reached");
        var pending=new LocalRaidRecruitPending(Guid.NewGuid(),invitee,leader,raid.RaidId,raid.Version,raid.SourceHash,
            0,summaryRaw,auxiliaryRaw,IsInvite:true);
        var next=state with {Version=state.Version+1,Pending=state.Pending.SetItem(invitee.Account,pending)};
        return Effect(state,next,LocalRaidRecruitStatus.Applied,leader,raid,pending,[invitee],
            validate:raid.Members.Select(member=>member.Identity).Append(invitee).ToImmutableArray(),sourceHash:raid.SourceHash,validateDisplay:raid.Members);
    }
    private CommandEffect Approve(LocalRaidRecruitingState state,LocalPlayerIdentity caller,ushort targetUid,LocalRaidLobbyDefinition rules)
    {
        var raid=FindRaid(state,caller);
        if(raid is not null&&raid.Leader==caller)
        {
            int maxMembers=raid.Mode==LocalRaidMode.Guide?1:rules.MaximumMembers;
            var members=raid.Members.Where(member=>member.Identity.Uid==targetUid).Take(2).ToArray();
            if(members.Length==1&&members[0].ApprovalId!=Guid.Empty)
                return Effect(state,null,LocalRaidRecruitStatus.ApprovalReplay,caller,raid);
            if(members.Length!=0)return Reject(state,caller,"Selected applicant UID is ambiguous or has no approval fact");
            var candidates=state.Pending.Values.Where(pending=>!pending.IsInvite&&pending.Leader==caller&&pending.RaidId==raid.RaidId
                &&pending.Applicant.Uid==targetUid).Take(2).ToArray();
            if(candidates.Length!=1)return Reject(state,caller,"No unique real pending applicant matches this raid");
            var pending=candidates[0];var applicant=pending.Applicant;
            if(pending.SourceHash!=raid.SourceHash||pending.Leader!=raid.Leader
                ||!Qualify(applicant,out _,out _,out var applicantRules)||applicantRules.SourceHash!=raid.SourceHash
                ||applicant.ChannelId!=raid.ChannelId||applicant.ChannelType!=raid.ChannelType
                ||state.Memberships.ContainsKey(applicant.Account)||HasActiveDisconnectedSlot(state,applicant.Account)
                ||pending.ApplicantMembershipVersion!=0
                ||raid.Members.Length>=maxMembers||state.Memberships.Count>=_maximumParticipants)
                return Reject(state,caller,"Pending binding source membership version eligibility or capacity changed");
            long version=state.Version+1;
            var nextRaid=raid with {Version=version,Members=raid.Members.Add(Display(applicant,pending.RequestId))};
            var next=state with {Version=version,Raids=state.Raids.SetItem(raid.RaidId,nextRaid),
                Memberships=state.Memberships.Add(applicant.Account,new(applicant,raid.RaidId,version)),
                Pending=state.Pending.Remove(applicant.Account)};
            var identities=nextRaid.Members.Select(member=>member.Identity).ToImmutableArray();
            return Effect(state,next,LocalRaidRecruitStatus.Approved,caller,nextRaid,pending,identities,previous:raid,validate:identities,sourceHash:raid.SourceHash,validateDisplay:nextRaid.Members);
        }
        if(raid is not null)
        {
            var own=raid.Members.SingleOrDefault(member=>member.Identity==caller);
            if(raid.Leader.Uid==targetUid&&own is {ApprovalId:var approvalId}&&approvalId!=Guid.Empty)
                return Effect(state,null,LocalRaidRecruitStatus.ApprovalReplay,caller,raid);
            return Reject(state,caller,"Only the exact current recruiting leader may approve");
        }
        if(state.Memberships.ContainsKey(caller.Account)||HasActiveDisconnectedSlot(state,caller.Account))
            return Reject(state,caller,"A current member or reserved slot cannot accept an invitation");
        if(!state.Pending.TryGetValue(caller.Account,out var invite)||!invite.IsInvite||invite.Applicant!=caller
            ||invite.Leader.Uid!=targetUid)
            return Reject(state,caller,"No unique real pending invitation matches this raid");
        var targetRaid=FindRaid(state,invite.Leader);
        if(targetRaid is null||targetRaid.RaidId!=invite.RaidId||targetRaid.Leader!=invite.Leader
            ||targetRaid.Mode is not (LocalRaidMode.Normal or LocalRaidMode.Hard)||invite.SourceHash!=targetRaid.SourceHash
            ||rules.SourceHash!=targetRaid.SourceHash||caller.ChannelId!=targetRaid.ChannelId
            ||caller.ChannelType!=targetRaid.ChannelType||invite.ApplicantMembershipVersion!=0
            ||targetRaid.Members.Length>=rules.MaximumMembers||state.Memberships.Count>=_maximumParticipants)
            return Reject(state,caller,"Pending invitation raid eligibility or capacity changed");
        long inviteVersion=state.Version+1;
        var joinedRaid=targetRaid with {Version=inviteVersion,Members=targetRaid.Members.Add(Display(caller,invite.RequestId))};
        var nextState=state with {Version=inviteVersion,Raids=state.Raids.SetItem(targetRaid.RaidId,joinedRaid),
            Memberships=state.Memberships.Add(caller.Account,new(caller,targetRaid.RaidId,inviteVersion)),
            Pending=state.Pending.Remove(caller.Account)};
        var joinedIdentities=joinedRaid.Members.Select(member=>member.Identity).ToImmutableArray();
        return Effect(state,nextState,LocalRaidRecruitStatus.Approved,caller,joinedRaid,invite,joinedIdentities,previous:targetRaid,
            validate:joinedIdentities,sourceHash:targetRaid.SourceHash,validateDisplay:joinedRaid.Members);
    }
    private CommandEffect Refresh(LocalRaidRecruitingState state,LocalPlayerIdentity actor,LocalRaidLobbyDefinition rules)
    {
        var raids=state.Raids;var changed=ImmutableArray.CreateBuilder<LocalSharedRaid>();
        foreach(var old in state.Raids.Values.Where(raid=>raid.ChannelId==actor.ChannelId&&raid.ChannelType==actor.ChannelType&&ValidMemberships(raid)))
        {
            var members=old.Members.Select(member=>DisplayCurrent(member)?member:Display(member.Identity,member.ApprovalId)
                with {GroupNumber=member.GroupNumber,PreySlotCode=member.PreySlotCode,PreyLocation=member.PreyLocation}).ToImmutableArray();
            if(old.Members.AsSpan().SequenceEqual(members.AsSpan()))continue;
            var refreshed=old with {Version=state.Version+1,Members=members};
            raids=raids.SetItem(old.RaidId,refreshed);changed.Add(refreshed);
        }
        if(changed.Count==0)return Effect(state,null,LocalRaidRecruitStatus.List,actor,FindRaid(state,actor));
        var next=state with {Version=state.Version+1,Raids=raids};
        var display=changed.SelectMany(raid=>raid.Members).ToImmutableArray();
        var identities=display.Select(member=>member.Identity).Distinct().ToImmutableArray();
        var leaders=changed.Select(raid=>raid.Leader).Append(actor).Distinct().ToImmutableArray();
        return Effect(state,next,LocalRaidRecruitStatus.List,actor,FindRaid(next,actor),recipients:identities,
            validate:leaders,sourceHash:rules.SourceHash,validateDisplay:display);
    }
    private CommandEffect Modify(LocalRaidRecruitingState state,LocalPlayerIdentity actor,LocalRaidModifyCommand request,LocalRaidLobbyDefinition rules)
    {
        var raid=FindManagedRaid(state,actor,rules);
        if(raid is null||raid.Leader!=actor)
            return Reject(state,actor,"Only the exact current recruiting leader may modify the raid");
        if(request.RaidType!=rules.RaidType||request.RaidType!=raid.RaidType
            ||request.TitleBytes.IsDefaultOrEmpty||request.TitleBytes.Length>255||request.TitleBytes.Contains((byte)0)
            ||!LocalRaidModeRules.ValidRecruitRoles(raid.Mode,request.RecruitRoles))
            return Reject(state,actor,"Invalid raid title or recruiting roles");
        if(raid.RecruitRoles==request.RecruitRoles&&raid.TitleBytes.AsSpan().SequenceEqual(request.TitleBytes.AsSpan()))
            return Effect(state,null,LocalRaidRecruitStatus.ModifyReplay,actor,raid);
        long version=state.Version+1;
        var nextRaid=raid with {Version=version,TitleBytes=request.TitleBytes,RecruitRoles=request.RecruitRoles};
        var next=state with {Version=version,Raids=state.Raids.SetItem(raid.RaidId,nextRaid),
            Pending=state.Pending.RemoveRange(state.Pending.Where(pair=>pair.Value.RaidId==raid.RaidId).Select(pair=>pair.Key))};
        var identities=nextRaid.Members.Select(member=>member.Identity).ToImmutableArray();
        return Effect(state,next,LocalRaidRecruitStatus.Modified,actor,nextRaid,recipients:identities,previous:raid,
            validate:[actor],sourceHash:nextRaid.SourceHash);
    }
    private CommandEffect Kick(LocalRaidRecruitingState state,LocalPlayerIdentity actor,ushort targetUid,LocalRaidLobbyDefinition rules)
    {
        if(targetUid==0)return Reject(state,actor,"Kick target requires a real member UID");
        var raid=FindManagedRaid(state,actor,rules);
        if(raid is null||raid.Leader!=actor)
            return Reject(state,actor,"Only the exact current recruiting leader may kick a member");
        var matches=raid.Members.Where(member=>member.Identity.Uid==targetUid&&member.Identity!=actor).Take(2).ToArray();
        if(matches.Length!=1)
            return Reject(state,actor,"Target UID is not a current member of this recruiting raid");
        var target=matches[0].Identity;
        long version=state.Version+1;
        var nextRaid=raid with {Version=version,Members=raid.Members.RemoveAll(member=>member.Identity==target)};
        var memberships=state.Memberships;
        if(memberships.GetValueOrDefault(target.Account) is {} current&&current.Identity==target&&current.RaidId==raid.RaidId)
            memberships=memberships.Remove(target.Account);
        var pending=state.Pending.RemoveRange(state.Pending.Where(pair=>pair.Value.RaidId==raid.RaidId
            ||pair.Value.Applicant==target||pair.Value.Leader==target).Select(pair=>pair.Key));
        var parties=state.Parties;
        foreach(var party in state.Parties.Values.Where(party=>party.RaidId==raid.RaidId))
            parties=RemovePartyMember(parties,party,target,nextRaid,version);
        var next=state with {Version=version,Raids=state.Raids.SetItem(raid.RaidId,nextRaid),
            Memberships=memberships,Pending=pending,Parties=parties};
        var recipients=raid.Members.Select(member=>member.Identity).ToImmutableArray();
        return Effect(state,next,LocalRaidRecruitStatus.Left,actor,nextRaid,recipients:recipients,previous:raid,
            validate:[actor],sourceHash:nextRaid.SourceHash);
    }
    private CommandEffect Depart(LocalRaidRecruitingState state,LocalPlayerIdentity actor,bool retirement)
    {
        var pending=state.Pending.RemoveRange(state.Pending.Where(pair=>pair.Value.Applicant==actor||pair.Value.Leader==actor).Select(pair=>pair.Key));
        LocalSharedRaid? old=null,nextRaid=null;var memberships=state.Memberships;var raids=state.Raids;
        if(memberships.TryGetValue(actor.Account,out var membership)&&membership.Identity==actor
            &&raids.TryGetValue(membership.RaidId,out old)&&old.Members.Any(member=>member.Identity==actor))
        {
            if(old.Leader==actor)
            {
                // Explicit recruiting policy: departure of the real leader dissolves the raid.
                raids=raids.Remove(old.RaidId);
                foreach(var member in old.Members)
                    if(memberships.GetValueOrDefault(member.Identity.Account) is {} current&&current.Identity==member.Identity&&current.RaidId==old.RaidId)
                        memberships=memberships.Remove(member.Identity.Account);
            }
            else
            {
                nextRaid=old with {Version=state.Version+1,Members=old.Members.RemoveAll(member=>member.Identity==actor)};
                raids=raids.SetItem(old.RaidId,nextRaid);memberships=memberships.Remove(actor.Account);
            }
            pending=pending.RemoveRange(pending.Where(pair=>pair.Value.RaidId==old.RaidId).Select(pair=>pair.Key));
        }
        if(old is null&&pending==state.Pending)
            return Effect(state,null,retirement?LocalRaidRecruitStatus.RetireReplay:LocalRaidRecruitStatus.LeaveReplay,actor);
        if(state.Version==long.MaxValue)return Reject(state,actor,"Shared raid version is exhausted");
        var parties=state.Parties;
        if(old is not null)
            foreach(var party in state.Parties.Values.Where(party=>party.RaidId==old.RaidId))
                parties=old.Leader==actor?parties.Remove(party.PartyId):RemovePartyMember(parties,party,actor,nextRaid!,state.Version+1);
        var next=state with {Version=state.Version+1,Raids=raids,Memberships=memberships,Pending=pending,Parties=parties};
        return Effect(state,next,retirement?LocalRaidRecruitStatus.Retired:LocalRaidRecruitStatus.Left,actor,nextRaid,
            recipients:old?.Members.Select(member=>member.Identity).ToImmutableArray()??[],previous:old,
            validate:retirement?[]:[actor],sourceHash:retirement?null:old?.SourceHash);
    }
    public ValueTask DisposeAsync()=>_owner.DisposeAsync();
}
