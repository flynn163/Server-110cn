using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct LocalAradGabrielWireOffer(uint ItemId, uint Stock, uint Price);

public static class LocalAradGabrielPackets
{
    public const ushort BuyOpcode = 1803;
    public const ushort CloseOpcode = 1804;
    public const ushort NoticeOpcode = 1884;

    // Native 110CN C1803 (0x142a8a9c0, Khazad bs=8B): U32(itemId) = 4B (padded to 8B with zeros).
    public static uint ReadBuy(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (4 or 8))
            throw new ProtocolException($"Invalid Arad Gabriel buy length: {body.Length}");
        if (body.Length == 8 && body[4..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("Invalid Arad Gabriel buy padding");
        uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (itemId == 0)
            throw new ProtocolException("Arad Gabriel buy requires non-zero item id");
        return itemId;
    }

    // Native 110CN C1804 (0x142a8a990, Noekeon bs=16B): 0B logical (padded to 16B with zeros).
    public static void ReadClose(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (0 or 16))
            throw new ProtocolException($"Invalid Arad Gabriel close length: {body.Length}");
        if (body.Length > 0 && body.IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("Invalid Arad Gabriel close padding");
    }

    // Native 110CN N1884 (0x142a88a60, slot=8 bs=8B):
    // U32(isOpen: 1/0) + U32(dailyOpens) + U32(count) + count * (U32 itemId + U32 boughtCount + U32 price).
    // Note: 0x142a88ab4 stores field #2 into [Gabriel+0x04], which 0x1427b05ac displays alongside
    // [AdventureMgr+0x484] (daily open count) — there is no client-side duration/expiry timer.
    // 0x142a88ae0 reads itemId->+0x00, boughtCount->+0x0C (checked `< [AdventureMgr+0x488]` in 0x142a88180;
    // sending 1 causes auto-close C1804), price->+0x08, sets +0x04=1 and currency(+0x10)=3 (Points3).
    public static byte[] Notice(bool isOpen, uint dailyOpens, IReadOnlyList<LocalAradGabrielWireOffer> items)
    {
        int count = isOpen ? items.Count : 0;
        var writer = new PacketWriter(checked(12 + count * 12));
        writer.U32(isOpen ? 1u : 0u);
        writer.U32(dailyOpens);
        writer.U32(checked((uint)count));
        for (int i = 0; i < count; i++)
        {
            var row = items[i];
            writer.U32(row.ItemId).U32(row.Stock).U32(row.Price);
        }
        return writer.Bytes();
    }
}
