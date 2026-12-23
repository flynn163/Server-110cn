using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Selection identity only: ordinary town movement may change the character revision.</summary>
public sealed record LocalPartyIdentity(GameSession Session,string Account,Guid Owner,long Epoch,ushort Character,
    long SelectionGeneration,int Channel)
{
    // The existing72/73 capture uses RaidChannel. Types54/66 retain their
    // explicit factories and cannot acquire ordinary dungeon authority.
    public ushort RaidChannel {get;init;}
    public byte SemiRaidType {get;init;}
    public bool EvildomChallenge {get;init;}
    public static LocalPartyIdentity? CaptureEvildomChallenge(GameSession session,int channel,bool ready=true)
    {
        var snapshot=session.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>();
        var selection=snapshot.Get<LocalChannelState>();
        if(account?.Selected is not {} character||selection is null)return null;
        var identity=new LocalPartyIdentity(session,account.Account,account.OwnerGuid,account.Epoch,character.Id,
            selection.SelectionGeneration,channel){EvildomChallenge=true};
        return identity.Current(snapshot,ready)?identity:null;
    }
    public static LocalPartyIdentity? CaptureEvildom(GameSession session,int channel,bool ready=true)
    {
        var snapshot=session.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>();
        var selection=snapshot.Get<LocalChannelState>();
        if(account?.Selected is not {} character||selection is null)return null;
        var identity=new LocalPartyIdentity(session,account.Account,account.OwnerGuid,account.Epoch,character.Id,
            selection.SelectionGeneration,channel){SemiRaidType=5};
        return identity.Current(snapshot,ready)?identity:null;
    }
    public static LocalPartyIdentity? Capture(GameSession session,int channel)
        =>Capture(session,channel,true);

    public static LocalPartyIdentity? CaptureSelection(GameSession session,int channel)
        =>Capture(session,channel,false);

    private static LocalPartyIdentity? Capture(GameSession session,int channel,bool ready)
    {
        var snapshot=session.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>();
        var selected=account?.Selected;var localChannel=snapshot.Get<LocalChannelState>();
        if(account is null||selected is null||localChannel is null)return null;
        var identity=new LocalPartyIdentity(session,account.Account,account.OwnerGuid,account.Epoch,selected.Id,localChannel.SelectionGeneration,channel)
            {RaidChannel=localChannel.Kind==LocalChannelKind.SpecialLobby?localChannel.SpecialChannelId:(ushort)0};
        return identity.Current(snapshot,ready)?identity:null;
    }

    public bool IsCurrent(bool ready=true)=>Current(Session.Snapshot,ready);

    private bool Current(SessionSnapshot snapshot,bool ready)
        =>snapshot.Active&&MatchesSelection(snapshot,ready);

    // This comparison is only for looking up the departed member of an existing roster.
    internal bool MatchesDisconnectedSelection(SessionSnapshot snapshot)
        =>!snapshot.Active&&MatchesSelection(snapshot,ready:false);

    private bool MatchesSelection(SessionSnapshot snapshot,bool ready)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();var channel=snapshot.Get<LocalChannelState>();
        if(account is null||account.Phase==LocalEntryPhase.Exited||!LocalEntryRules.Owns(account,Session.Id)
            ||account.Account!=Account||account.OwnerGuid!=Owner||account.Epoch!=Epoch||account.Selected?.Id!=Character
            ||account.Selected is null||channel is null||channel.SelectionGeneration!=SelectionGeneration)
            return false;
        if(SemiRaidType==5)return RaidChannel==0&&!EvildomChallenge&&LocalEvildomWarPartyRules.Selection(snapshot,Channel)
            &&(!ready||LocalEvildomWarPartyRules.Ready(snapshot,Channel));
        if(EvildomChallenge)return RaidChannel==0&&SemiRaidType==0&&LocalEvildomChallengePartyRules.Selection(snapshot,Channel)
            &&(!ready||LocalEvildomChallengePartyRules.Ready(snapshot,Channel));
        if(SemiRaidType!=0)return false;
        if(RaidChannel==0)
        {if(channel.Kind!=LocalChannelKind.Town)return false;}
        else if(Channel!=RaidChannel||channel.SpecialChannelId!=RaidChannel
            ||!(LocalBlackExileLobbyRules.Qualified(account,channel)||LocalWeiyangEntryScene.PartyLobby(account,channel,requirePlacement:ready)
                ||LocalSpecialChannelRules.IsClient110PartyLobby(account,channel,requirePlacement:ready)))
            return false;
        // Ordinary town sync advances the account phase; Ready belongs to special-channel handshakes.
        return !ready||LocalPartyAuthority.Ready(snapshot);
    }
}

public sealed record LocalPartyPreferences(byte KindRaw,byte TitleStyle,ImmutableArray<byte> TitleBytes,byte Capacity,
    byte Difficulty,ushort DetailRaw6,byte DetailRaw8,uint Dungeon,byte OptionsRaw)
{
    public byte SemiRaidType {get;init;}
    public ushort SemiRaidMode {get;init;}
    public bool EvildomChallenge {get;init;}
    public bool AllowClient110OrdinarySemiRaid {get;init;}
    public bool Client110UnknownForest {get;init;}
    public bool Valid=>KindRaw<=1&&TitleStyle<=7&&!TitleBytes.IsDefault&&TitleBytes.Length<=63
        &&(TitleStyle==0||TitleBytes.IsEmpty)&&Capacity>=1&&Capacity<=(Client110UnknownForest&&SemiRaidType==16?6:4)&&Difficulty<=5&&DetailRaw8<=1&&(OptionsRaw&~7)==0
        &&(SemiRaidType switch
        {
            0=>SemiRaidMode==0&&(!EvildomChallenge||Capacity==4),
            5=>!EvildomChallenge&&SemiRaidMode is 0 or 1 or 2 or 4 or 6&&TitleStyle==0
                &&Difficulty==5&&DetailRaw6==0&&DetailRaw8==0&&Dungeon==0&&Capacity==(SemiRaidMode is 0 or 1?4:1),
            7=>!EvildomChallenge&&SemiRaidMode is 0 or 2 or 6&&RaidOptions(),
            8=>!EvildomChallenge&&SemiRaidMode is 0 or 2 or 5 or 6&&RaidOptions(),
            >=1 and <=21=>!EvildomChallenge,
            _=>false
        });
    internal bool MatchesScope(LocalPartyIdentity identity)
    {
        if(!Valid||EvildomChallenge!=identity.EvildomChallenge)return false;
        if(Client110UnknownForest&&(identity.RaidChannel!=87||identity.Channel!=87||SemiRaidType!=16))return false;
        if(identity.SemiRaidType==5)return identity.RaidChannel==0&&identity.Channel==54&&!EvildomChallenge&&SemiRaidType==5;
        if(identity.EvildomChallenge)return identity.RaidChannel==0&&identity.Channel==66&&identity.SemiRaidType==0&&SemiRaidType==0;
        if(identity.SemiRaidType!=0)return false;
        if(LocalSpecialChannelRules.IsClient110PartyChannel(identity.RaidChannel))
            return identity.Channel==identity.RaidChannel&&SemiRaidType<=21;
        return identity.RaidChannel switch
        {
            0=>SemiRaidType==0||(AllowClient110OrdinarySemiRaid&&SemiRaidType is <=21 and not (5 or 6 or 7 or 8)),
            69=>identity.Channel==69&&SemiRaidType==0,
            72=>identity.Channel==72&&SemiRaidType==7,
            73=>identity.Channel==73&&SemiRaidType==8,
            _=>false
        };
    }
    public static LocalPartyPreferences Default {get;}=new(0,0,[],4,0,0,0,0,0);
    internal bool Allows(LocalPartyIdentity identity)=>MatchesScope(identity);
    private bool RaidOptions()=>Difficulty==5&&Dungeon==0&&DetailRaw6==0&&DetailRaw8==0
        &&Capacity==(SemiRaidMode==0?4:1);
    internal bool Same(LocalPartyPreferences other)=>KindRaw==other.KindRaw&&TitleStyle==other.TitleStyle
        &&TitleBytes.AsSpan().SequenceEqual(other.TitleBytes.AsSpan())&&Capacity==other.Capacity&&Difficulty==other.Difficulty
        &&DetailRaw6==other.DetailRaw6&&DetailRaw8==other.DetailRaw8&&Dungeon==other.Dungeon&&OptionsRaw==other.OptionsRaw
        &&SemiRaidType==other.SemiRaidType&&SemiRaidMode==other.SemiRaidMode&&EvildomChallenge==other.EvildomChallenge
        &&AllowClient110OrdinarySemiRaid==other.AllowClient110OrdinarySemiRaid&&Client110UnknownForest==other.Client110UnknownForest;
}

public sealed record LocalPartyMember(LocalPartyIdentity Identity,byte Slot);
public sealed record LocalPartyRoster(ushort Id,Guid Generation,long Version,Guid Leader,LocalPartyPreferences Settings,
    ImmutableArray<LocalPartyMember> Members);
public sealed record LocalPartyInviteSelection(LocalPartyIdentity Sender,LocalPartyIdentity Target,
    LocalPartyRoster? SenderParty,LocalPartyRoster? TargetParty)
{
    public bool IsApplication=>SenderParty is null&&TargetParty is not null;
    public LocalPartyIdentity Recipient=>IsApplication&&TargetParty is {} party
        ?party.Members.Single(m=>m.Identity.Session.Id==party.Leader).Identity:Target;
}
public sealed record LocalPartyInvitation(LocalPartyIdentity Inviter,LocalPartyIdentity Invitee,uint Peer,
    ushort? InviterParty,Guid? InviterGeneration,long? InviterVersion,
    ushort? InviteeParty,Guid? InviteeGeneration,long? InviteeVersion,long CreatedTimestamp);
public sealed record LocalPartyDelta(LocalPartyRoster? Before,LocalPartyRoster? After);
public sealed record LocalPartyChange(bool Accepted,string Status,string? Reason=null,LocalPartyRoster? Roster=null,
    LocalPartyInvitation? Invitation=null,ImmutableArray<LocalPartyDelta> Events=default,bool Replayed=false) : IModuleOutcome
{
    internal LocalPartyWorldState? Publication {get;init;}
    internal LocalPartyDelta? Admission {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Publication is {} state?[state]:[];
}

/// <summary>Topology and pending requests belong to the party owner's existing GameSession queue.</summary>
internal sealed record LocalPartyWorldState(ImmutableDictionary<ushort,LocalPartyRoster> Parties,
    ImmutableDictionary<Guid,LocalPartyInvitation> Invitations,int NextId) : IModuleState
{
    public static LocalPartyWorldState Empty {get;}=new(ImmutableDictionary<ushort,LocalPartyRoster>.Empty,
        ImmutableDictionary<Guid,LocalPartyInvitation>.Empty,1);
    public LocalPartyRoster? For(LocalPartyIdentity identity)=>Parties.Values.FirstOrDefault(p=>p.Members.Any(m=>m.Identity==identity));
}
