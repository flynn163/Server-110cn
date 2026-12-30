using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Serve100.Game;

public sealed record LocalRaidManageCommand(uint ActionRaw,uint MemberUidRaw,uint ValueRaw,bool NativePartyNotices) : SessionCommand
{
    // Only the native invite/answer handler supplies this server-side proof.
    public LocalRaidCampInvitation? Invitation {get;init;}
}
public sealed record LocalRaidPartyCreateCommand(byte KindRaw,byte TitleStyle,ImmutableArray<byte> TitleBytes,
    byte Capacity,uint Dungeon,byte Difficulty,ushort DetailRaw6,byte DetailRaw8,byte SemiRaidType,
    ushort SemiRaidMode,byte OptionsRaw,bool NativePartyNotices) : SessionCommand
{
    public bool RelaxedClient110Title {get;init;}
}
public sealed record LocalRaidPartyAutoConfirmCommand(ushort TargetUid) : SessionCommand;

/// <summary>An owner-local projection of a real party with its own identity and index.
/// Shared membership is owned by LocalRaidRecruiting; grouping bytes are not network indices or slots.</summary>
public sealed record LocalRaidSubpartyState(Guid Owner,long Epoch,ushort CharacterId,long SelectionGeneration,
    Guid RaidId,Guid PartyId,ushort Index,byte GroupNumber,ImmutableArray<byte> TitleBytes,
    uint DungeonIndex,byte Difficulty,string SourceHash,bool Active=true) : IModuleState
{
    public long SharedVersion {get;init;}
    public LocalPlayerIdentity? Leader {get;init;}
    public ImmutableArray<LocalSharedRaidPartyMember> Members {get;init;}=[];
    public bool Current(LocalAccountSnapshot account,LocalChannelState? channel,LocalRaidState? raid)=>Active
        &&raid?.Current(account,channel)==true&&raid.RaidId==RaidId&&Owner==account.OwnerGuid&&Epoch==account.Epoch
        &&CharacterId==account.Selected?.Id&&SelectionGeneration==channel?.SelectionGeneration
        &&raid.Phase is LocalRaidPhase.Recruiting or LocalRaidPhase.Preparing or LocalRaidPhase.Running
        &&PartyId!=Guid.Empty&&Index!=0&&GroupNumber!=0&&GroupNumber==raid.GroupNumber&&SourceHash==raid.SourceHash;
}

public sealed partial class LocalRaidExecutor
{
    private static bool OwnRoster(LocalRaidState? raid,LocalAccountSnapshot account,LocalChannelState channel)
        =>account.Selected is {} character&&raid?.Current(account,channel)==true&&raid.Leader==character.Id
        &&raid.Members.Length==1&&raid.Members[0]==character.Id&&raid.Mode==LocalRaidMode.Normal
        &&raid.Phase is LocalRaidPhase.Recruiting or LocalRaidPhase.Preparing;

    private static LocalRaidOutcome RetireSubparty(LocalRaidOutcome outcome,LocalRaidSubpartyState? party,LocalAccountSnapshot account)
        =>party is {Active:true}&&party.Owner==account.OwnerGuid&&party.Epoch==account.Epoch
            ?outcome with {Party=party with {Active=false},ApplyParty=true,RemovedPartyIndex=party.Index}:outcome;

    private static LocalRaidSubpartyState NewParty(LocalAccountSnapshot account,LocalChannelState channel,LocalRaidState raid,
        LocalRaidSubpartyState? previous,ImmutableArray<byte> title,uint dungeon,byte difficulty)
    {
        ushort high=previous?.Owner==account.OwnerGuid?previous.Index:(ushort)0;
        if(high==ushort.MaxValue)throw new InvalidDataException("Reconnect before creating another raid party");
        return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,channel.SelectionGeneration,raid.RaidId,
            Guid.NewGuid(),checked((ushort)(high+1)),raid.GroupNumber,title,dungeon,difficulty,raid.SourceHash);
    }

    private static CommandEffect Manage(LocalRaidManageCommand request,CommandContext context,LocalAccountSnapshot account,
        LocalChannelState channel,LocalRaidState? raid,LocalRaidLobbyDefinition rules)
    {
        CommandEffect Reject(string reason)=>new("LocalRaid",new LocalRaidOutcome(LocalRaidStatus.Rejected,account,raid,Reason:reason));
        if(!request.NativePartyNotices||!OwnRoster(raid,account,channel)||request.MemberUidRaw!=account.Selected!.Id)
            return Reject("Raid management requires the current leader and a real current member");
        byte group,slot;
        if(raid!.RaidType is 0 or 1 or 2 or 6 or 7&&request.ActionRaw==0&&request.ValueRaw<=rules.MaximumParties)
        {group=(byte)request.ValueRaw;slot=0;}
        else if(raid.RaidType==3&&request.ActionRaw==2&&(request.ValueRaw==0
            ||request.ValueRaw/10 is >0&&request.ValueRaw/10<=rules.MaximumParties&&request.ValueRaw%10 is >=1 and <=4))
        {group=(byte)(request.ValueRaw/10);slot=checked((byte)request.ValueRaw);}
        else return Reject("Unsupported raid group or member slot");
        var old=context.Snapshot.Get<LocalRaidSubpartyState>();
        bool same=raid.GroupNumber==group&&raid.PreySlotCode==slot;
        var next=same?raid:raid with {GroupNumber=group,PreySlotCode=slot};
        bool partyCurrent=old?.Current(account,channel,raid)==true;
        var outcome=new LocalRaidOutcome(same?LocalRaidStatus.GroupReplay:LocalRaidStatus.GroupChanged,account,next,!same)
            {Party=partyCurrent?old:null};
        if(!same||group==0)outcome=RetireSubparty(outcome,old,account);
        // Prey is excluded from the native N581 auto-C12 helper. The local
        // one-member policy creates an independent real party and sends N9;
        // empty title/dungeon0/difficulty0 are local ordinary-party policy,
        // not recovered commercial Prey defaults.
        if(raid.RaidType==3&&group!=0&&(!same||!partyCurrent))
        {
            try{outcome=outcome with {Result=LocalRaidStatus.GroupChanged,Party=NewParty(account,channel,next,old,[],0,0),ApplyParty=true};}
            catch(InvalidDataException error){return Reject(error.Message);}
        }
        return new("LocalRaid",outcome);
    }

    private static CommandEffect CreateParty(LocalRaidPartyCreateCommand request,CommandContext context,LocalAccountSnapshot account,
        LocalChannelState channel,LocalRaidState? raid,LocalRaidLobbyDefinition rules)
    {
        CommandEffect Reject(string reason)=>new("LocalRaid",new LocalRaidOutcome(LocalRaidStatus.Rejected,account,raid,Reason:reason));
        if(!request.NativePartyNotices||!OwnRoster(raid,account,channel)||raid!.RaidType is not (0 or 1 or 2 or 6 or 7)
            ||raid.GroupNumber is 0||raid.GroupNumber>rules.MaximumParties
            ||!LocalRaidLobbyRules.IsWaitingPoint(channel.Position,rules,raid.Mode))
            return Reject("Raid party creation requires the assigned current real member in its waiting area");
        byte[] expected=Encoding.ASCII.GetBytes("Party : "+raid.GroupNumber.ToString(CultureInfo.InvariantCulture));
        bool validCapacity=request.RelaxedClient110Title?request.Capacity is 4 or 8:request.Capacity==4;
        bool validTitle=request.RelaxedClient110Title
            ?!request.TitleBytes.IsDefault&&request.TitleBytes.Length is >0 and <=128
            :!request.TitleBytes.IsDefault&&request.TitleBytes.AsSpan().SequenceEqual(expected);
        if(request.KindRaw!=0||request.TitleStyle!=0||!validCapacity||request.Dungeon!=uint.MaxValue||request.Difficulty!=5
            ||request.DetailRaw6!=0||request.DetailRaw8!=0||request.SemiRaidType!=0||request.SemiRaidMode!=0||request.OptionsRaw!=7
            ||!validTitle)
            return Reject("Raid C12 differs from the native assigned-group preparation request");
        var old=context.Snapshot.Get<LocalRaidSubpartyState>();
        if(old?.Current(account,channel,raid)==true)
            return old.TitleBytes.AsSpan().SequenceEqual(expected)&&old.DungeonIndex==uint.MaxValue&&old.Difficulty==5
                ?new("LocalRaid",new LocalRaidOutcome(LocalRaidStatus.PartyReplay,account,raid){Party=old})
                :Reject("A different raid party is already active");
        try
        {
            var next=NewParty(account,channel,raid,old,request.TitleBytes,uint.MaxValue,5);
            return new("LocalRaid",new LocalRaidOutcome(LocalRaidStatus.PartyCreated,account,raid){Party=next,ApplyParty=true});
        }
        catch(InvalidDataException error){return Reject(error.Message);}
    }
}
