using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Serve100.Game;

public sealed record LocalSharedRaidPartyMember(LocalPlayerIdentity Identity,byte Slot);
/// <summary>One real party. Leader is the first surviving party member in the raid roster;
/// it is a server policy, independent of native raw fields and physical slots.</summary>
public sealed record LocalSharedRaidParty(Guid PartyId,ushort Index,Guid RaidId,int ChannelId,byte GroupNumber,
    LocalPlayerIdentity Leader,ImmutableArray<LocalSharedRaidPartyMember> Members,ImmutableArray<byte> TitleBytes,
    uint DungeonIndex,byte Difficulty,string SourceHash,long Version)
{
    public byte PreyBoardingSide {get;init;}
}

public sealed record LocalRaidCampInvitation(Guid RaidId,long Generation,long PhaseGeneration,
    LocalPlayerIdentity Inviter,LocalPlayerIdentity Target,LocalSharedRaidParty Destination,LocalSharedRaidParty? Previous,long Expires)
{
    internal LocalSharedRaid? UnassignedRoster {get;init;}
}

public sealed partial class LocalRaidRecruiting
{
    public Task<LocalRaidRecruitingOutcome> ManageAsync(LocalPlayerIdentity player,LocalRaidManageCommand request,CancellationToken token=default)
        =>Submit(new(Operation.Manage,player,Manage:request),token);
    public Task<LocalRaidRecruitingOutcome> CreatePartyAsync(LocalPlayerIdentity player,LocalRaidPartyCreateCommand request,CancellationToken token=default)
        =>Submit(new(Operation.CreateParty,player,PartyCreate:request),token);
    public Task<LocalRaidRecruitingOutcome> AutoConfirmAsync(LocalPlayerIdentity player,LocalRaidPartyAutoConfirmCommand request,CancellationToken token=default)
        =>Submit(new(Operation.AutoConfirm,player,TargetUid:request.TargetUid),token);
    public Task<LocalRaidRecruitingOutcome> LeavePartyAsync(LocalPlayerIdentity player,LocalPartyLeaveCommand request,CancellationToken token=default)
        =>Submit(new(Operation.LeaveParty,player,PartyLeave:request),token);
    public LocalSharedRaidParty? FindParty(LocalPlayerIdentity player)=>FindParty(Snapshot,player);
    public LocalSharedRaidParty? ConfirmedCombatParty(LocalPlayerIdentity player)
    {
        var state=Snapshot;
        if(!state.Memberships.TryGetValue(player.Account,out var binding)||binding.Identity!=player
            ||!state.Runtimes.TryGetValue(binding.RaidId,out var runtime))return null;
        return ConfirmedCombatParty(state,player,runtime);
    }
    private LocalSharedRaidParty? ConfirmedCombatParty(LocalRaidRecruitingState state,LocalPlayerIdentity player,LocalRaidSharedRuntime runtime)
    {
        if(runtime.Phase!=LocalRaidSharedRuntimePhase.Running||runtime.Admission is null
            ||!state.Raids.TryGetValue(runtime.RaidId,out var raid)
            ||raid is not {Phase:LocalRaidPhase.Running,RaidType:6 or 7}
            ||!LocalRaidModeRules.Supported(raid.RaidType,raid.Mode)
            ||_catalog.Get(raid.RaidType)?.SourceHash!=raid.SourceHash)return null;
        var member=raid.Members.SingleOrDefault(row=>row.Identity==player);
        var frozen=runtime.CombatParties.FirstOrDefault(party=>party.GroupNumber==member?.GroupNumber);
        if(frozen is null||!state.Parties.TryGetValue(frozen.PartyId,out var party))return null;

        // The frozen party ID survives disconnects. Only a successful rejoin binds
        // the retained slot to a new connection. Preserve physical slots when a peer goes offline.
        bool Online(LocalSharedRaidPartyMember row)=>state.Memberships.TryGetValue(row.Identity.Account,out var current)
            &&current.Identity==row.Identity&&current.RaidId==raid.RaidId
            &&!runtime.RetiredBindings.Contains(row.Identity)&&!runtime.DisconnectedMembers.ContainsKey(row.Identity.Account)
            &&_participants.IsCurrent(row.Identity);
        var online=party.Members.RemoveAll(row=>!Online(row));
        if(online.Length==party.Members.Length)return party;
        return online.Any(row=>row.Identity==player)?party with {Members=online,Leader=PartyLeader(raid,online)}:null;
    }
    public LocalSharedRaidParty? PreyCombatParty(LocalPlayerIdentity player)
    {
        var state=Snapshot;
        if(!state.Memberships.TryGetValue(player.Account,out var binding)||binding.Identity!=player
            ||!state.Runtimes.TryGetValue(binding.RaidId,out var runtime)||runtime.Phase!=LocalRaidSharedRuntimePhase.Running)
            return null;
        var party=state.Parties.Values.FirstOrDefault(p=>p.RaidId==binding.RaidId&&p.PreyBoardingSide!=0
            &&p.Members.Any(row=>row.Identity==player));
        if(party is null)return null;
        var run=runtime.Runs.GetValueOrDefault(party.PartyId);
        foreach(var row in party.Members)
        {
            var identity=row.Identity;
            if(!_participants.IsCurrent(identity)||runtime.DisconnectedMembers.ContainsKey(identity.Account)
                ||runtime.RetiredBindings.Contains(identity)||!state.Memberships.TryGetValue(identity.Account,out var current)
                ||current.Identity!=identity||current.RaidId!=party.RaidId)return null;
            if(run is {Entered:true}&&run.Members.Any(member=>member.Identity==identity&&member.Life!=LocalRaidSharedMemberLife.Exited))continue;
            var channel=identity.Session.Snapshot.Get<LocalChannelState>();
            if(channel is not {Ready:true,Kind:LocalChannelKind.Prey,Position:{Town:59} point}
                ||channel.SelectionGeneration!=identity.SelectionGeneration||point.Area!=party.PreyBoardingSide
                ||run?.EnteredScenes.TryGetValue(identity.Uid,out var departed)==true&&ReferenceEquals(departed,channel))return null;
        }
        return party;
    }
    public LocalRaidSubpartyState? ProjectParty(LocalPlayerIdentity player)
    {
        var state=Snapshot;return ProjectParty(player,FindParty(state,player));
    }
    public LocalRaidSubpartyState? ProjectParty(LocalPlayerIdentity player,LocalRaidRecruitingOutcome outcome)
        =>ProjectParty(player,outcome.Parties.SingleOrDefault(party=>party.Members.Any(member=>member.Identity==player)));
    private LocalRaidSubpartyState? ProjectParty(LocalPlayerIdentity player,LocalSharedRaidParty? party)
    {
        if(party is null||party.PreyBoardingSide==0&&(!Qualify(player,out _,out _,out var rules)||party.SourceHash!=rules.SourceHash)
            ||party.ChannelId!=player.ChannelId||!party.Members.Any(member=>member.Identity==player))return null;
        return new(player.OwnerGuid,player.Epoch,player.Uid,player.SelectionGeneration,party.RaidId,party.PartyId,
            party.Index,party.GroupNumber,party.TitleBytes,party.DungeonIndex,party.Difficulty,party.SourceHash)
            {SharedVersion=party.Version,Leader=party.Leader,Members=party.Members};
    }
    private static bool ValidPartyStructure(LocalSharedRaid raid,LocalSharedRaidParty party)
        =>party.PartyId!=Guid.Empty&&party.Index!=0&&party.GroupNumber!=0&&party.Members.Length is >=1 and <=4
            &&party.Members.Select(member=>member.Identity).Distinct().Count()==party.Members.Length
            &&party.Members.Select(member=>member.Slot).Distinct().Count()==party.Members.Length
            &&party.Members.All(member=>member.Slot<4)&&party.Members.Any(member=>member.Identity==party.Leader)
            &&party.ChannelId==raid.ChannelId&&party.SourceHash==raid.SourceHash
            &&party.Members.All(member=>raid.Members.Any(row=>
                row.Identity==member.Identity&&row.GroupNumber==party.GroupNumber
                &&(raid.RaidType!=3||row.PreySlotCode==party.GroupNumber*10+member.Slot+1)));
    private bool ValidParty(LocalRaidRecruitingState state,LocalSharedRaidParty party)
        =>state.Raids.TryGetValue(party.RaidId,out var raid)&&ValidRaid(raid)&&ValidPartyStructure(raid,party);
    private LocalSharedRaidParty? FindParty(LocalRaidRecruitingState state,LocalPlayerIdentity player)
        =>state.Parties.Values.SingleOrDefault(party=>party.Members.Any(member=>member.Identity==player)&&(party.PreyBoardingSide!=0?_participants.IsCurrent(player):ValidParty(state,party)));
    private ImmutableArray<LocalSharedRaidParty> PartyDirectory(LocalRaidRecruitingState state,LocalPlayerIdentity player)
        =>state.Parties.Values.Where(party=>party.ChannelId==player.ChannelId&&ValidParty(state,party)).OrderBy(party=>party.Index).ToImmutableArray();
    private static LocalPlayerIdentity PartyLeader(LocalSharedRaid raid,ImmutableArray<LocalSharedRaidPartyMember> members)
        =>raid.Members.First(row=>members.Any(member=>member.Identity==row.Identity)).Identity;
    private static ImmutableDictionary<Guid,LocalSharedRaidParty> RemovePartyMember(ImmutableDictionary<Guid,LocalSharedRaidParty> parties,
        LocalSharedRaidParty party,LocalPlayerIdentity identity,LocalSharedRaid raid,long version)
    {
        var members=party.Members.RemoveAll(member=>member.Identity==identity);
        if(members.Length==party.Members.Length)return parties;
        if(party.PreyBoardingSide!=0)
            return members.Length<2?parties.Remove(party.PartyId):parties.SetItem(party.PartyId,
                party with {Members=members,Leader=members[0].Identity,Version=version});
        return members.IsEmpty?parties.Remove(party.PartyId):parties.SetItem(party.PartyId,
            party with {Members=members,Leader=PartyLeader(raid,members),Version=version});
    }
    private static ImmutableArray<byte> PartyTitle(byte group)=>Encoding.ASCII.GetBytes("Party : "+group.ToString(CultureInfo.InvariantCulture)).ToImmutableArray();
    private static byte EffectiveMaximumParties(LocalRaidLobbyDefinition rules,LocalRaidMode mode)
        =>mode==LocalRaidMode.Guide?(byte)1
            :mode==LocalRaidMode.Hard&&rules.RaidType==6&&!LocalRaidLobbyRules.IsGuideChannel(rules.ChannelType)&&!rules.HardEntryCosts.IsDefaultOrEmpty
                ?LocalRaidModeRules.Lobby(rules,mode).MaximumParties
            :mode==LocalRaidMode.Hard&&rules.HardMaximumParties is >0 and <=10
                ?(byte)rules.HardMaximumParties
            :rules.MaximumParties;

    private static bool SupportsCampParties(LocalSharedRaid raid)=>raid is
        {Phase:LocalRaidPhase.Running,RaidType:6,Mode:LocalRaidMode.Normal or LocalRaidMode.Hard}
        or {Phase:LocalRaidPhase.Running,RaidType:7,Mode:LocalRaidMode.Normal};

    private bool InCamp(LocalRaidRecruitingState state,LocalRaidSharedRuntime runtime,LocalPlayerIdentity player)
        =>RuntimeQualified(state,player,runtime)
            &&player.Session.Snapshot.Get<LocalDungeonState>() is not {Phase:not LocalDungeonPhase.Idle}
            &&player.Session.Snapshot.Get<LocalAccountSnapshot>() is {} account
            &&player.Session.Snapshot.Get<LocalTownRecovery>()?.Current(account)!=true
            &&!LocalRaidSharedSettlementGate.Pending(runtime)&&!PendingRevival(runtime)
            &&LocalRaidLobbyRules.SameArea(player.Session.Snapshot.Get<LocalChannelState>()?.Position,runtime.Reservation.Lobby.WaitingPoint)
            &&!runtime.Runs.Values.Any(run=>run.Members.Any(row=>row.Identity==player&&row.Life!=LocalRaidSharedMemberLife.Exited));

    public LocalRaidCampInvitation? CampInvite(LocalPlayerIdentity inviter,ushort targetUid)
    {
        var state=Snapshot;
        if(!state.Memberships.TryGetValue(inviter.Account,out var binding)||binding.Identity!=inviter
            ||!state.Raids.TryGetValue(binding.RaidId,out var raid)||!SupportsCampParties(raid)
            ||!state.Runtimes.TryGetValue(raid.RaidId,out var runtime)||runtime.Phase!=LocalRaidSharedRuntimePhase.Running
            ||raid.Members.SingleOrDefault(m=>m.Identity.Uid==targetUid) is not {} target
            ||!InCamp(state,runtime,inviter)||!InCamp(state,runtime,target.Identity))return null;
        var destination=ConfirmedCombatParty(state,inviter,runtime);
        // A C13 can leave the entire raid unassigned. Propose a team for N7,
        // but publish neither a slot nor a channel index until C11 consent.
        bool creating=destination is null;
        if(destination is null)
        {
            if(inviter==target.Identity||!raid.Members.Any(m=>m.Identity==inviter&&m.GroupNumber==0))return null;
            ushort high=state.ChannelPartyIndices.GetValueOrDefault(inviter.ChannelId);
            byte group=Enumerable.Range(1,EffectiveMaximumParties(runtime.Reservation.Lobby,raid.Mode))
                .Select(n=>(byte)n).FirstOrDefault(n=>!raid.Members.Any(m=>m.GroupNumber==n));
            if(group==0||high==ushort.MaxValue)return null;
            destination=NewParty(raid,(ushort)(high+1),group,[new(inviter,0)]);
        }
        else if(destination.Leader!=inviter||destination.Members.Length>=4
            ||destination.Members.Any(row=>row.Identity==target.Identity)
            ||!ReferenceEquals(state.Parties[destination.PartyId],destination))return null;
        var previous=state.Parties.Values.SingleOrDefault(p=>p.RaidId==raid.RaidId&&p.Members.Any(m=>m.Identity==target.Identity));
        return new(raid.RaidId,runtime.Generation,runtime.Stage.Scope.PhaseGeneration,
            inviter,target.Identity,destination,previous,Environment.TickCount64+30000)
            {UnassignedRoster=creating?raid:null};
    }

    private CommandEffect ManageParty(LocalRaidRecruitingState state,LocalPlayerIdentity actor,LocalRaidManageCommand request,
        LocalRaidLobbyDefinition rules,LocalSharedRaid? camp=null,LocalRaidSharedRuntime? runtime=null,bool leaving=false)
    {
        var raid=camp??FindManagedRaid(state,actor,rules);
        if(!request.NativePartyNotices||raid is null||!leaving&&request.Invitation is null&&raid.Leader!=actor||request.MemberUidRaw is 0 or >ushort.MaxValue)
            return Reject(state,actor,"Party management requires the exact current raid leader and a real U16 member UID");
        byte maxParties=EffectiveMaximumParties(rules,raid.Mode);
        var matches=raid.Members.Where(member=>member.Identity.Uid==request.MemberUidRaw).Take(2).ToArray();
        if(matches.Length!=1)return Reject(state,actor,"Party management target is not a unique member of this raid");
        var target=matches[0];
        if(target.Identity!=actor&&!MemberBindingCurrent(target.Identity,raid))
            return Reject(state,actor,"Party management target binding or channel changed");
        byte group;byte? requestedSlot=null;byte preyCode=0;
        if(raid.RaidType is 0 or 1 or 2 or 6 or 7&&request.ActionRaw==0&&request.ValueRaw<=maxParties)
            group=(byte)request.ValueRaw;
        else if(raid.RaidType==3&&request.ActionRaw==2&&(request.ValueRaw==0
            ||request.ValueRaw/10 is >0&&request.ValueRaw/10<=maxParties&&request.ValueRaw%10 is >=1 and <=4))
        {
            // Explicit server mapping: Prey's chosen one-based position maps to a stable N9 slot0..3.
            // The raw78 byte is retained separately in the raid member; it is not a network slot.
            group=(byte)(request.ValueRaw/10);preyCode=(byte)request.ValueRaw;
            if(group!=0)requestedSlot=(byte)(request.ValueRaw%10-1);
        }
        else return Reject(state,actor,"Unsupported raid group or Prey slot");
        if(raid is {RaidType:3,Mode:LocalRaidMode.Normal})
        {
            if(target.PreySlotCode==preyCode)return Effect(state,null,LocalRaidRecruitStatus.GroupReplay,actor,raid);
            if(preyCode!=0&&raid.Members.Any(row=>row.PreySlotCode==preyCode))
                return Reject(state,actor,"The requested Prey formation position is occupied");
            var marked=raid with {Version=state.Version+1,Members=raid.Members.Replace(target,
                target with {GroupNumber=group,PreySlotCode=preyCode})};
            var markedState=state with {Version=marked.Version,Raids=state.Raids.SetItem(marked.RaidId,marked)};
            var roster=marked.Members.Select(row=>row.Identity).ToImmutableArray();
            return Effect(state,markedState,LocalRaidRecruitStatus.GroupChanged,actor,marked,recipients:roster,
                previous:raid,validate:[actor],sourceHash:marked.SourceHash);
        }
        var old=state.Parties.Values.SingleOrDefault(party=>party.RaidId==raid.RaidId&&party.Members.Any(member=>member.Identity==target.Identity));
        var destination=group==0?null:state.Parties.Values.SingleOrDefault(party=>party.RaidId==raid.RaidId&&party.GroupNumber==group);
        if(old is not null&&!ValidPartyStructure(raid,old)||destination is not null&&!ValidPartyStructure(raid,destination))
            return Reject(state,actor,"Party binding or source changed");
        bool forming=false;
        if(request.Invitation is {UnassignedRoster:{} original} proposal)
        {
            if(runtime is null||!ReferenceEquals(original,raid)||destination is not null||group==0
                ||proposal.Destination.GroupNumber!=group||proposal.Destination.Index!=state.ChannelPartyIndices.GetValueOrDefault(actor.ChannelId)+1
                ||!raid.Members.Any(m=>m.Identity==proposal.Inviter&&m.GroupNumber==0))
                return Reject(state,actor,"Proposed combat party is no longer available");
            destination=proposal.Destination;
            forming=true;
        }
        if(runtime is not null)
        {
            bool Ready(LocalSharedRaidParty? party)=>party is null||party.Members.All(m=>InCamp(state,runtime,m.Identity));
            if(!InCamp(state,runtime,actor)||!InCamp(state,runtime,target.Identity)||!Ready(old)||!Ready(destination))
                return Reject(state,actor,"The affected teams must finish their attempts and return to camp");
            if(request.Invitation is {} invite&&(invite.RaidId!=raid.RaidId||invite.Generation!=runtime.Generation
                ||invite.PhaseGeneration!=runtime.Stage.Scope.PhaseGeneration||invite.Expires<=Environment.TickCount64
                ||invite.Target!=actor||target.Identity!=actor||destination?.Leader!=invite.Inviter
                ||!ReferenceEquals(destination,invite.Destination)||!ReferenceEquals(old,invite.Previous)))
                return Reject(state,actor,"The combat party invitation is stale");
        }
        var existing=destination?.Members.SingleOrDefault(member=>member.Identity==target.Identity);
        if(destination is not null&&existing is null&&destination.Members.Length>=4)
            return Reject(state,actor,"A real party cannot contain a fifth member");
        byte slot=0;
        if(group!=0)
        {
            var occupied=destination?.Members.Where(member=>member.Identity!=target.Identity).Select(member=>member.Slot).ToHashSet()??[];
            slot=requestedSlot??existing?.Slot??Enumerable.Range(0,4).Select(value=>(byte)value).First(value=>!occupied.Contains(value));
            if(occupied.Contains(slot))return Reject(state,actor,"The requested real party slot is occupied");
        }
        if(target.GroupNumber==group&&target.PreySlotCode==preyCode
            &&(group==0&&old is null||existing is not null&&existing.Slot==slot))
            return Effect(state,null,LocalRaidRecruitStatus.GroupReplay,actor,raid);
        ushort high=state.ChannelPartyIndices.GetValueOrDefault(actor.ChannelId);
        if(group!=0&&destination is null&&high==ushort.MaxValue)return Reject(state,actor,"Shared party channel indices are exhausted");
        long version=state.Version+1;
        var nextRaid=raid with {Version=version,Members=raid.Members.Select(member=>member.Identity==target.Identity
            ||forming&&member.Identity==destination!.Leader
            ?member with {GroupNumber=group,PreySlotCode=preyCode}:member).ToImmutableArray()};
        var parties=state.Parties;
        if(old is not null&&old.PartyId!=destination?.PartyId)
            parties=RemovePartyMember(parties,old,target.Identity,nextRaid,version);
        var indices=state.ChannelPartyIndices;
        if(group!=0)
        {
            var members=(destination?.Members??[]).RemoveAll(member=>member.Identity==target.Identity)
                .Add(new(target.Identity,slot)).OrderBy(member=>member.Slot).ToImmutableArray();
            var nextParty=destination is null
                ?NewParty(nextRaid,(ushort)(high+1),group,members)
                :destination with {Members=members,Leader=PartyLeader(nextRaid,members),Version=version};
            parties=parties.SetItem(nextParty.PartyId,nextParty);
            if(destination is null||forming)indices=indices.SetItem(actor.ChannelId,nextParty.Index);
        }
        var next=state with {Version=version,Raids=state.Raids.SetItem(raid.RaidId,nextRaid),Parties=parties,ChannelPartyIndices=indices};
        var identities=nextRaid.Members.Select(member=>member.Identity).ToImmutableArray();
        var validate=ImmutableArray.Create(actor);
        if(runtime is not null)
        {
            var formation=parties.Values.Where(p=>p.RaidId==raid.RaidId).OrderBy(p=>p.Index).ToImmutableArray();
            var updated=runtime with {Version=checked(runtime.Version+1),CampParties=formation};
            next=next with {Runtimes=next.Runtimes.SetItem(runtime.RaidId,updated)};
            validate=[..(old?.Members??[]).Concat(destination?.Members??[]).Select(m=>m.Identity)
                .Append(actor).Append(target.Identity).Distinct()];
        }
        return Effect(state,next,leaving?LocalRaidRecruitStatus.PartyLeft:LocalRaidRecruitStatus.GroupChanged,actor,nextRaid,recipients:identities,previous:raid,
            validate:validate,sourceHash:raid.SourceHash,camp:runtime);
    }
    private static LocalSharedRaidParty NewParty(LocalSharedRaid raid,ushort index,byte group,ImmutableArray<LocalSharedRaidPartyMember> members)
        =>new(Guid.NewGuid(),index,raid.RaidId,raid.ChannelId,group,PartyLeader(raid,members),members,
            raid.RaidType==3?[]:PartyTitle(group),raid.RaidType==3?0:uint.MaxValue,raid.RaidType==3?(byte)0:(byte)5,raid.SourceHash,raid.Version);
    private CommandEffect ConfirmPartyCreate(LocalRaidRecruitingState state,LocalPlayerIdentity actor,LocalRaidPartyCreateCommand request,
        LocalChannelState channel,LocalRaidLobbyDefinition rules,LocalSharedRaid? raid,LocalSharedRaidParty? party)
    {
        if(!request.NativePartyNotices||raid is null||raid.RaidType is not (0 or 1 or 2 or 6 or 7)||party is null||party.Members.Length!=1
            ||raid.Members.Count(member=>member.GroupNumber==party.GroupNumber)!=1||party.GroupNumber>EffectiveMaximumParties(rules,raid.Mode)
            ||!LocalRaidLobbyRules.IsWaitingPoint(channel.Position,rules,raid.Mode))
            return Reject(state,actor,"Automatic C12 requires the real single-member assigned party in its waiting area");
        var expected=PartyTitle(party.GroupNumber);
        bool validCapacity=request.RelaxedClient110Title?request.Capacity is 4 or 8:request.Capacity==4;
        bool validTitle=request.RelaxedClient110Title
            ?!request.TitleBytes.IsDefault&&request.TitleBytes.Length is >0 and <=128
            :!request.TitleBytes.IsDefault&&request.TitleBytes.AsSpan().SequenceEqual(expected.AsSpan());
        if(request.KindRaw!=0||request.TitleStyle!=0||!validCapacity||request.Dungeon!=uint.MaxValue||request.Difficulty!=5
            ||request.DetailRaw6!=0||request.DetailRaw8!=0||request.SemiRaidType!=0||request.SemiRaidMode!=0||request.OptionsRaw!=7
            ||!validTitle
            ||!party.TitleBytes.AsSpan().SequenceEqual(expected.AsSpan())||party.DungeonIndex!=uint.MaxValue||party.Difficulty!=5)
            return Reject(state,actor,"Automatic C12 differs from the complete native single-member shape");
        return Effect(state,null,LocalRaidRecruitStatus.PartyReplay,actor,raid);
    }
    private CommandEffect ConfirmParty(LocalRaidRecruitingState state,LocalPlayerIdentity actor,ushort targetUid,LocalChannelState channel,
        LocalRaidLobbyDefinition rules,LocalSharedRaid? raid,LocalSharedRaidParty? party)
    {
        if(raid is null||raid.RaidType is not (0 or 1 or 2 or 6 or 7)||party is null||party.Members.Length<2
            ||!LocalRaidLobbyRules.IsWaitingPoint(channel.Position,rules,raid.Mode))
            return Reject(state,actor,"Automatic C11 requires an existing real multi-member party in its waiting area");
        // Native N581 selects by the actual N578 raid.Members order, not slot or a raw captain field.
        var first=raid.Members.FirstOrDefault(member=>member.GroupNumber==party.GroupNumber);
        if(first is null||first.Identity.Uid!=targetUid||first.Identity==actor||!party.Members.Any(member=>member.Identity==first.Identity))
            return Reject(state,actor,"Automatic C11 target is not the first real same-group UID in the current raid roster");
        return Effect(state,null,LocalRaidRecruitStatus.PartyConfirmed,actor,raid);
    }
    private CommandEffect LeaveParty(LocalRaidRecruitingState state,LocalPlayerIdentity actor,LocalPartyLeaveCommand request,LocalRaidLobbyDefinition rules)
    {
        if(request.Raw!=0)return Reject(state,actor,"Unsupported raid party leave form");
        LocalSharedRaid? raid=state.Memberships.TryGetValue(actor.Account,out var membership)&&membership.Identity==actor
            &&state.Raids.TryGetValue(membership.RaidId,out var ownRaid)
            &&ownRaid.Phase==LocalRaidPhase.Recruiting&&ownRaid.ChannelId==actor.ChannelId
            &&ownRaid.ChannelType==actor.ChannelType&&ownRaid.RaidType==rules.RaidType
            &&ownRaid.SourceHash==rules.SourceHash&&ownRaid.Members.Any(member=>member.Identity==actor)?ownRaid:null;
        if(raid is null)
            return state.Memberships.ContainsKey(actor.Account)?Reject(state,actor,"Current raid binding or source changed")
                :Effect(state,null,LocalRaidRecruitStatus.PartyLeaveReplay,actor);
        var party=state.Parties.Values.SingleOrDefault(candidate=>candidate.RaidId==raid.RaidId
            &&candidate.Members.Any(member=>member.Identity==actor)&&ValidPartyStructure(raid,candidate));
        if(party is null)return Effect(state,null,LocalRaidRecruitStatus.PartyLeaveReplay,actor,raid);
        long version=state.Version+1;
        var nextRaid=raid with {Version=version,Members=raid.Members.Select(member=>member.Identity==actor
            ?member with {GroupNumber=0,PreySlotCode=0}:member).ToImmutableArray()};
        var next=state with {Version=version,Raids=state.Raids.SetItem(raid.RaidId,nextRaid),
            Parties=RemovePartyMember(state.Parties,party,actor,nextRaid,version)};
        var identities=nextRaid.Members.Select(member=>member.Identity).ToImmutableArray();
        return Effect(state,next,LocalRaidRecruitStatus.PartyLeft,actor,nextRaid,recipients:identities,previous:raid,
            validate:[actor],sourceHash:raid.SourceHash);
    }
}
