using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyModule
{
    private async ValueTask<RouteResult> SearchAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var request=context.Client110Bridge
            ?Client110PartyPackets.ReadSearch110(packet.Body)
            :LocalPartySearchPackets.Read(packet.Body);
        // C1396 repeats the character UID but cannot distinguish a later selection of that character.
        var requester=context.Client110Bridge?CaptureScope(context.Session,context.ChannelId):null;
        var identity=await Authorize(context,token);
        bool validGroup=context.Client110Bridge
            ?request.Group is 0 or (ushort)Client110ChannelDirectoryPackets.DefaultServerGroup
            :request.Group==0;
        bool client110SpecialParty=context.Client110Bridge&&identity is not null
            &&LocalSpecialChannelRules.IsClient110PartyChannel(identity.RaidChannel);
        bool validCharacter=identity is not null&&(!context.Client110Bridge||identity==requester)
            &&request.Requester==identity.Character
            &&(client110SpecialParty?request.Character is 0||request.Character==identity.Character:request.Character==identity.Character);
        bool validQuery=client110SpecialParty
            ?request is {Kind:1,Sort:<=4,Direction:<=1,MyChannel:<=1,ReadyOnly:<=1,Roles:<=7}
            :request is {Kind:1,Raw0:0,Raw1:0,Raw2:-1,Sort:<=4,Direction:<=1,MyChannel:<=1,ReadyOnly:<=1,Roles:<=7};
        bool validChannel=identity is not null&&(client110SpecialParty
            ?request.Channel==0||request.Channel==identity.Channel
            :request.Channel==identity.Channel);
        bool allowClient110SemiRaidSearch=client110SpecialParty
            ||(context.Client110Bridge&&identity is {RaidChannel:0,SemiRaidType:0,EvildomChallenge:false});
        bool validSemiRaid=identity is not null&&(allowClient110SemiRaidSearch
            ?request.SemiRaidType<=21
            :request.SemiRaidType==LocalPartyWorld.SearchType(identity));
        if(identity is null||!context.NativePartyNotices||!context.NativeChannelInformation
            ||context.TrySendBatch is null||!validCharacter||!validGroup||!validQuery||!validChannel||!validSemiRaid)
        {
            await Reply(context,packet.Opcode,packet.Sequence,LocalPartySearchPackets.Reply(false),token);
            return new("LocalPartySearchRejected");
        }
        byte effectiveRoles=context.Client110Bridge&&request.Roles==0?(byte)7:request.Roles;
        var result=world.SearchParties(identity,new(request.Page,request.Sort,request.Direction!=0,
            request.ReadyOnly!=0,effectiveRoles,request.TitleBytes.ToImmutableArray()));
        var frames=new List<byte[]>();
        // List rows use same-channel UID references. Supply real leader names
        // even when the leader is in a different lobby area; no N11/transport.
        foreach(var party in result.Parties)
        {
            var leader=party.Members.Single(member=>member.Identity.Session.Id==party.Leader).Identity;
            if(leader.Session==context.Session)continue;
            var snapshot=leader.Session.Snapshot;var character=snapshot.Get<LocalAccountSnapshot>()?.Selected;
            if(character is not null)frames.Add(Frame(2,LocalActorProjection.Mode0(context,snapshot,ActorView(snapshot,character))));
        }
        frames.Add(Frame(9,LocalPartySearchPackets.List(result.Pages,result.Parties.Select(party=>RosterBody(party,identity.Channel,context.Client110Bridge)).ToArray())));
        // The required ACK retains its request sequence and cannot be dropped
        // by the refresh guard. At most30 leader frames plus one N9 fit the pump.
        await Reply(context,packet.Opcode,packet.Sequence,LocalPartySearchPackets.Reply(true),token);
        bool queued=context.TrySendBatch(frames,()=>world.SearchCurrent(identity,result));
        return new(queued?"LocalPartySearchQueued":"LocalPartySearchStale");
    }
}
