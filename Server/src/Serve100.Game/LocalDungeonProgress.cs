using System.Collections.Immutable;

namespace Serve100.Game;

// The ordinary village entrance has two routes. Quest 3352 uses a different, fixed exit.
public sealed record LocalVillageElevator(DateTimeOffset Deadline, DateTimeOffset? ClearedAt = null)
{
    public const byte Right = 1, Left = 2;
    public const int LimitSeconds = 60;

    internal static LocalVillageElevator Start(DateTimeOffset loaded, bool alreadyCleared)
        => new(loaded.AddSeconds(LimitSeconds), alreadyCleared ? loaded : null);

    public byte LandingAt(DateTimeOffset now)
    {
        if (ClearedAt is { } cleared) return cleared < Deadline ? Right : Left;
        return now >= Deadline ? Left : (byte)0;
    }

    // The crash can start with enemies alive. Killing the last one after impact
    // opens the left exit immediately, without starting a second descent.
    public byte OpenExitAt(DateTimeOffset now, DateTimeOffset? notifiedAt = null)
    {
        if (ClearedAt is not { } cleared || now < cleared) return 0;
        byte landing = LandingAt(now);
        var started = landing == Right ? cleared : Deadline;
        if (notifiedAt is { } sent && sent > started) started = sent;
        var duration = TimeSpan.FromSeconds(landing == Right ? 6 : 8);
        return now - started >= duration ? landing : (byte)0;
    }
}

// The party world owns the committed instance. Drafts are cheap immutable copies.
// Keep personal clocks, inventory, rewards, revive state and receipts on the member.
internal sealed record LocalDungeonProgress(
    Guid RunId,
    ImmutableHashSet<ushort> DeadActors,
    ImmutableHashSet<(byte X, byte Y)> ClearedRooms,
    bool DungeonCleared)
{
    internal static LocalDungeonProgress Empty { get; } = new(Guid.Empty, [], [], false);

    internal bool SameFacts(LocalDungeonProgress other) =>
        ReferenceEquals(this, other) ||
        RunId == other.RunId && DungeonCleared == other.DungeonCleared &&
        DeadActors.SetEquals(other.DeadActors) && ClearedRooms.SetEquals(other.ClearedRooms);
}

public sealed partial class LocalDungeonCombatExecutor
{
    // Shared by the individual report and the batched writer. Both call this only
    // after the original actor, body and receipt checks and before granting rewards.
    private (LocalDungeonState Run, bool RoomCleared, bool DungeonCleared) AdvanceDeath(
        LocalDungeonState before, LocalCharacter character, ImmutableArray<LocalDungeonGroundDrop> ground,
        LocalDungeonSummonState? summon,
        LocalDungeonRoom room, LocalDungeonMonster monster, ushort actor, bool removal,
        bool cinematic, LocalDungeonDeathCommand report, uint? elapsed)
    {
        var next = before with
        {
            NativeSummon = summon,
            GroundDrops = before.GroundDrops.AddRange(ground.Select(d => new KeyValuePair<uint, LocalDungeonGroundDrop>(d.ObjectKey, d))),
            NextGroundSlot = checked(before.NextGroundSlot + ground.Length),
            DeadActors = before.DeadActors.Add(actor),
            PendingBossCleanup = before.PendingBossCleanup.Remove(actor)
        };
        bool cleared = LocalDungeonCombatRules.ClearsRoomAfterDeath(character, quests, before, next, room, monster, removal);
        if (cleared)
        {
            next = next with { ClearedRooms = next.ClearedRooms.Add((room.X, room.Y)) };
            if (room.MapId == 16408 && before.VillageElevator is { ClearedAt: null } elevator)
                next = next with { VillageElevator = elevator with { ClearedAt = report.ReceivedAt } };
        }
        bool complete = LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(before, next, room, cleared, cinematic, character, quests);
        if (!complete) return (next, cleared, false);

        next = next with { DungeonCleared = true, ClearElapsedMilliseconds = elapsed ?? Elapsed(before.StartedAtTimestamp) };
        if (!removal && !report.GmAuthorized)
        {
            var hidden = LocalDungeonCombatRules.BakalDragonLadyCleanupActors(before, next, actor);
            if (!hidden.IsEmpty)
                next = next with
                {
                    DeadActors = next.DeadActors.Union(hidden),
                    PendingBossCleanup = next.PendingBossCleanup.RemoveRange(hidden)
                };
        }
        return (next, cleared, true);
    }
}
