using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110QuestDropFlowTests
{
    private const ushort QuestId = 12485;
    private const uint ItemId = 10335387;
    private const string DefaultPvf = @"C:\Games\110CN\110CN\Script.pvf";
    private const string DefaultProfile = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        if (File.Exists(PvfPath) && File.Exists(ProfilePath))
        {
            yield return ("110CN actual Storm's Wrath quest drop from every weekly and normal boss, commit, replay and turn-in", StormWrathQuestDrop);
            yield return ("110CN actual standalone passive side quests progress in the frozen room and can be claimed", () => PassiveQuestFlow(false));
            yield return ("110CN Lost Land mermaid quest 13602 can be turned in after an object-drop death receipt", LostLandMermaidObjectDropTurnIn);
            yield return ("110CN actual daily quest 2942 tracks three distinct object deaths and its separate boss", () => PassiveQuestFlow(true));
        }
    }

    private static string PvfPath => Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? DefaultPvf;
    private static string ProfilePath => Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") ?? DefaultProfile;

    private static async Task StormWrathQuestDrop()
    {
        using var pvf = new PvfResourceProvider(PvfPath, ProfilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(pvf);
        quests.Prepare([QuestId, 12608]);
        var items = new LocalPvfItemTemplates(pvf);
        var dungeons = new LocalDungeonCatalog(pvf, quests);
        var quest = quests.Get(QuestId)!;
        (uint Dungeon, uint Boss)[] routes =
        [
            (100003220, 109015130), (100003221, 109015165), (100003294, 109015665),
            (100003295, 109015165), (100003296, 109015130), (100003297, 109015665)
        ];
        Check.Equal(6, quest.DropRules.Length);
        Check.True(quest.DropRules.All(row => row is {EnemyKind: 1, Difficulty: -1, Template: ItemId, Count: 1, Rate: 100, MaximumHeld: 1}));
        Check.True(items.Get(ItemId) is {Kind: LocalItemKind.Stackable, FirstBagSlot: 177, LastBagSlot: 232});
        var definitions = dungeons.PreparedDefinitions().Where(definition => definition.MazeIndex == 0).ToLookup(definition => definition.Id);

        await using var fixture = await QuestCinematicTests.Fixture.Create("110cn-storm-wrath-quest", catalog: quests);
        var character = fixture.Account.Selected! with {Level = 110};
        await fixture.Save(character with
        {
            Gameplay = character.Gameplay with
            {
                Quests = character.Gameplay.Quests with {Cleared = character.Gameplay.Quests.Cleared.SetItem(12608, 1)}
            }
        });
        await fixture.Apply(new LocalQuestAcceptCommand(QuestId), LocalGameplayStatus.Accepted);
        var selected = fixture.Account.Selected!;
        var inactive = fixture.Account with
        {
            Selected = selected with {Gameplay = selected.Gameplay with
            {
                Quests = selected.Gameplay.Quests with {Active = selected.Gameplay.Quests.Active.Remove(QuestId)}
            }}
        };
        Check.Equal(1u, LocalQuestsRules.Remaining(fixture.Account.Selected!, fixture.Assets, quest, quests));

        foreach (var (dungeon, boss) in routes)
        {
            var definition = definitions[dungeon].Single();
            Check.True(quest.DropRules.Any(row => row.Dungeon == dungeon && row.Code == boss));
            var run = Ready(fixture.Account, definition, boss);
            var room = run.Room!;
            ushort actor = (ushort)(LocalDungeonNavigation.ActorBase(run) + room.Monsters.IndexOf(room.Monsters.Single(m => m.Code == boss)));
            string key = LocalDungeonCombatRules.DeathKey(run, room, actor);
            var plan = LocalQuestDrops.Plan(fixture.Account, fixture.Assets, run, key, boss, 1, quests, items.Get);
            Check.True(plan.Receipt is {Rolls.Length: 1}, $"Q{QuestId} has no task-drop proof for D{dungeon}/M{boss}");
            Check.Equal(1u, plan.Grants.Single().Count);
            Check.True(LocalQuestDrops.Plan(fixture.Account, fixture.Assets, run, key, boss + 1, 1, quests, items.Get).Grants.IsEmpty);
            Check.True(LocalQuestDrops.Plan(fixture.Account, fixture.Assets, run, key, boss, 2, quests, items.Get).Grants.IsEmpty);
            Check.True(LocalQuestDrops.Plan(fixture.Account, fixture.Assets,
                run with {Definition = definition with {Id = 100003219}}, key, boss, 1, quests, items.Get).Grants.IsEmpty);
            Check.True(LocalQuestDrops.Plan(inactive, fixture.Assets, run, key, boss, 1, quests, items.Get).Grants.IsEmpty);
        }

        var (normalDungeon, normalBoss) = routes[3];
        var normal = Ready(fixture.Account, definitions[normalDungeon].Single(), normalBoss);
        var bossRoom = normal.Room!;
        ushort bossActor = (ushort)(LocalDungeonNavigation.ActorBase(normal) + bossRoom.Monsters.IndexOf(bossRoom.Monsters.Single(m => m.Code == normalBoss)));
        var body = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(body, bossActor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), fixture.Account.Selected!.Id);
        var report = new LocalDungeonDeathCommand(bossActor, fixture.Account.Selected.Id, body.ToImmutableArray());
        var progression = new LocalProgressionCatalog(pvf);
        var combat = new LocalDungeonCombatExecutor(fixture.AssetsStore, quests, progression,
            new ZeroExperience(), new FoundationExecutor(), enabled: true, questItems: items.Get);
        var before = fixture.Assets;
        var dropped = await combat.ExecuteAsync(report, Context(fixture, normal), default);
        Check.True(dropped.Prepared is not null, (dropped.Outcome as LocalDungeonCombatOutcome)?.Reason ?? "Death did not prepare");
        dropped.Prepared!.Dispose();
        Check.Equal(before.Revision, (await fixture.AssetsStore.ReadAssetsAsync(fixture.Account, default)).Revision);

        var effect = await combat.ExecuteAsync(report, Context(fixture, normal), default);
        using var prepared = effect.Prepared;
        Check.True(prepared is not null, (effect.Outcome as LocalDungeonCombatOutcome)?.Reason ?? "Retried death did not prepare");
        Check.True(prepared!.Commit() is null);
        var killed = (LocalDungeonCombatOutcome)prepared.Success.Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted, killed.Result);
        Check.True(killed.DungeonClearCommitted && killed.QuestItemsChanged && killed.Drops.IsEmpty);
        fixture.Account = killed.Account;
        fixture.Assets = killed.Assets!;
        var receipt = LocalDungeonCombatRules.ReadCommittedDeath(fixture.Account, fixture.Assets, killed.Run, bossRoom, bossActor);
        Check.Equal(1u, receipt.QuestDrop!.Rolls.Single().Granted);
        Check.Equal(0u, LocalQuestsRules.Remaining(fixture.Account.Selected!, fixture.Assets, quest, quests));
        Check.True(LocalQuestDrops.Plan(fixture.Account, fixture.Assets, killed.Run,
            LocalDungeonCombatRules.DeathKey(killed.Run, bossRoom, bossActor), normalBoss, 1, quests, items.Get).Grants.IsEmpty);
        var replay = await combat.ExecuteAsync(report, Context(fixture, killed.Run), default);
        Check.True(replay.Prepared is null);
        Check.Equal(LocalDungeonCombatStatus.Replay, ((LocalDungeonCombatOutcome)replay.Outcome!).Result);

        await fixture.Reconnect(Guid.NewGuid());
        Check.Equal(0u, LocalQuestsRules.Remaining(fixture.Account.Selected!, fixture.Assets, quest, quests));
        var questExecutor = new LocalQuestsExecutor(fixture.AssetsStore, quests, progression,
            items.Get, new FoundationExecutor());
        var claim = await questExecutor.ExecuteAsync(new LocalQuestCompleteCommand(QuestId), fixture.Context(), default);
        using var claimPrepared = claim.Prepared;
        Check.True(claimPrepared is not null, (claim.Outcome as LocalGameplayOutcome)?.Reason ?? "Quest reward did not prepare");
        Check.True(claimPrepared!.Commit() is null);
        var completed = (LocalGameplayOutcome)claimPrepared.Success.Outcome!;
        Check.Equal(LocalGameplayStatus.Completed, completed.Result);
        Check.True(!LocalItemRules.All(completed.Assets!).Any(item => item.Template.TemplateId == ItemId));
    }

    private static async Task PassiveQuestFlow(bool daily)
    {
        using var pvf = new PvfResourceProvider(PvfPath, ProfilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(pvf);
        quests.Prepare(daily ? [2941, 2942] : [12475, 12476, 13602, 13613]);
        var items = new LocalPvfItemTemplates(pvf);
        var dungeons = new LocalDungeonCatalog(pvf, quests);
        (ushort Quest, ushort Previous, uint Dungeon, uint Map, uint Target)[] sources = daily
            ? [(2942, 2941, 5097, 74195, 53764)]
            : [
            (12476, 12475, 100002473, 100003239, 109079575),
            (13602, 13613, 4000, 11211, 37080)
        ];
        var definitions = dungeons.PreparedDefinitions().Where(definition => definition.MazeIndex == 0).ToLookup(definition => definition.Id);
        foreach (var (id, previous, dungeon, map, target) in sources)
        {
            var definition = definitions[dungeon].Single();
            var room = definition.Rooms.Single(candidate => candidate.MapId == map && candidate.PassiveObjectCodes.Contains(target));
            Check.Equal(1, room.PassiveObjectCodes.Count(code => code == target));
            Check.True(definition.QuestConnections.IsEmpty);
            var quest = quests.Get(id)!;
            Check.Equal(LocalQuestKind.HuntEnemy, quest.Kind);
            await using var fixture = await QuestCinematicTests.Fixture.Create($"110cn-passive-quest-{id}", catalog: quests);
            var character = fixture.Account.Selected! with {Level = quest.MinimumLevel};
            await fixture.Save(character with
            {
                Gameplay = character.Gameplay with
                {
                    Quests = character.Gameplay.Quests with {Cleared = character.Gameplay.Quests.Cleared.SetItem(previous, 1)}
                }
            });
            var run = new LocalDungeonState(fixture.Account.OwnerGuid, fixture.Account.Epoch, character.Id,
                LocalDungeonPhase.Ready, 340, [definition.Id], definition)
            {
                RunId = Guid.NewGuid(), Room = room, RewardLevel = character.Level,
                InitializedRooms = ImmutableHashSet.Create((room.X, room.Y))
            };
            var body = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(body, target);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), ushort.MaxValue);
            var report = new LocalDungeonDeathCommand(target, ushort.MaxValue, body.ToImmutableArray());
            var combat = new LocalDungeonCombatExecutor(fixture.AssetsStore, quests, new LocalGameplayRulesTests.ProgressionCatalog(),
                new ZeroExperience(), new FoundationExecutor(), enabled: true, questItems: items.Get);
            var inactive = await combat.ExecuteAsync(report, Context(fixture, run), default);
            Check.True(inactive.Prepared is null);
            await fixture.Apply(new LocalQuestAcceptCommand(id), LocalGameplayStatus.Accepted);
            int passiveDeaths = daily ? 3 : 1;
            uint bossPending = daily ? 512u : 0u;
            Check.Equal((uint)passiveDeaths + bossPending, LocalQuestsRules.Remaining(fixture.Account.Selected!, fixture.Assets, quest, quests));
            var wrongRoom = run with {Room = room with {MapId = map + 1}};
            var wrong = await combat.ExecuteAsync(report, Context(fixture, wrongRoom), default);
            Check.True(wrong.Prepared is null);
            Check.Equal(LocalDungeonCombatStatus.Rejected, ((LocalDungeonCombatOutcome)wrong.Outcome!).Result);
            while (passiveDeaths > 0)
            {
                var reportResult = await combat.ExecuteAsync(report, Context(fixture, run), default);
                using var prepared = reportResult.Prepared;
                Check.True(prepared is not null, $"Q{id}: {(reportResult.Outcome as LocalDungeonCombatOutcome)?.Reason}");
                Check.True(prepared!.Commit() is null);
                var killed = (LocalDungeonCombatOutcome)prepared.Success.Outcome!;
                Check.True(killed.QuestChanged && killed.Drops.IsEmpty && !killed.DungeonClearCommitted);
                fixture.Account = killed.Account;
                fixture.Assets = killed.Assets!;
                var replay = await combat.ExecuteAsync(report, Context(fixture, killed.Run), default);
                Check.True(replay.Prepared is null);
                Check.Equal(LocalDungeonCombatStatus.Replay, ((LocalDungeonCombatOutcome)replay.Outcome!).Result);
                passiveDeaths--;
                Check.Equal((uint)passiveDeaths + bossPending, LocalQuestsRules.Remaining(fixture.Account.Selected!, fixture.Assets, quest, quests));
                run = run with {RunId = Guid.NewGuid()};
            }
            if (daily)
            {
                var bossRun = Ready(fixture.Account, definitions[5098].Single(), 107001865);
                ushort actor = checked((ushort)(LocalDungeonNavigation.ActorBase(bossRun)
                    + bossRun.Room!.Monsters.IndexOf(bossRun.Room.Monsters.Single(monster => monster.Code == 107001865))));
                BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), character.Id);
                var bossReport = new LocalDungeonDeathCommand(actor, character.Id, body.ToImmutableArray());
                var bossResult = await combat.ExecuteAsync(bossReport, Context(fixture, bossRun), default);
                using var bossPrepared = bossResult.Prepared;
                Check.True(bossPrepared is not null, (bossResult.Outcome as LocalDungeonCombatOutcome)?.Reason ?? "Q2942 boss death did not prepare");
                Check.True(bossPrepared!.Commit() is null);
                var killed = (LocalDungeonCombatOutcome)bossPrepared.Success.Outcome!;
                fixture.Account = killed.Account;
                fixture.Assets = killed.Assets!;
            }
            Check.Equal(0u, LocalQuestsRules.Remaining(fixture.Account.Selected!, fixture.Assets, quest, quests));

            await fixture.Reconnect(Guid.NewGuid());
            var questExecutor = new LocalQuestsExecutor(fixture.AssetsStore, quests, new LocalGameplayRulesTests.ProgressionCatalog(),
                items.Get, new FoundationExecutor());
            var claim = await questExecutor.ExecuteAsync(new LocalQuestCompleteCommand(id), fixture.Context(), default);
            using var claimPrepared = claim.Prepared;
            Check.True(claimPrepared is not null, $"Q{id}: {(claim.Outcome as LocalGameplayOutcome)?.Reason}");
            Check.True(claimPrepared!.Commit() is null);
            Check.Equal(LocalGameplayStatus.Completed, ((LocalGameplayOutcome)claimPrepared.Success.Outcome!).Result);
        }
    }

    private static async Task LostLandMermaidObjectDropTurnIn()
    {
        using var pvf = new PvfResourceProvider(PvfPath, ProfilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(pvf);
        quests.Prepare([13602, 13613]);
        var items = new LocalPvfItemTemplates(pvf);
        var dungeons = new LocalDungeonCatalog(pvf, quests);
        var definition = dungeons.PreparedDefinitions().Single(row => row.Id == 4000 && row.MazeIndex == 0);
        var room = definition.Rooms.Single(candidate => candidate.MapId == 11211 && candidate.PassiveObjectCodes.Contains(37080u));
        var quest = quests.Get(13602)!;
        await using var fixture = await QuestCinematicTests.Fixture.Create("110cn-lostland-mermaid", catalog: quests);
        var character = fixture.Account.Selected! with { Level = quest.MinimumLevel };
        await fixture.Save(character with
        {
            Gameplay = character.Gameplay with
            {
                Quests = character.Gameplay.Quests with { Cleared = character.Gameplay.Quests.Cleared.SetItem(13613, 1) }
            }
        });
        await fixture.Apply(new LocalQuestAcceptCommand(13602), LocalGameplayStatus.Accepted);
        var run = new LocalDungeonState(fixture.Account.OwnerGuid, fixture.Account.Epoch, character.Id,
            LocalDungeonPhase.Ready, 340, [definition.Id], definition)
        {
            RunId = Guid.NewGuid(), Room = room, RewardLevel = character.Level,
            InitializedRooms = ImmutableHashSet.Create((room.X, room.Y))
        };
        var body = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(body, 37080);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), ushort.MaxValue);
        var report = new LocalDungeonDeathCommand(37080, ushort.MaxValue, body.ToImmutableArray());
        var combat = new LocalDungeonCombatExecutor(fixture.AssetsStore, quests, new LocalGameplayRulesTests.ProgressionCatalog(),
            new ZeroExperience(), new FoundationExecutor(), enabled: true, questItems: items.Get, objectDrops: new ObjectDropChannel());
        var reportResult = await combat.ExecuteAsync(report, Context(fixture, run), default);
        using var prepared = reportResult.Prepared;
        Check.True(prepared is not null, (reportResult.Outcome as LocalDungeonCombatOutcome)?.Reason ?? "Mermaid death did not prepare");
        Check.True(prepared!.Commit() is null);
        var killed = (LocalDungeonCombatOutcome)prepared.Success.Outcome!;
        Check.True(killed.QuestChanged);
        fixture.Account = killed.Account;
        fixture.Assets = killed.Assets!;
        Check.Equal(0u, LocalQuestsRules.Remaining(fixture.Account.Selected!, fixture.Assets, quest, quests));
        await fixture.Reconnect(Guid.NewGuid());
        var questExecutor = new LocalQuestsExecutor(fixture.AssetsStore, quests, new LocalGameplayRulesTests.ProgressionCatalog(),
            items.Get, new FoundationExecutor());
        var claim = await questExecutor.ExecuteAsync(new LocalQuestCompleteCommand(13602), fixture.Context(), default);
        using var claimPrepared = claim.Prepared;
        Check.True(claimPrepared is not null, (claim.Outcome as LocalGameplayOutcome)?.Reason ?? "Mermaid turn-in did not prepare");
        Check.True(claimPrepared!.Commit() is null);
        Check.Equal(LocalGameplayStatus.Completed, ((LocalGameplayOutcome)claimPrepared.Success.Outcome!).Result);
    }

    private static LocalDungeonState Ready(LocalAccountSnapshot account, LocalDungeonDefinition definition, uint boss)
    {
        var room = definition.Rooms.Single(room => room.X == definition.BossX && room.Y == definition.BossY
            && room.Monsters.Any(monster => monster is {Type: 3, BlocksRoom: true} && monster.Code == boss));
        return new LocalDungeonState(account.OwnerGuid, account.Epoch, account.Selected!.Id, LocalDungeonPhase.Ready,
            340, [definition.Id], definition)
        {
            RunId = Guid.NewGuid(), Room = room, RewardLevel = account.Selected!.Level, StartedAtTimestamp = Stopwatch.GetTimestamp(),
            InitializedRooms = ImmutableHashSet.Create((room.X, room.Y))
        };
    }

    private static CommandContext Context(QuestCinematicTests.Fixture fixture, LocalDungeonState run)
        => new(fixture.Account.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot), fixture.Account).Add(typeof(LocalAssetsSnapshot), fixture.Assets)
            .Add(typeof(LocalDungeonState), run)));

    private sealed class ZeroExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash {get;} = new('A', 64);
        public uint Reward(uint monsterLevel, uint characterLevel, uint type, decimal multiplier) => 0;
    }

    private sealed class ObjectDropChannel : ILocalDungeonObjectDropCatalog
    {
        public string Hash { get; } = new('A', 64);
        public bool SupportsObject(LocalDungeonState run, LocalDungeonRoom room, uint objectCode) => true;
        public ImmutableArray<LocalDungeonDropReward> RollObject(LocalDungeonState run, LocalDungeonRoom room, uint objectCode) => [];
    }
}
