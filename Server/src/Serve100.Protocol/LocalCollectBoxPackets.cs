using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalCollectBoxRequest(byte Box,ushort Slot,uint Item);
public readonly record struct LocalActiveCollectBoxView(byte Box, IReadOnlyList<uint> Items);

public static class LocalCollectBoxPackets
{
    public static LocalCollectBoxRequest Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        int size=opcode switch {1015=>1,1016 or 1018=>8,1017=>5,_=>throw new ProtocolException("Unknown collection command")};
        if(body.Length!=size||body[0]==0||(size==8&&body[1]!=0))
            throw new ProtocolException("Invalid collection request");
        uint item=size==1?0:BinaryPrimitives.ReadUInt32LittleEndian(body[(size==8?4:1)..]);
        if(size!=1&&item is 0 or >int.MaxValue)throw new ProtocolException("Invalid collection item");
        return new(body[0],size==8?BinaryPrimitives.ReadUInt16LittleEndian(body[2..]):(ushort)0,item);
    }

    public static byte[] Accepted(ushort opcode,LocalCollectBoxRequest request)
    {
        if(opcode==1015)return [1,request.Box];
        if(opcode is 1016 or 1017)return [1];
        if(opcode!=1018)throw new ProtocolException("Unknown collection reply");
        var body=new byte[]{1,request.Box,0,0,0,0};
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),request.Item);
        return body;
    }

    public static byte[] State(byte box,bool selected,uint seconds,bool permanent,IReadOnlyList<uint> items)
    {
        var body=new byte[8+checked((byte)items.Count)*4];
        body[0]=box;body[1]=(byte)(selected?1:0);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),seconds);
        body[6]=(byte)(permanent?1:0);body[7]=(byte)items.Count;
        for(int i=0;i<items.Count;i++)BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8+i*4),items[i]);
        return body;
    }
}
