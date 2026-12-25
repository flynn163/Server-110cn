using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 110CN 异次元遗迹每周副本「扭曲世界的次元」(dungeon 400000096 / 城镇 107 的 [dungeon gate] 114)。
/// 该副本在 PVF 中声明 9 个迷宫变体，等级 50、不可组队、无疲劳、无通关翻牌奖励。
/// </summary>
public sealed partial class LocalDungeonCatalog
{
    public const int Client110WeeklyDungeonGate = 114;
    public const uint Client110WeeklyDungeonId = 400000096;
    private const byte Client110WeeklyMinimumLevel = 50;

    private ImmutableDictionary<int, ImmutableArray<LocalDungeonDefinition>> PrepareClient110WeeklyDungeons(
        ResourceIndex dungeons, ResourceIndex maps, ResourceIndex monsters,
        LocalMonsterObjectTypes objectTypes, int scriptBudget)
    {
        if (!dungeons.Entries.TryGetValue(Client110WeeklyDungeonId, out var path))
            return ImmutableDictionary<int, ImmutableArray<LocalDungeonDefinition>>.Empty;
        try
        {
            string text = resources.ReadText(path, scriptBudget);
            var mazes = Regex.Split(text, @"(?im)^\[maze info\]\s*$").Skip(1).ToArray();
            var list = ImmutableArray.CreateBuilder<LocalDungeonDefinition>();
            for (int maze = 0; maze < mazes.Length; maze++)
            {
                var parsed = ParseDefinition(Client110WeeklyDungeonId, text,
                    map => maps.Entries.TryGetValue(map, out var mapPath)
                        ? resources.ReadText(mapPath, scriptBudget)
                        : throw new InvalidDataException("Weekly dungeon room resource is missing"),
                    code => monsters.Entries.ContainsKey(code), maze,
                    objectTypes: objectTypes.Lookup, isClient110: true);
                if (parsed is null) continue;
                list.Add(parsed with
                {
                    EntryFatigueCost = 0,
                    RoomFatigueCost = 0,
                    MaximumPartyMembers = 1,
                    DisableClearReward = true
                });
            }
            if (list.Count == 0) return ImmutableDictionary<int, ImmutableArray<LocalDungeonDefinition>>.Empty;
            return ImmutableDictionary<int, ImmutableArray<LocalDungeonDefinition>>.Empty
                .Add(Client110WeeklyDungeonGate, list.ToImmutable());
        }
        catch (InvalidDataException)
        {
            return ImmutableDictionary<int, ImmutableArray<LocalDungeonDefinition>>.Empty;
        }
    }
}
