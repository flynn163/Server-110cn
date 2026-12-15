using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class Client110AdvancedDungeonNaturalFlowTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Meister clear retry after failed grid notification records weekly reward usage exactly once",
            Client110AdvancedAndNoblesseTests.MeisterClearRetryAfterFailedNotice);
        string? pvf = Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        string? profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if (!string.IsNullOrWhiteSpace(pvf) && !string.IsNullOrWhiteSpace(profile))
            yield return ("110CN actual PVF advanced terminal deaths commit clear receipts and forest routes reach their own terminal",
                () => NaturalDeaths(pvf, profile));
    }

    private static async Task NaturalDeaths(string pvf, string profile)
    {
        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalogQuests = new LocalQuestCatalog(provider);
        catalogQuests.Prepare();
        var catalog = new LocalDungeonCatalog(provider, catalogQuests);
        var quests = new LocalGameplayRulesTests.QuestCatalog();
        // This route also commits account-wide Storm's Wrath progress, absent from the legacy SQLite fixture.
        await using var database = await MySqlTestDatabase.CreateAsync();
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease, fastRuntimePath: true);
        LocalAccountSnapshot account;
        using (var write = await store.PrepareLoginAsync(Guid.NewGuid(), default)) { write.Commit(); account = write.Proposed; }
        using (var write = await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.CharacterList }, false, default))
        { write.Commit(); account = write.Proposed; }
        var template = new LocalEntryTests.SyntheticTemplates().Get(0)! with
        {
            Gameplay = new([], new(0, 110, 0, 0x21, 156, 156, 0, 10000, 8000), LocalQuestState.Empty, true)
        };
        using (var write = await store.PrepareCreateAsync(account, "NATURAL", template, 1, default)) { write.Commit(); account = write.Proposed; }
        using (var write = await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.Selected, Selected = account.Characters.Single() }, false, default))
        { write.Commit(); account = write.Proposed; }
        using (var write = await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.TownReady }, false, default))
        { write.Commit(); account = write.Proposed; }
        var assets = await store.ReadAssetsAsync(account, default);
        using (var write = await store.PrepareGameplayChangeAsync(account, assets, account.Selected! with { Level = 110 }, assets, default))
        { write.Commit(); account = write.ProposedAccount; assets = write.ProposedAssets; }
        Check.Equal((byte)110, account.Selected!.Level);
        var sqliteCombat = new LocalDungeonCombatExecutor(store, quests, new Level110Progression(),
            new ZeroExperience(), new FoundationExecutor(), enabled: true);

        (int Gate, uint[] Dungeons)[] routes =
        [
            (358, [100003392, 100003393]),
            (323, [400001392]), (325, LocalDungeonCatalog.NoblesseCodeBoardDungeonIds),
            (328, [100002627]), (340, [100003221, 100003295, 400002192]),
            (346, [100003315]), (350, [100003305]),
            (355, [100003322, 100003323, 100003324, 100003325]),
            (356, [100003312]), (357, [100003318])
        ];
        foreach (var (gate, dungeons) in routes)
        foreach (uint dungeon in dungeons)
        foreach (byte difficulty in dungeon == 100003325 ? new byte[] { 0, 3 } : new byte[] { 0 })
        {
            var sqliteAccount = account;
            var sqliteAssets = assets;
            var combat = sqliteCombat;
            ILocalAssetsStore runStore = store;
            Client110BakalRaidTests.InMemoryBakalMailStore? stormStore = null;
            var definition = catalog.GetForCharacter(gate, dungeon, account.Selected!, 0, [], difficulty, 0)
                ?? throw new InvalidOperationException($"Missing gate {gate}, dungeon {dungeon}, difficulty {difficulty}");
            if (gate == 358) VerifyForestRoute(gate, definition);
            // These inputs isolate death/clear persistence. Admission, drops and rewards have separate tests.
            definition = definition with { DisableDrops = true, DisableExperience = true, DisableClearReward = true };
            var room = LocalDungeonNavigation.OrderedRooms(definition).Single(r => r.X == definition.BossX && r.Y == definition.BossY);
            var run = new LocalDungeonState(account.OwnerGuid, account.Epoch, account.Selected!.Id,
                LocalDungeonPhase.Ready, gate, [dungeon], definition)
            {
                RunId = Guid.NewGuid(), Room = room, ActorFirst = 402, RewardLevel = 110,
                InitializedRooms = ImmutableHashSet.Create((room.X, room.Y))
            };
            if (LocalStormWrathWeeklyRules.Supports(dungeon))
            {
                // The legacy SQLite fixture has no account Adventure storage.
                // Each variant needs its own first weekly admission and clear.
                stormStore = new Client110BakalRaidTests.InMemoryBakalMailStore();
                stormStore.Seed(account, assets);
                runStore = stormStore;
                combat = new LocalDungeonCombatExecutor(runStore, quests, new Level110Progression(),
                    new ZeroExperience(), new FoundationExecutor(), enabled: true);
                var now = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
                var admission = LocalStormWrathWeeklyRules.Admission(account, now);
                run = run with { StormWrathWeek = admission.Week };
                var nextAssets = LocalStormWrathWeeklyRules.Attach(assets, run);
                var hero = account.Selected!;
                hero = hero with { Gameplay = hero.Gameplay with
                { Progression = LocalProgressionRules.ChargeFatigue(hero.Gameplay.Progression, now, true, cost: admission.Cost) } };
                using var write = await runStore.PrepareGameplayChangeAsync(account, assets, hero, nextAssets, default);
                write.Commit(); account = write.ProposedAccount; assets = write.ProposedAssets;
                LocalStormWrathWeeklyRules.RequireAdmission(stormStore.Account, run);
            }
            string label = $"gate={gate} dungeon={dungeon} maze={definition.MazeIndex} map={room.MapId}";
            CommandContext Context() => new(account.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), account).Add(typeof(LocalAssetsSnapshot), assets).Add(typeof(LocalDungeonState), run)));
            ushort first = LocalDungeonNavigation.ActorBase(run);
            var required = room.Monsters.Select((monster, index) => (monster, index))
                .Where(row => RequiredDeath(definition, row.monster)).ToArray();
            Check.True(required.Length > 0, $"{label}: terminal has no required generated actors");
            foreach (var (_, index) in required)
            {
                ushort actor = checked((ushort)(first + index));
                byte[] body = new byte[88];
                BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), account.Selected!.Id);
                body[30] = 1;
                var command = new LocalDungeonDeathCommand(actor, account.Selected.Id, body.ToImmutableArray());
                var effect = await combat.ExecuteAsync(command, Context(), default);
                var outcome = (LocalDungeonCombatOutcome)(effect.Prepared?.Success.Outcome ?? effect.Outcome)!;
                Check.True(effect.Prepared is not null && outcome.Result == LocalDungeonCombatStatus.Accepted,
                    $"{label}: actor {actor}/{room.Monsters[index].Code} death was not prepared: {outcome.Result} {outcome.Reason}");
                using (effect.Prepared!) effect.Prepared!.Commit();
                account = outcome.Account;
                assets = outcome.Assets!;
                run = outcome.Run;
                Check.True(run.DeadActors.Contains(actor), $"{label}: death not published");
                var proof = LocalDungeonCombatRules.ReadCommittedDeath(account, assets, run, room, actor);
                Check.Equal(run.DungeonCleared, proof.DungeonCleared);
                var replay = await combat.ExecuteAsync(command, Context(), default);
                Check.Equal(LocalDungeonCombatStatus.Replay, ((LocalDungeonCombatOutcome)replay.Outcome!).Result);
                Check.True(replay.Prepared is null, $"{label}: duplicate death attempted a second write");
                if (run.DungeonCleared) break;
            }
            Check.True(run.DungeonCleared, $"{label}: natural terminal deaths did not clear the dungeon");
            var persisted = await runStore.ReadAssetsAsync(account, default);
            Check.True(persisted.Receipts.Keys.Any(key => key.StartsWith($"dungeon-death:{run.RunId:N}:", StringComparison.Ordinal)),
                $"{label}: permanent death receipt is missing");
            if (stormStore is not null)
            {
                var week = stormStore.Account.Adventure.StormWrathWeek;
                Check.True(week?.Week == run.StormWrathWeek
                    && week.Cleared.Contains(run.CharacterId), $"{label}: weekly clear was not recorded");
                account = sqliteAccount;
                assets = sqliteAssets;
            }
            Console.WriteLine($"NATURAL_CLEAR {label} dead={run.DeadActors.Count} UI=NOT_OBSERVED");
        }
        using var login = await new MySqlStateStore(lease).PrepareLoginAsync(Guid.NewGuid(), default);
        var weekly = login.Proposed.Adventure.StormWrathWeek;
        Check.True(weekly is not null && weekly.Week == account.Adventure.StormWrathWeek?.Week
            && weekly.Bound.Contains(account.Selected!.Id) && weekly.Cleared.Contains(account.Selected.Id),
            "Weekly admission and clear must survive a fresh login");
    }

    private static bool RequiredDeath(LocalDungeonDefinition definition, LocalDungeonMonster monster)
        => definition.Id switch
        {
            400001974 => monster.Code == 407003975,
            400001978 => monster.Code == 407003785,
            100003315 => monster.Code == 109015855,
            100003325 when definition.MazeIndex == 0 => monster.Code == LocalDungeonCombatRules.GaeBolgHerzMonsterCode,
            100003325 when definition.MazeIndex == 1 => monster.Code == 109015730,
            400002003 or 400002004 or 400002008 or 400002012 or 400002013 or 400002014
                => monster.BlocksRoom && monster.Code is not (407003980 or 407004030),
            _ => monster.BlocksRoom
        };

    private static void VerifyForestRoute(int gate, LocalDungeonDefinition definition)
    {
        var start = new LocalDungeonState(Guid.NewGuid(), 1, 1001, LocalDungeonPhase.Ready, gate, [definition.Id], definition)
        { Room = definition.Start, ActorFirst = 402 };
        var visited = new HashSet<(byte, byte)> { (definition.Start.X, definition.Start.Y) };
        var pending = new Queue<LocalDungeonRoom>();
        pending.Enqueue(definition.Start);
        bool reachedTerminal = false;
        while (pending.TryDequeue(out var room))
        {
            var before = start with { Room = room };
            ushort first = LocalDungeonNavigation.ActorBase(before);
            var after = before with
            {
                DeadActors = room.Monsters.Select((monster, index) => (monster, index)).Where(row => row.monster.BlocksRoom)
                    .Select(row => checked((ushort)(first + row.index))).ToImmutableHashSet()
            };
            bool cleared = LocalDungeonCombatRules.RoomCleared(after, room);
            bool terminal = LocalDungeonCombatRules.IsDungeonClearedAfterRoomClear(before, after, room, cleared, false);
            bool expected = room.X == definition.BossX && room.Y == definition.BossY;
            Check.True(terminal == expected, $"Forest {definition.Id} map {room.MapId}: terminal={terminal}, expected={expected}");
            if (terminal) { reachedTerminal = true; continue; }
            after = after with { ClearedRooms = after.ClearedRooms.Add((room.X, room.Y)) };
            foreach (var target in LocalDungeonNavigation.OrderedRooms(definition))
            {
                if (visited.Contains((target.X, target.Y))) continue;
                try { LocalDungeonNavigation.Destination(after, target.X, target.Y); }
                catch (InvalidDataException) { continue; }
                visited.Add((target.X, target.Y));
                pending.Enqueue(target);
            }
        }
        Check.True(reachedTerminal, $"Forest {definition.Id}: terminal is unreachable");
    }

    private sealed class ZeroExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash => new('B', 64);
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 0;
    }

    private sealed class Level110Progression : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => 110;
        public long ThresholdForNext(byte level) => long.MaxValue;
        public ushort SkillPointsAtLevel(byte level) => 0;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }
}
