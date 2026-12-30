using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Wire views of one published recruiting roster. Business membership
/// and the current connection fences remain owned by Game and the real directory.</summary>
internal static class LocalRaidSharedProjection
{
    public static byte[] Party(LocalSharedRaidParty party,RouteContext recipient)
    {
        byte channel=LocalActorProjection.Channel(recipient);
        if(party.ChannelId!=channel)throw new ProtocolException("Shared party is outside the actual recipient channel");
        if(recipient.Client110Bridge)
        {
            var titleBytes=party.TitleBytes.ToArray();
            if(titleBytes.AsSpan().Contains((byte)0))
                throw new ProtocolException("110CN raid party N9 requires original non-NUL title bytes");
            byte group=(byte)Client110ChannelDirectoryPackets.DefaultServerGroup;
            var leader=party.Members.Single(member=>member.Identity==party.Leader);
            var detail=new LocalOculusPartySelfView(9999,party.Index,group,channel,leader.Slot,leader.Identity.Uid,
                party.DungeonIndex,party.Difficulty,0,0,0,new(0,0,0),
                new(0,0,4,0,0,0,0,0,0,0,0,0,0,0,0),new(0,0,0,0,0,0,0),new(0,leader.Slot,0,0,0,0,0,0,0))
                {TitleBytes=titleBytes};
            var members110=party.Members.Select(member=>new LocalPartyMemberView(member.Slot,member.Identity.Uid,new(0,0,0,0,0,0,0))).ToArray();
            Client110PartyFatigueRow[]? fatigues=null;
            var online=(recipient.OnlinePeers?.Invoke()??[]).Append(recipient).DistinctBy(p=>p.Session).ToArray();
            if(online.Length>0)
            {
                var now=DateTimeOffset.UtcNow;
                var list=new List<Client110PartyFatigueRow>(party.Members.Length);
                bool allResolved=true;
                foreach(var member in party.Members.OrderBy(m=>m.Slot))
                {
                    var peer=online.FirstOrDefault(p=>p.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id==member.Identity.Uid);
                    var selected=peer?.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                    if(selected is null)
                    {
                        allResolved=false;
                        break;
                    }
                    var refreshed=LocalProgressionRules.RefreshFatigue(selected.Gameplay.Progression,now);
                    ushort limit=refreshed.FatigueLimit;
                    ushort remaining=Math.Min(refreshed.Fatigue,limit);
                    list.Add(new(member.Slot,(ushort)(limit-remaining),limit));
                }
                if(allResolved&&list.Count==party.Members.Length)
                    fatigues=list.ToArray();
            }
            return Client110PartyPackets.Members110(detail,members110,leader.Slot,fatigues:fatigues);
        }
        var members=party.Members.Select(member=>new LocalRaidPartyMemberView(member.Slot,member.Identity.Uid,new(0,0,0,0,0,0,0))).ToArray();
        byte leaderSlot=party.Members.Single(member=>member.Identity==party.Leader).Slot;
        var view=new LocalRaidPartyView(9999,party.Index,0,channel,party.DungeonIndex,party.Difficulty,party.TitleBytes.ToArray(),
            new(0,0,0),new(0,0,4,0,0,0,0,0,0,0,0,0,0,0,0),members,new(0,leaderSlot,0,0,0,0,0,0,0));
        return LocalRaidPartyPackets.Roster(0,channel,view);
    }
    public static bool SameMetadata(LocalSharedRaid left,LocalSharedRaid right,bool client110=false)
        =>LocalRaidPackets.MetadataChanged(Metadata(left,client110),client110).AsSpan().SequenceEqual(LocalRaidPackets.MetadataChanged(Metadata(right,client110),client110));
    public static uint Id(LocalSharedRaid raid,bool client110=false)
        =>LocalRaidPackets.ComposeId(raid.Index,checked((byte)raid.ChannelId),
            client110?(byte)Client110ChannelDirectoryPackets.DefaultServerGroup:(byte)0);
    internal static bool ShowsClears(byte type,bool client110)=>type==6||client110&&type==7;
    internal static uint MemberClears(byte type,LocalRaidSharedParticipation participation,ushort uid,byte stage)
        =>participation.Clears(uid,stage,LocalRaidRewardRules.SourceCountScope(type)==LocalRaidRewardCountScope.Cumulative);
    public static LocalRaidMemberView Member(LocalSharedRaid raid,LocalSharedRaidMember member,
        OzmaSanitySnapshot? sanity=null,IEnumerable<LocalRaidSharedRun>? runs=null,bool client110=false,
        LocalRaidSharedParticipation? participation=null,byte stage=0)
    {
        uint rawAc=0,rawB0=0;byte rawB4=0;
        if(raid.RaidType==7&&sanity is not null&&sanity.Members.TryGetValue(member.Identity.Uid,out var gauge))
        {
            rawAc=(uint)Math.Max(0,gauge.Current);
            rawB0=(uint)Math.Max(0,gauge.Max);
            bool inChaos=gauge.Current<=0||runs?.Any(run=>run.Members.Any(row=>row.Identity.Uid==member.Identity.Uid
                &&row.PersonalScene is {Active:true,Kind:LocalRaidSharedPersonalSceneKind.NormalEgo or LocalRaidSharedPersonalSceneKind.SpecialEgo}))==true;
            rawB4=inChaos?(byte)1:(byte)0;
        }
        ushort location=raid.RaidType==3&&raid.Phase is (LocalRaidPhase.Preparing or LocalRaidPhase.Running)
            ?member.PreyLocation==0?(ushort)2:member.PreyLocation:ushort.MaxValue;
        bool showClears=ShowsClears(raid.RaidType,client110)&&participation is not null;
        uint cleared=showClears?MemberClears(raid.RaidType,participation!,member.Identity.Uid,stage):0;
        byte cleared8=cleared>byte.MaxValue?byte.MaxValue:(byte)cleared;
        ushort cleared16=cleared>ushort.MaxValue?ushort.MaxValue:(ushort)cleared;
        ushort raw7A=showClears?cleared16:location;
        byte serverGroup=client110?(byte)Client110ChannelDirectoryPackets.DefaultServerGroup:(byte)0;
        return new(member.Identity.Uid,serverGroup,LocalEntryPackets.EncodeCharacterName(member.Name),
            new(checked((sbyte)member.Job),member.GrowType,raid.RaidType==3?(byte)0:member.GroupNumber,
                0,0,255,member.Level,cleared8,0,0,0,0),[],new(member.PreySlotCode,raw7A,0),[],
            new(0,0,0,0,0,0,0,0,0,0,rawAc,rawB0,rawB4));
    }
    public static LocalRaidMetadataView Metadata(LocalSharedRaid raid,bool client110=false)
    {
        if(raid.ChannelId!=raid.ChannelType||!LocalRaidLobbyRules.MatchesRaidType(raid.RaidType,raid.ChannelType)
            ||LocalRaidLobbyRules.IsGuideChannel(raid.ChannelType)&&raid.Mode!=LocalRaidMode.Guide)
            throw new ProtocolException("Shared recruiting projection has an invalid raid channel");
        if(raid.Index==0||raid.Phase!=LocalRaidPhase.Recruiting
            ||raid.Members.IsDefaultOrEmpty||raid.Members.Length>64
            ||raid.Members.Select(member=>member.Identity.Uid).Distinct().Count()!=raid.Members.Length)
            throw new ProtocolException("Shared recruiting projection lacks its complete real roster");
        var leader=raid.Members.SingleOrDefault(member=>member.Identity==raid.Leader)
            ??throw new ProtocolException("Shared recruiting metadata has no real leader");
        return new(Id(raid,client110),raid.TitleBytes.ToArray(),raid.RaidType,0,255,0,
            new(raid.Mode==LocalRaidMode.Guide?(byte)1:(byte)0,raid.Mode==LocalRaidMode.Hard?(byte)1:(byte)0,0,0,0,0,0,0,raid.RecruitRoles,0,0,0),Member(raid,leader,client110:client110));
    }
    public static LocalRaidListRow[] Rows(IEnumerable<LocalSharedRaid> raids,bool client110=false)
        =>raids.Select(raid=>new LocalRaidListRow(Metadata(raid,client110),checked((byte)raid.Members.Length))).ToArray();
    public static LocalRaidMemberView[] Members(LocalSharedRaid raid,OzmaSanitySnapshot? sanity=null,
        IEnumerable<LocalRaidSharedRun>? runs=null,bool client110=false,
        LocalRaidSharedParticipation? participation=null,byte stage=0)
        =>raid.Members.Select(member=>Member(raid,member,sanity,runs,client110,participation,stage)).ToArray();
    public static LocalCharacterView Actor(LocalPlayerConnectionView subject)
    {
        var actor=LocalEntryModule.View(subject.Account.Selected??throw new ProtocolException("Peer info has no real selected character"));
        return subject.Channel.Position is {} point?actor with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
            X=point.X,Y=point.Y,Direction=point.Direction,AreaState=0}:actor;
    }
}
