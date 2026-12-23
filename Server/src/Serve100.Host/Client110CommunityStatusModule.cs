using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed class Client110CommunityStatusModule(LocalPartyWorld? parties,ILocalGuildStore? guilds) : IFrameHandler
{
    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        LocalCommunityStatusOutcome? result=null;
        var initial=context.Session.Snapshot;
        var account=initial.Get<LocalAccountSnapshot>();
        var actor=account?.Selected;
        LocalChatSpeakerIdentity? speaker=actor is null?null:new LocalChatSpeakerIdentity(
            account!.Account,account.Epoch,actor.Id,actor.Created,initial.Get<LocalChannelState>()?.SelectionGeneration);
        bool SameSelection()=>context.Session.Snapshot is {Active:true} live
            &&live.Get<LocalAccountSnapshot>() is {Phase:not LocalEntryPhase.Exited} current
            &&LocalEntryRules.Owns(current,context.Session.Id)
            &&(speaker?.Matches(current,live)??(current.Selected is null&&current.Account==account?.Account&&current.Epoch==account?.Epoch));
        byte[]? frame=null;
        if(actor is not null&&Client110SocialPackets.TryReadCommunityStatus(packet.Body,out byte state)
            &&(frame=TryNotice(actor.Name,state)) is not null)
        {
            var command=new LocalCommunityStatusCommand(state,context.NativeRequestPosition??packet.Sequence,context.NativeRequestIsNew??true)
            {
                Speaker=speaker
            };
            result=(await context.Session.SubmitAsync(command,token)).Outcome as LocalCommunityStatusOutcome;
        }
        var applied=result?.Applied;
        var snapshot=context.Session.Snapshot;
        if(applied is not null&&frame is not null&&snapshot.Get<LocalAccountSnapshot>()?.Selected?.Name==actor?.Name
            &&LocalCommunityStatus.Current(snapshot)==applied)
        {
            // The echo can wait on a busy socket. Do not resolve either end of an old
            // status frame against a replacement selection after it completes.
            var players=context.Players;
            var peers=result!.Changed?players?.CurrentPlayers():null;
            var party=peers is null?null:CaptureParty(context);
            var source=peers?.SingleOrDefault(p=>ReferenceEquals(p.Identity.Session,context.Session)
                &&LocalCommunityStatus.Current(p.Snapshot)==applied&&p.Account.Selected?.Name==actor?.Name);
            await SendGuardedAsync(context,frame,()=>SameSelection()
                &&LocalCommunityStatus.Current(context.Session.Snapshot)==applied,token);
            if(source is not null&&LocalCommunityStatus.Current(context.Session.Snapshot)==applied)
                await PublishAsync(context,players!,source,peers!,party,frame,applied.Value,token);
        }
        await SendGuardedAsync(context,PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
            applied is null?[0,3,0]:[1]),SameSelection,token);
        return new("Client110CommunityStatus"+(result?.Status??"Rejected"));
    }

    private static async ValueTask SendGuardedAsync(RouteContext context,byte[] frame,Func<bool> current,CancellationToken token)
    {
        if(!current())return;
        if(context.SendCompletedAsync is not {} send)
        {
            await context.SendAsync(frame,token);
            return;
        }
        try {await send(frame,current,token);}
        catch(LocalPlayerProjectionStaleException) {}
    }

    public IFrameHandler WrapEntry(IFrameHandler inner)=>new EntrySync(this,inner);

    private sealed class EntrySync(Client110CommunityStatusModule status,IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome is "LocalEntryTownReady" or "LocalEntryTownEntered" or "LocalEntrySpecialLobbyReady"
                &&context.Players is {} players&&players.TryGet(context.Session,out var receiver))
                await status.SynchronizeAsync(context,players,receiver,token);
            return result;
        }
    }

    private LocalPartyRoster? CaptureParty(RouteContext context)
        =>parties is not null&&LocalPartyIdentity.CaptureSelection(context.Session,context.ChannelId) is {} member
            ?parties.For(member):null;

    private async ValueTask PublishAsync(RouteContext context,LocalPlayerConnections players,LocalPlayerConnectionView source,
        IReadOnlyList<LocalPlayerConnectionView> peers,LocalPartyRoster? party,byte[] frame,byte value,CancellationToken token)
    {
        if(!players.TryGet(source.Identity.Session,out var current)||current.Identity!=source.Identity
            ||current.Account.Selected?.Name!=source.Account.Selected?.Name
            ||LocalCommunityStatus.Current(current.Snapshot)!=LocalCommunityStatus.Current(source.Snapshot))return;
        // A normal save can advance the lease revisions while the echo is in flight.
        var guildMembers=current.Account.Selected?.Gameplay.Guild?.Id==source.Account.Selected?.Gameplay.Guild?.Id
            ?await ReadGuildMembersAsync(current.Account,token):null;
        foreach(var peer in peers)
        {
            if(peer.Identity==source.Identity||!Related(source,peer,guildMembers,party))continue;
            if(context.OnlinePeer(peer.Identity.Session.Id) is not {Client110Bridge:true,TrySendProjection:{} send})continue;
            send([frame],()=>CurrentRelationship(players,source,peer,guildMembers,party,value),static ()=>{});
        }
    }

    private async ValueTask SynchronizeAsync(RouteContext context,LocalPlayerConnections players,LocalPlayerConnectionView receiver,
        CancellationToken token)
    {
        var party=CaptureParty(context);
        var guildMembers=await ReadGuildMembersAsync(receiver.Account,token);
        byte ownStatus=LocalCommunityStatus.Current(receiver.Snapshot)?.Value??LocalCommunityStatus.Online;
        byte[]? ownFrame=TryNotice(receiver.Account.Selected!.Name,ownStatus);
        foreach(var peer in players.CurrentPlayers())
        {
            if(peer.Identity==receiver.Identity)continue;
            byte value=LocalCommunityStatus.Current(peer.Snapshot)?.Value??LocalCommunityStatus.Online;
            if(Related(peer,receiver,guildMembers,party)&&TryNotice(peer.Account.Selected!.Name,value) is {} frame
                &&CurrentRelationship(players,peer,receiver,guildMembers,party,value))
                await SendGuardedAsync(context,frame,
                    ()=>CurrentRelationship(players,peer,receiver,guildMembers,party,value),token);
            if(ownFrame is not null&&Related(receiver,peer,guildMembers,party)
                &&context.OnlinePeer(peer.Identity.Session.Id) is {Client110Bridge:true,TrySendProjection:{} send})
                send([ownFrame],()=>CurrentRelationship(players,receiver,peer,guildMembers,party,ownStatus),static ()=>{});
        }
    }

    private bool CurrentRelationship(LocalPlayerConnections players,LocalPlayerConnectionView source,LocalPlayerConnectionView receiver,
        HashSet<ushort>? guildMembers,LocalPartyRoster? party,byte value)
    {
        var currentPeers=players.CurrentPlayers();
        var current=currentPeers.SingleOrDefault(peer=>peer.Identity==source.Identity);
        var target=currentPeers.SingleOrDefault(peer=>peer.Identity==receiver.Identity);
        if(current is null||target is null)return false;
        // A roster read for the original guild cannot certify another guild.
        if(current.Account.Selected?.Gameplay.Guild?.Id!=source.Account.Selected?.Gameplay.Guild?.Id
            ||target.Account.Selected?.Gameplay.Guild?.Id!=receiver.Account.Selected?.Gameplay.Guild?.Id)
            guildMembers=null;
        return (LocalCommunityStatus.Current(current.Snapshot)?.Value??LocalCommunityStatus.Online)==value
            &&current.Account.Selected?.Name==source.Account.Selected?.Name&&Related(current,target,guildMembers,party);
    }

    private bool Related(LocalPlayerConnectionView source,LocalPlayerConnectionView target,HashSet<ushort>? guildMembers,
        LocalPartyRoster? party)
    {
        if(Client110FriendModule.Follows(target.Account,source.Account))return true;
        uint? guild=source.Account.Selected?.Gameplay.Guild?.Id;
        if(guild is >0&&guild==target.Account.Selected?.Gameplay.Guild?.Id
            &&guildMembers is not null&&guildMembers.Contains(source.Identity.Uid)&&guildMembers.Contains(target.Identity.Uid))return true;
        if(parties is null||party is null||source.Identity.ChannelId!=target.Identity.ChannelId
            ||LocalPartyIdentity.CaptureSelection(source.Identity.Session,source.Identity.ChannelId) is not {} sourceParty
            ||LocalPartyIdentity.CaptureSelection(target.Identity.Session,target.Identity.ChannelId) is not {} targetParty)return false;
        // Leave and rejoin can preserve the party ID, generation and both character selections.
        if(parties.For(sourceParty) is not {} current||current.Generation!=party.Generation)return false;
        bool Retained(LocalPartyIdentity identity)=>party.Members.Any(original=>original.Identity==identity
            &&current.Members.Any(member=>ReferenceEquals(member,original)));
        return Retained(sourceParty)&&Retained(targetParty);
    }

    private async ValueTask<HashSet<ushort>?> ReadGuildMembersAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        if(guilds is null||account.Selected?.Gameplay.Guild is null)return null;
        try {return (await guilds.ReadGuildChatMembersAsync(account,token)).ToHashSet();}
        catch(Exception error) when(error is LocalEntryLeaseException or LocalEntryPersistenceException or InvalidDataException)
        {return null;}
    }

    private static byte[]? TryNotice(string name,byte status)
    {
        try
        {
            return PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,Client110SocialPackets.CommunityStatusNoticeOpcode,0,
                Client110SocialPackets.CommunityStatusNotice((byte)Client110ChannelDirectoryPackets.DefaultServerGroup,name,status));
        }
        catch(ProtocolException){return null;}
    }
}
