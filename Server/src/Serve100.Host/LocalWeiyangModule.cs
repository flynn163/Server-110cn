using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalWeiyangModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
        =>Routes(routes,includeClient110Funding:false,parties:null);

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        bool includeClient110Funding,
        LocalPartyWorld? parties=null)
    {
        foreach(var route in routes)yield return route;
        ushort[] opcodes=includeClient110Funding
            ?[1782,1783,1784,1822,1823,Client110WeiyangPackets.CompassFundingCommand]
            :[1782,1783,1784,1822,1823];
        var handler=new Handler(parties);
        foreach(ushort opcode in opcodes)
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),handler);
    }
    private sealed class Handler(LocalPartyWorld? parties):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==Client110WeiyangPackets.CompassFundingCommand)
                return await HandleCompassFunding110Async(packet,context,parties,token);
            SessionCommand command;
            try
            {
                switch(packet.Opcode)
                {
                    case 1782:
                        var entry=LocalWeiyangPackets.ReadDungeon(packet.Body);
                        command=new LocalWeiyangDungeonCommand(packet.Sequence,entry.Operation,entry.CompassSlot,entry.Body);break;
                    case 1783:
                        var compound=LocalWeiyangPackets.ReadOddCompound(packet.Body);
                        command=new LocalWeiyangOddCraftCommand(packet.Sequence,LocalWeiyangOddOperation.Compound,compound.Mode,
                            compound.First.Slot,compound.First.TemplateId,compound.Second.Slot,compound.Second.TemplateId,compound.MaterialSlot,compound.Body);break;
                    case 1784:
                        var seal=LocalWeiyangPackets.ReadOddSeal(packet.Body);
                        command=new LocalWeiyangOddCraftCommand(packet.Sequence,LocalWeiyangOddOperation.Seal,0,
                            seal.Source.Slot,seal.Source.TemplateId,-1,0,seal.MaterialSlot,seal.Body);break;
                    case 1822:
                        var compasses=LocalWeiyangPackets.ReadCompassCompound(packet.Body);
                        command=new LocalWeiyangCompassCraftCommand(packet.Sequence,packet.Opcode,
                            compasses.Sources.Select(source=>new LocalWeiyangCompassCraftSource(source.Slot,source.TemplateId)).ToImmutableArray(),
                            -1,compasses.Body);
                        break;
                    case 1823:
                        if(context.Client110Bridge)
                        {
                            var fusion110=Client110WeiyangPackets.ReadCompassFusion(packet.Body);
                            command=new LocalWeiyangCompassCraftCommand(packet.Sequence,packet.Opcode,
                                [new(fusion110.Source.Slot,fusion110.Source.TemplateId)],fusion110.MaterialSlot,fusion110.Body);
                        }
                        else
                        {
                            var fusion=LocalWeiyangPackets.ReadCompassFusion(packet.Body);
                            command=new LocalWeiyangCompassCraftCommand(packet.Sequence,packet.Opcode,
                                [new(fusion.Source.Slot,fusion.Source.TemplateId)],fusion.MaterialSlot,fusion.Body);
                        }
                        break;
                    default:throw new ProtocolException("Unexpected Weiyang route");
                }
            }
            catch(ProtocolException error){return await Reject(packet,context,"Malformed native Weiyang request: "+error.Message,token);}
            // Program wraps these routes in LocalRevivalModule, which already
            // holds the session projection gate through this reply sequence.
            var effect=await context.Session.SubmitAsync(command,token);
            if(command is LocalWeiyangDungeonCommand dungeon)
                return await Dungeon(packet,dungeon,effect.Outcome as LocalWeiyangDungeonOutcome
                    ??throw new ProtocolException("Weiyang entry owner omitted its outcome"),context,parties,token);
            if(command is LocalWeiyangCompassCraftCommand)
                return await CompassCraft(packet,effect.Outcome as LocalWeiyangCompassCraftOutcome
                    ??throw new ProtocolException("Compass crafting owner omitted its outcome"),context,token);
            return await Craft(packet,effect.Outcome as LocalWeiyangOddOutcome
                ??throw new ProtocolException("Weiyang odd owner omitted its outcome"),context,token);
        }
    }
    private static async ValueTask<RouteResult> Dungeon(WirePacket packet,LocalWeiyangDungeonCommand command,
        LocalWeiyangDungeonOutcome outcome,RouteContext context,LocalPartyWorld? parties,CancellationToken token)
    {
        if(outcome.Result==LocalWeiyangDungeonStatus.LeaseLost)throw new ProtocolException("Weiyang entry owner is retired");
        if(outcome.Result is LocalWeiyangDungeonStatus.Rejected or LocalWeiyangDungeonStatus.PersistenceFailure)
            return await Reject(packet,context,outcome.Reason??outcome.Result.ToString(),token);
        await context.RecordResultAsync("LocalWeiyang"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {command.Operation,command.CompassSlot,outcome.Run.RunId,outcome.Reason,UI="NOT_OBSERVED"}));
        switch(outcome.Result)
        {
            case LocalWeiyangDungeonStatus.Previewed when command.Operation==0:
                var selected=outcome.Compass??throw new ProtocolException("Weiyang preview has no complete compass");
                if(selected.Slot!=command.CompassSlot)throw new ProtocolException("Weiyang preview result slot differs from its request");
                var row=LocalWeiyangProjection.CompassRow(selected);
                byte[] update=ItemRows(context,48,[row]);
                byte[] preview=context.Client110Bridge
                    ?Client110WeiyangPackets.EnterableCompass(row.Raw.AsSpan())
                    :LocalWeiyangPackets.EnterableCompass(row.Raw.AsSpan());
                await Notice(context,packet.Sequence,14,update,token);
                // BA9C20 clears window+460. ACK0 must follow it to restore the real inventory slot.
                await Notice(context,packet.Sequence,1927,preview,token);
                await Ack(context,packet,LocalWeiyangPackets.DungeonAcknowledged(0,0,selected.Slot),token);break;
            case LocalWeiyangDungeonStatus.Cancelled when command.Operation==1:
                if(parties is not null&&LocalPartyModule.CaptureScope(context.Session,context.ChannelId,ready:false) is {} cancelId
                    &&parties.For(cancelId) is {} cancelRoster)
                {
                    parties.ClearWeiyangFunding(cancelRoster.Generation);
                }
                await Notice(context,packet.Sequence,1927,context.Client110Bridge
                    ?Client110WeiyangPackets.EnterableCompassCleared()
                    :LocalWeiyangPackets.EnterableCompassCleared(),token);
                await Ack(context,packet,LocalWeiyangPackets.DungeonAcknowledged(0,1,-1),token);break;
            case LocalWeiyangDungeonStatus.Replayed when command.Operation==2:
                await Ack(context,packet,LocalWeiyangPackets.DungeonAcknowledged(0,2,-1),token);break;
            case LocalWeiyangDungeonStatus.Admitted when command.Operation==2:
                await ProjectAdmissionAsync(packet,outcome,context,true,null,token);break;
            default:throw new ProtocolException("Weiyang owner status does not match the native operation");
        }
        return new("LocalWeiyang"+outcome.Result);
    }
    internal static async ValueTask ProjectAdmissionAsync(WirePacket packet,LocalWeiyangDungeonOutcome outcome,
        RouteContext context,bool ticketOwner,LocalPartyRoster? roster,CancellationToken token)
    {
        var assets=outcome.Assets??throw new ProtocolException("Weiyang admission omitted committed assets");
        if(outcome.Run.WeiyangEntry?.FundingGoldDelta is not (null or 0))
        {
            byte[] goldDelta=context.Client110Bridge
                ?Client110WeiyangPackets.OrdinaryBagDelta(checked((uint)assets.Gold),[],[])
                :LocalAssetsPackets.OrdinaryBagDelta(checked((uint)assets.Gold),[],[]);
            await Notice(context,packet.Sequence,14,goldDelta,token);
        }
        if(ticketOwner)
        {
            var consumed=outcome.Compass??throw new ProtocolException("Weiyang admission omitted its consumed compass");
            var current=assets.Items.SingleOrDefault(r=>r.Location==48&&r.Slot==consumed.Slot);
            var changed=ItemRows(context,48,[current is null?Clear(consumed.Slot):LocalWeiyangProjection.CompassRow(current)]);
            await Notice(context,packet.Sequence,14,changed,token);
            await Ack(context,packet,LocalWeiyangPackets.DungeonAcknowledged(0,2,-1),token);
        }
        if(roster is not null)
        {
            foreach(var member in roster.Members)
                await Notice(context,packet.Sequence,3,LocalDungeonPackets.State(member.Identity.Character),token);
            byte leaderSlot=roster.Members.Single(m=>m.Identity.Session.Id==roster.Leader).Slot;
            await Notice(context,packet.Sequence,26,LocalPartyP2pPackets.Host(leaderSlot),token);
        }
        var entryOutcome=new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,outcome.Account,outcome.Run,true)
            {Assets=assets,ActorSpace=outcome.ActorSpace};
        var entryInfo=EntryInfo(outcome.Run);
        if(context.Client110Bridge)
        {
            // 110CN 客户端的队友实体由 N2 建立，且必须早于 N27 的场景切换。
            // 未央入场此前只下发自己的 N2，队友的 CDungeonCharacter 从未创建，
            // 所以进本后互相看不到人。这里按普通组队 SelectorOpened 的实证做法，
            // 为每位队友补发 Client110Mode0 + Client110PeerMode1；自己的 N2 由
            // SendWeiyangEntryAsync 负责，绝不重复下发 PeerMode1（110CN Mode1 在
            // 磨损槽为空时会清掉自己的 38 个已穿戴部位）。
            if(roster is {Members.Length:>=2})
                foreach(var member in roster.Members)
                {
                    if(member.Identity.Session==context.Session)continue;
                    var peerCharacter=member.Identity.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                    if(peerCharacter is null)continue;
                    var peerView=LocalEntryModule.View(peerCharacter);
                    await Notice(context,packet.Sequence,2,
                        LocalActorProjection.Client110Mode0(context,member.Identity.Session.Snapshot,peerView),token);
                    await Notice(context,packet.Sequence,2,
                        LocalActorProjection.Client110PeerMode1(context,member.Identity.Session.Snapshot,member.Identity.Session.Id,peerView),token);
                }
            // 对齐巴卡尔与全服 110CN 铁律：首房加载态 N29 尾字节固定 0xFF（null），并在建房后补发全员 N3 State。
            await Client110DungeonModule.SendWeiyangEntryAsync(entryOutcome,entryInfo,context,packet.Sequence,token,
                recipientSlot:null,selectorPrepared:outcome.SelectorPrepared);
            if(roster is {Members.Length:>=2})
            {
                foreach(var member in roster.Members)
                    await Notice(context,packet.Sequence,3,LocalDungeonPackets.State(member.Identity.Character),token);
            }
        }
        else
            await LocalDungeonFlow.SendWeiyangEntryAsync(entryOutcome,entryInfo,context,packet.Sequence,token);
    }
    private static LocalWeiyangDungeonInfo EntryInfo(LocalDungeonState run)
    {
        var entry=run.WeiyangEntry??throw new ProtocolException("Weiyang admission has no frozen run entry");
        var state=entry.Compass.Attributes.WeiyangCompass??throw new ProtocolException("Weiyang admission has no complete compass state");
        var counts=entry.RunPlan.Resources.Dungeon.MonsterCounts;
        int normal=counts.GetValueOrDefault("common"),followers=counts.GetValueOrDefault("follower");
        if(normal is <0 or >255||followers is <0 or >255)throw new ProtocolException("Weiyang monster count exceeds its native byte");
        return new(state.BuffIds(),(byte)normal,(byte)followers,entry.RunPlan.Compass.Floor,state.Native10);
    }
    private static async ValueTask<RouteResult> CompassCraft(WirePacket packet,LocalWeiyangCompassCraftOutcome outcome,
        RouteContext context,CancellationToken token)
    {
        if(outcome.LeaseLost)throw new ProtocolException("Compass crafting owner is retired");
        if(outcome.ResultSlot is not {} slot)return await Reject(packet,context,outcome.Reason??"Compass crafting rejected",token);
        var before=outcome.BeforeAssets??throw new ProtocolException("Missing compass crafting baseline");
        var assets=outcome.Assets??throw new ProtocolException("Missing committed compass inventory");
        if(!assets.Items.Any(row=>row.Location==48&&row.Slot==slot))
            throw new ProtocolException("Compass result is absent from the committed slot");

        var compass=InventoryDelta(before,assets,48,slot);
        var jade=InventoryDelta(before,assets,47);
        var oldBag=LocalItemRules.All(before).Where(r=>r.Location==0).ToDictionary(r=>r.Slot);
        var newBag=LocalItemRules.All(assets).Where(r=>r.Location==0).ToDictionary(r=>r.Slot);
        var updatedBag=newBag.Values.Where(r=>!oldBag.TryGetValue(r.Slot,out var old)||!LocalItemRules.Same(old,r)).Select(LocalAssetsModule.ItemView).ToArray();
        var clearedBag=oldBag.Keys.Where(s=>!newBag.ContainsKey(s)).ToArray();
        var ack=packet.Opcode==1822?LocalWeiyangPackets.CompassCompoundAcknowledged(0,slot)
            :LocalWeiyangPackets.CompassFusionAcknowledged(0,slot);
        await context.RecordResultAsync("LocalWeiyangCompass"+outcome.Status,
            System.Text.Json.JsonSerializer.Serialize(new {packet.Opcode,ResultSlot=slot,UI="NOT_OBSERVED"}));
        if(updatedBag.Length!=0||clearedBag.Length!=0)
        {
            byte[] materials=context.Client110Bridge
                ?Client110WeiyangPackets.OrdinaryBagDelta(null,updatedBag,clearedBag)
                :LocalAssetsPackets.OrdinaryBagDelta(null,updatedBag,clearedBag);
            await Notice(context,packet.Sequence,14,materials,token);
        }
        if(jade.Length!=0)await Notice(context,packet.Sequence,14,ItemRows(context,47,jade),token);
        await Notice(context,packet.Sequence,14,ItemRows(context,48,compass),token);
        await Ack(context,packet,ack,token);
        return new("LocalWeiyangCompass"+outcome.Status);
    }
    private static LocalWeiyangItemRow[] InventoryDelta(LocalAssetsSnapshot before,LocalAssetsSnapshot assets,
        byte inventory,ushort? resultSlot=null)
    {
        var previous=before.Items.Where(row=>row.Location==inventory).ToDictionary(row=>row.Slot);
        var current=assets.Items.Where(row=>row.Location==inventory).ToDictionary(row=>row.Slot);
        return previous.Keys.Union(current.Keys).Order()
            .Where(slot=>slot==resultSlot||!previous.TryGetValue(slot,out var old)||!current.TryGetValue(slot,out var next)
                ||!LocalItemRules.Same(old,next))
            .Select(slot=>!current.TryGetValue(slot,out var row)?Clear(slot):
                inventory==47?LocalWeiyangProjection.OddRow(row):LocalWeiyangProjection.CompassRow(row)).ToArray();
    }
    private static async ValueTask<RouteResult> Craft(WirePacket packet,LocalWeiyangOddOutcome outcome,RouteContext context,CancellationToken token)
    {
        if(outcome.LeaseLost)throw new ProtocolException("Weiyang odd owner is retired");
        if(outcome.ResultSlot is not {} slot)return await Reject(packet,context,outcome.Reason??"Odd crafting was rejected",token);
        var assets=outcome.Assets??throw new ProtocolException("Odd crafting omitted its committed assets");
        var before=outcome.BeforeAssets??throw new ProtocolException("Odd crafting omitted its complete projection baseline");
        if(assets.Items.SingleOrDefault(r=>r.Location==47&&r.Slot==slot) is not {} result)
            throw new ProtocolException("Odd crafting result is absent from its committed inventory");
        _=LocalWeiyangProjection.OddRow(result);
        var oldBag=LocalItemRules.All(before).Where(r=>r.Location==0).ToDictionary(r=>r.Slot);
        var newBag=LocalItemRules.All(assets).Where(r=>r.Location==0).ToDictionary(r=>r.Slot);
        uint? updatedGold=before.Gold==assets.Gold?null:checked((uint)assets.Gold);
        var updatedBag=newBag.Values.Where(r=>!oldBag.TryGetValue(r.Slot,out var old)||!LocalItemRules.Same(old,r)).Select(LocalAssetsModule.ItemView).ToArray();
        var clearedBag=oldBag.Keys.Where(s=>!newBag.ContainsKey(s)).ToArray();
        byte[] materials=context.Client110Bridge
            ?Client110WeiyangPackets.OrdinaryBagDelta(updatedGold,updatedBag,clearedBag)
            :LocalAssetsPackets.OrdinaryBagDelta(updatedGold,updatedBag,clearedBag);
        byte[] odd=ItemRows(context,47,InventoryDelta(before,assets,47));
        byte[] ack=packet.Opcode==1783?LocalWeiyangPackets.OddCompoundAcknowledged(0,slot):LocalWeiyangPackets.OddSealAcknowledged(0,slot);
        await context.RecordResultAsync("LocalWeiyangOdd"+outcome.Status,System.Text.Json.JsonSerializer.Serialize(new
            {outcome.Operation,ResultSlot=slot,outcome.Reason,UI="NOT_OBSERVED"}));
        await Notice(context,packet.Sequence,14,materials,token);
        await Notice(context,packet.Sequence,14,odd,token);
        await Ack(context,packet,ack,token);return new("LocalWeiyangOdd"+outcome.Status);
    }
    private static byte[] ItemRows(RouteContext context,byte inventory,IReadOnlyList<LocalWeiyangItemRow> rows)
        =>context.Client110Bridge
            ?Client110WeiyangPackets.ItemRows(inventory,rows)
            :LocalWeiyangPackets.ItemRows(inventory,rows);
    private static LocalWeiyangItemRow Clear(ushort slot)
    {var raw=new byte[153];BinaryPrimitives.WriteUInt16LittleEndian(raw,slot);BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2),uint.MaxValue);return new(ImmutableArray.Create(raw));}
    private static async ValueTask<RouteResult> HandleCompassFunding110Async(WirePacket packet,RouteContext context,LocalPartyWorld? parties,CancellationToken token)
    {
        if(!context.Client110Bridge)
            return await Reject(packet,context,"Compass funding is only supported on 110CN bridge",token);
        Client110WeiyangCompassFundingRequest request;
        try
        {
            request=Client110WeiyangPackets.ReadCompassFunding(packet.Body);
        }
        catch(ProtocolException error)
        {
            return await Reject(packet,context,"Malformed 110CN compass funding request: "+error.Message,token);
        }
        if(request.FundingPrice<0)
            return await Reject(packet,context,"Compass funding price cannot be negative",token);
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if(account is null||!LocalEntryRules.Owns(account,context.Session.Id))
            return await Reject(packet,context,"Compass funding requires an active character",token);
        short memberSlot=0;
        LocalPartyRoster? roster=parties is null?null
            :LocalPartyModule.CaptureScope(context.Session,context.ChannelId,ready:false) is {} identity?parties.For(identity):null;
        bool isFundingPayer=roster is not null&&roster.Leader!=context.Session.Id;
        if(isFundingPayer&&request.FundingPrice>0
            &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets
            &&assets.BelongsTo(account)
            &&assets.Gold<request.FundingPrice)
        {
            await context.RecordResultAsync("LocalWeiyangRejected",System.Text.Json.JsonSerializer.Serialize(new {packet.Opcode,Reason="Insufficient gold for compass funding",UI="NOT_OBSERVED"}));
            await Ack(context,packet,LocalWeiyangPackets.Rejected(),token);
            await Notice(context,packet.Sequence,488,LocalServerNoticePackets.Announcement("持有金币不足，无法设置该司南赏金出资额。"),token);
            return new("LocalWeiyangRejected","Insufficient gold for compass funding");
        }
        if(roster is not null&&roster.Members.FirstOrDefault(m=>m.Identity.Session.Id==context.Session.Id) is {} selfMember)
        {
            memberSlot=selfMember.Slot;
            parties!.SetWeiyangFunding(roster.Generation,context.Session.Id,request.FundingPrice);
        }
        byte[] noticeBody=Client110WeiyangPackets.CompassFundingPrice(memberSlot,request.FundingPrice);
        await context.RecordResultAsync("LocalWeiyangCompassFunding",
            System.Text.Json.JsonSerializer.Serialize(new {memberSlot,request.FundingPrice,Party=roster?.Generation,UI="NOT_OBSERVED"}));
        await Notice(context,packet.Sequence,Client110WeiyangPackets.CompassFundingPriceNotification,noticeBody,token);
        await Ack(context,packet,Client110WeiyangPackets.CompassFundingAcknowledged(),token);
        if(roster is not null&&context.OnlinePeers is not null)
        {
            byte[] peerFrame=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                Client110WeiyangPackets.CompassFundingPriceNotification,0,noticeBody);
            foreach(var member in roster.Members)
            {
                if(member.Identity.Session.Id==context.Session.Id)continue;
                var peer=context.OnlinePeers().FirstOrDefault(p=>p.Session==member.Identity.Session&&p.ChannelId==member.Identity.Channel);
                if(peer is null)continue;
                if(peer.TrySendBatch is {} queue)
                    queue([peerFrame],()=>member.Identity.IsCurrent(false));
                else
                    await peer.SendAsync(peerFrame,token);
            }
        }
        return new("LocalWeiyangCompassFunding");
    }
    private static async ValueTask<RouteResult> Reject(WirePacket packet,RouteContext context,string reason,CancellationToken token)
    {
        await context.RecordResultAsync("LocalWeiyangRejected",System.Text.Json.JsonSerializer.Serialize(new {packet.Opcode,Reason=reason,UI="NOT_OBSERVED"}));
        await Ack(context,packet,LocalWeiyangPackets.Rejected(),token);
        await Notice(context,packet.Sequence,488,LocalServerNoticePackets.Announcement("未央操作未完成，请检查角色、材料和玩法开放状态。"),token);
        return new("LocalWeiyangRejected",reason);
    }
    private static ValueTask Ack(RouteContext c,WirePacket p,byte[] body,CancellationToken t)=>c.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,p.Opcode,p.Sequence,body),t);
    private static ValueTask Notice(RouteContext c,ushort seq,ushort op,byte[] body,CancellationToken t)=>c.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,seq,body),t);
}
