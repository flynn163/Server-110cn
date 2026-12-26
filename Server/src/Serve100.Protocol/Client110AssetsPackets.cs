using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record Client110SortRequest(byte List, byte Category, ushort[] NewPositions);

/// <summary>
/// Native 110CN inventory/cargo/worn item row (188B = 153B legacy + 35B zero extension),
/// Mode 0 35B equipment visual summary (0x144301710), and non-protobuf C20 sort request (0x144698cb0).
/// Verified against unpacked 110CN DNF.exe consumers (N13=0x143fdda00, N14=0x143fed210).
/// </summary>
public static class Client110AssetsPackets
{
    public const int ItemRowBytes = 188;
    public const int LegacyItemRowBytes = 153;
    public const int ExtensionZeroBytes = 35;
    public const int Mode0EquipmentSummaryBytes = 35;
    public const ushort MaximumSortPositions = 512;
    public const ushort SortCommandOpcode = 20;
    public const ushort DiscardCommandOpcode = 18;
    public const ushort BagSortLockOpcode = 705;
    public const ushort BagSortUnlockOpcode = 706;
    public const int BagSortLockRequestLength = 3;

    public static (byte List, ushort Slot) ReadBagSortLock(ReadOnlySpan<byte> body)
    {
        if (body.Length != BagSortLockRequestLength)
            throw new ProtocolException("Invalid 110CN bag sorting lock request");
        return (body[0], BinaryPrimitives.ReadUInt16LittleEndian(body[1..]));
    }

    public static byte[] BagSortLockReply(byte list, ushort slot, bool accepted)
        => accepted
            ? new PacketWriter(4).U8(1).U8(list).U16(slot).Bytes()
            : new PacketWriter(4).U8(0).U16(1).U8(list).Bytes();

    public const ushort AccountFlagSlot = 32;
    private static readonly ushort[] OrdinaryWearSlots = [12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, AccountFlagSlot];
    private static readonly ushort[] CompactWearSlots = [12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 25, AccountFlagSlot];

    // Expands a verified 100-cap 153-byte ItemRow to the 110CN 188-byte (0xBC) layout by zero-filling bytes [153..188),
    // and optionally writing the 110CN 35-byte extension and MistGear flag.
    public static byte[] ExpandItemRow(ReadOnlySpan<byte> row153, Client110ItemExtensionView? ext = null)
    {
        if (row153.Length != LegacyItemRowBytes)
            throw new ProtocolException($"Legacy item row must be {LegacyItemRowBytes} bytes");
        byte[] row188 = new byte[ItemRowBytes];
        row153.CopyTo(row188);
        if (ext is not null)
        {
            if (ext.IsMistGear)
                row188[119] |= 0x40; // CD+0x99 bit6 (0x14447adc0)
            // 0x1444794dd: ItemRow+0x5d -> CreateData+0xdf -> equipment+0x880.
            // 0x140deb340 subtracts this byte from the material option change limit.
            if (ext.UsedCount != 0)
                row188[0x5d] = ext.UsedCount;
            BinaryPrimitives.WriteUInt16LittleEndian(row188.AsSpan(154, 2), ext.Option0);
            BinaryPrimitives.WriteUInt16LittleEndian(row188.AsSpan(156, 2), ext.Option1);
            BinaryPrimitives.WriteUInt16LittleEndian(row188.AsSpan(158, 2), ext.Option2);
            BinaryPrimitives.WriteUInt16LittleEndian(row188.AsSpan(160, 2), ext.Option3);
            BinaryPrimitives.WriteUInt16LittleEndian(row188.AsSpan(162, 2), ext.Option4);
            BinaryPrimitives.WriteUInt16LittleEndian(row188.AsSpan(164, 2), ext.Option5);
            row188[166] = ext.TransferredMask;
            BinaryPrimitives.WriteUInt64LittleEndian(row188.AsSpan(167, 8), ext.OptionExp);
            if (ext.VisualExtra10 is { Length: 10 } visual)
                visual.CopyTo(row188.AsSpan(175, 10));
            row188[185] = ext.SpecialEquipMode;
            row188[186] = ext.TransformationFlag;
            row188[187] = ext.ExtraFlags;
        }
        return row188;
    }

    public static byte[] ItemRow(LocalBagItemView item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var row=ExpandItemRow(LocalAssetsPackets.ItemRow(item), item.Client110Extension);
        // 110CN N14 -> item+0x5c4. C1421 checks the attach type in the high nibble,
        // distinct from the consumed trade count in the low nibble.
        if(item.BoundByWear)
        {
            if(!item.Equipment||item.Binding!=0||item.CompletedTrades!=1)
                throw new ProtocolException("Invalid 110CN wear-bound equipment");
            row[120]|=0x10;
        }
        return row;
    }

    // Native N14 (0x143fedcae / 0x143feddac): templateId == 0xFFFFFFFF deletes the target slot.
    // Because IsAvatar(0xFFFFFFFF) == false, delete rows are always 188 bytes for list=0 and list=3.
    public static byte[] EmptyDeleteRow(ushort slot)
    {
        byte[] row = new byte[ItemRowBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(row, slot);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2), uint.MaxValue);
        return row;
    }

    public static byte[] WalletRow(ushort slot, uint templateId, uint amount)
    {
        byte[] row = new byte[ItemRowBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(row, slot);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2), templateId);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6), amount);
        return row;
    }

    // Native N13 list=0 (0x143fdda00): U8(0) + U16(expansion) + U16(count) + count * 188B.
    public static byte[] Bag(byte expansionLevel, IReadOnlyList<LocalBagItemView> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > 370 || items.Any(x => x is null || x.Slot is < 3 or > 374)
            || items.Select(x => x.Slot).Distinct().Count() != items.Count)
            throw new ProtocolException("110CN bag capacity or slot mismatch");

        var writer = new PacketWriter(5 + items.Count * ItemRowBytes)
            .U8(0).U16(expansionLevel).U16(checked((ushort)items.Count));
        foreach (var item in items.OrderBy(x => x.Slot))
            writer.Raw(ItemRow(item));
        return writer.Bytes();
    }

    // Native N13 list=0 with wallet rows (slot 0 gold + slot 1 coin) + items, each 188B.
    public static byte[] OrdinaryBag(uint gold, uint coin, IReadOnlyList<LocalBagItemView> items, ushort expansion = 0)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (expansion is not (0 or 8 or 16 or 24) || items.Count > 370
            || items.Any(x => x is null || x.Slot is < 3 or > 374)
            || items.Select(x => x.Slot).Distinct().Count() != items.Count)
            throw new ProtocolException("110CN ordinary bag capacity or slot mismatch");

        var writer = new PacketWriter(5 + (items.Count + 2) * ItemRowBytes)
            .U8(0).U16(expansion).U16(checked((ushort)(items.Count + 2)))
            .Raw(WalletRow(0, 0, Math.Min(gold, (uint)int.MaxValue)))
            .Raw(WalletRow(1, 1, coin));
        foreach (var item in items.OrderBy(x => x.Slot))
            writer.Raw(ItemRow(item));
        return writer.Bytes();
    }

    // 110CN etc/accountcargo.etc 最高阶段为 240 格（金币上限 800,000,000），无 256 阶段；
    // 客户端点击账号仓库“存入”按钮时在 0x55fef8d 调用 0x15b9800 精确查找容量，返回 NULL 后
    // 在 0x55fef92 直接解引用 [rax+4] 导致闪退。对存量 >240 的账号下发时钳制到 240。
    public const ushort MaxAccountCargoCapacity = 240;

    // Native N13 cargo containers (0x143fdda00):
    // - list=2 (personal): U8(2) + U16(cap) + U16(cnt) + cnt*188B + U8(0) [0x143fde556 -> 0x1443013d0]
    // - list=0x31 (extended personal): U8(0x31) + U16(cap) + U16(cnt) + cnt*188B
    // - list=12 (account): U8(12) + U16(cap) + U32(gold) + U16(cnt) + cnt*188B
    public static byte[] Cargo(byte list, ushort capacity, IReadOnlyList<LocalBagItemView> items, uint gold = 0)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (list is not (2 or 12 or 0x31))
            throw new ProtocolException("Unsupported 110CN cargo list");
        if (list != 12 && gold != 0 || gold > int.MaxValue)
            throw new ProtocolException("110CN cargo gold is invalid for this container");
        ushort maxCapacity = list == 12 ? (ushort)256 : (ushort)264;
        if (capacity > maxCapacity || items.Count > capacity
            || items.Any(x => x is null || x.Slot >= capacity)
            || items.Select(x => x.Slot).Distinct().Count() != items.Count)
            throw new ProtocolException("110CN cargo capacity or slot mismatch");

        ushort wireCapacity = list == 12 && capacity > MaxAccountCargoCapacity
            && items.All(x => x.Slot < MaxAccountCargoCapacity)
            ? MaxAccountCargoCapacity
            : capacity;

        var writer = new PacketWriter(9 + items.Count * ItemRowBytes).U8(list).U16(wireCapacity);
        if (list == 12) writer.U32(gold);
        writer.U16(checked((ushort)items.Count));
        foreach (var item in items.OrderBy(x => x.Slot))
            writer.Raw(ItemRow(item));
        return list == 2 ? writer.U8(0).Bytes() : writer.Bytes();
    }

    // Inspect our outgoing N13/N14 without copying a complete bag. A full list
    // replacement invalidates even references whose numeric slot did not change.
    public static bool RefreshesSlot(ushort opcode, ReadOnlySpan<byte> body, byte list, ushort slot)
    {
        if (body.Length < 3 || body[0] != list) return false;
        if (opcode == 13) return true;
        if (opcode != 14) return false;

        int count = BinaryPrimitives.ReadUInt16LittleEndian(body[1..]);
        var rows = body[3..];
        // AvatarWorn188 always replaces slots 0..11, with variable suffixes
        // on occupied slots. Do not stride through those rows as ordinary equipment.
        if (rows.Length != count * ItemRowBytes)
            return list == 3 && count == 12 && slot < 12 && rows.Length > count * ItemRowBytes;
        for (int i = 0; i < rows.Length; i += ItemRowBytes)
            if (BinaryPrimitives.ReadUInt16LittleEndian(rows[i..]) == slot) return true;
        return false;
    }

    // Native N14 (0x143fed210): U8(list) + U16(totalCount) + totalCount * 188B (non-avatar containers).
    // List=0 is ordinary bag; list=3 is ordinary worn equipment (non-avatar slots only, no trailing U32).
    public static byte[] OrdinaryBagDelta(byte list, IReadOnlyList<LocalBagItemView> updates,
        IReadOnlyList<ushort>? deletedSlots = null)
    {
        ArgumentNullException.ThrowIfNull(updates);
        if (list is not (0 or 2 or 3 or 12 or 0x31))
            throw new ProtocolException("Unsupported 110CN ordinary delta list");

        IReadOnlyList<ushort> cleared = deletedSlots ?? [];
        if (updates.Any(x => x is null))
            throw new ProtocolException("110CN delta contains a null item row");

        int totalCount = updates.Count + cleared.Count;
        if (updates.Select(x => x.Slot).Distinct().Count() != updates.Count
            || cleared.Distinct().Count() != cleared.Count
            || updates.Any(x => cleared.Contains(x.Slot)))
            throw new ProtocolException("110CN delta contains duplicate or overlapping slots");

        switch (list)
        {
            case 0:
                if (totalCount > 370
                    || updates.Any(x => x.Slot is < 3 or > 374)
                    || cleared.Any(s => s is < 3 or > 374))
                    throw new ProtocolException("110CN ordinary bag delta slot or capacity mismatch");
                break;
            case 3:
                if (totalCount > OrdinaryWearSlots.Length
                    || updates.Any(x => !x.Equipment || !OrdinaryWearSlots.Contains(x.Slot))
                    || cleared.Any(s => !OrdinaryWearSlots.Contains(s)))
                    throw new ProtocolException("110CN ordinary worn delta requires non-avatar native equipment slots");
                break;
            case 2 or 0x31:
                if (totalCount > 264 || updates.Any(x => x.Slot >= 264) || cleared.Any(s => s >= 264))
                    throw new ProtocolException("110CN personal cargo delta slot or capacity mismatch");
                break;
            case 12:
                if (totalCount > 256 || updates.Any(x => x.Slot >= 256) || cleared.Any(s => s >= 256))
                    throw new ProtocolException("110CN account cargo delta slot or capacity mismatch");
                break;
        }

        var writer = new PacketWriter(3 + totalCount * ItemRowBytes)
            .U8(list).U16(checked((ushort)totalCount));
        foreach (var item in updates.OrderBy(x => x.Slot))
            writer.Raw(ItemRow(item));
        foreach (ushort slot in cleared.Order())
            writer.Raw(EmptyDeleteRow(slot));
        return writer.Bytes();
    }

    // Compact mode omits an empty offhand (24). Mode1 and N1331 equip the virtual account flag
    // at 32 (0x1df429). A synthetic delete there would also remove its four gems.
    public static byte[] OrdinaryWornDelta(IReadOnlyList<LocalBagItemView> worn, bool compactMedal = false)
    {
        ArgumentNullException.ThrowIfNull(worn);
        ReadOnlySpan<ushort> slots = compactMedal && worn.All(row => row is not null && row.Slot != 24)
            ? CompactWearSlots
            : OrdinaryWearSlots;

        if (worn.Count > slots.Length || worn.Any(row => row is null || !row.Equipment || !OrdinaryWearSlots.Contains(row.Slot))
            || worn.Select(row => row.Slot).Distinct().Count() != worn.Count)
            throw new ProtocolException("110CN ordinary worn projection requires distinct native equipment slots");

        if (!worn.Any(row => row.Slot == AccountFlagSlot))
            slots = slots[..^1];

        var writer = new PacketWriter(3 + slots.Length * ItemRowBytes)
            .U8(3).U16(checked((ushort)slots.Length));
        foreach (ushort slot in slots)
        {
            if (worn.SingleOrDefault(row => row.Slot == slot) is { } item)
                writer.Raw(ItemRow(item));
            else
                writer.Raw(EmptyDeleteRow(slot));
        }
        return writer.Bytes();
    }

    // Native N2 Mode 0 / Roster equipment summary consumer (0x144301710):
    // 1B slot + 4B templateId + Block(avatarColors) + 1B reinforcementFlags + 1B extra1 + 1B extra2
    // + 10B visualExtra + 4B linkedTemplateId + 4B linkedTemplateId2 + [slot==9&&linked>0: Block(linkedRaw)]
    // + 4B reserved + 1B reserved = 35B baseline (+16B over 100-cap 19B).
    public static byte[] Mode0EquipmentSummary(LocalEquipmentView? item, byte emptySlot = 0)
    {
        if (item is null)
        {
            if (emptySlot > 36)
                throw new ProtocolException("110CN Mode 0 equipment summary slot out of range");
            return new PacketWriter(Mode0EquipmentSummaryBytes)
                .U8(emptySlot)
                .U32(uint.MaxValue)
                .U32(0)                 // empty AvatarColors length
                .U8(0)                  // reinforcementFlags
                .U8(0)                  // 110CN extra1 (0x144301804)
                .U8(0)                  // 110CN extra2 (0x144301810)
                .Raw(new byte[10])      // 110CN visualExtra10 (0x144301896 x10)
                .U32(0)                 // linkedTemplateId
                .U32(0)                 // 110CN linkedTemplateId2 (0x144301908)
                .U32(0)                 // reserved U32 (0x14430192d)
                .U8(0)                  // reserved U8 (0x144301939)
                .Bytes();
        }

        return Client110EntryPackets.EquipmentSummary35(item);
    }

    // Native N13 list=38 medal & guardian-gem inventory (188B item rows).
    public static byte[] MedalInventory188(IReadOnlyList<LocalBagItemView> medals)
    {
        ArgumentNullException.ThrowIfNull(medals);
        if (medals.Count > 112 || medals.Select(row => row.Slot).Distinct().Count() != medals.Count
            || medals.Any(row => row.Equipment ? row.Slot > 55 : row.Slot is < 56 or > 111))
            throw new ProtocolException("110CN medal inventory requires equipment slots 0..55 or guardian-gem stack slots 56..111");
        var writer = new PacketWriter(3 + ItemRowBytes * medals.Count)
            .U8(38)
            .U16(checked((ushort)medals.Count));
        foreach (var row in medals.OrderBy(row => row.Slot))
            writer.Raw(ItemRow(row));
        return writer.Bytes();
    }

    // Native C20 non-protobuf sort request (0x144698cb0):
    // U8(list) + U8(category) + U16(count) + count * U16(newPos), where newPos is a bijection on [0, count).
    public static Client110SortRequest ReadSortRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length < 4)
            throw new ProtocolException("110CN inventory sort header is truncated");

        byte list = body[0];
        if (!IsSupportedSortList(list))
            throw new ProtocolException("Unsupported 110CN sort inventory list");

        byte category = body[1];
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2, 2));
        if (count is 0 or > MaximumSortPositions)
            throw new ProtocolException("110CN inventory sort position count is out of range");

        int expectedLength = 4 + count * 2;
        if (body.Length != expectedLength)
            throw new ProtocolException("110CN inventory sort body length mismatch");

        ushort[] positions = new ushort[count];
        bool[] seen = new bool[count];
        for (int i = 0; i < count; i++)
        {
            ushort pos = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(4 + i * 2, 2));
            if (pos >= count || seen[pos])
                throw new ProtocolException("110CN inventory sort target positions must form a valid permutation");
            seen[pos] = true;
            positions[i] = pos;
        }

        return new Client110SortRequest(list, category, positions);
    }

    // Computes exact logical length for C20 so Client110PacketCodec.TrimKnownC2SPadding can strip zero block padding.
    public static int? TrySortRequestLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < 4 || !IsSupportedSortList(body[0]))
            return null;
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2, 2));
        if (count is 0 or > MaximumSortPositions)
            return null;
        int logicalLength = 4 + count * 2;
        return logicalLength <= body.Length ? logicalLength : null;
    }

    // Computes exact logical length for C18 (U32 pbLen + protobuf + U8 state) for Client110PacketCodec trimming.
    public static int? TryDiscardRequestLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < 5) return null;
        uint pbLen = BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (pbLen is 0 or > 4096) return null;
        int logicalLength = 5 + (int)pbLen;
        return logicalLength <= body.Length ? logicalLength : null;
    }

    public static byte[] SortAccepted(uint list) => SortReply(list, true);
    public static byte[] SortRejected(uint list) => SortReply(list, false);

    private static byte[] SortReply(uint list, bool accepted)
    {
        if (list > byte.MaxValue || !IsSupportedSortList((byte)list))
            throw new ProtocolException("Unsupported 110CN sort inventory");
        byte[] payload = new LocalGameplayProto().UInt(1, list).UInt(2, 0).Bytes();
        // The failure branch still needs the native list id to clear the pending C20.
        var writer = new PacketWriter(7 + payload.Length);
        if (accepted) writer.U8(1);
        else writer.U8(0).U16(0);
        return writer.U32((uint)payload.Length).Raw(payload).Bytes();
    }

    private static bool IsSupportedSortList(byte list)
        => list is 0 or 1 or 2 or 7 or 12 or 46 or 47 or 0x31;
}
