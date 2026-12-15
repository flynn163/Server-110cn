using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class Client110MainlineAuditTests
{
    internal const string FlowAuditCase = "110CN actual PVF mainline inventory and flow audit";

    private sealed record Inventory(long Id, string Path, string Grade, string Type, int[] Contents, int[] Destinations);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_MAINLINE_AUDIT")))
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_MAINLINE_AUDIT_IDS")))
                yield return ("110CN actual PVF Q3160 native bridge lifecycle through Q3168", BridgeRangeLifecycle);
            yield return (FlowAuditCase, Audit);
        }
    }

    private static async Task Audit()
    {
        string output = Required("DNF110_MAINLINE_AUDIT");
        string pvf = Required("DNF110_PVF_PATH"), profile = Required("DNF110_PROFILE_PATH");
        int shards = ShardSetting("DNF110_MAINLINE_AUDIT_SHARDS", 1);
        int shard = ShardSetting("DNF110_MAINLINE_AUDIT_SHARD", 0);
        if (shards < 1 || shard < 0 || shard >= shards)
            throw new ArgumentOutOfRangeException(nameof(shard), "Select a zero-based shard index below the positive shard count.");
        if (shards > 1) output = Path.Combine(output, $"shard-{shard:D2}-of-{shards:D2}");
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
        bool targeted = Environment.GetEnvironmentVariable("DNF110_MAINLINE_AUDIT_IDS") is { Length: > 0 };
        if (targeted)
        {
            string selection = Required("DNF110_MAINLINE_AUDIT_IDS");
            var requested = selection.Split(',').Select(value =>
                ushort.TryParse(value, out ushort id) && ids.Contains(id)
                    ? (long)id : throw new InvalidDataException($"Unknown audit quest ID: {value}")).ToArray();
            if (requested.Distinct().Count() != requested.Length)
                throw new InvalidDataException("Audit quest selection contains duplicate IDs.");
            ids.IntersectWith(requested);
        }
        var dungeons = new LocalDungeonCatalog(resources, catalog);
        var preparedDungeons = dungeons.PreparedDefinitions();
        var connectedDungeons = preparedDungeons
            .SelectMany(definition => definition.QuestConnections.Select(quest => (Quest: quest, definition.Id)))
            .ToLookup(row => row.Quest, row => row.Id);
        var wildcardMonsterCodes = ids.Select(Get).OfType<LocalQuestDefinition>()
            .Where(quest => targeted && quest.Kind == LocalQuestKind.HuntMonster && quest.Data.Length == 4
                && quest.Data[0] == -1 && quest.Data[2] > 0).Select(quest => (uint)quest.Data[2]).ToHashSet();
        var monsterDungeons = (wildcardMonsterCodes.Count == 0 ? Enumerable.Empty<(uint Code, uint Id)>() : preparedDungeons
            .SelectMany(definition => LocalDungeonStoryLayers.CombatRooms(definition)
                .SelectMany(room => room.Monsters).Where(monster => !monster.Dummy && wildcardMonsterCodes.Contains(monster.Code))
                .Select(monster => (monster.Code, definition.Id)))).ToLookup(row => row.Code, row => row.Id);
        var worlds = resources.ReadIndex("worldmap", resources.BudgetPolicy.MaxListBytes).Entries;
        var gates = worlds.Keys
            .Select(id => checked((int)id)).Order().ToArray();
        var dependents = catalog.All.SelectMany(quest => Prerequisites(quest).Distinct().Select(id => (id, quest)))
            .ToLookup(row => row.id, row => row.quest);
        var items = new LocalPvfItemTemplates(resources);
        items.Prepare(ids.Select(Get).OfType<LocalQuestDefinition>().SelectMany(quest => quest.AcceptItems.Concat(quest.Rewards)
            .Concat(quest.Materials).Concat(quest.RewardRows.Select(row => row.Item))
            .Concat(quest.SelectionRewardRows.Select(row => row.Item)))
            .Select(item => item.Template).Distinct());
        var progression = new LocalProgressionCatalog(resources);
        progression.Prepare(Enumerable.Range(0, 17).Select(job => (byte)job));
        var towns = new LocalTownRoutes(resources) { RelaxedClient110QuestGates = true };
        var skills = new LocalSkillCatalog(resources);
        var experience = targeted ? new LocalDungeonExperienceCatalog(resources) : null;
        long[] orderedIds = ids.Order().ToArray();
        Check.True(shards <= orderedIds.Length, "Shard count exceeds the number of audit quests.");
        var selectedIds = orderedIds.Where((_, index) => index % shards == shard).ToArray();
        var results = new List<AuditRow>();
        using (var progress = File.CreateText(Path.Combine(output, "progress.jsonl")))
        {
            foreach (long id in selectedIds)
            {
                var definition = Get(id);
                Flow flow;
                try
                {
                    bool regionalHunt = targeted && definition is { Kind: LocalQuestKind.HuntMonster, Data.Length: 5 }
                        && definition.Data[0] == -2;
                    flow = await Probe(definition, catalog, dungeons, gates, dependents, items, progression, towns, skills,
                        connectedDungeons: definition is null ? [] : connectedDungeons[definition.Id],
                        huntDungeons: targeted && definition is { Kind: LocalQuestKind.HuntMonster, Data.Length: 4 }
                            && definition.Data[0] == -1 && definition.Data[2] > 0
                            ? monsterDungeons[(uint)definition.Data[2]] : null,
                        regionalDungeons: regionalHunt
                            ? ReadRegionalHuntDungeons(definition!.Data[1]) : null,
                        extended: targeted, experience: experience);
                }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or OverflowException or ArgumentException)
                {
                    flow = new("probe failed", null, null, "not run", "not run", [], [], [ex.Message]);
                }
                results.Add(new(id, inventory.GetValueOrDefault(id), definition, flow));
                progress.WriteLine(JsonSerializer.Serialize(new { Id = id, flow.Acceptance, flow.Objective, flow.Submission, flow.Findings }));
                if (results.Count % 8 == 0) progress.Flush();
            }
        }
        Write("inventory", results);
        var mainline = results.Where(row => row.Raw?.Grade == "epic").ToArray();
        int episodeCount = results.Count(row => row.Raw?.Grade == "episode");
        var issues = dungeons.UnavailableMainlineMazes;
        Write("maze-issues", issues);
        Write("summary", new
        {
            PvfSha256 = FileHash(pvf), ProfileSha256 = FileHash(profile),
            Shard = shard, Shards = shards, ExpectedRows = orderedIds.Length, SelectedRows = selectedIds.Length, Targeted = targeted,
            Indexed = inventory.Count, Mainline = mainline.Length, Episodes = episodeCount,
            DependencyRows = results.Count - mainline.Length - episodeCount,
            MainlineTypes = mainline.GroupBy(row => row.Raw!.Type).ToDictionary(group => group.Key, group => group.Count()),
            Acceptance = mainline.GroupBy(row => row.Flow.Acceptance).ToDictionary(group => group.Key, group => group.Count()),
            Submission = mainline.GroupBy(row => row.Flow.Submission).ToDictionary(group => group.Key, group => group.Count()),
            MainlineWithRoute = mainline.Count(row => row.Flow.Routes.Length != 0),
            MainlineWithFindings = mainline.Count(row => row.Flow.Findings.Length > 0),
            MazeIssueCount = issues.Length,
            NativeClient = "NOT_OBSERVED"
        });
        Console.WriteLine($"Audit shard {shard}/{shards}: {results.Count}/{orderedIds.Length} rows, {mainline.Length} mainline, {episodeCount} episodes");
        void Write<T>(string name, T value) => File.WriteAllText(Path.Combine(output, name + ".json"),
            JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));

        uint[] ReadRegionalHuntDungeons(int world)
        {
            if (!worlds.TryGetValue(world, out string? path)) return [];
            var text = resources.ReadText(path, resources.BudgetPolicy.MaxScriptBytes);
            return Numbers(text, "dungeon").Chunk(2).Where(row => row.Length == 2 && row[0] > 0 && row[1] == -1)
                .Select(row => (uint)row[0]).Distinct().Order().ToArray();
        }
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

    private static int ShardSetting(string variable, int fallback)
        => Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } value ? fallback
            : int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int result) ? result
            : throw new InvalidOperationException($"{variable} must be a whole number.");
}
