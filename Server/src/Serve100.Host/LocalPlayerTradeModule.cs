using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Coordinates two existing session owners; quotes never remove durable assets.</summary>
public sealed partial class LocalPlayerTradeModule(ILocalSocialTransferStore store,ILocalPlayerMailPolicy policy,TimeProvider? clock=null)
{
    private readonly TimeProvider _clock=clock??TimeProvider.System;
    private const long LifetimeSeconds=120;
    private long Now=>_clock.GetUtcNow().ToUnixTimeSeconds();
    private sealed class Rejected(string reason,bool showNotice=false) : Exception(reason)
    {
        public bool ShowNotice=>showNotice;
    }
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        var routes=inner.ToArray();
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
                ?new(route.Key,new Handler(this,route.Value)):route;
        foreach(ushort opcode in new ushort[]{10,11,19,24})
        {
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,opcode);
            if(!routes.Any(r=>r.Key==key))yield return new(key,new Handler(this,null));
        }
    }
    private sealed class Handler(LocalPlayerTradeModule module,IFrameHandler? inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool isTradePeerOpcode=packet.Class==1&&packet.Opcode is 10 or 11&&packet.Body.Length>=3&&packet.Body[2]==1;
            bool adapting=packet.Class==1&&(isTradePeerOpcode||packet.Opcode==24);
            try
            {
                if(packet.Class==1)
                {
                    if(packet.Opcode==10&&isTradePeerOpcode&&LocalPlayerTradePackets.ReadInvite(packet.Body) is {Mode:1} invite)
                        return await module.InviteAsync(packet,context,invite,token);
                    if(packet.Opcode==11&&isTradePeerOpcode&&LocalPlayerTradePackets.ReadResponse(packet.Body) is {Mode:1} response)
                        return await module.ResponseAsync(packet,context,response,token);
                    if(packet.Opcode==19&&TryReadTradeMove(packet.Body,out var move))
                    {
                        adapting=true;
                        return await module.MoveAsync(packet,context,move,token);
                    }
                    if(packet.Opcode==24)return await module.StateAsync(packet,context,LocalPlayerTradePackets.ReadState(packet.Body),token);
                }
                if(context.Session.Snapshot.Get<LocalPlayerTradeState>() is {Active:true} active)
                {
                    // Routine connection, chat, read-only nearby-player menu (C10 kind=15) and 110CN passive reports keep the trade window alive.
                    bool isNearbyMenuQuery=packet.Class==1&&packet.Opcode==10&&packet.Body.Length>=3&&packet.Body[2]==15;
                    bool background=isNearbyMenuQuery
                        ||packet.Opcode is 2 or 8 or 17 or 35 or 101 or 416 or 623 or 1715 or 1929 or 1930
                        ||LocalClientReportModule.Opcodes.Contains(packet.Opcode)
                        ||LocalInformNoticeModule.Opcodes.Contains(packet.Opcode)
                        ||context.Client110Bridge&&(Client110BridgeModule.ObservedNoReplyOpcodes.Contains(packet.Opcode)
                            ||packet.Opcode==Client110PreferencePackets.UiLayoutSaveOpcode
                            ||packet.Opcode is 140 or 415 or 666 or 798 or 1438 or 1526 or 1527 or 1528 or 1529 or 1531 or 1676 or 1786 or 1841 or 1842 or 1907 or 2078 or Client110PartyPackets.ConnectReportOpcode or Client110PartyPackets.ExpandingPartyUserInfoOpcode);
                    if(!background||module.LivePeer(context,active) is null)
                        await module.CancelAsync(context,active.TradeId,token);
                }
                adapting=false;
                return inner is null?new("LocalPlayerTradeIgnored"):await inner.HandleAsync(packet,context,token);
            }
            catch(Exception ex) when(adapting&&(ex is Rejected||ex is ProtocolException&&!ReferenceEquals(context.Session.UncertainCommit?.Cause,ex)))
            {
                byte[] body=packet.Opcode switch
                {
                    10 or 11=>LocalPlayerTradePackets.PeerRejected(2,1),
                    19=>context.Client110Bridge
                        ?LocalAssetsPackets.MoveRejected110(packet.Body.Length>0?packet.Body[0]:(byte)0,packet.Body.Length>11?packet.Body[11]:(byte)4)
                        :LocalAssetsPackets.MoveRejected(packet.Body.Length>0?packet.Body[0]:(byte)0,packet.Body.Length>11?packet.Body[11]:(byte)4),
                    _=>LocalPlayerTradePackets.StateRejected(2)
                };
                var ack=Frame(packet.Opcode,body,packet.Sequence,1);
                if(ex is Rejected {ShowNotice:true})
                    await SendFrames(context,[ack,Frame(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(ex.Message),packet.Sequence)],token);
                else await SendFrames(context,[ack],token);
                await context.RecordResultAsync("LocalPlayerTradeRejected",ex.Message);
                return new("LocalPlayerTradeRejected",ex.Message);
            }
        }
    }
    private static bool TryReadTradeMove(ReadOnlySpan<byte> body,out EquipmentMoveRequest move)
    {
        try
        {
            var parsed=LocalAssetsPackets.ReadMove(body);
            if(parsed.SourceList==4||parsed.DestinationList==4){move=parsed;return true;}
        }
        catch(ProtocolException) { }
        move=default!;
        return false;
    }
    private static bool IsTradableSpecialChannel(int channelId)=>LocalSpecialChannelRules.Find(channelId) is not null;
    private static uint ClampWireGold(long gold)=>(uint)Math.Clamp(gold,0L,int.MaxValue);
    private static LocalAccountSnapshot Account(SessionSnapshot snapshot)
        =>snapshot.Get<LocalAccountSnapshot>()??throw new Rejected("Player trade account is unavailable");
    private static LocalAssetsSnapshot Assets(SessionSnapshot snapshot)
        =>snapshot.Get<LocalAssetsSnapshot>()??throw new Rejected("Player trade inventory is unavailable");
    private static void Require(bool valid,string reason){if(!valid)throw new Rejected(reason);}
    private bool Eligible(RouteContext context,SessionSnapshot snapshot)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();var character=account?.Selected;
        if(!snapshot.Active||account is null||account.OwnerGuid!=context.Session.Id
            ||character is not {Id:>0 and <ushort.MaxValue}||character.Gameplay.Progression.Hp<=0)
            return false;
        if(snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||snapshot.Get<LocalFateState>()?.Current(account)==true
            ||snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account))
            return false;
        if(IsTradableSpecialChannel(context.ChannelId)
            &&account.Phase is LocalEntryPhase.Selected or LocalEntryPhase.TownReady
            &&snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,Ready:true,PendingPlacement:false,Position:not null})
            return true;
        return LocalPartyAuthority.Ready(snapshot)&&account.Phase==LocalEntryPhase.TownReady;
    }
    private RouteContext? LivePeer(RouteContext context,LocalPlayerTradeState trade)
    {
        var snapshot=context.Session.Snapshot;
        if(!Eligible(context,snapshot)||!trade.Current(Account(snapshot))||trade.ExpiresAt<=Now)return null;
        var peer=context.OnlinePeer(trade.PeerSession);if(peer is null)return null;
        var other=peer.Session.Snapshot;var opposite=other.Get<LocalPlayerTradeState>();
        return Eligible(peer,other)&&opposite is {Active:true}&&opposite.TradeId==trade.TradeId&&opposite.PeerSession==context.Session.Id
            &&opposite.Current(Account(other))&&opposite.Character==trade.PeerCharacter&&SamePlace(context,snapshot,Account(snapshot),peer,other,Account(other))?peer:null;
    }
    private async Task<LocalSocialOwners> ReservePeerAsync(RouteContext context,RouteContext peer,CancellationToken token)
    {
        var owners=await LocalSocialOwners.TryAcquirePeerAsync(context,peer,token);
        if(owners is not null)return owners;
        if(context.Session.Snapshot.Get<LocalPlayerTradeState>() is {Active:true} trade&&trade.PeerSession==peer.Session.Id)
            await CancelAsync(context,trade.TradeId,token);
        throw new Rejected("Player trade peer disconnected");
    }
    private static bool SamePlace(RouteContext left,SessionSnapshot firstSnap,LocalAccountSnapshot first,RouteContext right,SessionSnapshot secondSnap,LocalAccountSnapshot second)
    {
        if(left.ChannelId!=right.ChannelId)return false;
        if(IsTradableSpecialChannel(left.ChannelId)
            &&firstSnap.Get<LocalChannelState>()?.Position is {} p1
            &&secondSnap.Get<LocalChannelState>()?.Position is {} p2)
        {
            // 特殊频道除未央(Town 79)外，Area 0 均为赛丽亚私房，禁止隔空发起面对面交易。
            if(p1.Area==0&&p1.Town!=79||p2.Area==0&&p2.Town!=79)return false;
            return LocalTownVisibility.SharedArea(p1.Town,p1.Area,p2.Town,p2.Area);
        }
        return LocalTownVisibility.SharedArea(first.Selected!.Town,first.Selected.Area,second.Selected!.Town,second.Selected.Area);
    }
    private async Task<LocalSocialParticipant> ReadAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        try
        {
            var read=await store.ReadSocialParticipantAsync(account,token);
            Require(LocalAssetsRules.SameAccountFacts(account,read.Account),"Player trade persistent account changed");
            LocalAssetsRules.Validate(read.Assets??throw new Rejected("Player trade durable inventory is missing"),read.Account);
            return read;
        }
        catch(Exception ex) when(ex is LocalEntryLeaseException or LocalEntryPersistenceException or InvalidDataException)
        {throw new Rejected("Player trade owner could not be revalidated: "+ex.GetType().Name);}
    }
    private static (string Account,Guid Owner,long Epoch,ushort? Character,long? Selection) InviteIdentity(SessionSnapshot snapshot)
    {
        var account=Account(snapshot);
        return (account.Account,account.OwnerGuid,account.Epoch,account.Selected?.Id,snapshot.Get<LocalChannelState>()?.SelectionGeneration);
    }
    private async ValueTask<RouteResult> InviteAsync(WirePacket packet,RouteContext context,LocalPlayerTradeInviteRequest request,CancellationToken token)
    {
        var inviter=InviteIdentity(context.Session.Snapshot);
        var candidates=context.OnlinePeers?.Invoke().Where(p=>p.Session!=context.Session&&p.ChannelId==context.ChannelId)
            .Select(p=>(Peer:p,Snapshot:p.Session.Snapshot))
            .Where(p=>p.Snapshot.Active&&p.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id==request.TargetId).Take(2).ToArray()??[];
        if(candidates.Length!=1)throw new Rejected("对方当前不在线或不在同一频道。",showNotice:true);
        var peer=candidates[0].Peer;
        var target=InviteIdentity(candidates[0].Snapshot);
        await using var owners=await ReservePeerAsync(context,peer,token);
        var first=owners.Snapshot(context);var second=owners.Snapshot(peer);var account=Account(first);var other=Account(second);
        if(InviteIdentity(first)!=inviter||InviteIdentity(second)!=target)
            throw new Rejected("交易双方的角色已变更，请重新发起交易。",showNotice:true);
        if(account.Account==other.Account)throw new Rejected("同一账号下的角色无法进行面对面交易。",showNotice:true);
        if(!Eligible(context,first)||!Eligible(peer,second)||!SamePlace(context,first,account,peer,second,other))
            throw new Rejected("双方需处于同一城镇公共区域且不在副本中才能交易。",showNotice:true);
        if(first.Get<LocalPlayerTradeState>() is {Active:true}||second.Get<LocalPlayerTradeState>() is {Active:true})
            throw new Rejected("当前已有进行中的交易，请稍后再试。",showNotice:true);
        await ReadAsync(account,token);await ReadAsync(other,token);
        var id=Guid.NewGuid();var expiry=checked(Now+LifetimeSeconds);
        var left=new LocalPlayerTradeState(id,account.OwnerGuid,account.Epoch,account.Selected!.Id,peer.Session.Id,other.Selected!.Id,expiry,true,false,[]);
        var right=new LocalPlayerTradeState(id,other.OwnerGuid,other.Epoch,other.Selected.Id,context.Session.Id,account.Selected.Id,expiry,false,false,[]);
        var toSelf=new[]{Frame(2,Actor(context,peer,other),packet.Sequence),Frame(10,LocalPlayerTradePackets.RequestAccepted(),packet.Sequence,1)};
        var toPeer=new[]{Frame(2,Actor(peer,context,account),packet.Sequence),Frame(7,LocalPlayerTradePackets.Invitation(account.Selected.Id,ClampWireGold(Assets(first).Gold)),packet.Sequence)};
        Publish(owners,(context,Effect("Invited",left)),(peer,Effect("Invited",right)),token);
        await SendBoth(context,toSelf,peer,toPeer,token);return new("LocalPlayerTradeInvited");
    }
    private async ValueTask<RouteResult> ResponseAsync(WirePacket packet,RouteContext context,LocalPlayerTradeResponseRequest request,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalPlayerTradeState>() is not {Active:true} current)throw new Rejected("Player trade invitation is absent");
        var peer=LivePeer(context,current);
        if(peer is null){await CancelAsync(context,current.TradeId,token);throw new Rejected("Player trade invitation expired or moved");}
        await using var owners=await ReservePeerAsync(context,peer,token);
        var (trade,opposite)=Pair(owners,context,peer,current.TradeId);
        Require(!trade.Initiator&&request.TargetId==trade.PeerCharacter,"Player trade reply is for another invitation");
        if(request.RefusalCode is LocalPlayerTradePackets.ManualRefusalCode or LocalPlayerTradePackets.AutoRefusalCode)
        {
            // ACK11 and N8 mode1 initialize the native trade manager. Both manual
            // 0x85 and 110CN auto-reject 0x13 must close the invitation without using them.
            var ownFrames=CancelFrames(context.Client110Bridge,owners.Snapshot(context),trade,packet.Sequence).Prepend(Frame(11,LocalPlayerTradePackets.PeerRejected(2,1),packet.Sequence,1)).ToArray();
            var peerFrames=CancelFrames(peer.Client110Bridge,owners.Snapshot(peer),opposite,packet.Sequence);
            if(request.RefusalCode==LocalPlayerTradePackets.AutoRefusalCode)
                peerFrames=[..peerFrames,Frame(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("对方已开启拒绝交易设置。"),packet.Sequence)];
            Publish(owners,(context,Effect("Declined",trade with {Active=false})),(peer,Effect("Declined",opposite with {Active=false})),token);
            await SendBoth(context,ownFrames,peer,peerFrames,token);return new("LocalPlayerTradeDeclined");
        }
        Require(!trade.Accepted&&!opposite.Accepted,"Player trade invitation has already been accepted");
        var account=Account(owners.Snapshot(context));var other=Account(owners.Snapshot(peer));var responding=await ReadAsync(account,token);await ReadAsync(other,token);
        var self=new[]{Frame(2,Actor(context,peer,other),packet.Sequence),Frame(11,LocalPlayerTradePackets.ResponseAccepted(trade.PeerCharacter),packet.Sequence,1)};
        var remote=new[]{Frame(2,Actor(peer,context,account),packet.Sequence),Frame(8,LocalPlayerTradePackets.ResponseNotice(trade.Character,1,ClampWireGold(responding.Assets!.Gold)),packet.Sequence)};
        Pair(owners,context,peer,current.TradeId);
        var renewed=checked(Now+LifetimeSeconds);
        Publish(owners,(context,Effect("Accepted",trade with {Accepted=true,ExpiresAt=renewed})),(peer,Effect("Accepted",opposite with {Accepted=true,ExpiresAt=renewed})),token);
        await SendBoth(context,self,peer,remote,token);return new("LocalPlayerTradeAccepted");
    }
    private (LocalPlayerTradeState,LocalPlayerTradeState) Pair(LocalSocialOwners owners,RouteContext context,RouteContext peer,Guid id)
    {
        var first=owners.Snapshot(context);var second=owners.Snapshot(peer);
        var trade=first.Get<LocalPlayerTradeState>();var other=second.Get<LocalPlayerTradeState>();
        Require(Eligible(context,first)&&Eligible(peer,second)&&trade is {Active:true}&&other is {Active:true}
            &&trade.TradeId==id&&other.TradeId==id&&trade.PeerSession==peer.Session.Id&&other.PeerSession==context.Session.Id
            &&trade.PeerCharacter==other.Character&&other.PeerCharacter==trade.Character&&trade.Current(Account(first))&&other.Current(Account(second))
            &&trade.ExpiresAt>Now&&other.ExpiresAt>Now&&SamePlace(context,first,Account(first),peer,second,Account(second)),"Player trade identity, location or deadline changed");
        return(trade!,other!);
    }
    private async ValueTask<RouteResult> MoveAsync(WirePacket packet,RouteContext context,EquipmentMoveRequest request,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalPlayerTradeState>() is not {Active:true,Accepted:true} current)throw new Rejected("Player trade has not been accepted");
        var peer=LivePeer(context,current);
        if(peer is null){await CancelAsync(context,current.TradeId,token);throw new Rejected("Player trade is no longer live");}
        await using var owners=await ReservePeerAsync(context,peer,token);
        var (trade,other)=Pair(owners,context,peer,current.TradeId);
        Require(trade.Accepted&&other.Accepted&&trade.Stage==0,"Registered player trade offers cannot change");
        var account=Account(owners.Snapshot(context));var durable=await ReadAsync(account,token);var assets=Assets(owners.Snapshot(context));
        Require(LocalItemRules.SameAssets(durable.Assets!,assets),"Player trade inventory changed");
        byte[] preview;ushort destination=request.DestinationSlot;uint count=request.Count;var next=trade;
        if(request.SourceList==0&&request.DestinationList==4&&request.SourceSlot==0)
        {
            Require(request.SourceInstance==0&&request.DestinationSlot==0&&request.Count<=int.MaxValue&&request.Count<=assets.Gold,"Player trade gold quotation is invalid");
            next=trade with {Gold=request.Count};
            preview=peer.Client110Bridge?LocalPlayerTradePackets.GoldOffer110(request.Count):LocalPlayerTradePackets.GoldOffer(request.Count);
        }
        else if(request.SourceList is 0 or 47 or 48&&request.DestinationList==4)
        {
            Require(request.Count>0,"Player trade quantity is empty");
            var source=LocalItemRules.All(assets).SingleOrDefault(r=>r.Location==request.SourceList&&r.Slot==request.SourceSlot);
            Require(source is not null&&source.Template.TemplateId==request.SourceInstance,"Player trade source item changed");
            if(LocalPlayerTradeRules.OfferRejection(assets,source!,count,policy,Now) is {} reason)throw new Rejected(reason,showNotice:true);
            var repeated=trade.Offers.SingleOrDefault(o=>o.Source.InstanceId==source!.InstanceId);
            // Native C19 sends slot 0 for automatic item placement. Gold uses the separate source-slot-0 branch above.
            if(destination is 0 or ushort.MaxValue)
                destination=repeated?.TradeSlot??Enumerable.Range(3,9).Select(n=>(ushort)n).FirstOrDefault(n=>trade.Offers.All(o=>o.TradeSlot!=n));
            Require(destination is >=3 and <=11,"Player trade has no free offer slot");
            Require(repeated is null||repeated.TradeSlot==destination&&repeated.Count==count&&LocalItemRules.Same(repeated.Source,source!),"Player trade source is already quoted");
            Require(trade.Offers.All(o=>o.TradeSlot!=destination||ReferenceEquals(o,repeated)),"Player trade destination is occupied");
            // A second successful move ACK would subtract the source quantity
            // from the native bag twice. Keep the exact quote and reject the replay.
            Require(repeated is null,"Player trade source quotation is already installed");
            next=trade with {Offers=trade.Offers.Add(new(destination,source!,count))};
            preview=Preview(new(destination,source!,count),peer.Client110Bridge);
        }
        else if(request.SourceList==4&&request.DestinationList is 0 or 47 or 48)
        {
            if(request.SourceSlot==0)
            {
                Require(request.DestinationList==0&&request.SourceInstance==0&&destination==0,"Player trade gold return is invalid");
                next=trade with {Gold=0};
                preview=peer.Client110Bridge?LocalPlayerTradePackets.GoldOffer110(0):LocalPlayerTradePackets.GoldOffer(0);
                count=checked((uint)trade.Gold);
            }
            else
            {
                var offer=trade.Offers.SingleOrDefault(o=>o.TradeSlot==request.SourceSlot);
                if(offer is not null&&destination is 0 or ushort.MaxValue&&request.DestinationList==offer.Source.Location)
                    destination=offer.Source.Slot;
                Require(offer is not null&&offer.Source.Template.TemplateId==request.SourceInstance&&request.DestinationList==offer.Source.Location&&destination==offer.Source.Slot
                    &&(count==0||count==offer.Count),"Player trade item return must use its original slot and complete quote");
                next=trade with {Offers=trade.Offers.Remove(offer!)};
                preview=peer.Client110Bridge?LocalPlayerTradePackets.OfferRemoved110(request.SourceSlot):LocalPlayerTradePackets.OfferRemoved(request.SourceSlot);
                count=offer!.Count;
            }
        }
        else throw new Rejected("Player trade only supports ordinary inventory quotation and return");
        var ack=LocalAssetsPackets.MoveAccepted(request.SourceList,request.SourceSlot,count,request.DestinationList,destination);
        Pair(owners,context,peer,current.TradeId);
        var renewed=checked(Now+LifetimeSeconds);
        Publish(owners,(context,Effect("Quoted",next with {ExpiresAt=renewed})),(peer,Effect("PeerQuoted",other with {ExpiresAt=renewed})),token);
        await SendBoth(context,[Frame(19,ack,packet.Sequence,1)],peer,[Frame(15,preview,packet.Sequence)],token);
        return new("LocalPlayerTradeQuoted");
    }
    private async ValueTask<RouteResult> StateAsync(WirePacket packet,RouteContext context,byte state,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalPlayerTradeState>() is not {Active:true} current)throw new Rejected("Player trade is absent");
        if(state==2){await CancelAsync(context,current.TradeId,token);await Send(context,24,LocalPlayerTradePackets.StateAccepted(),packet.Sequence,1,token);return new("LocalPlayerTradeCancelled");}
        var peer=LivePeer(context,current);
        if(peer is null){await CancelAsync(context,current.TradeId,token);throw new Rejected("Player trade expired or moved");}
        await using var owners=await ReservePeerAsync(context,peer,token);
        var (trade,other)=Pair(owners,context,peer,current.TradeId);Require(trade.Accepted&&other.Accepted,"Player trade was not accepted");
        Require(state is 5 or 1 or 3,"Player trade state is unsupported");
        Require(state==trade.Stage||state==5&&trade.Stage==0||state==1&&trade.Stage==5&&other.Stage is 5 or 1 or 3
            ||state==3&&trade.Stage==1&&other.Stage is 1 or 3,"Player trade transition is out of order");
        var next=trade with {Stage=state};
        if(state==3)
        {
            try
            {
                LocalPlayerTradeProof.RequireUnexpired(trade.Offers,other.Offers,Now);
                if(state!=trade.Stage&&other.Stage==3)return await CompleteAsync(packet,context,peer,owners,next,other,token);
            }
            catch(LocalPlayerTradeItemExpiredException expired)
            {
                await owners.DisposeAsync();
                await CancelAsync(context,trade.TradeId,token,expired.Message);
                throw new Rejected(expired.Message,true);
            }
        }
        if(state==trade.Stage)
        {await owners.ReleaseReservationsAsync();await Send(context,24,LocalPlayerTradePackets.StateAccepted(),packet.Sequence,1,token);return new("LocalPlayerTradeStateReplay");}
        var own=new List<byte[]>{Frame(24,LocalPlayerTradePackets.StateAccepted(),packet.Sequence,1)};
        var remote=new List<byte[]>();
        if(state!=3)
        {
            // Both windows track registration and confirmation by character ID.
            // Final consent stays private until the second participant commits.
            var notice=Frame(17,LocalPlayerTradePackets.StateNotice(trade.Character,state),packet.Sequence);
            own.Add(notice);
            remote.Add(notice);
        }
        if(state==5&&other.Stage==5)
        {own.Add(Frame(LocalPlayerTradePackets.RegistrationFinishedOpcode,LocalPlayerTradePackets.RegistrationFinished(),packet.Sequence));remote.Add(Frame(LocalPlayerTradePackets.RegistrationFinishedOpcode,LocalPlayerTradePackets.RegistrationFinished(),packet.Sequence));}
        var renewed=checked(Now+LifetimeSeconds);
        Publish(owners,(context,Effect("StateChanged",next with {ExpiresAt=renewed})),(peer,Effect("PeerStateChanged",other with {ExpiresAt=renewed})),token);
        await SendBoth(context,own,peer,remote,token);return new("LocalPlayerTradeStateChanged");
    }
    private async ValueTask<RouteResult> CompleteAsync(WirePacket packet,RouteContext context,RouteContext peer,LocalSocialOwners owners,LocalPlayerTradeState trade,LocalPlayerTradeState other,CancellationToken token)
    {
        var first=await ReadAsync(Account(owners.Snapshot(context)),token);var second=await ReadAsync(Account(owners.Snapshot(peer)),token);
        Require(LocalItemRules.SameAssets(first.Assets!,Assets(owners.Snapshot(context)))&&LocalItemRules.SameAssets(second.Assets!,Assets(owners.Snapshot(peer))),"Player trade inventory changed before completion");
        LocalSocialTransferPlan plan;
        long now=Now;
        LocalPlayerTradeProof.RequireUnexpired(trade.Offers,other.Offers,now);
        try {plan=LocalPlayerTradeRules.Plan(first,second,new(trade.TradeId,trade.Offers,other.Offers,trade.Gold,other.Gold,now,AllowSpecialLobby:IsTradableSpecialChannel(context.ChannelId)),policy);}
        catch(InvalidDataException ex)
        {
            string notice=TranslateCompletionRejection(ex.Message);
            await owners.DisposeAsync();
            await CancelAsync(context,trade.TradeId,token,notice);
            throw new Rejected(notice,showNotice:true);
        }
        IPreparedLocalSocialTransferWrite prepared;
        try {prepared=await store.PrepareSocialTransferAsync(plan,token);}
        catch(Exception ex) when(ex is LocalEntryLeaseException or LocalEntryPersistenceException or InvalidDataException){throw new Rejected("Player trade preparation failed: "+ex.GetType().Name);}
        byte[][] own,remote;
        using(prepared)
        {
            plan.Proof.ValidateMaterialized(plan,prepared);
            own=CompleteFrames(context.Client110Bridge,prepared.ProposedSender,prepared.ProposedSenderCharacter,trade.TradeId,packet.Sequence).Prepend(Frame(24,LocalPlayerTradePackets.StateAccepted(),packet.Sequence,1)).ToArray();
            remote=CompleteFrames(peer.Client110Bridge,prepared.ProposedRecipient,prepared.ProposedRecipientCharacter,trade.TradeId,packet.Sequence);
            var effects=new Dictionary<GameSession,CommandEffect>{{context.Session,Effect("Completed",prepared.ProposedSender.Account,prepared.ProposedSender.Assets!,trade with {Active=false})},{peer.Session,Effect("Completed",prepared.ProposedRecipient.Account,prepared.ProposedRecipient.Assets!,other with {Active=false})}};
            // A real durable read/prepare may outlast the quote deadline. Check
            // current time immediately before COMMIT, disposing the prepared
            // transaction on failure while both session barriers remain held.
            LocalPlayerTradeProof.RequireUnexpired(trade.Offers,other.Offers,Now);
            Pair(owners,context,peer,trade.TradeId);
            LocalPlayerTradeItemExpiredException? expired=null;
            var committed=owners.TryCommit(effects,()=>
            {
                try
                {
                    LocalPlayerTradeProof.RequireUnexpired(trade.Offers,other.Offers,Now);
                    prepared.Commit();
                    return true;
                }
                catch(LocalPlayerTradeItemExpiredException ex){expired=ex;return false;}
                catch(LocalEntryPersistenceException){return false;}
            },token);
            if(expired is not null)throw expired;
            if(committed is null){await owners.ReleaseReservationsAsync();throw new Rejected("Player trade durable transaction rolled back");}
        }
        await SendBoth(context,own,peer,remote,token);return new("LocalPlayerTradeCompleted");
    }
    private static byte[][] CompleteFrames(bool client110Bridge,LocalSocialParticipant participant,LocalCharacter character,Guid id,ushort sequence)
    {
        var receipt=character.Gameplay.PlayerTradeReceipts[id];
        var destinations=receipt.Destinations.Select(r=>new Serve100.Protocol.LocalPlayerTradeDestination(r.TradeSlot,r.Slot)).ToArray();
        return [Frame(18,LocalPlayerTradePackets.Complete(destinations),sequence),..InventoryFrames(client110Bridge,participant.Assets!,sequence,
            receipt.Given.Concat(receipt.Received))];
    }
    public ValueTask ClosedAsync(GameSession closed,IReadOnlyList<RouteContext> peers,CancellationToken token)
        =>ClosedAsync(closed,id=>peers.FirstOrDefault(peer=>peer.Session.Id==id),token);
    internal async ValueTask ClosedAsync(GameSession closed,Func<Guid,RouteContext?> findPeer,CancellationToken token)
    {
        var old=closed.Snapshot.Get<LocalPlayerTradeState>();if(old is not {Active:true})return;
        var peer=findPeer(old.PeerSession);if(peer is null||peer.Session.Id!=old.PeerSession||!peer.Session.Snapshot.Active)return;
        await using var owners=await LocalSocialOwners.AcquireAsync([peer],token);
        var snapshot=owners.Snapshot(peer);var trade=snapshot.Get<LocalPlayerTradeState>();
        if(trade is not {Active:true}||trade.TradeId!=old.TradeId||trade.PeerSession!=closed.Id)return;
        var frames=CancelFrames(peer.Client110Bridge,snapshot,trade,0);Publish(owners,(peer,Effect("PeerDisconnected",trade with {Active=false})),token);
        await SendFrames(peer,frames,token);
    }
    private async ValueTask CancelAsync(RouteContext context,Guid expected,CancellationToken token,string? peerReason=null)
    {
        var current=context.Session.Snapshot.Get<LocalPlayerTradeState>();if(current is not {Active:true}||current.TradeId!=expected)return;
        var peer=context.OnlinePeer(current.PeerSession);
        var pair=await LocalSocialOwners.TryAcquirePeerAsync(context,peer,token);
        await using var owners=pair??await LocalSocialOwners.AcquireAsync([context],token);
        var participants=peer is null||pair is null?new[]{context}:new[]{context,peer};
        var changes=new List<(RouteContext,CommandEffect)>();var frames=new List<(RouteContext,byte[][])>();
        foreach(var owner in participants)
        {
            var snapshot=owners.Snapshot(owner);var trade=snapshot.Get<LocalPlayerTradeState>();
            bool matching=trade is {Active:true}&&trade.TradeId==expected&&(owner==context?trade.PeerSession==current.PeerSession:trade.PeerSession==context.Session.Id);
            changes.Add((owner,matching?Effect("Cancelled",trade! with {Active=false}):Effect("CancellationIgnored")));
            if(matching)
            {
                var cancelled=CancelFrames(owner.Client110Bridge,snapshot,trade!,0);
                if(owner==peer&&peerReason is not null)cancelled=[..cancelled,Frame(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(peerReason),0)];
                frames.Add((owner,cancelled));
            }
        }
        Publish(owners,changes,token);await Task.WhenAll(frames.Select(f=>SendFrames(f.Item1,f.Item2,CancellationToken.None).AsTask()));
    }
    private static byte[][] CancelFrames(bool client110Bridge,SessionSnapshot snapshot,LocalPlayerTradeState trade,ushort sequence)
    {
        var rows=trade.Offers.Select(o=>new LocalPlayerTradeReturn(o.TradeSlot,o.Source.Location,o.Source.Slot)).ToList();
        if(trade.Gold>0)rows.Add(new(0,0,0));
        var frames=new List<byte[]>{Frame(16,LocalPlayerTradePackets.Cancel(rows),sequence)};
        if(snapshot.Get<LocalAccountSnapshot>() is {} account&&trade.Current(account)&&snapshot.Get<LocalAssetsSnapshot>() is {} assets)
            frames.AddRange(InventoryFrames(client110Bridge,assets,sequence,trade.Offers));
        return frames.ToArray();
    }
    private static IEnumerable<byte[]> InventoryFrames(bool client110Bridge,LocalAssetsSnapshot assets,ushort sequence,IEnumerable<LocalPlayerTradeOffer> offers)
    {
        yield return Frame(13,client110Bridge?Client110AssetsSkillsModule.OrdinaryBagPacket110(assets):LocalAssetsModule.BagPacket(assets),sequence);
        var lists=offers.Select(o=>o.Source.Location).ToHashSet();
        if(lists.Contains(47))yield return Frame(13,client110Bridge?Client110AssetsSkillsModule.WeiyangOddBagPacket110(assets):LocalWeiyangProjection.OddInventory(assets),sequence);
        if(lists.Contains(48))yield return Frame(13,client110Bridge?Client110AssetsSkillsModule.WeiyangCompassBagPacket110(assets):LocalWeiyangProjection.CompassInventory(assets),sequence);
    }
    private static byte[] Preview(LocalPlayerTradeOffer offer,bool client110Bridge)
    {
        if(LocalWeiyangAssetRules.IsWeiyang(offer.Source.Template))
        {
            var row=offer.Source with {Slot=offer.TradeSlot};
            var raw153=(row.Template.Kind==LocalItemKind.WeiyangOdd
                ?LocalWeiyangProjection.OddRow(row):LocalWeiyangProjection.CompassRow(row)).Raw.AsSpan();
            return client110Bridge
                ?LocalPlayerTradePackets.OfferChanged110(Client110WeiyangPackets.ExpandItemRow(raw153))
                :LocalPlayerTradePackets.OfferChanged(raw153);
        }
        var view=LocalAssetsModule.ItemView(offer.Source) with {Slot=offer.TradeSlot};
        if(offer.Source.Template.Kind==LocalItemKind.Stackable)view=view with {CountOrQuality=offer.Count};
        return client110Bridge
            ?LocalPlayerTradePackets.OfferChanged110(Client110AssetsPackets.ItemRow(view))
            :LocalPlayerTradePackets.OfferChanged(LocalEquipmentSelectionPackets.NativeRow(view));
    }
    private static string TranslateCompletionRejection(string reason)
    {
        if(reason.Contains("inventory is full",StringComparison.OrdinalIgnoreCase))
            return "交易失败：一方背包空间不足，本次交易已取消。";
        if(reason.Contains("gold",StringComparison.OrdinalIgnoreCase)||reason.Contains("carry limit",StringComparison.OrdinalIgnoreCase))
            return "交易失败：一方携带金币超出上限，本次交易已取消。";
        if(reason.Contains("weight",StringComparison.OrdinalIgnoreCase))
            return "交易失败：一方背包负重超出上限，本次交易已取消。";
        return "交易失败：交易条件校验未通过，本次交易已取消。";
    }
    private static byte[] Actor(RouteContext recipient,RouteContext source,LocalAccountSnapshot account)
        =>LocalActorProjection.Mode0(recipient,source.Session.Snapshot,LocalEntryModule.View(account.Selected!));
    private static CommandEffect Effect(string status,params IModuleState[] states)=>new("LocalPlayerTrade",new LocalSocialOutcome(status,states.ToImmutableArray()));
    private static void Publish(LocalSocialOwners owners,(RouteContext Context,CommandEffect Effect) first,(RouteContext Context,CommandEffect Effect) second,CancellationToken token)
        =>Publish(owners,new[]{first,second},token);
    private static void Publish(LocalSocialOwners owners,(RouteContext Context,CommandEffect Effect) first,CancellationToken token)=>Publish(owners,new[]{first},token);
    private static void Publish(LocalSocialOwners owners,IEnumerable<(RouteContext Context,CommandEffect Effect)> changes,CancellationToken token)
        =>owners.Commit(changes.ToDictionary(p=>p.Context.Session,p=>p.Effect),()=>{},token);
    private static byte[] Frame(ushort opcode,byte[] body,ushort sequence,byte @class=0)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,@class,opcode,sequence,body);
    private static ValueTask Send(RouteContext context,ushort opcode,byte[] body,ushort sequence,byte @class,CancellationToken token)
        =>LocalSocialDelivery.SendFramesAsync(context,[Frame(opcode,body,sequence,@class)],token);
    private static async ValueTask SendFrames(RouteContext context,IEnumerable<byte[]> frames,CancellationToken token)
        =>await LocalSocialDelivery.SendFramesAsync(context,frames,token);
    private static Task SendBoth(RouteContext first,IEnumerable<byte[]> firstFrames,RouteContext second,IEnumerable<byte[]> secondFrames,CancellationToken token)
        // State is already published. Each receiver owns its transport lifetime;
        // a saturated/closed source cannot suppress the other participant's notice.
        =>Task.WhenAll(SendFrames(first,firstFrames,CancellationToken.None).AsTask(),SendFrames(second,secondFrames,CancellationToken.None).AsTask());
}
