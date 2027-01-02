using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>
/// 110CN 三档等级（95 / 100 / 110）、五档渐进开放阶段定义。
/// 默认值始终为 <see cref="Cap110Full"/>，对既有测试与未显式配置环境保持 100% 向后兼容。
/// </summary>
public enum LocalContentPhase
{
    Cap95 = 1,
    Cap100 = 2,
    Cap110Basic = 3,
    Cap110Legion = 4,
    Cap110Full = 5
}

/// <summary>
/// 五档渐进开放的单一规则裁决源：统一管控等级上限、频道放行、副本门禁、N108 活动开关与任务准入。
/// </summary>
public static class LocalContentPhaseRules
{
    public const byte MinimumSupportedLevelCap = 85;

    private static readonly ImmutableHashSet<int> Phase3NormalGates = [324, 326, 327, 329];
    private static readonly ImmutableHashSet<int> Phase3AdvancedGates = [323, 325, 328, 336, 340, 346];
    private static readonly ImmutableHashSet<int> Phase4LegionGates = [330, 339, 347, 355];
    private static readonly ImmutableHashSet<int> Phase5SeonGates = [198, 118, 119, 352, 353, 354, 356, 357, 358, 359, 372];

    private static readonly ImmutableHashSet<uint> Phase3DungeonIds =
    [
        // 110 级 8 大普通/英豪白图及升级白图（含 PVF 最低等级 100 级的图）
        100002950u, 100002951u, 100002952u, 100002953u, 100002975u, 100003025u, 100002976u,
        100002964u, 100002974u, 100002965u, 100002969u, 100002980u, 100002981u,
        100002676u, 400001567u, 400001565u, 400001566u, 100002982u, 100002983u,
        100002962u, 100002963u, 100002705u, 100002706u, 100002977u, 100002978u, 100002979u,
        // 110 初期高级本：毁坏的寂静城、机械七战神、贵族机要暮色、风暴逆鳞
        100002627u, 400001561u, 400001392u, 100003315u,
        100003220u, 100003221u, 100003294u, 100003295u, 100003296u, 100003297u, 400002192u, 400002193u
    ];

    private static readonly ImmutableHashSet<uint> Phase4DungeonIds =
    [
        // 伊斯大陆、机械崛起：开战（巴卡妮）、次元回廊、代号：盖波加
        100002985u, 100002986u, 100002987u, 100002988u, 100003223u,
        100003219u,
        100003180u, 100003185u, 100003190u, 100003195u, 100003200u, 100003213u,
        100003321u, 100003322u, 100003323u, 100003324u, 100003325u, 100003420u
    ];

    private static readonly ImmutableHashSet<uint> Phase5DungeonIds =
    [
        // 神界白图、白云溪谷、索利达里斯、均衡仲裁者、未知之森、幽暗岛
        100003306u, 100003307u, 100003308u, 100003309u, 100003310u, 100003311u,
        100003312u, 100003318u, 100003305u, 100003395u, 100003392u, 100003393u,
        100003431u, 100003432u, 100003433u, 100003434u
    ];

    private static readonly ImmutableHashSet<ushort> Phase5EventIds = [640, 642, 2666, 826];
    private static readonly ImmutableHashSet<ushort> Phase4EventIds = [776, 641, 621];
    private static readonly ImmutableHashSet<ushort> Phase3EventIds =
    [
        368, 851, 518, 2701, 2660, 2699, 4163, 10014, 2520,
        // 110 仲夏抽奖(2599)、2023/2024 节日材料兑换(2687)、赛丽亚房间110周常猫(2514)
        2599, 2687, 2514,
        // 2023/2024 110级城镇节日 NPC、噩梦回廊(2692)与耕耘/夏日/金秋/新春活动开关
        2535, 2691, 2692, 2677, 2682, 428, 4123, 349, 389, 2696, 2693, 426, 10006, 2505, 2506, 2631
    ];
    // 100 级起开放的活动：安徒恩Lv100(181)、希洛克(462)、奥兹玛(482)、国服周任务(2548)、2021新春收集箱/狂欢(2554/2284)
    // 三大经典 UI 活动(2370每日签到/313累积在线/2208每周奔跑)、花篮NPC(2156/2532)与命运的抉择Ⅱ(4171)在 Cap95 起开放（由各阶段 PVF 提供匹配奖励）
    private static readonly ImmutableHashSet<ushort> Phase2EventIds = [181, 462, 482, 2548, 2554, 2284];

    public static LocalContentPhase Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return LocalContentPhase.Cap110Full;
        return value.Trim().ToLowerInvariant() switch
        {
            "cap95" or "95" or "phase1" => LocalContentPhase.Cap95,
            "cap100" or "100" or "phase2" => LocalContentPhase.Cap100,
            "cap110basic" or "110basic" or "phase3" => LocalContentPhase.Cap110Basic,
            "cap110legion" or "110legion" or "phase4" => LocalContentPhase.Cap110Legion,
            "cap110full" or "110full" or "phase5" => LocalContentPhase.Cap110Full,
            _ => throw new InvalidOperationException(
                $"Gameplay:ContentPhase '{value}' 无效，允许值：Cap95、Cap100、Cap110Basic、Cap110Legion、Cap110Full。")
        };
    }

    public static byte MaxLevel(LocalContentPhase phase) => phase switch
    {
        LocalContentPhase.Cap95 => 95,
        LocalContentPhase.Cap100 => 100,
        _ => 110
    };

    public static string DisplayName(LocalContentPhase phase) => phase switch
    {
        LocalContentPhase.Cap95 => "95级版本",
        LocalContentPhase.Cap100 => "100级版本",
        LocalContentPhase.Cap110Basic => "110级初期版本",
        LocalContentPhase.Cap110Legion => "110级军团版本",
        LocalContentPhase.Cap110Full => "110级完整版本",
        _ => phase.ToString()
    };

    public static LocalContentPhase RequiredPhaseForChannel(ushort channelId) => channelId switch
    {
        // Phase 5 (110 完整版 / 神界): 巴卡尔(82)、未知之森(87)、幽暗岛(91)、神界高级地区(17)
        82 or 87 or 91 or 17 => LocalContentPhase.Cap110Full,
        // Phase 4 (110 军团版): 伊斯大陆(81)、机械崛起：开战(83)、次元回廊(84)、代号：盖波加(88)
        81 or 83 or 84 or 88 => LocalContentPhase.Cap110Legion,
        // Phase 3 (110 初期版): 瓦哈伊特地区(16)、贵族机要(80)
        16 or 80 => LocalContentPhase.Cap110Basic,
        // Phase 2 (100 级版): 安徒恩Lv100(23)、洞察(63)、希洛克(67/68)、未央(69)、冥域(71)、流放(72)、黑鸦(73)、启示(74)、永恒(75)、奥兹玛(76/78)
        23 or 63 or 67 or 68 or 69 or 71 or 72 or 73 or 74 or 75 or 76 or 78 => LocalContentPhase.Cap100,
        // 其余（普通地区、交易、决斗、卢克32、超时空45、普雷50、五陵52、魔界大战54）在 Phase 1 (Cap95) 即可开放
        _ => LocalContentPhase.Cap95
    };

    public static bool IsChannelAllowed(LocalContentPhase phase, ushort channelId)
        => phase >= RequiredPhaseForChannel(channelId);

    public static LocalContentPhase RequiredPhaseForTown(ushort townId) => townId switch
    {
        // Phase 5 (110 完整版 / 神界): 巴卡尔化天门、记忆图书馆、晴烟、晴烟飞艇/圣者之鸣号、均衡仲裁者、白云溪谷、幽暗岛、监视者村庄、未知之林
        152 or 157 or 166 or 168 or 169 or 174 or 175 or 177 or 178 or 181 or 182 or 183 => LocalContentPhase.Cap110Full,
        // Phase 4 (110 军团版): 伊斯大陆、临时营地、次元回廊、机械崛起开战、盖波加巴斯提恩
        146 or 156 or 160 or 161 or 170 or 176 => LocalContentPhase.Cap110Legion,
        // Phase 3 (110 初期版): 西陵诸岛、瓦哈伊特、纳门洛斯、贵族机要、圣域边界、地下城与生活小镇、风暴逆鳞
        137 or 139 or 140 or 141 or 143 or 150 or 162 => LocalContentPhase.Cap110Basic,
        // Phase 2 (100 级版): 永恒大陆、比拉谢尔、艾尔罗斯、切斯特、洞察、希洛克、黑鸦、雷米迪亚、夏特利、奥兹玛、未央幻境
        47 or 76 or 78 or 79 or 80 or 81 or 83 or 85 or 89 or 92 or 93 or 94 or 97 or 98 or 125 or 126 => LocalContentPhase.Cap100,
        _ => LocalContentPhase.Cap95
    };

    public static bool IsTownAllowed(LocalContentPhase phase, ushort townId, out string? reason)
    {
        var required = RequiredPhaseForTown(townId);
        if (phase >= required)
        {
            reason = null;
            return true;
        }
        reason = $"当前服务器处于【{DisplayName(phase)}】，该区域将于【{DisplayName(required)}】开放。";
        return false;
    }

    public static LocalContentPhase RequiredPhaseForDungeon(int gate, uint dungeonId, byte minimumLevel = 0)
    {
        // 1. 优先按显式副本 ID 判定（处理同一 Gate 共享多个阶段副本的情况，如 Gate 350 共享风暴逆鳞与均衡仲裁者）
        if (Phase5DungeonIds.Contains(dungeonId))
            return LocalContentPhase.Cap110Full;
        if (Phase4DungeonIds.Contains(dungeonId))
            return LocalContentPhase.Cap110Legion;
        if (Phase3DungeonIds.Contains(dungeonId) || dungeonId is >= 400001974u and <= 400002065u)
            return LocalContentPhase.Cap110Basic;

        // 2. 再按显式门禁 Gate 判定
        if (Phase5SeonGates.Contains(gate) || gate is 350 or 351)
            return LocalContentPhase.Cap110Full;
        if (Phase4LegionGates.Contains(gate))
            return LocalContentPhase.Cap110Legion;
        if (Phase3NormalGates.Contains(gate) || Phase3AdvancedGates.Contains(gate))
            return LocalContentPhase.Cap110Basic;

        // 3. 100 级专属副本与门禁（含 PVF 最低等级标为 95 的根特皇宫、17 级可进的艾尔文泪湖）
        if (gate is 182 or 183 or 184 or 163
            || gate == LocalRubyCurse.Gate
            || gate == LocalAbaddonRules.Gate
            || gate == LocalWatcherRules.Gate
            || LocalFarmingDungeonRules.Supported(dungeonId)
            || dungeonId == LocalWisdomRules.Dungeon
            || LocalWatcherRules.Supported(dungeonId)
            || LocalAbaddonRules.Supported(dungeonId)
            || dungeonId == 100003126u) // 艾尔文泪湖
            return LocalContentPhase.Cap100;

        // 4. 兜底按 PVF 最低等级边界兜底
        if (minimumLevel > 100)
            return LocalContentPhase.Cap110Basic;
        if (minimumLevel > 95)
            return LocalContentPhase.Cap100;

        return LocalContentPhase.Cap95;
    }

    public static bool IsDungeonAllowed(LocalContentPhase phase, int gate, uint dungeonId, byte minimumLevel, out string? reason)
    {
        var required = RequiredPhaseForDungeon(gate, dungeonId, minimumLevel);
        if (phase >= required)
        {
            reason = null;
            return true;
        }
        reason = $"当前服务器处于【{DisplayName(phase)}】，该地下城将于【{DisplayName(required)}】开放。";
        return false;
    }

    public static LocalContentPhase RequiredPhaseForEvent(ushort eventId)
    {
        if (Phase5EventIds.Contains(eventId))
            return LocalContentPhase.Cap110Full;
        if (Phase4EventIds.Contains(eventId))
            return LocalContentPhase.Cap110Legion;
        if (Phase3EventIds.Contains(eventId))
            return LocalContentPhase.Cap110Basic;
        if (Phase2EventIds.Contains(eventId))
            return LocalContentPhase.Cap100;
        return LocalContentPhase.Cap95;
    }

    public static bool IsEventAllowed(LocalContentPhase phase, ushort eventId)
        => phase >= RequiredPhaseForEvent(eventId);

    public static LocalContentPhase RequiredPhaseForCashOffer(uint commodity) => commodity switch
    {
        // 110 级神界/2023/2024 礼包与礼袋（仲裁者盟约、2024战令通行券、2024新春含弓箭手预约、2023耕耘/夏日/金秋、每周/每月仲裁者礼袋）
        106575u or 106576u or 106595u
            or 106596u or 106599u or 106600u
            or 108807u or 108808u or 108809u or 108810u or 108811u or 108812u
            or 109001u or 109002u or 109003u or 109004u
            or 106591u or 106592u => LocalContentPhase.Cap110Basic,
        _ => LocalContentPhase.Cap95
    };

    public static bool IsCashOfferAllowed(LocalContentPhase phase, uint commodity, out string? reason)
    {
        var required = RequiredPhaseForCashOffer(commodity);
        if (phase >= required)
        {
            reason = null;
            return true;
        }
        reason = $"当前服务器处于【{DisplayName(phase)}】，该礼包将于【{DisplayName(required)}】开放购买。";
        return false;
    }

    public static IReadOnlyList<ushort> FilterEvents(LocalContentPhase phase, IEnumerable<ushort> eventIds)
    {
        var list = new List<ushort>();
        foreach (ushort id in eventIds)
        {
            if (IsEventAllowed(phase, id))
                list.Add(id);
        }
        return list;
    }

    public static bool IsQuestAllowed(LocalContentPhase phase, LocalQuestDefinition quest, byte effectiveMaxLevel)
    {
        if (quest.MinimumLevel > effectiveMaxLevel)
            return false;
        if (phase < LocalContentPhase.Cap100 && quest.AwakeningAward is { Stage: >= 3 })
            return false;
        return true;
    }
}
