using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110MainlineQuestFixTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Mainline Quest3145 omitted reward type & job 16 reward parse only on Client110", Quest3145OmittedRewardTypeAndJob16);
        yield return ("110CN Mainline Archer job & target character restrictions parse only on Client110", ArcherJobAndTargetCharacterRestrictions);
        yield return ("110CN Mainline P1 quests (MeetNpc sub2, negative ReachRange, duplicate reward type, Q3292 drop, Q12884 question)", P1MainlineSinglePointQuests);
        yield return ("110CN Cross-version active quest rebind refreshes legacy 100 hash for dungeon candidate selection", CrossVersionActiveQuestRebind);
        yield return ("110CN Story experience paired rates & cinematic AIC parse only on Client110", StoryExperiencePairedRatesAndCinematicAic);
        yield return ("110CN DisplayHuntDummy on low dungeon ID & mixed cinematic actors do not block room clear", DisplayHuntDummyAndMixedCinematicBlocking);
        yield return ("110CN Quest EXP percentage formula & level-span percent award keep 100-cap unchanged", QuestExpPercentageFormulaAndLevelSpan);
        yield return ("110CN ServerParameter dungeon EXP overrides & story monster exp rates apply cleanly", ServerParameterExpOverridesAndStoryMonsterRates);
        yield return ("110CN Self-targeting worldmap selector unlocks Q3201 Behemoth 100003313 without breaking 100-cap", SelfTargetingWorldMapSelectorUnlocksQ3201);
        yield return ("110CN Real PVF verifies Q3204 EXP, 100002711 48x override & Q3201 Gate4 admission", RealPvfExpOverridesAndBehemothQ3201);
        yield return ("110CN Non-blocking cinematic layer advances clear-map quest on base clear while blocking combat layer stays gated", NonBlockingCinematicLayerAdvancesClearMapQuest);
        yield return ("110CN Seon boss base dummy must not prematurely settle when layered combat boss exists", SeonCombatLayerBlocksPrematureBaseSettlement);
        yield return ("110CN Quest skip button C1726 codec, SkipEpicChapter & C1758 op9 tutorial report", QuestSkipButtonC1726AndReturnOp9);
        yield return ("110CN Past quests skip auto-grants missing chain quest items (e.g. Q3180 -> 10165054 -> Q21029)", PastQuestsSkipMissingChainQuestItems);
        yield return ("110CN B35 quest nested alternative rolls back provisional clears before trying another branch", ChapterNestedRoute);
        yield return ("110CN B35 quest Northmyre skips only common story when a class has no past awakening route", ChapterNorthmyre);
        yield return ("110CN B35 quest chapter selects the route permitted by the saved answer", () => ChapterAnswerRoute(false));
        yield return ("110CN B35 quest chapter respects an active answer before committing prerequisites", () => ChapterAnswerRoute(true));
        yield return ("110CN B35 quest chapter skips ineligible job and collision alternatives", ChapterCharacterRoute);
        yield return ("110CN B35 quest chapter rejects impossible alternatives without marking a partial route", ChapterImpossibleRoute);
        yield return ("110CN B35 quest chapter preserves a completed alternative and does not clear unused quests", ChapterExistingRoute);
        yield return ("110CN B30 quest button honors a repeated prerequisite with a nondefault answer", ChapterAnswerButton);
        yield return ("110CN B30 quest GM resolves answer after past quest defaults", ChapterAnswerGm);
        yield return ("110CN B30 quest skip keeps a saved active choice and rejects a conflicting branch", ChapterSavedChoice);
        yield return ("110CN B30 quest inconsistent answer requirements cannot commit", ChapterConflictingAnswers);
        yield return ("110CN B23 quest skip fills the entire chain deficit over multiple stacks", SkipChainSplit);
        yield return ("110CN B23 quest skip cannot commit a partial grant when only one slot remains", SkipChainCapacity);
        yield return ("110CN B23 quest skip ignores incompatible and permanently closed story branches", SkipChainBranches);
        yield return ("110CN B23 quest skip preserves future choices and counts held locked items", SkipChainFuture);
        yield return ("110CN B23 quest skip excludes expired holdings and timed rewards", SkipChainExpiry);
    }

    private sealed class StubQuestCatalog(bool tolerateCrossVersion, params LocalQuestDefinition[] definitions) : ILocalQuestCatalog
    {
        private readonly Dictionary<ushort, LocalQuestDefinition> _map = definitions.ToDictionary(d => d.Id);
        public LocalQuestDefinition? Get(ushort id) => _map.GetValueOrDefault(id);
        public ImmutableArray<LocalQuestDefinition> All => _map.Values.ToImmutableArray();
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 100;
        public bool TolerateCrossVersionActive => tolerateCrossVersion;
    }

    private static Task Quest3145OmittedRewardTypeAndJob16()
    {
        const string q3145 = """
[grade]
`[epic]`
[difficulty]
`1`
[npc index]
1
[complete npc index]
2
[dungeon info]
3 -1
[/dungeon info]
[job]
`[all]`
[grow type]
-1
[level]
1 10000
[type]
`[clear map]`
[sub type]
-1
[int data]
76126
[/int data]
[reward int data]
401040095 `[job]` 0 1 1 117000145 `[job]` 16 1 1
[/reward int data]
""";
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(3145, q3145, retainUnsupportedEligibility: true, isClient110: false));
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.GoldPolicy("[reward type]\n`[item]`\n" + q3145, isClient110: false));

        var parsed = LocalQuestCatalog.Parse(3145, q3145, retainUnsupportedEligibility: true, isClient110: true);
        Check.True(parsed.UnsupportedReason is null, "Quest 3145 must parse cleanly in Client110");
        Check.Equal(LocalQuestKind.ClearMap, parsed.Kind);
        Check.True(parsed.DestinationDungeons.SequenceEqual([3]));
        Check.True(parsed.Data.SequenceEqual([76126]));
        Check.Equal(2, parsed.RewardRows.Length);
        Check.Equal(16, parsed.RewardRows[1].Job);
        Check.True(parsed.Client110Verified);

        var gold = LocalQuestCatalog.GoldPolicy(q3145, isClient110: true);
        Check.Equal(1, gold.Level);
        Check.True(gold.Source is null);

        var ticket = LocalQuestCatalog.ParseTicket(3145, q3145, isClient110: true);
        Check.Equal(2, ticket.RewardRows.Length);
        return Task.CompletedTask;
    }

    private static Task ArcherJobAndTargetCharacterRestrictions()
    {
        const string archerJobQuest = """
[grade]
`[epic]`
[difficulty]
`G`
[npc index]
1
[complete npc index]
2
[job]
`[archer]`
[grow type]
-1
[level]
1 10000
[type]
`[meet npc]`
[sub type]
-1
[int data]
2
[/int data]
[target character]
`[archer]` 1 -1
[/target character]
[reward type]
`[item]`
[reward int data]
0 0
[/reward int data]
""";
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(12302, archerJobQuest, retainUnsupportedEligibility: true, isClient110: false));

        var parsed = LocalQuestCatalog.Parse(12302, archerJobQuest, retainUnsupportedEligibility: true, isClient110: true);
        Check.Equal(16, parsed.Job);
        Check.Equal(1, parsed.Targets.Length);
        Check.Equal(16, parsed.Targets[0].Job);
        Check.Equal(1, parsed.Targets[0].Grow);
        return Task.CompletedTask;
    }

    private static Task P1MainlineSinglePointQuests()
    {
        const string q3698 = """
[grade]
`[epic]`
[difficulty]
`G`
[npc index]
59
[complete npc index]
78
[job]
`[all]`
[grow type]
-1
[level]
75 10000
[type]
`[meet npc]`
[sub type]
2
[int data]
78
[/int data]
[reward type]
`[item]`
[reward int data]
0 0
[/reward int data]
""";
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(3698, q3698, retainUnsupportedEligibility: true, isClient110: false));
        var parsed3698 = LocalQuestCatalog.Parse(3698, q3698, retainUnsupportedEligibility: true, isClient110: true);
        Check.Equal(LocalQuestKind.MeetNpc, parsed3698.Kind);
        Check.Equal(2, parsed3698.Subtype);

        const string q13748 = """
[grade]
`[epic]`
[difficulty]
`G`
[npc index]
100001445
[complete npc index]
100001445
[job]
`[all]`
[grow type]
-1
[level]
110 10000
[type]
`[reach the range]`
[sub type]
1
[int data]
139 0 0 -240 2000 640
[/int data]
[reward type]
`[item]`
[reward int data]
0 0
[/reward int data]
""";
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(13748, q13748, retainUnsupportedEligibility: true, isClient110: false));
        var parsed13748 = LocalQuestCatalog.Parse(13748, q13748, retainUnsupportedEligibility: true, isClient110: true);
        Check.Equal(LocalQuestKind.ReachRange, parsed13748.Kind);
        var baseStats = new LocalCharacterStats(ImmutableDictionary<string, long>.Empty.Add("hp_max", 10000).Add("mp_max", 10000));
        var charAt139 = new LocalCharacter(1, 0, "Hero", 0, 110, 1, 1, baseStats, 139, 0, 100, 100, 5, 0, new string('C', 64))
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
        };
        Check.True(LocalQuestTownRange.InRange(charAt139, parsed13748), "Negative Y-origin reach rectangle must match player at (100,100)");

        const string q21283 = """
[grade]
`[epic]`
[difficulty]
`G`
[npc index]
100002028
[complete npc index]
100001881
[job]
`[all]`
[grow type]
-1
[level]
110 10000
[type]
`[reach the range]`
[sub type]
1
[int data]
182 0 0 0 1600 500
[/int data]
[reward type]
`[item]`
[reward int data]
0 0
[/reward int data]
[reward type]
`[item]`
[reward int data]
0 0
[/reward int data]
""";
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(21283, q21283, retainUnsupportedEligibility: true, isClient110: false));
        var parsed21283 = LocalQuestCatalog.Parse(21283, q21283, retainUnsupportedEligibility: true, isClient110: true);
        Check.Equal(LocalQuestKind.ReachRange, parsed21283.Kind);
        _ = LocalQuestCatalog.GoldPolicy(q21283, isClient110: true);

        const string q3292 = """
[grade]
`[epic]`
[difficulty]
`8`
[npc index]
42
[complete npc index]
-1
[dungeon info]
46 -1
[/dungeon info]
[job]
`[all]`
[grow type]
-1
[level]
51 10000
[monster reward item]
109015047 46 -1 10165048 1 100 1
[/monster reward item]
[type]
`[seeking]`
[sub type]
-1
[int data]
10165048 1
[/int data]
[reward type]
`[item]`
[reward int data]
0 0
[/reward int data]
""";
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(3292, q3292, retainUnsupportedEligibility: true, isClient110: false));
        var parsed3292 = LocalQuestCatalog.Parse(3292, q3292, retainUnsupportedEligibility: true, isClient110: true);
        Check.Equal(1, parsed3292.DropRules.Length);

        const string q12884 = """
[grade]
`[epic]`
[difficulty]
`G`
[npc index]
100000664
[complete npc index]
100000664
[job]
`[all]`
[grow type]
-1
[level]
100 10000
[type]
`[question]`
[sub type]
-1
[int data]
100000664
[/int data]
[reward type]
`[item]`
[reward int data]
0 0
[/reward int data]
[question info]
`告诉我，你的正义是什么？` `告诉我，你的正义是什么？` `在米歇尔造成灾难前阻止他。` `帮助米歇尔净化混沌。`
[/question info]
[go guide]
80 0 100000664 -1 `[bottom]`
""";
        Check.Throws<InvalidDataException>(() => LocalQuestCatalog.Parse(12884, q12884, retainUnsupportedEligibility: true, isClient110: false));
        var parsed12884 = LocalQuestCatalog.Parse(12884, q12884, retainUnsupportedEligibility: true, isClient110: true) with
        {
            NpcRangeTarget = new LocalQuestNpcRangeTarget(100000664, 80, 0, 1074, 157, new string('A', 64)) { Client110Dynamic = true }
        };
        Check.Equal((byte)2, parsed12884.QuestionChoices);
        Check.True(LocalQuestQuestions.Supported(parsed12884));
        return Task.CompletedTask;
    }

    private static Task CrossVersionActiveQuestRebind()
    {
        string newHash = new string('B', 64);
        string old100Hash = new string('1', 64);
        var q3145 = new LocalQuestDefinition(
            3145, LocalQuestKind.ClearMap, -1, [76126], newHash,
            1, 255, -1, -1, -1, "epic", 0, [], [], [], [], [], [], [], [], null)
        {
            DestinationDungeons = [3]
        };

        var baseStats = new LocalCharacterStats(ImmutableDictionary<string, long>.Empty.Add("hp_max", 10000).Add("mp_max", 10000));
        var characterWithOldHash = new LocalCharacter(1, 0, "Hero", 0, 9, 1, 1, baseStats, 38, 2, 184, 269, 5, 0, new string('D', 64))
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Quests = LocalQuestState.Empty with
                {
                    Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(3145, new LocalActiveQuest(old100Hash, [1u], []))
                }
            }
        };

        // 100-cap strict catalog refuses old hash and does NOT rebind.
        var strict100 = new StubQuestCatalog(false, q3145);
        Check.True(!LocalQuestsRules.NeedsCrossVersionRebind(characterWithOldHash, strict100));
        Check.True(!LocalQuestsRules.IsCurrentDungeonCandidate(characterWithOldHash, q3145, strict100));
        Check.True(ReferenceEquals(characterWithOldHash, LocalQuestsRules.RebindCrossVersionActive(characterWithOldHash, strict100)));

        // 110CN catalog detects stale 100-cap hash and smoothly rebinds it to the 110CN definition.
        var bridge110 = new StubQuestCatalog(true, q3145);
        Check.True(LocalQuestsRules.NeedsCrossVersionRebind(characterWithOldHash, bridge110));
        var rebound = LocalQuestsRules.RebindCrossVersionActive(characterWithOldHash, bridge110);
        Check.Equal(newHash, rebound.Gameplay.Quests.Active[3145].ObjectiveHash);
        Check.True(LocalQuestsRules.IsCurrentDungeonCandidate(rebound, q3145, bridge110),
            "Rebound active quest 3145 must qualify immediately for dungeon story maze selection");

        // Re-accepting C31 on a stale active quest also rebinds cleanly in 110CN.
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 1, 1, []);
        var accepted = LocalQuestsRules.Accept(characterWithOldHash, assets, q3145, bridge110);
        Check.Equal(newHash, accepted.Gameplay.Quests.Active[3145].ObjectiveHash);
        return Task.CompletedTask;
    }

    private static Task StoryExperiencePairedRatesAndCinematicAic()
    {
        const string pairedStory = """
[story mode]
[difficulty size]
3
[increase exp rate]
100 0 70 0 60 0
[quest list]
3283 3285
[/quest list]
[/story mode]
""";
        Check.Throws<InvalidDataException>(() => LocalDungeonCatalog.ParseStoryExperience(pairedStory, [3283], isClient110: false));
        var exp = LocalDungeonCatalog.ParseStoryExperience(pairedStory, [3283], isClient110: true);
        Check.True(exp is not null && exp.BonusPercents.SequenceEqual([100U, 70U, 60U]));

        const string dungeonWithCinematicAic = """
[basis level]
40
[minimum required level]
40
[maze info]
[quest connection]
0 3243 -1
[size]
1 1
[greed]
`AA`
[map specification]
`boss` 0 0 91421
[/map specification]
[start map]
0 0
[/start map]
[boss map]
0 0
[/boss map]
""";
        const string aicMap = """
[monster]
107000903 1 0 500 200 0 1 1 `[fixed]` `[boss]`
[/monster]
[ai character]
6517 -98 314 0 `[character]` `[cinematic]` `[normal]` 0 0
[/ai character]
""";
        Check.Throws<InvalidDataException>(() => LocalDungeonCatalog.ParseDefinition(
            35, dungeonWithCinematicAic, _ => aicMap, _ => true, mazeIndex: 0, mainline: true, knownAic: _ => true, isClient110: false));

        var def = LocalDungeonCatalog.ParseDefinition(
            35, dungeonWithCinematicAic, _ => aicMap, _ => true, mazeIndex: 0, mainline: true, knownAic: _ => true, isClient110: true)!;
        Check.Equal(1, def.Start.Companions.Length);
        Check.Equal(6517U, def.Start.Companions[0].Code);
        return Task.CompletedTask;
    }

    private static Task DisplayHuntDummyAndMixedCinematicBlocking()
    {
        const string mirkwood3145 = """
[basis level]
3
[minimum required level]
1
[maze info]
[quest connection]
0 3145 -1
[size]
2 1
[greed]
`BBEE`
[map specification]
`map` 0 0 76121
`boss` 1 0 76126
[/map specification]
[start map]
0 0
[/start map]
[boss map]
1 0
[/boss map]
""";
        // Pure cinematic room (only [cinematic] spawns): keeps blocking semantics intact.
        const string pureCinematicRoom = """
[monster team]
100
[monster]
109014969 1 0 381 227 0 1 1 `[fixed]` `[cinematic]` `[normal]`
[/monster]
""";
        // Mixed boss room on low dungeon ID (id=3): real boss + team=100 cinematic NPC + displayhuntdummy.
        const string bossRoom76126 = """
[monster team]
100 0 100 100
[monster]
107000903 0 3 1650 817 0 1 1 `[fixed]` `[boss]`
109015589 1 0 -55 630 0 1 1 `[fixed]` `[cinematic]` `[normal]`
75099 1 0 1412 -123 0 1 1 `[fixed]` `[cinematic]` `[displayhuntdummy]` `[boss]`
109015032 1 0 -200 1067 0 1 1 `[fixed]` `[cinematic]` `[normal]`
[/monster]
""";
        string ReadMap(uint id) => id == 76121 ? pureCinematicRoom : bossRoom76126;

        // 100-cap preserves original id<100M blocking for displayhuntdummy.
        var def100 = LocalDungeonCatalog.ParseDefinition(3, mirkwood3145, ReadMap, _ => true, mazeIndex: 0, isClient110: false)!;
        var boss100 = def100.Rooms.Single(r => r.MapId == 76126);
        Check.True(boss100.Monsters[2].BlocksRoom, "100-cap keeps id<100M displayhuntdummy blocking unchanged");

        // 110CN unblocks displayhuntdummy and mixed-room cinematic actors, while keeping real boss & pure-cinematic room blocking.
        var def110 = LocalDungeonCatalog.ParseDefinition(3, mirkwood3145, ReadMap, _ => true, mazeIndex: 0, isClient110: true)!;
        var start110 = def110.Rooms.Single(r => r.MapId == 76121);
        Check.True(start110.Monsters[0].BlocksRoom, "Pure cinematic room must retain blocking behavior");

        var boss110 = def110.Rooms.Single(r => r.MapId == 76126);
        Check.Equal(4, boss110.Monsters.Length);
        Check.True(boss110.Monsters[0].BlocksRoom, "Real boss 107000903 must remain blocking");
        Check.True(!boss110.Monsters[1].BlocksRoom, "Seria 109015589 must be non-blocking");
        Check.True(!boss110.Monsters[2].BlocksRoom, "DisplayHuntDummy 75099 on id=3 must be non-blocking in 110CN");
        Check.True(!boss110.Monsters[3].BlocksRoom, "Mixed-room offscreen cinematic actor must be non-blocking in 110CN");
        return Task.CompletedTask;
    }

    private static async Task QuestExpPercentageFormulaAndLevelSpan()
    {
        const string questParameter = """
[difficulty]
`G` 30 `A` 400 `3` 1200 `26` 3591
[/difficulty]
[basic level penalty]
100
[green level penalty]
7 11 80
[grey level penalty]
12 90 30
[epic green level penalty]
7 11 100
[epic grey level penalty]
12 200 100
[exp reward table]
100 -1 1000 -1 2000 -1 29924 -1
""";
        var table100 = LocalQuestExperienceTable.Parse(questParameter, isClient110: false);
        var table110 = LocalQuestExperienceTable.Parse(questParameter, isClient110: true);
        var epicMainline = new LocalQuestExperiencePolicy(3, "3", Epic: true, IgnoreLevel: false, NoExperience: false);
        var talkQuest = new LocalQuestExperiencePolicy(3, "G", Epic: true, IgnoreLevel: false, NoExperience: false);

        // 100-cap retains (1000 + rate) / 1000 unchanged.
        Check.Equal(65832u, table100.Calculate(epicMainline, 3));
        Check.Equal(30821u, table100.Calculate(talkQuest, 3));

        // 110CN applies verified percentage multiplier base * rate / 100.
        Check.Equal(359088u, table110.Calculate(epicMainline, 3));
        Check.Equal(8977u, table110.Calculate(talkQuest, 3));

        // PercentExperienceAward must use current level span (threshold[lv] - threshold[lv-1]), not cumulative EXP.
        var percentQuest = LocalQuestCatalog.Parse(9901, LocalGameplayRulesTests.MeetNpc) with
        {
            Client110Verified = true, Grade = "epic", MinimumLevel = 2, MaximumLevel = 110,
            PercentExperienceAward = 50
        };
        var catalog = new ZeroExpQuestCatalog(percentQuest);
        await using var fixture = await QuestCinematicTests.Fixture.Create("client110-percent-exp-span", catalog: catalog);
        var progression = new SpanProgressionCatalog(); // Lv1->2: 1000, Lv2->3: 3000 (span=2000)
        await fixture.Save(fixture.Account.Selected! with
        {
            Level = 2,
            Gameplay = fixture.Account.Selected!.Gameplay with
            {
                Progression = fixture.Account.Selected!.Gameplay.Progression with { Experience = 1000 }
            }
        });
        var executor = new LocalQuestsExecutor(fixture.AssetsStore, catalog, progression, _ => null, new FoundationExecutor());
        async Task<LocalGameplayOutcome> Run(SessionCommand command)
        {
            var effect = await executor.ExecuteAsync(command, fixture.Context(), default);
            using var prepared = effect.Prepared;
            var publication = prepared?.Success ?? effect;
            Check.True(prepared?.Commit() is null);
            var outcome = (LocalGameplayOutcome)publication.Outcome!;
            if (outcome.Apply)
            {
                fixture.Account = outcome.Account;
                fixture.Assets = outcome.Assets!;
                fixture.Replay = outcome.QuestReplay ?? fixture.Replay;
            }
            return outcome;
        }
        var accept = await Run(new LocalQuestAcceptCommand(9901));
        Check.Equal(LocalGameplayStatus.Accepted, accept.Result);
        var trigger = await Run(new LocalQuestTriggerCommand(9901, 0, 0));
        Check.Equal(LocalGameplayStatus.Progressed, trigger.Result);
        var complete = await Run(new LocalQuestCompleteCommand(9901));
        Check.Equal(LocalGameplayStatus.Completed, complete.Result);
        // 50% of Lv2->3 span (3000 - 1000 = 2000) == 1000 (NOT 50% of cumulative 3000 == 1500).
        Check.Equal(1000u, complete.ExperienceAward);
    }

    private sealed class ZeroExpQuestCatalog(LocalQuestDefinition quest) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => id == quest.Id ? quest : null;
        public ImmutableArray<LocalQuestDefinition> All => [quest];
        public uint ExperienceReward(LocalQuestDefinition q, byte level) => 0;
    }

    private sealed class SpanProgressionCatalog : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => 110;
        public long ThresholdForNext(byte level) => level switch { 1 => 1000, 2 => 3000, _ => 10000L * level };
        public ushort SkillPointsAtLevel(byte level) => 20;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }

    private static Task ServerParameterExpOverridesAndStoryMonsterRates()
    {
        const string serverParam = """
[clear exp bonusrate]
1
[monster exp bonusrate]
1
[dungeon difficulty exp bonusrate]
1.3 2 2.5 3 4
[clear rank exp bonusrate]
0.05 0.1 0.12 0.15 0.2
[experience increasing point]
24 2 5107 3.6 5107 47 100002711 48
[/experience increasing point]
""";
        var overrides = LocalDungeonExperienceCatalog.ParseDungeonExperienceOverrides(serverParam);
        Check.Equal(2m, overrides[24]);
        Check.Equal(47m, overrides[5107]); // later entry overrides earlier
        Check.Equal(48m, overrides[100002711]);

        const string storyDgn = """
[story mode]
[difficulty size]
2
[increase exp rate]
100 0 70 0
[monster exp rate]
[NAMED]
300 0 300 0
[/monster exp rate]
[monster exp rate]
[BOSS]
400 0 400 0
[/monster exp rate]
[quest list]
3204
[/quest list]
[/story mode]
""";
        var story110 = LocalDungeonCatalog.ParseStoryExperience(storyDgn, ImmutableHashSet.Create((ushort)3204), isClient110: true)!;
        Check.True(story110.BonusPercents.SequenceEqual([100u, 70u]));
        Check.True(story110.NamedPercents.SequenceEqual([300u, 300u]));
        Check.True(story110.BossPercents.SequenceEqual([400u, 400u]));

        // 100-cap parser must not populate NamedPercents/BossPercents.
        const string story100Dgn = """
[story mode]
[difficulty size]
1
[increase exp rate]
100
[monster exp rate]
[NAMED]
300 0
[/monster exp rate]
[quest list]
3204
[/quest list]
[/story mode]
""";
        var story100 = LocalDungeonCatalog.ParseStoryExperience(story100Dgn, ImmutableHashSet.Create((ushort)3204), isClient110: false)!;
        Check.True(story100.NamedPercents.IsDefault && story100.BossPercents.IsDefault);
        return Task.CompletedTask;
    }

    private static Task SelfTargetingWorldMapSelectorUnlocksQ3201()
    {
        const string q3201Text = """
[grade]
`[epic]`
[difficulty]
`3`
[npc index]
308
[complete npc index]
358
[dungeon info]
100003313 -1
[/dungeon info]
[job]
`[all]`
[grow type]
-1
[level]
25 10000
[type]
`[clear map]`
[sub type]
-1
[int data]
95085
[/int data]
[reward type]
`[item]`
[reward int data]
0 0
[/reward int data]
""";
        var q100 = LocalQuestCatalog.Parse(3201, q3201Text, retainUnsupportedEligibility: true, isClient110: false);
        var q110 = LocalQuestCatalog.Parse(3201, q3201Text, retainUnsupportedEligibility: true, isClient110: true);
        const string world4 = """
[dungeon]
100003313 3201
[/dungeon]
""";
        const string dgn3313 = """
[basis level]
24
[minimum required level]
24
[designate dungeon difficulty]
0
[maze info]
[quest connection]
0 3201 -1
[size]
2 1
[greed]
`BBEE`
[map specification]
`map` 0 0 95079
`boss` 1 0 95085
[/map specification]
[start map]
0 0
[/start map]
[boss map]
1 0
[/boss map]
""";
        const string mapRoom = """
[monster]
1001 0 0 100 100 0 24 0 `[fixed]` `[normal]`
[/monster]
""";
        const string bossRoom = """
[monster]
1002 0 3 200 100 0 24 0 `[fixed]` `[boss]`
[/monster]
""";
        var worlds = new Dictionary<int, string> { [4] = world4 };
        var catalog110 = LocalMainlineDungeonCatalog.Parse(worlds, [100003313u], new HashSet<ushort> { 3201 },
            new StubQuestCatalog(true, q110), _ => dgn3313, id => id == 95079 ? mapRoom : bossRoom, _ => true, isClient110: true);
        var catalog100 = LocalMainlineDungeonCatalog.Parse(worlds, [100003313u], new HashSet<ushort> { 3201 },
            new StubQuestCatalog(false, q100), _ => dgn3313, id => id == 95079 ? mapRoom : bossRoom, _ => true, isClient110: false);

        var baseStats = new LocalCharacterStats(ImmutableDictionary<string, long>.Empty.Add("hp_max", 10000).Add("mp_max", 10000));
        var baseChar = new LocalCharacter(1, 0, "Tester", 0, 25, 1, 1, baseStats, 38, 2, 184, 269, 5, 0, new string('D', 64))
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
        };
        // Neither accepted nor cleared -> rejected on both.
        Check.True(catalog110.Available(4, baseChar).IsEmpty);

        // Accepted Q3201 (not yet cleared) -> unlocked on 110CN, still blocked on 100-cap.
        var active110 = baseChar with
        {
            Gameplay = baseChar.Gameplay with
            {
                Quests = baseChar.Gameplay.Quests with
                {
                    Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(3201, new LocalActiveQuest(q110.Hash, [1u], []))
                }
            }
        };
        var active100 = baseChar with
        {
            Gameplay = baseChar.Gameplay with
            {
                Quests = baseChar.Gameplay.Quests with
                {
                    Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(3201, new LocalActiveQuest(q100.Hash, [1u], []))
                }
            }
        };
        Check.True(catalog110.Available(4, active110).Contains(100003313u), "110CN must unlock self-targeting Q3201 dungeon 100003313 while active");
        Check.True(catalog110.Get(4, 100003313u, active110, 3201, [3201], 0) is not null);
        Check.True(catalog100.Available(4, active100).IsEmpty, "100-cap retains strict cleared-quest check for non-[in progress] rows");
        return Task.CompletedTask;
    }

    private static Task RealPvfExpOverridesAndBehemothQ3201()
    {
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(provider, 1);
        quests.Prepare([3201, 3204, 12879]);
        var q3204 = quests.Get(3204)!;
        Check.Equal(359088u, quests.ExperienceReward(q3204, 26));

        var expCatalog = new LocalDungeonExperienceCatalog(provider, 1);
        expCatalog.Prepare();
        var emptyRoom = new LocalDungeonRoom(0, 0, 1, []);
        var dummy100002711 = new LocalDungeonDefinition(100002711u, 100, 0, 0, 0, emptyRoom)
        {
            Difficulty = 0, ExperienceMultiplier = 1m, UsesOrdinaryRewards = true
        };
        var dummyNoOverride = dummy100002711 with { Id = 999999999u };
        uint expWith48 = expCatalog.Reward(dummy100002711, 100, 100, 0);
        uint expBase = expCatalog.Reward(dummyNoOverride, 100, 100, 0);
        Check.True(expBase > 0 && expWith48 >= expBase * 47 && expWith48 <= expBase * 49,
            $"100002711 must apply 48x serverparameter override (got {expWith48} vs base {expBase})");

        // Verify story [monster exp rate] applies 4x on BOSS in Dungeon 24.
        var storyWithBoss = new LocalDungeonDefinition(24u, 25, 0, 0, 0, emptyRoom)
        {
            Difficulty = 0, ExperienceMultiplier = 1m, UsesOrdinaryRewards = true,
            StoryExperience = new LocalDungeonStoryExperience([100u]) { NamedPercents = [300u], BossPercents = [400u] }
        };
        var storyPlain = storyWithBoss with { StoryExperience = new LocalDungeonStoryExperience([100u]) };
        uint bossBoosted = expCatalog.Reward(storyWithBoss, 25, 25, 3);
        uint bossPlain = expCatalog.Reward(storyPlain, 25, 25, 3);
        Check.True(bossPlain > 0 && bossBoosted >= bossPlain * 4 && bossBoosted <= bossPlain * 4 + 20,
            $"Story BOSS [monster exp rate] 400 must scale ~4x (got {bossBoosted} vs {bossPlain})");
        return Task.CompletedTask;
    }

    private static Task NonBlockingCinematicLayerAdvancesClearMapQuest()
    {
        string qHash = new('D', 64);
        var quest = new LocalQuestDefinition(21057, LocalQuestKind.ClearMap, -1, [100008502], qHash, 110, 255,
            -1, -1, -1, "epic", 0, [], [], [], [], [], [], [], [], null, null)
        {
            DestinationDungeons = [100003271],
            Client110Verified = true
        };
        var catalog = new StubQuestCatalog(true, quest);
        var active = LocalQuestState.Empty with
        {
            Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(21057, new(qHash, [1], ImmutableHashSet<string>.Empty))
        };
        var character = new LocalCharacter(7, 0, "缪斯", 16, 110, 0, 1,
            new(ImmutableDictionary<string, long>.Empty), 38, 0, 100, 100, 0, 0, qHash, 0)
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Quests = active }
        };
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 7, 0, []);

        // 1) 非阻塞过场演员层（如 100003271 第3界-天界 100008298 -> 100008502）：基座清房即推进 layer.MapId
        var nonBlockingLayer = new LocalDungeonRoom(5, 0, 100008502,
            [new(109015390, 110, 3) { Dummy = true, BlocksRoom = false }, new(109015464, 110, 0) { BlocksRoom = false }], 0);
        var baseRoom = new LocalDungeonRoom(5, 0, 100008298,
            [new(109015440, 110, 0) { BlocksRoom = true }], 0)
        { CinematicLayer = nonBlockingLayer };
        var dgn = new LocalDungeonDefinition(100003271u, 110, 0, 5, 0, baseRoom)
        {
            Rooms = [baseRoom],
            QuestConnections = [21057],
            Client110RelaxedStory = true
        };
        var run = LocalDungeonState.Empty with { RunId = Guid.NewGuid(), Definition = dgn, Room = baseRoom };
        var advanced = LocalDungeonCombatRules.AdvanceRoom(character, assets, run, baseRoom, catalog);
        Check.Equal(0u, advanced.Gameplay.Quests.Active[21057].Remaining[0]);

        // 2) 含真实阻塞战斗怪的层：基座清房不得提前推进层地图清图任务
        var combatLayer = new LocalDungeonRoom(5, 0, 100008502,
            [new(109015999, 110, 3) { Dummy = false, BlocksRoom = true }], 0);
        var baseWithCombatLayer = baseRoom with { CinematicLayer = combatLayer };
        var combatDgn = dgn with { Start = baseWithCombatLayer, Rooms = [baseWithCombatLayer] };
        var combatRun = LocalDungeonState.Empty with { RunId = Guid.NewGuid(), Definition = combatDgn, Room = baseWithCombatLayer };
        var gated = LocalDungeonCombatRules.AdvanceRoom(character, assets, combatRun, baseWithCombatLayer, catalog);
        Check.Equal(1u, gated.Gameplay.Quests.Active[21057].Remaining[0]);
        return Task.CompletedTask;
    }

    private static Task SeonCombatLayerBlocksPrematureBaseSettlement()
    {
        // 复现 100003344 (白云灯塔, Quest 21173): 底座 100009020 含过场 dummy Boss 75099(T3,B0,D1),
        // 真 Boss 109016091(T3,B1,D0) 位于 layered 层 100009021。
        var combatLayer = new LocalDungeonRoom(3, 0, 100009021,
            [
                new(109016062, 110, 0) { BlocksRoom = false },
                new(109016091, 110, 3) { Dummy = false, BlocksRoom = true }
            ], 0);
        var baseRoom = new LocalDungeonRoom(3, 0, 100009020,
            [
                new(109015781, 110, 0) { BlocksRoom = true },
                new(75099, 110, 3) { Dummy = true, BlocksRoom = false }
            ], 0)
        { CinematicLayer = combatLayer };
        var dgn = new LocalDungeonDefinition(100003344u, 110, 0, 3, 0, baseRoom)
        {
            Rooms = [baseRoom],
            QuestConnections = [21173],
            Client110RelaxedStory = true
        };
        var runBase = LocalDungeonState.Empty with
        {
            RunId = Guid.NewGuid(),
            Definition = dgn,
            Room = baseRoom,
            ActorFirst = 402,
            InitializedRooms = [(3, 0)],
            InCinematicLayer = false
        };
        ushort baseFirst = LocalDungeonNavigation.ActorBase(runBase);
        var deadBase = ImmutableHashSet.Create(baseFirst, checked((ushort)(baseFirst + 1)));
        // 底座清怪 + 75099 过场 dummy 死亡不得提前结算
        Check.True(!LocalDungeonCombatRules.DungeonClearEvidence(runBase with { DeadActors = deadBase }, baseRoom, cinematic: false));

        // 切入 layered 层击杀真 Boss 109016091 必须正常通关
        var runLayer = runBase with
        {
            DeadActors = deadBase,
            InCinematicLayer = true,
            InitializedLayers = [(3, 0)],
            ClearedRooms = [(3, 0)]
        };
        ushort layerFirst = LocalDungeonNavigation.ActorBase(runLayer with { Room = combatLayer });
        var bossActor = checked((ushort)(layerFirst + 1));
        Check.True(LocalDungeonCombatRules.DungeonClearEvidence(runLayer with { DeadActors = runLayer.DeadActors.Add(bossActor) }, combatLayer, cinematic: false));
        return Task.CompletedTask;
    }

    private static Task QuestSkipButtonC1726AndReturnOp9()
    {
        byte[] raw = Convert.FromHexString("3B000000B3520000C252000000000000");
        byte[] trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, Client110QuestPackets.QuestSkipByButtonOpcode, raw);
        Check.Equal(12, trimmed.Length);
        var req = Client110QuestPackets.ReadQuestSkipByButton(trimmed);
        Check.Equal(59u, req.GroupId);
        Check.Equal(21171u, req.StartQuestId);
        Check.Equal(21186u, req.EndQuestId);
        Check.True(Client110QuestPackets.QuestSkipByButtonAck(true).SequenceEqual(new byte[] { 1 }));
        Check.True(Client110QuestPackets.QuestSkipByButtonAck(false).SequenceEqual(new byte[] { 0, 0x55, 0x01 }));

        string h = new('E', 64);
        var defs = ImmutableArray.Create(
            new LocalPastQuestDefinition(21171, 110, -1, -1, -1, true, 0, [], [], [], [], [], [], h),
            new LocalPastQuestDefinition(21173, 110, -1, -1, -1, true, 0, [], [[21171]], [], [], [], [], h),
            new LocalPastQuestDefinition(21186, 110, -1, -1, -1, true, 0, [], [[21173]], [], [], [], [], h));
        var active = LocalQuestState.Empty with
        {
            Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(21173, new(h, [1], ImmutableHashSet<string>.Empty))
        };
        var ch = new LocalCharacter(7, 0, "缪斯", 16, 110, 0, 1,
            new(ImmutableDictionary<string, long>.Empty), 38, 0, 100, 100, 0, 0, h, 0)
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Quests = active }
        };
        var skipped = LocalPastQuestsRules.SkipEpicChapter(ch, defs, 21171, 21186, default);
        Check.True(skipped.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21171) == 1);
        Check.True(skipped.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21173) == 1);
        Check.True(skipped.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21186) == 1);
        Check.True(!skipped.Gameplay.Quests.Active.ContainsKey(21173));

        Check.Equal(9, (int)Client110ReturnOperation.ReportTutorial);
        return Task.CompletedTask;
    }

    private static (LocalCharacter Hero, LocalPastQuestDefinition Question, LocalPastQuestDefinition End) ChapterWithQuestion()
    {
        string hash = new('A', 64);
        var hero = new LocalCharacter(7, 0, "Chapter", 0, 110, 0, 1, new(ImmutableDictionary<string, long>.Empty),
            38, 0, 100, 100, 0, 0, hash) { Gameplay = LocalGameplayProfile.Empty with { Initialized = true } };
        var question = new LocalPastQuestDefinition(21171, 109, -1, -1, -1, true, 0, [], [], [], [], [], [], hash)
            { QuestionChoices = 2 };
        var end = new LocalPastQuestDefinition(21186, 110, -1, -1, -1, true, 0, [], [[21171]], [(21171, 1)], [], [], [], hash);
        return (hero, question, end);
    }

    private static Task ChapterNestedRoute()
    {
        var (hero, question, end) = ChapterWithQuestion();
        var firstAnswer = end with { Id = 3870, Required = [], Answers = [(question.Id, 0)] };
        var secondAnswer = end with { Id = 3871, Required = [] };
        var unused = end with { Id = 3923, Required = [], Answers = [] };
        var blocked = unused with { Id = 3926, Required = [[3870]] };
        var wrong = unused with { Id = 4866, Required = [[3923, 3926]] };
        var right = unused with { Id = 4867, Required = [[3871]] };
        var fork = unused with { Id = 4869, Required = [[4866], [4867]] };
        var last = unused with { Id = 12165, Required = [[4869, 3871]] };
        ImmutableArray<LocalPastQuestDefinition> catalog =
            [question, firstAnswer, secondAnswer, unused, blocked, wrong, right, fork, last];
        var flags = LocalPastQuestsRules.SkipEpicChapter(hero, catalog, 0, last.Id, default).Gameplay.Quests.Cleared;
        Check.True(flags[question.Id] == 2 && flags.ContainsKey(secondAnswer.Id) && flags.ContainsKey(right.Id));
        Check.True(flags.ContainsKey(fork.Id) && flags.ContainsKey(last.Id));
        Check.True(!flags.ContainsKey(unused.Id) && !flags.ContainsKey(firstAnswer.Id));
        Check.True(!flags.ContainsKey(blocked.Id) && !flags.ContainsKey(wrong.Id));
        return Task.CompletedTask;
    }

    private static Task ChapterNorthmyre()
    {
        var (hero, _, end) = ChapterWithQuestion();
        var archer = hero with { Job = 16 };
        var previous = end with { Id = 3355, Required = [], Answers = [] };
        var ordinary = previous with { Id = 3357, Job = 11, Required = [[3355]] };
        var join = previous with { Id = 21095, Required = [[3357], [21096]] };
        ImmutableArray<LocalPastQuestDefinition> catalog = [previous, ordinary, join];
        var flags = LocalPastQuestsRules.SkipEpicChapter(archer, catalog, 0, join.Id, default).Gameplay.Quests.Cleared;
        Check.True(flags.ContainsKey(previous.Id) && flags.ContainsKey(join.Id));
        Check.True(!flags.ContainsKey(ordinary.Id) && !flags.ContainsKey(21096));
        var other = LocalPastQuestsRules.AdvanceToChapter(hero with { Job = 11 }, catalog, join.Id, default);
        Check.True(other.Gameplay.Quests.Cleared.ContainsKey(ordinary.Id));
        var unrelated = join with { Id = 21094 };
        Check.Throws<InvalidDataException>(() => LocalPastQuestsRules.SkipEpicChapter(archer, [previous, ordinary, unrelated], 0, unrelated.Id, default));
        return Task.CompletedTask;
    }

    private static Task ChapterAnswerRoute(bool active)
    {
        var (hero, question, end) = ChapterWithQuestion();
        var state = hero.Gameplay.Quests;
        state = active
            ? state with { Active = state.Active.Add(question.Id, new(question.Hash, [1], ImmutableHashSet<string>.Empty, Answer: 1)) }
            : state with { Cleared = state.Cleared.Add(question.Id, 2) };
        hero = hero with { Gameplay = hero.Gameplay with { Quests = state } };
        var first = end with { Id = 3870, Required = [], Answers = [(question.Id, 0)] };
        var second = end with { Id = 3871, Required = [] };
        var merge = end with { Id = 3875, Required = [[3870], [3871]], Answers = [] };
        ImmutableArray<LocalPastQuestDefinition> catalog = [question, first, second, merge];
        var result = LocalPastQuestsRules.SkipEpicChapter(hero, catalog, 0, merge.Id, default);
        var flags = result.Gameplay.Quests.Cleared;
        Check.True(!flags.ContainsKey(first.Id) && flags[second.Id] == 1 && flags[merge.Id] == 1);
        Check.True(flags[question.Id] == 2 && result.Gameplay.Quests.Active.IsEmpty);
        var repeated = LocalPastQuestsRules.SkipEpicChapter(result, catalog, 0, merge.Id, default);
        Check.True(!repeated.Gameplay.Quests.Cleared.ContainsKey(first.Id));
        var gm = LocalPastQuestsRules.AdvanceToChapter(hero, catalog, merge.Id, default);
        Check.True(!gm.Gameplay.Quests.Cleared.ContainsKey(first.Id) && gm.Gameplay.Quests.Cleared[second.Id] == 1);
        return Task.CompletedTask;
    }

    private static Task ChapterCharacterRoute()
    {
        var (hero, _, end) = ChapterWithQuestion();
        var root = end with { Id = 3100, Required = [], Answers = [] };
        var wrong = root with { Id = 3101, Job = 6 };
        var conflict = root with { Id = 3102, Collisions = [3100] };
        var valid = root with { Id = 3103, Job = 0 };
        var merge = root with { Id = 3104, Required = [[3101], [3102], [3100, 3103]] };
        var result = LocalPastQuestsRules.SkipEpicChapter(hero, [root, wrong, conflict, valid, merge], root.Id, merge.Id, default);
        var flags = result.Gameplay.Quests.Cleared;
        Check.True(flags.ContainsKey(valid.Id) && flags.ContainsKey(root.Id) && flags.ContainsKey(merge.Id));
        Check.True(!flags.ContainsKey(wrong.Id) && !flags.ContainsKey(conflict.Id));
        return Task.CompletedTask;
    }

    private static Task ChapterImpossibleRoute()
    {
        var (hero, _, end) = ChapterWithQuestion();
        var state = hero.Gameplay.Quests;
        state = state with { Active = state.Active.Add(3200, new(end.Hash, [1], ImmutableHashSet<string>.Empty)) };
        hero = hero with { Gameplay = hero.Gameplay with { Quests = state } };
        var wrong = end with { Id = 3201, Job = 6, Required = [], Answers = [] };
        var conflict = wrong with { Id = 3202, Job = -1, Collisions = [3200] };
        var merge = end with { Required = [[3201], [3202]], Answers = [] };
        Check.Throws<InvalidDataException>(() => LocalPastQuestsRules.SkipEpicChapter(hero, [wrong, conflict, merge], 0, merge.Id, default));
        Check.True(hero.Gameplay.Quests.Cleared.IsEmpty && hero.Gameplay.Quests.Active.ContainsKey(3200));
        return Task.CompletedTask;
    }

    private static Task ChapterExistingRoute()
    {
        var (hero, _, end) = ChapterWithQuestion();
        var first = end with { Id = 3301, Required = [], Answers = [] };
        var second = first with { Id = 3302 };
        var merge = first with { Id = 3303, Required = [[3301], [3302]] };
        var state = hero.Gameplay.Quests;
        hero = hero with { Gameplay = hero.Gameplay with { Quests = state with { Cleared = state.Cleared.Add(3302, 1) } } };
        var result = LocalPastQuestsRules.SkipEpicChapter(hero, [first, second, merge], 0, merge.Id, default);
        var flags = result.Gameplay.Quests.Cleared;
        Check.True(!flags.ContainsKey(first.Id) && flags[second.Id] == 1 && flags[merge.Id] == 1);
        return Task.CompletedTask;
    }

    private static Task ChapterAnswerButton()
    {
        var (hero, question, end) = ChapterWithQuestion();
        var skipped = LocalPastQuestsRules.SkipEpicChapter(hero, [question, end], question.Id, end.Id, default);
        Check.Equal((byte)2, skipped.Gameplay.Quests.Cleared[question.Id]);
        Check.Equal((byte)1, skipped.Gameplay.Quests.Cleared[end.Id]);
        var repeated = LocalPastQuestsRules.SkipEpicChapter(skipped, [question, end], question.Id, end.Id, default);
        Check.Equal((byte)2, repeated.Gameplay.Quests.Cleared[question.Id]);
        return Task.CompletedTask;
    }

    private static Task ChapterAnswerGm()
    {
        var (hero, question, end) = ChapterWithQuestion();
        var advanced = LocalPastQuestsRules.AdvanceToChapter(hero, [question, end], end.Id, default);
        Check.Equal((byte)2, advanced.Gameplay.Quests.Cleared[question.Id]);
        var other = end with { Answers = [(question.Id, 0)] };
        Check.Throws<InvalidDataException>(() => LocalPastQuestsRules.AdvanceToChapter(advanced, [question, other], end.Id, default));
        return Task.CompletedTask;
    }

    private static Task ChapterSavedChoice()
    {
        var (hero, question, end) = ChapterWithQuestion();
        var state = hero.Gameplay.Quests;
        state = state with { Active = state.Active.Add(question.Id, new(question.Hash, [1], ImmutableHashSet<string>.Empty, Answer: 1)) };
        hero = hero with { Gameplay = hero.Gameplay with { Quests = state } };
        var skipped = LocalPastQuestsRules.SkipEpicChapter(hero, [question], 0, question.Id, default);
        Check.Equal((byte)2, skipped.Gameplay.Quests.Cleared[question.Id]);
        Check.True(skipped.Gameplay.Quests.Active.IsEmpty);
        var other = end with { Answers = [(question.Id, 0)] };
        Check.Throws<InvalidDataException>(() => LocalPastQuestsRules.SkipEpicChapter(hero, [question, other], 0, end.Id, default));
        Check.Throws<InvalidDataException>(() => LocalPastQuestsRules.SkipEpicChapter(skipped, [question, other], 0, end.Id, default));
        Check.True(hero.Gameplay.Quests.Cleared.IsEmpty && hero.Gameplay.Quests.Active.ContainsKey(question.Id));
        return Task.CompletedTask;
    }

    private static Task ChapterConflictingAnswers()
    {
        var (hero, question, end) = ChapterWithQuestion();
        var first = end with { Id = 21173, Answers = [(question.Id, 0)] };
        Check.Throws<InvalidDataException>(() => LocalPastQuestsRules.SkipEpicChapter(hero, [question, first, end], first.Id, end.Id, default));
        var unavailable = end with { Answers = [(question.Id, 2)] };
        Check.Throws<InvalidDataException>(() => LocalPastQuestsRules.SkipEpicChapter(hero, [question, unavailable], 0, end.Id, default));
        Check.True(hero.Gameplay.Quests.Cleared.IsEmpty);
        return Task.CompletedTask;
    }

    private sealed class SyntheticPastQuestCatalog(LocalQuestDefinition[] regular) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => regular.FirstOrDefault(q => q.Id == id);
        public ImmutableArray<LocalQuestDefinition> All => [.. regular];
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }

    // Synthetic chain with five pieces required, a stack limit of two, and a previously answered question.
    private sealed class SkipChain
    {
        private const uint Item = 10165054;
        private static readonly string Hash = new('A', 64);
        public readonly LocalItemTemplate Template = new(Item, LocalItemKind.Stackable, 177, 232, ushort.MaxValue, 2, 0, 1, ushort.MaxValue, Hash);
        public readonly LocalAssetsSnapshot Bag = new(Guid.NewGuid(), 1, 7, 1, []);
        public readonly LocalCharacter Before = new(7, 0, "SkipChain", 0, 22, 0, 1, new(ImmutableDictionary<string, long>.Empty), 38, 0, 100, 100, 0, 0, Hash)
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
        };
        public readonly LocalQuestDefinition Reward = new(100, LocalQuestKind.MeetNpc, -1, [5], Hash, 18, 255, -1, -1, -1,
            "epic", 0, [], [], [], [], [], [], [], [new(Item, 5)], null) { Client110Verified = true };
        public readonly LocalQuestDefinition Next = new(101, LocalQuestKind.SeekAndMeetNpc, -1, [(int)Item, 5, 12], Hash, 22, 255, -1, -1, -1,
            "epic", 0, [[100]], [], [], [], [], [], [new(Item, 5)], [], null) { Client110Verified = true };
        public LocalAccountSnapshot Account => new("skipchain", Bag.Owner, 1, LocalEntryPhase.TownReady, [Before], Before);
        public LocalCharacter After => Before with { Gameplay = Before.Gameplay with
            { Quests = Before.Gameplay.Quests with { Cleared = Before.Gameplay.Quests.Cleared.Add(100, 1) } } };
        public LocalItemAsset Stack(ushort slot, uint count) =>
            new(Guid.NewGuid(), Template, count, 0, slot, new(0, 0), [.. new byte[119]], []);
        public ImmutableArray<LocalAssetGrant> Grants(LocalAssetsSnapshot bag, LocalQuestDefinition? next = null, LocalItemTemplate? template = null) =>
            LocalPastQuestsRules.PlanSkippedChainQuestItemGrants(Before, After, bag, new SyntheticPastQuestCatalog([Reward, next ?? Next]),
                id => id == Item ? template ?? Template : null);
    }

    private static Task SkipChainSplit()
    {
        var f = new SkipChain();
        var bag = f.Bag with { Items = [f.Stack(177, 1)] };
        var planned = LocalAssetMutations.PlanChange(f.Account, bag, [], f.Grants(bag), new(), nextCharacter: f.After);
        Check.True(planned.Items.OrderBy(i => i.Slot).Select(i => i.Count).SequenceEqual(new uint[] { 2, 2, 1 }));
        Check.Equal(bag.Items[0].InstanceId, planned.Items.Single(i => i.Slot == 177).InstanceId);
        Check.Equal(5L, LocalQuestsRules.Materials(planned, f.Next).Sum(d => (long)d.Count));
        Check.True(f.Grants(planned).IsEmpty);
        return Task.CompletedTask;
    }

    private static Task SkipChainCapacity()
    {
        var f = new SkipChain();
        var other = f.Template with { TemplateId = 10165043 };
        var bag = f.Bag with { Items = [.. Enumerable.Range(177, 55).Select(slot => f.Stack((ushort)slot, 2) with { Template = other })] };
        var grants = f.Grants(bag);
        Check.Throws<InvalidDataException>(() => LocalAssetMutations.PlanChange(f.Account, bag, [], grants, new(), nextCharacter: f.After));
        Check.True(bag.Items.All(i => i.Template == other) && f.Before.Gameplay.Quests.Cleared.IsEmpty);
        return Task.CompletedTask;
    }

    private static Task SkipChainBranches()
    {
        var f = new SkipChain();
        Check.True(f.Grants(f.Bag, f.Next with { Answers = [(100, 1)] }).IsEmpty);
        Check.True(f.Grants(f.Bag, f.Next with { Collisions = [100] }).IsEmpty);
        Check.True(f.Grants(f.Bag, f.Next with { Grade = "sub", Parent = 100 }).IsEmpty);
        return Task.CompletedTask;
    }

    private static Task SkipChainFuture()
    {
        var f = new SkipChain();
        var held = f.Stack(177, 1);
        var bag = f.Bag with { Items = [held with { Attributes = held.Attributes with { Locked = true } }] };
        var next = f.Next with { Materials = [new(f.Template.TemplateId, 2)] };
        Check.Equal(1u, f.Grants(bag, next with { Answers = [(100, 0)] }).Single().Count);
        Check.Equal(1u, f.Grants(bag, next with { Answers = [(102, 1)] }).Single().Count);
        return Task.CompletedTask;
    }

    private static Task SkipChainExpiry()
    {
        var f = new SkipChain();
        var held = f.Stack(177, 1);
        var expired = held with { Attributes = held.Attributes with { ExpiresAt = 1 } };
        var next = f.Next with { Materials = [new(f.Template.TemplateId, 1)] };
        var bag = f.Bag with { Items = [expired] };
        Check.Equal(LocalFixedExpirationPolicy.DisableAllItemExpirations ? 0 : 1, f.Grants(bag, next).Length);
        var timed = f.Template with { PvfGiftItem = true, RelativeLifetimeSeconds = 60 };
        Check.True(LocalItemRules.ValidTemplate(timed));
        Check.True(f.Grants(f.Bag, next, timed).IsEmpty);
        Check.True(f.Grants(f.Bag, next, f.Template with { PvfGiftItem = true, DailyDeletion = true }).IsEmpty);
        return Task.CompletedTask;
    }

    private static Task PastQuestsSkipMissingChainQuestItems()
    {
        string h = new('F', 64);
        var crystalPolluted = new LocalItemTemplate(10165043, LocalItemKind.Stackable, 177, 232, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, h);
        var crystalPurified = new LocalItemTemplate(10165054, LocalItemKind.Stackable, 177, 232, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, h);
        var ordinaryMaterial = new LocalItemTemplate(10000001, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, h);
        LocalItemTemplate? Lookup(uint id) => id switch
        {
            10165043 => crystalPolluted,
            10165054 => crystalPurified,
            10000001 => ordinaryMaterial,
            _ => null
        };

        // 模拟：合作(3176, Lv18)给 10165043 + 普通材料 10000001 -> 水晶净化(3180, Lv19)消耗 10165043 给 10165054 -> 莎兰的建议(21029, Lv22)消耗 10165054 + 普通材料 10000001
        var qCoop = new LocalQuestDefinition(3176, LocalQuestKind.ClearMap, -1, [57943], h, 18, 255, -1, -1, -1, "epic", 0, [], [], [], [], [], [],
            [], [new(10165043, 1), new(10000001, 2)], null);
        var qPurify = new LocalQuestDefinition(3180, LocalQuestKind.SeekAndMeetNpc, -1, [10165043, 1, 5], h, 19, 255, -1, -1, -1, "epic", 0, [[3176]], [], [], [], [], [],
            [new(10165043, 1)], [new(10165054, 1)], null);
        var qSharan = new LocalQuestDefinition(21029, LocalQuestKind.SeekAndMeetNpc, -1, [10165054, 1, 12], h, 22, 255, -1, -1, -1, "epic", 0, [[3180]], [], [], [], [], [],
            [new(10165054, 1), new(10000001, 2)], [], null);
        var catalog = new SyntheticPastQuestCatalog([qCoop, qPurify, qSharan]);
        var pastDefs = ImmutableArray.Create(
            new LocalPastQuestDefinition(3176, 18, -1, -1, -1, true, 0, [], [], [], [], [], [], h),
            new LocalPastQuestDefinition(3180, 19, -1, -1, -1, true, 0, [], [[3176]], [], [], [], [], h),
            new LocalPastQuestDefinition(21029, 22, -1, -1, -1, true, 0, [], [[3180]], [], [], [], [], h));

        var owner = Guid.NewGuid();
        var ch22 = new LocalCharacter(1, 0, "TestLv22", 0, 22, 0, 0, new(ImmutableDictionary<string, long>.Empty), 38, 0, 100, 100, 0, 0, h, 0)
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
        };
        var emptyAssets = new LocalAssetsSnapshot(owner, 1, 1, 1, []);

        // 1. 22级跳过：3176 和 3180 被跳过，21029 未跳过 -> 仅补发 1 个 10165054（不补发 10165043，也不补发非任务栏材料 10000001）
        var after22 = LocalPastQuestsRules.Complete(ch22, pastDefs, default);
        Check.Equal((byte)1, after22.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3176));
        Check.Equal((byte)1, after22.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3180));
        Check.Equal((byte)0, after22.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21029));
        var grants22 = LocalPastQuestsRules.PlanSkippedChainQuestItemGrants(ch22, after22, emptyAssets, catalog, Lookup);
        Check.Equal(1, grants22.Length);
        Check.Equal(10165054u, grants22[0].Template.TemplateId);
        Check.Equal(1u, grants22[0].Count);

        // 2. 背包已持有 1 个 10165054 时跳过 -> 不重复补发
        var heldItem = new LocalItemAsset(Guid.NewGuid(), crystalPurified, 1, 0, 177, new(0, 0), [], []);
        var assetsWithPurified = emptyAssets with { Items = [heldItem] };
        var grantsAlreadyHeld = LocalPastQuestsRules.PlanSkippedChainQuestItemGrants(ch22, after22, assetsWithPurified, catalog, Lookup);
        Check.True(grantsAlreadyHeld.IsEmpty);

        // 3. 23级跳过：21029 也被一并跳过 -> 净产出为 0，不补发任何道具
        var ch23 = ch22 with { Level = 23 };
        var after23 = LocalPastQuestsRules.Complete(ch23, pastDefs, default);
        Check.Equal((byte)1, after23.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)21029));
        var grants23 = LocalPastQuestsRules.PlanSkippedChainQuestItemGrants(ch23, after23, emptyAssets, catalog, Lookup);
        Check.True(grants23.IsEmpty);

        return Task.CompletedTask;
    }
}
