using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110AdventureFullTests
{
    public static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("110CN Arad Adventure C2S padding trim & 3-zone N1969 wire layout", AradAdventureWireAndPadding);
        yield return ("110CN N1331 mode=0/1/2 character collection, capsule charge/preview & ACK1469 layout", ProfileCollectionCapsuleAndAck1469);
        yield return ("110CN N2177 other-achievements & N2178 category level-up wire layout", AchievementOtherAndLevelUpNotices);
        yield return ("110CN AdventureCollection C2138/ACK2138/N2433 wire layout & PVF parser", AdventureCollectionWireAndParser);
        yield return ("110CN adventure collection equip registration satisfies guide quest 21651", AdventureCollectionEquipQuestReady);
        yield return ("110CN Arad Gabriel N1884/C1803/C1804 wire layout, state transitions & PVF parser", AradGabrielWireStateAndParser);
        yield return ("110CN MonsterCollection C2021-2023/N2208-2213 wire layout & padding trim", MonsterCollectionWireAndPadding);
        yield return ("110CN MonsterCollection refine/decompose/upgrade/group-reward/drop/grant rules", MonsterCollectionRulesAndFullLoop);
        yield return ("110CN ItemDictionaryBookmark C2032/N2224 wire layout & state transitions", ItemDictionaryBookmarkWireAndState);
        yield return ("110CN real Script.pvf loads AdventureCollection, MonsterCollection & Arad Gabriel", RealPvfIntegration);
    }

    private static Task AradAdventureWireAndPadding()
    {
        // C1793 (68B logical, bs=8 -> 72B padded)
        byte[] c1793 = new byte[72];
        BinaryPrimitives.WriteInt32LittleEndian(c1793.AsSpan(0), 2);
        BinaryPrimitives.WriteInt32LittleEndian(c1793.AsSpan(4), 10);
        BinaryPrimitives.WriteInt32LittleEndian(c1793.AsSpan(12), 3); // King difficulty
        BinaryPrimitives.WriteUInt32LittleEndian(c1793.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(c1793.AsSpan(24), 101);
        byte[] t1793 = Client110PacketCodec.TrimKnownC2SPadding(1, 1793, c1793);
        Check.Equal(68, t1793.Length);
        var dto = LocalAradRuntimePackets.Start(t1793);
        Check.Equal(2, dto.Region);
        Check.Equal(10, dto.Dungeon);
        Check.Equal(3, dto.Difficulty);
        Check.Equal(101u, dto.Members[0].Character);

        // C1802 (13B logical, Xor32 bs=4 -> 16B padded)
        byte[] c1802 = new byte[16];
        c1802[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(c1802.AsSpan(1), 55);
        BinaryPrimitives.WriteUInt32LittleEndian(c1802.AsSpan(9), 10);
        byte[] t1802 = Client110PacketCodec.TrimKnownC2SPadding(1, 1802, c1802);
        Check.Equal(13, t1802.Length);
        var econ = LocalAradEconomyPackets.Read(1802, t1802);
        Check.Equal((byte)1, econ.Server);
        Check.Equal(55u, econ.Character);
        Check.Equal(10u, econ.Amount);

        // C1836 (9B logical -> 16B padded)
        byte[] c1836 = new byte[16];
        c1836[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(c1836.AsSpan(5), 77);
        byte[] t1836 = Client110PacketCodec.TrimKnownC2SPadding(1, 1836, c1836);
        Check.Equal(9, t1836.Length);
        var rewardReq = LocalAradEconomyPackets.Read(1836, t1836);
        Check.Equal(77u, rewardReq.Mercenary);

        // C1833 (104B) & C1834 (8B -> 16B padded)
        byte[] c1834 = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(c1834.AsSpan(0), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(c1834.AsSpan(4), 19);
        byte[] t1834 = Client110PacketCodec.TrimKnownC2SPadding(1, 1834, c1834);
        Check.Equal(8, t1834.Length);
        var conq = LocalAradConquestPackets.Read(1834, t1834);
        Check.Equal(3, conq.Zone);
        Check.Equal(19, conq.Dungeon);

        // N1969 110CN 3-zone (12028B) vs 100-cap 2-zone (8020B)
        byte[] n1969_100 = LocalAradConquestPackets.State(new(0, 1000, []), client110: false);
        byte[] n1969_110 = LocalAradConquestPackets.State(new(0, 1000, []), client110: true);
        Check.Equal(8020, n1969_100.Length);
        Check.Equal(12028, n1969_110.Length);
        return Task.CompletedTask;
    }

    private static Task ProfileCollectionCapsuleAndAck1469()
    {
        // N1331 mode=1 with capsule charge & preview
        byte[] profileMode1 = LocalAdventurePackets.Profile110(
            actor: 9,
            name: "测试冒险团",
            date: 20261201u,
            level: 40,
            experience: 987654ul,
            points: [10u, 20u, 30u, 40u, 50u],
            purchases: new Dictionary<uint, uint> { [1001u] = 2u },
            accountFlag: LocalAccountFlagView.Default110,
            ack: false,
            charge: 123456789ul,
            preview: 5000000u,
            mode: 1);

        var r = new PacketReader(profileMode1);
        Check.Equal(1, r.I32()); // mode=1 preserves collection tree
        Check.Equal((ushort)9, r.U16());
        Check.Equal(20261201u, r.U32());
        Check.Equal((byte)0, r.U8());
        Check.Equal((byte)0, r.U8());
        Check.Equal((byte)0, r.U8());
        Check.Equal((byte)0, r.U8());
        var info = r.Block(LocalAdventurePackets.InfoBlob110Bytes);
        Check.Equal(LocalAdventurePackets.InfoBlob110Bytes, info.Length);
        Check.Equal(123456789ul, BinaryPrimitives.ReadUInt64LittleEndian(info.Slice(LocalAdventurePackets.InfoBlob110CapsuleChargeOffset, 8)));
        Check.Equal(5000000u, BinaryPrimitives.ReadUInt32LittleEndian(info.Slice(LocalAdventurePackets.InfoBlob110CapsulePreviewOffset, 4)));

        // N1331 mode=2 character collection (0x157C = 5500B), skips leading (Id=0, Count=0) sentinel
        LocalAdventureMemberView[] members =
        [
            new(0, 1, 110, 3, 12, "剑魂角色"),
            new(16, 1, 110, 3, 8, "缪斯角色")
        ];
        LocalAdventureGroupView[] groups =
        [
            new(0, 0, false),
            new(1, 1, false),
            new(16, 2, true)
        ];
        byte[] mode2 = LocalAdventurePackets.ProfileCollection110(9, 1, members, groups, ack: false);
        var rm2 = new PacketReader(mode2);
        Check.Equal(2, rm2.I32());
        Check.Equal((ushort)9, rm2.U16());
        var blob = rm2.Block(LocalAdventurePackets.CollectionBlob110Bytes);
        Check.Equal(LocalAdventurePackets.CollectionBlob110Bytes, blob.Length);
        rm2.End();
        // Member 0: job=0, branch=1, mastery=12, tag=1, awakening=3, level=110
        Check.Equal((byte)0, blob[0]);
        Check.Equal((byte)1, blob[1]);
        Check.Equal(12u, BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(4, 4)));
        Check.Equal((byte)1, blob[42]);
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(44, 2)));
        Check.Equal(110u, BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(48, 4)));
        // Group 0 packed at +0x1450 must be Id=1 (since Id=0,Count=0 was skipped to prevent client 0x142a89f62 early break!)
        Check.Equal((byte)1, blob[LocalAdventurePackets.CollectionBlob110GroupsOffset]);
        Check.Equal((byte)1, blob[LocalAdventurePackets.CollectionBlob110GroupsOffset + 1]);
        Check.Equal((byte)0, blob[LocalAdventurePackets.CollectionBlob110GroupsOffset + 2]);
        Check.Equal((byte)16, blob[LocalAdventurePackets.CollectionBlob110GroupsOffset + 3]);
        Check.Equal((byte)2, blob[LocalAdventurePackets.CollectionBlob110GroupsOffset + 4]);
        Check.Equal((byte)1, blob[LocalAdventurePackets.CollectionBlob110GroupsOffset + 5]);

        // ACK1469 110CN: U8(1) + Block(52B MemberRow) = 57B
        byte[] ack1469 = LocalAdventurePackets.Registered110(1, members[1]);
        Check.Equal(57, ack1469.Length);
        var ra = new PacketReader(ack1469);
        Check.Equal((byte)1, ra.U8());
        var mrow = ra.Block(52);
        Check.Equal(52, mrow.Length);
        Check.Equal((byte)16, mrow[0]);
        Check.Equal((byte)1, mrow[1]);
        Check.Equal(110u, BinaryPrimitives.ReadUInt32LittleEndian(mrow.Slice(48, 4)));
        ra.End();
        return Task.CompletedTask;
    }

    private static Task AchievementOtherAndLevelUpNotices()
    {
        // N2178 fixed 4B: U16(1) + U16(actorId)
        byte[] n2178 = Client110AchievementPackets.CategoryLevelUpNotice(42);
        Check.Equal(4, n2178.Length);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(n2178.AsSpan(0, 2)));
        Check.Equal((ushort)42, BinaryPrimitives.ReadUInt16LittleEndian(n2178.AsSpan(2, 2)));

        // N2177 matches N2176 wire format
        Client110AchievementWireRow[] cats = [new(1, 3, 150)];
        Client110AchievementWireRow[] achs = [new(1001, 2, 5)];
        byte[] n2176 = Client110AchievementPackets.Notice(cats, achs);
        byte[] n2177 = Client110AchievementPackets.OtherNotice(cats, achs);
        Check.Bytes(n2176, n2177);
        return Task.CompletedTask;
    }

    private static Task AdventureCollectionEquipQuestReady()
    {
        var slippers = Quest(21651, Client110AdventureCollectionQuestRules.EquipObjectiveType, [100261068]);
        var other = Quest(21652, Client110AdventureCollectionQuestRules.EquipObjectiveType, [100261069]);
        var bookmark = Quest(21261, "encyclopedia bookmark", [1]);
        var registered = ImmutableHashSet.Create(100261068u);
        Check.True(Client110AdventureCollectionQuestRules.RegistersEquipItem(slippers, registered));
        Check.True(!Client110AdventureCollectionQuestRules.RegistersEquipItem(other, registered));
        Check.True(!Client110AdventureCollectionQuestRules.RegistersEquipItem(bookmark, registered));
        Check.True(!Client110AdventureCollectionQuestRules.RegistersEquipItem(slippers, ImmutableHashSet<uint>.Empty));
        return Task.CompletedTask;

        static LocalQuestDefinition Quest(ushort id, string type, int[] data) => new(
            id, LocalQuestKind.ClientAction, -1, data.ToImmutableArray(), new string('A', 64),
            1, 100, -1, -1, -1, "guide", 0,
            [], [], [], [], [], [], [], [], null)
        {
            Client110Verified = true,
            ObjectiveType = type
        };
    }

    private static Task AdventureCollectionWireAndParser()
    {
        // C2138: 26B logical -> 28B padded (Xor32 bs=4)
        byte[] c2138 = new byte[28];
        BinaryPrimitives.WriteInt32LittleEndian(c2138.AsSpan(13, 4), 0); // op=0
        BinaryPrimitives.WriteInt32LittleEndian(c2138.AsSpan(17, 4), 1); // equip collection
        c2138[21] = 0; // bag
        BinaryPrimitives.WriteInt32LittleEndian(c2138.AsSpan(22, 4), 15); // slot 15
        byte[] trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, Client110AdventureCollectionPackets.RequestOpcode, c2138);
        Check.Equal(26, trimmed.Length);
        var req = Client110AdventureCollectionPackets.ReadRequest(trimmed);
        Check.Equal(0, req.Operation);
        Check.Equal(1, req.CollectionType);
        Check.Equal((byte)0, req.InventoryLocation);
        Check.Equal(15, req.Slot);

        // ACK2138 success (13B) & failure (15B)
        byte[] ok = Client110AdventureCollectionPackets.Ack(0, 1, 100261068u);
        Check.Equal(13, ok.Length);
        Check.Equal((byte)1, ok[0]);
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(ok.AsSpan(1, 4)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(ok.AsSpan(5, 4)));
        Check.Equal(100261068u, BinaryPrimitives.ReadUInt32LittleEndian(ok.AsSpan(9, 4)));

        byte[] fail = Client110AdventureCollectionPackets.Reject(0xd6);
        Check.Equal(15, fail.Length);
        Check.Equal((byte)0, fail[0]);
        Check.Equal((ushort)0xd6, BinaryPrimitives.ReadUInt16LittleEndian(fail.AsSpan(1, 2)));

        // N2433 wire layout
        byte[] n2433 = Client110AdventureCollectionPackets.Notice(0, [3601u, 3722u], [0u]);
        var r = new PacketReader(n2433);
        Check.Equal(0, r.I32());
        Check.Equal(2u, r.U32());
        Check.Equal(3601u, r.U32());
        Check.Equal(3722u, r.U32());
        Check.Equal(1u, r.U32());
        Check.Equal(0u, r.U32());
        r.End();

        // Parser test with forced convert table & item rewards
        string sample = """
            [delete material item] 1
            [monster card collection]
             [forced convert table]
             [/forced convert table]
             [group]
              [index] 0
              [need registered item index count] 1
              [need item index]
               3601
              [/need item index]
              [rewards]
               2 29
              [/rewards]
             [/group]
            [/monster card collection]
            [equip item collection]
             [forced convert table]
              100051052 100050891
             [/forced convert table]
             [group]
              [index] 1
              [need registered item index count] 1
              [need item index]
               100050891
              [/need item index]
              [rewards]
               0 10348588 1
              [/rewards]
             [/group]
            [/equip item collection]
            """;
        var catalog = Client110AdventureCollectionResources.Parse(sample);
        Check.True(catalog.DeleteMaterialItem);
        Check.True(catalog.Cards.Accepts(3601u));
        Check.True(catalog.Equips.Accepts(100051052u));
        Check.Equal(100050891u, catalog.Equips.CanonicalItemId(100051052u));
        Check.Equal(1, catalog.Equips.Groups[1u].ItemRewards.Length);
        Check.Equal(10348588u, catalog.Equips.Groups[1u].ItemRewards[0].ItemId);
        return Task.CompletedTask;
    }

    private static Task AradGabrielWireStateAndParser()
    {
        // C1803 (4B -> 8B padded) & C1804 (0B -> 16B padded)
        byte[] c1803 = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(c1803.AsSpan(0, 4), 10316619u);
        byte[] t1803 = Client110PacketCodec.TrimKnownC2SPadding(1, LocalAradGabrielPackets.BuyOpcode, c1803);
        Check.Equal(4, t1803.Length);
        Check.Equal(10316619u, LocalAradGabrielPackets.ReadBuy(t1803));

        byte[] c1804 = new byte[16];
        byte[] t1804 = Client110PacketCodec.TrimKnownC2SPadding(1, LocalAradGabrielPackets.CloseOpcode, c1804);
        Check.Equal(0, t1804.Length);
        LocalAradGabrielPackets.ReadClose(t1804);

        // N1884: U32(isOpen) + U32(remainSec) + U32(count) + count * (U32 itemId + U32 stock + U32 price)
        byte[] n1884 = LocalAradGabrielPackets.Notice(true, 1200u, [new(10316619u, 1u, 70u)]);
        var r = new PacketReader(n1884);
        Check.Equal(1u, r.U32());
        Check.Equal(1200u, r.U32());
        Check.Equal(1u, r.U32());
        Check.Equal(10316619u, r.U32());
        Check.Equal(1u, r.U32());
        Check.Equal(70u, r.U32());
        r.End();

        // Parser & state normalization
        string evt = """
            [gabriel]
            [open rate]
            5
            [daily open count]
            5
            [reward count]
            1
            [reward list]
            10316619 70 6000 10319284 50 4000
            [/reward list]
            [/gabriel]
            """;
        var catalog = LocalAradGabrielResources.Parse(evt);
        Check.True(catalog.Enabled);
        Check.Equal(5, catalog.OpenRate);
        Check.Equal(5, catalog.DailyOpenCount);
        Check.Equal(2, catalog.Offers.Length);
        var rolled = catalog.RollOffers(new Random(42));
        Check.Equal(1, rolled.Length);
        Check.True(rolled[0].ItemId is 10316619u or 10319284u);

        var t0 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var openState = new LocalAradGabrielState(20261201, 2, true, t0.ToUnixTimeSeconds() + 600, rolled);
        Check.Equal(600u, openState.RemainingSeconds(t0));
        var expired = openState.Normalize(t0.AddSeconds(700));
        Check.False(expired.IsOpen);
        Check.Equal(0u, expired.RemainingSeconds(t0.AddSeconds(700)));
        var nextDay = openState.Normalize(t0.AddDays(1));
        Check.Equal(0, nextDay.DailyOpens);
        Check.False(nextDay.IsOpen);
        return Task.CompletedTask;
    }

    private static Task MonsterCollectionWireAndPadding()
    {
        // C2021 (13B logical -> 16B padded)
        byte[] c2021 = new byte[16];
        c2021[0] = Client110MonsterCollectionPackets.ConversionModeRefine;
        BinaryPrimitives.WriteInt32LittleEndian(c2021.AsSpan(1, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(c2021.AsSpan(5, 4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(c2021.AsSpan(9, 4), 3);
        byte[] t2021 = Client110PacketCodec.TrimKnownC2SPadding(1, Client110MonsterCollectionPackets.ConversionOpcode, c2021);
        Check.Equal(13, t2021.Length);
        var req2021 = Client110MonsterCollectionPackets.ReadConversion(t2021);
        Check.Equal((byte)1, req2021.Mode);
        Check.Equal(1, req2021.CollectionNo);
        Check.Equal(2, req2021.PieceNo);
        Check.Equal(3, req2021.Count);

        // C2022 (4B -> 8B padded) & C2023 (8B exact)
        byte[] c2022 = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(c2022.AsSpan(0, 4), 42);
        byte[] t2022 = Client110PacketCodec.TrimKnownC2SPadding(1, Client110MonsterCollectionPackets.UpgradeOpcode, c2022);
        Check.Equal(4, t2022.Length);
        Check.Equal(42, Client110MonsterCollectionPackets.ReadUpgrade(t2022).CollectionNo);

        byte[] c2023 = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(c2023.AsSpan(0, 4), 5);
        BinaryPrimitives.WriteInt32LittleEndian(c2023.AsSpan(4, 4), 2);
        var req2023 = Client110MonsterCollectionPackets.ReadGroupReward(c2023);
        Check.Equal(5, req2023.GroupNo);
        Check.Equal(2, req2023.RewardStep);

        // ACK2021: success 2B [1, resultFlag]; fail 3B [0, errLo, errHi]
        Check.Bytes([1, 3], Client110MonsterCollectionPackets.ConversionAck(Client110MonsterCollectionPackets.ConversionResultGreatSuccess));
        Check.Bytes([0, 0x72, 0], Client110MonsterCollectionPackets.Reject(0x72));
        Check.Bytes([1], Client110MonsterCollectionPackets.SimpleAck());

        // N2208 & N2209
        byte[] n2208 = Client110MonsterCollectionPackets.InfoNotice([new(1, 3, [(1, 10), (2, 4)])]);
        var r2208 = new PacketReader(n2208);
        Check.Equal(1u, r2208.U32());
        Check.Equal(1, r2208.I32());
        Check.Equal(3, r2208.I32());
        Check.Equal(2u, r2208.U32());
        Check.Equal(1, r2208.I32());
        Check.Equal(10, r2208.I32());
        Check.Equal(2, r2208.I32());
        Check.Equal(4, r2208.I32());
        r2208.End();

        byte[] n2209 = Client110MonsterCollectionPackets.UpdateInfoNotice(new(1, 4, [(1, 0)]));
        var r2209 = new PacketReader(n2209);
        Check.Equal(1, r2209.I32());
        Check.Equal(4, r2209.I32());
        Check.Equal(1u, r2209.U32());
        Check.Equal(1, r2209.I32());
        Check.Equal(0, r2209.I32());
        r2209.End();

        // N2210 & N2211
        byte[] n2210 = Client110MonsterCollectionPackets.GroupRewardInfoNotice([new(1, [1, 2])]);
        var r2210 = new PacketReader(n2210);
        Check.Equal(1u, r2210.U32());
        Check.Equal(1, r2210.I32());
        Check.Equal((ushort)2, r2210.U16());
        Check.Equal((ushort)1, r2210.U16());
        Check.Equal((ushort)2, r2210.U16());
        r2210.End();

        byte[] n2211 = Client110MonsterCollectionPackets.UpdateGroupRewardInfoNotice(new(1, [1, 2, 3]));
        var r2211 = new PacketReader(n2211);
        Check.Equal(1, r2211.I32());
        Check.Equal((ushort)3, r2211.U16());
        Check.Equal((ushort)1, r2211.U16());
        Check.Equal((ushort)2, r2211.U16());
        Check.Equal((ushort)3, r2211.U16());
        r2211.End();

        // N2212 (4 + 15*N + 4) & N2213 (8B)
        byte[] n2212 = Client110MonsterCollectionPackets.UpdatePieceDataNotice([new(1, 2, 3, 1, 0)], returnedCount: 1);
        Check.Equal(23, n2212.Length);
        var r2212 = new PacketReader(n2212);
        Check.Equal(1u, r2212.U32());
        Check.Equal(1, r2212.I32());
        Check.Equal(2, r2212.I32());
        Check.Equal(3, r2212.I32());
        Check.Equal((byte)1, r2212.U8());
        Check.Equal((ushort)0, r2212.U16());
        Check.Equal(1, r2212.I32());
        r2212.End();

        byte[] n2213 = Client110MonsterCollectionPackets.FailedGetPieceNotice(7, 2);
        var r2213 = new PacketReader(n2213);
        Check.Equal(7, r2213.I32());
        Check.Equal(2, r2213.I32());
        r2213.End();
        return Task.CompletedTask;
    }

    private static Task MonsterCollectionRulesAndFullLoop()
    {
        const string monsterCos = """
            [monster collection]
             [collection]
              [no] 1
              [group no] 1
              [grades]
               0 1 10
               1 2 5
               2 3 5
               3 4 5
               4 5 5
               5 0 0
              [/grades]
              [monsters]
               109013943
              [/monsters]
              [dungeons]
               100002950
              [/dungeons]
              [drop item data unique no] 1
             [/collection]
            [/monster collection]
            """;
        const string piecesCos = """
            [pieces]
             [piece]
              [no] 1
              [grades] 1
              [linked stackable item index] 10329654 10329653
              [collection no] 1
              [refine]
               [reward item index] 10330664 10330669 10330670 10330671 10330672
               [return cost rate] 50
               [cost] 2
              [/refine]
              [decomposition]
               [lower grade item return rate] 0
               [cost] 0
              [/decomposition]
             [/piece]
             [piece]
              [no] 2
              [grades] 2
              [linked stackable item index] 10329656 10329655
              [collection no] 1
              [refine]
               [reward item index] 10330665 10330669 10330670 10330671 10330672
               [return cost rate] 50
               [cost] 2
              [/refine]
              [decomposition]
               [lower grade item return rate] 100
               [cost] 1
              [/decomposition]
             [/piece]
             [piece]
              [no] 3
              [grades] 3
              [linked stackable item index] 10329658 10329657
              [collection no] 1
              [refine]
               [reward item index] 0 0 0 0 0
               [return cost rate] 0
               [cost] 0
              [/refine]
              [decomposition]
               [lower grade item return rate] 100
               [cost] 1
              [/decomposition]
             [/piece]
            [/pieces]
            """;
        const string groupCos = """
            [group info]
             [group]
              [no] 1
              [collection no]
               1
              [/collection no]
              [reward no] 1
             [/group]
            [/group info]
            """;
        const string rewardsCos = """
            [rewards]
             [reward]
              [group no] 1
              [values]
               1 10333179 4
               2 10332371 1
               5 10332015 1
              [/values]
             [/reward]
            [/rewards]
            """;
        const string dropsCos = """
            [drop items]
             [drop item]
              [no] 1
              [values]
               100002950 0 10330675 10330673
              [/values]
             [/drop item]
            [/drop items]
            """;
        const string refineBooster = "[booster info]\n[etc]\n1 10330670 40 1 10330671 20 1 10330672 10 1 10330669 30 1\n[/etc]\n[/booster info]";
        const string dropBooster = "[booster info]\n[etc]\n1 10330673 900 1 10329653 100 1\n[/etc]\n[/booster info]";

        var catalog = Client110MonsterCollectionResources.Parse(monsterCos, piecesCos, groupCos, rewardsCos, dropsCos, id => id switch
        {
            10330664u or 10330665u => refineBooster,
            10330675u => dropBooster,
            _ => null
        }, preloadDropBoosters: true);

        Check.Equal(1, catalog.Monsters.Count);
        Check.Equal(3, catalog.Pieces.Count);
        Check.Equal(1, catalog.StackableToPieceNo[10329653u]);
        Check.Equal(1, catalog.StackableToPieceNo[10329654u]);
        var dropTable = catalog.ResolveDropTable(1, 100002950u, 0)!;
        Check.Equal(1000, dropTable.TotalWeight);
        Check.Equal(1, Client110MonsterCollectionRules.RollDungeonDrop(dropTable, _ => 50)!.PieceNo);
        Check.True(Client110MonsterCollectionRules.RollDungeonDrop(dropTable, _ => 950) is null);

        // Grant pieces + upgrade 0 -> 1
        var state = Client110MonsterCollectionState.Empty;
        var (s1, added, overflow, colNo) = Client110MonsterCollectionRules.ApplyGrantPiece(catalog, state, 1, 14);
        Check.Equal(14, added);
        Check.Equal(0, overflow);
        Check.Equal(1, colNo);
        state = Client110MonsterCollectionRules.ApplyUpgrade(catalog, s1, 1);
        Check.Equal(1, state.GetMonster(1).Grade);
        Check.Equal(4, state.GetMonster(1).Pieces[1]);

        // Refine: fail returns 50% (cost 2 -> return 1)
        var (sFail, flagFail, retFail, deltasFail) = Client110MonsterCollectionRules.ApplyConversion(
            catalog, state, 1, 1, 1, 1, _ => 95); // hits 10330669 (weight 30 at tail 70..99)
        Check.Equal((byte)1, flagFail);
        Check.Equal(1, retFail);
        Check.True(deltasFail.IsEmpty);
        Check.Equal(3, sFail.GetMonster(1).Pieces[1]);

        // Refine: great success (+2 grades: piece 1 -> piece 3)
        var (sGreat, flagGreat, retGreat, deltasGreat) = Client110MonsterCollectionRules.ApplyConversion(
            catalog, sFail, 1, 1, 1, 1, _ => 50); // hits 10330671 (40..59)
        Check.Equal((byte)3, flagGreat);
        Check.Equal(0, retGreat);
        Check.Equal(1, deltasGreat.Length);
        Check.Equal(3, deltasGreat[0].PieceNo);
        Check.Equal(1, sGreat.GetMonster(1).Pieces[3]);

        // Decompose piece 3 -> piece 2; decomposing grade-1 piece must reject
        var (sDec, flagDec, _, deltasDec) = Client110MonsterCollectionRules.ApplyConversion(catalog, sGreat, 2, 1, 3, 1);
        Check.Equal((byte)2, flagDec);
        Check.Equal(2, deltasDec[0].PieceNo);
        Check.Equal(0, sDec.GetMonster(1).Pieces[3]);
        Check.Equal(1, sDec.GetMonster(1).Pieces[2]);
        Check.Throws<LocalMonsterCollectionRefusal>(() => Client110MonsterCollectionRules.ApplyConversion(catalog, sDec, 2, 1, 1, 1));

        // Group reward step 1 (requires 1 star -> passes), step 2 (requires 2 stars -> fails), repeat step 1 -> fails
        var (sRew, step1) = Client110MonsterCollectionRules.ApplyGroupReward(catalog, sDec, 1, 1);
        Check.Equal(10333179u, step1.ItemId);
        Check.Equal(4u, step1.Count);
        Check.True(sRew.GetClaimedSteps(1).Contains(1));
        Check.Throws<LocalMonsterCollectionRefusal>(() => Client110MonsterCollectionRules.ApplyGroupReward(catalog, sRew, 1, 1));
        Check.Throws<LocalMonsterCollectionRefusal>(() => Client110MonsterCollectionRules.ApplyGroupReward(catalog, sRew, 1, 2));
        return Task.CompletedTask;
    }

    private static Task ItemDictionaryBookmarkWireAndState()
    {
        byte[] c2032 = new byte[16];
        c2032[0] = Client110ItemDictionaryBookmarkPackets.OpAdd;
        c2032[1] = 3;
        BinaryPrimitives.WriteUInt32LittleEndian(c2032.AsSpan(2, 4), 100050891u);
        c2032[6] = 7;
        byte[] t2032 = Client110PacketCodec.TrimKnownC2SPadding(1, Client110ItemDictionaryBookmarkPackets.RequestOpcode, c2032);
        Check.Equal(7, t2032.Length);
        var req = Client110ItemDictionaryBookmarkPackets.ReadRequest(t2032);
        Check.Equal((byte)1, req.Operation);
        Check.Equal((byte)3, req.Category);
        Check.Equal(100050891u, req.ItemId);
        Check.Equal((byte)7, req.Flag);

        var st = Client110ItemDictionaryBookmarkState.Empty
            .Apply(1, 3, 100050891u)
            .Apply(1, 3, 100050891u) // dedup
            .Apply(1, 3, 100150762u);
        Check.Equal(2, st.Categories[3].Length);

        byte[] n2224 = Client110ItemDictionaryBookmarkPackets.ListNotice([(3, st.Categories[3])]);
        var r = new PacketReader(n2224);
        Check.Equal(1, r.I32());
        Check.Equal((ushort)3, r.U16());
        Check.Equal((ushort)2, r.U16());
        Check.Equal(100050891u, r.U32());
        Check.Equal(100150762u, r.U32());
        r.End();

        st = st.Apply(2, 3, 100050891u);
        Check.Equal(1, st.Categories[3].Length);
        st = st.Apply(4, 3, 0);
        Check.False(st.Categories.ContainsKey(3));
        return Task.CompletedTask;
    }

    private static Task RealPvfIntegration()
    {
        string pvfPath = @"E:\DNF100\DNF100\artifacts\CloudRelease110\latest\CloudServer110\game\Data\Pvf\Script.pvf";
        string profilePath = @"E:\DNF100\DNF100\artifacts\CloudRelease110\latest\CloudServer110\game\Data\Client110Profile.json";
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
        {
            pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
            profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        }
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(
            pvfPath,
            profilePath,
            Path.Combine(Path.GetTempPath(), "pvf_probe_cache"),
            budgetPolicy: ResourceBudgetPolicy.Client110);

        var col = Client110AdventureCollectionResources.Load(provider);
        Check.True(col.DeleteMaterialItem);
        Check.Equal(58, col.Cards.Groups.Count);
        Check.Equal(37, col.Equips.Groups.Count);
        Check.Equal(20, col.Equips.ForcedConvertTable.Count);
        Check.True(col.Cards.Accepts(3601u));
        Check.True(col.Equips.Accepts(100051052u));
        Check.True(col.Equips.Groups[13].NeedItemIds.Count > 50);

        var mcLoader = Client110MonsterCollectionResources.Load(provider);
        var mc = mcLoader.Catalog;
        Check.Equal(286, mc.Monsters.Count);
        Check.Equal(1430, mc.Pieces.Count);
        Check.Equal(25, mc.Groups.Count);
        Check.Equal(75, mc.Groups.Values.Sum(g => g.Rewards.Length));
        Check.Equal(1, mc.StackableToPieceNo[10329653u]);
        Check.Equal(1, mc.StackableToPieceNo[10329654u]);
        Check.True(mc.Pieces[1].RefineWeights.Length >= 4);
        var dropTable = mcLoader.ResolveDropTable(1, 100002950u, 0);
        Check.True(dropTable is not null && dropTable.TotalWeight > 0 && dropTable.Candidates.Length > 0);

        var gabriel = LocalAradGabrielResources.Load(provider);
        Check.True(gabriel.Enabled);
        Check.Equal(5, gabriel.OpenRate);
        Check.Equal(5, gabriel.DailyOpenCount);
        Check.Equal(1, gabriel.RewardCount);
        Check.Equal(13, gabriel.Offers.Length);
        Check.Equal(10000, gabriel.Offers.Sum(o => o.Weight));
        return Task.CompletedTask;
    }
}
