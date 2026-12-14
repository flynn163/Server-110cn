using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class Client110DumplingMissionModule
{
    // The restaurant adapter already holds LocalSessionProjectionGate for this frame.
    public static async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token,
        Func<Client110DumplingHouseState,long,byte[]> nativeSnapshot)
    {
        Client110EventRewardRequest request;
        try{request=Client110FestivalItemsPackets.ReadEventReward110(packet.Body);}
        catch(ProtocolException error)
        {
            await Client110FestivalItemsModule.SendAckAsync(context,680,packet.Sequence,
                Client110FestivalItemsPackets.EventRewardRejected7(4163,0),token);
            return new("Client110DumplingMissionRejected",error.Message);
        }
        if(request.EventId!=4163||request.Parameter0!=1||request.Parameter1 is <0 or >=27)
        {
            await Client110FestivalItemsModule.SendAckAsync(context,680,packet.Sequence,
                Client110FestivalItemsPackets.EventRewardRejected7(request.EventId,0),token);
            return new("Client110DumplingMissionRejected","Only original mission indices 0..26 are supported");
        }
        var effect=await context.Session.SubmitAsync(new Client110DumplingMissionCommand(packet.Sequence,request.Parameter1),token);
        var outcome=effect.Outcome as Client110DumplingMissionOutcome??throw new ProtocolException("Restaurant mission owner omitted outcome");
        if(outcome.Reason=="LeaseLost")throw new ProtocolException("Restaurant mission owner is retired");
        var frames=new List<(byte Class,ushort Opcode,byte[] Body)>();
        if(outcome.Accepted&&outcome.AssetsChanged&&outcome.Before is {} before&&outcome.Assets is {} assets)
        {
            foreach(var frame in Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(before,assets))
                frames.Add((0,frame.Opcode,frame.Body));
            if(Client110AssetsSkillsModule.BuildAccountCargoChangePacket110(before,assets) is {} cargo)
                frames.Add((0,Client110EntryPackets.CargoNoticeOpcode,cargo));
        }
        long utc=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        frames.Add((0,1899,Client110DumplingHousePackets.Info(nativeSnapshot(outcome.State,utc))));
        frames.Add((1,680,outcome.Accepted?Client110FestivalItemsPackets.EventRewardAccepted45(4163,[request.Parameter1])
            :Client110FestivalItemsPackets.EventRewardRejected7(4163,0)));
        await Client110FestivalItemsModule.SendAllAsync(context,packet.Sequence,frames,token);
        if(outcome.Accepted&&outcome.MailDelivered)
        {
            var alarm=await context.Session.SubmitAsync(new LocalMailAlarmCommand(),token);
            if(alarm.Outcome is LocalMailAlarmOutcome {Plan:{} plan})
            {
                if(plan.Count is {} count)await Client110FestivalItemsModule.SendNoticeAsync(context,99,packet.Sequence,LocalMailPackets.AlarmCount(count),token);
                await context.Session.SubmitAsync(new LocalMailAlarmSentCommand(plan),token);
            }
        }
        await context.RecordResultAsync(outcome.Accepted?"Client110DumplingMissionClaimed":"Client110DumplingMissionRejected",outcome.Reason);
        return new(outcome.Accepted?"Client110DumplingMissionClaimed":"Client110DumplingMissionRejected",outcome.Reason);
    }
}
