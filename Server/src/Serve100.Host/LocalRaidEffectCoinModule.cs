using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed class LocalRaidEffectCoinModule:IFrameHandler
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,251),new LocalRaidEffectCoinModule());}
    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var request=LocalRaidEffectCoinPackets.Read(packet.Body);
        var command=new LocalRaidEffectCoinUse(request.Item,request.Slot,context.NativeRequestIsNew!=false);
        var execution=await context.Session.SubmitAsync(command,token);
        var outcome=execution.Outcome as LocalRaidEffectCoinOutcome??throw new ProtocolException("Coin owner omitted its outcome");
        byte[] ack=outcome.Used?LocalRaidEffectCoinPackets.Accepted(request.Slot):LocalRaidEffectCoinPackets.Rejected();
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,251,packet.Sequence,ack),token);
        if(outcome.Used)
        {
            if(request.Item==LocalRaidEffectCoinExecutor.DuskyIslandFirecracker&&outcome.Assets is {} assets)
                await Client110FestivalItemsModule.SendOrdinaryBag188Async(context,packet.Sequence,assets,token);
            ushort character=outcome.Account.Selected!.Id;
            var effect=LocalRaidEffectCoinPackets.Shared(character,request.Item,outcome.Effect);
            await LocalChatModule.SendAreaEffect(context,character,PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,219,0,effect),token);
        }
        return new("LocalRaidEffectCoin"+outcome.Status,outcome.Reason);
    }
}
