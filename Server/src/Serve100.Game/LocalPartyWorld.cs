using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>One in-memory party owner; player accounts and characters remain in their original sessions.</summary>
public sealed partial class LocalPartyWorld : IAsyncDisposable
{
    // The legion runtime owns the counters. Party projection only borrows a read-only view.
    public Func<LocalPartyIdentity, int, (ushort Entries, byte RewardMask)>? ReadLegionProgress { get; set; }
    private readonly GameSession _owner;
    // Shared dungeon admission reserves this exact existing topology owner.
    internal GameSession Owner=>_owner;
    private readonly TimeProvider _clock;
    private readonly object _weiyangFundingGate=new();
    private readonly Dictionary<Guid,Dictionary<Guid,int>> _weiyangFunding=[];
    public LocalPartyWorld(int maximumConnections=128,TimeProvider? timeProvider=null)
    {
        if(maximumConnections<1)throw new ArgumentOutOfRangeException(nameof(maximumConnections));
        _clock=timeProvider??TimeProvider.System;
        _owner=new GameSession(Math.Min(maximumConnections,1024),new Executor(maximumConnections,_clock));
    }

    public void SetWeiyangFunding(Guid partyGeneration,Guid sessionId,int price)
    {
        if(partyGeneration==Guid.Empty||sessionId==Guid.Empty||price<0)return;
        lock(_weiyangFundingGate)
        {
            if(!_weiyangFunding.TryGetValue(partyGeneration,out var map))
            {
                if(price==0)return;
                map=[];
                _weiyangFunding[partyGeneration]=map;
            }
            if(price==0)map.Remove(sessionId);
            else map[sessionId]=price;
            if(map.Count==0)_weiyangFunding.Remove(partyGeneration);
        }
    }

    public void ClearWeiyangFunding(Guid partyGeneration)
    {
        if(partyGeneration==Guid.Empty)return;
        lock(_weiyangFundingGate)_weiyangFunding.Remove(partyGeneration);
    }

    public IReadOnlyDictionary<Guid,int> SnapshotWeiyangFunding(Guid partyGeneration)
    {
        if(partyGeneration==Guid.Empty)return ImmutableDictionary<Guid,int>.Empty;
        lock(_weiyangFundingGate)
            return _weiyangFunding.TryGetValue(partyGeneration,out var map)
                ?new Dictionary<Guid,int>(map)
                :ImmutableDictionary<Guid,int>.Empty;
    }

    public LocalPartyRoster? For(LocalPartyIdentity identity)
    {
        var snapshot=_owner.Snapshot;
        return snapshot.Active&&identity.IsCurrent(false)?snapshot.Get<LocalPartyWorldState>()?.For(identity):null;
    }

    // TCP joins the retired owner before party cleanup. A disconnected member can
    // supply the previous slot for rejoining, but cannot authorize a party command.
    public LocalPartyRoster? ForDisconnectedSession(GameSession session,int channel)
    {
        var departed=session.Snapshot;
        if(departed.Active||!session.Completion.IsCompletedSuccessfully||session.UncertainCommit is not null)return null;
        var snapshot=_owner.Snapshot;
        if(!snapshot.Active)return null;
        return snapshot.Get<LocalPartyWorldState>()?.Parties.Values.FirstOrDefault(party=>
            party.Members.Any(member=>member.Identity.Session==session&&member.Identity.Channel==channel
                &&member.Identity.MatchesDisconnectedSelection(departed)));
    }

    public LocalPartyRoster? ForCharacter(uint characterId)
    {
        if(characterId is 0 or >ushort.MaxValue)return null;
        var snapshot=_owner.Snapshot;
        if(!snapshot.Active)return null;
        return snapshot.Get<LocalPartyWorldState>()?.Parties.Values.FirstOrDefault(party=>
            party.Members.Any(member=>member.Identity.Character==characterId&&member.Identity.IsCurrent(false)));
    }

    public bool ContainsGeneration(Guid generation)
    {
        var snapshot = _owner.Snapshot;
        return snapshot.Active && snapshot.Get<LocalPartyWorldState>()?.Parties.Values.Any(party => party.Generation == generation) == true;
    }

    public LocalPartyRoster? FindById(ushort partyId)
    {
        var snapshot=_owner.Snapshot;
        return snapshot.Active?snapshot.Get<LocalPartyWorldState>()?.Parties.GetValueOrDefault(partyId):null;
    }

    public bool RequiresSharedAdmission(Guid sessionId)
    {
        var snapshot=_owner.Snapshot;
        return snapshot.Active&&snapshot.Get<LocalPartyWorldState>()?.Parties.Values.Any(party=>party.Members.Length>1
            &&party.Members.Any(member=>member.Identity.Session.Id==sessionId&&member.Identity.IsCurrent(false)))==true;
    }

    /// <summary>A send guard for the exact invitation publication, without touching an owner queue.</summary>
    public bool Pending(LocalPartyInvitation invitation)
    {
        var snapshot=_owner.Snapshot;var state=snapshot.Get<LocalPartyWorldState>();
        return snapshot.Active&&state?.Invitations.TryGetValue(invitation.Invitee.Session.Id,out var current)==true
            &&ReferenceEquals(current,invitation)&&!Expired(invitation,_clock)
            &&invitation.Inviter.IsCurrent()&&invitation.Invitee.IsCurrent();
    }

    // N8 identifies a responder but has no invitation generation. A late rejection must
    // not clear a new invitation between these players or contradict a successful join.
    public bool CanSendDecline(LocalPartyInvitation declined)
    {
        var snapshot=_owner.Snapshot;
        var sender=declined.Inviter;var responder=declined.Invitee;
        if(!snapshot.Active||snapshot.Get<LocalPartyWorldState>() is not {} state
            ||!sender.IsCurrent(false)||!responder.IsCurrent(false))return false;
        bool PendingBetween(LocalPartyIdentity from,LocalPartyIdentity to)
            =>state.Invitations.TryGetValue(to.Session.Id,out var pending)
                &&pending.Inviter==from&&pending.Invitee==to&&!Expired(pending,_clock);
        return !PendingBetween(sender,responder)&&!PendingBetween(responder,sender)
            &&state.For(sender)?.Members.Any(member=>member.Identity==responder)!=true;
    }

    public Task<LocalPartyChange> SetAsync(LocalPartyIdentity identity,LocalPartyPreferences preferences,CancellationToken token=default)
        =>SubmitAsync(new Set(identity,preferences),token);
    public Task<LocalPartyChange> SetCurrentAsync(LocalPartyIdentity identity,LocalPartyPreferences preferences,
        LocalPartyRoster? observed,CancellationToken token=default)
        =>SubmitAsync(new Set(identity,preferences,true,observed),token);
    public Task<LocalPartyChange> InviteAsync(LocalPartyIdentity from,LocalPartyIdentity to,uint peer,CancellationToken token=default)
        =>SubmitAsync(new Invite(from,to,peer),token);
    public LocalPartyInviteSelection ObserveInvite(LocalPartyIdentity sender,LocalPartyIdentity target)
    {
        var state=_owner.Snapshot.Get<LocalPartyWorldState>();
        return new(sender,target,state?.For(sender),state?.For(target));
    }
    public Task<LocalPartyChange> InviteCurrentAsync(LocalPartyInviteSelection observed,uint peer,CancellationToken token=default)
        =>SubmitAsync(new Invite(observed.Sender,observed.Recipient,peer,observed),token);
    public Task<LocalPartyChange> WithdrawUndeliveredAsync(LocalPartyInvitation invitation)
        =>SubmitAsync(new WithdrawUndelivered(invitation),CancellationToken.None);
    public Task<LocalPartyChange> RollbackJoinAsync(LocalPartyChange joined)
        =>SubmitAsync(new RollbackJoin(joined.Admission),CancellationToken.None);
    public Task<LocalPartyChange> AnswerAsync(LocalPartyIdentity receiver,ushort inviter,bool accepted,CancellationToken token=default)
        =>SubmitAsync(new Answer(receiver,inviter,accepted),token);
    public LocalPartyInvitation? InvitationFor(GameSession receiver)
        =>_owner.Snapshot.Get<LocalPartyWorldState>()?.Invitations.GetValueOrDefault(receiver.Id);
    public Task<LocalPartyChange> AnswerPendingAsync(LocalPartyIdentity receiver,ushort inviter,bool accepted,
        LocalPartyInvitation? observed,CancellationToken token=default)
        =>SubmitAsync(new Answer(receiver,inviter,accepted,true,observed),token);
    public Task<LocalPartyChange> LeaveAsync(LocalPartyIdentity identity,CancellationToken token=default)
        =>SubmitAsync(new Leave(identity),token);
    public Task<LocalPartyChange> LeaveCurrentAsync(LocalPartyIdentity identity,LocalPartyRoster observed,CancellationToken token=default)
        =>SubmitAsync(new Leave(identity,observed??throw new ArgumentNullException(nameof(observed))),token);
    public Task<LocalPartyChange> KickAsync(LocalPartyIdentity leader,byte slot,CancellationToken token=default)
        =>SubmitAsync(new Kick(leader,slot),token);
    public Task<LocalPartyChange> KickCurrentAsync(LocalPartyIdentity leader,byte slot,LocalPartyRoster observed,CancellationToken token=default)
        =>SubmitAsync(new Kick(leader,slot,observed??throw new ArgumentNullException(nameof(observed))),token);
    public Task<LocalPartyChange> TransferLeaderAsync(LocalPartyIdentity leader,LocalPartyRoster roster,LocalPartyMember target,CancellationToken token=default)
        =>SubmitAsync(new TransferLeader(leader,roster,target),token);
    public Task<LocalPartyChange> RejoinAsync(LocalPartyIdentity identity,ushort partyId,Guid expectedGeneration,byte preferredSlot,CancellationToken token=default)
        =>SubmitAsync(new Rejoin(identity,partyId,expectedGeneration,preferredSlot),token);
    public Task<LocalPartyChange> PruneAsync(CancellationToken token=default)=>SubmitAsync(new Prune(),token);
    public Task<LocalPartyChange> CloseAsync(Guid sessionId,CancellationToken token=default)=>SubmitAsync(new Close(sessionId),token);
    public ValueTask DisposeAsync()=>_owner.DisposeAsync();

    private async Task<LocalPartyChange> SubmitAsync(SessionCommand command,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // The executor decides request cancellation. Keep waiting for its result so a
        // committed roster delta cannot be lost when the request is cancelled later.
        var change=(LocalPartyChange)(await _owner.SubmitAsync(new Requested(command,token),CancellationToken.None)).Outcome!;
        if(command is Leave or Kick or TransferLeader or Prune or Close or RollbackJoin)
            PruneWeiyangFunding();
        return change;
    }

    private void PruneWeiyangFunding()
    {
        var activeParties=_owner.Snapshot.Get<LocalPartyWorldState>()?.Parties.Values;
        lock(_weiyangFundingGate)
        {
            if(_weiyangFunding.Count==0)return;
            if(activeParties is null)
            {
                _weiyangFunding.Clear();
                return;
            }
            var live=activeParties.ToDictionary(p=>p.Generation,p=>p.Members.Select(m=>m.Identity.Session.Id).ToHashSet());
            foreach(var gen in _weiyangFunding.Keys.ToArray())
            {
                if(!live.TryGetValue(gen,out var members))
                {
                    _weiyangFunding.Remove(gen);
                    continue;
                }
                var map=_weiyangFunding[gen];
                foreach(var sessionId in map.Keys.ToArray())
                    if(!members.Contains(sessionId))map.Remove(sessionId);
                if(map.Count==0)_weiyangFunding.Remove(gen);
            }
        }
    }
    private static bool Expired(LocalPartyInvitation invitation,TimeProvider clock)
        =>clock.GetElapsedTime(invitation.CreatedTimestamp,clock.GetTimestamp())>=TimeSpan.FromSeconds(30);
    private sealed record Set(LocalPartyIdentity Identity,LocalPartyPreferences Preferences,bool Bound=false,LocalPartyRoster? Observed=null) : SessionCommand;
    private sealed record Invite(LocalPartyIdentity From,LocalPartyIdentity To,uint Peer,LocalPartyInviteSelection? Observed=null) : SessionCommand;
    private sealed record WithdrawUndelivered(LocalPartyInvitation Invitation) : SessionCommand;
    private sealed record RollbackJoin(LocalPartyDelta? Admission) : SessionCommand;
    private sealed record Answer(LocalPartyIdentity Receiver,ushort Inviter,bool Accepted,bool Bound=false,LocalPartyInvitation? Observed=null) : SessionCommand;
    private sealed record Leave(LocalPartyIdentity Identity,LocalPartyRoster? Observed=null) : SessionCommand;
    private sealed record Kick(LocalPartyIdentity Leader,byte Slot,LocalPartyRoster? Observed=null) : SessionCommand;
    private sealed record TransferLeader(LocalPartyIdentity Leader,LocalPartyRoster Roster,LocalPartyMember Target) : SessionCommand;
    private sealed record Rejoin(LocalPartyIdentity Identity,ushort PartyId,Guid ExpectedGeneration,byte PreferredSlot) : SessionCommand;
    private sealed record Prune : SessionCommand;
    private sealed record Close(Guid SessionId) : SessionCommand;
    private sealed record Requested(SessionCommand Command,CancellationToken RequestToken) : SessionCommand;

    private sealed class Executor(int maximumConnections,TimeProvider clock) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not Requested requested)throw new NotSupportedException("Party world command requires a request envelope");
            using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(token,requested.RequestToken);
            cancellation.Token.ThrowIfCancellationRequested();
            var previous=context.Snapshot.Get<LocalPartyWorldState>()??LocalPartyWorldState.Empty;
            var transition=new Transition(previous,maximumConnections,clock);
            transition.Prune();
            var result=requested.Command switch
            {
                Set set=>transition.Set(set.Identity,set.Preferences,set.Bound,set.Observed),
                Invite invite=>transition.Invite(invite.From,invite.To,invite.Peer,invite.Observed),
                WithdrawUndelivered missed=>transition.WithdrawUndelivered(missed.Invitation),
                RollbackJoin rollback=>transition.RollbackJoin(rollback.Admission),
                Answer answer=>transition.Answer(answer.Receiver,answer.Inviter,answer.Accepted,answer.Bound,answer.Observed),
                Leave leave=>transition.Leave(leave.Identity,leave.Observed),
                Kick kick=>transition.Kick(kick.Leader,kick.Slot,kick.Observed),
                TransferLeader transfer=>transition.TransferLeader(transfer.Leader,transfer.Roster,transfer.Target),
                Rejoin rejoin=>transition.Rejoin(rejoin.Identity,rejoin.PartyId,rejoin.ExpectedGeneration,rejoin.PreferredSlot,requireTownReady:true),
                Close close=>transition.Close(close.SessionId),
                Prune=>new LocalPartyChange(true,"Pruned"),
                _=>throw new NotSupportedException("Unknown party world command")
            };
            var effect=new CommandEffect("LocalPartyWorld",result with
            {
                Events=transition.Events.ToImmutable(),
                Publication=ReferenceEquals(previous,transition.State)?null:transition.State
            });
            // This is the request-cancellation cutoff. Later request cancellation
            // leaves publication and result delivery to the original owner lifetime.
            cancellation.Token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(effect);
        }
    }

    internal LocalPartyChange RemoveDungeonMember(LocalPartyWorldState topology,Guid sessionId)
    {
        var transition=new Transition(topology,int.MaxValue,_clock);
        var result=transition.Close(sessionId);
        return result with {Publication=transition.State,Events=transition.Events.ToImmutable()};
    }

    internal LocalPartyChange AddDungeonMember(LocalPartyWorldState topology,LocalPartyIdentity identity,ushort partyId,Guid expectedGeneration,byte preferredSlot)
    {
        var transition=new Transition(topology,int.MaxValue,_clock);
        var result=transition.Rejoin(identity,partyId,expectedGeneration,preferredSlot,requireTownReady:false);
        return result with {Publication=transition.State,Events=transition.Events.ToImmutable()};
    }

    private sealed class Transition(LocalPartyWorldState initial,int maximumConnections,TimeProvider clock)
    {
        public LocalPartyWorldState State {get;private set;}=initial;
        public ImmutableArray<LocalPartyDelta>.Builder Events {get;}=ImmutableArray.CreateBuilder<LocalPartyDelta>();
        private static LocalPartyChange Reject(string reason)=>new(false,"Rejected",reason);
        private static bool SamePlayer(LocalPartyIdentity a,LocalPartyIdentity b)
            =>a.Session.Id==b.Session.Id||a.Account==b.Account||a.Character==b.Character;

        public void Prune()
        {
            // A selector/loading/ready dungeon does not retire a selection's membership.
            foreach(var party in State.Parties.Values)
                Remove(party,m=>!m.Identity.IsCurrent(false));
            CleanInvitations();
        }

        public LocalPartyChange Set(LocalPartyIdentity identity,LocalPartyPreferences preferences,bool bound,LocalPartyRoster? observed)
        {
            if(!identity.IsCurrent())return Reject("Party settings require the current ready ordinary town selection");
            if(!preferences.MatchesScope(identity))return Reject("Unsupported party settings for the current channel scope");
            var before=State.For(identity);
            // An observed absence means create only. Never turn a stale edit into a new party or vice versa.
            if(bound&&!StillSelected(observed,before,identity))return Reject("The original party membership changed");
            if(before is null)
            {
                var created=Create(identity,preferences,[new(identity,0)]);
                return created is null?Reject("Party capacity or id space exhausted"):new(true,"Created",Roster:created);
            }
            if(before.Leader!=identity.Session.Id)return Reject("Only the current leader may change party settings");
            if(preferences.Capacity<before.Members.Length||before.Members.Any(m=>m.Slot>=preferences.Capacity))
                return Reject("Party capacity cannot exclude existing member slots");
            if(before.Settings.Same(preferences))return new(true,"Replay",Roster:before,Replayed:true);
            var after=before with {Settings=preferences,Version=checked(before.Version+1)};
            Publish(before,after);CleanInvitations();return new(true,"Updated",Roster:after);
        }

        public LocalPartyChange Invite(LocalPartyIdentity from,LocalPartyIdentity to,uint peer,LocalPartyInviteSelection? observed)
        {
            if(!from.IsCurrent()||!to.IsCurrent())return Reject("Invitation requires both current ready ordinary town selections");
            if(SamePlayer(from,to))return Reject("Cannot invite the same player");
            if(from.Channel!=to.Channel)return Reject("Party invitation cannot cross channels");
            var fromParty=State.For(from);var toParty=State.For(to);
            // The player clicked by an applicant can differ from the leader who receives the prompt.
            // Bind both memberships, while allowing settings changes and unrelated roster updates.
            if(observed is not null&&(!observed.Target.IsCurrent()
                ||!StillSelected(observed.SenderParty,fromParty,from)
                ||!StillSelected(observed.TargetParty,toParty,to)
                ||observed.Target!=to&&!StillSelected(observed.TargetParty,toParty,observed.Target)))
                return Reject("The original party membership changed");
            var invalid=CheckParticipants(from,to,fromParty,toParty);
            if(invalid is not null)return Reject(invalid);
            if(State.Invitations.TryGetValue(to.Session.Id,out var pending))
            {
                if(pending.Inviter==from&&pending.Invitee==to&&pending.Peer==peer)
                    return new(true,"Replay",Invitation:pending,Replayed:true);
                return Reject("The recipient already has a pending invitation");
            }
            if(State.Invitations.Count>=maximumConnections)return Reject("Pending invitation capacity reached");
            var invitation=new LocalPartyInvitation(from,to,peer,fromParty?.Id,fromParty?.Generation,fromParty?.Version,
                toParty?.Id,toParty?.Generation,toParty?.Version,clock.GetTimestamp());
            State=State with {Invitations=State.Invitations.Add(to.Session.Id,invitation)};
            return new(true,"Invited",Invitation:invitation);
        }

        public LocalPartyChange WithdrawUndelivered(LocalPartyInvitation invitation)
        {
            var key=invitation.Invitee.Session.Id;
            if(!ReferenceEquals(State.Invitations.GetValueOrDefault(key),invitation))
                return Reject("The invitation was already answered or replaced");
            State=State with {Invitations=State.Invitations.Remove(key)};
            return new(true,"Withdrawn");
        }

        public LocalPartyChange RollbackJoin(LocalPartyDelta? admission)
        {
            if(admission?.After is not {} joined||State.Parties.GetValueOrDefault(joined.Id) is not {} current
                ||current.Generation!=joined.Generation||current.Members.Any(member=>!member.Identity.IsCurrent()))
                return Reject("Party membership changed after the join");
            var original=admission.Before;
            if(original is null&&ReferenceEquals(current,joined))
                Remove(current,_=>true);
            else
            {
                // A settings change or a different member leaving preserves the entrant object.
                // A subsequent rejoin creates another object even when the identity and slot match.
                var entrant=joined.Members.Single(member=>original is null
                    ?member.Identity.Session.Id!=joined.Leader:!original.Members.Contains(member));
                if(current.Leader==entrant.Identity.Session.Id||!current.Members.Any(member=>ReferenceEquals(member,entrant)))
                    return Reject("Admission was superseded by a later membership or leadership change");
                Remove(current,member=>ReferenceEquals(member,entrant));
            }
            CleanInvitations();
            return new(true,"JoinRolledBack",Roster:State.Parties.GetValueOrDefault(joined.Id));
        }

        public LocalPartyChange Answer(LocalPartyIdentity receiver,ushort inviter,bool accepted,bool bound,LocalPartyInvitation? observed)
        {
            if(!State.Invitations.TryGetValue(receiver.Session.Id,out var invitation)
                ||invitation.Invitee!=receiver||invitation.Inviter.Character!=inviter)
            {
                // A repeated C11 from an existing ordinary party member only needs its own ACK.
                var current=State.For(receiver);
                if(accepted&&Ordinary(receiver)&&receiver.IsCurrent()&&current is not null
                    &&current.Members.Any(m=>m.Identity!=receiver&&m.Identity.Character==inviter&&m.Identity.IsCurrent()))
                    return new(true,"JoinReplay",Roster:current,Replayed:true);
                return Reject("No precisely matching pending invitation");
            }
            // An identical C10 can be issued again during the C11 lease checks.
            if(bound&&!ReferenceEquals(invitation,observed))return Reject("No precisely matching pending invitation");
            // A matched response is one-shot, including a later failed qualification check.
            State=State with {Invitations=State.Invitations.Remove(receiver.Session.Id)};
            var from=invitation.Inviter;var to=invitation.Invitee;
            if(!from.IsCurrent()||!to.IsCurrent()||from.Channel!=to.Channel||Expired(invitation,clock))
                return Reject("The pending invitation's identity or deadline expired");
            var fromParty=State.For(from);var toParty=State.For(to);
            if(!Binding(invitation,fromParty,toParty))return Reject("Party membership changed after the invitation");
            var invalid=CheckParticipants(from,to,fromParty,toParty);
            if(invalid is not null)return Reject(invalid);
            if(!accepted)return new(true,"Declined",Invitation:invitation);
            LocalPartyRoster? roster;
            if(fromParty is null&&toParty is null)
                roster=Create(from,LocalPartyPreferences.Default with {EvildomChallenge=from.EvildomChallenge},[new(from,0),new(to,1)]);
            else
            {
                var before=fromParty??toParty!;var entrant=fromParty is null?from:to;
                byte slot=Enumerable.Range(0,before.Settings.Capacity).Select(n=>(byte)n).First(n=>!before.Members.Any(m=>m.Slot==n));
                roster=before with {Version=checked(before.Version+1),Members=before.Members.Add(new(entrant,slot)).OrderBy(m=>m.Slot).ToImmutableArray()};
                Publish(before,roster);
            }
            if(roster is null)return Reject("Party capacity or id space exhausted");
            CleanInvitations();return new(true,"Joined",Roster:roster,Invitation:invitation){Admission=Events[^1]};
        }

        private static bool StillSelected(LocalPartyRoster? observed,LocalPartyRoster? current,LocalPartyIdentity identity)
            =>observed is null?current is null:current is not null&&observed.Leader==current.Leader
                &&SameMembership(observed,current,identity);

        // Settings changes preserve member instances. Leaving and rejoining the very same
        // slot creates a new instance even if every identity field is equal.
        private static bool SameMembership(LocalPartyRoster observed,LocalPartyRoster current,LocalPartyIdentity identity)
            =>observed.Generation==current.Generation
                &&observed.Members.FirstOrDefault(m=>m.Identity==identity) is {} original
                &&current.Members.Any(m=>ReferenceEquals(m,original));

        public LocalPartyChange Leave(LocalPartyIdentity identity,LocalPartyRoster? observed)
        {
            if(!identity.IsCurrent())return Reject("Leave requires the current ready ordinary town selection");
            var party=State.For(identity);
            if(party is null)return Reject("The current selection has no party");
            if(observed is not null&&!SameMembership(observed,party,identity))
                return Reject("The original party membership changed");
            Remove(party,m=>m.Identity==identity);CleanInvitations();
            return new(true,"Left",Roster:State.Parties.GetValueOrDefault(party.Id));
        }

        public LocalPartyChange Close(Guid sessionId)
        {
            foreach(var party in State.Parties.Values)Remove(party,m=>m.Identity.Session.Id==sessionId);
            var pending=State.Invitations.RemoveRange(State.Invitations.Where(p=>p.Value.Inviter.Session.Id==sessionId
                ||p.Value.Invitee.Session.Id==sessionId).Select(p=>p.Key));
            if(!ReferenceEquals(pending,State.Invitations))State=State with {Invitations=pending};
            CleanInvitations();return new(true,"Closed");
        }

        public LocalPartyChange TransferLeader(LocalPartyIdentity leader,LocalPartyRoster expected,LocalPartyMember target)
        {
            var party=State.For(leader);
            if(party is null||!ReferenceEquals(party,expected)||party.Leader!=leader.Session.Id||!leader.IsCurrent()
                ||target.Identity.Session.Id==party.Leader||!party.Members.Contains(target)||!target.Identity.IsCurrent())
                return Reject("Leadership transfer requires the current leader and another ready member of the same roster");
            var after=party with {Leader=target.Identity.Session.Id,Version=checked(party.Version+1)};
            Publish(party,after);
            CleanInvitations();
            return new(true,"LeaderTransferred",Roster:after);
        }

        public LocalPartyChange Kick(LocalPartyIdentity leader,byte slot,LocalPartyRoster? observed)
        {
            if(!leader.IsCurrent())return Reject("Kick requires the current ready ordinary town selection");
            var party=State.For(leader);
            if(party is null||party.Leader!=leader.Session.Id)return Reject("Only the current leader may kick a member");
            var target=party.Members.FirstOrDefault(m=>m.Slot==slot);
            if(target is null||target.Identity.Session.Id==party.Leader)return Reject("Kick requires an occupied nonleader slot");
            if(observed is not null&&(observed.Leader!=leader.Session.Id||!SameMembership(observed,party,leader)
                ||!ReferenceEquals(observed.Members.FirstOrDefault(m=>m.Slot==slot),target)))
                return Reject("The original party membership changed");
            Remove(party,m=>m.Slot==slot);CleanInvitations();
            return new(true,"Kicked",Roster:State.Parties[party.Id]);
        }

        public LocalPartyChange Rejoin(LocalPartyIdentity identity,ushort partyId,Guid expectedGeneration,byte preferredSlot,bool requireTownReady)
        {
            if(!(requireTownReady?identity.IsCurrent():identity.IsCurrent(false)))
                return Reject("Rejoin requires the current ready selection");
            if(State.For(identity) is not null)
                return Reject("Players already belong to parties");
            if(!State.Parties.TryGetValue(partyId,out var party)||party.Generation!=expectedGeneration||party.Members.IsEmpty)
                return Reject("Target party no longer exists");
            // A shared admission can complete while this town request waits in the owner queue.
            // Mid-run reentry is handled separately by the coordinator under its reservations.
            if(requireTownReady&&party.Members.Any(member=>!member.Identity.IsCurrent()))
                return Reject("The party is no longer ready for town rejoin");
            if(party.Members[0].Identity.Channel!=identity.Channel)
                return Reject("Party invitation cannot cross channels");
            if(!party.Settings.MatchesScope(identity))
                return Reject("A participant does not belong to the prepared party mode");
            if(party.Members.Length>=party.Settings.Capacity)
                return Reject("The party is full");
            if(party.Members.Any(m=>SamePlayer(m.Identity,identity)))
                return Reject("Cannot invite the same player");
            byte slot=preferredSlot<party.Settings.Capacity&&party.Members.All(m=>m.Slot!=preferredSlot)
                ?preferredSlot
                :Enumerable.Range(0,party.Settings.Capacity).Select(n=>(byte)n).First(n=>party.Members.All(m=>m.Slot!=n));
            var after=party with {Version=checked(party.Version+1),Members=party.Members.Add(new(identity,slot)).OrderBy(m=>m.Slot).ToImmutableArray()};
            Publish(party,after);
            CleanInvitations();
            return new(true,"Rejoined",Roster:after);
        }

        private static string? CheckParticipants(LocalPartyIdentity from,LocalPartyIdentity to,LocalPartyRoster? fromParty,LocalPartyRoster? toParty)
        {
            if(from.RaidChannel!=to.RaidChannel||from.SemiRaidType!=to.SemiRaidType||from.EvildomChallenge!=to.EvildomChallenge)
                return "Party invitation cannot cross gameplay scopes";
            if(fromParty is not null&&toParty is not null)return "Players already belong to parties";
            if(fromParty is not null&&fromParty.Leader!=from.Session.Id)return "Only the current leader may recruit members";
            if(toParty is not null&&toParty.Leader!=to.Session.Id)return "An application must target the current leader";
            var party=fromParty??toParty;
            if(party is null&&(from.RaidChannel is not (0 or 69)||from.SemiRaidType==5))return "Create the qualified raid mode before recruiting members";
            if(party is not null&&(!party.Settings.MatchesScope(from)||!party.Settings.MatchesScope(to)))
                return "A participant does not belong to the prepared party mode";
            return party is not null&&party.Members.Length>=party.Settings.Capacity?"The party is full":null;
        }

        private LocalPartyRoster? Create(LocalPartyIdentity leader,LocalPartyPreferences settings,ImmutableArray<LocalPartyMember> members)
        {
            if(State.Parties.Count>=maximumConnections||State.NextId>ushort.MaxValue)return null;
            var party=new LocalPartyRoster((ushort)State.NextId,Guid.NewGuid(),1,leader.Session.Id,settings,members);
            State=State with {NextId=State.NextId+1};Publish(null,party);CleanInvitations();return party;
        }

        private void Remove(LocalPartyRoster party,Func<LocalPartyMember,bool> remove)
        {
            var members=party.Members.Where(m=>!remove(m)).ToImmutableArray();
            if(members.Length==party.Members.Length)return;
            LocalPartyRoster? after=members.IsEmpty?null:party with
            {
                Members=members,Version=checked(party.Version+1),
                Leader=members.Any(m=>m.Identity.Session.Id==party.Leader)?party.Leader:members.MinBy(m=>m.Slot)!.Identity.Session.Id
            };
            // Invitations sent before the first teammate joined belong to this leadership tenure.
            // A later solo/recreated team must never inherit them.
            if(!members.Any(member=>member.Identity.Session.Id==party.Leader))
                State=State with {Invitations=State.Invitations.RemoveRange(State.Invitations.Where(pair=>
                    pair.Value.Inviter.Session.Id==party.Leader).Select(pair=>pair.Key))};
            Publish(party,after);
        }

        private void Publish(LocalPartyRoster? before,LocalPartyRoster? after)
        {
            State=State with {Parties=after is not null?State.Parties.SetItem(after.Id,after):State.Parties.Remove(before!.Id)};
            Events.Add(new(before,after));
        }

        private void CleanInvitations()
        {
            var invitations=State.Invitations.RemoveRange(State.Invitations.Where(p=>Expired(p.Value,clock)
                ||!p.Value.Inviter.IsCurrent()||!p.Value.Invitee.IsCurrent()
                ||!Binding(p.Value,State.For(p.Value.Inviter),State.For(p.Value.Invitee))).Select(p=>p.Key));
            if(!ReferenceEquals(invitations,State.Invitations))State=State with {Invitations=invitations};
        }

        private static bool Binding(LocalPartyInvitation invitation,LocalPartyRoster? from,LocalPartyRoster? to)
        {
            if(!Ordinary(invitation.Inviter))
                return invitation.InviterParty==from?.Id&&invitation.InviterGeneration==from?.Generation&&invitation.InviterVersion==from?.Version
                    &&invitation.InviteeParty==to?.Id&&invitation.InviteeGeneration==to?.Generation&&invitation.InviteeVersion==to?.Version;
            // An ungrouped recruiter may form their own team on the first acceptance.
            // An applicant to an existing leader must still be ungrouped.
            if((invitation.InviterGeneration is not null||invitation.InviteeGeneration is not null)
                &&invitation.InviterGeneration!=from?.Generation)return false;
            return invitation.InviteeGeneration==to?.Generation
                &&CheckParticipants(invitation.Inviter,invitation.Invitee,from,to) is null;
        }
        private static bool Ordinary(LocalPartyIdentity identity)
            =>identity.RaidChannel==0&&identity.SemiRaidType==0&&!identity.EvildomChallenge;
    }
}
