using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public enum Client110ClearContent { Ispins, Cloister, Dusky, PreBakal, GaeBolg, Noblesse }

/// <summary>军团本按作战档位抽取，特殊副本按难度或积分档位抽取。所有档位从零开始。</summary>
public sealed class Client110ClearRewardCatalog
{
    private readonly Dictionary<(Client110ClearContent, int), LocalGiftBoxRandomEntry[]> _roots = new();
    private readonly Client110RewardBoxes _boxes;

    public Client110ClearRewardCatalog(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
    {
        var resources = new CommerceResourceTexts(pvf);
        var legion = LocalGameplayResourceText.Blocks(resources.Text(
            "contents/2022/stolenlandispins/etc/legionsystem.etc"), "legion data set");
        LoadLegion(Client110ClearContent.Ispins, "Ispins", "2022/stolenlandispins/etc/stolenlandispins", 3);
        LoadLegion(Client110ClearContent.Cloister, "Dimension Cloister", "2022/dimensioncloister/etc/myresdimensioncloister", 4);
        LoadLegion(Client110ClearContent.Dusky, "DuskyIsland", "2023/duskyisland/etc/duskyisland", 4);

        var special = LocalGameplayResourceText.Blocks(resources.Text("etc/dungeonspecialreward.etc"), "dungeon");
        LoadSpecial(Client110ClearContent.PreBakal, 100003219, 1);
        LoadSpecial(Client110ClearContent.GaeBolg, 100003325, 4);
        LoadSpecial(Client110ClearContent.Noblesse, 400001978, 3);
        _boxes = new(resources, templates, _roots.Values.SelectMany(rows => rows));

        void LoadLegion(Client110ClearContent content, string name, string path, int tiers)
        {
            var section = legion.Single(b => LocalGameplayResourceText.Section(b, "contents").Trim() == $"`{name}`");
            // 现有军团结算采用组队基础奖励，账号、网吧和通行证由独立资格控制。
            var basic = LocalGameplayResourceText.Blocks(section, "reward data")
                .Single(b => b.TrimStart().StartsWith("`party`", StringComparison.Ordinal));
            var matches = Regex.Matches(basic, @"`normal`\s+`basic`\s+(\d+)\s+(\d+)\s+(\d+)");
            Register(content, -1, matches.Select(m => Entry(uint.Parse(m.Groups[2].Value),
                uint.Parse(m.Groups[1].Value), int.Parse(m.Groups[3].Value), 0)));

            var rows = LocalGameplayResourceText.Blocks(resources.Text($"contents/{path}.etc"), "reward data")
                .Select(b => b.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .DistinctBy(parts => string.Join(" ", parts));
            foreach (var parts in rows)
            {
                if (parts.Length == 0 || parts.Length % 6 != 0)
                    throw new InvalidDataException($"军团奖励行格式异常 {name}");
                int tier = int.Parse(parts[4]) - 1;
                if (tier < 0 || tier >= tiers) throw new InvalidDataException($"军团奖励档位异常 {name}");
                var pool = new List<LocalGiftBoxRandomEntry>();
                for (int i = 0; i < parts.Length; i += 6)
                {
                    if (parts[i] != "`normal`" || int.Parse(parts[i+4]) != tier + 1)
                        throw new InvalidDataException($"军团奖励类型异常 {name}");
                    pool.Add(Entry(uint.Parse(parts[i+1]), uint.Parse(parts[i+3]),
                        int.Parse(parts[i+2]), int.Parse(parts[i+5])));
                }
                Register(content, tier, pool);
            }
            for (int i = 0; i < tiers; i++)
                if (!_roots.ContainsKey((content, i))) throw new InvalidDataException($"缺少军团奖励 {name}/{i}");
        }

        void LoadSpecial(Client110ClearContent content, int dungeon, int tiers)
        {
            var fields = LocalGameplayResourceText.Integers(special.Single(b =>
                b.TrimStart().StartsWith(dungeon.ToString() + "\t", StringComparison.Ordinal)
                || b.TrimStart().StartsWith(dungeon.ToString() + " ", StringComparison.Ordinal)));
            bool noblesse = content == Client110ClearContent.Noblesse;
            int width = noblesse ? 6 : 8;
            var pools = Enumerable.Range(0, tiers).Select(_ => new List<LocalGiftBoxRandomEntry>()).ToArray();
            for (int i = 4; i < fields.Length;)
            {
                if (i + width > fields.Length || fields[i+1] is not (0 or 1))
                    throw new InvalidDataException($"特殊副本奖励格式异常 {dungeon}");
                // 特权行多一个渠道字段，不能混进普通通关池。
                if (fields[i+1] == 1)
                {
                    i += width + 1;
                    if (i > fields.Length) throw new InvalidDataException($"特权奖励行不完整 {dungeon}");
                    continue;
                }
                int tier = noblesse ? fields[i+2] : fields[i+3];
                if (content == Client110ClearContent.GaeBolg) tier--;
                // 盖波加零档为乱入奖励，当前仅在四关全通时结算。
                if (tier >= 0 && tier < tiers)
                    pools[tier].Add(Entry(checked((uint)fields[i]), checked((uint)fields[i+width-3]),
                        fields[i+width-1], fields[i+width-2]));
                else if (content != Client110ClearContent.GaeBolg || tier != -1)
                    throw new InvalidDataException($"特殊副本奖励档位异常 {dungeon}");
                i += width;
            }
            for (int i = 0; i < tiers; i++) Register(content, i, pools[i]);
        }
    }

    private static LocalGiftBoxRandomEntry Entry(uint id, uint weight, int count, int notice)
    {
        if (id == 0 || count != 1 || notice is not (0 or 1))
            throw new InvalidDataException($"翻牌箱参数异常 {id}");
        return new(weight, new(id, 1, null) { Broadcast = notice == 1 });
    }

    private void Register(Client110ClearContent content, int tier, IEnumerable<LocalGiftBoxRandomEntry> entries)
    {
        var pool = entries.Where(e => e.Weight > 0).ToArray();
        if (pool.Length == 0 || pool.Sum(e => (long)e.Weight) > uint.MaxValue || !_roots.TryAdd((content, tier), pool))
            throw new InvalidDataException($"奖励池为空、重复或权重溢出 {content}/{tier}");
    }

    public Client110FlipItem[] Draw(Client110ClearContent content, int tier, byte job, byte grow, Func<uint,uint> draw)
    {
        Client110FlipItem[] Open(LocalGiftBoxRandomEntry[] pool)
            => _boxes.Draw(Client110VirtualItemResolver.Pick(pool, draw), job, grow, draw);
        var operation = Open(_roots[(content, tier)]);
        return _roots.TryGetValue((content, -1), out var basic) ? [.. Open(basic), .. operation] : operation;
    }
}
