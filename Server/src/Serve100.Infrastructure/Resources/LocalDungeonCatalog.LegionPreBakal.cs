using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    internal const int IspinsGate = 330;
    internal const int PreBakalGate = 339;
    internal const int DimensionCloisterGate = 347;
    internal const int DuskyIslandGate = 359;

    internal const uint PreBakalDungeonId = 100003219u;

    private static readonly ImmutableHashSet<uint> PreBakalThreeDragonMonsterCodes =
    [
        109014950u, // 邪龙斯皮兹 (2,1)
        109015353u, // 冰龙斯卡萨 (5,3)
        109015103u  // 狂龙赫斯   (2,5)
    ];

    private static readonly (int Gate, uint[] DungeonIds)[] Client110LegionPreBakalGateMap =
    [
        // 失落之地：伊斯大陆（ch81, Town 146）
        (IspinsGate, [100002985u, 100002986u, 100002987u, 100002988u, 100003223u]),
        // 机械崛起：开战（ch82, Town 161）
        (PreBakalGate, [PreBakalDungeonId]),
        // 大魔法师的次元回廊（ch84, Town 160）
        (DimensionCloisterGate, [100003180u, 100003185u, 100003190u, 100003195u, 100003200u, 100003213u]),
        // 幽暗岛（ch91, Town 178）
        (DuskyIslandGate, [100003431u, 100003432u, 100003433u, 100003434u])
    ];

    private ImmutableDictionary<int, ImmutableDictionary<uint, LocalDungeonDefinition>> PrepareLegionPreBakal(
        ResourceIndex dungeons,
        ResourceIndex maps,
        ResourceIndex monsters,
        LocalMonsterObjectTypes objectTypes,
        int scriptBudget)
    {
        var byGate = ImmutableDictionary.CreateBuilder<int, ImmutableDictionary<uint, LocalDungeonDefinition>>();

        foreach (var (gate, dungeonIds) in Client110LegionPreBakalGateMap)
        {
            var gateBuilder = ImmutableDictionary.CreateBuilder<uint, LocalDungeonDefinition>();
            foreach (uint id in dungeonIds)
            {
                if (!dungeons.Entries.TryGetValue(id, out var dgnPath))
                    continue;
                try
                {
                    string dgnText = NormalizeBakalGreedGrid(resources.ReadText(dgnPath, scriptBudget));
                    if (id == PreBakalDungeonId)
                        dgnText = SelectPreBakalNamedRoomMaps(dgnText);
                    var parsed = ParseDefinition(
                        id,
                        dgnText,
                        mapId => maps.Entries.TryGetValue(mapId, out var mapPath)
                            ? resources.ReadText(mapPath, scriptBudget)
                            : throw new InvalidDataException($"Legion/PreBakal map {mapId} is missing"),
                        code => monsters.Entries.ContainsKey(code),
                        mazeIndex: 0,
                        mainline: true,
                        objectTypes: objectTypes.Lookup,
                        optionalRank: true,
                        isClient110: true);
                    if (parsed is null)
                        continue;

                    parsed = id == PreBakalDungeonId
                        ? PromotePreBakalDragonsToBosses(parsed)
                        : AlignLegionBossCoordinates(parsed);

                    var bound = parsed with
                    {
                        MinimumLevel = 1,
                        Difficulty = 0,
                        SelectableDifficulties = BakalSelectableDifficulties,
                        EntryFatigueCost = 0,
                        RoomFatigueCost = 0,
                        DisableDrops = true,
                        DisableClearReward = true,
                        DisableExperience = true,
                        UsesOrdinaryRewards = false,
                        UsesOrdinaryMonsterDrops = false,
                        ExperienceMultiplier = 0,
                        MaximumPartyMembers = 4
                    };
                    LocalDungeonNavigation.OrderedRooms(bound);
                    gateBuilder[id] = bound;
                }
                catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or OverflowException)
                {
                    // 单张异常副本绝不阻断其余军团副本与宿主启动。
                }
            }

            if (gateBuilder.Count > 0)
                byGate[gate] = gateBuilder.ToImmutable();
        }

        return byGate.ToImmutable();
    }

    // MachineRevolution.cos [named] selects a dedicated map for each regional
    // marker. The ordinary DGN cells contain only trash, not the named actor.
    // Keep the existing deterministic board positions in sync with that choice.
    internal static string SelectPreBakalNamedRoomMaps(string text)
        => Regex.Replace(text, @"`map`\s+(?<x>\d+)\s+(?<y>\d+)\s+\d+", match =>
        {
            uint map = (match.Groups["x"].Value, match.Groups["y"].Value) switch
            {
                ("1", "2") => 100007903u, // region 1: Swan
                ("4", "3") => 100007901u, // region 2: Steich
                ("1", "4") => 100007902u, // region 3: Rotund
                _ => 0u
            };
            return map == 0 ? match.Value : $"`map` {match.Groups["x"].Value} {match.Groups["y"].Value} {map}";
        });

    /// <summary>
    /// 原生伊斯大陆（100002985~2988）与次元回廊（100003180~3200）的阻塞 Boss（t=3）均位于 Start 房，
    /// 而 [boss map] 指向空占位房。将 BossX/BossY 对齐到实际存在阻塞 Boss 的房间，确保击杀后触发 DungeonCleared。
    /// </summary>
    private static LocalDungeonDefinition AlignLegionBossCoordinates(LocalDungeonDefinition definition)
    {
        var declaredBossRoom = definition.Rooms.FirstOrDefault(r => r.X == definition.BossX && r.Y == definition.BossY);
        if (declaredBossRoom is not null && declaredBossRoom.Monsters.Any(m => m.Type == 3 && m.BlocksRoom && !m.Dummy))
            return definition;

        var actualBossRoom = definition.Rooms.FirstOrDefault(r => r.Monsters.Any(m => m.Type == 3 && m.BlocksRoom && !m.Dummy));
        if (actualBossRoom is null)
            return definition;

        return definition with
        {
            BossX = actualBossRoom.X,
            BossY = actualBossRoom.Y
        };
    }

    /// <summary>
    /// 原生机械崛起：开战（100003219）的三龙在静态 .map 中被标为普通怪（Type=0），
    /// 将三龙统一标为 Boss（Type=3, BlocksRoom=true），便于击杀判定与 HUD 同步。
    /// </summary>
    private static LocalDungeonDefinition PromotePreBakalDragonsToBosses(LocalDungeonDefinition definition)
    {
        bool changed = false;
        var rooms = definition.Rooms.Select(room =>
        {
            if (!room.Monsters.Any(m => PreBakalThreeDragonMonsterCodes.Contains(m.Code) && (m.Type != 3 || !m.BlocksRoom)))
                return room;

            changed = true;
            var updatedMonsters = room.Monsters
                .Select(m => PreBakalThreeDragonMonsterCodes.Contains(m.Code)
                    ? m with { Type = 3, BlocksRoom = true, Dummy = false }
                    : m)
                .ToImmutableArray();
            return room with { Monsters = updatedMonsters };
        }).ToImmutableArray();

        if (!changed)
            return definition;

        var start = rooms.Single(r => r.X == definition.Start.X && r.Y == definition.Start.Y);
        return definition with { Rooms = rooms, Start = start };
    }
}
