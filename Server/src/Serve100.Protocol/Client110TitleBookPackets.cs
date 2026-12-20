using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record Client110TitleBookGetRequest(
    uint DstContainerType,
    uint DstSlot,
    uint ItemId,
    uint TitleBookCategory,
    uint TitleBookSlot);

public sealed record Client110TitleBookWireItem(
    ushort SlotIndex,
    uint ItemId,
    uint QualitySeed,
    byte UpgradeAndAmp,
    ushort Durability,
    byte SealFlag,
    uint EnchantCardId,
    ushort AmpValue,
    ushort TitleEnchantTableId,
    ushort TitleEnchantOptionId,
    uint ExpireTime,
    byte TailFlag = 0);

/// <summary>
/// Native 110CN Title Book packets verified against DNF.exe:
///   C404 (0x46896e0, 20B) -> ACK404 (0x3f9fc60): 17B success / 11B fail (unlocks both containers!)
///   C405 (0x46815f0/0x46896e0, 20B) -> ACK405 (0x3f9f240): 17B success / 11B fail (unlocks both containers!)
///   N344 (0x3fec750): per-category (0..4) compact title list (11B header + count * (31 or 35)B)
///   C415 (0x536b930, 2B, no ACK): query other online user's title book
/// </summary>
public static class Client110TitleBookPackets
{
    public const ushort PutOpcode = Client110PreferencePackets.TitleBookPutOpcode; // 404
    public const ushort GetOpcode = 405;
    public const ushort CloneOpcode = 560;
    public const int CloneRequestBytes = 4;
    public static bool TryReadClone(ReadOnlySpan<byte> body, out uint titleId)
    {
        titleId = body.Length == CloneRequestBytes
            ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body) : 0;
        return body.Length == CloneRequestBytes;
    }

    public static byte[] CloneAccepted(uint id) => new PacketWriter(5).U8(1).U32(id).Bytes();
    public static byte[] CloneRejected() => [0, 2, 0];

    public const ushort OtherUserListOpcode = 415;
    public const ushort ListNoticeOpcode = 344;

    public const int PutRequestBytes = 20;
    public const int GetRequestBytes = 20;
    public const int OtherUserListRequestBytes = 2;

    public static byte[] PutAccepted(uint srcInvenType, uint srcSlot, uint titleBookCategory, uint titleBookSlot)
        => new PacketWriter(17).U8(1).U32(srcInvenType).U32(srcSlot).U32(titleBookCategory).U32(titleBookSlot).Bytes();

    public static byte[] PutRejected(ushort errorCode, uint srcInvenType, uint titleBookCategory)
        => Client110PreferencePackets.TitleBookPutRejected(errorCode, srcInvenType, titleBookCategory);

    public static Client110TitleBookGetRequest ReadGet(ReadOnlySpan<byte> body)
    {
        if (body.Length != GetRequestBytes)
            throw new ProtocolException("110CN title-book get requires 20 bytes");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[8..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[12..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[16..]));
    }

    // Native ACK405 (0x3f9f240): 17B success (1 + 4*U32); 11B failure (1 + U16 err + 2*U32 unlock tail).
    public static byte[] GetAccepted(uint dstContainerType, uint dstSlot, uint titleBookCategory, uint titleBookSlot)
        => new PacketWriter(17).U8(1).U32(dstContainerType).U32(dstSlot).U32(titleBookCategory).U32(titleBookSlot).Bytes();

    public static byte[] GetRejected(ushort errorCode, uint dstContainerType, uint titleBookCategory)
        => new PacketWriter(11).U8(0).U16(errorCode).U32(dstContainerType).U32(titleBookCategory).Bytes();

    public static ushort ReadOtherUserList(ReadOnlySpan<byte> body)
    {
        if (body.Length != OtherUserListRequestBytes)
            throw new ProtocolException("110CN other-user title-book request requires 2 bytes");
        return BinaryPrimitives.ReadUInt16LittleEndian(body);
    }

    // Native N344 (0x3fec750):
    //   +0 U8(isOtherUserFlag) +1 U16(peerId) +3 U32(categoryIndex 0..4) +7 U32(itemCount)
    //   per item: U16(slot) U32(itemId) U32(qualitySeed) U8(upgradeAndAmp) U16(durability)
    //             U8(sealFlag) U32(enchantCardId) U8(0) U8(0) U16(ampValue)
    //             U32(extLen: 0 or 4) [byte[extLen]] U32(expireTime) U8(tailFlag)
    public static byte[] ListNotice(
        bool isOtherUser,
        ushort peerId,
        uint categoryIndex,
        IReadOnlyList<Client110TitleBookWireItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var writer = new PacketWriter(11 + items.Count * 35)
            .U8(isOtherUser ? (byte)1 : (byte)0)
            .U16(peerId)
            .U32(categoryIndex)
            .U32(checked((uint)items.Count));

        foreach (var item in items)
        {
            writer.U16(item.SlotIndex)
                .U32(item.ItemId)
                .U32(item.QualitySeed)
                .U8(item.UpgradeAndAmp)
                .U16(item.Durability)
                .U8(item.SealFlag)
                .U32(item.EnchantCardId)
                .U8(0) // reservedUnused
                .U8(0) // param20
                .U16(item.AmpValue);

            if (item.TitleEnchantTableId != 0 && item.TitleEnchantOptionId != 0)
            {
                writer.U32(4)
                    .U16(item.TitleEnchantTableId)
                    .U16(item.TitleEnchantOptionId);
            }
            else
            {
                writer.U32(0);
            }

            writer.U32(item.ExpireTime)
                .U8(item.TailFlag);
        }

        return writer.Bytes();
    }
}
