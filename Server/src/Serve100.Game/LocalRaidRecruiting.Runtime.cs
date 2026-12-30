using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed partial class LocalRaidRecruiting
{
    private enum RuntimeOperation {Reserve,Finalize,Abort,Input,Clock,Read,ReserveRevival,ConfirmRevival,AbortRevival,ConfirmReward,ConfirmAttemptClose,PendingSirocoTerminal,Rejoin,SkipPhaseBreak,PreyBoarding}
    private sealed record RuntimeCommand(RuntimeOperation Operation,LocalPlayerIdentity? Player=null,Guid Id=default,
        LocalRaidSharedRuntimeInput? Input=null,LocalRaidSharedCommittedAdmission? Committed=null,
        LocalRaidSharedAdmissionRollback? Rollback=null,LocalRaidSharedRunFence? RevivalFence=null,ushort RevivalTargetUid=0,
        LocalRaidSharedCommittedRevival? RevivalProof=null,LocalRaidSharedRevivalRollback? RevivalRollback=null,
        LocalRaidSharedCommittedReward? RewardProof=null,LocalRaidSharedClosedAttempt? AttemptProof=null,
        uint? ExpectedWireRaidId=null):SessionCommand;
    private sealed record RuntimePublication(LocalRaidSharedRuntimeOutcome Result,LocalRaidRecruitingState? Next):IModuleOutcome
    {
        public string Status=>Result.Result.ToString();
        public ImmutableArray<IModuleState> StateChanges=>Next is null?[]:[Next];
    }
    public Task<LocalRaidSharedRuntimeOutcome> ReserveRuntimeAsync(LocalPlayerIdentity leader,Guid requestId,CancellationToken token=default)
        =>SubmitRuntime(new(RuntimeOperation.Reserve,leader,requestId),token);
    public Task<LocalRaidSharedRuntimeOutcome> FinalizeRuntimeAsync(Guid reservationId,LocalRaidSharedCommittedAdmission committed,CancellationToken token=default)
        =>SubmitRuntime(new(RuntimeOperation.Finalize,Id:reservationId,Committed:committed),token);
    public Task<LocalRaidSharedRuntimeOutcome> AbortRuntimeAsync(Guid reservationId,LocalRaidSharedAdmissionRollback rollback,CancellationToken token=default)
        =>SubmitRuntime(new(RuntimeOperation.Abort,Id:reservationId,Rollback:rollback),token);
    private const string RevivalPending="A pending coin commit must resolve before another shared room/source transition";
    private const string EntryClockPending="Shared clock due work must drain before entry";
    public static TimeSpan LoadingTimeout {get;}=TimeSpan.FromSeconds(45);

    public async Task<LocalRaidSharedRuntimeOutcome> SubmitRuntimeAsync(LocalPlayerIdentity actor,LocalRaidSharedRuntimeInput input,CancellationToken token=default)
    {
        var command=new RuntimeCommand(RuntimeOperation.Input,actor,Input:input);
        var outcome=await SubmitRuntime(command,token);
        // A C39 is a one-shot report. A coin debit in another room must not eat
        // it. Wait outside the shared owner so confirm/rollback can run. Reuse
        // the same dispatcher ordinal, room fence and actor, never a fresh run.
        var fence=input switch
        {
            LocalRaidSharedMonsterDeathInput death=>death.Fence,
            LocalRaidSharedSirocoTerminalInput terminal=>terminal.Fence,
            LocalRaidSharedSourceSymbolInput symbol=>symbol.Fence,
            _=>null
        };
        if(fence is not null&&outcome is {Result:LocalRaidSharedRuntimeStatus.Rejected,Reason:RevivalPending,Runtime:{} blocked}
            &&blocked.RaidId==fence.RaidId&&blocked.Runs.GetValueOrDefault(fence.PartyId) is {} own
            &&own.RunId==fence.RunId&&own.RoomGeneration==fence.RoomGeneration
            &&own.Members.Any(row=>row.Identity==actor&&row.Life==LocalRaidSharedMemberLife.Ready))
        {
            long deadline=Environment.TickCount64+3000;
            int delay=5;
            while(outcome is {Result:LocalRaidSharedRuntimeStatus.Rejected,Reason:RevivalPending})
            {
                if(Environment.TickCount64>=deadline)return outcome;
                if(Snapshot.Runtimes.TryGetValue(fence.RaidId,out var current)&&PendingRevival(current))
                {
                    await Task.Delay(delay,token);
                    delay=Math.Min(40,delay*2);
                    continue;
                }
                outcome=await SubmitRuntime(command,token);
            }
        }
        if(input is not LocalRaidSharedEnterInput enter
            ||outcome is not {Result:LocalRaidSharedRuntimeStatus.Rejected,Reason:EntryClockPending})
            return outcome;

        // Nothing was committed for the rejected input. Advance the clock on the
        // same owner, then revalidate the original request and its run fence.
        var clock=await SubmitRuntime(new(RuntimeOperation.Clock,Id:enter.Fence.RaidId),token);
        if(clock.Result==LocalRaidSharedRuntimeStatus.Rejected)return outcome with {Reason=clock.Reason};
        var retried=await SubmitRuntime(command,token);
        return clock.Changed?retried with {Changed=true}:retried;
    }
    public async Task<LocalRaidSharedRuntimeOutcome> AdvanceRuntimeClockAsync(Guid raidId,CancellationToken token=default)
    {
        LocalRaidSharedRuntimeOutcome? boarding=null;
        if(Snapshot.Runtimes.GetValueOrDefault(raidId) is {Phase:LocalRaidSharedRuntimePhase.Running,Reservation.Raid:{RaidType:3,Mode:LocalRaidMode.Normal}})
            boarding=await SubmitRuntime(new(RuntimeOperation.PreyBoarding,Id:raidId),token);
        var clock=await SubmitRuntime(new(RuntimeOperation.Clock,Id:raidId),token);
        return boarding?.Changed==true&&clock.Result==LocalRaidSharedRuntimeStatus.ClockSkipped
            ?clock with {Changed=true,Result=LocalRaidSharedRuntimeStatus.ClockAdvanced}:clock;
    }
    public Task<LocalRaidSharedRuntimeOutcome> ReadRuntimeAsync(LocalPlayerIdentity actor,CancellationToken token=default)
        =>SubmitRuntime(new(RuntimeOperation.Read,actor),token);
    private async Task<LocalRaidSharedRuntimeOutcome> SubmitRuntime(RuntimeCommand command,CancellationToken token)
    {
        var result=await _owner.SubmitAsync(command,token);
        var outcome=result.Outcome is RuntimePublication publication?publication.Result:throw new InvalidOperationException("Runtime owner omitted its result");
        if(command.Operation is RuntimeOperation.Input or RuntimeOperation.Clock or RuntimeOperation.ConfirmRevival or RuntimeOperation.AbortRevival
            &&HasCompletablePendingSirocoTerminal(outcome.Runtime))
        {
            var follow=await _owner.SubmitAsync(new RuntimeCommand(RuntimeOperation.PendingSirocoTerminal,Id:outcome.Runtime!.RaidId),token);
            if(follow.Outcome is RuntimePublication {Result:{Changed:true} completed})
            {
                var callerRun=command.Player is {} caller
                    ?completed.Runtime?.RunFor(caller):completed.Run;
                var callerParty=command.Player is {} callerIdentity
                    ?completed.Parties.SingleOrDefault(row=>row.Members.Any(member=>member.Identity==callerIdentity)):completed.Party;
                return completed with {Result=outcome.Result,Run=callerRun,Party=callerParty};
            }
        }
        return outcome;
    }
    private static InvalidDataException RuntimeBad(string reason)=>new(reason);
    private static ImmutableArray<LocalPlayerIdentity> EndedRuntimeRecipients(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime)
    {
        var seen=new HashSet<LocalPlayerIdentity>();
        var builder=ImmutableArray.CreateBuilder<LocalPlayerIdentity>();
        foreach(var member in runtime.Reservation.Raid.Members)
            if(seen.Add(member.Identity))builder.Add(member.Identity);
        foreach(var (identity,raidId) in state.RuntimeProjectionBindings)
            if(raidId==runtime.RaidId&&seen.Add(identity))builder.Add(identity);
        return builder.ToImmutable();
    }
    private CommandEffect RuntimeEffect(LocalRaidRecruitingState before,LocalRaidRecruitingState? next,
        LocalRaidSharedRuntimeStatus status,LocalRaidSharedRuntime? runtime=null,LocalRaidSharedRun? run=null,string? reason=null,
        Func<bool>? validate=null,LocalPlayerIdentity? actor=null,LocalRaidSharedRevivalClaim? revival=null,
        ImmutableArray<PreyDeckEntryDecision> deckDecisions=default)
    {
        if(next is not null)next=PruneEndedRuntimes(next);
        var state=next??before;
        var activeRaid=runtime is null?null:state.Raids.GetValueOrDefault(runtime.RaidId);
        var parties=runtime is null?ImmutableArray<LocalSharedRaidParty>.Empty:state.Parties.Values.Where(party=>party.RaidId==runtime.RaidId).OrderBy(party=>party.Index).ToImmutableArray();
        var subject=actor??activeRaid?.Leader??runtime?.Reservation.Raid.Leader;
        var recipients=runtime is null?ImmutableArray<LocalPlayerIdentity>.Empty
            :activeRaid is not null?activeRaid.Members.Select(member=>member.Identity).ToImmutableArray()
            :EndedRuntimeRecipients(state,runtime);
        var result=new LocalRaidSharedRuntimeOutcome(status,next is not null,(next??before).Version,runtime,runtime?.Reservation,run,
            recipients,reason)
            {Raid=activeRaid,Parties=parties,RevivalClaim=revival,DeckDecisions=deckDecisions.IsDefault?[]:deckDecisions,
                Party=parties.SingleOrDefault(party=>party.Members.Any(member=>member.Identity==subject))};
        var success=new CommandEffect("LocalRaidSharedRuntime",new RuntimePublication(result,next));
        if(next is null)return success;
        var oldRuntime=before.Runtimes.GetValueOrDefault(runtime!.RaidId);
        var oldParties=before.Parties.Values.Where(party=>party.RaidId==runtime.RaidId).OrderBy(party=>party.Index).ToImmutableArray();
        var failure=new CommandEffect("LocalRaidSharedRuntime",new RuntimePublication(new LocalRaidSharedRuntimeOutcome(LocalRaidSharedRuntimeStatus.Rejected,false,
            before.Version,oldRuntime,oldRuntime?.Reservation,run is null?null:oldRuntime?.Runs.GetValueOrDefault(run.PartyId),
            Recipients:[],Reason:"Runtime publication fences changed")
            {Raid=before.Raids.GetValueOrDefault(runtime.RaidId),Parties=oldParties,
                DeckDecisions=deckDecisions.IsDefaultOrEmpty?[]:deckDecisions.Select(row=>row.Reason=="Entered"
                    ?row with {Reason="PublicationFenceChanged"}:row).ToImmutableArray(),
                Party=oldParties.SingleOrDefault(party=>party.Members.Any(member=>member.Identity==subject))},null));
        return new("LocalRaidSharedRuntime",Prepared:new Prepared(success,failure,()=>ValidPartyPublication(before,next)
            &&ValidRuntimePublication(before,next)&&ValidPersonalScenePublication(before,next)&&ValidSirocoTerminalPublication(before,next)&&(validate?.Invoke()??true)));
    }
    private CommandEffect RuntimeReject(LocalRaidRecruitingState state,string reason,LocalRaidSharedRuntime? runtime=null,LocalPlayerIdentity? actor=null)
        =>RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.Rejected,runtime,reason:reason,actor:actor);
    private CommandEffect ExecuteRuntime(LocalRaidRecruitingState state,RuntimeCommand command)
    {
        if(_runtimeServices is null&&command.Operation!=RuntimeOperation.Read)return RuntimeReject(state,"Shared runtime source consumers are not configured");
        if(state.Version==long.MaxValue)return RuntimeReject(state,"Shared version exhausted");
        try
        {
            return command.Operation switch
            {
                RuntimeOperation.Reserve=>ReserveRuntime(state,command.Player!,command.Id),
                RuntimeOperation.Finalize=>FinalizeRuntime(state,command.Id,command.Committed!),
                RuntimeOperation.Abort=>AbortRuntime(state,command.Id,command.Rollback!),
                RuntimeOperation.Input=>RuntimeInput(state,command.Player!,command.Input!),
                RuntimeOperation.PreyBoarding=>RefreshPreyBoarding(state,command.Player,command.Id),
                RuntimeOperation.Clock=>RuntimeClock(state,command.Id),
                RuntimeOperation.Read=>RuntimeRead(state,command.Player!),
                RuntimeOperation.ReserveRevival=>ReserveRevival(state,command.Player!,command.RevivalFence!,command.RevivalTargetUid,command.Id),
                RuntimeOperation.ConfirmRevival=>ConfirmRevival(state,command.Id,command.RevivalProof!),
                RuntimeOperation.AbortRevival=>AbortRevival(state,command.Id,command.RevivalRollback!),
                RuntimeOperation.ConfirmReward=>ConfirmRuntimeReward(state,command.Id,command.RewardProof!),
                RuntimeOperation.ConfirmAttemptClose=>ConfirmRuntimeAttemptClose(state,command.Id,command.AttemptProof!),
                RuntimeOperation.PendingSirocoTerminal=>CompletePendingSirocoTerminal(state,command.Id),
                RuntimeOperation.Rejoin=>RuntimeRejoin(state,command.Player!,command.ExpectedWireRaidId),
                RuntimeOperation.SkipPhaseBreak=>RuntimeSkipPhaseBreak(state,command.Player!),
                _=>throw new InvalidOperationException("Unknown closed runtime operation")
            };
        }
        catch(InvalidDataException error){return RejectCurrent(error.Message);}
        catch(StageRuntimeException error){return RejectCurrent(error.Message);}
        catch(OverflowException){return RejectCurrent("Runtime identity/version/actor bounds exhausted");}
        CommandEffect RejectCurrent(string reason)
        {
            var runtime=command.Player is {} actor&&state.Memberships.TryGetValue(actor.Account,out var binding)&&binding.Identity==actor
                ?state.Runtimes.GetValueOrDefault(binding.RaidId)
                :command.Player is {} rejoinActor&&state.Runtimes.Values.SingleOrDefault(candidate=>candidate.Phase==LocalRaidSharedRuntimePhase.Running&&candidate.DisconnectedMembers.ContainsKey(rejoinActor.Account)) is {} discRuntime
                    ?discRuntime
                    :state.Runtimes.Values.SingleOrDefault(candidate=>candidate.RaidId==command.Id||candidate.Reservation.ReservationId==command.Id);
            return RuntimeReject(state,reason,runtime,command.Player);
        }
    }
    private bool RuntimeQualified(LocalPlayerIdentity player,LocalRaidSharedRuntime runtime,bool allowDead=false)
        =>RuntimeQualified(Snapshot,player,runtime,allowDead);
    private bool RuntimeQualified(LocalRaidRecruitingState state,LocalPlayerIdentity player,LocalRaidSharedRuntime runtime,bool allowDead=false)
    {
        var currentRaid=state.Raids.GetValueOrDefault(runtime.RaidId);
        bool isMember=currentRaid is not null
            ?currentRaid.Members.Any(member=>member.Identity==player)
            :runtime.Reservation.Raid.Members.Any(member=>member.Identity==player)
                ||state.RuntimeProjectionBindings.GetValueOrDefault(player)==runtime.RaidId
                    &&runtime.Reservation.Raid.Members.Any(member=>member.Identity.Account==player.Account&&member.Identity.Uid==player.Uid);
        if(!_participants.IsCurrent(player)||runtime.RetiredBindings.Contains(player)
            ||runtime.DisconnectedMembers.ContainsKey(player.Account)||!isMember)return false;
        var snapshot=player.Session.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>();var channel=snapshot.Get<LocalChannelState>();
        return snapshot.Active&&account?.Selected is {} character&&LocalEntryRules.Owns(account,player.OwnerGuid)
            &&account.Account==player.Account&&account.Epoch==player.Epoch&&character.Id==player.Uid
            &&account.Phase==LocalEntryPhase.TownReady&&(allowDead||character.Gameplay.Progression.Hp>0)
            &&channel is {Ready:true}&&channel.SelectionGeneration==player.SelectionGeneration
            &&LocalRaidLobbyRules.ChannelType(channel.Kind)==runtime.Reservation.Raid.ChannelType
            &&player.ChannelId==runtime.Reservation.Raid.ChannelId&&player.ChannelType==runtime.Reservation.Raid.ChannelType
            &&_catalog.Get(runtime.Reservation.Raid.RaidType)?.SourceHash==runtime.Reservation.Lobby.SourceHash
            &&StageRuntimeKernel.SourceIdentity(_runtimeServices!.GetProgram(runtime.Stage.Scope.RaidType,runtime.Reservation.Raid.Mode))==runtime.Stage.Scope.SourceIdentity
            &&LocalRaidLobbyRules.Eligible(character,runtime.Reservation.Lobby,channel.RelaxedClient110Admission);
    }
    private CommandEffect ReserveRuntime(LocalRaidRecruitingState state,LocalPlayerIdentity leader,Guid requestId)
    {
        if(requestId==Guid.Empty)throw RuntimeBad("Activation request identity is required");
        if(state.Memberships.TryGetValue(leader.Account,out var membership)&&membership.Identity==leader
            &&state.Runtimes.TryGetValue(membership.RaidId,out var old))
            return old.Reservation.RequestId==requestId&&(state.Raids.GetValueOrDefault(old.RaidId)?.Leader??old.Reservation.Raid.Leader)==leader&&RuntimeQualified(state,leader,old,true)
                ?RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.ReservationReplay,old)
                :RuntimeReject(state,"This raid already owns a different runtime reservation",old);
        var raid=FindRaid(state,leader);
        if(state.Runtimes.Count>=_maximumParticipants)throw RuntimeBad("Shared runtime capacity reached");
        if(raid is null||raid.Leader!=leader||raid.Phase!=LocalRaidPhase.Recruiting||!Qualify(leader,out _,out _,out var lobby))
            throw RuntimeBad("Activation requires the exact current recruiting leader");
        lobby=LocalRaidModeRules.Lobby(lobby,raid.Mode);
        var before=state;
        var parties=state.Parties.Values.Where(party=>party.RaidId==raid.RaidId).OrderBy(party=>party.Index).ToImmutableArray();
        if(raid.Members.Length<lobby.MinimumMembers)throw RuntimeBad("Raid start minimum member count is not met");
        // A lone unassigned leader can start Anton/Luke/Fiendwar/Prey/Siroco/Ozma or Guide at the waiting NPC.
        // Normal Prey records its formation mark here and forms a real party on the ship.
        if((raid.RaidType is 0 or 1 or 2 or 3||raid.Mode==LocalRaidMode.Guide
            ||raid is {RaidType:6,Mode:LocalRaidMode.Normal or LocalRaidMode.Hard}
            ||raid is {RaidType:7,Mode:LocalRaidMode.Normal})&&parties.IsEmpty
            &&raid.Members is [{GroupNumber:0,PreySlotCode:0} lone]&&lone.Identity==leader)
        {
            raid=raid with {Version=state.Version+1,Members=[lone with {GroupNumber=1,PreySlotCode=raid.RaidType==3?(byte)11:(byte)0}]};
            if(raid is not {RaidType:3,Mode:LocalRaidMode.Normal})
            {
                ushort high=state.ChannelPartyIndices.GetValueOrDefault(raid.ChannelId);
                if(high==ushort.MaxValue)throw RuntimeBad("Shared party channel indices are exhausted");
                var party=NewParty(raid,(ushort)(high+1),1,[new(leader,0)]);
                parties=[party];
                state=state with {Raids=state.Raids.SetItem(raid.RaidId,raid),Parties=state.Parties.Add(party.PartyId,party),
                    ChannelPartyIndices=state.ChannelPartyIndices.SetItem(raid.ChannelId,party.Index)};
            }
        }
        if(raid is {RaidType:3,Mode:LocalRaidMode.Normal}?(!parties.IsEmpty||!ValidPreyMarks(raid,lobby.MaximumParties,true))
            :parties.IsEmpty||parties.Any(party=>!ValidParty(state,party))
            ||parties.Sum(party=>party.Members.Length)!=raid.Members.Length||raid.Members.Any(member=>member.GroupNumber==0))
            throw RuntimeBad("Every real member must have exactly one valid assigned party");
        foreach(var member in raid.Members)
            if(!Qualify(member.Identity,out _,out var channel,out var rules)||rules.SourceHash!=raid.SourceHash
                ||!LocalRaidLobbyRules.IsWaitingPoint(channel.Position,lobby,raid.Mode))throw RuntimeBad("All real members must be qualified and waiting");
        var services=_runtimeServices!;var program=services.GetProgram(raid.RaidType,raid.Mode);
        if(program.RaidType!=raid.RaidType||program.Mode!=raid.Mode||program.Common.RaidMemberMax<raid.Members.Length)throw RuntimeBad("Prepared runtime source roster bound differs");
        foreach(var kind in Enum.GetValues<LocalRaidSharedRuntimeEventKind>().Where(kind=>kind!=LocalRaidSharedRuntimeEventKind.SourceSymbol))
            if(!services.Supports(kind,program,null))throw RuntimeBad("Missing shared runtime source consumer: "+kind);
        long generation=checked(state.RuntimeGeneration+1);long tick=services.Time.GetTimestamp();var utc=services.Time.GetUtcNow();
        var scope=new StageExecutionScope(_owner.Id,generation,raid.RaidId,raid.RaidType,0,1,StageRuntimeKernel.SourceIdentity(program));
        ulong seed=BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8));var evidence=Guid.NewGuid();
        var initialized=LocalRaidInitialization.Prepare(program,scope,raid.Members.Select(member=>member.Identity.Uid).ToImmutableArray(),
            evidence,tick,utc,services.Time.TimestampFrequency,seed);
        var context=new LocalRaidSharedPlanningContext(LocalRaidSharedRuntimeEventKind.Activation,program,initialized.Before,initialized.Mechanics,
            null,null,null,leader,null,evidence,tick,utc,services.Time.TimestampFrequency);
        var planner=services.CreatePlanner(context);var dependencies=Dependencies(program,planner);
        var first=new StageRuntimeKernel().Plan(program,initialized.Before,new(scope,0,tick,evidence,initialized.Activation(planner)),dependencies);
        CheckConsumers(first);var mechanics=planner.Materialize(first,dependencies);
        var materialized=services.MaterializeExternal(context,first,mechanics);
        if(!materialized.Runs.IsEmpty||materialized.Stage.Scope!=scope)throw RuntimeBad("Initial shared materialization cannot mint a run or change its source scope");
        var reservation=new LocalRaidSharedRuntimeReservation(Guid.NewGuid(),requestId,raid,parties,lobby,program,initialized.Image,materialized.Stage,materialized.Mechanics);
        var runtime=new LocalRaidSharedRuntime(raid.RaidId,generation,1,LocalRaidSharedRuntimePhase.DebitPending,reservation,materialized.Stage,materialized.Mechanics,
            new(services.Time.TimestampFrequency,tick,utc,seed),null,ImmutableDictionary<Guid,LocalRaidSharedRun>.Empty,
            ImmutableHashSet<LocalPlayerIdentity>.Empty,[new LocalRaidSharedRuntimeEvent(1,LocalRaidSharedRuntimeEventKind.Activation,null,leader,null,[LocalRaidSharedSourceServices.FreezeForPublication(first)])
                {SourceEffects=materialized.Effects,PhaseGeneration=scope.PhaseGeneration}],2);
        var next=state with {Version=state.Version+1,RuntimeGeneration=generation,Runtimes=state.Runtimes.Add(raid.RaidId,runtime),
            Raids=state.Raids.SetItem(raid.RaidId,raid with {Phase=LocalRaidPhase.Preparing,Version=state.Version+1}),
            Pending=state.Pending.RemoveRange(state.Pending.Where(pair=>pair.Value.RaidId==raid.RaidId).Select(pair=>pair.Key))};
        return RuntimeEffect(before,next,LocalRaidSharedRuntimeStatus.Reserved,runtime,validate:()=>raid.Members.All(member=>
            Qualify(member.Identity,out _,out var channel,out var rules)&&rules.SourceHash==raid.SourceHash
            &&LocalRaidLobbyRules.IsWaitingPoint(channel.Position,lobby,raid.Mode)&&DisplayCurrent(member)));
    }
    private bool MatchesReservation(LocalRaidSharedRuntime runtime,LocalRaidSharedAdmissionRequest request,LocalRaidSharedAdmissionReceipt receipt)
    {
        var reservation=runtime.Reservation;
        return ReferenceEquals(request.Raid,reservation.Raid)&&request.Parties.SequenceEqual(reservation.Parties)
            &&ReferenceEquals(request.Program,reservation.Program)&&ReferenceEquals(request.InitializationImage,reservation.InitializationImage)
            &&request.Lobby==reservation.Lobby&&receipt.Scope==reservation.InitializationImage.Scope
            &&receipt.RaidVersion==reservation.Raid.Version&&receipt.InitializationIdentity==reservation.InitializationImage.Identity
            &&request.Members.Select(member=>member.Identity).SequenceEqual(reservation.Raid.Members.Select(member=>member.Identity));
    }
    private CommandEffect FinalizeRuntime(LocalRaidRecruitingState state,Guid id,LocalRaidSharedCommittedAdmission proof)
    {
        var runtime=state.Runtimes.Values.SingleOrDefault(candidate=>candidate.Reservation.ReservationId==id)
            ??throw RuntimeBad("Unknown activation reservation");
        if(!MatchesReservation(runtime,proof.Request,proof.Receipt))throw RuntimeBad("Confirmed receipt differs from the exact frozen reservation");
        if(runtime.Admission is {} committed)return committed.IntentIdentity==proof.Receipt.IntentIdentity
            ?RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.ActivationReplay,runtime):RuntimeReject(state,"Different committed activation",runtime);
        if(runtime.Phase!=LocalRaidSharedRuntimePhase.DebitPending)throw RuntimeBad("Reservation no longer awaits its admission");
        if(StageRuntimeKernel.SourceIdentity(_runtimeServices!.GetProgram(runtime.Stage.Scope.RaidType,runtime.Reservation.Raid.Mode))!=runtime.Stage.Scope.SourceIdentity
            ||_catalog.Get(runtime.Stage.Scope.RaidType)?.SourceHash!=runtime.Reservation.Lobby.SourceHash)
            throw RuntimeBad("Committed reservation source changed; retain it for explicit resolution");
        bool gone=runtime.RetiredBindings.Contains(runtime.Reservation.Raid.Leader)
            ||runtime.Reservation.Raid.Members.All(member=>runtime.RetiredBindings.Contains(member.Identity));
        var activated=runtime with {Version=runtime.Version+1,Admission=proof.Receipt,
            Phase=gone?LocalRaidSharedRuntimePhase.Ended:LocalRaidSharedRuntimePhase.Running};
        if(!gone&&runtime.Mechanics.SharedSource is {PreparationStarted:false,StartAtTick:{} deadline} prep)
        {
            // Ticket validation and COMMIT take place after reservation. Start the
            // visible preparation window only when this admission can be published.
            long duration=checked(deadline-runtime.Origin.StartedAtTick);
            var confirmed=prep with {StartAtTick=checked(_runtimeServices.Time.GetTimestamp()+duration)};
            activated=activated with {Mechanics=runtime.Mechanics with {SharedSource=confirmed}};
        }
        var raid=state.Raids[runtime.RaidId];var next=state with {Version=state.Version+1,Runtimes=state.Runtimes.SetItem(runtime.RaidId,activated),
            Raids=state.Raids.SetItem(raid.RaidId,CapturePreyMemberLocations(raid,activated) with {Phase=gone?LocalRaidPhase.Failed:LocalRaidPhase.Running,Version=state.Version+1})};
        if(gone)next=ReleaseEndedRaid(next,activated);
        return RuntimeEffect(state,next,LocalRaidSharedRuntimeStatus.Activated,activated);
    }
    private CommandEffect AbortRuntime(LocalRaidRecruitingState state,Guid id,LocalRaidSharedAdmissionRollback proof)
    {
        var runtime=state.Runtimes.Values.SingleOrDefault(candidate=>candidate.Reservation.ReservationId==id)
            ??throw RuntimeBad("Unknown activation reservation");
        bool rollbackMatches=proof.UncommittedReservation is {} uncommitted?ReferenceEquals(uncommitted,runtime.Reservation)
            :proof.Request is {} request&&proof.Receipt is {} receipt&&MatchesReservation(runtime,request,receipt);
        if(runtime.Phase!=LocalRaidSharedRuntimePhase.DebitPending||runtime.Admission is not null||!rollbackMatches)
            throw RuntimeBad("Rollback does not match the still-pending reservation");
        var raid=state.Raids[runtime.RaidId];
        long version=state.Version+1;
        var departed=raid.Members.Where(member=>runtime.RetiredBindings.Contains(member.Identity)
            ||!_participants.IsCurrent(member.Identity)).Select(member=>member.Identity).ToHashSet();
        var runtimes=state.Runtimes.Remove(runtime.RaidId);
        var bindings=state.RuntimeProjectionBindings;
        LocalRaidRecruitingState next;
        if(departed.Count==0)
        {
            next=state with {Version=version,Runtimes=runtimes,
                Raids=state.Raids.SetItem(raid.RaidId,raid with {Phase=LocalRaidPhase.Recruiting,Version=version})};
        }
        else if(departed.Contains(raid.Leader)||departed.Count==raid.Members.Length)
        {
            // Recruiting policy: leader departure during pending admission dissolves the raid instead of stranding members.
            var memberships=state.Memberships;
            foreach(var member in raid.Members)
                if(memberships.GetValueOrDefault(member.Identity.Account) is {} current
                    &&current.Identity==member.Identity&&current.RaidId==raid.RaidId)
                    memberships=memberships.Remove(member.Identity.Account);
            var parties=state.Parties.RemoveRange(state.Parties.Where(pair=>pair.Value.RaidId==raid.RaidId).Select(pair=>pair.Key));
            var pending=state.Pending.RemoveRange(state.Pending.Where(pair=>pair.Value.RaidId==raid.RaidId
                ||departed.Contains(pair.Value.Applicant)||departed.Contains(pair.Value.Leader)).Select(pair=>pair.Key));
            foreach(var pair in bindings.Where(pair=>pair.Value==raid.RaidId).ToArray())
                bindings=bindings.Remove(pair.Key);
            next=state with {Version=version,Runtimes=runtimes,Raids=state.Raids.Remove(raid.RaidId),
                Memberships=memberships,Parties=parties,Pending=pending,RuntimeProjectionBindings=bindings};
        }
        else
        {
            var nextRaid=raid with {Phase=LocalRaidPhase.Recruiting,Version=version,
                Members=raid.Members.RemoveAll(member=>departed.Contains(member.Identity))};
            var memberships=state.Memberships;
            foreach(var leaving in departed)
            {
                if(memberships.GetValueOrDefault(leaving.Account) is {} current
                    &&current.Identity==leaving&&current.RaidId==raid.RaidId)
                    memberships=memberships.Remove(leaving.Account);
                if(bindings.GetValueOrDefault(leaving)==raid.RaidId)
                    bindings=bindings.Remove(leaving);
            }
            var pending=state.Pending.RemoveRange(state.Pending.Where(pair=>pair.Value.RaidId==raid.RaidId
                ||departed.Contains(pair.Value.Applicant)||departed.Contains(pair.Value.Leader)).Select(pair=>pair.Key));
            var parties=state.Parties;
            foreach(var partyId in state.Parties.Values.Where(party=>party.RaidId==raid.RaidId).Select(party=>party.PartyId).ToArray())
                foreach(var leaving in departed)
                    if(parties.TryGetValue(partyId,out var currentParty))
                        parties=RemovePartyMember(parties,currentParty,leaving,nextRaid,version);
            next=state with {Version=version,Runtimes=runtimes,Raids=state.Raids.SetItem(raid.RaidId,nextRaid),
                Memberships=memberships,Parties=parties,Pending=pending,RuntimeProjectionBindings=bindings};
        }
        return RuntimeEffect(state,next,LocalRaidSharedRuntimeStatus.Aborted,runtime);
    }
    private CommandEffect RuntimeRead(LocalRaidRecruitingState state,LocalPlayerIdentity player)
    {
        var account=player.Session.Snapshot.Get<LocalAccountSnapshot>();var channel=player.Session.Snapshot.Get<LocalChannelState>();
        if(account is null||channel is null||!_participants.IsCurrent(player)||!player.Session.Snapshot.Active||account.Selected?.Id!=player.Uid
            ||!LocalEntryRules.Owns(account,player.OwnerGuid)||account.Account!=player.Account||account.Epoch!=player.Epoch
            ||!channel.Ready||channel.SelectionGeneration!=player.SelectionGeneration)
            throw RuntimeBad("Runtime read requires its exact current real binding");
        LocalRaidSharedRuntime? runtime;
        if(state.Memberships.TryGetValue(player.Account,out var membership))
        {
            if(membership.Identity!=player)throw RuntimeBad("Runtime read cannot inherit another membership binding");
            runtime=state.Runtimes.GetValueOrDefault(membership.RaidId);
        }
        else runtime=FindEndedRuntime(state,player);
        // Recruiting and a new membership legitimately have no runtime yet.
        // They must not inherit an older ended raid or close another recipient.
        if(runtime is null)return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.Read,actor:player);
        if(LocalRaidLobbyRules.ChannelType(channel.Kind)!=runtime.Reservation.Raid.ChannelType)
            throw RuntimeBad("Runtime read channel differs from its exact source");
        return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.Read,runtime,
            runtime.RunFor(player),actor:player);
    }
    private static LocalRaidSharedRuntime RuntimeFor(LocalRaidRecruitingState state,LocalPlayerIdentity actor)
    {
        if(state.Memberships.TryGetValue(actor.Account,out var membership))
            return membership.Identity==actor&&state.Runtimes.TryGetValue(membership.RaidId,out var runtime)
                ?runtime:throw RuntimeBad("The current membership has no exact shared runtime");
        return FindEndedRuntime(state,actor)??throw RuntimeBad("No exact shared runtime membership");
    }
    private static LocalRaidSharedRuntime? FindEndedRuntime(LocalRaidRecruitingState state,LocalPlayerIdentity actor)
        =>state.RuntimeProjectionBindings.TryGetValue(actor,out var raidId)&&state.Runtimes.TryGetValue(raidId,out var runtime)
            &&runtime.Phase==LocalRaidSharedRuntimePhase.Ended
            &&!runtime.RetiredBindings.Contains(actor)
            &&runtime.Reservation.Raid.Members.Any(member=>member.Identity==actor
                ||member.Identity.Account==actor.Account&&member.Identity.Uid==actor.Uid)?runtime:null;
    private LocalRaidRecruitingState PruneEndedRuntimes(LocalRaidRecruitingState state)
    {
        var bindings=state.RuntimeProjectionBindings;
        foreach(var membership in state.Memberships.Values)bindings=bindings.SetItem(membership.Identity,membership.RaidId);
        foreach(var identity in bindings.Keys.Where(identity=>!_participants.IsCurrent(identity)
            &&!state.Memberships.Values.Any(member=>member.Identity==identity)).ToArray())bindings=bindings.Remove(identity);
        var runtimes=state.Runtimes;
        foreach(var runtime in runtimes.Values.Where(runtime=>runtime.Phase==LocalRaidSharedRuntimePhase.Ended))
            if(!PendingRevival(runtime)&&!PendingSettlement(runtime)
                &&!bindings.Any(pair=>pair.Value==runtime.RaidId&&_participants.IsCurrent(pair.Key)&&!runtime.RetiredBindings.Contains(pair.Key)))
                runtimes=runtimes.Remove(runtime.RaidId);
        return state with {Runtimes=runtimes,RuntimeProjectionBindings=bindings};
    }
    private static LocalRaidRecruitingState ReleaseEndedRaid(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime)
    {
        var memberships=state.Memberships.RemoveRange(state.Memberships.Where(pair=>pair.Value.RaidId==runtime.RaidId).Select(pair=>pair.Key));
        return state with {Raids=state.Raids.Remove(runtime.RaidId),Memberships=memberships,
            Parties=state.Parties.RemoveRange(state.Parties.Where(pair=>pair.Value.RaidId==runtime.RaidId).Select(pair=>pair.Key)),
            Pending=state.Pending.RemoveRange(state.Pending.Where(pair=>pair.Value.RaidId==runtime.RaidId).Select(pair=>pair.Key))};
    }
    private StageRuntimeDependencies Dependencies(StageProgram program,LocalRaidMechanicsPlanner planner)
    {
        var dependencies=new StageRuntimeDependencies(planner,LocalRaidClockUnits.LocalSeconds(program,_runtimeServices!.Time.TimestampFrequency),
            [StageMechanic.AuthoritativeDungeonEvents,StageMechanic.AuthoritativeSymbolInputs]);
        var preflight=StageRuntimeKernel.Preflight(program,dependencies);
        if(!preflight.Ready)throw RuntimeBad("Missing runtime dependencies: "+string.Join("; ",preflight.Missing));
        return dependencies;
    }
    private void CheckConsumers(StageExecutionPlan plan)
    {
        foreach(var request in plan.OrderedRequests)
            if(!_runtimeServices!.Consumes(request))throw RuntimeBad("Missing shared runtime effect consumer: "+request.GetType().Name);
    }
    // A source rule may finish Khazan from a verified death when C654 is absent.
    // Accept only that derived zero, never arbitrary symbols from a kill packet.
    internal static bool AllowsRuntimeSymbol(LocalRaidSharedPlanningContext context,StageOwnerSymbolValue value)
        =>context.Kind is LocalRaidSharedRuntimeEventKind.Clear or LocalRaidSharedRuntimeEventKind.SourceSymbol or LocalRaidSharedRuntimeEventKind.Revival
            ||context.Kind==LocalRaidSharedRuntimeEventKind.MonsterDeath&&value is {Symbol.Key:208,Value:0}
                &&context.Stage.Symbols.GetValueOrDefault(209)!=1&&LocalRaidSharedSourceServices.CanReportKhazanZero(context);

    private LocalRaidSharedRuntime PlanRuntime(LocalRaidSharedRuntime runtime,LocalRaidSharedRuntimeEventKind kind,
        LocalRaidSharedRun? beforeRun,LocalRaidSharedRun? afterRun,LocalPlayerIdentity? actor=null,ushort? monster=null,
        LocalRaidSharedSourceSymbolInput? symbol=null,LocalRaidSharedDeathReport? nativeDeathReport=null,LocalRaidSharedSirocoTerminalWitness? sirocoTerminal=null,
        ImmutableArray<int> fiendwarChangedAreas=default)
    {
        var services=_runtimeServices!;var program=runtime.Reservation.Program;
        if(!services.Supports(kind,program,afterRun?.Prepared??beforeRun?.Prepared))throw RuntimeBad("Missing source runtime consumer: "+kind);
        long tick=services.Time.GetTimestamp();var utc=services.Time.GetUtcNow();
        if(services.Time.TimestampFrequency!=runtime.Origin.TimestampFrequency||tick<runtime.Stage.ClockTick||utc<runtime.Origin.StartedAtUtc)
            throw RuntimeBad("Runtime clock origin moved backwards or changed units");
        var working=afterRun is null?runtime:runtime with {Runs=runtime.Runs.SetItem(afterRun.PartyId,afterRun)};
        var seedContext=new LocalRaidSharedPlanningContext(kind,program,runtime.Stage,runtime.Mechanics,working,beforeRun,afterRun,
            actor,monster,Guid.NewGuid(),tick,utc,services.Time.TimestampFrequency){SourceSymbol=symbol,SirocoTerminal=sirocoTerminal,NativeDeathReport=nativeDeathReport,
            FiendwarChangedAreas=fiendwarChangedAreas};
        var facts=services.Facts(seedContext);
        if(facts.IsDefault)throw RuntimeBad("Source consumer omitted its explicit fact list");
        var stage=runtime.Stage;var mechanics=runtime.Mechanics;var plans=ImmutableArray.CreateBuilder<StageExecutionPlan>();
        var effects=ImmutableArray.CreateBuilder<LocalRaidSharedSourceEffect>();
        foreach(var fact in facts)
        {
            if(fact is StageOwnerSymbolValue value&&!AllowsRuntimeSymbol(seedContext,value))
                throw RuntimeBad("Arbitrary shared symbol inputs are not enabled");
            var context=seedContext with {Stage=stage,Mechanics=mechanics,Runtime=working,
                ProposedRun=afterRun is null?null:working.Runs.GetValueOrDefault(afterRun.PartyId),EvidenceId=Guid.NewGuid()};
            var planner=services.CreatePlanner(context);var dependencies=Dependencies(program,planner);
            var plan=new StageRuntimeKernel().Plan(program,stage,new(stage.Scope,stage.Version,tick,context.EvidenceId,fact),dependencies);
            CheckConsumers(plan);mechanics=planner.Materialize(plan,dependencies);
            var materialized=services.MaterializeExternal(context,plan,mechanics);
            stage=materialized.Stage;mechanics=materialized.Mechanics;effects.AddRange(materialized.Effects);
            working=working with {Stage=stage,Mechanics=mechanics,Runs=materialized.Runs,Phase=materialized.Phase};
            plans.Add(LocalRaidSharedSourceServices.FreezeForPublication(plan));
            if(stage.Cleared||working.Phase==LocalRaidSharedRuntimePhase.Ended||stage.Scope!=runtime.Stage.Scope
                ||afterRun is not null&&(!working.Runs.TryGetValue(afterRun.PartyId,out var currentRun)
                    ||currentRun.RunId!=afterRun.RunId||currentRun.Members.All(member=>member.Life==LocalRaidSharedMemberLife.Exited)))break;
        }
        if(kind is LocalRaidSharedRuntimeEventKind.Enter or LocalRaidSharedRuntimeEventKind.Clear or LocalRaidSharedRuntimeEventKind.Clock or LocalRaidSharedRuntimeEventKind.PhaseBreakSkipped or LocalRaidSharedRuntimeEventKind.SourceSymbol or LocalRaidSharedRuntimeEventKind.Revival
            &&facts.IsEmpty)throw RuntimeBad("Required source event consumer produced no authoritative facts");
        var history=runtime.History.Add(new LocalRaidSharedRuntimeEvent(runtime.NextCursor,kind,afterRun?.RunId??beforeRun?.RunId,actor,monster,plans.ToImmutable())
            {SourceEffects=effects.ToImmutable(),RunAfter=afterRun is null?null:working.Runs.GetValueOrDefault(afterRun.PartyId),
                RunsAfter=working.Runs.Values.OrderBy(run=>run.PartyIndex).ToImmutableArray(),
                RoomGeneration=afterRun is null?0:working.Runs.GetValueOrDefault(afterRun.PartyId)?.RoomGeneration??afterRun.RoomGeneration,
                PhaseGeneration=working.Stage.Scope.PhaseGeneration,NativeDeathReport=nativeDeathReport,SourceQualifiedTerminal=sirocoTerminal});
        if(history.Length>256)history=history.RemoveAt(0);
        working=CountParticipation(runtime,working with {Stage=stage,Mechanics=mechanics,History=history,NextCursor=checked(runtime.NextCursor+1),
            PhaseCoinsUsed=stage.Scope.PhaseGeneration!=runtime.Stage.Scope.PhaseGeneration?0:working.PhaseCoinsUsed,
                PreyPartyTargets=stage.Scope!=runtime.Stage.Scope?ImmutableDictionary<byte,int>.Empty:working.PreyPartyTargets},
            afterRun,effects.ToImmutable(),nativeDeathReport,actor?.Uid,tick,services is LocalRaidSharedSourceServices);
        if(stage.Cleared&&!working.CompletedPhases.ContainsKey(stage.Scope.StageIndex))
            working=working with {CompletedPhases=working.CompletedPhases.Add(stage.Scope.StageIndex,
                new(stage,working.Participation,checked(runtime.Version+1),Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),utc))};
        return working;
    }
    private CommandEffect RuntimeClock(LocalRaidRecruitingState state,Guid raidId)
    {
        if(!state.Runtimes.TryGetValue(raidId,out var runtime)||runtime.Phase!=LocalRaidSharedRuntimePhase.Running)
            return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.ClockSkipped,runtime,reason:"This captured shared clock has already retired");
        if(LocalRaidSharedSettlementGate.Pending(runtime))
            return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.ClockSkipped,runtime,reason:"The complete source-phase ledger is awaiting confirmation");
        if(PendingRevival(runtime))return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.ClockSkipped,runtime,reason:"Pending coin commit resolution owns the runtime transition barrier");
        if(HasCompletablePendingSirocoTerminal(runtime))return CompletePendingSirocoTerminal(state,raidId,LocalRaidSharedRuntimeStatus.ClockAdvanced);
        long now=_runtimeServices!.Time.GetTimestamp();
        if(runtime.DisconnectedMembers.Values.Any(member=>member.DeadlineTick<=now))
            return ExpireDisconnectedMembers(state,runtime,now);
        if(runtime.Stage is {Cleared:true,Scope.RaidType:3,Scope.StageIndex:0}
            &&runtime.Reservation.Raid.Mode==LocalRaidMode.Normal
            &&runtime.Mechanics.SharedSource?.NextPhaseAtTick is {} scheduled&&now<scheduled
            &&PhaseBreakBlocker(state,runtime,state.Raids[raidId],now) is null)
        {
            var advanced=PlanRuntime(EndPhaseBreakAt(runtime,now),LocalRaidSharedRuntimeEventKind.Clock,null,null);
            return PublishRuntime(state,advanced,LocalRaidSharedRuntimeStatus.ClockAdvanced);
        }
        var due=NextRuntimeDue(runtime);
        var working=due is not null&&due.Value<=now?PlanRuntime(runtime,LocalRaidSharedRuntimeEventKind.Clock,null,null):runtime;
        if(working.Phase==LocalRaidSharedRuntimePhase.Running&&!working.Stage.Cleared
            &&!LocalRaidSharedSettlementGate.Pending(working)&&!PendingRevival(working))
            working=ExpireLoadingRuns(working,now);
        var actors=state.ChannelRuntimeActorIndices;
        List<(LocalPlayerIdentity Member,ushort Town,byte Side)>? deckProofs=null;
        var decisions=working.Stage.Scope.RaidType==3?ImmutableArray.CreateBuilder<PreyDeckEntryDecision>():null;
        if(decisions is not null&&working.Phase==LocalRaidSharedRuntimePhase.Running&&working.Stage.Scope==runtime.Stage.Scope
            &&!LocalRaidSharedSettlementGate.Pending(working)&&!PendingRevival(working))
            working=PlanPreyDeckEntries(state,working,ref actors,out deckProofs,decisions);
        var deckDecisions=decisions?.ToImmutable()??[];
        if(ReferenceEquals(working,runtime))
        {
            var raid=state.Raids[raidId];
            var captured=CapturePreyMemberLocations(raid,runtime);
            if(ReferenceEquals(raid,captured))
                return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.ClockSkipped,runtime,deckDecisions:deckDecisions);
            long version=state.Version+1;
            var next=state with {Version=version,Raids=state.Raids.SetItem(raidId,captured with {Version=version})};
            return RuntimeEffect(state,next,LocalRaidSharedRuntimeStatus.ClockAdvanced,runtime,deckDecisions:deckDecisions);
        }
        return PublishRuntime(state,working,LocalRaidSharedRuntimeStatus.ClockAdvanced,actors:actors,deckDecisions:deckDecisions,
            extraValidate:deckProofs is null?null:nextState=>deckProofs.All(row=>RuntimeQualified(nextState,row.Member,working)
                &&IsOnPreyDeckSide(row.Member.Session.Snapshot.Get<LocalChannelState>()?.Position,row.Town,row.Side)));
    }
    private long? NextRuntimeDue(LocalRaidSharedRuntime runtime)
    {
        if(HasCompletablePendingSirocoTerminal(runtime))return runtime.Stage.ClockTick;
        var vm=LocalRaidClockRules.NextDue(runtime.Stage);var source=_runtimeServices!.NextDue(runtime);
        var personal=NextPersonalSceneDue(runtime);if(personal is not null)source=source is null?personal:Math.Min(source.Value,personal.Value);
        if(!runtime.DisconnectedMembers.IsEmpty)
        {
            long disconnectDue=runtime.DisconnectedMembers.Values.Min(member=>member.DeadlineTick);
            source=source is null?disconnectDue:Math.Min(source.Value,disconnectDue);
        }
        return vm is null?source:source is null?vm:Math.Min(vm.Value,source.Value);
    }
    private CommandEffect PublishRuntime(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalRaidSharedRuntimeStatus status,
        LocalRaidSharedRun? run=null,LocalPlayerIdentity? validate=null,ImmutableDictionary<int,int>? actors=null,LocalRaidSharedRevivalClaim? revival=null,
        LocalSharedRaid? updatedRaid=null,ImmutableDictionary<Guid,LocalSharedRaidParty>? updatedParties=null,
        Func<LocalRaidRecruitingState,bool>? extraValidate=null,ImmutableArray<PreyDeckEntryDecision> deckDecisions=default,
        LocalSharedRaidParty? restoredSoloParty=null)
    {
        if(runtime.Phase==LocalRaidSharedRuntimePhase.Ended&&!runtime.DisconnectedMembers.IsEmpty)
            runtime=runtime with {DisconnectedMembers=ImmutableDictionary<string,LocalRaidDisconnectedMember>.Empty};
        var raid=updatedRaid??state.Raids.GetValueOrDefault(runtime.RaidId);
        var phase=runtime.Phase==LocalRaidSharedRuntimePhase.Ended
            ?runtime.Stage.Cleared?LocalRaidPhase.Cleared:LocalRaidPhase.Failed:LocalRaidPhase.Running;
        var workingRaid=raid is null?null:CapturePreyMemberLocations(raid,runtime) with {Phase=phase,Version=state.Version+1};
        var workingState=state with
        {
            Raids=workingRaid is null?state.Raids:state.Raids.SetItem(runtime.RaidId,workingRaid),
            Parties=updatedParties??state.Parties
        };
        if(restoredSoloParty is {} solo)
            workingState=workingState with {Parties=workingState.Parties.Add(solo.PartyId,solo),
                ChannelPartyIndices=workingState.ChannelPartyIndices.SetItem(solo.ChannelId,solo.Index)};
        runtime=ReconcilePersonalScenes(state,runtime,actors??state.ChannelRuntimeActorIndices,out var personalActors,workingState);actors=personalActors;
        runtime=runtime with {Version=runtime.Version+1};
        var next=workingState with {Version=state.Version+1,Runtimes=state.Runtimes.SetItem(runtime.RaidId,runtime),
            ChannelRuntimeActorIndices=actors??state.ChannelRuntimeActorIndices};
        if(runtime.Phase==LocalRaidSharedRuntimePhase.Ended)next=ReleaseEndedRaid(next,runtime);
        Func<bool>? combined=validate is null
            ?(extraValidate is null?null:()=>extraValidate(next))
            :(extraValidate is null?()=>RuntimeQualified(next,validate,runtime,true)
                :()=>RuntimeQualified(next,validate,runtime,true)&&extraValidate(next));
        return RuntimeEffect(state,next,status,runtime,run is null?null:runtime.Runs.GetValueOrDefault(run.PartyId),
            validate:combined,actor:validate,revival:revival,deckDecisions:deckDecisions);
    }
    private CommandEffect RuntimeInput(LocalRaidRecruitingState state,LocalPlayerIdentity actor,LocalRaidSharedRuntimeInput input)
    {
        var runtime=RuntimeFor(state,actor);
        if(LocalRaidSharedSettlementGate.Pending(runtime))return RuntimeReject(state,"The complete source-phase ledger is awaiting confirmation",runtime,actor);
        if(runtime.Phase!=LocalRaidSharedRuntimePhase.Running||!RuntimeQualified(state,actor,runtime,true))throw RuntimeBad("Input requires its current admitted runtime binding");
        if(PendingRevival(runtime)&&input is not (LocalRaidSharedLoadedInput or LocalRaidSharedPlayerDeathInput
            or LocalRaidSharedPersonalSceneInput {Action:LocalRaidSharedPersonalSceneAction.Loaded or LocalRaidSharedPersonalSceneAction.PlayerDeath}))
            throw RuntimeBad(RevivalPending);
        ushort sequence=input switch {LocalRaidSharedSelectInput v=>v.Sequence,LocalRaidSharedPreyTargetInput v=>v.Sequence,LocalRaidSharedFiendwarMoveAreaInput v=>v.Sequence,LocalRaidSharedEnterInput v=>v.Sequence,
            LocalRaidSharedLoadedInput v=>v.Sequence,LocalRaidSharedMoveInput v=>v.Sequence,LocalRaidSharedMonsterDeathInput v=>v.Sequence,
            LocalRaidSharedPlayerDeathInput v=>v.Sequence,LocalRaidSharedReturnInput v=>v.Sequence,LocalRaidSharedSourceSymbolInput v=>v.Sequence,
            LocalRaidSharedPersonalSceneInput v=>v.Sequence,
            LocalRaidSharedSirocoTerminalInput v=>v.Sequence,
            _=>throw RuntimeBad("Unknown closed runtime input")};
        string fingerprint=JsonSerializer.Serialize(input,input.GetType());
        if(input.DispatchOrdinal<0)throw RuntimeBad("Invalid actual dispatcher ordinal");
        if(runtime.InputCursors.TryGetValue(actor,out var cursor))
        {
            if(cursor.DispatchOrdinal>0&&input.DispatchOrdinal==0)throw RuntimeBad("Actual dispatcher ordinal is required after binding");
            int distance=input.DispatchOrdinal>0?cursor.DispatchOrdinal>0?input.DispatchOrdinal.CompareTo(cursor.DispatchOrdinal):1
                :unchecked((ushort)(sequence-cursor.Sequence));
            if(distance==0)
            {
                if(cursor.Fingerprint!=fingerprint)throw RuntimeBad("Actual dispatch sequence reused for a different runtime input");
                var replay=input switch {LocalRaidSharedSelectInput=>LocalRaidSharedRuntimeStatus.SelectionReplay,
                    LocalRaidSharedPreyTargetInput=>LocalRaidSharedRuntimeStatus.PreyTargetReplay,
                    LocalRaidSharedFiendwarMoveAreaInput=>LocalRaidSharedRuntimeStatus.FiendwarAreaMoveReplay,
                    LocalRaidSharedEnterInput=>LocalRaidSharedRuntimeStatus.EntryReplay,LocalRaidSharedLoadedInput=>LocalRaidSharedRuntimeStatus.LoadReplay,
                    LocalRaidSharedMoveInput=>LocalRaidSharedRuntimeStatus.MoveReplay,LocalRaidSharedReturnInput=>LocalRaidSharedRuntimeStatus.ReturnReplay,
                    _=>LocalRaidSharedRuntimeStatus.DeathReplay};
                return RuntimeEffect(state,null,replay,runtime,runtime.RunFor(actor),actor:actor);
            }
            if(input.DispatchOrdinal>0?distance<0:distance>=32768)throw RuntimeBad("Obsolete actual dispatch sequence");
        }
        runtime=runtime with {InputCursors=runtime.InputCursors.SetItem(actor,new LocalRaidSharedInputCursor(sequence,fingerprint){DispatchOrdinal=input.DispatchOrdinal})};
        if(input is LocalRaidSharedSelectInput select)return RuntimeSelect(state,runtime,actor,select);
        if(input is LocalRaidSharedPreyTargetInput preyTarget)return RuntimePreyTarget(state,runtime,actor,preyTarget);
        if(input is LocalRaidSharedFiendwarMoveAreaInput fwMove)return RuntimeFiendwarMoveArea(state,runtime,actor,fwMove);
        var fence=input switch {LocalRaidSharedEnterInput v=>v.Fence,LocalRaidSharedLoadedInput v=>v.Fence,LocalRaidSharedMoveInput v=>v.Fence,
            LocalRaidSharedMonsterDeathInput v=>v.Fence,LocalRaidSharedPlayerDeathInput v=>v.Fence,LocalRaidSharedReturnInput v=>v.Fence,
            LocalRaidSharedSourceSymbolInput v=>v.Fence,LocalRaidSharedPersonalSceneInput v=>v.Fence.Parent,LocalRaidSharedSirocoTerminalInput v=>v.Fence,
            _=>throw RuntimeBad("Unsupported closed runtime input")};
        if(fence.RaidId!=runtime.RaidId||fence.RuntimeGeneration!=runtime.Generation||fence.PhaseGeneration!=runtime.Stage.Scope.PhaseGeneration
            ||fence.SourceIdentity!=runtime.Stage.Scope.SourceIdentity||!runtime.Runs.TryGetValue(fence.PartyId,out var run)
            ||run.RunId!=fence.RunId||run.RoomGeneration!=fence.RoomGeneration||run.Prepared.Layout.ResourceHash!=fence.LayoutHash)
            throw RuntimeBad("Run source phase room or attempt fence changed");
        var member=run.Members.SingleOrDefault(row=>row.Identity==actor)??throw RuntimeBad("Caller is not an exact run member");
        var source=_runtimeServices!.GetDungeon(runtime.Stage.Scope.RaidType,runtime.Reservation.Raid.Mode,runtime.Stage.Scope.StageIndex,run.Prepared.Dungeon,run.Seed);
        if(source.SourceHash!=run.Prepared.SourceHash||source.Layout.ResourceHash!=run.Prepared.Layout.ResourceHash
            ||source.Layout!=run.Prepared.Layout)throw RuntimeBad("Prepared shared dungeon source/layout changed");
        // C72 may arrive first at an Ozma crossroads. Resume only the
        // same party's fully vacated attempt, never an old member's run.
        if(input is LocalRaidSharedReturnInput {AreaTransition:true,BoardWarp:{} warp}
            &&!run.Occupies&&run.Members.All(m=>m.Life==LocalRaidSharedMemberLife.Exited)
            &&run.Leader==actor&&!runtime.Stage.Cleared&&warp.Dungeon!=run.Prepared.Dungeon
            &&state.Parties.TryGetValue(run.PartyId,out var sameParty)&&sameParty.Members.Any(m=>m.Identity==actor)
            &&(run.AreaTransition||LocalRaidOzmaModeRules.IsNormalAreaDungeon(runtime.Reservation.Program,run))
            &&LocalRaidOzmaModeRules.SupportsBoardDungeonTransition(runtime.Reservation.Program,run,warp.Dungeon))
            return RuntimeSelect(state,runtime,actor,new(runtime.RaidId,runtime.Generation,warp.Dungeon,0),warp);
        if(member.Life==LocalRaidSharedMemberLife.Exited)return input is LocalRaidSharedReturnInput
            ?RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.ReturnReplay,runtime,run,actor:actor):RuntimeReject(state,"Run member has exited",runtime,actor);
        bool counterSuccess=member.PersonalScene is {Active:true,Kind:LocalRaidSharedPersonalSceneKind.Counter}
            &&input is LocalRaidSharedSourceSymbolInput {Key:257,Value:1,Mode:0};
        if(member.PersonalScene is {Active:true}&&!counterSuccess&&input is not (LocalRaidSharedPersonalSceneInput or LocalRaidSharedReturnInput))
            throw RuntimeBad("This member owns an active personal scene; parent-room events cannot be substituted");
        if(member.PersonalScene?.AwaitingParentLoad==true&&input is not (LocalRaidSharedLoadedInput or LocalRaidSharedReturnInput))
            throw RuntimeBad("This member must finish its real parent-room load before another action");
        return input switch
        {
            LocalRaidSharedSirocoTerminalInput terminal=>RuntimeSirocoTerminal(state,runtime,run,actor,member,terminal),
            LocalRaidSharedPersonalSceneInput personal=>RuntimePersonalSceneInput(state,runtime,run,actor,member,personal),
            LocalRaidSharedEnterInput=>RuntimeEnter(state,runtime,run,actor),
            LocalRaidSharedLoadedInput=>RuntimeLoaded(state,runtime,run,actor,member),
            LocalRaidSharedMoveInput move=>RuntimeMove(state,runtime,run,actor,move),
            LocalRaidSharedMonsterDeathInput death=>RuntimeMonsterDeath(state,runtime,run,actor,death,member),
            LocalRaidSharedSourceSymbolInput symbolInput=>RuntimeSourceSymbol(state,runtime,run,actor,symbolInput,member),
            LocalRaidSharedPlayerDeathInput=>RuntimePlayerDeath(state,runtime,run,actor,member),
            LocalRaidSharedReturnInput requested=>RuntimeReturn(state,runtime,run,actor,requested.ConfirmedRetreat,requested.AreaTransition,requested.BoardWarp),
            _=>throw RuntimeBad("Unsupported runtime input")
        };
    }
    private CommandEffect RuntimeSelect(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalPlayerIdentity actor,LocalRaidSharedSelectInput select,LocalRaidBoardWarp? warp=null)
    {
        if(select.RaidId!=runtime.RaidId||select.RuntimeGeneration!=runtime.Generation)throw RuntimeBad("Selection runtime fence changed");
        if(runtime.Mechanics.SharedSource is {PreparationStarted:false,StartAtTick:not null})
            throw RuntimeBad("Map selection must wait for the raid start countdown");
        var currentRaid=state.Raids.GetValueOrDefault(runtime.RaidId)??throw RuntimeBad("Selection requires an active raid");
        bool boarding=currentRaid is {RaidType:3,Mode:LocalRaidMode.Normal};
        var party=boarding?PreyLandingParties(state,runtime).SingleOrDefault(p=>p.Members.Any(row=>row.Identity==actor))
            :state.Parties.Values.SingleOrDefault(p=>p.RaidId==runtime.RaidId&&p.Members.Any(row=>row.Identity==actor));
        // A lone raid leader can leave the combat party in camp, but the native
        // formation editor is disabled after start. Rebuild only on a valid map
        // selection, in the same publication as the run. Admission stays frozen.
        LocalSharedRaidParty? restored=null;
        if(party is null&&warp is null&&SupportsCampParties(currentRaid)&&currentRaid.Leader==actor
            &&currentRaid.Members is [{GroupNumber:0} lone]&&lone.Identity==actor
            &&runtime.Admission is not null&&runtime.CombatParties.IsEmpty
            &&!state.Parties.Values.Any(p=>p.RaidId==runtime.RaidId)&&InCamp(state,runtime,actor))
        {
            ushort high=state.ChannelPartyIndices.GetValueOrDefault(currentRaid.ChannelId);
            if(high==ushort.MaxValue)throw RuntimeBad("Shared party channel indices are exhausted");
            currentRaid=currentRaid with {Version=state.Version+1,Members=[lone with {GroupNumber=1}]};
            party=restored=NewParty(currentRaid,(ushort)(high+1),1,[new(actor,0)]);
            runtime=runtime with {CampParties=[party]};
        }
        if(boarding&&runtime.RunFor(actor) is {} live&&live.Members.Any(row=>row.Identity==actor&&row.Life!=LocalRaidSharedMemberLife.Exited))
            return live.Leader==actor&&!live.Entered&&live.Prepared.Dungeon==select.Dungeon
                ?RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.SelectionReplay,runtime,live,actor:actor)
                :RuntimeReject(state,"Member already owns a live Prey attempt",runtime);
        byte boardingSide=party?.PreyBoardingSide??0;
        if(boarding&&party?.Index==ushort.MaxValue&&actor.Session.Snapshot.Get<LocalChannelState>()?.Position is {Town:59,Area:4 or 5} departure)
            boardingSide=(byte)departure.Area;
        bool SideCurrent()=>party is not null&&PreyDungeonSideCurrent(runtime,party.Members.Select(row=>row.Identity),select.Dungeon,boardingSide);
        if(boarding&&!SideCurrent())throw RuntimeBad("Prey selection requires the current dungeon's ship side");
        if(party is null||RuntimePartyLeader(currentRaid,runtime,party)!=actor||!RuntimeQualified(state,actor,runtime))throw RuntimeBad("Only the actual surviving party leader can select");
        if(runtime.Runs.TryGetValue(party.PartyId,out var previous)&&previous.Members.Any(member=>member.Life!=LocalRaidSharedMemberLife.Exited))
            return previous.Prepared.Dungeon==select.Dungeon&&!previous.Entered?RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.SelectionReplay,runtime,previous,actor:actor)
                :RuntimeReject(state,"Party already owns a live attempt",runtime,actor);
        var stageDecl=runtime.Reservation.Program.Stages.Single(stage=>stage.WireIndex==runtime.Stage.Scope.StageIndex);
        var declaration=stageDecl.Dungeons.SingleOrDefault(dungeon=>(uint)dungeon.Id.Value==select.Dungeon);
        StageAreaDefinition? fwArea=null;
        if(declaration is not null)
        {
            if(declaration.PartyMax<1||runtime.Stage.Cleared||!runtime.Stage.Dungeons.TryGetValue(declaration.Id,out var open)
                ||open!=StageDungeonState.Open)throw RuntimeBad("Selection dungeon is not declared and open");
        }
        else if(runtime.Stage.Scope.RaidType==2&&!runtime.Stage.Cleared
            &&FiendwarDomainPlanner.FindAreaByDungeon(runtime.Reservation.Program,select.Dungeon) is {MemberMax:>=1} resolvedArea)
        {
            fwArea=resolvedArea;
        }
        else throw RuntimeBad("Selection dungeon is not declared and open");
        if(runtime.Reservation.Raid.RaidType==3&&runtime.Reservation.Raid.Mode==LocalRaidMode.Guide&&declaration?.SingleType is {} route
            &&route!=LocalRaidModeRules.PreyGuideRoute(runtime.Origin.OwnerSeed))throw RuntimeBad("Dungeon belongs to the other frozen guide route");
        var currentParties=state.Parties.Values.Where(p=>p.RaidId==runtime.RaidId).ToImmutableArray();
        if(!LukeDomainPlanner.AllowsPartyDungeonSelection(runtime.Reservation.Program,runtime.Stage,runtime.Mechanics.LukeDomain,
            currentParties,runtime.Runs,runtime.RetiredBindings,runtime.DisconnectedMembers,party.PartyId,select.Dungeon))
            throw RuntimeBad("Party is locked to the opposite sanctuary branch while another active party can cover it");
        long selectTick=_runtimeServices!.Time.GetTimestamp();
        bool MemberInactive(LocalPlayerIdentity id)=>runtime.RetiredBindings.Contains(id)||runtime.DisconnectedMembers.ContainsKey(id.Account);
        if(runtime.Stage.Scope.RaidType==2)
            ValidateFiendwarEntry(runtime,party.Members.Where(m=>!MemberInactive(m.Identity)).Select(m=>m.Identity),actor,select.Dungeon,fwArea,selectTick);
        if(declaration is not null&&runtime.Mechanics.SharedSource is {} selectSource&&party.Members.Any(member=>!MemberInactive(member.Identity)
            &&LocalRaidSharedSourceServices.RetryCooldownKey(declaration,member.Identity.Uid) is {} retryKey
            &&selectSource.MemberRetryUntilTicks.TryGetValue(retryKey,out long retryUntil)&&retryUntil>selectTick))
            throw RuntimeBad("A party member is still under source dungeon retry cooldown");
        uint seed=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
        var prepared=_runtimeServices!.GetDungeon(runtime.Stage.Scope.RaidType,runtime.Reservation.Raid.Mode,runtime.Stage.Scope.StageIndex,select.Dungeon,seed);
        if(prepared.Mode!=runtime.Reservation.Raid.Mode||prepared.RaidType!=runtime.Stage.Scope.RaidType||prepared.StageIndex!=runtime.Stage.Scope.StageIndex||prepared.Dungeon!=select.Dungeon
            ||prepared.Layout.Id!=select.Dungeon||!SourceIdentity(prepared.SourceHash)||!SourceIdentity(prepared.Layout.ResourceHash)
            ||prepared.Layout.UsesOrdinaryRewards||prepared.Layout.UsesOrdinaryMonsterDrops||prepared.Layout.EntryFatigueCost!=0||prepared.Layout.RoomFatigueCost!=0)
            throw RuntimeBad("Dungeon must be its exact prepared dedicated source without ordinary costs or rewards");
        if(party.Members.Any(member=>!MemberInactive(member.Identity)
            &&(member.Identity.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} selected||selected.Level<prepared.Layout.MinimumLevel)))
            throw RuntimeBad("An actual party member does not meet the prepared dungeon level");
        if(!_runtimeServices.Supports(LocalRaidSharedRuntimeEventKind.Enter,runtime.Reservation.Program,prepared))throw RuntimeBad("Missing source dungeon entry consumer");
        var members=party.Members.Select(member=>new LocalRaidSharedRunMember(member.Identity,member.Slot,
            MemberInactive(member.Identity)?LocalRaidSharedMemberLife.Exited:LocalRaidSharedMemberLife.Waiting)).ToImmutableArray();
        if(members.All(member=>member.Life==LocalRaidSharedMemberLife.Exited))throw RuntimeBad("Party has no remaining real member");
        var run=new LocalRaidSharedRun(party.PartyId,party.Index,party.GroupNumber,actor,Guid.NewGuid(),prepared,
            seed,0,0,LocalDungeonPhase.Selecting,prepared.Layout.Start,1,false,false,
            members,ImmutableHashSet<ushort>.Empty,ImmutableHashSet<(byte,byte)>.Empty){PreyBoardingSide=boardingSide,BoardWarp=warp,
                DoorSpawn=warp is not null&&warp.X==prepared.Layout.Start.X&&warp.Y==prepared.Layout.Start.Y
                    &&warp.Spawn is {IsDefault:false,Length:18}?warp.Spawn:default};
        var selectedRuntime=runtime with {Runs=runtime.Runs.SetItem(party.PartyId,run)};
        return warp is not null?RuntimeEnter(state,selectedRuntime,run,actor)
            :PublishRuntime(state,selectedRuntime,LocalRaidSharedRuntimeStatus.Selected,run,actor,
                updatedRaid:restored is null?null:currentRaid,restoredSoloParty:restored,
                extraValidate:boarding?_=>SideCurrent():restored is null?null:_=>InCamp(state,runtime,actor));
    }
    private CommandEffect RuntimeEnter(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalRaidSharedRun run,LocalPlayerIdentity actor)
    {
        if(run.Leader!=actor||!RuntimeQualified(state,actor,runtime))throw RuntimeBad("Only the actual living party leader can enter");
        if(run.Entered)return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.EntryReplay,runtime,run);
        bool boarding=runtime.Reservation.Raid is {RaidType:3,Mode:LocalRaidMode.Normal};
        bool SideCurrent()=>PreyDungeonSideCurrent(runtime,run.Members.Where(row=>row.Life!=LocalRaidSharedMemberLife.Exited)
            .Select(row=>row.Identity),run.Prepared.Dungeon,run.PreyBoardingSide);
        if(boarding&&!SideCurrent())throw RuntimeBad("Prey entry requires the current dungeon's ship side");
        if(run.Members.Any(member=>member.Life!=LocalRaidSharedMemberLife.Exited&&!RuntimeQualified(state,member.Identity,runtime)))throw RuntimeBad("An actual party member is no longer entry-qualified");
        var stageDecl=runtime.Reservation.Program.Stages.Single(stage=>stage.WireIndex==runtime.Stage.Scope.StageIndex);
        var declaration=stageDecl.Dungeons.SingleOrDefault(dungeon=>(uint)dungeon.Id.Value==run.Prepared.Dungeon);
        StageAreaDefinition? fwArea=null;
        int partyMax;
        if(declaration is not null)
        {
            if(!runtime.Stage.Dungeons.TryGetValue(declaration.Id,out var open)||open!=StageDungeonState.Open)
                throw RuntimeBad("Source party occupancy limit reached or target closed");
            partyMax=declaration.PartyMax;
        }
        else if(runtime.Stage.Scope.RaidType==2&&!runtime.Stage.Cleared
            &&FiendwarDomainPlanner.FindAreaByDungeon(runtime.Reservation.Program,run.Prepared.Dungeon) is {MemberMax:>=1} resolvedArea)
        {
            fwArea=resolvedArea;
            partyMax=1;
        }
        else throw RuntimeBad("Source party occupancy limit reached or target closed");
        if(runtime.Runs.Values.Count(other=>other.Occupies&&other.Prepared.Dungeon==run.Prepared.Dungeon)>=partyMax)
            throw RuntimeBad("Source party occupancy limit reached or target closed");
        var currentParties=state.Parties.Values.Where(p=>p.RaidId==runtime.RaidId).ToImmutableArray();
        if(!LukeDomainPlanner.AllowsPartyDungeonSelection(runtime.Reservation.Program,runtime.Stage,runtime.Mechanics.LukeDomain,
            currentParties,runtime.Runs,runtime.RetiredBindings,runtime.DisconnectedMembers,run.PartyId,run.Prepared.Dungeon))
            throw RuntimeBad("Party is locked to the opposite sanctuary branch while another active party can cover it");
        long enterTick=_runtimeServices!.Time.GetTimestamp();
        if(runtime.Stage.Scope.RaidType==2)
            ValidateFiendwarEntry(runtime,run.Members.Where(m=>m.Life!=LocalRaidSharedMemberLife.Exited).Select(m=>m.Identity),actor,run.Prepared.Dungeon,fwArea,enterTick);
        if(declaration is not null&&runtime.Mechanics.SharedSource is {} enterSource&&run.Members.Any(member=>member.Life!=LocalRaidSharedMemberLife.Exited
            &&LocalRaidSharedSourceServices.RetryCooldownKey(declaration,member.Identity.Uid) is {} retryKey
            &&enterSource.MemberRetryUntilTicks.TryGetValue(retryKey,out long retryUntil)&&retryUntil>enterTick))
            throw RuntimeBad("A party member is still under source dungeon retry cooldown");
        if(NextRuntimeDue(runtime) is {} due&&due<=enterTick)throw RuntimeBad(EntryClockPending);
        var rooms=LocalDungeonNavigation.OrderedRooms(run.Prepared.Layout);var scenes=LocalDungeonNavigation.Scenes(rooms).ToArray();
        int count=Math.Max(1,scenes.Sum(room=>room.Monsters.Length+room.Companions.Length));
        int first=Math.Max(402,state.ChannelRuntimeActorIndices.GetValueOrDefault(runtime.Reservation.Raid.ChannelId,402));
        foreach(var member in run.Members)
            first=Math.Max(first,member.Identity.Session.Snapshot.Get<LocalDungeonActorSpace>()?.NextActor??402);
        var forbidden=state.Memberships.Values.Where(member=>member.Identity.ChannelId==runtime.Reservation.Raid.ChannelId).Select(member=>(uint)member.Identity.Uid)
            .Concat(scenes.SelectMany(room=>room.PassiveObjectCodes)).Distinct().Order().ToArray();
        foreach(uint key in forbidden)if(key>=(uint)first&&key<(long)first+count)first=checked((int)key+1);
        int high=checked(first+count);if(high>ushort.MaxValue)throw RuntimeBad("Shared actor high-water exhausted");
        var enteredScenes=run.Members.Where(m=>m.Life!=LocalRaidSharedMemberLife.Exited)
            .Select(m=>(m.Identity.Uid,Scene:m.Identity.Session.Snapshot.Get<LocalChannelState>()))
            .Where(x=>x.Scene is not null).ToImmutableDictionary(x=>x.Uid,x=>x.Scene!);
        var entered=run with {Entered=true,Phase=LocalDungeonPhase.Loading,ActorFirst=(ushort)first,ActorHighWater=high,StartedAtTick=enterTick,RoomEnteredAtTick=enterTick,
            EnteredScenes=enteredScenes,
            RevivalBudget=EffectiveCoinLimit(runtime.Reservation.Program,runtime.Stage,run.Prepared) is {} maximum&&maximum is >=0 and <=32767
                ?new(maximum,0,ImmutableDictionary<Guid,LocalRaidSharedRevivalClaim>.Empty):null,
            Visited=run.Visited.Add((run.Room.X,run.Room.Y)),Members=run.Members.Select(member=>member.Life==LocalRaidSharedMemberLife.Exited?member
                :member with {Life=LocalRaidSharedMemberLife.Loading}).ToImmutableArray()};
        var enterRuntime=runtime;
        if(enterRuntime.Stage.Scope is {RaidType:1,StageIndex:1}&&declaration?.LockoutType is {TypeRaw:4 or 5} lockout
            &&enterRuntime.Mechanics.LukeDomain is {} lukeDomain&&!lukeDomain.PartyLockouts.ContainsKey(run.PartyId))
        {
            enterRuntime=enterRuntime with {Mechanics=enterRuntime.Mechanics with {LukeDomain=lukeDomain with
            {
                Version=checked(lukeDomain.Version+1),
                PartyLockouts=lukeDomain.PartyLockouts.SetItem(run.PartyId,lockout.TypeRaw)
            }}};
        }
        var planned=PlanRuntime(enterRuntime,LocalRaidSharedRuntimeEventKind.Enter,run,entered,actor);
        return PublishRuntime(state,planned,LocalRaidSharedRuntimeStatus.Entered,entered,actor,
            state.ChannelRuntimeActorIndices.SetItem(runtime.Reservation.Raid.ChannelId,high),extraValidate:boarding?_=>SideCurrent():null);
    }
    private CommandEffect RuntimePreyTarget(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,
        LocalPlayerIdentity actor,LocalRaidSharedPreyTargetInput target)
    {
        byte raidType=runtime.Stage.Scope.RaidType;
        if(target.RaidId!=runtime.RaidId||target.RuntimeGeneration!=runtime.Generation||raidType is not (3 or 6 or 7))
            throw RuntimeBad("Prey target runtime fence changed");
        var currentRaid=state.Raids.GetValueOrDefault(runtime.RaidId);
        if(currentRaid?.Leader!=actor||!RuntimeQualified(state,actor,runtime,true))
            throw RuntimeBad("Only the current raid leader can assign Prey party targets");
        uint maxSlots=raidType==6?4u:3u;
        if(target.PartySlot>=maxSlots||!currentRaid.Members.Any(row=>row.GroupNumber==target.PartySlot+1))
            throw RuntimeBad("Prey target party slot is not an active assigned group");
        byte slot=(byte)target.PartySlot;
        if(raidType==3)
        {
            if(target.Action==2)
            {
                if(target.AreaKey!=0)throw RuntimeBad("Prey target clear must carry zero area");
                if(!runtime.PreyPartyTargets.ContainsKey(slot))
                    return PublishRuntime(state,runtime,LocalRaidSharedRuntimeStatus.PreyTargetReplay,validate:actor);
                return PublishRuntime(state,runtime with {PreyPartyTargets=runtime.PreyPartyTargets.Remove(slot)},
                    LocalRaidSharedRuntimeStatus.PreyTargetUpdated,validate:actor);
            }
            if(target.Action!=1)throw RuntimeBad("Unsupported Prey target action");
            bool validArea=runtime.Stage.Scope.StageIndex==0?target.AreaKey is >=301 and <=316:target.AreaKey is >=317 and <=320;
            if(!validArea)throw RuntimeBad("Prey target area is outside the current phase bounds");
            int area=(int)target.AreaKey;
            if(currentRaid.Mode==LocalRaidMode.Guide&&runtime.PreyPartyTargets.Any(pair=>pair.Key!=slot&&pair.Value==area))
                throw RuntimeBad("Another Prey party already owns this target area");
            if(runtime.PreyPartyTargets.TryGetValue(slot,out int existing)&&existing==area)
                return PublishRuntime(state,runtime,LocalRaidSharedRuntimeStatus.PreyTargetReplay,validate:actor);
            return PublishRuntime(state,runtime with {PreyPartyTargets=runtime.PreyPartyTargets.SetItem(slot,area)},
                LocalRaidSharedRuntimeStatus.PreyTargetUpdated,validate:actor);
        }
        if(target.Action==2||target.Action==0&&target.AreaKey==0)
        {
            if(target.AreaKey!=0)throw RuntimeBad("Raid target clear must carry zero area");
            if(!runtime.PreyPartyTargets.ContainsKey(slot))
                return PublishRuntime(state,runtime,LocalRaidSharedRuntimeStatus.PreyTargetReplay,validate:actor);
            return PublishRuntime(state,runtime with {PreyPartyTargets=runtime.PreyPartyTargets.Remove(slot)},
                LocalRaidSharedRuntimeStatus.PreyTargetUpdated,validate:actor);
        }
        if(target.Action is not (0 or 1))throw RuntimeBad("Unsupported raid target action");
        if(target.AreaKey is <1 or >ushort.MaxValue)throw RuntimeBad("Raid target area is outside valid bounds");
        int boardArea=(int)target.AreaKey;
        if(runtime.PreyPartyTargets.TryGetValue(slot,out int currentTarget)&&currentTarget==boardArea)
            return PublishRuntime(state,runtime,LocalRaidSharedRuntimeStatus.PreyTargetReplay,validate:actor);
        return PublishRuntime(state,runtime with {PreyPartyTargets=runtime.PreyPartyTargets.SetItem(slot,boardArea)},
            LocalRaidSharedRuntimeStatus.PreyTargetUpdated,validate:actor);
    }
    private CommandEffect RuntimeFiendwarMoveArea(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,
        LocalPlayerIdentity actor,LocalRaidSharedFiendwarMoveAreaInput move)
    {
        if(move.RaidId!=runtime.RaidId||move.RuntimeGeneration!=runtime.Generation||runtime.Stage.Scope.RaidType!=2||runtime.Stage.Cleared)
            throw RuntimeBad("Fiendwar board movement runtime fence changed");
        if(!RuntimeQualified(state,actor,runtime))throw RuntimeBad("Fiendwar board movement requires an active admitted member");
        if(runtime.Runs.Values.Any(r=>r.Occupies&&r.Members.Any(m=>m.Identity==actor&&m.Life!=LocalRaidSharedMemberLife.Exited)))
            return RuntimeReject(state,"Cannot change board area while occupying a combat dungeon",runtime,actor);
        var fwDom=runtime.Mechanics.FiendwarDomain??throw RuntimeBad("Missing Fiendwar board state");
        long nowTick=_runtimeServices!.Time.GetTimestamp();
        if(!FiendwarDomainPlanner.CanMoveToArea(runtime.Reservation.Program,fwDom,actor.Uid,move.ToArea,nowTick,
            _runtimeServices.Time.TimestampFrequency,out int fromArea,out int jailedSec))
        {
            string reason=jailedSec>0?$"阵亡惩罚中，剩余 {jailedSec} 秒":"无法移动到不相邻的漩涡区域";
            return RuntimeReject(state,reason,runtime,actor);
        }
        if(fromArea==move.ToArea)
            return PublishRuntime(state,runtime,LocalRaidSharedRuntimeStatus.FiendwarAreaMoveReplay,validate:actor);
        var nextFw=FiendwarDomainPlanner.MoveMembersToArea(runtime.Reservation.Program,fwDom,[actor.Uid],move.ToArea,out var changedAreas);
        var updated=runtime with {Mechanics=runtime.Mechanics with {FiendwarDomain=nextFw}};
        var planned=PlanRuntime(updated,LocalRaidSharedRuntimeEventKind.FiendwarMoveArea,null,null,actor,fiendwarChangedAreas:changedAreas);
        return PublishRuntime(state,planned,LocalRaidSharedRuntimeStatus.FiendwarAreaMoved,validate:actor);
    }
    public long CurrentTimestamp=>_runtimeServices?.Time.GetTimestamp()??0;
    private static void ValidateFiendwarEntry(LocalRaidSharedRuntime runtime,IEnumerable<LocalPlayerIdentity> activeMembers,
        LocalPlayerIdentity actor,uint dungeon,StageAreaDefinition? fwArea,long nowTick)
    {
        fwArea??=FiendwarDomainPlanner.FindAreaByDungeon(runtime.Reservation.Program,dungeon);
        var fwDom=runtime.Mechanics.FiendwarDomain;
        if(fwArea is null||fwDom is null||!FiendwarDomainPlanner.CanEnterAreaDungeon(runtime.Reservation.Program,runtime.Stage,fwDom,fwArea,out _,out _))
            throw RuntimeBad("Fiendwar target area dungeon is not currently open for battle");
        if(activeMembers.Any(id=>fwDom.MemberJailedUntilTick.TryGetValue(id.Uid,out long until)&&until>nowTick))
            throw RuntimeBad("A party member is still under Fiendwar death imprisonment");
        int baseArea=FiendwarDomainPlanner.BaseArea(runtime.Reservation.Program);
        int leaderArea=fwDom.MemberAreas.GetValueOrDefault(actor.Uid,baseArea);
        if(leaderArea!=fwArea.Index&&!(FiendwarDomainPlanner.IsBossArea(fwArea)&&fwArea.MoveAvailableAreas.Contains(leaderArea)))
            throw RuntimeBad("Fiendwar leader is not positioned at the target or adjacent command area");
    }
    // 02344220..023442C7 maps NativeTypeRaw 5 (slenikon defence) and 6 / PreyBoss (boss) to head area 5,
    // and all other open Prey dungeons (sanctuary, garden, magic tower, big garden, normal) to tail area 4.
    private static byte PreyDeckEntryArea(PreyAreaSlot slot,LocalRaidMode mode)
        =>slot.Dungeon<=0?(byte)0:(uint)slot.Dungeon==LocalRaidModeRules.PreyBoss(mode)||slot.TypeRaw is 5 or 6?(byte)5:(byte)4;
    private static bool IsOnPreyDeckSide(LocalTownPoint? position,ushort town,byte side)
        =>position is not null&&position.Town==town&&position.Area==side;

    internal static byte CommonPreyDeckSide(ushort town,IReadOnlyList<LocalTownPoint?> positions)
    {
        if(positions.Count==0||positions[0] is not {Area:4 or 5} first)return 0;
        byte side=(byte)first.Area;
        return positions.All(point=>IsOnPreyDeckSide(point,town,side))?side:(byte)0;
    }

    private LocalRaidSharedRuntime PlanPreyDeckEntries(LocalRaidRecruitingState state,LocalRaidSharedRuntime working,
        ref ImmutableDictionary<int,int> actors,out List<(LocalPlayerIdentity Member,ushort Town,byte Side)>? proofs,
        ImmutableArray<PreyDeckEntryDecision>.Builder decisions)
    {
        proofs=null;
        if(working.OpenPreyDeck is not {} deck||working.Stage.Cleared)return working;
        var parties=PreyLandingParties(state,working).ToArray();
        var markRoster=state.Raids.GetValueOrDefault(working.RaidId)??working.Reservation.Raid;
        var shipState=working.Mechanics.Ship;
        static string Position(ushort uid,LocalTownPoint? point)=>point is null?$"{uid}@unknown":$"{uid}@{point.Town}/{point.Area}({point.X},{point.Y})";
        void Record(LocalSharedRaidParty party,string positions,string reason,int waypoint=0,int dungeon=0)
        {
            byte slot=PreyMarkerSlot(markRoster,party.Leader);
            int? target=working.PreyPartyTargets.TryGetValue(slot,out int area)?area:null;
            decisions.Add(new(party.PartyId,shipState?.FromArea??0,shipState?.ToArea??0,shipState?.ArrivalUnixSeconds??0,
                waypoint,dungeon,target,positions,reason));
        }
        void RecordAll(string reason)
        {
            foreach(var party in parties)
                Record(party,string.Join(",",party.Members.Select(m=>Position(m.Identity.Uid,m.Identity.Session.Snapshot.Get<LocalChannelState>()?.Position))),reason);
        }
        if(parties.Length==0)
        {
            var members=state.Raids.GetValueOrDefault(working.RaidId)?.Members??working.Reservation.Raid.Members;
            string positions=string.Join(",",members.Select(m=>Position(m.Identity.Uid,m.Identity.Session.Snapshot.Get<LocalChannelState>()?.Position)));
            decisions.Add(new(Guid.Empty,shipState?.FromArea??0,shipState?.ToArea??0,shipState?.ArrivalUnixSeconds??0,
                0,0,null,positions,"NoParty"));
            return working;
        }
        if(working.Mechanics.PreyAreas is not {} preyAreas||shipState is not {} ship
            ||state.Raids.GetValueOrDefault(working.RaidId) is not {} currentRaid)
        {
            string missing=working.Mechanics.PreyAreas is null?"MissingWaypointLayout":shipState is null?"MissingShip":"MissingRaid";
            RecordAll(missing);
            return working;
        }
        long enterTick=_runtimeServices!.Time.GetTimestamp();
        if(NextRuntimeDue(working) is {} due&&due<=enterTick)
        {
            RecordAll("ClockUpdatePending");
            return working;
        }
        long utcUnix=_runtimeServices.Time.GetUtcNow().ToUnixTimeSeconds();
        int speed=Math.Max(1,working.Stage.Symbols.GetValueOrDefault(202,working.Stage.Scope.StageIndex==0?15:10));
        var arrived=new List<int>(2);
        if(utcUnix>=ship.ArrivalUnixSeconds)arrived.Add(ship.ToArea);
        else if(ship.FromArea!=0)
        {
            long departedUnix=ship.ArrivalUnixSeconds-speed;
            if(utcUnix>=departedUnix&&utcUnix<=departedUnix+3)arrived.Add(ship.FromArea);
        }
        uint preyBoss=LocalRaidModeRules.PreyBoss(currentRaid.Mode);
        // Option B strict native cadence: Phase 2 head deck directly faces Isys (PreyBoss cell in 317..320) when open.
        if(working.Stage.Scope.StageIndex==1)
        {
            var bossCell=preyAreas.Areas.FirstOrDefault(p=>(uint)p.Value.Dungeon==preyBoss);
            if(bossCell.Key!=0&&!arrived.Contains(bossCell.Key))arrived.Add(bossCell.Key);
        }
        if(arrived.Count==0)
        {
            RecordAll("InFlight");
            return working;
        }

        var stageDeclarations=working.Reservation.Program.Stages.Single(s=>s.WireIndex==working.Stage.Scope.StageIndex).Dungeons;
        var forbiddenBase=state.Memberships.Values.Where(m=>m.Identity.ChannelId==working.Reservation.Raid.ChannelId).Select(m=>(uint)m.Identity.Uid).ToArray();
        bool MemberInactive(LocalPlayerIdentity id)=>working.RetiredBindings.Contains(id)||working.DisconnectedMembers.ContainsKey(id.Account);
        foreach(var party in parties)
        {
            if(working.Phase!=LocalRaidSharedRuntimePhase.Running||working.Stage.Cleared)break;
            var active=party.Members.Where(m=>!MemberInactive(m.Identity)).ToArray();
            var positions=active.Select(m=>m.Identity.Session.Snapshot.Get<LocalChannelState>()?.Position).ToArray();
            string standing=string.Join(",",active.Select((m,index)=>Position(m.Identity.Uid,positions[index])));
            void Skip(string reason,int waypoint,int dungeon=0)=>Record(party,standing,reason,waypoint,dungeon);
            int firstWaypoint=arrived[0];
            if(working.Runs.TryGetValue(party.PartyId,out var prior)&&prior.Members.Any(m=>m.Life!=LocalRaidSharedMemberLife.Exited))
            {Skip("PartyAlreadyInDungeon",firstWaypoint,(int)prior.Prepared.Dungeon);continue;}
            if(active.Length==0){Skip("NoActiveMembers",firstWaypoint);continue;}
            if(active.Any(m=>!RuntimeQualified(state,m.Identity,working))){Skip("MemberNotQualified",firstWaypoint);continue;}
            if(active.Any(m=>working.Runs.Values.Any(attempt=>attempt.EnteredScenes.TryGetValue(m.Identity.Uid,out var prevScene)
                &&ReferenceEquals(prevScene,m.Identity.Session.Snapshot.Get<LocalChannelState>()))))
            {Skip("PreviousEntryScene",firstWaypoint);continue;}
            byte deckArea=CommonPreyDeckSide(deck.Town,positions);
            if(deckArea==0||party.PreyBoardingSide!=0&&party.PreyBoardingSide!=deckArea)
            {Skip("PartyNotOnSameDeckSide",firstWaypoint);continue;}
            var leader=RuntimePartyLeader(currentRaid,working,party);
            if(leader is null||!active.Any(m=>m.Identity==leader)){Skip("NoActiveLeader",firstWaypoint);continue;}

            byte slotIndex=PreyMarkerSlot(currentRaid,leader);
            int? reservedArea=currentRaid.Mode==LocalRaidMode.Guide&&working.PreyPartyTargets.TryGetValue(slotIndex,out int targetKey)
                &&preyAreas.Areas.TryGetValue(targetKey,out var targetSlot)&&PreyDeckEntryArea(targetSlot,currentRaid.Mode)==deckArea
                &&working.Stage.Dungeons.GetValueOrDefault(new(targetSlot.Dungeon))==StageDungeonState.Open?targetKey:null;
            int matchedArea=0;
            foreach(int areaKey in arrived)
            {
                if(!preyAreas.Areas.TryGetValue(areaKey,out var areaSlot)||areaSlot.Dungeon<=0)
                {Skip("EmptyWaypoint",areaKey);continue;}
                int candidate=areaSlot.Dungeon;
                if(reservedArea is {} only&&areaKey!=only){Skip("WaitingForTarget",areaKey,candidate);continue;}
                if(PreyDeckEntryArea(areaSlot,currentRaid.Mode)!=deckArea){Skip("WrongDeckEnd",areaKey,candidate);continue;}
                uint candidateDungeon=(uint)candidate;
                var declaration=stageDeclarations.SingleOrDefault(d=>(uint)d.Id.Value==candidateDungeon);
                if(declaration is null){Skip("MissingDeclaration",areaKey,candidate);continue;}
                if(working.Stage.Dungeons.GetValueOrDefault(declaration.Id)!=StageDungeonState.Open){Skip("DungeonClosed",areaKey,candidate);continue;}
                if(declaration.PartyMax<1||working.Runs.Values.Count(other=>other.Occupies&&other.Prepared.Dungeon==candidateDungeon)>=declaration.PartyMax)
                {Skip("PartyCapacity",areaKey,candidate);continue;}
                if(currentRaid.Mode==LocalRaidMode.Guide&&declaration.SingleType is {} route
                    &&route!=LocalRaidModeRules.PreyGuideRoute(working.Origin.OwnerSeed)){Skip("GuideRouteMismatch",areaKey,candidate);continue;}
                if(working.Mechanics.SharedSource is {} enterSource&&active.Any(m=>
                    LocalRaidSharedSourceServices.RetryCooldownKey(declaration,m.Identity.Uid) is {} retryKey
                    &&enterSource.MemberRetryUntilTicks.TryGetValue(retryKey,out long retryUntil)&&retryUntil>enterTick))
                {Skip("RetryCooldown",areaKey,candidate);continue;}
                matchedArea=areaKey;break;
            }
            if(matchedArea==0)continue;

            uint dungeonId=(uint)preyAreas.Areas[matchedArea].Dungeon;
            uint seed=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
            var prepared=_runtimeServices.GetDungeon(working.Stage.Scope.RaidType,currentRaid.Mode,working.Stage.Scope.StageIndex,dungeonId,seed);
            if(prepared.Mode!=currentRaid.Mode||prepared.RaidType!=working.Stage.Scope.RaidType||prepared.StageIndex!=working.Stage.Scope.StageIndex||prepared.Dungeon!=dungeonId
                ||prepared.Layout.Id!=dungeonId||!SourceIdentity(prepared.SourceHash)||!SourceIdentity(prepared.Layout.ResourceHash)
                ||prepared.Layout.UsesOrdinaryRewards||prepared.Layout.UsesOrdinaryMonsterDrops||prepared.Layout.EntryFatigueCost!=0||prepared.Layout.RoomFatigueCost!=0)
            {Skip("InvalidPreparedDungeon",matchedArea,(int)dungeonId);continue;}
            if(active.Any(m=>m.Identity.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} sel||sel.Level<prepared.Layout.MinimumLevel))
            {Skip("LevelTooLow",matchedArea,(int)dungeonId);continue;}
            if(!_runtimeServices.Supports(LocalRaidSharedRuntimeEventKind.Enter,working.Reservation.Program,prepared))
            {Skip("UnsupportedEntry",matchedArea,(int)dungeonId);continue;}

            var rooms=LocalDungeonNavigation.OrderedRooms(prepared.Layout);var scenes=LocalDungeonNavigation.Scenes(rooms).ToArray();
            int count=Math.Max(1,scenes.Sum(room=>room.Monsters.Length+room.Companions.Length));
            int first=Math.Max(402,actors.GetValueOrDefault(working.Reservation.Raid.ChannelId,402));
            foreach(var member in party.Members)
                first=Math.Max(first,member.Identity.Session.Snapshot.Get<LocalDungeonActorSpace>()?.NextActor??402);
            var forbidden=forbiddenBase.Concat(scenes.SelectMany(room=>room.PassiveObjectCodes)).Distinct().Order().ToArray();
            foreach(uint key in forbidden)if(key>=(uint)first&&key<(long)first+count)first=checked((int)key+1);
            int high=checked(first+count);if(high>ushort.MaxValue)throw RuntimeBad("Shared actor high-water exhausted");

            var runId=Guid.NewGuid();
            var waitingMembers=party.Members.Select(m=>new LocalRaidSharedRunMember(m.Identity,m.Slot,
                MemberInactive(m.Identity)?LocalRaidSharedMemberLife.Exited:LocalRaidSharedMemberLife.Waiting)).ToImmutableArray();
            var unentered=new LocalRaidSharedRun(party.PartyId,party.Index,party.GroupNumber,leader,runId,prepared,
                seed,0,0,LocalDungeonPhase.Selecting,prepared.Layout.Start,1,false,false,
                waitingMembers,ImmutableHashSet<ushort>.Empty,ImmutableHashSet<(byte,byte)>.Empty){PreyBoardingSide=currentRaid.Mode==LocalRaidMode.Normal?deckArea:(byte)0};
            var enteredScenes=active.Select(m=>(m.Identity.Uid,Scene:m.Identity.Session.Snapshot.Get<LocalChannelState>()))
                .Where(x=>x.Scene is not null).ToImmutableDictionary(x=>x.Uid,x=>x.Scene!);
            long preyEnterTick=_runtimeServices.Time.GetTimestamp();
            var entered=unentered with {Entered=true,Phase=LocalDungeonPhase.Loading,ActorFirst=(ushort)first,ActorHighWater=high,
                StartedAtTick=preyEnterTick,RoomEnteredAtTick=preyEnterTick,
                EnteredScenes=enteredScenes,
                RevivalBudget=EffectiveCoinLimit(working.Reservation.Program,working.Stage,prepared) is {} maximum&&maximum is >=0 and <=32767
                    ?new(maximum,0,ImmutableDictionary<Guid,LocalRaidSharedRevivalClaim>.Empty):null,
                Visited=unentered.Visited.Add((unentered.Room.X,unentered.Room.Y)),
                Members=waitingMembers.Select(m=>m.Life==LocalRaidSharedMemberLife.Exited?m:m with {Life=LocalRaidSharedMemberLife.Loading}).ToImmutableArray()};

            Record(party,standing,"Entered",matchedArea,(int)dungeonId);
            if(working.PreyPartyTargets.TryGetValue(slotIndex,out int existingTarget)&&existingTarget==matchedArea)
                working=working with {PreyPartyTargets=working.PreyPartyTargets.Remove(slotIndex)};
            working=PlanRuntime(working,LocalRaidSharedRuntimeEventKind.Enter,unentered,entered,leader);
            preyAreas=working.Mechanics.PreyAreas!;
            actors=actors.SetItem(working.Reservation.Raid.ChannelId,high);
            proofs??=[];
            foreach(var m in active)proofs.Add((m.Identity,deck.Town,deckArea));
        }
        return working;
    }
    private CommandEffect RuntimeLoaded(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalRaidSharedRun run,
        LocalPlayerIdentity actor,LocalRaidSharedRunMember member)
    {
        if(member.PersonalScene is {AwaitingParentLoad:true} returning)
        {
            if(!run.Entered||!RuntimeQualified(state,actor,runtime,true)||member.Life is not (LocalRaidSharedMemberLife.Ready or LocalRaidSharedMemberLife.Dead)
                ||returning.Fence.Parent!=PersonalParentFence(runtime,run))throw RuntimeBad("Parent load lost its exact returning member scene");
            var scene=returning with {ParentLoaded=true,Version=checked(returning.Version+1)};
            var restored=run with {Members=run.Members.Select(row=>row.Identity==actor?row with {PersonalScene=scene}:row).ToImmutableArray()};
            var personalNext=AppendPersonalEvent(runtime with {Runs=runtime.Runs.SetItem(run.PartyId,restored)},actor,[],force:true,scene:scene);
            return PublishRuntime(state,personalNext,LocalRaidSharedRuntimeStatus.Loaded,restored,actor);
        }
        if(run.Entered&&member.Life==LocalRaidSharedMemberLife.Dead)return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.LoadReplay,runtime,run);
        if(!run.Entered||!RuntimeQualified(state,actor,runtime)||member.Life is not (LocalRaidSharedMemberLife.Loading or LocalRaidSharedMemberLife.Ready))throw RuntimeBad("Member is not loading this shared room");
        if(member.Life==LocalRaidSharedMemberLife.Ready)return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.LoadReplay,runtime,run);
        var members=run.Members.Select(row=>row.Identity==actor?row with {Life=LocalRaidSharedMemberLife.Ready}:row).ToImmutableArray();
        var next=run with {Members=members,Phase=members.All(row=>row.Life is LocalRaidSharedMemberLife.Ready or LocalRaidSharedMemberLife.Dead or LocalRaidSharedMemberLife.Exited)
            ?LocalDungeonPhase.Ready:LocalDungeonPhase.Loading};
        var updatedRuntime=RecordMemberLoaded(runtime,next,actor);
        if(AllLoaded(next)&&ShouldAutoClearDummyBossRoom(updatedRuntime,next))
        {
            var autoCleared=next with
            {
                Cleared=true,
                ClearedAtTick=next.ClearedAtTick??_runtimeServices!.Time.GetTimestamp(),
                PendingSirocoTerminal=null
            };
            updatedRuntime=PlanRuntime(updatedRuntime,LocalRaidSharedRuntimeEventKind.Clear,next,autoCleared,actor);
            next=updatedRuntime.Runs.GetValueOrDefault(run.PartyId)??autoCleared;
        }
        return PublishRuntime(state,updatedRuntime,LocalRaidSharedRuntimeStatus.Loaded,next,actor);
    }
    private static bool ShouldAutoClearDummyBossRoom(LocalRaidSharedRuntime runtime,LocalRaidSharedRun run)
    {
        if(runtime.Stage.Scope.RaidType!=0||run.Cleared||runtime.Stage.Cleared)return false;
        var layout=run.Prepared.Layout;
        if(run.Room.X!=layout.BossX||run.Room.Y!=layout.BossY)return false;
        if(!run.Room.Monsters.Any(m=>m.Type==3&&m.Dummy)||run.Room.Monsters.Any(m=>!m.Dummy))return false;
        int offset=0;
        foreach(var room in LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(layout)))
        {
            if(room!=run.Room)
            {
                var blockers=room.Monsters.Select((m,idx)=>(Monster:m,Actor:checked((ushort)(run.ActorFirst+offset+idx))))
                    .Where(row=>row.Monster.BlocksRoom).ToArray();
                if(blockers.Length>0&&(!run.Visited.Contains((room.X,room.Y))||blockers.Any(b=>!run.DeadActors.Contains(b.Actor))))
                    return false;
            }
            offset=checked(offset+room.Monsters.Length+room.Companions.Length);
        }
        return true;
    }
    private static bool AllLoaded(LocalRaidSharedRun run)=>run.Phase==LocalDungeonPhase.Ready&&run.Members.All(member=>
        member.Life is LocalRaidSharedMemberLife.Ready or LocalRaidSharedMemberLife.Dead or LocalRaidSharedMemberLife.Exited);
    private static LocalDungeonPhase ResolveActiveRunPhase(LocalRaidSharedRun run,ImmutableArray<LocalRaidSharedRunMember> members)
        =>members.All(member=>member.Life==LocalRaidSharedMemberLife.Exited)?LocalDungeonPhase.Idle
            :run.Entered&&run.Phase==LocalDungeonPhase.Loading
                &&members.All(member=>member.Life is LocalRaidSharedMemberLife.Ready or LocalRaidSharedMemberLife.Dead or LocalRaidSharedMemberLife.Exited)
                ?LocalDungeonPhase.Ready
            :run.Phase;
    private LocalRaidSharedRuntime ExpireLoadingRuns(LocalRaidSharedRuntime runtime,long now)
    {
        if(runtime.Origin.TimestampFrequency<=0)return runtime;
        long timeoutTicks=checked((long)LoadingTimeout.TotalSeconds*runtime.Origin.TimestampFrequency);
        var working=runtime;
        foreach(var run in runtime.Runs.Values.OrderBy(r=>r.PartyIndex).ToArray())
        {
            if(working.Phase!=LocalRaidSharedRuntimePhase.Running||working.Stage.Cleared)break;
            if(!working.Runs.TryGetValue(run.PartyId,out var current)||current.RunId!=run.RunId)continue;
            if(!current.Entered||current.Phase!=LocalDungeonPhase.Loading)continue;
            long loadingStart=current.RoomEnteredAtTick>0?current.RoomEnteredAtTick:current.StartedAtTick;
            if(loadingStart<=0||now-loadingStart<timeoutTicks)continue;
            var stalled=current.Members.Where(member=>member.Life==LocalRaidSharedMemberLife.Loading).ToArray();
            if(stalled.Length==0)continue;
            var members=current.Members.Select(member=>member.Life==LocalRaidSharedMemberLife.Loading
                ?member with {Life=LocalRaidSharedMemberLife.Exited}:member).ToImmutableArray();
            var nextPhase=ResolveActiveRunPhase(current,members);
            var updated=current with
            {
                Members=members,
                Phase=nextPhase,
                PendingSirocoTerminal=nextPhase==LocalDungeonPhase.Idle?null:current.PendingSirocoTerminal
            };
            updated=SurvivingRunLeader(working,updated);
            working=PlanRuntime(working,LocalRaidSharedRuntimeEventKind.Return,current,updated,stalled[0].Identity);
            if(working.Phase==LocalRaidSharedRuntimePhase.Running&&!working.Stage.Cleared
                &&working.Runs.TryGetValue(current.PartyId,out var afterReturn)&&afterReturn.RunId==current.RunId
                &&AllLoaded(afterReturn)&&ShouldAutoClearDummyBossRoom(working,afterReturn))
            {
                var autoCleared=afterReturn with
                {
                    Cleared=true,
                    ClearedAtTick=afterReturn.ClearedAtTick??now,
                    PendingSirocoTerminal=null
                };
                working=PlanRuntime(working,LocalRaidSharedRuntimeEventKind.Clear,afterReturn,autoCleared,afterReturn.Leader);
            }
        }
        return working;
    }
    private static bool RoomCleared(LocalRaidSharedRun run)
    {
        int first=SceneActor(run);return run.Room.Monsters.Select((monster,index)=>(monster,index)).All(row=>!row.monster.BlocksRoom||run.DeadActors.Contains(checked((ushort)(first+row.index))));
    }
    internal static bool CanMoveFromRoom(StageProgram program,IReadOnlyDictionary<int,int> symbols,LocalRaidSharedRun run,byte x,byte y)
        =>LocalRaidOzmaModeRules.GuideThronePassage(program,symbols,run,x,y)
            ??(RoomCleared(run)||LocalRaidOzmaModeRules.AllowsOccupiedRoomNavigation(program,run));
    private static int SceneActor(LocalRaidSharedRun run)
    {
        int offset=0;foreach(var room in LocalDungeonNavigation.Scenes(LocalDungeonNavigation.OrderedRooms(run.Prepared.Layout)))
        {if(room==run.Room)return checked(run.ActorFirst+offset);offset+=room.Monsters.Length+room.Companions.Length;}
        throw RuntimeBad("Current room is outside the shared prepared actor map");
    }
    private CommandEffect RuntimeMove(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalRaidSharedRun run,
        LocalPlayerIdentity actor,LocalRaidSharedMoveInput move)
    {
        if(run.Members.Any(member=>member.PersonalScene is {Active:true} or {AwaitingParentLoad:true}))throw RuntimeBad("Party navigation waits for its real member personal scenes");
        if(run.Entered&&!run.Cleared&&move.X==run.Room.X&&move.Y==run.Room.Y
            &&run.Members.Any(member=>member.Identity==actor&&member.Life is LocalRaidSharedMemberLife.Loading or LocalRaidSharedMemberLife.Ready))
            return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.MoveReplay,runtime,run);
        bool follower=run.Leader!=actor&&!run.Members.Any(member=>member.Identity==run.Leader&&member.Life==LocalRaidSharedMemberLife.Dead);
        bool shared110=run.Prepared.RaidType is 6 or 7&&run.Members.Length>1&&!move.RoomExtension.IsDefault&&move.RoomExtension.Length==18;
        if(follower&&!shared110)throw RuntimeBad("Non-leader party move ignored while leader is alive");
        if(!RuntimeQualified(state,actor,runtime)||run.Members.Single(row=>row.Identity==actor).Life!=LocalRaidSharedMemberLife.Ready
            ||!AllLoaded(run)||!CanMoveFromRoom(runtime.Reservation.Program,runtime.Stage.Symbols,run,move.X,move.Y)||run.Cleared)
            throw RuntimeBad("Party move requires its living leader and all-loaded source-qualified room");
        if(move.X==run.Room.X&&move.Y==run.Room.Y)return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.MoveReplay,runtime,run);
        var mirror=new LocalDungeonState(actor.OwnerGuid,actor.Epoch,actor.Uid,LocalDungeonPhase.Ready,-1,[],run.Prepared.Layout,run.Seed)
            {RunId=run.RunId,Room=run.Room,ActorFirst=run.ActorFirst,DeadActors=run.DeadActors,ClearedRooms=ImmutableHashSet.Create((run.Room.X,run.Room.Y))};
        var destination=LocalDungeonNavigation.Destination(mirror,move.X,move.Y);
        // Peers often send C45 a few frames before the host. Acknowledge a valid
        // door without moving the party or taking spawn coordinates from a peer.
        if(follower)return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.MoveReplay,runtime,run);
        var moved=run with {Room=destination,DoorSpawn=shared110?move.RoomExtension:default,RoomGeneration=checked(run.RoomGeneration+1),Phase=LocalDungeonPhase.Loading,RoomEnteredAtTick=_runtimeServices!.Time.GetTimestamp(),PendingSirocoTerminal=null,
            Visited=run.Visited.Add((destination.X,destination.Y)),Members=run.Members.Select(member=>member.Life==LocalRaidSharedMemberLife.Ready
                ?member with {Life=LocalRaidSharedMemberLife.Loading}:member).ToImmutableArray()};
        var planned=PlanRuntime(runtime,LocalRaidSharedRuntimeEventKind.MapEntered,run,moved,actor);
        return PublishRuntime(state,planned,LocalRaidSharedRuntimeStatus.Moved,moved,actor);
    }
    private CommandEffect RuntimeMonsterDeath(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalRaidSharedRun run,
        LocalPlayerIdentity actor,LocalRaidSharedMonsterDeathInput input,LocalRaidSharedRunMember member)
    {
        ushort target=input.Actor;
        uint expectedReportKey=input.IsObjectDestroy&&input.RawActorKey is {} rawActorKey?rawActorKey:target;
        if(input.Report is {} report)
        {
            var bytes=report.CompleteBody;
            if(bytes.IsDefault||bytes.Length<74||bytes.Length!=74+14*bytes[30]
                ||System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan())!=expectedReportKey
                ||System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan().Slice(4))!=report.Owner)
                throw RuntimeBad("Shared native death report differs from its actual actor or complete grammar");
        }
        if(!AllLoaded(run)||member.Life!=LocalRaidSharedMemberLife.Ready||!RuntimeQualified(state,actor,runtime))throw RuntimeBad("Monster death requires a living loaded real member");
        if(input.IsObjectDestroy)
        {
            var layout=run.Prepared.Layout;
            if(runtime.Stage.Scope.RaidType!=1||run.Room.X!=layout.BossX||run.Room.Y!=layout.BossY
                ||run.Room.Monsters.Length!=0||layout.RaidClearCondition is not {DestroyObject:true} cond
                ||!run.Room.PassiveObjectCodes.Contains(cond.Code))
                throw RuntimeBad("Object destruction clear requires a passive-object boss clear condition");
            if(run.Cleared)return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.DeathReplay,runtime,run);
            var objDead=run with {Cleared=true,ClearedAtTick=run.ClearedAtTick??_runtimeServices!.Time.GetTimestamp(),PendingSirocoTerminal=null};
            var plannedObj=PlanRuntime(runtime,LocalRaidSharedRuntimeEventKind.MonsterDeath,run,objDead,actor,nativeDeathReport:input.Report);
            if(plannedObj.Phase==LocalRaidSharedRuntimePhase.Running&&!plannedObj.Stage.Cleared)
                plannedObj=PlanRuntime(plannedObj,LocalRaidSharedRuntimeEventKind.Clear,run,plannedObj.Runs[run.PartyId],actor,nativeDeathReport:input.Report);
            return PublishRuntime(state,plannedObj,LocalRaidSharedRuntimeStatus.MonsterDied,objDead,actor);
        }
        if(run.DeadActors.Contains(target))return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.DeathReplay,runtime,run);
        int ordinal=target-SceneActor(run);
        if(ordinal<0||ordinal>=run.Room.Monsters.Length||run.Room.Monsters[ordinal].Dummy
            &&!(LocalRaidOzmaModeRules.IsDeclaredGuideBossDeath(runtime.Reservation.Program,run,target,input.Report)
                ||LocalRaidOzmaModeRules.IsDeclaredGuideRoomTerminalDeath(runtime.Reservation.Program,run,target,input.Report)))throw RuntimeBad("Death target is not a live real monster in this shared room");
        var dead=run with {DeadActors=run.DeadActors.Add(target)};
        bool clear=!LocalRaidOzmaModeRules.IsNormalAreaDungeon(runtime.Reservation.Program,dead)
            &&DeathClearsBossRoom(dead,run.Room.Monsters[ordinal]);
        dead=dead with {Cleared=clear,ClearedAtTick=clear?run.ClearedAtTick??_runtimeServices!.Time.GetTimestamp():run.ClearedAtTick,
            PendingSirocoTerminal=clear?null:dead.PendingSirocoTerminal};
        var planned=PlanRuntime(runtime,LocalRaidSharedRuntimeEventKind.MonsterDeath,run,dead,actor,target,nativeDeathReport:input.Report);
        if(clear&&planned.Phase==LocalRaidSharedRuntimePhase.Running&&!planned.Stage.Cleared)
            planned=PlanRuntime(planned,LocalRaidSharedRuntimeEventKind.Clear,run,planned.Runs[run.PartyId],actor,target,nativeDeathReport:input.Report);
        return PublishRuntime(state,planned,LocalRaidSharedRuntimeStatus.MonsterDied,dead,actor);
    }
    internal static bool DeathClearsBossRoom(LocalRaidSharedRun run,LocalDungeonMonster killed)
    {
        var layout=run.Prepared.Layout;
        if(run.Room.X!=layout.BossX||run.Room.Y!=layout.BossY)return false;
        if(layout.RaidClearCondition is {DestroyObject:false,Count:1} hunt)
            return killed is {Type:3,Dummy:false}&&killed.Code==hunt.Code;
        return RoomCleared(run);
    }
    private CommandEffect RuntimeSourceSymbol(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalRaidSharedRun run,
        LocalPlayerIdentity actor,LocalRaidSharedSourceSymbolInput symbol,LocalRaidSharedRunMember member)
    {
        if(!AllLoaded(run)||member.Life!=LocalRaidSharedMemberLife.Ready||!RuntimeQualified(state,actor,runtime))
            throw RuntimeBad("Source threshold requires its living actual Ready member");
        var planned=PlanRuntime(runtime,LocalRaidSharedRuntimeEventKind.SourceSymbol,run,run,actor,symbol:symbol);
        return PublishRuntime(state,planned,LocalRaidSharedRuntimeStatus.SourceSymbolApplied,run,actor);
    }
    private CommandEffect RuntimePlayerDeath(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalRaidSharedRun run,
        LocalPlayerIdentity actor,LocalRaidSharedRunMember member)
    {
        if(member.Life==LocalRaidSharedMemberLife.Dead)return RuntimeEffect(state,null,LocalRaidSharedRuntimeStatus.DeathReplay,runtime,run);
        if(member.Life!=LocalRaidSharedMemberLife.Ready||!AllLoaded(run))throw RuntimeBad("Player death requires this member's loaded room");
        long deathAt=_runtimeServices!.Time.GetTimestamp();
        var dead=run with {Members=run.Members.Select(row=>row.Identity==actor?row with {Life=LocalRaidSharedMemberLife.Dead,
            DeathAtTick=deathAt,DeathCycle=checked(row.DeathCycle+1)}:row).ToImmutableArray()};
        var planned=PlanRuntime(runtime,LocalRaidSharedRuntimeEventKind.PlayerDeath,run,dead,actor);
        return PublishRuntime(state,planned,LocalRaidSharedRuntimeStatus.PlayerDied,dead,actor);
    }
    private CommandEffect RuntimeReturn(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalRaidSharedRun run,LocalPlayerIdentity actor,bool confirmedRetreat,bool areaTransition=false,LocalRaidBoardWarp? warp=null)
    {
        if(areaTransition)
        {
            if(!LocalRaidOzmaModeRules.SupportsBoardDungeonTransition(runtime.Reservation.Program,run,warp?.Dungeon)
                ||runtime.Stage.Cleared||warp?.Dungeon==run.Prepared.Dungeon)
                throw RuntimeBad("Board dungeon transition requires an active raid dungeon");
            if(run.Leader!=actor&&run.Members.Any(member=>member.Identity!=actor&&member.Life!=LocalRaidSharedMemberLife.Exited))
                throw RuntimeBad("Only the current party leader can transition to another raid dungeon");
            if(!run.Cleared&&!LocalRaidOzmaModeRules.IsNormalAreaDungeon(runtime.Reservation.Program,run)
                &&runtime.Mechanics.SharedSource is {} transitionSource)
            {
                var retreatingUids=run.Members.Where(member=>member.Life!=LocalRaidSharedMemberLife.Exited).Select(member=>member.Identity.Uid).ToArray();
                if(retreatingUids.Length>0)
                {
                    var updatedSource=LocalRaidSharedSourceServices.RecordRetryCooldown(runtime.Reservation.Program,runtime.Stage.Scope.StageIndex,
                        run.Prepared.Dungeon,retreatingUids,_runtimeServices!.Time.GetTimestamp(),_runtimeServices.Time.TimestampFrequency,transitionSource);
                    if(!ReferenceEquals(updatedSource,transitionSource))
                        runtime=runtime with {Mechanics=runtime.Mechanics with {SharedSource=updatedSource}};
                }
            }
            var transitioned=run with
            {
                Phase=LocalDungeonPhase.Idle,
                PendingSirocoTerminal=null,
                AreaTransition=true,
                Members=run.Members.Select(member=>member with {Life=LocalRaidSharedMemberLife.Exited}).ToImmutableArray()
            };
            transitioned=SurvivingRunLeader(runtime,transitioned);
            var plannedTransition=PlanRuntime(runtime,LocalRaidSharedRuntimeEventKind.Return,run,transitioned,actor);
            // Validate the new map and its cooldown before publishing any exit.
            if(warp is not null)
                return RuntimeSelect(state,plannedTransition,actor,new(runtime.RaidId,runtime.Generation,warp.Dungeon,0),warp);
            return PublishRuntime(state,plannedTransition,LocalRaidSharedRuntimeStatus.Returned,transitioned,actor);
        }
        if(!run.Cleared&&!runtime.Stage.Cleared&&run.Members.Any(member=>member.Identity==actor&&member.Life==LocalRaidSharedMemberLife.Dead))
        {
            bool soloRetreat=confirmedRetreat&&run is {Entered:true,Prepared:{RaidType:6,Mode:LocalRaidMode.Normal or LocalRaidMode.Guide or LocalRaidMode.Hard}
                or {RaidType:7,Mode:LocalRaidMode.Normal}}
                &&run.Members.All(member=>member.Identity==actor||member.Life==LocalRaidSharedMemberLife.Exited);
            if(!soloRetreat)throw RuntimeBad("A fallen member remains with the battle party until its collective return");
        }
        bool groupRetreat=confirmedRetreat&&run.Leader==actor&&run.Prepared is {RaidType:7,Mode:LocalRaidMode.Normal};
        bool collectiveReturn=run.Cleared&&run.Leader==actor||groupRetreat;
        var members=run.Members.Select(member=>collectiveReturn||member.Identity==actor
            ?member with {Life=LocalRaidSharedMemberLife.Exited}:member).ToImmutableArray();
        var nextPhase=ResolveActiveRunPhase(run,members);
        var returned=run with {Members=members,Phase=nextPhase,PendingSirocoTerminal=nextPhase==LocalDungeonPhase.Idle?null:run.PendingSirocoTerminal};
        returned=SurvivingRunLeader(runtime,returned);
        if(run.Entered&&!run.Cleared&&!runtime.Stage.Cleared&&runtime.Mechanics.SharedSource is {} returnSource)
        {
            var updatedSource=LocalRaidSharedSourceServices.RecordRetryCooldown(runtime.Reservation.Program,runtime.Stage.Scope.StageIndex,
                run.Prepared.Dungeon,groupRetreat?run.Members.Where(m=>m.Life!=LocalRaidSharedMemberLife.Exited)
                    .Select(m=>m.Identity.Uid):[actor.Uid],_runtimeServices!.Time.GetTimestamp(),_runtimeServices.Time.TimestampFrequency,returnSource);
            if(!ReferenceEquals(updatedSource,returnSource))
                runtime=runtime with {Mechanics=runtime.Mechanics with {SharedSource=updatedSource}};
        }
        var planned=PlanRuntime(runtime,LocalRaidSharedRuntimeEventKind.Return,run,returned,actor);
        return PublishRuntime(state,planned,LocalRaidSharedRuntimeStatus.Returned,returned,actor);
    }
    private CommandEffect RetireActiveRuntime(LocalRaidRecruitingState state,LocalPlayerIdentity actor,LocalRaidSharedRuntime runtime,bool retirement=true)
    {
        if(!retirement&&!_participants.IsCurrent(actor))return Reject(state,actor,"Runtime leave requires its exact current binding");
        if(retirement&&SupportsDisconnectWindow(state,actor,runtime))
            return DisconnectRuntimeMember(state,actor,runtime);
        bool alreadyRetired=runtime.RetiredBindings.Contains(actor);
        var retiredBindings=runtime.RetiredBindings.Add(actor);
        var currentRaid=state.Raids.GetValueOrDefault(runtime.RaidId);
        bool allRetired=currentRaid is not null
            ?currentRaid.Members.All(member=>retiredBindings.Contains(member.Identity))
            :runtime.Reservation.Raid.Members.All(member=>retiredBindings.Contains(member.Identity));
        // An admitted Siroco or Ozma attempt (Normal, Guide or Hard) must reach the existing durable
        // failure close before the runtime can be discarded so attempt state closes and retry tickets are preserved.
        bool closeAttempt=!retirement&&runtime.Phase==LocalRaidSharedRuntimePhase.Running
            &&currentRaid is {RaidType:6,Mode:LocalRaidMode.Normal or LocalRaidMode.Guide or LocalRaidMode.Hard}
                or {RaidType:7,Mode:LocalRaidMode.Normal or LocalRaidMode.Guide};
        if(!closeAttempt&&runtime.Phase!=LocalRaidSharedRuntimePhase.DebitPending
            &&!PendingRevival(runtime)&&!PendingSettlement(runtime)&&allRetired)
        {
            var memberships=state.Memberships.RemoveRange(state.Memberships.Where(pair=>pair.Value.RaidId==runtime.RaidId).Select(pair=>pair.Key));
            var cleanup=state with {Version=state.Version+1,Runtimes=state.Runtimes.Remove(runtime.RaidId),Raids=state.Raids.Remove(runtime.RaidId),
                Memberships=memberships,Parties=state.Parties.RemoveRange(state.Parties.Where(pair=>pair.Value.RaidId==runtime.RaidId).Select(pair=>pair.Key)),
                Pending=state.Pending.RemoveRange(state.Pending.Where(pair=>pair.Value.RaidId==runtime.RaidId).Select(pair=>pair.Key))};
            return Effect(state,cleanup,retirement?LocalRaidRecruitStatus.Retired:LocalRaidRecruitStatus.Left,actor,previous:currentRaid);
        }
        if(alreadyRetired)return Effect(state,null,retirement?LocalRaidRecruitStatus.RetireReplay:LocalRaidRecruitStatus.LeaveReplay,actor,currentRaid);
        var raidLeader=currentRaid?.Leader??runtime.Reservation.Raid.Leader;
        var nextRuntime=runtime with {RetiredBindings=runtime.RetiredBindings.Add(actor)};
        foreach(var run in runtime.Runs.Values)
        {
            var members=run.Members.Select(member=>member.Identity==actor||raidLeader==actor
                ?member with {Life=LocalRaidSharedMemberLife.Exited}:member).ToImmutableArray();
            if(members.SequenceEqual(run.Members))continue;
            var retiredPhase=ResolveActiveRunPhase(run,members);
            var retired=run with {Members=members,
                Phase=retiredPhase,
                PendingSirocoTerminal=retiredPhase==LocalDungeonPhase.Idle?null:run.PendingSirocoTerminal};
            retired=SurvivingRunLeader(nextRuntime,retired);
            nextRuntime=runtime.Phase==LocalRaidSharedRuntimePhase.Running
                ?PlanRuntime(nextRuntime,LocalRaidSharedRuntimeEventKind.Retire,run,retired,actor)
                :nextRuntime with {Runs=nextRuntime.Runs.SetItem(run.PartyId,retired)};
        }
        // A disconnected debit reservation is retained until confirmed commit or proved rollback.
        bool endedByLeader=runtime.Phase==LocalRaidSharedRuntimePhase.Running&&(raidLeader==actor||closeAttempt&&allRetired);
        var nextPhase=endedByLeader?LocalRaidSharedRuntimePhase.Ended:nextRuntime.Phase;
        nextRuntime=nextRuntime with
        {
            Version=runtime.Version+1,
            Phase=nextPhase,
            RetiredBindings=nextPhase==LocalRaidSharedRuntimePhase.Ended&&!nextRuntime.DisconnectedMembers.IsEmpty
                ?nextRuntime.RetiredBindings.Union(nextRuntime.DisconnectedMembers.Values.Select(m=>m.LastIdentity))
                :nextRuntime.RetiredBindings,
            DisconnectedMembers=nextPhase==LocalRaidSharedRuntimePhase.Ended
                ?ImmutableDictionary<string,LocalRaidDisconnectedMember>.Empty
                :nextRuntime.DisconnectedMembers
        };
        nextRuntime=ReconcilePersonalScenes(state,nextRuntime,state.ChannelRuntimeActorIndices,out var personalActors);
        var remainingParties=state.Parties;
        if(currentRaid is {RaidType:3,Mode:LocalRaidMode.Normal})
            foreach(var party in state.Parties.Values.Where(p=>p.RaidId==runtime.RaidId))
                remainingParties=RemovePartyMember(remainingParties,party,actor,currentRaid,state.Version+1);
        var next=state with {Version=state.Version+1,Runtimes=state.Runtimes.SetItem(runtime.RaidId,nextRuntime),
            Parties=remainingParties,ChannelRuntimeActorIndices=personalActors};
        if(nextRuntime.Phase==LocalRaidSharedRuntimePhase.Ended)next=ReleaseEndedRaid(next,nextRuntime);
        else if(currentRaid is not null)
            next=next with {Raids=next.Raids.SetItem(currentRaid.RaidId,currentRaid with {Version=state.Version+1})};
        return Effect(state,next,retirement?LocalRaidRecruitStatus.Retired:LocalRaidRecruitStatus.Left,actor,
            next.Raids.GetValueOrDefault(runtime.RaidId),previous:currentRaid);
    }
    private bool ValidRuntimePublication(LocalRaidRecruitingState before,LocalRaidRecruitingState next)
    {
        if(next.RuntimeGeneration<before.RuntimeGeneration)return false;
        foreach(var (channel,high) in before.ChannelRuntimeActorIndices)
            if(next.ChannelRuntimeActorIndices.GetValueOrDefault(channel)<high)return false;
        var runIds=new HashSet<Guid>();var channelActors=new HashSet<(int,ushort)>();
        foreach(var (id,runtime) in next.Runtimes)
        {
            if(!ValidParticipation(before.Runtimes.GetValueOrDefault(id),runtime)||!ValidSettlement(before.Runtimes.GetValueOrDefault(id),runtime))return false;
            var hasActiveRaid=next.Raids.TryGetValue(id,out var raid);raid??=runtime.Reservation.Raid;
            if(id!=runtime.RaidId||!hasActiveRaid&&runtime.Phase!=LocalRaidSharedRuntimePhase.Ended||runtime.Generation<=0||runtime.Generation>next.RuntimeGeneration
                ||runtime.Stage.Scope.Owner!=_owner.Id||runtime.Stage.Scope.Epoch!=runtime.Generation||runtime.Stage.Scope.RaidId!=id
                ||runtime.Stage.Scope.SourceIdentity!=StageRuntimeKernel.SourceIdentity(runtime.Reservation.Program)
                ||runtime.Mechanics.Scope!=runtime.Stage.Scope||!runtime.Mechanics.Members.SequenceEqual(runtime.Reservation.InitializationImage.Members)
                ||runtime.Phase==LocalRaidSharedRuntimePhase.Running&&runtime.Admission is null
                ||runtime.Version<=0||runtime.History.IsDefaultOrEmpty||runtime.History.Length>256
                ||runtime.History.Any(item=>item.Cursor<=0||item.Cursor>=runtime.NextCursor)
                ||runtime.History.Select(item=>item.Cursor).Distinct().Count()!=runtime.History.Length
                ||runtime.History.Zip(runtime.History.Skip(1),(left,right)=>right.Cursor==left.Cursor+1).Any(valid=>!valid)
                ||runtime.RetiredBindings.Any(identity=>!StructuralIdentity(identity)||!runtime.Reservation.Raid.Members.Any(member=>member.Identity.Account==identity.Account&&member.Identity.Uid==identity.Uid))
                ||runtime.InputCursors.Keys.Any(identity=>!StructuralIdentity(identity)||!runtime.Reservation.Raid.Members.Any(member=>member.Identity.Account==identity.Account&&member.Identity.Uid==identity.Uid))
                ||runtime.Phase!=LocalRaidSharedRuntimePhase.Running&&!runtime.DisconnectedMembers.IsEmpty
                ||runtime.DisconnectedMembers.Any(pair=>pair.Key!=pair.Value.LastIdentity.Account||pair.Value.Uid!=pair.Value.LastIdentity.Uid
                    ||pair.Value.DeadlineTick<=pair.Value.DisconnectedAtTick||!hasActiveRaid
                    ||!raid.Members.Any(m=>m.Identity==pair.Value.LastIdentity&&m.Identity.Uid==pair.Value.Uid))
                ||runtime.Phase==LocalRaidSharedRuntimePhase.DebitPending&&(runtime.Admission is not null||raid.Phase!=LocalRaidPhase.Preparing)
                ||runtime.Phase==LocalRaidSharedRuntimePhase.Running&&raid.Phase!=LocalRaidPhase.Running
                ||runtime.Phase==LocalRaidSharedRuntimePhase.Ended&&hasActiveRaid)return false;
            if(before.Runtimes.TryGetValue(id,out var oldRuntime)&&!ReferenceEquals(oldRuntime,runtime))
            {
                if(runtime.Generation!=oldRuntime.Generation||runtime.Version!=oldRuntime.Version+1
                    ||!ReferenceEquals(runtime.Reservation,oldRuntime.Reservation)||runtime.Origin!=oldRuntime.Origin
                    ||runtime.NextCursor<oldRuntime.NextCursor||runtime.Stage.Scope.PhaseGeneration<oldRuntime.Stage.Scope.PhaseGeneration
                    ||runtime.Stage.Scope.PhaseGeneration==oldRuntime.Stage.Scope.PhaseGeneration&&runtime.Stage.Version<oldRuntime.Stage.Version
                    ||oldRuntime.Admission is not null&&runtime.Admission!=oldRuntime.Admission)return false;
                bool samePhase=runtime.Stage.Scope==oldRuntime.Stage.Scope;
                if(runtime.PhaseCoinsUsed<0||(samePhase?runtime.PhaseCoinsUsed<oldRuntime.PhaseCoinsUsed:runtime.PhaseCoinsUsed!=0))return false;
                if(samePhase&&oldRuntime.Runs.Keys.Any(partyId=>!runtime.Runs.ContainsKey(partyId)))return false;
                if(!samePhase&&(runtime.Stage.Scope.PhaseGeneration!=oldRuntime.Stage.Scope.PhaseGeneration+1
                    ||runtime.Stage.Scope.StageIndex!=oldRuntime.Stage.Scope.StageIndex+1
                    ||!runtime.Reservation.Program.Stages.Any(stage=>stage.WireIndex==runtime.Stage.Scope.StageIndex)
                    ||runtime.Runs.Values.Any(run=>run.Entered)))return false;
                foreach(var priorRun in oldRuntime.Runs.Values)
                    foreach(var claim in priorRun.RevivalBudget?.Claims.Values.Where(claim=>claim.Status==LocalRaidSharedRevivalClaimStatus.Pending)??[])
                        if(!runtime.Runs.TryGetValue(priorRun.PartyId,out var retained)||retained.RunId!=priorRun.RunId
                            ||retained.RevivalBudget?.Claims.ContainsKey(claim.ClaimId)!=true)return false;
            }
            foreach(var (partyId,run) in runtime.Runs)
            {
                var reservationParty=runtime.CombatParties.SingleOrDefault(candidate=>candidate.PartyId==partyId);
                var existingBefore=oldRuntime?.Runs.GetValueOrDefault(partyId);
                bool retainedRun=existingBefore is not null&&existingBefore.RunId==run.RunId;
                var currentParty=next.Parties.GetValueOrDefault(partyId);
                bool sideRun=raid is {RaidType:3,Mode:LocalRaidMode.Normal};
                bool solo=sideRun&&run.PartyIndex==ushort.MaxValue&&run.Members is [var only]&&run.PartyId==only.Identity.OwnerGuid&&only.Slot==0;
                // Closed attempts keep their original roster for proof/replay
                // even if the old team has since been dissolved in camp.
                bool archived=retainedRun&&!runtime.CampParties.IsDefault
                    &&run.Members.All(row=>row.Life==LocalRaidSharedMemberLife.Exited)
                    &&existingBefore!.Members.All(row=>row.Life==LocalRaidSharedMemberLife.Exited);
                bool validRunMembers=retainedRun
                    ?run.Members.Select(member=>(member.Identity,member.Slot)).SequenceEqual(existingBefore!.Members.Select(member=>(member.Identity,member.Slot)))
                    :solo||currentParty is not null&&currentParty.Index==run.PartyIndex&&run.Members.Select(member=>(member.Identity,member.Slot)).SequenceEqual(currentParty.Members.Select(member=>(member.Identity,member.Slot)));
                if(!sideRun&&!archived&&reservationParty is null||partyId!=run.PartyId||run.RunId==Guid.Empty||run.RunId==partyId||run.RunId==id||!runIds.Add(run.RunId)||run.Members.IsDefaultOrEmpty
                    ||sideRun&&run.PreyBoardingSide is not (4 or 5)
                    ||sideRun&&!solo&&!retainedRun&&currentParty?.PreyBoardingSide!=run.PreyBoardingSide
                    ||run.Members.Length>(sideRun||archived?4:reservationParty!.Members.Length)||!validRunMembers
                    ||run.Members.Any(member=>!StructuralIdentity(member.Identity)||(sideRun||archived?!runtime.Reservation.Raid.Members.Any(orig=>orig.Identity.Account==member.Identity.Account&&orig.Identity.Uid==member.Identity.Uid):!reservationParty!.Members.Any(orig=>orig.Identity.Account==member.Identity.Account&&orig.Identity.Uid==member.Identity.Uid&&orig.Slot==member.Slot)))
                    ||!run.Members.Any(member=>member.Identity==run.Leader)
                    ||SurvivingRunLeader(runtime,run).Leader!=run.Leader||run.RoomGeneration<=0
                    ||run.Members.Any(member=>member.Life==LocalRaidSharedMemberLife.Dead&&(member.DeathAtTick is null||member.DeathCycle==0))
                    ||run.Phase==LocalDungeonPhase.Ready&&!AllLoaded(run)
                    ||run.Entered&&(run.ActorFirst<402||run.ActorHighWater<=run.ActorFirst
                        ||run.ActorHighWater>next.ChannelRuntimeActorIndices.GetValueOrDefault(raid.ChannelId)||run.StartedAtTick<runtime.Origin.StartedAtTick))return false;
                int? expectedCoinLimit=EffectiveCoinLimit(runtime.Reservation.Program,runtime.Stage,run.Prepared);
                bool phaseSharedCoins=UsesPhaseSharedCoinLimit(runtime.Reservation.Program,runtime.Stage,run.Prepared);
                if(run.RevivalBudget is {} budget&&(budget.Max!=expectedCoinLimit||budget.Max<0||budget.Used<0||budget.Used+budget.Pending>budget.Max
                    ||(phaseSharedCoins&&runtime.PhaseCoinsUsed+runtime.Runs.Values.Sum(r=>r.RevivalBudget?.Pending??0)>budget.Max)
                    ||budget.Claims.Count>1024||budget.Claims.Values.Count(claim=>claim.Status==LocalRaidSharedRevivalClaimStatus.Confirmed)!=budget.Used
                    ||budget.Claims.Any(pair=>pair.Key!=pair.Value.ClaimId||pair.Value.Fence.RunId!=run.RunId||pair.Value.Fence.PartyId!=run.PartyId
                        ||pair.Value.Maximum!=budget.Max||!run.Members.Any(member=>member.Identity==pair.Value.Identity)
                        ||!run.Members.Any(member=>member.Identity==pair.Value.Payer)
                        ||pair.Value.Status==LocalRaidSharedRevivalClaimStatus.Pending&&!run.Members.Any(member=>member.Identity==pair.Value.Identity
                            &&member.DeathCycle==pair.Value.DeathCycle&&member.Life is LocalRaidSharedMemberLife.Dead or LocalRaidSharedMemberLife.Exited))))return false;
                if(oldRuntime?.Runs.GetValueOrDefault(partyId) is {} previous&&previous.RunId==run.RunId
                    &&(previous.Seed!=run.Seed||previous.Prepared!=run.Prepared||previous.PreyBoardingSide!=run.PreyBoardingSide||run.RoomGeneration<previous.RoomGeneration
                        ||previous.Entered&&(previous.ActorFirst!=run.ActorFirst||previous.ActorHighWater!=run.ActorHighWater
                            ||previous.StartedAtTick!=run.StartedAtTick)))return false;
                if(run.Entered)for(int actor=run.ActorFirst;actor<run.ActorHighWater;actor++)
                    if(!channelActors.Add((raid.ChannelId,(ushort)actor)))return false;
            }
            var stageDecl=runtime.Reservation.Program.Stages.Single(stage=>stage.WireIndex==runtime.Stage.Scope.StageIndex);
            foreach(var group in runtime.Runs.Values.Where(run=>run.Occupies).GroupBy(run=>run.Prepared.Dungeon))
            {
                int partyMax=stageDecl.Dungeons.SingleOrDefault(dungeon=>(uint)dungeon.Id.Value==group.Key)?.PartyMax
                    ??(runtime.Reservation.Program.RaidType==2?stageDecl.Areas.Count(area=>area.DungeonId>0&&(uint)area.DungeonId==group.Key):0);
                if(partyMax<=0||group.Count()>partyMax)return false;
            }
        }
        return true;
    }
}
