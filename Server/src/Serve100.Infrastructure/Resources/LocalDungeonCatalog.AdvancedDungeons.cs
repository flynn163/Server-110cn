using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal const int ElvenmereGate = 163;
    internal const uint ElvenmereDungeonId = 100003126u;
    internal const int MeisterLaboratoryGate = 323;
    internal const int NoblesseCodeGate = 325;
    internal const int DestroyedCastleOfDeadGate = 328;
    internal const int StormWrathGate = 340;
    internal const int NoblesseCodeSemiraidGate = 346;
    internal const int ArbitratorGate = 350;
    internal const int CodeNameGaeBolgGate = 355;
    internal const int WhiteCloudValleyGate = 356;
    internal const int SolidarisGate = 357;
    internal const int UnknownForestGate = 358;

    private static readonly uint[] UnknownForestRoutes = [100003392u, 100003393u];
    private static readonly ImmutableArray<uint?> NoblesseOriginalChannel80Fame = [16880u, 23788u, 27483u, null, null];

    private static readonly uint[] StormWrathWeeklyRoutes = [100003221u, 100003220u, 100003294u];
    private static readonly uint[] StormWrathNormalRoutes = [100003295u, 100003296u, 100003297u];
    public const uint DefaultClient110StormCastleAdventureFame = 47624u;
    private static readonly uint[] StormCastleRoutes = [400002192u, 400002193u];
    private static readonly uint[] StormGuideDungeonIds = [..StormWrathWeeklyRoutes, ..StormWrathNormalRoutes, ..StormCastleRoutes];
    internal static bool IsStormWrathDungeon(uint id) => StormWrathWeeklyRoutes.Contains(id) || StormWrathNormalRoutes.Contains(id);
    internal static bool IsStormCastleDungeon(uint id) => StormCastleRoutes.Contains(id);

    internal static readonly uint[] NoblesseCodeBoardDungeonIds =
    [
        // P0 泽尔 (8)
        400001974u, 400001979u, 400001991u, 400001992u, 400001993u, 400002003u, 400002004u, 400002005u,
        // P1 洛克伦 (8)
        400001975u, 400001982u, 400001983u, 400001994u, 400001995u, 400001996u, 400002006u, 400002008u,
        // P2 治安局 (9)
        400001976u, 400001985u, 400001986u, 400001997u, 400001998u, 400001999u, 400002009u, 400002065u, 400002011u,
        // P3 雪原 (9)
        400001977u, 400001988u, 400001989u, 400002000u, 400002001u, 400002002u, 400002012u, 400002013u, 400002014u,
        // P4 昆法特最终领主 (1)
        400001978u
    ];

    private static readonly (int Gate, uint[] DungeonIds)[] Client110AdvancedDungeonGateMap =
    [
        // 艾尔文泪湖（Town 38 Area 7, Gate 163）: 100 层单人爬塔副本
        (ElvenmereGate, [ElvenmereDungeonId]),
        // 机械七战神实验室（Town 140 Area 2, Gate 323）: 1阶段 + 2阶段
        (MeisterLaboratoryGate, [400001561u, 400001392u]),
        // 贵族机要原版 4 人棋盘（ch80, Town 141, Gate 325）: 全 35 张棋盘副本
        (NoblesseCodeGate, NoblesseCodeBoardDungeonIds),
        // 毁坏的寂静城（Gate 328）
        (DestroyedCastleOfDeadGate, [100002627u]),
        // 风暴逆鳞（Town 162, Gate 340）
        (StormWrathGate, StormGuideDungeonIds),
        // 贵族机要：暮色（Town 137 Area 1, Gate 346）
        (NoblesseCodeSemiraidGate, [100003315u]),
        // 均衡仲裁者（Town 174, Gate 350）：核心深渊 + 同门共享风暴逆鳞
        (ArbitratorGate, [100003305u, 100003395u, ..StormGuideDungeonIds]),
        // 代号：盖波加（ch88, Town 170, Gate 355）：F1..F4 + 汇总/备用图
        (CodeNameGaeBolgGate, [100003322u, 100003323u, 100003324u, 100003325u, 100003321u, 100003420u]),
        // 白云溪谷（Town 168 Area 5, Gate 356）
        (WhiteCloudValleyGate, [100003312u]),
        // 索利达里斯（Town 168 Area 7, Gate 357）
        (SolidarisGate, [100003318u]),
        // 未知之森（ch87, Town 183 Area 2, 逻辑 Gate 358）: 未知之林 (100003392) + 隐秘之林 (100003393)
        (UnknownForestGate, [100003392u, 100003393u]),
        // 普通频道原生城镇门共享高级本权限（避免门口先发 C15(0) 落入原生 Gate 后再进高级本被拒）
        (336, [400001561u, 400001392u]), // Town 140/2 纳门洛斯原生门 <-> 机械七战神
        (326, [100002627u]),             // Town 22/2 寂静城原生门 <-> 毁坏的寂静城
        (329, [100003315u]),             // Town 137/1 贵族机要原生门 <-> 贵族机要：暮色
        (352, [100003312u]),             // Town 168/5 白云溪谷原生门 <-> 白云溪谷
        (354, [100003318u]),             // Town 168/7 索利达里斯原生门 <-> 索利达里斯
        (351, [100003305u, 100003395u])  // WM 351 晴烟灯塔 <-> 均衡仲裁者
    ];

    // 部分高级本按频道处理资格，在构建运行定义时会把最低入场等级改为 1。
    // 保留注册表中的满级路线，排除可从 17 级进入的艾尔文泪湖。
    internal static readonly ImmutableHashSet<uint> Client110EndgameDungeonIds =
        Client110AdvancedDungeonGateMap.SelectMany(row => row.DungeonIds).Where(id => id != ElvenmereDungeonId).ToImmutableHashSet();

    internal const uint GaeBolgF4DungeonId = 100003325u;
    internal const uint ArbitratorDungeonId = LocalDungeonCombatRules.ArbitratorDungeonId;

    private (ImmutableDictionary<int, ImmutableDictionary<uint, LocalDungeonDefinition>> ByGate, LocalDungeonDefinition? GaeBolgF4Phase4, ImmutableArray<LocalDungeonDefinition> ArbitratorVariants) PrepareAdvancedDungeons(
        ResourceIndex dungeons,
        ResourceIndex maps,
        ResourceIndex monsters,
        LocalMonsterObjectTypes objectTypes,
        int scriptBudget)
    {
        // 解析 etc/hellparty.etc 中均衡仲裁者深渊柱所需怪物组（Phase1 领主 239..242 + Phase2 掉落天平假人 236）。
        var arbitratorHellGroups = ParseArbitratorHellGroups(monsters, scriptBudget);
        // 解析 etc/freepassitem.etc 中均衡仲裁者与风暴逆鳞（普通）的全量官方通行证与免疲劳/无限制标记。
        var abyssFreePasses = LoadClient110AbyssFreePasses(scriptBudget);
        IReadOnlyDictionary<uint, ImmutableArray<uint?>> specialFame = ImmutableDictionary<uint, ImmutableArray<uint?>>.Empty;
        try
        {
            string fameText = resources.ReadText(Client110DungeonFamePath, scriptBudget);
            var fameTargets = StormGuideDungeonIds
                .Append(ArbitratorDungeonId)
                .Append(100003315u) // 贵族机要：暮色
                .Append(100002627u) // 毁坏的寂静城
                .Append(400001561u) // 机械七战神 1 阶段
                .Append(400001392u) // 机械七战神 2 阶段
                .Append(100003312u) // 白云溪谷
                .Append(100003318u) // 索利达里斯
                .Append(100003322u) // 代号：盖波加
                .Append(100003392u) // 未知之林
                .Append(100003393u) // 隐秘之林
                .ToHashSet();
            specialFame = ReadClient110DungeonFame(fameText, fameTargets);
        }
        catch (FileNotFoundException)
        {
            // Some partial PVFs omit the 110CN fame table.
        }

        // 多门共享副本（如风暴逆鳞同时挂于 Gate 340 与 Gate 350）只解析一次以缩短冷启动耗时。
        var parsedCache = new Dictionary<uint, LocalDungeonDefinition?>();
        var byGate = ImmutableDictionary.CreateBuilder<int, ImmutableDictionary<uint, LocalDungeonDefinition>>();

        foreach (var (gate, dungeonIds) in Client110AdvancedDungeonGateMap)
        {
            var gateBuilder = ImmutableDictionary.CreateBuilder<uint, LocalDungeonDefinition>();
            foreach (uint id in dungeonIds)
            {
                if (!parsedCache.TryGetValue(id, out var bound))
                {
                    bound = TryParseAdvancedDungeon(id, dungeons, maps, monsters, objectTypes, scriptBudget, mazeIndex: 0, arbitratorHellGroups, abyssFreePasses);
                    if (bound is not null)
                        bound = BindSpecialGuideDungeon(bound, specialFame);
                    parsedCache[id] = bound;
                }

                if (bound is not null)
                    gateBuilder[id] = bound;
            }

            if (gateBuilder.Count > 0)
                byGate[gate] = gateBuilder.ToImmutable();
        }

        // 代号：盖波加 F4 (100003325) PVF 配置 [difficulty maze] 0 0 0 1 1：
        // 1~3 阶段 (difficulty 0..2) 走 Maze 0 (1x2 吉赛尔·罗根)，4 阶段 (difficulty 3..4) 走 Maze 1 (4x2 盖波加四面本体)。
        var gaeBolgF4Phase4 = TryParseAdvancedDungeon(GaeBolgF4DungeonId, dungeons, maps, monsters, objectTypes, scriptBudget, mazeIndex: 1, arbitratorHellGroups, abyssFreePasses);

        // 均衡仲裁者 (100003305) 原生配置 4 个随机迷宫（Maze 0..3 -> 地图 100008762..100008765，对应 4 位仲裁者领主）。
        var arbitratorBuilder = ImmutableArray.CreateBuilder<LocalDungeonDefinition>(4);
        if (parsedCache.TryGetValue(ArbitratorDungeonId, out var arbMaze0) && arbMaze0 is not null)
            arbitratorBuilder.Add(arbMaze0);
        for (int maze = 1; maze < 4; maze++)
        {
            var variant = TryParseAdvancedDungeon(ArbitratorDungeonId, dungeons, maps, monsters, objectTypes, scriptBudget, mazeIndex: maze, arbitratorHellGroups, abyssFreePasses);
            if (variant is not null)
                arbitratorBuilder.Add(BindSpecialGuideDungeon(variant, specialFame));
        }

        return (byGate.ToImmutable(), gaeBolgF4Phase4, arbitratorBuilder.ToImmutable());
    }

    private static uint[]? GuideDifficultyRoutes(uint id) => id switch
    {
        100003221u or 100003220u or 100003294u => StormWrathWeeklyRoutes,
        100003295u or 100003296u or 100003297u => StormWrathNormalRoutes,
        400002192u or 400002193u => StormCastleRoutes,
        _ => null
    };

    private LocalDungeonDefinition BindSpecialGuideDungeon(
        LocalDungeonDefinition definition, IReadOnlyDictionary<uint, ImmutableArray<uint?>> fameByDungeon)
    {
        if (GuideDifficultyRoutes(definition.Id) is {} routes)
        {
            int slot = Array.IndexOf(routes, definition.Id);
            var fame = fameByDungeon.GetValueOrDefault(definition.Id);
            // The Castle Adventure dungeon uses the server's variable fame row.
            // The client lookup returns 999999 while that row is missing.
            if (!fame.IsDefault && definition.Id == StormWrathNormalRoutes[0] && fame[0] is null)
                fame = fame.SetItem(0, 0);
            if (definition.Id == StormCastleRoutes[1])
                fame = [null, client110StormCastleAdventureFame ?? DefaultClient110StormCastleAdventureFame, null, null, null];
            return definition with
            {
                Difficulty = (byte)slot,
                SelectableDifficulties = [(byte)slot],
                Client110FameByDifficulty = fame
            };
        }
        if (definition.Id == ElvenmereDungeonId)
        {
            return definition with
            {
                MinimumLevel = 17,
                Difficulty = 2,
                SelectableDifficulties = [2],
                EntryFatigueCost = 0,
                RoomFatigueCost = 0,
                DisableDrops = true,
                DisableClearReward = true,
                DisableExperience = true,
                UsesOrdinaryRewards = false,
                UsesOrdinaryMonsterDrops = false,
                ExperienceMultiplier = 0,
                MaximumPartyMembers = 1
            };
        }
        if (definition.Id is >= 400001974u and <= 400002065u)
            return definition with { Client110FameByDifficulty = NoblesseOriginalChannel80Fame };
        if (definition.Id is 100003323u or 100003324u or 100003325u)
        {
            var gaeBolgFame = fameByDungeon.GetValueOrDefault(100003322u);
            return gaeBolgFame.IsDefault ? definition : definition with { Client110FameByDifficulty = gaeBolgFame };
        }
        if (fameByDungeon.TryGetValue(definition.Id, out var boundFame) && !boundFame.IsDefault)
            return definition with { Client110FameByDifficulty = boundFame };
        return definition;
    }

    private Dictionary<int, (uint Code, byte Type)[]> ParseArbitratorHellGroups(ResourceIndex monsters, int scriptBudget)
    {
        var groups = new Dictionary<int, (uint Code, byte Type)[]>();
        try
        {
            string hell = resources.ReadText("etc/hellparty.etc", scriptBudget);
            foreach (Match block in Matches(hell, @"^\[group index\]\s*(\d+)\s*^\[group\]\s*`A`\s*(.*?)^\[/group\]"))
            {
                int groupId = int.Parse(block.Groups[1].Value);
                long[] values = Numbers(block.Groups[2].Value);
                if (values.Length == 0 || values.Length % 2 != 0)
                    continue;
                var entries = new (uint Code, byte Type)[values.Length / 2];
                bool valid = true;
                for (int i = 0; i < entries.Length; i++)
                {
                    long rawCode = values[i * 2];
                    long rawType = values[i * 2 + 1];
                    if (rawCode <= 0 || rawCode > uint.MaxValue || rawType is < 0 or > 3 || !monsters.Entries.ContainsKey((uint)rawCode))
                    {
                        valid = false;
                        break;
                    }
                    entries[i] = ((uint)rawCode, (byte)rawType);
                }
                if (valid)
                    groups[groupId] = entries;
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or OverflowException)
        {
            // 非 110CN 或缺少 hellparty.etc 时降级为空，不阻断宿主启动。
        }
        return groups;
    }

    private static LocalDungeonDefinition AttachArbitratorHellParty(
        LocalDungeonDefinition definition,
        Func<uint, string> readMap,
        IReadOnlyDictionary<int, (uint Code, byte Type)[]> hellGroups)
    {
        if (definition.Id != ArbitratorDungeonId || hellGroups.Count == 0)
            return definition;

        var bossRoom = definition.Rooms.FirstOrDefault(r => r.X == definition.BossX && r.Y == definition.BossY);
        if (bossRoom is null)
            return definition;

        string mapText = readMap(bossRoom.MapId);
        string specialBlock = Block(mapText, "special passive object");
        if (string.IsNullOrEmpty(specialBlock) || !specialBlock.Contains("`[hellparty]`", StringComparison.Ordinal))
            return definition;

        long[] triples = Numbers(specialBlock.Split("`[hellparty]`", StringSplitOptions.None)[1].Split('`')[0]);
        if (triples.Length < 3 || triples.Length % 3 != 0)
            return definition;

        // 每个三元组为 (groupId, weight, hellPhase)，按 phase 升序附加（Phase1 领主 Type0 + Phase2 109016039 掉落天平假人 Type3）。
        var phaseEntries = triples.Chunk(3)
            .Select(t => (GroupId: (int)t[0], Weight: t[1], Phase: (ushort)t[2]))
            .Where(t => t.Phase is 1 or 2 && t.Weight > 0 && hellGroups.ContainsKey(t.GroupId))
            .OrderBy(t => t.Phase)
            .ToArray();
        if (phaseEntries.Length == 0)
            return definition;

        var actors = bossRoom.Monsters.ToBuilder();
        var hashInput = new StringBuilder(definition.ResourceHash).Append("\nArbitratorHellParty/v1");
        foreach (var entry in phaseEntries)
        {
            foreach (var (code, rawType) in hellGroups[entry.GroupId])
            {
                byte monsterType = entry.Phase == 2 && code == LocalDungeonCombatRules.ArbitratorDropDummyCode
                    ? (byte)3
                    : rawType == 3 ? (byte)3 : (byte)0;
                actors.Add(new LocalDungeonMonster(code, 140, monsterType, BlocksRoom: true) { HellPhase = entry.Phase });
                hashInput.Append('\n').Append(entry.Phase).Append(':').Append(code).Append(':').Append(monsterType);
            }
        }

        var updatedBoss = bossRoom with { Monsters = actors.ToImmutable() };
        var updatedRooms = definition.Rooms
            .Select(r => r.X == updatedBoss.X && r.Y == updatedBoss.Y ? updatedBoss : r)
            .ToImmutableArray();
        var updatedStart = definition.Start.X == updatedBoss.X && definition.Start.Y == updatedBoss.Y ? updatedBoss : definition.Start;
        string updatedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput.ToString())));
        return definition with { Rooms = updatedRooms, Start = updatedStart, ResourceHash = updatedHash };
    }

    /// <summary>
    /// 补齐 110CN 高级地下城脚本传送拓扑（PVF 未在 [warp] 段显式声明，但客户端通过飞空艇/传送石碑发 C45 跨房）：
    /// 1) 索利达里斯 (100003318)：27 房通过飞空艇航线选岛跨格移动，补齐通配目的地 Warp（仍受当前房清怪约束）；
    /// 2) 毁坏的寂静城 (100002627)：底排 4 精英传送房 (0..3, 4) 与主图无普通双向门，补齐进出双向 Warp。
    /// </summary>
    private static LocalDungeonDefinition AttachAdvancedDungeonWarps(LocalDungeonDefinition definition)
    {
        if (definition.Id is not (100003318u or 100002627u) || definition.Rooms.IsDefaultOrEmpty)
            return definition;

        var existing = definition.Warps.IsDefaultOrEmpty
            ? new HashSet<LocalDungeonWarp>()
            : new HashSet<LocalDungeonWarp>(definition.Warps);
        var added = ImmutableArray.CreateBuilder<LocalDungeonWarp>();
        if (!definition.Warps.IsDefaultOrEmpty)
            added.AddRange(definition.Warps);

        void AddWarp(LocalDungeonWarp warp)
        {
            if (existing.Add(warp))
                added.Add(warp);
        }

        if (definition.Id == 100003318u)
        {
            foreach (var room in definition.Rooms)
                AddWarp(new LocalDungeonWarp(byte.MaxValue, byte.MaxValue, room.X, room.Y));
        }
        else if (definition.Id == 100002627u)
        {
            var specialRooms = definition.Rooms.Where(r => r.Y == 4).ToArray();
            var mainRooms = definition.Rooms.Where(r => r.Y < 4).ToArray();
            foreach (var special in specialRooms)
            {
                AddWarp(new LocalDungeonWarp(byte.MaxValue, byte.MaxValue, special.X, special.Y));
                foreach (var main in mainRooms)
                    AddWarp(new LocalDungeonWarp(special.X, special.Y, main.X, main.Y));
            }
        }

        if (added.Count == (definition.Warps.IsDefault ? 0 : definition.Warps.Length))
            return definition;

        var hashInput = new StringBuilder(definition.ResourceHash).Append("\nAdvancedDungeonWarps/v1");
        foreach (var w in added)
            hashInput.Append('\n').Append(w.SourceX).Append(',').Append(w.SourceY).Append("->").Append(w.DestinationX).Append(',').Append(w.DestinationY);
        string updatedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput.ToString())));
        return definition with { Warps = added.ToImmutable(), ResourceHash = updatedHash };
    }

    private LocalDungeonDefinition? TryParseAdvancedDungeon(
        uint id,
        ResourceIndex dungeons,
        ResourceIndex maps,
        ResourceIndex monsters,
        LocalMonsterObjectTypes objectTypes,
        int scriptBudget,
        int mazeIndex = 0,
        IReadOnlyDictionary<int, (uint Code, byte Type)[]>? arbitratorHellGroups = null,
        Client110AbyssFreePasses? abyssFreePasses = null)
    {
        if (!dungeons.Entries.TryGetValue(id, out var dgnPath))
            return null;

        try
        {
            string ReadMap(uint mapId) => maps.Entries.TryGetValue(mapId, out var mapPath)
                ? resources.ReadText(mapPath, scriptBudget)
                : throw new InvalidDataException($"Advanced dungeon map {mapId} is missing");

            string dgnText = NormalizeBakalGreedGrid(resources.ReadText(dgnPath, scriptBudget));
            var parsed = ParseDefinition(
                id,
                dgnText,
                ReadMap,
                code => monsters.Entries.ContainsKey(code),
                mazeIndex: mazeIndex,
                mainline: true,
                objectTypes: objectTypes.Lookup,
                optionalRank: true,
                isClient110: true);
            if (parsed is null)
                return null;

            parsed = AlignLegionBossCoordinates(parsed);
            parsed = AttachAdvancedDungeonWarps(parsed);
            if (id == ArbitratorDungeonId && arbitratorHellGroups is { Count: > 0 })
                parsed = AttachArbitratorHellParty(parsed, ReadMap, arbitratorHellGroups);

            var materialEntryCost = ResolveClient110MaterialEntryCost(id, dgnText, abyssFreePasses);
            bool specialGuideDungeon = GuideDifficultyRoutes(id) is not null || id == ArbitratorDungeonId;
            ushort entryFatigueCost = StormWrathWeeklyRoutes.Contains(id)
                ? checked((ushort)Scalar(dgnText, "use fatigue only first enter", 30))
                : specialGuideDungeon ? parsed.EntryFatigueCost : (ushort)0;
            var bound = parsed with
            {
                MinimumLevel = specialGuideDungeon ? parsed.MinimumLevel : (byte)1,
                Difficulty = 0,
                SelectableDifficulties = id is ArbitratorDungeonId or 100003315u ? parsed.SelectableDifficulties : BakalSelectableDifficulties,
                EntryFatigueCost = entryFatigueCost,
                RoomFatigueCost = StormCastleRoutes.Contains(id) ? parsed.RoomFatigueCost : (ushort)0,
                MaterialEntryCost = materialEntryCost,
                // 保留 PVF 原生 DisableDrops 并开启怪物掉落（周常高级本由 DropCatalog 屏蔽普通小怪杂物、仅保留 Boss 105 史诗/材料掉落）；
                // 五大周常高级本最终通关图（机械七战神 2 阶段/寂静城/暮色/白云溪谷/索利达里斯）启用真实 4 选 1 专属通关翻牌 (DisableClearReward = false)；
                // 风暴幽城与风暴逆鳞（每周）按 PVF 原生声明保留通关翻牌；其余过场/专属奖励窗高级本维持 DisableClearReward = true。
                DisableDrops = parsed.DisableDrops,
                DisableClearReward = Client110AdvancedClearCards.SupportsClearCards(id)
                    ? false
                    : (StormCastleRoutes.Contains(id) || StormWrathWeeklyRoutes.Contains(id))
                        ? parsed.DisableClearReward
                        : true,
                DisableExperience = true,
                UsesOrdinaryRewards = true,
                UsesOrdinaryMonsterDrops = true,
                ExperienceMultiplier = 0,
                MaximumPartyMembers = UnknownForestRoutes.Contains(id) ? (byte)6 : (byte)4
            };
            LocalDungeonNavigation.OrderedRooms(bound);
            return bound;
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or OverflowException)
        {
            // 单张异常副本不阻断其余 110CN 高级副本与宿主启动。
            return null;
        }
    }

    private sealed record Client110AbyssFreePasses(
        ImmutableArray<uint> ArbitratorFreePassItemIds,
        ImmutableArray<uint> ArbitratorFreeFatiguePassItemIds,
        ImmutableArray<uint> ArbitratorReusableFreePassItemIds,
        ImmutableArray<uint> StormWrathFreePassItemIds,
        ImmutableArray<uint> StormWrathFreeFatiguePassItemIds,
        ImmutableArray<uint> StormWrathReusableFreePassItemIds);

    // 默认兜底表（与 110CN Script.pvf etc/freepassitem.etc 保持一致；运行时优先直接从 PVF 动态解析）
    private static readonly ImmutableArray<uint> DefaultArbitratorFreeFatiguePassItemIds =
        [10350579u, 10350427u, 10351813u, 10351817u];
    private static readonly ImmutableArray<uint> DefaultArbitratorFreePassItemIds =
    [
        // 不可交易优先，其次账号绑定
        10345205u, 490033880u, 10351839u, 10349313u,
        10350579u, 10350427u, 10351813u, 10351817u,
        490034097u, 10348515u, 490033517u, 490033817u, 10349979u, 10343901u
    ];
    private static readonly ImmutableArray<uint> ArbitratorEventMistItemIds =
        [490033194u, 490033195u, 490033196u, 490033197u, 490033198u, 490033199u, 490033200u, 490033679u];
    private static readonly ImmutableArray<uint> ArbitratorFallbackMistItemIds = [10345005u, 10345006u];

    private static readonly ImmutableArray<uint> DefaultStormWrathReusableFreePassItemIds = [10338768u, 10338767u, 490032019u];
    private static readonly ImmutableArray<uint> DefaultStormWrathFreeFatiguePassItemIds = [10338768u, 10338766u, 10342779u];
    private static readonly ImmutableArray<uint> ExtraStormWrathEventPassItemIds =
    [
        490028440u, // trade
        490028233u, 490028329u, 490028485u, 490028551u, 490028584u,
        490028734u, 490028738u, 490029402u, 490029451u, 490031535u,
        490712211u, 490712657u, 490713274u, 490713606u
    ];
    private static readonly ImmutableArray<uint> DefaultStormWrathFreePassItemIds =
    [
        // 不可交易优先，其次账号绑定
        10342779u, 10348585u, 10351805u, 10342773u, 10340346u, 10348584u, 10348586u, 490028440u,
        10338766u, 10338765u, 10348513u, 10350651u, 10349383u, 10339617u, 10339847u,
        490028680u, 490033184u, 10342933u, 10348587u,
        490028233u, 490028329u, 490028485u, 490028551u, 490028584u,
        490028734u, 490028738u, 490029402u, 490029451u, 490031535u,
        490712211u, 490712657u, 490713274u, 490713606u
    ];
    private static readonly ImmutableArray<uint> StormWrathNormalAlternateMaterialItemIds =
        [10334796u, 10334797u, 10334798u, 490028413u, 10334795u];

    private Client110AbyssFreePasses LoadClient110AbyssFreePasses(int scriptBudget)
    {
        try
        {
            string table = resources.ReadText("etc/freepassitem.etc", scriptBudget);
            var stackables = resources.ReadIndex("stackable", resources.BudgetPolicy.MaxListBytes);
            var attachRankCache = new Dictionary<uint, int>();

            int AttachRank(uint itemId)
            {
                if (attachRankCache.TryGetValue(itemId, out int cached))
                    return cached;
                int rank = 1; // 默认按账绑处理
                if (stackables.Entries.TryGetValue(itemId, out string? path))
                {
                    try
                    {
                        string text = resources.ReadText(path, scriptBudget);
                        string attach = Section(text, "attach type", optional: true).Trim();
                        rank = attach switch
                        {
                            "`[trade]`" or "`[trade delete]`" => 0, // 不可交易角色绑定最优先
                            "`[account]`" => 1,                      // 账号绑定次之
                            _ => 2                                   // 可交易最后
                        };
                    }
                    catch
                    {
                        // 忽略单条损坏脚本
                    }
                }
                attachRankCache[itemId] = rank;
                return rank;
            }

            (ImmutableArray<uint> Consumable, ImmutableArray<uint> FreeFatigue, ImmutableArray<uint> Reusable) ParseTriples(
                string normalTag, string freeFatigueTag, IEnumerable<uint> extraConsumables, IEnumerable<uint> extraReusables)
            {
                var consumable = new List<uint>();
                var freeFatigue = new List<uint>();
                var reusable = new List<uint>();
                var seenConsumable = new HashSet<uint>();
                var seenFreeFatigue = new HashSet<uint>();
                var seenReusable = new HashSet<uint>();

                void AddSection(string tag, bool isFreeFatigue)
                {
                    string body = Section(table, tag, optional: true);
                    if (string.IsNullOrWhiteSpace(body))
                        return;
                    long[] nums = Numbers(body);
                    for (int i = 0; i + 2 < nums.Length; i += 3)
                    {
                        if (nums[i] is <= 0 or >= uint.MaxValue)
                            continue;
                        uint id = (uint)nums[i];
                        bool isReusable = nums[i + 2] == 0;
                        if (isFreeFatigue && seenFreeFatigue.Add(id))
                            freeFatigue.Add(id);
                        if (isReusable)
                        {
                            if (seenReusable.Add(id))
                                reusable.Add(id);
                        }
                        else if (seenConsumable.Add(id))
                        {
                            consumable.Add(id);
                        }
                    }
                }

                // 免疲劳段与普通段合并解析，消耗型按“不可交易 > 账号绑定 > 可交易”重排并保留原序。
                AddSection(freeFatigueTag, isFreeFatigue: true);
                AddSection(normalTag, isFreeFatigue: false);
                foreach (uint id in extraReusables)
                    if (stackables.Entries.ContainsKey(id) && seenReusable.Add(id))
                        reusable.Add(id);
                foreach (uint id in extraConsumables)
                    if (stackables.Entries.ContainsKey(id) && seenConsumable.Add(id))
                        consumable.Add(id);

                var orderedConsumable = consumable
                    .Select((id, idx) => (Id: id, Rank: AttachRank(id), Index: idx))
                    .OrderBy(x => x.Rank)
                    .ThenBy(x => x.Index)
                    .Select(x => x.Id)
                    .ToImmutableArray();
                var orderedReusable = reusable
                    .Select((id, idx) => (Id: id, FreeRank: seenFreeFatigue.Contains(id) ? 0 : 1, Rank: AttachRank(id), Index: idx))
                    .OrderBy(x => x.FreeRank)
                    .ThenBy(x => x.Rank)
                    .ThenBy(x => x.Index)
                    .Select(x => x.Id)
                    .ToImmutableArray();
                return (orderedConsumable, freeFatigue.ToImmutableArray(), orderedReusable);
            }

            var arb = ParseTriples("arbitrator freepass item", "fatigue free arbitrator freepass item", [], []);
            var storm = ParseTriples("outrage of storm freepass item", "fatigue free outrage of storm freepass item",
                ExtraStormWrathEventPassItemIds, [490032019u]);

            return new Client110AbyssFreePasses(
                ArbitratorFreePassItemIds: arb.Consumable.IsEmpty ? DefaultArbitratorFreePassItemIds : arb.Consumable,
                ArbitratorFreeFatiguePassItemIds: arb.FreeFatigue.IsEmpty ? DefaultArbitratorFreeFatiguePassItemIds : arb.FreeFatigue,
                ArbitratorReusableFreePassItemIds: arb.Reusable,
                StormWrathFreePassItemIds: storm.Consumable.IsEmpty ? DefaultStormWrathFreePassItemIds : storm.Consumable,
                StormWrathFreeFatiguePassItemIds: storm.FreeFatigue.IsEmpty ? DefaultStormWrathFreeFatiguePassItemIds : storm.FreeFatigue,
                StormWrathReusableFreePassItemIds: storm.Reusable.IsEmpty ? DefaultStormWrathReusableFreePassItemIds : storm.Reusable);
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException)
        {
            return new Client110AbyssFreePasses(
                DefaultArbitratorFreePassItemIds,
                DefaultArbitratorFreeFatiguePassItemIds,
                default,
                DefaultStormWrathFreePassItemIds,
                DefaultStormWrathFreeFatiguePassItemIds,
                DefaultStormWrathReusableFreePassItemIds);
        }
    }

    /// <summary>
    /// 解析均衡仲裁者和风暴逆鳞（普通）的入场材料或通行证。
    /// </summary>
    private static LocalMaterialEntryCost? ResolveClient110MaterialEntryCost(
        uint dungeonId, string dgnText, Client110AbyssFreePasses? abyssFreePasses = null)
    {
        if (dungeonId == ArbitratorDungeonId)
        {
            uint count = 36u;
            var nums = Numbers(Section(dgnText, "hell party required item count add"));
            if (nums.Length >= 2 && nums[0] == -5 && nums[1] is > 0 and <= 9999)
                count = (uint)nums[1];
            return new LocalMaterialEntryCost(
                MaterialItemId: 10345004u, // 雾核（不可交易角色绑定）
                MaterialCount: count,
                MaterialName: "雾核",
                DungeonName: "均衡仲裁者",
                FreePassItemIds: abyssFreePasses?.ArbitratorFreePassItemIds ?? DefaultArbitratorFreePassItemIds,
                AlternateMaterialItemIds: ArbitratorEventMistItemIds)
            {
                ReusableFreePassItemIds = abyssFreePasses?.ArbitratorReusableFreePassItemIds ?? default,
                FreeFatiguePassItemIds = abyssFreePasses?.ArbitratorFreeFatiguePassItemIds ?? DefaultArbitratorFreeFatiguePassItemIds,
                FallbackMaterialItemIds = ArbitratorFallbackMistItemIds // 账绑浓缩雾核 -> 可交易无瑕雾核（仅当普通雾核不足时兜底）
            };
        }
        if (StormWrathNormalRoutes.Contains(dungeonId))
        {
            uint count = 30u;
            var nums = Numbers(Section(dgnText, "hell party required item count add"));
            if (nums.Length >= 2 && nums[0] == -4 && nums[1] is > 0 and <= 9999)
                count = (uint)nums[1];
            return new LocalMaterialEntryCost(
                MaterialItemId: 10327283u, // 金绿柱石（账号绑定）
                MaterialCount: count,
                MaterialName: "金绿柱石",
                DungeonName: "风暴逆鳞（普通）",
                FreePassItemIds: abyssFreePasses?.StormWrathFreePassItemIds ?? DefaultStormWrathFreePassItemIds,
                AlternateMaterialItemIds: StormWrathNormalAlternateMaterialItemIds) // [活动]金绿柱石 -> [无法交易]金绿柱石
            {
                ReusableFreePassItemIds = abyssFreePasses?.StormWrathReusableFreePassItemIds ?? DefaultStormWrathReusableFreePassItemIds,
                FreeFatiguePassItemIds = abyssFreePasses?.StormWrathFreeFatiguePassItemIds ?? DefaultStormWrathFreeFatiguePassItemIds
            };
        }
        return null;
    }
}
