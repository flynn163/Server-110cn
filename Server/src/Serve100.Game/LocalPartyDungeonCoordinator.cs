using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

// Created only by the advanced dungeon's confirmed movie transition, never by a client return packet.
public sealed record LocalPartyMovieReturnCommand(Guid RunId, uint DungeonId) : SessionCommand;

/// <summary>Coordinates the original party owner and original player owners; no network work runs under reservations.</summary>
public sealed partial class LocalPartyDungeonCoordinator(LocalPartyWorld world,ILocalEntryStore entryStore,
    ILocalAssetsStore assetsStore,ILocalPartyDungeonStore partyStore,ILocalTownRoutes towns,ILocalDungeonCatalog catalog,
    ILocalQuestCatalog? quests=null,ILocalDungeonLuckPolicy? luck=null,
    Func<LocalPartyIdentity,bool>? peerReady=null,TimeProvider? timeProvider=null,Func<ILocalDungeonLuckPolicy?>? luckProvider=null,
    Func<ILocalAssetsStore,ILocalGuildDungeonStore,ICommandExecutor>? guildEventPlannerFactory=null,
    ILocalGuildPartyDungeonStore? guildPartyStore=null,ILocalGuildDungeonStore? guildStore=null,ILocalGuildDungeonCatalog? guildCatalog=null,
    Func<uint>? seedSource=null,LocalWeiyangPartyResources? weiyang=null,
    Func<LocalAccountSnapshot,LocalCharacter,LocalAssetsSnapshot?,uint>? client110Fame=null,
    Func<uint,LocalItemTemplate?>? specialMaterialItems=null,
    LocalContentPhase contentPhase=LocalContentPhase.Cap110Full)
{
    private readonly TimeProvider _clock=timeProvider??TimeProvider.System;
    public static TimeSpan LoadingTimeout {get;}=TimeSpan.FromSeconds(45);

    public LocalPartyDungeonCohort? ForSession(Guid sessionId)=>(world.Owner.Snapshot.Get<LocalPartyDungeonWorldState>()
        ??LocalPartyDungeonWorldState.Empty).Cohorts.Values.FirstOrDefault(c=>c.Roster.Members.Any(m=>m.Identity.Session.Id==sessionId));

    public LocalPartyDungeonCohort? For(LocalPartyIdentity identity)
    {
        var snapshot=world.Owner.Snapshot;
        return snapshot.Active&&identity.IsCurrent(false)
            ?(snapshot.Get<LocalPartyDungeonWorldState>()??LocalPartyDungeonWorldState.Empty).Cohorts.Values
                .FirstOrDefault(c=>c.Roster.Members.Any(m=>m.Identity==identity)):null;
    }

    public bool Contains(Guid sessionId)=>(world.Owner.Snapshot.Get<LocalPartyDungeonWorldState>()
        ??LocalPartyDungeonWorldState.Empty).Cohorts.Values.Any(c=>c.Roster.Members.Any(m=>m.Identity.Session.Id==sessionId));

    public bool HasCohort(Guid partyGeneration)=>(world.Owner.Snapshot.Get<LocalPartyDungeonWorldState>()
        ??LocalPartyDungeonWorldState.Empty).Cohorts.ContainsKey(partyGeneration);

    public Task<LocalPartyDungeonResult> ExecuteAsync(LocalPartyIdentity sender,SessionCommand command,CancellationToken token=default)
        =>ExecuteWithRetryAsync(sender,command,token,null);

    public Task<LocalPartyDungeonResult> ExecuteRoomRequestAsync(LocalPartyIdentity sender,SessionCommand command,
        LocalPartyDungeonCohort observed,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(observed);
        if(command is not (LocalDungeonLoadedCommand or LocalDungeonSceneControlCommand))
            throw new ArgumentException("Expected a shared room loading or scene-control request",nameof(command));
        return ExecuteWithRetryAsync(sender,command,token,observed);
    }

    private async Task<LocalPartyDungeonResult> ExecuteWithRetryAsync(LocalPartyIdentity sender,SessionCommand command,
        CancellationToken token,LocalPartyDungeonCohort? observed)
    {
        var result=await ExecuteCoreAsync(sender,command,token,observed:observed);
        return result.Status=="GuildEventPlanned"?await ExecuteCoreAsync(sender,command,token,observed:observed):result;
    }
    private async Task<LocalPartyDungeonResult> ExecuteCoreAsync(LocalPartyIdentity sender,SessionCommand command,CancellationToken token,
        LocalPartyDungeonCohort? release=null,LocalPartyDungeonCohort? observed=null)
    {
        // Other members may finish loading while this request waits. Only the
        // requesting member's admission, party, run and room must remain the same.
        bool Superseded(LocalPartyDungeonCohort? current)=>observed is not null&&
            (current is null||observed.Roster.Generation!=current.Roster.Generation||observed.Run.RunId!=current.Run.RunId
                ||observed.RoomGeneration!=current.RoomGeneration
                ||!observed.Roster.Members.Any(m=>m.Identity==sender&&current.Roster.Members.Any(c=>ReferenceEquals(c,m))));
        if(command is LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand or LocalPartyMovieReturnCommand)
        {
            var selected=For(sender);
            if(selected is null)return Rejected(world.For(sender),"No current shared selection belongs to this identity");
            return await AbortAsync(c=>c.Roster.Generation==selected.Roster.Generation&&c.Run.RunId==selected.Run.RunId
                &&c.Roster.Members.Any(m=>m.Identity==sender),"Closed",token,departing:sender.Session.Id,returnRequest:command);
        }
        var captured=world.For(sender);
        var capturedCohort=For(sender);
        if(Superseded(capturedCohort))return new(true,"RoomRequestSuperseded",null,null,[]);
        if(captured is null||captured.Members.Length<2&&!LocalOperationHopeAdmission.IsOrdinaryPartyRun(capturedCohort?.Run))
        {
            if(capturedCohort is not null)
                return (await CloseAsync(sender.Session.Id,token)) with {Accepted=false,Status="CohortChanged",Reason="The frozen party cohort changed"};
            return Rejected(captured,"No current multi-member ordinary party");
        }
        if(command is not (LocalWeiyangDungeonCommand or LocalDungeonSelectCommand or LocalDungeonEnterCommand or LocalDungeonLoadedCommand
            or LocalDungeonMoveCommand or LocalDungeonSceneControlCommand)&&!GuildEvent(command))
            return Rejected(captured,"Shared combat and rewards are not admitted by the entry coordinator");
        var reservations=new List<SessionReservation>();
        try
        {
            var frozenMembers=captured.Members.Concat(capturedCohort?.Roster.Members??[]);
            foreach(var session in frozenMembers.Select(m=>m.Identity.Session).Append(world.Owner).Distinct().OrderBy(s=>s.Id))
            {
                try {reservations.Add(await session.ReserveAsync(token));}
                catch(OperationCanceledException) when(!token.IsCancellationRequested&&session!=sender.Session&&session!=world.Owner&&!session.Snapshot.Active) { }
            }
            token.ThrowIfCancellationRequested();
            var owner=reservations.Single(r=>r.Session==world.Owner);
            var state=owner.Snapshot.Get<LocalPartyDungeonWorldState>()??LocalPartyDungeonWorldState.Empty;
            var roster=owner.Snapshot.Get<LocalPartyWorldState>()?.For(sender);
            var previous=state.Cohorts.GetValueOrDefault(captured.Generation);
            if(Superseded(previous))return new(true,"RoomRequestSuperseded",null,null,[]);
            if(release is not null&&(previous!=release||previous.Run.Phase!=LocalDungeonPhase.Loading
                ||previous.Loaded.Count!=previous.Roster.Members.Length))return new(true,"LoadReplay",null,roster,[]);
            if(previous is not null&&LocalOperationHopeAdmission.IsOrdinaryPartyRun(previous.Run)
                &&(!SameRoster(previous.Roster,roster)||previous.Roster.Members.Any(m=>reservations.All(r=>r.Session!=m.Identity.Session))))
                return Rejected(roster,"A departing member is being removed from the current run");
            if(!SameRoster(captured,roster)||previous is not null&&!SameRoster(previous.Roster,roster))
                return previous is null?Rejected(roster,"Party generation or membership changed before reservation")
                    :(await AbortReservedAsync(previous,owner,state,reservations,"CohortChanged",token)) with
                        {Accepted=false,Reason="The frozen dungeon cohort changed"};
            if(roster!.Members.Any(m=>reservations.All(r=>r.Session!=m.Identity.Session)))
                return previous is null?Rejected(roster,"A frozen party member disconnected before reservation")
                    :(await AbortReservedAsync(previous,owner,state,reservations,"PeerDisconnected",token)) with
                        {Accepted=false,Reason="A frozen party member disconnected before reservation"};
            var participants=roster.Members.Select(m=>new Participant(m,reservations.Single(r=>r.Session==m.Identity.Session))).ToArray();
            var leader=participants.Single(p=>p.Member.Identity.Session.Id==roster.Leader);
            if(command is LocalWeiyangDungeonCommand or LocalDungeonSelectCommand or LocalDungeonEnterCommand&&roster.Leader!=sender.Session.Id)
                return Rejected(roster,"Only the current leader controls shared selection and map transitions");
            // 110CN 客户端仅由当前 P2P Host(队长)发送 C45 切房，且队长倒地时不切换 P2P Host：
            // 只要队内仍有至少 1 名存活成员，允许队长(即使倒地)或队长倒地时的存活队友发起切房。
            if(command is LocalDungeonMoveCommand)
            {
                bool anyLiving=participants.Any(p=>p.Run.Death is null&&p.Account?.Selected?.Gameplay.Progression.Hp>0);
                var senderParticipant=participants.Single(p=>p.Member.Identity==sender);
                bool authorizedSender=roster.Leader==sender.Session.Id
                    ||(leader.Run.Death is not null&&senderParticipant.Run.Death is null);
                if(!anyLiving||!authorizedSender)
                    return Rejected(roster,"A living member controls the room transition while the leader is down");
            }
            bool trainingTarget=command is LocalDungeonSelectCommand {Client110Native:true,Target:LocalTrainingRoomRules.Dungeon};
            bool practice=previous?.FollowTrainingLeader==true||previous is null&&trainingTarget
                &&roster.Settings is {SemiRaidType:0,EvildomChallenge:false}&&leader.Member.Identity.RaidChannel==0;
            if(practice)
            {
                if(command is LocalWeiyangDungeonCommand||command is LocalDungeonSelectCommand&&!trainingTarget
                    ||command is LocalDungeonEnterCommand and not {Dungeon:LocalTrainingRoomRules.Dungeon,Difficulty:0,ChallengeStage:0,HellMode:0})
                    return Rejected(roster,"The shared training selector is restricted to the practice room");
                // The inviter must still be at Poongjin when C16 commits. Once admitted, a
                // departure may promote a follower who is still bound to their own town.
                if((previous is null||previous.Run.Phase==LocalDungeonPhase.Selecting)
                    &&(leader.Account?.Selected is not {Town:39,Area:0}||towns.DungeonGate(39,0)!=LocalTrainingRoomRules.Gate))
                    return Rejected(roster,"The training party leader must be at Poongjin's entrance");
            }
            bool weiyangRun=command is LocalWeiyangDungeonCommand||previous?.Run.WeiyangEntry is not null;
            foreach(var participant in participants)
            {
                var identity=participant.Member.Identity;var account=participant.Account;
                if(!identity.IsCurrent(false)||account?.Selected is not {} character)
                    return Rejected(roster,"Every frozen member must retain its qualified ordinary entrance");
                if(practice
                    ?account.Phase!=LocalEntryPhase.TownReady||identity.Channel!=leader.Member.Identity.Channel
                        ||identity.RaidChannel!=0||participant.Snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Town,PendingPlacement:false}
                    :!SameEntrance(leader,participant,character,weiyangRun))
                    return Rejected(roster,$"MemberNotAtEntrance:{participant.Member.Slot}:{character.Name}");
                if(participant.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
                    ||participant.Snapshot.Get<LocalFateState>()?.Current(account)==true
                    ||participant.Snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account))
                    return Rejected(roster,$"MemberBusy:{participant.Member.Slot}:{character.Name}");
                try {await entryStore.ValidateLocalCharacterAsync(account,token);}
                catch(LocalEntryLeaseException)
                {
                    identity.Session.Cancel();
                    if(identity.Session==sender.Session)throw;
                    await participant.Reservation.DisposeAsync();reservations.Remove(participant.Reservation);
                    if(LocalOperationHopeAdmission.IsOrdinaryPartyRun(previous?.Run))return Rejected(roster,"A departing member is being removed from the current run");
                    return previous is null?Rejected(roster,"Another member's durable lease was replaced")
                        :(await AbortReservedAsync(previous,owner,state,reservations,"PeerLeaseLost",token)) with
                            {Accepted=false,Reason="Another member's durable lease was replaced"};
                }
                if(previous is not null&&!SameProjection(previous.Run,participant.Run,account))
                    return Rejected(roster,"A member projection no longer matches the canonical shared run");
            }
            if(trainingTarget&&previous?.Run is {Phase:LocalDungeonPhase.Loading,Gate:LocalTrainingRoomRules.Gate,
                RequestedDungeon:LocalTrainingRoomRules.Dungeon} loading&&loading.RunId!=Guid.Empty
                &&LocalTrainingRoomRules.PartyPractice(loading.Definition))
                return Replay(sender,participants,roster,LocalDungeonStatus.SelectorAcknowledged);
            if(release is null&&previous?.Run.Phase==LocalDungeonPhase.Loading&&Expired(previous))
                return (await AbortReservedAsync(previous,owner,state,reservations,"LoadingExpired",token)) with
                    {Accepted=false,Reason="The shared loading deadline expired"};
            if(command is LocalWeiyangDungeonCommand compass)
                return await EnterWeiyangReservedAsync(sender,compass,participants,reservations,owner,state,roster,previous,token);
            if(previous is not null&&(previous.Run.GuildParty is not null||LocalOperationHopeAdmission.IsSharedCombatRun(previous.Run))&&(GuildEvent(command)||command is LocalDungeonLoadedCommand or LocalDungeonMoveCommand))
                return await ExecuteGuildEventReservedAsync(sender,command,participants,reservations,owner,state,previous,token);
            if(GuildEvent(command))return Rejected(roster,"Only an admitted guild party can execute this shared event");

            if(command is LocalDungeonSceneControlCommand control)
            {
                if(previous?.Run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                    ||previous.Run.Scene is null||control.State>1||control.Kind is not (0 or 1 or 3))
                    return Rejected(roster,"No qualified shared scene-control state");
                return new(true,"SceneControl",null,roster,participants.Select(p=>new LocalPartyDungeonMemberProjection(p.Member.Identity,
                    new LocalDungeonOutcome(LocalDungeonStatus.SceneControl,p.Account!,p.Run)
                        {SceneControlState=control.State,SceneControlKind=control.Kind})).ToImmutableArray());
            }
            if(command is LocalDungeonLoadedCommand)
            {
                if(previous is null||previous.Run.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready))
                    return Rejected(roster,"No shared room is awaiting loading");
                if(previous.Run.Phase==LocalDungeonPhase.Ready||previous.Loaded.Contains(sender.Session.Id))
                    return Replay(sender,participants,roster,LocalDungeonStatus.LoadReplay);
                var loaded=previous.Loaded.Add(sender.Session.Id);
                if(loaded.Count<participants.Length)
                {
                    var pending=previous with {Loaded=loaded};
                    Publish(reservations,owner,state with {Cohorts=state.Cohorts.SetItem(roster.Generation,pending)},[],null,token);
                    return Replay(sender,participants,roster,LocalDungeonStatus.LoadReplay,"LoadingPending");
                }
            }
            bool gaeBolgFloorMove = command is LocalDungeonEnterCommand { DirectMoveReplaceActive: true }
                && previous?.Run.Gate == 355;
            if(command is LocalDungeonEnterCommand enter)
            {
                if(previous is null||!enter.NormalOptions||enter.TrainingOptions)
                    return Rejected(roster,"Shared entry requires the common ordinary selector");
                if(previous.Run.Phase==LocalDungeonPhase.Loading)
                {
                    if(LocalOperationHopeAdmission.IsPartyRun(previous.Run)&&participants.Any(p=>p.Account!.Selected!.Gameplay.OperationHopeEntries?.LastRun!=previous.Run.RunId))
                        return Rejected(roster,"Operation Hope replay lost a member admission");
                    if(LocalOperationHopeAdmission.IsWisdomPartyRun(previous.Run))
                    {
                        try
                        {
                            foreach(var member in participants)
                                LocalWisdomRules.RequireEntry(await assetsStore.ReadAssetsAsync(member.Account!,token),member.Run);
                        }
                        catch(Exception error) when(error is InvalidDataException or JsonException){return Rejected(roster,error.Message);}
                    }
                    if(previous.Run.GuildParty is {} guildSource&&guildStore is not null&&guildCatalog is {SupportsConquest:true})
                    {
                        try
                        {
                            foreach(var member in participants)
                            {
                                var guild=await guildStore.ReadGuildDungeonAsync(member.Account!,token);
                                LocalGuildGrowthRules.RequireMember(member.Account!,guild.Guild,guild.Progress);
                                if(guild.Guild.Id!=guildSource.GuildId||LocalGuildDungeonProgressRules.ReadEntry(member.Account!,await assetsStore.ReadAssetsAsync(member.Account!,token),member.Run,guildCatalog.Resources).Request!=enter)
                                    return Rejected(roster,"Guild entry replay lost its full admitted request or membership");
                            }
                        }
                        catch(InvalidDataException error){return Rejected(roster,error.Message);}
                    }
                    return previous.Run.RequestedDungeon==enter.Dungeon
                        &&(previous.Run.Definition?.Difficulty==enter.Difficulty||previous.Run.NextTaskOriginalDifficulty==enter.Difficulty)
                        &&previous.Run.Definition?.ChallengeStage==enter.ChallengeStage
                        &&MatchesHarlemHellReplay(previous.Run.Definition,enter.HellMode)
                        ?Replay(sender,participants,roster,LocalDungeonStatus.EntryReplay)
                        :Rejected(roster,"Conflicting entry during the current shared run");
                }
                if(gaeBolgFloorMove)
                {
                    if(!ReferenceEquals(enter.ExpectedPriorRun,leader.Run)
                        ||LocalGaeBolgFloorTransition.NextDungeon(previous.Run)!=enter.Dungeon
                        ||previous.Loaded.Count!=participants.Length)
                        return Rejected(roster,"The cleared shared elevator no longer leads to this destination");
                }
                if((!gaeBolgFloorMove&&previous.Run.Phase!=LocalDungeonPhase.Selecting)||participants.Any(p=>!PeerReady(p.Member.Identity)))
                    return Rejected(roster,"All frozen members need their current authenticated P2P registration");
            }
            if(command is LocalDungeonMoveCommand repeated&&previous?.Run is {Phase:LocalDungeonPhase.Loading,Room:{} loadingRoom}
                &&!repeated.Layer&&repeated.X==loadingRoom.X&&repeated.Y==loadingRoom.Y)
                return Replay(sender,participants,roster,LocalDungeonStatus.RoomReplay);
            if(command is LocalDungeonMoveCommand move&&(previous?.Run.Phase!=LocalDungeonPhase.Ready||move.Layer
                ||previous.Loaded.Count!=participants.Length))
                return Rejected(roster,"Shared movement requires all members loaded in the ordinary room");
            if(command is LocalDungeonSelectCommand&&previous?.Run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                return Rejected(roster,"A shared run is already active");
            if(command is LocalDungeonSelectCommand&&previous is null&&participants.Any(p=>!LocalPartyAuthority.Ready(p.Snapshot)))
                return Rejected(roster,"Shared selection requires every current member ready in town");

            if(participants.Any(p=>p.Snapshot.Get<LocalDungeonActorSpace>() is {} space
                &&(space.Owner!=p.Member.Identity.Session.Id||space.NextActor is <402 or >ushort.MaxValue)))
                return Rejected(roster,"A member's connection actor allocator is invalid");
            var fixedIdentity=command is LocalDungeonEnterCommand?new LocalDungeonPlanningIdentity(Guid.NewGuid(),
                seedSource?.Invoke()??BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)),participants.Max(p=>p.Snapshot.Get<LocalDungeonActorSpace>()?.NextActor??402),Stopwatch.GetTimestamp()):null;
            if(fixedIdentity is not null&&previous?.Run.Gate==LocalGuildDungeonRules.Gate)
                fixedIdentity=fixedIdentity with{GuildMonsterLevel=leader.Account!.Selected!.Level};
            if(fixedIdentity is not null&&(previous?.Run.Gate==LocalOperationHopeAdmission.Gate
                ||command is LocalDungeonEnterCommand weekly&&LocalStormWrathWeeklyRules.Supports(weekly.Dungeon)))
                fixedIdentity=fixedIdentity with {AdmissionTime=_clock.GetUtcNow()};
            if(fixedIdentity is not null&&command is LocalDungeonEnterCommand storm&&previous?.Run.Gate==LocalStormLaneRules.Gate
                &&LocalStormLaneRules.Supported(storm.Dungeon))
            {
                var recent=new HashSet<uint>();
                foreach(var participant in participants)
                {
                    LocalAssetsSnapshot assets;
                    try {assets=await assetsStore.ReadAssetsAsync(participant.Account!,token);}
                    catch(LocalEntryLeaseException)
                    {
                        var identity=participant.Member.Identity;identity.Session.Cancel();
                        if(identity.Session==sender.Session)throw;
                        await participant.Reservation.DisposeAsync();reservations.Remove(participant.Reservation);
                        return previous is null?Rejected(roster,"Another member's durable lease changed during planning")
                            :(await AbortReservedAsync(previous,owner,state,reservations,"PeerLeaseLost",token)) with
                                {Accepted=false,Reason="Another member's durable lease changed during planning"};
                    }
                    try {recent.UnionWith(LocalStormLaneRules.Recent(assets));}
                    catch(Exception error) when(error is InvalidDataException or JsonException){return Rejected(roster,error.Message);}
                }
                try {fixedIdentity=fixedIdentity with {StormLaneRoute=LocalStormLaneRules.ChooseExcluding(previous.Run.Permissions,recent,fixedIdentity.Seed)};}
                catch(Exception error) when(error is InvalidDataException or JsonException){return Rejected(roster,error.Message);}
            }
            var plans=new List<Planned>();
            // The service graph is created before resource warmup. Resolve one
            // prepared policy for this command's whole cohort at planning time.
            var preparedLuck=luckProvider is null?luck:luckProvider();
            foreach(var participant in participants)
            {
                var capture=new LocalPartyDungeonPlanningStore(assetsStore,guildStore);
                var executor=new LocalDungeonExecutor(entryStore,towns,catalog,new FoundationExecutor(),capture,quests,
                    // Shared combat/quest clear is outside this entry boundary.
                    // Empty rooms must not run the solo automatic reward path.
                    clientDelegatedCombat:previous?.Run.Gate==LocalOperationHopeAdmission.Gate&&guildEventPlannerFactory is not null,
                    luck:preparedLuck,planningIdentity:fixedIdentity,
                    guildStore:guildStore is null?null:capture,guildCatalog:guildCatalog,client110Fame:client110Fame,contentPhase:contentPhase)
                    {FollowTrainingLeader=practice&&participant!=leader};
                CommandEffect effect;
                var participantCommand=gaeBolgFloorMove&&command is LocalDungeonEnterCommand direct
                    ?direct with {ExpectedPriorRun=participant.Run}
                    :command is LocalDungeonMoveCommand deadMove&&participant.Run.Death is not null
                        ?deadMove with {PartyFollower=true}
                        :command;
                try {effect=await executor.ExecuteAsync(participantCommand,new(participant.Member.Identity.Session.Id,participant.Snapshot),token);}
                catch(LocalEntryLeaseException)
                {
                    var identity=participant.Member.Identity;identity.Session.Cancel();
                    if(identity.Session==sender.Session)throw;
                    await participant.Reservation.DisposeAsync();reservations.Remove(participant.Reservation);
                    return previous is null?Rejected(roster,"Another member's durable lease changed during planning")
                        :(await AbortReservedAsync(previous,owner,state,reservations,"PeerLeaseLost",token)) with
                            {Accepted=false,Reason="Another member's durable lease changed during planning"};
                }
                using var prepared=effect.Prepared;
                var outcome=(prepared?.Success??effect).Outcome as LocalDungeonOutcome
                    ??throw new InvalidDataException("Shared dungeon planner omitted its outcome");
                if(outcome.Result==LocalDungeonStatus.Rejected)return Rejected(roster,outcome.Reason??"A member failed shared admission",participant.Member.Identity,outcome);
                plans.Add(new(participant,outcome,capture.Plan){Admission=capture.Admission});
            }
            if(command is LocalDungeonEnterCommand inheritedEnter&&inheritedEnter.Difficulty==0
                &&plans.Any(p=>p.Outcome.Run.NextTaskOriginalDifficulty==0))
            {
                byte minPartyDifficulty=plans.Min(p=>p.Outcome.Run.Definition?.Difficulty??(byte)0);
                if(plans.Any(p=>(p.Outcome.Run.Definition?.Difficulty??(byte)0)!=minPartyDifficulty))
                {
                    plans.Clear();
                    var alignedEnter=inheritedEnter with {Difficulty=minPartyDifficulty};
                    var alignedIdentity=fixedIdentity! with {PartyDifficultyResolved=true};
                    foreach(var participant in participants)
                    {
                        var capture=new LocalPartyDungeonPlanningStore(assetsStore,guildStore);
                        var executor=new LocalDungeonExecutor(entryStore,towns,catalog,new FoundationExecutor(),capture,quests,
                            clientDelegatedCombat:previous?.Run.Gate==LocalOperationHopeAdmission.Gate&&guildEventPlannerFactory is not null,
                            luck:preparedLuck,planningIdentity:alignedIdentity,
                            guildStore:guildStore is null?null:capture,guildCatalog:guildCatalog,client110Fame:client110Fame,contentPhase:contentPhase);
                        CommandEffect effect;
                        try {effect=await executor.ExecuteAsync(alignedEnter,new(participant.Member.Identity.Session.Id,participant.Snapshot),token);}
                        catch(LocalEntryLeaseException)
                        {
                            var identity=participant.Member.Identity;identity.Session.Cancel();
                            if(identity.Session==sender.Session)throw;
                            await participant.Reservation.DisposeAsync();reservations.Remove(participant.Reservation);
                            return previous is null?Rejected(roster,"Another member's durable lease changed during planning")
                                :(await AbortReservedAsync(previous,owner,state,reservations,"PeerLeaseLost",token)) with
                                    {Accepted=false,Reason="Another member's durable lease changed during planning"};
                        }
                        using var prepared=effect.Prepared;
                        var outcome=(prepared?.Success??effect).Outcome as LocalDungeonOutcome
                            ??throw new InvalidDataException("Shared dungeon planner omitted its outcome");
                        if(outcome.Result==LocalDungeonStatus.Rejected)return Rejected(roster,outcome.Reason??"A member failed shared admission",participant.Member.Identity,outcome);
                        if(minPartyDifficulty>0)outcome=outcome with {Run=outcome.Run with {NextTaskOriginalDifficulty=0}};
                        plans.Add(new(participant,outcome,capture.Plan){Admission=capture.Admission});
                    }
                }
            }
            var canonical=plans.Single(p=>p.Participant.Member.Identity.Session.Id==roster.Leader).Outcome.Run;
            if(command is LocalDungeonSelectCommand selection)
            {
                var intersection=plans.Select(p=>p.Outcome.Run.Permissions).Aggregate((a,b)=>a.Intersect(b).Order().ToImmutableArray());
                intersection=intersection.Where(id=>(!practice||id==LocalTrainingRoomRules.Dungeon)
                    &&participants.All(p=>Preview(canonical.Gate,id,p.Account!.Selected!,participants.Length))).ToImmutableArray();
                if(intersection.IsEmpty||selection.Target!=0&&!intersection.Contains(selection.Target))
                    return Rejected(roster,"No shared ordinary dungeon permission remains for every member");
                canonical=canonical with {Permissions=intersection,SharedPartyGeneration=roster.Generation,PartyMemberCount=checked((byte)participants.Length)};
                foreach(var plan in plans)plan.Outcome=plan.Outcome with {Run=Project(canonical,plan.Participant.Account!),Apply=true};
            }
            else
            {
                bool wisdom=LocalWisdomRules.SupportedGate(canonical.Gate)&&canonical.Definition?.Id==LocalWisdomRules.Dungeon;
                if(practice&&!LocalTrainingRoomRules.PartyPractice(canonical.Definition)
                    ||!Supported(canonical.Definition,participants.Length)
                    ||plans.Any(p=>wisdom?!SameWisdomAdmission(canonical,p.Outcome.Run):!SameWorld(canonical,p.Outcome.Run)))
                    return Rejected(roster,"Members selected different resource scenes or a restricted solo/special dungeon");
                canonical=canonical with {SharedPartyGeneration=roster.Generation,PartyMemberCount=checked((byte)participants.Length)};
                if(wisdom||canonical.Gate is LocalOperationHopeAdmission.Gate or LocalStormLaneRules.Gate
                    ||guildEventPlannerFactory is not null&&(canonical.Gate!=LocalGuildDungeonRules.Gate||guildCatalog is {SupportsConquest:false,SupportsFreeEntry:true})
                        &&LocalOperationHopeAdmission.OrdinaryPartyDefinition(canonical.Definition!,participants.Length))
                    canonical=canonical with {PartyCombatMembers=participants.Select(p=>p.Member.Identity.Character).ToImmutableArray(),
                        PartyCombatSlots=participants.Select(p=>p.Member.Slot).ToImmutableArray()};
                if(canonical.Gate==LocalGuildDungeonRules.Gate)
                {
                    uint guildId=leader.Account!.Selected!.Gameplay.Guild?.Id??0;
                    if(guildId==0||participants.Any(p=>p.Account!.Selected!.Gameplay.Guild?.Id!=guildId))return Rejected(roster,"Guild party members must retain the same real guild");
                    canonical=canonical with {GuildParty=new(roster.Generation,canonical.RunId,guildId,canonical.Definition!.Id,canonical.Definition.ResourceHash,
                        canonical.Definition.BasisLevel,participants.Select(p=>p.Member.Identity.Character).ToImmutableArray())};
                }
                // SameProjection has already checked each member against this owner.
                // A scene change must never revive a committed kill or borrow one from a previous run.
                if(previous is not null && canonical.RunId!=Guid.Empty && previous.Run.RunId==canonical.RunId
                    && !previous.Run.DeadActors.IsSubsetOf(canonical.DeadActors))
                    return Rejected(roster,"Shared room transition lost a committed death");
                var sharedAdmission=canonical;
                foreach(var plan in plans)
                {
                    var projection=Project(sharedAdmission,plan.Outcome.Account,plan.Participant.Run);
                    if(wisdom)projection=projection with {Definition=plan.Outcome.Run.Definition};
                    if(command is LocalDungeonEnterCommand&&LocalOperationHopeAdmission.IsSharedCombatRun(projection)
                        &&LocalNativeSpecialObjectDrops.Enabled(projection.Definition))
                        projection=LocalNativeSpecialObjectDrops.SealRoom(projection,projection.Room??projection.Definition!.Start,
                            projection.CharacterId,specialMaterialItems);
                    plan.Outcome=plan.Outcome with {Run=projection,Apply=true};
                    if(plan.Participant.Member.Identity.Session.Id==roster.Leader
                        &&LocalNativeSpecialObjectDrops.Enabled(projection.Definition)&&command is LocalDungeonEnterCommand)canonical=projection;
                }
            }
            var next=new LocalPartyDungeonCohort(roster,canonical,
                command is LocalDungeonLoadedCommand?participants.Select(p=>p.Member.Identity.Session.Id).ToImmutableHashSet():ImmutableHashSet<Guid>.Empty,
                command is LocalDungeonEnterCommand or LocalDungeonMoveCommand?checked((previous?.RoomGeneration??0)+1):previous?.RoomGeneration??0,
                command is LocalDungeonEnterCommand or LocalDungeonMoveCommand?_clock.GetTimestamp():previous?.LoadingStarted??0)
                {FollowTrainingLeader=practice};
            IPreparedLocalPartyDungeonWrite? preparedWrite;
            try {preparedWrite=await PrepareAsync(plans,command,roster,token);}
            catch(LocalEntryLeaseException)
            {
                foreach(var participant in participants)
                {
                    try {await entryStore.ValidateLocalCharacterAsync(participant.Account!,token);}
                    catch(LocalEntryLeaseException)
                    {
                        var identity=participant.Member.Identity;identity.Session.Cancel();
                        if(identity.Session==sender.Session)throw;
                        await participant.Reservation.DisposeAsync();reservations.Remove(participant.Reservation);
                    }
                }
                return previous is null?Rejected(roster,"A durable party lease changed while preparing the transaction")
                    :(await AbortReservedAsync(previous,owner,state,reservations,"PeerLeaseLost",token)) with
                        {Accepted=false,Reason="A durable party lease changed while preparing the transaction"};
            }
            catch(LocalEntryPersistenceException)
            {return Rejected(roster,"Preparing the complete party transaction was rolled back");}
            using var write=preparedWrite;
            if(command is LocalDungeonEnterCommand&&participants.Any(p=>!PeerReady(p.Member.Identity)))
                return Rejected(roster,"A member P2P registration changed during entry planning");
            var newState=state with {Cohorts=state.Cohorts.SetItem(roster.Generation,next)};
            bool committed=Publish(reservations,owner,newState,plans.Select(p=>new LocalPartyDungeonMemberProjection(p.Participant.Member.Identity,p.Outcome)).ToImmutableArray(),write,token);
            if(!committed)return Rejected(roster,"The complete party transaction was rolled back");
            return new(true,command switch {LocalDungeonLoadedCommand=>"Loaded",LocalDungeonEnterCommand=>"EntryStarted",
                LocalDungeonMoveCommand=>"RoomStarted",_=>"SelectorOpened"},null,roster,
                plans.Select(p=>new LocalPartyDungeonMemberProjection(p.Participant.Member.Identity,p.Outcome)).ToImmutableArray(),command is LocalDungeonLoadedCommand);
        }
        finally {foreach(var reservation in reservations)await reservation.DisposeAsync();}
    }

    public async Task<LocalPartyDungeonResult> LeaveOrdinaryAsync(LocalPartyIdentity actor,byte? kickSlot,CancellationToken token,
        LocalPartyDungeonCohort? observed=null)
    {
        var captured=For(actor);
        if(captured is null||!LocalOperationHopeAdmission.IsOrdinaryPartyRun(captured.Run))
            return Rejected(captured?.Roster,"No ordinary party dungeon is active");
        if(observed is not null&&(observed.Roster.Generation!=captured.Roster.Generation||observed.Run.RunId!=captured.Run.RunId
            ||kickSlot is not null&&observed.Roster.Leader!=actor.Session.Id))
            return Rejected(captured.Roster,"The original dungeon or kick authority changed");
        var target=kickSlot is {} slot?captured.Roster.Members.FirstOrDefault(m=>m.Slot==slot)?.Identity:actor;
        // Revalidate the original member objects again after the owner reservations.
        // Unrelated departures preserve those objects, but a same-slot rejoin does not.
        bool Member(LocalPartyDungeonCohort cohort,LocalPartyIdentity identity)
            =>observed is null?cohort.Roster.Members.Any(m=>m.Identity==identity)
                :observed.Roster.Members.FirstOrDefault(m=>m.Identity==identity) is {} prior
                    &&cohort.Roster.Members.Any(m=>ReferenceEquals(m,prior));
        bool Authorized(LocalPartyDungeonCohort cohort)=>actor.IsCurrent(false)&&Member(cohort,actor)
            &&target is not null&&Member(cohort,target)&&(kickSlot is null||cohort.Roster.Leader==actor.Session.Id&&target!=actor);
        if(target is null||!Authorized(captured))return Rejected(captured.Roster,"Kicking requires the current leader and an occupied teammate slot");
        var result=await AbortAsync(c=>c.Roster.Generation==captured.Roster.Generation&&c.Run.RunId==captured.Run.RunId
            &&Authorized(c),"MemberDeparted",token,departing:target.Session.Id);
        return result.Status=="CloseReplay"?Rejected(captured.Roster,"The dungeon membership changed"):result;
    }

    public Task<LocalPartyDungeonResult> CloseAsync(Guid sessionId,CancellationToken token=default)
        =>AbortAsync(c=>c.Roster.Members.Any(m=>m.Identity.Session.Id==sessionId),"Closed",token,departing:sessionId);
    public Task<LocalPartyDungeonResult> ExpireAsync(Guid runId,long roomGeneration,CancellationToken token=default)
        =>AbortAsync(c=>c.Run.RunId==runId&&c.RoomGeneration==roomGeneration&&c.Run.Phase==LocalDungeonPhase.Loading&&Expired(c),"LoadingExpired",token);

    public async Task<LocalPartyDungeonResult> RejoinOrdinaryAsync(
        LocalPartyIdentity rejoining,
        ushort partyId,
        Guid expectedGeneration,
        byte preferredSlot,
        Guid expectedRunId,
        Guid originalFactOwner,
        long originalFactEpoch,
        ImmutableDictionary<uint,LocalDungeonGroundDrop> originalGroundDrops,
        int originalNextGroundSlot,
        ImmutableHashSet<(byte X,byte Y)> originalPlannedMaterialRooms,
        CancellationToken token=default)
    {
        var captured=(world.Owner.Snapshot.Get<LocalPartyDungeonWorldState>()??LocalPartyDungeonWorldState.Empty)
            .Cohorts.GetValueOrDefault(expectedGeneration);
        if(captured is null||captured.Run.RunId!=expectedRunId
            ||!LocalOperationHopeAdmission.IsOrdinaryPartyRun(captured.Run)
            ||captured.Run.Phase!=LocalDungeonPhase.Ready||captured.Run.DungeonCleared||captured.PendingGuildEvent is not null)
            return Rejected(captured?.Roster,"Target shared dungeon run is no longer open for rejoin");

        var reservations=new List<SessionReservation>();
        try
        {
            foreach(var session in captured.Roster.Members.Select(m=>m.Identity.Session)
                .Append(rejoining.Session).Append(world.Owner).Distinct().OrderBy(s=>s.Id))
            {
                if(!session.Snapshot.Active)
                    return Rejected(captured.Roster,"A participant disconnected during rejoin reservation");
                reservations.Add(await session.ReserveAsync(token));
            }
            var owner=reservations.Single(r=>r.Session==world.Owner);
            var state=owner.Snapshot.Get<LocalPartyDungeonWorldState>()??LocalPartyDungeonWorldState.Empty;
            var topology=owner.Snapshot.Get<LocalPartyWorldState>();
            var current=state.Cohorts.GetValueOrDefault(expectedGeneration);
            if(topology is null||current is null||!SameRoster(current.Roster,captured.Roster)
                ||current.Run.RunId!=expectedRunId||current.Run.Phase!=LocalDungeonPhase.Ready
                ||current.Run.DungeonCleared||current.PendingGuildEvent is not null
                ||!LocalOperationHopeAdmission.IsOrdinaryPartyRun(current.Run))
                return Rejected(current?.Roster,"Shared dungeon state changed before rejoin");

            if(!rejoining.IsCurrent(false)||!PeerReady(rejoining))
                return Rejected(current.Roster,"Rejoining player P2P endpoint is not ready");

            var rejoinReservation=reservations.Single(r=>r.Session==rejoining.Session);
            var rejoinAccount=rejoinReservation.Snapshot.Get<LocalAccountSnapshot>();
            var rejoinExistingRun=rejoinReservation.Snapshot.Get<LocalDungeonState>();
            if(rejoinAccount?.Selected is not {} rejoinChar||rejoinChar.Id!=rejoining.Character
                ||(rejoinExistingRun is not null&&rejoinExistingRun.Phase!=LocalDungeonPhase.Idle))
                return Rejected(current.Roster,"Rejoining character is not idle in town");

            await entryStore.ValidateLocalCharacterAsync(rejoinAccount,token);
            var rejoinAssets=rejoinReservation.Snapshot.Get<LocalAssetsSnapshot>();
            if(rejoinAssets is null||!rejoinAssets.Current(rejoinAccount))
                rejoinAssets=await assetsStore.ReadAssetsAsync(rejoinAccount,token);
            var expectedMemberRun=Project(current.Run,rejoinAccount) with
            {
                ReceiptOwner=originalFactOwner==Guid.Empty?rejoinAccount.OwnerGuid:originalFactOwner,
                ReceiptEpoch=originalFactEpoch==0?rejoinAccount.Epoch:originalFactEpoch
            };
            if(!current.Run.DeadActors.IsEmpty&&current.Run.Definition is {} def)
            {
                foreach(var combatRoom in LocalDungeonStoryLayers.CombatRooms(def))
                {
                    int actorOffset=LocalDungeonNavigation.ActorBase(expectedMemberRun with {Room=combatRoom});
                    for(int mi=0;mi<combatRoom.Monsters.Length;mi++)
                    {
                        ushort deadActor=checked((ushort)(actorOffset+mi));
                        if(current.Run.DeadActors.Contains(deadActor)
                            &&!rejoinAssets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(expectedMemberRun,combatRoom,deadActor)))
                            return Rejected(current.Roster,"Party progressed combat while member was offline");
                    }
                }
            }

            var partyChange=world.AddDungeonMember(topology,rejoining,partyId,expectedGeneration,preferredSlot);
            if(!partyChange.Accepted||partyChange.Roster is not {} afterRoster||partyChange.Publication is not {} nextTopology)
                return Rejected(current.Roster,partyChange.Reason??"Party topology rejected rejoin");

            var characters=afterRoster.Members.Select(m=>m.Identity.Character).ToImmutableArray();
            var slots=afterRoster.Members.Select(m=>m.Slot).ToImmutableArray();
            byte memberCount=Math.Max(current.Run.PartyMemberCount,checked((byte)afterRoster.Members.Length));
            LocalDungeonState WithUpdatedRoster(LocalDungeonState run)=>run with
            {
                PartyMemberCount=memberCount,
                PartyCombatMembers=characters,
                PartyCombatSlots=slots
            };

            var projections=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>(afterRoster.Members.Length);
            LocalDungeonState? canonical=null;
            foreach(var member in current.Roster.Members)
            {
                var snap=reservations.Single(r=>r.Session==member.Identity.Session).Snapshot;
                var run=snap.Get<LocalDungeonState>();
                var acc=snap.Get<LocalAccountSnapshot>();
                if(run is null||acc is null||!SameProjection(current.Run,run,acc))
                    return Rejected(current.Roster,"An active teammate projection diverged during rejoin");
                run=WithUpdatedRoster(run);
                if(member.Identity.Session.Id==afterRoster.Leader)
                    canonical=run with {Death=null,DeathCycle=0,LastRevived=false};
                projections.Add(new(member.Identity,new LocalPartyDungeonPublication([run])));
            }
            canonical??=WithUpdatedRoster(current.Run) with {Death=null,DeathCycle=0,LastRevived=false};

            var rejoinedRun=Project(canonical,rejoinAccount) with
            {
                ReceiptOwner=originalFactOwner==Guid.Empty?rejoinAccount.OwnerGuid:originalFactOwner,
                ReceiptEpoch=originalFactEpoch==0?rejoinAccount.Epoch:originalFactEpoch,
                GroundDrops=originalGroundDrops??ImmutableDictionary<uint,LocalDungeonGroundDrop>.Empty,
                NextGroundSlot=originalNextGroundSlot,
                LostLandBoxesPlanned=originalPlannedMaterialRooms,
                Death=null,
                DeathCycle=0,
                LastRevived=false
            };
            // Rejoin must keep the member's slot allocator and frozen room history.
            // Only seal the current room if they had not yet reached it.
            if(LocalNativeSpecialObjectDrops.Enabled(rejoinedRun.Definition))
            {
                try
                {
                    if(rejoinedRun.NextGroundSlot is <1 or >ushort.MaxValue
                        ||rejoinedRun.GroundDrops.Values.Select(d=>d.SceneSlot).Distinct().Count()!=rejoinedRun.GroundDrops.Count
                        ||rejoinedRun.GroundDrops.Values.Any(d=>d.SceneSlot==0||d.SceneSlot>=rejoinedRun.NextGroundSlot))
                        return Rejected(current.Roster,"Rejoin personal ground identities are inconsistent");
                    foreach(var drop in rejoinedRun.GroundDrops.Values.Where(LocalNativeSpecialObjectDrops.IsDrop))
                    {
                        var source=rejoinedRun.Definition!.Rooms.Prepend(rejoinedRun.Definition.Start)
                            .FirstOrDefault(r=>r.X==drop.RoomX&&r.Y==drop.RoomY);
                        if(source is null)return Rejected(current.Roster,"Rejoin material source is absent");
                        LocalNativeSpecialObjectDrops.ValidatePublished(rejoinedRun,source,drop);
                    }
                    if(rejoinedRun.Room is {} room)
                        rejoinedRun=LocalNativeSpecialObjectDrops.SealRoom(rejoinedRun,room,rejoinedRun.CharacterId,specialMaterialItems);
                }
                catch(InvalidDataException){return Rejected(current.Roster,"Rejoin personal material reward does not match its frozen source");}
            }
            projections.Add(new(rejoining,new LocalDungeonOutcome(LocalDungeonStatus.EntryResumed,rejoinAccount,rejoinedRun,Apply:true){Assets=rejoinAssets}));

            var nextCohort=current with
            {
                Roster=afterRoster,
                Run=canonical,
                Loaded=current.Loaded.Add(rejoining.Session.Id)
            };
            if(!Publish(reservations,owner,state with {Cohorts=state.Cohorts.SetItem(afterRoster.Generation,nextCohort)},
                projections.ToImmutable(),null,token,nextTopology))
                return Rejected(current.Roster,"Dungeon party rejoin transaction could not be published");

            return new(true,"MemberRejoined",null,afterRoster,projections.ToImmutable())
            {
                PartyChange=partyChange
            };
        }
        finally
        {
            foreach(var reservation in reservations)
                await reservation.DisposeAsync();
        }
    }

    private static bool HasWeiyangResult(SessionSnapshot? snapshot,Guid runId)
        =>snapshot?.Get<LocalDungeonState>() is {} run&&run.RunId==runId&&snapshot.Get<LocalAccountSnapshot>() is {} account
            &&snapshot.Get<LocalDungeonSettlementState>() is {ResultSent:true} clear&&clear.Current(account,run);

    private async Task<LocalPartyDungeonResult> AbortAsync(Func<LocalPartyDungeonCohort,bool> matches,string status,CancellationToken token,Guid? departing=null,SessionCommand? returnRequest=null)
    {
        var captured=(world.Owner.Snapshot.Get<LocalPartyDungeonWorldState>()??LocalPartyDungeonWorldState.Empty).Cohorts.Values.FirstOrDefault(matches);
        if(captured is null)return new(true,"CloseReplay",null,null,[]);
        // Concurrent quits can shrink the roster while this operation waits for its fixed-order reservations.
        // Bind retries to this exact run so they can never close a later admission.
        bool SameRun(LocalPartyDungeonCohort cohort)=>cohort.Roster.Generation==captured.Roster.Generation
            &&cohort.Run.RunId==captured.Run.RunId&&matches(cohort);
        while(true)
        {
            var candidate=(world.Owner.Snapshot.Get<LocalPartyDungeonWorldState>()??LocalPartyDungeonWorldState.Empty)
                .Cohorts.Values.FirstOrDefault(SameRun);
            if(candidate is null)return new(true,"CloseReplay",null,captured.Roster,[]);
            try
            {
                var result=await TryCloseAsync(candidate,SameRun,status,token,departing,returnRequest);
                if(result is not null)return result;
            }
            catch(OperationCanceledException) when(!token.IsCancellationRequested&&world.Owner.Snapshot.Active
                &&candidate.Roster.Members.Any(m=>!m.Identity.Session.Snapshot.Active)) { }
        }
    }

    private async Task<LocalPartyDungeonResult?> TryCloseAsync(LocalPartyDungeonCohort captured,Func<LocalPartyDungeonCohort,bool> matches,
        string status,CancellationToken token,Guid? departing,SessionCommand? returnRequest)
    {
        var reservations=new List<SessionReservation>();
        try
        {
            foreach(var session in captured.Roster.Members.Select(m=>m.Identity.Session).Where(s=>s.Snapshot.Active).Append(world.Owner).OrderBy(s=>s.Id))
            {
                try {reservations.Add(await session.ReserveAsync(token));}
                catch(OperationCanceledException) when(!token.IsCancellationRequested&&session!=world.Owner&&!session.Snapshot.Active) { }
            }
            var owner=reservations.Single(r=>r.Session==world.Owner);
            var state=owner.Snapshot.Get<LocalPartyDungeonWorldState>()??LocalPartyDungeonWorldState.Empty;
            var current=state.Cohorts.GetValueOrDefault(captured.Roster.Generation);
            if(current is null||!matches(current))return new(true,"CloseReplay",null,captured.Roster,[]);
            if(!SameRoster(current.Roster,captured.Roster))return null;
            bool playerReturn=returnRequest is not null;
            bool selectorCancel=returnRequest is LocalDungeonSelectionReturnCommand;
            bool advancedSemiRaidReturn=playerReturn&&IsClient110AdvancedSemiRaidDungeon(current.Run.Definition?.Id??0u);
            bool gaeBolgVictoryReturn=playerReturn&&current.Run is {Gate:355,Definition.Id:100003325u,DungeonCleared:true};
            if(returnRequest is LocalPartyMovieReturnCommand movie &&
                (movie.RunId==Guid.Empty || movie.RunId!=current.Run.RunId || movie.DungeonId!=current.Run.Definition?.Id
                 || movie.DungeonId!=400001561u && !gaeBolgVictoryReturn))
                return Rejected(current.Roster,"The movie transition no longer belongs to this stage") with {Status="MovieReturnDenied"};
            if(playerReturn&&returnRequest is not LocalPartyMovieReturnCommand&&!gaeBolgVictoryReturn&&departing is {} requester
                &&reservations.FirstOrDefault(r=>r.Session.Id==requester)?.Snapshot.Get<LocalDungeonState>() is {Death:not null} dead
                &&dead.RunId==current.Run.RunId)
                return Rejected(current.Roster,"A defeated member remains with the active party until its revival windows expire") with {Status="AwaitingPartyRevival"};
            if(playerReturn&&(selectorCancel||current.Run.Phase==LocalDungeonPhase.Selecting)
                &&(current.Run.Phase!=LocalDungeonPhase.Selecting||current.Roster.Leader!=departing))
                return Rejected(current.Roster,"Only the current leader can cancel an open shared selector") with {Status="SelectorCancelDenied"};
            if(status=="LoadingExpired"&&LocalOperationHopeAdmission.IsOrdinaryPartyRun(current.Run)
                &&current.Loaded.Count>0&&current.Loaded.Count<current.Roster.Members.Length)
            {
                var partial=await DepartOrdinaryAsync(current,m=>!current.Loaded.Contains(m.Identity.Session.Id),owner,state,reservations,token,"LoadingSlowMemberEvicted");
                if(partial is not null)
                {
                    foreach(var reservation in reservations)await reservation.DisposeAsync();
                    reservations.Clear();
                    if(partial.Barrier is {} barrier)
                    {
                        var leader=barrier.Roster.Members.Single(m=>m.Identity.Session.Id==barrier.Roster.Leader);
                        var loaded=await ExecuteCoreAsync(leader.Identity,new LocalDungeonLoadedCommand(),token,barrier);
                        partial=partial with {Members=partial.Members.AddRange(loaded.Members)};
                    }
                    return partial;
                }
            }
            if(!advancedSemiRaidReturn&&departing is {} id&&LocalOperationHopeAdmission.IsOrdinaryPartyRun(current.Run)
                &&(!playerReturn||current.Roster.Members.Length>1))
            {
                var result=await DepartOrdinaryAsync(current,m=>m.Identity.Session.Id==id,owner,state,reservations,token);
                if(result is not null)
                {
                    foreach(var reservation in reservations)await reservation.DisposeAsync();
                    reservations.Clear();
                    if(result.Barrier is {} barrier)
                    {
                        var leader=barrier.Roster.Members.Single(m=>m.Identity.Session.Id==barrier.Roster.Leader);
                        var loaded=await ExecuteCoreAsync(leader.Identity,new LocalDungeonLoadedCommand(),token,barrier);
                        result=result with {Members=result.Members.AddRange(loaded.Members)};
                    }
                    return result;
                }
            }
            // A personal departure has already returned above. Everything left here closes the entire run.
            // Check the current leader under the same reservations that will commit the shared return.
            if(returnRequest is LocalDungeonReturnCommand {Expired:false} retreat && (retreat.Client110Native||advancedSemiRaidReturn)
                && !current.Run.DungeonCleared && current.Roster.Members.Length>1 && current.Roster.Leader!=departing)
                return Rejected(current.Roster,"Only the current leader can retreat the whole party") with {Status="ExitDenied"};
            if(playerReturn&&current.Run.DungeonCleared&&LocalOperationHopeAdmission.IsWeiyangPartyRun(current.Run)
                &&current.Roster.Members.Any(m=>!HasWeiyangResult(reservations.FirstOrDefault(r=>r.Session==m.Identity.Session)?.Snapshot,current.Run.RunId)))
                return Rejected(current.Roster,"等待全体队员完成未央结算后再返回城镇。");
            return await AbortReservedAsync(current,owner,state,reservations,status,token);
        }
        finally {foreach(var reservation in reservations)await reservation.DisposeAsync();}
    }

    private async Task<LocalPartyDungeonResult?> DepartOrdinaryAsync(LocalPartyDungeonCohort current,Func<LocalPartyMember,bool> isDeparting,SessionReservation owner,
        LocalPartyDungeonWorldState state,List<SessionReservation> reservations,CancellationToken token,string status="MemberDeparted")
    {
        var topology=owner.Snapshot.Get<LocalPartyWorldState>();
        var before=topology?.Parties.GetValueOrDefault(current.Roster.Id);
        if(topology is null||before?.Generation!=current.Roster.Generation)return null;
        // A town prune may already have removed a disconnected member. No newcomer can inherit an admitted slot.
        var absent=current.Roster.Members.Where(m=>isDeparting(m)
            ||!before.Members.Contains(m)||!m.Identity.IsCurrent(false)
            ||reservations.All(r=>r.Session!=m.Identity.Session)).ToImmutableArray();
        var surviving=current.Roster.Members.Except(absent).ToImmutableArray();
        if(before.Members.Except(current.Roster.Members).Any())return null;
        var events=ImmutableArray.CreateBuilder<LocalPartyDelta>();
        foreach(var member in absent)
        {
            var change=world.RemoveDungeonMember(topology,member.Identity.Session.Id);
            topology=change.Publication!;
            events.AddRange(change.Events);
        }
        var projections=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>();
        projections.AddRange(await ReturnMembersAsync(current,absent,reservations,token));
        if(surviving.IsEmpty)
        {
            if(!Publish(reservations,owner,state with {Cohorts=state.Cohorts.Remove(current.Roster.Generation)},projections.ToImmutable(),null,token,topology))
                return Rejected(current.Roster,"Party departure could not be published");
            return new(true,status,null,current.Roster,projections.ToImmutable())
                {PartyChange=new(true,status,Events:events.ToImmutable())};
        }
        var roster=topology.Parties[current.Roster.Id];
        if(!roster.Members.SequenceEqual(surviving))return null;
        var characters=surviving.Select(m=>m.Identity.Character).ToImmutableArray();
        var slots=surviving.Select(m=>m.Slot).ToImmutableArray();
        LocalDungeonState Remaining(LocalDungeonState run)=>run with {PartyCombatMembers=characters,PartyCombatSlots=slots};
        LocalDungeonState? canonical=null;
        foreach(var member in surviving)
        {
            var snapshot=reservations.Single(r=>r.Session==member.Identity.Session).Snapshot;
            var run=snapshot.Get<LocalDungeonState>();
            var account=snapshot.Get<LocalAccountSnapshot>();
            if(run is null||account is null||!SameProjection(current.Run,run,account))return null;
            run=Remaining(run);
            if(member.Identity.Session.Id==roster.Leader)canonical=run with {Death=null,DeathCycle=0,LastRevived=false};
            projections.Add(new(member.Identity,new LocalPartyDungeonPublication([run])));
        }
        // A rolled but uncommitted clear retains the exact survivor rewards and original request.
        // Only the departed recipients and the combat roster in their peers' projections change.
        var pending=current.PendingGuildEvent;
        if(pending is not null)
        {
            var writes=pending.Plan.Members.Where(m=>characters.Contains(m.Character.Id)).Select(m=>m with
                {BeforeRun=Remaining(m.BeforeRun),NextRun=Remaining(m.NextRun)}).ToImmutableArray();
            var results=pending.Projections.Where(p=>characters.Contains(p.Identity.Character)).Select(p=>
            {
                var outcome=(LocalDungeonSettlementOutcome)p.Outcome;
                return p with {Outcome=outcome with {Run=Remaining(outcome.Run)}};
            }).ToImmutableArray();
            pending=new(pending.Plan with {Roster=roster,Members=writes},results);
        }
        var cohort=current with {Roster=roster,Run=canonical!,PendingGuildEvent=pending,
            Loaded=current.Loaded.Intersect(surviving.Select(m=>m.Identity.Session.Id))};
        if(!Publish(reservations,owner,state with {Cohorts=state.Cohorts.SetItem(roster.Generation,cohort)},projections.ToImmutable(),null,token,topology))
            return Rejected(current.Roster,"Party departure could not be published");
        return new(true,status,null,roster,projections.ToImmutable())
        {
            PartyChange=new(true,status,Roster:roster,Events:events.ToImmutable()),
            Barrier=cohort.Run.Phase==LocalDungeonPhase.Loading&&cohort.Loaded.Count==surviving.Length?cohort:null
        };
    }

    private async Task<LocalPartyDungeonResult> AbortReservedAsync(LocalPartyDungeonCohort current,SessionReservation owner,
        LocalPartyDungeonWorldState state,List<SessionReservation> reservations,string status,CancellationToken token)
    {
        var projections=await ReturnMembersAsync(current,current.Roster.Members,reservations,token);
        Publish(reservations,owner,state with {Cohorts=state.Cohorts.Remove(current.Roster.Generation)},projections,null,token);
        return new(true,status,null,current.Roster,projections);
    }

    private async Task<ImmutableArray<LocalPartyDungeonMemberProjection>> ReturnMembersAsync(LocalPartyDungeonCohort current,
        IEnumerable<LocalPartyMember> members,List<SessionReservation> reservations,CancellationToken token)
    {
        var projections=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberProjection>();
        foreach(var member in members)
        {
            var reservation=reservations.FirstOrDefault(r=>r.Session==member.Identity.Session);
            if(reservation is null||!member.Identity.IsCurrent(false))continue;
            var account=reservation.Snapshot.Get<LocalAccountSnapshot>()!;var run=reservation.Snapshot.Get<LocalDungeonState>();
            if(run?.SharedPartyGeneration!=current.Roster.Generation||run.RunId!=current.Run.RunId)continue;
            var assets=reservation.Snapshot.Get<LocalAssetsSnapshot>();
            var beforeAssets=assets;
            try
            {
                await entryStore.ValidateLocalCharacterAsync(account,token);
                if(assets is null||!assets.Current(account))assets=await assetsStore.ReadAssetsAsync(account,token);
            }
            catch(LocalEntryLeaseException)
            {
                member.Identity.Session.Cancel();await reservation.DisposeAsync();reservations.Remove(reservation);continue;
            }
            var recovery=new LocalTownRecovery(account.OwnerGuid,account.Epoch,account.Selected!.Id,
                current.Run.RunId==Guid.Empty?Guid.NewGuid():current.Run.RunId){SelectorOnly=current.Run.Phase==LocalDungeonPhase.Selecting,
                    WeiyangChannel=LocalWeiyangEntryScene.ChannelEntrance(run.WeiyangEntry?.ChannelEntrance)};
            projections.Add(new(member.Identity,new LocalRevivalOutcome(LocalRevivalStatus.Returned,account,assets,LocalDungeonState.Empty,true)
                {BeforeAssets=beforeAssets,Recovery=recovery,CancelledSelector=current.Run.Phase==LocalDungeonPhase.Selecting,
                    Channel=recovery.WeiyangChannel&&reservation.Snapshot.Get<LocalChannelState>() is {} lobby?lobby with {PendingPlacement=true}:null}));
        }
        return projections.ToImmutable();
    }

    private async ValueTask<IPreparedLocalPartyDungeonWrite?> PrepareAsync(List<Planned> plans,SessionCommand command,LocalPartyRoster roster,CancellationToken token)
    {
        if(plans.All(p=>p.Commit is null))return null;
        foreach(var plan in plans)
            if(plan.Commit is null)
            {
                var account=plan.Participant.Account!;
                var before=await assetsStore.ReadAssetsAsync(account,token);
                plan.Commit=new(account,before,account.Selected!,before);
            }
        var write=plans.Any(p=>p.Admission is not null)
            ?await (guildPartyStore??throw new InvalidDataException("Guild party transaction owner is unavailable")).PrepareGuildPartyDungeonAsync(new(roster,command,
                plans.Select(p=>new LocalGuildPartyDungeonMemberCommit(p.Commit!.Expected,p.Commit.Before,p.Commit.Character,p.Commit.Assets,p.Participant.Run,p.Outcome.Run)
                    {Admission=p.Admission is {} admission?admission with{Run=p.Outcome.Run}:null}).ToImmutableArray()){Resources=guildCatalog!.Resources},token)
            :plans.All(p=>LocalOperationHopeAdmission.IsPartyRun(p.Outcome.Run)||LocalOperationHopeAdmission.IsWisdomPartyRun(p.Outcome.Run))?await partyStore.PrepareSharedPartyGameplayAsync(roster,command,
                plans.Select(p=>new LocalGuildPartyDungeonMemberCommit(p.Commit!.Expected,p.Commit.Before,p.Commit.Character,p.Commit.Assets,p.Participant.Run,p.Outcome.Run)).ToImmutableArray(),token)
            :command is LocalDungeonEnterCommand entering?await partyStore.PreparePartyDungeonEntryAsync(roster,entering,
                plans.Select(p=>new LocalGuildPartyDungeonMemberCommit(p.Commit!.Expected,p.Commit.Before,p.Commit.Character,p.Commit.Assets,p.Participant.Run,p.Outcome.Run)).ToImmutableArray(),token)
            :await partyStore.PreparePartyDungeonAsync(plans.Select(p=>p.Commit!).ToImmutableArray(),token);
        try
        {
            var proposed=write.ProposedMembers;
            if(proposed.Length!=plans.Count)throw new InvalidDataException("Shared store omitted a frozen participant");
            for(int i=0;i<plans.Count;i++)
            {
                var plan=plans[i];var request=plan.Commit!;var result=proposed[i];
                var adapter=new ProposedWrite(result);
                LocalPreparedGameplayProof.Validate(adapter,request.Expected,request.Before,request.Character,request.Assets);
                plan.Outcome=plan.Outcome with {Account=result.Account,Assets=result.Assets};
            }
            return write;
        }
        catch {write.Dispose();throw;}
    }

    private static bool Publish(List<SessionReservation> reservations,SessionReservation owner,LocalPartyDungeonWorldState state,
        ImmutableArray<LocalPartyDungeonMemberProjection> members,IPreparedLocalPartyDungeonWrite? write,CancellationToken token,LocalPartyWorldState? topology=null)
    {
        var effects=reservations.Select(r=>r==owner?new CommandEffect("LocalPartyDungeon",new LocalPartyDungeonPublication(topology is null?[state]:[state,topology]))
            :new CommandEffect("LocalPartyDungeon",members.FirstOrDefault(m=>m.Identity.Session==r.Session)?.Outcome)).ToArray();
        return SessionCoordination.TryCommit(reservations,effects,()=>
        {
            try {write?.Commit();return true;}
            catch(LocalEntryPersistenceException){return false;}
        },token) is not null;
    }
    private bool Expired(LocalPartyDungeonCohort cohort)=>_clock.GetElapsedTime(cohort.LoadingStarted,_clock.GetTimestamp())>=LoadingTimeout;
    private bool PeerReady(LocalPartyIdentity identity)=>(peerReady??LocalPartyPeerState.Ready)(identity);
    private bool Preview(int gate,uint dungeon,LocalCharacter character,int members)
    {
        if(LocalWisdomRules.SupportedGate(gate)&&dungeon==LocalWisdomRules.Dungeon)
        {
            if(guildEventPlannerFactory is null)return false;
            try{return Supported(catalog.GetPartyWisdomForCharacter(gate,character,0,0),members);}
            catch(InvalidDataException){return false;}
        }
        // C15 has no difficulty or challenge stage. Keep a row when at least
        // one native C16 option can still admit the whole ordinary party.
        for(byte difficulty=0;difficulty<=4;difficulty++)
            for(ushort stage=0;stage<=(difficulty==4?5:0);stage++)
                try
                {
                    if(Supported(catalog.GetForCharacter(gate,dungeon,character,0,[],difficulty,0,stage),members))return true;
                }
                catch(InvalidDataException) { }
        return false;
    }
    public static bool IsClient110AdvancedSemiRaidDungeon(uint dungeonId)=>dungeonId is
        400001561u or 400001392u // 机械七战神实验室 P1/P2
        or 100002627u            // 毁坏的寂静城
        or 100003315u            // 贵族机要：暮色
        or 100003312u            // 白云溪谷
        or 100003318u            // 索利达里斯
        or 100003392u or 100003393u // 未知之森
        or 100003321u or 100003322u or 100003323u or 100003324u or 100003325u or 100003420u; // 代号：盖波加

    private static bool Supported(LocalDungeonDefinition? definition,int count)=>definition is not null
        &&definition.MaximumPartyMembers>=count&&(definition.UsesOrdinaryRewards||definition.IsTrainingRoom
            ||definition is {Id:8523,OperationHope:not null,OperationHopeQuota:not null}
            ||definition is {Id:LocalWisdomRules.Dungeon,WisdomReward:not null})&&definition.QuestConnections.IsEmpty
        &&definition.Tournament is null&&definition.RubyFloor is null&&definition.RubyResources is null&&!definition.Abaddon
        &&definition.Watcher is null&&definition.WatcherReward is null&&!definition.TowerOfGrief
        &&(definition.Id==LocalWisdomRules.Dungeon?definition is {HellDungeon:true,WisdomReward:not null,Difficulty:0 or 1,ChallengeStage:0,
            DisableClearReward:true,EntryTicketCount:>0}
            :definition.HellDungeon?LocalOperationHopeAdmission.OrdinaryPartyDefinition(definition,count)
            :definition.WisdomReward is null);
    private static bool SameWisdomAdmission(LocalDungeonState canonical,LocalDungeonState member)
    {
        if(canonical.Definition?.WisdomReward is not {} common||member.Definition?.WisdomReward is not {} personal
            ||common.Pool!=personal.Pool||common.Policy!=personal.Policy||common.Hash!=personal.Hash)return false;
        // Only the individual reward roll may differ. Keep the complete resource,
        // phase actors, coordinates, difficulty and entry-only fatigue identical.
        return SameWorld(canonical,member with {Definition=member.Definition with {WisdomReward=common}});
    }
    private static bool SameRoster(LocalPartyRoster expected,LocalPartyRoster? actual)=>actual is not null
        &&expected.Id==actual.Id&&expected.Generation==actual.Generation&&expected.Version==actual.Version
        &&expected.Leader==actual.Leader&&expected.Members.SequenceEqual(actual.Members);
    private static LocalDungeonState Project(LocalDungeonState canonical,LocalAccountSnapshot account,LocalDungeonState? personal=null)=>canonical with
        {Owner=account.OwnerGuid,Epoch=account.Epoch,CharacterId=account.Selected!.Id,RewardLevel=account.Selected.Level,
            ReceiptOwner=personal is {ReceiptOwner:var ro}&&ro!=Guid.Empty&&personal.RunId==canonical.RunId?ro:Guid.Empty,
            ReceiptEpoch=personal is {ReceiptEpoch:var re}&&re!=0&&personal.RunId==canonical.RunId?re:0};
    private static bool SameProjection(LocalDungeonState canonical,LocalDungeonState projected,LocalAccountSnapshot account)
        =>projected.Current(account)&&(canonical.GuildParty is not null||LocalOperationHopeAdmission.IsSharedCombatRun(canonical)?SameGuildWorld(canonical,projected):SameWorld(canonical,projected));
    private static bool SameWorld(LocalDungeonState a,LocalDungeonState b)
    {
        if (ReferenceEquals(a,b)) return true;
        // ValueTuple coordinates are fields, and a default JSON fingerprint
        // writes every coordinate as {}. Compare all such sets by value first.
        if (!a.Progress.SameFacts(b.Progress) || !a.Visited.SetEquals(b.Visited)
            || !a.InitializedRooms.SetEquals(b.InitializedRooms) || !a.InitializedLayers.SetEquals(b.InitializedLayers)
            || !a.DeadPassiveObjects.SetEquals(b.DeadPassiveObjects)) return false;
        var other = b with
        {
            Owner=a.Owner, Epoch=a.Epoch, ReceiptOwner=a.ReceiptOwner, ReceiptEpoch=a.ReceiptEpoch,
            CharacterId=a.CharacterId, RewardLevel=a.RewardLevel, Progress=a.Progress, Visited=a.Visited,
            InitializedRooms=a.InitializedRooms, InitializedLayers=a.InitializedLayers, DeadPassiveObjects=a.DeadPassiveObjects
        };
        // Shared snapshots normally reuse immutable definitions and collections.
        // Retain a full comparison for independently materialized admission plans.
        return a == other || JsonSerializer.SerializeToUtf8Bytes(a).AsSpan()
            .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(other));
    }
    private static bool MatchesHarlemHellReplay(LocalDungeonDefinition? definition,byte hellMode)
    {
        if(definition?.HarlemHell is not {IsCosmoDungeon:false} cfg)return true;
        byte expected=hellMode==0
            ?LocalHarlemHellRules.ModeNone
            :(hellMode>=2&&cfg.LegendHellRoom is not null?LocalHarlemHellRules.ModeCelestialRift:LocalHarlemHellRules.ModeOrdinaryHell);
        return definition.ActiveHarlemHellMode==expected;
    }
    private static LocalPartyDungeonResult Replay(LocalPartyIdentity sender,Participant[] participants,LocalPartyRoster roster,LocalDungeonStatus status,string? result=null)
    {
        var participant=participants.Single(p=>p.Member.Identity==sender);
        return new(true,result??status.ToString(),null,roster,[new(sender,new LocalDungeonOutcome(status,participant.Account!,participant.Run))]);
    }
    private static LocalPartyDungeonResult Rejected(LocalPartyRoster? roster,string reason,LocalPartyIdentity? identity=null,LocalDungeonOutcome? outcome=null)
        =>new(false,"Rejected",reason,roster,identity is not null&&outcome is not null?[new(identity,outcome)]:[]);
    private sealed record Participant(LocalPartyMember Member,SessionReservation Reservation)
    {
        public SessionSnapshot Snapshot=>Reservation.Snapshot;
        public LocalAccountSnapshot? Account=>Snapshot.Get<LocalAccountSnapshot>();
        public LocalDungeonState Run=>Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
    }
    private sealed class Planned(Participant participant,LocalDungeonOutcome outcome,LocalPartyDungeonMemberCommit? commit)
    {
        public Participant Participant {get;}=participant;
        public LocalDungeonOutcome Outcome {get;set;}=outcome;
        public LocalPartyDungeonMemberCommit? Commit {get;set;}=commit;
        public LocalGuildDungeonEntryPlan? Admission {get;init;}
    }
    private sealed class ProposedWrite(LocalPartyDungeonMemberResult result) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>result.Account;
        public LocalAssetsSnapshot ProposedAssets=>result.Assets;
        public LocalBattlePassGameplayProgress? BattlePassProgress=>result.BattlePassProgress;
        public void Commit()=>throw new InvalidOperationException("Only the complete party writer may commit");
        public void Dispose() { }
    }
}
