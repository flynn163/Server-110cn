using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalTrainingSkillEntry(ushort SkillIndex, ushort HitCount, ulong Damage);

public sealed record LocalTrainingModeRecord(ulong TotalDamage, ImmutableArray<LocalTrainingSkillEntry> Skills);

public sealed record LocalTrainingMonsterRecord(
    uint MonsterId,
    uint StopwatchMs,
    uint StopwatchFlag,
    ImmutableDictionary<byte, LocalTrainingModeRecord> Modes);

public sealed record LocalTrainingRoomState(
    ImmutableArray<LocalTrainingMonsterRecord> Monsters,
    bool IsSpecialFlag)
{
    public static readonly LocalTrainingRoomState Empty = new([], false);
}

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalTrainingRoomState? TrainingRoom { get; init; }
}

public sealed record LocalTrainingRoomDamageSaveCommand(
    uint MonsterId,
    byte ModeType,
    ImmutableArray<LocalTrainingSkillEntry> Skills,
    bool IsSpecialFlag) : SessionCommand;

public sealed record LocalTrainingRoomStopwatchSaveCommand(
    uint MonsterId,
    uint StopwatchMs,
    bool IsSpecialFlag) : SessionCommand;

public static class LocalTrainingRoomRules
{
    internal const int Gate = 102;
    internal const uint Dungeon = 5000;

    internal static bool PartyPractice(LocalDungeonDefinition? definition) => definition is
    {
        Id: Dungeon, IsTrainingRoom: true, HellDungeon: false, Difficulty: 0, ChallengeStage: 0,
        EntryFatigueCost: 0, RoomFatigueCost: 0, RunEntryCost: null,
        UsesOrdinaryRewards: false, DisableClearReward: true, DisableDrops: true, DisableExperience: true
    };

    public const int MaxMonsters = 20;
    public const int MaxSkillsPerMode = 64;
    public const byte MaxModeType = 5;

    public static LocalGameplayProfile SaveDamage(
        LocalGameplayProfile profile,
        uint monsterId,
        byte modeType,
        ImmutableArray<LocalTrainingSkillEntry> skills,
        bool isSpecialFlag)
    {
        if (monsterId == 0 || modeType > MaxModeType)
            throw new InvalidDataException("Training room damage target or mode is out of range");

        var boundedSkills = skills.IsDefault
            ? ImmutableArray<LocalTrainingSkillEntry>.Empty
            : skills.Length <= MaxSkillsPerMode
                ? skills
                : skills.Take(MaxSkillsPerMode).ToImmutableArray();

        ulong totalDamage = 0;
        foreach (var entry in boundedSkills)
        {
            totalDamage = ulong.MaxValue - totalDamage < entry.Damage
                ? ulong.MaxValue
                : totalDamage + entry.Damage;
        }

        var current = profile.TrainingRoom ?? LocalTrainingRoomState.Empty;
        var list = current.Monsters.IsDefault ? [] : current.Monsters.ToList();
        int idx = list.FindIndex(m => m.MonsterId == monsterId);
        var modeRecord = new LocalTrainingModeRecord(totalDamage, boundedSkills);

        if (idx >= 0)
        {
            var existing = list[idx];
            var modes = existing.Modes ?? ImmutableDictionary<byte, LocalTrainingModeRecord>.Empty;
            var updated = existing with { Modes = modes.SetItem(modeType, modeRecord) };
            // Move to end (MRU) so oldest unused monsters evict first if capped.
            list.RemoveAt(idx);
            list.Add(updated);
        }
        else
        {
            var modes = ImmutableDictionary<byte, LocalTrainingModeRecord>.Empty.Add(modeType, modeRecord);
            list.Add(new LocalTrainingMonsterRecord(monsterId, 0, 0, modes));
            if (list.Count > MaxMonsters)
                list.RemoveRange(0, list.Count - MaxMonsters);
        }

        var nextState = new LocalTrainingRoomState(
            list.ToImmutableArray(),
            current.IsSpecialFlag || isSpecialFlag);
        return profile with { TrainingRoom = nextState };
    }

    public static LocalGameplayProfile SaveStopwatch(
        LocalGameplayProfile profile,
        uint monsterId,
        uint stopwatchMs,
        bool isSpecialFlag)
    {
        if (monsterId == 0 || stopwatchMs == 0)
            throw new InvalidDataException("Training room stopwatch target or elapsed time is invalid");

        var current = profile.TrainingRoom ?? LocalTrainingRoomState.Empty;
        var list = current.Monsters.IsDefault ? [] : current.Monsters.ToList();
        int idx = list.FindIndex(m => m.MonsterId == monsterId);

        if (idx >= 0)
        {
            var existing = list[idx];
            var updated = existing with { StopwatchMs = stopwatchMs, StopwatchFlag = 1 };
            list.RemoveAt(idx);
            list.Add(updated);
        }
        else
        {
            list.Add(new LocalTrainingMonsterRecord(
                monsterId,
                stopwatchMs,
                1,
                ImmutableDictionary<byte, LocalTrainingModeRecord>.Empty));
            if (list.Count > MaxMonsters)
                list.RemoveRange(0, list.Count - MaxMonsters);
        }

        var nextState = new LocalTrainingRoomState(
            list.ToImmutableArray(),
            current.IsSpecialFlag || isSpecialFlag);
        return profile with { TrainingRoom = nextState };
    }
}
