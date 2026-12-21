using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 110CN 噩梦回廊（倒塌的记忆图书馆，Town 181 Area 0，Gate 358）NPC 城镇路由装饰器：
/// - 赛丽亚房 NPC 400001482 ([enter town] 400001483) -> 倒塌的记忆图书馆 (181, 0)
/// - 图书馆 NPC 400001483 ([exit town] 0) -> 返回赛丽亚房
/// - 110 级门槛，登录起点自动回退赛丽亚房（与 LocalFateTownRoutes 保持一致）
/// </summary>
public sealed class Client110NightmareTownRoutes(ILocalTownRoutes ordinary, bool enabled) : ILocalTownRoutes
{
    public const ushort NightmareTown = 181;
    public const ushort NightmareArea = 0;
    public const int NightmareGate = LocalDungeonCatalog.NightmareCloisterGate; // 358
    public const uint LibraryNpcId = 400001483;
    public const byte MinimumLevel = 110;

    private static bool IsNightmareArea(ushort town, ushort area)
        => town == NightmareTown && area == NightmareArea;

    private static bool IsNightmarePoint(LocalTownPoint point)
        => IsNightmareArea(point.Town, point.Area);

    public LocalTownPoint? ChannelEntry(ushort town, LocalCharacter character) => ordinary.ChannelEntry(town, character);
    public bool IsRoom(ushort town, ushort area) => ordinary.IsRoom(town, area);
    public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => ordinary.RoomExit(town, area, level);
    public LocalTownPoint? RoomReturnPoint(LocalCharacter character) => ordinary.RoomReturnPoint(character);
    public LocalTownPoint? RoomReturnAfterTravel(LocalCharacter character, LocalTownPoint destination)
        => enabled && IsNightmarePoint(destination)
            ? RoomReturnPoint(character)
            : ordinary.RoomReturnAfterTravel(character, destination);
    public LocalTownPoint? RoomEntry(ushort town, byte level) => ordinary.RoomEntry(town, level);
    public LocalTownPoint? RoomEntry(ushort town, ushort area, byte level) => ordinary.RoomEntry(town, area, level);

    public LocalTownPoint? RoomEntry(LocalCharacter character)
        => ordinary.RoomEntry(LoginOrigin(character));

    public LocalTownPoint? LoginRoomReturnPoint(LocalCharacter character)
        => ordinary.LoginRoomReturnPoint(LoginOrigin(character));

    private LocalTownPoint SeriaReturnPoint(byte level)
        => ordinary.RoomEntry(38, 1, level)
            ?? ordinary.RoomEntry(1, level)
            ?? new LocalTownPoint(38, 1, 560, 260, 5);

    private LocalCharacter LoginOrigin(LocalCharacter character)
    {
        if (!enabled || !IsNightmareArea(character.Town, character.Area))
            return character;
        var seria = SeriaReturnPoint(character.Level);
        return character with { Town = seria.Town, Area = seria.Area, X = seria.X, Y = seria.Y, Direction = seria.Direction, State = 0 };
    }

    public bool RecordsRoomReturnFrom(ushort town, ushort area) => ordinary.RecordsRoomReturnFrom(town, area);
    public bool HasNpc(LocalCharacter character, LocalQuestNpcRangeTarget target) => ordinary.HasNpc(character, target);

    public bool AllowsMovement(LocalCharacter character, LocalTownPoint point)
        => LocalTownRules.SameArea(LocalTownRules.Point(character), point)
            && (ordinary.AllowsMovement(character, point)
                || (enabled && IsNightmarePoint(point) && character.Level >= MinimumLevel
                    && point.X <= short.MaxValue && point.Y <= short.MaxValue));

    public bool AllowsPosition(LocalCharacter character, LocalTownPoint point)
        => ordinary.AllowsPosition(character, point)
            || (enabled && IsNightmarePoint(point) && character.Level >= MinimumLevel
                && point.X <= short.MaxValue && point.Y <= short.MaxValue);

    public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y)
        => ordinary.AllowsPosition(town, area, level, x, y)
            || (enabled && IsNightmareArea(town, area) && level >= MinimumLevel
                && x <= short.MaxValue && y <= short.MaxValue);

    public bool AllowsTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint to)
        => ResolveTransition(character, from, to) is not null;

    public LocalTownPoint? ResolveTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint requested)
        => ResolveTransition(character, from, requested, null);

    public LocalTownPoint? ResolveTransition(LocalCharacter character, LocalTownPoint from, LocalTownPoint requested, LocalSceneTransition? previous)
    {
        if (ordinary.ResolveTransition(character, from, requested, previous) is { } normal)
            return normal;
        if (!enabled || character.Level < MinimumLevel)
            return null;
        // 赛丽亚房 -> 倒塌的记忆图书馆 (181, 0)
        if (IsRoom(from.Town, from.Area) && IsNightmarePoint(requested)
            && ordinary.AllowsPosition(character, from)
            && requested.X <= short.MaxValue && requested.Y <= short.MaxValue)
            return requested;
        // 倒塌的记忆图书馆 (181, 0) -> 离开城镇哨兵 (0xFFFF, 0xFF) 或显式返回赛丽亚房
        if (IsNightmarePoint(from))
        {
            if (requested.Town == ushort.MaxValue && requested.Area == byte.MaxValue)
                return SeriaReturnPoint(character.Level);
            if (IsRoom(requested.Town, requested.Area) && ordinary.AllowsPosition(character, requested))
                return requested;
        }
        return null;
    }

    public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level)
        => ordinary.AllowsTransition(from, to, level);

    public bool AllowsClient110SeonWarpGate(LocalCharacter character, LocalTownPoint from, LocalTownPoint to)
        => ordinary.AllowsClient110SeonWarpGate(character, from, to);

    public bool AllowsSeriaWarp(LocalCharacter character, LocalTownPoint from, LocalTownPoint to, byte kind)
        => ordinary.AllowsSeriaWarp(character, from, to, kind)
            || (enabled && character.Level >= MinimumLevel && IsNightmarePoint(from)
                && IsRoom(to.Town, to.Area) && ordinary.AllowsPosition(character, to));

    public bool AllowsNpcWarp(LocalCharacter character, LocalTownPoint from, LocalTownPoint to, uint targetNpcId)
    {
        if (ordinary.AllowsNpcWarp(character, from, to, targetNpcId))
            return true;
        if (!enabled || character.Level < MinimumLevel)
            return false;
        // 110CN 25B C36: 赛丽亚房点击 [enter town] 400001483 进入 (181, 0)
        if (targetNpcId == LibraryNpcId && IsRoom(from.Town, from.Area) && IsNightmarePoint(to))
            return ordinary.AllowsPosition(character, from)
                && to.X <= short.MaxValue && to.Y <= short.MaxValue;
        // 兼容从图书馆点击 NPC 返回赛丽亚房
        if (targetNpcId == LibraryNpcId && IsNightmarePoint(from) && IsRoom(to.Town, to.Area))
            return ordinary.AllowsPosition(character, to);
        return false;
    }

    public int? DungeonGate(ushort town, ushort area)
        => enabled && IsNightmareArea(town, area)
            ? NightmareGate
            : ordinary.DungeonGate(town, area);

    public LocalTownPoint? DungeonGateReturnPoint(LocalCharacter character)
        => ordinary.DungeonGateReturnPoint(character);

    public bool AllowsNpcTransition(LocalTownPoint from, LocalTownPoint to, byte level, uint npc)
    {
        if (ordinary.AllowsNpcTransition(from, to, level, npc))
            return true;
        if (!enabled || level < MinimumLevel)
            return false;
        if (npc == LibraryNpcId && IsRoom(from.Town, from.Area) && IsNightmarePoint(to))
            return ordinary.AllowsPosition(from.Town, from.Area, level, from.X, from.Y)
                && to.X <= short.MaxValue && to.Y <= short.MaxValue;
        return false;
    }

    public bool AllowsNpcTransition(LocalTownPoint from, LocalTownPoint to, LocalCharacter character, uint npc)
    {
        if (ordinary.AllowsNpcTransition(from, to, character, npc))
            return true;
        if (!enabled || character.Level < MinimumLevel)
            return false;
        if (npc == 0 && IsNightmarePoint(from) && IsRoom(to.Town, to.Area))
            return ordinary.AllowsPosition(character, to);
        if (npc == LibraryNpcId && IsRoom(from.Town, from.Area) && IsNightmarePoint(to))
            return ordinary.AllowsPosition(character, from)
                && to.X <= short.MaxValue && to.Y <= short.MaxValue;
        return false;
    }
}
