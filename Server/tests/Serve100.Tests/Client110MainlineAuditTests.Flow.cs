using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class Client110MainlineAuditTests
{
    private sealed record Route(int Gate, uint Dungeon, byte Maze, byte Difficulty, bool WithoutHint, bool BeforeAccept);
    private sealed record Flow(string Acceptance, string? Projection, uint? InitialRemaining, string Objective,
        string Submission, Route[] Routes, ushort[] Unlocked, string[] Findings);

    private static async Task<Flow> Probe(LocalQuestDefinition? quest, LocalQuestCatalog catalog, LocalDungeonCatalog dungeons,
        int[] gates, ILookup<ushort, LocalQuestDefinition> dependents, LocalPvfItemTemplates items,
        LocalProgressionCatalog progression, LocalTownRoutes towns, LocalSkillCatalog skills, bool useMySql = false)
    {
        if (quest is null)
            return new("missing from prepared catalog", null, null, "not run", "not run", [], [], []);
        var findings = new List<string>();
        foreach (ushort missing in quest.Required.SelectMany(group => group).Concat(quest.Children)
            .Concat(quest.Answers.Select(answer => answer.Quest)).Append(quest.Parent).Where(id => id != 0)
            .Distinct().Where(id => catalog.Get(id) is null))
            findings.Add($"Q{missing} missing from catalog");

        var flags = ImmutableDictionary<ushort, byte>.Empty;
        foreach (var (id, answer) in quest.Answers) flags = flags.SetItem(id, checked((byte)(answer + 1)));
        var groups = quest.Required.IsEmpty ? [ImmutableArray<ushort>.Empty] : quest.Required;
        string acceptance = quest.UnsupportedReason ?? "no eligible branch";
        LocalCharacter? actor = null;
        foreach (var group in groups.OrderByDescending(group => group.Count(id => catalog.Get(id) is not null)))
        {
            var cleared = flags.SetItems(group.Where(id => !flags.ContainsKey(id)).Select(id => KeyValuePair.Create(id, (byte)1)));
            var state = LocalQuestState.Empty with { Cleared = cleared };
            if (quest.Parent != 0 && catalog.Get(quest.Parent) is { } parent)
            {
                state = state with
                {
                    Active = state.Active.Add(parent.Id, LocalQuestsRules.InitialActive(parent)),
                    Cleared = state.Cleared.SetItems(parent.Children.TakeWhile(id => id != quest.Id)
                        .Where(id => !state.Cleared.ContainsKey(id)).Select(id => KeyValuePair.Create(id, (byte)1)))
                };
            }

            int minimumLevel = Math.Max((int)quest.MinimumLevel, 1);
            int maximumLevel = Math.Min((int)quest.MaximumLevel, 110);
            foreach (int level in new[] { minimumLevel, maximumLevel }.Where(level => level >= minimumLevel && level <= maximumLevel).Distinct())
            for (byte job = 0; job <= 16 && actor is null; job++)
            for (byte grow = 0; grow <= 5 && actor is null; grow++)
            for (byte stage = 0; stage <= 3 && actor is null; stage++)
            {
                var candidate = new LocalCharacter(1, 0, "Mainline audit", job, (byte)level, 1, 0,
                    new(ImmutableDictionary<string, long>.Empty), 38, 0, 1, 1, 5, 0, "SYNTHETIC")
                {
                    Gameplay = LocalGameplayProfile.Empty with
                    {
                        Initialized = true, Progression = LocalProgressionState.Empty with { GrowType = (byte)((stage << 4) | grow) },
                        Quests = state
                    }
                };
                string? issue = LocalQuestsRules.AcceptanceIssue(candidate, quest, catalog);
                if (issue is null) actor = candidate;
                else if (acceptance == "no eligible branch" || issue != "Quest level or character branch does not match")
                    acceptance = issue;
            }
            if (actor is not null) break;
        }
        if (actor is null)
            return new(acceptance, null, null, "not run", "not run", [], [], findings.ToArray());

        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, actor.Id, actor.Revision, []);
        string? projection = Client110QuestsCommerceModule.BuildAvailableQuestIds(actor, catalog).Contains(quest.Id)
            ? "advertised" : "not advertised";
        var accepted = LocalQuestsRules.Accept(actor, assets, quest, catalog, advanceTownRange: false);
        uint initial = LocalQuestsRules.Remaining(accepted, assets, quest, catalog);
        var routes = new List<Route>();
        LocalDungeonDefinition? firstDefinition = null;
        var dungeonObjective = LocalQuestsRules.IsDungeonObjective(quest) || quest.DungeonCinematicTarget is not null;
        if (!quest.DestinationDungeons.IsEmpty || dungeonObjective)
        {
            foreach (int gate in gates)
            foreach (uint dungeon in dungeons.AvailableForCharacter(gate, accepted))
            {
                if (!quest.DestinationDungeons.IsEmpty && !quest.DestinationDungeons.Contains((int)dungeon)) continue;
                foreach (byte difficulty in new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 })
                {
                    try
                    {
                        if (dungeons.GetForCharacter(gate, dungeon, accepted, quest.Id, [quest.Id], difficulty) is not { } definition)
                            continue;
                        if (dungeonObjective)
                            LocalQuestsRules.RequireDungeonObjective(quest, LocalDungeonState.Empty with { Definition = definition }, catalog);
                        else if (!definition.QuestConnections.Contains(quest.Id))
                            continue;
                        var noHint = dungeons.GetForCharacter(gate, dungeon, accepted, 0, [quest.Id], difficulty);
                        var prior = dungeons.GetForCharacter(gate, dungeon, actor, 0, [], difficulty);
                        firstDefinition ??= definition;
                        routes.Add(new(gate, dungeon, definition.MazeIndex, difficulty,
                            noHint?.MazeIndex == definition.MazeIndex, prior?.MazeIndex == definition.MazeIndex));
                        break;
                    }
                    catch (InvalidDataException) { /* Candidate maze does not own this objective. */ }
                }
            }
            if (routes.Count == 0 && dungeonObjective) findings.Add("No matching route in synthetic acceptance scenario");
        }

        string objective = $"not exercised: {quest.Kind}";
        string submission = "not exercised";
        if (quest.Kind == LocalQuestKind.ClearMap && firstDefinition is { } dungeonDefinition)
        {
            var eventId = Guid.NewGuid();
            var evidence = new LocalQuestDungeonEvent($"dungeon-room-clear:{eventId:N}:audit", (int)dungeonDefinition.Id,
                LocalQuestDungeonEventKind.RoomCleared, MapId: (uint)quest.Data[0], Difficulty: dungeonDefinition.Difficulty);
            var wrongMap = LocalQuestsRules.AdvanceDungeon(accepted, assets, evidence with { MapId = 0 }, catalog);
            var progress = LocalQuestsRules.AdvanceDungeon(accepted, assets, evidence, catalog);
            var duplicate = LocalQuestsRules.AdvanceDungeon(progress, assets, evidence, catalog);
            if (ReferenceEquals(accepted, wrongMap) && ReferenceEquals(progress, duplicate)
                && LocalQuestsRules.Remaining(progress, assets, quest, catalog) == 0)
                objective = "room-clear rule accepts matched maze/map and rejects wrong map and duplicate (synthetic event)";
            else findings.Add("Room-clear event rule did not satisfy expected progress/negative checks");
        }
        if (quest.Kind == LocalQuestKind.ReachRange)
        {
            var arrived = ProbeTownRange(accepted, quest, towns);
            objective = arrived ? "town route and arrival rule accept sampled position" : "no sampled reachable target position";
            if (!arrived) findings.Add(objective);
        }
        if (quest.Kind == LocalQuestKind.ClientAction)
            findings.Add("Client-action classification: verify original objective fact and native callback before claiming coverage");
        if (quest is { Kind: LocalQuestKind.MeetNpc, FateIntroduction: false, Parent: 0 } && !quest.HiddenFromNpc)
        {
            var triggered = LocalQuestsRules.Trigger(accepted, assets, quest, 0, 0, catalog);
            uint remaining = LocalQuestsRules.Remaining(triggered, assets, quest, catalog);
            objective = remaining == 0 ? "dialogue callback advances to zero" : $"dialogue callback leaves {remaining}";
        }
        var completed = quest.Kind == LocalQuestKind.Question ? accepted : LocalQuestsRules.MarkCompleted(accepted, quest);
        var clearMap = quest.Kind == LocalQuestKind.ClearMap ? firstDefinition : null;
        if (objective == "dialogue callback advances to zero" || clearMap is not null)
        {
            var transaction = await TurnInTransaction(actor, quest, catalog, items, progression, towns, skills, clearMap, useMySql);
            submission = transaction.Status;
            if (transaction.Character is { } committed) completed = committed;
            else
            {
                completed = accepted;
                findings.Add(transaction.Status);
            }
        }
        var unlocked = dependents[quest.Id].Where(next => LocalQuestsRules.AcceptanceIssue(accepted, next, catalog) is not null
                && LocalQuestsRules.AcceptanceIssue(completed, next, catalog) is null)
            .Select(next => next.Id).Distinct().Order().ToArray();
        return new("accepted with seeded prerequisites and character branch", projection, initial, objective,
            submission, routes.ToArray(), unlocked, findings.ToArray());
    }

    private static bool ProbeTownRange(LocalCharacter accepted, LocalQuestDefinition quest, LocalTownRoutes towns)
    {
        if (quest.Subtype == 0 && quest.NpcRangeTarget is { Town: > 0 } npc)
            return Try(npc.Town, npc.Area, npc.X, npc.Y);
        if (quest.Subtype != 1 || quest.Data.Length != 6) return false;
        int[] row = quest.Data.ToArray();
        IEnumerable<int> Samples(int left, int length) => Enumerable.Range(0, 7)
            .Select(i => Math.Max(0, left + (length - 1) * i / 6)).Distinct();
        return Samples(row[2], row[4]).Any(x => Samples(row[3], row[5]).Any(y => Try((ushort)row[0], (ushort)row[1], x, y)));

        bool Try(ushort town, ushort area, int x, int y)
        {
            if (x > short.MaxValue || y > short.MaxValue) return false;
            var position = accepted with { Town = town, Area = area, X = (ushort)x, Y = (ushort)y };
            if (!towns.AllowsPosition(position, LocalTownRules.Point(position))) return false;
            var arrival = LocalQuestTownRange.Advance(accepted, position, [quest], towns);
            return LocalQuestTownRange.HasArrival(arrival.Gameplay.Quests.Active[quest.Id], quest);
        }
    }
    private static async Task<(string Status, LocalCharacter? Character)> TurnInTransaction(LocalCharacter actor,
        LocalQuestDefinition quest, LocalQuestCatalog catalog, LocalPvfItemTemplates items,
        LocalProgressionCatalog progression, LocalTownRoutes towns, LocalSkillCatalog skills, LocalDungeonDefinition? dungeon, bool useMySql)
    {
        if (!useMySql && actor.Job > 15) return ("not exercised: job 16 outside legacy SQLite fixture", null);
        string store = useMySql ? "MySQL" : "SQLite";
        await using var fixture = await CreateQuestAuditFixture(actor, quest, catalog, useMySql);
        if (quest.AwakeningAward is not null || !quest.SkillEffects.IsEmpty || !quest.CascadeClear.IsEmpty
            || (actor.Gameplay.Progression.GrowType & 15) != 0) skills.Prepare([actor.Job]);
        var executor = new LocalQuestsExecutor(fixture.AssetsStore, catalog, progression, items.Get,
            new FoundationExecutor(), towns, skills, delegatedCombat: true);
        var accept = await Apply(new LocalQuestAcceptCommand(quest.Id));
        if (accept.Result != LocalGameplayStatus.Accepted) return ($"accept rejected in {store}: {accept.Reason}", null);
        var claim = new LocalQuestCompleteCommand(quest.Id, quest.SelectionRewardRows.IsEmpty ? ushort.MaxValue : (ushort)0);
        var early = await Apply(claim);
        if (early.Result != LocalGameplayStatus.Rejected)
            return ($"premature submission returned {early.Result}", null);
        if (dungeon is not null)
        {
            if (await ApplyClearMap(fixture, quest, catalog, dungeon) is { } issue) return (issue, null);
        }
        else
        {
            var trigger = await Apply(new LocalQuestTriggerCommand(quest.Id, 0, 0));
            if (trigger.Result != LocalGameplayStatus.Progressed) return ($"dialogue rejected in {store}: {trigger.Reason}", null);
        }
        var result = await Apply(claim);
        if (result.Result != LocalGameplayStatus.Completed)
            return ($"submission rejected in {store}: {result.Reason}", null);
        if (fixture.Account.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(quest.Id) == 0
            || fixture.Account.Selected.Gameplay.Quests.Active.ContainsKey(quest.Id)
            || !fixture.Assets.Receipts.ContainsKey("quest:" + quest.Id))
            return ($"{store} completion facts missing", null);
        long revision = fixture.Assets.Revision;
        var replay = await Apply(claim);
        if (replay.Result != LocalGameplayStatus.Completed || fixture.Assets.Revision != revision)
            return ($"submission replay returned {replay.Result} or changed revision", null);
        var action = dungeon is null ? "callback" : "room receipt after synthetic clear";
        return ($"{store} accepted / early submission rejected / {action} / submitted / replay", fixture.Account.Selected);

        async Task<LocalGameplayOutcome> Apply(SessionCommand command)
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
    }

    private static async Task<QuestCinematicTests.Fixture> CreateQuestAuditFixture(LocalCharacter actor,
        LocalQuestDefinition quest, LocalQuestCatalog catalog, bool useMySql)
    {
        var fixture = useMySql
            ? await QuestCinematicTests.Fixture.CreateMySql(catalog: catalog, job: actor.Job)
            : await QuestCinematicTests.Fixture.Create("110-p0-" + quest.Id, catalog: catalog, job: actor.Job);
        try
        {
            var original = fixture.Account.Selected!;
            await fixture.Save(original with
            {
                Level = actor.Level,
                Gameplay = original.Gameplay with { Progression = original.Gameplay.Progression with
                    { GrowType = actor.Gameplay.Progression.GrowType }, Quests = actor.Gameplay.Quests }
            });
            return fixture;
        }
        catch
        {
            await fixture.DisposeAsync();
            throw;
        }
    }
}
