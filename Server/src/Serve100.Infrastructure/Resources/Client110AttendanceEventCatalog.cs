using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class Client110AttendanceEventCatalog
{
    public const string DailyAttendance2370Path = "event/chn_event/chn_dailyattendanceanytimeevent.evt";
    public const string HoneyTime313Path = "event/honeytime.evt";
    public const string WeeklyAttendance2208Path = "event/chn_event/chn_totalattendance.evt";
    public const string PhaseCheckinFileName = "phase_checkin_110.json";

    public static Client110AttendanceEventCatalogData Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates, string? dataDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(pvf);
        ArgumentNullException.ThrowIfNull(templates);

        Client110DailyAttendanceConfig? daily = TryReadText(pvf, DailyAttendance2370Path) is { } dailyText
            ? ParseDaily2370(dailyText)
            : null;
        Client110HoneyTimeConfig? honey = TryReadText(pvf, HoneyTime313Path) is { } honeyText
            ? ParseHoneyTime313(honeyText)
            : null;
        Client110WeeklyAttendanceConfig? weekly = TryReadText(pvf, WeeklyAttendance2208Path) is { } weeklyText
            ? ParseWeekly2208(weeklyText)
            : null;
        var phaseCheckins = LoadPhaseCheckins(dataDirectory ?? Path.Combine(AppContext.BaseDirectory, "Data", "110CN"));

        var rewardIds = new HashSet<uint>();
        if (daily is not null)
        {
            foreach (var r in daily.DailyRewards) rewardIds.Add(r.TemplateId);
            foreach (var r in daily.AccumulateRewards) rewardIds.Add(r.Reward.TemplateId);
        }
        if (honey is not null)
        {
            foreach (var r in honey.DailyTiers) rewardIds.Add(r.Reward.TemplateId);
            foreach (var r in honey.PeriodTiers) rewardIds.Add(r.Reward.TemplateId);
        }
        if (weekly is not null)
        {
            foreach (var r in weekly.WeeklyRewards) rewardIds.Add(r.TemplateId);
            foreach (var r in weekly.TotalWeekRewards) rewardIds.Add(r.Reward.TemplateId);
            if (weekly.SpecialReward is { } special) rewardIds.Add(special.TemplateId);
        }
        foreach (var cfg in phaseCheckins.Values)
        {
            foreach (var r in cfg.DailyRewards) rewardIds.Add(r.TemplateId);
            foreach (var ms in cfg.Milestones) rewardIds.Add(ms.Reward.TemplateId);
        }

        var map = ImmutableDictionary.CreateBuilder<uint, LocalItemTemplate>();
        var cargoVouchers = Client110AttendanceEventCatalogData.DefaultAccountCargoUpgradeVouchers.ToBuilder();
        var fatigueMileageItems = Client110AttendanceEventCatalogData.DefaultFatigueMileageItems.ToBuilder();

        if (rewardIds.Count > 0)
        {
            templates.Prepare(rewardIds);
            foreach (uint id in rewardIds)
            {
                if (templates.Get(id) is { } tpl)
                    map[id] = tpl;
            }
        }

        var resources = new CommerceResourceTexts(pvf);
        IReadOnlyDictionary<long, string> stackableIndex = resources.OptionalIndex("stackable");
        foreach (uint id in rewardIds)
        {
            if (!stackableIndex.TryGetValue(id, out string? relPath))
                continue;
            string? stkText = TryReadText(pvf, relPath);
            if (string.IsNullOrEmpty(stkText))
                continue;
            if (IsAccountCargoUpgradeScript(stkText))
                cargoVouchers.Add(id);
            if (TryParseFatigueMileageScript(stkText, out uint pts))
                fatigueMileageItems[id] = pts;
        }

        return new Client110AttendanceEventCatalogData(daily, honey, weekly, map.ToImmutable())
        {
            AccountCargoUpgradeVouchers = cargoVouchers.ToImmutable(),
            FatigueMileageItems = fatigueMileageItems.ToImmutable(),
            PhaseCheckins = phaseCheckins
        };
    }

    public static ImmutableDictionary<LocalContentPhase, Client110PhaseCheckinConfig> LoadPhaseCheckins(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return ImmutableDictionary<LocalContentPhase, Client110PhaseCheckinConfig>.Empty;
        string path = Path.Combine(directory, PhaseCheckinFileName);
        if (!File.Exists(path))
            return ImmutableDictionary<LocalContentPhase, Client110PhaseCheckinConfig>.Empty;
        return ParsePhaseCheckins(File.ReadAllText(path));
    }

    public static ImmutableDictionary<LocalContentPhase, Client110PhaseCheckinConfig> ParsePhaseCheckins(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return ImmutableDictionary<LocalContentPhase, Client110PhaseCheckinConfig>.Empty;
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("phases", out var phasesEl) || phasesEl.ValueKind != JsonValueKind.Object)
            return ImmutableDictionary<LocalContentPhase, Client110PhaseCheckinConfig>.Empty;

        var builder = ImmutableDictionary.CreateBuilder<LocalContentPhase, Client110PhaseCheckinConfig>();
        foreach (var prop in phasesEl.EnumerateObject())
        {
            var phase = LocalContentPhaseRules.Parse(prop.Name);
            var obj = prop.Value;
            string title = obj.TryGetProperty("title", out var titleEl) && titleEl.ValueKind == JsonValueKind.String
                ? titleEl.GetString() ?? LocalContentPhaseRules.DisplayName(phase)
                : LocalContentPhaseRules.DisplayName(phase);

            var daily = ImmutableArray.CreateBuilder<Client110EventRewardGrant>();
            if (obj.TryGetProperty("dailyRewards", out var dailyEl) && dailyEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in dailyEl.EnumerateArray())
                {
                    uint tid = row.GetProperty("templateId").GetUInt32();
                    uint cnt = row.GetProperty("count").GetUInt32();
                    if (tid > 0 && cnt > 0)
                        daily.Add(new Client110EventRewardGrant(tid, cnt));
                }
            }

            var milestones = ImmutableArray.CreateBuilder<Client110DailyAccumulateReward>();
            if (obj.TryGetProperty("milestones", out var msEl) && msEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in msEl.EnumerateArray())
                {
                    int reqDays = row.GetProperty("requiredDays").GetInt32();
                    uint tid = row.GetProperty("templateId").GetUInt32();
                    uint cnt = row.GetProperty("count").GetUInt32();
                    if (reqDays > 0 && tid > 0 && cnt > 0)
                        milestones.Add(new Client110DailyAccumulateReward(reqDays, new(tid, cnt)));
                }
            }

            if (daily.Count > 0)
            {
                builder[phase] = new Client110PhaseCheckinConfig(
                    title,
                    daily.ToImmutable(),
                    milestones.OrderBy(m => m.RequiredDays).ToImmutableArray());
            }
        }
        return builder.ToImmutable();
    }

    public static bool IsAccountCargoUpgradeScript(string stkText)
        => !string.IsNullOrEmpty(stkText)
           && Regex.IsMatch(stkText, @"\[action type\]\s*`\[upgrade account cargo\]`", RegexOptions.CultureInvariant);

    public static bool TryParseFatigueMileageScript(string stkText, out uint points)
    {
        points = 0;
        if (string.IsNullOrEmpty(stkText))
            return false;
        var match = Regex.Match(stkText, @"\[action type\]\s*`\[add fatigue mileage\]`\s+(\d+)", RegexOptions.CultureInvariant);
        return match.Success
               && uint.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out points)
               && points > 0;
    }

    public static Client110DailyAttendanceConfig ParseDaily2370(string text)
    {
        bool autoSend = ReadSingleInt(text, "auto send daily reward", 1) != 0;

        // [daily attendance reward]: dayIndex itemId count flag (4 numbers per tuple)
        var dailyNums = ExtractNumbers(Section(text, "daily attendance reward"));
        var byDay = new SortedDictionary<int, Client110EventRewardGrant>();
        for (int i = 0; i + 3 < dailyNums.Length; i += 4)
        {
            int day = checked((int)dailyNums[i]);
            uint itemId = checked((uint)dailyNums[i + 1]);
            uint count = checked((uint)dailyNums[i + 2]);
            if (day >= 0 && itemId > 0 && count > 0)
                byDay[day] = new Client110EventRewardGrant(itemId, count);
        }

        // [accumulate attendance reward]: requiredDays itemId count flag (4 numbers per tuple)
        var accNums = ExtractNumbers(Section(text, "accumulate attendance reward"));
        var accList = ImmutableArray.CreateBuilder<Client110DailyAccumulateReward>();
        for (int i = 0; i + 3 < accNums.Length; i += 4)
        {
            int reqDays = checked((int)accNums[i]);
            uint itemId = checked((uint)accNums[i + 1]);
            uint count = checked((uint)accNums[i + 2]);
            if (reqDays > 0 && itemId > 0 && count > 0)
                accList.Add(new Client110DailyAccumulateReward(reqDays, new(itemId, count)));
        }

        if (byDay.Count == 0)
            throw new InvalidDataException("Daily attendance event 2370 contains no daily rewards");

        return new Client110DailyAttendanceConfig(
            autoSend,
            byDay.Values.ToImmutableArray(),
            accList.OrderBy(r => r.RequiredDays).ToImmutableArray());
    }

    public static Client110HoneyTimeConfig ParseHoneyTime313(string text)
    {
        // [daily reward items]: group itemId count durationMs `true` `true`
        string dailyBlock = Section(text, "daily reward items");
        var dailyTiers = ImmutableArray.CreateBuilder<Client110HoneyTimeDailyTier>();
        foreach (Match m in Regex.Matches(dailyBlock, @"(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+`[^`]*`", RegexOptions.CultureInvariant))
        {
            uint itemId = uint.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            uint count = uint.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            long ms = long.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
            if (itemId > 0 && count > 0 && ms > 0)
                dailyTiers.Add(new Client110HoneyTimeDailyTier(checked((int)Math.Max(1, ms / 1000L)), new(itemId, count)));
        }

        // [period reward item]: idx itemId count requiredDays `true`
        string periodBlock = Section(text, "period reward item");
        var periodTiers = ImmutableArray.CreateBuilder<Client110HoneyTimePeriodTier>();
        foreach (Match m in Regex.Matches(periodBlock, @"(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`", RegexOptions.CultureInvariant))
        {
            uint itemId = uint.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            uint count = uint.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            int reqDays = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
            if (itemId > 0 && count > 0 && reqDays > 0)
                periodTiers.Add(new Client110HoneyTimePeriodTier(reqDays, new(itemId, count)));
        }

        if (dailyTiers.Count == 0)
            throw new InvalidDataException("HoneyTime event 313 contains no daily reward tiers");

        return new Client110HoneyTimeConfig(dailyTiers.ToImmutable(), periodTiers.ToImmutable());
    }

    public static Client110WeeklyAttendanceConfig ParseWeekly2208(string text)
    {
        int duration = Math.Clamp(ReadSingleInt(text, "event duration", 7), 1, 7);
        int maxBonus = Math.Max(0, ReadSingleInt(text, "bonus attendance count", 3));

        var condNums = ExtractNumbers(InlineSection(text, "attendance condition"));
        int reqClears = condNums.Length >= 1 ? Math.Max(1, (int)condNums[0]) : 4;
        int minLevel = condNums.Length >= 2 ? Math.Max(1, (int)condNums[1]) : 20;

        var specialNums = ExtractNumbers(InlineSection(text, "special reward"));
        Client110EventRewardGrant? special = specialNums.Length >= 2 && specialNums[0] > 0 && specialNums[1] > 0
            ? new Client110EventRewardGrant(checked((uint)specialNums[0]), checked((uint)specialNums[1]))
            : null;

        // [attendance week]: weekNum itemId count (3 numbers per tuple)
        var weekNums = ExtractNumbers(Section(text, "attendance week"));
        var byWeek = new SortedDictionary<int, Client110EventRewardGrant>();
        for (int i = 0; i + 2 < weekNums.Length; i += 3)
        {
            int wk = checked((int)weekNums[i]);
            uint itemId = checked((uint)weekNums[i + 1]);
            uint count = checked((uint)weekNums[i + 2]);
            if (wk > 0 && itemId > 0 && count > 0)
                byWeek[wk] = new Client110EventRewardGrant(itemId, count);
        }

        // [total attendance week]: requiredWeeks itemId count (3 numbers per tuple)
        var totalNums = ExtractNumbers(Section(text, "total attendance week"));
        var totals = ImmutableArray.CreateBuilder<Client110WeeklyAccumulateReward>();
        for (int i = 0; i + 2 < totalNums.Length; i += 3)
        {
            int reqWeeks = checked((int)totalNums[i]);
            uint itemId = checked((uint)totalNums[i + 1]);
            uint count = checked((uint)totalNums[i + 2]);
            if (reqWeeks > 0 && itemId > 0 && count > 0)
                totals.Add(new Client110WeeklyAccumulateReward(reqWeeks, new(itemId, count)));
        }

        if (byWeek.Count == 0)
            throw new InvalidDataException("Weekly attendance event 2208 contains no weekly rewards");

        return new Client110WeeklyAttendanceConfig(
            duration,
            reqClears,
            minLevel,
            maxBonus,
            byWeek.Values.ToImmutableArray(),
            totals.OrderBy(t => t.RequiredWeeks).ToImmutableArray(),
            special);
    }

    private static string? TryReadText(PvfResourceProvider pvf, string path)
    {
        try { return pvf.ReadText(path, 262_144); }
        catch (FileNotFoundException) { return null; }
        catch (InvalidDataException) { return null; }
    }

    private static string Section(string text, string key)
    {
        var match = Regex.Match(text, $@"(?s)\[{Regex.Escape(key)}\]\s*(.*?)\[/{Regex.Escape(key)}\]", RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private static string InlineSection(string text, string key)
    {
        string closed = Section(text, key);
        if (!string.IsNullOrWhiteSpace(closed))
            return closed;
        var match = Regex.Match(text, $@"(?m)\[{Regex.Escape(key)}\]\s*\r?\n([^\[\r\n]+)", RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private static int ReadSingleInt(string text, string key, int fallback)
    {
        var nums = ExtractNumbers(InlineSection(text, key));
        return nums.Length > 0 ? checked((int)nums[0]) : fallback;
    }

    private static long[] ExtractNumbers(string slice)
    {
        if (string.IsNullOrWhiteSpace(slice))
            return [];
        var matches = Regex.Matches(slice, @"-?\d+", RegexOptions.CultureInvariant);
        var result = new long[matches.Count];
        for (int i = 0; i < matches.Count; i++)
            result[i] = long.Parse(matches[i].Value, CultureInfo.InvariantCulture);
        return result;
    }
}
