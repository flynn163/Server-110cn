using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class Client110MainlineAuditTests
{
    // The legacy SQLite character creator stops at job 15. Exercise archer persistence in the isolated MySQL suite.
    public static IEnumerable<(string, Func<Task>)> ArcherMySqlCases()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("DNF110_PVF_PATH"))
            || !File.Exists(Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH"))) yield break;
        foreach (var (id, maze) in new (ushort, byte)[] { (21096, 80), (21137, 81) })
            yield return ($"110CN archer Q{id} awakening accepts, clears D7123 maze {maze}, claims and replays on MySQL",
                () => ArcherAwakening(id, maze));
    }

    private static async Task ArcherAwakening(ushort id, byte maze)
    {
        using var resources = new PvfResourceProvider(Required("DNF110_PVF_PATH"), Required("DNF110_PROFILE_PATH"),
            budgetPolicy: ResourceBudgetPolicy.Client110);
        var experts = new LocalExpertJobCatalog(resources);
        experts.Prepare();
        var catalog = new LocalQuestCatalog(resources, 1, experts);
        catalog.Prepare();
        var quest = catalog.Get(id) ?? throw new InvalidDataException($"Missing Q{id}");
        Check.True(quest.AwakeningAward is { Job: 16, Stage: 1 });
        var items = new LocalPvfItemTemplates(resources);
        items.Prepare(quest.AcceptItems.Concat(quest.Rewards).Concat(quest.RewardRows.Select(row => row.Item))
            .Concat(quest.SelectionRewardRows.Select(row => row.Item)).Select(item => item.Template).Distinct());
        var progression = new LocalProgressionCatalog(resources);
        progression.Prepare([16]);
        var dependents = catalog.All.SelectMany(q => Prerequisites(q).Distinct().Select(parent => (parent, q)))
            .ToLookup(row => row.parent, row => row.q);
        var flow = await Probe(quest, catalog, new LocalDungeonCatalog(resources, catalog), [7], dependents, items,
            progression, new LocalTownRoutes(resources) { RelaxedClient110QuestGates = true }, new LocalSkillCatalog(resources),
            useMySql: true);
        Check.True(flow.Routes.Any(route => route.Dungeon == 7123 && route.Maze == maze && route.WithoutHint));
        Check.True(flow.Findings.Length == 0 && flow.Submission.StartsWith("MySQL accepted /", StringComparison.Ordinal),
            $"Q{id} {flow.Submission} {string.Join(", ", flow.Findings)}");
        Check.True(flow.Unlocked.Contains((ushort)21095), "Expected the shared post-awakening dialogue");
    }
}
