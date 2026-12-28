using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110GuildCelebrationTests
{
    private const string ResourceHash = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private static readonly string[] StatKeys =
    [
        "hp_max", "mp_max", "strength", "vitality", "intelligence", "spirit",
        "fire_resistance", "water_resistance", "dark_resistance", "light_resistance",
        "inventory_limit", "hp_regen_speed", "mp_regen_speed", "move_speed",
        "attack_speed", "cast_speed", "hit_recovery", "jump_power", "weight"
    ];
    private static readonly LocalCharacterStats DefaultStats = new(
        StatKeys.ToImmutableDictionary(static key => key, static key => key == "inventory_limit" ? 10000L : 100L));

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN guild celebration event 2528 is active in LocalServerActivities and festival_catalog_110.json",
            Event2528ActiveAndConfigured);
        yield return ("110CN guild celebration codecs (C1776/ACK1776/N1915..N1918 and C1777/ACK1777/N1919) match exact DNF.exe wire sizes",
            CelebrationPacketCodecsMatchWireSizes);
        yield return ("110CN guild celebration dance (C1777) grants daily ticks 1..5 and rejects 6th tick",
            DanceTicksAndDailyLimitAsync);
        yield return ("110CN guild celebration RPS (C1776) runs full 21-round room lifecycle from create to finish",
            RpsRoomFullLifecycleAsync);
        yield return ("110CN guild creation time propagates core Created and backfills legacy zero Created in N70",
            GuildCreationTimePropagationAndBackfill);
        yield return ("110CN guild celebration shop enforces RequiredGuildMaxGrade for dance/RPS/dungeon tickets",
            CelebrationShopPurchaseConditionsEnforced);
        yield return ("110CN guild hall reinforce/forge/amplify buffs stack up to +10% and boost LocalEquipmentCraftRules success rate",
            GuildHallCraftBuffBonusAndCraftEffect);
        yield return ("110CN C1445 guild search rewrites renamed NameOverride (exact and substring) to CoreName",
            RenamedGuildSearchC1445RewritesToCoreNameAsync);
        yield return ("110CN C1499 global guild ranking merges live MySQL guilds not yet in extStore and drops disbanded guilds",
            GlobalGuildRankingMergesLiveMySqlGuildsAsync);
        yield return ("110CN guild hall trainer buffs (400001064, 5001..5016) compute PVF stat bonuses and project into LocalEntryModule.View",
            GuildHallTrainerBuffAppliesRealStatBonuses);
        yield return ("110CN guild hall witch emblem compound buffs (400001066, 6001..6008) stack and boost upgrade rate deterministically",
            GuildHallWitchEmblemCompoundBuffBoostsUpgradeRate);
        yield return ("110CN guild ECB padding trim covers C339/C1294/C1300/C1761/C1776/C1777 and zero-tail readers",
            GuildEcbPaddingTrimAndZeroTail);
        yield return ("110CN guild celebration RPS grants end-of-game guild coins to all online room participants",
            RpsMultiMemberRewardDistributionAsync);
        yield return ("110CN guild dungeon free-entry mode permits Gate 37 selection for level 110 guild members without 100-cap conquest",
            Client110GuildDungeonFreeEntrySelectAsync);
        yield return ("110CN guild hall passive guardian/sprite buffs project into N1821/N1822 on dungeon entry and award +10% guild clear EXP",
            GuildHallPassiveBuffsAndDungeonExpBonusAsync);
    }

    private static Task Event2528ActiveAndConfigured()
    {
        Check.True(LocalServerActivities.IsActive(2528, isClient110: true), "Event 2528 must be active for 110CN");
        Check.True(!LocalServerActivities.IsActive(2528, isClient110: false), "Event 2528 must remain inactive for 100-cap");

        string catalogPath = Path.Combine(Program.Root, "Data", "110CN", "festival_catalog_110.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(catalogPath));
        bool found = doc.RootElement.GetProperty("enabledEvents").EnumerateArray()
            .Any(e => e.GetProperty("eventId").GetInt32() == 2528 && e.GetProperty("enabled").GetBoolean());
        Check.True(found, "Event 2528 must be enabled in festival_catalog_110.json");
        return Task.CompletedTask;
    }

    private static Task CelebrationPacketCodecsMatchWireSizes()
    {
        byte[] c1776 = Client110GuildCelebrationPackets.WriteMiniGameRoom(120, 240, 1, 7);
        Check.Equal(25, c1776.Length);
        var req = Client110GuildCelebrationPackets.ReadMiniGameRoom(c1776);
        Check.Equal((ushort)120, req.X);
        Check.Equal((ushort)240, req.Y);
        Check.Equal(1u, req.Action);
        Check.Equal((ushort)7, req.Arg);

        Check.Equal(9, Client110GuildCelebrationPackets.MiniGameRoomAck(1, 0).Length);
        Check.Equal(3, Client110GuildCelebrationPackets.MiniGameRoomFailed(2).Length);
        Check.Equal(42, Client110GuildCelebrationPackets.MiniGameRpsStartNotice([1, 2, 3]).Length);
        Check.Equal(12, Client110GuildCelebrationPackets.MiniGameRpsRoundResultNotice(0, 5, 490011648, 2, 0, 1).Length);
        Check.Equal(12, Client110GuildCelebrationPackets.MiniGameRpsEndNotice(50, 490011648).Length);
        Check.Equal(4, Client110GuildCelebrationPackets.MiniGameRpsNextRoundNotice(1).Length);
        Check.Equal(13, Client110GuildCelebrationPackets.MiniGameRoomStateNotice(1, 1001, 2, 1).Length);

        Client110GuildCelebrationPackets.ReadMiniGameDance(new byte[13]);
        Client110GuildCelebrationPackets.ReadMiniGameDance(new byte[16]); // 实机 client110-ecb 8 字节块对齐
        var c1776Padded = new byte[32];
        Client110GuildCelebrationPackets.WriteMiniGameRoom(320, 180, Client110GuildCelebrationPackets.RoomActionCreate, 0).CopyTo(c1776Padded, 0);
        var parsed32 = Client110GuildCelebrationPackets.ReadMiniGameRoom(c1776Padded);
        Check.Equal((ushort)320, parsed32.X);
        Check.Equal((ushort)180, parsed32.Y);
        Check.Equal(Client110GuildCelebrationPackets.RoomActionCreate, parsed32.Action);
        Check.Equal(13, Client110GuildCelebrationPackets.MiniGameDanceAck(3).Length);
        Check.Equal(3, Client110GuildCelebrationPackets.MiniGameDanceFailed(1).Length);
        Check.Equal(11, Client110GuildCelebrationPackets.GuildMiniGameDanceNotice(15, 0, 2, 1, 1500).Length);

        return Task.CompletedTask;
    }

    private static async Task DanceTicksAndDailyLimitAsync()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var extStore = new Client110GuildStateStore();
        await using var harness = await CreateGuildSessionAsync(guildId: 77, charId: 1001, grade: 1, ticketItemId: 0);

        extStore.Mutate(77, now, rec =>
        {
            rec.DanceEventType = 15;
            rec.DanceSubType = 0;
            rec.DanceActiveUntil = now.ToUnixTimeSeconds() + 1800;
            return 0;
        });

        var routes = Client110GuildCelebrationModule.Routes(extStore, clock: () => now)
            .ToDictionary(k => k.Key.Opcode, v => v.Value);
        var danceHandler = routes[Client110GuildCelebrationPackets.MiniGameDanceOpcode];

        for (uint expected = 1; expected <= 5; expected++)
        {
            harness.Sent.Clear();
            var res = await danceHandler.HandleAsync(
                EncodeC2S(Client110GuildCelebrationPackets.MiniGameDanceOpcode, (ushort)expected, new byte[13]),
                harness.Context, CancellationToken.None);
            Check.Equal("Client110GuildDanceTick", res.Outcome);

            var ack = harness.Sent.Single(f => f.Class == 1 && f.Opcode == 1777);
            Check.Equal(13, ack.Body.Length);
            Check.Equal((byte)1, ack.Body[0]);
            Check.Equal(expected, BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(5, 4)));

            var n1919 = harness.Sent.Single(f => f.Class == LocalEntryPackets.NotificationClass && f.Opcode == 1919);
            Check.Equal(11, n1919.Body.Length);
            Check.Equal((byte)15, n1919.Body[0]);
            Check.Equal((byte)expected, n1919.Body[2]);
        }

        // 6th tick must be rejected (daily limit = 5)
        harness.Sent.Clear();
        var sixth = await danceHandler.HandleAsync(
            EncodeC2S(Client110GuildCelebrationPackets.MiniGameDanceOpcode, 6, new byte[13]),
            harness.Context, CancellationToken.None);
        Check.Equal("Client110GuildDanceRejected", sixth.Outcome);
        Check.Equal("daily_limit_reached", sixth.Detail ?? "");
        var sixthAck = harness.Sent.Single(f => f.Class == 1 && f.Opcode == 1777);
        Check.Equal(3, sixthAck.Body.Length);
        Check.Equal((byte)0, sixthAck.Body[0]);
    }

    private static async Task RpsRoomFullLifecycleAsync()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var extStore = new Client110GuildStateStore();
        await using var harness = await CreateGuildSessionAsync(
            guildId: 88, charId: 2001, grade: 3, ticketItemId: Client110GuildCelebrationModule.RpsTicketItemId);

        // NPC hand = 1 (Scissors); player submits 0 (Rock) -> always wins (+5 coins/round * 21 = 105)
        var routes = Client110GuildCelebrationModule.Routes(extStore, clock: () => now, rpsHandGenerator: () => 1)
            .ToDictionary(k => k.Key.Opcode, v => v.Value);
        var rpsHandler = routes[Client110GuildCelebrationPackets.MiniGameRoomOpcode];

        // 1. Create room (action=1, arg=slot 9)
        var createRes = await rpsHandler.HandleAsync(
            EncodeC2S(1776, 1, Client110GuildCelebrationPackets.WriteMiniGameRoom(100, 200, 1, 9)),
            harness.Context, CancellationToken.None);
        Check.Equal("Client110GuildRpsRoomCreated", createRes.Outcome);
        Check.True(harness.Sent.Any(f => f.Class == 1 && f.Opcode == 1776 && f.Body.Length == 9 && f.Body[0] == 1), "Create missing 9B ACK1776");
        Check.True(harness.Sent.Any(f => f.Class == LocalEntryPackets.NotificationClass && f.Opcode == 1918 && f.Body.Length == 13), "Create missing 13B N1918");

        // 2. Start game (action=5, arg=roomId 1)
        harness.Sent.Clear();
        var startRes = await rpsHandler.HandleAsync(
            EncodeC2S(1776, 2, Client110GuildCelebrationPackets.WriteMiniGameRoom(100, 200, 5, 1)),
            harness.Context, CancellationToken.None);
        Check.Equal("Client110GuildRpsStarted", startRes.Outcome);
        Check.True(harness.Sent.Any(f => f.Class == LocalEntryPackets.NotificationClass && f.Opcode == 1915 && f.Body.Length == 42), "Start missing 42B N1915");
        Check.True(harness.Sent.Any(f => f.Class == LocalEntryPackets.NotificationClass && f.Opcode == 1917 && f.Body.Length == 4), "Start missing 4B N1917");

        // 3. Play all 21 rounds (action=6, arg=0 Rock)
        for (int round = 0; round < 21; round++)
        {
            harness.Sent.Clear();
            var roundRes = await rpsHandler.HandleAsync(
                EncodeC2S(1776, (ushort)(10 + round), Client110GuildCelebrationPackets.WriteMiniGameRoom(100, 200, 6, 0)),
                harness.Context, CancellationToken.None);
            if (round < 20)
            {
                Check.Equal("Client110GuildRpsRound", roundRes.Outcome);
                Check.True(harness.Sent.Any(f => f.Opcode == 1916 && f.Body.Length == 12 && f.Body[0] == 0), $"Round {round} missing round N1916");
                Check.True(harness.Sent.Any(f => f.Opcode == 1917 && f.Body.Length == 4), $"Round {round} missing N1917");
            }
            else
            {
                Check.Equal("Client110GuildRpsFinished", roundRes.Outcome);
                var endNotice = harness.Sent.Single(f => f.Opcode == 1916 && f.Body.Length == 12 && f.Body[0] == 1);
                Check.Equal((byte)105, endNotice.Body[3]);
            }
        }

        uint memberCoins = extStore.Read(88, now, rec => rec.Members[2001].GuildCoin);
        Check.Equal(105u, memberCoins);
    }

    private static Task GuildCreationTimePropagationAndBackfill()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var extStore = new Client110GuildStateStore();

        var coreWithTime = new LocalGuildSnapshot(501, "TimeGuild", 1,
            [new LocalGuildMember(10, "MasterA", 0, 1, 110, 1)])
        {
            Created = 1766700000u
        };
        uint cached1 = extStore.Read(501, now, rec => rec.CachedCreatedAt, coreWithTime);
        Check.Equal(1766700000u, cached1);

        var coreLegacyZero = new LocalGuildSnapshot(502, "LegacyGuild", 1,
            [new LocalGuildMember(11, "MasterB", 0, 1, 110, 1)])
        {
            Created = 0
        };
        uint cached2 = extStore.Read(502, now, rec => rec.CachedCreatedAt, coreLegacyZero);
        Check.True(cached2 > 0, "Legacy guild with Created=0 must not leave CachedCreatedAt=0 (1970)");

        var view = LocalGuildModule.InfoView(coreWithTime);
        byte[] n70 = Client110GuildHallModule.BuildGuildInfo110FromStore(view, 1, extStore, coreWithTime, now);
        byte[] expectedBytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(expectedBytes, 1766700000u);
        Check.True(n70.AsSpan().IndexOf(expectedBytes) >= 0, "N70 must contain the encoded guild creation timestamp");

        return Task.CompletedTask;
    }

    private static Task CelebrationShopPurchaseConditionsEnforced()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var danceTmpl = new LocalItemTemplate(490015900u, LocalItemKind.Stackable, 105, 152, ushort.MaxValue, 100, 0, 1, 0xFFFF, ResourceHash);
        var rpsTmpl = new LocalItemTemplate(490015909u, LocalItemKind.Stackable, 105, 152, ushort.MaxValue, 100, 0, 1, 0xFFFF, ResourceHash);

        var danceOffer = new LocalNpcOffer(490015900u, 500_000u, false)
        {
            Purchase = new LocalNpcPurchaseDefinition(danceTmpl, [], null, 1) { RequiredGuildMaxGrade = 2 }
        };
        var rpsOffer = new LocalNpcOffer(490015909u, 150_000u, false)
        {
            Purchase = new LocalNpcPurchaseDefinition(rpsTmpl, [], null, 1) { RequiredGuildMaxGrade = byte.MaxValue }
        };
        var catalog = new StubCelebrationCommerceCatalog(danceOffer, rpsOffer);

        LocalNpcPurchasePlan PlanBuy(LocalGuildMembership? guild, uint itemId)
        {
            var character = new LocalCharacter(1001, 0, "Buyer", 0, 110, 1700000000u, 1, DefaultStats, 8, 0, 500, 200, 5, 3, ResourceHash)
            {
                Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Guild = guild, Progression = LocalProgressionState.Empty with { Hp = 100, Mp = 100 } }
            };
            var sid = Guid.NewGuid();
            var account = new LocalAccountSnapshot("cloud:1001", sid, 1, LocalEntryPhase.TownReady, [character], character);
            var assets = new LocalAssetsSnapshot(sid, 1, 1001, 1, []) { Gold = 2_000_000 };
            var cmd = new LocalNpcBuyCommand(1, itemId, 1, 400001132u, 400000117u);
            return LocalNpcPurchaseRules.Plan(account, assets, new LocalNpcPurchaseProof(cmd, now, 0), catalog);
        }

        // 无公会玩家不能买跳舞券和石头剪刀布券
        Check.Throws<InvalidDataException>(() => PlanBuy(null, 490015900u));
        Check.Throws<InvalidDataException>(() => PlanBuy(null, 490015909u));

        // 普通会员（Grade 3）不能买跳舞券，但可以买石头剪刀布券
        var member = new LocalGuildMembership(77, "G", 3, 1);
        Check.Throws<InvalidDataException>(() => PlanBuy(member, 490015900u));
        var rpsPlan = PlanBuy(member, 490015909u);
        Check.Equal(1_850_000L, rpsPlan.Assets.Gold);

        // 副会长（Grade 2）可以买跳舞券
        var submaster = new LocalGuildMembership(77, "G", 2, 1);
        var dancePlan = PlanBuy(submaster, 490015900u);
        Check.Equal(1_500_000L, dancePlan.Assets.Gold);

        return Task.CompletedTask;
    }

    private static Task GuildHallCraftBuffBonusAndCraftEffect()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        long unix = now.ToUnixTimeSeconds();
        var extStore = new Client110GuildStateStore();
        extStore.Mutate(88, now, rec =>
        {
            rec.CommonBenefits.Add(new Client110GuildBenefitEntry { BenefitId = 3009, CountOrValue = 5, ExpireAt = unix + 3600 });
            rec.Members[1001] = new()
            {
                CharacterId = 1001,
                IndividualBenefits = [new Client110GuildBenefitEntry { BenefitId = 3010, CountOrValue = 5, ExpireAt = unix + 1800 }]
            };
            return 0;
        });

        Check.Equal(1000, extStore.GetActiveCraftSuccessBonusBasisPoints(88, 1001, LocalEquipmentCraftMethod.Reinforce, now));
        Check.Equal(500, extStore.GetActiveCraftSuccessBonusBasisPoints(88, 1002, LocalEquipmentCraftMethod.Reinforce, now));
        Check.Equal(0, extStore.GetActiveCraftSuccessBonusBasisPoints(88, 1001, LocalEquipmentCraftMethod.Forge, now));
        Check.Equal(0, extStore.GetActiveCraftSuccessBonusBasisPoints(88, 1001, LocalEquipmentCraftMethod.Reinforce, now.AddHours(2)));

        // 验证 LocalEquipmentCraftRules.Plan 真实使用 GuildRateBonusBasisPoints（50%基础成功率 + 10% 直接百分点 = 60%，FailureWeight 50000 -> 40000）
        var armorTmpl = new LocalItemTemplate(100001u, LocalItemKind.Equipment, 9, 56, 0, 1, 0, 1, 0xFFFF, ResourceHash) { WornSlot = 14, WornSlotIsNative = true };
        var matTmpl = new LocalItemTemplate(3037u, LocalItemKind.Stackable, 105, 152, 0, 1000, 0, 1, 0xFFFF, ResourceHash);
        var equipAsset = new LocalItemAsset(Guid.NewGuid(), armorTmpl, 1, 0, 9, new LocalItemAttributes(0, 0), [.. new byte[119]], []);
        var matAsset = new LocalItemAsset(Guid.NewGuid(), matTmpl, 100, 0, 105, new LocalItemAttributes(0, 0), [.. new byte[119]], []);
        var character = new LocalCharacter(1001, 0, "Crafter", 0, 110, 1700000000u, 1, DefaultStats, 8, 0, 500, 200, 5, 3, ResourceHash)
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Progression = LocalProgressionState.Empty with { Hp = 100, Mp = 100 } }
        };
        var craftSid = Guid.NewGuid();
        var account = new LocalAccountSnapshot("cloud:1001", craftSid, 1, LocalEntryPhase.TownReady, [character], character);
        var assets = new LocalAssetsSnapshot(craftSid, 1, 1001, 1, []) { Items = [equipAsset, matAsset], Gold = 1_000_000 };
        var craftCatalog = new StubCraftCatalog(armorTmpl, matTmpl);
        var templates = new StubItemTemplates(armorTmpl, matTmpl);

        var cmdWithoutBuff = new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Reinforce, 0, 9, 100001u, MaterialSlot: 105);
        var planNoBuff = LocalEquipmentCraftRules.Plan(account, assets, cmdWithoutBuff, craftCatalog, templates, draw: 42000);
        Check.True(!planNoBuff.Result.Succeeded, "Draw 42000 must fail when FailureWeight=50000 without guild buff");

        var cmdWithBuff = cmdWithoutBuff with { GuildRateBonusBasisPoints = 1000 };
        var planWithBuff = LocalEquipmentCraftRules.Plan(account, assets, cmdWithBuff, craftCatalog, templates, draw: 42000);
        Check.True(planWithBuff.Result.Succeeded, "Draw 42000 must succeed when guild buff directly adds +10% (FailureWeight 50000 -> 40000)");

        // 安全强化同样吃公会 Buff
        var safeNoBuff = cmdWithoutBuff with { SafeUpgrade = true };
        var planSafeNoBuff = LocalEquipmentCraftRules.Plan(account, assets, safeNoBuff, craftCatalog, templates, draw: 42000);
        Check.True(!planSafeNoBuff.Result.Succeeded, "SafeUpgrade draw 42000 must fail without guild buff");
        var safeWithBuff = safeNoBuff with { GuildRateBonusBasisPoints = 1000 };
        var planSafeWithBuff = LocalEquipmentCraftRules.Plan(account, assets, safeWithBuff, craftCatalog, templates, draw: 42000);
        Check.True(planSafeWithBuff.Result.Succeeded, "SafeUpgrade draw 42000 must succeed with +10% guild buff");

        return Task.CompletedTask;
    }

    private static async Task RenamedGuildSearchC1445RewritesToCoreNameAsync()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var extStore = new Client110GuildStateStore();
        extStore.Mutate(55, now, rec =>
        {
            rec.CoreName = "OriginalGuild";
            rec.NameOverride = "RenamedDragon";
            return 0;
        });

        string? capturedSearchName = null;
        var builder = new RouteTableBuilder();
        builder.AddRangeUnique([
            new KeyValuePair<RouteKey, IFrameHandler>(
                RouteTableBuilder.GameKey(1445),
                new CaptureSearchHandler(name => capturedSearchName = name))
        ], "TestC1445");
        Client110GuildRuntimeBridge.Apply(builder, extStore, guilds: null);
        var table = builder.Build();

        await using var harness = await CreateGuildSessionAsync(guildId: 55, charId: 1001, grade: 1, ticketItemId: 0);
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var cp936 = System.Text.Encoding.GetEncoding(54936);

        var searchHandler = table.Single(kv => kv.Key == RouteTableBuilder.GameKey(1445)).Value;

        // 精确搜索改名后的新名
        var exactBody = new PacketWriter().U8(0).Block(cp936.GetBytes("RenamedDragon")).Bytes();
        await searchHandler.HandleAsync(EncodeC2S(1445, 1, exactBody), harness.Context, CancellationToken.None);
        Check.Equal("OriginalGuild", capturedSearchName ?? "");

        // 子串搜索改名后的新名
        capturedSearchName = null;
        var subBody = new PacketWriter().U8(0).Block(cp936.GetBytes("Dragon")).Bytes();
        await searchHandler.HandleAsync(EncodeC2S(1445, 2, subBody), harness.Context, CancellationToken.None);
        Check.Equal("OriginalGuild", capturedSearchName ?? "");
    }

    private static async Task GlobalGuildRankingMergesLiveMySqlGuildsAsync()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var extStore = new Client110GuildStateStore();
        extStore.Mutate(10, now, rec => { rec.CachedName = "ExtGuild"; rec.WeeklyContribution = 500; return 0; });
        extStore.Mutate(99, now, rec => { rec.CachedName = "DisbandedGuild"; rec.WeeklyContribution = 9999; return 0; });

        var panelStore = new StubGuildPanelStore([
            new LocalGuildDirectoryEntry(10, "ExtGuild", "Master10", 5, 1),
            new LocalGuildDirectoryEntry(20, "MySqlOnlyGuild", "Master20", 3, 2)
        ]);
        var routes = Client110GuildSocialExtModule.Routes(extStore, panelStore, () => now)
            .ToDictionary(k => k.Key.Opcode, v => v.Value);
        await using var harness = await CreateGuildSessionAsync(guildId: 10, charId: 1001, grade: 1, ticketItemId: 0);

        // C1499 QueryMode=0, RankCategory=0, PageNo=1
        byte[] c1499Body = new PacketWriter().U8(0).U8(0).U16(1).Bytes();
        await routes[1499].HandleAsync(EncodeC2S(1499, 1, c1499Body), harness.Context, CancellationToken.None);
        var ack = harness.Sent.Single(f => f.Class == 1 && f.Opcode == 1499);
        Check.Equal((byte)1, ack.Body[0]);
        ushort entryCount = BinaryPrimitives.ReadUInt16LittleEndian(ack.Body.AsSpan(4, 2));
        Check.Equal((ushort)2, entryCount);
    }

    private static Task GuildHallTrainerBuffAppliesRealStatBonuses()
    {
        var now = DateTimeOffset.UtcNow;
        var extStore = new Client110GuildStateStore();
        extStore.Mutate(77, now, rec =>
        {
            var m = Client110GuildStateStore.EnsureMember(rec, 1001, "TrainerHero", now);
            // 激活: 5001(+25攻), 5004(+50攻), 5005(+1%暴), 5008(+5%暴), 5009(+1%速), 5012(+4%速), 5013(+40四维), 5016(+80四维)
            // 已购未激活: 5002(2), 5014(2) — 不应计入
            m.TrainerBuffStates[0] = 3;
            m.TrainerBuffStates[1] = 2;
            m.TrainerBuffStates[3] = 3;
            m.TrainerBuffStates[4] = 3;
            m.TrainerBuffStates[7] = 3;
            m.TrainerBuffStates[8] = 3;
            m.TrainerBuffStates[11] = 3;
            m.TrainerBuffStates[12] = 3;
            m.TrainerBuffStates[13] = 2;
            m.TrainerBuffStates[15] = 3;
            return 0;
        });

        var bonus = extStore.GetActiveTrainerStatBonus(77, 1001, now);
        Check.Equal(75, bonus.AttackPower);
        Check.Equal(6, bonus.CriticalPercent);
        Check.Equal(5, bonus.SpeedPercent);
        Check.Equal(120, bonus.AllStats);
        Check.True(bonus.HasAny);
        Check.Equal(Client110GuildTrainerStatBonus.Zero, extStore.GetActiveTrainerStatBonus(0, 1001, now));

        var prevStore = Client110GuildRuntimeBridge.GuildExtStore;
        try
        {
            Client110GuildRuntimeBridge.GuildExtStore = extStore;
            var baseChar = new LocalCharacter(1001, 0, "TrainerHero", 0, 110, 1700000000u, 1, DefaultStats, 8, 0, 500, 200, 5, 3, ResourceHash)
            {
                Gameplay = LocalGameplayProfile.Empty with { Guild = new LocalGuildMembership(77, "BuffGuild", 1, 1) }
            };
            var noGuildChar = baseChar with { Gameplay = LocalGameplayProfile.Empty };

            var guildView = LocalEntryModule.View(baseChar);
            var expectedGuildStats = LocalEntryPackets.Stats(new LocalStatsView(
                100, 100,
                220, 220, 220, 220, // 100 + 120
                100, 100, 100, 100,
                10000, 100, 100,
                150, // 100 + 5*10
                150, 150, 100, 100, 100));
            Check.True(guildView.Stats.AsSpan().SequenceEqual(expectedGuildStats));

            var noGuildView = LocalEntryModule.View(noGuildChar);
            var expectedBaseStats = LocalEntryPackets.Stats(new LocalStatsView(
                100, 100,
                100, 100, 100, 100,
                100, 100, 100, 100,
                10000, 100, 100,
                100, 100, 100, 100, 100, 100));
            Check.True(noGuildView.Stats.AsSpan().SequenceEqual(expectedBaseStats));
        }
        finally
        {
            Client110GuildRuntimeBridge.GuildExtStore = prevStore;
        }

        return Task.CompletedTask;
    }

    private static Task GuildHallWitchEmblemCompoundBuffBoostsUpgradeRate()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        long unix = now.ToUnixTimeSeconds();
        var extStore = new Client110GuildStateStore();
        extStore.Mutate(88, now, rec =>
        {
            var m = Client110GuildStateStore.EnsureMember(rec, 1001, "WitchHero", now);
            rec.CommonBenefits.Add(new Client110GuildBenefitEntry { BenefitId = 6007, CountOrValue = 5, ExpireAt = unix + 3600 }); // Lv4 common = +4%
            m.IndividualBenefits.Add(new Client110GuildBenefitEntry { BenefitId = 6008, CountOrValue = 5, ExpireAt = unix + 1800 }); // Lv4 individual = +4%
            return 0;
        });

        int bonusBps = extStore.GetActiveEmblemCompoundBonusBasisPoints(88, 1001, now);
        Check.Equal(800, bonusBps); // +8%
        Check.Equal(0, extStore.GetActiveEmblemCompoundBonusBasisPoints(88, 1001, now.AddHours(2))); // 过期清零

        // 验证 LocalEmblemCompoundRules.Plan 在 +8% 加成下高阶徽章产出显著高于无加成且 ValidatePlan 通过
        var commonEmblem = new LocalItemTemplate(100001u, LocalItemKind.Stackable, 289, 360, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, ResourceHash) { PvfGiftItem = true };
        var upgradedEmblem = new LocalItemTemplate(100002u, LocalItemKind.Stackable, 289, 360, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, ResourceHash) { PvfGiftItem = true };
        var catalog = new StubEmblemCompoundCatalog(commonEmblem, upgradedEmblem);

        var ch = new LocalCharacter(1001, 0, "WitchHero", 0, 110, 1700000000u, 1, DefaultStats, 8, 0, 500, 200, 5, 3, ResourceHash)
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Progression = LocalProgressionState.Empty with { Hp = 100, Mp = 100 } }
        };
        var sid = Guid.NewGuid();
        var account = new LocalAccountSnapshot("witch", sid, 1, LocalEntryPhase.TownReady, [ch], ch);
        var emptyAssets = new LocalAssetsSnapshot(sid, 1, ch.Id, 1, []);
        var plannedAssets = LocalAssetMutations.PlanChange(account, emptyAssets, [], [LocalGiftBoxRules.Grant(commonEmblem, 4, now)], new());
        var assets = LocalItemRules.WithItems(plannedAssets, [.. plannedAssets.Items.Select(i => i with { InstanceId = Guid.NewGuid() })]);
        var sourceSlot = assets.Items.Single(i => i.Template.TemplateId == commonEmblem.TemplateId).Slot;

        var rows = ImmutableArray.Create(
            new LocalEmblemCompoundInput(sourceSlot, commonEmblem.TemplateId),
            new LocalEmblemCompoundInput(sourceSlot, commonEmblem.TemplateId));
        var baseCmd = new LocalEmblemCompoundCommand(1, rows, GuildEmblemBonusBasisPoints: 0);
        var buffedCmd = new LocalEmblemCompoundCommand(1, rows, GuildEmblemBonusBasisPoints: bonusBps);

        int baseUpgrades = 0;
        int buffedUpgrades = 0;
        for (int seed = 1; seed <= 1000; seed++)
        {
            var basePlan = LocalEmblemCompoundRules.Plan(account, assets, baseCmd, catalog, unix, seed);
            if (basePlan.Rewards.Any(r => r.Template == upgradedEmblem.TemplateId)) baseUpgrades++;

            var buffedPlan = LocalEmblemCompoundRules.Plan(account, assets, buffedCmd, catalog, unix, seed);
            if (buffedPlan.Rewards.Any(r => r.Template == upgradedEmblem.TemplateId)) buffedUpgrades++;
            if (seed == 1)
                LocalEmblemCompoundRules.ValidatePlan(account, assets, buffedPlan);
        }

        Check.True(buffedUpgrades > baseUpgrades + 40, $"expected buffed upgrades ({buffedUpgrades}) >> base ({baseUpgrades})");
        return Task.CompletedTask;
    }

    private static Task GuildEcbPaddingTrimAndZeroTail()
    {
        foreach (ushort emptyOp in new ushort[] { 339, 1294, 1300, 1761 })
        {
            int bs = Client110PacketCrypto.BlockSize(emptyOp);
            byte[] trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, emptyOp, new byte[bs]);
            Check.Equal(0, trimmed.Length);
        }

        // C1776 12B padded to 16B & 25B padded to 32B
        byte[] rps16 = new byte[16];
        rps16[0] = 6;
        rps16[1] = 2;
        Check.Equal(12, Client110PacketCodec.TrimKnownC2SPadding(1, 1776, rps16).Length);

        byte[] rps32 = new byte[32];
        rps32[0] = 1;
        rps32[24] = 1;
        Check.Equal(25, Client110PacketCodec.TrimKnownC2SPadding(1, 1776, rps32).Length);

        // C1777 13B padded to 16B & all-zero 8B
        byte[] dance16 = new byte[16];
        dance16[0] = 1;
        Check.Equal(13, Client110PacketCodec.TrimKnownC2SPadding(1, 1777, dance16).Length);
        Check.Equal(0, Client110PacketCodec.TrimKnownC2SPadding(1, 1777, new byte[8]).Length);

        // ReadHongbaoList / ReadSpecInfo 容忍全零填充，拒绝非零脏数据
        Client110GuildSocialExtPackets.ReadHongbaoList(new byte[8]);
        Client110GuildSocialExtPackets.ReadSpecInfo(new byte[8]);
        Check.Throws<ProtocolException>(() => Client110GuildSocialExtPackets.ReadHongbaoList([1]));
        Check.Throws<ProtocolException>(() => Client110GuildSocialExtPackets.ReadSpecInfo([1]));
        return Task.CompletedTask;
    }

    private static async Task RpsMultiMemberRewardDistributionAsync()
    {
        var extStore = new Client110GuildStateStore();
        var fixedNow = new DateTimeOffset(2026, 12, 26, 15, 0, 0, TimeSpan.Zero);
        var routes = Client110GuildCelebrationModule.Routes(extStore, null, () => fixedNow, () => 1)
            .ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);
        var handler = routes[Client110GuildCelebrationPackets.MiniGameRoomOpcode];

        await using var ownerHarness = await CreateGuildSessionAsync(guildId: 55, charId: 2001, grade: 1, ticketItemId: Client110GuildCelebrationModule.RpsTicketItemId);
        await using var allyHarness = await CreateGuildSessionAsync(guildId: 55, charId: 2002, grade: 4, ticketItemId: 0);

        RouteContext ownerCtx = null!;
        RouteContext allyCtx = null!;
        ownerCtx = ownerHarness.Context with { OnlinePeers = () => [ownerCtx, allyCtx] };
        allyCtx = allyHarness.Context with { OnlinePeers = () => [ownerCtx, allyCtx] };

        var created = await handler.HandleAsync(
            EncodeC2S(1776, 1, Client110GuildCelebrationPackets.WriteMiniGameRoom(100, 200, 1, 9)),
            ownerCtx, CancellationToken.None);
        Check.Equal("Client110GuildRpsRoomCreated", created.Outcome);
        var joined = await handler.HandleAsync(
            EncodeC2S(1776, 2, Client110GuildCelebrationPackets.WriteMiniGameRoom(100, 200, 3, 0)),
            allyCtx, CancellationToken.None);
        Check.Equal("Client110GuildRpsRoomJoined", joined.Outcome);
        var started = await handler.HandleAsync(
            EncodeC2S(1776, 3, Client110GuildCelebrationPackets.WriteMiniGameRoom(100, 200, 5, 0)),
            ownerCtx, CancellationToken.None);
        Check.Equal("Client110GuildRpsStarted", started.Outcome);

        for (int i = 0; i < Client110GuildCelebrationPackets.RpsTotalRounds; i++)
        {
            var r = await handler.HandleAsync(
                EncodeC2S(1776, (ushort)(10 + i), Client110GuildCelebrationPackets.WriteMiniGameRoom(100, 200, 6, 0)),
                ownerCtx, CancellationToken.None);
            Check.Equal(i == Client110GuildCelebrationPackets.RpsTotalRounds - 1 ? "Client110GuildRpsFinished" : "Client110GuildRpsRound", r.Outcome);
        }

        uint ownerCoins = extStore.Read(55, fixedNow, rec => rec.Members[2001].GuildCoin);
        uint allyCoins = extStore.Read(55, fixedNow, rec => rec.Members[2002].GuildCoin);
        Check.Equal((uint)(Client110GuildCelebrationPackets.RpsTotalRounds * Client110GuildCelebrationModule.RpsWinCoins), ownerCoins);
        Check.Equal(ownerCoins, allyCoins);
    }

    private static async Task Client110GuildDungeonFreeEntrySelectAsync()
    {
        var startRoom = new LocalDungeonRoom(0, 0, 33981, []);
        var eternalHall = new LocalDungeonDefinition(8508, 50, 0, 0, 0, startRoom)
        {
            BasisLevel = 86,
            Difficulty = 2,
            Rooms = [startRoom],
            ResourceHash = ResourceHash,
            SelectableDifficulties = [2],
            EntryFatigueCost = 0,
            RoomFatigueCost = 0
        };
        var scaled110 = eternalHall with { BasisLevel = 110 };
        Check.True(LocalGuildDungeonRules.MatchesPrepared(eternalHall, scaled110));

        var freeGuildCatalog = new StubFreeEntryGuildDungeonCatalog(eternalHall);
        var dungeonCatalog = new StubGate37DungeonCatalog(freeGuildCatalog);
        var guildMember = new LocalCharacter(3001, 0, "Guild110", 0, 110, 1700000000u, 1, DefaultStats, 8, 2, 998, 320, 5, 3, ResourceHash)
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Guild = new LocalGuildMembership(99, "FreeEntryGuild", 1, 1) }
        };
        var owner = Guid.NewGuid();
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, owner, 1, LocalEntryPhase.TownReady, [guildMember], guildMember);
        var assets = new LocalAssetsSnapshot(owner, 1, guildMember.Id, guildMember.Revision, []);
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        store.Seed(account, assets);

        var executor = new LocalDungeonExecutor(store, new StubGuildGate37Routes(), dungeonCatalog, new FoundationExecutor(), guildCatalog: freeGuildCatalog);
        var snapshot = new SessionSnapshot(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty.Add(typeof(LocalAccountSnapshot), account));
        var selectEffect = await executor.ExecuteAsync(new LocalDungeonSelectCommand(8508), new CommandContext(owner, snapshot), CancellationToken.None);
        Check.True(selectEffect.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.SelectorOpened, Run.Permissions: var perms } && perms.Contains(8508u));

        // 无公会角色仍被拒绝
        var noGuildChar = guildMember with { Gameplay = LocalGameplayProfile.Empty with { Initialized = true } };
        var noGuildAcc = account with { Characters = [noGuildChar], Selected = noGuildChar };
        var noGuildStore = new Client110BakalRaidTests.InMemoryBakalMailStore();
        noGuildStore.Seed(noGuildAcc, assets);
        var noGuildExecutor = new LocalDungeonExecutor(noGuildStore, new StubGuildGate37Routes(), dungeonCatalog, new FoundationExecutor(), guildCatalog: freeGuildCatalog);
        var noGuildSnap = new SessionSnapshot(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty.Add(typeof(LocalAccountSnapshot), noGuildAcc));
        var rejected = await noGuildExecutor.ExecuteAsync(new LocalDungeonSelectCommand(8508), new CommandContext(owner, noGuildSnap), CancellationToken.None);
        Check.True(rejected.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.Rejected });
    }

    private static async Task GuildHallPassiveBuffsAndDungeonExpBonusAsync()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        // 1. 守护石综合 Buff (1003..1023) 与守护精灵地下城经验 (2002..2010) 均已注册
        Check.True(Client110GuildRules.BenefitSpecs.ContainsKey(1003u));
        Check.True(Client110GuildRules.BenefitSpecs.ContainsKey(1023u));
        Check.True(Client110GuildRules.BenefitSpecs.ContainsKey(2002u));
        Check.True(Client110GuildRules.BenefitSpecs.ContainsKey(2010u));

        var extStore = new Client110GuildStateStore();
        extStore.Mutate(99, now, rec =>
        {
            rec.Npcs[Client110GuildRules.GuardianStoneNpcId].Level = 3; // 1013
            rec.Npcs[Client110GuildRules.GuardianSpriteNpcId].Level = 2; // 2004
            var m = Client110GuildStateStore.EnsureMember(rec, 1001, "BuffHero", now);
            m.TrainerBuffStates[0] = 3;
            m.TrainerBuffStates[12] = 3;
            return 0;
        });

        Check.Equal((byte)10, extStore.GetActiveDungeonExpBonusPercent(99, 1001, now));
        Check.Equal((byte)0, extStore.GetActiveDungeonExpBonusPercent(0, 1001, now));

        // 2. 进图前投影 N1821（含 1013 公共 + 2004 个人）和 N1822（含激活槽位 0 与 12）
        var prevStore = Client110GuildRuntimeBridge.GuildExtStore;
        try
        {
            Client110GuildRuntimeBridge.GuildExtStore = extStore;
            await using var harness = await CreateGuildSessionAsync(guildId: 99, charId: 1001, grade: 1, ticketItemId: 0);
            var actor = harness.Context.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            harness.Sent.Clear();

            await Client110GuildHallModule.ProjectDungeonGuildBuffsAsync(harness.Context, actor, 1, CancellationToken.None, now);

            var n1821 = harness.Sent.Single(p => p.Opcode == Client110GuildHallPackets.NpcBenefitAllNoticeOpcode);
            var n1822 = harness.Sent.Single(p => p.Opcode == Client110GuildHallPackets.TrainerBuffNoticeOpcode);
            Check.Equal(1080, n1821.Body.Length);
            Check.Equal(16, n1822.Body.Length);
            Check.Equal(1013u, BinaryPrimitives.ReadUInt32LittleEndian(n1821.Body.AsSpan(0, 4)));
            Check.Equal(2004u, BinaryPrimitives.ReadUInt32LittleEndian(n1821.Body.AsSpan(480, 4)));
            Check.Equal((short)10, BinaryPrimitives.ReadInt16LittleEndian(n1821.Body.AsSpan(484, 2)));
            Check.Equal((byte)3, n1822.Body[0]);
            Check.Equal((byte)3, n1822.Body[12]);
        }
        finally
        {
            Client110GuildRuntimeBridge.GuildExtStore = prevStore;
        }

        // 3. 通关结算经验 +10% 校验
        var rate = new LocalDungeonClearExperienceRate(ResourceHash, 1.0m);
        ImmutableArray<uint> totals = [10000u, 0u, 0u, 0u];
        uint basis = LocalDungeonClearExperienceRules.Award(totals, rate, 0);
        uint guildExp = LocalDungeonClearExperienceRules.GuildAward(totals, rate, 0, basis, LocalDungeonClearExperienceRules.GuildClearExpBonusPercent);
        Check.Equal(10000u, basis);
        Check.Equal(1000u, guildExp);
        var proof = new LocalDungeonClearExperienceProof(LocalDungeonClearExperienceRules.Policy, rate, 0, basis + guildExp)
        {
            GuildBonusPercent = LocalDungeonClearExperienceRules.GuildClearExpBonusPercent
        };
        var receipt = new LocalDungeonSettlementReceiptResult(1000, 0, totals, ClearExperienceAward: basis)
        {
            GuildClearExperienceAward = guildExp,
            ClearExperience = proof
        };
        var room = new LocalDungeonRoom(0, 0, 1001, []);
        var testDef = new LocalDungeonDefinition(100, 1, 0, 0, 0, room)
        {
            Rooms = [room],
            ResourceHash = ResourceHash
        };
        LocalDungeonClearExperienceRules.Validate(receipt, LocalDungeonState.Empty with { Definition = testDef });
    }

    private sealed class StubFreeEntryGuildDungeonCatalog(LocalDungeonDefinition def) : ILocalGuildDungeonCatalog
    {
        public bool SupportsConquest => false;
        public bool SupportsFreeEntry => true;
        public LocalGuildDungeonResources Resources => throw new InvalidDataException(LocalGuildDungeonRules.UnavailableConquest);
        public ImmutableArray<LocalDungeonDefinition> Definitions => [def];
        public ImmutableArray<uint> Available(LocalCharacter character) => character.Gameplay.Guild is null ? [] : [def.Id];
        public LocalDungeonDefinition? Get(uint id, LocalCharacter character, byte difficulty, uint seed)
            => id == def.Id && character.Gameplay.Guild is not null ? def with { BasisLevel = character.Level } : null;
        public byte? MinimumEntryLevel(uint id, LocalCharacter character) => character.Gameplay.Guild is null ? null : def.MinimumLevel;
    }

    private sealed class StubGate37DungeonCatalog(ILocalGuildDungeonCatalog guild) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate, byte level) => [];
        public LocalDungeonDefinition? Get(int gate, uint id, byte difficulty) => null;
        public ImmutableArray<uint> AvailableForCharacter(int gate, LocalCharacter character) => gate == LocalGuildDungeonRules.Gate ? guild.Available(character) : [];
        public LocalDungeonDefinition? Get(int gate, uint id, LocalCharacter character, byte difficulty, uint seed, ImmutableArray<ushort> activeQuests, ushort preferredQuest = 0, byte challengeStage = 0, uint? stormLaneRoute = null, bool hellMode = false)
            => gate == LocalGuildDungeonRules.Gate ? guild.Get(id, character, difficulty, seed) : null;
        public byte? MinimumEntryLevel(int gate, uint id, LocalCharacter character) => gate == LocalGuildDungeonRules.Gate ? guild.MinimumEntryLevel(id, character) : null;
        public bool IsQuestDestination(int gate, uint id, LocalQuestDefinition quest) => false;
    }

    private sealed class StubGuildGate37Routes : ILocalTownRoutes
    {
        public int? DungeonGate(ushort town, ushort area) => town == 8 && area == 2 ? LocalGuildDungeonRules.Gate : null;
        public bool IsRoom(ushort town, ushort area) => false;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => true;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => false;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
    }

    private sealed class StubEmblemCompoundCatalog(LocalItemTemplate common, LocalItemTemplate upgraded) : ILocalEmblemCompoundCatalog
    {
        public LocalEmblemCompoundSource? Source(uint id)
            => id == common.TemplateId ? new(common, 1)
             : id == upgraded.TemplateId ? new(upgraded, 2)
             : null;

        public LocalEmblemCompoundDefinition? Recipe(int grade, int count)
        {
            if (grade != 1 || count != 2) return null;
            var pool = new LocalGiftBoxRandomPool(
                1,
                ImmutableArray.Create(
                    new LocalGiftBoxRandomEntry(9000, new LocalGiftBoxReward(common.TemplateId, 1, common)),
                    new LocalGiftBoxRandomEntry(1000, new LocalGiftBoxReward(upgraded.TemplateId, 1, upgraded))));
            var nodes = ImmutableDictionary<uint, LocalEmblemCompoundNode>.Empty
                .Add(999999u, new(null, [pool]))
                .Add(common.TemplateId, new(common, []))
                .Add(upgraded.TemplateId, new(upgraded, []));
            return new(999999u, nodes);
        }
    }

    private sealed class CaptureSearchHandler(Action<string> onName) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = LocalGuildPackets.Read(1445, packet.Body);
            onName(req.Name ?? "");
            return ValueTask.FromResult(new RouteResult("Captured"));
        }
    }

    private sealed class StubCelebrationCommerceCatalog(params LocalNpcOffer[] offers) : ILocalCommerceCatalog
    {
        public bool AllowsAccountCargoPurchaseMaterials => true;
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template)
            => offers.First(o => o.TemplateId == template);
        public LocalNpcOffer ResolveDungeonNpc(LocalCharacter character, LocalDungeonDefinition dungeon, LocalDungeonRoom room, uint npc, uint shop, uint template)
            => throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotSupportedException();
        public ImmutableArray<LocalNpcOffer> NpcPurchaseOffers(LocalCharacter character, uint npc) => [.. offers];
        public uint SalePrice(uint template) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
        public void RequireDisassembler(LocalCharacter character, uint npc) { }
        public void RequireNpc(LocalCharacter character, uint npc) { }
        public void RequireShop(LocalCharacter character, uint npc, uint shop) { }
    }

    private sealed class StubCraftCatalog(LocalItemTemplate weapon, LocalItemTemplate mat) : ILocalEquipmentCraftCatalog
    {
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint template)
            => template == weapon.TemplateId ? new(weapon.TemplateId, ResourceHash, "[weapon]", 12, 100, 1, 4) : null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint template) => null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment, byte currentLevel, LocalEquipmentCraftMethod method)
            => new(1000, mat.TemplateId, 1, 50000, 1, 0, ImmutableDictionary<uint, uint>.Empty) { ResourceHash = ResourceHash };
        public LocalEquipmentCraftQuote QuoteSafeUpgrade(LocalEquipmentCraftEquipmentDefinition equipment, byte currentLevel, LocalEquipmentCraftMethod method)
            => new(1000, mat.TemplateId, 1, 50000, 1, 0, ImmutableDictionary<uint, uint>.Empty) { ResourceHash = ResourceHash };
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment, byte currentLevel)
            => new(0, mat.TemplateId, 1, 50000, 1, 0, ImmutableDictionary<uint, uint>.Empty) { ResourceHash = ResourceHash };
        public void RequireAccess(LocalCharacter character, LocalEquipmentCraftCommand command) { }
        public LocalEquipmentSelectionDefinition? FindSelection(uint template) => null;
    }

    private sealed class StubItemTemplates(params LocalItemTemplate[] templates) : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint templateId) => templates.FirstOrDefault(t => t.TemplateId == templateId);
        public bool BindsOnWear(LocalItemTemplate template) => false;
    }

    private sealed class StubGuildPanelStore(ImmutableArray<LocalGuildDirectoryEntry> entries) : ILocalGuildPanelStore
    {
        public ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot account, CancellationToken token)
            => ValueTask.FromResult<LocalGuildSnapshot?>(null);
        public ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot account, string name, CancellationToken token)
            => ValueTask.FromResult(true);
        public ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, string name, LocalGuildDefinition definition, CancellationToken token)
            => throw new NotSupportedException();
        public ValueTask<LocalGuildDirectoryPage> ReadGuildDirectoryAsync(LocalAccountSnapshot expected, LocalGuildSearch? search, CancellationToken token)
            => ValueTask.FromResult(new LocalGuildDirectoryPage((uint)entries.Length, search?.Page ?? 0, (search?.Page ?? 0) == 0 ? entries : [], []));
        public ValueTask<LocalGuildDirectoryDetail?> FindGuildDetailAsync(LocalAccountSnapshot expected, string name, CancellationToken token)
            => ValueTask.FromResult<LocalGuildDirectoryDetail?>(null);
        public ValueTask<LocalGuildApplicationView> ReadApplicationsAsync(LocalAccountSnapshot account, ushort opcode, CancellationToken token)
            => throw new NotSupportedException();
        public ValueTask<IPreparedGuildApplication> PrepareApplicationAsync(LocalAccountSnapshot account, LocalGuildApplicationCommand command, CancellationToken token, LocalAssetsSnapshot? assets = null)
            => throw new NotSupportedException();
    }

    private static WirePacket EncodeC2S(ushort opcode, ushort seq, byte[] body)
        => PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, body),
            TransportKind.Game,
            PacketDirection.ClientToServer);

    private sealed class GuildTestHarness(GameSession session, RouteContext context, List<WirePacket> sent) : IAsyncDisposable
    {
        public GameSession Session => session;
        public RouteContext Context => context;
        public List<WirePacket> Sent => sent;
        public ValueTask DisposeAsync() => session.DisposeAsync();
    }

    private sealed record SeedStateCommand(params IModuleState[] States) : SessionCommand;
    private sealed record SeedStateOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private static async Task<GuildTestHarness> CreateGuildSessionAsync(
        uint guildId, ushort charId, byte grade, uint ticketItemId)
    {
        var session = new GameSession(16, new TestGuildCelebrationExecutor());
        var membership = new LocalGuildMembership(guildId, "TestGuild", 1, grade);
        var character = new LocalCharacter(charId, 0, "Tester", 0, 110, 1700000000u, 1, DefaultStats, 8, 0, 500, 200, 5, 3, ResourceHash)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Guild = membership,
                Progression = LocalProgressionState.Empty with { Hp = 100, Mp = 100 }
            }
        };
        var account = new LocalAccountSnapshot("cloud:" + charId, session.Id, 1, LocalEntryPhase.TownReady, [character], character);

        var items = ImmutableArray.CreateBuilder<LocalItemAsset>();
        if (ticketItemId != 0)
        {
            var tmpl = new LocalItemTemplate(ticketItemId, LocalItemKind.Stackable, 9, 120, 0, 100, 0, 1, 0xFFFF, ResourceHash);
            items.Add(new LocalItemAsset(Guid.NewGuid(), tmpl, 1, 0, 9, new LocalItemAttributes(0, 0), ImmutableArray.Create(new byte[119]), ImmutableArray<byte>.Empty));
        }
        var assets = new LocalAssetsSnapshot(session.Id, 1, charId, 1, [])
        {
            Items = items.ToImmutable(),
            Gold = 1_000_000
        };
        await session.SubmitAsync(new SeedStateCommand(account, new LocalChannelState(LocalChannelKind.Town, Ready: true), assets));

        var sent = new List<WirePacket>();
        var context = new RouteContext(
            session,
            (frame, _) =>
            {
                sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };
        return new GuildTestHarness(session, context, sent);
    }

    private sealed class TestGuildCelebrationExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedStateCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedStateOutcome([.. seed.States])));

            if (command is LocalGuildCelebrationTicketConsumeCommand consume)
            {
                var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var before = context.Snapshot.Get<LocalAssetsSnapshot>()!;
                var stack = before.Items.FirstOrDefault(i => i.Template.TemplateId == consume.ExpectedTemplateId && i.Count > 0);
                if (stack is null)
                    return ValueTask.FromResult(new CommandEffect("LocalAssets", new LocalAssetsOutcome(LocalAssetsStatus.Rejected, account, before, Reason: "ticket_not_found")));
                var remainingItems = before.Items.Remove(stack);
                var next = before with { Items = remainingItems, Revision = before.Revision + 1 };
                return ValueTask.FromResult(new CommandEffect("LocalAssets", new LocalAssetsOutcome(LocalAssetsStatus.Projected, account, next, Apply: true)));
            }
            throw new NotSupportedException($"Unexpected command {command.GetType().Name}");
        }
    }
}
