using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Opt-in isolated route; never used by stock C1934.</summary>
internal sealed class Client110SummerStageIsolatedRoute(Func<GameSession,byte> negotiatedVersion,Func<RouteContext,bool>? labPeer=null) : IFrameHandler
{
    internal const ushort CandidateOpcode=Client110SummerStageV1.IsolatedCommandOpcode;
    internal static RouteKey CandidateKey=>new(TransportKind.Game,PacketDirection.ClientToServer,1,CandidateOpcode);

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        if(packet is not { Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:CandidateOpcode })
            throw new ProtocolException("Unrecognized isolated summer stage route");
        token.ThrowIfCancellationRequested();
        if(labPeer is not null&&!labPeer(context))
            throw new ProtocolException("Summer stage requires the authenticated 110CN town session owner");
        var session=context.Session;
        byte version=negotiatedVersion(session);
        if(version!=Client110SummerStageV1.Version)
            throw new ProtocolException("Summer stage was not negotiated for this session");

        (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) Read()
        {
            var snapshot=session.Snapshot;
            return (snapshot.Get<LocalAccountSnapshot>()??throw new ProtocolException("No authenticated stage account"),
                snapshot.Get<LocalAssetsSnapshot>()??throw new ProtocolException("No authenticated stage assets"));
        }
        LocalMidsummer2021Outcome? outcome=null;
        async ValueTask<LocalMidsummer2021Outcome> Submit(LocalMidsummer2021Command command,CancellationToken cancellation)
        {
            var effect=await session.SubmitAsync(command,cancellation);
            outcome=effect.Outcome as LocalMidsummer2021Outcome
                ??throw new ProtocolException("Isolated summer owner omitted settlement outcome");
            return outcome;
        }
        var before=Read().Assets;
        var request=Client110SummerStageV1.ReadRequest(packet.Body);
        byte[] body=await Client110SummerStageIsolated.HandleAsync(version,packet.Body,packet.Sequence,session.Id,Read,Submit,token);
        var reply=Client110SummerStageV1.ReadReply(body,request);
        async ValueTask Send(byte @class,ushort opcode,byte[] bytes)
            =>await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,@class,opcode,packet.Sequence,bytes),token);

        if(outcome?.Assets is {} after&&request.Action!=Client110SummerStageAction.Snapshot
            &&reply.Status!=Client110SummerStageStatus.Rejected)
        {
            if(reply.Status==Client110SummerStageStatus.Accepted)
                foreach(var frame in Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(before,after))
                    await Send(0,frame.Opcode,frame.Body);
            await Send(0,13,Client110FestivalItemsModule.CommonInventoryPacket188(after));
            if(reply.Status==Client110SummerStageStatus.Accepted&&outcome.MailDelivered&&outcome.Account.Selected is {} selected)
                await Send(0,99,LocalMailPackets.AlarmCount(LocalMailboxRules.Project(selected.Gameplay.Mailbox).Unread));
        }
        if (labPeer is not null)
        {
            // Native ACK acknowledges the transport; the separate class-0 reply
            // owns all summer state and may not update the stock weather window.
            await Send(1,CandidateOpcode,[1]);
            await Send(0,CandidateOpcode,body);
        }
        else await Send(1,CandidateOpcode,body);
        return new("Client110SummerStage"+reply.Status);
    }
}
