using System.Collections.Immutable;

namespace Serve100.Game;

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
        bool cinematic, bool gmAuthorized, uint? elapsed)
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
            next = next with { ClearedRooms = next.ClearedRooms.Add((room.X, room.Y)) };
        bool complete = LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(before, next, room, cleared, cinematic);
        if (!complete) return (next, cleared, false);

        next = next with { DungeonCleared = true, ClearElapsedMilliseconds = elapsed ?? Elapsed(before.StartedAtTimestamp) };
        if (!removal && !gmAuthorized)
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
