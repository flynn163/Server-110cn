using System.Buffers.Binary;
using System.Text;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110M2Tests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN M2 ItemRow 188B expansion, delete sentinel and wallet row", ItemRow188AndDeleteRow);
        yield return ("110CN M2 N13 bag and cargo (list 0/2/0x31/12) wire layouts and bounds", BagAndCargoN13Layouts);
        yield return ("110CN M2 N14 ordinary bag delta and worn equipment delta layouts", OrdinaryDeltaAndWornN14Layouts);
        yield return ("110CN M2 Mode 0 35B equipment summary offsets and conditional clone block", Mode0EquipmentSummary35Bytes);
        yield return ("110CN M2 C20 non-protobuf sort request parser, permutation check and padding length", SortRequestC20NonProtobuf);
        yield return ("110CN M2 N376/C439 1028B command locks and ACK 331 manual commands", CommandLocksAndManualCommands);
        yield return ("110CN M2 C96/ACK96 open mailbox and C95/ACK95 receive mail layouts and lengths", MailboxOpenAndReceiveC96C95);
        yield return ("110CN M2 N97 mailbox 188B item rows and ACK 324 4-byte trailing flags", MailListN97AndRecipientAck324);
    }

    private static LocalBagItemView MakeSampleEquipment(ushort slot, uint templateId = 100100)
    {
        byte[] raw119 = new byte[119];
        raw119[14] = 0x55; // enchant card low byte
        raw119[18] = 2;    // enchant upgrade
        return new LocalBagItemView(slot, templateId, 123456, 35, raw119,
            Equipment: true, Reinforcement: 12, Forge: 8, AmplificationType: 1, AmplificationValue: 45, Binding: 1)
        {
            SelectionAbilities = [1, 2, 3, 4],
            FusionSource = 99001,
            Inherited = true,
            CompletedTrades = 2
        };
    }

    private static LocalBagItemView MakeSampleConsumable(ushort slot, uint templateId = 2600001, uint count = 15)
        => new(slot, templateId, count, 0, new byte[119], Equipment: false);

    private static Task ItemRow188AndDeleteRow()
    {
        Check.Equal(188, Client110AssetsPackets.ItemRowBytes);
        Check.Equal(153, Client110AssetsPackets.LegacyItemRowBytes);
        Check.Equal(35, Client110AssetsPackets.ExtensionZeroBytes);
        Check.Equal(35, Client110AssetsPackets.Mode0EquipmentSummaryBytes);

        var equip = MakeSampleEquipment(9);
        byte[] legacy153 = LocalAssetsPackets.ItemRow(equip);
        Check.Equal(153, legacy153.Length);

        byte[] expanded = Client110AssetsPackets.ExpandItemRow(legacy153);
        Check.Equal(188, expanded.Length);
        Check.Bytes(legacy153, expanded.AsSpan(0, 153).ToArray());
        Check.True(expanded.AsSpan(153, 35).IndexOfAnyExcept((byte)0) < 0, "110CN 35B extension tail must be zero");

        byte[] direct = Client110AssetsPackets.ItemRow(equip);
        Check.Bytes(expanded, direct);
        Check.Equal((ushort)9, BinaryPrimitives.ReadUInt16LittleEndian(direct.AsSpan(0)));
        Check.Equal(100100u, BinaryPrimitives.ReadUInt32LittleEndian(direct.AsSpan(2)));
        Check.Equal((byte)12, direct[10]);
        Check.Equal((byte)8, direct[0x57]);

        Check.Throws<ProtocolException>(() => Client110AssetsPackets.ExpandItemRow(new byte[152]));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.ExpandItemRow(new byte[154]));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.ExpandItemRow(new byte[188]));

        byte[] del = Client110AssetsPackets.EmptyDeleteRow(12);
        Check.Equal(188, del.Length);
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(del.AsSpan(0)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(del.AsSpan(2)));
        Check.True(del.AsSpan(6).IndexOfAnyExcept((byte)0) < 0, "delete row bytes [6..188) must be zero");

        byte[] wallet = Client110AssetsPackets.WalletRow(0, 0, 50000);
        Check.Equal(188, wallet.Length);
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(wallet.AsSpan(0)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(wallet.AsSpan(2)));
        Check.Equal(50000u, BinaryPrimitives.ReadUInt32LittleEndian(wallet.AsSpan(6)));
        Check.True(wallet.AsSpan(10).IndexOfAnyExcept((byte)0) < 0, "wallet row tail must be zero");
        return Task.CompletedTask;
    }

    private static Task BagAndCargoN13Layouts()
    {
        var equip = MakeSampleEquipment(15);
        var potion = MakeSampleConsumable(65);

        // N13 list=0 Bag (unsorted input must be emitted in ascending slot order)
        byte[] bag = Client110AssetsPackets.Bag(16, [potion, equip]);
        Check.Equal(5 + 2 * 188, bag.Length);
        Check.Equal((byte)0, bag[0]);
        Check.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(1)));
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
        Check.Equal((ushort)15, BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(5)));
        Check.Equal((ushort)65, BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(5 + 188)));

        byte[] emptyBag = Client110AssetsPackets.Bag(0, []);
        Check.Bytes([0, 0, 0, 0, 0], emptyBag);

        // N13 list=0 OrdinaryBag with wallet rows
        byte[] ordinary = Client110AssetsPackets.OrdinaryBag(9999, 12, [equip], expansion: 8);
        Check.Equal(5 + 3 * 188, ordinary.Length);
        Check.Equal((byte)0, ordinary[0]);
        Check.Equal((ushort)8, BinaryPrimitives.ReadUInt16LittleEndian(ordinary.AsSpan(1)));
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(ordinary.AsSpan(3)));
        Check.Equal(9999u, BinaryPrimitives.ReadUInt32LittleEndian(ordinary.AsSpan(5 + 6)));
        Check.Equal(12u, BinaryPrimitives.ReadUInt32LittleEndian(ordinary.AsSpan(5 + 188 + 6)));
        Check.Equal((ushort)15, BinaryPrimitives.ReadUInt16LittleEndian(ordinary.AsSpan(5 + 2 * 188)));

        // N13 list=2 personal cargo: MUST include trailing U8(0) -> 6B when empty
        byte[] cargo2Empty = Client110AssetsPackets.Cargo(2, 8, []);
        Check.Bytes([2, 8, 0, 0, 0, 0], cargo2Empty);

        var cargoItem = MakeSampleConsumable(0, 2600010, 5);
        byte[] cargo2One = Client110AssetsPackets.Cargo(2, 8, [cargoItem]);
        Check.Equal(6 + 188, cargo2One.Length);
        Check.Equal((byte)2, cargo2One[0]);
        Check.Equal((ushort)8, BinaryPrimitives.ReadUInt16LittleEndian(cargo2One.AsSpan(1)));
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(cargo2One.AsSpan(3)));
        Check.Equal((byte)0, cargo2One[^1]);

        // N13 list=0x31 extended personal cargo: NO trailing byte -> 5B when empty
        byte[] cargo49Empty = Client110AssetsPackets.Cargo(0x31, 8, []);
        Check.Bytes([0x31, 8, 0, 0, 0], cargo49Empty);
        Check.Equal(5 + 188, Client110AssetsPackets.Cargo(0x31, 8, [cargoItem]).Length);

        // N13 list=12 account cargo: U32(gold), NO trailing byte -> 9B when empty
        byte[] cargo12Empty = Client110AssetsPackets.Cargo(12, 16, [], gold: 123456);
        Check.Equal(9, cargo12Empty.Length);
        Check.Equal((byte)12, cargo12Empty[0]);
        Check.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(cargo12Empty.AsSpan(1)));
        Check.Equal(123456u, BinaryPrimitives.ReadUInt32LittleEndian(cargo12Empty.AsSpan(3)));
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(cargo12Empty.AsSpan(7)));
        Check.Equal(9 + 188, Client110AssetsPackets.Cargo(12, 16, [cargoItem], gold: 123456).Length);

        // Error bounds
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.Bag(0, [MakeSampleConsumable(2)]));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.Bag(0, [equip, MakeSampleEquipment(15)]));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.OrdinaryBag(0, 0, [], expansion: 4));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.Cargo(1, 8, []));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.Cargo(2, 8, [], gold: 1));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.Cargo(0x31, 8, [], gold: 1));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.Cargo(2, 8, [MakeSampleConsumable(8)]));
        return Task.CompletedTask;
    }

    private static Task OrdinaryDeltaAndWornN14Layouts()
    {
        var potion = MakeSampleConsumable(65);
        byte[] bagDelta = Client110AssetsPackets.OrdinaryBagDelta(0, [potion], [20, 10]);
        Check.Equal(3 + 3 * 188, bagDelta.Length);
        Check.Equal((byte)0, bagDelta[0]);
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(bagDelta.AsSpan(1)));
        Check.Equal((ushort)65, BinaryPrimitives.ReadUInt16LittleEndian(bagDelta.AsSpan(3)));
        Check.Equal((ushort)10, BinaryPrimitives.ReadUInt16LittleEndian(bagDelta.AsSpan(3 + 188)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(bagDelta.AsSpan(3 + 188 + 2)));
        Check.Equal((ushort)20, BinaryPrimitives.ReadUInt16LittleEndian(bagDelta.AsSpan(3 + 2 * 188)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(bagDelta.AsSpan(3 + 2 * 188 + 2)));

        var weapon = MakeSampleEquipment(12);
        byte[] wornDelta = Client110AssetsPackets.OrdinaryBagDelta(3, [weapon], [13]);
        Check.Equal(3 + 2 * 188, wornDelta.Length);
        Check.Equal((byte)3, wornDelta[0]);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(wornDelta.AsSpan(1)));
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(wornDelta.AsSpan(3)));
        Check.Equal((ushort)13, BinaryPrimitives.ReadUInt16LittleEndian(wornDelta.AsSpan(3 + 188)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(wornDelta.AsSpan(3 + 188 + 2)));

        // Avatar list or avatar slots in list=3 must be rejected
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.OrdinaryBagDelta(1, []));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.OrdinaryBagDelta(3, [MakeSampleEquipment(0)]));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.OrdinaryBagDelta(3, [], [5]));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.OrdinaryBagDelta(0, [potion], [65]));

        // No real medal: restoring equipment must not delete the virtual flag installed by Mode1/N1331.
        byte[] fullWorn = Client110AssetsPackets.OrdinaryWornDelta([weapon], compactMedal: false);
        AssertOrdinaryWornRestore(fullWorn);
        Check.Equal(100100u, BinaryPrimitives.ReadUInt32LittleEndian(fullWorn.AsSpan(3 + 2)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(fullWorn.AsSpan(3 + 188 + 2)));

        byte[] compactWorn = Client110AssetsPackets.OrdinaryWornDelta([weapon], compactMedal: true);
        Check.Equal(3 + 13 * 188, compactWorn.Length);
        Check.Equal((ushort)13, BinaryPrimitives.ReadUInt16LittleEndian(compactWorn.AsSpan(1)));

        // Offhand slot 24 forces 14 ordinary rows when compactMedal=true; slot 32 stays omitted unless worn.
        var offhand = MakeSampleEquipment(24, 100200);
        byte[] withOffhand = Client110AssetsPackets.OrdinaryWornDelta([weapon, offhand], compactMedal: true);
        Check.Equal(3 + 14 * 188, withOffhand.Length);
        Check.Equal((ushort)14, BinaryPrimitives.ReadUInt16LittleEndian(withOffhand.AsSpan(1)));

        // A real medal (or explicitly projected account-flag row) in slot 32 is the only case N14 includes slot 32.
        var medal = MakeSampleEquipment(32, 100300);
        byte[] wornWithMedal = Client110AssetsPackets.OrdinaryWornDelta([weapon, medal], compactMedal: true);
        Check.Equal(3 + 14 * 188, wornWithMedal.Length);
        Check.Equal((ushort)14, BinaryPrimitives.ReadUInt16LittleEndian(wornWithMedal.AsSpan(1)));
        Check.Equal((ushort)32, BinaryPrimitives.ReadUInt16LittleEndian(wornWithMedal.AsSpan(3 + 13 * 188)));
        Check.Equal(100300u, BinaryPrimitives.ReadUInt32LittleEndian(wornWithMedal.AsSpan(5 + 13 * 188)));
        byte[] nonCompactFlag = Client110AssetsPackets.OrdinaryWornDelta([weapon, MakeSampleEquipment(24, 100200), medal], compactMedal: false);
        Check.Equal(3 + 15 * 188, nonCompactFlag.Length);
        Check.Equal((ushort)32, BinaryPrimitives.ReadUInt16LittleEndian(nonCompactFlag.AsSpan(3 + 14 * 188)));
        byte[] explicitDelete = Client110AssetsPackets.OrdinaryBagDelta(3, [], [32]);
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(explicitDelete.AsSpan(5)));
        return Task.CompletedTask;
    }

    internal static void AssertOrdinaryWornRestore(byte[] body)
    {
        Check.Equal(3 + 14 * 188, body.Length);
        Check.Equal((byte)3, body[0]);
        Check.Equal((ushort)14, BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
        for (ushort slot = 12; slot <= 25; slot++)
            Check.Equal(slot, BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3 + (slot - 12) * 188)));
    }

    private static Task Mode0EquipmentSummary35Bytes()
    {
        // Empty slot default (slot=0) and explicit weapon empty slot (slot=12)
        byte[] empty0 = Client110AssetsPackets.Mode0EquipmentSummary(null);
        Check.Equal(35, empty0.Length);
        Check.Equal((byte)0, empty0[0]);
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(empty0.AsSpan(1)));
        Check.True(empty0.AsSpan(5).IndexOfAnyExcept((byte)0) < 0, "empty Mode 0 summary tail must be zero");

        byte[] empty12 = Client110AssetsPackets.Mode0EquipmentSummary(null, 12);
        Check.Equal(35, empty12.Length);
        Check.Equal((byte)12, empty12[0]);
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(empty12.AsSpan(1)));

        // Equipped weapon (slot 12, +12 reinforcement -> flags = 24)
        var weapon = new LocalEquipmentView(12, 100100, 77777, 35, new byte[119])
        {
            Reinforcement = 12,
            LinkedTemplateId = 555666
        };
        byte[] weaponSummary = Client110AssetsPackets.Mode0EquipmentSummary(weapon);
        Check.Equal(35, weaponSummary.Length);
        Check.Equal((byte)12, weaponSummary[0]);
        Check.Equal(100100u, BinaryPrimitives.ReadUInt32LittleEndian(weaponSummary.AsSpan(1)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(weaponSummary.AsSpan(5)));
        Check.Equal((byte)24, weaponSummary[9]);
        Check.True(weaponSummary.AsSpan(10, 12).IndexOfAnyExcept((byte)0) < 0, "110CN extra1+extra2+visual10 must be zero");
        Check.Equal(555666u, BinaryPrimitives.ReadUInt32LittleEndian(weaponSummary.AsSpan(22)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(weaponSummary.AsSpan(26)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(weaponSummary.AsSpan(30)));
        Check.Equal((byte)0, weaponSummary[34]);

        // Slot 9 clone avatar with colors (2B) and LinkedRaw (3B) -> 35 + 2 + (4 + 3) = 44B
        var cloneAvatar = new LocalEquipmentView(9, 300100, 1000, 0, new byte[119])
        {
            AvatarColors = [0x11, 0x22],
            LinkedTemplateId = 300200,
            LinkedRaw = [0xAA, 0xBB, 0xCC]
        };
        byte[] avatarSummary = Client110AssetsPackets.Mode0EquipmentSummary(cloneAvatar);
        Check.Equal(44, avatarSummary.Length);
        var reader = new PacketReader(avatarSummary);
        Check.Equal((byte)9, reader.U8());
        Check.Equal(300100u, reader.U32());
        Check.Bytes([0x11, 0x22], reader.Block(4).ToArray());
        Check.Equal((byte)0, reader.U8());
        Check.Equal((byte)0, reader.U8());
        Check.Equal((byte)0, reader.U8());
        Check.Bytes(new byte[10], reader.Raw(10).ToArray());
        Check.Equal(300200u, reader.U32());
        Check.Equal(0u, reader.U32());
        Check.Bytes([0xAA, 0xBB, 0xCC], reader.Block(30).ToArray());
        Check.Equal(0u, reader.U32());
        Check.Equal((byte)0, reader.U8());
        reader.End();

        Check.Throws<ProtocolException>(() => Client110AssetsPackets.Mode0EquipmentSummary(null, 37));
        return Task.CompletedTask;
    }

    private static Task SortRequestC20NonProtobuf()
    {
        byte[] body = new PacketWriter(12)
            .U8(0).U8(1).U16(4)
            .U16(2).U16(0).U16(3).U16(1)
            .Bytes();

        var parsed = Client110AssetsPackets.ReadSortRequest(body);
        Check.Equal((byte)0, parsed.List);
        Check.Equal((byte)1, parsed.Category);
        Check.Equal(4, parsed.NewPositions.Length);
        Check.Equal((ushort)2, parsed.NewPositions[0]);
        Check.Equal((ushort)0, parsed.NewPositions[1]);
        Check.Equal((ushort)3, parsed.NewPositions[2]);
        Check.Equal((ushort)1, parsed.NewPositions[3]);

        // Padded to 16B (C20 slot 6 -> blockSize 8B -> 4 trailing zero bytes)
        byte[] padded = [.. body, 0, 0, 0, 0];
        Check.Equal(12, Client110AssetsPackets.TrySortRequestLength(padded) ?? -1);
        Check.Equal(12, Client110AssetsPackets.TrySortRequestLength(body) ?? -1);

        // Invalid sort cases
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.ReadSortRequest([0, 1, 2]));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.ReadSortRequest([99, 1, 1, 0, 0, 0]));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.ReadSortRequest([0, 1, 0, 0]));
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.ReadSortRequest(padded));
        // Duplicate target slot [0, 0]
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.ReadSortRequest([0, 1, 2, 0, 0, 0, 0, 0]));
        // Out-of-bounds target slot [0, 2] for count=2
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.ReadSortRequest([0, 1, 2, 0, 0, 0, 2, 0]));
        // Excessive count (> MaximumSortPositions=512)
        byte[] oversized = new byte[4 + 513 * 2];
        BinaryPrimitives.WriteUInt16LittleEndian(oversized.AsSpan(2), 513);
        Check.Throws<ProtocolException>(() => Client110AssetsPackets.ReadSortRequest(oversized));
        Check.True(Client110AssetsPackets.TrySortRequestLength(oversized) is null, "oversized sort length must return null");
        Check.True(Client110AssetsPackets.TrySortRequestLength([0, 1, 4, 0, 0, 0]) is null, "truncated sort length must return null");

        // Helper length check for C18 discard (U32 pbLen + pb + U8 state)
        byte[] c18 = [6, 0, 0, 0, 1, 2, 3, 4, 5, 6, 0, 0, 0, 0, 0, 0];
        Check.Equal(11, Client110AssetsPackets.TryDiscardRequestLength(c18) ?? -1);

        // C1651 (8B rune equip, slot 3 bs=8) & C1652 (2B rune unequip, slot 4 bs=16 -> 16B body / 29B live wire frame)
        byte[] c1651Body = [0x40, 0x01, 0x50, 0x00, 0x10, 0x20, 0x30, 0x00];
        byte[] c1651Trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, 1651, c1651Body);
        Check.Equal(8, c1651Trimmed.Length);
        var equipReq = LocalRuneSocketPackets.ReadEquip(c1651Trimmed);
        Check.Equal((ushort)320, equipReq.Socket);
        Check.Equal((ushort)80, equipReq.SourceSlot);

        byte[] c1652Padded = [0x40, 0x01, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        byte[] c1652Trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, 1652, c1652Padded);
        Check.Equal(2, c1652Trimmed.Length);
        Check.Equal((ushort)320, LocalRuneSocketPackets.ReadUnequip(c1652Trimmed));
        return Task.CompletedTask;
    }

    private static Task CommandLocksAndManualCommands()
    {
        Check.Equal(1024, Client110SkillsMailPackets.CommandLockBytes);
        Check.Equal(1028, Client110SkillsMailPackets.CommandLockPacketBytes);

        byte[] flags1024 = new byte[1024];
        for (int i = 0; i < flags1024.Length; i++) flags1024[i] = (byte)(i & 0xFF);

        byte[] notice = Client110SkillsMailPackets.CommandLockNotice(flags1024);
        Check.Equal(1028, notice.Length);
        Check.Equal(1024u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(0)));
        Check.Bytes(flags1024, notice.AsSpan(4).ToArray());

        byte[] parsed = Client110SkillsMailPackets.ReadCommandLockSave(notice);
        Check.Bytes(flags1024, parsed);

        // Zero-extension from 512B legacy snapshot
        byte[] legacy512 = new byte[512];
        Array.Fill(legacy512, (byte)0xFF);
        legacy512[186] = 0;
        legacy512[187] = 0;
        byte[] fromLegacy = Client110SkillsMailPackets.CommandLockNoticeFromLegacy(legacy512);
        Check.Equal(1028, fromLegacy.Length);
        Check.Equal(1024u, BinaryPrimitives.ReadUInt32LittleEndian(fromLegacy.AsSpan(0)));
        Check.Bytes(legacy512, fromLegacy.AsSpan(4, 512).ToArray());
        Check.True(fromLegacy.AsSpan(516, 512).IndexOfAnyExcept((byte)0) < 0, "legacy command lock expansion must zero-fill bytes [512..1024)");

        // Error bounds
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.CommandLockNotice(new byte[512]));
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.CommandLockNoticeFromLegacy(new byte[1024]));
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.ReadCommandLockSave(new byte[516]));
        byte[] badHeader = (byte[])notice.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badHeader, 512);
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.ReadCommandLockSave(badHeader));

        // ACK 331 manual commands
        Check.Bytes([1], Client110SkillsMailPackets.ManualCommandAccepted());
        Check.Bytes([0, 0, 0], Client110SkillsMailPackets.ManualCommandRejected());
        Check.Bytes([0, 0xFA, 0x00], Client110SkillsMailPackets.ManualCommandRejected(0x00FA));

        // Helper length derivation for C331 and C29
        byte[] c331Padded = [1, 0x0A, 0x00, 2, 1, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        Check.Equal(6, Client110SkillsMailPackets.TryManualCommandSaveLength(c331Padded) ?? -1);
        byte[] c29Padded = [0, 1, 0x0A, 0x00, 0, 1, 0, 0x11, 0x22, 0x33, 0x44, 0, 0, 0, 0, 0];
        Check.Equal(11, Client110SkillsMailPackets.TrySkillTrainingLength(c29Padded) ?? -1);
        return Task.CompletedTask;
    }

    private static Task MailboxOpenAndReceiveC96C95()
    {
        // C96 / ACK 96
        Check.Equal((byte)0, Client110SkillsMailPackets.ReadOpenMailbox([0]));
        Check.Equal((byte)2, Client110SkillsMailPackets.ReadOpenMailbox([2]));
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.ReadOpenMailbox([]));
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.ReadOpenMailbox([0, 0]));

        Check.Bytes([1, 0, 0, 0], Client110SkillsMailPackets.OpenMailboxAccepted(0));
        Check.Bytes([1, 1, 0x0F, 0x00], Client110SkillsMailPackets.OpenMailboxAccepted(1, 15));

        // C95 (U8 tab + U32 count + count * I64 claimId = 5 + 8 * count)
        byte[] c95 = new PacketWriter(21).U8(0).U32(2).I64(10001).I64(10002).Bytes();
        var req = Client110SkillsMailPackets.ReadReceiveMail(c95);
        Check.Equal((byte)0, req.Tab);
        Check.Equal(2, req.ClaimIds.Length);
        Check.Equal(10001L, req.ClaimIds[0]);
        Check.Equal(10002L, req.ClaimIds[1]);

        // Padded to 24B (C95 slot 11 -> blockSize 8B -> 3 zero padding bytes)
        byte[] c95Padded = [.. c95, 0, 0, 0];
        Check.Equal(21, Client110SkillsMailPackets.TryReceiveMailLength(c95Padded) ?? -1);
        Check.True(Client110SkillsMailPackets.TryReceiveMailLength([0, 0, 0, 0, 0]) is null, "count=0 must return null");
        Check.True(Client110SkillsMailPackets.TryReceiveMailLength([0, 101, 0, 0, 0]) is null, "count>100 must return null");

        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.ReadReceiveMail(c95Padded));
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.ReadReceiveMail([0, 0, 0, 0, 0]));
        // Duplicate claimId
        byte[] dupC95 = new PacketWriter(21).U8(0).U32(2).I64(500).I64(500).Bytes();
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.ReadReceiveMail(dupC95));
        // Non-positive claimId
        byte[] zeroIdC95 = new PacketWriter(13).U8(0).U32(1).I64(0).Bytes();
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.ReadReceiveMail(zeroIdC95));

        // ACK 95 (U8(1) + U8(tab) + U32(cnt) + cnt * [I64(mailId) + I64(claimId) + U32(0)])
        byte[] ack95 = Client110SkillsMailPackets.ReceiveMailAccepted(1, [(10L, 10001L), (11L, 10002L)]);
        Check.Equal(6 + 2 * 20, ack95.Length);
        var reader = new PacketReader(ack95);
        Check.Equal((byte)1, reader.U8());
        Check.Equal((byte)1, reader.U8());
        Check.Equal(2u, reader.U32());
        Check.Equal(10L, reader.I64());
        Check.Equal(10001L, reader.I64());
        Check.Equal(0u, reader.U32());
        Check.Equal(11L, reader.I64());
        Check.Equal(10002L, reader.I64());
        Check.Equal(0u, reader.U32());
        reader.End();

        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.ReceiveMailAccepted(0, []));
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.ReceiveMailAccepted(0, [(0L, 1L)]));

        // Helper length check for C134 mail state update (U32 cnt + cnt * I64 + U16 state)
        byte[] c134Padded = [.. new PacketWriter(14).U32(1).I64(77).U16(2).Bytes(), 0, 0];
        Check.Equal(14, Client110SkillsMailPackets.TryMailStateChangeLength(c134Padded) ?? -1);
        return Task.CompletedTask;
    }

    private static Task MailListN97AndRecipientAck324()
    {
        var equip = MakeSampleEquipment(9, 100500);
        var rowWithItem = new Client110MailRow(
            MailId: 200, ClaimId: 2001, SenderCharacterId: 7, Sender: "Seria", Body: "Gift equipment",
            Gold: 5000, Created: 1700000100, Attachment: equip);
        var rowGoldOnly = new Client110MailRow(
            MailId: 199, ClaimId: 199, SenderCharacterId: 0, Sender: "System", Body: "Gold reward",
            Gold: 12000, Created: 1700000050, Attachment: null, Read: true);

        byte[] n97 = Client110SkillsMailPackets.MailList([rowWithItem, rowGoldOnly], notLoaded: 3);

        // Compare exact length delta against 100-cap LocalMailPackets.Mailbox (+35B per summary row -> +70B)
        var legacyViews = new[]
        {
            new LocalMailView(200, "Seria", "Gift equipment", 5000, 1700000100,
                [new LocalMailAttachmentView(2001, LocalEquipmentSelectionPackets.CommerceView(equip), false)],
                Read: false, Saved: false, Deleted: false, GoldClaimed: false) { SenderCharacterId = 7 },
            new LocalMailView(199, "System", "Gold reward", 12000, 1700000050, [],
                Read: true, Saved: false, Deleted: false, GoldClaimed: false) { SenderCharacterId = 0 }
        };
        byte[] legacyN97 = LocalMailPackets.Mailbox(legacyViews);
        byte[] fromViewsN97 = Client110SkillsMailPackets.MailboxPages(legacyViews, notLoaded: 3)[0];
        Check.Bytes(n97, fromViewsN97);
        Check.Equal(legacyN97.Length + 2 * Client110AssetsPackets.ExtensionZeroBytes, n97.Length);

        // Full wire-order parse matching 0x1440080c0
        var r = new PacketReader(n97);
        Check.Equal((byte)2, r.U8()); // summaryCount
        Check.Equal((byte)0, r.U8()); // continuation=0

        // Summary 0: equipment + gold
        Check.Equal(2001L, r.I64());
        Check.Equal(7, r.I32());
        Check.Equal("Seria", Encoding.ASCII.GetString(r.Block(29)));
        Check.Equal(5000u, r.U32());
        Check.Equal(100500u, r.U32());
        Check.Equal((byte)1, r.U8()); // hasItem
        Check.Equal(123456u, r.U32());
        Check.Equal((ushort)35, r.U16());
        Check.Equal((byte)12, r.U8());
        Check.Equal(0x55u, r.U32());
        Check.Equal((byte)2, r.U8());
        Check.Equal((byte)1, r.U8());
        Check.Equal((ushort)45, r.U16());
        byte[] itemRow188 = r.Raw(188).ToArray();
        Check.Bytes(Client110AssetsPackets.ItemRow(equip), itemRow188);
        Check.Equal(0u, r.U32());
        Check.Equal(200L, r.I64());
        Check.Equal((byte)0, r.U8());

        // Summary 1: gold only (no item; core188[93] == 255)
        Check.Equal(199L, r.I64());
        Check.Equal(0, r.I32());
        Check.Equal("System", Encoding.ASCII.GetString(r.Block(29)));
        Check.Equal(12000u, r.U32());
        Check.Equal(0u, r.U32());
        Check.Equal((byte)0, r.U8());
        Check.Equal(0u, r.U32());
        Check.Equal((ushort)0, r.U16());
        Check.Equal((byte)0, r.U8());
        Check.Equal(0u, r.U32());
        Check.Equal((byte)0, r.U8());
        Check.Equal((byte)0, r.U8());
        Check.Equal((ushort)0, r.U16());
        byte[] goldCore188 = r.Raw(188).ToArray();
        Check.Equal((byte)255, goldCore188[93]);
        Check.True(goldCore188.AsSpan(153, 35).IndexOfAnyExcept((byte)0) < 0, "gold mail 35B extension tail must be zero");
        Check.Equal(0u, r.U32());
        Check.Equal(199L, r.I64());
        Check.Equal((byte)0, r.U8());

        // Letters footer
        Check.Equal((ushort)3, r.U16()); // notLoaded
        Check.Equal((ushort)2, r.U16()); // letterCount

        Check.Equal(200L, r.I64());
        Check.Equal(7, r.I32());
        Check.Equal("Seria", Encoding.ASCII.GetString(r.Block(29)));
        Check.Equal("Gift equipment", Encoding.ASCII.GetString(r.Block(511)));
        Check.Equal(1700000100u, r.U32());
        Check.Equal((ushort)1, r.U16()); // unread
        Check.Equal((byte)0, r.U8());

        Check.Equal(199L, r.I64());
        Check.Equal(0, r.I32());
        Check.Equal("System", Encoding.ASCII.GetString(r.Block(29)));
        Check.Equal("Gold reward", Encoding.ASCII.GetString(r.Block(511)));
        Check.Equal(1700000050u, r.U32());
        Check.Equal((ushort)2, r.U16()); // read
        Check.Equal((byte)0, r.U8());
        r.End();

        // ACK 324 recipient found (4 trailing U8(0) vs 100-cap 3 trailing U8(0))
        byte[] ack324 = Client110SkillsMailPackets.RecipientFound("Hero110", group: 1, level: 110, job: 2, growType: 3);
        byte[] ack324Legacy = LocalPlayerMailPackets.RecipientAccepted("Hero110", group: 1, level: 110, job: 2, growType: 3);
        Check.Equal(ack324Legacy.Length + 1, ack324.Length);
        Check.Bytes(ack324Legacy, ack324.AsSpan(0, ack324Legacy.Length).ToArray());
        Check.Bytes([0, 0, 0, 0], ack324.AsSpan(ack324.Length - 4, 4).ToArray());

        var rr = new PacketReader(ack324);
        Check.Equal((byte)1, rr.U8());
        Check.Equal("Hero110", Encoding.ASCII.GetString(rr.Block(19)));
        Check.Equal((byte)1, rr.U8());
        Check.Equal((ushort)110, rr.U16());
        Check.Equal((byte)2, rr.U8());
        Check.Equal((byte)3, rr.U8());
        Check.Bytes([0, 0, 0, 0], rr.Raw(4).ToArray());
        rr.End();

        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.RecipientFound("", 1, 100, 0, 0));
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.RecipientFound("Bad\0Name", 1, 100, 0, 0));
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.RecipientFound(new string('A', 20), 1, 100, 0, 0));
        return Task.CompletedTask;
    }
}
