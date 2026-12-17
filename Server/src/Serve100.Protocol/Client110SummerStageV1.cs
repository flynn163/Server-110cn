using System.Buffers.Binary;

namespace Serve100.Protocol;

public enum Client110SummerStageAction : byte { Snapshot, Draw, Claim }
public enum Client110SummerStageStatus : byte { Accepted, Replay, Rejected }
public readonly record struct Client110SummerStageRequest(Client110SummerStageAction Action, Guid OperationId);
public readonly record struct Client110SummerStageReply(Client110SummerStageRequest Request,
    Client110SummerStageStatus Status, byte Slot, byte Chance, bool CompleteClaimed, uint ClaimedMask, uint TicketCount);

/// <summary>Isolated versioned payload only. Do not bind to a native opcode or use without negotiated support.</summary>
public static class Client110SummerStageV1
{
    public const ushort EventId=2799;
    public const ushort IsolatedCommandOpcode=31934;
    public const byte Version=1;
    public const int RequestBytes=20,ReplyBytes=32;
    private const uint FullMask=0x1FFFE;

    public static byte[] WriteRequest(Client110SummerStageRequest request)
    {
        if((byte)request.Action>2||request.OperationId==Guid.Empty)
            throw new ProtocolException("Invalid summer stage request");
        byte[] data=new byte[RequestBytes];
        data[0]=Version;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(1),EventId);
        data[3]=(byte)request.Action;
        if(!request.OperationId.TryWriteBytes(data.AsSpan(4)))throw new ProtocolException("Invalid operation ID");
        return data;
    }

    public static Client110SummerStageRequest ReadRequest(ReadOnlySpan<byte> data)
    {
        if(data.Length!=RequestBytes||data[0]!=Version||BinaryPrimitives.ReadUInt16LittleEndian(data[1..])!=EventId)
            throw new ProtocolException("Unrecognized summer stage request");
        var result=new Client110SummerStageRequest((Client110SummerStageAction)data[3],new Guid(data[4..20]));
        if((byte)result.Action>2 || result.OperationId==Guid.Empty)
            throw new ProtocolException("Invalid summer stage request");
        return result;
    }

    public static byte[] WriteReply(Client110SummerStageReply reply)
    {
        ValidateReply(reply);
        byte[] data=new byte[ReplyBytes];
        WriteRequest(reply.Request).CopyTo(data,0);
        data[20]=(byte)reply.Status;
        data[21]=reply.Slot;
        data[22]=reply.Chance;
        data[23]=reply.CompleteClaimed?(byte)1:(byte)0;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24),reply.ClaimedMask);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28),reply.TicketCount);
        return data;
    }

    public static Client110SummerStageReply ReadReply(ReadOnlySpan<byte> data, Client110SummerStageRequest expected)
    {
        if(data.Length!=ReplyBytes||data[23]>1)throw new ProtocolException("Invalid summer stage reply");
        var actual=ReadRequest(data[..RequestBytes]);
        if(actual!=expected)throw new ProtocolException("Summer stage reply does not match its outstanding request");
        var reply=new Client110SummerStageReply(actual,(Client110SummerStageStatus)data[20],data[21],data[22],
            data[23]==1,BinaryPrimitives.ReadUInt32LittleEndian(data[24..]),BinaryPrimitives.ReadUInt32LittleEndian(data[28..]));
        ValidateReply(reply);
        return reply;
    }

    private static void ValidateReply(Client110SummerStageReply reply)
    {
        if((byte)reply.Status>2||reply.Chance>4||(reply.ClaimedMask&~FullMask)!=0
            ||reply.CompleteClaimed&&reply.ClaimedMask!=FullMask)
            throw new ProtocolException("Invalid summer stage reply state");
        bool drawSucceeded=reply.Request.Action==Client110SummerStageAction.Draw
            &&reply.Status!=Client110SummerStageStatus.Rejected;
        if(drawSucceeded ? reply.Slot is <1 or >16 || (reply.ClaimedMask&(1u<<reply.Slot))==0 : reply.Slot!=0)
            throw new ProtocolException("Invalid summer stage award slot");
        if((reply.Request.Action==Client110SummerStageAction.Snapshot&&reply.Status==Client110SummerStageStatus.Replay)
            ||(reply.Request.Action==Client110SummerStageAction.Claim&&reply.Status!=Client110SummerStageStatus.Rejected&&!reply.CompleteClaimed))
            throw new ProtocolException("Invalid summer stage operation result");
    }
}
