using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record Client110FlipItem(uint Id, ushort Count, byte Gold, LocalClient110OptionLevelRule? Rule);

public sealed class Client110BakalFlipCatalog
{
    private readonly Dictionary<(bool Hard,bool Squad), LocalGiftBoxRandomEntry[]> _roots = new();
    private readonly Client110RewardBoxes _boxes;

    public static Client110BakalFlipCatalog Load(PvfResourceProvider pvf, LocalPvfItemTemplates templates)
        => new(new CommerceResourceTexts(pvf), templates);

    private Client110BakalFlipCatalog(CommerceResourceTexts resources, LocalPvfItemTemplates templates)
    {
        var rules = resources.Text("contents/2022/bakalraid/etc/bakal.etc");
        foreach (bool hard in new[]{false,true})
        {
            string phase = LocalGameplayResourceText.Section(rules, hard ? "RAID PHASE OF HARDMODE" : "PHASE");
            string clear = LocalGameplayResourceText.Section(phase, "CLEAR REWARD ITEM");
            foreach (bool squad in new[]{false,true})
            {
                string tag = squad ? "squad_item" : "party_card";
                int selector = hard ? 1 : squad ? -1 : 0;
                var entries = new List<LocalGiftBoxRandomEntry>();
                foreach (string row in LocalGameplayResourceText.Blocks(clear, "STATE REWARD"))
                {
                    var parts = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 0 || parts[0] != $"`{tag}`") continue;
                    if (parts.Length != 6 || int.Parse(parts[1]) != selector || parts[4] is not ("0" or "1") || parts[5] != "0")
                        throw new InvalidDataException($"Unsupported Bakal reward row {row}");
                    uint weight = uint.Parse(parts[2]);
                    if (weight == 0) continue;
                    uint id = uint.Parse(parts[3]);
                    entries.Add(new(weight, new(id,1,null){ Broadcast = parts[4]=="1" }));
                }
                if (entries.Count == 0 || entries.Sum(e => (long)e.Weight) > uint.MaxValue)
                    throw new InvalidDataException($"Invalid Bakal {tag} weights hard={hard}");
                _roots.Add((hard,squad), entries.ToArray());
            }
        }

        _boxes = new(resources, templates, _roots.Values.SelectMany(rows => rows));
    }

    public Client110FlipItem[] Draw(bool hard, bool squad, byte job, byte grow, Func<uint,uint> draw)
    {
        var root = Client110VirtualItemResolver.Pick(_roots[(hard,squad)], draw);
        return _boxes.Draw(root, job, grow, draw);
    }
}

/// <summary>统一预载翻牌箱、校验落库模板，并在抽取时保留金牌和装备词条规则。</summary>
internal sealed class Client110RewardBoxes
{
    private readonly Dictionary<uint, ImmutableArray<LocalGiftBoxRandomPool>> _boxes = new();
    private readonly Client110VirtualItemResolver _resolver;

    internal Client110RewardBoxes(CommerceResourceTexts resources, LocalPvfItemTemplates templates,
        IEnumerable<LocalGiftBoxRandomEntry> entries)
    {
        foreach (uint id in entries.Select(e => e.Reward.TemplateId).Distinct())
            _boxes.Add(id, ParseBox(resources, id));
        var leaves = new HashSet<uint>();
        var items = _boxes.Values.SelectMany(p => p).SelectMany(p => p.Entries).Select(e => e.Reward).ToArray();
        _resolver = new(resources, items.Select(i => i.TemplateId), leaves);
        templates.Prepare(leaves);
        foreach (uint id in leaves)
            if (templates.Get(id) is null) throw new InvalidDataException($"Missing flip template {id}");
        foreach (var item in items)
            if (item.Count > ushort.MaxValue || (item.Count != 1 &&
                (_resolver.IsVirtual(item.TemplateId) || templates.Get(item.TemplateId) is not { Kind: LocalItemKind.Stackable } stack
                 || item.Count > stack.StackLimit)))
                throw new InvalidDataException($"Invalid reward quantity {item.TemplateId} x {item.Count}");
    }

    private static ImmutableArray<LocalGiftBoxRandomPool> ParseBox(CommerceResourceTexts resources, uint id)
    {
        string text = resources.Text(resources.Resolve("stackable", id));
        // 盖波加将核心、额外材料等分别写在多个同名奖励段中，每段都要抽取。
        string body = string.Join("\n", LocalGameplayResourceText.Blocks(text, "booster info"));
        var fields = new GiftResourceScript(Regex.Replace(body, @"(?m)^[ \t]+", "")).Fields;
        if (fields.Any(f => f.Name.TrimStart('/') is not ("etc" or "equipment" or "equipment random option" or "stackable")))
            throw new InvalidDataException($"Unsupported reward field in {id}");
        var pools = LocalPvfRandomGiftPools.Parse(fields, (item,count,_) => new(item,count,null), isClient110:true);
        if (pools.Sum(p => p.DrawCount) > byte.MaxValue || pools.Any(p => p.Entries.Sum(e => (long)e.Weight) > uint.MaxValue))
            throw new InvalidDataException($"Oversized flip box {id}");
        return pools;
    }

    internal Client110FlipItem[] Draw(LocalGiftBoxReward root, byte job, byte grow, Func<uint,uint> draw)
    {
        var result = new List<Client110FlipItem>();
        foreach (var pool in _boxes[root.TemplateId])
        for (int i = 0; i < pool.DrawCount; i++)
        {
            var item = _resolver.Resolve(Client110VirtualItemResolver.Pick(pool.Entries, draw), job, grow, draw);
            result.Add(new(item.TemplateId, checked((ushort)item.Count), root.Broadcast ? (byte)1 : (byte)0, item.OptionLevelRule));
        }
        return result.ToArray();
    }
}
