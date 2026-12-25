using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

/// <summary>
/// 110CN 史诗祈愿协议（DNF.exe 实证）：
/// - C1346 (UPDATE_WISH_ITEM): U8 tabType + U8 count (0..5) + count * U32 itemId（允许尾部 ECB 零填充）。
/// - ACK1346 (0x142b1bbc0): U8 result（1 = 成功弹窗 0xa6bb，0 = 失败弹窗 0xa6bc）。
/// - N1280 (0x142b1bc00, WISH_ITEM_INFO): U8 groupCount（固定写 2，触发客户端清空整张祈愿表后重建）
///   + 2 * [U8 tabType + U8 count + count * U32 itemId]。
/// </summary>
public static class Client110WishPackets
{
    public const ushort UpdateWishOpcode = 1346;
    public const ushort WishInfoNoticeOpcode = 1280;
    public const int MaxWishSlots = 5;

    public static bool TryReadUpdateWish(ReadOnlySpan<byte> body, out byte tabType, out ImmutableArray<uint> itemIds)
    {
        tabType = 0;
        itemIds = [];
        if (body.Length < 2)
            return false;

        tabType = body[0];
        byte count = body[1];
        if (count > MaxWishSlots)
            return false;

        int payloadLength = 2 + count * 4;
        if (body.Length < payloadLength)
            return false;

        // 110CN client110-ecb 可能在有效载荷后追加 0x00 对齐填充（如 22B -> 32B）
        for (int i = payloadLength; i < body.Length; i++)
        {
            if (body[i] != 0)
                return false;
        }

        var builder = ImmutableArray.CreateBuilder<uint>(count);
        for (int i = 0; i < count; i++)
            builder.Add(BinaryPrimitives.ReadUInt32LittleEndian(body[(2 + i * 4)..]));
        itemIds = builder.ToImmutable();
        return true;
    }

    public static byte[] UpdateWishAccepted() => [1];

    public static byte[] UpdateWishRejected() => [0];

    public static byte[] WishInfoNotice(IReadOnlyList<uint> ordinaryItems, IReadOnlyList<uint> superItems)
    {
        ArgumentNullException.ThrowIfNull(ordinaryItems);
        ArgumentNullException.ThrowIfNull(superItems);
        int count0 = Math.Min(ordinaryItems.Count, MaxWishSlots);
        int count1 = Math.Min(superItems.Count, MaxWishSlots);
        var writer = new PacketWriter(1 + 2 + count0 * 4 + 2 + count1 * 4)
            .U8(2) // groupCount == 2 -> DNF.exe 0x142b1bc3e 清空整个祈愿表再重新填充两页
            .U8(0)
            .U8((byte)count0);
        for (int i = 0; i < count0; i++)
            writer.U32(ordinaryItems[i]);
        writer.U8(1).U8((byte)count1);
        for (int i = 0; i < count1; i++)
            writer.U32(superItems[i]);
        return writer.Bytes();
    }
}
