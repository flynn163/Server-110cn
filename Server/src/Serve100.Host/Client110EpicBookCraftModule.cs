using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;

public static class Client110EpicBookCraftModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,Client110EpicBookCraftPackets.Opcode),new Handler());
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            uint equipment;
            try{equipment=Client110EpicBookCraftPackets.Read(packet.Body);}
            catch(ProtocolException ex)
            {
                await Reply(Client110EpicBookCraftPackets.Rejected());
                return new("Client110EpicBookCraftRejected",ex.Message);
            }
            var effect=await context.Session.SubmitAsync(new LocalEpicBookCraftCommand(packet.Sequence,equipment),token);
            var result=effect.Outcome as LocalEpicBookCraftOutcome??throw new ProtocolException("Epic book craft owner omitted outcome");
            if(result.Result==LocalEpicBookCraftStatus.LeaseLost)throw new ProtocolException("Epic book craft owner is retired");
            if(result.Result is LocalEpicBookCraftStatus.Crafted or LocalEpicBookCraftStatus.Replay)
            {
                var assets=result.Assets??throw new ProtocolException("Epic book craft omitted committed inventory");
                // ACK opens the result dialog using the manager's pending item;
                // the dialog and book should read absolute inventory/ledger state first.
                await Notice(13,LocalAssetsModule.BagPacket(assets));
                await Notice(13,LocalAssetsModule.CommonInventoryPacket(assets));
                await Notice(LocalEpicBookPackets.Opcode,LocalEpicBookPackets.Snapshot(assets.EpicPieces));
                await Reply(Client110EpicBookCraftPackets.Accepted());
            }
            else await Reply(Client110EpicBookCraftPackets.Rejected(result.Error));
            return new("Client110EpicBookCraft"+result.Result,result.Reason);

            ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                Client110EpicBookCraftPackets.Opcode,packet.Sequence,body),token);
            ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                opcode,packet.Sequence,body),token);
        }
    }
}
