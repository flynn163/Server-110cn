using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110HostM6Tests
{
    private static readonly string SampleHash = new('A', 64);
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    private const uint FestivalCommodity = 490708020u;
    private const uint FestivalTemplateId = 490708020u;
    private const uint FestivalBonusItemId = 490708019u;
    private const uint FestivalCampaign = 20211u;
    private const uint AccountCodeId = 900101u;
    private const uint FateBoxTemplateId = 490023500u;
    private const uint FateRewardTemplateId = 490023498u;

    public static IEnumerable<(string, Func<Task>)> Cases(bool full = false)
    {
        if (Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is { Length: > 0 } pvf &&
            Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") is { Length: > 0 } profile)
        {
            yield return ("110CN C160 actual PVF Mist Batteries and Autumn tokens refresh list 45 on open, stack and replay",
                () => CommonGiftProjection(pvf, profile, mysql: false));
            if (full)
                yield return ("110CN C160 MySQL Mist Batteries, Autumn tokens and GaeBolg cores refresh lists 45/44 on open, stack, batch and replay",
                    () => CommonGiftProjection(pvf, profile, mysql: true));
        }
        yield return ("110CN N528 restores committed uses on entry, clears on character switch and ignores stale owners",
            ItemUsageEntry);
        yield return ("110CN Host M6 entry C120 projects N53/N413/N68/N66/N1755/N889/N938, 188B special containers, Battle Pass N1850/419B N1851/25B N1852 (no N2090) and C63 appends N53",
            EntryC120ProjectsWalletContractsSpecialContainersAndBattlePass);
        yield return ("110CN Host M6 cash buy C64 with festival multi-buy bonus emits ACK64(24+8*n) + N53 + N413 + N68 + N843(13B) + N1026(4B) + N851 + 188B bags",
            CashBuyC64WithFestivalBonusAndWalletNotices);
        yield return ("110CN Host M6 shop purchase count C707 emits 6-table ACK707 (25B empty and multi-table real counts from CashPurchases/NpcPurchases)",
            ShopPurchaseCountC707SixTablesRealAndEmpty);
        yield return ("110CN C707 snapshot fallback omits reserved valor trace counters and retains ordinary purchases",
            ShopPurchaseCountC707ReservedCounters);
        yield return ("110CN C707 snapshot fallback ignores stale owners selections and revisions",
            ShopPurchaseCountC707StaleAssets);
        yield return ("110CN C707 snapshot fallback hides Daphne quota keys without suppressing ordinary products",
            ShopPurchaseCountC707DaphneCounters);
        yield return ("110CN Host M6 gift box C160 parses unstripped padded selection box, emits 19B+11B*n ACK160 + 188B avatar/pet/N105/10B N103 refresh and 30B fate box ACK160",
            GiftBoxC160SelectionWithPaddedBodyAndSpecialContainers188);
        yield return ("110CN Host M6 lottery C27 emits 195B ACK27 (equipment & talisman) and random boxes C1122/C208 emit 15+188*n / 9+188*n with padded C2S tolerance",
            LotteryC27AndRandomBoxesC1122C208Emit188BRows);
        yield return ("110CN Host M6 account cargo C305..C308, coupons C400/C422, crystal C527, gold expansion C972 (N938), magic seal C393 and packet-error C217",
            AccountCargoCouponsCrystalGoldExpansionAndUtilityFlow);
        yield return ("110CN Host M6 Battle Pass C1767 action=2 (padded 32B) emits 17B ACK1767 + N1850(21B) + N1851(419B) + N1852(25B), plus C1768 claim & C1772 social",
            BattlePassC1767Action2AndN1851_419B_N1852_25B);
        yield return ("110CN Protocol M6 special containers N13 list=1/7/45/46, ACK707 6-table, N843/N1026/N1037 and TryGiftBoxUseLength byte layout",
            SpecialContainerPacketsN13List1_7_45_46ByteLayout);
        yield return ("110CN Host M6 mileage shop 2024 grammar (PurchaseSourceLimit=20000) and renewed mainline quest implicit job reward (job 16) keep 100-cap strict",
            Client110MileageShopAndRenewedMainlineQuestCompatibility);
        yield return ("110CN Host M6 Archer (job 16) buys cash item/package/pet/avatar, opens package and equips avatar while still rejecting legacy-job-only items",
            ArcherJob16CashShopPurchaseOpenAndEquip);
    }

    private static async Task EntryC120ProjectsWalletContractsSpecialContainersAndBattlePass()
    {
        var avatar = Harness.MakeAvatar(slot: 0, templateId: 1100001u, sockets: [1, 2, 3, 4], colors: [9, 8], option: 55u);
        var pet = Harness.MakePet(slot: 0, templateId: 6000001u, serial: 7788u, satiety: 85);
        var rune = Harness.MakeRune(slot: 0, templateId: 7000001u);
        var commonMat = Harness.MakeCommonItem(slot: 0, templateId: FateRewardTemplateId, count: 50u);
        var battlePass = Harness.MakeBattlePassDefinition();
        var catalog = new SyntheticCommerceCatalog();

        var premium = new LocalAccountPremium(
            ConquerorExpiresAt: FixedNow.AddDays(7).ToUnixTimeSeconds(),
            SkillMasterExpiresAt: FixedNow.AddDays(14).ToUnixTimeSeconds())
        {
            CrystalExpiresAt = FixedNow.AddDays(3).ToUnixTimeSeconds(),
            GrowthExpiresAt = FixedNow.AddDays(5).ToUnixTimeSeconds(),
            CharacterSlotExpansion = 4,
            BattlePass = new LocalBattlePassState(
                Season: SampleHash,
                Certificate: true,
                Deluxe: false,
                Level: 12,
                Experience: 340,
                Claims: MakeLegacyClaimsHex(freeMask: 0b0010_0101UL, paidMask: 0b0000_0011UL))
            {
                MissionState = Harness.MakeBattlePassMissionState(weeklyClaims: 3)
            }
        };

        var cashPurchases = ImmutableDictionary<uint, LocalCashPurchaseCount>.Empty
            .Add(AccountCodeId, new LocalCashPurchaseCount(1, 1))
            .Add(LocalFestivalPurchaseBonusRules.Counter(FestivalCampaign), new LocalCashPurchaseCount(1, 3));

        await using var harness = await Harness.CreateAsync(
            cera: 8800,
            mileage: new LocalMileageWallet(Balance: 450, ByCashshop: 200, Today: 50),
            premium: premium,
            crystalSelection: 2,
            goldExpansion: 3,
            initialItems: [commonMat],
            specialItems: [avatar, pet, rune],
            cashPurchases: cashPurchases,
            commerce: catalog,
            battlePass: battlePass);

        // 1) First town entry C120 projects all mall/contract/special/battle-pass notices and NEVER N2090.
        var res120 = await harness.DispatchAsync(120, [], seq: 10);
        Check.Equal("LocalEntryTownReady", res120.Outcome);
        Check.Equal(1, harness.InnerEntryCalls);
        Check.Bytes([0, 0, 0], harness.Sent.Single(p => p.Class == 0 && p.Opcode == 528).Body);
        Check.True(!harness.Sent.Any(p => p.Class == 0 && p.Opcode == 2090), "Must never emit legacy 100-cap N2090 in 110CN");

        // N53 wallet (13B)
        var n53 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.CeraWalletNoticeOpcode);
        Check.Equal(13, n53.Body.Length);
        Check.Equal((byte)1, n53.Body[0]);
        Check.Equal(8800, BinaryPrimitives.ReadInt32LittleEndian(n53.Body.AsSpan(1, 4)));

        // N413 mileage (13B)
        var n413 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.MileageNoticeOpcode);
        Check.Equal(13, n413.Body.Length);
        Check.Equal(450, BinaryPrimitives.ReadInt32LittleEndian(n413.Body.AsSpan(1, 4)));
        Check.Equal(200, BinaryPrimitives.ReadInt32LittleEndian(n413.Body.AsSpan(5, 4)));
        Check.Equal(50, BinaryPrimitives.ReadInt32LittleEndian(n413.Body.AsSpan(9, 4)));

        // N68 account purchased codes + battle pass codes
        var n68s = harness.Sent.Where(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.PurchasedCodesNoticeOpcode).ToArray();
        Check.True(n68s.Length >= 2, "Expected N68 for account purchase code and Battle Pass buy code");

        // N1026 festival buy count (4B)
        var n1026 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.BuyCountNoticeOpcode);
        Check.Equal(4, n1026.Body.Length);
        Check.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(n1026.Body));

        // N66 contracts + character slots, N1755 batch, N889 crystal, N938 gold expansion
        var n66s = harness.Sent.Where(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.PremiumNoticeOpcode).ToArray();
        Check.Equal(5, n66s.Length); // 4 contracts (11B) + character slots (3B)
        var n1755 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.PremiumBatchNoticeOpcode);
        Check.Equal(1 + 4 * 9, n1755.Body.Length);
        Check.Equal((byte)4, n1755.Body[0]);

        var n889 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.CrystalContractNoticeOpcode);
        Check.Bytes([0, 2], n889.Body);
        var n938 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.GoldExpansionNoticeOpcode);
        Check.Bytes([3], n938.Body);

        // 188B special containers: list=1, 7, 45, 46 + N105 + 10B N103
        var n13List1 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 1);
        Check.Equal(5 + 188 + (4 + 4) + (4 + 2) + 4, n13List1.Body.Length);
        var n13List7 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 7);
        Check.Equal(3 + 188, n13List7.Body.Length);
        var n13List45 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 45);
        Check.Equal(3 + 188, n13List45.Body.Length);
        var n13List46 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 46);
        Check.Equal(3 + 188, n13List46.Body.Length);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.CreaturesNoticeOpcode));
        var n103 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.PetSatietyNoticeOpcode);
        Check.Equal(10, n103.Body.Length);
        Check.Equal(7788u, BinaryPrimitives.ReadUInt32LittleEndian(n103.Body.AsSpan(0, 4)));
        Check.Equal(85u, BinaryPrimitives.ReadUInt32LittleEndian(n103.Body.AsSpan(4, 4)));
        Check.Equal((ushort)101, BinaryPrimitives.ReadUInt16LittleEndian(n103.Body.AsSpan(8, 2)));

        // Battle Pass N1850 (21B) + N1851 (419B) + N1852 (25B)
        var n1850 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.BattlePassInfoNoticeOpcode);
        Check.Equal(21, n1850.Body.Length);
        var n1851 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.BattlePassMissionsNoticeOpcode);
        Check.Equal(Client110MallGiftPackets.BattlePassMissionsBytes, n1851.Body.Length);
        Check.Equal((byte)1, n1851.Body[Client110MallGiftPackets.BattlePassMissionWeeklyBlockedOffset]);
        var n1852 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.BattlePassRewardsNoticeOpcode);
        Check.Equal(Client110MallGiftPackets.BattlePassRewardsBytes, n1852.Body.Length);
        Check.Equal(0b0010_0101UL, BinaryPrimitives.ReadUInt64LittleEndian(n1852.Body.AsSpan(0, 8)));
        Check.Equal(0b0000_0011UL, BinaryPrimitives.ReadUInt64LittleEndian(n1852.Body.AsSpan(8, 8)));

        // 2) C63 preserves inner LocalEntry account-info ACK and appends 13B N53 wallet
        harness.ClearSent();
        var res63 = await harness.DispatchAsync(Client110MallGiftPackets.CeraQueryOpcode, [], seq: 11);
        Check.Equal("LocalEntryAccountInfo", res63.Outcome);
        Check.Equal(1, harness.InnerC63Calls);
        Check.True(harness.Sent.Any(p => p.Class == 1 && p.Opcode == 63 && p.Body.SequenceEqual(new byte[] { 1 })),
            "Inner C63 ACK must be preserved");
        var c63Wallet = harness.Sent.Last(p => p.Class == 0 && p.Opcode == 53);
        Check.Equal(13, c63Wallet.Body.Length);
        Check.Equal(8800, BinaryPrimitives.ReadInt32LittleEndian(c63Wallet.Body.AsSpan(1, 4)));
    }

    private static async Task CashBuyC64WithFestivalBonusAndWalletNotices()
    {
        var catalog = new SyntheticCommerceCatalog();
        await using var harness = await Harness.CreateAsync(
            cera: 50000,
            mileage: new LocalMileageWallet(Balance: 100, ByCashshop: 50, Today: 10),
            commerce: catalog);

        // Single-item ordinary cart (19B) zero-padded to 24B (slot 8, BS=8) to verify unstripped padding tolerance.
        byte[] c64Logical = new PacketWriter(19)
            .U8(0) // paymentPage=0 (CERA)
            .U8(0) // isGift=0
            .U8(1) // cartCount=1
            .U8(0) // hasCoupon=0
            .U8(0) // avatarFlag=0
            .U8(255) // abilityId=255
            .U8(255) // purchaseModel=255
            .U32(FestivalCommodity)
            .U8(0).U8(0) // detailCount1=0, detailCount2=0
            .U32(0).U16(0) // no coupon
            .Bytes();
        byte[] c64Padded = new byte[24];
        c64Logical.CopyTo(c64Padded, 0);

        var res = await harness.DispatchAsync(Client110MallGiftPackets.CashBuyOpcode, c64Padded, seq: 20);
        Check.Equal("Client110CashBuyCashBought", res.Outcome);
        Check.True(harness.LastCommand is LocalCashBuyCommand { Commodity: FestivalCommodity, AllowLivingDungeonPurchase: true });

        // ACK 64 carries 1 festival multi-buy bonus: 24 + 8 * 1 = 32B
        var ack64 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 64);
        Check.Equal(32, ack64.Body.Length);
        var r64 = new PacketReader(ack64.Body);
        Check.Equal((byte)1, r64.U8());
        Check.Equal((byte)0, r64.U8());
        Check.Equal(-1, r64.I32());
        Check.Equal(FestivalCommodity, r64.U32());
        Check.Equal(0u, r64.U32());
        Check.Equal(0u, r64.U32());
        Check.Equal(0u, r64.U32());
        Check.Equal((ushort)1, r64.U16());
        Check.Equal(FestivalBonusItemId, r64.U32());
        Check.Equal(1u, r64.U32());
        r64.End();

        // N53 updated CERA (50000 - 39900 = 10100)
        var n53 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 53);
        Check.Equal(13, n53.Body.Length);
        Check.Equal(10100, BinaryPrimitives.ReadInt32LittleEndian(n53.Body.AsSpan(1, 4)));

        // N413 updated mileage (+399)
        var n413 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 413);
        Check.Equal(499, BinaryPrimitives.ReadInt32LittleEndian(n413.Body.AsSpan(1, 4)));

        // N68 account purchased code
        var n68 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 68);
        Check.Equal(7, n68.Body.Length);
        Check.Equal(AccountCodeId, BinaryPrimitives.ReadUInt32LittleEndian(n68.Body.AsSpan(3, 4)));

        // N843 bonus popup (13B) + N1026 festival buy count (4B, count=1) + N851 limits
        var n843 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.CeraBonusNoticeOpcode);
        Check.Equal(13, n843.Body.Length);
        Check.Equal((byte)1, n843.Body[0]);
        Check.Equal(FestivalBonusItemId, BinaryPrimitives.ReadUInt32LittleEndian(n843.Body.AsSpan(5, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n843.Body.AsSpan(9, 4)));

        var n1026 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.BuyCountNoticeOpcode);
        Check.Equal(4, n1026.Body.Length);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n1026.Body));

        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110MallGiftPackets.CashPurchaseLimitNoticeOpcode));

        // 188B N14 ordinary bag delta (triggers native item acquisition toast/chat notice)
        var n14 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(n14.Body.AsSpan(1, 2));
        Check.True(count >= 1, "C64 cash buy must emit non-empty 188B N14 ordinary bag delta");
        Check.Equal(3 + count * 188, n14.Body.Length);
    }

    private static async Task ShopPurchaseCountC707SixTablesRealAndEmpty()
    {
        // 1) Empty snapshot -> exact 25B 6-table ACK 707
        await using (var emptyHarness = await Harness.CreateAsync())
        {
            byte[] c707 = new PacketWriter(4).U32(2u).Bytes();
            var res = await emptyHarness.DispatchAsync(Client110MallGiftPackets.ShopPurchaseCountOpcode, c707, seq: 30);
            Check.Equal("Client110ShopPurchaseCountProjected", res.Outcome);
            var ack707 = emptyHarness.Sent.Single(p => p.Class == 1 && p.Opcode == 707);
            Check.Equal(Client110MallGiftPackets.ShopPurchaseCountEmptyBytes, ack707.Body.Length);
            Check.Equal((byte)1, ack707.Body[0]);
            for (int t = 0; t < 6; t++)
                Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(ack707.Body.AsSpan(1 + t * 4, 4)));
        }

        // 2) Real CashPurchases (NPC account counter + direct account limit) & NpcPurchases (character counter)
        var cashPurchases = ImmutableDictionary<uint, LocalCashPurchaseCount>.Empty
            .Add(LocalNpcPurchaseRules.Counter(490023504u), new LocalCashPurchaseCount(1, 2))
            .Add(310u, new LocalCashPurchaseCount(1, 1))
            .Add(LocalFestivalPurchaseBonusRules.Counter(FestivalCampaign), new LocalCashPurchaseCount(1, 5)); // excluded from 707
        var charNpcPurchases = ImmutableDictionary<uint, LocalCashPurchaseCount>.Empty
            .Add(2600010u, new LocalCashPurchaseCount(1, 4));

        await using (var populated = await Harness.CreateAsync(
            cashPurchases: cashPurchases,
            charNpcPurchases: charNpcPurchases))
        {
            byte[] c707Padded = new byte[8]; // 4B + 4B zero tail
            BinaryPrimitives.WriteUInt32LittleEndian(c707Padded, 400001285u);
            var res = await populated.DispatchAsync(Client110MallGiftPackets.ShopPurchaseCountOpcode, c707Padded, seq: 31);
            Check.Equal("Client110ShopPurchaseCountProjected", res.Outcome);
            var ack707 = populated.Sent.Single(p => p.Class == 1 && p.Opcode == 707);

            // 25B header + 3 entries * 8B = 49B
            Check.Equal(25 + 3 * 8, ack707.Body.Length);
            var reader = new PacketReader(ack707.Body);
            Check.Equal((byte)1, reader.U8());
            // Table 0: character new (1 row)
            Check.Equal(1, reader.I32());
            Check.Equal(2600010, reader.I32());
            Check.Equal(4, reader.I32());
            // Table 1: character legacy (0 rows)
            Check.Equal(0, reader.I32());
            // Table 2: account new (2 rows sorted ascending: 310, 490023504)
            Check.Equal(2, reader.I32());
            Check.Equal(310, reader.I32());
            Check.Equal(1, reader.I32());
            Check.Equal(490023504, reader.I32());
            Check.Equal(2, reader.I32());
            // Table 3..5: empty
            Check.Equal(0, reader.I32());
            Check.Equal(0, reader.I32());
            Check.Equal(0, reader.I32());
            reader.End();
        }
    }

    private static async Task ShopPurchaseCountC707ReservedCounters()
    {
        var ledger = ImmutableDictionary<uint, LocalCashPurchaseCount>.Empty
            .Add(LocalNpcPurchaseRules.Counter(LocalValorTraceTrade.GoldQuotaProduct), new(1, 7))
            .Add(LocalNpcPurchaseRules.Counter(LocalValorTraceTrade.MedalQuotaProduct), new(1, 42))
            .Add(LocalNpcPurchaseRules.Counter(490023504), new(1, 2))
            .Add(310, new(1, 1));
        await using var harness = await Harness.CreateAsync(cashPurchases: ledger);
        await harness.DispatchAsync(Client110MallGiftPackets.ShopPurchaseCountOpcode, new PacketWriter(4).U32(2).Bytes(), seq: 32);
        var ack = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 707);
        Check.Bytes(Client110MallGiftPackets.ShopPurchaseCount6Tables([(2, 310u, 1), (2, 490023504u, 2)]), ack.Body);
    }

    private static async Task ShopPurchaseCountC707DaphneCounters()
    {
        var ledger = ImmutableDictionary<uint, LocalCashPurchaseCount>.Empty
            .Add(LocalNpcPurchaseRules.Counter(Client110DaphneStore.Quota(1001)), new(1, 1))
            .Add(LocalNpcPurchaseRules.Counter(1001), new(1, 2))
            .Add(LocalNpcPurchaseRules.Counter(1_100_001_050), new(1, 3));
        await using var harness = await Harness.CreateAsync(cashPurchases: ledger, commerce: Client110DaphneTests.SyntheticShop());
        await harness.DispatchAsync(Client110MallGiftPackets.ShopPurchaseCountOpcode, new PacketWriter(4).U32(2).Bytes(), seq: 34);
        var ack = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 707);
        Check.Bytes(Client110MallGiftPackets.ShopPurchaseCount6Tables([(2, 1001u, 2), (2, 1_100_001_050u, 3)]), ack.Body);
    }

    private static async Task ShopPurchaseCountC707StaleAssets()
    {
        var ledger = ImmutableDictionary<uint, LocalCashPurchaseCount>.Empty
            .Add(LocalNpcPurchaseRules.Counter(490023504), new(1, 2));
        Func<LocalAssetsSnapshot, LocalAssetsSnapshot>[] stale =
        [
            row => row with { CharacterId = 102 },
            row => row with { Owner = Guid.NewGuid() },
            row => row with { Epoch = row.Epoch + 1 },
            row => row with { Revision = row.Revision + 1 },
            row => row with { AccountRevision = row.AccountRevision + 1 }
        ];
        foreach (var change in stale)
        {
            await using var harness = await Harness.CreateAsync(cashPurchases: ledger, initialSnapshot: change);
            await harness.DispatchAsync(Client110MallGiftPackets.ShopPurchaseCountOpcode, new PacketWriter(4).U32(2).Bytes(), seq: 33);
            var ack = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 707);
            Check.Bytes(Client110MallGiftPackets.ShopPurchaseCount6Tables(), ack.Body);
        }
    }

    private static async Task GiftBoxC160SelectionWithPaddedBodyAndSpecialContainers188()
    {
        var selectionBox = Harness.MakeStackable(slot: 70, templateId: 1000800u, count: 1u);
        var fateBox = Harness.MakeStackable(slot: 71, templateId: FateBoxTemplateId, count: 2u);
        var fateCatalog = new SyntheticFateRewardBoxCatalog(
            new LocalFateBoxRule(fateBox.Template, Harness.MakeCommonTemplate(FateRewardTemplateId), 5u, 0));

        await using var harness = await Harness.CreateAsync(
            initialItems: [selectionBox, fateBox],
            fateRewards: fateCatalog);

        // 1) Selection box C160 with 1 selected ID (14B logical -> 16B padded with 2 zero bytes for BS=8)
        byte[] c160Logical = new PacketWriter(14)
            .U16(70)       // slot
            .U32(1u)       // openCount=1
            .U8(1)         // category
            .U8(0)         // subcategory
            .U32(1100001u) // selected avatar/pet package choice
            .U8(0)         // attrCount=0
            .U8(0)         // runeCount=0
            .Bytes();
        byte[] c160Padded = new byte[16];
        c160Logical.CopyTo(c160Padded, 0);

        var openRes = await harness.DispatchAsync(Client110MallGiftPackets.GiftBoxUseOpcode, c160Padded, seq: 40);
        Check.Equal("Client110GiftBoxPackageOpened", openRes.Outcome);
        Check.True(harness.LastCommand is LocalCashPackageOpenCommand { Slot: 70, RequestOpcode: 160, RandomRequest: false });

        // ACK 160: 19B header (U16 displayMode) + 2 rewards (avatar + pet) * 11B = 41B
        var ack160 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 160);
        Check.Equal(19 + 2 * 11, ack160.Body.Length);
        var counts = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 528);
        Check.Equal((ushort)40, counts.Sequence);
        Check.Bytes([1, 0x60, 0x45, 0xf, 0x0, 1, 0, 1, 0x60, 0x45, 0xf, 0x0, 2], counts.Body);
        var r160 = new PacketReader(ack160.Body);
        Check.Equal((byte)1, r160.U8());
        Check.Equal((ushort)0, r160.U16()); // U16 displayMode
        Check.Equal(1000800u, r160.U32());
        Check.Equal((ushort)70, r160.U16());
        Check.Equal(1u, r160.U32());
        Check.Equal(0u, r160.U32());
        Check.Equal((ushort)2, r160.U16());
        r160.Raw(22);
        r160.End();

        // Must refresh ordinary bag (188B N14 list=0), 188B avatar bag (list=1), 188B pet bag (list=7), N105, and 10B N103 without redundant N488 popup.
        var n14Gift = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        ushort giftDeltaCount = BinaryPrimitives.ReadUInt16LittleEndian(n14Gift.Body.AsSpan(1, 2));
        Check.Equal(3 + giftDeltaCount * 188, n14Gift.Body.Length);
        Check.True(!harness.Sent.Any(p => p.Class == 0 && p.Opcode == 488));
        var avatarBag = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 1);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(avatarBag.Body.AsSpan(3, 2)));
        var petBag = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 7);
        Check.Equal(3 + 188, petBag.Body.Length);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 105));
        var satiety = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 103);
        Check.Equal(10, satiety.Body.Length);

        // 2) Fate box C160 emits 110CN 30B ACK 160 (19B + 11B, replacing legacy 28B) + 188B list=45
        harness.ClearSent();
        byte[] c160Fate = new PacketWriter(8).U16(71).U32(2u).U8(0).U8(0).Bytes();
        var fateRes = await harness.DispatchAsync(Client110MallGiftPackets.GiftBoxUseOpcode, c160Fate, seq: 41);
        Check.Equal("Client110FateBoxOpened", fateRes.Outcome);
        Check.True(harness.LastCommand is LocalFateBoxCommand { Slot: 71, Count: 2u });
        var fateAck = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 160);
        Check.Equal(30, fateAck.Body.Length);
        Check.Equal(FateRewardTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(fateAck.Body.AsSpan(19, 4)));
        Check.Equal(10u, BinaryPrimitives.ReadUInt32LittleEndian(fateAck.Body.AsSpan(23, 4)));
        var list45 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 45);
        Check.Equal(3 + 188, list45.Body.Length);
    }

    private static async Task LotteryC27AndRandomBoxesC1122C208Emit188BRows()
    {
        var pot = Harness.MakeStackable(slot: 65, templateId: 5000001u, count: 2u);
        var runePot = Harness.MakeStackable(slot: 66, templateId: 5000002u, count: 1u);
        var magicBox = Harness.MakeStackable(slot: 67, templateId: 5000010u, count: 5u);
        var magicKey = Harness.MakeStackable(slot: 68, templateId: 5000011u, count: 5u);

        await using var harness = await Harness.CreateAsync(initialItems: [pot, runePot, magicBox, magicKey]);

        // 1) C27 ordinary lottery (4B padded to 8B, slot 13 BS=8) -> 195B ACK 27 + 188B N13
        byte[] c27Padded = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(c27Padded.AsSpan(0, 2), 0);  // mode=0
        BinaryPrimitives.WriteUInt16LittleEndian(c27Padded.AsSpan(2, 2), 65); // slot=65
        var res27 = await harness.DispatchAsync(Client110MallGiftPackets.LotteryOpcode, c27Padded, seq: 50);
        Check.Equal("Client110LotteryOpened", res27.Outcome);
        var ack27 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 27);
        Check.Equal(Client110MallGiftPackets.LotteryAcceptedNonAvatarBytes, ack27.Body.Length); // 195B
        Check.Equal((byte)1, ack27.Body[0]);
        Check.Equal((ushort)65, BinaryPrimitives.ReadUInt16LittleEndian(ack27.Body.AsSpan(1, 2)));
        Check.True(ack27.Body.AsSpan(3 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "188B row extension tail must be zero");
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(ack27.Body.AsSpan(191, 4)));

        // 2) C27 rune/talisman box branch -> 195B ACK 27 + 188B list=46 + 188B N14 worn
        harness.ClearSent();
        byte[] c27Rune = new PacketWriter(4).U16(0).U16(66).Bytes();
        var res27Rune = await harness.DispatchAsync(Client110MallGiftPackets.LotteryOpcode, c27Rune, seq: 51);
        Check.Equal("Client110RuneGiftPackageOpened", res27Rune.Outcome);
        Check.Equal(195, harness.Sent.Single(p => p.Class == 1 && p.Opcode == 27).Body.Length);
        var n13Rune = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 46);
        Check.Equal(3 + 188, n13Rune.Body.Length);
        var n14Rune = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 3);
        Check.Equal(3 + 3 * 188, n14Rune.Body.Length);

        // 3) C1122 random box batch (15B padded to 16B, slot 2 BS=16) -> 15 + 188 * 2 = 391B ACK 1122
        harness.ClearSent();
        byte[] c1122Padded = new byte[16];
        new PacketWriter(15).U8(0).U16(67).U32(5000010u).U16(68).U32(5000011u).U16(2).Bytes().CopyTo(c1122Padded, 0);
        var res1122 = await harness.DispatchAsync(Client110MallGiftPackets.RandomBoxExpandOpcode, c1122Padded, seq: 52);
        Check.Equal("Client110RandomBoxOpened", res1122.Outcome);
        var ack1122 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 1122);
        Check.Equal(15 + 2 * 188, ack1122.Body.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(ack1122.Body.AsSpan(3, 2))); // openedCount
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(ack1122.Body.AsSpan(9, 2))); // normalCount

        // 4) C208 single random box (5B padded to 16B, slot 12 BS=16) -> 9 + 188 * 1 = 197B ACK 208
        harness.ClearSent();
        byte[] c208Padded = new byte[16];
        new PacketWriter(5).U8(0).U16(67).U16(68).Bytes().CopyTo(c208Padded, 0);
        var res208 = await harness.DispatchAsync(Client110MallGiftPackets.RandomBoxSingleOpcode, c208Padded, seq: 53);
        Check.Equal("Client110RandomBoxSingleOpened", res208.Outcome);
        var ack208 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 208);
        Check.Equal(9 + 188, ack208.Body.Length);
        Check.Equal((ushort)67, BinaryPrimitives.ReadUInt16LittleEndian(ack208.Body.AsSpan(3, 2)));
        Check.Equal((ushort)68, BinaryPrimitives.ReadUInt16LittleEndian(ack208.Body.AsSpan(5, 2)));
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(ack208.Body.AsSpan(7, 2)));

        // 5) Rejected C1122 must emit only native ACK 1122 rejection without raw English N488 popup
        harness.ClearSent();
        byte[] c1122Bad = new byte[16];
        new PacketWriter(15).U8(0).U16(67).U32(5000010u).U16(68).U32(5000011u).U16(99).Bytes().CopyTo(c1122Bad, 0);
        var res1122Bad = await harness.DispatchAsync(Client110MallGiftPackets.RandomBoxExpandOpcode, c1122Bad, seq: 54);
        Check.Equal("Client110RandomBoxRejected", res1122Bad.Outcome);
        Check.Bytes([0, 0, 0], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 1122).Body);
        Check.True(!harness.Sent.Any(p => p.Class == 0 && p.Opcode == LocalServerNoticePackets.Opcode),
            "Rejected C1122 must not emit raw English N488 announcement popup");
    }

    private static async Task AccountCargoCouponsCrystalGoldExpansionAndUtilityFlow()
    {
        var equip = Harness.MakeEquipment(slot: 9, templateId: 1001001u);
        var scroll = Harness.MakeStackable(slot: 65, templateId: 2001001u, count: 1u);
        var cargoCoupon = Harness.MakeStackable(slot: 66, templateId: 2001002u, count: 1u);
        var bagCoupon = Harness.MakeStackable(slot: 67, templateId: 2001003u, count: 1u);

        await using var harness = await Harness.CreateAsync(
            gold: 20_000_000,
            personalCargoCapacity: 16,
            accountCargoCapacity: 0,
            bagExpansion: 8,
            initialItems: [equip, scroll, cargoCoupon, bagCoupon]);

        // C305 open account cargo -> ACK305 [1] + 188B N13 list=0 & list=12 (cap=8)
        var r305 = await harness.DispatchAsync(305, [], seq: 60);
        Check.Equal("Client110AccountCargoAccountCargoUpgraded", r305.Outcome);
        Check.Bytes([1], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 305).Body);
        var list12Open = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 12);
        Check.Equal((ushort)8, BinaryPrimitives.ReadUInt16LittleEndian(list12Open.Body.AsSpan(1, 2)));

        // C306 upgrade account cargo -> cap=16
        harness.ClearSent();
        var r306 = await harness.DispatchAsync(306, [], seq: 61);
        Check.Equal("Client110AccountCargoAccountCargoUpgraded", r306.Outcome);
        var list12Up = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 12);
        Check.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(list12Up.Body.AsSpan(1, 2)));

        // C307 deposit 1,000,000 gold (4B padded to 8B) -> ACK307 5B + N13 list=12 gold=1,000,000
        harness.ClearSent();
        byte[] c307Padded = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(c307Padded, 1_000_000u);
        var r307 = await harness.DispatchAsync(307, c307Padded, seq: 62);
        Check.Equal("Client110AccountCargoGoldAccountCargoGoldTransferred", r307.Outcome);
        Check.Bytes(LocalAccountCargoPackets.GoldTransferred(1_000_000u), harness.Sent.Single(p => p.Class == 1 && p.Opcode == 307).Body);
        var list12Dep = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 12);
        Check.Equal(1_000_000u, BinaryPrimitives.ReadUInt32LittleEndian(list12Dep.Body.AsSpan(3, 4)));

        // C308 withdraw 250,000 gold
        harness.ClearSent();
        byte[] c308 = new PacketWriter(4).U32(250_000u).Bytes();
        var r308 = await harness.DispatchAsync(308, c308, seq: 63);
        Check.Equal("Client110AccountCargoGoldAccountCargoGoldTransferred", r308.Outcome);
        var list12With = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 12);
        Check.Equal(750_000u, BinaryPrimitives.ReadUInt32LittleEndian(list12With.Body.AsSpan(3, 4)));

        // C400 personal cargo coupon (2B padded to 8B) -> ACK400 [1] + 188B list=0 & list=2 (cap=32)
        harness.ClearSent();
        byte[] c400Padded = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(c400Padded, 66);
        var r400 = await harness.DispatchAsync(400, c400Padded, seq: 64);
        Check.Equal("Client110ContainerCouponUsed", r400.Outcome);
        Check.Bytes([1], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 400).Body);
        var list2 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 2);
        Check.Equal((ushort)32, BinaryPrimitives.ReadUInt16LittleEndian(list2.Body.AsSpan(1, 2)));

        // C422 bag expansion coupon (2B padded to 16B, no ACK) -> 188B list=0 (expansion=16)
        harness.ClearSent();
        byte[] c422Padded = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(c422Padded, 67);
        var r422 = await harness.DispatchAsync(422, c422Padded, seq: 65);
        Check.Equal("Client110ContainerCouponUsed", r422.Outcome);
        Check.True(!harness.Sent.Any(p => p.Class == 1 && p.Opcode == 422), "C422 has no ACK");
        var list0Exp = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0);
        Check.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(list0Exp.Body.AsSpan(1, 2)));

        // C527 crystal contract selection (2B padded to 16B) -> 3B ACK 527 [1, origin=0, color=4]
        harness.ClearSent();
        byte[] c527Padded = new byte[16];
        c527Padded[0] = 0;
        c527Padded[1] = 4;
        var r527 = await harness.DispatchAsync(527, c527Padded, seq: 66);
        Check.Equal("Client110CrystalSelectionSelected", r527.Outcome);
        Check.Bytes([1, 0, 4], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 527).Body);

        // C972 gold expansion (14B padded to 16B) -> 6B ACK 972 + 1B N938 [1] + 188B N13
        harness.ClearSent();
        byte[] c972Padded = new byte[16];
        c972Padded[13] = 1;
        var r972 = await harness.DispatchAsync(972, c972Padded, seq: 67);
        Check.Equal("Client110GoldExpansionGoldExpanded", r972.Outcome);
        Check.Bytes(LocalGoldExpansionPackets.Accepted(1), harness.Sent.Single(p => p.Class == 1 && p.Opcode == 972).Body);
        Check.Bytes([1], harness.Sent.Single(p => p.Class == 0 && p.Opcode == 938).Body);

        // C393 magic seal unseal -> 188B gold wallet + 188B item N14, then ACK 393 [1]
        harness.ClearSent();
        byte[] c393 = new PacketWriter(4).U16(9).U16(65).Bytes();
        var r393 = await harness.DispatchAsync(393, c393, seq: 68);
        Check.Equal("Client110MagicSealMagicSealRemoved", r393.Outcome);
        var n14Seal = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        Check.Equal(3 + 2 * 188, n14Seal.Body.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n14Seal.Body.AsSpan(1, 2)));
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(n14Seal.Body.AsSpan(3, 2)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n14Seal.Body.AsSpan(5, 4)));
        Check.Equal(14_250_000u, BinaryPrimitives.ReadUInt32LittleEndian(n14Seal.Body.AsSpan(9, 4)));
        Check.Equal((ushort)9, BinaryPrimitives.ReadUInt16LittleEndian(n14Seal.Body.AsSpan(3 + 188, 2)));
        Check.Bytes([1], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 393).Body);

        // C217 in 110CN DNF.exe is PACKET_ERROR_REPORT (U8 class + U16 opcode), never repair -> silent observe, no reply
        harness.ClearSent();
        var r217 = await harness.DispatchAsync(217, [1, 0x27, 0], seq: 69);
        Check.Equal("Client110PacketErrorObserved", r217.Outcome);
        Check.Equal("class=1; opcode=39", r217.Detail);
        Check.Equal(0, harness.Sent.Count);
    }

    private static async Task BattlePassC1767Action2AndN1851_419B_N1852_25B()
    {
        var battlePass = Harness.MakeBattlePassDefinition();
        var premium = new LocalAccountPremium
        {
            BattlePass = new LocalBattlePassState(
                Season: SampleHash,
                Certificate: true,
                Deluxe: false,
                Level: 10,
                Experience: 120,
                Claims: MakeLegacyClaimsHex(freeMask: 0b0000_0111UL, paidMask: 0b0000_0001UL))
            {
                MissionState = Harness.MakeBattlePassMissionState(weeklyClaims: 1)
            }
        };

        await using var harness = await Harness.CreateAsync(premium: premium, battlePass: battlePass);

        // 1) C1767 action=2 (110CN 0x1d08380, 29B zero-padded to 32B for slot 3 BS=16)
        byte[] c1767Action2 = new byte[32];
        c1767Action2[13] = 2; // action = 2, [14..28] = 0
        var res1767 = await harness.DispatchAsync(Client110MallGiftPackets.BattlePassMissionOpcode, c1767Action2, seq: 70);
        Check.Equal("Client110BattlePassMissionClaimed", res1767.Outcome);
        Check.True(harness.LastCommand is LocalBattlePassMissionClaimAllCommand);

        var ack1767 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 1767);
        Check.Equal(17, ack1767.Body.Length);
        Check.Equal((byte)1, ack1767.Body[0]);
        Check.Equal((byte)2, ack1767.Body[1]);

        var n1850 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 1850);
        Check.Equal(21, n1850.Body.Length);
        Check.Equal((byte)1, n1850.Body[0]);
        Check.Equal(10, BinaryPrimitives.ReadInt32LittleEndian(n1850.Body.AsSpan(4, 4)));

        var n1851 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 1851);
        Check.Equal(419, n1851.Body.Length);
        // The first completed daily mission must already be claimed in the reply to action 2.
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n1851.Body.AsSpan(0, 2)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n1851.Body.AsSpan(4, 4)));
        Check.Equal((byte)1, n1851.Body[8]);
        Check.Equal((byte)1, n1851.Body[9]);
        // The repeat section starts at 0x100. Its last field is an Int32 count, not two flags.
        Check.Equal((ushort)101, BinaryPrimitives.ReadUInt16LittleEndian(n1851.Body.AsSpan(0x100, 2)));
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(n1851.Body.AsSpan(0x108, 4)));
        Check.Equal((byte)0, n1851.Body[0x1A2]); // weeklyBlocked=0 (1 < 3)

        var n1852 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 1852);
        Check.Equal(25, n1852.Body.Length);
        Check.Equal(0b0000_0111UL, BinaryPrimitives.ReadUInt64LittleEndian(n1852.Body.AsSpan(0, 8)));
        Check.Equal(0b0000_0001UL, BinaryPrimitives.ReadUInt64LittleEndian(n1852.Body.AsSpan(8, 8)));
        Check.Equal(0UL, BinaryPrimitives.ReadUInt64LittleEndian(n1852.Body.AsSpan(16, 8)));
        Check.Equal((byte)0, n1852.Body[24]);

        // 2) C1768 reward claim (19B padded to 32B) -> 188B N13 + ACK1768 [1] + updated 25B N1852 (paid level 2 claimed)
        harness.ClearSent();
        byte[] c1768Padded = new byte[32];
        c1768Padded[13] = 0; // single claim
        c1768Padded[14] = 1; // paid tier
        BinaryPrimitives.WriteInt32LittleEndian(c1768Padded.AsSpan(15, 4), 2); // level 2
        var res1768 = await harness.DispatchAsync(Client110MallGiftPackets.BattlePassRewardOpcode, c1768Padded, seq: 71);
        Check.Equal("Client110BattlePassClaimed", res1768.Outcome);
        Check.Bytes([1], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 1768).Body);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0));
        var n1852After = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 1852);
        Check.Equal(25, n1852After.Body.Length);
        Check.Equal(0b0000_0011UL, BinaryPrimitives.ReadUInt64LittleEndian(n1852After.Body.AsSpan(8, 8)));

        // 3) C1772 social query mode=2 (15B padded to 16B) -> 8B N1863 + ACK 1772 [1]
        harness.ClearSent();
        byte[] c1772Padded = new byte[16];
        c1772Padded[13] = 2;
        var res1772 = await harness.DispatchAsync(Client110MallGiftPackets.BattlePassSocialOpcode, c1772Padded, seq: 72);
        Check.Equal("Client110BattlePassSocialRead", res1772.Outcome);
        Check.True(harness.LastCommand is Client110AttendanceEventsCommand
            { Operation: Client110AttendanceOperation.BattlePassCommunity, Arg0: 2, Arg1: 0 });
        Check.Bytes(new byte[8], harness.Sent.Single(p => p.Class == 0 && p.Opcode == 1863).Body);
        Check.Bytes([1], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 1772).Body);
    }

    private static Task SpecialContainerPacketsN13List1_7_45_46ByteLayout()
    {
        // 1) N13 list=1 AvatarBag188: U8(1) + U16(exp=8) + U16(1) + Raw(188) + LenBytes(sockets) + LenBytes(colors) + U32(option)
        byte[] avatarCore = new byte[153];
        var avatarView = new LocalSpecialItemView(
            Slot: 2,
            TemplateId: 1100005u,
            QualitySeed: 12345u,
            Durability: 35,
            Core153: avatarCore,
            Avatar: new LocalAvatarWireDetail([0xAA, 0xBB, 0xCC], [0x11, 0x22], 0x12345678u));
        byte[] list1 = Client110MallGiftPackets.AvatarBag188([avatarView], expansion: 8);
        var r1 = new PacketReader(list1);
        Check.Equal((byte)1, r1.U8());
        Check.Equal((ushort)8, r1.U16());
        Check.Equal((ushort)1, r1.U16());
        var row188 = r1.Raw(188);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(row188.Slice(0, 2)));
        Check.Equal(1100005u, BinaryPrimitives.ReadUInt32LittleEndian(row188.Slice(2, 4)));
        Check.True(row188.Slice(153, 35).IndexOfAnyExcept((byte)0) < 0, "Avatar 188B extension bytes must be zero");
        // Strictly preserve LenBytes(sockets) + LenBytes(colors) + U32(option) tail order
        Check.Bytes([0xAA, 0xBB, 0xCC], r1.Block(30).ToArray());
        Check.Bytes([0x11, 0x22], r1.Block(4).ToArray());
        Check.Equal(0x12345678u, r1.U32());
        r1.End();

        // 2) N13 list=7 PetBag188: 1 pet + 1 supply = 3 + 2 * 188 = 379B
        var petView = LocalSpecialAssetsModule.ItemView(Harness.MakePet(slot: 3, templateId: 6000002u, serial: 9001u, satiety: 90));
        var supplyView = new LocalBagItemView(Slot: 216, TemplateId: 6000900u, CountOrQuality: 10u, Durability: 0, Raw119: new byte[119], Equipment: false);
        byte[] list7 = Client110MallGiftPackets.PetBag188([petView], [supplyView]);
        Check.Equal(3 + 2 * 188, list7.Length);
        Check.Equal((byte)7, list7[0]);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(list7.AsSpan(1, 2)));
        Check.Equal(6000002u, BinaryPrimitives.ReadUInt32LittleEndian(list7.AsSpan(3 + 2, 4)));
        Check.Equal(6000900u, BinaryPrimitives.ReadUInt32LittleEndian(list7.AsSpan(3 + 188 + 2, 4)));

        // 3) N13 list=45 PublicCargo188: 1 stackable = 3 + 188 = 191B
        var commonView = new LocalBagItemView(Slot: 0, TemplateId: FateRewardTemplateId, CountOrQuality: 99u, Durability: 0, Raw119: new byte[119], Equipment: false);
        byte[] list45 = Client110MallGiftPackets.PublicCargo188([commonView]);
        Check.Equal(3 + 188, list45.Length);
        Check.Equal((byte)45, list45[0]);
        Check.Equal(FateRewardTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(list45.AsSpan(3 + 2, 4)));

        // 4) N13 list=46 RuneBag188: 1 talisman = 3 + 188 = 191B
        var runeView = LocalSpecialAssetsModule.ItemView(Harness.MakeRune(slot: 5, templateId: 7000002u));
        byte[] list46 = Client110MallGiftPackets.RuneBag188([runeView]);
        Check.Equal(3 + 188, list46.Length);
        Check.Equal((byte)46, list46[0]);
        Check.Equal(7000002u, BinaryPrimitives.ReadUInt32LittleEndian(list46.AsSpan(3 + 2, 4)));

        // 5) N843 (13B) + N1026 (4B) + N1037 (4B) + ACK707 6-table (with 110CN 3rd dimension group 4/5)
        byte[] n843 = Client110MallGiftPackets.CeraBonusNoticeN843(123456u, 3u, bonusType: 2u);
        Check.Equal(13, n843.Length);
        Check.Equal((byte)1, n843[0]);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n843.AsSpan(1, 4)));
        Check.Equal(123456u, BinaryPrimitives.ReadUInt32LittleEndian(n843.AsSpan(5, 4)));
        Check.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(n843.AsSpan(9, 4)));

        Check.Equal(4, Client110MallGiftPackets.BuyCountNoticeN1026(7u).Length);
        Check.Equal(4, Client110MallGiftPackets.BuyCountExtraNoticeN1037(9u).Length);

        byte[] ack707Dim3 = Client110MallGiftPackets.ShopPurchaseCount6Tables([
            new Client110ShopPurchaseCountRow(4, 88888u, 1),
            new Client110ShopPurchaseCountRow(5, 99999u, 3)
        ]);
        Check.Equal(25 + 2 * 8, ack707Dim3.Length);

        // 6) TryGiftBoxUseLength boundary cases (N=1 14B->16B padded, N=2 18B->24B padded)
        byte[] n1Padded = new byte[16];
        new PacketWriter(14).U16(65).U32(1).U8(0).U8(0).U32(1001u).U8(0).U8(0).Bytes().CopyTo(n1Padded, 0);
        Check.Equal(14, Client110MallGiftPackets.TryGiftBoxUseLength(n1Padded, 8));

        byte[] n2Padded = new byte[24];
        new PacketWriter(18).U16(65).U32(1).U8(0).U8(0).U32(1001u).U32(1002u).U8(0).U8(0).Bytes().CopyTo(n2Padded, 0);
        Check.Equal(18, Client110MallGiftPackets.TryGiftBoxUseLength(n2Padded, 8));

        return Task.CompletedTask;
    }

    private static string MakeLegacyClaimsHex(ulong freeMask, ulong paidMask)
    {
        byte[] bytes = new byte[28];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0, 8), freeMask);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(14, 8), paidMask);
        return Convert.ToHexString(bytes);
    }

    private sealed class SyntheticCommerceCatalog : ILocalCommerceCatalog
    {
        private readonly ImmutableHashSet<uint> _accountCodes = ImmutableHashSet.Create(AccountCodeId);
        private readonly ImmutableDictionary<uint, uint> _limits = ImmutableDictionary<uint, uint>.Empty.Add(310u, 1u);
        private readonly LocalCashOffer _festivalOffer;

        public SyntheticCommerceCatalog()
        {
            var festivalRule = new LocalFestivalPurchaseBonusDefinition(
                FestivalCampaign,
                [new LocalFestivalPurchaseBonusThreshold(1u, [new LocalCashBonus(FestivalBonusItemId, 1u)])]);
            _festivalOffer = new LocalCashOffer(FestivalCommodity, FestivalTemplateId, 1u, 39900u)
            {
                FestivalBonus = festivalRule
            };
        }

        public IReadOnlySet<uint> AccountPurchaseCodes => _accountCodes;
        public IReadOnlyDictionary<uint, uint> CashPurchaseLimits => _limits;
        public uint PurchaseMileage(uint commodity, uint cera) => cera / 100u;
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity)
            => commodity == FestivalCommodity ? _festivalOffer : new LocalCashOffer(commodity, commodity, 1u, 1000u);
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template)
            => new(template, 100u, false);
        public uint SalePrice(uint template) => 100u;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null)
            => ImmutableDictionary<uint, uint>.Empty;
        public void RequireNpc(LocalCharacter character, uint npc) { }
    }

    private sealed class SyntheticFateRewardBoxCatalog(LocalFateBoxRule rule) : ILocalFateRewardBoxCatalog
    {
        public LocalFateRewardBoxDefinition? Definition { get; } = new(
            ImmutableDictionary<uint, LocalFateBoxRule>.Empty.Add(rule.Source.TemplateId, rule),
            SampleHash,
            ArchivedEventReactivated: true);
    }

    private static async Task ItemUsageEntry()
    {
        await using var harness = await Harness.CreateAsync();
        var context = harness.CreateContext();
        var session = context.Session;
        var account = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var assets = session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var first = account.Selected!;
        var second = first with { Id = 102, StorageSlot = 1 };
        long monday = DateTimeOffset.Parse("2026-11-23T06:00:00+08:00").ToUnixTimeSeconds();
        first = first with
        {
            Gameplay = first.Gameplay with
            {
                FatigueItemUses = first.Gameplay.FatigueItemUses.Add(1, new(20261123, 3)),
                GiftBoxUses = first.Gameplay.GiftBoxUses.Add(2, new(monday, monday, 0, 1, 5, 0))
            }
        };
        var saved = account with { Selected = first, Characters = [first, second] };
        await session.SubmitAsync(new SeedCommand(saved, assets));
        await harness.DispatchAsync(120, [], seq: 10);
        var notices = harness.Sent.Where(p => p.Class == 0 && p.Opcode == 528).ToArray();
        Check.Equal(2, notices.Length);
        Check.Bytes([0, 0, 0], notices[0].Body);
        Check.Bytes([1, 1, 0, 0, 0, 3, 1, 2, 0, 0, 0, 1, 1, 2, 0, 0, 0, 5], notices[1].Body);

        harness.ClearSent();
        await Client110ItemUsage.SendAsync(context, 0, saved, FixedNow.AddDays(1), reset: true, default);
        Check.Equal(2, harness.Sent.Count);
        Check.Bytes([0, 0, 0], harness.Sent[0].Body);
        Check.Bytes([0, 1, 2, 0, 0, 0, 1, 1, 2, 0, 0, 0, 5], harness.Sent[1].Body);

        harness.ClearSent();
        await session.SubmitAsync(new SeedCommand(saved with { Selected = second }, assets with { CharacterId = second.Id }));
        await harness.DispatchAsync(143, [], seq: 11);
        Check.Bytes([0, 0, 0], harness.Sent.Single(p => p.Class == 0 && p.Opcode == 528).Body);
        harness.ClearSent();
        await Client110ItemUsage.SendAsync(context, 0, saved, FixedNow, reset: true, default);
        await Client110ItemUsage.SendAsync(context, 0, saved with { Selected = second, Epoch = 2 }, FixedNow, true, default);
        await Client110ItemUsage.SendAsync(harness.CreateContext(false), 0, saved with { Selected = second }, FixedNow, true, default);
        Check.Equal(0, harness.Sent.Count);
    }

    private sealed class GiftOwner : ICommandExecutor
    {
        public LocalCommerceExecutor Commerce { get; set; } = null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.Account, seed.Assets)))
                : Commerce.ExecuteAsync(command, context, token);
    }

    private static async Task CommonGiftProjection(string pvf, string profile, bool mysql)
    {
        bool previous = LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
            var catalog = new LocalCommerceCatalog(provider);
            var items = new LocalPvfItemTemplates(provider);
            (uint Box, uint Reward, uint Count, byte Location)[] sources =
                [(490714231, 490714282, 2, 45), (490713666, 490713644, 200, 45), (490713543, 490713643, 5, 45)];
            // Account materials in slots 24..63 require MySQL format 15. Legacy SQLite only stores Fate in list 44.
            if (mysql)
                sources = [.. sources, (10341839, 10341836, 1, 44), (10341837, 10341836, 1, 44)];
            catalog.PrepareGiftBoxes(sources.Select(x => x.Box), items);
            var owner = new GiftOwner();
            await using var session = new GameSession(16, owner);
            await using var fixture = mysql ? await QuestCinematicTests.Fixture.CreateMySql(session.Id)
                : await QuestCinematicTests.Fixture.Create("110-common-gifts", session.Id);
            owner.Commerce = new LocalCommerceExecutor(fixture.AssetsStore, catalog, items, new FoundationExecutor());
            var grants = sources.Select(x => LocalGiftBoxRules.Grant(catalog.FindGiftBox(x.Box)!.Template, x.Location == 44 ? 3u : 2u, DateTimeOffset.UtcNow));
            var seeded = LocalAssetMutations.PlanChange(fixture.Account, fixture.Assets, [], grants.ToImmutableArray(), new());
            using (var write = await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account, fixture.Assets,
                       fixture.Account.Selected!, seeded, default))
            {
                write.Commit();
                await session.SubmitAsync(new SeedCommand(write.ProposedAccount, write.ProposedAssets));
            }
            var sent = new List<WirePacket>();
            var context = new RouteContext(session, (bytes, _) =>
            {
                sent.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
            var handler = Client110MallGiftModule.Routes([], catalog).Single(x => x.Key.Opcode == 160).Value;
            ushort sequence = 10;
            foreach (var source in sources)
            for (uint attempt = 1; attempt <= 2; attempt++)
            {
                var before = session.Snapshot.Get<LocalAssetsSnapshot>()!;
                var box = before.Items.Single(row => row.Template.TemplateId == source.Box);
                var priorCount = before.Items.SingleOrDefault(row => row.Template.TemplateId == source.Reward)?.Count ?? 0;
                uint quantity = source.Location == 44 ? attempt : 1u;
                var body = quantity == 1
                    ? new PacketWriter(6).U16(box.Slot).U32(1).Bytes()
                    : new PacketWriter(8).U16(box.Slot).U32(quantity).U8(0).U8(0).Bytes();
                var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 160, sequence++, false, body, body);
                foreach (bool replay in new[] { false, true })
                {
                    sent.Clear();
                    var result = await handler.HandleAsync(packet, context, default);
                    Check.True(result.Outcome == (replay ? "Client110GiftBoxReplayed" : "Client110GiftBoxPackageOpened"),
                        $"C160 box {source.Box} x{quantity}, replay={replay}: {result.Outcome} {result.Detail}");
                    var after = session.Snapshot.Get<LocalAssetsSnapshot>()!;
                    var rows = after.Items.Where(x => x.Location == source.Location).OrderBy(x => x.Slot).ToArray();
                    Check.Equal(priorCount + quantity * source.Count, rows.Single(x => x.Template.TemplateId == source.Reward).Count);
                    Check.Equal((long)box.Count - quantity, after.Items.Where(x => x.Template.TemplateId == source.Box).Sum(row => (long)row.Count));
                    Check.True(!after.Items.Any(x => x.Location == 0 && x.Template.TemplateId == source.Reward));
                    var ack = sent.FindIndex(p => p.Class == 1 && p.Opcode == 160);
                    var common = sent.Where(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] is 44 or 45).ToArray();
                    Check.True(common.Length == 1, $"C160 box {source.Box} committed {source.Reward} but sent {common.Length} account inventory notices");
                    Check.True(ack >= 0 && sent.IndexOf(common[0]) > ack);
                    Check.Equal(source.Location, common[0].Body[0]);
                    if (source.Location == 44)
                    {
                        Check.Equal(3 + 188, common[0].Body.Length);
                        Check.Equal(source.Reward, BinaryPrimitives.ReadUInt32LittleEndian(common[0].Body.AsSpan(5)));
                        Check.Equal(priorCount + quantity * source.Count, BinaryPrimitives.ReadUInt32LittleEndian(common[0].Body.AsSpan(9)));
                    }
                    else
                        Check.Bytes(Client110MallGiftPackets.PublicCargo188(rows.Select(LocalAssetsModule.ItemView).ToArray()), common[0].Body);
                    var outcome = session.Snapshot.Get<LocalCommerceReplay>()!.Result;
                    Check.Equal(quantity * source.Count, outcome.Grants.Single(g => g.Location == source.Location && g.TemplateId == source.Reward).Granted);
                }
            }
            if (mysql)
            {
                var persisted = await fixture.AssetsStore.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!, default);
                Check.Equal(6u, persisted.Items.Single(row => row.Location == 44 && row.Template.TemplateId == 10341836).Count);
                Check.True(!persisted.Items.Any(row => row.Template.TemplateId is 10341839 or 10341837));
            }
        }
        finally { LocalFixedExpirationPolicy.DisableFixedExpirations = previous; }
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly GameSession _session;
        private readonly RouteRegistry _routes;
        private readonly SyntheticExecutor _executor;

        public List<WirePacket> Sent { get; } = [];
        public int InnerEntryCalls { get; private set; }
        public int InnerC63Calls { get; private set; }
        public SessionCommand? LastCommand => _executor.LastCommand;

        private Harness(GameSession session, RouteRegistry routes, SyntheticExecutor executor)
        {
            _session = session;
            _routes = routes;
            _executor = executor;
        }

        public static async Task<Harness> CreateAsync(
            long gold = 10000,
            long cera = 0,
            LocalMileageWallet? mileage = null,
            LocalAccountPremium? premium = null,
            byte crystalSelection = byte.MaxValue,
            byte goldExpansion = 0,
            ushort personalCargoCapacity = 152,
            ushort accountCargoCapacity = 0,
            ushort bagExpansion = 24,
            IReadOnlyList<LocalItemAsset>? initialItems = null,
            IReadOnlyList<LocalSpecialAsset>? specialItems = null,
            ImmutableDictionary<uint, LocalCashPurchaseCount>? cashPurchases = null,
            ImmutableDictionary<uint, LocalCashPurchaseCount>? charNpcPurchases = null,
            ILocalCommerceCatalog? commerce = null,
            LocalBattlePassDefinition? battlePass = null,
            ILocalFateRewardBoxCatalog? fateRewards = null,
            Func<LocalAssetsSnapshot, LocalAssetsSnapshot>? initialSnapshot = null)
        {
            var executor = new SyntheticExecutor(battlePass);
            var session = new GameSession(16, executor);
            Harness? holder = null;

            KeyValuePair<RouteKey, IFrameHandler>[] entryRoutes =
            [
                new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 120),
                    new DelegateHandler((_, _, _) =>
                    {
                        holder!.InnerEntryCalls++;
                        return ValueTask.FromResult(new RouteResult("LocalEntryTownReady"));
                    })),
                new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 143),
                    new DelegateHandler((_, _, _) =>
                    {
                        holder!.InnerEntryCalls++;
                        return ValueTask.FromResult(new RouteResult("LocalEntryTownReady"));
                    })),
                new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 63),
                    new DelegateHandler(async (p, ctx, ct) =>
                    {
                        holder!.InnerC63Calls++;
                        await ctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, 63, p.Sequence, [1]), ct);
                        return new RouteResult("LocalEntryAccountInfo");
                    })),
                // Simulate upstream static C707 from Client110BridgeModule to verify override without duplicate conflict
                new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 707),
                    new DelegateHandler((_, _, _) => throw new InvalidOperationException("Static C707 must be overridden"))),
                // Simulate upstream C160 from Client110QuestsCommerceModule to verify override without duplicate conflict
                new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 160),
                    new DelegateHandler((_, _, _) => throw new InvalidOperationException("Legacy C160 must be overridden")))
            ];

            var routes = new RouteRegistry(Client110MallGiftModule.Routes(
                entryRoutes,
                commerce: commerce,
                battlePass: battlePass is null ? null : () => battlePass,
                fate: null,
                fateRewards: fateRewards,
                clock: () => FixedNow));
            holder = new Harness(session, routes, executor);

            var stats = new LocalCharacterStats(new Dictionary<string, long>
            {
                ["hp_max"] = 1000, ["mp_max"] = 800, ["strength"] = 50, ["vitality"] = 40,
                ["intelligence"] = 35, ["spirit"] = 30, ["fire_resistance"] = 0, ["water_resistance"] = 0,
                ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 50000,
                ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
                ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
                ["jump_power"] = 100, ["weight"] = 1000
            }.ToImmutableDictionary());

            var progression = new LocalProgressionState(0, 50, 0, 0, 156, 156, 20261123, 1000, 800);
            var specialState = new LocalSpecialAssetsState(specialItems is null ? [] : specialItems.ToImmutableArray());
            var profile = new LocalGameplayProfile(
                Skills: [new LocalLearnedSkill(1, 1, 0)],
                Progression: progression,
                Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
                Initialized: true)
            {
                SpecialAssets = specialState,
                CrystalContractSelection = crystalSelection,
                GoldExpansion = goldExpansion,
                NpcPurchases = charNpcPurchases ?? ImmutableDictionary<uint, LocalCashPurchaseCount>.Empty
            };

            var character = new LocalCharacter(
                Id: 101, StorageSlot: 0, Name: "MallHero110", Job: 0, Level: 100, Created: 1700000000,
                Revision: 1, Stats: stats, Town: 38, Area: 1, X: 300, Y: 200, Direction: 0, State: 0,
                StoredResourceHash: SampleHash)
            {
                Gameplay = profile
            };

            var resolvedPremium = premium ?? LocalAccountPremium.Empty;
            var resolvedMileage = mileage ?? LocalMileageWallet.Empty;

            var account = new LocalAccountSnapshot(
                LocalAccountSnapshot.LocalAccount,
                session.Id,
                Epoch: 1,
                LocalEntryPhase.TownReady,
                [character],
                character,
                Cera: cera)
            {
                Premium = resolvedPremium,
                Mileage = resolvedMileage
            };

            var assets = new LocalAssetsSnapshot(session.Id, Epoch: 1, character.Id, Revision: 1, Weapons: [])
            {
                Items = initialItems is null ? [] : initialItems.ToImmutableArray(),
                Gold = gold,
                Coin = 10,
                Cera = cera,
                Mileage = resolvedMileage,
                Premium = resolvedPremium,
                PersonalCargoCapacity = personalCargoCapacity,
                AccountCargoCapacity = accountCargoCapacity,
                BagExpansion = bagExpansion,
                CashPurchases = cashPurchases ?? ImmutableDictionary<uint, LocalCashPurchaseCount>.Empty
            };

            await session.SubmitAsync(new SeedCommand(account, initialSnapshot?.Invoke(assets) ?? assets));
            return holder;
        }

        public static LocalItemTemplate MakeStackableTemplate(uint templateId)
            => new(templateId, LocalItemKind.Stackable, 65, 120, 0, 1000, 0, 1, ushort.MaxValue, SampleHash);

        public static LocalItemTemplate MakeCommonTemplate(uint templateId)
            => new(templateId, LocalItemKind.Stackable, 0, 49, 0, 10000, 0, 1, ushort.MaxValue, SampleHash)
            {
                AccountCommonInventory = true
            };

        public static LocalItemAsset MakeStackable(ushort slot, uint templateId, uint count, byte location = 0)
        {
            byte[] raw = new byte[119];
            BinaryPrimitives.WriteUInt16LittleEndian(raw, slot);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), templateId);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), count);
            return new LocalItemAsset(Guid.NewGuid(), MakeStackableTemplate(templateId), count, location, slot,
                new LocalItemAttributes(0, 0), raw.ToImmutableArray(), []);
        }

        public static LocalItemAsset MakeCommonItem(ushort slot, uint templateId, uint count)
        {
            byte[] raw = new byte[119];
            BinaryPrimitives.WriteUInt16LittleEndian(raw, slot);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), templateId);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), count);
            return new LocalItemAsset(Guid.NewGuid(), MakeCommonTemplate(templateId), count, 45, slot,
                new LocalItemAttributes(0, 0), raw.ToImmutableArray(), []);
        }

        public static LocalItemAsset MakeEquipment(ushort slot, uint templateId)
        {
            var template = new LocalItemTemplate(templateId, LocalItemKind.Equipment, 9, 64, 13, 1, 35, 1, ushort.MaxValue, SampleHash);
            byte[] raw = new byte[119];
            BinaryPrimitives.WriteUInt16LittleEndian(raw, slot);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), templateId);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), 12345u);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), 35);
            return new LocalItemAsset(Guid.NewGuid(), template, 1, 0, slot,
                new LocalItemAttributes(QualitySeed: 12345u, Durability: 35), raw.ToImmutableArray(), []);
        }

        public static LocalSpecialAsset MakeAvatar(ushort slot, uint templateId, byte[] sockets, byte[] colors, uint option)
        {
            var template = new LocalSpecialTemplate(templateId, LocalSpecialItemKind.Avatar, 0, 35, 1, ushort.MaxValue, SampleHash);
            byte[] core = new byte[153];
            BinaryPrimitives.WriteUInt16LittleEndian(core, slot);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2), templateId);
            return new LocalSpecialAsset(Guid.NewGuid(), template, 1, slot,
                new LocalItemAttributes(QualitySeed: 12345u, Durability: 35), core.ToImmutableArray(),
                Avatar: new LocalAvatarDetail(Guid.NewGuid(), sockets.ToImmutableArray(), colors.ToImmutableArray(), option));
        }

        public static LocalSpecialAsset MakePet(ushort slot, uint templateId, uint serial, byte satiety)
        {
            var template = new LocalSpecialTemplate(templateId, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, SampleHash);
            byte[] core = new byte[153];
            BinaryPrimitives.WriteUInt16LittleEndian(core, slot);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2), templateId);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6), serial);
            return new LocalSpecialAsset(Guid.NewGuid(), template, 7, slot,
                new LocalItemAttributes(QualitySeed: 0, Durability: 0), core.ToImmutableArray(),
                Pet: new LocalPetDetail(Guid.NewGuid(), serial, "Pet110", 50, 1000u, satiety, 0, 0, 0, 0, 0));
        }

        public static LocalSpecialAsset MakeRune(ushort slot, uint templateId)
        {
            var template = new LocalSpecialTemplate(templateId, LocalSpecialItemKind.RuneTotem, 34, 0, 1, ushort.MaxValue, SampleHash)
            {
                Rune = new LocalRuneTemplate(0, 1, 3, 1, 100u)
            };
            byte[] core = new byte[153];
            BinaryPrimitives.WriteUInt16LittleEndian(core, slot);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2), templateId);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6), 54321u);
            core[114] = 1; core[115] = 2; core[116] = 3; // valid rune socket camps (1..5)
            return new LocalSpecialAsset(Guid.NewGuid(), template, 46, slot,
                new LocalItemAttributes(QualitySeed: 54321u, Durability: 0), core.ToImmutableArray())
            {
                Rune = new LocalRuneDetail(Guid.NewGuid()) { First = 1, Second = 2, Third = 3 }
            };
        }

        public static LocalBattlePassMissionState MakeBattlePassMissionState(int weeklyClaims)
        {
            var daily = Enumerable.Range(2, 6)
                .Select(id => new LocalBattlePassMissionProgress(id, id == 2 ? 1 : 0, Claimed: false))
                .ToImmutableArray();
            var weekly = Enumerable.Range(101, 6)
                .Select((id, idx) => new LocalBattlePassMissionProgress(id, idx < weeklyClaims ? 3 : 0, Claimed: idx < weeklyClaims))
                .ToImmutableArray();
            var season = Enumerable.Range(201, 30)
                .Select(id => new LocalBattlePassMissionProgress(id, id == 201 ? 5 : 0, Claimed: false))
                .ToImmutableArray();
            return new LocalBattlePassMissionState
            {
                DailyPeriod = LocalBattlePassMissionRules.DailyPeriod(FixedNow),
                WeeklyPeriod = LocalBattlePassMissionRules.WeeklyPeriod(FixedNow),
                Daily = daily,
                Weekly = weekly,
                Season = season,
                DailyClaims = 0,
                WeeklyClaims = weeklyClaims,
                SeasonDailyClaims = 0,
                SeasonWeeklyClaims = weeklyClaims
            };
        }

        public static LocalBattlePassDefinition MakeBattlePassDefinition()
        {
            var exp = Enumerable.Repeat(1000, 100).ToImmutableArray();
            var missionsBuilder = ImmutableDictionary.CreateBuilder<int, LocalBattlePassMissionDefinition>();
            for (int id = 2; id < 8; id++)
                missionsBuilder.Add(id, new LocalBattlePassMissionDefinition(id, 1, 200, 11, $"Daily{id}", -1));
            for (int id = 101; id < 107; id++)
                missionsBuilder.Add(id, new LocalBattlePassMissionDefinition(id, 3, 500, 1, $"Weekly{id}", -1));
            for (int id = 201; id < 231; id++)
                missionsBuilder.Add(id, new LocalBattlePassMissionDefinition(id, 10, 1000, 2, $"Season{id}", -1));
            return new LocalBattlePassDefinition(SampleHash, 490800001u, 490800002u, 880100u,
                ImmutableDictionary<int, ImmutableArray<LocalBattlePassReward>>.Empty, exp)
            {
                Schedule = LocalBattlePassSchedule.Permanent,
                Missions = missionsBuilder.ToImmutable(),
                DailyMissionRows = [Enumerable.Range(2, 6).ToImmutableArray()],
                WeeklyMissionRows = [Enumerable.Range(101, 6).ToImmutableArray()],
                SeasonMissionIds = Enumerable.Range(201, 30).ToImmutableArray(),
                WeeklyMissionRewardLimit = 3
            };
        }

        public RouteContext CreateContext(bool client110Bridge = true)
            => new(
                _session,
                (raw, _) =>
                {
                    Sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = client110Bridge
            };

        public async Task<RouteResult> DispatchAsync(ushort opcode, byte[] body, ushort seq, bool client110Bridge = true)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            Check.True(_routes.TryGet(key, out var handler), $"Route 1/{opcode} must be registered");
            var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, body);
            return await handler.HandleAsync(packet, CreateContext(client110Bridge), CancellationToken.None);
        }

        public void ClearSent() => Sent.Clear();
        public ValueTask DisposeAsync() => _session.DisposeAsync();
    }

    private sealed class DelegateHandler(Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> run) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken cancellationToken)
            => run(packet, context, cancellationToken);
    }

    private sealed record SeedCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : SessionCommand;

    private sealed record SeedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets];
    }

    private sealed class SyntheticExecutor(LocalBattlePassDefinition? battlePass) : ICommandExecutor
    {
        public SessionCommand? LastCommand { get; private set; }

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken cancellationToken)
        {
            if (command is SeedCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.Account, seed.Assets)));

            LastCommand = command;
            var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
            var character = account.Selected!;

            switch (command)
            {
                case LocalAssetsReadCommand:
                    return ValueTask.FromResult(new CommandEffect("Read",
                        new LocalAssetsOutcome(LocalAssetsStatus.Projected, account, assets, Apply: true)));

                case LocalCashBuyCommand cash:
                {
                    var purchasedItem = Harness.MakeStackable(slot: 80, templateId: FestivalTemplateId, count: 1u);
                    var bonusItem = Harness.MakeStackable(slot: 81, templateId: FestivalBonusItemId, count: 1u);
                    uint festKey = LocalFestivalPurchaseBonusRules.Counter(FestivalCampaign);
                    uint prevFest = assets.CashPurchases.GetValueOrDefault(festKey)?.Count ?? 0;
                    var nextPurchases = assets.CashPurchases
                        .SetItem(festKey, new LocalCashPurchaseCount(1, prevFest + 1))
                        .SetItem(AccountCodeId, new LocalCashPurchaseCount(1, 1));
                    var nextMileage = assets.Mileage with
                    {
                        Balance = assets.Mileage.Balance + 399,
                        ByCashshop = assets.Mileage.ByCashshop + 399
                    };
                    var nextAssets = assets with
                    {
                        Cera = assets.Cera - 39900,
                        Mileage = nextMileage,
                        CashPurchases = nextPurchases,
                        Items = assets.Items.Add(purchasedItem).Add(bonusItem)
                    };
                    var (nextAcc, committed) = Advance(account with { Cera = nextAssets.Cera, Mileage = nextMileage }, nextAssets, character);
                    ImmutableArray<LocalAssetGrantResult> grants =
                    [
                        new LocalAssetGrantResult(purchasedItem.InstanceId, purchasedItem.Template.TemplateId, 0, purchasedItem.Slot, 1u),
                        new LocalAssetGrantResult(bonusItem.InstanceId, bonusItem.Template.TemplateId, 0, bonusItem.Slot, 1u)
                    ];
                    return ValueTask.FromResult(new CommandEffect("CashBuy",
                        new LocalCommerceOutcome(LocalCommerceStatus.CashBought, nextAcc, committed, Grants: grants, Apply: true)));
                }

                case LocalFateExchangeQueryCommand:
                    return ValueTask.FromResult(new CommandEffect("FateExchangeQuery",
                        new LocalFateExchangeQueryOutcome(LocalFateExchangeQueryStatus.Projected, account, []) { Assets = assets }));

                case LocalCashPackageOpenCommand open:
                {
                    var grantedAvatar = Harness.MakeAvatar(slot: 1, templateId: 1100001u, sockets: [1, 2], colors: [3], option: 0u);
                    var grantedPet = Harness.MakePet(slot: 1, templateId: 6000001u, serial: 5001u, satiety: 100);
                    var nextSpecial = character.Gameplay.SpecialAssets with
                    {
                        Items = character.Gameplay.SpecialAssets.Items.Add(grantedAvatar).Add(grantedPet)
                    };
                    var used = character.Gameplay.GiftBoxUses.SetItem(1000800u,
                        new LocalGiftBoxUseState(DateTimeOffset.Parse("2026-11-23T06:00:00+08:00").ToUnixTimeSeconds(), 0, 1, 0, 2, 0));
                    var nextChar = character with { Gameplay = character.Gameplay with { SpecialAssets = nextSpecial, GiftBoxUses = used } };
                    var remainingItems = assets.Items.RemoveAll(r => r.Location == 0 && r.Slot == open.Slot);
                    var (nextAcc, committed) = Advance(account, assets with { Items = remainingItems }, nextChar);
                    var attachMap = ImmutableDictionary<uint, byte>.Empty
                        .Add(grantedAvatar.Template.TemplateId, 1)
                        .Add(grantedPet.Template.TemplateId, 1);
                    return ValueTask.FromResult(new CommandEffect("GiftBox",
                        new LocalCommerceOutcome(LocalCommerceStatus.PackageOpened, nextAcc, committed, Apply: true)
                        {
                            OpenedBoxTemplate = 1000800u,
                            GiftRewardAttachTypes = attachMap,
                            GiftSpecialGrants = [grantedAvatar, grantedPet]
                        }));
                }

                case LocalFateBoxCommand fateBox:
                {
                    var reward = Harness.MakeCommonItem(slot: 0, templateId: FateRewardTemplateId, count: fateBox.Count * 5u);
                    var nextItems = assets.Items.RemoveAll(r => r.Location == 0 && r.Slot == fateBox.Slot).Add(reward);
                    var (nextAcc, committed) = Advance(account, assets with { Items = nextItems }, character);
                    return ValueTask.FromResult(new CommandEffect("FateBox",
                        new LocalFateBoxOutcome(LocalFateBoxStatus.Opened, nextAcc, committed,
                            SourceTemplate: FateBoxTemplateId, SourceSlot: fateBox.Slot, Consumed: fateBox.Count,
                            RewardTemplate: FateRewardTemplateId, RewardCount: fateBox.Count * 5u, Apply: true)
                        {
                            RewardCommonInventory = true,
                            RewardAttachType = 5
                        }));
                }

                case LocalLotteryOpenCommand lottery:
                {
                    if (lottery.SourceSlot == 66)
                    {
                        var grantedRune = Harness.MakeRune(slot: 2, templateId: 7000009u);
                        var nextSpecial = character.Gameplay.SpecialAssets with
                        {
                            Items = character.Gameplay.SpecialAssets.Items.Add(grantedRune)
                        };
                        var nextChar = character with { Gameplay = character.Gameplay with { SpecialAssets = nextSpecial } };
                        var (nextAcc, committed) = Advance(account, assets, nextChar);
                        return ValueTask.FromResult(new CommandEffect("RuneGift",
                            new LocalCommerceOutcome(LocalCommerceStatus.PackageOpened, nextAcc, committed, Apply: true)
                            {
                                GiftSpecialGrants = [grantedRune]
                            }));
                    }
                    var rewardEq = Harness.MakeEquipment(slot: 10, templateId: 1002001u);
                    var (nextAcc2, committed2) = Advance(account, assets with { Items = assets.Items.Add(rewardEq) }, character);
                    return ValueTask.FromResult(new CommandEffect("Lottery",
                        new LocalLotteryOutcome(LocalLotteryStatus.Opened, nextAcc2, committed2, Reward: rewardEq)));
                }

                case LocalRandomBoxOpenCommand randomBox:
                {
                    if (randomBox.Count > 10)
                        return ValueTask.FromResult(new CommandEffect("RandomBox",
                            new LocalRandomBoxOutcome(LocalRandomBoxStatus.Rejected, account, assets,
                                Reason: "Equipment crafting requires a living ready town character")));
                    var rewards = ImmutableArray.CreateBuilder<LocalItemAsset>(randomBox.Count);
                    var nextItems = assets.Items;
                    for (int i = 0; i < randomBox.Count; i++)
                    {
                        var r = Harness.MakeStackable((ushort)(90 + i), (uint)(8000001 + i), 1u);
                        rewards.Add(r);
                        nextItems = nextItems.Add(r);
                    }
                    var (nextAcc, committed) = Advance(account, assets with { Items = nextItems }, character);
                    return ValueTask.FromResult(new CommandEffect("RandomBox",
                        new LocalRandomBoxOutcome(LocalRandomBoxStatus.Opened, nextAcc, committed, Rewards: rewards.ToImmutable())));
                }

                case LocalAccountCargoUpgradeCommand cargoUp:
                {
                    ushort nextCap = cargoUp.Open ? (ushort)8 : (ushort)(assets.AccountCargoCapacity + 8);
                    var (nextAcc, committed) = Advance(account, assets with { AccountCargoCapacity = nextCap }, character);
                    return ValueTask.FromResult(new CommandEffect("AccountCargoUpgrade",
                        new LocalCommerceOutcome(LocalCommerceStatus.AccountCargoUpgraded, nextAcc, committed, Apply: true)));
                }

                case LocalAccountCargoGoldCommand cargoGold:
                {
                    long delta = cargoGold.Deposit ? cargoGold.Amount : -(long)cargoGold.Amount;
                    var nextAssets = assets with
                    {
                        Gold = assets.Gold - delta,
                        AccountCargoGold = assets.AccountCargoGold + delta
                    };
                    var (nextAcc, committed) = Advance(account with { AccountCargoGold = nextAssets.AccountCargoGold }, nextAssets, character);
                    return ValueTask.FromResult(new CommandEffect("AccountCargoGold",
                        new LocalCommerceOutcome(LocalCommerceStatus.AccountCargoGoldTransferred, nextAcc, committed, Apply: true)));
                }

                case LocalContainerCouponCommand coupon:
                {
                    var nextAssets = coupon.Cargo
                        ? assets with { PersonalCargoCapacity = (ushort)(assets.PersonalCargoCapacity + 16) }
                        : assets with { BagExpansion = (ushort)(assets.BagExpansion + 8) };
                    var (nextAcc, committed) = Advance(account, nextAssets, character);
                    return ValueTask.FromResult(new CommandEffect("ContainerCoupon",
                        new LocalContainerCouponOutcome(LocalContainerCouponStatus.Used, nextAcc, committed, Apply: true)));
                }

                case LocalCrystalSelectionCommand crystal:
                {
                    var nextChar = character with { Gameplay = character.Gameplay with { CrystalContractSelection = crystal.Selection } };
                    var (nextAcc, committed) = Advance(account, assets, nextChar);
                    return ValueTask.FromResult(new CommandEffect("CrystalSelection",
                        new LocalCrystalSelectionOutcome(LocalCrystalSelectionStatus.Selected, nextAcc, committed)));
                }

                case LocalGoldExpansionCommand goldExp:
                {
                    var nextChar = character with { Gameplay = character.Gameplay with { GoldExpansion = goldExp.Stage } };
                    var (nextAcc, committed) = Advance(account, assets with { Gold = assets.Gold - LocalGoldExpansionRules.Cost }, nextChar);
                    return ValueTask.FromResult(new CommandEffect("GoldExpansion",
                        new LocalCommerceOutcome(LocalCommerceStatus.GoldExpanded, nextAcc, committed, Apply: true)));
                }

                case LocalMagicSealCommand:
                    return ValueTask.FromResult(new CommandEffect("MagicSeal",
                        new LocalCommerceOutcome(LocalCommerceStatus.MagicSealRemoved, account, assets, Apply: true)));

                case LocalEquipmentRepairCommand:
                    return ValueTask.FromResult(new CommandEffect("Repair",
                        new LocalCommerceOutcome(LocalCommerceStatus.EquipmentRepaired, account, assets, Apply: true)));

                case LocalBattlePassMissionRefreshCommand:
                    return ValueTask.FromResult(new CommandEffect("BattlePassRefresh",
                        new LocalBattlePassOutcome("MissionsRefreshed", account, assets)));

                case LocalBattlePassMissionClaimAllCommand when battlePass is not null:
                {
                    var plan = LocalBattlePassMissionRules.PlanClaimAll(account, assets, battlePass, FixedNow);
                    var (nextAcc, committed) = Advance(account with { Premium = plan.Assets.Premium }, plan.Assets, character);
                    return ValueTask.FromResult(new CommandEffect("BattlePassClaimAll",
                        new LocalBattlePassOutcome("MissionClaimed", nextAcc, committed)));
                }

                case LocalBattlePassClaimCommand claim:
                {
                    byte[] bits = Convert.FromHexString(account.Premium.BattlePass.Claims);
                    int bit = claim.Request.Tier * 112 + claim.Request.Level - 1;
                    bits[bit / 8] |= (byte)(1 << (bit % 8));
                    var nextBp = account.Premium.BattlePass with { Claims = Convert.ToHexString(bits) };
                    var nextPrem = account.Premium with { BattlePass = nextBp };
                    var (nextAcc, committed) = Advance(account with { Premium = nextPrem }, assets with { Premium = nextPrem }, character);
                    return ValueTask.FromResult(new CommandEffect("BattlePassClaim",
                        new LocalBattlePassOutcome("Claimed", nextAcc, committed)));
                }

                case Client110AttendanceEventsCommand { Operation: Client110AttendanceOperation.BattlePassCommunity, Arg0: 2 }:
                    return ValueTask.FromResult(new CommandEffect("Client110AttendanceEvents",
                        new Client110AttendanceEventsOutcome(true, Client110AttendanceEventsState.Empty,
                            Account: account, Before: assets, Assets: assets)));

                default:
                    throw new InvalidOperationException("Unhandled synthetic command: " + command.GetType().Name);
            }
        }

        private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) Advance(
            LocalAccountSnapshot account, LocalAssetsSnapshot assets, LocalCharacter character)
        {
            long nextRev = character.Revision + 1;
            var updatedChar = character with { Revision = nextRev };
            var nextAccount = account with
            {
                Selected = updatedChar,
                Characters = [updatedChar],
                AssetRevision = account.AssetRevision + 1
            };
            var nextAssets = assets with
            {
                Revision = nextRev,
                AccountRevision = nextAccount.AssetRevision
            };
            return (nextAccount, nextAssets);
        }
    }

    private static Task Client110MileageShopAndRenewedMainlineQuestCompatibility()
    {
        const string mileage2024 = """
            [avatar]
            [/avatar]
            [item event]
            [/item event]
            [mileage valid date]
            `2024-04-04 06:00:00`
            [purchasing limit]
            1000379 1 0 0 0 0
            [/purchasing limit]
            [item]
            1000373 490714119 1 0 10 0 `1个` 0 0 1000379 490714122 1 0 3000 0 `1个` 101 0
            [/item]
            [item second]
            [/item second]
            [premium]
            [/premium]
            [buy restrict item]
            474 1000349 101 1 1
            [/buy restrict item]
            [limit mileage by cash]
            20000
            [/limit mileage by cash]
            """;

        LocalItemTemplate ResolveItem(uint id) => new(
            id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SampleHash)
        { PvfGiftItem = true };

        // 100-cap remains strict on unknown [mileage valid date] / 2024 SKUs.
        Check.Throws<InvalidDataException>(() => LocalMileageShopCatalog.Parse(mileage2024, ResolveItem, isClient110: false));

        // 110CN parses PurchaseSourceLimit=20000 and 2024 offers cleanly.
        var parsedMileage = LocalMileageShopCatalog.Parse(mileage2024, ResolveItem, isClient110: true);
        Check.Equal(20000u, parsedMileage.PurchaseSourceLimit);
        Check.Equal(2, parsedMileage.Offers.Length);
        Check.True(parsedMileage.Offers.Any(o => o.Commodity == 1000373u && o.MileageOnly && o.MileagePrice == 10u), "110CN mileage offer 1000373 parsed");
        Check.True(parsedMileage.Offers.Any(o => o.Commodity == 1000379u && o.AccountLimit == 1u && o.AccountPeriod == LocalCashPurchasePeriod.Lifetime), "110CN annual quota 1000379 parsed");

        // 110CN renewed mainline quest (QuestId=3145 style): omits [reward type] and carries `[job]` rewards up to job 16 (archer).
        const string quest3145Sample = """
            [grade]
            `[epic]`
            [difficulty]
            `1`
            [npc index]
            1
            [complete npc index]
            2
            [dungeon info]
            3 -1
            [/dungeon info]
            [job]
            `[all]`
            [grow type]
            -1
            [level]
            1 10000
            [type]
            `[clear map]`
            [sub type]
            -1
            [int data]
            76126
            [/int data]
            [reward int data]
            401040095 `[job]` 0 1 1 409999001 `[job]` 16 1 1
            [/reward int data]
            """;

        // 100-cap remains strict.
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(3145, quest3145Sample));

        // 110CN parses implicit `[job]` item rewards including archer (job 16).
        var q110 = LocalQuestCatalog.Parse(3145, quest3145Sample, retainUnsupportedEligibility: true, isClient110: true);
        Check.Equal((ushort)3145, q110.Id);
        Check.Equal(LocalQuestKind.ClearMap, q110.Kind);
        Check.Equal(2, q110.RewardRows.Length);
        Check.True(q110.RewardRows.Any(r => r.Job == 16 && r.Grow == 1 && r.Item.Template == 409999001u), "110CN archer (job 16) reward row parsed");

        // 110CN Mode 1 worn equipment serialization: 0 worn items vs 1 worn equipment item byte layout.
        var stats = new byte[LocalEntryPackets.StatsBytes];
        var bareChar = new LocalCharacterView(1, "BareHero", 0, 10, 0, 1, stats, true, 1, 1, 100, 100, 0, 0)
        {
            ServerGroup = 1,
            Channel = 19,
            Worn = []
        };
        var wornWeapon = new LocalEquipmentView(12, 27301u, 123456u, 35, new byte[119])
        {
            Reinforcement = 10,
            Forge = 3
        };
        var equippedChar = bareChar with { Worn = [wornWeapon] };
        byte[] bareMode1 = Client110EntryPackets.Mode1(bareChar);
        byte[] equippedMode1 = Client110EntryPackets.Mode1(equippedChar);
        // Header before wornCount: 5 + 61 + 2 + 8 + 4 + 92 + 1 = 173 bytes.
        const int wornCountOffset = 173;
        Check.Equal((byte)0, bareMode1[wornCountOffset]);
        Check.Equal((byte)1, equippedMode1[wornCountOffset]);
        Check.Equal((byte)12, equippedMode1[wornCountOffset + 1]);
        Check.Equal(27301u, BinaryPrimitives.ReadUInt32LittleEndian(equippedMode1.AsSpan(wornCountOffset + 2, 4)));
        Check.Equal(123456u, BinaryPrimitives.ReadUInt32LittleEndian(equippedMode1.AsSpan(wornCountOffset + 6, 4)));
        Check.Equal((byte)10, equippedMode1[wornCountOffset + 10]);
        Check.Equal((ushort)35, BinaryPrimitives.ReadUInt16LittleEndian(equippedMode1.AsSpan(wornCountOffset + 11, 2)));
        // Ordinary non-avatar Mode1 item length (no sockets/colors/magic seal/late blocks):
        // 40 + 1 + 8 + 10 + 51 = 110 bytes.
        Check.Equal(bareMode1.Length + 110, equippedMode1.Length);

        // 110CN wire fixed-expiration extension (2037-12-31 23:59:59 UTC+8 = 2145887999).
        bool prevDisable = LocalFixedExpirationPolicy.DisableFixedExpirations;
        bool prevExtend = LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire;
        try
        {
            const uint pkgTemplateId = 490714396u;
            LocalFixedExpirationPolicy.MarkFixedExpirationTemplate(pkgTemplateId);
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = true;
            var pkgTemplate = new LocalItemTemplate(pkgTemplateId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash)
            { CashPackage = true };
            var pkgRow = new LocalItemAsset(Guid.NewGuid(), pkgTemplate, 1, 0, 65, new(0, 0), new byte[119].ToImmutableArray(), []);
            var projected = LocalAssetsModule.ItemView(pkgRow);
            Check.Equal(LocalFixedExpirationPolicy.Client110ExtendedFixedExpirySeconds,
                BinaryPrimitives.ReadUInt32LittleEndian(projected.Raw119.AsSpan(56, 4)));

            // 100-cap (ExtendFixedExpirationsOnWire=false) keeps raw119[56..60] == 0.
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = false;
            var projected100 = LocalAssetsModule.ItemView(pkgRow);
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(projected100.Raw119.AsSpan(56, 4)));
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = prevDisable;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire = prevExtend;
        }
        return Task.CompletedTask;
    }

    private static Task ArcherJob16CashShopPurchaseOpenAndEquip()
    {
        // 1) PermitsJob contract: legacy jobs 0..15 unchanged, job 16 allows [all]/[archer] (0xFFFF) and rejects legacy-only masks, job >= 17 always rejected.
        Check.True(LocalItemRules.PermitsJob(0x0001, 0), "Swordman bit 0 allowed for job 0");
        Check.True(!LocalItemRules.PermitsJob(0x0001, 1), "Swordman bit 0 rejected for job 1");
        Check.True(LocalItemRules.PermitsJob(ushort.MaxValue, 16), "Archer job 16 allowed for [all]/[archer] 0xFFFF");
        Check.True(!LocalItemRules.PermitsJob(0x0001, 16), "Archer job 16 rejected for swordman-only 0x0001");
        Check.True(!LocalItemRules.PermitsJob(ushort.MaxValue, 17), "Unsupported job 17 rejected");

        // 2) Build Archer (job=16) character & assets with CERA
        var owner = Guid.NewGuid();
        var archer = new LocalCharacter(3, 0, "ArcherHero", Job: 16, Level: 110, Created: 1, Revision: 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty.Add("hp_max", 10000).Add("mp_max", 10000)),
            Town: 38, Area: 1, X: 200, Y: 200, Direction: 0, State: 0, StoredResourceHash: SampleHash)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = new LocalProgressionState(0, 10000, 10000, 0, 0, 156, 156, 0, 1)
            }
        };
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, owner, 1, LocalEntryPhase.TownReady, [archer], archer)
        {
            Cera = 50000
        };
        var assets = new LocalAssetsSnapshot(owner, 1, archer.Id, archer.Revision, []) { Gold = 100000, Cera = 50000 };

        // 3) Ordinary cash recovery/package, pet egg, swordman-only item, and Archer + Swordman cash avatars
        const uint skuAllItem = 106235u, tplAllItem = 490710001u;
        const uint skuPackage = 106240u, tplPackage = 490710002u, tplReward = 490710003u;
        const uint skuPet = 106591u, tplPet = 490710004u;
        const uint skuSwordmanOnly = 109002u, tplSwordmanOnly = 490710005u;
        const uint skuArcherAvatar = 780501u, tplArcherAvatar = 830501u;
        const uint skuSwordmanAvatar = 780502u, tplSwordmanAvatar = 830502u;

        var allItemTpl = new LocalItemTemplate(tplAllItem, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SampleHash);
        var pkgTpl = new LocalItemTemplate(tplPackage, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash)
        { CashPackage = true };
        var rewardTpl = new LocalItemTemplate(tplReward, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SampleHash)
        { CashPackageReward = true };
        var swordmanOnlyTpl = new LocalItemTemplate(tplSwordmanOnly, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, 0x0001, SampleHash);
        var petTpl = new LocalSpecialTemplate(tplPet, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, SampleHash);

        var templates = new ArcherTestTemplates(allItemTpl, pkgTpl, rewardTpl, swordmanOnlyTpl);
        var commerce = new ArcherTestCommerceCatalog(new Dictionary<uint, LocalCashOffer>
        {
            [skuAllItem] = new(skuAllItem, tplAllItem, 1, 1000),
            [skuPackage] = new(skuPackage, tplPackage, 1, 2000),
            [skuPet] = new(skuPet, tplPet, 1, 3000) { PetTemplate = petTpl },
            [skuSwordmanOnly] = new(skuSwordmanOnly, tplSwordmanOnly, 1, 500)
        });

        string avatarRows = $"[avatar]\n{skuArcherAvatar} {tplArcherAvatar} 3 0 0 -1\n{skuSwordmanAvatar} {tplSwordmanAvatar} 3 0 0 -1\n[/avatar]\n";
        string abilityCases = "[ability datas]\n[ability case]\n1650 9 `[SKILL_LEVEL]` `[archer]` 38 1\n[/ability case]\n[/ability datas]\n";
        string archerAvatarDef = "[equipment type]\n`[hat avatar]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[archer]`\n[/usable job]\n[minimum level]\n1\n"
            + "[avatar type select]\n7 0 0 450 0 0 0\n30 0 0 990 0 0 0\n0 0 0 2970 0 0 0\n[/avatar type select]\n[ability case index]\n1650\n";
        string swordmanAvatarDef = "[equipment type]\n`[hat avatar]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[swordman]`\n[/usable job]\n[minimum level]\n1\n"
            + "[avatar type select]\n7 0 0 450 0 0 0\n30 0 0 990 0 0 0\n0 0 0 2970 0 0 0\n[/avatar type select]\n[avatar select ability]\n0 `[HP MAX]` `+` 280\n[/avatar select ability]\n";
        var avatarCatalog = LocalCashAvatarCatalog.Parse(avatarRows, new Dictionary<uint, (string Definition, string Hash)>
        {
            [tplArcherAvatar] = (archerAvatarDef, SampleHash),
            [tplSwordmanAvatar] = (swordmanAvatarDef, SampleHash)
        }, abilityCases);
        Check.Equal(2, avatarCatalog.Prepare());

        // 4) Archer buys all-job item + cash package + pet egg, and Archer cash avatar!
        ImmutableArray<LocalCashBuySelection> cart1 =
        [
            new(skuAllItem, 0, 255, 255),
            new(skuPackage, 0, 255, 255),
            new(skuPet, 0, 255, 255)
        ];
        var plan1 = LocalCashCartRules.Plan(account, assets, cart1, FixedNow, commerce, templates, avatarCatalog);
        Check.Equal(50000 - (1000 + 2000 + 3000), plan1.Assets.Cera);
        Check.True(plan1.RefreshPets, "Archer pet egg purchase must mark RefreshPets");
        Check.True(plan1.Assets.Items.Any(r => r.Template.TemplateId == tplAllItem), "Archer must receive cash stackable");
        var boughtPackage = plan1.Assets.Items.Single(r => r.Template.TemplateId == tplPackage);

        var plan2 = LocalCashCartRules.Plan(account, assets, [new(skuArcherAvatar, 0, 9, 3)], FixedNow, commerce, templates, avatarCatalog);
        Check.Equal(50000 - 2970, plan2.Assets.Cera);
        var boughtAvatarRaw = plan2.Character.Gameplay.SpecialAssets.Items.Single(r => r.Template.TemplateId == tplArcherAvatar);

        // 5) Swordman-only cash item and swordman-only avatar remain strictly rejected for Archer (job 16)
        Check.Throws<InvalidDataException>(() => LocalCashCartRules.Plan(
            account, assets, [new(skuSwordmanOnly, 0, 255, 255)], FixedNow, commerce, templates, avatarCatalog));
        Check.Throws<InvalidDataException>(() => LocalCashCartRules.Plan(
            account, assets, [new(skuSwordmanAvatar, 0, 0, 3)], FixedNow, commerce, templates, avatarCatalog));

        // 6) Archer opens the bought cash package (LocalGiftBoxRules.CheckSource) and equips the bought Archer avatar (LocalSpecialMoveRules.Plan)
        var persistedPkg = boughtPackage with { InstanceId = Guid.NewGuid() };
        var persistedAssets = plan1.Assets with { Items = plan1.Assets.Items.Select(x => x.Slot == persistedPkg.Slot ? persistedPkg : x).ToImmutableArray() };
        var afterBuyAccount1 = account with { Selected = plan1.Character, Characters = [plan1.Character], Cera = persistedAssets.Cera };
        var openedAssets = LocalCashPackageRules.Open(afterBuyAccount1, persistedAssets, persistedPkg.Slot,
            new LocalCashPackageOffer(pkgTpl, [new(rewardTpl, 2)]), FixedNow);
        Check.True(openedAssets.Items.Any(r => r.Template.TemplateId == tplReward && r.Count == 2), "Archer must be able to open bought cash package");

        var persistedAvatar = boughtAvatarRaw with { InstanceId = Guid.NewGuid(), Avatar = boughtAvatarRaw.Avatar! with { DetailId = Guid.NewGuid() } };
        var persistedChar2 = plan2.Character with { Gameplay = plan2.Character.Gameplay with { SpecialAssets = plan2.Character.Gameplay.SpecialAssets with { Items = [persistedAvatar] } } };
        var afterBuyAccount2 = account with { Selected = persistedChar2, Characters = [persistedChar2], Cera = plan2.Assets.Cera };
        var (equippedProfile, _) = LocalSpecialMoveRules.Plan(afterBuyAccount2, persistedChar2.Gameplay,
            new LocalAssetMove(1, 1, persistedAvatar.Slot, tplArcherAvatar, 1, 3, 0, 0, 0, uint.MaxValue, 0, 0),
            allowPremium: false);
        Check.True(equippedProfile.SpecialAssets.Items.Any(r => r.Template.TemplateId == tplArcherAvatar && r.Location == 3 && r.Slot == 0),
            "Archer must be able to equip bought Archer avatar");

        return Task.CompletedTask;
    }

    private sealed class ArcherTestTemplates(params LocalItemTemplate[] list) : ILocalItemTemplates
    {
        private readonly Dictionary<uint, LocalItemTemplate> _map = list.ToDictionary(x => x.TemplateId);
        public LocalItemTemplate? Get(uint templateId) => _map.GetValueOrDefault(templateId);
    }

    private sealed class ArcherTestCommerceCatalog(Dictionary<uint, LocalCashOffer> cash) : ILocalCommerceCatalog
    {
        public uint SalePrice(uint template) => 0;
        public void RequireNpc(LocalCharacter character, uint npc) { }
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new InvalidDataException("unused");
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity)
            => cash.TryGetValue(commodity, out var offer) ? offer : throw new InvalidDataException("missing");
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => throw new InvalidDataException("unused");
    }
}
