using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110M4Tests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN M4 selector ACK15 and entry ACK16 wire layouts and err=0 guard", SelectorAndEntryAcks);
        yield return ("110CN M4 N27 44B, N28 41B sentinel/tail and N29 34B / 41+22*n room state layouts", DungeonSceneAndRoomStateNotis);
        yield return ("110CN M4 C45 118B room move, C39 70+14*n monster death, ACK39 5B and padding trimming", MoveRoomAndCombatC2SParsingAndTrimming);
        yield return ("110CN M4 C40 4B/6B player death, C43/C46/C71 trimming, ACK41 3B, N14 191B coin, N31 0B and N12", PlayerDeathPickupRevivalAndClearedNotice);
        yield return ("110CN M4 N38 9B empty and 9+200*n ordinary drops with 188B item core and 5B tail", GroundDropsN38LayoutAndBoundaries);
        yield return ("110CN M4 N35 settlement cards 277+29*own+8*named+8*kind1 layout and boundaries", SettlementCardsN35LayoutAndBoundaries);
    }

    private static Task SelectorAndEntryAcks()
    {
        // Verify protocol size constants match verified 110CN disassembly
        Check.Equal(118, Client110DungeonPackets.MoveRoomRequestBytes);
        Check.Equal(70, Client110DungeonPackets.MonsterKillBaseBytes);
        Check.Equal(200, Client110DungeonPackets.DropItemEntryBytes);
        Check.Equal(9, Client110DungeonPackets.EmptyDropBytes);
        Check.Equal(44, Client110DungeonPackets.EmptyPartyMonstersBytes);
        Check.Equal(41, Client110DungeonPackets.EmptyDungeonStateBytes);

        // ACK 15 (selector)
        Check.Bytes([1], Client110DungeonPackets.SelectAccepted());
        Check.Bytes([0, 4, 0], Client110DungeonPackets.SelectRejected(4));
        Check.Bytes([0, 14, 0], Client110DungeonPackets.SelectRejected(14, slot: 2));
        Check.Bytes([0, 22, 0, 0], Client110DungeonPackets.SelectRejected(22));
        Check.Bytes([0, 22, 0, 3], Client110DungeonPackets.SelectRejected(22, slot: 3));

        // ACK 16 (enter dungeon)
        Check.Bytes([1], Client110DungeonPackets.EnterAccepted());
        Check.Bytes([0, 4, 0, 0], Client110DungeonPackets.EnterRejected(4));
        Check.Bytes([0, 14, 0, 1], Client110DungeonPackets.EnterLevelRejected(1));
        Check.Bytes([0, 22, 0, 2], Client110DungeonPackets.EnterFatigueRejected(2));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.EnterRejected(0));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.EnterRejected(0, slot: 1));
        return Task.CompletedTask;
    }

    private static Task DungeonSceneAndRoomStateNotis()
    {
        // N27: 44 zero bytes (3 bytes shorter than 100-cap)
        byte[] n27 = Client110DungeonPackets.EmptyN27();
        Check.Equal(44, n27.Length);
        Check.True(n27.All(b => b == 0), "N27 empty body must be all zeros");

        // N28 empty: 41 bytes, +16..17 = 12, +18 = 0 (1B), +19..22 = 0xFFFFFFFF, +31..36 = 3xU16(0), +37..40 = U32(0)
        byte[] emptyN28 = Client110DungeonPackets.EmptyN28();
        Check.Equal(41, emptyN28.Length);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(emptyN28.AsSpan(0, 4)));
        Check.Equal((byte)0xFF, emptyN28[10]);
        Check.Equal((byte)0xFF, emptyN28[11]);
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(emptyN28.AsSpan(16, 2)));
        Check.Equal((byte)0, emptyN28[18]);
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(emptyN28.AsSpan(19, 4)));
        Check.True(emptyN28.AsSpan(23, 18).IndexOfAnyExcept((byte)0) < 0, "N28 +23..+40 must be zero for empty default");

        // N28 from LocalDungeonWireRun (normal & Wisdom)
        var wisdomRun = new LocalDungeonWireRun(100000151, 2, 3, 1, 0, 1, 50001, 0x12345678, [])
        {
            Difficulty = 1,
            ChallengeStage = 4,
            Wisdom = true,
            HellType = 6
        };
        byte[] n28Wisdom = Client110DungeonPackets.DungeonStateN28(wisdomRun);
        Check.Equal(41, n28Wisdom.Length);
        Check.Equal(100000151u, BinaryPrimitives.ReadUInt32LittleEndian(n28Wisdom.AsSpan(0, 4)));
        Check.Equal((byte)1, n28Wisdom[4]);
        Check.Equal((ushort)4, BinaryPrimitives.ReadUInt16LittleEndian(n28Wisdom.AsSpan(5, 2)));
        Check.Equal((byte)2, n28Wisdom[7]);
        Check.Equal((byte)3, n28Wisdom[8]);
        Check.Equal((byte)1, n28Wisdom[9]);
        Check.Equal((byte)3, n28Wisdom[10]); // HellX = BossX for Wisdom
        Check.Equal((byte)1, n28Wisdom[11]); // HellY = BossY for Wisdom
        Check.Equal((byte)6, n28Wisdom[12]); // HellType
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(n28Wisdom.AsSpan(14, 2))); // +0x7f8 rule 0x0B consumable limit
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(n28Wisdom.AsSpan(16, 2))); // +0x800 rule 0x0C consumable limit
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(n28Wisdom.AsSpan(19, 4)));
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(n28Wisdom.AsSpan(31, 2))); // +0x808 110CN rule 0x0D consumable limit
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.DungeonStateN28(1000, mode: 5));

        // N29 CreateRoom == false -> exact 34 bytes
        var cachedRun = new LocalDungeonWireRun(100, 0, 2, 0, 1, 0, 9001, 0xCAFEBABE, [], CreateRoom: false)
        {
            TransitionMode = 2
        };
        byte[] n29Cached = Client110DungeonPackets.RoomStateN29(cachedRun);
        Check.Equal(34, n29Cached.Length);
        Check.Equal((byte)1, n29Cached[0]);
        Check.Equal((byte)0, n29Cached[1]);
        Check.Equal((byte)2, n29Cached[2]);
        Check.Equal(0xCAFEBABEu, BinaryPrimitives.ReadUInt32LittleEndian(n29Cached.AsSpan(3, 4)));
        Check.Equal((byte)2, n29Cached[7]);
        Check.Equal((byte)0, n29Cached[8]);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n29Cached.AsSpan(9, 4)));
        Check.Bytes(Client110DungeonPackets.DefaultRoomExtension.ToArray(), n29Cached.AsSpan(13, 18).ToArray());
        Check.Equal((byte)0, n29Cached[31]);    // CreateRoom == 0
        Check.Equal((byte)0, n29Cached[32]);    // groupCount == 0
        Check.Equal((byte)0xFF, n29Cached[33]); // solo recipient

        // Custom 18B room extension and invalid extension length rejection
        byte[] customExt = Enumerable.Range(1, 18).Select(i => (byte)i).ToArray();
        byte[] n29Custom = Client110DungeonPackets.RoomStateN29(cachedRun, customExt);
        Check.Bytes(customExt, n29Custom.AsSpan(13, 18).ToArray());
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.RoomStateN29(cachedRun, new byte[17]));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.RoomStateN29(cachedRun, new byte[19]));

        // N29 CreateRoom == true with 0 spawns -> exact 41 bytes
        var emptyCreateRun = new LocalDungeonWireRun(100, 0, 2, 0, 0, 0, 7777, 1234, [], CreateRoom: true);
        byte[] n29Zero = Client110DungeonPackets.RoomStateN29(emptyCreateRun);
        Check.Equal(41, n29Zero.Length);
        Check.Equal((byte)1, n29Zero[31]);
        Check.Equal(7777u, BinaryPrimitives.ReadUInt32LittleEndian(n29Zero.AsSpan(32, 4)));
        Check.Equal((byte)0, n29Zero[36]);
        Check.Bytes([0, 0, 0, 0xFF], n29Zero.AsSpan(37, 4).ToArray());

        // N29 CreateRoom == true with 3 monsters + 1 companion -> 41 + 22*4 = 129 bytes
        var createRun = new LocalDungeonWireRun(
            100, 0, 2, 0, 1, 2, 55001, 0x11223344,
            [
                new LocalDungeonWireMonster(60001, 95, 0),
                new LocalDungeonWireMonster(60002, 100, 3),
                new LocalDungeonWireMonster(60003, 98, 1) { NativeSpawnIndex = 10005 }
            ],
            ActorBase: 402,
            CreateRoom: true)
        {
            Companions = [new LocalDungeonWireCompanion(70001, 99, 5, 2)]
        };
        byte[] n29Populated = Client110DungeonPackets.RoomStateN29(createRun);
        Check.Equal(41 + 22 * 4, n29Populated.Length);
        Check.Equal((byte)1, n29Populated[31]);
        Check.Equal(55001u, BinaryPrimitives.ReadUInt32LittleEndian(n29Populated.AsSpan(32, 4)));
        Check.Equal((byte)4, n29Populated[36]);

        // Verify each 22-byte spawn entry and explicit 0xFF at +16
        int row0 = 37;
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(n29Populated.AsSpan(row0, 2)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n29Populated.AsSpan(row0 + 2, 4)));
        Check.Equal((ushort)402, BinaryPrimitives.ReadUInt16LittleEndian(n29Populated.AsSpan(row0 + 6, 2)));
        Check.Equal(60001u, BinaryPrimitives.ReadUInt32LittleEndian(n29Populated.AsSpan(row0 + 8, 4)));
        Check.Equal((byte)95, n29Populated[row0 + 12]);
        Check.Equal((byte)0, n29Populated[row0 + 13]);
        Check.Equal((byte)0, n29Populated[row0 + 14]);
        Check.Equal((byte)0, n29Populated[row0 + 15]);
        Check.Equal((byte)0xFF, n29Populated[row0 + 16]);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n29Populated.AsSpan(row0 + 17, 4)));
        Check.Equal((byte)0, n29Populated[row0 + 21]);

        int row1 = row0 + 22;
        Check.Equal((ushort)403, BinaryPrimitives.ReadUInt16LittleEndian(n29Populated.AsSpan(row1 + 6, 2)));
        Check.Equal((byte)3, n29Populated[row1 + 13]);
        Check.Equal((byte)0xFF, n29Populated[row1 + 16]);

        int row2 = row0 + 44;
        Check.Equal(10005u, BinaryPrimitives.ReadUInt32LittleEndian(n29Populated.AsSpan(row2 + 2, 4)));
        Check.Equal((ushort)404, BinaryPrimitives.ReadUInt16LittleEndian(n29Populated.AsSpan(row2 + 6, 2)));
        Check.Equal((byte)0xFF, n29Populated[row2 + 16]);
        Check.Equal(100u, BinaryPrimitives.ReadUInt32LittleEndian(n29Populated.AsSpan(row2 + 17, 4))); // event source team 100

        int row3 = row0 + 66;
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n29Populated.AsSpan(row3 + 2, 4)));
        Check.Equal((ushort)405, BinaryPrimitives.ReadUInt16LittleEndian(n29Populated.AsSpan(row3 + 6, 2)));
        Check.Equal(70001u, BinaryPrimitives.ReadUInt32LittleEndian(n29Populated.AsSpan(row3 + 8, 4)));
        Check.Equal((byte)5, n29Populated[row3 + 13]);
        Check.Equal((byte)0xFF, n29Populated[row3 + 16]);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n29Populated.AsSpan(row3 + 17, 4)));

        Check.Bytes([0, 0, 0, 0xFF], n29Populated.AsSpan(row0 + 88, 4).ToArray());

        // Shared N29 recipient slot 0..3 and boundary rejection
        byte[] n29Shared = Client110DungeonPackets.RoomStateSharedN29(createRun, recipientSlot: 2);
        Check.Equal(n29Populated.Length, n29Shared.Length);
        Check.Equal((byte)2, n29Shared[^1]);
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.RoomStateSharedN29(createRun, recipientSlot: 4));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.RoomStateN29(createRun with { TransitionMode = 3 }));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.RoomStateN29(createRun with { ActorBase = 401 }));
        return Task.CompletedTask;
    }

    private static Task MoveRoomAndCombatC2SParsingAndTrimming()
    {
        // C45: strict 118B room movement
        byte[] move118 = new byte[118];
        move118[0] = 2; // X
        move118[1] = 3; // Y
        BinaryPrimitives.WriteUInt32LittleEndian(move118.AsSpan(2, 4), 0x11223344u);
        BinaryPrimitives.WriteUInt32LittleEndian(move118.AsSpan(6, 4), 0x55667788u);
        move118[10] = 1; // LayerFlag = true
        Client110DungeonPackets.DefaultRoomExtension.CopyTo(move118.AsSpan(100, 18));

        var parsedMove = Client110DungeonPackets.ReadMoveRoom(move118);
        Check.Equal((byte)2, parsedMove.X);
        Check.Equal((byte)3, parsedMove.Y);
        Check.True(parsedMove.Layer, "C45 layer flag 1 should decode true");
        Check.Equal(0x11223344u, parsedMove.Field2);
        Check.Equal(0x55667788u, parsedMove.Field6);
        Check.Bytes(Client110DungeonPackets.DefaultRoomExtension.ToArray(), parsedMove.RoomExtension.ToArray());
        Check.Bytes(move118, parsedMove.CompleteBody.ToArray());

        move118[10] = 0;
        Check.True(!Client110DungeonPackets.ReadMoveRoom(move118).Layer, "C45 layer flag 0 should decode false");
        move118[10] = 2;
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadMoveRoom(move118));
        move118[10] = 1;

        // Legacy 64B / 100B and malformed lengths must be rejected by strict 110CN reader
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadMoveRoom(new byte[64]));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadMoveRoom(new byte[100]));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadMoveRoom(new byte[117]));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadMoveRoom(new byte[128]));

        // Simulate C45 (slot 3, bs=16) zero-padding 118B -> 128B and trim via TryMoveRoomLength
        Check.Equal(16, Client110PacketCrypto.BlockSize(45));
        Check.Equal(128, Client110PacketCrypto.PaddedLength(45, 118));
        byte[] paddedMove = ZeroPad(45, move118);
        byte[] trimmedMove = SimulateTrim(45, paddedMove, Client110DungeonPackets.TryMoveRoomLength);
        Check.Bytes(move118, trimmedMove);
        Check.Equal((byte)2, Client110DungeonPackets.ReadMoveRoom(trimmedMove).X);
        Check.True(Client110DungeonPackets.TryMoveRoomLength(new byte[117]) is null, "short C45 returns null");

        byte[] dirtyMove = (byte[])paddedMove.Clone();
        dirtyMove[^1] = 0xAA;
        Check.Equal(128, SimulateTrim(45, dirtyMove, Client110DungeonPackets.TryMoveRoomLength).Length);

        // C39: 70 + 14*count (no 4B trailer) + slot 11 (bs=8) padding trim
        Check.Equal(8, Client110PacketCrypto.BlockSize(39));
        foreach (byte count in new byte[] { 0, 1, 2, 3, 7, 255 })
        {
            byte[] c39 = BuildMonsterDeath(actor: 405, owner: 7, count: count);
            Check.Equal(70 + 14 * count, c39.Length);

            var report = Client110DungeonPackets.ReadMonsterDeath(c39);
            Check.Equal(405u, report.ActorKey);
            Check.Equal((ushort)7, report.ReportedOwnerKey);
            Check.Equal(0x0102030405060708ul, report.Field6);
            Check.Equal(0x11121314u, report.Field14);
            Check.Equal(0x2122232425262728ul, report.Field18);
            Check.Equal(0x31323334u, report.Field26);
            Check.Equal((int)count, report.Entries.Length);
            Check.Equal(39, report.NativeTail.Length);
            Check.True(report.OpaqueTrailer.IsEmpty, "110CN C39 must have empty OpaqueTrailer");
            Check.Equal(c39.Length, report.CompleteBody.Length);
            if (count > 0)
            {
                Check.Equal((ushort)0x0111, report.Entries[0].Field0);
                Check.Equal((ushort)7, report.Entries[0].Field2);
                Check.Equal(1000ul, report.Entries[0].Field4);
                Check.Equal((ushort)12, report.Entries[0].Field12);
            }

            byte[] padded = ZeroPad(39, c39);
            byte[] trimmed = SimulateTrim(39, padded, Client110DungeonPackets.TryMonsterDeathLength);
            Check.Bytes(c39, trimmed);
            Check.Equal((int)count, Client110DungeonPackets.ReadMonsterDeath(trimmed).Entries.Length);

            if (padded.Length > c39.Length && padded.Length != c39.Length + 4)
            {
                byte[] dirty = (byte[])padded.Clone();
                dirty[^1] = 1;
                Check.Equal(padded.Length, SimulateTrim(39, dirty, Client110DungeonPackets.TryMonsterDeathLength).Length);
                Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadMonsterDeath(dirty));
            }
        }

        // Live 110CN pre-send hook (0x4371d50->0x1a9650 tag 0x2b) appends 4B OpaqueTrailer -> 74 + 14*count.
        foreach (byte count in new byte[] { 0, 1, 2 })
        {
            byte[] withTrailer = [.. BuildMonsterDeath(405, 7, count), 0xB7, 0xAD, 0xF4, 0x80];
            Check.Equal(74 + 14 * count, withTrailer.Length);
            byte[] paddedLive = ZeroPad(39, withTrailer);
            byte[] trimmedLive = SimulateTrim(39, paddedLive, Client110DungeonPackets.TryMonsterDeathLength);
            Check.Bytes(withTrailer, trimmedLive);
            var liveReport = Client110DungeonPackets.ReadMonsterDeath(trimmedLive);
            Check.Equal(405u, liveReport.ActorKey);
            Check.Equal((int)count, liveReport.Entries.Length);
            Check.Bytes([0xB7, 0xAD, 0xF4, 0x80], liveReport.OpaqueTrailer.ToArray());
        }
        // Invalid lengths (75B, truncated 69B) must still fail
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadMonsterDeath(new byte[75]));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadMonsterDeath(new byte[69]));
        Check.True(Client110DungeonPackets.TryMonsterDeathLength(new byte[69]) is null, "short C39 returns null");

        byte[] declaredMismatch = new byte[70];
        declaredMismatch[30] = 1; // declares 84B in a 70B buffer
        Check.True(Client110DungeonPackets.TryMonsterDeathLength(declaredMismatch) is null, "overflow declared count returns null");

        // ACK 39 failure: 5B [0, errLo, errHi, actorLo, actorHi]
        Check.Bytes([0, 4, 0, 0x95, 0x01], Client110DungeonPackets.MonsterDeathRejected(4, 405));
        Check.Bytes([0, 0, 0, 0x92, 0x01], Client110DungeonPackets.MonsterDeathRejected(0, 402));
        return Task.CompletedTask;
    }

    private static Task PlayerDeathPickupRevivalAndClearedNotice()
    {
        // C40 player death: 6B standard and 4B rare branch
        byte[] c40Six = new PacketWriter(6).U16(300).U16(200).U16(402).Bytes();
        Check.Equal(((ushort)300, (ushort)200, (ushort)402), Client110DungeonPackets.ReadPlayerDeath(c40Six));

        byte[] c40Four = new PacketWriter(4).U16(300).U16(200).Bytes();
        Check.Equal(((ushort)300, (ushort)200, (ushort)0), Client110DungeonPackets.ReadPlayerDeath(c40Four));

        // C40 slot 12 (bs=16) padding trim
        Check.Equal(16, Client110PacketCrypto.BlockSize(40));
        byte[] c40SixTrim = SimulateTrim(40, ZeroPad(40, c40Six), Client110DungeonPackets.TryPlayerDeathLength);
        Check.Bytes(c40Six, c40SixTrim);
        byte[] c40FourTrim = SimulateTrim(40, ZeroPad(40, c40Four), Client110DungeonPackets.TryPlayerDeathLength);
        Check.Equal(6, c40FourTrim.Length);
        Check.Equal(((ushort)300, (ushort)200, (ushort)0), Client110DungeonPackets.ReadPlayerDeath(c40FourTrim));
        Check.Equal((int?)4, Client110DungeonPackets.TryPlayerDeathLength(c40Four));
        Check.True(Client110DungeonPackets.TryPlayerDeathLength(new byte[3]) is null, "short C40 returns null");
        Check.True(Client110DungeonPackets.TryPlayerDeathLength(new byte[5]) is null, "5B C40 returns null");
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadPlayerDeath(new byte[5]));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ReadPlayerDeath(new byte[16]));

        // C43 ground pickup (20B, slot 1, bs=8 -> 24B)
        Check.Equal(8, Client110PacketCrypto.BlockSize(43));
        byte[] c43 = new PacketWriter(20)
            .U32(9901).U8(0).U8(1)
            .U16(100).U16(200).U16(0).U16(110).U16(210).U16(0).U16(0).Bytes();
        byte[] c43Trim = SimulateTrim(43, ZeroPad(43, c43), Client110DungeonPackets.TryGroundPickupLength);
        Check.Bytes(c43, c43Trim);
        Check.Equal(9901u, Client110DungeonPackets.ReadGroundPickup(c43Trim).ObjectKey);
        Check.True(Client110DungeonPackets.TryGroundPickupLength(new byte[19]) is null, "short C43 returns null");

        // C46 play result (42+7*n / 46+7*n, slot 4, bs=16)
        Check.Equal(16, Client110PacketCrypto.BlockSize(46));
        foreach (var (count, withOptional, extraVal) in new (byte, bool, uint)[]
        {
            (1, false, 0u),
            (1, true, 0x1234u),
            (2, false, 0u),
            (3, false, 0u),
            (3, true, 0u),     // 67B padded to 80B (crosses 16B boundary vs 63B compact)
            (10, false, 0u),   // 112B exact multiple of 16
            (10, true, 0u)     // 116B padded to 128B (crosses 16B boundary vs 112B compact)
        })
        {
            int len = (withOptional ? 46 : 42) + 7 * count;
            byte[] c46 = new byte[len];
            c46[3] = count;
            c46[10] = 95;
            if (withOptional && extraVal != 0)
                BinaryPrimitives.WriteUInt32LittleEndian(c46.AsSpan(42 + 7 * count, 4), extraVal);
            byte[] c46Trim = SimulateTrim(46, ZeroPad(46, c46), Client110DungeonPackets.TryPlayResultLength);
            Check.Bytes(c46, c46Trim);
            Check.Equal((byte)95, LocalDungeonSettlementPackets.ReadPlayResult(c46Trim).RankPoint);
        }

        // C71 card selection (1B/2B, slot 1, bs=8 -> 8B)
        Check.Equal(8, Client110PacketCrypto.BlockSize(71));
        byte[] c71Free = SimulateTrim(71, ZeroPad(71, [0, 0]), Client110DungeonPackets.TryCardSelectionLength);
        Check.Bytes([0, 0], c71Free);
        Check.True(!LocalDungeonSettlementPackets.ReadCard(c71Free).Paid, "C71 free card decoded");
        byte[] c71Paid = SimulateTrim(71, ZeroPad(71, [1, 0]), Client110DungeonPackets.TryCardSelectionLength);
        Check.Bytes([1, 0], c71Paid);
        Check.True(LocalDungeonSettlementPackets.ReadCard(c71Paid).Paid, "C71 paid card decoded");
        byte[] c71MemberPaid = SimulateTrim(71, ZeroPad(71, [1, 3]), Client110DungeonPackets.TryCardSelectionLength);
        Check.Bytes([1, 3], c71MemberPaid);
        Check.True(LocalDungeonSettlementPackets.ReadMemberCard(c71MemberPaid, 3).Paid, "C71 member 3 paid decoded");
        byte[] c71MemberAuto = SimulateTrim(71, ZeroPad(71, [3]), Client110DungeonPackets.TryCardSelectionLength);
        Check.Bytes([3], c71MemberAuto);
        Check.True(LocalDungeonSettlementPackets.ReadMemberCard(c71MemberAuto, 3).Automatic, "C71 member 3 auto decoded");
        Check.Equal((int?)1, Client110DungeonPackets.TryCardSelectionLength([0]));
        Check.True(Client110DungeonPackets.TryCardSelectionLength([]) is null, "empty C71 returns null");

        // ACK 41 revival: 3B success [1, actorLo, actorHi], 3B failure [0, 0, 0]
        Check.Bytes([1, 7, 0], Client110DungeonPackets.ReviveAccepted(7));
        Check.Bytes([1, 0x34, 0x12], Client110DungeonPackets.ReviveAccepted(0x1234));
        Check.Bytes([0, 0, 0], Client110DungeonPackets.ReviveRejected());

        // N14 revive coin update: 3B header + 188B item core = 191B
        byte[] coinUpdate = Client110DungeonPackets.ReviveCoinUpdate(slot: 1, templateId: 1, remainingCount: 9);
        Check.Equal(191, coinUpdate.Length);
        Check.Equal((byte)0, coinUpdate[0]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(coinUpdate.AsSpan(1, 2)));
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(coinUpdate.AsSpan(3, 2)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(coinUpdate.AsSpan(5, 4)));
        Check.Equal(9u, BinaryPrimitives.ReadUInt32LittleEndian(coinUpdate.AsSpan(9, 4)));
        Check.True(coinUpdate.AsSpan(13, 178).IndexOfAnyExcept((byte)0) < 0, "N14 188B coin row tail must be zero");
        Check.Bytes(Client110DungeonPackets.ReviveCoinUpdate(1, 1, 0), Client110DungeonPackets.ReviveCoinUpdate(0));

        // N31 cleared notice: 0B empty
        Check.Equal(0, Client110DungeonPackets.DungeonClearedNoticeN31().Length);

        // N12 special remaining message: +4B trailing U32(0) compared to 100-cap
        byte[] n12Legacy = LocalDungeonSpecialRewardPackets.RemainingMessage(100000002, 5);
        byte[] n12Client110 = Client110DungeonPackets.SpecialRemainingMessageN12(100000002, 5);
        Check.Equal(n12Legacy.Length + 4, n12Client110.Length);
        Check.Bytes(n12Legacy, n12Client110.AsSpan(0, n12Legacy.Length).ToArray());
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n12Client110.AsSpan(n12Client110.Length - 4, 4)));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.SpecialRemainingMessageN12(999999, 1));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.SpecialRemainingMessageN12(100000002, 33));
        return Task.CompletedTask;
    }

    private static Task GroundDropsN38LayoutAndBoundaries()
    {
        // Empty drops: 9 bytes (U16 actor + U16 0 + [0,0,255,0,0])
        byte[] empty = Client110DungeonPackets.DropsN38(402);
        Check.Equal(9, empty.Length);
        Check.Equal((ushort)402, BinaryPrimitives.ReadUInt16LittleEndian(empty.AsSpan(0, 2)));
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(empty.AsSpan(2, 2)));
        Check.Bytes([0, 0, 255, 0, 0], empty.AsSpan(4, 5).ToArray());
        Check.Bytes(empty, Client110DungeonPackets.DropsN38(402, [], 7));

        // Mixed drops: gold + stackable with expiration + reinforced/amplified/bound equipment
        var gold = new LocalDungeonWireDrop(ObjectKey: 1001, SceneSlot: 1, ItemId: 0, Amount: 12345, IsGold: true);
        var material = new LocalDungeonWireDrop(ObjectKey: 1002, SceneSlot: 2, ItemId: 3033, Amount: 4, IsGold: false)
        {
            IsStackable = true,
            ExpiresAt = 1800000000
        };
        var equip = new LocalDungeonWireDrop(ObjectKey: 1003, SceneSlot: 3, ItemId: 1001001, Amount: 1, IsGold: false, QualitySeed: 777777, Durability: 35)
        {
            Binding = 1,
            AmplificationType = 2,
            AmplificationValue = 48
        };

        byte[] notice = Client110DungeonPackets.DropsN38(405, [gold, material, equip], ownerActorKey: 7);
        Check.Equal(9 + 200 * 3, notice.Length);
        Check.Equal((ushort)405, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(0, 2)));
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(2, 2)));

        // Entry 0 (gold) at offset 4
        int e0 = 4;
        Check.Equal(1001u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e0, 4)));
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(e0 + 4, 2)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e0 + 6, 4)));
        Check.Equal(12345u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e0 + 10, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e0 + 192, 4))); // 110CN added U32(0)
        Check.Equal(ushort.MaxValue, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(e0 + 196, 2)));
        Check.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(e0 + 198, 2)));

        // Entry 1 (stackable) at offset 204
        int e1 = 4 + 200;
        Check.Equal(1002u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e1, 4)));
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(e1 + 4, 2)));
        Check.Equal(3033u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e1 + 6, 4)));
        Check.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e1 + 10, 4)));
        Check.Equal(1800000000u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e1 + 4 + 56, 4)));
        Check.True(notice.AsSpan(e1 + 4 + 60, 128).IndexOfAnyExcept((byte)0) < 0, "188B item core trailing 128B zero");
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e1 + 192, 4)));
        Check.Equal(ushort.MaxValue, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(e1 + 196, 2)));
        Check.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(e1 + 198, 2)));

        // Entry 2 (equipment) at offset 404
        int e2 = 4 + 400;
        Check.Equal(1003u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e2, 4)));
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(e2 + 4, 2)));
        Check.Equal(1001001u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e2 + 6, 4)));
        Check.Equal(777777u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e2 + 10, 4)));
        Check.Equal((byte)0, notice[e2 + 4 + 10]); // reinforcement
        Check.Equal((ushort)35, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(e2 + 4 + 11, 2)));
        Check.Equal((byte)1, notice[e2 + 4 + 13]); // binding
        Check.Equal((byte)2, notice[e2 + 4 + 19]); // amp type
        Check.Equal((ushort)48, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(e2 + 4 + 20, 2))); // amp value
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(e2 + 192, 4)));
        Check.Equal(ushort.MaxValue, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(e2 + 196, 2)));
        Check.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(e2 + 198, 2)));

        // Tail 5B
        Check.Bytes([0, 0, 255, 0, 0], notice.AsSpan(4 + 600, 5).ToArray());

        // NativeItemRaw 153B expands to 188B with 35 trailing zeros; 188B passes through directly
        byte[] raw153 = new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(raw153.AsSpan(0, 2), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(raw153.AsSpan(2, 4), 2002002);
        BinaryPrimitives.WriteUInt32LittleEndian(raw153.AsSpan(6, 4), 123456);
        raw153[140] = 0x5A;
        var rawDrop = new LocalDungeonWireDrop(1004, 4, 2002002, 1, false, QualitySeed: 123456)
        {
            NativeItemRaw = raw153.ToImmutableArray()
        };
        byte[] core188 = Client110DungeonPackets.ItemCore188(rawDrop);
        Check.Equal(188, core188.Length);
        Check.Equal((byte)0x5A, core188[140]);
        Check.True(core188.AsSpan(153, 35).IndexOfAnyExcept((byte)0) < 0, "153B -> 188B extension must zero-fill last 35B");

        // Boundary rejections
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.DropsN38(0));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.DropsN38(ushort.MaxValue));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.DropsN38(402, [gold], ownerActorKey: 0));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.DropsN38(402, [gold, gold with { SceneSlot = 9 }], 7));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.DropsN38(402, [gold, gold with { ObjectKey = 9999 }], 7));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.ItemCore188(rawDrop with { NativeItemRaw = new byte[119].ToImmutableArray() }));
        return Task.CompletedTask;
    }

    private static Task SettlementCardsN35LayoutAndBoundaries()
    {
        // 1) Without cards: exact 277 bytes (16B longer than 100-cap's 261B due to 7 trailing groups instead of 5)
        byte[] noCards = Client110DungeonPackets.SettlementWithoutCardsN35();
        Check.Equal(277, noCards.Length);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(noCards.AsSpan(139, 4)));
        Check.Equal((byte)0, noCards[195]);
        Check.Equal((byte)1, noCards[196]); // 默认开启网吧卡背标志 (+0x153d)
        Check.True(noCards.AsSpan(221, 56).IndexOfAnyExcept((byte)0) < 0, "N35 trailing 7x8 empty groups must be zero");

        // 2) Solo default with 1 gold placeholder row: exact 306 bytes (277 + 29)
        byte[] soloGoldPlaceholder = Client110DungeonPackets.SettlementCardsN35(100, 200, 300, 400);
        Check.Equal(306, soloGoldPlaceholder.Length);
        Check.Equal((byte)1, soloGoldPlaceholder[159]); // member 0 ownCount = 1
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(soloGoldPlaceholder.AsSpan(160, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(soloGoldPlaceholder.AsSpan(164, 4)));
        Check.True(soloGoldPlaceholder.AsSpan(168, 21).IndexOfAnyExcept((byte)0) < 0, "gold placeholder 21B tail must be zero");
        Check.Equal(1000u, BinaryPrimitives.ReadUInt32LittleEndian(soloGoldPlaceholder.AsSpan(226, 4))); // monsterTotal
        Check.True(soloGoldPlaceholder.AsSpan(250, 56).IndexOfAnyExcept((byte)0) < 0, "trailing 56B empty groups");

        // 3) Solo gold + 2 free items + 2 named monster rows -> 277 + 29*3 + 8*2 = 380 bytes
        byte[] full = Client110DungeonPackets.SettlementCardsN35(
            normal: 500,
            champion: 600,
            superChampion: 700,
            boss: 800,
            freeGold: 25000,
            paidCost: 15000,
            freeItems: [new LocalDungeonCardRewardView(10001, 2), new LocalDungeonCardRewardView(10002, 5)],
            clearExperience: 50000,
            rankExperience: 12000,
            namedExperience: [new LocalDungeonNamedExperienceView(61001, 3000), new LocalDungeonNamedExperienceView(61002, 4500)]);

        Check.Equal(277 + 29 * 3 + 8 * 2, full.Length); // 380B
        Check.Equal(50000u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(0, 4)));
        Check.Equal(12000u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(4, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(139, 4)));
        Check.Equal(600u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(143, 4)));
        Check.Equal(700u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(147, 4)));
        Check.Equal(800u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(151, 4)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(155, 4)));
        Check.Equal(61001u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(159, 4)));
        Check.Equal(3000u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(163, 4)));
        Check.Equal(61002u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(167, 4)));
        Check.Equal(4500u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(171, 4)));

        // Section 4: Kind 0 at offset 175
        Check.Equal((byte)3, full[175]);
        // Row 0 (gold): @176..204
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(176, 4)));
        Check.Equal(25000u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(180, 4)));
        Check.True(full.AsSpan(184, 21).IndexOfAnyExcept((byte)0) < 0, "Kind 0 row 0 21B tail zero");
        // Row 1 (10001 x2): @205..233
        Check.Equal(10001u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(205, 4)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(209, 4)));
        Check.True(full.AsSpan(213, 21).IndexOfAnyExcept((byte)0) < 0, "Kind 0 row 1 21B tail zero");
        // Row 2 (10002 x5): @234..262
        Check.Equal(10002u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(234, 4)));
        Check.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(238, 4)));
        Check.True(full.AsSpan(242, 21).IndexOfAnyExcept((byte)0) < 0, "Kind 0 row 2 21B tail zero");
        // Members 1..7 empty @263..269
        Check.True(full.AsSpan(263, 7).IndexOfAnyExcept((byte)0) < 0, "Kind 0 members 1..7 zero");

        // Section 5: paidCost @270, Kind 1 empty @274..281, Kind 2 empty @282..289
        Check.Equal(15000u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(270, 4)));
        Check.True(full.AsSpan(274, 16).IndexOfAnyExcept((byte)0) < 0, "Kind 1/2 empty groups");

        // Section 6: @290..323 (first flag byte defaults to 0 for non-BlackDiamond ordinary gold card, second byte=1 for PC room card back)
        Check.Equal((byte)0, full[298]);
        Check.Equal((byte)1, full[299]);
        Check.Equal(2600u, BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(300, 4))); // monsterTotal

        // Section 7: 56B trailing empty groups @324..379
        Check.True(full.AsSpan(324, 56).IndexOfAnyExcept((byte)0) < 0, "7 trailing groups x 8 members zero");

        // 4) Kind 1 entries remain 8 bytes (no 21B tail): 277 + 29*1 + 8*2 = 322 bytes
        byte[] withKind1 = Client110DungeonPackets.SettlementCardsN35(
            normal: 10, champion: 0, superChampion: 0, boss: 20,
            paidCost: 9000,
            kind1Items: [new LocalDungeonCardRewardView(0, 5000), new LocalDungeonCardRewardView(20001, 3)]);
        Check.Equal(277 + 29 + 8 * 2, withKind1.Length); // 322B
        Check.Equal(9000u, BinaryPrimitives.ReadUInt32LittleEndian(withKind1.AsSpan(196, 4)));
        Check.Equal((byte)2, withKind1[200]); // Kind 1 member 0 count = 2
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(withKind1.AsSpan(201, 4)));
        Check.Equal(5000u, BinaryPrimitives.ReadUInt32LittleEndian(withKind1.AsSpan(205, 4)));
        Check.Equal(20001u, BinaryPrimitives.ReadUInt32LittleEndian(withKind1.AsSpan(209, 4)));
        Check.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(withKind1.AsSpan(213, 4)));
        Check.Equal(30u, BinaryPrimitives.ReadUInt32LittleEndian(withKind1.AsSpan(242, 4))); // monsterTotal
        Check.True(withKind1.AsSpan(266, 56).IndexOfAnyExcept((byte)0) < 0, "trailing 56B after Kind 1");

        // 5) Free items without gold omit gold placeholder (ownCount == 1 -> 306B) and saturation check
        byte[] itemOnly = Client110DungeonPackets.SettlementCardsN35(
            uint.MaxValue, 100, 0, 0,
            freeGold: 0,
            freeItems: [new LocalDungeonCardRewardView(30001, 1)]);
        Check.Equal(306, itemOnly.Length);
        Check.Equal(30001u, BinaryPrimitives.ReadUInt32LittleEndian(itemOnly.AsSpan(160, 4)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(itemOnly.AsSpan(226, 4)));

        // 6) Boundary rejections
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.SettlementCardsN35(0, 0, 0, 0, member: 8));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.SettlementCardsN35(0, 0, 0, 0,
            freeItems: [new LocalDungeonCardRewardView(0, 1)]));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.SettlementCardsN35(0, 0, 0, 0,
            namedExperience: [new LocalDungeonNamedExperienceView(100, 50), new LocalDungeonNamedExperienceView(100, 60)]));
        Check.Throws<ProtocolException>(() => Client110DungeonPackets.SettlementCardsN35(0, 0, 0, 0,
            kind1Items: [new LocalDungeonCardRewardView(uint.MaxValue, 1)]));
        return Task.CompletedTask;
    }

    private static byte[] BuildMonsterDeath(uint actor, ushort owner, byte count)
    {
        var w = new PacketWriter(70 + 14 * count)
            .U32(actor)
            .U16(owner)
            .U64(0x0102030405060708ul)
            .U32(0x11121314u)
            .U64(0x2122232425262728ul)
            .U32(0x31323334u)
            .U8(count);
        for (int i = 0; i < count; i++)
            w.U16(0x0111).U16(owner).U64((ulong)(1000 + i)).U16(12);
        return w.Raw(new byte[39]).Bytes();
    }

    private static byte[] ZeroPad(ushort opcode, byte[] logical)
    {
        int paddedLen = Client110PacketCrypto.PaddedLength(opcode, logical.Length);
        byte[] buf = new byte[paddedLen];
        logical.CopyTo(buf, 0);
        return buf;
    }

    private delegate int? TryLengthDelegate(ReadOnlySpan<byte> body);

    private static byte[] SimulateTrim(ushort opcode, byte[] decryptedBody, TryLengthDelegate tryLength)
    {
        int bs = Client110PacketCrypto.BlockSize(opcode);
        int? target = tryLength(decryptedBody);
        if (target is not int len || len <= 0 || len > decryptedBody.Length)
            return decryptedBody;
        int pad = decryptedBody.Length - len;
        if (pad <= 0 || pad >= bs)
            return decryptedBody;
        for (int i = len; i < decryptedBody.Length; i++)
        {
            if (decryptedBody[i] != 0)
                return decryptedBody;
        }
        return decryptedBody.AsSpan(0, len).ToArray();
    }
}
