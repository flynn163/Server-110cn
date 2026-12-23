using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PlayerTradeHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B87 trade C19 refuses an unopened item without a peer preview",()=>TradeSourceSlot(153,0,false));
        yield return("110CN B87 trade C19 accepts the same source after a bag expansion",()=>TradeSourceSlot(153,8,true));
        yield return("110CN B87 trade C19 accepts a usable quick slot",()=>TradeSourceSlot(3,0,true));
        yield return("PlayerTradeHostTests disconnect between lookup and reservation preserves the requester",RecipientLeavesDuringLookup);
        yield return("110CN trade refuses an invitation when the target switches characters during reservation",SelectionDuringInvite);
        yield return("Player trade binds an accepted invitation by a single indexed session lookup",IndexedResponse);
        yield return("Weiyang trade real C19 quotation withdrawal cancellation rollback and complete preserve native cores",WeiyangTrade);
        yield return("Player trade invitation projects actors and preserves mode0 fallback",Invitation);
        yield return("Seria private rooms reject actor-revealing trade invitations and invalidate prior trades",PrivateRoomTrades);
        yield return("Player trade ordinary town without the special channel Ready flag receives invitation",OrdinaryTownInvitation);
        yield return("Player trade seven byte acceptance preserves nonzero raw value without declining",NonzeroAcceptance);
        yield return("Player trade rejects current recovery Fate and Arcade scenes",SceneEligibility);
        yield return("Player trade quotes remain temporary and bilateral confirmation atomically transfers receipts",Complete);
        yield return("Player trade automatic placement fills nine slots and reuses a withdrawn slot",AutomaticSlots);
        yield return("Player trade locks only the registered participant's offers",RegisterBeforePeerOffer);
        yield return("Player trade withdrawal cancellation and disconnect restore original inventory",Cancel);
        yield return("Player trade confirmed rollback publishes no assets or completion",Rollback);
        yield return("Player trade uncertain commit retires both owners with original failure",Unknown);
        yield return("Player trade expires on heartbeat and unrelated gameplay cancels before delegation",ExpiryAndGameplay);
        yield return("Player trade survives peer endpoint registration while the offer stays open",PeerRegistration);
        yield return("Player trade survives routine reports while invited and accepted and still expires",BackgroundReports);
        yield return("Player trade preparation cannot commit past the real deadline",ExpiryDuringPrepare);
        yield return("Timed offers expiring at first consent, final consent or during prepare cancel both owners and allow a fresh trade",ItemExpiry);
        yield return("Player trade accepts a live limited ticket and keeps its original deadline after confirmation",LimitedTimedOffer);
        yield return("Committed trade reaches healthy peer when initiating receiver saturates",SaturatedInitiator);
        yield return("Player trade 110CN handles 0x13 auto-refusal, keep-alive opcodes, special channels, and 188B extension preview",Client110AutoRefusalKeepAliveAndPreview);
        yield return("Player trade 110CN supports all special channels, blocks special private rooms, keeps alive on C10 kind=15/C2115/passive ops, supports quick return and shared cube trade",Client110SpecialChannelsPrivateRoomKeepAliveAndCubes);
    }
    private static async Task TradeSourceSlot(ushort slot,ushort expansion,bool open)
    {
        var item=LocalPlayerTradeTests.Item(8,slot);
        await using var f=await Fixture.Create(item:item,client110:true,bagExpansion:expansion);
        await f.Accept();
        var peer=f.Frames[f.Right.Session.Id];
        int previous=peer.Count;
        await f.Move(f.Left,0,slot,110,3,4,0);
        var trade=f.State(f.Left)!;
        Check.Equal(open?1:0,trade.Offers.Length);
        Check.True(trade.Accepted&&trade.Active&&f.State(f.Right)!.Offers.IsEmpty);
        if(open)
        {
            Check.Equal(item.InstanceId,trade.Offers.Single().Source.InstanceId);
            Check.Equal((ushort)15,peer.Skip(previous).Single().Opcode);
        }
        else
        {
            Check.Equal(previous,peer.Count);
            var reply=f.Frames[f.Left.Session.Id].Last(p=>p.Class==1&&p.Opcode==19);
            Check.Bytes(LocalAssetsPackets.MoveRejected110(0,4),reply.Body);
        }
        Check.Equal(0,f.Store.Prepares);
        Check.True(LocalItemRules.Same(item,f.Store.Participants["cloud:1"].Assets!.Items.Single()));
    }

    private static async Task RecipientLeavesDuringLookup()
    {
        await using var f=await Fixture.Create();
        await f.Invite();
        var gate=LocalSessionProjectionGate.For(f.Left.Session);
        await gate.WaitAsync();
        var found=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Right=f.Right with {FindOnlinePeer=_=>{found.TrySetResult();return f.Left;}};
        var response=f.Send(f.Right,11,new PacketWriter().U16(1).U8(1).U32(0).Bytes());
        try
        {
            await found.Task.WaitAsync(TimeSpan.FromSeconds(3));
            f.Left.Session.Cancel();
        }
        finally {gate.Release();}
        await response;
        Check.True(f.Right.Session.Snapshot.Active);
        Check.True(f.State(f.Right) is not {Active:true});
        Check.Equal(0,f.Store.Commits);
    }

    private static async Task IndexedResponse()
    {
        await using var f=await Fixture.Create();
        await f.Invite();
        int lookups=0;
        f.Right=f.Right with
        {
            OnlinePeers=()=>throw new InvalidOperationException("Trade enumerated unrelated connections"),
            FindOnlinePeer=session=>{lookups++;Check.Equal(f.Left.Session.Id,session);return f.Left;}
        };
        await f.Send(f.Right,11,new PacketWriter().U16(1).U8(1).U32(0).Bytes());
        Check.True(f.State(f.Right) is {Accepted:true});
        Check.Equal(1,lookups);
    }

    private static async Task WeiyangTrade()
    {
        foreach(int kind in new[]{0,1,2})
        {
            var item=LocalPlayerTradeTests.WeiyangItem(kind);
            await using var f=await Fixture.Create(item:item);await f.Accept();
            if(kind==0)await f.Send(f.Left,19,Convert.FromHexString("2F00003EC6DD17010000000400000000000000000000FFFFFFFF0000"));
            else await f.Move(f.Left,item.Location,item.Slot,item.Template.TemplateId,1,4,0);
            Check.Equal(1,f.State(f.Left)!.Offers.Length);
            await f.Move(f.Left,item.Location,item.Slot,item.Template.TemplateId,1,4,0);
            Check.Equal((byte)0,f.Frames[f.Left.Session.Id].Last(p=>p.Opcode==19).Body[0]);
            Check.Equal(1,f.State(f.Left)!.Offers.Length);
            var preview=f.Frames[f.Right.Session.Id].Last(p=>p.Opcode==15).Body;
            Check.Equal(153,preview.Length);Check.Equal((byte)3,preview[0]);
            if(kind==0)Check.Bytes(new byte[]{6,32,6,32,30,252,30,252},preview.AsSpan(128,8).ToArray());
            if(kind==2)Check.Bytes(new byte[]{146,173,175,0,0,0,0,0,0,22,10,0,0,0,0,0},preview.AsSpan(128,16).ToArray());
            await f.Move(f.Left,4,3,item.Template.TemplateId,1,0,item.Slot);
            Check.Equal(1,f.State(f.Left)!.Offers.Length);
            await f.Move(f.Left,4,3,item.Template.TemplateId,1,item.Location,item.Slot);
            Check.True(f.State(f.Left)!.Offers.IsEmpty);Check.Equal(0,f.Store.Commits);
            await f.Move(f.Left,item.Location,item.Slot,item.Template.TemplateId,1,4,0);await f.StateRequest(f.Left,2);
            Check.True(f.Frames[f.Left.Session.Id].Any(p=>p.Opcode==13&&p.Body[0]==item.Location));
            Check.True(LocalItemRules.Same(item,f.Store.Participants["cloud:1"].Assets!.Items.Single()));
            await f.Accept();await f.Move(f.Left,item.Location,item.Slot,item.Template.TemplateId,1,4,0);
            foreach(byte phase in new byte[]{5,1}){await f.StateRequest(f.Left,phase);await f.StateRequest(f.Right,phase);}
            await f.StateRequest(f.Left,3);
            f.Store.CommitFailure=new LocalEntryPersistenceException("test rollback",new IOException());
            await f.StateRequest(f.Right,3);
            Check.Equal((byte)0,f.Frames[f.Right.Session.Id].Last(p=>p.Opcode==24).Body[0]);
            Check.Equal(0,f.Store.Commits);Check.True(LocalItemRules.Same(item,f.Store.Participants["cloud:1"].Assets!.Items.Single()));
            f.Store.CommitFailure=null;await f.StateRequest(f.Right,3);
            var received=f.Store.Participants["cloud:2"].Assets!.Items.Single();Check.Equal(item.InstanceId,received.InstanceId);
            Check.Equal(item.Attributes.WeiyangOdd,received.Attributes.WeiyangOdd);Check.Equal(item.Attributes.WeiyangCompass,received.Attributes.WeiyangCompass);
            var sync=f.Frames[f.Right.Session.Id].Last(p=>p.Opcode==13&&p.Body[0]==item.Location).Body;
            Check.Equal(156,sync.Length);if(kind==2)Check.Equal((byte)1,sync[123]);
            Check.Equal(kind==2?1L:0L,f.Store.Participants["cloud:2"].Account.AssetRevision);
            if(kind==2){await f.Accept();await f.Move(f.Right,48,received.Slot,received.Template.TemplateId,1,4,0);Check.True(f.State(f.Right)!.Offers.IsEmpty);}
        }
    }
    private sealed record SwitchTrader : SessionCommand;
    private static async Task SelectionDuringInvite()
    {
        await using var f=await Fixture.Create(client110:true);
        var gate=LocalSessionProjectionGate.For(f.Right.Session);
        await gate.WaitAsync();
        var invite=f.Invite();
        try
        {
            Check.True(!invite.IsCompleted);
            await f.Right.Session.SubmitAsync(new SwitchTrader());
        }
        finally {gate.Release();}
        await invite;
        Check.True(f.State(f.Left) is not {Active:true} && f.State(f.Right) is not {Active:true});
        Check.Equal((byte)0,f.Frames[f.Left.Session.Id].Single(p=>p.Class==1&&p.Opcode==10).Body[0]);
        Check.Equal(0,f.Frames[f.Right.Session.Id].Count);
        Check.Equal(0,f.Store.Commits);
    }
    private sealed record EnterPrivateRoom : SessionCommand;
    private static async Task PrivateRoomTrades()
    {
        foreach(bool invited in new[]{false,true})
        {
            await using var f=await Fixture.Create();
            if(invited)await f.Invite();
            await f.Left.Session.SubmitAsync(new EnterPrivateRoom());
            await f.Right.Session.SubmitAsync(new EnterPrivateRoom());
            foreach(var frames in f.Frames.Values)frames.Clear();
            if(invited)await f.StateRequest(f.Left,1);else await f.Invite();
            Check.True(f.State(f.Left) is not {Active:true}&&f.State(f.Right) is not {Active:true});
            Check.True(!f.Frames.Values.SelectMany(frames=>frames).Any(packet=>packet.Opcode==2));
            Check.Equal(0,f.Store.Prepares);Check.Equal(0,f.Store.Commits);
        }
    }
    private static async Task Invitation()
    {
        await using var f=await Fixture.Create();
        await f.Send(f.Left,10,new PacketWriter().U16(2).U8(0).U32(0).U16(0).U32(0).Bytes());
        Check.Equal(1,f.Fallback);Check.True(f.State(f.Left) is null);
        await f.Invite();Check.True(f.State(f.Left) is {Accepted:false});
        Check.Equal(f.State(f.Left)!.TradeId,f.State(f.Right)!.TradeId);
        Check.True(f.Frames[f.Right.Session.Id].FindIndex(p=>p.Opcode==2)<f.Frames[f.Right.Session.Id].FindIndex(p=>p.Opcode==7));
        await f.Send(f.Right,11,new PacketWriter().U16(1).U8(1).U32(0).U16(0x85).Bytes());
        Check.True(f.State(f.Left) is {Active:false});Check.True(f.State(f.Right) is {Active:false});
        Check.True(!f.Frames.Values.SelectMany(v=>v).Any(p=>p.Opcode==8));
        Check.Equal((byte)0,f.Frames[f.Right.Session.Id].Last(p=>p.Opcode==11).Body[0]);
        Check.Equal(0,f.Store.Commits);
    }
    private static async Task LimitedTimedOffer()
    {
        const long end=1901829600;
        var template=LocalPlayerTradeTests.Stack with {TemplateId=490707980,PvfGiftItem=true,ResourceExpiration=end,AccountAfterFirstTrade=true};
        var raw=new byte[119];System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)end));
        var legacy=LocalPlayerTradeTests.Item(1,126) with {Template=template,Raw119=raw.ToImmutableArray(),Attributes=new(0,0,ExpiresAt:end)};
        const string text="玩家交易暂不支持此道具的实例属性。";
        var item=legacy with {Raw119=legacy.Raw119.SetItem(89,1)};
        {
            await using var f=await Fixture.Create(new Clock(),item:item);await f.Accept();
            int peerFrames=f.Frames[f.Right.Session.Id].Count;
            await f.Move(f.Left,0,126,490707980,1,4,0);
            var frames=f.Frames[f.Left.Session.Id];Check.Equal((ushort)19,frames[^2].Opcode);Check.Equal((byte)1,frames[^2].Class);
            Check.Bytes(LocalAssetsPackets.MoveRejected(0,4),frames[^2].Body);
            Check.Equal((ushort)488,frames[^1].Opcode);Check.Equal((byte)0,frames[^1].Class);
            Check.Bytes(LocalServerNoticePackets.Announcement(text),frames[^1].Body);
            Check.Equal(peerFrames,f.Frames[f.Right.Session.Id].Count);Check.True(f.State(f.Left)!.Offers.IsEmpty&&f.State(f.Right)!.Offers.IsEmpty);
            Check.True(LocalItemRules.Same(item,f.Store.Participants["cloud:1"].Assets!.Items.Single()));
            Check.Equal(0,f.Store.Prepares);Check.Equal(0,f.Store.Commits);
        }
        await using var live=await Fixture.Create(new Clock(),item:legacy);
        await live.Accept();await live.Move(live.Left,0,126,490707980,1,4,0);
        Check.Equal(1,live.State(live.Left)!.Offers.Length);
        var preview=live.Frames[live.Right.Session.Id].Last(packet=>packet.Opcode==15);
        Check.Equal((int)end,System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(preview.Body.AsSpan(56)));
        foreach(byte stage in new byte[]{5,1,3}){await live.StateRequest(live.Left,stage);await live.StateRequest(live.Right,stage);}
        Check.Equal(1,live.Store.Commits);
        var received=live.Store.Participants["cloud:2"].Assets!.Items.Single();
        Check.Equal(end,received.Attributes.ExpiresAt!.Value);
        Check.Equal(legacy.InstanceId,received.InstanceId);Check.Equal(1,received.Attributes.TradeState!.Completed);
        Check.True(live.Store.Participants["cloud:1"].Assets!.Items.IsEmpty);
        var receiver=live.Store.Participants["cloud:2"];
        var templates=new Policy();
        var beforeExpiry=LocalInventoryExpiryRules.Plan(receiver.Account,receiver.Assets!,templates,DateTimeOffset.FromUnixTimeSeconds(end-1));
        Check.True(ReferenceEquals(beforeExpiry,receiver.Assets));
        var expired=LocalInventoryExpiryRules.Plan(receiver.Account,beforeExpiry,templates,DateTimeOffset.FromUnixTimeSeconds(end));
        Check.True(expired.Items.IsEmpty&&expired.Receipts.ContainsKey("inventory:trade-expiry:"+received.InstanceId.ToString("N")));
    }
    private static async Task OrdinaryTownInvitation()
    {
        await using var f=await Fixture.Create();
        Check.True(f.Left.Session.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Town,Ready:false});
        await f.Invite();
        Check.True(f.State(f.Left) is {Active:true}&&f.State(f.Right) is {Active:true});
        var sent=f.Frames[f.Right.Session.Id];Check.Equal(2,sent.Count);
        Check.Equal((ushort)2,sent[0].Opcode);Check.Equal((ushort)7,sent[1].Opcode);
        Check.Bytes(Convert.FromHexString("0100011027000000000000"),sent[1].Body);
        Check.True(f.Left.Session.Snapshot.Active&&f.Right.Session.Snapshot.Active);
    }
    private static async Task SceneEligibility()
    {
        Func<LocalAccountSnapshot,IModuleState>[] scenes=[
            a=>new LocalTownRecovery(a.OwnerGuid,a.Epoch,a.Selected!.Id,Guid.NewGuid()),
            a=>LocalFateState.Empty with {Owner=a.OwnerGuid,Epoch=a.Epoch,CharacterId=a.Selected!.Id,Authorized=true},
            a=>LocalArcadeState.Empty with {Owner=a.OwnerGuid,Epoch=a.Epoch,CharacterId=a.Selected!.Id,Closed=false}];
        foreach(var scene in scenes)
        {
            await using var f=await Fixture.Create(scene:scene);
            await f.Invite();
            Check.True(f.State(f.Left) is not {Active:true}&&f.State(f.Right) is not {Active:true});
            Check.True(!f.Frames[f.Right.Session.Id].Any(p=>p.Opcode==7));
            Check.True(f.Left.Session.Snapshot.Active&&f.Right.Session.Snapshot.Active);
            Check.Equal(0,f.Store.Commits);
        }
    }
    private static async Task NonzeroAcceptance()
    {
        await using var f=await Fixture.Create();await f.Invite();
        await f.Send(f.Right,11,new PacketWriter().U16(1).U8(1).U32(0x12345678).Bytes());
        Check.True(f.State(f.Left) is {Active:true,Accepted:true}&&f.State(f.Right) is {Active:true,Accepted:true});
        Check.Bytes(Convert.FromHexString("0101000100"),f.Frames[f.Right.Session.Id].Last(p=>p.Opcode==11).Body);
        Check.Bytes(Convert.FromHexString("020001102700000000000000"),f.Frames[f.Left.Session.Id].Last(p=>p.Opcode==8).Body);
        Check.True(!f.Frames.Values.SelectMany(v=>v).Any(p=>p.Opcode==16));
        Check.Equal(0,f.Store.Commits);
    }
    private static async Task Complete()
    {
        await using var f=await Fixture.Create();await f.Accept();
        Check.Equal(10000U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(f.Frames[f.Left.Session.Id].Last(p=>p.Opcode==8).Body.AsSpan(3)));
        var source=f.Left.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single();
        await f.Move(f.Left,0,121,110,4,4,0);
        Check.Equal((ushort)3,f.State(f.Left)!.Offers.Single().TradeSlot);
        await f.Move(f.Left,0,121,110,4,4,0); // retransmission must not double the quote
        Check.Equal(1,f.State(f.Left)!.Offers.Length);Check.Equal(4U,f.State(f.Left)!.Offers.Single().Count);
        Check.Equal(10U,f.Left.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        await f.Move(f.Left,0,0,0,1000,4,0);
        await f.Move(f.Right,0,0,0,2000,4,0);
        await f.StateRequest(f.Left,3);Check.Equal(0,f.Store.Commits);
        foreach(var state in new byte[]{5,1})
        {
            await f.StateRequest(f.Left,state);
            await f.StateRequest(f.Right,state);
            foreach(var frames in f.Frames.Values)
            {
                var notices=frames.Where(p=>p.Opcode==17 && p.Body[2]==state).ToArray();
                Check.Equal(2,notices.Length);
                Check.Bytes([1,0,state],notices[0].Body);
                Check.Bytes([2,0,state],notices[1].Body);
            }
        }
        await f.StateRequest(f.Left,3);
        await f.StateRequest(f.Left,3);
        Check.Equal(0,f.Store.Prepares);
        Check.True(!f.Frames.Values.SelectMany(v=>v).Any(p=>p.Opcode==18 || p.Opcode==17 && p.Body[2]==3));
        await f.StateRequest(f.Right,3);
        await f.StateRequest(f.Right,3);
        Check.Equal(1,f.Store.Commits);Check.True(f.State(f.Left) is {Active:false});
        var left=f.Left.Session.Snapshot.Get<LocalAssetsSnapshot>()!;var right=f.Right.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(11000L,left.Gold);Check.Equal(9000L,right.Gold);Check.Equal(6U,left.Items.Single().Count);
        Check.Equal(source.InstanceId,left.Items.Single().InstanceId);Check.Equal(4U,right.Items.Single().Count);
        Check.True(right.Items.Single().InstanceId!=source.InstanceId);
        var receipt=f.Right.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.PlayerTradeReceipts.Values.Single();
        Check.Equal(right.Items.Single().InstanceId,receipt.Destinations.Single().InstanceId);
        var sent=f.Frames[f.Right.Session.Id];int finish=sent.FindLastIndex(p=>p.Opcode==18),bag=sent.FindLastIndex(p=>p.Opcode==13);
        Check.True(finish>=0&&finish<bag);Check.Equal(1,sent.Count(p=>p.Opcode==642));
    }
    private static async Task AutomaticSlots()
    {
        await using var f=await Fixture.Create(itemStacks:10);
        await f.Accept();
        for(ushort index=0;index<9;index++)
        {
            await f.Move(f.Left,0,(ushort)(121+index),110,1,4,0);
            Check.Equal((ushort)(3+index),f.State(f.Left)!.Offers.Last().TradeSlot);
        }
        await f.Move(f.Left,0,130,110,1,4,0);
        Check.Equal((byte)0,f.Frames[f.Left.Session.Id].Last(p=>p.Opcode==19).Body[0]);
        Check.Equal(9,f.State(f.Left)!.Offers.Length);
        await f.Move(f.Left,4,6,110,1,0,124);
        await f.Move(f.Left,0,130,110,1,4,0);
        Check.Equal((ushort)6,f.State(f.Left)!.Offers.Last().TradeSlot);
    }
    private static async Task RegisterBeforePeerOffer()
    {
        await using var f=await Fixture.Create();
        await f.Accept();
        await f.StateRequest(f.Right,5);
        await f.Move(f.Left,0,121,110,4,4,3);
        Check.Equal(4U,f.State(f.Left)!.Offers.Single().Count);
        await f.Move(f.Left,4,3,110,4,0,121);
        Check.True(f.State(f.Left)!.Offers.IsEmpty);
        await f.Move(f.Right,0,0,0,500,4,0);
        Check.Equal((byte)0,f.Frames[f.Right.Session.Id].Last(p=>p.Opcode==19).Body[0]);
        Check.Equal(0L,f.State(f.Right)!.Gold);
        Check.Equal(0,f.Store.Commits);
    }
    private static async Task Cancel()
    {
        await using var f=await Fixture.Create();await f.Accept();await f.Move(f.Left,0,121,110,4,4,3);
        await f.Move(f.Left,4,3,110,4,0,121);Check.True(f.State(f.Left)!.Offers.IsEmpty);
        await f.Move(f.Left,0,121,110,10,4,3);await f.Move(f.Left,0,0,0,1000,4,0);
        f.Left.Session.Cancel();await f.Module.ClosedAsync(f.Left.Session,[f.Right],default);
        Check.True(f.State(f.Right) is {Active:false});Check.Equal(0,f.Store.Commits);
        Check.Equal(10U,f.Store.Participants["cloud:1"].Assets!.Items.Single().Count);
        Check.True(f.Frames[f.Right.Session.Id].Any(p=>p.Opcode==16));
    }
    private static async Task Rollback()
    {
        await using var f=await Fixture.Create();await f.Accept();await f.Move(f.Left,0,121,110,10,4,3);
        f.Store.CommitFailure=new LocalEntryPersistenceException("Commit",new IOException("rollback"));
        foreach(var state in new byte[]{5,1,3}) {await f.StateRequest(f.Left,state);await f.StateRequest(f.Right,state);}
        Check.Equal(0,f.Store.Commits);Check.Equal(10U,f.Left.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        Check.True(!f.Frames.Values.SelectMany(v=>v).Any(p=>p.Opcode==18));
        Check.True(f.Left.Session.Snapshot.Active&&f.Right.Session.Snapshot.Active);
        f.Store.CommitFailure=null;await f.StateRequest(f.Right,3);Check.Equal(1,f.Store.Commits);
    }
    private static async Task Unknown()
    {
        await using var f=await Fixture.Create();await f.Accept();f.Store.CommitFailure=new ProtocolException("uncertain trade");
        foreach(var state in new byte[]{5,1}) {await f.StateRequest(f.Left,state);await f.StateRequest(f.Right,state);}
        await f.StateRequest(f.Left,3);Exception? fault=null;
        try {await f.StateRequest(f.Right,3);}catch(Exception ex){fault=ex;}
        Check.True(ReferenceEquals(fault,f.Store.CommitFailure));
        Check.True(!f.Left.Session.Snapshot.Active&&!f.Right.Session.Snapshot.Active);
        Check.True(ReferenceEquals(fault,f.Left.Session.UncertainCommit!.Cause));
    }
    private static async Task ExpiryAndGameplay()
    {
        var clock=new Clock();await using var f=await Fixture.Create(clock);await f.Accept();
        clock.Utc=clock.Utc.AddMinutes(3);await f.Send(f.Left,35,[]);
        Check.True(f.State(f.Left) is {Active:false}&&f.State(f.Right) is {Active:false});Check.Equal(1,f.Fallback);
        await f.Accept();await f.Send(f.Right,100,[]);
        Check.True(f.State(f.Left) is {Active:false}&&f.State(f.Right) is {Active:false});Check.Equal(2,f.Fallback);
    }
    private static async Task PeerRegistration()
    {
        await using var f=await Fixture.Create();await f.Accept();
        await f.Send(f.Left,2,[]);
        Check.True(f.State(f.Left) is {Active:true,Accepted:true});
        Check.True(f.State(f.Right) is {Active:true,Accepted:true});
        Check.True(!f.Frames.Values.SelectMany(frames=>frames).Any(packet=>packet.Opcode==16));
    }
    private static async Task BackgroundReports()
    {
        var clock=new Clock();
        await using var f=await Fixture.Create(clock);
        await f.Invite();
        var invitation=f.State(f.Left)!.TradeId;
        await f.Send(f.Left,1930,new byte[172]);
        await f.Send(f.Right,1270,[]);
        Check.True(f.State(f.Left) is {Active:true,Accepted:false}&&f.State(f.Right) is {Active:true,Accepted:false});
        await f.Send(f.Right,11,new PacketWriter().U16(1).U8(1).U32(10000).Bytes());
        await f.Move(f.Left,0,121,110,4,4,3);
        await f.Send(f.Right,1930,new byte[180]);
        await f.Send(f.Left,1270,[]);
        await f.Send(f.Right,585,new PacketWriter().U32(15).U32(0).Bytes());
        Check.Equal(invitation,f.State(f.Left)!.TradeId);
        Check.True(f.State(f.Left) is {Active:true,Accepted:true}&&f.State(f.Right) is {Active:true,Accepted:true});
        Check.Equal(4U,f.State(f.Left)!.Offers.Single().Count);
        Check.Equal(5,f.Fallback);
        Check.True(!f.Frames.Values.SelectMany(frames=>frames).Any(packet=>packet.Opcode==16));
        clock.Utc=clock.Utc.AddMinutes(3);
        await f.Send(f.Left,1270,[]);
        Check.True(f.State(f.Left) is {Active:false}&&f.State(f.Right) is {Active:false});
        Check.Equal(6,f.Fallback);
        Check.Equal(0,f.Store.Commits);
    }
    private static async Task SaturatedInitiator()
    {
        await using var f=await Fixture.Create();await f.Accept();
        await f.Move(f.Left,0,121,110,4,4,3);
        foreach(var state in new byte[]{5,1}) {await f.StateRequest(f.Left,state);await f.StateRequest(f.Right,state);}
        await f.StateRequest(f.Left,3);
        using var request=new CancellationTokenSource();int rejected=0;
        f.Right=f.Right with {TrySendProjection=(_,_,_)=>{rejected++;f.Right.Session.Cancel();request.Cancel();return false;}};
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,24,1,false,[3],[]);
        await f.Routes[packet.Key].HandleAsync(packet,f.Right,request.Token);
        Check.Equal(1,f.Store.Commits);Check.Equal(1,rejected);
        Check.True(f.Left.Session.Snapshot.Active&&!f.Right.Session.Snapshot.Active);
        Check.True(f.Frames[f.Left.Session.Id].Any(p=>p.Opcode==18));
        Check.Equal(6U,f.Left.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        Check.Equal(4U,f.Store.Participants["cloud:2"].Assets!.Items.Single().Count);
    }
    private sealed class Clock : TimeProvider
    {public DateTimeOffset Utc=new(2026,11,12,0,0,0,TimeSpan.Zero);public override DateTimeOffset GetUtcNow()=>Utc;}
    private static async Task ItemExpiry()
    {
        var template=((ILocalPlayerMailPolicy)new Policy()).TradeTemplate(490707980)!;
        var end=DateTimeOffset.FromUnixTimeSeconds(template.ResourceExpiration!.Value);
        foreach(string phase in new[]{"first consent","final consent","prepared"})
        {
            var clock=new Clock{Utc=end.AddSeconds(-10)};
            var grant=LocalGiftBoxRules.Grant(template,1,clock.Utc);
            var item=LocalPlayerTradeTests.Item(1,126) with {Template=template,Attributes=grant.Attributes,Raw119=grant.Raw119};
            await using var f=await Fixture.Create(clock,item:item);await f.Accept();
            await f.Move(f.Left,0,126,template.TemplateId,1,4,3);
            await f.Move(f.Right,0,0,0,1000,4,0);
            Check.Equal(1,f.State(f.Left)!.Offers.Length);
            foreach(var step in new byte[]{5,1}){await f.StateRequest(f.Left,step);await f.StateRequest(f.Right,step);}
            if(phase=="first consent")clock.Utc=end;
            await f.StateRequest(f.Left,3);
            if(phase!="first consent")
            {
                if(phase=="prepared")f.Store.OnPrepare=()=>clock.Utc=end;
                else clock.Utc=end;
                await f.StateRequest(f.Right,3);
            }
            Check.Equal(phase=="prepared"?1:0,f.Store.Prepares);
            Check.Equal(f.Store.Prepares,f.Store.Disposals);Check.Equal(0,f.Store.Commits);
            foreach(var owner in new[]{f.Left,f.Right})
            {
                Check.True(f.State(owner) is {Active:false});
                Check.True(owner.Session.UncertainCommit is null);
                Check.Equal(10000L,owner.Session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
                var frames=f.Frames[owner.Session.Id];Check.True(frames.Any(p=>p.Opcode==16)&&!frames.Any(p=>p.Opcode==18));
                Check.Bytes(LocalServerNoticePackets.Announcement("交易中的道具已到期，本次交易已取消。"),frames.Last(p=>p.Opcode==488).Body);
            }
            Check.True(LocalItemRules.Same(item,f.Store.Participants["cloud:1"].Assets!.Items.Single()));
            Check.True(f.Store.Participants["cloud:2"].Assets!.Items.IsEmpty);
            await f.Accept();Check.True(f.State(f.Left) is {Active:true,Accepted:true}&&f.State(f.Right) is {Active:true,Accepted:true});
        }
    }
    private static async Task ExpiryDuringPrepare()
    {
        var clock=new Clock();await using var f=await Fixture.Create(clock);await f.Accept();
        f.Store.OnPrepare=()=>clock.Utc=clock.Utc.AddMinutes(3);
        foreach(var state in new byte[]{5,1,3}) {await f.StateRequest(f.Left,state);await f.StateRequest(f.Right,state);}
        Check.Equal(0,f.Store.Commits);Check.Equal(1,f.Store.Disposals);
        Check.True(!f.Frames.Values.SelectMany(v=>v).Any(p=>p.Opcode==18));
        await f.Send(f.Right,35,[]);Check.True(f.State(f.Left) is {Active:false}&&f.State(f.Right) is {Active:false});
    }
    private static async Task Client110AutoRefusalKeepAliveAndPreview()
    {
        // 1. 0x0013 auto-refusal closes invitation cleanly and notifies initiator
        await using (var f=await Fixture.Create(client110:true,channelId:69,channelKind:LocalChannelKind.SpecialLobby))
        {
            await f.Invite();
            Check.True(f.State(f.Left) is {Active:true}&&f.State(f.Right) is {Active:true});
            await f.Send(f.Right,11,new PacketWriter().U16(1).U8(1).U32(0).U16(0x13).Bytes());
            Check.True(f.State(f.Left) is {Active:false}&&f.State(f.Right) is {Active:false});
            Check.Bytes(LocalServerNoticePackets.Announcement("对方已开启拒绝交易设置。"),f.Frames[f.Left.Session.Id].Last(p=>p.Opcode==488).Body);
            Check.Equal(0,f.Store.Commits);
        }

        // 2. Keep-alive opcodes (C17/C416/C101/C1952) do not cancel active trade, and 110CN N15 preserves 35B Client110Extension + IsMistGear(0x40)
        var equipTemplate=new LocalItemTemplate(10040001,LocalItemKind.Equipment,9,64,14,1,35,105,ushort.MaxValue,new string('A',64)){WornSlotIsNative=true};
        var epic110=new LocalEpic110OptionState(OptionExp:0x1122334455667788UL,Option0:303,Option1:404,IsMistGear:true,ExtraFlags:0x5A);
        var sealedRaw=new byte[119];sealedRaw[13]=1;
        var item=new LocalItemAsset(Guid.NewGuid(),equipTemplate,1,0,9,new(12345,35,Binding:1){Epic110Options=epic110},sealedRaw.ToImmutableArray(),[]);
        await using (var f=await Fixture.Create(item:item,client110:true,channelId:69,channelKind:LocalChannelKind.SpecialLobby))
        {
            await f.Accept();
            int beforeFallback=f.Fallback;
            foreach(ushort op in new ushort[]{17,416,101,1952})
                await f.Send(f.Left,op,[]);
            Check.Equal(beforeFallback+4,f.Fallback);
            Check.True(f.State(f.Left) is {Active:true,Accepted:true}&&f.State(f.Right) is {Active:true,Accepted:true});

            await f.Move(f.Left,0,9,10040001,1,4,0);
            var n15=f.Frames[f.Right.Session.Id].Last(p=>p.Opcode==15).Body;
            Check.Equal(188,n15.Length);
            Check.True((n15[119]&0x40)!=0);
            Check.Equal((ushort)303,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(n15.AsSpan(154,2)));
            Check.Equal((ushort)404,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(n15.AsSpan(156,2)));
            Check.Equal(0x1122334455667788UL,System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(n15.AsSpan(167,8)));
            Check.Equal((byte)0x5A,n15[187]);
        }
    }
    private static async Task Client110SpecialChannelsPrivateRoomKeepAliveAndCubes()
    {
        // 1. 特殊频道赛丽亚私房 (Area=0 && Town!=79) 拒绝隔空交易并发中文公告
        await using (var priv=await Fixture.Create(client110:true,channelId:83,channelKind:LocalChannelKind.SpecialLobby,specialPos:new(126,0,100,100,0)))
        {
            await priv.Invite();
            Check.True(priv.State(priv.Left) is not {Active:true}&&priv.State(priv.Right) is not {Active:true});
            Check.True(!priv.Frames[priv.Right.Session.Id].Any(p=>p.Opcode==7));
            Check.True(priv.Frames[priv.Left.Session.Id].Any(p=>p.Opcode==488));
        }

        // 2. 未央特殊频道 (ch69, Town=79, Area=0) 不被误杀为私房，允许正常发起交易
        await using (var weiyang=await Fixture.Create(client110:true,channelId:69,channelKind:LocalChannelKind.SpecialLobby,specialPos:new(79,0,100,100,0)))
        {
            await weiyang.Accept();
            Check.True(weiyang.State(weiyang.Left) is {Active:true,Accepted:true}&&weiyang.State(weiyang.Right) is {Active:true,Accepted:true});
        }

        // 3. 110CN 巴卡尔特殊频道 (ch83) 公共区：支持保活白名单(C10 kind=15 / C2115 / 140 / 666 / 1438 / 1841 / 1842 / 1907 / 2078)、
        //    支持快捷撤回(dstSlot=0 和 dstSlot=0xFFFF)归位，并完整完成小晶块(3037, slot=367)面对面交易！
        var cubeTemplate=new LocalItemTemplate(3037,LocalItemKind.Stackable,121,176,ushort.MaxValue,100000,0,1,ushort.MaxValue,new string('A',64));
        var cube=new LocalItemAsset(Guid.NewGuid(),cubeTemplate,500,0,367,new(0,0),[..new byte[119]],[]);
        await using (var f=await Fixture.Create(item:cube,client110:true,channelId:83,channelKind:LocalChannelKind.SpecialLobby,specialPos:new(126,2,100,100,0)))
        {
            await f.Accept();
            int beforeFallback=f.Fallback;
            // C10 kind=15 (右键菜单查看附近玩家) + C2115 (P2P连接探测) + 110CN 只读/观测包均不得取消交易
            await f.Send(f.Left,10,new PacketWriter().U16(2).U8(15).U32(0).U32(0).Bytes());
            foreach(ushort op in new ushort[]{140,666,1438,1841,1842,1907,2078,Client110PartyPackets.ConnectReportOpcode})
                await f.Send(f.Left,op,[]);
            await f.Send(f.Left,1786,new PacketWriter(20).Raw(new byte[16]).U32(3).Bytes());
            Check.Equal(beforeFallback+10,f.Fallback);
            Check.True(f.State(f.Left) is {Active:true,Accepted:true}&&f.State(f.Right) is {Active:true,Accepted:true});

            // 小晶块上架交易栏 -> 撤回兼容 dstSlot=0 与 dstSlot=0xFFFF 自动归位原槽 367
            await f.Move(f.Left,0,367,3037,200,4,0);
            Check.Equal(1,f.State(f.Left)!.Offers.Length);
            await f.Move(f.Left,4,3,3037,200,0,0);
            Check.True(f.State(f.Left)!.Offers.IsEmpty);
            await f.Move(f.Left,0,367,3037,200,4,0);
            await f.Move(f.Left,4,3,3037,200,0,ushort.MaxValue);
            Check.True(f.State(f.Left)!.Offers.IsEmpty);

            // 正式上架 200 个无色小晶块并完成双方确认成交
            await f.Move(f.Left,0,367,3037,200,4,0);
            var n15=f.Frames[f.Right.Session.Id].Last(p=>p.Opcode==15).Body;
            Check.Equal(188,n15.Length);
            foreach(byte stage in new byte[]{5,1,3}){await f.StateRequest(f.Left,stage);await f.StateRequest(f.Right,stage);}
            Check.Equal(1,f.Store.Commits);
            var leftCube=f.Store.Participants["cloud:1"].Assets!.Items.Single();
            var rightCube=f.Store.Participants["cloud:2"].Assets!.Items.Single();
            Check.Equal((ushort)367,leftCube.Slot);Check.Equal(300u,leftCube.Count);
            Check.Equal((ushort)367,rightCube.Slot);Check.Equal(200u,rightCube.Count);
            Check.Equal(1L,f.Store.Participants["cloud:1"].Account.AssetRevision);
            Check.Equal(1L,f.Store.Participants["cloud:2"].Account.AssetRevision);
        }
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required RouteContext Left;public required RouteContext Right;public required LocalPlayerTradeModule Module;
        public required Store Store;public required Dictionary<RouteKey,IFrameHandler> Routes;public int Fallback;
        public readonly Dictionary<Guid,List<WirePacket>> Frames=[];
        public static async Task<Fixture> Create(TimeProvider? clock=null,Func<LocalAccountSnapshot,IModuleState>? scene=null,int itemStacks=1,LocalItemAsset? item=null,bool client110=false,int channelId=0,LocalChannelKind channelKind=LocalChannelKind.Town,LocalTownPoint? specialPos=null,ushort bagExpansion=24)
        {
            var store=new Store();var module=new LocalPlayerTradeModule(store,new Policy(),clock);
            var left=new GameSession(16,new BootExecutor(store,1,scene,itemStacks,item,channelKind,channelId,specialPos,bagExpansion));var right=new GameSession(16,new BootExecutor(store,2,scene,0,channelKind:channelKind,channelId:channelId,specialPos:specialPos));
            var f=new Fixture{Left=null!,Right=null!,Module=module,Store=store,Routes=[]};
            f.Frames[left.Id]=[];f.Frames[right.Id]=[];
            RouteContext Context(GameSession s)=>new(s,(bytes,_)=>
            {
                var decoded=PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
                if(decoded.Opcode==18)Check.Equal(store.Prepares,store.Disposals); // no durable resource crosses network I/O
                f.Frames[s.Id].Add(decoded);return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){OnlinePeers=()=>[f.Left,f.Right],Client110Bridge=client110,ChannelId=channelId};
            f.Left=Context(left);f.Right=Context(right);
            f.Routes=module.Routes(new ushort[]{2,10,11,17,19,24,35,101,140,416,623,666,100,585,1270,1438,1786,1841,1842,1907,1930,1952,2078,Client110PartyPackets.ConnectReportOpcode}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new FallbackHandler(f)))).ToDictionary();
            await left.SubmitAsync(new ObserveFrameCommand("Boot"));await right.SubmitAsync(new ObserveFrameCommand("Boot"));return f;
        }
        public LocalPlayerTradeState? State(RouteContext c)=>c.Session.Snapshot.Get<LocalPlayerTradeState>();
        public Task Invite()=>Send(Left,10,new PacketWriter().U16(2).U8(1).U32(10000).U32(0).Bytes());
        public async Task Accept(){await Invite();await Send(Right,11,new PacketWriter().U16(1).U8(1).U32(0).Bytes());}
        public Task StateRequest(RouteContext c,byte state)=>Send(c,24,[state]);
        public Task Move(RouteContext c,byte src,ushort slot,uint id,uint count,byte dest,ushort destSlot)
            =>Send(c,19,new PacketWriter().U8(src).U16(slot).U32(id).U32(count).U8(dest).U16(destSlot).U32(0).U32(0).U32(0).U8(0).U8(0).Bytes());
        public async Task Send(RouteContext c,ushort op,byte[] body){var p=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,op,1,false,body,[]);await Routes[p.Key].HandleAsync(p,c,default);}
        public async ValueTask DisposeAsync(){await Left.Session.DisposeAsync();await Right.Session.DisposeAsync();}
        private sealed class FallbackHandler(Fixture f) : IFrameHandler
        {public ValueTask<RouteResult> HandleAsync(WirePacket p,RouteContext c,CancellationToken t){f.Fallback++;return ValueTask.FromResult(new RouteResult("fallback"));}}
    }
    private sealed class BootExecutor(Store store,ushort id,Func<LocalAccountSnapshot,IModuleState>? scene,int itemStacks,LocalItemAsset? item=null,LocalChannelKind channelKind=LocalChannelKind.Town,int channelId=0,LocalTownPoint? specialPos=null,ushort bagExpansion=24) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is SwitchTrader)
            {
                var current=context.Snapshot.Get<LocalAccountSnapshot>()!;
                var replacement=current.Selected! with {Id=3,Name="Trader3",StorageSlot=1};
                var next=current with {Selected=replacement,Characters=current.Characters.Add(replacement)};
                var inventory=new LocalAssetsSnapshot(context.SessionId,next.Epoch,3,0,[]){Gold=10000};
                store.Participants[next.Account]=new(next,inventory);
                var channel=context.Snapshot.Get<LocalChannelState>()!;
                return ValueTask.FromResult(new CommandEffect("Reselect",new LocalSocialOutcome("Reselect",
                    [next,inventory,channel with {SelectionGeneration=channel.SelectionGeneration+1}])));
            }
            if(command is EnterPrivateRoom)
            {
                var current=context.Snapshot.Get<LocalAccountSnapshot>()!;
                var changed=current.Selected! with {Area=1};
                var next=current with {Selected=changed,Characters=[changed]};
                store.Participants[next.Account]=store.Participants[next.Account] with {Account=next};
                return ValueTask.FromResult(new CommandEffect("Scene",new LocalSocialOutcome("Scene",[next])));
            }
            string[] keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"];
            var stats=new LocalCharacterStats(keys.ToImmutableDictionary(k=>k,k=>k=="inventory_limit"?10000L:100L));
            var character=new LocalCharacter(id,0,"Trader"+id,0,5,0,0,stats,38,0,100,100,0,0,new string('A',64)){Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=100}}};
            var account=new LocalAccountSnapshot("cloud:"+id,context.SessionId,1,LocalEntryPhase.TownReady,[character],character);
            var template=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,10,0,1,ushort.MaxValue,new string('A',64));
            var items=Enumerable.Range(121,itemStacks).Select(slot=>new LocalItemAsset(Guid.NewGuid(),template,10,0,
                checked((ushort)slot),new(0,0),[..new byte[119]],[])).ToImmutableArray();
            var assets=new LocalAssetsSnapshot(context.SessionId,1,id,0,[]){Items=item is null?items:[item],Gold=10000,BagExpansion=bagExpansion};
            store.Participants[account.Account]=new(account,assets);
            var channelState=channelKind==LocalChannelKind.SpecialLobby
                ?new LocalChannelState(channelKind,Ready:true,Position:specialPos??new(126,2,100,100,0)){SpecialChannelId=(ushort)(channelId>0?channelId:69)}
                :new LocalChannelState(channelKind);
            IModuleState[] states=scene is null?[account,assets,channelState]
                :[account,assets,channelState,scene(account)];
            return ValueTask.FromResult(new CommandEffect("Boot",new LocalSocialOutcome("Boot",[..states])));
        }
    }
    private sealed class Store : ILocalSocialTransferStore
    {
        public readonly Dictionary<string,LocalSocialParticipant> Participants=[];public int Commits;public int Prepares;public int Disposals;public Exception? CommitFailure;public Action? OnPrepare;
        public Task<LocalSocialCharacter?> FindSocialCharacterAsync(string name,CancellationToken token)=>throw new NotSupportedException();
        public Task<LocalSocialParticipant> ReadSocialParticipantAsync(LocalAccountSnapshot expected,CancellationToken token)
        {var found=Participants[expected.Account];if(!LocalAssetsRules.SameAccountFacts(expected,found.Account))throw new LocalEntryLeaseException();return Task.FromResult(found);}
        public ValueTask<IPreparedLocalSocialTransferWrite> PrepareSocialTransferAsync(LocalSocialTransferPlan plan,CancellationToken token)
        {plan.Proof.Validate(plan,new Policy());var prepared=new Prepared(this,plan);Prepares++;OnPrepare?.Invoke();return ValueTask.FromResult<IPreparedLocalSocialTransferWrite>(prepared);}
        private sealed class Prepared : IPreparedLocalSocialTransferWrite
        {
            private readonly Store _store;
            public Prepared(Store store,LocalSocialTransferPlan plan)
            {_store=store;(ProposedSender,ProposedSenderCharacter)=Make(plan.Sender,plan.SenderNext);(ProposedRecipient,ProposedRecipientCharacter)=Make(plan.Recipient,plan.RecipientNext);plan.Proof.ValidateMaterialized(plan,this);}
            private static (LocalSocialParticipant,LocalCharacter) Make(LocalSocialParticipant before,LocalSocialCharacterChange next)
            {
                var assets=LocalItemRules.WithItems(next.Assets!,LocalItemRules.All(next.Assets!).Select(r=>r.InstanceId==Guid.Empty?r with {InstanceId=Guid.NewGuid()}:r)) with {Revision=before.Assets!.Revision+1};
                var character=LocalPlayerTradeRules.MaterializeReceipts(before.Account.Selected!,next.Character,assets) with {Revision=assets.Revision};
                var account=before.Account with {Selected=character,Characters=[character],AssetRevision=before.Account.AssetRevision+(LocalPlayerTradeRules.SharedInventoryChanged(before.Assets!,assets)?1:0)};
                return(new(account,assets with {AccountRevision=account.AssetRevision}),character);
            }
            public LocalSocialParticipant ProposedSender{get;}public LocalSocialParticipant ProposedRecipient{get;}
            public LocalCharacter ProposedSenderCharacter{get;}public LocalCharacter ProposedRecipientCharacter{get;}
            public void Commit(){if(_store.CommitFailure is {} fault)throw fault;_store.Participants[ProposedSender.Account.Account]=ProposedSender;_store.Participants[ProposedRecipient.Account.Account]=ProposedRecipient;_store.Commits++;}
            public void Dispose(){_store.Disposals++;}
        }
    }
    internal sealed class Policy : ILocalPlayerMailPolicy,ILocalItemTemplates
    {
        public LocalItemTemplate? WeiyangTradeTemplate(uint id)=>id is >=400410174 and <=400410176?LocalPlayerTradeTests.WeiyangItem((int)(id-400410174)).Template:null;
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint id)=>1;
        private static readonly string Hash=new('A',64);
        public LocalItemTemplate? Get(uint id)=>TradeTemplate(id);
        public LocalItemTemplate? TradeTemplate(uint id)=>id==490707980?LocalPlayerTradeTests.Stack with {
            TemplateId=id,PvfGiftItem=true,ResourceExpiration=1901829600,AccountAfterFirstTrade=true,TradePolicy=new(1,true,Hash)}:null;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>id==490707980?new(id,Hash,LocalMailAttachmentRule.TradeLimit,true)
            :id==10040001?new(id,Hash,LocalMailAttachmentRule.Sealed)
            :id is 110 or 3037?new(id,Hash,LocalMailAttachmentRule.Free):null;
    }
}
