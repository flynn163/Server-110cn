using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>预先加载虚拟物品对应的装备组，结算时无需再读取 PVF。</summary>
internal sealed class Client110VirtualItemResolver
{
    private static readonly string[] Jobs = ["SWORDMAN","FIGHTER","GUNNER","MAGE","PRIEST","AT GUNNER","THIEF",
        "AT FIGHTER","AT MAGE","DEMONIC SWORDMAN","CREATOR MAGE","AT SWORDMAN","KNIGHT","DEMONIC LANCER","AT PRIEST","GUN BLADER","ARCHER"];
    private sealed record Group(uint CommonRate, uint SpecialtyRate, LocalGiftBoxRandomEntry[] All,
        LocalGiftBoxRandomEntry[] Common, Dictionary<(int,int), LocalGiftBoxRandomEntry[]> Specialty);
    private readonly Dictionary<uint, Group> _virtual = new();

    internal Client110VirtualItemResolver(CommerceResourceTexts resources, IEnumerable<uint> ids, HashSet<uint> leaves)
    {
        var roots = new Dictionary<uint,uint>();
        foreach (uint id in ids.Distinct())
        {
            if (resources.TryResolve("stackable", id) is not { } path)
            {
                leaves.Add(id);
                continue;
            }
            var script = new GiftResourceScript(resources.Text(path));
            if (!script.Section("stackable type").Contains("[virtual]", StringComparison.Ordinal))
            {
                leaves.Add(id);
                continue;
            }
            // 开战的 6000、6001 组没有立即开启标签。翻牌直接结算，以虚拟类型、掉落组和占位池共同识别。
            if (!uint.TryParse(script.Section("smart drop group id"), out uint group)
                || GiftResourceScript.Integers(script.Section("etc")) is not [1,490000001, > 0,1])
                throw new InvalidDataException($"Unsupported virtual equipment reward {id}");
            roots.Add(id, group);
        }
        if (roots.Count == 0) return;

        var jobs = new Dictionary<uint,(int,int)>();
        var grows = new int[Jobs.Length];
        foreach (Match m in Regex.Matches(resources.Text("etc/smartdropjobexpand.etc"),
            @"\[([A-Z ]+)\]\s*\[([A-Z ]+)\]\s*\[ITEM\]([\s\S]*?)\[/ITEM\]"))
        {
            int job = Array.IndexOf(Jobs, m.Groups[1].Value);
            if (job < 0) throw new InvalidDataException($"Unknown smart drop job {m.Groups[1].Value}");
            int grow = ++grows[job];
            foreach (Match weapon in Regex.Matches(m.Groups[3].Value, @"\[WEAPON\]\s*\[[^\]]+\]\s+1\s+(\d+)"))
                jobs.Add(uint.Parse(weapon.Groups[1].Value), (job, grow));
        }
        if (jobs.Count == 0) throw new InvalidDataException("Empty smart drop job expansion");
        var groups = new Dictionary<uint,Group>();
        foreach (string block in LocalGameplayResourceText.Blocks(resources.Text("etc/dungeondroptablebygroup.etc"), "table"))
        {
            uint group = uint.Parse(LocalGameplayResourceText.Section(block, "group").Trim());
            if (!roots.ContainsValue(group)) continue;
            var rates = GiftResourceScript.Integers(LocalGameplayResourceText.Section(block, "creation rate"));
            var pairs = GiftResourceScript.Integers(LocalGameplayResourceText.Section(block, "smart drop item"));
            if (rates.Length != 2 || (ulong)rates[0]+rates[1] > uint.MaxValue || pairs.Length % 2 != 0)
                throw new InvalidDataException($"Invalid smart group {group}");
            var entries = new List<LocalGiftBoxRandomEntry>();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                if (pairs[i+1] == 0) continue;
                if (resources.TryResolve("equipment", pairs[i]) is null)
                    throw new InvalidDataException($"Missing smart equipment {pairs[i]} in group {group}");
                leaves.Add(pairs[i]);
                entries.Add(new(pairs[i+1], new(pairs[i], 1, null)));
            }
            if (entries.Count == 0 || entries.Sum(e => (long)e.Weight) > uint.MaxValue)
                throw new InvalidDataException($"Invalid smart weights in group {group}");
            var common = entries.Where(e => !jobs.ContainsKey(e.Reward.TemplateId)).ToArray();
            var specialty = entries.Where(e => jobs.ContainsKey(e.Reward.TemplateId)).GroupBy(e => jobs[e.Reward.TemplateId])
                .ToDictionary(g => g.Key, g => g.ToArray());
            groups.Add(group, new(rates[0], rates[1], entries.ToArray(), common, specialty));
        }
        foreach (var (id, group) in roots)
            _virtual.Add(id, groups.TryGetValue(group, out var pool) ? pool
                : throw new InvalidDataException($"Missing smart group {group} for virtual reward {id}"));
    }

    internal bool IsVirtual(uint id) => _virtual.ContainsKey(id);

    internal LocalGiftBoxReward Resolve(LocalGiftBoxReward item, byte job, byte grow, Func<uint,uint> draw)
    {
        if (!_virtual.TryGetValue(item.TemplateId, out var group)) return item;
        var pool = group.All;
        // 本服将第二项生成权重用于当前转职的专属武器。
        // 未匹配转职、缺少通用候选或专属权重为零时，按全组条目权重抽取。
        int advancement = job is 9 or 10 ? 1 : grow & 15;
        if (group.SpecialtyRate > 0 && group.Common.Length > 0
            && group.Specialty.TryGetValue((job, advancement), out var preferred))
            pool = draw(group.CommonRate + group.SpecialtyRate) < group.CommonRate ? group.Common : preferred;
        return Pick(pool, draw) with { OptionLevelRule = item.OptionLevelRule };
    }

    internal static LocalGiftBoxReward Pick(IEnumerable<LocalGiftBoxRandomEntry> pool, Func<uint,uint> draw)
    {
        ulong roll = draw(checked((uint)pool.Sum(e => (long)e.Weight)));
        foreach (var entry in pool)
        {
            if (roll < entry.Weight) return entry.Reward;
            roll -= entry.Weight;
        }
        throw new InvalidDataException("Reward roll outside pool");
    }
}
