using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal const int SanctuaryOutermostGate = 324;
    internal const int DestroyedCastleScenarioGate = 326;
    internal const int EternalFlameLabGate = 327;
    internal const int NoblesseCodeScenarioGate = 329;
    internal const int SeonWhiteCloudValleyGate = 352;
    internal const int SeonTheBorderlineGate = 353;
    internal const int SeonSolidarisGate = 354;
    internal const int SeonWhiteCloudValleyScenario2Gate = 372;

    // 110 级 8 大普通/英豪白图末尾挂载的孤立紧急任务占位房（SuddenDungeonMissionSystem/Map/400004859_Dummy.map）。
    private const uint SuddenDungeonMissionDummyMapId = 400004859u;
    private const string SuddenDungeonMissionEtcPath = "contents/2022/110levelextensionsystem/suddendungeonmissionsystem/etc/suddendungeonmissionsystem.etc";
    private const string Client110DungeonFamePath = "etc/dungeonetc/antievilinfo.etc";
    private static readonly string[] DifficultyNames = ["normal", "expert", "master", "king", "slayer"];

    private sealed record Client110NormalDungeon(
        ImmutableDictionary<int, LocalDungeonDefinition> Mazes,
        ImmutableArray<ImmutableArray<(int Maze, uint Weight)>> Layouts,
        LocalDungeonDefinition? WatchValueMaze = null)
    {
        public LocalDungeonDefinition Default => Mazes[0];

        public LocalDungeonDefinition? Select(byte difficulty, uint seed, bool mistAnomalyActive = false)
        {
            if (difficulty >= Layouts.Length)
                return null;
            if (mistAnomalyActive && WatchValueMaze is not null)
                return WatchValueMaze.SelectDifficulty(difficulty);
            var available = Layouts[difficulty];
            if (available.IsEmpty)
                return null;
            ulong pick = seed % (ulong)available.Sum(row => (long)row.Weight);
            foreach (var (maze, weight) in available)
            {
                if (pick < weight)
                    return Mazes[maze].SelectDifficulty(difficulty);
                pick -= weight;
            }
            throw new InvalidDataException("Invalid 110CN normal dungeon layout weights");
        }
    }

    private static readonly (int Gate, uint[] DungeonIds)[] Client110NormalDungeonGateMap =
    [
        // 雷米迪奥斯的圣域（WM 324）：白色大地/圣殿贝里科蒂斯（普通+英豪）+ 100~101 升级白图
        (SanctuaryOutermostGate, [100002950u, 100002951u, 100002952u, 100002953u, 100002975u, 100003025u, 100002976u]),
        // 毁坏的寂静城（WM 326）：王之摇篮/海伯伦的预言所（普通+英豪）+ 106~107 升级白图
        (DestroyedCastleScenarioGate, [100002964u, 100002974u, 100002965u, 100002969u, 100002980u, 100002981u]),
        // 永恒之光研究所（WM 327）：纳瑟乌森林/永恒之光研究所（普通+英豪）+ 108~109 升级白图
        (EternalFlameLabGate, [100002676u, 400001567u, 400001565u, 400001566u, 100002982u, 100002983u]),
        // 诺斯匹斯（WM 329）：柯涅恩山/昆法特（普通+英豪）+ 102~105 升级白图
        (NoblesseCodeScenarioGate, [100002962u, 100002963u, 100002705u, 100002706u, 100002977u, 100002978u, 100002979u]),
        // 神界：白云溪谷（WM 352 / 372）：白云灯塔/流雨瀑布
        (SeonWhiteCloudValleyGate, [100003306u, 100003307u]),
        (SeonWhiteCloudValleyScenario2Gate, [100003306u, 100003307u]),
        // 神界：迷雾高原（WM 353）：幻影幽暗岛/迷雾高原
        (SeonTheBorderlineGate, [100003308u, 100003309u]),
        // 神界：索利达里斯（WM 354）：战伐双角兽/蛇之树
        (SeonSolidarisGate, [100003310u, 100003311u])
    ];

    private ImmutableDictionary<int, ImmutableDictionary<uint, Client110NormalDungeon>> PrepareClient110NormalDungeons(
        ResourceIndex dungeons,
        ResourceIndex maps,
        ResourceIndex monsters,
        ResourceIndex? aics,
        LocalMonsterObjectTypes objectTypes,
        int scriptBudget)
    {
        var ids = Client110NormalDungeonGateMap.SelectMany(row => row.DungeonIds).ToHashSet();
        string fameText;
        try { fameText = resources.ReadText(Client110DungeonFamePath, scriptBudget); }
        catch (FileNotFoundException)
        {
            return ImmutableDictionary<int, ImmutableDictionary<uint, Client110NormalDungeon>>.Empty;
        }
        var fameByDungeon = ReadClient110DungeonFame(fameText, ids);
        var suddenMissionTable = TryReadSuddenDungeonMissionTable(scriptBudget);
        var mistHellGroups = ParseArbitratorHellGroups(monsters, scriptBudget);
        TryConfigureMistHellpartyFromEtc(scriptBudget);
        var parsedCache = new Dictionary<uint, Client110NormalDungeon?>();
        var byGate = ImmutableDictionary.CreateBuilder<int, ImmutableDictionary<uint, Client110NormalDungeon>>();

        foreach (var (gate, dungeonIds) in Client110NormalDungeonGateMap)
        {
            var gateBuilder = ImmutableDictionary.CreateBuilder<uint, Client110NormalDungeon>();
            foreach (uint id in dungeonIds)
            {
                if (!parsedCache.TryGetValue(id, out var bound))
                {
                    bound = fameByDungeon.TryGetValue(id, out var fame)
                        ? TryParseClient110NormalDungeon(id, dungeons, maps, monsters, aics, objectTypes, scriptBudget, fame, suddenMissionTable, mistHellGroups)
                        : null;
                    parsedCache[id] = bound;
                }

                if (bound is not null)
                    gateBuilder[id] = bound;
            }

            if (gateBuilder.Count > 0)
                byGate[gate] = gateBuilder.ToImmutable();
        }

        return byGate.ToImmutable();
    }

    private static Dictionary<uint, ImmutableArray<uint?>> ReadClient110DungeonFame(string text, IReadOnlySet<uint> ids)
    {
        var result = new Dictionary<uint, ImmutableArray<uint?>>();
        foreach (var section in Matches(text, @"^\[specific info\]\s*([\s\S]*?)^\[/specific info\]"))
        {
            string row = section.Groups[1].Value;
            var identity = Numbers(Section(row, "dungeon index", optional: true));
            if (identity is not [> 0 and <= uint.MaxValue] || !ids.Contains((uint)identity[0]))
                continue;
            string thresholds = Block(row, "difficult", optional: true);
            if (string.IsNullOrWhiteSpace(thresholds))
                continue;

            var fame = new uint?[DifficultyNames.Length];
            uint? anyDifficulty = null;
            foreach (var pair in Matches(thresholds, @"`([a-z]+)`\s+(\d+)"))
            {
                string difficulty = pair.Groups[1].Value;
                if (!uint.TryParse(pair.Groups[2].Value, out uint value))
                    throw new InvalidDataException($"Invalid 110CN dungeon fame row {identity[0]}");
                if (difficulty == "all" && anyDifficulty is null)
                {
                    anyDifficulty = value;
                    continue;
                }
                int slot = Array.IndexOf(DifficultyNames, difficulty);
                if (slot < 0 || fame[slot] is not null)
                    throw new InvalidDataException($"Invalid 110CN dungeon fame row {identity[0]}");
                fame[slot] = value;
            }
            if (!result.TryAdd((uint)identity[0], fame.Select(value => value ?? anyDifficulty).ToImmutableArray()))
                throw new InvalidDataException($"Duplicate 110CN dungeon fame row {identity[0]}");
        }
        return result;
    }

    private static ImmutableArray<ImmutableArray<(int Maze, uint Weight)>> ReadClient110NormalLayouts(string text)
    {
        long[] fixedMazes = Numbers(Section(text, "difficulty maze", optional: true));
        long[] weightedMazes = Numbers(Block(text, "difficulty random maze", optional: true));
        if (weightedMazes.Length != 0)
        {
            int offset = 0;
            var layouts = ImmutableArray.CreateBuilder<ImmutableArray<(int, uint)>>(DifficultyNames.Length);
            for (int slot = 0; slot < DifficultyNames.Length; slot++)
            {
                if (weightedMazes.Length - offset < 2)
                    throw new InvalidDataException("Incomplete 110CN normal dungeon random maze row");
                int first = Width(weightedMazes[offset++]);
                int last = Width(weightedMazes[offset++]);
                if (last < first || weightedMazes.Length - offset < last - first + 1)
                    throw new InvalidDataException("Invalid 110CN normal dungeon random maze range");
                var weights = ImmutableArray.CreateBuilder<(int, uint)>();
                for (int maze = first; maze <= last; maze++)
                {
                    uint weight = checked((uint)weightedMazes[offset++]);
                    if (weight != 0)
                        weights.Add((maze, weight));
                }
                if (weights.Count == 0)
                    throw new InvalidDataException("Empty 110CN normal dungeon random maze distribution");
                layouts.Add(weights.ToImmutable());
            }
            if (offset != weightedMazes.Length)
                throw new InvalidDataException("Unexpected 110CN normal dungeon random maze tail");
            return layouts.ToImmutable();
        }

        if (fixedMazes.Length != 0 && fixedMazes.Length != DifficultyNames.Length)
            throw new InvalidDataException("Invalid 110CN normal dungeon fixed maze table");
        return Enumerable.Range(0, DifficultyNames.Length)
            .Select(slot => ImmutableArray.Create<(int Maze, uint Weight)>((fixedMazes.Length == 0 ? 0 : Width(fixedMazes[slot]), 1)))
            .ToImmutableArray();
    }

    private Client110NormalDungeon? TryParseClient110NormalDungeon(
        uint id,
        ResourceIndex dungeons,
        ResourceIndex maps,
        ResourceIndex monsters,
        ResourceIndex? aics,
        LocalMonsterObjectTypes objectTypes,
        int scriptBudget,
        ImmutableArray<uint?> fame,
        SuddenDungeonMissionEtcTable? suddenMissionTable = null,
        IReadOnlyDictionary<int, (uint Code, byte Type)[]>? mistHellGroups = null)
    {
        if (!dungeons.Entries.TryGetValue(id, out var dgnPath))
            return null;

        try
        {
            string dgnText = resources.ReadText(dgnPath, scriptBudget);
            var layouts = ReadClient110NormalLayouts(dgnText);
            var mazes = ImmutableDictionary.CreateBuilder<int, LocalDungeonDefinition>();
            LocalDungeonDefinition ParseMaze(int maze)
            {
                var parsed = ParseDefinition(
                    id,
                    dgnText,
                    mapId => maps.Entries.TryGetValue(mapId, out var mapPath)
                        ? resources.ReadDungeonMapText(mapPath, scriptBudget)
                        : throw new InvalidDataException($"110CN normal dungeon map {mapId} is missing"),
                    code => monsters.Entries.ContainsKey(code),
                    mazeIndex: maze,
                    mainline: true,
                    knownAic: aics is null ? null : code => aics.Entries.ContainsKey(code),
                    objectTypes: objectTypes.Lookup,
                    optionalRank: true,
                    isClient110: true) ?? throw new InvalidDataException($"Missing 110CN normal dungeon {id}/{maze}");

                var dummyRoom = parsed.Rooms.FirstOrDefault(r => r.MapId == SuddenDungeonMissionDummyMapId);
                var suddenConfig = dummyRoom is not null && suddenMissionTable is not null
                    ? suddenMissionTable.BuildForDungeon(id, dummyRoom.X, dummyRoom.Y)
                    : null;

                parsed = StripIsolatedSuddenMissionDummyRooms(parsed) with
                {
                    Client110FameByDifficulty = fame,
                    SuddenMissionConfig = suddenConfig
                };
                LocalMainlineDungeonCatalog.RequireReachable(parsed);
                return parsed;
            }

            var primary = ParseMaze(0);
            mazes.Add(0, primary);
            var available = layouts.Select((rows, slot) => fame[slot] is not null
                && primary.SelectDifficulty((byte)slot) is not null ? rows : []).ToImmutableArray();
            foreach (int maze in available.SelectMany(rows => rows).Select(row => row.Maze).Distinct().Where(maze => maze != 0))
            {
                try { mazes.Add(maze, ParseMaze(maze)); }
                catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or OverflowException)
                {
                    // Some optional layouts require a script-only room transition. Keep
                    // the reachable layouts for this exact difficulty and omit this variant.
                }
            }
            available = available.Select(rows => rows.Where(row => mazes.ContainsKey(row.Maze)).ToImmutableArray()).ToImmutableArray();
            LocalDungeonDefinition? watchValueMaze = null;
            if (LocalMistHellpartyRules.IsMistDungeon(id) && dgnText.Contains("[WatchValue]", StringComparison.Ordinal))
            {
                try
                {
                    var watchParsed = ParseMaze(1);
                    watchValueMaze = AttachMistAnomalyHellParty(
                        watchParsed,
                        dgnText,
                        mapId => maps.Entries.TryGetValue(mapId, out var mapPath)
                            ? resources.ReadDungeonMapText(mapPath, scriptBudget)
                            : throw new InvalidDataException($"110CN mist anomaly map {mapId} is missing"),
                        mistHellGroups);
                }
                catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or OverflowException)
                {
                    // 异常迷宫解析失败时降级为仅常规迷宫，不阻断白海普通本启动。
                }
            }
            return new(mazes.ToImmutable(), available, watchValueMaze);
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or OverflowException)
        {
            // 单张异常白图绝不阻断其余 110CN 白图与宿主启动。
            return null;
        }
    }

    /// <summary>
    /// 110 级 8 大白图（普通+英豪）在 [map specification] 末尾附带一张孤立的紧急任务占位虚房 400004859。
    /// 从 Start 做双向门 BFS：若不可达房间全部为该占位虚房且 Boss 房可达，则剔除占位虚房以保持主路径完整连通。
    /// </summary>
    internal static LocalDungeonDefinition StripIsolatedSuddenMissionDummyRooms(LocalDungeonDefinition definition)
    {
        var roomsByPos = definition.Rooms.ToDictionary(r => ((int)r.X, (int)r.Y));
        var visited = new HashSet<(int, int)> { (definition.Start.X, definition.Start.Y) };
        var queue = new Queue<LocalDungeonRoom>();
        queue.Enqueue(definition.Start);
        while (queue.TryDequeue(out var room))
        {
            foreach (var (dx, dy, exit, entry) in new[] { (1, 0, 1, 4), (0, -1, 2, 8), (-1, 0, 4, 1), (0, 1, 8, 2) })
            {
                var next = (room.X + dx, room.Y + dy);
                if ((room.Gates & exit) != 0 && roomsByPos.TryGetValue(next, out var target) && (target.Gates & entry) != 0 && visited.Add(next))
                    queue.Enqueue(target);
            }
        }

        if (visited.Count == definition.Rooms.Length)
            return definition;

        if (!visited.Contains((definition.BossX, definition.BossY)))
            return definition;

        var unreachable = definition.Rooms.Where(r => !visited.Contains((r.X, r.Y))).ToArray();
        if (unreachable.Any(r => r.MapId != SuddenDungeonMissionDummyMapId))
            return definition;

        var reachableRooms = definition.Rooms.Where(r => visited.Contains((r.X, r.Y))).ToImmutableArray();
        var start = reachableRooms.Single(r => r.X == definition.Start.X && r.Y == definition.Start.Y);
        return definition with { Rooms = reachableRooms, Start = start };
    }

    private void TryConfigureMistHellpartyFromEtc(int scriptBudget)
    {
        try
        {
            string hell = resources.ReadText("etc/hellparty.etc", scriptBudget);
            long[] guide = Numbers(Section(hell, "mist guide line value", optional: true));
            long[] baseRising = Numbers(Section(hell, "mist base rising value", optional: true));
            double[] partyRates = Doubles(Section(hell, "mist party rates", optional: true));
            double[] dailyRates = Doubles(Section(hell, "mist daily rates", optional: true));
            long[] dailyLimit = Numbers(Section(hell, "daily dreamy reward limit", optional: true));
            int guideLine = guide is [> 0 and <= 10000] ? (int)guide[0] : LocalMistHellpartyRules.DefaultGuideLine;
            int rising = baseRising is [> 0 and <= 1000] ? (int)baseRising[0] : LocalMistHellpartyRules.DefaultBaseRisingValue;
            byte limit = dailyLimit is [> 0 and <= byte.MaxValue] ? (byte)dailyLimit[0] : LocalMistHellpartyRules.DefaultDailyRewardLimit;
            LocalMistHellpartyRules.Configure(new LocalMistHellpartyConfig(
                guideLine,
                rising,
                partyRates.Length > 0 ? partyRates.ToImmutableArray() : LocalMistHellpartyConfig.Default.PartyRates,
                dailyRates.Length > 0 ? dailyRates.ToImmutableArray() : LocalMistHellpartyConfig.Default.DailyRates,
                limit));
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or OverflowException)
        {
            // 非 110CN 或缺少 hellparty.etc 时保持默认参数。
        }
    }

    private static double[] Doubles(string text)
        => string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(token => double.TryParse(token, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) && v > 0 ? v : -1)
                .Where(v => v > 0)
                .ToArray();

    private static LocalDungeonDefinition AttachMistAnomalyHellParty(
        LocalDungeonDefinition definition,
        string dgnText,
        Func<uint, string> readMap,
        IReadOnlyDictionary<int, (uint Code, byte Type)[]>? hellGroups)
    {
        var flagged = definition with { MistAnomalyActive = true };
        if (hellGroups is null || hellGroups.Count == 0)
            return flagged;

        long[] sealIds = Numbers(Section(dgnText, "seal door map index", optional: true));
        if (sealIds is not [> 0 and <= uint.MaxValue])
            return flagged;
        uint sealMapId = (uint)sealIds[0];
        var anomalyRoom = flagged.Rooms.FirstOrDefault(r => r.MapId == sealMapId);
        if (anomalyRoom is null)
            return flagged;

        string mapText = readMap(anomalyRoom.MapId);
        string specialBlock = Block(mapText, "special passive object");
        if (string.IsNullOrEmpty(specialBlock) || !specialBlock.Contains("`[hellparty]`", StringComparison.Ordinal))
            return flagged;

        long[] triples = Numbers(specialBlock.Split("`[hellparty]`", StringSplitOptions.None)[1].Split('`')[0]);
        if (triples.Length < 3 || triples.Length % 3 != 0)
            return flagged;

        // 白海异常房三元组：(groupId, weight, phase)
        // phase=1 (246..251) 为 Phase1 领主组；phase=8/9 (252/253 -> 109016105/109016106) 为 Phase2 掉落假人。
        var phaseEntries = triples.Chunk(3)
            .Select(t => (GroupId: (int)t[0], Weight: t[1], RawPhase: (ushort)t[2]))
            .Where(t => t.Weight > 0 && hellGroups.ContainsKey(t.GroupId) && (t.RawPhase == 1 || t.RawPhase is 8 or 9))
            .OrderBy(t => t.RawPhase == 1 ? 1 : 2)
            .ThenBy(t => t.GroupId)
            .ToArray();
        if (phaseEntries.Length == 0)
            return flagged;

        var actors = anomalyRoom.Monsters.ToBuilder();
        var hashInput = new System.Text.StringBuilder(flagged.ResourceHash).Append("\nMistAnomalyHellParty/v1");
        foreach (var entry in phaseEntries)
        {
            ushort hellPhase = entry.RawPhase == 1 ? (ushort)1 : (ushort)2;
            foreach (var (code, rawType) in hellGroups[entry.GroupId])
            {
                byte monsterType = hellPhase == 2 && LocalMistHellpartyRules.IsMistAnomalyDropDummyCode(code)
                    ? (byte)3
                    : rawType == 3 ? (byte)3 : (byte)0;
                actors.Add(new LocalDungeonMonster(code, 140, monsterType, BlocksRoom: true) { HellPhase = hellPhase });
                hashInput.Append('\n').Append(hellPhase).Append(':').Append(code).Append(':').Append(monsterType);
            }
        }

        var updatedRoom = anomalyRoom with { Monsters = actors.ToImmutable() };
        var updatedRooms = flagged.Rooms
            .Select(r => r.X == anomalyRoom.X && r.Y == anomalyRoom.Y ? updatedRoom : r)
            .ToImmutableArray();
        var updatedStart = flagged.Start.X == anomalyRoom.X && flagged.Start.Y == anomalyRoom.Y ? updatedRoom : flagged.Start;
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(hashInput.ToString()))).ToLowerInvariant();
        return flagged with { Rooms = updatedRooms, Start = updatedStart, ResourceHash = hash };
    }

    internal sealed record SuddenDungeonMissionEtcTable(
        ImmutableDictionary<uint, uint> AppearProbabilityByDungeon,
        ImmutableDictionary<uint, (byte X, byte Y)> PortalRoomByDungeon,
        ImmutableArray<SuddenDungeonMissionEtcRow> Missions)
    {
        public LocalSuddenDungeonMissionConfig? BuildForDungeon(uint dungeonId, byte dummyX, byte dummyY)
        {
            if (!AppearProbabilityByDungeon.TryGetValue(dungeonId, out uint appearProb) || appearProb == 0)
                return null;
            if (!PortalRoomByDungeon.TryGetValue(dungeonId, out var portal))
                return null;
            if (Missions.IsDefaultOrEmpty)
                return null;

            var entries = ImmutableArray.CreateBuilder<LocalSuddenDungeonMissionEntry>(Missions.Length);
            foreach (var row in Missions)
            {
                var diffMap = ImmutableDictionary.CreateBuilder<byte, ImmutableArray<LocalSuddenDungeonMissionRewardItem>>();
                if (row.EtcRewardsByDungeonDifficulty.TryGetValue(dungeonId, out var perDiff))
                {
                    foreach (var (diff, items) in perDiff)
                        diffMap[diff] = items;
                }
                entries.Add(new LocalSuddenDungeonMissionEntry(
                    row.MissionIndex,
                    row.MapId,
                    row.PassiveObjectId,
                    row.AppearWeight,
                    row.BaseRewards,
                    diffMap.ToImmutable()));
            }

            return new LocalSuddenDungeonMissionConfig(
                dummyX,
                dummyY,
                portal.X,
                portal.Y,
                appearProb,
                entries.ToImmutable());
        }
    }

    internal sealed record SuddenDungeonMissionEtcRow(
        int MissionIndex,
        uint MapId,
        uint PassiveObjectId,
        uint AppearWeight,
        ImmutableArray<LocalSuddenDungeonMissionRewardItem> BaseRewards,
        ImmutableDictionary<uint, ImmutableDictionary<byte, ImmutableArray<LocalSuddenDungeonMissionRewardItem>>> EtcRewardsByDungeonDifficulty);

    private SuddenDungeonMissionEtcTable? TryReadSuddenDungeonMissionTable(int scriptBudget)
    {
        string text;
        try { text = resources.ReadText(SuddenDungeonMissionEtcPath, scriptBudget); }
        catch (FileNotFoundException)
        {
            return null;
        }
        return ParseSuddenDungeonMissionEtc(text);
    }

    internal static SuddenDungeonMissionEtcTable ParseSuddenDungeonMissionEtc(string text)
    {
        var appearByDungeon = ImmutableDictionary.CreateBuilder<uint, uint>();
        long[] appearNums = Numbers(Block(text, "appear dungeon index", optional: true));
        for (int i = 0; i + 2 < appearNums.Length; i += 3)
        {
            if (appearNums[i] > 0 && appearNums[i] <= uint.MaxValue && appearNums[i + 1] > 0)
                appearByDungeon[(uint)appearNums[i]] = (uint)appearNums[i + 1];
        }

        var portalByDungeon = ImmutableDictionary.CreateBuilder<uint, (byte X, byte Y)>();
        long[] fixedObjNums = Numbers(Block(text, "fixed object by dungeon index", optional: true));
        for (int i = 0; i + 2 < fixedObjNums.Length; i += 3)
        {
            if (fixedObjNums[i] > 0 && fixedObjNums[i] <= uint.MaxValue
                && fixedObjNums[i + 1] >= 0 && fixedObjNums[i + 1] <= byte.MaxValue
                && fixedObjNums[i + 2] >= 0 && fixedObjNums[i + 2] <= byte.MaxValue)
            {
                portalByDungeon[(uint)fixedObjNums[i]] = ((byte)fixedObjNums[i + 1], (byte)fixedObjNums[i + 2]);
            }
        }

        var missions = ImmutableArray.CreateBuilder<SuddenDungeonMissionEtcRow>();
        int missionIndex = 0;
        foreach (var section in Matches(text, @"^\[dungeon mission\]\s*([\s\S]*?)^\[/dungeon mission\]"))
        {
            string body = section.Groups[1].Value;
            long[] addInfo = Numbers(Section(body, "add info", optional: true));
            long[] weightNums = Numbers(Section(body, "appear probability", optional: true));
            long[] baseNums = Numbers(Section(body, "base reward", optional: true));
            long[] etcNums = Numbers(Block(body, "etc reward", optional: true));

            if (addInfo.Length >= 2 && addInfo[0] > 0 && addInfo[0] <= uint.MaxValue)
            {
                uint mapId = (uint)addInfo[0];
                uint passiveObjId = addInfo[1] > 0 && addInfo[1] <= uint.MaxValue ? (uint)addInfo[1] : 0u;
                uint weight = weightNums.Length > 0 && weightNums[0] > 0 ? (uint)weightNums[0] : 0u;

                var baseRewards = ImmutableArray.CreateBuilder<LocalSuddenDungeonMissionRewardItem>();
                for (int i = 0; i + 1 < baseNums.Length; i += 2)
                {
                    if (baseNums[i] > 0 && baseNums[i] <= uint.MaxValue && baseNums[i + 1] > 0)
                        baseRewards.Add(new((uint)baseNums[i], (uint)baseNums[i + 1]));
                }

                var etcByDungeon = new Dictionary<uint, Dictionary<byte, ImmutableArray<LocalSuddenDungeonMissionRewardItem>.Builder>>();
                for (int i = 0; i + 3 < etcNums.Length; i += 4)
                {
                    if (etcNums[i] <= 0 || etcNums[i] > uint.MaxValue
                        || etcNums[i + 1] < 0 || etcNums[i + 1] > byte.MaxValue
                        || etcNums[i + 2] <= 0 || etcNums[i + 2] > uint.MaxValue
                        || etcNums[i + 3] <= 0)
                        continue;

                    uint dgnId = (uint)etcNums[i];
                    byte diff = (byte)etcNums[i + 1];
                    if (!etcByDungeon.TryGetValue(dgnId, out var byDiff))
                        etcByDungeon[dgnId] = byDiff = [];
                    if (!byDiff.TryGetValue(diff, out var list))
                        byDiff[diff] = list = ImmutableArray.CreateBuilder<LocalSuddenDungeonMissionRewardItem>();
                    list.Add(new((uint)etcNums[i + 2], (uint)etcNums[i + 3]));
                }

                var frozenEtc = etcByDungeon.ToImmutableDictionary(
                    kv => kv.Key,
                    kv => kv.Value.ToImmutableDictionary(d => d.Key, d => d.Value.ToImmutable()));

                missions.Add(new SuddenDungeonMissionEtcRow(
                    missionIndex,
                    mapId,
                    passiveObjId,
                    weight,
                    baseRewards.ToImmutable(),
                    frozenEtc));
            }
            missionIndex++;
        }

        return new SuddenDungeonMissionEtcTable(
            appearByDungeon.ToImmutable(),
            portalByDungeon.ToImmutable(),
            missions.ToImmutable());
    }
}
