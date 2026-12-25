using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record Client110DnlBuildingWireRow(
    uint BuildingId,
    uint PosX,
    uint PosY,
    uint Level,
    uint Field10,
    uint Field14,
    byte IsStored);

public sealed record Client110DnlDecorationWireRow(uint DecoId, uint PosX, uint PosY, uint ExtraParam);

public sealed record Client110DnlPlotWireRow(byte PlotIndex, byte CropId, byte SubState);

public sealed record Client110DnlStorageItemWireRow(
    uint ItemId,
    byte Slot,
    uint Count,
    uint ValA = 0,
    uint ValB = 0);

public sealed record Client110DnlCropWireRow(
    uint PlotIndex,
    uint CropId,
    uint FinishTime,
    byte Flag);

public sealed record Client110DnlMissionWireRow(byte MissionId, byte State);

public sealed record Client110DnlConvertItemRequest(byte ConvertType, uint ItemId, uint Count, byte Slot);
public sealed record Client110DnlMoveSlotRequest(byte SrcSlot, uint ItemId, byte DstSlot);
public sealed record Client110DnlDonateItemRequest(uint NpcId, uint ItemId);
public sealed record Client110DnlRequestNpcRequest(byte Action, uint NpcId, byte RequestIndex);
public sealed record Client110DnlCollectPlantRequest(byte PosIndex, byte ObjectId);
public sealed record Client110DnlSetNpcClothesRequest(uint NpcId, byte ClothesIndex);
public sealed record Client110DnlUseFountainRequest(byte Action, ushort Param, byte Flag);
public sealed record Client110DnlSummonNpcRequest(byte Action, uint Param0, uint Param1, uint Param2);
public sealed record Client110DnlCraftRequest(uint RecipeId, uint Count);
public sealed record Client110DnlCropRequest(byte Action, uint PlotIndex, uint Param);
public sealed record Client110DnlShopRequest(uint ShopId, uint ItemId, uint Count);
public sealed record Client110DnlFishingRequest(uint Param0, uint Param1, uint Param2, uint Param3);

/// <summary>
/// Native 110CN Dungeon & Life (魔界农场 / 地下城与生活) packets verified against DNF.exe:
///   C1908..C1926 + ACK1908..ACK1926 + N2084..N2096
/// </summary>
public static class Client110DungeonAndLifePackets
{
    public const ushort RemoveTreeOpcode = 1908;
    public const ushort ConvertItemsOpcode = 1909;
    public const ushort MoveItemSlotOpcode = 1910;
    public const ushort ExpandInvenSlotOpcode = 1911;
    public const ushort DonateItemsOpcode = 1912;
    public const ushort RequestNpcOpcode = 1913;
    public const ushort CollectionOfPlantsOpcode = 1914;
    public const ushort GetMissionRewardOpcode = 1915;
    public const ushort SetClothesForNpcOpcode = 1916;
    public const ushort UseFountainOpcode = 1917;
    public const ushort SummonNpcOpcode = 1918;
    public const ushort GetRewardFromFountainOpcode = 1919;
    public const ushort GetFountainBuffOpcode = 1920;
    public const ushort BuildOpcode = Client110PreferencePackets.DungeonAndLifeBuildOpcode;
    public const ushort ItemManufacturerOpcode = 1923;
    public const ushort CropsOpcode = 1924;
    public const ushort ShopOpcode = 1925;
    public const ushort FishingOpcode = 1926;

    public const ushort MissionDataNoticeOpcode = 2084;
    public const ushort FountainDataNoticeOpcode = 2085;
    public const ushort GoldNoticeOpcode = 2086;
    public const ushort TownBeautyEffectsNoticeOpcode = 2087;
    public const ushort BuildInfoNoticeOpcode = 2089;
    public const ushort CropsNoticeOpcode = 2090;
    public const ushort DailyRandomNpcNoticeOpcode = 2092;
    public const ushort InvenItemNoticeOpcode = 2094;
    public const ushort UpdateInvenItemNoticeOpcode = 2095;
    public const ushort PlayPointNoticeOpcode = 2096;

    public const int RemoveTreeRequestBytes = 1;
    public const int ConvertItemsRequestBytes = 10;
    public const int MoveItemSlotRequestBytes = 6;
    public const int DonateItemsRequestBytes = 8;
    public const int RequestNpcRequestBytes = 6;
    public const int CollectionOfPlantsRequestBytes = 2;
    public const int GetMissionRewardRequestBytes = 1;
    public const int SetClothesForNpcRequestBytes = 5;
    public const int UseFountainRequestBytes = 4;
    public const int SummonNpcRequestBytes = 54;
    public const int ItemManufacturerRequestBytes = 8;
    public const int CropsRequestBytes = 9;
    public const int ShopRequestBytes = 12;
    public const int FishingRequestBytes = 40;

    public static byte[] Rejected(ushort errorCode = 1)
        => [0, checked((byte)(errorCode & 0xFF)), checked((byte)(errorCode >> 8))];

    public static byte ReadRemoveTree(ReadOnlySpan<byte> body)
    {
        if (body.Length != RemoveTreeRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life remove-tree requires 1 byte");
        return body[0];
    }

    public static byte[] RemoveTreeAccepted(byte treeObjectId) => [1, treeObjectId];

    public static byte[] RemoveTreeRejected(ushort errorCode = 1) => Rejected(errorCode);

    // C1909 (0x145c950): U8(type) + U32(itemId) + U32(count) + U8(slot) = 10B
    public static Client110DnlConvertItemRequest ReadConvertItems(ReadOnlySpan<byte> body)
    {
        if (body.Length < ConvertItemsRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life convert-items requires 10 bytes");
        return new(
            body[0],
            BinaryPrimitives.ReadUInt32LittleEndian(body[1..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[5..]),
            body[9]);
    }

    public static byte[] ConvertItemsAccepted() => [1];

    // C1910 (0xead790): U8(srcSlot) + U32(itemId) + U8(dstSlot) = 6B
    public static Client110DnlMoveSlotRequest ReadMoveItemSlot(ReadOnlySpan<byte> body)
    {
        if (body.Length < MoveItemSlotRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life move-item-slot requires 6 bytes");
        return new(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body[1..]), body[5]);
    }

    public static byte[] MoveItemSlotAccepted() => [1];

    // ACK1911 (0x145a0b0): U8(1) + U8(expandLevel 1..8) + U8(slotCount 24..80) = 3B
    public static byte[] ExpandInvenSlotAccepted(byte expandLevel, byte slotCount) => [1, expandLevel, slotCount];

    // C1912 (0x1484f90): U32(npcId) + U32(itemId) = 8B
    public static Client110DnlDonateItemRequest ReadDonateItems(ReadOnlySpan<byte> body)
    {
        if (body.Length < DonateItemsRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life donate-items requires 8 bytes");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body[4..]));
    }

    // ACK1912 (0x147f300): U8(1) + U32(npcId) + U32(itemId) + U8(intimacyLevel) + U16(intimacyPoints) = 12B
    public static byte[] DonateItemsAccepted(uint npcId, uint itemId, byte intimacyLevel, ushort intimacyPoints)
        => new PacketWriter(12).U8(1).U32(npcId).U32(itemId).U8(intimacyLevel).U16(intimacyPoints).Bytes();

    // C1913 (0x148c400): U8(action) + U32(npcId) + U8(reqIdx) = 6B
    public static Client110DnlRequestNpcRequest ReadRequestNpc(ReadOnlySpan<byte> body)
    {
        if (body.Length < RequestNpcRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life request-npc requires 6 bytes");
        return new(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body[1..]), body[5]);
    }

    // ACK1913 (0x147f750): U8(1) + U8(action) + U32(npcId) + U8(reqIdx) + U8(cnt) + cnt*(U32(itemId) + U8(count))
    public static byte[] RequestNpcAccepted(
        byte action,
        uint npcId,
        byte reqIdx,
        IReadOnlyList<(uint ItemId, byte Count)> rewards)
    {
        int cnt = Math.Min(rewards.Count, byte.MaxValue);
        var w = new PacketWriter(8 + cnt * 5).U8(1).U8(action).U32(npcId).U8(reqIdx).U8(checked((byte)cnt));
        for (int i = 0; i < cnt; i++)
            w.U32(rewards[i].ItemId).U8(rewards[i].Count);
        return w.Bytes();
    }

    // C1914 (0x148be40): U8(posIdx) + U8(objId) = 2B
    public static Client110DnlCollectPlantRequest ReadCollectPlant(ReadOnlySpan<byte> body)
    {
        if (body.Length < CollectionOfPlantsRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life collect-plant requires 2 bytes");
        return new(body[0], body[1]);
    }

    // ACK1914 (0x147f0e0): U8(1) + U8(posIdx) + U8(objId) + U8(yieldCount) = 4B
    public static byte[] CollectPlantAccepted(byte posIdx, byte objId, byte yieldCount)
        => [1, posIdx, objId, yieldCount];

    // C1915 (0xea9aa0): U8(slotIdx) = 1B
    public static byte ReadGetMissionReward(ReadOnlySpan<byte> body)
    {
        if (body.Length < GetMissionRewardRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life mission-reward requires 1 byte");
        return body[0];
    }

    public static byte[] GetMissionRewardAccepted() => [1];

    // C1916 (0xe9efc0): U32(npcId) + U8(clothesIdx) = 5B
    public static Client110DnlSetNpcClothesRequest ReadSetClothesForNpc(ReadOnlySpan<byte> body)
    {
        if (body.Length < SetClothesForNpcRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life set-npc-clothes requires 5 bytes");
        return new(BinaryPrimitives.ReadUInt32LittleEndian(body), body[4]);
    }

    public static byte[] SetClothesForNpcAccepted() => [1];

    // C1917 (0x146b300): U8(action) + U16(param) + U8(flag) = 4B
    public static Client110DnlUseFountainRequest ReadUseFountain(ReadOnlySpan<byte> body)
    {
        if (body.Length < UseFountainRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life use-fountain requires 4 bytes");
        return new(body[0], BinaryPrimitives.ReadUInt16LittleEndian(body[1..]), body[3]);
    }

    // ACK1917 (0x1466850): U8(1) + U8(action) + U16(param) + U8(flag) = 5B
    public static byte[] UseFountainAccepted(byte action, ushort param, byte flag)
        => new PacketWriter(5).U8(1).U8(action).U16(param).U8(flag).Bytes();

    // C1918 (0x146af20): U8(action) + 3*U32 + Bytes[41] = 54B
    public static Client110DnlSummonNpcRequest ReadSummonNpc(ReadOnlySpan<byte> body)
    {
        if (body.Length < 13)
            throw new ProtocolException("110CN dungeon-and-life summon-npc requires at least 13 bytes");
        return new(
            body[0],
            BinaryPrimitives.ReadUInt32LittleEndian(body[1..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[5..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[9..]));
    }

    // ACK1918 (0x14666c0): U8(1) + 4*U32 = 17B
    public static byte[] SummonNpcAccepted(uint p0, uint p1, uint p2, uint p3)
        => new PacketWriter(17).U8(1).U32(p0).U32(p1).U32(p2).U32(p3).Bytes();

    // ACK1919 (0x1466090): U8(1) + U8(count) = 2B
    public static byte[] GetRewardFromFountainAccepted(byte count) => [1, count];

    // ACK1920 (0x1466260): U8(1) = 1B
    public static byte[] GetFountainBuffAccepted() => [1];

    // C1923 (0x145cbe0): U32(recipeId) + U32(count) = 8B
    public static Client110DnlCraftRequest ReadItemManufacturer(ReadOnlySpan<byte> body)
    {
        if (body.Length < ItemManufacturerRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life craft requires 8 bytes");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body[4..]));
    }

    // ACK1923 (0x1459d40): U8(1) + U32(recipeId) + U32(count) = 9B
    public static byte[] ItemManufacturerAccepted(uint recipeId, uint count)
        => new PacketWriter(9).U8(1).U32(recipeId).U32(count).Bytes();

    // C1924 (0x1442fd0): U8(action) + U32(plotIdx) + U32(param) = 9B
    public static Client110DnlCropRequest ReadCrops(ReadOnlySpan<byte> body)
    {
        if (body.Length < CropsRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life crops requires 9 bytes");
        return new(
            body[0],
            BinaryPrimitives.ReadUInt32LittleEndian(body[1..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[5..]));
    }

    public static byte[] CropsAccepted() => [1];

    // C1925 (0x53a6840): U32(shopId) + U32(itemId) + U32(count) = 12B
    public static Client110DnlShopRequest ReadShop(ReadOnlySpan<byte> body)
    {
        if (body.Length < ShopRequestBytes)
            throw new ProtocolException("110CN dungeon-and-life shop requires 12 bytes");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[8..]));
    }

    // ACK1925 (0x145a030): U8(1) + 3*U32 = 13B
    public static byte[] ShopAccepted(uint shopId, uint itemId, uint count)
        => new PacketWriter(13).U8(1).U32(shopId).U32(itemId).U32(count).Bytes();

    // C1926 (0x1453fc0): 10*U32 = 40B
    public static Client110DnlFishingRequest ReadFishing(ReadOnlySpan<byte> body)
    {
        if (body.Length < 16)
            throw new ProtocolException("110CN dungeon-and-life fishing requires at least 16 bytes");
        return new(
            BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body[4..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[8..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[12..]));
    }

    // ACK1926 (0x1453420): U8(1) + 3*U32 = 13B
    public static byte[] FishingAccepted(uint resultType, uint fishItemId, uint fishSize)
        => new PacketWriter(13).U8(1).U32(resultType).U32(fishItemId).U32(fishSize).Bytes();

    // N2084 (0xea9540): mode=1 -> U8(1) + 3*(U8(missionId) + U8(state)) = 7B
    public static byte[] MissionDataFullNotice(IReadOnlyList<Client110DnlMissionWireRow> missions)
    {
        var w = new PacketWriter(7).U8(1);
        for (int i = 0; i < 3; i++)
        {
            if (i < missions.Count)
                w.U8(missions[i].MissionId).U8(missions[i].State);
            else
                w.U8(0).U8(0);
        }
        return w.Bytes();
    }

    // N2084 (0xea9540): mode=2 -> U8(2) + U8(missionId) + U8(state) = 3B
    public static byte[] MissionDataUpdateNotice(byte missionId, byte state)
        => [2, missionId, state];

    // N2085 (0x14670b0): U8(cnt) + cnt*U32(npcId) + U8(dailyLike) + U8(totalLike)
    public static byte[] FountainDataNotice(IReadOnlyList<uint> summonedNpcIds, byte dailyLike, byte totalLike)
    {
        int cnt = Math.Min(summonedNpcIds.Count, byte.MaxValue);
        var w = new PacketWriter(3 + cnt * 4).U8(checked((byte)cnt));
        for (int i = 0; i < cnt; i++)
            w.U32(summonedNpcIds[i]);
        w.U8(dailyLike).U8(totalLike);
        return w.Bytes();
    }

    public static byte[] GoldNotice(uint farmGold) => new PacketWriter(4).U32(farmGold).Bytes();

    // N2087 (0x1480d80): 3 lists of U8(cnt) + cnt*U8
    public static byte[] TownBeautyEffectsNotice(
        IReadOnlyList<byte>? list0 = null,
        IReadOnlyList<byte>? list1 = null,
        IReadOnlyList<byte>? list2 = null)
    {
        var l0 = list0 ?? [];
        var l1 = list1 ?? [];
        var l2 = list2 ?? [];
        var w = new PacketWriter(3 + l0.Count + l1.Count + l2.Count);
        WriteByteList(w, l0);
        WriteByteList(w, l1);
        WriteByteList(w, l2);
        return w.Bytes();

        static void WriteByteList(PacketWriter writer, IReadOnlyList<byte> list)
        {
            int c = Math.Min(list.Count, byte.MaxValue);
            writer.U8(checked((byte)c));
            for (int i = 0; i < c; i++)
                writer.U8(list[i]);
        }
    }

    // N2090 (0x14423f0): U8(cnt) + cnt*(U32(plotIdx) + U32(cropId) + U32(finishTime) + U8(flag))
    public static byte[] CropsNotice(IReadOnlyList<Client110DnlCropWireRow> crops)
    {
        int cnt = Math.Min(crops.Count, byte.MaxValue);
        var w = new PacketWriter(1 + cnt * 13).U8(checked((byte)cnt));
        for (int i = 0; i < cnt; i++)
        {
            var c = crops[i];
            w.U32(c.PlotIndex).U32(c.CropId).U32(c.FinishTime).U8(c.Flag);
        }
        return w.Bytes();
    }

    // N2092 (0x1480660): U32(npc0) + U32(npc1) = 8B
    public static byte[] DailyRandomNpcNotice(uint npc0, uint npc1)
        => new PacketWriter(8).U32(npc0).U32(npc1).Bytes();

    // N2094 (0x145a210): U32(tabCount=1) + U32(tabType=1) + U8(expandLevel) + U32(itemCount) + items*(U32+U8+3*U32)
    public static byte[] InvenItemNotice(byte expandLevel, IReadOnlyList<Client110DnlStorageItemWireRow> items)
    {
        var w = new PacketWriter(13 + items.Count * 17)
            .U32(1)
            .U32(1)
            .U8(expandLevel == 0 ? (byte)1 : expandLevel)
            .U32(checked((uint)items.Count));
        foreach (var it in items)
            w.U32(it.ItemId).U8(it.Slot).U32(it.Count).U32(it.ValA).U32(it.ValB);
        return w.Bytes();
    }

    // N2095 (0x145a530): single-tab delta update: U32(tabType=1) + U8(expandLevel) + U32(itemCount) + items*(U32+U8+3*U32)
    public static byte[] UpdateInvenItemNotice(byte expandLevel, IReadOnlyList<Client110DnlStorageItemWireRow> items)
    {
        var w = new PacketWriter(9 + items.Count * 17)
            .U32(1)
            .U8(expandLevel == 0 ? (byte)1 : expandLevel)
            .U32(checked((uint)items.Count));
        foreach (var it in items)
            w.U32(it.ItemId).U8(it.Slot).U32(it.Count).U32(it.ValA).U32(it.ValB);
        return w.Bytes();
    }

    public static byte[] PlayPointNotice(uint playPoint) => new PacketWriter(4).U32(playPoint).Bytes();

    // Native N2089 (0x147ff70):
    //   Header 20B: U32(ownerOrReserved=0) + U32(nextGatheringSpawnTime) + U32(slot0) + U32(slot1) + U32(slot2)
    //   Buildings:  U32(count) + count * (6*U32 + U8 = 25B)
    //   Decos:      U32(count) + count * (5*U32 = 20B)
    //   RemovedTrees: U8(count) + count * U8
    //   Gathering:  U8(spawnGroup 0|1) + U8(plantCount) + plantCount * (U8(posIdx) + U8(objId) + U8(subState))
    //   Tail 4B:    U32(fieldAttr34)
    public static byte[] BuildInfoNotice(
        uint farmScore,
        uint slot0,
        uint slot1,
        uint slot2,
        IReadOnlyList<Client110DnlBuildingWireRow> buildings,
        IReadOnlyList<Client110DnlDecorationWireRow> decorations,
        IReadOnlyList<byte> removedTrees,
        byte fieldLevel,
        IReadOnlyList<Client110DnlPlotWireRow> plots,
        uint fieldAttr34)
    {
        int treeCount = Math.Min(removedTrees.Count, byte.MaxValue);
        int plotCount = Math.Min(plots.Count, byte.MaxValue);
        int estBytes = 35 + buildings.Count * 25 + decorations.Count * 20 + treeCount + plotCount * 3;
        var writer = new PacketWriter(estBytes)
            .U32(0)
            .U32(farmScore)
            .U32(slot0)
            .U32(slot1)
            .U32(slot2)
            .U32(checked((uint)buildings.Count));

        foreach (var b in buildings)
        {
            writer.U32(b.BuildingId)
                .U32(b.PosX)
                .U32(b.PosY)
                .U32(b.Level)
                .U32(b.Field10)
                .U32(b.Field14)
                .U8(b.IsStored);
        }

        writer.U32(checked((uint)decorations.Count));
        foreach (var d in decorations)
        {
            writer.U32(d.DecoId)
                .U32(d.PosX)
                .U32(d.PosY)
                .U32(d.ExtraParam)
                .U32(0); // unused 5th U32 consumed at 0x14800e0..0x148015f
        }

        writer.U8(checked((byte)treeCount));
        for (int i = 0; i < treeCount; i++)
            writer.U8(removedTrees[i]);

        writer.U8(fieldLevel)
            .U8(checked((byte)plotCount));
        for (int i = 0; i < plotCount; i++)
        {
            var p = plots[i];
            writer.U8(p.PlotIndex).U8(p.CropId).U8(p.SubState);
        }

        writer.U32(fieldAttr34);
        return writer.Bytes();
    }
}
