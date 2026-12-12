namespace Serve100.Protocol;

public static class LocalUniqueAvatarActionPackets
{
    public static byte Read(ReadOnlySpan<byte> body,bool client110=false)
    {
        if(body.Length!=20)throw new ProtocolException("Unique avatar action requires the native20B request");
        // 03C0C09B writes only the final I32; the preceding stack bytes are opaque.
        uint action=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body[16..]);
        // 110CN also issues a reset from state 2 at 0x15d9a75. Keep 100CN strict.
        if(client110&&action==0)return 1;
        return action is >=1 and <=4?(byte)action:throw new ProtocolException("Unknown unique avatar action");
    }
    public static byte[] Rejected()=>new PacketWriter(3).U8(0).U16(19).Bytes();
}
