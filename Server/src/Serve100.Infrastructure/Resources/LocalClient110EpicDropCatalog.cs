using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 110CN 地下城 105 级史诗装备掉落目录（方案 B：轻度养老约 1.5× 原版体感）。
/// 110 版本中 105/110 史诗装备不再使用传统 [creation rate]，而是由地下城
/// [difficulty dropitem group list] 及图鉴来源（etc/itemdictionary/customroutingway.etc）驱动。
/// 启动阶段从真实 110CN PVF 只读提取并缓存合法模板，Roll 阶段纯内存确定性抽取。
/// </summary>
public sealed class LocalClient110EpicDropCatalog
{
    public const string Policy = "Client110EpicDrops/v10;pvf-105-fixed-and-custom-epics;customroutingway-dungeon-pools;balanced-1.5x;explicit-advanced-boss;clean-pool;no-mistgear-vouchers;dark-eye-battery-x10;seon-dim-mist;storm-castle-pvf-aligned;storm-wrath-pvf-aligned;arbitrator-pvf-groups-20300-20301-3-4-synced-hell-grade;advanced-pvf-group3-group4-bonus;normal-110-seon-pvf-materials;story-boss-5-10pct-only";
    public const decimal RateMultiplier = 1.5m;
    public const uint DarkEyeBatteryTemplateId = 10333178u;          // 黑暗之眼储能器
    public const uint EfficientDarkEyeBatteryTemplateId = 10333179u; // 高效黑暗之眼储能器（账号绑定）
    public const uint DarkEyeBatteryMultiplier = 10u;                // 110 原版数量 ×10
    public const uint DimMistTemplateId = 10344910u;                 // 稀薄迷雾（无法交易）
    public const uint RefinedMistTemplateId = 10344911u;             // 精制迷雾（账号绑定）
    public const uint MistCoreTemplateId = 10345004u;                // 雾核
    public const uint CondensedMistCoreTemplateId = 10345005u;       // 浓缩雾核（账号绑定）
    public const uint FlawlessMistCoreTemplateId = 10345006u;        // 无瑕的雾核（可交易）
    public const uint DimensionalStormFragmentTemplateId = 10343719u;// 次元风暴碎片（可交易）
    public const uint BerylTemplateId = 10327281u;                   // 炉岩核（无法交易）
    public const uint HarmoniousCrystalTemplateId = 10327282u;       // 协调结晶体（无法交易）
    public const uint GoldenBerylTemplateId = 10327283u;             // 金绿柱石（账号绑定）
    public const uint UntradableGoldenBerylTemplateId = 10334795u;   // [无法交易]金绿柱石
    public const uint CondensedBerylTemplateId = 10327284u;          // 浓缩炉岩核（账号绑定）
    public const uint ShiningHarmoniousCrystalTemplateId = 10327285u;// 闪耀的协调结晶体（账号绑定）
    public const uint WarpedDimensionCubeTemplateId = 10336286u;     // 扭曲的次元晶体（GROUP 20301）
    public const uint MutatedDimensionCubeTemplateId = 10342932u;    // 变异的次元晶体（GROUP 20301）
    public const uint ClearMistCrystal1LockTemplateId = 10342929u;   // 清澈的迷雾晶体 (1锁定)（GROUP 20301）
    public const uint MistCoreBox400TemplateId = 10345053u;          // 雾核礼盒 (400个)（GROUP 20301）
    public const uint WhiteSeaLegendCardBookTemplateId = 10345055u;  // 白海传说卡片册（GROUP 20301）
    public const uint MistGearTicketStartId = 490033220u;            // 55 张真实 PVF 小百变兑换券起止 ID
    public const uint MistGearTicketEndId = 490033274u;
    public const uint MistGearPartTemplateId = 10344903u;            // 星辰百变部件（分解小百变返还）

    private const int StormCastleRareArtifactGroupId = 10047;
    private const int StormCastleUniqueArtifactGroupId = 10045;
    private const int StormWrathGrowthEpicGroupId = 5003;
    private const int ArbitratorEpicGroupId = 20300;
    private const int ArbitratorLegendGroupId = 4;
    private const int ArbitratorUniqueGroupId = 3;
    private const uint StormCastleTrashFragmentPer10000 = 2000;
    private const uint StormCastleAdventureRareArtifactPer10000 = 2500;
    private const uint StormCastleAdventureUniqueArtifactPer10000 = 800;

    // 均衡仲裁者 (100003305) 方案 A（轻度养老 1.5× 体感，严格对齐 PVF GROUP 20300/20301/4/3）：
    private const uint ArbitratorCustomEpicSharePer10000 = 8500;
    private const uint ArbitratorMistCorePer10000 = 5000;
    private const uint ArbitratorCondensedMistCorePer10000 = 2500;
    private const uint ArbitratorGoldenBerylPer10000 = 4000;
    private const uint ArbitratorWarpedCubeNormalPer10000 = 1200;
    private const uint ArbitratorWarpedCubePityPer10000 = 3500;
    private const uint ArbitratorMutatedCubeNormalPer10000 = 400;
    private const uint ArbitratorMutatedCubePityPer10000 = 1200;
    private const uint ArbitratorClearCrystalNormalPer10000 = 300;
    private const uint ArbitratorClearCrystalPityPer10000 = 1000;
    private const uint ArbitratorMistCoreBox400Per10000 = 150;
    private const uint ArbitratorWhiteSeaCardBookPer10000 = 150;
    private const uint ArbitratorLegendPer10000 = 400;
    private const uint ArbitratorUniquePer10000 = 300;
    private const uint ArbitratorMistTicketNormalPer10000 = 300;
    private const uint ArbitratorMistTicketPityPer10000 = 1500;

    private const uint ProbabilityDenominator = 10_000;

    // 方案 B（轻度养老约 1.5× 原版体感，万分比，按 difficulty 0..4：普通/冒险/勇士/王者/噩梦或英豪）：
    // - 110 白图 / 风暴幽城：英豪领主 45%、绿名 8%、小怪 0.5%，整图期望 ~0.8~1.0 件/把
    private static readonly uint[] BossEpicPer10000 = [1500, 2200, 3000, 3800, 4500];
    private static readonly uint[] EliteEpicPer10000 = [250, 350, 500, 650, 800];
    private static readonly uint[] NormalEpicPer10000 = [15, 20, 30, 40, 50];
    // - 110 级剧情本（[story mode] / 任务绑定）：仅领主保留 5%~10% 惊喜掉率，关闭小怪与精英史诗掉落
    private static readonly uint[] StoryScenarioBossEpicPer10000 = [500, 650, 800, 1000, 1000];
    // - 均衡仲裁者（100003305 深渊柱子）：由 LocalArbitratorGaugeRules.PlanPillarOutcome 统一驱动（75% 出史诗、10% 双黄，与 N1774 光效一致）
    // - 风暴逆鳞（普通）：领主 75% 出 1 件（加沿途绿名/小怪整图期望 ~0.9 件/把）
    private const uint StormWrathBossPer10000 = 7500;
    // - 周常高级地下城（机械七战神/毁坏的寂静城/贵族机要含暮色/白云溪谷/索利达里斯）：领主保底 1 件 + 35% 第 2 件
    private const uint WeeklyAdvancedBossPer10000 = 13500;
    // - 贵族机要：暮色 (100003315) 中路 4 名领主（博尔特MX-3 / 破坏之国王 / 狂人锐珂 / 路巴特·多斯塔）分难度 105 史诗爆率（万分比）
    private static readonly uint[] NoblesseSemiLordEpicPer10000 = [3500, 4500, 5500, 5500, 5500];
    // - 周常高级地下城（按 PVF [difficulty dropitem group list] 是否含 GROUP 3 / GROUP 4）副产爆率（万分比，按难度 0/1/2+）：
    //   GROUP 3 = 深邃深渊之鳞 100 级神器换装；GROUP 4 = 领域之主 105 级自定义传说。
    private static readonly uint[] AdvancedBossGroup3UniquePer10000 = [800, 1200, 1800];
    private static readonly uint[] AdvancedBossGroup4LegendPer10000 = [1000, 1500, 2000];
    private static readonly uint[] NoblesseSemiLordGroup3UniquePer10000 = [0, 400, 600];
    private static readonly uint[] NoblesseSemiLordGroup4LegendPer10000 = [0, 500, 800];
    // 命中史诗时，自定义史诗占比（万分比，随难度 0..4 递增）
    private static readonly uint[] CustomEpicSharePer10000 = [1200, 1600, 2000, 2500, 3000];
    private const uint DungeonSpecificSharePer10000 = 6000;

    private static bool IsNoblesseSemiLord(uint dungeonId, uint monsterCode)
        => dungeonId == 100003315u && monsterCode is 109015863u or 109015852u or 109015854u or 109015861u;

    private static bool IsWeeklyAdvancedDungeon(uint dungeonId) => dungeonId is
        400001561u or 400001392u // 机械七战神实验室 1/2 阶段
        or 100002627u            // 毁坏的寂静城
        or 100003315u            // 贵族机要：暮色
        or 400001978u            // 贵族机要（最终 Boss）
        or 100003312u            // 白云溪谷
        or 100003318u;           // 索利达里斯

    private static bool Is110ClassicNormalDungeon(uint dungeonId) => dungeonId is
        100002950u or 100002951u // 白色大地（普通/英豪）
        or 100002952u or 100002953u // 圣殿贝里柯蒂斯
        or 100002676u or 400001567u // 纳瑟乌森林
        or 400001565u or 400001566u // 永恒之光研究所
        or 100002962u or 100002963u // 柯涅恩山
        or 100002705u or 100002706u // 昆法特
        or 100002964u or 100002974u // 王之摇篮
        or 100002965u or 100002969u; // 海伯伦的预言所

    private static bool IsSeonNormalDungeon(uint dungeonId) => dungeonId is >= 100003306u and <= 100003311u;

    private static bool IsSeonAdvancedDungeon(uint dungeonId) => dungeonId is 100003312u or 100003318u;

    /// <summary>
    /// 严格依据副本 PVF 的 [difficulty dropitem group list] 判断当前难度是否包含指定掉落组（例如 GROUP 3 深邃深渊之鳞 / GROUP 4 领域之主传说）；
    /// 当合成单元测试未填充 DifficultyDropGroupIds 时，回退至与 110CN PVF 完全一致的难度表。
    /// </summary>
    internal static bool DungeonSupportsPvfDropGroup(LocalDungeonDefinition definition, int difficulty, int groupId)
    {
        if (!definition.DifficultyDropGroupIds.IsDefaultOrEmpty)
        {
            int slot = Math.Clamp(difficulty, 0, definition.DifficultyDropGroupIds.Length - 1);
            return definition.DifficultyDropGroupIds[slot].Contains(groupId);
        }

        if (groupId is not (ArbitratorUniqueGroupId or ArbitratorLegendGroupId))
            return false;

        return definition.Id switch
        {
            // 机械七战神实验室 1/2 阶段、白云溪谷、索利达里斯：普通/冒险/勇士全难度含 GROUP 3 & 4
            400001561u or 400001392u or 100003312u or 100003318u => true,
            // 贵族机要：暮色、贵族机要原版、毁坏的寂静城：仅冒险及以上 (difficulty >= 1) 含 GROUP 3 & 4
            100003315u or 400001978u or 100002627u => difficulty >= 1,
            _ => false
        };
    }

    private static bool IsStoryScenarioDungeon(LocalDungeonDefinition definition)
        => definition.StoryExperience is not null
            || !definition.QuestConnections.IsEmpty
            || definition.Client110RelaxedStory;

    private static readonly string[] CustomEpicPrefixes =
    [
        "蓝灵绿玉",
        "恩特精灵",
        "森林之魔女",
        "深潜迷航",
        "海湾侠踪"
    ];

    private static readonly string[] FusionNamePrefixes =
    [
        "火龙 :", "真龙 :", "黑龙 :", "金龙 :", "天界联合军 :",
        "深渊结集 :", "灵魂拘束 :", "卓越 :", "光辉 :", "罪恶支配 :",
        "冰花 :", "暴怒 :", "猎食 :", "灵通 :", "雷光 :",
        "孤岛 :", "监视 :", "怪异 :", "斗志 :", "无信 :", "烈炎 :", "因果毁灭 :", "幽暗 :",
        "焚烬龙焰 :"
    ];

    private static readonly string[] ExcludedNonDropPrefixes =
    [
        "成长的冒险家",
        "先驱者的",
        "寂灭之信",
        "冰封之御",
        "怒战之意"
    ];

    private static readonly Regex PlaceholderNameRegex = new(
        @"^(?:(?:name|item|equip|weapon|dummy|test)_?\d+|[\x00-\x7F]+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex PlaceholderExplainRegex = new(
        @"\b(?:buff_)?(?:basic|detail)_explain_\d+\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private sealed record CachedPool(
        ImmutableArray<uint> FixedIds,
        ImmutableArray<uint> CustomIds,
        ImmutableDictionary<uint, ImmutableArray<uint>> DungeonIds,
        ImmutableArray<uint> StormCastleRareArtifactIds,
        ImmutableArray<uint> StormCastleUniqueArtifactIds,
        ImmutableArray<uint> ArbitratorCustomEpicIds,
        ImmutableArray<uint> ArbitratorWeaponEpicIds,
        ImmutableArray<uint> ArbitratorLegendIds,
        ImmutableArray<uint> ArbitratorUniqueIds);

    public sealed record ArbitratorDropTemplates(
        LocalItemTemplate? WarpedDimensionCube = null,
        LocalItemTemplate? MutatedDimensionCube = null,
        LocalItemTemplate? ClearMistCrystal1Lock = null,
        LocalItemTemplate? MistCoreBox400 = null,
        LocalItemTemplate? WhiteSeaLegendCardBook = null,
        ImmutableArray<LocalItemTemplate> CustomEpics = default,
        ImmutableArray<LocalItemTemplate> WeaponEpics = default,
        ImmutableArray<LocalItemTemplate> Legends = default,
        ImmutableArray<LocalItemTemplate> Uniques = default);

    public sealed record StormDropTemplates(
        LocalItemTemplate? DimensionalStormFragment = null,
        LocalItemTemplate? Beryl = null,
        LocalItemTemplate? HarmoniousCrystal = null,
        LocalItemTemplate? GoldenBeryl = null,
        LocalItemTemplate? UntradableGoldenBeryl = null,
        LocalItemTemplate? CondensedBeryl = null,
        LocalItemTemplate? ShiningHarmoniousCrystal = null,
        LocalItemTemplate? CondensedMistCore = null,
        LocalItemTemplate? FlawlessMistCore = null,
        ImmutableArray<LocalSpecialTemplate> StormCastleRareArtifacts = default,
        ImmutableArray<LocalSpecialTemplate> StormCastleUniqueArtifacts = default);

    private readonly ImmutableArray<LocalItemTemplate> _fixedEpics;
    private readonly ImmutableArray<LocalItemTemplate> _customEpics;
    private readonly ImmutableDictionary<uint, ImmutableArray<LocalItemTemplate>> _dungeonEpics;
    private readonly LocalItemTemplate? _darkEyeBattery;
    private readonly LocalItemTemplate? _efficientDarkEyeBattery;
    private readonly LocalItemTemplate? _dimMist;
    private readonly LocalItemTemplate? _refinedMist;
    private readonly LocalItemTemplate? _mistCore;
    private readonly ImmutableArray<LocalItemTemplate> _mistGearTickets;
    private readonly StormDropTemplates _storm;
    private readonly ArbitratorDropTemplates _arbitrator;

    public string Hash { get; }
    public int FixedEpicCount => _fixedEpics.Length;
    public int CustomEpicCount => _customEpics.Length;
    public int DungeonPoolCount => _dungeonEpics.Count;
    public int MistGearTicketCount => _mistGearTickets.Length;
    public int StormCastleRareArtifactCount => _storm.StormCastleRareArtifacts.IsDefault ? 0 : _storm.StormCastleRareArtifacts.Length;
    public int StormCastleUniqueArtifactCount => _storm.StormCastleUniqueArtifacts.IsDefault ? 0 : _storm.StormCastleUniqueArtifacts.Length;
    public int ArbitratorCustomEpicCount => _arbitrator.CustomEpics.IsDefault ? 0 : _arbitrator.CustomEpics.Length;
    public int ArbitratorWeaponEpicCount => _arbitrator.WeaponEpics.IsDefault ? 0 : _arbitrator.WeaponEpics.Length;
    public int ArbitratorLegendCount => _arbitrator.Legends.IsDefault ? 0 : _arbitrator.Legends.Length;
    public int ArbitratorUniqueCount => _arbitrator.Uniques.IsDefault ? 0 : _arbitrator.Uniques.Length;
    public bool HasDimMistTemplate => _dimMist is not null;
    public bool HasRefinedMistTemplate => _refinedMist is not null;
    public bool HasMistCoreTemplate => _mistCore is not null;

    private LocalClient110EpicDropCatalog(
        string hash,
        ImmutableArray<LocalItemTemplate> fixedEpics,
        ImmutableArray<LocalItemTemplate> customEpics,
        ImmutableDictionary<uint, ImmutableArray<LocalItemTemplate>> dungeonEpics,
        LocalItemTemplate? darkEyeBattery,
        LocalItemTemplate? efficientDarkEyeBattery,
        LocalItemTemplate? dimMist,
        LocalItemTemplate? refinedMist,
        LocalItemTemplate? mistCore,
        ImmutableArray<LocalItemTemplate> mistGearTickets,
        StormDropTemplates storm,
        ArbitratorDropTemplates arbitrator)
    {
        Hash = hash;
        _fixedEpics = fixedEpics;
        _customEpics = customEpics;
        _dungeonEpics = dungeonEpics;
        _darkEyeBattery = darkEyeBattery;
        _efficientDarkEyeBattery = efficientDarkEyeBattery;
        _dimMist = dimMist;
        _refinedMist = refinedMist;
        _mistCore = mistCore;
        _mistGearTickets = mistGearTickets;
        _storm = storm;
        _arbitrator = arbitrator;
    }

    public static LocalClient110EpicDropCatalog Prepare(PvfResourceProvider resources, LocalPvfItemTemplates items,
        CancellationToken cancellationToken = default)
    {
        var cached = resources.Cached("client110-epic-drop-pool", "v5", () => ScanPvfPool(resources, cancellationToken));
        var mistTicketIds = Enumerable.Range(0, (int)(MistGearTicketEndId - MistGearTicketStartId + 1))
            .Select(offset => MistGearTicketStartId + (uint)offset);
        uint[] stormMaterialIds =
        [
            DimensionalStormFragmentTemplateId,
            BerylTemplateId,
            HarmoniousCrystalTemplateId,
            GoldenBerylTemplateId,
            UntradableGoldenBerylTemplateId,
            CondensedBerylTemplateId,
            ShiningHarmoniousCrystalTemplateId,
            CondensedMistCoreTemplateId,
            FlawlessMistCoreTemplateId
        ];
        uint[] arbitratorMaterialIds =
        [
            WarpedDimensionCubeTemplateId,
            MutatedDimensionCubeTemplateId,
            ClearMistCrystal1LockTemplateId,
            MistCoreBox400TemplateId,
            WhiteSeaLegendCardBookTemplateId
        ];
        var needed = cached.FixedIds.Concat(cached.CustomIds)
            .Concat(cached.DungeonIds.Values.SelectMany(ids => ids))
            .Concat(cached.ArbitratorCustomEpicIds)
            .Concat(cached.ArbitratorWeaponEpicIds)
            .Concat(cached.ArbitratorLegendIds)
            .Concat(cached.ArbitratorUniqueIds)
            .Append(DarkEyeBatteryTemplateId)
            .Append(EfficientDarkEyeBatteryTemplateId)
            .Append(DimMistTemplateId)
            .Append(RefinedMistTemplateId)
            .Append(MistCoreTemplateId)
            .Append(MistGearPartTemplateId)
            .Concat(stormMaterialIds)
            .Concat(arbitratorMaterialIds)
            .Concat(mistTicketIds)
            .Distinct()
            .Order()
            .ToArray();
        if (needed.Length > 0)
            items.Prepare(needed);

        var fixedTemplates = ResolveValidTemplates(cached.FixedIds, items);
        var customTemplates = ResolveValidTemplates(cached.CustomIds, items);
        var dungeonTemplates = ImmutableDictionary.CreateBuilder<uint, ImmutableArray<LocalItemTemplate>>();
        foreach (var pair in cached.DungeonIds.OrderBy(p => p.Key))
        {
            var resolved = ResolveValidTemplates(pair.Value, items);
            if (!resolved.IsEmpty)
                dungeonTemplates[pair.Key] = resolved;
        }
        var darkEye = ResolveSupportedMaterial(items.Get(DarkEyeBatteryTemplateId));
        var efficientDarkEye = ResolveSupportedMaterial(items.Get(EfficientDarkEyeBatteryTemplateId));
        var dimMist = ResolveSupportedMaterial(items.Get(DimMistTemplateId));
        var refinedMist = ResolveSupportedMaterial(items.Get(RefinedMistTemplateId));
        var mistCore = ResolveSupportedMaterial(items.Get(MistCoreTemplateId));
        var mistTickets = mistTicketIds
            .Select(items.Get)
            .Where(t => t is { Kind: LocalItemKind.Stackable } && LocalItemRules.ValidTemplate(t))
            .Select(t => t!)
            .ToImmutableArray();
        var rareArtifacts = LoadPetArtifactTemplates(resources, cached.StormCastleRareArtifactIds);
        var uniqueArtifacts = LoadPetArtifactTemplates(resources, cached.StormCastleUniqueArtifactIds);
        var storm = new StormDropTemplates(
            DimensionalStormFragment: ResolveSupportedMaterial(items.Get(DimensionalStormFragmentTemplateId)),
            Beryl: ResolveSupportedMaterial(items.Get(BerylTemplateId)),
            HarmoniousCrystal: ResolveSupportedMaterial(items.Get(HarmoniousCrystalTemplateId)),
            GoldenBeryl: ResolveSupportedMaterial(items.Get(GoldenBerylTemplateId)),
            UntradableGoldenBeryl: ResolveSupportedMaterial(items.Get(UntradableGoldenBerylTemplateId)),
            CondensedBeryl: ResolveSupportedMaterial(items.Get(CondensedBerylTemplateId)),
            ShiningHarmoniousCrystal: ResolveSupportedMaterial(items.Get(ShiningHarmoniousCrystalTemplateId)),
            CondensedMistCore: ResolveSupportedMaterial(items.Get(CondensedMistCoreTemplateId)),
            FlawlessMistCore: ResolveSupportedMaterial(items.Get(FlawlessMistCoreTemplateId)),
            StormCastleRareArtifacts: rareArtifacts,
            StormCastleUniqueArtifacts: uniqueArtifacts);
        var arbitrator = new ArbitratorDropTemplates(
            WarpedDimensionCube: ResolveSupportedMaterial(items.Get(WarpedDimensionCubeTemplateId)),
            MutatedDimensionCube: ResolveSupportedMaterial(items.Get(MutatedDimensionCubeTemplateId)),
            ClearMistCrystal1Lock: ResolveSupportedMaterial(items.Get(ClearMistCrystal1LockTemplateId)),
            MistCoreBox400: ResolveSupportedMaterial(items.Get(MistCoreBox400TemplateId)),
            WhiteSeaLegendCardBook: ResolveSupportedMaterial(items.Get(WhiteSeaLegendCardBookTemplateId)),
            CustomEpics: ResolveValidTemplates(cached.ArbitratorCustomEpicIds, items),
            WeaponEpics: ResolveValidTemplates(cached.ArbitratorWeaponEpicIds, items),
            Legends: ResolveValidArbitratorBonusEquipment(cached.ArbitratorLegendIds, items),
            Uniques: ResolveValidArbitratorBonusEquipment(cached.ArbitratorUniqueIds, items));
        return Create(fixedTemplates, customTemplates, dungeonTemplates.ToImmutable(),
            darkEye, efficientDarkEye, dimMist, refinedMist, mistCore, mistTickets, storm, arbitrator);
    }

    public static LocalClient110EpicDropCatalog Parse(
        IEnumerable<LocalItemTemplate> fixedEpics,
        IEnumerable<LocalItemTemplate> customEpics,
        IReadOnlyDictionary<uint, ImmutableArray<LocalItemTemplate>>? dungeonEpics = null,
        LocalItemTemplate? darkEyeBattery = null,
        LocalItemTemplate? efficientDarkEyeBattery = null,
        IEnumerable<LocalItemTemplate>? mistGearTickets = null,
        LocalItemTemplate? dimMist = null,
        LocalItemTemplate? refinedMist = null,
        LocalItemTemplate? mistCore = null,
        StormDropTemplates? storm = null,
        ArbitratorDropTemplates? arbitrator = null)
    {
        var fixedArr = fixedEpics.Where(IsSupportedEpic).DistinctBy(t => t.TemplateId).OrderBy(t => t.TemplateId).ToImmutableArray();
        var customArr = customEpics.Where(IsSupportedEpic).DistinctBy(t => t.TemplateId).OrderBy(t => t.TemplateId).ToImmutableArray();
        var dungeonMap = ImmutableDictionary.CreateBuilder<uint, ImmutableArray<LocalItemTemplate>>();
        if (dungeonEpics is not null)
        {
            foreach (var pair in dungeonEpics.OrderBy(p => p.Key))
            {
                var rows = pair.Value.Where(IsSupportedEpic).DistinctBy(t => t.TemplateId).OrderBy(t => t.TemplateId).ToImmutableArray();
                if (!rows.IsEmpty)
                    dungeonMap[pair.Key] = rows;
            }
        }
        var mistArr = mistGearTickets is null
            ? ImmutableArray<LocalItemTemplate>.Empty
            : mistGearTickets.Where(t => t is { Kind: LocalItemKind.Stackable } && LocalItemRules.ValidTemplate(t))
                .DistinctBy(t => t.TemplateId).OrderBy(t => t.TemplateId).ToImmutableArray();
        var normalizedStorm = storm is null
            ? new StormDropTemplates(StormCastleRareArtifacts: [], StormCastleUniqueArtifacts: [])
            : new StormDropTemplates(
                DimensionalStormFragment: ResolveSupportedMaterial(storm.DimensionalStormFragment),
                Beryl: ResolveSupportedMaterial(storm.Beryl),
                HarmoniousCrystal: ResolveSupportedMaterial(storm.HarmoniousCrystal),
                GoldenBeryl: ResolveSupportedMaterial(storm.GoldenBeryl),
                UntradableGoldenBeryl: ResolveSupportedMaterial(storm.UntradableGoldenBeryl),
                CondensedBeryl: ResolveSupportedMaterial(storm.CondensedBeryl),
                ShiningHarmoniousCrystal: ResolveSupportedMaterial(storm.ShiningHarmoniousCrystal),
                CondensedMistCore: ResolveSupportedMaterial(storm.CondensedMistCore),
                FlawlessMistCore: ResolveSupportedMaterial(storm.FlawlessMistCore),
                StormCastleRareArtifacts: NormalizePetArtifacts(storm.StormCastleRareArtifacts),
                StormCastleUniqueArtifacts: NormalizePetArtifacts(storm.StormCastleUniqueArtifacts));
        var normalizedArbitrator = arbitrator is null
            ? new ArbitratorDropTemplates(CustomEpics: [], WeaponEpics: [], Legends: [], Uniques: [])
            : new ArbitratorDropTemplates(
                WarpedDimensionCube: ResolveSupportedMaterial(arbitrator.WarpedDimensionCube),
                MutatedDimensionCube: ResolveSupportedMaterial(arbitrator.MutatedDimensionCube),
                ClearMistCrystal1Lock: ResolveSupportedMaterial(arbitrator.ClearMistCrystal1Lock),
                MistCoreBox400: ResolveSupportedMaterial(arbitrator.MistCoreBox400),
                WhiteSeaLegendCardBook: ResolveSupportedMaterial(arbitrator.WhiteSeaLegendCardBook),
                CustomEpics: NormalizeEquipmentTemplates(arbitrator.CustomEpics, IsSupportedEpic),
                WeaponEpics: NormalizeEquipmentTemplates(arbitrator.WeaponEpics, IsSupportedEpic),
                Legends: NormalizeEquipmentTemplates(arbitrator.Legends, IsSupportedArbitratorBonusEquipment),
                Uniques: NormalizeEquipmentTemplates(arbitrator.Uniques, IsSupportedArbitratorBonusEquipment));
        return Create(fixedArr, customArr, dungeonMap.ToImmutable(),
            ResolveSupportedMaterial(darkEyeBattery),
            ResolveSupportedMaterial(efficientDarkEyeBattery),
            ResolveSupportedMaterial(dimMist),
            ResolveSupportedMaterial(refinedMist),
            ResolveSupportedMaterial(mistCore),
            mistArr,
            normalizedStorm,
            normalizedArbitrator);
    }

    public ImmutableArray<LocalDungeonDropReward> Roll(
        LocalDungeonState run,
        ushort actor,
        LocalDungeonMonster monster,
        bool isNamed,
        LocalDungeonEquipmentGenerationParameters? generation = null,
        bool arbitratorBalancePity = false)
    {
        if (run.RunId == Guid.Empty
            || run.Definition is not { DisableDrops: false } definition
            || !EligibleDungeon(definition)
            || !monster.BlocksRoom
            || monster.Dummy
            || monster.AiScriptIndex is not null
            || monster.HellPhase != 0 && !LocalDungeonCombatRules.IsArbitratorDropDummy(definition, monster) && !LocalMistHellpartyRules.IsMistAnomalyDropDummy(definition, monster))
        {
            return [];
        }

        // 风暴幽城（400002192 普通 / 400002193 冒险）严格按 PVF [difficulty dropitem group list] 产出：
        // 不掉落 105 史诗，只产出对应难度的专属材料与冒险级稀有/神器宠物装备。
        if (LocalDungeonCatalog.IsStormCastleDungeon(definition.Id))
            return RollStormCastle(run, actor, monster, definition);

        bool isArbitratorPillar = LocalDungeonCombatRules.IsArbitratorDropDummy(definition, monster)
            || LocalMistHellpartyRules.IsMistAnomalyDropDummy(definition, monster);
        if (isArbitratorPillar)
            return RollArbitratorPillar(run, actor, monster, generation, arbitratorBalancePity);

        if (_fixedEpics.IsEmpty && _customEpics.IsEmpty)
            return [];

        int difficulty = Math.Clamp((int)definition.Difficulty, 0, 4);
        bool isBoss = monster.Type == 3;
        bool isElite = !isBoss && (monster.Type is 1 or 2 || isNamed);
        bool isAdvancedBoss = isBoss && IsWeeklyAdvancedDungeon(definition.Id);
        bool isNoblesseSemiLord = !isBoss && IsNoblesseSemiLord(definition.Id, monster.Code);
        if (Client110AdvancedClearCards.IsBossOnlyDropDungeon(definition.Id) && !isBoss && !isNoblesseSemiLord)
            return [];
        bool isStormWrathBoss = isBoss && LocalDungeonCatalog.IsStormWrathDungeon(definition.Id);
        bool isStoryScenario = IsStoryScenarioDungeon(definition);

        var random = new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, Hash);
        uint effectiveChance = isAdvancedBoss
            ? WeeklyAdvancedBossPer10000
            : isNoblesseSemiLord
                ? NoblesseSemiLordEpicPer10000[difficulty]
                : isStormWrathBoss
                    ? StormWrathBossPer10000
                    : isStoryScenario
                        ? (isBoss ? StoryScenarioBossEpicPer10000[difficulty] : 0u)
                        : isBoss
                            ? BossEpicPer10000[difficulty]
                            : isElite
                                ? EliteEpicPer10000[difficulty]
                                : NormalEpicPer10000[difficulty];

        int guaranteed = (int)(effectiveChance / ProbabilityDenominator);
        uint remainder = effectiveChance % ProbabilityDenominator;
        int dropCount = guaranteed + (remainder > 0 && random.Next(ProbabilityDenominator) < remainder ? 1 : 0);
        dropCount = Math.Clamp(dropCount, 0, 4);

        var rewards = ImmutableArray.CreateBuilder<LocalDungeonDropReward>(dropCount + 4);
        LocalDungeonDropCatalog.StableDraw? initialDurability = null;
        LocalDungeonDropCatalog.StableDraw? qualityRandom = null;
        void EnsureEquipmentGenerators()
        {
            if (initialDurability is null && generation is { DamagedEquipmentRatio: < 100 })
                initialDurability = new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, generation.BindInitialDurability(Hash));
            if (qualityRandom is null && generation is not null)
                qualityRandom = new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, generation.Hash);
        }

        if (dropCount > 0)
        {
            EnsureEquipmentGenerators();

            bool hasDungeonPool = _dungeonEpics.TryGetValue(definition.Id, out var dungeonPool) && !dungeonPool.IsEmpty;
            for (int i = 0; i < dropCount; i++)
            {
                var template = PickTemplate(random, difficulty, hasDungeonPool ? dungeonPool : []);
                if (template is null)
                    continue;
                rewards.Add(CreateEquipmentDrop(template, generation, initialDurability, qualityRandom, random));
            }
        }

        // 周常高级地下城领主与暮色中路 4 领主：严格按 PVF [difficulty dropitem group list] 产出
        // GROUP 4（领域之主 105 自定义传说）与 GROUP 3（深邃深渊之鳞 100 神器换装）。
        if (isAdvancedBoss || isNoblesseSemiLord)
        {
            int advTier = Math.Clamp(difficulty, 0, 2);
            uint legendChance = isAdvancedBoss
                ? AdvancedBossGroup4LegendPer10000[advTier]
                : NoblesseSemiLordGroup4LegendPer10000[advTier];
            if (legendChance > 0
                && !_arbitrator.Legends.IsEmpty
                && DungeonSupportsPvfDropGroup(definition, difficulty, ArbitratorLegendGroupId)
                && random.Next(ProbabilityDenominator) < legendChance)
            {
                EnsureEquipmentGenerators();
                var legend = _arbitrator.Legends[checked((int)random.Next((ulong)_arbitrator.Legends.Length))];
                rewards.Add(CreateEquipmentDrop(legend, generation, initialDurability, qualityRandom, random));
            }

            uint uniqueChance = isAdvancedBoss
                ? AdvancedBossGroup3UniquePer10000[advTier]
                : NoblesseSemiLordGroup3UniquePer10000[advTier];
            if (uniqueChance > 0
                && !_arbitrator.Uniques.IsEmpty
                && DungeonSupportsPvfDropGroup(definition, difficulty, ArbitratorUniqueGroupId)
                && random.Next(ProbabilityDenominator) < uniqueChance)
            {
                EnsureEquipmentGenerators();
                var unique = _arbitrator.Uniques[checked((int)random.Next((ulong)_arbitrator.Uniques.Length))];
                rewards.Add(CreateEquipmentDrop(unique, generation, initialDurability, qualityRandom, random));
            }
        }

        if (isBoss)
        {
            AppendDarkEyeBatteryDrops(rewards, definition, difficulty, isAdvancedBoss, random);
            if (LocalDungeonCatalog.IsStormWrathDungeon(definition.Id))
                AppendStormWrathMaterialDrops(rewards, definition, random);
            else if (!isStoryScenario)
                AppendNormalDungeonMaterialDrops(rewards, definition, difficulty, random);
        }

        if (isBoss || isElite)
            AppendSeonMistDrops(rewards, definition, difficulty, isBoss, isElite, false, random);

        // 神界高级本/军团小百变（55 张星辰百变装备兑换券 490033220..490033274）自然掉落：
        // - 白云溪谷(100003312) / 索利达里斯(100003318) / 幽暗岛(100003380..100003434) 领主：5%
        if (!_mistGearTickets.IsEmpty
            && isBoss
            && definition.Id is 100003312u or 100003318u or (>= 100003380u and <= 100003434u)
            && random.Next(ProbabilityDenominator) < 500u)
        {
            var ticket = _mistGearTickets[checked((int)random.Next((ulong)_mistGearTickets.Length))];
            rewards.Add(new LocalDungeonDropReward(0, ticket) { StackCount = 1, PvfDungeonReward = true });
        }

        return rewards.Count == 0 ? [] : rewards.ToImmutable();
    }

    /// <summary>
    /// 均衡仲裁者（100003305）天平柱子专属掉落（方案 A 轻度养老 1.5× 体感，严格对齐 PVF GROUP 20300 / 20301 / 4 / 3 与 N1774 光效）：
    /// - 史诗（GROUP 20300）：85% 5大系列自定义史诗 + 15% 105制式/CP武器，不混入旧105固定防具/首饰；
    ///   光效 R(0)=无基础史诗(25%)、SR(3)=必1史诗(60%)、SSR(6)=双黄含自定义(10%)或单自定义+高价值大奖(5%)或天平蓄满(100%)；
    /// - 材料/晶体/礼盒（GROUP 20301）：必掉稀薄迷雾(6..9)；概率出雾核(6..12)、浓缩雾核(4..8)、金绿柱石(5..10)、
    ///   扭曲/变异次元晶体、清澈的迷雾晶体(1锁定)、雾核礼盒(400个)、白海传说卡片册；
    /// - 副产装备：GROUP 4 领域之主105自定义传说(4%)、GROUP 3 深邃深渊之鳞100神器换装(3%)、小百变兑换券(普通3%/满天平15%)；
    /// - 天平蓄满(>=100)：额外必掉 1 件自定义史诗（末尾追加），且词条等级升格至 70~75 级。
    /// </summary>
    private ImmutableArray<LocalDungeonDropReward> RollArbitratorPillar(
        LocalDungeonState run,
        ushort actor,
        LocalDungeonMonster monster,
        LocalDungeonEquipmentGenerationParameters? generation,
        bool arbitratorBalancePity)
    {
        var customPool = !_arbitrator.CustomEpics.IsEmpty ? _arbitrator.CustomEpics : _customEpics;
        var weaponPool = !_arbitrator.WeaponEpics.IsEmpty
            ? _arbitrator.WeaponEpics
            : _arbitrator.CustomEpics.IsEmpty
                ? _fixedEpics
                : [];
        if (customPool.IsEmpty && weaponPool.IsEmpty && _dimMist is null)
            return [];

        var random = new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, Hash);
        var initialDurability = generation is { DamagedEquipmentRatio: < 100 }
            ? new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, generation.BindInitialDurability(Hash))
            : null;
        var qualityRandom = generation is not null
            ? new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, generation.Hash)
            : null;

        var plan = LocalArbitratorGaugeRules.PlanPillarOutcome(run.Seed, arbitratorBalancePity);
        var rewards = ImmutableArray.CreateBuilder<LocalDungeonDropReward>(12);

        // 1) 基础史诗（严格遵循 plan.BaseEpicCount：R=0 / SR=1 / SSR=1..2）
        for (int i = 0; i < plan.BaseEpicCount; i++)
        {
            bool forceCustom = i == 0 && (plan.BaseEpicCount >= 2 || plan.GuaranteedSsrBonus);
            bool pickCustom = !customPool.IsEmpty
                && (forceCustom || weaponPool.IsEmpty || random.Next(ProbabilityDenominator) < ArbitratorCustomEpicSharePer10000);
            var pool = pickCustom ? customPool : weaponPool;
            if (pool.IsEmpty)
                continue;
            var template = pool[checked((int)random.Next((ulong)pool.Length))];
            rewards.Add(CreateEquipmentDrop(template, generation, initialDurability, qualityRandom, random));
        }

        // 2) PVF GROUP 20301 常规材料与洗练晶体/礼盒/卡册
        if (_dimMist is not null)
            AddMaterialReward(rewards, _dimMist, RollRange(random, 6u, 9u));
        if (_mistCore is not null && random.Next(ProbabilityDenominator) < ArbitratorMistCorePer10000)
            AddMaterialReward(rewards, _mistCore, RollRange(random, 6u, 12u));
        if (_storm.CondensedMistCore is not null && random.Next(ProbabilityDenominator) < ArbitratorCondensedMistCorePer10000)
            AddMaterialReward(rewards, _storm.CondensedMistCore, RollRange(random, 4u, 8u));
        if (_storm.GoldenBeryl is not null && random.Next(ProbabilityDenominator) < ArbitratorGoldenBerylPer10000)
            AddMaterialReward(rewards, _storm.GoldenBeryl, RollRange(random, 5u, 10u));

        if (_arbitrator.WarpedDimensionCube is not null
            && random.Next(ProbabilityDenominator) < (arbitratorBalancePity ? ArbitratorWarpedCubePityPer10000 : ArbitratorWarpedCubeNormalPer10000))
        {
            AddMaterialReward(rewards, _arbitrator.WarpedDimensionCube, 1u);
        }
        if (_arbitrator.MutatedDimensionCube is not null
            && random.Next(ProbabilityDenominator) < (arbitratorBalancePity ? ArbitratorMutatedCubePityPer10000 : ArbitratorMutatedCubeNormalPer10000))
        {
            AddMaterialReward(rewards, _arbitrator.MutatedDimensionCube, 1u);
        }

        bool rolledHighValueBonus = false;
        if (_arbitrator.ClearMistCrystal1Lock is not null
            && random.Next(ProbabilityDenominator) < (arbitratorBalancePity ? ArbitratorClearCrystalPityPer10000 : ArbitratorClearCrystalNormalPer10000))
        {
            AddMaterialReward(rewards, _arbitrator.ClearMistCrystal1Lock, 1u);
            rolledHighValueBonus = true;
        }
        if (_arbitrator.MistCoreBox400 is not null && random.Next(ProbabilityDenominator) < ArbitratorMistCoreBox400Per10000)
        {
            AddMaterialReward(rewards, _arbitrator.MistCoreBox400, 1u);
            rolledHighValueBonus = true;
        }
        if (_arbitrator.WhiteSeaLegendCardBook is not null && random.Next(ProbabilityDenominator) < ArbitratorWhiteSeaCardBookPer10000)
        {
            AddMaterialReward(rewards, _arbitrator.WhiteSeaLegendCardBook, 1u);
            rolledHighValueBonus = true;
        }

        // 3) PVF GROUP 4（领域之主105自定义传说）与 GROUP 3（深邃深渊之鳞100神器换装）
        if (!_arbitrator.Legends.IsEmpty && random.Next(ProbabilityDenominator) < ArbitratorLegendPer10000)
        {
            var legend = _arbitrator.Legends[checked((int)random.Next((ulong)_arbitrator.Legends.Length))];
            rewards.Add(CreateEquipmentDrop(legend, generation, initialDurability, qualityRandom, random));
        }
        if (!_arbitrator.Uniques.IsEmpty && random.Next(ProbabilityDenominator) < ArbitratorUniquePer10000)
        {
            var unique = _arbitrator.Uniques[checked((int)random.Next((ulong)_arbitrator.Uniques.Length))];
            rewards.Add(CreateEquipmentDrop(unique, generation, initialDurability, qualityRandom, random));
        }

        // 4) 小百变兑换券（55 张 490033220..490033274）：普通 3%，满天平 15%
        if (!_mistGearTickets.IsEmpty
            && random.Next(ProbabilityDenominator) < (arbitratorBalancePity ? ArbitratorMistTicketPityPer10000 : ArbitratorMistTicketNormalPer10000))
        {
            var ticket = _mistGearTickets[checked((int)random.Next((ulong)_mistGearTickets.Length))];
            AddMaterialReward(rewards, ticket, 1u);
            rolledHighValueBonus = true;
        }

        // 5) 普通局 SSR 彩光单黄保底：确保至少命中 1 份高价值大奖（锁1晶体/400雾核礼盒/白海传说卡册/小百变）
        if (plan.GuaranteedSsrBonus && !rolledHighValueBonus)
        {
            var ssrBonusPool = new List<LocalItemTemplate>(4);
            if (_arbitrator.ClearMistCrystal1Lock is not null) ssrBonusPool.Add(_arbitrator.ClearMistCrystal1Lock);
            if (_arbitrator.MistCoreBox400 is not null) ssrBonusPool.Add(_arbitrator.MistCoreBox400);
            if (_arbitrator.WhiteSeaLegendCardBook is not null) ssrBonusPool.Add(_arbitrator.WhiteSeaLegendCardBook);
            if (!_mistGearTickets.IsEmpty)
                ssrBonusPool.Add(_mistGearTickets[checked((int)random.Next((ulong)_mistGearTickets.Length))]);
            if (ssrBonusPool.Count > 0)
                AddMaterialReward(rewards, ssrBonusPool[checked((int)random.Next((ulong)ssrBonusPool.Count))], 1u);
        }

        // 6) 仲裁者的天平蓄满（>=100）保底额外掉落 1 件自定义史诗（放末尾，确保与现有保底断言一致）
        if (arbitratorBalancePity)
        {
            var pityPool = !customPool.IsEmpty ? customPool : weaponPool;
            if (!pityPool.IsEmpty)
            {
                var pityTemplate = pityPool[checked((int)random.Next((ulong)pityPool.Length))];
                rewards.Add(CreateEquipmentDrop(pityTemplate, generation, initialDurability, qualityRandom, random));
            }
        }

        return rewards.Count == 0 ? [] : rewards.ToImmutable();
    }

    private static LocalDungeonDropReward CreateEquipmentDrop(
        LocalItemTemplate template,
        LocalDungeonEquipmentGenerationParameters? generation,
        LocalDungeonDropCatalog.StableDraw? initialDurability,
        LocalDungeonDropCatalog.StableDraw? qualityRandom,
        LocalDungeonDropCatalog.StableDraw random)
    {
        ushort durability = template.MaximumDurability;
        if (initialDurability is not null && durability > 0)
            durability = generation!.RollInitialDurability(durability, initialDurability.Next);
        uint quality = qualityRandom is not null
            ? generation!.RollQuality(0, qualityRandom.Next)
            : checked((uint)random.Next(999_999_998) + 1);
        return new LocalDungeonDropReward(0, template, quality, durability);
    }

    private void AppendDarkEyeBatteryDrops(
        ImmutableArray<LocalDungeonDropReward>.Builder rewards,
        LocalDungeonDefinition definition,
        int difficulty,
        bool isAdvancedBoss,
        LocalDungeonDropCatalog.StableDraw random)
    {
        if (_darkEyeBattery is null && _efficientDarkEyeBattery is null)
            return;

        uint baseMin = 0, baseMax = 0, effMin = 0, effMax = 0;
        if (definition.Id is 400001561u or 400001392u or 100002627u)
        {
            // 机械七战神实验室 / 毁坏的寂静城：普通/冒险 3~4 + 3~4，勇士 4~5 + 4~5（×10）
            // （注：原版贵族机要 400001978 与暮色 100003315 的黑暗之眼储能器由各自模块严格按 PVF 结算包 ×10 精准发放，不在此重复掉落）
            bool heroOrAbove = difficulty >= 2;
            baseMin = heroOrAbove ? 4u : 3u;
            baseMax = heroOrAbove ? 5u : 4u;
            effMin = baseMin;
            effMax = baseMax;
        }
        else if (LocalDungeonCatalog.IsStormWrathDungeon(definition.Id))
        {
            // 风暴逆鳞（普通）：领主 2~3 + 2~3（×10）
            baseMin = 2u; baseMax = 3u;
            effMin = 2u; effMax = 3u;
        }
        else if (!isAdvancedBoss
            && !IsSeonNormalDungeon(definition.Id) && !LocalDungeonCatalog.IsStormCastleDungeon(definition.Id)
            && definition.Id is not (100003305u or 100003395u or 100003312u or 100003318u))
        {
            // 110 级普通地下城（非神界白图）：普通/冒险 1，勇士及以上 1~2（×10）
            baseMin = 1u;
            baseMax = difficulty >= 2 ? 2u : 1u;
        }

        if (baseMax > 0 && _darkEyeBattery is not null)
        {
            uint count = RollRange(random, baseMin, baseMax) * DarkEyeBatteryMultiplier;
            rewards.Add(new LocalDungeonDropReward(0, _darkEyeBattery) { StackCount = Math.Min(count, _darkEyeBattery.StackLimit), PvfDungeonReward = true });
        }
        if (effMax > 0 && _efficientDarkEyeBattery is not null)
        {
            uint count = RollRange(random, effMin, effMax) * DarkEyeBatteryMultiplier;
            rewards.Add(new LocalDungeonDropReward(0, _efficientDarkEyeBattery) { StackCount = Math.Min(count, _efficientDarkEyeBattery.StackLimit), PvfDungeonReward = true });
        }
    }

    /// <summary>
    /// 神界「稀薄迷雾 (10344910) / 精制迷雾 (10344911) / 雾核 (10345004)」掉落（对照 110CN PVF 官方产出）：
    /// - 白海地区 6 张普通地下城（100003306..100003311）领主：普通/冒险 8~10、勇士/王者 10~14、噩梦 14~18 稀薄迷雾；
    /// - 白海高级地下城（白云溪谷 100003312 / 索利达里斯 100003318）：
    ///   精英怪：普通 4~5 + 1~2、冒险 8~9 + 1~2、勇士及以上 10~13 + 1~2（稀薄+精制）；
    ///   领主（含通关翻牌合并落地）：普通 38~40 + 4~6、冒险 79~81 + 10~12 (+ 雾核 30~50)、勇士及以上 118~121 + 16~18 (+ 雾核 30~50)；
    /// - 均衡仲裁者（100003305 / 100003395）深渊柱子：6~9 个稀薄迷雾（原版 4~6 × 1.5）。
    /// </summary>
    private void AppendSeonMistDrops(
        ImmutableArray<LocalDungeonDropReward>.Builder rewards,
        LocalDungeonDefinition definition,
        int difficulty,
        bool isBoss,
        bool isElite,
        bool isArbitratorPillar,
        LocalDungeonDropCatalog.StableDraw random)
    {
        if (_dimMist is null && _refinedMist is null && _mistCore is null)
            return;

        uint dimMin = 0, dimMax = 0;
        uint refMin = 0, refMax = 0;
        uint coreMin = 0, coreMax = 0;

        if (isArbitratorPillar || (isBoss && definition.Id is 100003305u or 100003395u))
        {
            dimMin = 6u;
            dimMax = 9u;
        }
        else if (IsSeonAdvancedDungeon(definition.Id))
        {
            if (isBoss)
            {
                if (difficulty == 0)
                {
                    dimMin = 38u; dimMax = 40u;
                    refMin = 4u; refMax = 6u;
                }
                else if (difficulty == 1)
                {
                    dimMin = 79u; dimMax = 81u;
                    refMin = 10u; refMax = 12u;
                    coreMin = 30u; coreMax = 50u;
                }
                else
                {
                    dimMin = 118u; dimMax = 121u;
                    refMin = 16u; refMax = 18u;
                    coreMin = 30u; coreMax = 50u;
                }
            }
            else if (isElite)
            {
                if (difficulty == 0)
                {
                    dimMin = 4u; dimMax = 5u;
                }
                else if (difficulty == 1)
                {
                    dimMin = 8u; dimMax = 9u;
                }
                else
                {
                    dimMin = 10u; dimMax = 13u;
                }
                refMin = 1u; refMax = 2u;
            }
        }
        else if (isBoss && IsSeonNormalDungeon(definition.Id))
        {
            if (difficulty <= 1)
            {
                dimMin = 8u; dimMax = 10u;
            }
            else if (difficulty <= 3)
            {
                dimMin = 10u; dimMax = 14u;
            }
            else
            {
                dimMin = 14u; dimMax = 18u;
            }
        }

        if (dimMax > 0 && _dimMist is not null)
        {
            uint count = RollRange(random, dimMin, dimMax);
            rewards.Add(new LocalDungeonDropReward(0, _dimMist) { StackCount = Math.Min(count, _dimMist.StackLimit), PvfDungeonReward = true });
        }
        if (refMax > 0 && _refinedMist is not null)
        {
            uint count = RollRange(random, refMin, refMax);
            rewards.Add(new LocalDungeonDropReward(0, _refinedMist) { StackCount = Math.Min(count, _refinedMist.StackLimit), PvfDungeonReward = true });
        }
        if (coreMax > 0 && _mistCore is not null)
        {
            uint count = RollRange(random, coreMin, coreMax);
            rewards.Add(new LocalDungeonDropReward(0, _mistCore) { StackCount = Math.Min(count, _mistCore.StackLimit), PvfDungeonReward = true });
        }
    }

    /// <summary>
    /// 风暴幽城（400002192 普通 / 400002193 冒险）严格对齐 PVF 进图显示物品：
    /// - 普通 (400002192)：次元风暴碎片 (10343719)、炉岩核 (10327281)、协调结晶体 (10327282)、金绿柱石 (10327283/10334795)、无瑕的雾核 (10345006)、雾核 (10345004)；
    /// - 冒险 (400002193)：次元风暴碎片 (10343719)、浓缩炉岩核 (10327284)、闪耀的协调结晶体 (10327285)、金绿柱石 (10327283/10334795)、浓缩雾核 (10345005)、雾核 (10345004) + PVF Group 10047/10045 稀有/神器宠物装备。
    /// </summary>
    private ImmutableArray<LocalDungeonDropReward> RollStormCastle(
        LocalDungeonState run,
        ushort actor,
        LocalDungeonMonster monster,
        LocalDungeonDefinition definition)
    {
        var random = new LocalDungeonDropCatalog.StableDraw(run.Seed, run.RunId, actor, monster, Hash);
        var rewards = ImmutableArray.CreateBuilder<LocalDungeonDropReward>(8);
        bool isBoss = monster.Type == 3;
        bool isAdventure = definition.Id == 400002193u;

        if (!isBoss)
        {
            if (_storm.DimensionalStormFragment is not null && random.Next(ProbabilityDenominator) < StormCastleTrashFragmentPer10000)
                AddMaterialReward(rewards, _storm.DimensionalStormFragment, 1u);
            return rewards.Count == 0 ? [] : rewards.ToImmutable();
        }

        if (_storm.DimensionalStormFragment is not null)
            AddMaterialReward(rewards, _storm.DimensionalStormFragment, RollRange(random, 2u, 4u));

        if (isAdventure)
        {
            if (_storm.CondensedBeryl is not null)
                AddMaterialReward(rewards, _storm.CondensedBeryl, RollRange(random, 7u, 13u));
            if (_storm.ShiningHarmoniousCrystal is not null)
                AddMaterialReward(rewards, _storm.ShiningHarmoniousCrystal, RollRange(random, 7u, 13u));
            AddGoldenBerylReward(rewards, random, 1u, 2u);
            if (_storm.CondensedMistCore is not null)
                AddMaterialReward(rewards, _storm.CondensedMistCore, RollRange(random, 1u, 3u));
            if (_mistCore is not null)
                AddMaterialReward(rewards, _mistCore, RollRange(random, 1u, 3u));

            if (!_storm.StormCastleRareArtifacts.IsDefaultOrEmpty
                && random.Next(ProbabilityDenominator) < StormCastleAdventureRareArtifactPer10000)
            {
                var artifact = _storm.StormCastleRareArtifacts[checked((int)random.Next((ulong)_storm.StormCastleRareArtifacts.Length))];
                rewards.Add(new LocalDungeonDropReward(0, null, checked((uint)random.Next(999_999_998) + 1), artifact.MaximumDurability)
                {
                    Artifact = artifact
                });
            }
            if (!_storm.StormCastleUniqueArtifacts.IsDefaultOrEmpty
                && random.Next(ProbabilityDenominator) < StormCastleAdventureUniqueArtifactPer10000)
            {
                var artifact = _storm.StormCastleUniqueArtifacts[checked((int)random.Next((ulong)_storm.StormCastleUniqueArtifacts.Length))];
                rewards.Add(new LocalDungeonDropReward(0, null, checked((uint)random.Next(999_999_998) + 1), artifact.MaximumDurability)
                {
                    Artifact = artifact
                });
            }
        }
        else
        {
            if (_storm.Beryl is not null)
                AddMaterialReward(rewards, _storm.Beryl, RollRange(random, 7u, 13u));
            if (_storm.HarmoniousCrystal is not null)
                AddMaterialReward(rewards, _storm.HarmoniousCrystal, RollRange(random, 7u, 13u));
            AddGoldenBerylReward(rewards, random, 2u, 4u);
            if (_storm.FlawlessMistCore is not null)
                AddMaterialReward(rewards, _storm.FlawlessMistCore, RollRange(random, 1u, 3u));
            if (_mistCore is not null)
                AddMaterialReward(rewards, _mistCore, RollRange(random, 1u, 3u));
        }

        return rewards.Count == 0 ? [] : rewards.ToImmutable();
    }

    /// <summary>
    /// 风暴逆鳞（每周 100003221/100003220/100003294；普通 100003295/100003296/100003297）领主材料补齐（对照 PVF Group 10011..10026）：
    /// - 每周普通 (100003221)：炉岩核 26~32 + 协调结晶体 26~32；
    /// - 每周冒险/勇士 (100003220/100003294)：浓缩炉岩核 33~38 + 闪耀的协调结晶体 33~38；
    /// - 普通难度普通模式 (100003295)：炉岩核 7~13 + 协调结晶体 7~13 + 金绿柱石 2~3；
    /// - 普通模式冒险/勇士 (100003296/100003297)：炉岩核 5~8 + 浓缩炉岩核 5~10 + 闪耀的协调结晶体 5~10 + 金绿柱石 2~3。
    /// </summary>
    private void AppendStormWrathMaterialDrops(
        ImmutableArray<LocalDungeonDropReward>.Builder rewards,
        LocalDungeonDefinition definition,
        LocalDungeonDropCatalog.StableDraw random)
    {
        switch (definition.Id)
        {
            case 100003221u:
                if (_storm.Beryl is not null)
                    AddMaterialReward(rewards, _storm.Beryl, RollRange(random, 26u, 32u));
                if (_storm.HarmoniousCrystal is not null)
                    AddMaterialReward(rewards, _storm.HarmoniousCrystal, RollRange(random, 26u, 32u));
                break;

            case 100003220u:
            case 100003294u:
                if (_storm.CondensedBeryl is not null)
                    AddMaterialReward(rewards, _storm.CondensedBeryl, RollRange(random, 33u, 38u));
                if (_storm.ShiningHarmoniousCrystal is not null)
                    AddMaterialReward(rewards, _storm.ShiningHarmoniousCrystal, RollRange(random, 33u, 38u));
                break;

            case 100003295u:
                if (_storm.Beryl is not null)
                    AddMaterialReward(rewards, _storm.Beryl, RollRange(random, 7u, 13u));
                if (_storm.HarmoniousCrystal is not null)
                    AddMaterialReward(rewards, _storm.HarmoniousCrystal, RollRange(random, 7u, 13u));
                AddGoldenBerylReward(rewards, random, 2u, 3u);
                break;

            case 100003296u:
            case 100003297u:
                if (_storm.Beryl is not null)
                    AddMaterialReward(rewards, _storm.Beryl, RollRange(random, 5u, 8u));
                if (_storm.CondensedBeryl is not null)
                    AddMaterialReward(rewards, _storm.CondensedBeryl, RollRange(random, 5u, 10u));
                if (_storm.ShiningHarmoniousCrystal is not null)
                    AddMaterialReward(rewards, _storm.ShiningHarmoniousCrystal, RollRange(random, 5u, 10u));
                AddGoldenBerylReward(rewards, random, 2u, 3u);
                break;
        }
    }

    /// <summary>
    /// 110 级普通地下城（8 大白图普通/英豪 + 神界白海 6 张白图）领主常规材料补齐（对齐 PVF [difficulty dropitem group list]）：
    /// - 8 大白图（普通/英豪）：炉岩核(10327281)、协调结晶体(10327282)、金绿柱石(10327283/10334795)；
    /// - 神界白海 6 图（100003306..100003311）：雾核(10345004)、金绿柱石、炉岩核、协调结晶体 + 王者(8%)/噩梦(15%)概率扭曲的次元晶体(10336286)。
    /// </summary>
    private void AppendNormalDungeonMaterialDrops(
        ImmutableArray<LocalDungeonDropReward>.Builder rewards,
        LocalDungeonDefinition definition,
        int difficulty,
        LocalDungeonDropCatalog.StableDraw random)
    {
        if (Is110ClassicNormalDungeon(definition.Id))
        {
            (uint berylMin, uint berylMax, uint harmMin, uint harmMax, uint goldMin, uint goldMax) = difficulty switch
            {
                0 => (3u, 5u, 2u, 4u, 1u, 2u),
                1 or 2 => (4u, 6u, 3u, 5u, 2u, 3u),
                _ => (5u, 8u, 4u, 6u, 2u, 4u)
            };
            if (_storm.Beryl is not null)
                AddMaterialReward(rewards, _storm.Beryl, RollRange(random, berylMin, berylMax));
            if (_storm.HarmoniousCrystal is not null)
                AddMaterialReward(rewards, _storm.HarmoniousCrystal, RollRange(random, harmMin, harmMax));
            AddGoldenBerylReward(rewards, random, goldMin, goldMax);
        }
        else if (IsSeonNormalDungeon(definition.Id))
        {
            (uint coreMin, uint coreMax, uint berylMin, uint berylMax, uint harmMin, uint harmMax, uint goldMin, uint goldMax) = difficulty switch
            {
                <= 1 => (4u, 8u, 3u, 5u, 2u, 4u, 2u, 3u),
                <= 3 => (6u, 12u, 4u, 6u, 3u, 5u, 2u, 4u),
                _ => (10u, 16u, 5u, 8u, 4u, 6u, 3u, 5u)
            };
            if (_mistCore is not null)
                AddMaterialReward(rewards, _mistCore, RollRange(random, coreMin, coreMax));
            if (_storm.Beryl is not null)
                AddMaterialReward(rewards, _storm.Beryl, RollRange(random, berylMin, berylMax));
            if (_storm.HarmoniousCrystal is not null)
                AddMaterialReward(rewards, _storm.HarmoniousCrystal, RollRange(random, harmMin, harmMax));
            AddGoldenBerylReward(rewards, random, goldMin, goldMax);

            uint cubeChance = difficulty switch { 3 => 800u, >= 4 => 1500u, _ => 0u };
            if (cubeChance > 0 && _arbitrator.WarpedDimensionCube is not null && random.Next(ProbabilityDenominator) < cubeChance)
                AddMaterialReward(rewards, _arbitrator.WarpedDimensionCube, 1u);
        }
    }

    private void AddGoldenBerylReward(
        ImmutableArray<LocalDungeonDropReward>.Builder rewards,
        LocalDungeonDropCatalog.StableDraw random,
        uint min,
        uint max)
    {
        LocalItemTemplate? chosen = (_storm.GoldenBeryl, _storm.UntradableGoldenBeryl) switch
        {
            (not null, not null) => random.Next(2) == 0 ? _storm.GoldenBeryl : _storm.UntradableGoldenBeryl,
            (not null, null) => _storm.GoldenBeryl,
            (null, not null) => _storm.UntradableGoldenBeryl,
            _ => null
        };
        if (chosen is not null)
            AddMaterialReward(rewards, chosen, RollRange(random, min, max));
    }

    private static void AddMaterialReward(
        ImmutableArray<LocalDungeonDropReward>.Builder rewards,
        LocalItemTemplate template,
        uint count)
        => rewards.Add(new LocalDungeonDropReward(0, template) { StackCount = Math.Min(count, template.StackLimit), PvfDungeonReward = true });

    private static uint RollRange(LocalDungeonDropCatalog.StableDraw random, uint min, uint max)
        => max <= min ? min : min + checked((uint)random.Next((ulong)(max - min + 1)));

    private static LocalItemTemplate? ResolveSupportedMaterial(LocalItemTemplate? template)
        => template is { Kind: LocalItemKind.Stackable }
            && LocalItemRules.ValidTemplate(template)
            && !template.CashPackage && !template.CashPackageReward && !template.FateCollection
            ? template
            : null;

    private static bool EligibleDungeon(LocalDungeonDefinition definition)
        // 旧主线也配置了难度掉落组。这里只追加满级专属产物，原生掉落由各自目录处理。
        => definition.MinimumLevel >= 110
            ? definition.HasClient110DropGroups || definition.AllowsOrdinaryMonsterDrops
            : definition.HasClient110DropGroups && LocalDungeonCatalog.Client110EndgameDungeonIds.Contains(definition.Id);

    private LocalItemTemplate? PickTemplate(
        LocalDungeonDropCatalog.StableDraw random,
        int difficulty,
        ImmutableArray<LocalItemTemplate> dungeonPool)
    {
        if (!dungeonPool.IsEmpty && random.Next(ProbabilityDenominator) < DungeonSpecificSharePer10000)
            return dungeonPool[checked((int)random.Next((ulong)dungeonPool.Length))];

        bool pickCustom = !_customEpics.IsEmpty && (_fixedEpics.IsEmpty || random.Next(ProbabilityDenominator) < CustomEpicSharePer10000[difficulty]);
        var pool = pickCustom ? _customEpics : _fixedEpics;
        return pool.IsEmpty ? null : pool[checked((int)random.Next((ulong)pool.Length))];
    }

    private static bool IsSupportedEpic(LocalItemTemplate template)
        => LocalItemRules.ValidTemplate(template)
            && template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
            && !LocalDungeonDropRules.HasLifetime(template)
            && !template.AccountCommonInventory
            && !template.InitialSealed
            && template.MythologyHash is null;

    private static bool IsSupportedArbitratorBonusEquipment(LocalItemTemplate template)
        => LocalItemRules.ValidTemplate(template)
            && template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
            && !LocalDungeonDropRules.HasLifetime(template)
            && !template.AccountCommonInventory
            && template.MythologyHash is null;

    private static ImmutableArray<LocalItemTemplate> ResolveValidTemplates(ImmutableArray<uint> ids, LocalPvfItemTemplates items)
    {
        var builder = ImmutableArray.CreateBuilder<LocalItemTemplate>();
        foreach (uint id in ids)
        {
            if (items.Get(id) is { } template && IsSupportedEpic(template))
                builder.Add(template);
        }
        return builder.ToImmutable();
    }

    private static ImmutableArray<LocalItemTemplate> ResolveValidArbitratorBonusEquipment(ImmutableArray<uint> ids, LocalPvfItemTemplates items)
    {
        var builder = ImmutableArray.CreateBuilder<LocalItemTemplate>();
        foreach (uint id in ids)
        {
            if (items.Get(id) is { } template && IsSupportedArbitratorBonusEquipment(template))
                builder.Add(template);
        }
        return builder.ToImmutable();
    }

    private static ImmutableArray<LocalItemTemplate> NormalizeEquipmentTemplates(
        ImmutableArray<LocalItemTemplate> templates,
        Func<LocalItemTemplate, bool> predicate)
        => templates.IsDefaultOrEmpty
            ? []
            : templates
                .Where(predicate)
                .DistinctBy(t => t.TemplateId)
                .OrderBy(t => t.TemplateId)
                .ToImmutableArray();

    private static LocalClient110EpicDropCatalog Create(
        ImmutableArray<LocalItemTemplate> fixedEpics,
        ImmutableArray<LocalItemTemplate> customEpics,
        ImmutableDictionary<uint, ImmutableArray<LocalItemTemplate>> dungeonEpics,
        LocalItemTemplate? darkEyeBattery,
        LocalItemTemplate? efficientDarkEyeBattery,
        LocalItemTemplate? dimMist,
        LocalItemTemplate? refinedMist,
        LocalItemTemplate? mistCore,
        ImmutableArray<LocalItemTemplate> mistGearTickets,
        StormDropTemplates storm,
        ArbitratorDropTemplates arbitrator)
    {
        var rareArtifacts = storm.StormCastleRareArtifacts.IsDefault ? ImmutableArray<LocalSpecialTemplate>.Empty : storm.StormCastleRareArtifacts;
        var uniqueArtifacts = storm.StormCastleUniqueArtifacts.IsDefault ? ImmutableArray<LocalSpecialTemplate>.Empty : storm.StormCastleUniqueArtifacts;
        var normalizedStorm = storm with
        {
            StormCastleRareArtifacts = rareArtifacts,
            StormCastleUniqueArtifacts = uniqueArtifacts
        };
        var arbCustom = arbitrator.CustomEpics.IsDefault ? ImmutableArray<LocalItemTemplate>.Empty : arbitrator.CustomEpics;
        var arbWeapon = arbitrator.WeaponEpics.IsDefault ? ImmutableArray<LocalItemTemplate>.Empty : arbitrator.WeaponEpics;
        var arbLegend = arbitrator.Legends.IsDefault ? ImmutableArray<LocalItemTemplate>.Empty : arbitrator.Legends;
        var arbUnique = arbitrator.Uniques.IsDefault ? ImmutableArray<LocalItemTemplate>.Empty : arbitrator.Uniques;
        var normalizedArbitrator = arbitrator with
        {
            CustomEpics = arbCustom,
            WeaponEpics = arbWeapon,
            Legends = arbLegend,
            Uniques = arbUnique
        };
        string identity = Policy
            + "\nfixed:" + string.Join(',', fixedEpics.Select(t => t.TemplateId))
            + "\ncustom:" + string.Join(',', customEpics.Select(t => t.TemplateId))
            + "\ndungeons:" + string.Join(';', dungeonEpics.OrderBy(p => p.Key)
                .Select(p => $"{p.Key}:{string.Join(',', p.Value.Select(t => t.TemplateId))}"))
            + "\nbattery:" + (darkEyeBattery?.TemplateId ?? 0) + "," + (efficientDarkEyeBattery?.TemplateId ?? 0)
            + "\nseon:" + (dimMist?.TemplateId ?? 0) + "," + (refinedMist?.TemplateId ?? 0) + "," + (mistCore?.TemplateId ?? 0)
            + "\nmist:" + mistGearTickets.Length
            + "\nstorm:" + string.Join(',', new uint[]
            {
                normalizedStorm.DimensionalStormFragment?.TemplateId ?? 0,
                normalizedStorm.Beryl?.TemplateId ?? 0,
                normalizedStorm.HarmoniousCrystal?.TemplateId ?? 0,
                normalizedStorm.GoldenBeryl?.TemplateId ?? 0,
                normalizedStorm.UntradableGoldenBeryl?.TemplateId ?? 0,
                normalizedStorm.CondensedBeryl?.TemplateId ?? 0,
                normalizedStorm.ShiningHarmoniousCrystal?.TemplateId ?? 0,
                normalizedStorm.CondensedMistCore?.TemplateId ?? 0,
                normalizedStorm.FlawlessMistCore?.TemplateId ?? 0
            })
            + "\nstormRare:" + string.Join(',', rareArtifacts.Select(t => t.TemplateId))
            + "\nstormUnique:" + string.Join(',', uniqueArtifacts.Select(t => t.TemplateId))
            + "\narbMat:" + string.Join(',', new uint[]
            {
                normalizedArbitrator.WarpedDimensionCube?.TemplateId ?? 0,
                normalizedArbitrator.MutatedDimensionCube?.TemplateId ?? 0,
                normalizedArbitrator.ClearMistCrystal1Lock?.TemplateId ?? 0,
                normalizedArbitrator.MistCoreBox400?.TemplateId ?? 0,
                normalizedArbitrator.WhiteSeaLegendCardBook?.TemplateId ?? 0
            })
            + "\narbCustom:" + string.Join(',', arbCustom.Select(t => t.TemplateId))
            + "\narbWeapon:" + string.Join(',', arbWeapon.Select(t => t.TemplateId))
            + "\narbLegend:" + string.Join(',', arbLegend.Select(t => t.TemplateId))
            + "\narbUnique:" + string.Join(',', arbUnique.Select(t => t.TemplateId));
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return new(hash, fixedEpics, customEpics, dungeonEpics,
            darkEyeBattery, efficientDarkEyeBattery, dimMist, refinedMist, mistCore, mistGearTickets, normalizedStorm, normalizedArbitrator);
    }

    private static CachedPool ScanPvfPool(PvfResourceProvider resources, CancellationToken cancellationToken)
    {
        var eqEntries = resources.ReadCommerceIndex("equipment").Entries
            .Where(pair => pair.Key >= 100_000_000)
            .OrderBy(pair => pair.Key)
            .ToArray();

        int maxBytes = resources.BudgetPolicy.IsClient110 ? Math.Min(resources.BudgetPolicy.MaxScriptBytes, 128 * 1024) : 65536;
        var fixedIds = ImmutableArray.CreateBuilder<uint>();
        var customIds = ImmutableArray.CreateBuilder<uint>();

        ResourcePreparationBatch.Run(eqEntries, entry =>
        {
            try
            {
                string text = resources.ReadText(entry.Value, maxBytes);
                if (!TryClassify105Epic(text, out bool isCustom))
                    return ((uint Id, bool IsCustom)?)null;
                return ((uint)entry.Key, isCustom);
            }
            catch (InvalidDataException) { return null; }
            catch (FileNotFoundException) { return null; }
        }, row =>
        {
            if (row is not { } item) return;
            if (item.IsCustom) customIds.Add(item.Id);
            else fixedIds.Add(item.Id);
        }, cancellationToken, concurrency: Math.Clamp(Environment.ProcessorCount, 1, 8));

        var fixedSet = fixedIds.ToHashSet();
        var customSet = customIds.ToHashSet();
        var allEligible = fixedSet.Concat(customSet).ToHashSet();
        var dungeonMap = ParseCustomRoutingWay(resources, allEligible);
        var groups = ParseDungeonDropGroups(resources, allEligible, fixedSet, customSet);

        if (!groups.StormWrathGrowthEpics.IsEmpty)
        {
            var merged = dungeonMap.ToBuilder();
            uint[] stormWrathIds = [100003221u, 100003220u, 100003294u, 100003295u, 100003296u, 100003297u];
            foreach (uint dungeonId in stormWrathIds)
            {
                merged[dungeonId] = merged.TryGetValue(dungeonId, out var existing)
                    ? existing.Concat(groups.StormWrathGrowthEpics).Distinct().Order().ToImmutableArray()
                    : groups.StormWrathGrowthEpics;
            }
            dungeonMap = merged.ToImmutable();
        }

        return new CachedPool(
            fixedIds.Order().ToImmutableArray(),
            customIds.Order().ToImmutableArray(),
            dungeonMap,
            groups.RareArtifacts,
            groups.UniqueArtifacts,
            groups.ArbitratorCustomEpics,
            groups.ArbitratorWeaponEpics,
            groups.ArbitratorLegends,
            groups.ArbitratorUniques);
    }

    private sealed record ParsedDungeonDropGroups(
        ImmutableArray<uint> RareArtifacts,
        ImmutableArray<uint> UniqueArtifacts,
        ImmutableArray<uint> StormWrathGrowthEpics,
        ImmutableArray<uint> ArbitratorCustomEpics,
        ImmutableArray<uint> ArbitratorWeaponEpics,
        ImmutableArray<uint> ArbitratorLegends,
        ImmutableArray<uint> ArbitratorUniques);

    private static ParsedDungeonDropGroups ParseDungeonDropGroups(
        PvfResourceProvider resources,
        HashSet<uint> eligibleEpics,
        HashSet<uint> fixedEpics,
        HashSet<uint> customEpics)
    {
        string text;
        try
        {
            text = resources.ReadText("etc/dungeondroptablebygroup.etc", resources.BudgetPolicy.MaxScriptBytes);
        }
        catch (FileNotFoundException) { return new([], [], [], [], [], [], []); }
        catch (InvalidDataException) { return new([], [], [], [], [], [], []); }

        static ImmutableArray<uint> ExtractGroupIds(string source, int groupId)
        {
            var match = Regex.Match(source, $@"(?ms)\[group\]\s*{groupId}\b[\s\S]*?\[/table\]", RegexOptions.CultureInvariant);
            if (!match.Success)
                return [];
            return Regex.Matches(match.Value, @"\b(\d{8,10})\b", RegexOptions.CultureInvariant)
                .Select(m => uint.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) ? id : 0u)
                .Where(id => id != 0u)
                .Distinct()
                .Order()
                .ToImmutableArray();
        }

        var rare = ExtractGroupIds(text, StormCastleRareArtifactGroupId);
        var unique = ExtractGroupIds(text, StormCastleUniqueArtifactGroupId);
        var growthEpics = ExtractGroupIds(text, StormWrathGrowthEpicGroupId)
            .Where(eligibleEpics.Contains)
            .ToImmutableArray();
        var arbEpics = ExtractGroupIds(text, ArbitratorEpicGroupId);
        var arbCustom = arbEpics.Where(customEpics.Contains).ToImmutableArray();
        var arbWeapon = arbEpics.Where(fixedEpics.Contains).ToImmutableArray();
        var arbLegends = ExtractGroupIds(text, ArbitratorLegendGroupId);
        var arbUniques = ExtractGroupIds(text, ArbitratorUniqueGroupId);
        return new(rare, unique, growthEpics, arbCustom, arbWeapon, arbLegends, arbUniques);
    }

    private static ImmutableArray<LocalSpecialTemplate> LoadPetArtifactTemplates(
        PvfResourceProvider resources,
        ImmutableArray<uint> ids)
    {
        if (ids.IsDefaultOrEmpty)
            return [];
        var eqIndex = resources.ReadCommerceIndex("equipment").Entries;
        int maxBytes = resources.BudgetPolicy.IsClient110 ? Math.Min(resources.BudgetPolicy.MaxScriptBytes, 128 * 1024) : 65536;
        var builder = ImmutableArray.CreateBuilder<LocalSpecialTemplate>(ids.Length);
        foreach (uint id in ids.Distinct().Order())
        {
            if (!eqIndex.TryGetValue(id, out var path))
                continue;
            try
            {
                string script = resources.ReadText(path, maxBytes);
                string hash = resources.Probe(path).Sha256;
                var template = LocalPvfSpecialTemplates.ParseGift(id, script, hash, out _);
                if (template.Kind == LocalSpecialItemKind.PetArtifact
                    && LocalSpecialAssetsRules.ValidTemplate(template)
                    && template.ResourceExpiration is null
                    && template.RelativeLifetimeSeconds == 0
                    && !template.DailyDeletion
                    && template.WeeklyDeletionDay is null)
                {
                    builder.Add(template);
                }
            }
            catch (InvalidDataException) { }
            catch (FileNotFoundException) { }
        }
        return builder.ToImmutable();
    }

    private static ImmutableArray<LocalSpecialTemplate> NormalizePetArtifacts(ImmutableArray<LocalSpecialTemplate> templates)
        => templates.IsDefaultOrEmpty
            ? []
            : templates
                .Where(t => t.Kind == LocalSpecialItemKind.PetArtifact && LocalSpecialAssetsRules.ValidTemplate(t))
                .DistinctBy(t => t.TemplateId)
                .OrderBy(t => t.TemplateId)
                .ToImmutableArray();

    internal static bool TryClassify105Epic(string script, out bool isCustom)
    {
        isCustom = false;
        if (string.IsNullOrWhiteSpace(script)) return false;

        var lvMatch = Regex.Match(script, @"\[minimum level\]\s*(\d+)", RegexOptions.CultureInvariant);
        if (!lvMatch.Success || !int.TryParse(lvMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int minLevel) || minLevel != 105)
            return false;

        var rarMatch = Regex.Match(script, @"\[rarity\]\s*(\d+)", RegexOptions.CultureInvariant);
        if (!rarMatch.Success || rarMatch.Groups[1].Value != "4")
            return false;

        if (script.Contains("[disable random drop]", StringComparison.OrdinalIgnoreCase)
            || script.Contains("[fusion option]", StringComparison.OrdinalIgnoreCase)
            || script.Contains("[option fusion]", StringComparison.OrdinalIgnoreCase)
            || script.Contains("[part set index]", StringComparison.OrdinalIgnoreCase)
            || script.Contains("[expiration date]", StringComparison.OrdinalIgnoreCase)
            || script.Contains("[usable period]", StringComparison.OrdinalIgnoreCase)
            || script.Contains("成长的冒险家装备", StringComparison.Ordinal)
            || PlaceholderExplainRegex.IsMatch(script))
            return false;

        var nameMatch = Regex.Match(script, @"\[name\]\s*`([^`]*)`", RegexOptions.CultureInvariant);
        if (!nameMatch.Success) return false;
        string name = nameMatch.Groups[1].Value.Trim();
        if (name.Length == 0
            || name.StartsWith("神 :", StringComparison.Ordinal)
            || name.StartsWith("神:", StringComparison.Ordinal)
            || PlaceholderNameRegex.IsMatch(name)
            || name.Contains("兑换券", StringComparison.Ordinal)
            || name.Contains("测试", StringComparison.Ordinal)
            || name.Contains("dummy", StringComparison.OrdinalIgnoreCase)
            || name.Contains("(期限)", StringComparison.Ordinal)
            || name.Contains("（期限）", StringComparison.Ordinal)
            || name.Contains("未定义", StringComparison.Ordinal)
            || name.Contains("不可用", StringComparison.Ordinal))
            return false;
        foreach (string prefix in FusionNamePrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
                return false;
        }
        foreach (string prefix in ExcludedNonDropPrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
                return false;
        }

        foreach (string prefix in CustomEpicPrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                isCustom = true;
                return true;
            }
        }
        return true;
    }

    private static ImmutableDictionary<uint, ImmutableArray<uint>> ParseCustomRoutingWay(
        PvfResourceProvider resources,
        HashSet<uint> eligibleEpics)
    {
        if (eligibleEpics.Count == 0)
            return ImmutableDictionary<uint, ImmutableArray<uint>>.Empty;

        string text;
        try
        {
            text = resources.ReadText("etc/itemdictionary/customroutingway.etc", resources.BudgetPolicy.MaxScriptBytes);
        }
        catch (FileNotFoundException) { return ImmutableDictionary<uint, ImmutableArray<uint>>.Empty; }
        catch (InvalidDataException) { return ImmutableDictionary<uint, ImmutableArray<uint>>.Empty; }

        var buckets = new Dictionary<uint, HashSet<uint>>();
        foreach (Match match in Regex.Matches(
            text,
            @"`item`\s+(?<item>\d+)\s+`[^`]+`\s+`\{dungeon index\}`\s+(?<dgn>\d+)",
            RegexOptions.CultureInvariant))
        {
            if (!uint.TryParse(match.Groups["item"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint itemId)
                || !uint.TryParse(match.Groups["dgn"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint dungeonId)
                || !eligibleEpics.Contains(itemId))
                continue;

            if (!buckets.TryGetValue(dungeonId, out var set))
                buckets[dungeonId] = set = [];
            set.Add(itemId);
        }

        var builder = ImmutableDictionary.CreateBuilder<uint, ImmutableArray<uint>>();
        foreach (var pair in buckets.OrderBy(p => p.Key))
            builder[pair.Key] = pair.Value.Order().ToImmutableArray();
        return builder.ToImmutable();
    }
}
