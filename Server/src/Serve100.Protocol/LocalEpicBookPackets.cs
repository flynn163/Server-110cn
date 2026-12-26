namespace Serve100.Protocol;

public static class LocalEpicBookPackets
{
    public const ushort Opcode=1140;
    // 110CN client E33229FD: RVA 3FFA1CC registers 3FD5470. Mode zero clears the book, then each pair
    // sets an absolute count (RVA 333EA49-333EA5A), followed by the epic book UI refresh.
    public static byte[] Snapshot(IReadOnlyDictionary<uint,int> counts)
    {
        var writer=new PacketWriter().U8(0).I32(counts.Count);
        foreach(var (piece,count) in counts.OrderBy(pair=>pair.Key))
        {
            if(piece is 0 or >int.MaxValue||count<=0)throw new ProtocolException("Invalid epic book row");
            writer.U32(piece).I32(count);
        }
        return writer.Bytes();
    }
}
