using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class NextTaskDifficultyInheritTests
{
    private static readonly string HashA = new('A', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Next-task quick enter after C72(1,3,1) + C15(0) + C15(id) inherits King difficulty and allows Loading replay",
            NextTaskInheritsKingDifficultyAndAllowsLoadingReplay);
        yield return ("Next-task quick enter falls back step-by-step when target dungeon lacks higher difficulties or is fixed normal",
            NextTaskFallsBackWhenDifficultyMissingOrFixed);
        yield return ("Next-task quick enter falls back when target 110 normal dungeon difficulty is locked or fame is insufficient",
            NextTaskFallsBackForLockedDifficultyAndInsufficientFame);
        yield return ("Manual dungeon selector C15(0) without C72(1,3,1) keeps player-chosen normal difficulty 0",
            ManualSelectorDoesNotInheritPreviousDifficulty);
        yield return ("Next-task party aligns normal and higher difficulties once and never recharges on loading replay",
            PartyAlignsMinimum);
    }

    private static async Task PartyAlignsMinimum()
    {
        const uint previous = 100002975, next = 100002976;
        foreach (var (leader, follower) in new (byte, byte)[] { (3, 0), (0, 3), (3, 1), (3, 3) })
        {
            await using var f = await LocalPartyDungeonCoordinatorTests.Fixture.Create(2);
            f.Catalog.Definition = f.Catalog.Definition with { Id = next, SelectableDifficulties = [0, 1, 2, 3] };
            foreach (var p in f.Players)
            {
                byte unlocked = p.Identity == f.Leader ? leader : follower;
                await p.Change(c => c with { Gameplay = c.Gameplay with
                {
                    DungeonUnlockedDifficulties = ImmutableDictionary<uint, byte>.Empty.Add(previous, 3).Add(next, unlocked)
                } }, f.Store);
            }
            var account = f.Players[0].Account;
            var exit = new LocalDungeonSettlementState(account.OwnerGuid, account.Epoch, f.Leader.Character, Guid.NewGuid(), 402, true, true)
                { ExitOption = 1, ExitDifficulty = 3, ExitDungeon = previous, ExitGate = 1 };
            exit.MarkNextTaskConfirmed();
            await f.Players[0].Publish(exit);
            var select = await f.Coordinator.ExecuteAsync(f.Leader, new LocalDungeonSelectCommand(next));
            Check.True(select.Accepted, select.Reason ?? select.Status);
            Check.Equal((byte?)3, f.Coordinator.For(f.Leader)!.Run.NextTaskPreferredDifficulty);
            var command = new LocalDungeonEnterCommand(next, true, 0);
            var enter = await f.Coordinator.ExecuteAsync(f.Leader, command);
            Check.True(enter.Accepted, enter.Reason ?? enter.Status);
            var run = f.Coordinator.For(f.Leader)!.Run;
            Check.True(f.Players.All(p => p.Session.Snapshot.Get<LocalDungeonState>() is { } own
                && own.RunId == run.RunId && own.Definition?.Difficulty == Math.Min(leader, follower)));
            int writes = f.Store.Commits;
            Check.True((await f.Coordinator.ExecuteAsync(f.Leader, command)).Accepted);
            Check.Equal(writes, f.Store.Commits);
            Check.Equal(run.RunId, f.Coordinator.For(f.Leader)!.Run.RunId);
        }
    }

    private static async Task NextTaskInheritsKingDifficultyAndAllowsLoadingReplay()
    {
        const uint prevDungeon = 100002975u;
        const uint nextDungeon = 100002976u;
        var character = MakeCharacter(110, 6001, "NextTaskKing") with
        {
            Gameplay = MakeCharacter(110, 6001, "NextTaskKing").Gameplay with
            {
                DungeonUnlockedDifficulties = ImmutableDictionary<uint, byte>.Empty
                    .Add(prevDungeon, 3)
                    .Add(nextDungeon, 3)
            }
        };
        var catalog = new FakeCatalog(
            gate: 324,
            new Dictionary<uint, LocalDungeonDefinition>
            {
                [prevDungeon] = MakeDefinition(prevDungeon, [0, 1, 2, 3]),
                [nextDungeon] = MakeDefinition(nextDungeon, [0, 1, 2, 3])
            });

        var (account, run, settlement) = MakeExitedFromPreviousRun(character, gate: 324, prevDungeon, exitDifficulty: 3, nextTaskConfirmed: true);
        var executor = MakeExecutor(account, gate: 324, catalog);

        // 1. 真实客户端按空格在 C72(1,1,1) + C72(1,3,1) 后会先发 C15(0)，再发 C15(nextDungeon)
        var openSel = (LocalDungeonOutcome)(await executor.ExecuteAsync(
            new LocalDungeonSelectCommand(0), new(account.OwnerGuid, MakeSnapshot(account, run, settlement)), default)).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorOpened, openSel.Result);
        Check.Equal((byte?)3, openSel.Run.NextTaskPreferredDifficulty);
        Check.Equal(0u, openSel.Run.NextTaskTargetDungeon);

        var selOutcome = (LocalDungeonOutcome)(await executor.ExecuteAsync(
            new LocalDungeonSelectCommand(nextDungeon), new(account.OwnerGuid, MakeSnapshot(account, openSel.Run, settlement)), default)).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged, selOutcome.Result);
        Check.Equal((byte?)3, selOutcome.Run.NextTaskPreferredDifficulty);

        // 2. 客户端紧接着发 C16(nextDungeon, difficulty=0)，服务端自动继承王者(3)
        var enterSnap = MakeSnapshot(account, selOutcome.Run, settlement);
        var enterOutcome = (LocalDungeonOutcome)(await executor.ExecuteAsync(
            new LocalDungeonEnterCommand(nextDungeon, NormalOptions: true, QuestHint: 0) { Difficulty = 0 },
            new(account.OwnerGuid, enterSnap), default)).Outcome!;
        Check.Equal(LocalDungeonStatus.EntryStarted, enterOutcome.Result);
        Check.Equal((byte)3, enterOutcome.Run.Definition!.Difficulty);
        Check.Equal((byte?)0, enterOutcome.Run.NextTaskOriginalDifficulty);
        Check.True(enterOutcome.Run.NextTaskPreferredDifficulty is null);

        // 3. Loading 阶段重放同一帧 C16(nextDungeon, difficulty=0) 不冲突
        var replaySnap = MakeSnapshot(account, enterOutcome.Run, LocalDungeonSettlementState.Empty);
        var replayOutcome = (LocalDungeonOutcome)(await executor.ExecuteAsync(
            new LocalDungeonEnterCommand(nextDungeon, NormalOptions: true, QuestHint: 0) { Difficulty = 0 },
            new(account.OwnerGuid, replaySnap), default)).Outcome!;
        Check.Equal(LocalDungeonStatus.EntryReplay, replayOutcome.Result);
        Check.Equal((byte)3, replayOutcome.Run.Definition!.Difficulty);

        // 4. 一次性标记已被消费：若再次从 Idle 打开 C15(0)，不会重复继承
        var reOpen = (LocalDungeonOutcome)(await executor.ExecuteAsync(
            new LocalDungeonSelectCommand(0), new(account.OwnerGuid, MakeSnapshot(account, run, settlement)), default)).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorOpened, reOpen.Result);
        Check.True(reOpen.Run.NextTaskPreferredDifficulty is null);
    }

    private static async Task NextTaskFallsBackWhenDifficultyMissingOrFixed()
    {
        const uint prevDungeon = 9001u;
        const uint cappedDungeon = 9002u; // 仅支持 0..2（最高勇士）
        const uint fixedDungeon = 9003u;  // 固定普通难度 0（SelectableDifficulties 为空）
        var character = MakeCharacter(110, 6002, "NextTaskFallback");
        var catalog = new FakeCatalog(
            gate: 2,
            new Dictionary<uint, LocalDungeonDefinition>
            {
                [prevDungeon] = MakeDefinition(prevDungeon, [0, 1, 2, 3, 4]),
                [cappedDungeon] = MakeDefinition(cappedDungeon, [0, 1, 2]),
                [fixedDungeon] = MakeDefinition(fixedDungeon, [])
            });

        // A. 上一张打噩梦(4) -> 下一张最高勇士(2) -> 自动回退到 2
        {
            var (account, run, settlement) = MakeExitedFromPreviousRun(character, gate: 2, prevDungeon, exitDifficulty: 4);
            var executor = MakeExecutor(account, gate: 2, catalog);
            var sel = (LocalDungeonOutcome)(await executor.ExecuteAsync(
                new LocalDungeonSelectCommand(cappedDungeon), new(account.OwnerGuid, MakeSnapshot(account, run, settlement)), default)).Outcome!;
            var ent = (LocalDungeonOutcome)(await executor.ExecuteAsync(
                new LocalDungeonEnterCommand(cappedDungeon, NormalOptions: true, QuestHint: 0) { Difficulty = 0 },
                new(account.OwnerGuid, MakeSnapshot(account, sel.Run, settlement)), default)).Outcome!;
            Check.Equal(LocalDungeonStatus.EntryStarted, ent.Result);
            Check.Equal((byte)2, ent.Run.Definition!.Difficulty);
        }

        // B. 上一张打王者(3) -> 下一张为固定普通(0) -> 自动回退到 0
        {
            var (account, run, settlement) = MakeExitedFromPreviousRun(character, gate: 2, prevDungeon, exitDifficulty: 3);
            var executor = MakeExecutor(account, gate: 2, catalog);
            var sel = (LocalDungeonOutcome)(await executor.ExecuteAsync(
                new LocalDungeonSelectCommand(fixedDungeon), new(account.OwnerGuid, MakeSnapshot(account, run, settlement)), default)).Outcome!;
            var ent = (LocalDungeonOutcome)(await executor.ExecuteAsync(
                new LocalDungeonEnterCommand(fixedDungeon, NormalOptions: true, QuestHint: 0) { Difficulty = 0 },
                new(account.OwnerGuid, MakeSnapshot(account, sel.Run, settlement)), default)).Outcome!;
            Check.Equal(LocalDungeonStatus.EntryStarted, ent.Result);
            Check.Equal((byte)0, ent.Run.Definition!.Difficulty);
            Check.True(ent.Run.NextTaskOriginalDifficulty is null);
        }
    }

    private static async Task NextTaskFallsBackForLockedDifficultyAndInsufficientFame()
    {
        const uint prevDungeon = 100002975u;
        const uint nextDungeon = 100002976u; // Leveling110Ids，受逐级解锁与名望门槛约束
        ImmutableArray<uint?> fameTable = [0u, 10000u, 20000u, 30000u];
        var catalog = new FakeCatalog(
            gate: 324,
            new Dictionary<uint, LocalDungeonDefinition>
            {
                [prevDungeon] = MakeDefinition(prevDungeon, [0, 1, 2, 3], fameTable),
                [nextDungeon] = MakeDefinition(nextDungeon, [0, 1, 2, 3], fameTable)
            });

        // A. 目标图只解锁到冒险(1)，即使名望足够 35000，也必须回退到 1（不报错）
        {
            var baseChar = MakeCharacter(110, 6003, "LockedFallback");
            var character = baseChar with
            {
                Gameplay = baseChar.Gameplay with
                {
                    DungeonUnlockedDifficulties = ImmutableDictionary<uint, byte>.Empty
                        .Add(prevDungeon, 3)
                        .Add(nextDungeon, 1)
                }
            };
            var (account, run, settlement) = MakeExitedFromPreviousRun(character, gate: 324, prevDungeon, exitDifficulty: 3);
            var executor = MakeExecutor(account, gate: 324, catalog, fame: 35000u);
            var sel = (LocalDungeonOutcome)(await executor.ExecuteAsync(
                new LocalDungeonSelectCommand(nextDungeon), new(account.OwnerGuid, MakeSnapshot(account, run, settlement)), default)).Outcome!;
            var ent = (LocalDungeonOutcome)(await executor.ExecuteAsync(
                new LocalDungeonEnterCommand(nextDungeon, NormalOptions: true, QuestHint: 0) { Difficulty = 0 },
                new(account.OwnerGuid, MakeSnapshot(account, sel.Run, settlement)), default)).Outcome!;
            Check.Equal(LocalDungeonStatus.EntryStarted, ent.Result);
            Check.Equal((byte)1, ent.Run.Definition!.Difficulty);
        }

        // B. 目标图已解锁王者(3)，但名望仅 22000（不够王者 30000，够勇士 20000）-> 自动回退到 2
        {
            var baseChar = MakeCharacter(110, 6004, "FameFallback");
            var character = baseChar with
            {
                Gameplay = baseChar.Gameplay with
                {
                    DungeonUnlockedDifficulties = ImmutableDictionary<uint, byte>.Empty
                        .Add(prevDungeon, 3)
                        .Add(nextDungeon, 3)
                }
            };
            var (account, run, settlement) = MakeExitedFromPreviousRun(character, gate: 324, prevDungeon, exitDifficulty: 3);
            var executor = MakeExecutor(account, gate: 324, catalog, fame: 22000u);
            var sel = (LocalDungeonOutcome)(await executor.ExecuteAsync(
                new LocalDungeonSelectCommand(nextDungeon), new(account.OwnerGuid, MakeSnapshot(account, run, settlement)), default)).Outcome!;
            var ent = (LocalDungeonOutcome)(await executor.ExecuteAsync(
                new LocalDungeonEnterCommand(nextDungeon, NormalOptions: true, QuestHint: 0) { Difficulty = 0 },
                new(account.OwnerGuid, MakeSnapshot(account, sel.Run, settlement)), default)).Outcome!;
            Check.Equal(LocalDungeonStatus.EntryStarted, ent.Result);
            Check.Equal((byte)2, ent.Run.Definition!.Difficulty);
        }
    }

    private static async Task ManualSelectorDoesNotInheritPreviousDifficulty()
    {
        const uint prevDungeon = 100002975u;
        const uint nextDungeon = 100002976u;
        var baseChar = MakeCharacter(110, 6005, "ManualSelect");
        var character = baseChar with
        {
            Gameplay = baseChar.Gameplay with
            {
                DungeonUnlockedDifficulties = ImmutableDictionary<uint, byte>.Empty
                    .Add(prevDungeon, 3)
                    .Add(nextDungeon, 3)
            }
        };
        var catalog = new FakeCatalog(
            gate: 324,
            new Dictionary<uint, LocalDungeonDefinition>
            {
                [prevDungeon] = MakeDefinition(prevDungeon, [0, 1, 2, 3]),
                [nextDungeon] = MakeDefinition(nextDungeon, [0, 1, 2, 3])
            });

        var (account, run, settlement) = MakeExitedFromPreviousRun(character, gate: 324, prevDungeon, exitDifficulty: 3, nextTaskConfirmed: false);
        var executor = MakeExecutor(account, gate: 324, catalog);

        // 玩家按 F11 选择其他地下城：先发 C15(0) 打开选图界面，再发 C15(nextDungeon) + C16(nextDungeon, 0)
        var openSel = (LocalDungeonOutcome)(await executor.ExecuteAsync(
            new LocalDungeonSelectCommand(0), new(account.OwnerGuid, MakeSnapshot(account, run, settlement)), default)).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorOpened, openSel.Result);
        Check.True(openSel.Run.NextTaskPreferredDifficulty is null);

        var ackSel = (LocalDungeonOutcome)(await executor.ExecuteAsync(
            new LocalDungeonSelectCommand(nextDungeon), new(account.OwnerGuid, MakeSnapshot(account, openSel.Run, settlement)), default)).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorAcknowledged, ackSel.Result);
        Check.True(ackSel.Run.NextTaskPreferredDifficulty is null);

        var ent = (LocalDungeonOutcome)(await executor.ExecuteAsync(
            new LocalDungeonEnterCommand(nextDungeon, NormalOptions: true, QuestHint: 0) { Difficulty = 0 },
            new(account.OwnerGuid, MakeSnapshot(account, ackSel.Run, settlement)), default)).Outcome!;
        Check.Equal(LocalDungeonStatus.EntryStarted, ent.Result);
        Check.Equal((byte)0, ent.Run.Definition!.Difficulty);
    }

    private static LocalDungeonExecutor MakeExecutor(LocalAccountSnapshot account, int gate, ILocalDungeonCatalog catalog, uint? fame = null)
    {
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        var ch = account.Selected!;
        store.Seed(account, new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, ch.Id, ch.Revision, []));
        return new LocalDungeonExecutor(store, new StubTowns(gate), catalog, new FoundationExecutor(),
            client110Fame: fame is { } f ? (_, _, _) => f : null);
    }

    private static (LocalAccountSnapshot Account, LocalDungeonState Run, LocalDungeonSettlementState Settlement) MakeExitedFromPreviousRun(
        LocalCharacter character, int gate, uint prevDungeon, byte exitDifficulty, bool nextTaskConfirmed = true)
    {
        Guid owner = Guid.NewGuid();
        var account = new LocalAccountSnapshot("cloud:" + character.Id, owner, 1, LocalEntryPhase.TownReady, [character], character);
        var run = LocalDungeonState.Empty with { Owner = owner, Epoch = 1, CharacterId = character.Id, Phase = LocalDungeonPhase.Idle, Gate = gate };
        var settlement = new LocalDungeonSettlementState(owner, 1, character.Id, Guid.NewGuid(), 402, ResultSent: true, LayoutSent: true, EmptyCardRevealed: true)
        {
            ExitOption = 1,
            ExitBody = Convert.ToBase64String(new byte[] { 1, 1, 1 }),
            ExitDungeon = prevDungeon,
            ExitGate = gate,
            ExitDifficulty = exitDifficulty
        };
        if (nextTaskConfirmed)
            settlement.MarkNextTaskConfirmed();
        return (account, run, settlement);
    }

    private static SessionSnapshot MakeSnapshot(LocalAccountSnapshot account, LocalDungeonState run, LocalDungeonSettlementState settlement)
        => new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot), account)
            .Add(typeof(LocalDungeonState), run)
            .Add(typeof(LocalDungeonSettlementState), settlement));

    private static LocalCharacter MakeCharacter(byte level, ushort id, string name)
    {
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var baseChar = new LocalCharacter(id, 0, name, 0, level, 1, 0,
            stats, 126, 2, 200, 200, 0, 1, HashA);
        var progression = LocalProgressionState.Empty with
        {
            Hp = 10000,
            Mp = 8000,
            Fatigue = 156,
            FatigueDay = 20261218
        };
        return baseChar with
        {
            Gameplay = LocalSkillBuilds.ApplyProgression(
                baseChar.Gameplay with { Initialized = true },
                progression)
        };
    }

    private static LocalDungeonDefinition MakeDefinition(uint id, ImmutableArray<byte> selectableDifficulties, ImmutableArray<uint?> fameByDifficulty = default)
    {
        var room = new LocalDungeonRoom(0, 0, 100009001, [new(109019001, 110, 3, BlocksRoom: true)]);
        return new LocalDungeonDefinition(id, 1, 0, 0, 0, room)
        {
            Rooms = [room],
            ResourceHash = HashA,
            SelectableDifficulties = selectableDifficulties,
            Client110FameByDifficulty = fameByDifficulty
        };
    }

    private sealed class StubTowns(int gate) : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => false;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => true;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => true;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
        public int? DungeonGate(ushort town, ushort area) => gate;
    }

    private sealed class FakeCatalog(int gate, Dictionary<uint, LocalDungeonDefinition> definitions) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int g, byte level) => g == gate ? [.. definitions.Keys.Order()] : [];
        public ImmutableArray<uint> AvailableForCharacter(int g, LocalCharacter character) => Available(g, character.Level);
        public LocalDungeonDefinition? Get(int g, uint id, byte level) => g == gate ? definitions.GetValueOrDefault(id) : null;
        public LocalDungeonDefinition? GetForCharacter(int g, uint id, LocalCharacter character, uint questHint, ImmutableArray<ushort> eligibleQuests)
            => GetForCharacter(g, id, character, questHint, eligibleQuests, 0);
        public LocalDungeonDefinition? GetForCharacter(int g, uint id, LocalCharacter character, uint questHint, ImmutableArray<ushort> eligibleQuests, byte difficulty)
            => GetForCharacter(g, id, character, questHint, eligibleQuests, difficulty, 0);
        public LocalDungeonDefinition? GetForCharacter(int g, uint id, LocalCharacter character, uint questHint, ImmutableArray<ushort> eligibleQuests, byte difficulty, uint seed)
            => GetForCharacter(g, id, character, questHint, eligibleQuests, difficulty, seed, 0);
        public LocalDungeonDefinition? GetForCharacter(int g, uint id, LocalCharacter character, uint questHint, ImmutableArray<ushort> eligibleQuests, byte difficulty, uint seed, ushort challengeStage)
        {
            if (g != gate || !definitions.TryGetValue(id, out var def))
                return null;
            return def.SelectDifficulty(difficulty);
        }
        public bool IsQuestDestination(int g, uint dungeon, LocalQuestDefinition quest) => false;
    }
}
