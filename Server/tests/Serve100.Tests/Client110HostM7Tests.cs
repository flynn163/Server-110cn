using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110HostM7Tests
{
    private static readonly string SampleHash = new('B', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Host M7 festival_catalog_110.json loads repository data, degrades cleanly when absent, and rejects invalid config",
            FestivalCatalogLoadsRepositoryJsonAndRejectsInvalidConfig);
        yield return ("110CN Host M7 entry C120/C143 projects N108 + N1018 + 13B N2105 once per character without duplicate sync",
            EntryProjectionEmitsN108N1018And13ByteN2105Once);
        yield return ("110CN Host M7 C510 spring package whitelist opens 490708020 with 3B ACK + 188B bag/avatar/pet refresh and rejects unlisted items",
            CashPackageC510SpringWhitelistAnd188ByteRefresh);
        yield return ("110CN cloud C507 action 227 pet skin ticket", CloudPetSkinAction227);
        yield return ("110CN C507 action359 consumes one Arbitrator gauge potion and projects persisted gauge", ArbitratorGaugeAction359);
        yield return ("110CN C44 automatic roar in a dungeon preserves the active quick slot and shared cooldown", QuickSlotRoar);
        yield return ("110CN N528 C507 fatigue limits follow committed uses through rollback, replay and refusal",
            FatigueUsageNotices);
        yield return ("110CN Host M7 C44 potion/pet-feed (10B N103) and C507 item actions (fatigue 11B N36, font, background, mileage, capsule, quest ticket)",
            PotionC44AndItemActionC507Flow);
        yield return ("110CN Host M7 C272 bead enchant (equipment+pet), C1015..1018 spring collect box, C26 disassemble and C430 forge",
            BeadEnchantCollectBoxDisassembleAndForgeFlow);
        yield return ("110CN Host M7 C80(37B)/C205(18B->17/18B)/C81(11B)/C1733(5B)/C1826(6B)/C201/C907/C908(5B)/C237(8B)/C874(10B->6B) and 3B failures",
            CraftQualityEmblemTeleportAndPetEvolutionFlow);
        yield return ("110CN Host M7 C1934(21B) festival lottery emits 5B ACK1934 + 13B N2105 (7B failure) and never mounts 1910/2090",
            FestivalLotteryC1934EndToEndFlow);
        yield return ("110CN Host M7 unlocks native 110CN C510 packages, event 2636, Danjin jar 188B N14, and 110-level capsule",
            Client110NativePackagesNotebookLuckyBoxAndCapsuleFixes);
        yield return ("110CN Host M7 C2039 Danjin jar, ACK4 102 tutorials, 110CN N1363, 188B special worn, Mode0/1 pet & jade, N14 diff",
            Client110SixFixesDanjinC2039TutorialAdventureWearJadeAndDelta);
        yield return ("110CN Host M7 2024 spring lottery, Danjin jar native pool, 110CN enchant beads, C1565 skin & C2154/2155 telemetry",
            Client110Round2SpringLotteryEnchantDanjinSkinAndTelemetryFixes);
        yield return ("110CN Host M7 cloud monitor fixes: archer boxes, 110 damage fonts, 110 beads/quest tickets & 8->40 personal cargo",
            CloudMonitorLiveFixes110Tests);
        yield return ("110CN Host M7 cloud log batch fixes: PreBakal 3-dragon proof, multi-char C1934, C18 colored cubes, C23 Bakal weapon repair, C27 mist gear jar & C2059",
            CloudLogBatchFixes20261126Tests);
        yield return ("110CN Host M7 cloud monitor round-1 fixes: C507 110 fatigue potions, C160 490710867 duplicate show item, C81 110 equipment quality box & C21 special-channel NPC offers",
            CloudMonitorRound1Fixes20261126Tests);
    }

    private static Task CloudLogBatchFixes20261126Tests()
    {
        var hashA = new string('A', 64);
        var hashB = new string('B', 64);
        var charTemplate = new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var gp = new LocalGameplayProfile([], new(0, 13, 0, 0, 156, 156, 0, 100, 80), LocalQuestState.Empty, true);

        // 1) C18 技能耗材支持红/蓝/白/黑/金色共享小晶块及多行扣减，且仅无色(3037)产生战令事件
        var ch = new LocalCharacter(4, 0, "Mage110", 3, 110, 1, 10, charTemplate.Stats, 38, 1, 450, 234, 5, 0, charTemplate.SourceHash)
        { Gameplay = gp };
        var acc = new LocalAccountSnapshot("cloud:4", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [ch], ch);
        var redTpl = new LocalItemTemplate(3033u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, hashA);
        var clearTpl = new LocalItemTemplate(3037u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, hashB);
        var redAsset = new LocalItemAsset(Guid.NewGuid(), redTpl, 50, 0, 363, new(0, 0), new byte[119].ToImmutableArray(), []);
        var clearAsset = new LocalItemAsset(Guid.NewGuid(), clearTpl, 50, 0, 367, new(0, 0), new byte[119].ToImmutableArray(), []);
        var assets = new LocalAssetsSnapshot(acc.OwnerGuid, acc.Epoch, ch.Id, ch.Revision, []) { Items = [redAsset, clearAsset] };
        var room = new LocalDungeonRoom(0, 0, 100006468u, []);
        var def = new LocalDungeonDefinition(100002985u, 0, 0, 0, 0, room) { Rooms = [room], ResourceHash = hashA };
        var run = new LocalDungeonState(acc.OwnerGuid, acc.Epoch, ch.Id, LocalDungeonPhase.Ready, 330, [100002985u], def)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            InitializedRooms = ImmutableHashSet.Create((room.X, room.Y))
        };
        var templates = new SimpleTemplateLookup(new Dictionary<uint, LocalItemTemplate> { [3033u] = redTpl, [3037u] = clearTpl });

        var redCmd = new LocalSkillMaterialConsumeCommand(1, 0, 0, 1, [new(2, 363, 3033u, 2)]);
        var redPlan = LocalSkillMaterialConsumeRules.Plan(acc, assets, redCmd, run, templates);
        LocalSkillMaterialConsumeRules.ValidatePlan(acc, assets, redPlan, templates);
        Check.Equal(48u, LocalItemRules.All(redPlan.Assets).Single(x => x.Slot == 363).Count);
        Check.Equal(0, redPlan.Events(acc, assets, redPlan.Assets).Length);

        var multiCmd = new LocalSkillMaterialConsumeCommand(2, 0, 0, 1, [new(2, 363, 3033u, 1), new(2, 367, 3037u, 2)]);
        var multiPlan = LocalSkillMaterialConsumeRules.Plan(acc, assets, multiCmd, run, templates);
        LocalSkillMaterialConsumeRules.ValidatePlan(acc, assets, multiPlan, templates);
        Check.Equal(1, multiPlan.Events(acc, assets, multiPlan.Assets).Length);

        // 2) C23 装备修理兼容巴卡尔 110 武器（raw119[114..115] = 01 02, BanTransportStone = true）
        var weaponTpl = new LocalItemTemplate(101031109u, LocalItemKind.Weapon, 9, 64, 12, 1, 45, 105, ushort.MaxValue, hashA)
        { WeaponQualification = LocalWeaponQualification.None };
        var bakalRaw = new byte[119];
        bakalRaw[114] = 0x01;
        bakalRaw[115] = 0x02;
        var bakalWeapon = new LocalItemAsset(Guid.NewGuid(), weaponTpl, 1, 0, 49,
            new LocalItemAttributes(991930962u, 40) { BanTransportStone = true }, bakalRaw.ToImmutableArray(), []);
        var repairAssets = new LocalAssetsSnapshot(acc.OwnerGuid, acc.Epoch, ch.Id, ch.Revision, [LocalItemRules.ToWeapon(bakalWeapon)])
        { Gold = 500000 };
        var repairDef = new LocalEquipmentRepairDefinition(101031109u, hashA, 111, 177600, 45, 0.4f);
        var repairCatalog = new SimpleRepairCatalog(repairDef);
        var repaired = LocalEquipmentRepairRules.Plan(acc, repairAssets, new LocalEquipmentRepairCommand(3, 0, 49, ushort.MaxValue, 0, 0), repairCatalog);
        Check.Equal((ushort)45, LocalItemRules.All(repaired).Single(x => x.Slot == 49).Attributes.Durability);
        Check.True(repaired.Gold < repairAssets.Gold, "Bakal weapon repair must charge gold");

        // 3) C1934 多角色账号下 ValidatePlan 仅比对当前选中角色，不受 roster 差异影响
        var altChar = new LocalCharacter(7, 1, "Alt110", 1, 1, 1, 7, charTemplate.Stats, 38, 1, 450, 234, 5, 0, charTemplate.SourceHash)
        { Gameplay = gp };
        var multiAcc = new LocalAccountSnapshot("cloud:1", acc.OwnerGuid, 1, LocalEntryPhase.TownReady, [ch, altChar], ch);
        var ticketTpl = new LocalItemTemplate(490714226u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, hashA)
        { PvfGiftItem = true, AccountCommonInventory = true };
        var prizeTpl = new LocalItemTemplate(490714279u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, hashB)
        { PvfGiftItem = true };
        var midsummerDef = new LocalMidsummer2021Definition(hashA, ticketTpl, 1, 8000, 1000, 0, 2, 100,
            [new(1, 0, prizeTpl, 1)], prizeTpl, 1)
        {
            IsClient110Event2024 = true,
            CategoryWeights = ImmutableDictionary<byte, uint>.Empty.Add(0, 8000).Add(1, 1000).Add(2, 1000),
            ChancePointGains = ImmutableDictionary<byte, byte>.Empty.Add(0, 25).Add(1, 40),
            CompleteRewards = [new(prizeTpl, 1)],
            ResetLimit = 3
        };
        var ticketItem = new LocalItemAsset(Guid.NewGuid(), ticketTpl, 5, LocalItemRules.CommonInventoryLocation, 0, new(0, 0), new byte[119].ToImmutableArray(), []);
        var summerAssets = new LocalAssetsSnapshot(multiAcc.OwnerGuid, multiAcc.Epoch, ch.Id, ch.Revision, []) { Items = [ticketItem] };
        var summerCatalog = new StubMidsummerCatalog(midsummerDef);
        var summerPlan = LocalMidsummer2021Rules.Plan(multiAcc, summerAssets, new(1, 0), summerCatalog, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), _ => 0u);
        var scopedCurrent = multiAcc with { Characters = [ch] };
        LocalMidsummer2021Rules.ValidatePlan(scopedCurrent, summerAssets, summerPlan);

        // 4) C2059 已纳入 110CN 静默观测列表
        Check.True(Client110BridgeModule.ObservedNoReplyOpcodes.Contains((ushort)2059), "C2059 must be silently observed");

        // 5) 真实 110CN PVF 存在时，验证星辰百变装备兑换券袖珍罐(10353041) 解析成功
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            using var provider = new PvfResourceProvider(pvfPath, clientProfilePath: profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var lottery = new LocalPvfLotteryCatalog(provider);
            lottery.Prepare([10353041u]);
            Check.True(lottery.FindLottery(10353041u) is not null, "10353041 mist gear jar must be prepared cleanly");
        }

        return Task.CompletedTask;
    }

    private static Task CloudMonitorRound1Fixes20261126Tests()
    {
        var hashA = new string('A', 64);
        var hashB = new string('B', 64);
        var charTemplate = new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var gp = new LocalGameplayProfile([], new(0, 13, 0, 0, 100, 156, 20261126, 100, 80), LocalQuestState.Empty, true);
        var ch110 = new LocalCharacter(17, 0, "Slayer110", 0, 110, 1, 10, charTemplate.Stats, 38, 1, 450, 234, 5, 0, charTemplate.SourceHash)
        { Gameplay = gp };
        var acc = new LocalAccountSnapshot("cloud:9", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [ch110], ch110);

        // 1) C81 装备品级调整箱支持 110 级史诗/巴卡尔融合武器（raw119[114..115] 非零 + Epic110Options）且保留扩展字节
        var boxTpl = new LocalItemTemplate(15u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, hashA);
        var weapon110Tpl = new LocalItemTemplate(101031109u, LocalItemKind.Weapon, 9, 64, 12, 1, 45, 105, ushort.MaxValue, hashB)
        { WeaponQualification = LocalWeaponQualification.None };
        var raw110 = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(raw110.AsSpan(6), 100u);
        raw110[114] = 0x01;
        raw110[115] = 0x02;
        var epic110Options = new LocalEpic110OptionState(OptionExp: 24000, Option0: 1, Option1: 2, Option2: 3, Option3: 4);
        var boxItem = new LocalItemAsset(Guid.NewGuid(), boxTpl, 5, 0, 65, new(0, 0), new byte[119].ToImmutableArray(), []);
        var weaponItem = new LocalItemAsset(Guid.NewGuid(), weapon110Tpl, 1, 0, 49,
            new(100, 45) { BanTransportStone = true, Epic110Options = epic110Options }, raw110.ToImmutableArray(), []);
        var assets = new LocalAssetsSnapshot(acc.OwnerGuid, acc.Epoch, ch110.Id, ch110.Revision, [LocalItemRules.ToWeapon(weaponItem)]) { Items = [boxItem] };
        var qualityCatalog = new SimpleQualityBoxCatalog(boxTpl, weapon110Tpl);
        var qualityPlan = LocalQualityBoxRules.Plan(acc, assets, new(1, 49, weapon110Tpl.TemplateId, 65, 0) { TargetList = 0 },
            qualityCatalog, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 12345u);
        var updatedWeapon = LocalItemRules.All(qualityPlan.Assets).Single(x => x.InstanceId == weaponItem.InstanceId);
        Check.Equal(12345u, updatedWeapon.Attributes.QualitySeed);
        Check.Equal((byte)0x01, updatedWeapon.Raw119[114]);
        Check.Equal((byte)0x02, updatedWeapon.Raw119[115]);
        Check.True(updatedWeapon.Attributes.Epic110Options == epic110Options, "C81 must preserve Epic110Options");

        // 2) C507 110 级角色可正常使用 MaximumLevel=110 的疲劳药
        var fatigueTpl = new LocalItemTemplate(490711272u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, hashA)
        { PvfGiftItem = true };
        var fatigueDef = new LocalFatigueItemDefinition(fatigueTpl, 10, 110, 1000, null, ["village", "seria room"]) { DailyLimit = 3 };
        var fatigueItem = new LocalItemAsset(Guid.NewGuid(), fatigueTpl, 5, 0, 70, new(0, 0), new byte[119].ToImmutableArray(), []);
        var fatigueAssets = new LocalAssetsSnapshot(acc.OwnerGuid, acc.Epoch, ch110.Id, ch110.Revision, []) { Items = [fatigueItem] };
        var towns = new SimpleReadyTownRoutes();
        long nowMs = new DateTimeOffset(2026, 11, 26, 15, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var fatiguePlan = LocalFatigueItemRules.Plan(acc, fatigueAssets, new(2, 70, 0), fatigueDef, towns, nowMs);
        Check.Equal((ushort)110, fatiguePlan.Character.Gameplay.Progression.Fatigue);

        // 3) 真实 110CN PVF 存在时，验证 490710867 礼盒 + 110CN 全系列疲劳药均可解析成功
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            using var provider = new PvfResourceProvider(pvfPath, clientProfilePath: profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var giftCatalog = new LocalPvfGiftBoxCatalog(provider);
            giftCatalog.Prepare([490710867u]);
            Check.True(giftCatalog.Get(490710867u) is not null, "490710867 gift box with duplicate booster message show item must prepare cleanly");

            var items = new LocalPvfItemTemplates(provider);
            foreach (uint fatigueId in new[] { 490711271u, 490711272u, 490714031u, 2600026u, 490708747u })
            {
                var def = items.GetFatigueItem(fatigueId);
                Check.True(def is not null, $"110CN fatigue item {fatigueId} must lazy-prepare cleanly");
                Check.Equal((byte)110, def!.MaximumLevel);
                Check.True(def.UsablePlaces.Contains("village") && def.UsablePlaces.Contains("seria room"),
                    $"110CN fatigue item {fatigueId} must allow village and seria room");
            }
        }

        // 4) C27 袖珍罐奖励编码：支持消耗品栏 (65..120)、快捷栏 (3..8) 与材料/副职业栏 (121..374) 的 Stackable 奖励，拒绝非法槽位
        var stackableReward = new LocalItemAsset(Guid.NewGuid(), fatigueTpl, 1, 0, 65, new(0, 0), new byte[119].ToImmutableArray(), []);
        var consumableView = LocalEquipmentSelectionPackets.CommerceView(LocalAssetsModule.ItemView(stackableReward));
        var quickSlotView = consumableView with { Slot = 3 };
        var materialView = consumableView with { Slot = 121 };
        var equipTabView = consumableView with { Slot = 10 };
        Check.Equal(195, Client110MallGiftPackets.LotteryAccepted188(65, consumableView, material: true).Length);
        Check.Equal(195, Client110MallGiftPackets.LotteryAccepted188(65, quickSlotView, material: true).Length);
        Check.Equal(195, Client110MallGiftPackets.LotteryAccepted188(65, materialView, material: true).Length);
        Check.Equal(195, Client110MallGiftPackets.LotteryAccepted188(65, equipTabView, material: false).Length);
        Check.Throws<ProtocolException>(() => Client110MallGiftPackets.LotteryAccepted188(65, equipTabView, material: true));
        Check.Throws<ProtocolException>(() => Client110MallGiftPackets.LotteryAccepted188(65, consumableView, material: false));

        return Task.CompletedTask;
    }

    private sealed class SimpleQualityBoxCatalog(LocalItemTemplate source, LocalItemTemplate target) : ILocalQualityBoxCatalog
    {
        public LocalItemTemplate? Source(uint id) => id == source.TemplateId ? source : null;
        public LocalItemTemplate? Target(uint id) => id == target.TemplateId ? target : null;
    }

    private sealed class SimpleReadyTownRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => true;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => true;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
    }

    private sealed class SimpleTemplateLookup(IReadOnlyDictionary<uint, LocalItemTemplate> items) : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template) => items.TryGetValue(template, out var value) ? value : null;
    }

    private sealed class SimpleRepairCatalog(LocalEquipmentRepairDefinition def) : ILocalCommerceCatalog
    {
        public LocalEquipmentRepairDefinition? FindRepair(uint template) => template == def.TemplateId ? def : null;
        public void RequireRepair(LocalCharacter character, uint sourceContext) { }
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotSupportedException();
        public uint SalePrice(uint template) => throw new NotSupportedException();
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => throw new NotSupportedException();
        public void RequireNpc(LocalCharacter character, uint npc) => throw new NotSupportedException();
    }

    private static Task CloudMonitorLiveFixes110Tests()
    {
        var hashA = new string('A', 64);
        var hashB = new string('B', 64);

        // 1) Archer (Job=16) random & raid gift box eligibility via LocalItemRules.PermitsJob
        var archer = new LocalCharacter(1, 0, "Archer110", 16, 110, 0, 0,
            new(ImmutableDictionary<string, long>.Empty), 38, 1, 450, 234, 5, 0, hashA)
        { Gameplay = LocalGameplayProfile.Empty with { Initialized = true } };
        var boxTpl = new LocalItemTemplate(490799001u, LocalItemKind.Stackable, 65, 120,
            ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, hashA) { PvfGiftItem = true };
        var rewardTpl = new LocalItemTemplate(490799002u, LocalItemKind.Stackable, 65, 120,
            ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, hashB) { PvfGiftItem = true };
        var boxAsset = new LocalItemAsset(Guid.NewGuid(), boxTpl, 1, 0, 65, new(0, 0), new byte[119].ToImmutableArray(), []);
        var account = new LocalAccountSnapshot("local", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [archer], archer)
        {
            Cera = 10000
        };
        var assets = new LocalAssetsSnapshot(account.OwnerGuid, 1, archer.Id, archer.Revision, [])
        {
            Items = [boxAsset],
            BagExpansion = 24,
            PersonalCargoCapacity = 8,
            Cera = 10000
        };
        var randomDef = new LocalGiftBoxDefinition(boxTpl, -1, [])
        {
            RandomUse = true,
            RandomPools = [new(1, [new(100, new(rewardTpl.TemplateId, 1, rewardTpl))]) { UsableJobs = ushort.MaxValue }]
        };
        var randomPlan = LocalGiftBoxRules.Plan(account, assets, 65, [], randomDef, DateTimeOffset.UtcNow, random: _ => 0);
        Check.True(LocalItemRules.All(randomPlan.Assets).Any(i => i.Template.TemplateId == rewardTpl.TemplateId),
            "Archer (Job=16) must be able to open all-job random gift box");

        var legacyOnlyDef = new LocalGiftBoxDefinition(boxTpl, -1, [])
        {
            RandomUse = true,
            RandomPools = [new(1, [new(100, new(rewardTpl.TemplateId, 1, rewardTpl))]) { UsableJobs = 1 }]
        };
        Check.Throws<InvalidDataException>(() => LocalGiftBoxRules.Plan(account, assets, 65, [], legacyOnlyDef, DateTimeOffset.UtcNow, random: _ => 0));

        // 2) 110CN Damage font supports high skin IDs (>= 2) and > 64 owned skins
        Check.True(LocalDamageFontRules.SupportedSkin(500), "110CN damage font must accept skin IDs >= 2");
        Check.True(!LocalDamageFontRules.SupportedSkin(1), "Default skin 1 must remain reserved");
        var fontState = new LocalDamageFontState([500u, 501u], 500u);
        LocalDamageFontRules.ValidateState(fontState);

        // 3) 110CN Enchant bead allows 110 metadata tags, maximum level and new card categories while keeping 100-cap strict
        const string bead110 = """
            [name]
            `110宝珠`
            [usable job]
            `[all]`
            [/usable job]
            [minimum level]
            1
            [maximum level]
            110
            [stackable type]
            `[enchant waste]` 0
            [monster card id]
            490799010
            [/monster card id]
            [fatiguetime monthly delete]
            [usable first growtype]
            1
            """;
        const string card110 = """
            [name]
            `110卡片`
            [stackable type]
            `[material expert job]` 1
            [item category]
            `ENUM_ITEM_CATEGORY_CUSTOM_110`
            [/item category]
            [string data]
            `desc` `[weapon]`
            [/string data]
            """;
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftCatalog.ParseEnchant(490799009u, bead110, hashA, card110, hashB, isClient110: false));
        var parsedBead110 = LocalEquipmentCraftCatalog.ParseEnchant(490799009u, bead110, hashA, card110, hashB, isClient110: true);
        Check.Equal(490799010u, parsedBead110.CardTemplateId);
        Check.True(parsedBead110.EquipmentTypes.Contains("[weapon]"));

        // 4) 110CN Quest ticket allows new usable place, impossible contents & metadata tags while keeping 100-cap strict
        const string ticket110 = """
            [name]
            `110任务完成券`
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[etc]` 1
            [action type]
            `[third awaken clear]` 0 1
            [/action type]
            [action usable place]
            `[village]` `[seria room]` `[raid channel]`
            [/action usable place]
            [impossible contents]
            `new_110_restriction`
            [/impossible contents]
            [custom 110 tag]
            1
            """;
        Check.Throws<InvalidDataException>(() => LocalQuestTicketResources.Parse(490799020u, ticket110, hashA, isClient110: false));
        var parsedTicket110 = LocalQuestTicketResources.Parse(490799020u, ticket110, hashA, isClient110: true);
        Check.True(parsedTicket110.UnsupportedReason is null, "110CN quest ticket must parse cleanly without UnsupportedReason");

        // 5) Personal cargo 8->40 first-step purchase (100064) succeeds and validates transition
        var cargoOffer = new LocalCashOffer(100064, 57, 1, 500) { TargetPersonalCargoCapacity = 40 };
        var expanded = LocalCashCargoRules.PlanPurchase(account, assets, cargoOffer);
        Check.Equal((ushort)40, expanded.PersonalCargoCapacity);
        Check.Equal(9500L, expanded.Cera);
        LocalCashCargoRules.ValidateTransition(account, assets, archer, expanded);

        return Task.CompletedTask;
    }

    private static Task FestivalCatalogLoadsRepositoryJsonAndRejectsInvalidConfig()
    {
        string repoDataDir = Path.Combine(Program.Root, "Data", "110CN");
        Check.True(Directory.Exists(repoDataDir), "Server/Data/110CN directory must exist");
        Check.True(File.Exists(Path.Combine(repoDataDir, Client110FestivalCatalog.FileName)),
            "Server/Data/110CN/festival_catalog_110.json must exist");

        var catalog = Client110FestivalCatalog.LoadFromDirectory(repoDataDir);
        Check.Equal(Client110FestivalCatalog.SupportedSchemaVersion, catalog.SchemaVersion);
        Check.True(!catalog.IsEmpty, "Repository festival_catalog_110.json must not be empty");
        Check.True(!catalog.LocalTestCommandsEnabled, "localTestCommandsEnabled must default to false for production safety");

        var activeEvents = catalog.GetActiveEventIds();
        Check.True(activeEvents.Contains(Client110FestivalItemsPackets.FestivalLotteryEventId),
            "Active events must include 110CN festival lottery event 2599");
        Check.True(activeEvents.Contains((ushort)2636),
            "Active events must include Danjin notebook event 2636");
        Check.True(catalog.IsCollectBoxEnabled(10), "Spring collect box index 10 must be enabled");

        Check.True(catalog.IsSpringPackageAllowed(490708020u), "Spring package 490708020 must be whitelisted");
        Check.True(catalog.IsSpringPackageAllowed(490708021u), "Spring package 490708021 must be whitelisted");
        for (uint tierId = 490708001u; tierId <= 490708019u; tierId++)
        {
            Check.True(catalog.IsSpringPackageAllowed(tierId), $"Spring multi-buy box {tierId} must be whitelisted");
        }
        Check.True(catalog.TryGetSpringPackage(490708020u, out var pkg) && pkg is not null && pkg.Name.Length > 0,
            "TryGetSpringPackage must return entry metadata");

        // Missing directory degrades cleanly to Empty.
        string baseWork = string.IsNullOrWhiteSpace(Program.Work) ? Path.GetTempPath() : Program.Work;
        string missingDir = Path.Combine(baseWork, "missing-m7-festival-" + Guid.NewGuid().ToString("N"));
        var emptyCatalog = Client110FestivalCatalog.LoadFromDirectory(missingDir);
        Check.True(ReferenceEquals(Client110FestivalCatalog.Empty, emptyCatalog) && emptyCatalog.IsEmpty,
            "Missing directory must degrade to Empty");

        // Invalid configs fail closed with InvalidDataException.
        const string validJson = """
            {
              "schemaVersion": 1,
              "enabledEvents": [
                { "eventId": 2599, "code": "lottery", "name": "Lottery", "enabled": true }
              ],
              "springPackages": [
                { "templateId": 490708020, "name": "Spring", "category": "spring_package", "description": "desc", "contents": [] }
              ],
              "collectBoxIds": [10],
              "localTestCommandsEnabled": false
            }
            """;
        Check.Equal(1, Client110FestivalCatalog.Parse(validJson).SpringPackages.Length);

        foreach (string invalid in new[]
        {
            validJson.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2", StringComparison.Ordinal),
            validJson.Replace("\"eventId\": 2599", "\"eventId\": 0", StringComparison.Ordinal),
            validJson.Replace("\"collectBoxIds\": [10]", "\"collectBoxIds\": [0]", StringComparison.Ordinal),
            validJson.Replace("\"collectBoxIds\": [10]", "\"collectBoxIds\": [10, 10]", StringComparison.Ordinal),
            validJson.Replace(
                "{ \"eventId\": 2599, \"code\": \"lottery\", \"name\": \"Lottery\", \"enabled\": true }",
                "{ \"eventId\": 2599, \"code\": \"a\", \"name\": \"A\", \"enabled\": true }, { \"eventId\": 2599, \"code\": \"b\", \"name\": \"B\", \"enabled\": true }",
                StringComparison.Ordinal),
            validJson.Replace(
                "{ \"templateId\": 490708020, \"name\": \"Spring\", \"category\": \"spring_package\", \"description\": \"desc\", \"contents\": [] }",
                "{ \"templateId\": 490708020, \"name\": \"A\", \"category\": \"spring_package\", \"description\": \"d\", \"contents\": [] }, { \"templateId\": 490708020, \"name\": \"B\", \"category\": \"spring_package\", \"description\": \"d\", \"contents\": [] }",
                StringComparison.Ordinal),
            "{ malformed"
        })
        {
            Check.Throws<InvalidDataException>(() => Client110FestivalCatalog.Parse(invalid));
        }

        // File size > 2 MiB must be rejected.
        string tempDir = Path.Combine(baseWork, "oversize-m7-festival-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string oversizedPath = Path.Combine(tempDir, Client110FestivalCatalog.FileName);
            File.WriteAllBytes(oversizedPath, new byte[Client110FestivalCatalog.MaxTableFileBytes + 1]);
            Check.Throws<InvalidDataException>(() => Client110FestivalCatalog.LoadFromDirectory(tempDir));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }

        return Task.CompletedTask;
    }

    private static async Task EntryProjectionEmitsN108N1018And13ByteN2105Once()
    {
        // Production resolves this file next to the executable, even with a separate --root.
        var catalog = Client110FestivalCatalog.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "Data", "110CN"));
        Check.True(!catalog.IsEmpty, "Host output must include the 110CN festival catalog");
        var beadItem = Harness.MakeStackable(slot: 65, templateId: 490708100u, count: 1u);
        var collectBoxState = new LocalCollectBoxState(
            Selected: 10,
            Beads: [new LocalCollectBoxBead(10, 0, beadItem)]);
        var summerState = new LocalMidsummer2021State(ClaimedMask: 0x0002u, Chance: 1, CompleteClaimed: false);

        await using var harness = await Harness.CreateAsync(
            catalog: catalog,
            collectBox: collectBoxState,
            summerState: summerState);

        // 1) Client110Bridge == false emits nothing extra.
        var legacyRes = await harness.DispatchAsync(120, [], seq: 1, client110Bridge: false);
        Check.Equal("LocalEntryTownReady", legacyRes.Outcome);
        Check.Equal(0, harness.Sent.Count);

        // 2) First Client110Bridge == true C120 projects N108 + N1018 + 13B N2105.
        var bridgeRes = await harness.DispatchAsync(120, [], seq: 2, client110Bridge: true);
        Check.Equal("LocalEntryTownReady", bridgeRes.Outcome);

        var n108 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110FestivalItemsPackets.EventVisibilityOpcode);
        var activeIds = catalog.GetActiveEventIds();
        var expectedEvents = activeIds.Concat(Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds).Distinct().ToArray();
        int paramOffset = 2 + 15 * expectedEvents.Length;
        bool attendance = expectedEvents.Contains(Client110AttendanceEventPackets.DailyAttendanceEventId);
        byte expectedParams = attendance ? (byte)2 : (byte)1;
        Check.Equal(paramOffset + 1 + expectedParams * Client110FestivalItemsPackets.EventParamEntryBytes, n108.Body.Length);
        Check.Equal(expectedParams, n108.Body[paramOffset]);
        Check.Equal(Client110FestivalItemsPackets.AuctionCooldownEventId,
            BinaryPrimitives.ReadUInt16LittleEndian(n108.Body.AsSpan(paramOffset + 1)));
        if (attendance)
            Check.Equal(Client110AttendanceEventPackets.DailyAttendanceEventId, BinaryPrimitives.ReadUInt16LittleEndian(
                n108.Body.AsSpan(paramOffset + 1 + Client110FestivalItemsPackets.EventParamEntryBytes)));
        Check.Equal((ushort)expectedEvents.Length, BinaryPrimitives.ReadUInt16LittleEndian(n108.Body));
        Check.Equal(Client110FestivalItemsPackets.FestivalLotteryEventId, BinaryPrimitives.ReadUInt16LittleEndian(n108.Body.AsSpan(2)));
        Check.Equal(1, Enumerable.Range(0, expectedEvents.Length).Count(index =>
            BinaryPrimitives.ReadUInt16LittleEndian(n108.Body.AsSpan(2 + 15 * index)) == Client110FestivalItemsPackets.ExchangePaymentItemEventId));
        Check.Equal(1, Enumerable.Range(0, expectedEvents.Length).Count(index =>
            BinaryPrimitives.ReadUInt16LittleEndian(n108.Body.AsSpan(2 + 15 * index)) == Client110DumplingHouseState.EventId));

        var n1018List = harness.Sent.Where(p => p.Class == 0 && p.Opcode == Client110FestivalItemsPackets.CollectBoxNoticeOpcode).ToArray();
        Check.Equal(catalog.CollectBoxIds.Length, n1018List.Length);
        var n1018 = n1018List.Single(p => p.Body[0] == 10);
        Check.Equal((byte)10, n1018.Body[0]); // box index
        Check.Equal((byte)1, n1018.Body[1]);  // selected
        Check.Equal((byte)1, n1018.Body[6]);  // permanent/enabled
        Check.Equal((byte)1, n1018.Body[7]);  // 1 bead
        Check.Equal(490708100u, BinaryPrimitives.ReadUInt32LittleEndian(n1018.Body.AsSpan(8)));

        var n2105 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110FestivalItemsPackets.FestivalLotteryNoticeOpcode);
        Check.Equal(Client110FestivalItemsPackets.FestivalLotteryNoticeBytes, n2105.Body.Length);
        Check.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(n2105.Body));
        Check.Equal((byte)1, n2105.Body[4]);
        Check.Equal(0x0002, BinaryPrimitives.ReadInt32LittleEndian(n2105.Body.AsSpan(5)));
        Check.Equal((byte)0, n2105.Body[9]);
        Check.Bytes([0, 0, 0], n2105.Body.AsSpan(10, 3).ToArray());
        var card = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110FestivalItemsPackets.CardLotteryNoticeOpcode);
        Check.Equal(79, card.Body.Length);

        // 3) Repeated C143 for the same character does not duplicate entry projections.
        harness.ClearSent();
        var secondRes = await harness.DispatchAsync(143, [], seq: 3, client110Bridge: true);
        Check.Equal("LocalEntryTownReady", secondRes.Outcome);
        Check.Equal(0, harness.Sent.Count);
    }

    private static async Task CashPackageC510SpringWhitelistAnd188ByteRefresh()
    {
        var catalog = Client110FestivalCatalog.LoadFromDirectory(Path.Combine(Program.Root, "Data", "110CN"));
        var springBox = Harness.MakeStackable(slot: 65, templateId: 490708020u, count: 1u);
        var unlistedItem = Harness.MakeStackable(slot: 66, templateId: 9999991u, count: 1u);
        var fullBagPackage = Harness.MakeStackable(slot: 112, templateId: 490713193u, count: 1u);

        await using var harness = await Harness.CreateAsync(
            catalog: catalog,
            initialItems: [springBox, unlistedItem, fullBagPackage],
            clock: () => DateTimeOffset.Parse("2026-11-23T12:00:00+08:00"));

        // 1) Opening unlisted item via C510 is rejected with 3B ACK before hitting domain executor.
        byte[] c510Unlisted = new PacketWriter(8).U16(66).U8(0).Raw(new byte[5]).Bytes(); // includes block zero padding
        var rejectRes = await harness.DispatchAsync(510, c510Unlisted, seq: 10);
        Check.Equal("Client110CashPackageRejected", rejectRes.Outcome);
        Check.True(harness.LastCommand is null, "Unlisted C510 package must be blocked before command submission");
        var rejectAck = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 510);
        Check.Equal(3, rejectAck.Body.Length);
        Check.Bytes(Client110FestivalItemsPackets.Rejected3B(4), rejectAck.Body);

        // 2) Opening whitelisted 490708020 emits 3B ACK510 + 188B N13(list=0) + 188B N13(list=1 avatar) + 188B N13(list=7 pet) + N105.
        harness.ClearSent();
        byte[] c510Spring = new PacketWriter(3).U16(65).U8(0).Bytes();
        var openRes = await harness.DispatchAsync(510, c510Spring, seq: 11);
        Check.Equal("Client110CashPackagePackageOpened", openRes.Outcome);
        Check.True(harness.LastCommand is LocalCashPackageOpenCommand { Slot: 65 });

        var ack510 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 510);
        Check.Bytes(LocalCommercePackets.CashPackageOpened(65), ack510.Body);
        Check.Bytes([1, 0x34, 0x9c, 0x3f, 0x1d, 1, 0, 0],
            harness.Sent.Single(p => p.Class == 0 && p.Opcode == 528).Body);

        var n14Bag0 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        ushort bag0DeltaCount = BinaryPrimitives.ReadUInt16LittleEndian(n14Bag0.Body.AsSpan(1));
        Check.Equal((ushort)2, bag0DeltaCount); // cleared slot 65 + granted slot 75
        Check.Equal(3 + bag0DeltaCount * Client110AssetsPackets.ItemRowBytes, n14Bag0.Body.Length);

        var n13Packets = harness.Sent.Where(p => p.Class == 0 && p.Opcode == 13).ToList();
        var avatarBag = n13Packets.Single(p => p.Body[0] == 1);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(avatarBag.Body.AsSpan(3)));
        // 5B header + 188B core + 4B(0 sockets) + 4B(0 colors) + 4B(option) = 205B
        Check.Equal(5 + Client110AssetsPackets.ItemRowBytes + 12, avatarBag.Body.Length);

        var petBag = n13Packets.Single(p => p.Body[0] == 7);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(petBag.Body.AsSpan(1)));
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, petBag.Body.Length);

        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 105), "Pet grant from spring package must emit N105");
        Check.True(!harness.Sent.Any(p => p.Class == 0 && p.Opcode == 488), "Special container grants must not emit redundant N488 popup notice");

        // 3) Opening whitelisted 490713193 when inventory is full emits ACK510(error=4) + N12 Chinese notice.
        harness.ClearSent();
        byte[] c510FullBag = new PacketWriter(3).U16(112).U8(0).Bytes();
        var fullRes = await harness.DispatchAsync(510, c510FullBag, seq: 12);
        Check.Equal("Client110CashPackageRejected", fullRes.Outcome);
        var fullAck = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 510);
        Check.Bytes(Client110FestivalItemsPackets.Rejected3B(4), fullAck.Body);
        var fullNotice = harness.Sent.Single(p => p.Class == 0 && p.Opcode == LocalServerNoticePackets.Opcode);
        Check.Bytes(LocalServerNoticePackets.Announcement(LocalCommerceModule.GiftFailureMessage(LocalGiftFailure.Inventory)), fullNotice.Body);
    }

    private static async Task CloudPetSkinAction227()
    {
        var source = Harness.MakeStackable(slot: 3, templateId: 490703887u, count: 1);
        source = source with { Template = source.Template with { WornSlot = ushort.MaxValue } };
        await using var harness = await Harness.CreateAsync(initialItems: [source],
            preparePetSkin: id => Check.Equal(490703887u, id));
        var body = Convert.FromHexString("03000000000000E30000000000000000000000");
        var result = await harness.DispatchAsync(507, body, seq: 51);
        Check.Equal("LocalAuraSkinUsed", result.Outcome);
        Check.Bytes(Convert.FromHexString("01030000E3000000"), harness.Sent.First().Body);
        Check.True(harness.LastCommand is LocalAuraSkinCommand { Source: 3, Target: 33 });
        var petWorn = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body.Length == 3 + 2 * 188);
        Check.Equal((byte)3, petWorn.Body[0]);
        Check.Equal((byte)33, petWorn.Body[3 + 188]);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0));

        harness.ClearSent();
        body[15] = 1;
        var rejected = await harness.DispatchAsync(507, body, seq: 52);
        Check.Equal("LocalPetSkinRejected", rejected.Outcome);
        Check.Bytes(Convert.FromHexString("000000030000E3000000"), harness.Sent.Single().Body);
    }

    private static async Task ArbitratorGaugeAction359()
    {
        const uint item = 490714019;
        const string script = """
            [name]
            `Arbitrator gauge potion`
            [grade]
            1
            [rarity]
            3
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[etc]` 0
            [action type]
            `[arbitrator gauge up]` 100
            [/action type]
            [action usable place]
            `[village]` `[seria room]` `[dont use assult]`
            [/action usable place]
            [fatiguetime monthly delete]
            """;
        var template = LocalPvfGiftItemTemplates.Parse(item, false, script, SampleHash);
        var catalog = new LocalPvfPotionCatalog();
        Check.True(catalog.Prepare(template, script, isClient110: true));
        Check.Throws<InvalidDataException>(() => LocalPvfPotionCatalog.Parse(template,
            script.Replace("`[arbitrator gauge up]` 100", "`[arbitrator gauge up]` 101", StringComparison.Ordinal), isClient110: true));
        var source = Harness.MakeStackable(4, item, 2) with { Template = template };
        if(LocalFixedExpirationPolicy.EffectiveMonthlyDeletion(template))
        {
            long expiry = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds();
            byte[] raw = source.Raw119.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(56), checked((uint)expiry));
            source = source with { Attributes = source.Attributes with { ExpiresAt = expiry }, Raw119 = raw.ToImmutableArray() };
        }
        var store = new ArbitratorPotionStore();
        await using var harness = await Harness.CreateAsync(initialItems: [source], potionCatalog: catalog, potionStore: store, arbitratorGauge: 42);
        byte[] body = Convert.FromHexString("04000000000000670100000000000000000000");
        byte[] bad = (byte[])body.Clone();
        bad[11] = 1;
        var refused = await harness.DispatchAsync(507, bad, seq: 1324);
        Check.Equal("Client110ArbitratorGaugeRejected", refused.Outcome);
        Check.True(!harness.Sent.Any(p => p.Opcode is 2441 or 488), "Invalid arguments must not report a full gauge");
        Check.Equal(42, LocalArbitratorGaugeRules.Read(store.Account.Selected!.Gameplay));
        Check.Equal(2u, store.CurrentAssets.Items.Single().Count);

        store.FailPreparationOnce = true;
        await AssertRollbackAsync();
        Check.True(!store.FailPreparationOnce);
        store.FailCommitOnce = true;
        await AssertRollbackAsync();
        Check.True(!store.FailCommitOnce);

        harness.ClearSent();
        var first = await harness.DispatchAsync(507, body, seq: 1325);
        Check.Equal("Client110ArbitratorGaugeUsed", first.Outcome);
        Check.Bytes(Convert.FromHexString("0104000067010000"), harness.Sent[0].Body);
        Check.True(harness.Sent.Select(packet => packet.Opcode).SequenceEqual(new ushort[] { 507, 13, 2441 }));
        Check.Equal(142u, BinaryPrimitives.ReadUInt32LittleEndian(harness.Sent[^1].Body));
        Check.Equal(142, LocalArbitratorGaugeRules.Read(store.Account.Selected!.Gameplay));
        Check.Equal(1u, store.CurrentAssets.Items.Single().Count);

        harness.ClearSent();
        Check.Equal("Client110ArbitratorGaugeReplay", (await harness.DispatchAsync(507, body, seq: 1325)).Outcome);
        Check.Equal((byte)0, harness.Sent[0].Body[0]);
        Check.Equal(142u, BinaryPrimitives.ReadUInt32LittleEndian(harness.Sent.Single(packet => packet.Opcode == 2441).Body));
        harness.ClearSent();
        Check.Equal("Client110ArbitratorGaugeRejected", (await harness.DispatchAsync(507, body, seq: 1326)).Outcome);
        Check.True(harness.Sent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[] { (1, 507), (0, 2441), (0, 488) }),
            "At 100% show the current gauge and explain why the potion was not used");
        Check.Bytes(Convert.FromHexString("00000004000067010000"), harness.Sent[0].Body);
        Check.Bytes(Convert.FromHexString("8E000000"), harness.Sent[1].Body);
        var notice = harness.Sent[2].Body;
        Check.Equal((byte)0, notice[0]);
        Check.Equal(notice.Length - 5, BinaryPrimitives.ReadInt32LittleEndian(notice.AsSpan(1)));
        Check.Equal("仲裁者的天平已达到100%，请先通关均衡仲裁者。药剂未消耗。", System.Text.Encoding.GetEncoding(936).GetString(notice, 5, notice.Length - 5));
        Check.Equal(1u, store.CurrentAssets.Items.Single().Count);
        Check.Equal(142, LocalArbitratorGaugeRules.Read(store.Account.Selected!.Gameplay));

        async Task AssertRollbackAsync()
        {
            var accountBefore = store.Account;
            var assetsBefore = store.CurrentAssets;
            harness.ClearSent();
            var failed = await harness.DispatchAsync(507, body, seq: 1325);
            Check.Equal("Client110ArbitratorGaugePersistenceFailure", failed.Outcome);
            var ack = harness.Sent.Single();
            Check.Equal((ushort)507, ack.Opcode);
            Check.Bytes(Convert.FromHexString("00000004000067010000"), ack.Body);
            Check.True(ReferenceEquals(accountBefore, store.Account));
            Check.True(ReferenceEquals(assetsBefore, store.CurrentAssets));
            Check.Equal(42, LocalArbitratorGaugeRules.Read(store.Account.Selected!.Gameplay));
            Check.Equal(2u, store.CurrentAssets.Items.Single().Count);
        }
    }

    private sealed class ArbitratorPotionStore : ILocalAssetsStore
    {
        private readonly Client110BakalRaidTests.InMemoryBakalMailStore _inner = new();
        public bool FailPreparationOnce { get; set; }
        public bool FailCommitOnce { get; set; }
        public LocalAccountSnapshot Account => _inner.Account;
        public LocalAssetsSnapshot CurrentAssets => _inner.CurrentAssets;

        public void Seed(LocalAccountSnapshot account, LocalAssetsSnapshot assets) => _inner.Seed(account, assets);
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account, CancellationToken token)
            => _inner.ReadAssetsAsync(account, token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,
            LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => _inner.PrepareAssetsAsync(account, before, next, token);

        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot account,
            LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next, CancellationToken token)
        {
            if (FailPreparationOnce)
            {
                FailPreparationOnce = false;
                throw new LocalEntryPersistenceException("prepare", new IOException("Simulated potion preparation failure"));
            }
            var write = await _inner.PrepareGameplayChangeAsync(account, before, character, next, token);
            return FailCommitOnce ? new RollbackWrite(this, write) : write;
        }

        private sealed class RollbackWrite(ArbitratorPotionStore owner, IPreparedLocalAssetsWrite inner) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => inner.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets => inner.ProposedAssets;

            public void Commit()
            {
                owner.FailCommitOnce = false;
                throw new LocalEntryPersistenceException("commit", new IOException("Simulated potion COMMIT rollback"));
            }

            public void Dispose() => inner.Dispose();
        }
    }

    private static async Task QuickSlotRoar()
    {
        const uint id = 490714196;
        const string script = """
            [minimum level]
            1
            [stackable type]
            `[unlimited waste]` 0
            [cool time]
            60000
            [cooltime group]
            14
            [appendage group]
            6
            [stat change duration]
            60000 `myself`
            [stat change]
            `%` 12 `physical attack bonus` `%` 12 `magical attack bonus`
            [/stat change]
            [quick slot auto use item]
            1 1
            """;
        foreach (var (slot, automatic, dungeon) in new (ushort, bool, bool)[]
                 { (7, true, true), (7, false, true), (65, true, true), (7, true, false) })
        {
            var item = Harness.MakeStackable(slot, id, 1) with
            {
                Template = new LocalItemTemplate(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, SampleHash)
            };
            var catalog = new LocalPvfPotionCatalog();
            Check.True(catalog.Prepare(item.Template, automatic ? script : script[..script.IndexOf("[quick slot", StringComparison.Ordinal)], isClient110: true));
            var store = new ArbitratorPotionStore();
            await using var h = await Harness.CreateAsync(initialItems: [item], potionCatalog: catalog, potionStore: store, inDungeon: dungeon);
            var body = new PacketWriter(15).U16(slot).U8(0).U32(123).U32(id).U32(0).Bytes();
            if (automatic && dungeon && slot == 7)
            {
                store.FailCommitOnce = true;
                var failed = await h.DispatchAsync(44, body, seq: 39);
                Check.Equal("Client110PotionPersistenceFailure", failed.Outcome);
                Check.Equal((byte)0, h.Sent.Single().Body[0]);
                Check.True(!store.Account.Selected!.Gameplay.PotionCooldowns.ContainsKey("group:14"));
                h.ClearSent();
            }
            var result = await h.DispatchAsync(44, body, seq: 40);
            Check.Equal("Client110PotionUsed", result.Outcome);
            Check.Bytes(new PacketWriter(12).U8(1).U16(slot).U8(0).U32(123).U32(id).Bytes(), h.Sent[0].Body);
            Check.Equal((ushort)44, h.Sent[0].Opcode);
            Check.Equal(automatic && dungeon && slot == 7 ? 1 : 2, h.Sent.Count);
            if (h.Sent.Count == 2) Check.Equal((ushort)14, h.Sent[1].Opcode);
            var unchanged = store.CurrentAssets.Items.Single();
            Check.Equal(item.InstanceId, unchanged.InstanceId);
            Check.Equal(1u, unchanged.Count);
            Check.True(store.Account.Selected!.Gameplay.PotionCooldowns.ContainsKey("group:14"));
            h.ClearSent();
            var replay = await h.DispatchAsync(44, body, seq: 40);
            Check.Equal("Client110PotionReplay", replay.Outcome);
            Check.Equal((byte)0, h.Sent[0].Body[0]);
            Check.Equal((ushort)14, h.Sent[1].Opcode);
            h.ClearSent();
            var rejected = await h.DispatchAsync(44, body, seq: 41);
            Check.Equal("Client110PotionRejected", rejected.Outcome);
            Check.Equal((byte)0, h.Sent.Single().Body[0]);
        }
    }

    private sealed class FatigueCatalog(LocalFatigueItemDefinition definition) : ILocalFatigueItemCatalog
    {
        public LocalFatigueItemDefinition? GetFatigueItem(uint template)
            => template == definition.Template.TemplateId ? definition : null;
    }

    private static async Task FatigueUsageNotices()
    {
        var now = DateTimeOffset.Parse("2026-11-23T12:00:00+08:00");
        byte[] use = Convert.FromHexString("410000000000003A0000000000000000000000");
        foreach (byte limit in new byte[] { 0, 1, 3, 5 })
        {
            var template = new LocalItemTemplate(7005, LocalItemKind.Stackable, 65, 120, ushort.MaxValue,
                99, 0, 1, ushort.MaxValue, SampleHash);
            var bottle = Harness.MakeStackable(65, 7005, 6) with { Template = template };
            var catalog = new FatigueCatalog(new(template, 5, 110, 0, null, ["village"]) { DailyLimit = limit });
            var store = new ArbitratorPotionStore();
            await using var harness = await Harness.CreateAsync(initialItems: [bottle], potionStore: store,
                fatigueCatalog: catalog, clock: () => now);
            store.FailCommitOnce = true;
            var failed = await harness.DispatchAsync(507, use, 41);
            Check.True(failed.Outcome == "Client110FatigueItemPersistenceFailure", failed.Detail ?? failed.Outcome);
            Check.Equal((ushort)507, harness.Sent.Single().Opcode);
            Check.Equal(6u, store.CurrentAssets.Items.Single().Count);
            Check.Equal(0, store.Account.Selected!.Gameplay.FatigueItemUses.Count);

            for (byte used = 1; used <= (limit == 0 ? 2 : limit); used++)
            {
                foreach (bool replay in new[] { false, true })
                {
                    harness.ClearSent();
                    ushort sequence = (ushort)(40 + used);
                    var result = await harness.DispatchAsync(507, use, sequence);
                    Check.Equal(replay ? "Client110FatigueItemReplay" : "Client110FatigueItemUsed", result.Outcome);
                    Check.Equal(6u - used, store.CurrentAssets.Items.Single().Count);
                    Check.Equal((ushort)(100 + 5 * used), store.Account.Selected!.Gameplay.Progression.Fatigue);
                    Check.True(harness.Sent.Select(p => p.Opcode).SequenceEqual(
                        limit == 0 ? new ushort[] { 507, 36, 14 } : new ushort[] { 507, 36, 14, 528 }));
                    if (limit == 0) continue;
                    Check.Equal(sequence, harness.Sent[^1].Sequence);
                    Check.Bytes([1, 0x5d, 0x1b, 0, 0, used, 0, 0], harness.Sent[^1].Body);
                }
            }
            if (limit == 0) continue;
            harness.ClearSent();
            Check.Equal("Client110FatigueItemRejected", (await harness.DispatchAsync(507, use, 60)).Outcome);
            Check.True(harness.Sent.Select(p => p.Opcode).SequenceEqual(new ushort[] { 507, 528 }));
            Check.Bytes([1, 0x5d, 0x1b, 0, 0, limit, 0, 0], harness.Sent[^1].Body);
            Check.Equal(6u - limit, store.CurrentAssets.Items.Single().Count);
        }
    }

    private static async Task PotionC44AndItemActionC507Flow()
    {
        var potion = Harness.MakeStackable(slot: 65, templateId: 2600010u, count: 3u);
        var petFeed = Harness.MakeStackable(slot: 216, templateId: 2600020u, count: 5u, location: 7, petConsumable: true);
        var fatiguePotion = Harness.MakeStackable(slot: 66, templateId: 2600030u, count: 2u);
        var fontScroll = Harness.MakeStackable(slot: 67, templateId: 490708638u, count: 1u);
        var bgToken = Harness.MakeStackable(slot: 68, templateId: 2600040u, count: 1u);
        var mileageBox = Harness.MakeStackable(slot: 69, templateId: 2600050u, count: 1u);
        var capsule100 = Harness.MakeStackable(slot: 70, templateId: 2600060u, count: 1u);
        var questTicket = Harness.MakeStackable(slot: 71, templateId: 2600070u, count: 1u);
        var wornPet = Harness.MakePetAsset(location: 3, slot: 26, templateId: 3300001u, nativeSerial: 88001u, satiety: 65);

        await using var harness = await Harness.CreateAsync(
            initialItems: [potion, petFeed, fatiguePotion, fontScroll, bgToken, mileageBox, capsule100, questTicket],
            initialSpecials: [wornPet]);

        // 1) C44 ordinary potion -> 12B ACK44 + 188B N14(list=0)
        byte[] c44Ordinary = new PacketWriter(16).U16(65).U8(0).U32(1001u).U32(2600010u).U32(0u).U8(0).Bytes();
        var potRes = await harness.DispatchAsync(44, c44Ordinary, seq: 20);
        Check.Equal("Client110PotionUsed", potRes.Outcome);
        var ack44 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 44);
        Check.Equal(12, ack44.Body.Length);
        Check.Equal((byte)1, ack44.Body[0]);
        var n14Pot = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14);
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, n14Pot.Body.Length);

        // 2) C44 pet feed -> 12B ACK44 + 10B N103 + 188B N13(list=7)
        harness.ClearSent();
        byte[] c44PetFeed = new PacketWriter(15).U16(216).U8(7).U32(1002u).U32(2600020u).U32(0u).Bytes();
        var feedRes = await harness.DispatchAsync(44, c44PetFeed, seq: 21);
        Check.Equal("Client110PotionUsed", feedRes.Outcome);
        var n103 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110SocialPackets.PetSatietyOpcode);
        Check.Equal(Client110SocialPackets.PetSatietyNoticeBytes, n103.Body.Length);
        Check.Equal(88001u, BinaryPrimitives.ReadUInt32LittleEndian(n103.Body));
        Check.Equal(85u, BinaryPrimitives.ReadUInt32LittleEndian(n103.Body.AsSpan(4)));
        Check.Equal((ushort)101, BinaryPrimitives.ReadUInt16LittleEndian(n103.Body.AsSpan(8)));
        var petBag = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 7);
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, petBag.Body.Length);

        // 3) C507 action=58 fatigue potion -> 8B ACK507 + 11B N36 + 188B N14(list=0)
        harness.ClearSent();
        byte[] c507Fatigue = new PacketWriter(19).U16(66).U8(0).U32(0).U32(58).U32(0).U32(0).Bytes();
        var fatRes = await harness.DispatchAsync(507, c507Fatigue, seq: 22);
        Check.Equal("Client110FatigueItemUsed", fatRes.Outcome);
        var ack507Fat = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 507);
        Check.Equal(8, ack507Fat.Body.Length);
        var n36 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 36);
        Check.Equal(11, n36.Body.Length);
        Check.Equal((ushort)26, BinaryPrimitives.ReadUInt16LittleEndian(n36.Body));
        Check.Equal((ushort)156, BinaryPrimitives.ReadUInt16LittleEndian(n36.Body.AsSpan(2)));
        var n14Fat = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14);
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, n14Fat.Body.Length);
        Check.False(harness.Sent.Any(p => p.Opcode == 528));

        // 4) C507 action=203 damage font -> N1545 + ACK507 + 188B N14
        harness.ClearSent();
        byte[] c507Font = new PacketWriter(19).U16(67).U8(0).U32(0).U32(203).U32(0).U32(0).Bytes();
        var fontRes = await harness.DispatchAsync(507, c507Font, seq: 23);
        Check.Equal("Client110DamageFontUsed", fontRes.Outcome);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == LocalDamageFontPackets.OwnedOpcode));
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14).Body.Length);

        // 5) C507 action=242 background -> ACK507 + N1767 + 188B N14
        harness.ClearSent();
        byte[] c507Bg = new PacketWriter(19).U16(68).U8(0).U32(0).U32(242).U32(0).U32(0).Bytes();
        var bgRes = await harness.DispatchAsync(507, c507Bg, seq: 24);
        Check.Equal("Client110BackgroundUnlocked", bgRes.Outcome);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == LocalBackgroundPackets.SnapshotOpcode));

        // 6) C507 action=72 mileage -> ACK507 + 13B N413 + 188B N14
        harness.ClearSent();
        byte[] c507Mileage = new PacketWriter(19).U16(69).U8(0).U32(0).U32(72).U32(0).U32(0).Bytes();
        var milRes = await harness.DispatchAsync(507, c507Mileage, seq: 25);
        Check.Equal("Client110MileageItemUsed", milRes.Outcome);
        Check.Equal(13, harness.Sent.Single(p => p.Class == 0 && p.Opcode == 413).Body.Length);

        // 7) C507 action=191 (110CN [jumping lv]) & action=193 (legacy) level-100/110 capsule -> N37 + ACK507(echo action) + 110CN quests + 188B N13
        harness.ClearSent();
        byte[] c507Capsule191 = new PacketWriter(19).U16(70).U8(0).U32(0).U32(191).U32(1).U32(0).Bytes();
        var cap191Res = await harness.DispatchAsync(507, c507Capsule191, seq: 26);
        Check.Equal("Client110Level100CapsuleUsed", cap191Res.Outcome);
        var ack507Cap191 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 507);
        Check.Equal(191u, BinaryPrimitives.ReadUInt32LittleEndian(ack507Cap191.Body.AsSpan(4)));
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 37), "110CN growth capsule must emit N37 character refresh");
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode));
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode));
        var capBag191 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0);
        ushort capCnt191 = BinaryPrimitives.ReadUInt16LittleEndian(capBag191.Body.AsSpan(3));
        Check.Equal(5 + capCnt191 * Client110AssetsPackets.ItemRowBytes, capBag191.Body.Length);

        harness.ClearSent();
        byte[] c507Capsule = new PacketWriter(19).U16(70).U8(0).U32(0).U32(193).U32(1).U32(0).Bytes();
        var capRes = await harness.DispatchAsync(507, c507Capsule, seq: 27);
        Check.Equal("Client110Level100CapsuleUsed", capRes.Outcome);
        var ack507Cap193 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 507);
        Check.Equal(193u, BinaryPrimitives.ReadUInt32LittleEndian(ack507Cap193.Body.AsSpan(4)));
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 37));
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode));
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode));
        var capBag = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0);
        ushort capCnt = BinaryPrimitives.ReadUInt16LittleEndian(capBag.Body.AsSpan(3));
        Check.Equal(5 + capCnt * Client110AssetsPackets.ItemRowBytes, capBag.Body.Length);

        harness.ClearSent();
        byte[] c507Quest = new PacketWriter(19).U16(71).U8(0).U32(0).U32(99).U32(0).U32(0).Bytes();
        var qtRes = await harness.DispatchAsync(507, c507Quest, seq: 28);
        Check.Equal("Client110QuestTicketUsed", qtRes.Outcome);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode));
    }

    private static async Task BeadEnchantCollectBoxDisassembleAndForgeFlow()
    {
        var catalog = Client110FestivalCatalog.LoadFromDirectory(Path.Combine(Program.Root, "Data", "110CN"));
        var weapon = Harness.MakeEquipment(slot: 9, templateId: 10000100u);
        var bead = Harness.MakeStackable(slot: 65, templateId: 490708200u, count: 2u);
        var collectBead = Harness.MakeStackable(slot: 66, templateId: 490708100u, count: 1u);
        var wornPet = Harness.MakePetAsset(location: 3, slot: 26, templateId: 3300001u, nativeSerial: 88002u, satiety: 100);

        await using var harness = await Harness.CreateAsync(
            catalog: catalog,
            initialItems: [weapon, bead, collectBead],
            initialSpecials: [wornPet]);

        // 1) C272 equipment bead enchant -> 188B N13 + 188B N14(list=3) + 4B ACK272
        byte[] c272Equip = new PacketWriter(10).U8(0).U16(65).U8(0).U16(9).I32(-1).Bytes();
        var eqRes = await harness.DispatchAsync(272, c272Equip, seq: 30);
        Check.Equal("Client110BeadEnchantCrafted", eqRes.Outcome);
        Check.Bytes(LocalEquipmentCraftPackets.BeadSucceeded(0, 9), harness.Sent.Single(p => p.Class == 1 && p.Opcode == 272).Body);
        var bagAfterEnchant = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0);
        Check.Equal(5 + BinaryPrimitives.ReadUInt16LittleEndian(bagAfterEnchant.Body.AsSpan(3)) * Client110AssetsPackets.ItemRowBytes, bagAfterEnchant.Body.Length);

        // 2) C272 pet bead enchant -> LocalPetEnchantCommand + 188B N14(list=3 pet) + 4B ACK272
        harness.ClearSent();
        byte[] c272Pet = new PacketWriter(10).U8(0).U16(65).U8(3).U16(26).I32(-1).Bytes();
        var petRes = await harness.DispatchAsync(272, c272Pet, seq: 31);
        Check.Equal("Client110PetEnchantUsed", petRes.Outcome);
        Check.True(harness.LastCommand is LocalPetEnchantCommand { List: 3, Slot: 26 });
        Check.Bytes(LocalEquipmentCraftPackets.BeadSucceeded(3, 26), harness.Sent.Single(p => p.Class == 1 && p.Opcode == 272).Body);

        // 3) C1015 select + C1016 add + C1017 remove collect box 10 -> N1018 + 188B N14 + ACK
        harness.ClearSent();
        var c1015Res = await harness.DispatchAsync(1015, [10], seq: 32);
        Check.Equal("Client110CollectBoxAccepted", c1015Res.Outcome);
        Check.Bytes([1, 10], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 1015).Body);
        Check.Equal((byte)10, harness.Sent.Single(p => p.Class == 0 && p.Opcode == 1018).Body[0]);

        harness.ClearSent();
        byte[] c1016 = new PacketWriter(8).U8(10).U8(0).U16(66).U32(490708100u).Bytes();
        var c1016Res = await harness.DispatchAsync(1016, c1016, seq: 33);
        Check.Equal("Client110CollectBoxAccepted", c1016Res.Outcome);
        Check.Bytes([1], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 1016).Body);
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14).Body.Length);
        var n1018Added = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 1018);
        Check.Equal((byte)1, n1018Added.Body[7]);

        harness.ClearSent();
        byte[] c1017 = new PacketWriter(5).U8(10).U32(490708100u).Bytes();
        var c1017Res = await harness.DispatchAsync(1017, c1017, seq: 34);
        Check.Equal("Client110CollectBoxAccepted", c1017Res.Outcome);
        Check.Bytes([1], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 1017).Body);

        // 4) C430 forge -> 13B ACK430 + 188B N14
        harness.ClearSent();
        byte[] c430 = new PacketWriter(20).U8(0).U16(9).U32(10000100u).U16(65).U32(0).U8(0).Bytes();
        var forgeRes = await harness.DispatchAsync(430, c430, seq: 35);
        Check.Equal("Client110ForgeCrafted", forgeRes.Outcome);
        Check.Equal(13, harness.Sent.Single(p => p.Class == 1 && p.Opcode == 430).Body.Length);
        var n14Forge = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14);
        ushort forgeDeltaRows = BinaryPrimitives.ReadUInt16LittleEndian(n14Forge.Body.AsSpan(1));
        Check.Equal(3 + forgeDeltaRows * Client110AssetsPackets.ItemRowBytes, n14Forge.Body.Length);

        // 5) C26 disassemble -> ACK26 + 188B N13
        harness.ClearSent();
        byte[] c26 = new PacketWriter(10).U8(0).U16(ushort.MaxValue).U32(1u).U8(1).U16(9).Bytes();
        var disRes = await harness.DispatchAsync(26, c26, seq: 36);
        Check.Equal("Client110DisassembleDisassembled", disRes.Outcome);
        Check.Equal((byte)1, harness.Sent.Single(p => p.Class == 1 && p.Opcode == 26).Body[0]);
        var n13Dis = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13);
        Check.Equal(5 + BinaryPrimitives.ReadUInt16LittleEndian(n13Dis.Body.AsSpan(3)) * Client110AssetsPackets.ItemRowBytes, n13Dis.Body.Length);
    }

    private static async Task CraftQualityEmblemTeleportAndPetEvolutionFlow()
    {
        var equip = Harness.MakeEquipment(slot: 9, templateId: 10000100u);
        var worn = Harness.MakeEquipment(slot: 19, templateId: 100301699u) with { Location = 3 };
        var wornEmblem = Harness.MakeStackable(slot: 298, templateId: 2510046u, count: 2u);
        var book = Harness.MakeStackable(slot: 65, templateId: 2601001u, count: 2u);
        var qBox = Harness.MakeStackable(slot: 66, templateId: 10150860u, count: 3u);
        var emblem = Harness.MakeStackable(slot: 345, templateId: 2500001u, count: 2u);
        var drill = Harness.MakeStackable(slot: 67, templateId: 2601005u, count: 2u);
        var evoStone = Harness.MakeStackable(slot: 68, templateId: 2601006u, count: 1u);
        var auraTicket = Harness.MakeStackable(slot: 69, templateId: 490713704u, count: 1u);
        var avatar = Harness.MakeAvatarAsset(location: 1, slot: 0, templateId: 5000001u);
        var bagPet = Harness.MakePetAsset(location: 7, slot: 0, templateId: 3300001u, nativeSerial: 88003u, satiety: 100);

        await using var harness = await Harness.CreateAsync(
            initialItems: [equip, book, qBox, emblem, drill, evoStone, auraTicket, worn, wornEmblem],
            initialSpecials: [avatar, bagPet]);

        // 1) C80 (17+DSTR with trailing 1B U8) -> 37B ACK80 (27B + 10B visual effect) + 188B N14
        byte[] c80 = new PacketWriter(24)
            .U8(0).U8(0).U16(9).U32(10000100u)
            .U16(unchecked((ushort)(short)-1)).U16(unchecked((ushort)(short)-1))
            .U32(0) // empty DSTR
            .U16(unchecked((ushort)(short)-1)).U16(unchecked((ushort)(short)-1))
            .U8(1)  // 110CN trailing 1B
            .Bytes();
        var upRes = await harness.DispatchAsync(80, c80, seq: 40);
        Check.Equal("Client110UpgradeCrafted", upRes.Outcome);
        var ack80 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 80);
        Check.Equal(Client110FestivalItemsPackets.UpgradeAcceptedBaseBytes, ack80.Body.Length);
        Check.Bytes(new byte[10], ack80.Body.AsSpan(27, 10).ToArray());

        // 2) C205 (18B fixed with leading U32, no DSTR) -> 17B (action=0) and 18B (action=2) ACK205
        harness.ClearSent();
        byte[] c205Act0 = new PacketWriter(32)
            .U32(0x11223344u).U8(0).U16(9).U32(10000100u).U16(65).U32(2601001u).U8(2)
            .Raw(new byte[14]) // block-16 zero padding
            .Bytes();
        var amp0Res = await harness.DispatchAsync(205, c205Act0, seq: 41);
        Check.Equal("Client110AmplifyBookCrafted", amp0Res.Outcome);
        var ack205_17 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 205);
        Check.Equal(Client110FestivalItemsPackets.AmplifyBookAcceptedBaseBytes, ack205_17.Body.Length);
        Check.Equal((byte)0, ack205_17.Body[1]);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(ack205_17.Body.AsSpan(8))); // inserted middle U32

        harness.ClearSent();
        byte[] c205Act2 = new PacketWriter(18)
            .U32(0u).U8(2).U16(9).U32(10000100u).U16(65).U32(2601001u).U8(3)
            .Bytes();
        var amp2Res = await harness.DispatchAsync(205, c205Act2, seq: 42);
        Check.Equal("Client110AmplifyBookCrafted", amp2Res.Outcome);
        var ack205_18 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 205);
        Check.Equal(Client110FestivalItemsPackets.AmplifyBookAcceptedRandomBytes, ack205_18.Body.Length);
        Check.Equal((byte)7, ack205_18.Body[17]); // random upgrade level
        Check.Bytes(new byte[] { 0, 0, 0, 0, 9, 0 }, ack205_18.Body.AsSpan(8, 6).ToArray());

        // A worn target is resolved by list and slot before any later inventory projection.
        foreach (byte action in new byte[] { 0, 2 })
        {
            harness.ClearSent();
            byte[] request = new PacketWriter(18).U32(3).U8(action).U16(19).U32(100301699u)
                .U16(65).U32(2601001u).U8(2).Bytes();
            var result = await harness.DispatchAsync(205, request, seq: (ushort)(140 + action));
            Check.Equal("Client110AmplifyBookCrafted", result.Outcome);
            var reply = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 205);
            Check.True(harness.Sent.First().Opcode == 205);
            Check.Equal(action == 2 ? 18 : 17, reply.Body.Length);
            Check.Bytes(new byte[] { 3, 0, 0, 0, 19, 0, 2 }, reply.Body.AsSpan(8, 7).ToArray());
            Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 14));
        }

        // 3) C81 (11B), C1733 (5B), C1826 (6B) with inserted dstList byte
        harness.ClearSent();
        byte[] c81 = new PacketWriter(11).U16(9).U32(10000100u).U8(0).U16(66).U16(0).Bytes();
        Check.Equal("Client110QualityBoxUsed", (await harness.DispatchAsync(81, c81, seq: 43)).Outcome);
        Check.Equal(9, harness.Sent.Single(p => p.Class == 1 && p.Opcode == 81).Body.Length);

        harness.ClearSent();
        byte[] c1733 = new PacketWriter(5).U16(9).U8(0).U16(66).Bytes();
        Check.Equal("Client110QualityBoxUsed", (await harness.DispatchAsync(1733, c1733, seq: 44)).Outcome);
        Check.Bytes([1], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 1733).Body);

        harness.ClearSent();
        byte[] c1826 = new PacketWriter(6).U16(9).U8(0).U16(66).U8(2).Bytes();
        Check.Equal("Client110QualityBoxUsed", (await harness.DispatchAsync(1826, c1826, seq: 45)).Outcome);
        Check.Bytes([1], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 1826).Body);

        // 4) C201 (9+7n), C907 (8+7n), C908 (8B -> rebuilt 5B ACK908)
        harness.ClearSent();
        byte[] c201 = new PacketWriter(16).U8(1).U16(0).U32(777u).U8(1).U16(345).U32(888u).U8(0).U8(1).Bytes();
        Check.Equal("Client110EmblemUsed", (await harness.DispatchAsync(201, c201, seq: 46)).Outcome);
        Check.True(harness.Sent.Any(p => p.Class == 1 && p.Opcode == 201 && p.Body[0] == 1));

        harness.ClearSent();
        byte[] c907 = new PacketWriter(15).U16(9).U32(778u).U8(1).U16(345).U32(888u).U8(0).U8(1).Bytes();
        Check.Equal("Client110EquipmentEmblemUsed", (await harness.DispatchAsync(907, c907, seq: 47)).Outcome);
        Check.True(harness.Sent.Any(p => p.Class == 1 && p.Opcode == 907 && p.Body[0] == 1));

        harness.ClearSent();
        byte[] wornC907 = Convert.FromHexString("1300837BFA05022A01DE4C2600002A01DE4C26000100");
        Check.Equal("Client110EquipmentEmblemUsed", (await harness.DispatchAsync(907, wornC907, seq: 147)).Outcome);
        var wornNotice = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14);
        Check.Equal((byte)3, wornNotice.Body[0]);
        Check.Equal((ushort)19, BinaryPrimitives.ReadUInt16LittleEndian(wornNotice.Body.AsSpan(3)));
        Check.Equal(100301699u, BinaryPrimitives.ReadUInt32LittleEndian(wornNotice.Body.AsSpan(5)));
        Check.Bytes([1, 1, 0x2A, 1, 1, 0, 0, 0], harness.Sent.Single(p => p.Class == 1 && p.Opcode == 907).Body);

        harness.ClearSent();
        byte[] c908 = new PacketWriter(8).U16(9).U32(778u).U16(67).Bytes();
        Check.Equal("Client110EquipmentSocketUsed", (await harness.DispatchAsync(908, c908, seq: 48)).Outcome);
        var ack908 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 908);
        Check.Equal(Client110FestivalItemsPackets.EquipmentSocketAcceptedBytes, ack908.Body.Length);
        Check.Equal((byte)1, ack908.Body[0]);
        Check.Equal((ushort)9, BinaryPrimitives.ReadUInt16LittleEndian(ack908.Body.AsSpan(1)));  // targetSlot
        Check.Equal((ushort)67, BinaryPrimitives.ReadUInt16LittleEndian(ack908.Body.AsSpan(3))); // materialSlot

        // 5) C237 teleport -> 8B ACK237 + N23 + N24
        harness.ClearSent();
        byte[] c237 = new PacketWriter(17).U16(65).U32(2601001u).U8(0).U32(38u).U8(0).U16(420).U16(240).U8(1).Bytes();
        Check.Equal("Client110TeleportUsed", (await harness.DispatchAsync(237, c237, seq: 49)).Outcome);
        var ack237 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 237);
        Check.Equal(Client110FestivalItemsPackets.TeleportAcceptedBytes, ack237.Body.Length);
        Check.Equal((byte)1, ack237.Body[0]);
        Check.Equal((ushort)65, BinaryPrimitives.ReadUInt16LittleEndian(ack237.Body.AsSpan(1)));
        Check.Equal(2601001u, BinaryPrimitives.ReadUInt32LittleEndian(ack237.Body.AsSpan(3)));
        Check.Equal((byte)1, ack237.Body[7]);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 23));
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 24));

        // 6) C874 (10B) -> 6B ACK874 + 188B N13(list=0, list=7) + N105
        harness.ClearSent();
        byte[] c874 = new PacketWriter(10).U8(7).U16(0).U32(3300001u).U16(68).U8(0xFF).Bytes();
        Check.Equal("Client110PetEvolutionUsed", (await harness.DispatchAsync(874, c874, seq: 50)).Outcome);
        var ack874 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 874);
        Check.Equal(Client110FestivalItemsPackets.PetEvolutionAcceptedBytes, ack874.Body.Length);
        Check.Bytes([1, 0, 7, 0, 0, 0], ack874.Body);

        harness.ClearSent();
        byte[] auraRequest = new PacketWriter(10).U8(1).U16(0).U32(401590233u).U16(69).U8(0xFF).Bytes();
        Check.Equal("Client110PetEvolutionUsed", (await harness.DispatchAsync(874, auraRequest, seq: 51)).Outcome);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 1));
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0));
        Check.True(!harness.Sent.Any(p => p.Opcode == 105));

        // 7) 3B failure red line (ACK490 / ACK451 must never emit 1B [0])
        Check.Bytes([0, 0, 0], Client110FestivalItemsPackets.AvatarDyeRejected());
        Check.Bytes([0, 19, 0], Client110FestivalItemsPackets.AvatarAbilityChangeRejected(19));
    }

    private static async Task FestivalLotteryC1934EndToEndFlow()
    {
        var ticket = Harness.MakeStackable(slot: 0, templateId: LocalMidsummer2021Rules.TicketId, count: 3u,
            location: LocalItemRules.CommonInventoryLocation, accountCommon: true);
        await using var harness = await Harness.CreateAsync(initialItems: [ticket]);

        // 1910 (occupied by 110CN farm) MUST NOT be registered; 1934 MUST be registered.
        Check.True(!harness.HasRoute(1910), "Legacy opcode 1910 must NOT be mounted in 110CN");
        Check.True(harness.HasRoute(Client110FestivalItemsPackets.FestivalLotteryOpcode), "110CN opcode 1934 must be mounted");

        // 1) Valid 21B C1934 draw (with block-16 zero padding to 32B) -> 188B N13(0) + 188B N13(45) + 5B ACK1934 + 13B N2105
        byte[] prefix = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13];
        byte[] c1934 = new PacketWriter(32).Raw(prefix).I32(0).I32(0).Raw(new byte[11]).Bytes();
        var drawRes = await harness.DispatchAsync(Client110FestivalItemsPackets.FestivalLotteryOpcode, c1934, seq: 60);
        Check.Equal("Client110FestivalLotteryDrawn", drawRes.Outcome);
        Check.True(harness.LastCommand is LocalMidsummer2021Command { Action: 0 });

        var ack1934 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == Client110FestivalItemsPackets.FestivalLotteryOpcode);
        Check.Equal(Client110FestivalItemsPackets.FestivalLotteryAcceptedBytes, ack1934.Body.Length);
        Check.Bytes([1, 0, 0, 0, 0], ack1934.Body);

        var n2105 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110FestivalItemsPackets.FestivalLotteryNoticeOpcode);
        Check.Equal(Client110FestivalItemsPackets.FestivalLotteryNoticeBytes, n2105.Body.Length);
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(n2105.Body));      // resultIndex = 3
        Check.Equal((byte)1, n2105.Body[4]);                                    // chance = 1
        Check.Equal(1 << 3, BinaryPrimitives.ReadInt32LittleEndian(n2105.Body.AsSpan(5)));
        Check.Equal((byte)0, n2105.Body[9]);
        Check.True(!harness.Sent.Any(p => p.Class == 0 && p.Opcode == 2090), "Legacy N2090 must NEVER be emitted in 110CN");

        var commonBag = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 45);
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, commonBag.Body.Length);

        // 2) Malformed / rejected C1934 emits 7B failure ACK1934
        harness.ClearSent();
        byte[] badC1934 = new PacketWriter(21).Raw(prefix).I32(99).I32(0).Bytes();
        var badRes = await harness.DispatchAsync(Client110FestivalItemsPackets.FestivalLotteryOpcode, badC1934, seq: 61);
        Check.Equal("Client110FestivalLotteryRejected", badRes.Outcome);
        var failAck = harness.Sent.Single(p => p.Class == 1 && p.Opcode == Client110FestivalItemsPackets.FestivalLotteryOpcode);
        Check.Equal(Client110FestivalItemsPackets.FestivalLotteryRejectedBytes, failAck.Body.Length);
        Check.Bytes(Client110FestivalItemsPackets.FestivalLotteryRejected7(), failAck.Body);
    }

    // ======================== 自洽端到端测试夹具 ========================

    private sealed class Harness : IAsyncDisposable
    {
        private readonly GameSession _session;
        private readonly RouteRegistry _routes;
        private readonly SyntheticExecutor _executor;

        public List<WirePacket> Sent { get; } = [];
        public SessionCommand? LastCommand => _executor.LastCommand;

        private Harness(GameSession session, RouteRegistry routes, SyntheticExecutor executor)
        {
            _session = session;
            _routes = routes;
            _executor = executor;
        }

        public static async Task<Harness> CreateAsync(
            Client110FestivalCatalog? catalog = null,
            IReadOnlyList<LocalItemAsset>? initialItems = null,
            IReadOnlyList<LocalSpecialAsset>? initialSpecials = null,
            LocalCollectBoxState? collectBox = null,
            LocalMidsummer2021State? summerState = null,
            ILocalCommerceCatalog? commerce = null,
            Action<uint>? preparePetSkin = null,
            ILocalPotionCatalog? potionCatalog = null,
            ArbitratorPotionStore? potionStore = null,
            int arbitratorGauge = 0,
            bool inDungeon = false,
            Func<DateTimeOffset>? clock = null,
            ILocalFatigueItemCatalog? fatigueCatalog = null)
        {
            var executor = new SyntheticExecutor();
            ICommandExecutor chain = potionCatalog is null ? executor
                : new LocalPotionExecutor(potionStore!, potionCatalog, executor, towns: new SimpleReadyTownRoutes());
            if (fatigueCatalog is not null)
                chain = new LocalFatigueItemExecutor(potionStore!, fatigueCatalog, new SimpleReadyTownRoutes(), chain,
                    () => clock!().ToUnixTimeMilliseconds());
            var session = new GameSession(64, chain);

            var entryStub = new DelegateHandler((_, _, _) => ValueTask.FromResult(new RouteResult("LocalEntryTownReady")));
            KeyValuePair<RouteKey, IFrameHandler>[] baseRoutes =
            [
                new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 120), entryStub),
                new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 143), entryStub)
            ];
            var routes = new RouteRegistry(LocalAncientHeroLuckyBoxModule.Routes(
                Client110FestivalItemsModule.Routes(baseRoutes, catalog, collectBoxes: null, clock: clock, battlePass: null, commerce: commerce, preparePetSkin: preparePetSkin)));

            var stats = new LocalCharacterStats(new Dictionary<string, long>
            {
                ["hp_max"] = 1000,
                ["mp_max"] = 800,
                ["strength"] = 50,
                ["vitality"] = 40,
                ["intelligence"] = 35,
                ["spirit"] = 30,
                ["fire_resistance"] = 0,
                ["water_resistance"] = 0,
                ["dark_resistance"] = 0,
                ["light_resistance"] = 0,
                ["inventory_limit"] = 50000,
                ["hp_regen_speed"] = 10,
                ["mp_regen_speed"] = 10,
                ["move_speed"] = 1000,
                ["attack_speed"] = 1000,
                ["cast_speed"] = 1000,
                ["hit_recovery"] = 500,
                ["jump_power"] = 100,
                ["weight"] = 1000
            }.ToImmutableDictionary());

            var progression = new LocalProgressionState(
                Experience: 0,
                Sp: 50,
                Tp: 0,
                GrowType: 0,
                Fatigue: 100,
                FatigueLimit: 156,
                FatigueDay: 20261123,
                Hp: 1000,
                Mp: 800);

            var profile = new LocalGameplayProfile(
                Skills: [new LocalLearnedSkill(1, 1, 0)],
                Progression: progression,
                Quests: new LocalQuestState(
                    ImmutableDictionary<ushort, LocalActiveQuest>.Empty,
                    ImmutableDictionary<ushort, byte>.Empty),
                Initialized: true)
            {
                SpecialAssets = new LocalSpecialAssetsState(
                    initialSpecials is null ? [] : initialSpecials.ToImmutableArray()),
                CollectBox = collectBox,
                ArbitratorGauge = arbitratorGauge
            };

            var character = new LocalCharacter(
                Id: 101,
                StorageSlot: 0,
                Name: "HeroM7",
                Job: 0,
                Level: 100,
                Created: 1700000000,
                Revision: 1,
                Stats: stats,
                Town: 38,
                Area: 0,
                X: 300,
                Y: 200,
                Direction: 0,
                State: 0,
                StoredResourceHash: SampleHash)
            {
                Gameplay = profile
            };

            var summer = summerState ?? LocalMidsummer2021State.Empty;
            var account = new LocalAccountSnapshot(
                LocalAccountSnapshot.LocalAccount,
                session.Id,
                Epoch: 1,
                LocalEntryPhase.TownReady,
                [character],
                character,
                Cera: 50000)
            {
                Summer2021 = summer
            };

            var assets = new LocalAssetsSnapshot(
                session.Id,
                Epoch: 1,
                character.Id,
                Revision: 1,
                Weapons: [])
            {
                Items = initialItems is null ? [] : initialItems.ToImmutableArray(),
                Gold = 100000,
                Coin = 10,
                Cera = 50000,
                BagExpansion = 24,
                Summer2021 = summer
            };

            potionStore?.Seed(account, assets);
            LocalDungeonState? run = null;
            if (inDungeon)
            {
                var room = new LocalDungeonRoom(0, 0, 10001, []);
                var dungeon = new LocalDungeonDefinition(100003312, 110, 0, 0, 0, room) { Rooms = [room], ResourceHash = SampleHash };
                run = new LocalDungeonState(account.OwnerGuid, account.Epoch, character.Id, LocalDungeonPhase.Ready, 356, [dungeon.Id], dungeon, 1)
                    { RunId = Guid.NewGuid(), Room = room, InitializedRooms = [(0, 0)] };
            }
            await session.SubmitAsync(new SeedCommand(account, assets, run));
            return new Harness(session, routes, executor);
        }

        public bool HasRoute(ushort opcode)
            => _routes.TryGet(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), out _);

        public async Task<RouteResult> DispatchAsync(ushort opcode, byte[] body, ushort seq, bool client110Bridge = true)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            Check.True(_routes.TryGet(key, out var handler), $"Route 1/{opcode} must be registered");
            var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, body);
            var ctx = new RouteContext(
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
            return await handler.HandleAsync(packet, ctx, CancellationToken.None);
        }

        public void ClearSent() => Sent.Clear();

        public ValueTask DisposeAsync() => _session.DisposeAsync();

        public static LocalItemAsset MakeStackable(
            ushort slot,
            uint templateId,
            uint count,
            byte location = 0,
            bool petConsumable = false,
            bool accountCommon = false)
        {
            ushort first = petConsumable ? (ushort)216 : (ushort)65;
            ushort last = petConsumable ? (ushort)271 : (ushort)120;
            var template = new LocalItemTemplate(
                templateId, LocalItemKind.Stackable, first, last, 0, 1000, 0, 1, ushort.MaxValue, SampleHash)
            {
                PetConsumable = petConsumable,
                AccountCommonInventory = accountCommon
            };
            byte[] raw = new byte[119];
            BinaryPrimitives.WriteUInt16LittleEndian(raw, slot);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), templateId);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), count);
            return new LocalItemAsset(
                Guid.NewGuid(), template, count, location, slot,
                new LocalItemAttributes(0, 0), raw.ToImmutableArray(), []);
        }

        public static LocalItemAsset MakeEquipment(ushort slot, uint templateId)
        {
            var template = new LocalItemTemplate(
                templateId, LocalItemKind.Equipment, 9, 64, 12, 1, 35, 1, ushort.MaxValue, SampleHash);
            byte[] raw = new byte[119];
            BinaryPrimitives.WriteUInt16LittleEndian(raw, slot);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), templateId);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), 12345u);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), 35);
            return new LocalItemAsset(
                Guid.NewGuid(), template, 1, 0, slot,
                new LocalItemAttributes(12345u, 35), raw.ToImmutableArray(), []);
        }

        public static LocalSpecialAsset MakeAvatarAsset(byte location, ushort slot, uint templateId)
        {
            var template = new LocalSpecialTemplate(
                templateId, LocalSpecialItemKind.Avatar, 0, 35, 1, ushort.MaxValue, SampleHash);
            byte[] core = new byte[153];
            BinaryPrimitives.WriteUInt16LittleEndian(core, slot);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2), templateId);
            return new LocalSpecialAsset(
                Guid.NewGuid(), template, location, slot,
                new LocalItemAttributes(12345u, 0), core.ToImmutableArray(),
                Avatar: new LocalAvatarDetail(Guid.NewGuid(), [], [], 0));
        }

        public static LocalSpecialAsset MakePetAsset(byte location, ushort slot, uint templateId, uint nativeSerial, byte satiety)
        {
            var template = new LocalSpecialTemplate(
                templateId, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, SampleHash);
            byte[] core = new byte[153];
            BinaryPrimitives.WriteUInt16LittleEndian(core, slot);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2), templateId);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6), nativeSerial);
            return new LocalSpecialAsset(
                Guid.NewGuid(), template, location, slot,
                new LocalItemAttributes(nativeSerial, 0), core.ToImmutableArray(),
                Pet: new LocalPetDetail(Guid.NewGuid(), nativeSerial, "SpringPet", 50, 0, satiety, 0, 0, 0, 0, 0));
        }
    }

    private sealed class DelegateHandler(Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> run) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken cancellationToken)
            => run(packet, context, cancellationToken);
    }

    private static async Task Client110NativePackagesNotebookLuckyBoxAndCapsuleFixes()
    {
        // 1) LocalPvfGiftItemTemplates admits 110CN Danjin jar lucky boxes ([new lucky box] 1 & [new lucky box gold] 1).
        const string danjinJarText = """
            [name]
            `土罐的袖珍罐`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[new lucky box]` 1
            [action type]
            `[danjin jar lucky box]`
            [/action type]
            [action usable place]
            `[seria room]` `[village]` `[dont use assult]`
            [/action usable place]
            """;
        var jarTemplate = LocalPvfGiftItemTemplates.Parse(490711263u, false, danjinJarText, SampleHash);
        Check.Equal(490711263u, jarTemplate.TemplateId);
        Check.Equal(LocalItemKind.Stackable, jarTemplate.Kind);
        var goldJarTemplate = LocalPvfGiftItemTemplates.Parse(490712403u, false, danjinJarText.Replace("[new lucky box]", "[new lucky box gold]"), SampleHash);
        Check.Equal(490712403u, goldJarTemplate.TemplateId);

        // 2) 110-level capsule (1~109 -> 110 with monthly delete) parses under Client110 and stays rejected under Client100.
        const string capsule110Text = """
            [name]
            `宇尤的黄金成长胶囊`
            [grade]
            1
            [rarity]
            3
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[etc]` 0
            [item group name]
            `potion`
            [maximum level]
            109
            [action type]
            `[jumping lv]`
            [/action type]
            [increase status type]
            `[levelUpByTable]` 1 109 110
            [/increase status type]
            [action usable place]
            `[seria room]`
            [/action usable place]
            [display exp up result level]
            1
            [display new area ui]
            0
            [fatiguetime monthly delete]
            """;
        var capsuleTemplate = LocalPvfGiftItemTemplates.Parse(490710140u, false, capsule110Text, SampleHash);
        var cap110 = LocalLevel100CapsuleResources.Parse(capsuleTemplate, capsule110Text, isClient110: true);
        Check.True(cap110.UnsupportedReason is null, "110CN capsule must have no unsupported metadata reason");
        Check.Equal((byte)109, cap110.MaximumLevel);
        Check.Equal((byte)110, cap110.TargetLevel);
        Check.Throws<InvalidDataException>(() => LocalLevel100CapsuleResources.Parse(capsuleTemplate, capsule110Text, isClient110: false));

        // 3) C510 admits a resolved 110CN package (490714396) when commerce catalog resolves it even if absent from springPackages,
        //    and also admits a fixed [usable cera package] resolved via FindGiftBox/EnsureGiftBox (RequestOpcode == 510, e.g. 490790021 with coin/title rewards),
        //    while rejecting selection gift boxes (RequestOpcode == 160) and unlisted items.
        var catalog = Client110FestivalCatalog.LoadFromDirectory(Path.Combine(Program.Root, "Data", "110CN"));
        var ny2024Box = Harness.MakeStackable(slot: 65, templateId: 490714396u, count: 1u);
        var unlistedBox = Harness.MakeStackable(slot: 66, templateId: 9999992u, count: 1u);
        var fixedGiftPkg = Harness.MakeStackable(slot: 67, templateId: 490790021u, count: 1u);
        var selectionGiftBox = Harness.MakeStackable(slot: 68, templateId: 490790022u, count: 1u);
        var rewardTemplate = new LocalItemTemplate(490714226u, LocalItemKind.Stackable, 121, 176, 0, 1000, 0, 1, ushort.MaxValue, SampleHash) { CashPackageReward = true };
        var fixedGiftDef = new LocalGiftBoxDefinition(fixedGiftPkg.Template with { CashPackage = true }, -1, [new([new(1u, 30u, null) { Wallet = new(Coin: 30u) }], [])]);
        var selectionGiftDef = new LocalGiftBoxDefinition(selectionGiftBox.Template, 1, [new([new(rewardTemplate.TemplateId, 1u, rewardTemplate)], [])]);
        var stubCommerce = new StubCashPackageCommerce(
            new LocalCashPackageOffer(ny2024Box.Template with { CashPackage = true }, [new LocalCashPackageContent(rewardTemplate, 2u)]),
            [fixedGiftDef, selectionGiftDef]);

        await using var harness = await Harness.CreateAsync(
            catalog: catalog,
            initialItems: [ny2024Box, unlistedBox, fixedGiftPkg, selectionGiftBox],
            commerce: stubCommerce);

        var ok510 = await harness.DispatchAsync(510, new PacketWriter(3).U16(65).U8(0).Bytes(), seq: 1);
        Check.Equal("Client110CashPackagePackageOpened", ok510.Outcome);
        harness.ClearSent();
        var rej510 = await harness.DispatchAsync(510, new PacketWriter(3).U16(66).U8(0).Bytes(), seq: 2);
        Check.Equal("Client110CashPackageRejected", rej510.Outcome);

        await using var fixedGiftHarness = await Harness.CreateAsync(
            catalog: catalog,
            initialItems: [fixedGiftPkg, selectionGiftBox],
            commerce: stubCommerce);
        var fixedGiftOk510 = await fixedGiftHarness.DispatchAsync(510, new PacketWriter(3).U16(67).U8(0).Bytes(), seq: 1);
        Check.Equal("Client110CashPackagePackageOpened", fixedGiftOk510.Outcome);
        fixedGiftHarness.ClearSent();
        var selectionRej510 = await fixedGiftHarness.DispatchAsync(510, new PacketWriter(3).U16(68).U8(0).Bytes(), seq: 2);
        Check.Equal("Client110CashPackageRejected", selectionRej510.Outcome);

        // 4) LocalAncientHeroLuckyBoxModule emits 188B N14 ordinary bag delta on Client110Bridge == true.
        harness.ClearSent();
        byte[] c1829Body = new PacketWriter(24).Raw(new byte[13]).U8(0).U16(66).U32(490711263u).I32(0).Bytes();
        var luckyRes = await harness.DispatchAsync(1829, c1829Body, seq: 3, client110Bridge: true);
        Check.Equal("LocalAncientHeroLuckyBoxOpened", luckyRes.Outcome);
        var luckyN14 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        ushort luckyRowCount = BinaryPrimitives.ReadUInt16LittleEndian(luckyN14.Body.AsSpan(1));
        Check.True(luckyRowCount >= 1, "110CN lucky box must emit non-empty 188B N14 delta");
        Check.Equal(3 + luckyRowCount * Client110AssetsPackets.ItemRowBytes, luckyN14.Body.Length);
    }

    private static async Task Client110SixFixesDanjinC2039TutorialAdventureWearJadeAndDelta()
    {
        // 1) Danjin jar C2039 (20B) -> 176B ACK2039 + 188B N14 delta (single & ten-open)
        var jarItem = Harness.MakeStackable(slot: 65, templateId: 490711263u, count: 11u);
        await using var harness = await Harness.CreateAsync(initialItems: [jarItem]);
        Check.True(harness.HasRoute(LocalAncientHeroLuckyBoxPackets.Client110OpenOpcode), "C2039 must be routed");

        byte[] c2039Single = new PacketWriter(20).Raw(new byte[13]).U8(0).U16(65).U32(490711263u).Bytes();
        var parsed2039 = LocalAncientHeroLuckyBoxPackets.ReadClient110Open(c2039Single);
        Check.Equal((byte)0, parsed2039.Mode);
        Check.Equal((ushort)65, parsed2039.SourceSlot);
        Check.Equal(490711263u, parsed2039.SourceTemplateId);

        var resSingle = await harness.DispatchAsync(2039, c2039Single, seq: 101, client110Bridge: true);
        Check.Equal("LocalAncientHeroLuckyBoxOpened", resSingle.Outcome);
        var ack2039 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 2039);
        Check.Equal(176, ack2039.Body.Length);
        Check.Equal((byte)1, ack2039.Body[0]);
        Check.Equal((byte)0, ack2039.Body[1]);
        Check.Equal((byte)1, ack2039.Body[6]); // 1-based grade: 1=grade b, 2=grade a, 3=grade s
        Check.Equal(490709560u, BinaryPrimitives.ReadUInt32LittleEndian(ack2039.Body.AsSpan(11))); // item_1 = main graded reward
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(ack2039.Body.AsSpan(19))); // count_1 = main graded reward count
        var n14After2039 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        ushort deltaRows = BinaryPrimitives.ReadUInt16LittleEndian(n14After2039.Body.AsSpan(1));
        Check.Equal(3 + deltaRows * Client110AssetsPackets.ItemRowBytes, n14After2039.Body.Length);

        // 2) ACK4 carries 102 tutorial completion keys (0..101)
        var sampleView = new LocalCharacterView(
            Id: 101, Name: "Hero110", Job: 0, Level: 110, GrowType: 0, Created: 1700000000,
            Stats: new byte[LocalEntryPackets.StatsBytes], TutorialDone: true)
        {
            ServerGroup = 1,
            Channel = 1,
            Skills = [new LocalActorSkillView(0, 1, 1)]
        };
        byte[] ack4 = Client110EntryPackets.Select(sampleView);
        int tutIdx = 1 + 4 + 4 + 2 + 2 + 2 + 2 + 1 + 4 + 30 * 6 + 4 + 4 * 4 + 4;
        Check.Equal((byte)0, ack4[tutIdx]);
        Check.Equal((byte)102, ack4[tutIdx + 1]);
        Check.Equal((byte)0, ack4[tutIdx + 2]);
        Check.Equal((byte)101, ack4[tutIdx + 103]);

        // 3) 110CN N1363 AccountName110 has DSTR + U8(0) + U8(forceRename)
        byte[] n1363 = LocalAdventurePackets.AccountName110("TestAdv", forceRename: false);
        Check.Equal(4 + 7 + 2, n1363.Length);
        Check.Equal((byte)0, n1363[^2]);
        Check.Equal((byte)0, n1363[^1]);
        byte[] n1363Force = LocalAdventurePackets.AccountName110("", forceRename: true);
        Check.Equal(4 + 2, n1363Force.Length);
        Check.Equal((byte)0, n1363Force[^2]);
        Check.Equal((byte)1, n1363Force[^1]);

        // 4) 188B AvatarWorn188 / PetWorn188 / ArtifactWorn188
        var wornAvatarView = new LocalSpecialItemView(
            0, 5000010u, 12345u, 0, new byte[153],
            Avatar: new LocalAvatarWireDetail([], [], 0));
        byte[] avatarDelta = Client110MallGiftPackets.AvatarWorn188([wornAvatarView]);
        Check.Equal((byte)3, avatarDelta[0]);
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(avatarDelta.AsSpan(1)));
        // 1 worn avatar (188 + 12 suffix) + 11 empty delete rows (11 * 188)
        Check.Equal(3 + 12 * Client110AssetsPackets.ItemRowBytes + 12, avatarDelta.Length);

        var petViewForWorn = new LocalCreatureView(
            TemplateId: 3300010u, NativeSerial: 90001u, Name: "MiniPet", Level: 50, Exp: 0,
            Satiety: 80, ModeFlag: 0, Evolution: 0, EvolutionProgress: 0, TailFlag: 0, TownDisplay: true);
        var wornPetView = new LocalSpecialItemView(26, 3300010u, 90001u, 0, new byte[153], Pet: petViewForWorn);
        byte[] petDelta = Client110MallGiftPackets.PetWorn188(wornPetView, skin: null, includeSkin: true);
        Check.Equal((byte)3, petDelta[0]);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(petDelta.AsSpan(1)));
        Check.Equal(3 + 2 * Client110AssetsPackets.ItemRowBytes, petDelta.Length);

        byte[] artifactDelta = Client110MallGiftPackets.ArtifactWorn188([]);
        Check.Equal((byte)3, artifactDelta[0]);
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(artifactDelta.AsSpan(1)));
        Check.Equal(3 + 3 * Client110AssetsPackets.ItemRowBytes, artifactDelta.Length);

        // 5) Mode0 pet appearance + Mode1 creature (slot 26) & WeiyangWorn jade (slot 200/201)
        var petView = petViewForWorn;
        byte[] jadeRaw16 = new byte[16];
        jadeRaw16[0] = 0xAA;
        jadeRaw16[15] = 0x55;
        var jadeView = new LocalWeiyangWornView(200, 490123456u, jadeRaw16);
        var fullView = sampleView with
        {
            Pet = petView,
            WeiyangWorn = [jadeView]
        };
        byte[] mode0 = Client110EntryPackets.Mode0(fullView);
        Check.True(mode0.Length > 250, "Mode0 with town pet must serialize cleanly");
        byte[] mode1 = Client110EntryPackets.Mode1(fullView);
        // Verify jade entry (slot=200 + tid=490123456 + 16B) appears in Mode1
        byte[] expectedJadeBytes = new PacketWriter(22).U8(1).U8(200).U32(490123456u).Raw(jadeRaw16).Bytes();
        Check.True(mode1.AsSpan().IndexOf(expectedJadeBytes) >= 0, "Mode1 must contain 110CN WeiyangWorn jade entry");

        // 6) BuildOrdinaryBagChangePackets110 emits 2-frame delta when same slot swaps template
        var beforeSnap = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 101, 1, [])
        {
            Items = [Harness.MakeStackable(65, 100001u, 1u)],
            BagExpansion = 24
        };
        var afterSnap = beforeSnap with
        {
            Revision = 2,
            Items = [Harness.MakeStackable(65, 200002u, 3u), Harness.MakeStackable(66, 300003u, 5u)]
        };
        var diffPackets = Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(beforeSnap, afterSnap);
        Check.Equal(2, diffPackets.Length);
        Check.Equal((ushort)14, diffPackets[0].Opcode);
        Check.Equal((ushort)14, diffPackets[1].Opcode);
        // First packet clears slot 65 (template 0xFFFFFFFF); second packet adds slot 65 & slot 66
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(diffPackets[0].Body.AsSpan(1)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(diffPackets[0].Body.AsSpan(5)));
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(diffPackets[1].Body.AsSpan(1)));
    }

    private static Task Client110Round2SpringLotteryEnchantDanjinSkinAndTelemetryFixes()
    {
        var hashA = new string('A', 64);
        var hashB = new string('B', 64);
        LocalItemTemplate MakeTemplate(uint id, bool accountCommon = false) => new(
            id, LocalItemKind.Stackable, 65, 120,
            ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, hashA)
        {
            PvfGiftItem = true,
            AccountCommonInventory = accountCommon,
            WeaponQualification = LocalWeaponQualification.None
        };

        // 1) 2024 Spring Lottery (Event 2599): 20 slots, 3 types, air purity +25/+40 -> 100, 4 complete rounds, reset action=2
        string evt2024 = """
            [ui file]
            `Live\Else\Chn\2024\0111_PurchasePackage\UI\main.xui`
            [ticket index]
            490714226 1
            [reward type]
            0 8000 1 1000 2 1000
            [/reward type]
            [get chance point type]
            0 25 1 40
            [/get chance point type]
            [chance point type]
            2
            [chance point limit]
            100
            [reward]
            0 490714279 1 0 490714298 1 0 490714249 1 0 490714251 1 0 490714252 1 0 490714231 2 0 490714287 1 0 490714290 1 0 490714244 1 0 490714343 1 1 490714399 1 1 490714111 1 1 490714338 1 1 490714400 1 2 490714256 1 2 490714257 1 2 490714262 1 2 490714256 1 2 490714285 1 2 490714261 1
            [/reward]
            [complete reward]
            `title` `desc` 490714288 1 `title` `desc` 490714289 1 `title` `desc` 490714342 1 `title` `desc` 490714411 1
            [/complete reward]
            [complete reward method]
            1
            [game reset limit]
            3
            """;
        var lotteryDef = LocalMidsummer2021Catalog.ParseClient110Event2024(evt2024, hashB, id => MakeTemplate(id, id == 490714226));
        Check.True(lotteryDef.IsClient110Event2024, "2024 event definition flag must be true");
        Check.Equal(20, lotteryDef.Rewards.Length);
        Check.Equal(4, lotteryDef.CompleteRewards.Length);
        Check.Equal((byte)3, lotteryDef.ResetLimit);
        Check.True(lotteryDef.Ticket.AccountCommonInventory, "490714226 ticket must target list=45");

        var lotteryCatalog = new StubMidsummerCatalog(lotteryDef);
        var charTemplate = new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character = new LocalCharacter(101, 0, "Hero110", 0, 110, 1, 1, charTemplate.Stats, 38, 1, 200, 240, 5, 0, charTemplate.SourceHash)
        {
            Gameplay = new LocalGameplayProfile([], new(0, 13, 0, 0, 156, 156, 0, 100, 80), LocalQuestState.Empty, true)
        };
        var account = new LocalAccountSnapshot("local", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [character], character);
        var ticketAsset = new LocalItemAsset(Guid.NewGuid(), lotteryDef.Ticket, 25, LocalItemRules.CommonInventoryLocation, 0,
            new LocalItemAttributes(0, 0), new byte[119].ToImmutableArray(), []);
        var assets = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, character.Id, character.Revision, [])
        {
            Items = [ticketAsset],
            BagExpansion = 24
        };
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        static LocalAssetsSnapshot VerifyAndMaterializePlan(LocalAccountSnapshot acc, LocalAssetsSnapshot before, LocalMidsummer2021Plan plan)
        {
            LocalMidsummer2021Rules.ValidatePlan(acc, before, plan);
            LocalAssetsRules.ValidateGameplayPlan(acc, before, plan.Character, plan.Assets);
            LocalAssetCarryingRules.ValidateTransition(acc, before, plan.Assets, plan.Character);
            var addedReceipts = LocalReceiptChanges.NewReceipts(before, plan.Assets);
            Check.Equal(1, addedReceipts.Length);
            Check.Equal(0L, addedReceipts[0].Revision);

            long nextRevision = checked(before.Revision + 1);
            bool sharedChanged = !LocalItemRules.SameSharedAssets(before, plan.Assets);
            var materialized = LocalItemRules.WithItems(plan.Assets,
                LocalItemRules.All(plan.Assets).Select(x => x.InstanceId == Guid.Empty ? x with { InstanceId = Guid.NewGuid() } : x)) with
            {
                Revision = nextRevision,
                AccountRevision = sharedChanged ? checked(before.AccountRevision + 1) : before.AccountRevision
            };
            var completeGrants = LocalAssetMutations.Granted(before, materialized);
            materialized = LocalReceiptChanges.MapNewReceipts(before, materialized,
                receipt => receipt with
                {
                    Revision = nextRevision,
                    Grants = LocalReceiptChanges.MaterializedGrants(receipt, materialized, completeGrants),
                    PlannedGrants = default
                });
            Check.True(LocalAssetsRules.MatchesMaterialization(before, plan.Assets, materialized),
                "2024 festival lottery plan must materialize cleanly through storage validation");
            return materialized;
        }

        // Draw type 0 (+25 chance), then type 1 (+40 -> 65), then claim complete + reset (action=2)
        var draw1 = LocalMidsummer2021Rules.Plan(account, assets, new LocalMidsummer2021Command(1, 0), lotteryCatalog, nowMs, _ => 0u);
        var materializedDraw1 = VerifyAndMaterializePlan(account, assets, draw1);
        var s1 = LocalMidsummer2021Rules.ReadClient110State(materializedDraw1);
        Check.Equal((byte)25, s1.Chance);
        Check.Equal(1u << draw1.ResultIndex, s1.ClaimedMask);
        Check.Equal(24u, LocalItemRules.All(materializedDraw1).Single(x => x.Location == LocalItemRules.CommonInventoryLocation).Count);

        // Simulate full 20-slot board -> claim round 0 complete reward -> reset to round 1
        var fullState = new LocalMidsummer2021State(LocalMidsummer2021Rules.FullMaskFor(20), 0, false, ResetCount: 0);
        var fullReceipt = new LocalRewardReceipt("client110:purchasepackage2024:1", "action=0", $"{fullState.ClaimedMask},{fullState.Chance},0,0", 1)
        { NoAssetGrants = true };
        var fullAssets = assets with { Receipts = assets.Receipts.SetItem(fullReceipt.Key, fullReceipt) };
        var claimPlan = LocalMidsummer2021Rules.Plan(account, fullAssets, new LocalMidsummer2021Command(2, 1), lotteryCatalog, nowMs, _ => 0u);
        var committedAfterClaim = VerifyAndMaterializePlan(account, fullAssets, claimPlan);
        var sClaim = LocalMidsummer2021Rules.ReadClient110State(committedAfterClaim);
        Check.True(sClaim.CompleteClaimed, "Round 0 complete reward must be marked claimed");
        Check.True(LocalItemRules.All(committedAfterClaim).Any(x => x.Template.TemplateId == 490714288u), "Round 0 reward 490714288 must be granted");

        var afterClaimChar = character with { Revision = committedAfterClaim.Revision };
        var afterClaimAccount = account with { Selected = afterClaimChar, Characters = [afterClaimChar] };
        var resetPlan = LocalMidsummer2021Rules.Plan(afterClaimAccount, committedAfterClaim, new LocalMidsummer2021Command(3, 2), lotteryCatalog, nowMs, _ => 0u);
        var committedAfterReset = VerifyAndMaterializePlan(afterClaimAccount, committedAfterClaim, resetPlan);
        var sReset = LocalMidsummer2021Rules.ReadClient110State(committedAfterReset);
        Check.Equal(0u, sReset.ClaimedMask);
        Check.True(!sReset.CompleteClaimed, "Reset clears complete flag");
        Check.Equal((byte)1, sReset.ResetCount);

        // Packet codec supports action=2 and 20-bit mask + chance=100
        byte[] c1934Reset = new PacketWriter(21).Raw(new byte[13]).I32(2).I32(0).Bytes();
        Check.Equal(2, Client110FestivalItemsPackets.ReadFestivalLottery110(c1934Reset).Action);
        byte[] n2105 = Client110FestivalItemsPackets.FestivalLotteryNotice13(20, 100, 0x1FFFFEu, true, extra0: 1);
        Check.Equal(13, n2105.Length);
        Check.Equal(20, BinaryPrimitives.ReadInt32LittleEndian(n2105.AsSpan(0)));
        Check.Equal((byte)100, n2105[4]);
        Check.Equal(0x1FFFFEu, BinaryPrimitives.ReadUInt32LittleEndian(n2105.AsSpan(5)));
        Check.Equal((byte)1, n2105[9]);
        Check.Equal((byte)1, n2105[10]);

        // 2) 110CN Danjin jar native pool (chn_newluckyboxsystem.evt)
        string danjinEvt = """
            [reward mail info]
            `Danjin_Jar_mail_title` `Danjin_Jar_mail_message`
            [lucky box result grade random]
            `new lucky box` `grade b` 98100 `grade a` 1500 `grade s` 400
            [/lucky box result grade random]
            [goods item pool]
            490711264 2 60000 15 1 40000
            [/goods item pool]
            [result item group]
            [result grade]
            `grade b`
            [item list]
            490711263 3 100000 0
            [/item list]
            [/result item group]
            [result item group]
            [result grade]
            `grade a`
            [item list]
            490711275 1 100000 1
            [/item list]
            [/result item group]
            [result item group]
            [result grade]
            `grade s`
            [item list]
            490714344 1 75000 1 490714345 1 25000 1
            [/item list]
            [/result item group]
            """;
        var jarTemplate = MakeTemplate(490711263u);
        var jarDef = LocalPvfAncientHeroLuckyBoxCatalog.ParseClient110DanjinJar(jarTemplate, danjinEvt, hashB, id => MakeTemplate(id),
            id => id == 490711275u ? (byte)2 : (byte)0);
        Check.True(jarDef.IsClient110DanjinJar, "Danjin jar definition must mark IsClient110DanjinJar");
        Check.Equal(2, jarDef.LimitedRewards.Length);
        var jarAssets = assets with
        {
            Items = [new LocalItemAsset(Guid.NewGuid(), jarTemplate, 25, 0, 65, new LocalItemAttributes(0, 0), new byte[119].ToImmutableArray(), [])]
        };
        // 2a) 土罐 10 连严格按 PVF 原版概率走，不再触发 100 级魔盒的强制 A/S 保底
        var allOrdinaryPlan = LocalAncientHeroLuckyBoxRules.Plan(account, jarAssets,
            new LocalAncientHeroLuckyBoxOpenCommand(5, 1, 65, 490711263u, 0),
            new StubLuckyBoxCatalog(jarDef), new LocalAncientHeroLuckyBoxTests.Towns(), DateTimeOffset.UtcNow, _ => 0);
        Check.Equal(10, allOrdinaryPlan.Results.Length);
        Check.True(allOrdinaryPlan.Results.All(r => r.ResultGrade == 1), "110CN Danjin jar ten-open must follow native PVF weights without forced A/S guarantee");
        Check.True(allOrdinaryPlan.Results.All(r => r.LimitedTemplateId != 0 && r.LimitedCount > 0), "Every Danjin jar roll must include goods item pool reward");
        Check.True(allOrdinaryPlan.Results.Any(r => r.TemplateId == 490711263u && r.Count == 3u), "Danjin jar pool may legitimately grant source jar 490711263");

        // 2b) 当随机落入稀有/金色区间（>=98100）时，满级宝珠正确附带 EnchantUpgradeCount
        int seqRoll = 0;
        var gradeAPlan = LocalAncientHeroLuckyBoxRules.Plan(account, jarAssets,
            new LocalAncientHeroLuckyBoxOpenCommand(6, 0, 65, 490711263u, 0),
            new StubLuckyBoxCatalog(jarDef), new LocalAncientHeroLuckyBoxTests.Towns(), DateTimeOffset.UtcNow,
            max => seqRoll++ == 1 ? 98_500L : 0L);
        Check.Equal((byte)2, gradeAPlan.Results[0].ResultGrade);
        var upgradedBead = gradeAPlan.Assets.Items.Single(x => x.Template.TemplateId == 490711275u);
        Check.Equal((byte)2, upgradedBead.Attributes.EnchantUpgradeCount);
        Check.Equal((byte)2, upgradedBead.Raw119[18]);
        var upgradedSet = LocalAncientHeroLuckyBoxRules.UpgradedBeadProducts(gradeAPlan);
        Check.True(upgradedSet is not null && upgradedSet.Contains(490711275u), "Upgraded bead products must report max-level Danjin jar beads");

        // 2c) 土罐开出的已登记契约道具自动折算账号到期时间并移出背包（不残留在主背包中）
        LocalContractRegistry.Register(43u, new LocalContractRegistry.ContractGrant(LocalPremiumRules.SkillMaster, Days: 1));
        string contractEvt = danjinEvt.Replace("490711264 2 60000 15 1 40000", "43 1 100000");
        var contractDef = LocalPvfAncientHeroLuckyBoxCatalog.ParseClient110DanjinJar(jarTemplate, contractEvt, hashB, id => MakeTemplate(id));
        var nowContract = DateTimeOffset.FromUnixTimeSeconds(1_760_000_000L);
        var contractPlan = LocalAncientHeroLuckyBoxRules.Plan(account, jarAssets,
            new LocalAncientHeroLuckyBoxOpenCommand(7, 0, 65, 490711263u, 0),
            new StubLuckyBoxCatalog(contractDef), new LocalAncientHeroLuckyBoxTests.Towns(), nowContract, _ => 0);
        Check.Equal(43u, contractPlan.Results[0].LimitedTemplateId);
        Check.True(contractPlan.ContractGrant is { Contracts: 1 }, "Danjin jar contract reward must produce ContractGrant proof");
        Check.Equal(nowContract.ToUnixTimeSeconds() + 86_400L, contractPlan.Assets.Premium.SkillMasterExpiresAt);
        Check.True(contractPlan.Assets.Items.All(x => x.Template.TemplateId != 43u), "Activated contract must not remain in ordinary inventory");
        byte[] wireGradeS = LocalAncientHeroLuckyBoxPackets.Client110Opened(0,
            [new LocalAncientHeroLuckyBoxReward(1, 3, 10342967u, 1u, 490711264u, 2u)]);
        Check.Equal((byte)3, wireGradeS[6]); // grade s = 3 (1-based)
        Check.Equal(490711264u, BinaryPrimitives.ReadUInt32LittleEndian(wireGradeS.AsSpan(7)));  // item_0 = goods pool (bonus)
        Check.Equal(10342967u, BinaryPrimitives.ReadUInt32LittleEndian(wireGradeS.AsSpan(11)));  // item_1 = main graded reward
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(wireGradeS.AsSpan(15)));         // count_0 = goods count
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(wireGradeS.AsSpan(19)));         // count_1 = main count

        // 3) 110CN enchant bead with [icon marks], [booster selection...] and card [unable use rarity] containing `normal`
        string bead110 = """
            [name]
            `2024 Spring Bead`
            [grade]
            1
            [rarity]
            4
            [usable job]
            `[all]`
            [/usable job]
            [minimum level]
            1
            [stackable type]
            `[enchant waste]` 0
            [icon marks]
            `item/iconmark.img` 0
            [/icon marks]
            [booster selection is check same stackable item in inventory]
            1
            [monster card id]
            490714347
            [/monster card id]
            """;
        string card110 = """
            [stackable type]
            `[material expert job]` 1
            [item category]
            `monster card`
            [string data]
            `desc` `[shoulder]`
            [/string data]
            [unable use rarity]
            `common` `uncommon` `rare` `normal` `chronicle` `unique`
            [/unable use rarity]
            """;
        var parsedBead110 = LocalEquipmentCraftCatalog.ParseEnchant(490714304u, bead110, hashA, card110, hashB, isClient110: true);
        Check.Equal(490714347u, parsedBead110.CardTemplateId);
        Check.True(parsedBead110.TargetRarities.SequenceEqual([4, 6, 7]), "110CN normal-denied card must resolve to epic/legendary/mythology [4,6,7]");
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftCatalog.ParseEnchant(490714304u, bead110, hashA, card110, hashB, isClient110: false));

        // 4) 110CN skin voucher 490018228 with [icon marks] & [need material] + C2154(33B)/C2155(173B) telemetry codec/routes
        string voucher110 = """
            [name]
            `Ozma Frame Voucher`
            [stackable type]
            `[waste]` 0
            [action type]
            `[add skin storage]` 440000001
            [action target]
            `[character]`
            [action expiration info]
            `[unlimit]`
            [action usable place]
            `[village]` `[seria room]`
            [/action usable place]
            [icon marks]
            `item/iconmark.img` 0
            [/icon marks]
            [need material]
            1000 10
            [/need material]
            """;
        var parsedVoucher = LocalDamageFontCatalog.Parse(490018228u, voucher110, hashA, isClient110: true);
        Check.Equal(440000001u, parsedVoucher.Skin);

        byte[] p2154 = new byte[40];
        p2154[0] = 1;
        p2154[32] = 0x7F;
        Check.Equal(33, Client110PacketCodec.TrimKnownC2SPadding(1, 2154, p2154).Length);
        byte[] p2155 = new byte[176];
        p2155[0] = 2;
        p2155[172] = 0x55;
        Check.Equal(173, Client110PacketCodec.TrimKnownC2SPadding(1, 2155, p2155).Length);

        var bridgeOpcodes = Client110BridgeModule.Routes().Select(r => r.Key.Opcode).ToHashSet();
        Check.True(bridgeOpcodes.Contains(2154) && bridgeOpcodes.Contains(2155), "Bridge routes must silently observe C2154/C2155");

        // 5) ACK1395 shares the native N1331 reader 0x142a88fd0.
        // Its 0x20C4-byte info block includes the 40-byte AccountFlag row at +0x209C.
        const int adventureInfoBytes = 0x20C4;
        const int accountFlagOffset = 0x209C;
        Check.Bytes([0, 3, 0], LocalAdventurePackets.Rejected(3));
        byte[] empty1395 = LocalAdventurePackets.ProfileEmpty110(1);
        Check.Equal(36 + adventureInfoBytes, empty1395.Length);
        {
            var r = new PacketReader(empty1395);
            Check.Equal((byte)1, r.U8());
            Check.Equal(0, r.I32());
            Check.Equal((ushort)1, r.U16());
            Check.Equal(20260101u, r.U32());
            Check.Bytes([0, 0, 0, 0], r.Raw(4).ToArray());
            var infoBlob = r.Block(adventureInfoBytes);
            Check.Equal(adventureInfoBytes, infoBlob.Length);
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(infoBlob.Slice(0, 4)));
            Check.Equal(0ul, BinaryPrimitives.ReadUInt64LittleEndian(infoBlob.Slice(8, 8)));
            Check.Bytes(new PacketWriter(40)
                .U32(100380070).U32(0)
                .U32(90004).U32(0).U32(90008).U32(0)
                .U32(90016).U32(0).U32(90024).U32(0).Bytes(),
                infoBlob.Slice(accountFlagOffset, 40).ToArray());
            Check.Equal(0, r.Block(16).Length);
            Check.Equal((ushort)0, r.U16());
            Check.Equal(0, r.I32());
            Check.Equal((ushort)0, r.U16());
            Check.Equal((byte)0, r.U8());
            Check.Equal(0, r.Block(30).Length);
            Check.Equal(0, r.Remaining);
        }
        byte[] named1395 = LocalAdventurePackets.Profile110(7, "我的超长冒险团名称截断验证", 20261124u, 35, 123456ul,
            accountFlag: new LocalAccountFlagView(100380067u, 4, 90004u, 90008u, 90016u, 90024u));
        {
            var r = new PacketReader(named1395);
            Check.Equal((byte)1, r.U8());
            Check.Equal(0, r.I32());
            Check.Equal((ushort)7, r.U16());
            Check.Equal(20261124u, r.U32());
            Check.Bytes([0, 0, 0, 0], r.Raw(4).ToArray());
            var infoBlob = r.Block(adventureInfoBytes);
            Check.Equal(adventureInfoBytes, infoBlob.Length);
            Check.Equal(35u, BinaryPrimitives.ReadUInt32LittleEndian(infoBlob.Slice(0, 4)));
            Check.Equal(123456ul, BinaryPrimitives.ReadUInt64LittleEndian(infoBlob.Slice(8, 8)));
            Check.Equal(100380067u, BinaryPrimitives.ReadUInt32LittleEndian(infoBlob.Slice(accountFlagOffset, 4)));
            Check.Equal((byte)4, infoBlob[accountFlagOffset + 4]);
            var nameBlob = r.Block(16);
            Check.True(nameBlob.Length > 0 && nameBlob.Length <= 16, "110CN name length must stay strictly < 17 bytes");
            Check.Equal((ushort)0, r.U16());
            Check.Equal(0, r.I32());
            Check.Equal((ushort)0, r.U16());
            Check.Equal((byte)0, r.U8());
            Check.Equal(0, r.Block(30).Length);
            Check.Equal(0, r.Remaining);
        }

        // 6) 110CN N402 / N426 GuideMgr completed sets (0..127, 129B) prevent popup guides reappearing on relogin
        byte[] guides = Client110EntryPackets.AllGuidesCompleted();
        Check.Equal(129, guides.Length);
        Check.Equal((byte)128, guides[0]);
        Check.Equal((byte)0, guides[1]);
        Check.Equal((byte)127, guides[128]);

        // 7) 110CN monthly support package tickets (fatiguetime monthly delete) + SameBoxSourceTemplate CashPackageReward + Quest 2674 TP+2 + Job 16
        const string monthlyTicketScript = """
            [name]
            `风云崛起任务完成券`
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            50
            [stackable type]
            `[etc]` 1
            [action type]
            `[any quest clear]` 2674
            [/action type]
            [use action packet]
            0
            [fatiguetime monthly delete]
            [action usable place]
            `[village]` `[seria room]`
            [/action usable place]
            """;
        var parsedTicket100 = LocalQuestTicketResources.Parse(490026583u, monthlyTicketScript, hashA, isClient110: false);
        Check.True(parsedTicket100.UnsupportedReason is not null, "100-cap strict ticket parser must keep rejecting monthly delete");
        var parsedTicket110 = LocalQuestTicketResources.Parse(490026583u, monthlyTicketScript, hashA, isClient110: true);
        Check.True(parsedTicket110.UnsupportedReason is null, "110CN ticket parser must accept fatiguetime monthly delete");

        var capFromPkg = new LocalItemTemplate(490710140u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, hashA)
        { PvfGiftItem = true, CashPackageReward = true };
        var capPrepared = capFromPkg with { CashPackageReward = false };
        Check.True(LocalItemRules.SameBoxSourceTemplate(capFromPkg, capPrepared), "Cash package reward capsule must match prepared gift template");

        var tpQuest = new LocalQuestTicketQuestDefinition(2674, hashA, 50, 255, -1, -1, -1, "side", 0, [], [], [], [], [], [])
        { Name = "[特性点] 风云崛起 (5/5)", RewardType = "tp", TpAward = 2 };
        var archer = new LocalCharacter(1, 0, "Archer110", 16, 110, 0, 0, new(ImmutableDictionary<string, long>.Empty), 38, 1, 450, 234, 5, 0, hashA)
        { Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Progression = LocalGameplayProfile.Empty.Progression with { GrowType = 1, Hp = 1000, Mp = 1000 } } };
        var tpPlan = LocalQuestTicketRules.Complete(archer, parsedTicket110, [tpQuest], null!);
        Check.Equal(1, tpPlan.Completed.Length);
        Check.Equal((ushort)2674, tpPlan.Completed[0]);
        Check.Equal((ushort)2, tpPlan.Character.Gameplay.Progression.Tp);

        // 8) 110CN C684 name check boundary (valid GBK, 1-byte short name, empty name)
        var nameReq = new PacketWriter(16).Block(LocalEntryPackets.EncodeCharacterName("弓箭手")).Bytes();
        Check.Equal("弓箭手", Client110EntryPackets.ReadNameCheckRequest(nameReq));
        Check.Equal("", Client110EntryPackets.ReadNameCheckRequest(new PacketWriter(8).Block(new byte[] { (byte)'a' }).Bytes()));
        Check.Equal("", Client110EntryPackets.ReadNameCheckRequest(new PacketWriter(4).U32(0).Bytes()));

        // 9) 110CN Archer (Job 16) awakening advancement rules (Stage 1/2/3), Traveler Q21147 grow mismatch, & implicit Shonan tournament selectors
        var archerAwk1 = new LocalQuestDefinition(21096, LocalQuestKind.ClearMap, -1, [100008696], hashA, 50, 255, 16, 1, -1, "epic", 0, [], [], [], [], [], [], [], [], new LocalQuestAwakening(16, 1, 1))
        { AdvancementChain = 2 };
        Check.True(LocalQuestAdvancement.AcceptanceIssue(archer, archerAwk1) is null, "Archer 1st awakening quest must be accepted");
        Check.Equal((byte)0x11, LocalQuestAdvancement.RewardGrowType(archer, archerAwk1));

        var archerAwk2Hero = archer with { Gameplay = archer.Gameplay with { Progression = archer.Gameplay.Progression with { GrowType = 0x11 } } };
        var archerAwk2 = new LocalQuestDefinition(21110, LocalQuestKind.ClearMap, -1, [95264], hashA, 75, 255, -1, 1, -1, "achievement", 0, [], [], [], [], [], [], [], [], new LocalQuestAwakening(-1, 1, 2))
        { AdvancementChain = 3 };
        Check.True(LocalQuestAdvancement.AcceptanceIssue(archerAwk2Hero, archerAwk2) is null, "Archer 2nd awakening quest must be accepted");
        Check.Equal((byte)0x21, LocalQuestAdvancement.RewardGrowType(archerAwk2Hero, archerAwk2));

        const string traveler2ndScript = """
            [grade]
            `[achievement]`
            [grow type]
            1
            [level]
            75 10000
            [type]
            `[clear map]`
            [sub type]
            -1
            [int data]
            95264
            [/int data]
            [reward type]
            `[awakening type]`
            [reward int data]
            2
            [/reward int data]
            [target character]
            `[archer]` 2 1
            [/target character]
            [job change quest]
            3
            [grow number]
            0
            """;
        var traveler2nd = LocalQuestCatalog.Parse(21147, traveler2ndScript, retainUnsupportedEligibility: true, isClient110: true);
        Check.Equal(-1, traveler2nd.Grow);
        Check.Equal(-1, traveler2nd.AwakeningAward!.Grow);
        var travelerHero = archer with { Gameplay = archer.Gameplay with { Progression = archer.Gameplay.Progression with { GrowType = 0x12 } } };
        Check.True(LocalQuestAdvancement.AcceptanceIssue(travelerHero, traveler2nd) is null, "Traveler 2nd awakening Q21147 must match [target character] [archer] 2 1");
        Check.Equal((byte)0x22, LocalQuestAdvancement.RewardGrowType(travelerHero, traveler2nd));

        var archerAwk3Hero = archer with { Gameplay = archer.Gameplay with { Progression = archer.Gameplay.Progression with { GrowType = 0x21 } } };
        var archerAwk3 = new LocalQuestDefinition(6423, LocalQuestKind.MeetNpc, -1, [100000338], hashA, 100, 255, -1, -1, -1, "achievement", 0, [], [], [], [], [], [], [], [], new LocalQuestAwakening(-1, -1, 3))
        { AdvancementChain = 4 };
        Check.True(LocalQuestAdvancement.AcceptanceIssue(archerAwk3Hero, archerAwk3) is null, "Archer 3rd awakening quest must be accepted");
        Check.Equal((byte)0x31, LocalQuestAdvancement.RewardGrowType(archerAwk3Hero, archerAwk3));

        const string shonan110Sample = "[dungeon]\n123 5144 124 5146 123 21107 124 21109\n[/dungeon]\n";
        Check.Equal(0, LocalDungeonCatalog.AdvancementSelectors(shonan110Sample, 123, allowImplicitInProgress: false).Count);
        var shonan123 = LocalDungeonCatalog.AdvancementSelectors(shonan110Sample, 123, allowImplicitInProgress: true);
        Check.True(shonan123.Contains(5144) && shonan123.Contains(21107), "110CN implicit Shonan tournament selectors must match both legacy and Archer quests");
        return Task.CompletedTask;
    }

    private sealed class StubMidsummerCatalog(LocalMidsummer2021Definition def) : ILocalMidsummer2021Catalog
    {
        public LocalMidsummer2021Definition Get() => def;
    }

    private sealed class StubLuckyBoxCatalog(LocalAncientHeroLuckyBoxDefinition def) : ILocalAncientHeroLuckyBoxCatalog
    {
        public LocalAncientHeroLuckyBoxDefinition? FindLuckyBox(uint template) => template == def.Source.TemplateId ? def : null;
    }

    private sealed class StubCashPackageCommerce(LocalCashPackageOffer allowedOffer, LocalGiftBoxDefinition[]? giftBoxes = null) : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new NotImplementedException();
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotImplementedException();
        public LocalCashPackageOffer ResolvePackage(uint template)
            => template == allowedOffer.Template.TemplateId ? allowedOffer : throw new InvalidDataException("Unavailable");
        public LocalGiftBoxDefinition? FindGiftBox(uint template)
            => giftBoxes?.FirstOrDefault(box => box.Template.TemplateId == template);
        public uint SalePrice(uint template) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
        public void RequireNpc(LocalCharacter character, uint npc) { }
    }

    private sealed record SeedCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalDungeonState? Run) : SessionCommand;

    private sealed record SeedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalDungeonState? Run) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => Run is null ? [Account, Assets] : [Account, Assets, Run];
    }

    private sealed class SyntheticExecutor : ICommandExecutor
    {
        public SessionCommand? LastCommand { get; private set; }

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken cancellationToken)
        {
            if (command is SeedCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.Account, seed.Assets, seed.Run)));

            LastCommand = command;
            var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
            var character = account.Selected!;

            switch (command)
            {
                case Client110CardLotteryCommand { Action: Client110CardLotteryCommand.ProjectAction } projection:
                    return ValueTask.FromResult(new CommandEffect("CardLottery",
                        new Client110CardLotteryOutcome(true, Client110CardLotteryState.Empty, projection.Action, projection.Param)));
                case LocalCashPackageOpenCommand open:
                {
                    if (open.Slot == 112)
                    {
                        return ValueTask.FromResult(new CommandEffect("CashPackage",
                            new LocalCommerceOutcome(LocalCommerceStatus.Rejected, account, assets, Reason: "Asset destination category is full", Error: 0)
                            {
                                GiftFailure = LocalGiftFailure.Inventory
                            }));
                    }
                    var nextItems = assets.Items.RemoveAll(r => r.Location == 0 && r.Slot == open.Slot);
                    var bonusItem = Harness.MakeStackable(slot: 75, templateId: 490708001u, count: 1u);
                    nextItems = nextItems.Add(bonusItem);
                    var grantedAvatar = Harness.MakeAvatarAsset(location: 1, slot: 0, templateId: 5000010u);
                    var grantedPet = Harness.MakePetAsset(location: 7, slot: 0, templateId: 3300010u, nativeSerial: 90001u, satiety: 100);
                    var nextSpecial = character.Gameplay.SpecialAssets with
                    {
                        Items = character.Gameplay.SpecialAssets.Items.Add(grantedAvatar).Add(grantedPet)
                    };
                    var id = assets.Items.Single(i => i.Location == 0 && i.Slot == open.Slot).Template.TemplateId;
                    var used = character.Gameplay.GiftBoxUses.SetItem(id,
                        new(DateTimeOffset.Parse("2026-11-23T06:00:00+08:00").ToUnixTimeSeconds(), 0, 1, 0, 0, 0));
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems },
                        character with { Gameplay = character.Gameplay with { SpecialAssets = nextSpecial, GiftBoxUses = used } });
                    return ValueTask.FromResult(new CommandEffect("CashPackage",
                        new LocalCommerceOutcome(LocalCommerceStatus.PackageOpened, nextAcc, nextAssets, Apply: true)
                        {
                            OpenedBoxTemplate = id,
                            GiftSpecialGrants = [grantedAvatar, grantedPet]
                        }));
                }

                case LocalPotionUseCommand pot:
                {
                    bool isPetFeed = pot.List == 7;
                    var nextItems = DecrementSlot(assets.Items, pot.List, pot.Slot);
                    var nextChar = character;
                    if (isPetFeed)
                    {
                        var updatedSpecials = character.Gameplay.SpecialAssets.Items.Select(x =>
                            x.Location == 3 && x.Slot == 26 && x.Pet is not null
                                ? x with { Pet = x.Pet with { Satiety = (byte)Math.Min(100, x.Pet.Satiety + 20) } }
                                : x).ToImmutableArray();
                        nextChar = character with
                        {
                            Gameplay = character.Gameplay with
                            {
                                SpecialAssets = character.Gameplay.SpecialAssets with { Items = updatedSpecials }
                            }
                        };
                    }
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems }, nextChar);
                    var replay = new LocalPotionReplay("town", pot, nextAssets.Revision, nextAssets.AccountRevision);
                    return ValueTask.FromResult(new CommandEffect("Potion",
                        new LocalPotionOutcome(LocalPotionStatus.Used, nextAcc, nextAssets, Apply: true, Replay: replay)
                        {
                            PetFed = isPetFeed
                        }));
                }

                case LocalFatigueItemCommand fat:
                {
                    var nextItems = DecrementSlot(assets.Items, fat.List, fat.Slot);
                    var nextProg = character.Gameplay.Progression with { Fatigue = 130 };
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems },
                        character with { Gameplay = character.Gameplay with { Progression = nextProg } });
                    var replay = new LocalFatigueItemReplay("town", fat, nextAssets.Revision, nextAssets.AccountRevision);
                    return ValueTask.FromResult(new CommandEffect("Fatigue",
                        new LocalFatigueItemOutcome(LocalFatigueItemStatus.Used, nextAcc, nextAssets, Apply: true, Replay: replay)));
                }

                case LocalDamageFontUseCommand font:
                {
                    var nextItems = DecrementSlot(assets.Items, font.List, font.Slot);
                    var nextFonts = LocalDamageFontRules.State(character.Gameplay);
                    var updatedFonts = nextFonts with { Owned = nextFonts.Owned.Add(400000035u) };
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems },
                        character with { Gameplay = character.Gameplay with { DamageFonts = updatedFonts } });
                    return ValueTask.FromResult(new CommandEffect("DamageFont",
                        new LocalDamageFontOutcome(LocalDamageFontStatus.Used, nextAcc, nextAssets)
                        {
                            GrantedSkin = 400000035u
                        }));
                }

                case LocalBackgroundUnlockCommand bg:
                {
                    var nextItems = DecrementSlot(assets.Items, bg.List, bg.Slot);
                    var nextBg = account.Backgrounds with
                    {
                        Owned = account.Backgrounds.Owned.Add(new LocalBackgroundEntitlement(1, 5, 0))
                    };
                    var (nextAcc, nextAssets) = Advance(account with { Backgrounds = nextBg }, assets with { Items = nextItems }, character);
                    return ValueTask.FromResult(new CommandEffect("Background",
                        new LocalBackgroundOutcome(LocalBackgroundStatus.Unlocked, nextAcc, nextAssets, Apply: true)));
                }

                case LocalMileageItemCommand mil:
                {
                    var nextItems = DecrementSlot(assets.Items, mil.List, mil.Slot);
                    var nextWallet = new LocalMileageWallet(assets.Mileage.Balance + 50, assets.Mileage.ByCashshop, assets.Mileage.Today + 50);
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems, Mileage = nextWallet }, character);
                    var replay = new LocalMileageItemReplay("town", mil, nextAssets.Revision, nextAssets.AccountRevision);
                    return ValueTask.FromResult(new CommandEffect("Mileage",
                        new LocalMileageItemOutcome(LocalMileageItemStatus.Used, nextAcc, nextAssets, Apply: true, Replay: replay)));
                }

                case LocalLevel100CapsuleCommand cap:
                {
                    var nextItems = DecrementSlot(assets.Items, cap.List, cap.Slot);
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems }, character with { Level = 100 });
                    return ValueTask.FromResult(new CommandEffect("Capsule100",
                        new LocalLevel100CapsuleOutcome(LocalLevel100CapsuleStatus.Used, nextAcc, nextAssets, Apply: true)));
                }

                case LocalAuraSkinCommand skin:
                {
                    var nextItems = DecrementSlot(assets.Items, 0, skin.Source);
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems },
                        character with { Gameplay = character.Gameplay with { PetSkinUnlocked = true } });
                    return ValueTask.FromResult(new CommandEffect("AuraSkin",
                        new LocalAuraSkinOutcome(LocalAuraSkinStatus.Used, nextAcc, nextAssets)));
                }

                case LocalQuestTicketCommand qt:
                {
                    var nextItems = DecrementSlot(assets.Items, qt.List, qt.Slot);
                    var nextQuests = character.Gameplay.Quests with
                    {
                        Cleared = character.Gameplay.Quests.Cleared.SetItem(3145, 1)
                    };
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems },
                        character with { Gameplay = character.Gameplay with { Quests = nextQuests } });
                    return ValueTask.FromResult(new CommandEffect("QuestTicket",
                        new LocalQuestTicketOutcome(LocalQuestTicketStatus.Used, nextAcc, nextAssets, Apply: true)));
                }

                case LocalPetEnchantCommand petEnchant:
                {
                    var nextItems = DecrementSlot(assets.Items, petEnchant.SourceList, petEnchant.SourceSlot);
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems }, character);
                    var replay = new LocalPetEnchantReplay(account.OwnerGuid, account.Epoch, character.Id, petEnchant, nextAssets.Revision, nextAssets.AccountRevision);
                    return ValueTask.FromResult(new CommandEffect("PetEnchant",
                        new LocalPetEnchantOutcome(LocalPetEnchantStatus.Used, nextAcc, nextAssets, Replay: replay)));
                }

                case LocalCollectBoxCommand cb:
                {
                    var state = character.Gameplay.CollectBox ?? LocalCollectBoxState.Empty;
                    var nextItems = assets.Items;
                    ushort? changedSlot = null;
                    if (cb.Action == LocalCollectBoxAction.Select)
                    {
                        state = state with { Selected = cb.Box };
                    }
                    else if (cb.Action == LocalCollectBoxAction.Add)
                    {
                        var bead = assets.Items.Single(r => r.Location == 0 && r.Slot == cb.Slot);
                        nextItems = assets.Items.Remove(bead);
                        state = state with { Beads = state.Beads.Add(new LocalCollectBoxBead(cb.Box, 0, bead)) };
                        changedSlot = cb.Slot;
                    }
                    else if (cb.Action == LocalCollectBoxAction.Remove)
                    {
                        var removed = state.Beads.First(b => b.Box == cb.Box && b.Item.Template.TemplateId == cb.Item);
                        state = state with { Beads = state.Beads.Remove(removed) };
                        nextItems = assets.Items.Add(removed.Item with { Location = 0, Slot = 66 });
                        changedSlot = 66;
                    }
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems },
                        character with { Gameplay = character.Gameplay with { CollectBox = state } });
                    return ValueTask.FromResult(new CommandEffect("CollectBox",
                        new LocalCollectBoxOutcome(true, nextAcc, nextAssets, InventorySlot: changedSlot)));
                }

                case LocalDisassembleCommand dis:
                {
                    var nextItems = assets.Items.RemoveAll(r => r.Location == dis.List && dis.Slots.Contains(r.Slot));
                    var cube = Harness.MakeStackable(slot: 121, templateId: 3037u, count: 15u);
                    nextItems = nextItems.Add(cube);
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems }, character);
                    var grant = new LocalAssetGrantResult(cube.InstanceId, cube.Template.TemplateId, 0, cube.Slot, 15u);
                    return ValueTask.FromResult(new CommandEffect("Disassemble",
                        new LocalCommerceOutcome(LocalCommerceStatus.Disassembled, nextAcc, nextAssets, Grants: [grant], Apply: true)));
                }

                case LocalEquipmentCraftCommand craft:
                {
                    var nextItems = assets.Items.ToList();
                    int idx = nextItems.FindIndex(r => r.Location == craft.List && r.Slot == craft.Slot);
                    if (idx >= 0)
                    {
                        var item = nextItems[idx];
                        if (craft.Method == LocalEquipmentCraftMethod.Forge)
                            nextItems[idx] = item with { Attributes = item.Attributes with { Forge = (byte)(item.Attributes.Forge + 1) } };
                        else if (craft.BookAction >= 0)
                            nextItems[idx] = item with { Attributes = item.Attributes with { AmplificationType = (byte)Math.Max(1, craft.Selection), Reinforcement = craft.BookAction == 2 ? (byte)7 : item.Attributes.Reinforcement } };
                        else if (craft.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify)
                            nextItems[idx] = item with { Attributes = item.Attributes with { Reinforcement = (byte)(item.Attributes.Reinforcement + 1) } };
                    }
                    var (nextAcc, nextAssets) = Advance(account, assets with { Gold = assets.Gold - 1000, Items = nextItems.ToImmutableArray() }, character);
                    var craftResult = craft.Method switch
                    {
                        LocalEquipmentCraftMethod.Forge => new LocalEquipmentCraftResult(true, 0, 1, 0, craft.MaterialSlot, 1u, 0u),
                        LocalEquipmentCraftMethod.Enchant => new LocalEquipmentCraftResult(true, 0, 0, 0, (short)craft.SourceSlot, 1u, 0u),
                        LocalEquipmentCraftMethod.Ticket when craft.BookAction >= 0 => new LocalEquipmentCraftResult(true, 0, craft.BookAction == 2 ? (byte)7 : (byte)0, 0, craft.MaterialSlot, 1u, 0u),
                        _ => new LocalEquipmentCraftResult(true, 0, 1, 0, craft.MaterialSlot, 0u, 0u)
                    };
                    return ValueTask.FromResult(new CommandEffect("Craft",
                        new LocalEquipmentCraftOutcome(nextAcc, nextAssets, craftResult, Apply: true) { BeforeAssets = assets }));
                }

                case LocalQualityBoxCommand qb:
                {
                    var nextItems = DecrementSlot(assets.Items, 0, qb.SourceSlot);
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems }, character);
                    var applied = new LocalQualityBoxResult(qb.SourceSlot, 1u);
                    var replay = new LocalQualityBoxReplay(account.OwnerGuid, account.Epoch, character.Id, qb, nextAssets.Revision, nextAssets.AccountRevision, applied);
                    return ValueTask.FromResult(new CommandEffect("QualityBox",
                        new LocalQualityBoxOutcome(LocalQualityBoxStatus.Used, nextAcc, nextAssets, applied, Replay: replay)));
                }

                case LocalEmblemCommand emb:
                {
                    var nextItems = DecrementSlot(assets.Items, 0, emb.Rows[0].Slot);
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems }, character);
                    var replay = new LocalEmblemReplay(account.OwnerGuid, account.Epoch, character.Id, emb, nextAssets.Revision, nextAssets.AccountRevision);
                    return ValueTask.FromResult(new CommandEffect("AvatarEmblem",
                        new LocalEmblemOutcome(LocalEmblemStatus.Used, nextAcc, nextAssets, Replay: replay, Remaining: [new LocalEmblemRemaining(emb.Rows[0].Slot, 1u)])));
                }

                case LocalEquipmentEmblemCommand eqEmb:
                {
                    var nextItems = DecrementSlot(assets.Items, 0, eqEmb.Rows[0].Slot);
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems }, character);
                    var replay = new LocalEquipmentEmblemReplay(account.OwnerGuid, account.Epoch, character.Id, eqEmb, nextAssets.Revision, nextAssets.AccountRevision);
                    return ValueTask.FromResult(new CommandEffect("EquipEmblem",
                        new LocalEquipmentEmblemOutcome(LocalEmblemStatus.Used, nextAcc, nextAssets, Replay: replay, Remaining: [new LocalEmblemRemaining(eqEmb.Rows[0].Slot, 1u)])));
                }

                case LocalEquipmentSocketCommand sock:
                {
                    var nextItems = DecrementSlot(assets.Items, 0, sock.MaterialSlot);
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems }, character);
                    var replay = new LocalEquipmentSocketReplay(account.OwnerGuid, account.Epoch, character.Id, sock, nextAssets.Revision, nextAssets.AccountRevision);
                    return ValueTask.FromResult(new CommandEffect("EquipSocket",
                        new LocalEquipmentSocketOutcome(LocalEmblemStatus.Used, nextAcc, nextAssets, Replay: replay)));
                }

                case LocalTeleportCommand tp:
                {
                    var moved = character with { Town = checked((ushort)tp.Town), Area = tp.Area, X = tp.X, Y = tp.Y };
                    var (nextAcc, nextAssets) = Advance(account, assets, moved);
                    return ValueTask.FromResult(new CommandEffect("Teleport",
                        new LocalTeleportOutcome(LocalTeleportStatus.Used, nextAcc, nextAssets)));
                }

                case LocalPetEvolutionCommand evo:
                {
                    var nextItems = DecrementSlot(assets.Items, 0, evo.SourceSlot);
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems }, character);
                    var replay = new LocalPetEvolutionReplay(account.OwnerGuid, account.Epoch, character.Id, evo, nextAssets.Revision, nextAssets.AccountRevision, (byte)evo.Argument0, (ushort)evo.Argument1);
                    return ValueTask.FromResult(new CommandEffect("PetEvolution",
                        new LocalPetEvolutionOutcome(LocalPetEvolutionStatus.Used, nextAcc, nextAssets, Replay: replay, TargetLocation: (byte)evo.Argument0, TargetSlot: (ushort)evo.Argument1)));
                }

                case LocalMidsummer2021Command:
                {
                    var nextItems = DecrementSlot(assets.Items, LocalItemRules.CommonInventoryLocation, 0);
                    var nextState = new LocalMidsummer2021State(ClaimedMask: assets.Summer2021.ClaimedMask | (1u << 3), Chance: 1, CompleteClaimed: false);
                    var (nextAcc, nextAssets) = Advance(account with { Summer2021 = nextState }, assets with { Items = nextItems, Summer2021 = nextState }, character);
                    return ValueTask.FromResult(new CommandEffect("FestivalLottery",
                        new LocalMidsummer2021Outcome(LocalMidsummer2021Status.Drawn, nextAcc, nextAssets, ResultIndex: 3, Apply: true)));
                }

                case LocalAncientHeroLuckyBoxOpenCommand lucky:
                {
                    var nextItems = DecrementSlot(assets.Items, 0, lucky.SourceSlot);
                    var reward = Harness.MakeStackable(slot: 76, templateId: 490709560u, count: 2u);
                    nextItems = nextItems.RemoveAll(r => r.Location == 0 && r.Slot == 76).Add(reward);
                    var (nextAcc, nextAssets) = Advance(account, assets with { Items = nextItems, TreasureGauge = assets.TreasureGauge + 10 }, character);
                    var results = ImmutableArray.Create(new LocalAncientHeroLuckyBoxResult(1, 1, 490709560u, 2u, 0u, 0u));
                    return ValueTask.FromResult(new CommandEffect("LocalAncientHeroLuckyBox",
                        new LocalAncientHeroLuckyBoxOutcome(LocalAncientHeroLuckyBoxStatus.Opened, nextAcc, nextAssets, results)));
                }

                default:
                    throw new InvalidOperationException("Unexpected command in M7 test executor: " + command.GetType().Name);
            }
        }

        private static ImmutableArray<LocalItemAsset> DecrementSlot(ImmutableArray<LocalItemAsset> items, byte location, ushort slot)
        {
            var list = items.ToList();
            int idx = list.FindIndex(r => r.Location == location && r.Slot == slot);
            if (idx >= 0)
            {
                if (list[idx].Count <= 1) list.RemoveAt(idx);
                else list[idx] = list[idx] with { Count = list[idx].Count - 1 };
            }
            return list.ToImmutableArray();
        }

        private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) Advance(
            LocalAccountSnapshot account,
            LocalAssetsSnapshot assets,
            LocalCharacter updated)
        {
            long nextRev = updated.Revision + 1;
            var committed = updated with { Revision = nextRev };
            var nextAccount = account with
            {
                Characters = [committed],
                Selected = committed
            };
            var nextAssets = assets with { Revision = nextRev };
            return (nextAccount, nextAssets);
        }
    }
}
