using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record Client110RepurchaseRequest(byte Index, uint NpcId);
public sealed record Client110ExperienceBookRequest(ushort Slot, byte CountOrFlag);
public sealed record Client110BoxReward(uint TemplateId, uint QuantityOrSeed, byte AttachType = 0, byte Extra = 0);
public sealed record Client110ClassChangeScrollRequest(ushort Slot, byte Grow, byte Mode, bool HasExplicitMode);
public sealed record Client110MaterialBuySlot(byte List, ushort Slot);
public sealed record Client110MaterialBuyRequest(
    uint TemplateId,
    uint Count,
    uint Shop,
    uint NpcOrRequiredCount,
    Client110MaterialBuySlot[] MaterialSlots);

/// <summary>
/// Native 110CN NPC commerce, repurchase, consumable/box, and class-change scroll packet layouts
/// verified against unpacked 110CN DNF.exe producers and consumers.
/// </summary>
public static class Client110CommercePackets
{
    public const ushort ValorTraceCountsOpcode = 2269;

    // Native 0xCF9A70 reads a single 20-byte record and resolves its first DWORD through the NPC list.
    public static byte[] ValorTraceCounts(uint npc,ushort goldUsed,ushort medalsUsed)
        => new PacketWriter(20).U32(npc).U32(0).U32(0).U32(0).U16(medalsUsed).U16(goldUsed).Bytes();

    // Native C885 producer 0x3326de0 / ACK 885 consumer 0x3326350 (ENUM_CMDPACKET_TRADING_SYSTEM, slot 3 Twofish256 bs=16B).
    public const ushort TradingSystemOpcode = 885;
    public const int TradingSystemRequestBytes = 4;      // U32 npcId
    public const int TradingSystemAcceptedBytes = 193;   // U8(1) + U32(npcId) + 124 + 64
    public const int TradingSystemSlotBytes = 30;        // I32(count) + I32[30]
    public const int TradingSystemRejectedBytes = 3;     // U8(0) + U16(error)

    public const ushort BuyOpcode = 21;               // Native ACK 21 consumer 0x3f715b0
    public const ushort MaterialBuyOpcode = 742;      // Native C742 UI 0x444(0x36a96fb)/0x445(0x2e7a045); ACK 21 closes both UIs
    public const ushort ExperienceBookOpcode = 30;    // Native C30 producer 0x46961d0
    public const ushort BoxOpenOpcode = 160;          // Native ACK 160 consumer 0x3fa4220
    public const ushort RepurchaseListOpcode = 292;   // Native NOTI 292 consumer 0x3fe5300
    public const ushort RepurchaseOpcode = 310;       // Native C310 0x539704a / ACK 310 0x3f900b0
    public const ushort LevelTicketOpcode = 410;      // Native ACK 410 consumer 0x3f94860
    public const ushort ImageCommunicationUseOpcode = 467; // Native C467 0x4425c20 (0B) / ACK 467 0x3f88160 (9B)
    public const ushort ClassChangeScrollOpcode = 494; // Native C494 0x2aad13e (3B) / 0x2d532d1 (4B)

    public const uint ImageCommunicationFeeGold = 10_000;

    /// <summary>
    /// 110CN ACK467 (ENUM_CMDPACKET_IMAGE_COMMUNICATION_EQUIPMENT_USE, RVA 0x3f88160)：
    /// 成功分支读 U8(1) + U32(feeGold) + U32(remainingGold)，并调 0x4425a90 更新本地金币后打开视频通信对话窗。
    /// </summary>
    public static byte[] ImageCommunicationAccepted(uint feeGold, uint remainingGold)
        => new PacketWriter(9).U8(1).U32(feeGold).U32(remainingGold).Bytes();

    public static byte[] ImageCommunicationRejected(uint errorCode = 1)
        => new PacketWriter(5).U8(0).U32(errorCode).Bytes();

    public const int ItemRow100Bytes = 153;           // 0x99 (100-cap native item row)
    public const int ItemRow110Bytes = 188;           // 0xBC (110CN native item row)
    public const int ItemRowPaddingBytes = ItemRow110Bytes - ItemRow100Bytes; // 35 trailing zero bytes

    public const int BuyAcceptedFixedBytes = 206;     // 1 + 4*4 + 188 + 1
    public const int RepurchaseEntryBytes = 4 + ItemRow110Bytes; // 192
    public const int RepurchaseRequestBytes = 5;
    public const int ExperienceBookRequestBytes = 3;
    public const int LevelTicketAcceptedBytes = 16;
    public const int BoxOpenHeaderBytes = 19;
    public const int BoxOpenRewardBytes = 11;

    private static readonly byte[] ZeroItemPadding = new byte[ItemRowPaddingBytes];

    // Native item constructor 0x13faf40 preserves all offsets [0x00..0x98] from 100-cap 153B rows
    // and zero-initializes the appended 35B [0x99..0xBB].
    public static byte[] ToItemRow188(ReadOnlySpan<byte> row153Or188)
    {
        if (row153Or188.Length == ItemRow110Bytes)
            return row153Or188.ToArray();
        if (row153Or188.Length == ItemRow100Bytes)
        {
            byte[] row188 = new byte[ItemRow110Bytes];
            row153Or188.CopyTo(row188);
            return row188;
        }
        throw new ProtocolException($"110CN item row must be {ItemRow100Bytes} or {ItemRow110Bytes} bytes");
    }

    // Native ACK 21 consumer (0x3f715b0):
    // [0]=U8(1), [1..4]=U32(gold), [5..8]=U32(medal), [9..12]=U32(reserved), [13..16]=U32(cera),
    // [17..204]=Raw(188 firstItem), [205]=U8(tailCount=0).
    public static byte[] BuyAccepted(uint gold, uint medal, uint reserved, uint cera, ReadOnlySpan<byte> row153Or188)
    {
        var writer = new PacketWriter(BuyAcceptedFixedBytes)
            .U8(1)
            .U32(LocalCommercePackets.GoldView(gold))
            .U32(medal)
            .U32(reserved)
            .U32(cera);
        WriteItemRow188(writer, row153Or188);
        return writer.U8(0).Bytes();
    }

    public static byte[] BuyAccepted(
        uint gold,
        uint medal,
        uint reserved,
        uint cera,
        ReadOnlySpan<byte> row153Or188,
        IReadOnlyList<(uint TemplateId, uint Count, ushort Slot)> tailRows)
    {
        ArgumentNullException.ThrowIfNull(tailRows);
        if (tailRows.Count > byte.MaxValue)
            throw new ProtocolException("110CN ACK 21 tail row count exceeds U8");

        var writer = new PacketWriter(BuyAcceptedFixedBytes + tailRows.Count * 10)
            .U8(1)
            .U32(LocalCommercePackets.GoldView(gold))
            .U32(medal)
            .U32(reserved)
            .U32(cera);
        WriteItemRow188(writer, row153Or188);
        writer.U8((byte)tailRows.Count);
        for (int i = 0; i < tailRows.Count; i++)
            writer.U32(tailRows[i].TemplateId).U32(tailRows[i].Count).U16(tailRows[i].Slot);
        return writer.Bytes();
    }

    public static byte[] BuyAccepted(uint gold, uint medal, uint cera, LocalCommerceItemView first)
    {
        ArgumentNullException.ThrowIfNull(first);
        return BuyAccepted(gold, medal, 0, cera, LocalEquipmentSelectionPackets.NativeRow(first));
    }

    public static byte[] BuyRejected(ushort error = 4) => new PacketWriter(3).U8(0).U16(error).Bytes();

    // Native C885 (0x3326de0) sends exactly U32 npcId when the client opens a trading-system shop.
    public static uint ReadTradingSystem110(ReadOnlySpan<byte> body)
    {
        if (body.Length != TradingSystemRequestBytes)
            throw new ProtocolException($"110CN trading system open requires {TradingSystemRequestBytes} bytes");
        return BinaryPrimitives.ReadUInt32LittleEndian(body);
    }

    // Native ACK885 consumer 0x3326350: U8(1) + U32(npcId) + [I32(count) + I32[30](particularItemIds)] + 64B.
    // The trailing 64B stays zero, so the client keeps the etc/tradingsystem.etc static prices.
    public static byte[] TradingSystemOpenAccepted(uint npc, IReadOnlyList<uint> particularItemIds)
    {
        ArgumentNullException.ThrowIfNull(particularItemIds);
        if (npc is 0 or uint.MaxValue || particularItemIds.Count > TradingSystemSlotBytes
            || particularItemIds.Any(id => id is 0 or > int.MaxValue))
            throw new ProtocolException("110CN trading system open projection is invalid");
        var writer = new PacketWriter(TradingSystemAcceptedBytes).U8(1).U32(npc).I32(particularItemIds.Count);
        for (int i = 0; i < TradingSystemSlotBytes; i++)
            writer.I32(i < particularItemIds.Count ? checked((int)particularItemIds[i]) : 0);
        for (int i = 0; i < 16; i++)
            writer.U32(0);
        return writer.Bytes();
    }

    public static byte[] TradingSystemOpenRejected(ushort error = 4)
        => new PacketWriter(TradingSystemRejectedBytes).U8(0).U16(error).Bytes();

    // Native 110CN C21 producers (0x5396920..0x539747f, 0x8df146):
    // 17B = U32(itemId) + U32(count) + U32(shopId) + U32(npcId) + U8(buyKind 0..6).
    // Quick/remote/equipment-book shops (manager 0x2ef) legitimately set buyKind=5 or 3/4/6.
    public static LocalNpcBuyRequest ReadBuy110(ReadOnlySpan<byte> body)
    {
        if (body.Length != 17 || body[16] > 6)
            throw new ProtocolException("110CN NPC buy requires 17 bytes and valid buyKind (0..6)");
        var reader = new PacketReader(body);
        uint item = reader.U32();
        uint count = reader.U32();
        uint shop = reader.U32();
        uint npc = reader.U32();
        byte kind = reader.U8();
        reader.End();
        // 110CN 0x5396bd5: the Daphne weekly window always writes shop=0, npc=30, kind=6.
        bool daphne = shop == 0 && npc == 30 && kind == 6 && count == 1;
        if (item is 0 or uint.MaxValue || count > ushort.MaxValue || (shop == 0 && !daphne)
            || (npc == 2 && shop == uint.MaxValue && count != 1))
            throw new ProtocolException("110CN NPC buy identity/count/shop outside native range");
        return new LocalNpcBuyRequest(item, count, shop, npc) { BuyKind = kind };
    }

    // Native 110CN C742 (0x2e6) producers: UI 0x444 (0x36a96fb) and UI 0x445 (0x2e7a045).
    // Layout: U32(itemId) + U32(count) + U32(shopId) + U32(npcIdOrRequiredCount) + N * [U8(list) + U16(slot)].
    public static Client110MaterialBuyRequest ReadMaterialBuy742(ReadOnlySpan<byte> body)
    {
        if (body.Length < 16 || (body.Length - 16) % 3 != 0)
            throw new ProtocolException("110CN C742 material buy length must be 16 + 3*N bytes");
        int slotCount = (body.Length - 16) / 3;
        if (slotCount > 16)
            throw new ProtocolException("110CN C742 material buy slot count exceeds native range");
        var reader = new PacketReader(body);
        uint item = reader.U32();
        uint count = reader.U32();
        uint shop = reader.U32();
        uint npcOrRequiredCount = reader.U32();
        var slots = new Client110MaterialBuySlot[slotCount];
        for (int i = 0; i < slotCount; i++)
            slots[i] = new Client110MaterialBuySlot(reader.U8(), reader.U16());
        reader.End();
        if (item is 0 or uint.MaxValue || count > ushort.MaxValue || shop == 0
            || (npcOrRequiredCount == 2 && shop == uint.MaxValue))
            throw new ProtocolException("110CN C742 material buy identity/count/shop outside native range");
        return new Client110MaterialBuyRequest(item, count, shop, npcOrRequiredCount, slots);
    }

    // Helper for Client110PacketCodec.TrimKnownC2SPadding (C742 uses slot 0, BlockSize = 16).
    public static int? TryMaterialBuy742Length(ReadOnlySpan<byte> decryptedBody, int blockSize)
    {
        if (decryptedBody.Length < 16 || blockSize <= 0)
            return null;
        int lastNonZero = -1;
        for (int i = decryptedBody.Length - 1; i >= 16; i--)
        {
            if (decryptedBody[i] != 0)
            {
                lastNonZero = i;
                break;
            }
        }
        int aligned = lastNonZero < 0
            ? 16
            : 16 + ((lastNonZero - 16 + 1 + 2) / 3) * 3;
        if (aligned > decryptedBody.Length || decryptedBody.Length - aligned >= blockSize || (aligned - 16) / 3 > 16)
            return null;
        return aligned;
    }

    // Native NOTI 292 consumer (0x3fe5300): U8(count) + count * [U32(repurchasePrice) + Raw(188)].
    public static byte[] RepurchaseList(IReadOnlyList<(uint Price, byte[] Row188)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count > byte.MaxValue)
            throw new ProtocolException("110CN repurchase list exceeds U8 count");

        var writer = new PacketWriter(1 + entries.Count * RepurchaseEntryBytes).U8((byte)entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Row188 is null)
                throw new ProtocolException("110CN repurchase item row cannot be null");
            writer.U32(entry.Price);
            WriteItemRow188(writer, entry.Row188);
        }
        return writer.Bytes();
    }

    // Native C310 producer (0x539704a / 0x539771f): U8(repurchaseIndex) + U32(npcId) = 5B.
    public static Client110RepurchaseRequest ReadRepurchaseRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length != RepurchaseRequestBytes)
            throw new ProtocolException("110CN repurchase request must be 5 bytes");

        var reader = new PacketReader(body);
        byte index = reader.U8();
        uint npcId = reader.U32();
        reader.End();
        return new Client110RepurchaseRequest(index, npcId);
    }

    // Native ACK 310 consumer (0x3f900b0): success = U8(1) + U16(targetSlot); failure = U8(0) + U16(error).
    public static byte[] RepurchaseAccepted(ushort targetSlot) => new PacketWriter(3).U8(1).U16(targetSlot).Bytes();

    public static byte[] RepurchaseRejected(ushort error = 0) => new PacketWriter(3).U8(0).U16(error).Bytes();

    // Native C30 producer (0x46961d0): U16(slot) + U8(countOrFlag) = 3B.
    public static Client110ExperienceBookRequest ReadExperienceBook(ReadOnlySpan<byte> body)
    {
        if (body.Length != ExperienceBookRequestBytes)
            throw new ProtocolException("110CN experience book request must be 3 bytes");

        var reader = new PacketReader(body);
        ushort slot = reader.U16();
        byte countOrFlag = reader.U8();
        reader.End();
        return new Client110ExperienceBookRequest(slot, countOrFlag);
    }

    // Native ACK30 consumer (0x3f881d0):
    // kind 0 (0x3f88570): SP_GET + string 0x303 + adds award to both skill pages' SP.
    // kind 1 (0x3f887fa): string 0x304 + normal EXP update.
    // kind 17 / 0x11 (0x3f886d2): SP_GET + string 0x331c + adds award to TP and refreshes TP UI.
    // kind 25 / 0x19 (0x3f88f75): display-only EXP text (used for mastery capsules with N37 sync).
    public const byte ExperienceBookKindSkillPoint = 0;
    public const byte ExperienceBookKindExperience = 1;
    public const byte ExperienceBookKindTraitPoint = 17;
    public const byte ExperienceBookKindMasteryDisplay = 25;

    public static byte[] ExperienceBookAccepted(ushort slot, uint award, bool mastery = false)
        => ExperienceBookAccepted(slot, award, mastery ? ExperienceBookKindMasteryDisplay : ExperienceBookKindExperience);

    public static byte[] ExperienceBookAccepted(ushort slot, uint award, byte kind)
        => new PacketWriter(12)
            .U8(1)
            .U16(slot)
            .U8(kind)
            .U32(award)
            .U16(0)
            .U16(0)
            .Bytes();

    // Native ACK 410 consumer (0x3f94860):
    // [0]=U8(1), [1..2]=U16(slot), [3]=U8(list), [4..11]=U64(experienceDelta), [12..13]=U16(spDelta), [14..15]=U16(tpDelta).
    public static byte[] LevelTicketAccepted(ushort slot, byte list, ulong experienceDelta, ushort spDelta, ushort tpDelta)
        => new PacketWriter(LevelTicketAcceptedBytes)
            .U8(1)
            .U16(slot)
            .U8(list)
            .U64(experienceDelta)
            .U16(spDelta)
            .U16(tpDelta)
            .Bytes();

    public static byte[] LevelTicketAccepted(LocalLevelTicketRequest request, ulong experienceDelta, ushort spDelta, ushort tpDelta)
    {
        ArgumentNullException.ThrowIfNull(request);
        return LevelTicketAccepted(request.Slot, request.List, experienceDelta, spDelta, tpDelta);
    }

    public static byte[] LevelTicketRejected(ushort error = 0) => new PacketWriter(3).U8(0).U16(error).Bytes();

    // Native ACK 160 consumer (0x3fa4220):
    // Header (19B): U8(1) + U16(displayMode) + U32(boxTemplateId) + U16(slot) + U32(openedCount) + U32(0) + U16(rewardCount).
    // Per reward (11B): U32(templateId) + U32(quantityOrSeed) + U8(0) + U8(attachType) + U8(extra).
    public static byte[] BoxOpenAccepted(
        uint boxTemplateId,
        ushort slot,
        IReadOnlyList<Client110BoxReward> rewards,
        uint openedCount = 1,
        ushort displayMode = 0)
    {
        ArgumentNullException.ThrowIfNull(rewards);
        if (boxTemplateId is 0 or uint.MaxValue || openedCount == 0 || rewards.Count > ushort.MaxValue)
            throw new ProtocolException("110CN box open identity, opened count, or reward count is invalid");

        var writer = new PacketWriter(BoxOpenHeaderBytes + rewards.Count * BoxOpenRewardBytes)
            .U8(1)
            .U16(displayMode)
            .U32(boxTemplateId)
            .U16(slot)
            .U32(openedCount)
            .U32(0)
            .U16((ushort)rewards.Count);
        for (int i = 0; i < rewards.Count; i++)
        {
            var reward = rewards[i];
            if (reward is null)
                throw new ProtocolException("110CN box reward entry cannot be null");
            writer.U32(reward.TemplateId).U32(reward.QuantityOrSeed).U8(0).U8(reward.AttachType).U8(reward.Extra);
        }
        return writer.Bytes();
    }

    public static byte[] SelectionBoxOpened(
        uint boxTemplateId,
        ushort slot,
        IReadOnlyList<LocalSelectionBoxReward> rewards,
        uint openedCount = 1,
        ushort displayMode = 0)
    {
        ArgumentNullException.ThrowIfNull(rewards);
        if (rewards.Count == 0)
            throw new ProtocolException("110CN selection box requires at least one reward row");

        var mapped = new Client110BoxReward[rewards.Count];
        for (int i = 0; i < rewards.Count; i++)
        {
            var reward = rewards[i];
            if (reward is null)
                throw new ProtocolException("110CN box reward entry cannot be null");
            mapped[i] = new Client110BoxReward(reward.TemplateId, reward.QuantityOrSeed, reward.AttachType);
        }
        return BoxOpenAccepted(boxTemplateId, slot, mapped, openedCount, displayMode);
    }

    public static byte[] BoxOpenRejected(ushort error = 0) => new PacketWriter(3).U8(0).U16(error).Bytes();

    // Native C494 producers:
    // - 3B form (0x2aad13e / 0x4590e97): U16(slot) + U8(grow) (implicit mode = 0)
    // - 4B form (0x2d532d1 / 0x2d55d6b): U16(slot) + U8(grow) + U8(mode)
    public static Client110ClassChangeScrollRequest ReadClassChangeScroll(ReadOnlySpan<byte> body)
    {
        if (body.Length == 3)
            return new Client110ClassChangeScrollRequest(BinaryPrimitives.ReadUInt16LittleEndian(body), body[2], 0, HasExplicitMode: false);
        if (body.Length == 4)
            return new Client110ClassChangeScrollRequest(BinaryPrimitives.ReadUInt16LittleEndian(body), body[2], body[3], HasExplicitMode: true);
        throw new ProtocolException("110CN class change scroll request must be 3 or 4 bytes");
    }

    // Helper for Client110PacketCodec.TrimKnownC2SPadding (C494 uses AES-128-ECB slot 4, BlockSize = 16).
    public static int? TryClassChangeScrollLength(ReadOnlySpan<byte> body)
    {
        if (body.Length is 3 or 4)
            return body.Length;
        if (body.Length < 3)
            return null;
        // Both 3B and 4B(mode=0) pad identically to 16B with body[3]==0; trimming padded bodies to 4B
        // preserves mode (0 or 1) and stays accepted by both ReadClassChangeScroll and LocalClassChangePackets.ReadTicket.
        return 4;
    }

    private static void WriteItemRow188(PacketWriter writer, ReadOnlySpan<byte> row153Or188)
    {
        if (row153Or188.Length == ItemRow110Bytes)
        {
            writer.Raw(row153Or188);
            return;
        }
        if (row153Or188.Length == ItemRow100Bytes)
        {
            writer.Raw(row153Or188).Raw(ZeroItemPadding);
            return;
        }
        throw new ProtocolException($"110CN item row must be {ItemRow100Bytes} or {ItemRow110Bytes} bytes");
    }
}
