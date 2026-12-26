using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110AllQuestsAndMazesGateTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN ordinary dungeon real PVF selects the requested difficulty and its maze", OrdinaryDifficultyLayouts);
        if (File.Exists(StartupPvfPath) && File.Exists(StartupProfilePath))
        {
            yield return ("110CN full dungeon and Weiyang drop preparation retains every first-hunt source", FullDropPreparation);
            yield return ("110CN town status fatigue potion uses only the server-owned C507 action", TownFatigueOwnership);
            foreach (uint id in new uint[] { 10333719, 10332385 })
                yield return ($"110CN town status speed potion {id} consumes once and keeps its ten-minute cooldown", () => TownStatusSpeedPotion(id));
        }
        yield return ("110CN all-category quest parsing, self-collision filter, multi-tag grade, percent exp & dungeon objective variants",
            AllCategoriesQuestParsingObjectivesAndAutonomousClientAction);
        yield return ("110CN relaxed story maze move receipts, wildcard warps, non-Type3 boss clear synthesis & scripted deaths",
            RelaxedStoryMazeMoveWarpsAllClearBossAndScriptedDeaths);
        yield return ("110CN GM Web complete_active emergency jump clears active ordinary and question quests atomically",
            GmWebCompleteActiveQuestsEmergencyJump);
        yield return ("110CN GM Web complete_active emergency jump preserves awakening, advancement, skill, TP and expert-job quests",
            GmWebCompleteActiveQuestsPreservesProgression);
        yield return ("110CN gateway no-reply opcodes, C744/C735/C782 padding trim, mixed archer job mask & town speed potion",
            GatewayProtocolGuardTownSpeedPotionAndMixedArcherCashRules);
        yield return ("110CN quest chain fixes: C467 image comm, ExtraCinematicLayers, HuntEnemy(kind=1), dynamic ReachRange, retired prereqs/rewards & dynamic scenery",
            QuestChainMultilayerImageCommAndReachRangeFixes);
        yield return ("110CN growth guide auto-accept, N561 group3, N2437 scan, Q22484 fusion, capacity isolation & C33/C34 claim loop",
            GrowthGuideAutoAcceptN561Group3N2437AndClaimLoop);
        if (File.Exists(StartupPvfPath) && File.Exists(StartupProfilePath))
            yield return ("110CN actual PVF gate: 3459/3459 quests supported, 0 unavailable mazes & 2076/2076 BFS boss clearability",
                ActualPvfAll3459QuestsAnd2076MazesFullReachabilityAndClearabilityGate);
    }

    private static string StartupPvfPath => Environment.GetEnvironmentVariable("DNF110_PVF_PATH")
        ?? @"C:\Games\110CN\110CN\Script.pvf";
    private static string StartupProfilePath => Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
        ?? @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";

    private static Task FullDropPreparation()
    {
        string pvfPath = StartupPvfPath, profilePath = StartupProfilePath;
        Check.True(File.Exists(pvfPath) && File.Exists(profilePath), "Full startup regression requires the matching 110CN PVF");
        using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(pvf);
        quests.Prepare();
        var items = new LocalPvfItemTemplates(pvf);
        var wisdom = new LocalWisdomEquipmentCatalog(pvf, items, new LocalOculusBossEquipmentCatalog(pvf, items));
        wisdom.Prepare();
        var dungeons = new LocalDungeonCatalog(pvf, quests, wisdom,
            tutorials: new LocalTutorialCatalog(pvf), guildDungeons: new LocalGuildDungeonCatalog(pvf));
        var weiyang = new LocalWeiyangDungeonCatalog(pvf);
        var chests = new LocalWeiyangStaticChestCatalog(weiyang, new LocalWeiyangRuntimeCatalog(pvf, weiyang));
        chests.Prepare();
        var definitions = dungeons.PreparedDefinitions().AddRange(chests.PreparedStaticChestDefinitions);
        Check.True(definitions.Length > 4096, "Full production input must exercise the formerly exceeded first-hunt capacity");
        Check.True(definitions.Count(d => d.AllowsOrdinaryMonsterDrops) <= 4096);
        var drops = new LocalDungeonDropCatalog(pvf, items, wisdom);
        Check.True(drops.Prepare(definitions) > 0);
        Check.True(drops.FirstHuntPolicy is not null);
        foreach (var definition in definitions)
            Check.True(drops.FirstHuntPolicy!.Matches(definition),
                $"Missing first-hunt source D{definition.Id}/M{definition.MazeIndex}");
        static void RejectedBy(Action prepare, string expected)
        {
            try { prepare(); }
            catch (InvalidDataException error)
            {
                Check.True(error.Message.StartsWith(expected, StringComparison.Ordinal), error.Message);
                return;
            }
            throw new InvalidOperationException("Expected rejection: " + expected);
        }
        RejectedBy(() => new LocalDungeonDropCatalog(pvf, items, wisdom)
            .Prepare(Enumerable.Repeat(definitions[0] with { UsesOrdinaryMonsterDrops = false }, 8193)),
            "First-hunt source preparation capacity is invalid: observed=8193, maximum=8192");
        RejectedBy(() => new LocalDungeonDropCatalog(pvf, items, wisdom)
            .Prepare([definitions[0] with { ResourceHash = "invalid" }]),
            "First-hunt source identity is invalid:");
        return Task.CompletedTask;
    }

    private static async Task OrdinaryDifficultyLayouts()
    {
        const string pvf = @"C:\Games\110CN\110CN\Script.pvf";
        const string profile = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (!File.Exists(pvf) || !File.Exists(profile))
            return;

        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new LocalDungeonCatalog(provider);
        var character = CreateTestCharacter();
        (int Gate, uint Dungeon)[] examples =
        [
            (324, 100002950), (324, 100002952), (329, 100002962), (329, 100002705),
            (326, 100002964), (326, 100002965), (327, 100002676), (327, 400001565)
        ];
        foreach (var (gate, id) in examples)
        {
            var normal = catalog.GetForCharacter(gate, id, character, 0, [], 0, 0)!;
            var king = catalog.GetForCharacter(gate, id, character, 0, [], 3, 0)!;
            Check.True(normal is { Difficulty: 0, MazeIndex: 0 }, $"Normal layout missing for {id}");
            Check.True(king is { Difficulty: 3 } && king.MazeIndex > normal!.MazeIndex,
                $"King must enter its PVF layout for {id}, actual maze={king?.MazeIndex}");
            Check.True(catalog.GetForCharacter(gate, id, character, 0, [], 9, 0) is null,
                $"Unsupported difficulty was substituted for {id}");
        }

        await using var fixture = await QuestCinematicTests.Fixture.Create("110cn-normal-fame");
        await fixture.Save(fixture.Account.Selected! with
        {
            Level = 110,
            Gameplay = fixture.Account.Selected!.Gameplay with
            {
                DungeonUnlockedDifficulties = ImmutableDictionary<uint, byte>.Empty.Add(100002950u, 4)
            }
        });
        uint currentFame = 0;
        var executor = new LocalDungeonExecutor(fixture.EntryStore, new OrdinaryDungeonGate(), catalog,
            new FoundationExecutor(), fixture.AssetsStore, client110Fame: (_, _, _) => currentFame);
        CommandContext Context(LocalDungeonState run) => new(fixture.Account.OwnerGuid,
            new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), fixture.Account).Add(typeof(LocalAssetsSnapshot), fixture.Assets)
                .Add(typeof(LocalDungeonState), run)));
        uint[] thresholds = [4176, 13195, 23259, 29369, 33989];
        var opened = (LocalDungeonOutcome)(await executor.ExecuteAsync(
            new LocalDungeonSelectCommand(0), Context(LocalDungeonState.Empty), default)).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorOpened, opened.Result);
        for (byte slot = 0; slot < thresholds.Length; slot++)
        {
            uint threshold = thresholds[slot];
            var enter = new LocalDungeonEnterCommand(100002950, true, 0) { Difficulty = slot };
            currentFame = threshold - 1;
            var refusal = await executor.ExecuteAsync(enter, Context(opened.Run), default);
            Check.True(refusal.Prepared is null);
            var rejected = (LocalDungeonOutcome)refusal.Outcome!;
            Check.Equal(LocalDungeonRejection.Client110FameUnavailable, rejected.Rejection);
            Check.Equal(threshold, rejected.RequiredFame);

            currentFame = threshold;
            var accepted = await executor.ExecuteAsync(enter, Context(opened.Run), default);
            using var admission = accepted.Prepared;
            var entered = (LocalDungeonOutcome)(admission?.Success.Outcome ?? accepted.Outcome)!;
            Check.Equal(LocalDungeonStatus.EntryStarted, entered.Result);
            Check.Equal(slot, entered.Run.Definition!.Difficulty);
        }

        var templates = new LocalPvfItemTemplates(provider);
        var dropCatalog = new LocalDungeonDropCatalog(provider, templates);
        uint[] dropExamples = [100002950, 100003306];
        dropCatalog.Prepare(catalog.PreparedDefinitions().Where(def => dropExamples.Contains(def.Id)));
        foreach (var (gate, id, difficulty, material, min, max) in new (int, uint, byte, uint, uint, uint)[]
        {
            (324, 100002950, 0, LocalClient110EpicDropCatalog.DarkEyeBatteryTemplateId, 10, 10),
            (324, 100002950, 3, LocalClient110EpicDropCatalog.DarkEyeBatteryTemplateId, 10, 20),
            (352, 100003306, 0, LocalClient110EpicDropCatalog.DimMistTemplateId, 8, 10),
            (352, 100003306, 3, LocalClient110EpicDropCatalog.DimMistTemplateId, 10, 14)
        })
        {
            var definition = catalog.GetForCharacter(gate, id, character, 0, [], difficulty, 0)!;
            var room = definition.Rooms.Single(r => r.X == definition.BossX && r.Y == definition.BossY);
            var boss = room.Monsters.First(m => m is { Type: 3, BlocksRoom: true, Dummy: false });
            var run = LocalDungeonState.Empty with
            {
                RunId = Guid.NewGuid(), Definition = definition, Room = room, Phase = LocalDungeonPhase.Ready, NextGroundSlot = 1
            };
            ushort actor = checked((ushort)(LocalDungeonNavigation.ActorBase(run) + room.Monsters.IndexOf(boss)));
            var drops = dropCatalog.Roll(run, actor, boss);
            var ground = LocalDungeonDropRules.Freeze(run, room, actor, 1, drops);
            Check.True(ground.Any(drop => drop.Reward.Template?.TemplateId == material
                && drop.Reward.StackCount >= min && drop.Reward.StackCount <= max),
                $"Boss material missing for {id}/{difficulty}");
        }
    }

    private sealed class OrdinaryDungeonGate : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => false;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => true;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => false;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
        public int? DungeonGate(ushort town, ushort area) => 324;
    }

    private sealed class TestQuestCatalog(bool tolerateCrossVersion, params LocalQuestDefinition[] definitions) : ILocalQuestCatalog
    {
        private readonly Dictionary<ushort, LocalQuestDefinition> _map = definitions.ToDictionary(d => d.Id);
        public LocalQuestDefinition? Get(ushort id) => _map.GetValueOrDefault(id);
        public ImmutableArray<LocalQuestDefinition> All => [.. _map.Values];
        public uint ExperienceReward(LocalQuestDefinition quest, byte level)
            => quest.PercentExperienceAward > 0
                ? (uint)Math.Min(uint.MaxValue, 10_000_000UL * (uint)quest.PercentExperienceAward / 100UL)
                : 1000u;
        public bool TolerateCrossVersionActive => tolerateCrossVersion;
    }

    private static LocalCharacter CreateTestCharacter(byte level = 110, byte job = 0, byte growType = 1)
    {
        var stats = new LocalCharacterStats(ImmutableDictionary<string, long>.Empty
            .Add("hp_max", 10000).Add("mp_max", 10000));
        var prog = new LocalProgressionState(0, 50, 0, growType, 100, 156, 20261126, 10000, 10000);
        var profile = new LocalGameplayProfile(
            [new LocalLearnedSkill(1, 1, 0)],
            prog,
            new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        return new LocalCharacter(1, 0, "GateTester", job, level, 0, 1, stats, 38, 0, 200, 200, 1, 0, new('A', 64))
        {
            Gameplay = profile
        };
    }

    private static Task AllCategoriesQuestParsingObjectivesAndAutonomousClientAction()
    {
        // 1. 主线 Q12122 自碰撞过滤 + [clear quest] ClientAction 自动满足 + [percent exp]
        const string q12122Text = """
[grade]
`[epic]`
[npc index]
42
[complete npc index]
42
[job]
`[all]`
[grow type]
-1
[level]
100 110
[collision quest]
12122 9999
[/collision quest]
[type]
`[clear quest]`
[sub type]
-1
[int data]
12121 1
[/int data]
[reward type]
`[percent exp]`
[reward int data]
15
[/reward int data]
""";
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(12122, q12122Text, retainUnsupportedEligibility: true, isClient110: false));
        var q12122 = LocalQuestCatalog.Parse(12122, q12122Text, retainUnsupportedEligibility: true, isClient110: true);
        Check.True(q12122.UnsupportedReason is null, "Q12122 must parse cleanly in 110CN");
        Check.True(!q12122.Collisions.Contains((ushort)12122), "Self-collision must be filtered out");
        Check.True(q12122.Collisions.Contains((ushort)9999), "Real collision quest must remain intact");
        Check.Equal(LocalQuestKind.ClientAction, q12122.Kind);
        Check.Equal("clear quest", q12122.ObjectiveType);
        Check.Equal((byte)15, q12122.PercentExperienceAward);

        // 2. 双标签 [special daily] [schedule] + 成长指南 [new equipped item] + 奶系空占位奖励行
        const string growthGuideText = """
[grade]
`[special daily]` `[schedule]`
[npc index]
0
[complete npc index]
0
[job]
`[all]`
[grow type]
-1
[level]
100 110
[type]
`[new equipped item]`
[sub type]
0
[int data]
3
[/int data]
[reward type]
`[item]`
[reward int data]
0 `[job]` 3 5 0 490001001 1
[/reward int data]
""";
        var qGuide = LocalQuestCatalog.Parse(25001, growthGuideText, retainUnsupportedEligibility: true, isClient110: true);
        Check.True(qGuide.UnsupportedReason is null, $"Dual-tag growth quest failed: {qGuide.UnsupportedReason}");
        Check.Equal("special daily", qGuide.Grade);
        Check.Equal(1, qGuide.RewardRows.Length);
        Check.Equal(490001001u, qGuide.RewardRows[0].Item.Template);

        // 3. 多副本 ClearDungeonIndex (Subtype=2) + 区域狩猎 (-2) + 通配怪物狩猎 (-11) + 幽暗岛军团通关
        const string multiDungeonText = """
[grade]
`[110lv growth guide]`
[npc index]
0
[complete npc index]
0
[job]
`[all]`
[grow type]
-1
[level]
110 110
[type]
`[clear dungeon index]`
[sub type]
2
[int data]
100003141 100003142 1
[/int data]
[reward type]
`[item]`
[reward int data]
0 0
[/reward int data]
""";
        var qMulti = LocalQuestCatalog.Parse(25002, multiDungeonText, retainUnsupportedEligibility: true, isClient110: true);
        Check.True(qMulti.UnsupportedReason is null);
        Check.Equal(LocalQuestKind.ClearDungeonIndex, qMulti.Kind);

        const string regionHuntText = """
[grade]
`[auto daily mission]`
[npc index]
0
[complete npc index]
0
[job]
`[all]`
[grow type]
-1
[level]
100 110
[type]
`[hunt monster]`
[sub type]
-1
[int data]
-2 1 0 -11 5
[/int data]
[reward type]
`[item]`
[reward int data]
0 0
[/reward int data]
""";
        var qHunt = LocalQuestCatalog.Parse(25003, regionHuntText, retainUnsupportedEligibility: true, isClient110: true);
        Check.True(qHunt.UnsupportedReason is null);
        Check.Equal(LocalQuestKind.HuntMonster, qHunt.Kind);

        const string duskyLegionText = """
[grade]
`[110lv growth guide]`
[npc index]
0
[complete npc index]
0
[job]
`[all]`
[grow type]
-1
[level]
110 110
[type]
`[legion operation clear]`
[sub type]
0
[int data]
4 2
[/int data]
[reward type]
`[item]`
[reward int data]
0 0
[/reward int data]
""";
        var qDusky = LocalQuestCatalog.Parse(25004, duskyLegionText, retainUnsupportedEligibility: true, isClient110: true);
        Check.True(qDusky.UnsupportedReason is null);
        Check.Equal(LocalQuestKind.LegionContentClear, qDusky.Kind);

        // 无头推进闭环：接取 -> 状态满足 / C33 增量 / 刷图推进 -> Remaining 归零 -> 完成
        var catalog = new TestQuestCatalog(tolerateCrossVersion: true, q12122, qGuide, qMulti, qHunt, qDusky);
        var ch = CreateTestCharacter();
        ch = ch with
        {
            Gameplay = ch.Gameplay with
            {
                Quests = ch.Gameplay.Quests with
                {
                    Cleared = ch.Gameplay.Quests.Cleared.SetItem(12121, 1)
                }
            }
        };
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, ch.Id, ch.Revision, []);

        ch = LocalQuestsRules.Accept(ch, assets, q12122, catalog);
        Check.True(LocalQuestsRules.AcceptanceIssue(ch, q12122, catalog) is null, "Active Q12122 must not self-collide");
        Check.Equal(0u, LocalQuestsRules.Remaining(ch, assets, q12122, catalog));

        ch = LocalQuestsRules.Accept(ch, assets, qGuide, catalog);
        Check.Equal(1u, LocalQuestsRules.Remaining(ch, assets, qGuide, catalog));
        ch = LocalQuestsRules.Trigger(ch, assets, qGuide, trigger: 1, increment: 1, catalog, hasExplicitTrigger: true);
        Check.Equal(0u, LocalQuestsRules.Remaining(ch, assets, qGuide, catalog));

        ch = LocalQuestsRules.Accept(ch, assets, qMulti, catalog);
        ch = LocalQuestsRules.AdvanceDungeon(ch, assets,
            new("evt-multi-1", 100003142, LocalQuestDungeonEventKind.DungeonCleared, Difficulty: 0), catalog);
        Check.Equal(0u, LocalQuestsRules.Remaining(ch, assets, qMulti, catalog));

        ch = LocalQuestsRules.Accept(ch, assets, qHunt, catalog);
        ch = LocalQuestsRules.AdvanceDungeon(ch, assets,
            new("evt-hunt-ordinary", 100003142, LocalQuestDungeonEventKind.MonsterKilled, MonsterCode: 90001, Difficulty: 0) { MonsterType = 0 }, catalog);
        Check.Equal(5u, LocalQuestsRules.Remaining(ch, assets, qHunt, catalog));
        for (int i = 0; i < 5; i++)
        {
            ch = LocalQuestsRules.AdvanceDungeon(ch, assets,
                new($"evt-hunt-{i}", 100003142, LocalQuestDungeonEventKind.MonsterKilled, MonsterCode: 90001, Difficulty: 0) { MonsterType = 2 }, catalog);
        }
        Check.Equal(0u, LocalQuestsRules.Remaining(ch, assets, qHunt, catalog));

        ch = LocalQuestsRules.Accept(ch, assets, qDusky, catalog);
        ch = LocalQuestsRules.AdvanceDungeon(ch, assets,
            new("evt-dusky-1", 100003382, LocalQuestDungeonEventKind.DungeonCleared, Difficulty: 0), catalog);
        ch = LocalQuestsRules.AdvanceDungeon(ch, assets,
            new("evt-dusky-2", 100003382, LocalQuestDungeonEventKind.DungeonCleared, Difficulty: 0), catalog);
        Check.Equal(0u, LocalQuestsRules.Remaining(ch, assets, qDusky, catalog));

        var proof = LocalQuestCatalog.Parse(22544, duskyLegionText.Replace("4 2", "103 17 1"),
            retainUnsupportedEligibility: true, isClient110: true);
        var proofCatalog = new TestQuestCatalog(true, proof);
        var fresh = LocalQuestsRules.Accept(CreateTestCharacter(), assets, proof, proofCatalog);
        Check.Equal(1u, fresh.Gameplay.Quests.Active[22544].Remaining.Single());
        var legacy = fresh with { Gameplay = fresh.Gameplay with { Quests = fresh.Gameplay.Quests with
        {
            Active = fresh.Gameplay.Quests.Active.SetItem(22544, fresh.Gameplay.Quests.Active[22544] with { Remaining = [3u] })
        } } };
        foreach (var original in new[] { fresh, legacy })
        {
            Check.Equal(1u, LocalQuestsRules.Remaining(original, assets, proof, proofCatalog));
            foreach (var (dungeon, card) in new[] { (100003431, 15), (100003432, 16), (100003432, 17),
                (100003433, 0), (100003433, 13), (100003434, 17), (100003382, 17) })
            {
                var other = new LocalQuestDungeonEvent("other", dungeon, LocalQuestDungeonEventKind.DungeonCleared)
                    { DuskyOperation = (short)card };
                Check.True(ReferenceEquals(original, LocalQuestsRules.AdvanceDungeon(original, assets, other, proofCatalog)));
            }
            var final = new LocalQuestDungeonEvent($"dungeon-clear:{Guid.NewGuid():N}", 100003433,
                LocalQuestDungeonEventKind.DungeonCleared) { DuskyOperation = 17 };
            var ready = LocalQuestsRules.AdvanceDungeon(original, assets, final, proofCatalog);
            Check.Equal(0u, LocalQuestsRules.Remaining(ready, assets, proof, proofCatalog));
            LocalQuestsRules.RequireCompletedDungeonObjective(ready, assets, proof, proofCatalog);
            Check.True(ReferenceEquals(ready, LocalQuestsRules.AdvanceDungeon(ready, assets, final, proofCatalog)));
        }

        return Task.CompletedTask;
    }

    private static Task RelaxedStoryMazeMoveWarpsAllClearBossAndScriptedDeaths()
    {
        // 1. 验证通配传送阵 (-1 -1 -> 255,255) 与 AllowMoveWithLivingMonsters 跨房直达
        var startRoom = new LocalDungeonRoom(0, 0, 10001u, [new LocalDungeonMonster(501u, 100, 0, true)], 0);
        var midRoom = new LocalDungeonRoom(1, 0, 10002u, [new LocalDungeonMonster(502u, 100, 0, true)], 0);
        var bossRoom = new LocalDungeonRoom(2, 0, 10003u,
            [new LocalDungeonMonster(503u, 100, 0, true), new LocalDungeonMonster(504u, 100, 1, true)], 0);

        var warpMaze = new LocalDungeonDefinition(100003381u, 110, 0, 2, 0, startRoom)
        {
            Rooms = [startRoom, midRoom, bossRoom],
            QuestConnections = [21278],
            Warps = [new(0, 0, 1, 0), new(byte.MaxValue, byte.MaxValue, 2, 0)],
            AllowMoveWithLivingMonsters = true,
            Client110RelaxedStory = true
        };
        LocalMainlineDungeonCatalog.RequireReachable(warpMaze);

        var ownerGuid = Guid.NewGuid();
        var run = new LocalDungeonState(ownerGuid, 1, 1, LocalDungeonPhase.Ready, 1, [100003381u], warpMaze)
        {
            RunId = Guid.NewGuid(),
            Room = startRoom,
            ActorFirst = 500,
            StartedAtTimestamp = 1,
            InitializedRooms = [(0, 0)],
            Visited = [(0, 0)],
            ClearedRooms = [],
            DeadActors = []
        };

        var destMid = LocalDungeonNavigation.Destination(run, 1, 0);
        Check.Equal(10002u, destMid.MapId);
        var destBoss = LocalDungeonNavigation.Destination(run with { Room = midRoom }, 2, 0);
        Check.Equal(10003u, destBoss.MapId);

        // 2. 验证 Client110RelaxedStory 的 story-move 清房收据校验与非剧情严格负例
        var ch = CreateTestCharacter();
        var acc = new LocalAccountSnapshot("cloud:1", ownerGuid, 1, LocalEntryPhase.TownReady, [ch], ch, 1);
        string roomKey = LocalDungeonCombatRules.RoomKey(run, startRoom);
        var assetsWithStoryMove = new LocalAssetsSnapshot(acc.OwnerGuid, 1, ch.Id, 1, [])
        {
            Revision = 2,
            Receipts = ImmutableDictionary<string, LocalRewardReceipt>.Empty.Add(
                roomKey, new LocalRewardReceipt(roomKey, "{}", "room-cleared:client110-story-move", 2))
        };
        Check.True(LocalQuestsRules.RequireCommittedRoomClear(acc, ch, assetsWithStoryMove, run, startRoom));
        var strictRun = run with { Definition = warpMaze with { Client110RelaxedStory = false } };
        Check.Throws<InvalidDataException>(() =>
            LocalQuestsRules.RequireCommittedRoomClear(acc, ch, assetsWithStoryMove, strictRun, startRoom));

        // 3. 验证无 Type=3 Boss 的终点房清光阻塞怪后自动通关与结算 Actor 合成
        Check.True(LocalDungeonCombatRules.AllClearNonBossRoom(warpMaze, bossRoom));
        ushort bossFirst = LocalDungeonNavigation.ActorBase(run with { Room = bossRoom });
        var clearedBossRun = run with
        {
            Room = bossRoom,
            ClearedRooms = [(2, 0)],
            DeadActors = [bossFirst, (ushort)(bossFirst + 1)]
        };
        Check.True(LocalDungeonCombatRules.DungeonClearEvidence(clearedBossRun, bossRoom, cinematic: false),
            "Relaxed 110CN story boss room without Type3 must clear when all blocking monsters die");
        var settledState = clearedBossRun with { DungeonCleared = true };
        Check.Equal((ushort?)(bossFirst + 1), LocalDungeonSettlementRules.ScriptedSettlementActor(settledState));

        // 负例保护：若 Boss 房带有含阻塞怪的 CinematicLayer 战斗层，基座房不得提前判 AllClearNonBossRoom
        var layeredBossRoom = bossRoom with
        {
            CinematicLayer = new LocalDungeonRoom(2, 0, 10004u, [new LocalDungeonMonster(999u, 100, 3, true)], 0)
        };
        Check.True(!LocalDungeonCombatRules.AllClearNonBossRoom(warpMaze, layeredBossRoom),
            "Dual-layer combat boss room must not prematurely settle on base room clear");

        // 4. 验证 Client110RelaxedStory 下低 ID 迷宫 ACT 脚本 Boss 处决 (tail=5/6/7) 放行，同时保留 D13 严格负例
        static LocalDungeonDeathCommand ZeroRowDeath(ushort actor, byte tail)
        {
            byte[] body = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4, 2), ushort.MaxValue);
            body[30] = 0;
            body[68] = tail;
            return new LocalDungeonDeathCommand(actor, ushort.MaxValue, [.. body]);
        }
        var storyBoss = new LocalDungeonMonster(70999u, 50, 3, true);
        var lowIdBossRoom = new LocalDungeonRoom(1, 0, 50001u, [storyBoss], 0);
        var lowIdRelaxedDef = new LocalDungeonDefinition(250u, 50, 1, 1, 0, lowIdBossRoom)
        {
            QuestConnections = [3500],
            Client110RelaxedStory = true
        };
        Check.True(LocalDungeonCombatRules.IsScriptedStoryBossDeath(ZeroRowDeath(500, 7), lowIdBossRoom, 0, lowIdRelaxedDef));
        Check.True(LocalDungeonCombatRules.IsScriptedStoryBossDeath(ZeroRowDeath(500, 5), storyBoss, lowIdRelaxedDef));

        var golemRoom = new LocalDungeonRoom(2, 0, 57926u, [storyBoss], 0);
        var golemDef = new LocalDungeonDefinition(13u, 25, 3, 2, 0, golemRoom)
        {
            QuestConnections = [3171],
            Client110RelaxedStory = true
        };
        Check.True(!LocalDungeonCombatRules.IsScriptedStoryBossDeath(ZeroRowDeath(500, 7), golemRoom, 0, golemDef),
            "Dungeon 13 must preserve its frozen per-actor binding");

        return Task.CompletedTask;
    }

    private static Task GmWebCompleteActiveQuestsEmergencyJump()
    {
        var chapter = LocalPastQuestsRules.FindClient110Chapter("complete_active");
        Check.True(chapter is not null, "complete_active emergency chapter must be registered");

        var ch = CreateTestCharacter(level: 15);
        var active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty
            .Add(3145, new LocalActiveQuest("h1", [1], []))
            .Add(12884, new LocalActiveQuest("h2", [0], [], Answer: 1));
        ch = ch with
        {
            Gameplay = ch.Gameplay with
            {
                Quests = new LocalQuestState(active, ImmutableDictionary<ushort, byte>.Empty.Add(3000, 1))
            }
        };

        var updated = LocalPastQuestsRules.CompleteActiveQuests(ch);
        Check.True(updated.Gameplay.Quests.Active.IsEmpty, "All active quests must be cleared from Active");
        Check.Equal((byte)1, updated.Gameplay.Quests.Cleared[3145]);
        Check.Equal((byte)2, updated.Gameplay.Quests.Cleared[12884]); // Answer=1 -> clearFlag=2
        Check.Equal((byte)1, updated.Gameplay.Quests.Cleared[3000]);

        var idempotent = LocalPastQuestsRules.CompleteActiveQuests(updated);
        Check.True(ReferenceEquals(updated, idempotent), "Empty active quest list must be a no-op");
        return Task.CompletedTask;
    }

    private static Task GmWebCompleteActiveQuestsPreservesProgression()
    {
        static LocalQuestDefinition Define(ushort id, string grade = "side") => new(
            id, LocalQuestKind.MeetNpc, -1, [1], new('E', 64), 75, 110, -1, 1, -1, grade, 0,
            [], [], [], [], [], [], [], [], null);
        var ordinary = Define(3145);
        var growthGuide = Define(22001, "110lv growth guide") with { Client110Verified = true };
        var awakening = Define(4929) with
        {
            AdvancementChain = 3,
            AwakeningAward = new LocalQuestAwakening(-1, 1, 2)
        };
        var advancement = Define(4930) with { AdvancementChain = 3 };
        var skillEffect = Define(4931) with { SkillEffects = [new LocalSkillQuestEffect(0, 91, true, false)] };
        var expertJob = Define(4932) with { ExpertJobAward = 1 };
        var tpAward = Define(4933) with { TpAward = 5 };
        var creatureEvolution = Define(4934) with { CreatureEvolutionAward = 1 };
        var catalog = new TestQuestCatalog(false, ordinary, growthGuide, awakening, advancement, skillEffect, expertJob, tpAward, creatureEvolution);
        var active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty;
        foreach (ushort id in new ushort[] { 3145, 4929, 4930, 4931, 4932, 4933, 4934, 22001, 29999 })
            active = active.Add(id, new LocalActiveQuest("h" + id, [1], []));
        var original = CreateTestCharacter(level: 110, growType: 17) with
        {
            Gameplay = CreateTestCharacter(level: 110, growType: 17).Gameplay with
            {
                Quests = new LocalQuestState(active, ImmutableDictionary<ushort, byte>.Empty.Add(3000, 1))
            }
        };

        var updated = LocalPastQuestsRules.CompleteActiveQuests(original, catalog);
        Check.True(!updated.Gameplay.Quests.Active.ContainsKey(3145), "Ordinary active quest must still be clearable");
        Check.Equal((byte)1, updated.Gameplay.Quests.Cleared[3145]);
        foreach (ushort id in new ushort[] { 4929, 4930, 4931, 4932, 4933, 4934, 22001, 29999 })
        {
            Check.True(updated.Gameplay.Quests.Active.ContainsKey(id), $"Q{id} requires normal settlement and must stay active");
            Check.Equal((byte)0, updated.Gameplay.Quests.Cleared.GetValueOrDefault(id));
        }
        Check.Equal((byte)1, updated.Gameplay.Quests.Cleared[3000]);
        Check.Equal((byte)17, updated.Gameplay.Progression.GrowType);
        Check.True(updated.Gameplay.Skills.SequenceEqual(original.Gameplay.Skills));
        var idempotent = LocalPastQuestsRules.CompleteActiveQuests(updated, catalog);
        Check.True(ReferenceEquals(updated, idempotent), "Only protected active quests must be a no-op");
        return Task.CompletedTask;
    }

    private static Task TownFatigueOwnership()
    {
        using var provider = new PvfResourceProvider(StartupPvfPath, StartupProfilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var items = new LocalPvfItemTemplates(provider);
        items.Prepare([416, 10325371]);
        Check.True(items.GetFatigueItem(416) is { Amount: 50 });
        Check.True(items.GetPotion(416) is null);
        Check.True(items.Get(10325371) is not null && items.GetPotion(10325371) is null);
        return Task.CompletedTask;
    }

    private static Task TownStatusSpeedPotion(uint id)
    {
        using var provider = new PvfResourceProvider(StartupPvfPath, StartupProfilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var items = new LocalPvfItemTemplates(provider);
        items.Prepare([id]);
        var template = items.Get(id) ?? throw new InvalidDataException("Missing town status potion template");
        var definition = items.GetPotion(id) ?? throw new InvalidDataException("Missing town status potion use definition");
        Check.True(definition is { Client110ClientEffect: true, Client110TownOnly: true, CooldownMilliseconds: 600000,
            CooldownGroup: null, KeepCooldownOnRevival: true, KeepCooldownOnDungeonReturn: true });
        var script = provider.ReadText(provider.ReadIndex("stackable", provider.BudgetPolicy.MaxListBytes).Entries[id], 65536);
        Check.Throws<InvalidDataException>(() => LocalPvfPotionCatalog.Parse(template, script, isClient110: false));
        Check.Throws<InvalidDataException>(() => LocalPvfPotionCatalog.Parse(template, script.Replace("village moving speed", "physical attack"), true));
        Check.Throws<InvalidDataException>(() => LocalPvfPotionCatalog.Parse(template, script.Replace("[village]", "[dungeon]"), true));
        Check.Throws<InvalidDataException>(() => LocalPvfPotionCatalog.Parse(template, script.Replace("[/stat change]", ""), true));
        Check.Throws<InvalidDataException>(() => LocalPvfPotionCatalog.Parse(template, script + "\n[fatiguetime monthly delete]\n1\n", true));
        Check.Throws<InvalidDataException>(() => LocalPvfPotionCatalog.Parse(template, script + "\n[action type]\n`[other]`\n", true));

        var actor = CreateTestCharacter(level: 110, job: 16, growType: 1);
        var account = new LocalAccountSnapshot("town", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [actor], actor);
        var empty = new LocalAssetsSnapshot(account.OwnerGuid, 1, actor.Id, actor.Revision, []);
        var nextMonth = DateTimeOffset.UtcNow.AddMonths(1);
        var acquired = new DateTimeOffset(nextMonth.Year, nextMonth.Month, 12, 8, 0, 0, TimeSpan.Zero);
        var granted = LocalAssetMutations.PlanGrant(account, empty, LocalGiftBoxRules.Grant(template, 5, acquired));
        var source = granted.Items.Single() with { InstanceId = Guid.NewGuid(), Slot = 109 };
        var before = granted with { Items = [source] };
        var use = new LocalPotionUseCommand(1, 109, 0, 0x7dd5, id);
        long now = acquired.ToUnixTimeMilliseconds();
        if (LocalFixedExpirationPolicy.EffectiveExpiry(source) is { } expiry)
            Check.Throws<InvalidDataException>(() => LocalPotionRules.Plan(account, before, use, definition, expiry * 1000));
        Check.Throws<InvalidDataException>(() => LocalPotionRules.Plan(account, before, use, definition, now,
            LocalDungeonState.Empty with { Phase = LocalDungeonPhase.Ready }));
        var applied = LocalPotionRules.Plan(account, before, use, definition, now);
        Check.Equal(4u, applied.Assets.Items.Single().Count);
        Check.Equal(now + 600000, applied.Character.Gameplay.PotionCooldowns[$"item:{id}"]);
        var after = account with { Selected = applied.Character, Characters = [applied.Character] };
        var retry = use with { Sequence = 2, NativeReference = 0x6e1c };
        Check.Throws<InvalidDataException>(() => LocalPotionRules.Plan(after, applied.Assets, retry, definition, now + 599999));
        Check.Equal(3u, LocalPotionRules.Plan(after, applied.Assets, retry, definition, now + 600000).Assets.Items.Single().Count);
        return Task.CompletedTask;
    }

    private static Task GatewayProtocolGuardTownSpeedPotionAndMixedArcherCashRules()
    {
        // C212 now belongs to the disguise cancellation handler, never the silent observer.
        Check.True(!Client110BridgeModule.ObservedNoReplyOpcodes.Contains((ushort)212));
        Check.True(!Client110BridgeModule.ObservedNoReplyOpcodes.Contains(Client110PreferencePackets.UiLayoutSaveOpcode));
        Check.True(!Client110BridgeModule.ObservedNoReplyOpcodes.Contains(Client110WeeklyDungeonPackets.RequestInfoOpcode));
        Check.True(!Client110BridgeModule.ObservedNoReplyOpcodes.Contains(Client110WeeklyDungeonPackets.SetConfigOpcode));
        foreach (ushort op in new ushort[] { 1462, 2068 })
            Check.True(Client110BridgeModule.ObservedNoReplyOpcodes.Contains(op), $"ObservedNoReplyOpcodes must contain {op}");

        // 2. AES 零填充剥离对账：C744(848B 保留、752B->744B)、C735(全零单块->0B)、C782(48B->32B)
        byte[] c744Wide = new byte[848];
        c744Wide[844] = 1;
        Check.Equal(848, Client110PacketCodec.TrimKnownC2SPadding(1, 744, c744Wide).Length);
        byte[] c744LegacyPadded = new byte[752];
        c744LegacyPadded[0] = 7;
        Check.Equal(744, Client110PacketCodec.TrimKnownC2SPadding(1, 744, c744LegacyPadded).Length);

        int bs735 = Client110PacketCrypto.BlockSize(735);
        Check.Equal(0, Client110PacketCodec.TrimKnownC2SPadding(1, 735, new byte[bs735]).Length);

        int bs782 = Client110PacketCrypto.BlockSize(782);
        byte[] c782Padded = new byte[16 + bs782 / 2]; // 3B header + 1 char ("Test12345" = 4+9B) = 16B logical
        c782Padded[0] = 1;
        c782Padded[1] = 31;
        c782Padded[2] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(c782Padded.AsSpan(3), 9u);
        System.Text.Encoding.ASCII.GetBytes("Test12345").CopyTo(c782Padded, 7);
        Check.Equal(16, Client110PacketCodec.TrimKnownC2SPadding(1, 782, c782Padded).Length);

        // 3. 多职业混合弓箭手限职判定（UsableJobs 仅含低位旧职业时，ArcherPermitted=true 允许弓箭手 Job=16）
        string hash64 = new('b', 64);
        var mixedBufferBox = new LocalItemTemplate(490710001u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue,
            1000, 0, 1, 0x000C, hash64) { ArcherPermitted = true };
        var legacyOnlyBox = mixedBufferBox with { ArcherPermitted = false };
        Check.True(LocalItemRules.PermitsJob(mixedBufferBox, 16), "Mixed buffer box with [archer] must permit Job=16");
        Check.True(!LocalItemRules.PermitsJob(legacyOnlyBox, 16), "Legacy-only box without [archer] must reject Job=16");

        // 4. 110CN 土罐的移动速度药水 (490711260, [expert town potion] 0) 解析、100级隔离与城镇使用闭环
        const string speedPotionPvf = """
[name]
`土罐的移动速度药水`
[stackable type]
`[expert town potion]` 0
[minimum level]
1
[cool time]
10000
[cooltime group]
215
""";
        var speedTpl = new LocalItemTemplate(490711260u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue,
            1000, 0, 1, ushort.MaxValue, hash64) { PvfGiftItem = true, WeaponQualification = LocalWeaponQualification.None };
        Check.Throws<InvalidDataException>(() => LocalPvfPotionCatalog.Parse(speedTpl, speedPotionPvf, isClient110: false));
        var speedDef = LocalPvfPotionCatalog.Parse(speedTpl, speedPotionPvf, isClient110: true);
        Check.True(speedDef.Client110ClientEffect && speedDef.Client110TownOnly, "110CN expert town potion flags must be set");
        Check.Equal(10000u, speedDef.CooldownMilliseconds);
        Check.Equal((uint?)215u, speedDef.CooldownGroup);

        var owner = Guid.NewGuid();
        var archer = CreateTestCharacter(level: 110, job: 16, growType: 1);
        var account = new LocalAccountSnapshot("acct110", owner, 1, LocalEntryPhase.TownReady, [archer], archer);
        var emptyAssets = new LocalAssetsSnapshot(owner, 1, archer.Id, archer.Revision, []);
        var grantedAssets = LocalAssetMutations.PlanGrant(account, emptyAssets,
            new LocalAssetGrant(speedTpl, 3, new LocalItemAttributes(0, 0), [.. new byte[119]]));
        var grantedRow = grantedAssets.Items.Single() with { InstanceId = Guid.NewGuid() };
        var beforeAssets = grantedAssets with { Items = [grantedRow] };
        var useCmd = new LocalPotionUseCommand(1, grantedRow.Slot, 0, 490711260u, 490711260u);
        var plan = LocalPotionRules.Plan(account, beforeAssets, useCmd, speedDef, now: 1_700_000_000_000L);
        Check.Equal(2u, plan.Assets.Items.Single().Count);
        Check.True(plan.Character.Gameplay.PotionCooldowns.ContainsKey("group:215"), "Shared cooldown group 215 must be recorded");
        return Task.CompletedTask;
    }

    private static async Task ActualPvfAll3459QuestsAnd2076MazesFullReachabilityAndClearabilityGate()
    {
        string pvfPath = StartupPvfPath, profilePath = StartupProfilePath;
        using var provider = new PvfResourceProvider(pvfPath, clientProfilePath: profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var expertJobs = new LocalExpertJobCatalog(provider);
        expertJobs.Prepare();
        var quests = new LocalQuestCatalog(provider, 1, expertJobs);
        quests.Prepare();

        Check.True(quests.All.Length >= 3459, $"Expected >=3459 quests, got {quests.All.Length}");
        var unsupported = quests.All.Where(q => q.UnsupportedReason is not null).ToArray();
        Check.Equal(0, unsupported.Length);
        var unsupportedElig = quests.All.Where(q => q.HasUnsupportedEligibility).ToArray();
        Check.Equal(0, unsupportedElig.Length);

        foreach (var q in quests.All)
        {
            _ = quests.ExperienceReward(q, 1);
            _ = quests.ExperienceReward(q, 50);
            _ = quests.ExperienceReward(q, 100);
            _ = quests.ExperienceReward(q, 110);
            _ = quests.GoldReward(q, 100);
        }

        var dungeons = new LocalDungeonCatalog(provider, quests);
        var prepared = dungeons.PreparedDefinitions();
        Check.Equal(0, dungeons.UnavailableMainlineMazes.Length);
        Console.WriteLine($"110CN gate inspected {quests.All.Length} quest definitions and {prepared.Length} prepared mazes");
        Check.True(prepared.Length >= 2076, $"Expected >=2076 prepared mazes, got {prepared.Length}");

        // 对全部 2076+ 个已预备迷宫逐一做从起点到 Boss 房的 BFS 寻路与 Boss 房通关完备性证明
        var deadEndMazes = new List<string>();
        var unclearableBossMazes = new List<string>();
        foreach (var def in prepared)
        {
            var rooms = LocalDungeonNavigation.OrderedRooms(def).ToDictionary(r => ((int)r.X, (int)r.Y));
            if (!rooms.TryGetValue((def.BossX, def.BossY), out var bossRoom))
            {
                deadEndMazes.Add($"D{def.Id}/M{def.MazeIndex}:missing-boss-cell({def.BossX},{def.BossY})");
                continue;
            }

            // 机械崛起：开战 (100003219) 与 代号：盖波加 (100003318) 属于军团大地图棋盘，由专属选格状态机驱动跨格移动
            if (def.OperationHope is null && def.Id is not (100003219u or 100003318u))
            {
                var visited = new HashSet<(int, int)> { (def.Start.X, def.Start.Y) };
                var queue = new Queue<LocalDungeonRoom>();
                queue.Enqueue(def.Start);
                while (queue.TryDequeue(out var cur))
                {
                    if (cur.X == def.BossX && cur.Y == def.BossY) break;
                    foreach (var (dx, dy, exit, entry) in new[] { (1, 0, 1, 4), (0, -1, 2, 8), (-1, 0, 4, 1), (0, 1, 8, 2) })
                    {
                        var nextKey = (cur.X + dx, cur.Y + dy);
                        if ((cur.Gates & exit) != 0 && rooms.TryGetValue(nextKey, out var nextRoom)
                            && (nextRoom.Gates & entry) != 0 && visited.Add(nextKey))
                            queue.Enqueue(nextRoom);
                    }
                    foreach (var w in def.Warps)
                    {
                        if ((w.SourceX == cur.X || w.SourceX == byte.MaxValue)
                            && (w.SourceY == cur.Y || w.SourceY == byte.MaxValue)
                            && rooms.TryGetValue((w.DestinationX, w.DestinationY), out var warpRoom)
                            && visited.Add((w.DestinationX, w.DestinationY)))
                            queue.Enqueue(warpRoom);
                    }
                    if (cur.ScriptTransfer is { } st
                        && rooms.TryGetValue((st.X, st.Y), out var stRoom)
                        && visited.Add((st.X, st.Y)))
                        queue.Enqueue(stRoom);
                }
                if (!visited.Contains((def.BossX, def.BossY)))
                    deadEndMazes.Add($"D{def.Id}/M{def.MazeIndex}:boss-unreachable");
            }

            // Operation Hope's nominal boss cell is a staging map. EnterRoom relocates
            // the boss coordinates to the terminal selected by the run's native route.
            var terminalRooms = def.OperationHope is {} hope
                ? def.Rooms.Where(hope.IsTerminal).ToArray()
                : new[] { bossRoom };
            Check.True(terminalRooms.Length > 0, $"D{def.Id}/M{def.MazeIndex}:no-terminal-room");
            // The hidden variant declares alternate clear-map IDs; only three terminals
            // are physically present in each maze, as required by the native layout.
            if (def.OperationHope is not null)
                Check.Equal(3, terminalRooms.Length);
            foreach (var terminalRoom in terminalRooms)
            {
                var terminalDefinition = LocalOperationHopeLayout.EnterRoom(def, terminalRoom);
                Check.Equal(terminalRoom.X, terminalDefinition.BossX);
                Check.Equal(terminalRoom.Y, terminalDefinition.BossY);
                if (def.OperationHope is not null)
                {
                    var run = LocalDungeonState.Empty with
                    {
                        RunId = Guid.NewGuid(), Definition = terminalDefinition, Room = terminalRoom,
                        Phase = LocalDungeonPhase.Ready
                    };
                    Check.True(!LocalDungeonCombatRules.DungeonClearEvidence(run, terminalRoom, false));
                    int boss = terminalRoom.Monsters.Select((monster, index) => (monster, index))
                        .Single(row => row.monster is { Type: 3, BlocksRoom: true, Dummy: false }).index;
                    var defeated = run with { DeadActors = run.DeadActors.Add(
                        checked((ushort)(LocalDungeonNavigation.ActorBase(run) + boss))) };
                    Check.True(LocalDungeonCombatRules.DungeonClearEvidence(defeated, terminalRoom, false));
                }
                if (!HasClearPath(terminalDefinition, terminalRoom))
                    unclearableBossMazes.Add($"D{def.Id}/M{def.MazeIndex}:map={terminalRoom.MapId}");
            }
        }

        static bool HasClearPath(LocalDungeonDefinition def, LocalDungeonRoom bossRoom) =>
                def.IsTrainingRoom
                || def.EvildomClearCondition is not null
                || bossRoom.Monsters.Any(m => m.Type == 3)
                || bossRoom.Monsters.All(m => !m.BlocksRoom)
                || LocalDungeonCombatRules.IsBakalCorridorDungeon(def)
                || LocalDungeonCombatRules.AllClearNonBossRoom(def, bossRoom)
                || LocalDungeonCombatRules.DungeonClearPlaceholderRoom(def, bossRoom)
                || LocalDungeonCombatRules.ForgottenForestRoom(def, bossRoom)
                || LocalDungeonCinematicClear.Mapped(bossRoom)
                || bossRoom.Monsters.Any(m => m.Code == 75100u || m.Code == 74669u)
                || (bossRoom.CinematicLayer is { } layer && (layer.Monsters.Length > 0 || LocalWeiyangStory.Layer(def, bossRoom) || LocalAventusStory.Layer(def, bossRoom)));

        Check.True(deadEndMazes.Count == 0, "Unreachable boss mazes: " + string.Join(", ", deadEndMazes));
        Check.True(unclearableBossMazes.Count == 0, "Unclearable boss mazes: " + string.Join(", ", unclearableBossMazes));

        // 专项 110CN 任务链与实拍截图回归门禁：
        // 1) 一觉 7123 迷宫覆盖全部 79 个分支（含 14 个普通主线版如 3357/3362/6875），且 (7,0) 均绑定 100008696 过场层
        var aw7123 = prepared.Where(d => d.Id == 7123).ToArray();
        Check.True(aw7123.Length >= 79, $"Expected >=79 prepared D7123 mazes (65 awakening + 14 epic), got {aw7123.Length}");
        foreach (ushort epicId in new ushort[] { 3357, 3362, 6875 })
            Check.True(aw7123.Any(d => d.QuestConnections.Contains(epicId)), $"Missing D7123 epic quest {epicId}");
        foreach (var d7123 in aw7123)
        {
            var r70 = d7123.Rooms.Single(r => r.X == 7 && r.Y == 0);
            Check.Equal(100008696u, r70.CinematicLayer?.MapId ?? 0u);
        }

        // 1.5) 三觉本 100000194 (Q6422 创世纪号动力引擎) 必须保留共享别名 100000442 与 SharedAwakeningLayer，不得被多段 layered 逻辑误消费
        var d3Awaken = prepared.Single(d => d.Id == 100000194u && d.QuestConnections.Contains((ushort)6422));
        var r3Awaken = d3Awaken.Rooms.Single(r => r.X == 1 && r.Y == 0);
        Check.True(LocalDungeonScriptTerminal.SharedAwakeningLayer(d3Awaken, r3Awaken),
            "3rd awakening D100000194/Q6422 must preserve SharedAwakeningLayer");
        Check.True(r3Awaken.MapAliases.SetEquals([100000442u]),
            "3rd awakening D100000194/Q6422 must retain 100000442 in MapAliases for script terminal binding");
        Check.True(r3Awaken.ExtraCinematicLayers.IsEmpty,
            "3rd awakening D100000194/Q6422 must not duplicate 100000442 into ExtraCinematicLayers");
        Check.True(LocalDungeonCombatRules.RoomMaps(r3Awaken).SequenceEqual([100000355u, 100000442u]),
            "3rd awakening D100000194/Q6422 RoomMaps must stay [100000355, 100000442]");

        // 2) 老副本战斗层（光之舞会 194/3864、幽灵列车 91/3581、城主宫殿 15/3185、王的书库 195/3881）均解析出层内真实 Boss，
        //    纯电影房（紧急会议 96/3599 map 76114->76113）保持空怪演出层不误阻塞
        foreach (var (dId, qId, layerMap) in new (uint, ushort, uint)[]
            { (194, 3864, 70530), (91, 3581, 70078), (15, 3185, 57962), (195, 3881, 70574) })
        {
            var def = prepared.First(d => d.Id == dId && d.QuestConnections.Contains(qId));
            var br = def.Rooms.Single(r => r.X == def.BossX && r.Y == def.BossY);
            Check.Equal(layerMap, br.CinematicLayer?.MapId ?? 0u);
            Check.True(br.CinematicLayer!.Monsters.Any(m => m is { Type: 3, BlocksRoom: true, Dummy: false }),
                $"Combat layer {layerMap} for D{dId}/Q{qId} must contain its real boss");
            Check.True(LocalWisdomStory.Layer(def, br), $"LocalWisdomStory.Layer must recognize combat layer D{dId}/Q{qId}");
        }
        var d96 = prepared.First(d => d.Id == 96 && d.QuestConnections.Contains((ushort)3599));
        var r96Boss = d96.Rooms.Single(r => r.X == d96.BossX && r.Y == d96.BossY);
        Check.Equal(76113u, r96Boss.CinematicLayer?.MapId ?? 0u);
        Check.True(r96Boss.CinematicLayer!.Monsters.IsEmpty, "D96/Q3599 cinematic layer 76113 must remain non-combat");

        // 3) 多段 layered 房间正确装入 ExtraCinematicLayers（如 193/3851 的 70485+70486、15/3191 的 4 层、100003269/21055 的 4 层）
        var d193 = prepared.First(d => d.Id == 193 && d.QuestConnections.Contains((ushort)3851));
        var r193Boss = d193.Rooms.Single(r => r.X == d193.BossX && r.Y == d193.BossY);
        Check.Equal(70485u, r193Boss.CinematicLayer?.MapId ?? 0u);
        Check.True(r193Boss.ExtraCinematicLayers.Any(l => l.MapId == 70486u), "D193/Q3851 must bind second layer 70486");
        var d15m3191 = prepared.First(d => d.Id == 15 && d.QuestConnections.Contains((ushort)3191));
        Check.True(d15m3191.Rooms.Any(r => r.CinematicLayer is not null && r.ExtraCinematicLayers.Length >= 3),
            "D15/Q3191 must bind all 4 layered stages");

        // 4) 疑惑之村普通路线在入场时创建电梯，3352 在第二间房创建。
        var archer = CreateTestCharacter(53, 16) with { Stats = new LocalCharacterTemplates(provider).Get(16)!.Stats };
        var ordinary = dungeons.GetForCharacter(7, 53, archer, 0, [], 0, 3064164093);
        Check.True(ordinary?.Start.MapId == 16408, "D53 ordinary entry must select the (2,5) elevator");
        await CheckVillageElevator(archer, ordinary!, 16408, 16414);
        var story = prepared.First(d => d.Id == 53 && d.QuestConnections.Contains((ushort)3352));
        await CheckVillageElevator(archer, story, 76384, 76382);

        // 5) 断前置任务 episode 12443 与 side 2903：满足等级/职业及所有仍在 PVF 中的前置后，不再被已删除前置(12461/4872)阻断
        var lv110Char = CreateTestCharacter(110);
        foreach (ushort brokenId in new ushort[] { 12443, 2903 })
        {
            var brokenQuest = quests.Get(brokenId)!;
            var existingPrereqs = brokenQuest.Required.SelectMany(g => g).Where(id => quests.Get(id) is not null)
                .Distinct().ToImmutableDictionary(id => id, _ => (byte)1);
            var matchedChar = CreateTestCharacter(
                level: Math.Max(brokenQuest.MinimumLevel, (byte)1),
                job: brokenQuest.Job < 0 ? (byte)0 : (byte)brokenQuest.Job,
                growType: brokenQuest.Grow < 0 ? (byte)1 : (byte)brokenQuest.Grow);
            var eligibleChar = matchedChar with
            {
                Gameplay = matchedChar.Gameplay with
                {
                    Quests = matchedChar.Gameplay.Quests with { Cleared = existingPrereqs }
                }
            };
            string? issue = LocalQuestsRules.AcceptanceIssue(eligibleChar, brokenQuest, quests);
            Check.True(issue is null, $"Quest {brokenId} with retired prereq must be acceptable, got: {issue}");
        }

        // 6) Town 97 (Ozma_Quest.twn) 对携带已清 12422 + 进行中 12412 的 110CN 角色放行进入（100 级严格模式仍拒绝）
        var townRoutes = new TownRouteCatalog(provider) { RelaxedClient110QuestGates = true };
        var strictTownRoutes = new TownRouteCatalog(provider) { RelaxedClient110QuestGates = false };
        var q12412 = quests.Get(12412)!;
        var char12412 = lv110Char with
        {
            Gameplay = lv110Char.Gameplay with
            {
                Quests = lv110Char.Gameplay.Quests with
                {
                    Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(12422, 1),
                    Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(12412, new(q12412.Hash, [1], ImmutableHashSet<string>.Empty))
                }
            }
        };
        Check.True(townRoutes.AllowsPosition(char12412, new LocalTownPoint(97, 0, 500, 300, 0)),
            "Town 97 must allow entry while epic 12412 is active even when 12422 is pre-cleared");
        Check.True(!strictTownRoutes.AllowsPosition(char12412, new LocalTownPoint(97, 0, 500, 300, 0)),
            "Strict 100-cap town gate must still enforce Town 97 [off quest] 12422");
    }

    private static async Task CheckVillageElevator(LocalCharacter ch, LocalDungeonDefinition definition, uint map, uint nextMap)
    {
        bool entry = map != 76384;
        var room = entry ? definition.Start : definition.Rooms.Single(r => r.MapId == map);
        Check.Equal(map, room.MapId);
        Check.Equal(entry ? 1 : 2, room.Monsters.Length);
        if (!entry) Check.True(room.Monsters[0] is { Code: 1, BlocksRoom: false }, "Scenery must not block the exit");
        await using var session = new GameSession(8, new GateExecutor());
        var account = new LocalAccountSnapshot("cloud:1", session.Id, 1, LocalEntryPhase.TownReady, [ch], ch, 1);
        var run = new LocalDungeonState(session.Id, 1, ch.Id, LocalDungeonPhase.Loading, 7, [53], definition, 3064164093)
            { Room = room, RunId = Guid.NewGuid() };
        var sent = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        if (entry)
            await Client110DungeonModule.SendEntryAsync(new(LocalDungeonStatus.EntryStarted, account, run), context, 1, true, default);
        else
            await Client110DungeonModule.SendRoomAsync(new(LocalDungeonStatus.RoomStarted, account, run), context, 1, default);
        var notice = sent.Single(p => p.Class == 0 && p.Opcode == 29).Body;
        Check.Equal(map, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(32)));
        Check.Equal((byte)room.Monsters.Length, notice[36]);
        int cyclops = 37 + (room.Monsters.Length - 1) * Client110DungeonPackets.RoomSpawnEntryBytes;
        Check.Equal((uint)(room.Monsters.Length - 1), BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(cyclops + 2)));
        Check.Equal((byte)1, notice[cyclops + 15]);
        Check.Equal((byte)0, notice[cyclops + 16]);
        if (!entry)
        {
            Check.Equal((byte)0, notice[37 + 15]);
            Check.Equal((byte)0xFF, notice[37 + 16]);
        }
        Check.True(sent.All(p => p.Opcode != 254), "Landing must wait for the Cyclops death report");
        Check.Equal(56716u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(cyclops + 8)));
        Check.Equal((byte)49, notice[cyclops + 12]);
        Check.Equal(100u, BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(cyclops + 17)));
        ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(cyclops + 6));
        await using var fixture = await QuestCinematicTests.Fixture.Create($"village-{map}");
        var player = fixture.Account.Selected!;
        run = run with { Owner = fixture.Account.OwnerGuid, Epoch = fixture.Account.Epoch, CharacterId = player.Id, RewardLevel = player.Level };
        CommandContext Context(LocalDungeonState state) => new(fixture.Account.OwnerGuid,
            new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty.Add(typeof(LocalAccountSnapshot), fixture.Account)
                .Add(typeof(LocalAssetsSnapshot), fixture.Assets).Add(typeof(LocalDungeonState), state)));
        var flow = new LocalDungeonExecutor(fixture.EntryStore, new OrdinaryDungeonGate(), new FakeDungeonCatalog(definition), new FoundationExecutor());
        var load = new LocalDungeonLoadedCommand();
        var ready = ((LocalDungeonOutcome)(await flow.ExecuteAsync(load, Context(run), default)).Outcome!).Run;
        Check.Equal(entry, ready.VillageElevator is not null);
        Check.True(!LocalDungeonCombatRules.RoomCleared(ready, room), "Elevator must wait for the Cyclops");
        var combat = new LocalDungeonCombatExecutor(fixture.AssetsStore, new TestQuestCatalog(true), new FakeProgression(),
            new FakeDungeonExperience(), new FoundationExecutor(), enabled: true);
        var body = new byte[88];
        BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), player.Id);
        body[30] = 1;
        var report = new LocalDungeonDeathCommand(actor, player.Id, [.. body]);
        var result = await combat.ExecuteAsync(report, Context(ready), default);
        using var write = result.Prepared;
        var kill = (LocalDungeonCombatOutcome)(write?.Success.Outcome ?? result.Outcome)!;
        Check.True(kill.Result == LocalDungeonCombatStatus.Accepted, kill.Reason ?? "Cyclops report rejected");
        var cleared = kill.Run;
        Check.True(cleared.ClearedRooms.Contains((room.X, room.Y)), "Cyclops death must clear the elevator");
        sent.Clear();
        await Client110DungeonModule.ProjectCombatAsync(kill, null, context, 2, default);
        var projection = new Client110VillageElevator(run.RunId);
        var sentAt = report.ReceivedAt.AddMilliseconds(250);
        await projection.ProjectAsync(context, cleared, sentAt, default);
        var landing = sent.Single(p => p.Class == 0 && p.Opcode == 254);
        Check.True(landing.Body.SequenceEqual(new byte[] { 0, 1 }));
        Check.True(sent.FindIndex(p => p.Opcode == 38) == 0 && sent.IndexOf(landing) > 0);
        var next = definition.Rooms.Single(r => r.MapId == nextMap);
        sent.Clear();
        await Client110DungeonModule.ProjectCombatAsync(kill with { Result = LocalDungeonCombatStatus.Replay }, null, context, 3, default);
        Check.True(sent.All(p => p.Opcode != 254), "Repeated C39 must not restart the elevator");
        if (!entry)
        {
            Check.Equal(nextMap, LocalDungeonNavigation.Destination(cleared, next.X, next.Y).MapId);
            return;
        }

        var timer = ready.VillageElevator!;
        Check.Equal(load.ReceivedAt.AddSeconds(60), timer.Deadline);
        Check.Equal(report.ReceivedAt, cleared.VillageElevator!.ClearedAt!.Value);
        Check.Equal(sentAt, Client110VillageElevator.LandingSentAt(session, run.RunId));
        var rightOpen = sentAt.AddSeconds(6);
        async Task<LocalDungeonStatus> Move(LocalDungeonState state, byte x, DateTimeOffset at)
        {
            var move = new LocalDungeonMoveCommand(x, room.Y)
            {
                ReceivedAt = at, VillageLandingSentAt = Client110VillageElevator.LandingSentAt(session, state.RunId)
            };
            var effect = await flow.ExecuteAsync(move, Context(state), default);
            return ((LocalDungeonOutcome)effect.Outcome!).Result;
        }
        Check.Equal(LocalDungeonStatus.Rejected, await Move(cleared, next.X, rightOpen.AddTicks(-1)));
        Check.Equal(LocalDungeonStatus.Rejected, await Move(cleared, 1, rightOpen));
        Check.Equal(LocalDungeonStatus.RoomStarted, await Move(cleared, next.X, rightOpen));
        Check.Equal(LocalDungeonStatus.Rejected, await Move(cleared with { RunId = Guid.NewGuid() }, next.X, rightOpen));
        await projection.ProjectAsync(context, cleared, rightOpen.AddTicks(-1), default);
        Check.True(sent.All(p => p.Opcode != 488 && p.Opcode != 12));
        await projection.ProjectAsync(context, cleared, rightOpen, default);
        await projection.ProjectAsync(context, cleared, timer.Deadline, default);
        Check.True(sent.Single(p => p.Opcode == 488).Body.SequenceEqual(LocalServerNoticePackets.TimedMessage110("右侧出口已开启  →")));
        Check.True(sent.Single(p => p.Opcode == 12).Body.SequenceEqual(Client110DungeonPackets.SystemMessageN12("右侧出口已开启  →")));
        Check.Equal((byte)1, (timer with { ClearedAt = timer.Deadline.AddTicks(-1) }).LandingAt(timer.Deadline));
        Check.Equal((byte)2, (timer with { ClearedAt = timer.Deadline }).LandingAt(timer.Deadline));

        var timeout = new Client110VillageElevator(run.RunId);
        sent.Clear();
        await timeout.ProjectAsync(context, ready, load.ReceivedAt, default);
        foreach (int seconds in new[] { 12, 20, 26 })
        {
            var betweenWaves = load.ReceivedAt.AddSeconds(seconds);
            await timeout.ProjectAsync(context, ready, betweenWaves, default);
            Check.Equal(LocalDungeonStatus.Rejected, await Move(ready, 1, betweenWaves));
            Check.Equal(LocalDungeonStatus.Rejected, await Move(ready, 3, betweenWaves));
        }
        Check.True(sent.All(p => p.Opcode != 488 && p.Opcode != 254));
        await timeout.ProjectAsync(context, ready, timer.Deadline.AddSeconds(-13), default);
        await timeout.ProjectAsync(context, ready, timer.Deadline.AddTicks(-1), default);
        Check.True(sent.Single(p => p.Opcode == 254).Body.SequenceEqual(new byte[] { 3, 0 }));
        sent.Clear();
        await timeout.ProjectAsync(context, ready, timer.Deadline, default);
        await timeout.ProjectAsync(context, ready, timer.Deadline.AddSeconds(8), default);
        await timeout.ProjectAsync(context, ready, timer.Deadline.AddSeconds(12), default);
        Check.True(sent.Single(p => p.Opcode == 254).Body.SequenceEqual(new byte[] { 0, 2 }));
        Check.True(sent.All(p => p.Opcode != 488), "Impact alone must not announce an open exit");
        Check.True(sent.Single(p => p.Opcode == 12).Body.SequenceEqual(Client110DungeonPackets.SystemMessageN12("电梯坠落！落地并清除全部怪物后才能离开。")));
        var impact = timer.Deadline.AddSeconds(8);
        Check.Equal(LocalDungeonStatus.Rejected, await Move(ready, 1, impact.AddSeconds(4)));
        var duringFall = cleared with { VillageElevator = timer with { ClearedAt = timer.Deadline.AddSeconds(2) } };
        Check.Equal(LocalDungeonStatus.Rejected, await Move(duringFall, 1, impact.AddTicks(-1)));
        Check.Equal(LocalDungeonStatus.RoomStarted, await Move(duringFall, 1, impact));
        var lateKill = impact.AddSeconds(5);
        var crashed = cleared with { VillageElevator = timer with { ClearedAt = lateKill } };
        Check.Equal(LocalDungeonStatus.RoomStarted, await Move(crashed, 1, lateKill));
        Check.Equal(LocalDungeonStatus.Rejected, await Move(crashed, 3, lateKill));
        sent.Clear();
        await timeout.ProjectAsync(context, crashed, lateKill, default);
        await timeout.ProjectAsync(context, crashed, lateKill.AddSeconds(1), default);
        Check.True(sent.All(p => p.Opcode != 254));
        Check.True(sent.Single(p => p.Opcode == 488).Body.SequenceEqual(LocalServerNoticePackets.TimedMessage110("←  左侧出口已开启")));
        Check.True(sent.Single(p => p.Opcode == 12).Body.SequenceEqual(Client110DungeonPackets.SystemMessageN12("←  左侧出口已开启")));
    }

    private static async Task QuestChainMultilayerImageCommAndReachRangeFixes()
    {
        // 1. C467 / ACK467 视频通信装置：协议编解码 + 8B 零填充修剪 + 原子扣 10000 金币与余额不足拒绝
        byte[] ack467Ok = Client110CommercePackets.ImageCommunicationAccepted(10_000, 90_000);
        Check.Equal(9, ack467Ok.Length);
        Check.Equal((byte)1, ack467Ok[0]);
        Check.Equal(10_000u, BinaryPrimitives.ReadUInt32LittleEndian(ack467Ok.AsSpan(1, 4)));
        Check.Equal(90_000u, BinaryPrimitives.ReadUInt32LittleEndian(ack467Ok.AsSpan(5, 4)));
        byte[] ack467Fail = Client110CommercePackets.ImageCommunicationRejected(2);
        Check.Equal(5, ack467Fail.Length);
        Check.Equal((byte)0, ack467Fail[0]);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(ack467Fail.AsSpan(1, 4)));

        int bs467 = Client110PacketCrypto.BlockSize(Client110CommercePackets.ImageCommunicationUseOpcode);
        Check.Equal(8, bs467);
        Check.Equal(0, Client110PacketCodec.TrimKnownC2SPadding(1, Client110CommercePackets.ImageCommunicationUseOpcode, new byte[bs467]).Length);

        await using var fixture = await QuestCinematicTests.Fixture.Create("110cn-image-comm-467");
        var emptyQuests = new TestQuestCatalog(true);
        var questExec = new LocalQuestsExecutor(fixture.AssetsStore, emptyQuests, new FakeProgression(), _ => null, new FoundationExecutor());
        CommandContext MakeCtx(LocalAccountSnapshot acc, LocalAssetsSnapshot assets) => new(acc.OwnerGuid,
            new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), acc).Add(typeof(LocalAssetsSnapshot), assets)));

        // 余额不足（默认 0 金币）应拒绝且不产生 Prepared 写入
        var poorEffect = await questExec.ExecuteAsync(new LocalImageCommunicationCommand(1, 10_000), MakeCtx(fixture.Account, fixture.Assets), default);
        Check.True(poorEffect.Prepared is null);
        Check.Equal(LocalGameplayStatus.Rejected, ((LocalGameplayOutcome)poorEffect.Outcome!).Result);

        // 存入 25,000 金币后扣 10,000 成功，余额 15,000
        var funded = LocalAssetsRules.PlanChange(fixture.Account, fixture.Assets, [], [], new(Gold: 25_000),
            new("seed-gold-467", "{}", "funded"), fixture.Account.Selected!);
        LocalAccountSnapshot accFunded;
        using (var seedWrite = await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account, fixture.Assets, fixture.Account.Selected!, funded, default))
        {
            seedWrite.Commit();
            accFunded = seedWrite.ProposedAccount;
        }
        var fundedAssets = await fixture.AssetsStore.ReadAssetsAsync(accFunded, null, default);
        var paidEffect = await questExec.ExecuteAsync(new LocalImageCommunicationCommand(2, 10_000), MakeCtx(accFunded, fundedAssets), default);
        Check.True(paidEffect.Prepared is not null, "Image communication must prepare durable gold debit");
        LocalAccountSnapshot accPaid;
        using (paidEffect.Prepared)
        {
            paidEffect.Prepared!.Commit();
            accPaid = ((LocalGameplayOutcome)paidEffect.Prepared!.Success.Outcome!).Account;
        }
        var afterPaid = await fixture.AssetsStore.ReadAssetsAsync(accPaid, null, default);
        Check.Equal(15_000L, afterPaid.Gold);

        // 2. ExtraCinematicLayers 多段顺序切层状态机与 ClearMap 匹配
        var layer0 = new LocalDungeonRoom(0, 0, 70485, [], 0);
        var layer1 = new LocalDungeonRoom(0, 0, 70486, [], 0);
        var layer2 = new LocalDungeonRoom(0, 0, 70487, [], 0);
        var baseRoom = new LocalDungeonRoom(0, 0, 70458, [new(70218, 80, 3, true) { Dummy = true }], 1)
        {
            CinematicLayer = layer0,
            ExtraCinematicLayers = [layer1, layer2]
        };
        var nextRoom = new LocalDungeonRoom(1, 0, 70459, [], 4);
        var multiDef = new LocalDungeonDefinition(193, 78, 1, 0, 0, baseRoom)
        {
            Rooms = [baseRoom, nextRoom],
            ResourceHash = new('B', 64),
            QuestConnections = ImmutableHashSet.Create((ushort)3851),
            Client110RelaxedStory = true
        };
        var run0 = LocalDungeonState.Empty with
        {
            Owner = accPaid.OwnerGuid, Epoch = accPaid.Epoch, CharacterId = accPaid.Selected!.Id,
            RunId = Guid.NewGuid(), Phase = LocalDungeonPhase.Ready, Definition = multiDef, Room = baseRoom,
            InitializedRooms = ImmutableHashSet.Create((baseRoom.X, baseRoom.Y))
        };
        var dgExec = new LocalDungeonExecutor(fixture.EntryStore, new OrdinaryDungeonGate(), new FakeDungeonCatalog(multiDef), new FoundationExecutor(), fixture.AssetsStore);
        CommandContext DgCtx(LocalDungeonState r) => new(accPaid.OwnerGuid,
            new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), accPaid).Add(typeof(LocalAssetsSnapshot), afterPaid)
                .Add(typeof(LocalDungeonState), r)));
        // 基座 -> layer0 (index=0) -> layer1 (index=1) -> layer2 (index=2) -> 基座
        var s1 = ((LocalDungeonOutcome)(await dgExec.ExecuteAsync(new LocalDungeonMoveCommand(0, 0) { Layer = true, Sequence = 10 }, DgCtx(run0), default)).Outcome!).Run;
        Check.Equal(70485u, s1.Scene!.MapId);
        s1 = s1 with { Phase = LocalDungeonPhase.Ready, InitializedLayers = s1.InitializedLayers.Add((0, 0)) };
        var s2 = ((LocalDungeonOutcome)(await dgExec.ExecuteAsync(new LocalDungeonMoveCommand(0, 0) { Layer = true, Sequence = 11 }, DgCtx(s1), default)).Outcome!).Run;
        Check.Equal(70486u, s2.Scene!.MapId);
        Check.Equal((byte)1, s2.CinematicLayerIndex);
        Check.True(s2.CreateCurrentRoom);
        s2 = s2 with { Phase = LocalDungeonPhase.Ready };
        var s3 = ((LocalDungeonOutcome)(await dgExec.ExecuteAsync(new LocalDungeonMoveCommand(0, 0) { Layer = true, Sequence = 12 }, DgCtx(s2), default)).Outcome!).Run;
        Check.Equal(70487u, s3.Scene!.MapId);
        Check.Equal((byte)2, s3.CinematicLayerIndex);
        s3 = s3 with { Phase = LocalDungeonPhase.Ready };
        var s4 = ((LocalDungeonOutcome)(await dgExec.ExecuteAsync(new LocalDungeonMoveCommand(0, 0) { Layer = true, Sequence = 13 }, DgCtx(s3), default)).Outcome!).Run;
        Check.True(!s4.InCinematicLayer);
        Check.Equal((byte)0, s4.CinematicLayerIndex);
        Check.Equal(70458u, s4.Scene!.MapId);

        // 3. HuntEnemy (kind=1) 脚本销毁识别与副本内 trigger=0x10 放行（图 5 Q3596 75043）
        var q3596 = new LocalQuestDefinition(3596, LocalQuestKind.HuntEnemy, 0, [93, -1, 75043, 1, 1], new('C', 64),
            1, 110, -1, -1, 0, "epic", 0, [], [], [], [], [], [], [], [], null)
        {
            DestinationDungeons = [93],
            Client110Verified = true
        };
        var qCat = new TestQuestCatalog(true, q3596);
        var char3596 = CreateTestCharacter(70) with
        {
            Gameplay = CreateTestCharacter(70).Gameplay with
            {
                Quests = new(ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(3596, new(q3596.Hash, [1], ImmutableHashSet<string>.Empty)),
                    ImmutableDictionary<ushort, byte>.Empty)
            }
        };
        var room93 = new LocalDungeonRoom(4, 1, 76086, [new(75043, 66, 3, true)], 0);
        var def93 = new LocalDungeonDefinition(93, 66, 3, 4, 1, room93) { Rooms = [room93], ResourceHash = new('D', 64), Client110RelaxedStory = true };
        var run93 = LocalDungeonState.Empty with { RunId = Guid.NewGuid(), Definition = def93, Room = room93, Phase = LocalDungeonPhase.Ready };
        Check.True(LocalQuestsRules.IsPendingMonsterKillTarget(char3596, qCat, run93, 75043u));
        Check.True(LocalQuestsRules.HasPendingMonsterKillInRoom(char3596, qCat, run93, room93));
        Check.True(LocalQuestsRules.CompletesPendingMonsterKillInRoom(char3596, qCat, run93, room93, 75043u));
        var triggered3596 = LocalQuestsRules.Trigger(char3596, afterPaid, q3596, 0x10, 0, qCat, run93, fixture.Account);
        Check.Equal(1u, triggered3596.Gameplay.Quests.Active[3596].Remaining[0]);

        // 4. 神界动态跟随神兽 ReachRange（Town == 0 && Client110Dynamic == true）城镇 C33 回调确认到达
        var q21631 = new LocalQuestDefinition(21631, LocalQuestKind.ReachRange, 0, [100001931, 200, 200], new('E', 64),
            1, 110, -1, -1, 0, "mission", 0, [], [], [], [], [], [], [], [], null)
        {
            NpcRangeTarget = new(100001931, 0, 0, 0, 0, new('F', 64)) { Client110Dynamic = true },
            Client110Verified = true
        };
        var char21631 = CreateTestCharacter(110) with
        {
            Gameplay = CreateTestCharacter(110).Gameplay with
            {
                Quests = new(ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(21631, new(q21631.Hash, [1], ImmutableHashSet<string>.Empty)),
                    ImmutableDictionary<ushort, byte>.Empty)
            }
        };
        var arrived21631 = LocalQuestsRules.Trigger(char21631, afterPaid, q21631, 0, 0, new TestQuestCatalog(true, q21631));
        Check.Equal(0u, LocalQuestsRules.Remaining(arrived21631, afterPaid, q21631, new TestQuestCatalog(true, q21631)));
        Check.True(LocalQuestTownRange.HasArrival(arrived21631.Gameplay.Quests.Active[21631], q21631));

        // 5. 110CN 废弃无模板奖励跳过（100 级仍严格抛异常）
        var qRetiredReward = new LocalQuestDefinition(9153, LocalQuestKind.MeetNpc, 0, [1], new('1', 64),
            1, 110, -1, -1, 0, "guide", 0, [], [], [], [], [], [], [], [new(490011648u, 10)], null)
        {
            Client110Verified = true
        };
        var active9153 = accPaid.Selected! with
        {
            Gameplay = accPaid.Selected!.Gameplay with
            {
                Quests = new(ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(9153, new(qRetiredReward.Hash, [0], ImmutableHashSet<string>.Empty) { NpcMet = true }),
                    ImmutableDictionary<ushort, byte>.Empty)
            }
        };
        LocalAccountSnapshot acc9153;
        using (var w9153 = await fixture.AssetsStore.PrepareGameplayChangeAsync(accPaid, afterPaid, active9153, afterPaid, default))
        {
            w9153.Commit();
            acc9153 = w9153.ProposedAccount;
        }
        var assets9153 = await fixture.AssetsStore.ReadAssetsAsync(acc9153, null, default);
        var qExec9153 = new LocalQuestsExecutor(fixture.AssetsStore, new TestQuestCatalog(true, qRetiredReward), new FakeProgression(), _ => null, new FoundationExecutor());
        var claim9153 = await qExec9153.ExecuteAsync(new LocalQuestCompleteCommand(9153), MakeCtx(acc9153, assets9153), default);
        Check.True(claim9153.Prepared is not null, "110CN quest with retired reward template must complete cleanly");
        claim9153.Prepared!.Dispose();

        // 6. 110CN 剧情副本动态脚本场景物（Actor=16111, owner=FFFF, 0参与者）按 Replay 吸收
        var combatExec = new LocalDungeonCombatExecutor(fixture.AssetsStore, emptyQuests, new FakeProgression(), new FakeDungeonExperience(), new FoundationExecutor(), enabled: true);
        byte[] sceneryBody = new byte[74];
        BinaryPrimitives.WriteUInt16LittleEndian(sceneryBody.AsSpan(0, 2), 16111);
        BinaryPrimitives.WriteUInt16LittleEndian(sceneryBody.AsSpan(4, 2), ushort.MaxValue);
        sceneryBody[30] = 0;
        var sceneryRes = await combatExec.ExecuteAsync(new LocalDungeonDeathCommand(16111, ushort.MaxValue, ImmutableArray.Create(sceneryBody)), DgCtx(run0), default);
        var sceneryOutcome = (LocalDungeonCombatOutcome)sceneryRes.Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Replay, sceneryOutcome.Result);
        Check.True(!sceneryOutcome.Apply);
    }

    private static async Task GrowthGuideAutoAcceptN561Group3N2437AndClaimLoop()
    {
        // 1. N2437 线格式 (U32 count + sorted U16 questId + U32 remaining) 与 N561 第 3 组
        byte[] n2437 = Client110QuestPackets.GrowthGuideAccepted([(21331, 1u), (21328, 0u)]);
        Check.Equal(4 + 2 * 6, n2437.Length);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n2437.AsSpan(0, 4)));
        Check.Equal((ushort)21328, BinaryPrimitives.ReadUInt16LittleEndian(n2437.AsSpan(4, 2)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n2437.AsSpan(6, 4)));
        Check.Equal((ushort)21331, BinaryPrimitives.ReadUInt16LittleEndian(n2437.AsSpan(10, 2)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n2437.AsSpan(12, 4)));

        byte[] n561 = Client110QuestPackets.ActiveQuests([(1001, 2u)], [], [(21328, 0u), (21331, 1u)]);
        Check.Equal(12 + 3 * 6, n561.Length);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n561.AsSpan(0, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n561.AsSpan(10, 4)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n561.AsSpan(14, 4)));

        // 2. 构造测试成长指南任务：前置已清(Q21328)、装备系统C33(Q21331)、Q22484融合(Sub=7, data[0]==-1)、他职业任务(Q21999) + 25 个额外成长指南 + 21 个普通任务
        var rewardTemplate = new LocalItemTemplate(10349249u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, 0xFFFF, new('A', 64));
        var qClearTarget = new LocalQuestDefinition(9149, LocalQuestKind.MeetNpc, -1, [1], new('1', 64),
            1, 110, -1, -1, -1, "guide", 0, [], [], [], [], [], [], [], [], null) { Client110Verified = true };
        var q21328 = new LocalQuestDefinition(21328, LocalQuestKind.ClientAction, -1, [9149], new('2', 64),
            110, 255, -1, -1, -1, "110lv growth guide", 0, [], [], [], [], [], [], [], [new(rewardTemplate.TemplateId, 1)], null)
        { Client110Verified = true, ObjectiveType = "new clear quest" };
        var q21331 = new LocalQuestDefinition(21331, LocalQuestKind.ClientAction, 17, [1], new('3', 64),
            110, 255, -1, -1, -1, "110lv growth guide", 0, [], [], [], [], [], [], [], [new(rewardTemplate.TemplateId, 1)], null)
        { Client110Verified = true, ObjectiveType = "equipment system" };
        var q22484 = new LocalQuestDefinition(22484, LocalQuestKind.ClientAction, 7, [-1, 20, 100313468], new('4', 64),
            110, 255, -1, -1, -1, "110lv growth guide", 0, [], [], [], [], [], [], [], [new(rewardTemplate.TemplateId, 1)], null)
        { Client110Verified = true, ObjectiveType = "new equipped item" };
        var qOtherJob = new LocalQuestDefinition(21999, LocalQuestKind.ClientAction, 17, [1], new('5', 64),
            110, 255, -1, -1, -1, "110lv growth guide", 0, [], [], [], [new(5, -1, -1)], [], [], [], [], null)
        { Client110Verified = true, ObjectiveType = "equipment system" };

        var allDefs = new List<LocalQuestDefinition> { qClearTarget, q21328, q21331, q22484, qOtherJob };
        for (ushort i = 0; i < 25; i++)
        {
            allDefs.Add(new LocalQuestDefinition((ushort)(22000 + i), LocalQuestKind.ClientAction, 17, [1], new('6', 64),
                110, 255, -1, -1, -1, "110lv growth guide", 0, [], [], [], [], [], [], [], [], null)
            { Client110Verified = true, ObjectiveType = "equipment system" });
        }
        for (ushort i = 0; i < 21; i++)
        {
            allDefs.Add(new LocalQuestDefinition((ushort)(1000 + i), LocalQuestKind.MeetNpc, -1, [1], new('7', 64),
                1, 110, -1, -1, -1, "side", 0, [], [], [], [], [], [], [], [], null)
            { Client110Verified = true });
        }
        var catalog = new TestQuestCatalog(tolerateCrossVersion: true, allDefs.ToArray());

        // 3. 109 级不触发，110 级自动同步并跳过他职业任务，且幂等
        var ch109 = CreateTestCharacter(109);
        Check.True(!LocalQuestsRules.NeedsGrowthGuideSync(ch109, catalog));

        var ch110 = CreateTestCharacter(110) with
        {
            Gameplay = CreateTestCharacter(110).Gameplay with
            {
                Quests = new(ImmutableDictionary<ushort, LocalActiveQuest>.Empty,
                    ImmutableDictionary<ushort, byte>.Empty.Add(9149, 1))
            }
        };
        Check.True(LocalQuestsRules.NeedsGrowthGuideSync(ch110, catalog));
        var synced = LocalQuestsRules.SyncGrowthGuideActive(ch110, catalog);
        Check.True(!LocalQuestsRules.NeedsGrowthGuideSync(synced, catalog));
        Check.True(ReferenceEquals(synced, LocalQuestsRules.SyncGrowthGuideActive(synced, catalog)));
        Check.Equal(28, synced.Gameplay.Quests.Active.Count);
        Check.True(synced.Gameplay.Quests.Active.ContainsKey(21328));
        Check.True(synced.Gameplay.Quests.Active.ContainsKey(21331));
        Check.True(synced.Gameplay.Quests.Active.ContainsKey(22484));
        Check.True(!synced.Gameplay.Quests.Active.ContainsKey(21999), "Other-job growth guide quest must not be accepted");

        // 4. 容量隔离：已有 28 个成长指南任务时仍可接满 20 个普通任务，第 21 个普通任务被拒
        var emptyAssets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, synced.Id, synced.Revision, []);
        var withOrd = synced;
        for (ushort i = 0; i < 20; i++)
            withOrd = LocalQuestsRules.Accept(withOrd, emptyAssets, catalog.Get((ushort)(1000 + i))!, catalog);
        Check.Equal(20, LocalQuestsRules.CountOrdinaryActive(withOrd, catalog));
        Check.Throws<InvalidDataException>(() => LocalQuestsRules.Accept(withOrd, emptyAssets, catalog.Get(1020)!, catalog));

        // 5. 放弃与 CompleteActiveQuests 保护成长指南任务
        Check.Throws<InvalidDataException>(() => LocalQuestsRules.Abandon(withOrd, 21328, catalog));
        var cleaned = LocalPastQuestsRules.CompleteActiveQuests(withOrd, catalog);
        Check.Equal(0, LocalQuestsRules.CountOrdinaryActive(cleaned, catalog));
        Check.Equal(28, cleaned.Gameplay.Quests.Active.Count);
        Check.True(cleaned.Gameplay.Quests.Active.ContainsKey(21328));
        Check.Equal((byte)0, cleaned.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21328));

        // 6. Q22484 (Sub=7, data[0]==-1) 融合装备实时判定
        var necklaceTemplate = new LocalItemTemplate(100313400u, LocalItemKind.Equipment, 9, 64, 20, 1, 35, 105, 0xFFFF, new('B', 64))
        { WornSlotIsNative = true };
        var rawWorn = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(rawWorn.AsSpan(2), necklaceTemplate.TemplateId);
        var wornWithFusion = new LocalAssetsSnapshot(Guid.NewGuid(), 1, synced.Id, synced.Revision, [])
        {
            Items =
            [
                new LocalItemAsset(Guid.NewGuid(), necklaceTemplate, 1, 3, 20,
                    new LocalItemAttributes(1, 35) { Amalgamation = new LocalAmalgamationState(100313468u) },
                    [.. rawWorn], [])
            ]
        };
        Check.Equal(0u, LocalQuestsRules.Remaining(synced, wornWithFusion, q22484, catalog));
        Check.Equal(1u, LocalQuestsRules.Remaining(synced, emptyAssets, q22484, catalog));

        // 7. 完整 Host 闭环：老角色进城自动补齐 -> N561 Group3 + N2437 -> C33(仅ACK33) -> C34领奖入包
        await using var fixture = await QuestCinematicTests.Fixture.Create("110cn-growth-guide-claim");
        var baseChar = fixture.Account.Selected! with
        {
            Level = 110,
            Gameplay = fixture.Account.Selected!.Gameplay with
            {
                Quests = new(ImmutableDictionary<ushort, LocalActiveQuest>.Empty,
                    ImmutableDictionary<ushort, byte>.Empty.Add(9149, 1))
            }
        };
        await fixture.Save(baseChar);

        var questExec = new LocalQuestsExecutor(fixture.AssetsStore, catalog, new FakeProgression(),
            id => id == rewardTemplate.TemplateId ? rewardTemplate : null, new SeedGrowthGuideExecutor(fixture));
        await using var session = new GameSession(16, questExec);
        await fixture.Reconnect(session.Id);
        await session.SubmitAsync(new SeedGrowthGuideCommand(), default);

        var sentFrames = new List<WirePacket>();
        var routeCtx = new RouteContext(session, (raw, _) =>
        {
            sentFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };

        var entryPkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 143, 1, false, [], []);
        await Client110QuestsCommerceModule.ProjectEntryAsync(entryPkt, routeCtx, new RouteResult("LocalEntryTownReady"), catalog, default);

        var activeFrame = sentFrames.LastOrDefault(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode);
        var acceptFrame = sentFrames.LastOrDefault(p => p.Class == 0 && p.Opcode == Client110QuestPackets.GrowthGuideAcceptNoticeOpcode);
        var availFrame = sentFrames.LastOrDefault(p => p.Class == 0 && p.Opcode == Client110QuestPackets.AvailableQuestsOpcode);
        Check.True(activeFrame is not null, "TownReady entry must send N561");
        Check.True(acceptFrame is not null, "TownReady entry must send N2437 for active growth guide quests");
        Check.True(availFrame is not null, "TownReady entry must send N21");
        var availIds = Client110QuestsCommerceModule.BuildAvailableQuestIds(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!, catalog);
        Check.True(!availIds.Any(id => LocalQuestsRules.IsGrowthGuide(catalog.Get(id))),
            "N21 BuildAvailableQuestIds must exclude all 110lv growth guide quests so F1 QuestBook never lists them");
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(activeFrame!.Body.AsSpan(0, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(activeFrame.Body.AsSpan(4, 4)));
        Check.Equal(28u, BinaryPrimitives.ReadUInt32LittleEndian(activeFrame.Body.AsSpan(8, 4)));
        Check.Equal(28u, BinaryPrimitives.ReadUInt32LittleEndian(acceptFrame!.Body.AsSpan(0, 4)));

        // C33 推进 Q21331：仅回 ACK33，不重发全量 N561
        var handlers = Client110QuestsCommerceModule.BuildCommandHandlers(catalog);
        sentFrames.Clear();
        byte[] c33Body = new PacketWriter(9).U16(33).U16(21331).U32(0).U8(0).Bytes();
        var r33 = await handlers[33].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 33, 2, false, c33Body, []), routeCtx, default);
        Check.Equal("Client110QuestsProgressed", r33.Outcome);
        Check.True(sentFrames.Any(p => p.Class == 1 && p.Opcode == 33), "C33 must reply ACK33");
        Check.True(!sentFrames.Any(p => p.Class == 0 && p.Opcode == 561), "Growth guide C33 must not spam full N561");

        // C34 领取 Q21328 与 Q21331 奖励：成功入包并移出 Active
        foreach (ushort claimId in new ushort[] { 21328, 21331 })
        {
            sentFrames.Clear();
            byte[] c34Body = new PacketWriter(10).U16(34).U16(claimId).U16(ushort.MaxValue).U16(1).U16(ushort.MaxValue).Bytes();
            var r34 = await handlers[34].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 34, 3, false, c34Body, []), routeCtx, default);
            Check.True(r34.Outcome == "Client110QuestsCompleted", $"Q{claimId} expected Client110QuestsCompleted, got {r34.Outcome}: {r34.Detail}");
            Check.True(sentFrames.Any(p => p.Class == 1 && p.Opcode == 34), $"C34 for Q{claimId} must reply ACK34");
        }
        var finalAccount = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var finalAssets = session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal((byte)1, finalAccount.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21328));
        Check.Equal((byte)1, finalAccount.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21331));
        Check.True(!finalAccount.Selected!.Gameplay.Quests.Active.ContainsKey(21328));
        Check.True(!finalAccount.Selected!.Gameplay.Quests.Active.ContainsKey(21331));
        Check.Equal(2u, LocalItemRules.All(finalAssets).Where(i => i.Template.TemplateId == rewardTemplate.TemplateId).Sum(i => i.Count));
    }

    private sealed record SeedGrowthGuideCommand : SessionCommand;
    private sealed record SeedGrowthGuideOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets];
    }
    private sealed class SeedGrowthGuideExecutor(QuestCinematicTests.Fixture fixture) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedGrowthGuideCommand
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedGrowthGuideOutcome(fixture.Account, fixture.Assets)))
                : ValueTask.FromResult(new CommandEffect("Unknown"));
    }

    private sealed class FakeDungeonExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash => new('0', 64);
        public uint Reward(uint playerLevel, uint monsterLevel, uint monsterType, decimal multiplier) => 0;
    }

    private sealed class FakeProgression : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => 110;
        public long ThresholdForNext(byte level) => level * 1000L;
        public ushort SkillPointsAtLevel(byte level) => 100;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats current) => current;
    }

    private sealed class FakeDungeonCatalog(LocalDungeonDefinition def) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate, byte level) => [def.Id];
        public LocalDungeonDefinition? Get(int gate, uint id, byte level) => id == def.Id ? def : null;
    }
}
