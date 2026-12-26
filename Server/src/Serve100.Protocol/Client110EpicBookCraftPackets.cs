using System.Buffers.Binary;
namespace Serve100.Protocol;

public static class Client110EpicBookCraftPackets
{
    public const ushort Opcode=780;
    public const int RequestBytes=4;
    // DNF.exe 34428D0 -> 333EA90 -> sender 333EAB9..333EADD.
    // Class1 registration 3FABDDE, callback 3F7F330 consumes success/error only.
    public static uint Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=RequestBytes)throw new ProtocolException("Epic book craft expects exactly one U32");
        uint equipment=BinaryPrimitives.ReadUInt32LittleEndian(body);
        if(equipment is 0 or >int.MaxValue)throw new ProtocolException("Invalid epic book equipment identity");
        return equipment;
    }
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected(ushort error=4)=>new PacketWriter().U8(0).U16(error).Bytes();
}
