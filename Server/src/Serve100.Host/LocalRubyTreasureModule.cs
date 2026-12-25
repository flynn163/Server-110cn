using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalRubyTreasureModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1719),new Handler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1875),new CompoundHandler());
    }
    private sealed class CompoundHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            byte[] payload=context.Client110Bridge&&packet.Body.Length==37
                ?packet.Body[13..]
                :packet.Body;
            int[] slots;
            try{slots=LocalRubyPackets.ReadCompound(payload);}
            catch(ProtocolException error){await Reply(false);return new("LocalRubyCompoundRejected",error.Message);}
            var effect=await context.Session.SubmitAsync(new LocalRubyCompoundCommand([..slots],[..payload]),token);
            var outcome=effect.Outcome as LocalRubyCompoundOutcome??throw new ProtocolException("Ruby compound owner omitted its result");
            if(outcome.Result==LocalRubyCompoundStatus.LeaseLost)throw new ProtocolException("Ruby compound owner is retired");
            bool success=outcome.Result is LocalRubyCompoundStatus.Projected or LocalRubyCompoundStatus.Compounded or LocalRubyCompoundStatus.Replay;
            await context.RecordResultAsync("LocalRubyCompound"+outcome.Result,outcome.Reason);
            if(success)
            {
                var treasury=LocalRubyTreasure.Read(outcome.Assets!,DateTimeOffset.UtcNow);
                // AF3DE0 counts active entries and displays activeCount-1.
                // Install a dense list with the committed product last first.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1738,packet.Sequence,
                    LocalRubyPackets.Treasury(treasury.Boxes,treasury.Claimed)),token);
            }
            // Zero-count C1875 is a query. Sending a composition-success ACK
            // there would run the native result animation without a composition.
            if(outcome.Result!=LocalRubyCompoundStatus.Projected)await Reply(success);
            return new("LocalRubyCompound"+outcome.Result,outcome.Reason);
            ValueTask Reply(bool accepted)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1875,packet.Sequence,
                LocalRubyPackets.SelectionResult(accepted)),token);
        }
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            int[] slots;
            try{slots=LocalRubyPackets.ReadSelection(packet.Body);}
            catch(ProtocolException error){await Reply(false);return new("LocalRubyTreasureRejected",error.Message);}
            var effect=await context.Session.SubmitAsync(new LocalRubyTreasureCommand([..slots],[..packet.Body],AutoProjectView:context.Client110Bridge),token);
            var outcome=effect.Outcome as LocalRubyTreasureOutcome??throw new ProtocolException("Ruby treasure owner omitted its result");
            if(outcome.Result==LocalRubyTreasureStatus.LeaseLost)throw new ProtocolException("Ruby treasure owner is retired");
            bool success=outcome.Result is LocalRubyTreasureStatus.Projected or LocalRubyTreasureStatus.Claimed or LocalRubyTreasureStatus.Replay;
            await context.RecordResultAsync("LocalRubyTreasure"+outcome.Result,outcome.Reason);
            if(success)
            {
                var assets=outcome.Assets??throw new ProtocolException("Ruby treasure assets are absent");
                if(outcome.Result==LocalRubyTreasureStatus.Claimed)
                {
                    var ids=assets.Receipts[outcome.Receipt!].Grants.Select(grant=>grant.InstanceId).ToHashSet();
                    var updates=LocalItemRules.All(assets).Where(item=>item.Location==0&&ids.Contains(item.InstanceId)).Select(LocalAssetsModule.ItemView).ToArray();
                    byte[] bagUpdate=context.Client110Bridge
                        ?Client110DungeonModule.BuildBagUpdateN14(checked((uint)assets.Gold),updates)
                        :LocalAssetsPackets.OrdinaryBagUpdate(checked((uint)assets.Gold),updates);
                    await Notice(14,bagUpdate);
                }
                var treasury=LocalRubyTreasure.Read(assets,DateTimeOffset.UtcNow);
                await Notice(1738,LocalRubyPackets.Treasury(treasury.Boxes,treasury.Claimed));
            }
            // ACK1719 refreshes its selected slots and clears manager+10.
            await Reply(success);
            return new("LocalRubyTreasure"+outcome.Result,outcome.Reason);
            ValueTask Reply(bool accepted)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1719,packet.Sequence,LocalRubyPackets.SelectionResult(accepted)),token);
            ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
        }
    }
}
