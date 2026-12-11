using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Parses 110CN [grouped random box] definitions (e.g. Miracle Sewing Machine 490712829) from Script.pvf.</summary>
public sealed class Client110SewingMachineCatalog : ILocalSewingMachineCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<uint, LocalSewingMachineDefinition?> _definitions = new();
    private readonly ConcurrentDictionary<uint, LocalItemTemplate?> _stackableRewards = new();
    private readonly ConcurrentDictionary<uint, LocalAvatarBoxProduct?> _avatarRewards = new();
    private ImmutableDictionary<uint, ImmutableDictionary<byte, ushort>>? _abilityCases;

    public Client110SewingMachineCatalog(PvfResourceProvider provider) => _resources = new(provider);

    public LocalSewingMachineDefinition? FindSewingMachine(uint templateId)
    {
        if (!_resources.BudgetPolicy.IsClient110 || templateId == 0)
            return null;
        return _definitions.GetOrAdd(templateId, LoadDefinition);
    }

    public LocalItemTemplate? ResolveStackableReward(uint itemId)
    {
        if (!_resources.BudgetPolicy.IsClient110 || itemId == 0)
            return null;
        return _stackableRewards.GetOrAdd(itemId, LoadStackableReward);
    }

    public LocalAvatarBoxProduct? ResolveAvatarReward(uint itemId)
    {
        if (!_resources.BudgetPolicy.IsClient110 || itemId == 0)
            return null;
        return _avatarRewards.GetOrAdd(itemId, LoadAvatarReward);
    }

    private LocalSewingMachineDefinition? LoadDefinition(uint templateId)
    {
        if (_resources.TryResolve("stackable", templateId) is not { } path)
            return null;
        string text = _resources.Text(path);
        string stackableType = CommerceResourceTexts.Section(text, "stackable type").Trim();
        if (!stackableType.StartsWith("`[grouped random box]`", StringComparison.OrdinalIgnoreCase))
            return null;

        string sealBlock = CommerceResourceTexts.Block(text, "sealing removal item");
        var sealNums = CommerceResourceTexts.Numbers(sealBlock);
        if (sealNums.Length < 2 || sealNums[0] <= 0 || sealNums[1] <= 0)
            return null;
        uint keyId = (uint)sealNums[0];
        uint keyCount = (uint)sealNums[1];

        var sourceTemplate = BuildStackableTemplate(templateId, path, text, isMaterial: false);
        if (sourceTemplate is null)
            return null;
        if (_resources.TryResolve("stackable", keyId) is not { } keyPath)
            return null;
        string keyText = _resources.Text(keyPath);
        var keyTemplate = BuildStackableTemplate(keyId, keyPath, keyText, isMaterial: true);
        if (keyTemplate is null)
            return null;

        var rateBlock = CommerceResourceTexts.Block(text, "group rate");
        var rates = ParseGroupRates(rateBlock);
        if (rates.Count == 0)
            return null;

        var groups = ImmutableArray.CreateBuilder<LocalSewingMachineGroup>();
        ulong totalRate = 0;
        foreach (var (groupName, rate) in rates)
        {
            if (rate == 0)
                continue;
            string groupBlock = CommerceResourceTexts.Block(text, groupName);
            if (string.IsNullOrWhiteSpace(groupBlock))
                continue;
            var nums = CommerceResourceTexts.Numbers(groupBlock);
            if (nums.Length < 5)
                continue;
            bool isAvatar = nums[0] != 0;
            var entries = ImmutableArray.CreateBuilder<LocalSewingMachineGroupEntry>((nums.Length - 1) / 4);
            ulong totalWeight = 0;
            for (int i = 1; i + 3 < nums.Length; i += 4)
            {
                uint itemId = (uint)nums[i];
                uint weight = (uint)nums[i + 1];
                uint count = (uint)nums[i + 2];
                bool notice = nums[i + 3] != 0;
                if (itemId == 0 || weight == 0)
                    continue;
                entries.Add(new(itemId, weight, count == 0 ? 1u : count, notice));
                totalWeight += weight;
            }
            if (entries.Count == 0 || totalWeight == 0)
                continue;
            groups.Add(new(groupName, rate, isAvatar, entries.ToImmutable(), totalWeight));
            totalRate += rate;
        }

        if (groups.Count == 0 || totalRate == 0)
            return null;
        return new(sourceTemplate, keyTemplate, keyCount, groups.ToImmutable(), totalRate);
    }

    private LocalItemTemplate? LoadStackableReward(uint itemId)
    {
        if (_resources.TryResolve("stackable", itemId) is not { } path)
            return null;
        string text = _resources.Text(path);
        return BuildStackableTemplate(itemId, path, text, isMaterial: false);
    }

    private LocalAvatarBoxProduct? LoadAvatarReward(uint itemId)
    {
        if (_resources.TryResolve("equipment", itemId) is not { } path)
            return null;
        try
        {
            string text = _resources.Text(path);
            string hash = _resources.Hash(path);
            var template = LocalPvfSpecialTemplates.Parse(itemId, text, hash);
            if (template.Kind != LocalSpecialItemKind.Avatar)
                return null;
            var cases = GetAbilityCases();
            var abilities = LocalCashAvatarCatalog.ParseSelectedAbilities(text, cases, allowDuplicateIds: true);
            if (abilities.Count == 0)
                abilities = ImmutableDictionary<byte, ushort>.Empty.Add(0, ushort.MaxValue);
            return new LocalAvatarBoxProduct(template, abilities)
            {
                AllowsUnselectedAbility = template.WornSlot is 9 or 10
            };
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private ImmutableDictionary<uint, ImmutableDictionary<byte, ushort>> GetAbilityCases()
    {
        if (_abilityCases is { } existing)
            return existing;
        lock (_gate)
        {
            _abilityCases ??= LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
            return _abilityCases;
        }
    }

    private LocalItemTemplate? BuildStackableTemplate(uint id, string path, string text, bool isMaterial)
    {
        string hash = _resources.Hash(path);
        try
        {
            var parsed = LocalPvfGiftItemTemplates.Parse(id, false, text, hash);
            if (parsed.Kind == LocalItemKind.Stackable && LocalItemRules.ValidTemplate(parsed))
                return parsed;
        }
        catch (InvalidDataException)
        {
        }

        string stackableType = CommerceResourceTexts.Section(text, "stackable type").Trim();
        bool materialSlot = isMaterial || stackableType.StartsWith("`[material]`", StringComparison.OrdinalIgnoreCase);
        ushort firstSlot = materialSlot ? (ushort)121 : (ushort)65;
        ushort lastSlot = materialSlot ? (ushort)176 : (ushort)120;
        uint stackLimit = ParseUint(CommerceResourceTexts.Section(text, "stack limit"), 1000u);
        byte minLevel = (byte)Math.Clamp(ParseUint(CommerceResourceTexts.Section(text, "minimum level"), 1u), 1u, 110u);
        var template = new LocalItemTemplate(
            id,
            LocalItemKind.Stackable,
            firstSlot,
            lastSlot,
            ushort.MaxValue,
            stackLimit == 0 ? 1000u : stackLimit,
            0,
            minLevel,
            ushort.MaxValue,
            hash);
        return LocalItemRules.ValidTemplate(template) ? template : null;
    }

    private static List<(string GroupName, uint Rate)> ParseGroupRates(string block)
    {
        var result = new List<(string, uint)>();
        if (string.IsNullOrWhiteSpace(block))
            return result;
        foreach (Match m in Regex.Matches(block, @"`\[([^\]]+)\]`\s+(\d+)", RegexOptions.CultureInvariant))
        {
            if (uint.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint rate))
                result.Add((m.Groups[1].Value.Trim(), rate));
        }
        return result;
    }

    private static uint ParseUint(string raw, uint fallback)
    {
        var m = Regex.Match(raw ?? "", @"\d+", RegexOptions.CultureInvariant);
        return m.Success && uint.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint v) ? v : fallback;
    }
}
