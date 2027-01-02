using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>
/// 95 版本哈林强袭模式单角色每日通关进度（北京时间 06:00 切日重置）。
/// 对齐 DNF.exe N1524 (0x2441ac0)：NormalClears &lt; 3 开放普通强袭(7300)，&gt;= 3 且 HiddenClears &lt; 1 开放隐藏搏击俱乐部(7327)。
/// </summary>
public sealed record LocalHarlemAssaultDailyState(
    long Day,
    byte NormalClears = 0,
    byte HiddenClears = 0);

/// <summary>
/// 95 版本哈林深渊元数据（从 PVF 地下城与深渊地图静态解析并随定义缓存）：
/// 覆盖哈林 6 张普通地下城（普通深渊 + 星空裂缝）与超·星空裂缝（7191）。
/// </summary>
public sealed record LocalHarlemHellConfig
{
    public byte SealDoorX { get; init; } = 0xFF;
    public byte SealDoorY { get; init; } = 0xFF;
    public uint OrdinaryMapId { get; init; }
    public uint LegendMapId { get; init; }
    public uint RequiredInvitationCount { get; init; }
    public uint RequiredStoneCount { get; init; }
    public bool IsCosmoDungeon { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public LocalDungeonRoom? OrdinaryHellRoom { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public LocalDungeonRoom? LegendHellRoom { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<LocalDungeonRoom> BossPool { get; init; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<uint> BossPoolWeights { get; init; } = [];
}

/// <summary>
/// 95 版本哈林深渊规则（哈林普通深渊 / 星空裂缝 / 超·星空裂缝 7191）。
/// 负责入场模式解析、门票与材料配置、深渊房替换（含 etc/hellparty.etc 阶段怪物）以及 7191 Boss 房权重抽取。
/// </summary>
public static class LocalHarlemHellRules
{
    public const uint BorderTownDungeonId = 291100268u;
    public const uint TotalEclipseDungeonId = 291100293u;
    public const uint DarkCityDungeonId = 291100308u;
    public const uint District9DungeonId = 291100309u;
    public const uint CasinoRoyaleDungeonId = 291100317u;
    public const uint FightClubDungeonId = 291100319u;
    public const uint SuperCelestialRiftDungeonId = 7191u;
    public const uint DaybreakDungeonId = 530u; // 黎明裂缝 (Dungeon/Harlem/Daybreak/Daybreak.dgn)
    public const uint DaybreakBossCode = 71030u; // 摩洛 (Monster/NewMonsters/Daybreak/Molech/Molech.mob)

    // 95 版本泰波尔斯-崩坏的乐园 (Gate 45, WorldMap/Legend.wdm)
    public const uint TayberrsNormalDungeonId = 291100320u; // 常规
    public const uint TayberrsSingleDungeonId = 291100322u; // 单人
    public const uint TayberrsGuideDungeonId = 5349u;       // 引导
    public const uint RefinedTerraniumItemId = 10158964u;   // 精炼的时空石
    public const uint TerraniumItemId = 10158700u;          // 时空石

    // 95 版本哈林强袭模式 (Gate 49, etc/dungeonetc/assaultmodedungeoninfo.etc)
    public const int HarlemGateId = 49;
    public const int TayberrsGateId = 45;
    public const uint AssaultNormalBaseDungeonId = 7300u; // 普通强袭入口 (BorderTown_Assault)
    public const uint AssaultHiddenBaseDungeonId = 7327u; // 隐藏强袭入口 (FightClub_Assault)
    public const byte AssaultNormalDailyCap = 3;
    public const byte AssaultHiddenDailyCap = 1;
    public const uint DarkPassageProofItemId = 10305786u; // 黑夜穿行之证
    public const uint UsefulJunkItemId = 10305787u;       // 有用的杂物

    public static readonly ImmutableArray<uint> TayberrsDungeonIds =
    [
        TayberrsNormalDungeonId,
        TayberrsSingleDungeonId,
        TayberrsGuideDungeonId
    ];

    // 普通强袭 (7300) 对应的 5 张实际副本
    public static readonly ImmutableArray<uint> AssaultNormalDungeonIds =
    [
        7328u, // 边境都市强袭 (BorderTown_m4)
        7330u, // 全蚀市场强袭 (TotalEclipse_M4)
        7332u, // 黑暗都市强袭 (DarkCity_M4)
        7334u, // 第九隔离区强袭 (District9_m4)
        7336u  // 皇家娱乐强袭 (CasinoRoyale_M4)
    ];

    // 隐藏强袭 (7327 搏击俱乐部) 对应的 6 张实际副本（按星期轮换，周日/周六共用 7326）
    public static readonly ImmutableArray<uint> AssaultHiddenDungeonIds =
    [
        7320u, // 周一 (FightClub_mo)
        7321u, // 周二 (FightClub_tu)
        7323u, // 周三 (FightClub_we)
        7324u, // 周四 (FightClub_th)
        7325u, // 周五 (FightClub_fr)
        7326u  // 周六/周日 (FightClub_weekend)
    ];

    public static readonly ImmutableArray<uint> AllAssaultDungeonIds =
        AssaultNormalDungeonIds.AddRange(AssaultHiddenDungeonIds);

    private static readonly ConcurrentDictionary<(string Account, ushort CharacterId), LocalHarlemAssaultDailyState> AssaultFallbackStates = new();

    // 95 版本哈林深渊入场材料与通行证（Script.pvf 实证）
    public const uint InvitationItemId = 3330u;        // 深渊派对邀请函
    public const uint CelestialStoneItemId = 10305821u; // 星空深渊灵石
    public const uint SuperCelestialRiftPassItemId = 490013630u; // 超·星空裂缝通行证

    // 所有国服 PVF 实证的超·星空裂缝通行证 ID（优先消耗，免扣邀请函与星空深渊灵石）
    public static readonly ImmutableArray<uint> SuperCelestialRiftPassItemIds =
    [
        490013630u, 490013000u, 490013128u, 490013157u, 490013220u,
        490013521u, 490013645u, 490013690u, 490013738u, 490013872u,
        490013949u, 490013975u, 490013988u
    ];

    // 国服 PVF 实证的星空裂缝通行证 ID
    public static readonly ImmutableArray<uint> CelestialRiftPassItemIds =
    [
        490013127u, 490013701u
    ];

    // 95 版本哈林深渊与黎明裂缝核心掉落材料（Script.pvf 实证：10305892=异形结晶, 10305893=异形碎片, 10305616=苍穹碎片）
    public const uint AberrantCrystalItemId = 10305892u;      // 异形结晶
    public const uint AberrantFragmentItemId = 10305893u;     // 异形碎片
    public const uint SkyWishItemId = 10305617u;              // 天空之愿
    public const uint SkyFragmentItemId = 10305616u;          // 苍穹碎片
    public const uint EpicSoulItemId = 10158124u;             // 史诗灵魂
    public const uint SkyCardAlbumItemId = 10305618u;         // 苍穹卡片册
    public const uint HarlemHellCrystalItemId = 10305940u;    // 哈林深渊晶石
    public const uint CelestialStoneBoxItemId = 10307527u;    // 星空深渊灵石礼盒
    public const uint CelestialRiftRawStoneItemId = 10305820u; // 星空深渊原石

    // 超·星空裂缝 (7191) 三张宇宙恶魔 Boss 房（boss_selection_probability 2 0 92689 45 92690 45 92697 10）
    public const uint SuperRiftBossCode1 = 65587u;       // 92689.map
    public const uint SuperRiftBossCode2 = 107013805u;   // 92690.map
    public const uint SuperRiftSpecialBossCode = 109007097u; // 92697.map（10% 隐藏重力/宇宙恶魔）

    // 哈林深渊模式枚举（写入 LocalDungeonDefinition.ActiveHarlemHellMode）
    public const byte ModeNone = 0;
    public const byte ModeOrdinaryHell = 1;
    public const byte ModeCelestialRift = 2;
    public const byte ModeSuperCelestialRift = 3;

    // PVF etc/hellparty.etc 实证怪物组：
    // Phase 1（群组 125..128，各 25% 权重）：四名深渊守卫
    private static readonly uint[][] Phase1Groups =
    [
        [1050u],
        [1051u],
        [1052u],
        [1053u]
    ];

    // Phase 2 普通深渊（群组 216..218，权重 30/30/40）
    private static readonly (uint[] Codes, uint Weight)[] OrdinaryPhase2Groups =
    [
        ([107010514u, 107010515u, 107010516u], 30u),
        ([107010517u, 107010518u, 107010519u], 30u),
        ([107000273u, 107000274u, 107000275u], 40u)
    ];

    // Phase 2 星空裂缝（群组 219..224，权重 16/16/16/16/16/20，额外携带泰波尔斯稀有恶魔 107000276/107000277）
    private static readonly (uint[] Codes, uint Weight)[] LegendPhase2Groups =
    [
        ([107010514u, 107010515u, 107010516u, 107000276u], 16u),
        ([107010517u, 107010518u, 107010519u, 107000276u], 16u),
        ([107000273u, 107000274u, 107000275u, 107000276u], 16u),
        ([107010514u, 107010515u, 107010516u, 107000277u], 16u),
        ([107010517u, 107010518u, 107010519u, 107000277u], 16u),
        ([107000273u, 107000274u, 107000275u, 107000277u], 20u)
    ];

    public static bool IsHarlemNormalDungeon(uint dungeonId) => dungeonId is
        BorderTownDungeonId or TotalEclipseDungeonId or DarkCityDungeonId
        or District9DungeonId or CasinoRoyaleDungeonId or FightClubDungeonId;

    public static bool IsSuperCelestialRift(uint dungeonId) => dungeonId == SuperCelestialRiftDungeonId;

    public static bool IsDaybreakDungeon(uint dungeonId) => dungeonId == DaybreakDungeonId;

    public static bool IsTayberrsDungeon(uint dungeonId) => dungeonId is
        TayberrsNormalDungeonId or TayberrsSingleDungeonId or TayberrsGuideDungeonId;

    public static bool IsAssaultNormalDungeon(uint dungeonId) => dungeonId is
        7328u or 7330u or 7332u or 7334u or 7336u;

    public static bool IsAssaultHiddenDungeon(uint dungeonId) => dungeonId is
        7320u or 7321u or 7323u or 7324u or 7325u or 7326u;

    public static bool IsAssaultDungeon(uint dungeonId)
        => IsAssaultNormalDungeon(dungeonId) || IsAssaultHiddenDungeon(dungeonId);

    /// <summary>
    /// PVF 实证泰波尔斯入场材料消耗：
    /// 常规 (291100320) / 单人 (291100322) 需要 1 个精炼的时空石 (10158964)；
    /// 引导 (5349) 需要 6 个时空石 (10158700)。
    /// </summary>
    public static LocalMaterialEntryCost? TayberrsMaterialEntryCost(uint dungeonId) => dungeonId switch
    {
        TayberrsNormalDungeonId => new LocalMaterialEntryCost(
            RefinedTerraniumItemId, 1u, "精炼的时空石", "泰波尔斯-崩坏的乐园", []),
        TayberrsSingleDungeonId => new LocalMaterialEntryCost(
            RefinedTerraniumItemId, 1u, "精炼的时空石", "泰波尔斯-崩坏的乐园(单人)", []),
        TayberrsGuideDungeonId => new LocalMaterialEntryCost(
            TerraniumItemId, 6u, "时空石", "泰波尔斯-崩坏的乐园(引导)", []),
        _ => null
    };

    /// <summary>
    /// 返回北京时间 06:00 切日后的逻辑日编号与对应星期 (0=周日 .. 6=周六，对齐 assaultmodedungeoninfo.etc [day])。
    /// </summary>
    public static (long Day, byte Weekday) CurrentAssaultDayAndWeekday(DateTimeOffset now)
    {
        DateTimeOffset shifted = now.ToOffset(TimeSpan.FromHours(8)) - TimeSpan.FromHours(6);
        long day = LocalMistHellpartyRules.CurrentDay(now);
        return (day, (byte)shifted.DayOfWeek);
    }

    public static LocalHarlemAssaultDailyState NormalizeAssaultState(LocalHarlemAssaultDailyState? state, long day)
        => state is { } existing && existing.Day == day
            ? existing
            : new LocalHarlemAssaultDailyState(day, 0, 0);

    /// <summary>
    /// 根据 C1539 请求的基础强袭入口 (7300 或 7327) 与当日星期/随机种子分配实际进入的强袭副本 ID。
    /// 7300 -&gt; 5 张普通强袭图之一 (7328/7330/7332/7334/7336)；
    /// 7327 -&gt; 按星期轮换的隐藏搏击俱乐部 (0=7326, 1=7320, 2=7321, 3=7323, 4=7324, 5=7325, 6=7326)。
    /// </summary>
    public static uint? SelectAssaultTargetDungeon(uint baseDungeonId, byte weekday, uint rollSeed)
    {
        if (baseDungeonId == AssaultNormalBaseDungeonId)
            return AssaultNormalDungeonIds[(int)(rollSeed % (uint)AssaultNormalDungeonIds.Length)];
        if (baseDungeonId == AssaultHiddenBaseDungeonId)
        {
            return weekday switch
            {
                1 => 7320u,
                2 => 7321u,
                3 => 7323u,
                4 => 7324u,
                5 => 7325u,
                _ => 7326u // 周日(0) / 周六(6)
            };
        }
        return null;
    }

    public static async Task<LocalHarlemAssaultDailyState> ReadAssaultStateAsync(
        IClient110AdvancedDungeonStore? store,
        string account,
        ushort characterId,
        DateTimeOffset now,
        CancellationToken token = default)
    {
        var (day, _) = CurrentAssaultDayAndWeekday(now);
        if (string.IsNullOrWhiteSpace(account) || characterId == 0)
            return new LocalHarlemAssaultDailyState(day, 0, 0);
        if (store is null)
            return NormalizeAssaultState(AssaultFallbackStates.GetValueOrDefault((account, characterId)), day);
        var weekly = await store.ReadWeeklyAsync(account, token);
        LocalHarlemAssaultDailyState? saved = null;
        weekly.HarlemAssault?.TryGetValue(characterId, out saved);
        return NormalizeAssaultState(saved, day);
    }

    public static async Task<LocalHarlemAssaultDailyState> RecordAssaultClearAsync(
        IClient110AdvancedDungeonStore? store,
        string account,
        ushort characterId,
        uint clearedDungeonId,
        DateTimeOffset now,
        CancellationToken token = default)
    {
        var (day, _) = CurrentAssaultDayAndWeekday(now);
        LocalHarlemAssaultDailyState Advance(LocalHarlemAssaultDailyState? prev)
        {
            var cur = NormalizeAssaultState(prev, day);
            if (IsAssaultNormalDungeon(clearedDungeonId))
                return cur with { NormalClears = (byte)Math.Min(byte.MaxValue, cur.NormalClears + 1) };
            if (IsAssaultHiddenDungeon(clearedDungeonId))
                return cur with { HiddenClears = (byte)Math.Min(byte.MaxValue, cur.HiddenClears + 1) };
            return cur;
        }

        if (string.IsNullOrWhiteSpace(account) || characterId == 0)
            return Advance(null);
        if (store is null)
        {
            return AssaultFallbackStates.AddOrUpdate(
                (account, characterId),
                _ => Advance(null),
                (_, prev) => Advance(prev));
        }

        var updated = await store.MutateWeeklyAsync(
            account,
            weekly =>
            {
                var map = weekly.HarlemAssault ?? ImmutableDictionary<ushort, LocalHarlemAssaultDailyState>.Empty;
                map.TryGetValue(characterId, out var prev);
                return weekly with { HarlemAssault = map.SetItem(characterId, Advance(prev)) };
            },
            token);
        LocalHarlemAssaultDailyState? after = null;
        updated.HarlemAssault?.TryGetValue(characterId, out after);
        return NormalizeAssaultState(after, day);
    }

    public static bool IsSupportedDungeon(uint dungeonId) => IsHarlemNormalDungeon(dungeonId) || IsSuperCelestialRift(dungeonId);

    public static bool IsSuperRiftBoss(uint monsterCode) => monsterCode is
        SuperRiftBossCode1 or SuperRiftBossCode2 or SuperRiftSpecialBossCode;

    /// <summary>
    /// 在入场（或 F10 再次挑战）时，根据客户端请求的 HellMode（EnterDungeonRequest.Field7）与随机 seed，
    /// 应用 95 哈林深渊房间替换、深渊阶段怪物生成、小地图紫色牛头坐标与入场材料扣费配置。
    /// </summary>
    public static LocalDungeonDefinition ApplyEntry(LocalDungeonDefinition definition, byte requestedHellMode, uint seed)
    {
        if (definition.HarlemHell is not { } cfg)
            return definition;

        if (cfg.IsCosmoDungeon)
        {
            var updated = definition;
            if (!cfg.BossPool.IsDefaultOrEmpty && cfg.BossPool.Length == cfg.BossPoolWeights.Length)
            {
                var chosenBoss = PickWeightedRoom(cfg.BossPool, cfg.BossPoolWeights, seed);
                var replacedRooms = updated.Rooms
                    .Select(r => r.X == chosenBoss.X && r.Y == chosenBoss.Y
                        ? chosenBoss with { Gates = r.Gates }
                        : r)
                    .ToImmutableArray();
                var replacedStart = replacedRooms.FirstOrDefault(r => r.X == updated.Start.X && r.Y == updated.Start.Y) ?? updated.Start;
                updated = updated with { Rooms = replacedRooms, Start = replacedStart };
            }

            uint invCount = cfg.RequiredInvitationCount > 0 ? cfg.RequiredInvitationCount : 20u;
            uint stoneCount = cfg.RequiredStoneCount > 0 ? cfg.RequiredStoneCount : 2u;
            string dungeonName = "超·星空裂缝";

            var cost = new LocalMaterialEntryCost(
                InvitationItemId,
                invCount,
                "深渊派对邀请函",
                dungeonName,
                FreePassItemIds: SuperCelestialRiftPassItemIds,
                AlternateMaterialItemIds: [])
            {
                SecondaryMaterialItemId = CelestialStoneItemId,
                SecondaryMaterialCount = stoneCount,
                SecondaryMaterialName = "星空深渊灵石"
            };

            // 超·星空裂缝：(2,1) 为深渊柱房间，(2,0) 为宇宙恶魔 Boss 房
            byte hellX = cfg.SealDoorX != 0xFF ? cfg.SealDoorX : (byte)2;
            byte hellY = cfg.SealDoorY != 0xFF ? cfg.SealDoorY : (byte)1;

            // 保底将超·星空裂缝深渊房与 Boss 房怪物等级抬升至至少 95 级
            var leveledRooms = updated.Rooms
                .Select(r => (r.X == hellX && r.Y == hellY) || (r.X == updated.BossX && r.Y == updated.BossY)
                    ? ElevateRoomMonsterLevels(r, 95)
                    : r)
                .ToImmutableArray();
            var leveledStart = leveledRooms.FirstOrDefault(r => r.X == updated.Start.X && r.Y == updated.Start.Y) ?? updated.Start;

            return updated with
            {
                Rooms = leveledRooms,
                Start = leveledStart,
                ActiveHarlemHellMode = ModeSuperCelestialRift,
                HellRoomX = hellX,
                HellRoomY = hellY,
                HellRoomType = 2,
                MaterialEntryCost = cost
            };
        }

        // 6 大哈林普通地下城：requestedHellMode == 0 表示普通刷图（不开启深渊）
        if (requestedHellMode == 0)
        {
            return definition with
            {
                ActiveHarlemHellMode = ModeNone,
                HellRoomX = null,
                HellRoomY = null,
                HellRoomType = 0
            };
        }

        bool isCelestialRift = requestedHellMode >= 2 && cfg.LegendHellRoom is not null;
        var templateRoom = isCelestialRift ? cfg.LegendHellRoom : cfg.OrdinaryHellRoom;
        if (templateRoom is null || cfg.SealDoorX == 0xFF || cfg.SealDoorY == 0xFF)
            return definition;

        // 哈林 6 图在 110 版本剧情改版后 BasisLevel 被压缩至 84~89 级，深渊怪必须保底 95 级
        byte monsterLevel = ResolveHarlemHellMonsterLevel(definition);
        var hellMonsters = BuildHellPartyMonsters(monsterLevel, isCelestialRift, seed);

        var roomsWithHell = definition.Rooms.Select(r =>
        {
            if (r.X != cfg.SealDoorX || r.Y != cfg.SealDoorY)
                return r;
            var elevatedTemplate = ElevateRoomMonsterLevels(templateRoom, monsterLevel);
            return elevatedTemplate with
            {
                X = r.X,
                Y = r.Y,
                Gates = r.Gates,
                Monsters = elevatedTemplate.Monsters.AddRange(hellMonsters)
            };
        }).ToImmutableArray();
        var startWithHell = roomsWithHell.FirstOrDefault(r => r.X == definition.Start.X && r.Y == definition.Start.Y) ?? definition.Start;

        uint reqInv = cfg.RequiredInvitationCount > 0 ? cfg.RequiredInvitationCount : 15u;
        uint reqStone = isCelestialRift ? (cfg.RequiredStoneCount > 0 ? cfg.RequiredStoneCount : 1u) : 0u;
        string modeName = isCelestialRift ? "星空裂缝" : "哈林深渊派对";

        var materialCost = new LocalMaterialEntryCost(
            InvitationItemId,
            reqInv,
            "深渊派对邀请函",
            modeName,
            FreePassItemIds: isCelestialRift ? CelestialRiftPassItemIds : [],
            AlternateMaterialItemIds: [])
        {
            SecondaryMaterialItemId = reqStone > 0 ? CelestialStoneItemId : 0u,
            SecondaryMaterialCount = reqStone,
            SecondaryMaterialName = reqStone > 0 ? "星空深渊灵石" : ""
        };

        return definition with
        {
            Rooms = roomsWithHell,
            Start = startWithHell,
            ActiveHarlemHellMode = isCelestialRift ? ModeCelestialRift : ModeOrdinaryHell,
            HellRoomX = cfg.SealDoorX,
            HellRoomY = cfg.SealDoorY,
            // 110CN N28 +12 = 1 会触发客户端 <练习> 模式并跳过 ResultUI/C69 结算；普通哈林深渊必须保持 0（星空裂缝为 2）
            HellRoomType = isCelestialRift ? (byte)2 : (byte)0,
            MaterialEntryCost = materialCost
        };
    }

    public const byte MinHarlemHellMonsterLevel = 95;

    private static byte ResolveHarlemHellMonsterLevel(LocalDungeonDefinition definition)
        => (byte)Math.Max((int)MinHarlemHellMonsterLevel, Math.Max((int)definition.BasisLevel, (int)definition.MinimumLevel));

    private static LocalDungeonRoom ElevateRoomMonsterLevels(LocalDungeonRoom room, byte minLevel)
    {
        if (room.Monsters.IsDefaultOrEmpty || !room.Monsters.Any(m => m.Level < minLevel))
            return room;
        return room with
        {
            Monsters = room.Monsters
                .Select(m => m.Level < minLevel ? m with { Level = minLevel } : m)
                .ToImmutableArray()
        };
    }

    private static ImmutableArray<LocalDungeonMonster> BuildHellPartyMonsters(byte level, bool isCelestialRift, uint seed)
    {
        var builder = ImmutableArray.CreateBuilder<LocalDungeonMonster>(8);

        // Phase 1（HellPhase = 1）：从 125..128 组中选取 1 组深渊守卫
        uint[] phase1 = Phase1Groups[(int)(seed % (uint)Phase1Groups.Length)];
        foreach (uint code in phase1)
            builder.Add(new LocalDungeonMonster(code, level, Type: 0, BlocksRoom: true) { HellPhase = 1 });

        // Phase 2（HellPhase = 2）：按权重从 216..218（普通）或 219..224（星空裂缝）中选取深渊怪群
        var pool = isCelestialRift ? LegendPhase2Groups : OrdinaryPhase2Groups;
        uint[] phase2 = PickWeightedCodes(pool, seed >> 3);
        for (int i = 0; i < phase2.Length; i++)
        {
            byte monsterType = i == phase2.Length - 1 ? (byte)2 : (byte)0;
            builder.Add(new LocalDungeonMonster(phase2[i], level, Type: monsterType, BlocksRoom: true) { HellPhase = 2 });
        }

        return builder.ToImmutable();
    }

    private static uint[] PickWeightedCodes((uint[] Codes, uint Weight)[] pool, uint rollSeed)
    {
        ulong total = 0;
        foreach (var (_, w) in pool) total += w;
        ulong pick = total == 0 ? 0 : rollSeed % total;
        foreach (var (codes, w) in pool)
        {
            if (pick < w) return codes;
            pick -= w;
        }
        return pool[^1].Codes;
    }

    private static LocalDungeonRoom PickWeightedRoom(ImmutableArray<LocalDungeonRoom> rooms, ImmutableArray<uint> weights, uint rollSeed)
    {
        ulong total = 0;
        foreach (uint w in weights) total += w;
        ulong pick = total == 0 ? 0 : rollSeed % total;
        for (int i = 0; i < rooms.Length; i++)
        {
            if (pick < weights[i]) return rooms[i];
            pick -= weights[i];
        }
        return rooms[0];
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// 校验运行期经过 ApplyEntry（含房间替换、深渊阶段怪物、门票扣费、难度/剧情经验裁剪）后的
    /// 地下城定义是否严格派生自预准备定义，防止 C39 战斗与掉落结算误报 "not a prepared run definition"。
    /// </summary>
    public static bool MatchesPrepared(LocalDungeonDefinition prepared, LocalDungeonDefinition candidate)
    {
        if (!IsSupportedDungeon(prepared.Id) || prepared.Id != candidate.Id
            || prepared.HarlemHell is not { } cfg || candidate.HarlemHell is null)
            return false;

        if (candidate.Difficulty != prepared.Difficulty && !prepared.SelectableDifficulties.Contains(candidate.Difficulty))
            return false;
        if (prepared.ChallengeStages.IsEmpty
                ? candidate.ChallengeStage != prepared.ChallengeStage
                : !prepared.ChallengeStages.Contains(candidate.ChallengeStage))
            return false;
        if (candidate.StoryExperience != (prepared with { Difficulty = candidate.Difficulty }).ScopeStoryExperience().StoryExperience)
            return false;

        if (candidate.Rooms.Length != prepared.Rooms.Length)
            return false;

        if (cfg.IsCosmoDungeon)
        {
            byte expectedHellX = cfg.SealDoorX != 0xFF ? cfg.SealDoorX : (byte)2;
            byte expectedHellY = cfg.SealDoorY != 0xFF ? cfg.SealDoorY : (byte)1;
            if (candidate.ActiveHarlemHellMode != ModeSuperCelestialRift
                || candidate.HellRoomX != expectedHellX
                || candidate.HellRoomY != expectedHellY
                || candidate.HellRoomType != 2)
                return false;

            uint expectedInv = cfg.RequiredInvitationCount > 0 ? cfg.RequiredInvitationCount : 20u;
            uint expectedStone = cfg.RequiredStoneCount > 0 ? cfg.RequiredStoneCount : 2u;
            if (candidate.MaterialEntryCost is not
                {
                    MaterialItemId: InvitationItemId,
                    SecondaryMaterialItemId: CelestialStoneItemId
                } cost
                || cost.MaterialCount != expectedInv
                || cost.SecondaryMaterialCount != expectedStone)
                return false;

            for (int i = 0; i < prepared.Rooms.Length; i++)
            {
                var pRoom = prepared.Rooms[i];
                var cRoom = candidate.Rooms[i];
                if (cRoom.X != pRoom.X || cRoom.Y != pRoom.Y)
                    return false;
                bool isElevatedRoom = (pRoom.X == expectedHellX && pRoom.Y == expectedHellY)
                    || (pRoom.X == prepared.BossX && pRoom.Y == prepared.BossY);
                var expectedPRoom = isElevatedRoom ? ElevateRoomMonsterLevels(pRoom, MinHarlemHellMonsterLevel) : pRoom;
                if (JsonEquals(expectedPRoom, cRoom))
                    continue;
                if (cfg.BossPool.IsDefaultOrEmpty || !cfg.BossPool.Any(pool =>
                        pool.X == pRoom.X && pool.Y == pRoom.Y
                        && JsonEquals(isElevatedRoom ? ElevateRoomMonsterLevels(pool with { Gates = pRoom.Gates }, MinHarlemHellMonsterLevel) : pool with { Gates = pRoom.Gates }, cRoom)))
                    return false;
            }
        }
        else if (candidate.ActiveHarlemHellMode == ModeNone)
        {
            if (candidate.HellRoomX is not null || candidate.HellRoomY is not null || candidate.HellRoomType != 0)
                return false;
            for (int i = 0; i < prepared.Rooms.Length; i++)
            {
                if (!JsonEquals(prepared.Rooms[i], candidate.Rooms[i]))
                    return false;
            }
        }
        else if (candidate.ActiveHarlemHellMode is ModeOrdinaryHell or ModeCelestialRift)
        {
            bool isCelestial = candidate.ActiveHarlemHellMode == ModeCelestialRift;
            var templateRoom = isCelestial ? cfg.LegendHellRoom : cfg.OrdinaryHellRoom;
            if (templateRoom is null || cfg.SealDoorX == 0xFF || cfg.SealDoorY == 0xFF
                || candidate.HellRoomX != cfg.SealDoorX || candidate.HellRoomY != cfg.SealDoorY
                || candidate.HellRoomType != (isCelestial ? (byte)2 : (byte)0))
                return false;

            byte expectedLevel = ResolveHarlemHellMonsterLevel(prepared);
            for (int i = 0; i < prepared.Rooms.Length; i++)
            {
                var pRoom = prepared.Rooms[i];
                var cRoom = candidate.Rooms[i];
                if (cRoom.X != pRoom.X || cRoom.Y != pRoom.Y)
                    return false;
                if (pRoom.X != cfg.SealDoorX || pRoom.Y != cfg.SealDoorY)
                {
                    if (!JsonEquals(pRoom, cRoom))
                        return false;
                    continue;
                }

                if (!MatchesHellRoom(templateRoom, pRoom, cRoom, expectedLevel, isCelestial))
                    return false;
            }
        }
        else
        {
            return false;
        }

        var expectedStart = candidate.Rooms.FirstOrDefault(r => r.X == prepared.Start.X && r.Y == prepared.Start.Y);
        if (expectedStart is null || !JsonEquals(expectedStart, candidate.Start))
            return false;

        var normalized = candidate with
        {
            Rooms = prepared.Rooms,
            Start = prepared.Start,
            ActiveHarlemHellMode = prepared.ActiveHarlemHellMode,
            HellRoomX = prepared.HellRoomX,
            HellRoomY = prepared.HellRoomY,
            HellRoomType = prepared.HellRoomType,
            MaterialEntryCost = prepared.MaterialEntryCost,
            Difficulty = prepared.Difficulty,
            ChallengeStage = prepared.ChallengeStage,
            StoryExperience = prepared.StoryExperience
        };
        return JsonEquals(prepared, normalized);
    }

    private static bool MatchesHellRoom(
        LocalDungeonRoom templateRoom,
        LocalDungeonRoom preparedRoom,
        LocalDungeonRoom candidateRoom,
        byte expectedLevel,
        bool isCelestial)
    {
        int baseCount = templateRoom.Monsters.Length;
        if (candidateRoom.Monsters.Length <= baseCount)
            return false;

        var candidateBase = candidateRoom with { Monsters = candidateRoom.Monsters.Take(baseCount).ToImmutableArray() };
        var expectedBase = ElevateRoomMonsterLevels(templateRoom, expectedLevel) with { X = preparedRoom.X, Y = preparedRoom.Y, Gates = preparedRoom.Gates };
        if (!JsonEquals(expectedBase, candidateBase))
            return false;

        var added = candidateRoom.Monsters.Skip(baseCount).ToArray();
        var phase1Codes = added.Where(m => m.HellPhase == 1).Select(m => m.Code).ToArray();
        var phase2Monsters = added.Where(m => m.HellPhase == 2).ToArray();
        if (phase1Codes.Length + phase2Monsters.Length != added.Length)
            return false;
        if (added.Any(m => m.Level != expectedLevel || !m.BlocksRoom))
            return false;
        if (!Phase1Groups.Any(g => g.SequenceEqual(phase1Codes)))
            return false;

        var phase2Codes = phase2Monsters.Select(m => m.Code).ToArray();
        var phase2Pool = isCelestial ? LegendPhase2Groups : OrdinaryPhase2Groups;
        return phase2Pool.Any(entry => entry.Codes.SequenceEqual(phase2Codes));
    }

    private static bool JsonEquals<T>(T left, T right)
        => JsonElement.DeepEquals(
            JsonSerializer.SerializeToElement(left, Json),
            JsonSerializer.SerializeToElement(right, Json));
}
