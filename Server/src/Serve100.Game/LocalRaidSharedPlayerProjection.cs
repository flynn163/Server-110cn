using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalRaidSharedSyncCommand : SessionCommand;
public sealed record LocalRaidSharedForwardCommand(LocalRaidSharedRuntimeInput Input):SessionCommand;
public sealed record LocalRaidSharedForwardOutcome(LocalRaidSharedRuntimeOutcome Shared):IModuleOutcome
{
    public string Status=>Shared.Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>[];
}
public enum LocalRaidSharedSyncStatus { Updated,Ignored,Stale,SnapshotChanged }

/// <summary>A read-only mirror of one shared publication. Durable account and assets
/// remain owned by this player's queue and the existing store.</summary>
public sealed record LocalRaidSharedPlayerProjection(LocalPlayerIdentity Identity,long SharedVersion,
    LocalRaidSharedRuntime? Runtime,LocalRaidSharedRun? Run,LocalSharedRaid? Raid,LocalSharedRaidParty? Party) : IModuleState
{
    public bool Active=>Runtime is {Phase:not LocalRaidSharedRuntimePhase.Ended};
    public bool IsAreaTransitioning=>Runtime is {Phase:LocalRaidSharedRuntimePhase.Running}&&Run is {AreaTransition:true};
    public Guid? LoaderPreparedRunId {get;init;}
    public LocalRaidSharedPersonalScene? PersonalScene=>Run?.Members.SingleOrDefault(member=>member.Identity==Identity)?.PersonalScene;
    public LocalRaidSharedPersonalSceneFence? PersonalFence=>PersonalScene is {Active:true} scene?scene.Fence:null;
    public LocalRaidSharedRunFence? Fence=>Runtime is {} runtime&&Run is {} run
        ?new(runtime.RaidId,runtime.Generation,runtime.Stage.Scope.PhaseGeneration,run.PartyId,run.RunId,
            run.RoomGeneration,runtime.Stage.Scope.SourceIdentity,run.Prepared.Layout.ResourceHash):null;
    // A C117 object acknowledgement can precede the C39 or the settlement COMMIT.
    // Consult the same room publication without advancing the player's projection.
    public bool CanAcknowledgePendingObject(LocalRaidSharedRuntime? current,ushort actor)
    {
        if(Run is not {Entered:true,Phase:LocalDungeonPhase.Ready} shown||PersonalFence is not null
            ||current is null||Runtime is null||current.Stage.Scope!=Runtime.Stage.Scope||current.Generation!=Runtime.Generation
            ||current.RetiredBindings.Contains(Identity)||!shown.Members.Any(m=>m.Identity==Identity&&m.Life==LocalRaidSharedMemberLife.Ready)
            ||!current.Runs.TryGetValue(shown.PartyId,out var run)||run.RunId!=shown.RunId||run.RoomGeneration!=shown.RoomGeneration
            ||run.Room!=shown.Room||!ReferenceEquals(run.Prepared,shown.Prepared))return false;
        // COMMIT can release the gate between SynchronizeAsync and this snapshot read.
        if(current.Stage.Cleared&&current.CompletedPhases.ContainsKey(current.Stage.Scope.StageIndex))
            return run.DeadActors.Contains(actor);

        if(current.Phase!=LocalRaidSharedRuntimePhase.Running||current.Stage.Cleared||run.Cleared)return false;
        bool isOzmaGuideFinal=run.Prepared is {RaidType:7,Mode:LocalRaidMode.Guide,StageIndex:1,Dungeon:400001555}
            &&run.Room.MapId==400004370;
        bool isOzmaNormalThrone=run.Prepared is {RaidType:7,Mode:LocalRaidMode.Normal,StageIndex:1}
            &&(run.Prepared.Dungeon,run.Room.MapId) is (100000610,100002924) or (100000611,100002926) or (100000612,100002928);
        if((!isOzmaGuideFinal&&!isOzmaNormalThrone)
            ||run.Prepared.Layout.RaidClearCondition is not {DestroyObject:false,Code:109010898,Count:1}
            ||!run.Members.Any(m=>m.Identity==Identity&&m.Life==LocalRaidSharedMemberLife.Ready&&m.PersonalScene is not {Active:true})
            ||current.Stage.Symbols.GetValueOrDefault(302,-1)!=0
            ||isOzmaGuideFinal&&current.Stage.Symbols.GetValueOrDefault(240)!=1
            ||current.Stage.Symbols.GetValueOrDefault(242)!=0)return false;
        return LocalRaidOzmaModeRules.CurrentActors(run).Any(row=>row.Actor==actor&&row.Monster is {Type:3,Dummy:false,Code:109010898});
    }
    public bool Current(LocalAccountSnapshot account,LocalChannelState? channel)=>account.OwnerGuid==Identity.OwnerGuid
        &&account.Account==Identity.Account&&account.Epoch==Identity.Epoch&&account.Selected?.Id==Identity.Uid
        &&channel?.SelectionGeneration==Identity.SelectionGeneration&&channel.Ready;
}

public sealed record LocalRaidSharedSyncOutcome(LocalRaidSharedSyncStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,LocalRaidSharedPlayerProjection? Projection,ImmutableArray<IModuleState> Changes) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalRaidSharedSyncStatus.Updated?Changes:[];
}

public sealed class LocalRaidSharedPlayerExecutor(ILocalEntryStore entries,ILocalAssetsStore assets,
    LocalRaidRecruiting recruiting,ICommandExecutor inner,ILocalTownRoutes? towns=null,ILocalRaidLobbyCatalog? lobbies=null,
    ILocalProgressionCatalog? progressionCatalog=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalRaidSharedCostCommand cost)return await LocalRaidSharedCosts.ReadAsync(cost,context,recruiting,entries,assets,lobbies,token);
        if(command is LocalRaidSharedForwardCommand forwarded)
        {
            var forwardAccount=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
            if(!recruiting.TryGetIdentity(context.SessionId,out var forwardIdentity)||!LocalEntryRules.Owns(forwardAccount,context.SessionId)
                ||forwardAccount.Account!=forwardIdentity.Account||forwardAccount.Epoch!=forwardIdentity.Epoch
                ||forwardAccount.Selected?.Id!=forwardIdentity.Uid)
                throw new LocalEntryLeaseException();
            await entries.ValidateLocalCharacterAsync(forwardAccount,token);
            var outcome=await recruiting.SubmitRuntimeAsync(forwardIdentity,forwarded.Input with {DispatchOrdinal=checked(context.Snapshot.ProcessedCommands+1)},token);
            return new("LocalRaidSharedInput",new LocalRaidSharedForwardOutcome(outcome));
        }
        if(context.Snapshot.Get<LocalRaidSharedTownRecovery>() is {Restored:false} recovery&&recovery.Current(context.SessionId,context.Snapshot))
        {
            var current=context.Snapshot.Get<LocalAccountSnapshot>()!;
            if(command is LocalPositionCommand position)
            {
                var point=recovery.Point with {X=position.X,Y=position.Y};
                if(!LocalEntryRules.ValidPosition(position)||towns?.AllowsPosition(current.Selected!,point)!=true)
                    return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.Invalid,current));
                await entries.ValidateLocalCharacterAsync(current,token);
                return new("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.RaidMovementObserved,current)
                    {Channel=context.Snapshot.Get<LocalChannelState>()! with {Position=point},SharedRaidReturnRecovery=recovery.Observe(point)});
            }
            if(command is LocalTownRecoveryConfirmedCommand)
            {
                if(!recovery.PositionObserved||recovery.Restored)return new("LocalTownRecovery",new LocalTownRecoveryOutcome(current,null,false));
                var candidate=context.Snapshot.Get<LocalAssetsSnapshot>();
                var recoveryStock=await assets.ReadAssetsAsync(current,candidate?.BelongsTo(current)==true?candidate:null,token);
                return new("LocalTownRecovery",new LocalTownRecoveryOutcome(current,recoveryStock,true){SharedRaidRecovery=recovery.Confirm()});
            }
        }
        if(command is not LocalRaidSharedSyncCommand)
        {
            if(command is LocalDungeonLuckTickCommand or LocalPetClockCommand or LocalCrystalCycleTickCommand
                &&recruiting.TryGetIdentity(context.SessionId,out var bgIdentity)
                &&recruiting.Snapshot.Memberships.TryGetValue(bgIdentity.Account,out var bgMember)&&bgMember.Identity==bgIdentity
                &&(LocalRaidSharedSettlementGate.ForIdentity(recruiting.Snapshot,bgIdentity) is not null
                    ||recruiting.Snapshot.Runtimes.TryGetValue(bgMember.RaidId,out var bgRuntime)&&bgRuntime.Phase==LocalRaidSharedRuntimePhase.DebitPending
                    ||context.Snapshot.Get<LocalAccountSnapshot>() is {} bgAccount&&!await entries.IsLocalEntryCurrentAsync(bgAccount,token)))
            {
                if(command is LocalDungeonLuckTickCommand)
                    return new("LocalDungeonLuck",new LocalDungeonLuckTickOutcome("Skipped",context.Snapshot.Get<LocalDungeonLuckClock>()));
                if(command is LocalPetClockCommand)
                    return new("LocalPetClock",new LocalPetCareOutcome(context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId),context.Snapshot.Get<LocalAssetsSnapshot>()));
                return new("LocalCrystalCycle",new LocalCrystalCycleOutcome("Skipped",context.Snapshot.Get<LocalCrystalCycleClock>()));
            }
            if(context.Snapshot.Get<LocalRaidSharedPlayerProjection>() is {Active:true})
            {
                var blockedAccount=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
                var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
                if(command is LocalPositionCommand or LocalMotionCommand&&run.Current(blockedAccount)
                    &&run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                {
                    if(!LocalEntryRules.Owns(blockedAccount,context.SessionId))throw new LocalEntryLeaseException();
                    await entries.ValidateLocalCharacterAsync(blockedAccount,token);
                    return new("LocalDungeonMotion",new LocalEntryOutcome(LocalEntryStatus.DungeonMotionObserved,blockedAccount));
                }
                const string reason="The shared raid owner must process this runtime input";
                if(command is LocalDungeonSelectCommand or LocalDungeonEnterCommand or LocalDungeonLoadedCommand or LocalDungeonMoveCommand)
                    return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,blockedAccount,run,Reason:reason));
                if(command is LocalDungeonDeathCommand)
                    return new("LocalDungeonCombat",new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Rejected,blockedAccount,null,run,Reason:reason));
                if(command is LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand or LocalDeathExpiryCommand)
                    return new("LocalRevival",new LocalRevivalOutcome(LocalRevivalStatus.Rejected,blockedAccount,null,run,Reason:reason));
            }
            return await inner.ExecuteAsync(command,context,token);
        }
        var old=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(LocalRaidSharedSyncStatus status)=>new("LocalRaidSharedSync",new LocalRaidSharedSyncOutcome(status,old,null,null,[]));
        if(!recruiting.TryGetIdentity(context.SessionId,out var identity))return Result(LocalRaidSharedSyncStatus.Ignored);
        if(LocalRaidSharedSettlementGate.ForIdentity(recruiting.Snapshot,identity) is not null)
            return Result(LocalRaidSharedSyncStatus.Ignored);
        var previous=context.Snapshot.Get<LocalRaidSharedPlayerProjection>();
        var currentState=recruiting.Snapshot;
        if(previous is null&&(!currentState.Memberships.TryGetValue(identity.Account,out var membership)
            ||membership.Identity!=identity||!currentState.Runtimes.ContainsKey(membership.RaidId)))
            return Result(LocalRaidSharedSyncStatus.Ignored);
        var shared=await recruiting.ReadRuntimeAsync(identity,token);
        if(shared.Result==LocalRaidSharedRuntimeStatus.Rejected)return Result(LocalRaidSharedSyncStatus.Stale);
        if(shared.Runtime is {} captured&&LocalRaidSharedSettlementGate.Pending(captured)
            ||LocalRaidSharedSettlementGate.ForIdentity(recruiting.Snapshot,identity) is not null)
            return Result(LocalRaidSharedSyncStatus.Ignored);
        if(shared.Runtime is null&&previous is null)return Result(LocalRaidSharedSyncStatus.Ignored);
        if(!LocalEntryRules.Owns(old,context.SessionId)||old.Account!=identity.Account||old.Epoch!=identity.Epoch
            ||old.Selected?.Id!=identity.Uid)throw new LocalEntryLeaseException();
        bool needsAllyReviveRestore=shared.Run?.Members.SingleOrDefault(member=>member.Identity==identity)
            is {Life:LocalRaidSharedMemberLife.Ready,DeathCycle:>0} revivedOwn
            &&old.Selected?.Gameplay.Progression.Hp==0
            &&shared.Run.RevivalBudget?.Claims.Values.Any(claim=>claim.Identity==identity
                &&claim.DeathCycle==revivedOwn.DeathCycle&&claim.Status==LocalRaidSharedRevivalClaimStatus.Confirmed)==true;
        if(!needsAllyReviveRestore&&previous is not null&&previous.Identity==identity&&ReferenceEquals(previous.Runtime,shared.Runtime)
            &&ReferenceEquals(previous.Raid,shared.Raid)&&ReferenceEquals(previous.Party,shared.Party)
            &&previous.SharedVersion==shared.SharedVersion)return Result(LocalRaidSharedSyncStatus.Ignored);

        // Runtime-only publications do not change durable player facts. Reuse the
        // published immutable snapshots only after checking both durable revisions;
        // admission, reward and revival writes outside this queue invalidate them.
        var previousStock=context.Snapshot.Get<LocalAssetsSnapshot>();
        bool reuse=previousStock?.Current(old)==true&&previousStock.AccountRevision==old.AssetRevision
            &&await entries.IsLocalEntryCurrentAsync(old,token);
        var account=reuse?old:await entries.ReadLocalEntryAsync(context.SessionId,identity.Epoch,token);
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Account!=identity.Account||account.Selected?.Id!=identity.Uid)
            throw new LocalEntryLeaseException();
        account=account with {EmptyRosterProbe=old.EmptyRosterProbe,LastSceneTransition=old.LastSceneTransition};
        var stock=reuse?previousStock!:await assets.ReadAssetsAsync(account,
            previousStock?.BelongsTo(account)==true?previousStock:null,token);
        if(!stock.Current(account))throw new LocalEntryLeaseException();
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(channel is not {Ready:true}||channel.SelectionGeneration!=identity.SelectionGeneration)
            return Result(LocalRaidSharedSyncStatus.Stale);
        Guid? loaderPreparedRunId=shared.Run is {} syncRun
            ?((!syncRun.Entered||syncRun.BoardWarp is not null&&syncRun.RoomGeneration==1&&previous?.Run?.RunId!=syncRun.RunId)&&syncRun.Leader==identity
                ?syncRun.RunId
                :previous?.LoaderPreparedRunId==syncRun.RunId?syncRun.RunId:null)
            :null;
        var projection=new LocalRaidSharedPlayerProjection(identity,shared.SharedVersion,shared.Runtime,shared.Run,shared.Raid,shared.Party)
        {
            LoaderPreparedRunId=loaderPreparedRunId
        };
        var changes=ImmutableArray.CreateBuilder<IModuleState>();changes.Add(account);changes.Add(stock);changes.Add(projection);
        var localRaid=context.Snapshot.Get<LocalRaidState>();
        if(shared.Raid is {} raid)
        {
            var row=raid.Members.SingleOrDefault(member=>member.Identity==identity);
            if(row is null)return Result(LocalRaidSharedSyncStatus.Stale);
            changes.Add(new LocalRaidState(identity.OwnerGuid,identity.Epoch,identity.Uid,identity.SelectionGeneration,
                raid.RaidId,raid.Index,raid.RaidType,raid.Mode,raid.Phase,raid.TitleBytes,raid.RecruitRoles,
                raid.Leader.Uid,raid.Members.Select(member=>member.Identity.Uid).ToImmutableArray(),raid.SourceHash)
                {SharedVersion=raid.Version,ChannelType=LocalRaidLobbyRules.ProjectionChannel(raid.ChannelType),GroupNumber=row.GroupNumber,PreySlotCode=row.PreySlotCode});
        }
        else if(localRaid is {SharedVersion:>0}&&localRaid.RaidId==previous?.Runtime?.RaidId)
            changes.Add(recruiting.Project(identity)??localRaid with {Phase=LocalRaidPhase.None,Members=[]});
        var localParty=context.Snapshot.Get<LocalRaidSubpartyState>();
        if(shared.Party is {} party)
            changes.Add(new LocalRaidSubpartyState(identity.OwnerGuid,identity.Epoch,identity.Uid,identity.SelectionGeneration,
                party.RaidId,party.PartyId,party.Index,party.GroupNumber,party.TitleBytes,party.DungeonIndex,party.Difficulty,party.SourceHash)
                {SharedVersion=party.Version,Leader=party.Leader,Members=party.Members});
        else if(localParty is {SharedVersion:>0}&&localParty.RaidId==previous?.Runtime?.RaidId)
            changes.Add(recruiting.ProjectParty(identity)??localParty with {Active=false});

        var oldRun=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var nextRun=ProjectRun(account,projection,oldRun);
        IPreparedLocalAssetsWrite? restoration=null;
        try
        {
        var ownMember=shared.Run?.Members.SingleOrDefault(member=>member.Identity==identity);
        bool pendingRevival=shared.Run?.RevivalBudget?.Claims.Values.Any(claim=>claim.Identity==identity
            &&claim.Status==LocalRaidSharedRevivalClaimStatus.Pending)==true;
        if(ownMember is {Life:LocalRaidSharedMemberLife.Dead,DeathAtTick:{}}&&ownMember.DeathCycle>0
            &&account.Selected!.Gameplay.Progression.Hp!=0&&!pendingRevival)
        {
            var character=account.Selected!;
            var dead=character with {Revision=checked(character.Revision+1),
                Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {Hp=0}}};
            string input=System.Text.Json.JsonSerializer.Serialize(new {Policy="SharedSourceForfeitHp0V1",
                Scope=shared.Runtime!.Stage.Scope,shared.Run!.RunId,Identity=LocalRaidSharedAdmissionRules.Identity(identity),
                ownMember.DeathCycle,ownMember.DeathAtTick});
            var nextAssets=LocalAssetMutations.PlanChange(account,stock,[],[],new(),
                new($"raid-shared-death:v1:{shared.Run.RunId:N}:{identity.Uid}:{ownMember.DeathCycle}",input,"source-forfeit-hp0"));
            restoration=await assets.PrepareGameplayChangeAsync(account,stock,dead,nextAssets,token);
            LocalPreparedGameplayProof.Validate(restoration,account,stock,dead,nextAssets);
            account=restoration.ProposedAccount;stock=restoration.ProposedAssets;
            changes[0]=account;changes[1]=stock;
        }
        else if(ownMember is {Life:LocalRaidSharedMemberLife.Ready,DeathCycle:>0}
            &&account.Selected!.Gameplay.Progression.Hp==0
            &&shared.Run?.RevivalBudget?.Claims.Values.FirstOrDefault(claim=>claim.Identity==identity
                &&claim.DeathCycle==ownMember.DeathCycle&&claim.Status==LocalRaidSharedRevivalClaimStatus.Confirmed) is {} confirmedRevival)
        {
            var character=account.Selected!;
            uint hp=checked((uint)character.Stats.Get("hp_max")),mp=checked((uint)character.Stats.Get("mp_max"));
            if(hp==0)throw new InvalidDataException("Shared revival target has no real maximum HP");
            var revivedCharacter=character with {Revision=checked(character.Revision+1),
                Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {Hp=hp,Mp=mp}}};
            string restoreKey=$"raid-shared-revival-restore:v1:{shared.Run.RunId:N}:{identity.Uid}:{ownMember.DeathCycle}";
            LocalAssetsSnapshot nextAssets=stock;
            if(!stock.Receipts.ContainsKey(restoreKey))
            {
                string input=System.Text.Json.JsonSerializer.Serialize(new {Policy="SharedAllyRevivalRestoreHpMpV1",
                    confirmedRevival.ClaimId,confirmedRevival.Fence,Payer=LocalRaidSharedAdmissionRules.Identity(confirmedRevival.Payer),
                    Identity=LocalRaidSharedAdmissionRules.Identity(identity),ownMember.DeathCycle,Hp=hp,Mp=mp});
                nextAssets=LocalAssetMutations.PlanChange(account,stock,[],[],new(),new(restoreKey,input,"hp/mp:maximum"));
            }
            restoration=await assets.PrepareGameplayChangeAsync(account,stock,revivedCharacter,nextAssets,token);
            LocalPreparedGameplayProof.Validate(restoration,account,stock,revivedCharacter,nextAssets);
            account=restoration.ProposedAccount;stock=restoration.ProposedAssets;
            changes[0]=account;changes[1]=stock;
        }
        bool areaTransition=shared.Run is {AreaTransition:true} transitionRun&&transitionRun.RunId==oldRun.RunId;
        if(nextRun.Phase==LocalDungeonPhase.Idle&&oldRun.Phase!=LocalDungeonPhase.Idle
            &&previous?.Runtime is {} returning&&(oldRun.RunId==previous.Run?.RunId||oldRun.RunId==previous.PersonalScene?.Fence.SceneId)
            &&!areaTransition)
        {
            var character=account.Selected!;var progression=character.Gameplay.Progression;
            uint hp=checked((uint)character.Stats.Get("hp_max")),mp=checked((uint)character.Stats.Get("mp_max"));
            if(progression.Hp!=hp||progression.Mp!=mp||character.State!=0)
            {
                var restored=character with {Revision=checked(character.Revision+1),State=0,
                    Gameplay=character.Gameplay with {Progression=progression with {Hp=hp,Mp=mp}}};
                restoration=await assets.PrepareGameplayChangeAsync(account,stock,restored,stock,token);
                LocalPreparedGameplayProof.Validate(restoration,account,stock,restored,stock);
                account=restoration.ProposedAccount;stock=restoration.ProposedAssets;
                changes[0]=account;changes[1]=stock;
            }
            var point=shared.Runtime?.Phase==LocalRaidSharedRuntimePhase.Running
                ?shared.Runtime.OpenPreyDeck
                    ??(returning.Stage.Scope.RaidType==2&&returning.Mechanics.FiendwarDomain is {} fwDom
                        ?ResolveFiendwarReturnPoint(returning,shared.Run??returning.Runs.Values.FirstOrDefault(r=>r.RunId==oldRun.RunId),fwDom,identity.Uid)
                        :returning.Reservation.Lobby.WaitingPoint)
                :returning.Reservation.Lobby.RecruitingPoint;
            changes.Add(channel with {Position=point,LastTransition=null});
            changes.Add(new LocalTownRecovery(identity.OwnerGuid,identity.Epoch,identity.Uid,oldRun.RunId){SelectorOnly=oldRun.Phase==LocalDungeonPhase.Selecting});
            changes.Add(LocalRaidSharedTownRecovery.Create(previous,oldRun.RunId,account.Selected!.Revision,point));
        }
        // The timer also expires for players who have already returned to the waiting room.
        // Move them off the dissolved raid's map with the same C35/N120 barrier as a room exit.
        else if(nextRun.Phase==LocalDungeonPhase.Idle&&shared.Runtime is {TimedOut:true} expired
            &&!LocalRaidLobbyRules.SameArea(channel.Position,expired.Reservation.Lobby.RecruitingPoint))
        {
            var home=expired.Reservation.Lobby.RecruitingPoint;
            Guid returnId=shared.Run?.RunId??expired.RaidId;
            changes.Add(channel with {Position=home,LastTransition=null});
            changes.Add(new LocalTownRecovery(identity.OwnerGuid,identity.Epoch,identity.Uid,returnId){SelectorOnly=true});
            changes.Add(LocalRaidSharedTownRecovery.Create(projection,returnId,account.Selected!.Revision,home));
        }
        else if(nextRun.Phase==LocalDungeonPhase.Idle&&shared.Runtime?.OpenPreyDeck is {} deck
            &&LocalRaidLobbyRules.SameArea(channel.Position,shared.Runtime.Reservation.Lobby.WaitingPoint))
            changes.Add(channel with {Position=deck,LastTransition=null});
        else if(nextRun.Phase==LocalDungeonPhase.Idle&&shared.Runtime?.Phase!=LocalRaidSharedRuntimePhase.Running
            &&previous?.Runtime is {Stage.Scope.RaidType:3} previousPrey&&previousPrey.Reservation.Lobby.PreyDeck is {} oldDeck
            &&channel.Position?.Town==oldDeck.Town&&channel.Position.Area is 3 or 4 or 5)
            changes.Add(channel with {Position=previous.Runtime.Reservation.Lobby.RecruitingPoint,LastTransition=null});
        changes.Add(nextRun);
        if(shared.Run is {} currentRun)
        {
            var actors=context.Snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId);
            if(actors.Owner!=context.SessionId)throw new InvalidDataException("Foreign local actor projection");
            changes.Add(actors with {NextActor=Math.Max(actors.NextActor,
                Math.Max(currentRun.ActorHighWater,projection.PersonalScene?.ActorHighWater??0))});
        }
        if(nextRun.RunId!=oldRun.RunId)
        {changes.Add(LocalDungeonSettlementState.Empty);changes.Add(LocalDungeonPendingConfirmationState.Empty);}
        // The store materializes committed facts without the PVF presentation policy.
        // Bind the final snapshot, including any HP restoration performed above.
        if(progressionCatalog?.ExperiencePresentation is {} policy&&account.Selected is {} selected
            &&!ReferenceEquals(selected.Gameplay.Progression.ExperiencePresentation,policy))
        {
            var bound=selected with {Gameplay=LocalProgressionRules.BindExperiencePresentation(selected.Gameplay,progressionCatalog)};
            account=account with {Selected=bound,Characters=account.Characters.Select(c=>c.Id==bound.Id?bound:c).ToImmutableArray()};
            changes[0]=account;
        }
        var success=new CommandEffect("LocalRaidSharedSync",new LocalRaidSharedSyncOutcome(LocalRaidSharedSyncStatus.Updated,
            account,stock,projection,changes.ToImmutable()));
        bool Current()
        {
            if(!recruiting.TryGetIdentity(context.SessionId,out var now)||now!=identity)return false;
            var snap=recruiting.Snapshot;
            if(shared.Runtime is {} runtime)
                return RelevantCurrent(runtime,snap.Runtimes.GetValueOrDefault(runtime.RaidId),shared.Run,identity);
            return !(snap.Memberships.TryGetValue(identity.Account,out var member)&&member.Identity==identity
                &&snap.Runtimes.TryGetValue(member.RaidId,out var active)
                &&active.Phase!=LocalRaidSharedRuntimePhase.Ended
                &&!active.RetiredBindings.Contains(identity));
        }
        return new("LocalRaidSharedSync",Prepared:new ProjectionPrepared(success,Result(LocalRaidSharedSyncStatus.SnapshotChanged),Current,restoration));
        }
        catch{restoration?.Dispose();throw;}
    }

    private static bool RelevantCurrent(LocalRaidSharedRuntime expected,LocalRaidSharedRuntime? current,
        LocalRaidSharedRun? expectedRun,LocalPlayerIdentity identity)
    {
        if(current is null||LocalRaidSharedSettlementGate.Pending(current)||current.Generation!=expected.Generation||current.Phase!=expected.Phase||current.Stage.Scope!=expected.Stage.Scope
            ||!ReferenceEquals(current.Reservation,expected.Reservation)||current.RetiredBindings.Contains(identity)!=expected.RetiredBindings.Contains(identity))return false;
        var run=current.RunFor(identity);
        if(expectedRun is null)return run is null;
        if(run is null||run.RunId!=expectedRun.RunId||run.RoomGeneration!=expectedRun.RoomGeneration||run.Prepared!=expectedRun.Prepared
            ||run.Entered!=expectedRun.Entered||run.Cleared!=expectedRun.Cleared||run.AreaTransition!=expectedRun.AreaTransition
            ||run.ActorFirst!=expectedRun.ActorFirst||run.ActorHighWater!=expectedRun.ActorHighWater)return false;
        var before=expectedRun.Members.Single(member=>member.Identity==identity);var after=run.Members.Single(member=>member.Identity==identity);
        return before.Life==after.Life&&before.DeathCycle==after.DeathCycle&&before.DeathAtTick==after.DeathAtTick
            &&ReferenceEquals(before.PersonalScene,after.PersonalScene);
    }

    private static LocalDungeonState ProjectRun(LocalAccountSnapshot account,LocalRaidSharedPlayerProjection projection,LocalDungeonState old)
    {
        if(projection.Runtime is not {Phase:LocalRaidSharedRuntimePhase.Running} runtime||projection.Run is not {} run
            ||run.Members.SingleOrDefault(member=>member.Identity==projection.Identity) is not {} own
            ||own.Life==LocalRaidSharedMemberLife.Exited)return LocalDungeonState.Empty;
        if(own.PersonalScene is {Active:true} personal)
        {
            // A one-room compatibility mirror only. The source layout and
            // parent run remain unchanged in the central raid publication.
            var view=run.Prepared.Layout with {Start=personal.Room,Rooms=[personal.Room]};
            var personalInitialized=old.RunId==personal.Fence.SceneId?old.InitializedRooms:ImmutableHashSet<(byte X,byte Y)>.Empty;
            if(personal.Phase==LocalRaidSharedPersonalScenePhase.Ready)personalInitialized=personalInitialized.Add((personal.Room.X,personal.Room.Y));
            return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,
                personal.Phase==LocalRaidSharedPersonalScenePhase.Loading?LocalDungeonPhase.Loading:LocalDungeonPhase.Ready,
                LocalRaidDungeonExecutor.Gate(runtime.Stage.Scope.RaidType),[run.Prepared.Dungeon],view,run.Seed)
            {
                RunId=personal.Fence.SceneId,RequestedDungeon=run.Prepared.Dungeon,ActorFirst=personal.ActorFirst==0?(ushort)402:personal.ActorFirst,
                RewardLevel=account.Selected.Level,PartyMemberCount=1,StartedAtTimestamp=personal.EnteredAtTick,
                Room=personal.Room,DeadActors=personal.DeadActors,Visited=ImmutableHashSet.Create((personal.Room.X,personal.Room.Y)),
                InitializedRooms=personalInitialized,DeathCycle=own.DeathCycle
            };
        }
        var phase=!run.Entered?LocalDungeonPhase.Selecting:own.Life==LocalRaidSharedMemberLife.Loading||own.PersonalScene?.AwaitingParentLoad==true
            ?LocalDungeonPhase.Loading:LocalDungeonPhase.Ready;
        var initialized=old.RunId==run.RunId?old.InitializedRooms:ImmutableHashSet<(byte X,byte Y)>.Empty;
        if(own.Life is LocalRaidSharedMemberLife.Ready or LocalRaidSharedMemberLife.Dead)initialized=initialized.Add((run.Room.X,run.Room.Y));
        return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,phase,LocalRaidDungeonExecutor.Gate(runtime.Stage.Scope.RaidType),
            [run.Prepared.Dungeon],run.Prepared.Layout,run.Seed)
        {
            RunId=run.RunId,RequestedDungeon=run.Prepared.Dungeon,ActorFirst=run.ActorFirst,RewardLevel=account.Selected.Level,
            PartyMemberCount=checked((byte)run.Members.Length),StartedAtTimestamp=run.StartedAtTick,DeadActors=run.DeadActors,
            Room=run.Room,Visited=run.Visited,InitializedRooms=initialized,DungeonCleared=run.Cleared,
            DeathCycle=own.DeathCycle,
            ClearedRooms=old.RunId==run.RunId?old.ClearedRooms:ImmutableHashSet<(byte X,byte Y)>.Empty,
            Death=own.Life==LocalRaidSharedMemberLife.Dead
                ?old.RunId==run.RunId&&old.Death is {} death?death:new(0,0,0,own.DeathAtTick??run.StartedAtTick,"shared-forfeiture")
                :null
        };
    }
    private sealed class ProjectionPrepared(CommandEffect success,CommandEffect stale,Func<bool> current,IPreparedLocalAssetsWrite? restoration):IPreparedCommandEffect
    {
        public CommandEffect Success=>success;
        public CommandEffect? Commit()
        {
            if(!current())return stale;
            try{restoration?.Commit();return null;}catch(LocalEntryPersistenceException){return stale;}
        }
        public void Dispose()=>restoration?.Dispose();
    }
    private static LocalTownPoint ResolveFiendwarReturnPoint(LocalRaidSharedRuntime runtime,LocalRaidSharedRun? run,FiendwarDomainSnapshot fwDom,ushort uid)
    {
        int baseArea=FiendwarDomainPlanner.BaseArea(runtime.Reservation.Program);
        var basePoint=runtime.Reservation.Raid.Mode==LocalRaidMode.Guide
            ?runtime.Reservation.Lobby.SingleWaitingPoint??runtime.Reservation.Lobby.WaitingPoint
            :runtime.Reservation.Lobby.WaitingPoint;
        int area=fwDom.MemberAreas.GetValueOrDefault(uid,baseArea);
        if(area==baseArea||area<=0)return basePoint;
        if(run is not null&&run.EnteredScenes.TryGetValue(uid,out var scene)&&scene.Position is {} enteredPos&&enteredPos.Area==area)
            return enteredPos;
        return basePoint with {Area=checked((ushort)area)};
    }
}
