using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class Client110GrowthSupportCatalog
{
    public const string Levelup368Path = "event/levelupandspecevent.evt";
    public const string SongOfBlade851Path = "live/event/chn/2023/0420_april_specup/april_specup.evt";
    public const string Roadmap619Path = "live/event/chn/2023/0420_april_specup/april_specup_roadmap.evt";

    public static Client110GrowthSupportCatalogData Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
    {
        ArgumentNullException.ThrowIfNull(pvf);
        ArgumentNullException.ThrowIfNull(templates);

        var levelup = TryReadText(pvf, Levelup368Path) is { } lText ? ParseLevelup368(lText) : null;
        var song = TryReadText(pvf, SongOfBlade851Path) is { } sText ? ParseSongOfBlade851(sText) : null;
        var roadmap = TryReadText(pvf, Roadmap619Path) is { } rText ? ParseRoadmap619(rText) : null;

        var rewardIds = new HashSet<uint>();
        if (levelup is not null)
        {
            if (levelup.FirstLoginReward is { } first) rewardIds.Add(first.TemplateId);
            foreach (var t in levelup.LevelRewards) rewardIds.Add(t.Reward.TemplateId);
        }
        if (song is not null)
        {
            foreach (var m in song.Missions)
            {
                rewardIds.Add(m.NormalReward.TemplateId);
                rewardIds.Add(m.BladeReward.TemplateId);
            }
        }
        if (roadmap is not null)
        {
            if (roadmap.PayItemId > 0) rewardIds.Add(roadmap.PayItemId);
            foreach (var n in roadmap.Nodes) rewardIds.Add(n.Reward.TemplateId);
        }

        var map = ImmutableDictionary.CreateBuilder<uint, LocalItemTemplate>();
        if (rewardIds.Count > 0)
        {
            templates.Prepare(rewardIds);
            foreach (uint id in rewardIds)
            {
                if (templates.Get(id) is { } tpl)
                    map[id] = tpl;
            }
        }

        return new Client110GrowthSupportCatalogData(levelup, song, roadmap, map.ToImmutable());
    }

    public static Client110Levelup368Config ParseLevelup368(string text)
    {
        Client110GrowthRewardGrant? firstLogin = null;
        var firstBlock = ReadBlock(text, "first login reward");
        if (!string.IsNullOrWhiteSpace(firstBlock))
        {
            var m = Regex.Match(firstBlock, @"(\d+)\s+(\d+)", RegexOptions.CultureInvariant);
            if (m.Success
                && uint.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint tid)
                && uint.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint cnt)
                && tid > 0 && cnt > 0)
            {
                firstLogin = new Client110GrowthRewardGrant(tid, cnt);
            }
        }

        var tiers = ImmutableArray.CreateBuilder<Client110Levelup368Tier>();
        var levelBlock = ReadBlock(text, "levelup reward");
        if (!string.IsNullOrWhiteSpace(levelBlock))
        {
            foreach (Match m in Regex.Matches(levelBlock, @"(\d+)\s+(\d+)\s+(\d+)\s+`[^`]*`\s+`[^`]*`", RegexOptions.CultureInvariant))
            {
                if (short.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out short reqLv)
                    && uint.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint tid)
                    && uint.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint cnt)
                    && reqLv > 0 && tid > 0 && cnt > 0)
                {
                    tiers.Add(new Client110Levelup368Tier(reqLv, new Client110GrowthRewardGrant(tid, cnt)));
                }
            }
        }

        short minLv = 1, maxLv = 110;
        var regBlock = ReadBlock(text, "registable level");
        if (!string.IsNullOrWhiteSpace(regBlock))
        {
            var nums = ReadInts(regBlock);
            if (nums.Length > 0)
            {
                minLv = (short)Math.Clamp(nums.Min(), 1, 110);
                maxLv = (short)Math.Clamp(nums.Max(), minLv, 110);
            }
        }

        return new Client110Levelup368Config(firstLogin, tiers.OrderBy(t => t.RequiredLevel).ToImmutableArray(), minLv, maxLv);
    }

    public static Client110SongOfBlade851Config ParseSongOfBlade851(string text)
    {
        int maxChars = Math.Clamp(ReadSingleInt(text, "limit charac count", 2), 1, 8);
        short minLv = 1, maxLv = 110;
        var selLv = ReadLineInts(text, "limit select level");
        if (selLv.Length >= 2)
        {
            minLv = (short)Math.Clamp(selLv[0], 1, 110);
            maxLv = (short)Math.Clamp(selLv[1], minLv, 110);
        }
        short rewardLv = (short)Math.Clamp(ReadSingleInt(text, "limit reward level", 110), 1, 110);

        // 国服利剑出鞘的 [buffer charac info] 是 (job, growType)，与一般活动角色分栏。
        var bladeJobs = ImmutableHashSet.CreateBuilder<Client110BladeJobGrow>();
        var pairs = ReadInts(ReadBlock(text, "buffer charac info"));
        for (int i = 0; i + 1 < pairs.Length; i += 2)
        {
            if (pairs[i] is >= 0 and <= 255 && pairs[i + 1] is >= 0 and <= 255)
                bladeJobs.Add(new((byte)pairs[i], (byte)pairs[i + 1]));
        }

        var missions = ImmutableArray.CreateBuilder<Client110SongOfBladeMissionConfig>();
        foreach (Match m in Regex.Matches(text, @"(?is)\[mission\](.*?)\[/mission\]", RegexOptions.CultureInvariant))
        {
            string b = m.Groups[1].Value;
            int category = ReadSingleInt(b, "category", 2);
            int index = ReadSingleInt(b, "index", -1);
            if (index < 0 || index >= 100) continue;

            string title = ReadQuotedString(b, "text") ?? "";
            string missionType = ReadQuotedString(b, "mission type") ?? "";
            var reqBlock = ReadBlock(b, "require conditions");
            var reqs = string.IsNullOrWhiteSpace(reqBlock) ? ImmutableArray<int>.Empty : [.. ReadInts(reqBlock)];

            var achBlock = ReadBlock(b, "achieve info");
            var achNums = string.IsNullOrWhiteSpace(achBlock) ? [] : ReadInts(achBlock);
            // [achieve info]: goalCount exp normalItem normalCount [bladeItem bladeCount]
            if (achNums.Length < 4) continue;
            int goal = Math.Max(1, achNums[0]);
            uint normalItem = (uint)Math.Max(0, achNums[2]);
            uint normalCount = (uint)Math.Max(1, achNums[3]);
            uint bladeItem = achNums.Length >= 6 ? (uint)Math.Max(0, achNums[4]) : normalItem;
            uint bladeCount = achNums.Length >= 6 ? (uint)Math.Max(1, achNums[5]) : normalCount;
            if (normalItem == 0) continue;

            missions.Add(new Client110SongOfBladeMissionConfig(
                index,
                category,
                missionType,
                reqs,
                goal,
                new Client110GrowthRewardGrant(normalItem, normalCount),
                new Client110GrowthRewardGrant(bladeItem == 0 ? normalItem : bladeItem, bladeCount),
                title));
        }

        return new Client110SongOfBlade851Config(
            maxChars, minLv, maxLv, rewardLv, bladeJobs.ToImmutable(),
            missions.OrderBy(x => x.Index).ToImmutableArray());
    }

    public static Client110Roadmap619Config ParseRoadmap619(string text)
    {
        uint payItem = (uint)Math.Max(0, ReadSingleInt(text, "pay item index", 490033894));
        var nodes = ImmutableArray.CreateBuilder<Client110Roadmap619NodeConfig>();
        foreach (Match m in Regex.Matches(text, @"(?is)\[info\](.*?)\[/info\]", RegexOptions.CultureInvariant))
        {
            string b = m.Groups[1].Value;
            int index = ReadSingleInt(b, "index", -1);
            if (index < 0 || index >= 64) continue;
            int limit = ReadSingleInt(b, "limit count", 0);
            uint price = (uint)Math.Max(0, ReadSingleInt(b, "price", 0));
            var prevBlock = ReadBlock(b, "prev index list");
            var prevs = string.IsNullOrWhiteSpace(prevBlock) ? ImmutableArray<int>.Empty : [.. ReadInts(prevBlock)];
            var rewBlock = ReadBlock(b, "reward info");
            var rewNums = string.IsNullOrWhiteSpace(rewBlock) ? [] : ReadInts(rewBlock);
            if (rewNums.Length < 2 || rewNums[0] <= 0 || rewNums[1] <= 0) continue;
            bool bladeDouble = ReadSingleInt(b, "buffer double reward", 0) != 0;

            nodes.Add(new Client110Roadmap619NodeConfig(
                index,
                limit,
                price,
                prevs,
                new Client110GrowthRewardGrant((uint)rewNums[0], (uint)rewNums[1]),
                bladeDouble));
        }

        return new Client110Roadmap619Config(payItem, nodes.OrderBy(n => n.Index).ToImmutableArray());
    }

    private static string? TryReadText(PvfResourceProvider pvf, string path)
    {
        try { return pvf.ReadText(path, pvf.BudgetPolicy.MaxScriptBytes); }
        catch (FileNotFoundException) { return null; }
        catch (InvalidDataException) { return null; }
    }

    private static string ReadBlock(string text, string tag)
    {
        var m = Regex.Match(text, $@"(?is)\[{Regex.Escape(tag)}\](.*?)\[/{Regex.Escape(tag)}\]", RegexOptions.CultureInvariant);
        return m.Success ? m.Groups[1].Value : "";
    }

    private static int ReadSingleInt(string text, string tag, int fallback)
    {
        var m = Regex.Match(text, $@"(?is)\[{Regex.Escape(tag)}\]\s*(-?\d+)", RegexOptions.CultureInvariant);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;
    }

    private static int[] ReadLineInts(string text, string tag)
    {
        var m = Regex.Match(text, $@"(?is)\[{Regex.Escape(tag)}\]\s*([^\r\n\[]+)", RegexOptions.CultureInvariant);
        return m.Success ? ReadInts(m.Groups[1].Value) : [];
    }

    private static string? ReadQuotedString(string text, string tag)
    {
        var m = Regex.Match(text, $@"(?is)\[{Regex.Escape(tag)}\]\s*`([^`]*)`", RegexOptions.CultureInvariant);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static int[] ReadInts(string text)
    {
        var matches = Regex.Matches(text, @"-?\d+", RegexOptions.CultureInvariant);
        var arr = new int[matches.Count];
        for (int i = 0; i < matches.Count; i++)
            arr[i] = int.Parse(matches[i].Value, NumberStyles.Integer, CultureInfo.InvariantCulture);
        return arr;
    }
}
