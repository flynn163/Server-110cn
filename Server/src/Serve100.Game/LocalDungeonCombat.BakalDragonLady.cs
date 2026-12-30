using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalDungeonCombatRules
{
    private static uint DragonLadyBossCode(uint dungeonId, LocalDungeonRoom room) =>
        (dungeonId, room.MapId, room.X, room.Y) switch
        {
            (100003153, 100007461, 1, 0) => 109014474,
            (100003155, 100007473, 1, 0) => 109014468,
            (100003159, 100007489, 0, 1) => 109014469,
            _ => 0,
        };

    private static bool HiddenDragonSoldier(LocalDungeonMonster monster) =>
        monster is { BlocksRoom: false, WatcherIntruder: false, Code: 109014490 or 109014491 or 109014492 or 109014525 };

    // 三龙女的首领死亡只清理首领房。队伍仍可在同一局进入后续房间，
    // 仅从当前房移除已上报的龙人，不追加击杀、清房、奖励或通关事实。
    internal static bool IsBakalDragonLadyPassageCleanup(LocalAccountSnapshot account, LocalAssetsSnapshot assets,
        LocalDungeonState run, LocalDungeonRoom room, LocalDungeonMonster monster)
    {
        if (!run.DungeonCleared || run.InCinematicLayer || run.Scene != room || run.RunId == Guid.Empty
            || run.Definition is not { Id: 100003153 or 100003155 or 100003159,
                UsesOrdinaryRewards: false, UsesOrdinaryMonsterDrops: false } dungeon
            || (room.X == dungeon.BossX && room.Y == dungeon.BossY)
            || monster is not { Type: 0, Dummy: false, AiScriptIndex: null } || !HiddenDragonSoldier(monster))
            return false;

        var bossRoom = dungeon.Rooms.FirstOrDefault(r => r.X == dungeon.BossX && r.Y == dungeon.BossY);
        if (bossRoom is null || !run.ClearedRooms.Contains((bossRoom.X, bossRoom.Y)))
            return false;
        uint code = DragonLadyBossCode(dungeon.Id, bossRoom);
        return code != 0 && bossRoom.Monsters.Any(m => m is { Type: 3, BlocksRoom: true, Dummy: false } && m.Code == code)
            && CommittedBossClearRoom(account, assets, run, bossRoom);
    }

    public static ImmutableArray<ushort> BakalDragonLadyCleanupActors(
        LocalDungeonState before, LocalDungeonState after, ushort bossActor)
    {
        if (before.DungeonCleared || !after.DungeonCleared || before.RunId == Guid.Empty
            || before.RunId != after.RunId || before.InCinematicLayer || after.InCinematicLayer
            || before.Definition is not { UsesOrdinaryRewards: false, UsesOrdinaryMonsterDrops: false } dungeon
            || after.Definition != dungeon || before.Scene is not { } scene || after.Scene != scene
            || before.DeadActors.Contains(bossActor) || !after.DeadActors.Contains(bossActor))
            return [];

        var targetRoom = scene;
        uint bossCode = DragonLadyBossCode(dungeon.Id, targetRoom);
        if (bossCode == 0 && dungeon.Rooms.FirstOrDefault(r => r.X == dungeon.BossX && r.Y == dungeon.BossY) is { } bossRoom)
        {
            bossCode = DragonLadyBossCode(dungeon.Id, bossRoom);
            if (bossCode != 0)
                targetRoom = bossRoom;
        }
        if (bossCode == 0)
            return [];

        ushort first = LocalDungeonNavigation.ActorBase(before with { Room = targetRoom });
        int bossIndex = bossActor - first;
        if ((uint)bossIndex >= (uint)targetRoom.Monsters.Length
            || targetRoom.Monsters[bossIndex] is not { Type: 3, BlocksRoom: true } boss || boss.Code != bossCode)
            return [];

        // These fixed PVF spawns start hidden and already have no room-blocking authority.
        var cleanup = ImmutableArray.CreateBuilder<ushort>();
        for (int index = 0; index < targetRoom.Monsters.Length; index++)
        {
            if (!HiddenDragonSoldier(targetRoom.Monsters[index]))
                continue;

            ushort actor = checked((ushort)(first + index));
            if (!before.DeadActors.Contains(actor))
                cleanup.Add(actor);
        }
        return cleanup.ToImmutable();
    }
}
