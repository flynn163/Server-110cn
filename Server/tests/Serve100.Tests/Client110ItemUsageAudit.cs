using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

// Offline audit. Uses the production PVF reader and definition preparers without
// starting the host, opening a player database or changing the source archive.
internal static class Client110ItemUsageAudit
{
    private sealed class Row(long id, string path)
    {
        internal long Id { get; } = id;
        internal string Path { get; } = path;
        internal string Name = "", Type = "", Action = "", Places = "", Lifetime = "", Intent = "";
        internal bool OrdinaryTemplate, IncompleteDefinition, GiftCheckNotRun;
        internal List<string> Routes = [], Reasons = [];
    }

    internal static int Run(string[] args)
    {
        bool skipGifts = args.Length == 5 && args[4] == "--skip-gifts";
        if (args.Length != 4 && !skipGifts)
            throw new ArgumentException("Use --audit-110cn-items <Script.pvf> <Client110Profile.json> <output directory> [--skip-gifts]");
        string pvf = System.IO.Path.GetFullPath(args[1]);
        string profile = System.IO.Path.GetFullPath(args[2]);
        string output = System.IO.Path.GetFullPath(args[3]);
        Directory.CreateDirectory(output);
        string pvfHash = Hash(pvf);
        string profileHash = Hash(profile);
        string sidecar = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(pvf)!, "sk.dat");
        string sidecarHash = Hash(sidecar);
        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var index = provider.ReadCommerceIndex("stackable");
        var resources = new CommerceResourceTexts(provider);
        var templates = new LocalPvfItemTemplates(provider);
        var expertise = new LocalExpertJobCatalog(provider);
        var workshop = new LocalClient110WorkshopCatalog(provider, new LocalPvfItemTemplates(provider), expertise,
            new LocalEquipmentCraftCatalog(provider));
        var disguises = new LocalDisguiseCatalog(provider);
        var transformations = new LocalPetEvolutionCatalog(provider);
        var communicator = new LocalQuestCatalog(provider);
        var rows = new List<Row>(index.Entries.Count);
        var catalogErrors = new List<string>();
        try { communicator.Prepare([12122, 12123, 13595]); }
        catch (Exception error) when (IsResourceError(error)) { catalogErrors.Add("Communicator: " + error.Message); }
        try { expertise.Prepare(); }
        catch (Exception error) when (IsResourceError(error)) { catalogErrors.Add("ExpertJob: " + error.Message); }
        try { disguises.Prepare(); }
        catch (Exception error) when (IsResourceError(error)) { catalogErrors.Add("Disguise: " + error.Message); }

        foreach (var (id, path) in index.Entries.OrderBy(pair => pair.Key))
        {
            var row = new Row(id, path);
            rows.Add(row);
            try
            {
                string text = resources.Text(path);
                var script = new GiftResourceScript(text);
                string Field(string name) => string.Join(" | ", script.Fields.Where(f => f.Name == name).Select(f => Collapse(f.Value)));
                row.Type = Field("stackable type");
                row.Action = Field("action type");
                row.Places = Field("action usable place");
                row.Lifetime = string.Join("; ", script.Fields.Where(f => f.Name is "expiration date" or "usable period"
                    or "daily delete item" or "weekly delete item" or "fatiguetime monthly delete")
                    .Select(f => "[" + f.Name + "] " + Collapse(f.Value)));
                string rawName = Field("name");
                try { row.Name = rawName.Length == 0 ? "" : resources.LocalizedText(rawName); }
                catch (Exception error) when (IsResourceError(error)) { row.Name = rawName; }
                row.Intent = Classify(row, script);
            }
            catch (Exception error) when (IsResourceError(error))
            {
                row.Intent = "resource-read-error";
                row.Reasons.Add(error.Message);
            }
        }
        Console.WriteLine($"Read {rows.Count} distinct stackable IDs from {index.SourcePath}");
        foreach (var batch in rows.Where(row => row.Intent != "resource-read-error" && row.Id is > 0 and <= uint.MaxValue).Chunk(1024))
        {
            try { templates.Prepare(batch.Select(row => (uint)row.Id)); }
            catch (Exception error) when (IsResourceError(error))
            {
                foreach (var row in batch)
                {
                    try { templates.Prepare([(uint)row.Id]); }
                    catch (Exception singleError) when (IsResourceError(singleError)) { row.Reasons.Add("Template: " + singleError.Message); }
                }
            }
        }
        foreach (var row in rows.Where(row => row.Intent != "resource-read-error" && row.Id is > 0 and <= uint.MaxValue))
        {
            uint id = (uint)row.Id;
            try
            {
                var template = templates.Get(id);
                row.OrdinaryTemplate = template is { Kind: LocalItemKind.Stackable };
                if (template is { Kind: not LocalItemKind.Stackable })
                    row.Reasons.Add("Template: the equipment index takes precedence for this ID");
                if (templates.GetPotion(id) is {} potion)
                    row.Routes.Add(potion switch
                    {
                        { WatcherGaugeAward: > 0 } => "C507/watcher-gauge",
                        { ArbitratorGaugeAward: > 0 } => "C507/arbitrator-gauge",
                        { StormWrathWeeklyReset: true } => "C507/storm-wrath-reset",
                        { Client110ClientEffect: true } => "C44/client-effect",
                        _ => "C44/potion"
                    });
                else if (row.Type.StartsWith("`[waste]`", StringComparison.Ordinal) && row.OrdinaryTemplate)
                {
                    try { LocalPvfPotionCatalog.Parse(template!, resources.Text(row.Path), isClient110: true); }
                    catch (InvalidDataException error) { row.Reasons.Add("Potion: " + error.Message); }
                }
                if (id == 10312154 && communicator.Get(12122) is { } quest
                    && LocalCommunicatorRules.Supported(quest) && LocalCommunicatorRules.Client110UseOnly(quest)
                    && quest.CommunicatorTarget is { } target && target.ItemHash == template?.ResourceHash)
                    row.Routes.Add("C507/communicator");
                if (row.Action.Contains("[change creature]", StringComparison.Ordinal)
                    || row.Action.Contains("[item change]", StringComparison.Ordinal))
                {
                    if (transformations.IsCandidate(id))
                        row.Routes.Add("transformation-source");
                    else
                        row.Reasons.Add("Transformation: source not recognized or not deterministic");
                }
                if (templates.GetExperienceItem(id) is not null) row.Routes.Add("C44/experience");
                if (templates.GetFatigueItem(id) is not null) row.Routes.Add("C507/fatigue");
                if (templates.GetLevelTicket(id) is not null) row.Routes.Add("level-ticket");
                if (templates.Teleports.Get(id) is not null) row.Routes.Add("teleport");
                if (expertise.FindRecipe(id) is not null) row.Routes.Add("C44/recipe");
                if (row.Type == "`[recipe]` 1")
                {
                    try
                    {
                        workshop.ReadRecipe(id);
                        row.Routes.Add("C25/recipe");
                    }
                    catch (Exception error) when (IsResourceError(error)) { row.Reasons.Add("C25: " + error.Message); }
                }
                if (expertise.UnsupportedRecipes.TryGetValue(id, out var recipeError)) row.Reasons.Add("Recipe: " + recipeError);
                if (expertise.DisabledRecipes.Contains(id)) row.Reasons.Add("Recipe: disabled by PVF");
                if (expertise.FindCard(id) is not null) row.Routes.Add("expert-job/card");
                if (row.Type.Contains("disguise]", StringComparison.Ordinal) && disguises.Find(id) is not null)
                    row.Routes.Add("C44/disguise");
            }
            catch (Exception error) when (IsResourceError(error)) { row.Reasons.Add("Catalog: " + error.Message); }
        }
        Console.WriteLine("Finished the item and expert-job catalog checks");
        var lotteryRows = rows.Where(row => row.Type.StartsWith("`[upgradable legacy]`", StringComparison.Ordinal)
            && row.Id is > 0 and <= uint.MaxValue).ToArray();
        var lotteries = new LocalPvfLotteryCatalog(provider);
        try { lotteries.Prepare(lotteryRows.Select(row => (uint)row.Id)); }
        catch (Exception error) when (IsResourceError(error)) { catalogErrors.Add("Lottery: " + error.Message); }
        foreach (var row in lotteryRows)
        {
            if (lotteries.Definitions.TryGetValue((uint)row.Id, out var lottery))
            {
                row.Routes.Add("lottery");
                CheckGiftRewards(row, lottery.Gift);
            }
            if (lotteries.Unavailable.TryGetValue((uint)row.Id, out var error)) row.Reasons.Add("Lottery: " + error);
        }
        var randomRows = rows.Where(row => row.Type.StartsWith("`[random upgradable legacy]`", StringComparison.Ordinal)
            && row.Id is > 0 and <= uint.MaxValue).ToArray();
        var randomBoxes = new LocalPvfRandomBoxCatalog(provider);
        try { randomBoxes.Prepare(randomRows.Select(row => (uint)row.Id)); }
        catch (Exception error) when (IsResourceError(error)) { catalogErrors.Add("RandomBox: " + error.Message); }
        foreach (var row in randomRows)
        {
            if (randomBoxes.FindRandomBox((uint)row.Id) is not null) row.Routes.Add("random-box");
            if (randomBoxes.Unavailable.TryGetValue((uint)row.Id, out var error)) row.Reasons.Add("RandomBox: " + error);
        }
        var giftRows = rows.Where(row => row.Intent == "gift-or-ticket" && row.Id is > 0 and <= uint.MaxValue).ToArray();
        if (skipGifts)
            foreach (var row in giftRows) row.GiftCheckNotRun = true;
        Console.WriteLine(skipGifts ? $"Skipped checking {giftRows.Length} gift and ticket candidates"
            : $"Checking {giftRows.Length} gift and ticket candidates");
        int checkedGifts = 0, isolatedRetries = 0;
        foreach (var batch in (skipGifts ? Array.Empty<Row>() : giftRows).Chunk(512))
        {
            var shared = new LocalPvfGiftBoxCatalog(resources);
            bool batchFailed = false;
            try { shared.Prepare(batch.Select(row => (uint)row.Id)); }
            catch (Exception error) when (IsResourceError(error)) { batchFailed = true; }
            foreach (var row in batch)
            {
                uint id = (uint)row.Id;
                var gifts = shared;
                // An earlier root can exhaust the aggregate template budget even when the next box is valid.
                if (batchFailed || shared.UnavailableReasons.TryGetValue(id, out var reason)
                    && reason.Contains("budget", StringComparison.OrdinalIgnoreCase))
                {
                    isolatedRetries++;
                    gifts = new LocalPvfGiftBoxCatalog(resources);
                    try { gifts.Prepare([id]); }
                    catch (Exception singleError) when (IsResourceError(singleError))
                    {
                        row.Reasons.Add("Gift: " + singleError.Message);
                        continue;
                    }
                }
                if (gifts.Get(id) is {} gift)
                {
                    row.Routes.Add($"C{gift.RequestOpcode}/gift-box");
                    CheckGiftRewards(row, gift);
                    foreach (uint material in gift.Materials.Where(item => !gifts.Templates.ContainsKey(item.TemplateId))
                        .Select(item => item.TemplateId).Distinct())
                    {
                        row.IncompleteDefinition = true;
                        row.Reasons.Add("Gift material: no prepared template for " + material);
                    }
                }
                if (gifts.Tickets.ContainsKey(id)) row.Routes.Add("C507/quest-ticket");
                if (gifts.GetLevelCapsule(id) is not null) row.Routes.Add("C507/level-capsule");
                if (gifts.GetClassTicket(id) is not null) row.Routes.Add("class-ticket");
                if (gifts.UnavailableReasons.TryGetValue(id, out var error)) row.Reasons.Add("Gift: " + error);
            }
            checkedGifts += batch.Length;
            Console.WriteLine($"Checked {checkedGifts}/{giftRows.Length} gift and ticket candidates");
        }
        if (Hash(pvf) != pvfHash || Hash(profile) != profileHash || Hash(sidecar) != sidecarHash)
            throw new InvalidDataException("PVF, profile or sk.dat changed during the audit");
        using (var writer = new StreamWriter(System.IO.Path.Combine(output, "stackables.tsv"), false, new UTF8Encoding(true)))
        {
            writer.WriteLine("id\tpath\tname\tpvf_type\tpvf_action\tpvf_places\tpvf_lifetime\tintent\tordinary_template\tprepared_routes\tstatus\treasons");
            foreach (var row in rows)
                writer.WriteLine(string.Join('\t', new[] { row.Id.ToString(CultureInfo.InvariantCulture), row.Path, row.Name,
                    row.Type, row.Action, row.Places, row.Lifetime, row.Intent, row.OrdinaryTemplate ? "yes" : "no",
                    string.Join("; ", row.Routes), Status(row), string.Join("; ", row.Reasons) }.Select(Collapse)));
        }
        var summary = new
        {
            PvfSha256 = pvfHash,
            ProfileSha256 = profileHash,
            SidecarSha256 = sidecarHash,
            IsolatedGiftRetries = isolatedRetries,
            GiftChecks = skipGifts ? "not-run" : "attempted",
            Index = index.SourcePath,
            Count = rows.Count,
            ByStatus = Count(rows.Select(Status)),
            ByIntent = Count(rows.Select(row => row.Intent)),
            ByRoute = Count(rows.SelectMany(row => row.Routes)),
            ByType = Count(rows.Select(row => row.Type)),
            ByActionFamily = Count(rows.Select(row => row.Action.Split('`').ElementAtOrDefault(1) ?? row.Action)),
            CandidateReasons = Count(rows.Where(row => row.IncompleteDefinition || Status(row) == "candidate-without-prepared-route")
                .SelectMany(row => row.Reasons)),
            UnverifiedByAction = Count(rows.Where(row => Status(row) == "candidate-without-prepared-route").Select(row => row.Action)),
            CatalogErrors = catalogErrors
        };
        File.WriteAllText(System.IO.Path.Combine(output, "summary.json"),
            JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private static string Classify(Row row, GiftResourceScript script)
    {
        string type = row.Type.Split('`').ElementAtOrDefault(1) ?? "";
        if (type.StartsWith("[booster", StringComparison.Ordinal) || type is "[usable cera package]"
            || row.Action.Contains("quest clear]", StringComparison.Ordinal)
            || row.Action.Contains("[clear quest]", StringComparison.Ordinal)
            || row.Action.Contains("awaken clear]", StringComparison.Ordinal)
            || row.Action.Contains("[class change]", StringComparison.Ordinal)
            || LocalLevel100CapsuleResources.IsCandidate(row.Action, isClient110: true))
            return "gift-or-ticket";
        if (type is "[upgradable legacy]" or "[random upgradable legacy]")
            return "box-or-lottery";
        if (type is "[recipe]" || script.Fields.Any(field => field.Name is "recipe index" or "expert job level"))
            return "recipe";
        if (type is "[enchant waste]" or "[auto enchant]") return "special-target";
        if (type is "[waste]" or "[unlimited waste]" or "[expert town potion]" or "[town status potion]" or "[teleport potion]" or "[disguise]" or "[random disguise]"
            || script.Fields.Any(field => field.Name is "hp recovery" or "mp recovery" or "increase status type")
            || row.Action.Contains("[add fatigue]", StringComparison.Ordinal)
            || row.Action.Contains("[level up ticket]", StringComparison.Ordinal))
            return "direct-use";
        if (type is "[material]" or "[material expert job]" or "[quest]" or "[avatar emblem]" or "[rune]" or "[enchant]" or "[monster card]"
            || row.Path.Contains("/material/", StringComparison.OrdinalIgnoreCase)
            || row.Path.Contains("/monster_card/", StringComparison.OrdinalIgnoreCase))
            return row.Action.Length == 0 ? "material-or-passive" : "special-target";
        return row.Action.Length != 0 ? "special-target" : "unclassified";
    }

    private static string Status(Row row) => row.Intent == "resource-read-error" ? row.Intent
        : row.GiftCheckNotRun ? "gift-check-not-run"
        : row.IncompleteDefinition ? "definition-incomplete"
        : row.Routes.Count != 0 ? "definition-prepared"
        : row.Intent is "direct-use" or "gift-or-ticket" or "box-or-lottery" or "recipe" ? "candidate-without-prepared-route"
        : row.Intent == "material-or-passive" ? "material-or-passive" : "special-route-unverified";

    private static void CheckGiftRewards(Row row, LocalGiftBoxDefinition gift)
    {
        var reasons = new HashSet<string>(StringComparer.Ordinal);
        void CheckReward(LocalGiftBoxReward reward)
        {
            if (reward.UnavailableReason is {} reason)
                reasons.Add($"{reward.TemplateId}: {reason}");
            else if (reward.Template is null && reward.SpecialProduct is null && reward.Wallet is null)
                reasons.Add($"{reward.TemplateId}: no prepared reward");
        }
        foreach (var category in gift.Categories)
        {
            if (category.UnavailableReason is {} reason) reasons.Add(reason);
            foreach (var reward in category.Rewards) CheckReward(reward);
        }
        foreach (var pool in gift.RandomPools)
        {
            if (pool.UnavailableReason is {} reason) reasons.Add(reason);
            foreach (var entry in pool.Entries)
                if (entry.Weight != 0) CheckReward(entry.Reward);
        }
        if (gift.Usage is {} usage)
            foreach (var threshold in usage.AccumulatedRewards)
                foreach (var reward in threshold.Rewards) CheckReward(reward);
        if (reasons.Count == 0) return;
        row.IncompleteDefinition = true;
        row.Reasons.Add($"Gift rewards: {reasons.Count} distinct gaps, first {Math.Min(12, reasons.Count)} shown");
        row.Reasons.AddRange(reasons.Order(StringComparer.Ordinal).Take(12));
    }

    private static string Collapse(string value) => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static bool IsResourceError(Exception error) => error is IOException or InvalidDataException or FormatException or OverflowException;
    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }
    private static Dictionary<string, int> Count(IEnumerable<string> items) => items
        .GroupBy(value => value, StringComparer.Ordinal)
        .OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
}
