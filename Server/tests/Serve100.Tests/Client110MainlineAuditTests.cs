using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class Client110MainlineAuditTests
{
    private sealed record Inventory(long Id, string Path, string Grade, string Type, int[] Contents, int[] Destinations);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_MAINLINE_AUDIT")))
            yield return ("110CN actual PVF mainline inventory and flow audit", Audit);
    }

    private static async Task Audit()
    {
        string output = Required("DNF110_MAINLINE_AUDIT");
        string pvf = Required("DNF110_PVF_PATH"), profile = Required("DNF110_PROFILE_PATH");
        Directory.CreateDirectory(output);
        using var resources = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var experts = new LocalExpertJobCatalog(resources);
        experts.Prepare();
        var catalog = new LocalQuestCatalog(resources, 1, experts);
        catalog.Prepare();
        var inventory = resources.ReadIndex("quest", 1024 * 1024).Entries.OrderBy(entry => entry.Key)
            .Select(entry =>
            {
                string script = resources.ReadText(entry.Value, 1024 * 1024);
                return new Inventory(entry.Key, entry.Value, Tag(script, "grade"), Tag(script, "type"),
                    Numbers(script, "int data"), Numbers(script, "dungeon info"));
            }).ToDictionary(row => row.Id);
        var epic = inventory.Values.Where(row => row.Grade == "epic").ToArray();
        var episodes = inventory.Values.Where(row => row.Grade == "episode").ToArray();
        Check.True(epic.Length > 0, "No epic quests in provided PVF");
        var ids = epic.Concat(episodes).Select(row => row.Id).ToHashSet();
        var pending = new Queue<long>(ids);
        while (pending.TryDequeue(out long id))
        {
            if (Get(id) is not { } quest) continue;
            foreach (var reference in Prerequisites(quest).Concat(quest.Children).Append(quest.Parent))
                if (reference != 0 && ids.Add(reference)) pending.Enqueue(reference);
        }
        LocalQuestDefinition? Get(long id) => id is > 0 and <= ushort.MaxValue ? catalog.Get((ushort)id) : null;
        var dungeons = new LocalDungeonCatalog(resources, catalog);
        var gates = resources.ReadIndex("worldmap", resources.BudgetPolicy.MaxListBytes).Entries.Keys
            .Select(id => checked((int)id)).Order().ToArray();
        var dependents = catalog.All.SelectMany(quest => Prerequisites(quest).Distinct().Select(id => (id, quest)))
            .ToLookup(row => row.id, row => row.quest);
        var items = new LocalPvfItemTemplates(resources);
        items.Prepare(ids.Select(Get).OfType<LocalQuestDefinition>().SelectMany(quest => quest.AcceptItems.Concat(quest.Rewards)
            .Concat(quest.RewardRows.Select(row => row.Item)).Concat(quest.SelectionRewardRows.Select(row => row.Item)))
            .Select(item => item.Template).Distinct());
        var progression = new LocalProgressionCatalog(resources);
        progression.Prepare(Enumerable.Range(0, 17).Select(job => (byte)job));
        var towns = new LocalTownRoutes(resources) { RelaxedClient110QuestGates = true };
        var skills = new LocalSkillCatalog(resources);
        var results = new List<AuditRow>();
        foreach (long id in ids.Order())
        {
            var definition = Get(id);
            Flow flow;
            try { flow = await Probe(definition, catalog, dungeons, gates, dependents, items, progression, towns, skills); }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or OverflowException or ArgumentException)
            {
                flow = new("probe failed", null, null, "not run", "not run", [], [], [ex.Message]);
            }
            results.Add(new(id, inventory.GetValueOrDefault(id), definition, flow));
        }
        Write("inventory", results);
        var mainline = results.Where(row => row.Raw?.Grade == "epic").ToArray();
        var issues = dungeons.UnavailableMainlineMazes;
        Write("maze-issues", issues);
        Write("summary", new
        {
            PvfSha256 = FileHash(pvf), ProfileSha256 = FileHash(profile),
            Indexed = inventory.Count, Mainline = mainline.Length, Episodes = episodes.Length,
            DependencyRows = results.Count - mainline.Length - episodes.Length,
            MainlineTypes = mainline.GroupBy(row => row.Raw!.Type).ToDictionary(group => group.Key, group => group.Count()),
            Acceptance = mainline.GroupBy(row => row.Flow.Acceptance).ToDictionary(group => group.Key, group => group.Count()),
            Submission = mainline.GroupBy(row => row.Flow.Submission).ToDictionary(group => group.Key, group => group.Count()),
            MainlineWithRoute = mainline.Count(row => row.Flow.Routes.Length != 0),
            MainlineWithFindings = mainline.Count(row => row.Flow.Findings.Length > 0),
            MazeIssueCount = issues.Length,
            NativeClient = "NOT_OBSERVED"
        });
        Console.WriteLine($"Mainline quests: {mainline.Length}; episodes: {episodes.Length}; dependency rows: {results.Count - mainline.Length - episodes.Length}");
        void Write<T>(string name, T value) => File.WriteAllText(Path.Combine(output, name + ".json"),
            JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
    }

    private sealed record AuditRow(long Id, Inventory? Raw, LocalQuestDefinition? Definition, Flow Flow);

    private static IEnumerable<ushort> Prerequisites(LocalQuestDefinition quest) =>
        quest.Required.SelectMany(group => group).Concat(quest.Answers.Select(answer => answer.Quest));

    private static string FileHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string Tag(string script, string name)
        => Regex.Match(script, $@"(?m)^\s*\[{name}\]\s*`\[([^\]]+)\]`").Groups[1].Value;

    private static int[] Numbers(string script, string name)
        => Regex.Matches(script, $@"(?ms)^\[{name}\]\s*(.*?)^\[/{name}\]").Cast<Match>()
            .SelectMany(block => Regex.Matches(block.Groups[1].Value, @"-?\d+").Cast<Match>())
            .Select(value => int.Parse(value.Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();

    private static string Required(string variable)
        => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value
            ? value : throw new InvalidOperationException($"Set {variable} for this audit.");
}
