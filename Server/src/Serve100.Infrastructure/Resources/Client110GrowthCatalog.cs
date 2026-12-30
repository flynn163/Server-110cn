using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 110CN 5 大核心养成系统只读 PVF 数据目录（懒加载 3 个轻量 .etc 表共 ~44KB）：
/// - etc/newrandomoption/randomoptionleveldesign.etc (105 Lv.1..80 + 110 仙.1..40 精确经验曲线)
/// - etc/newrandomoption/newrandomoptionmodifycollection.etc (11 部位自定义史诗通用/固有词条池)
/// - etc/transformweaponavatar.etc (稀有克隆武器装扮合法材料表与全职业 6 档技能区间表)
/// 非 110 或离线单测环境退化至内置实证 110CN 曲线与安全默认集，零启动损耗。
/// </summary>
public sealed partial class Client110GrowthCatalog : ILocalClient110GrowthCatalog
{
    private static readonly string[] JobNames =
    [
        "swordman", "fighter", "gunner", "mage", "priest", "at gunner", "thief",
        "at fighter", "at mage", "demonic swordman", "creator mage", "at swordman",
        "knight", "demonic lancer", "at priest", "gun blader", "archer"
    ];

    // 源自 110CN Script.pvf etc/newrandomoption/randomoptionleveldesign.etc 精确数值
    internal static readonly ulong[] DefaultLevel105Exp =
    [
        0,
        3, 4, 5, 6, 7, 8, 9, 10, 11, 13,
        14, 15, 16, 17, 19, 21, 23, 25, 27, 33,
        37, 41, 46, 52, 58, 65, 73, 82, 92, 116,
        133, 153, 176, 202, 232, 267, 307, 353, 406, 527,
        622, 734, 866, 1022, 1206, 1423, 1679, 1981, 2338, 3112,
        3766, 4557, 5514, 6672, 8073, 9768, 11819, 14301, 17304, 23603,
        29268, 36292, 45002, 55802, 69194, 85801, 106393, 131927, 163589, 228534,
        290238, 368602, 468125, 594519, 755039, 958900, 1217803, 1546610, 1964195, 2808799
    ];

    internal static readonly ulong[] DefaultSeon110Exp =
    [
        0,
        2808799, 3089679, 3370559, 3651439, 3932319, 4213199, 4494078, 4774958, 5055838, 5336718,
        5898478, 6460238, 7021998, 7583757, 8145517, 8707277, 9269037, 9830797, 10392556, 10954316,
        11796956, 12639596, 13482235, 14324875, 15167515, 16571914, 17976314, 19380713, 20785113, 22189512,
        24155671, 26121831, 28087990, 30054149, 32020309, 34829108, 37637907, 40446706, 43255505, 46064304
    ];

    internal sealed record OptionTables(
        ulong[] Level105Exp,
        ulong[] Seon110Exp,
        ulong Max105Exp,
        ulong MaxSeon110Exp);

    internal sealed record CollectionTables(
        ImmutableDictionary<ushort, ImmutableArray<ushort>> CommonBySlot,
        ImmutableDictionary<uint, ImmutableArray<ushort>> UniqueByTemplate,
        ImmutableDictionary<ushort, ImmutableHashSet<ushort>> AllBySlot);

    internal sealed record WeaponCloneTables(
        ImmutableHashSet<uint> MaterialWeapons,
        ImmutableDictionary<byte, ImmutableArray<uint>> TargetsByJob,
        ImmutableArray<uint> AllTargets);

    internal sealed record OptionDropTables(
        ImmutableDictionary<(int GroupId, int RarityCode, int Tier), ImmutableArray<ImmutableArray<(int Level, ulong Weight)>>> Designs,
        ImmutableDictionary<int, int> DungeonGroups,
        ImmutableDictionary<int, (int GroupId, int ColumnIndex)> MonsterGroups);

    internal sealed record CustomEquipmentLotteryPools(
        ImmutableArray<uint> Level105,
        ImmutableArray<uint> Level110);

    private static readonly string[] MutatedCrystalCustomPrefixes =
    [
        "恩特精灵",
        "蓝灵绿玉",
        "森林之魔女",
        "深潜迷航",
        "海湾侠踪"
    ];

    private readonly CommerceResourceTexts? _resources;
    private readonly LocalPvfItemTemplates? _templates;
    private readonly Lazy<OptionTables> _levelTables;
    private readonly Lazy<CollectionTables> _collections;
    private readonly Lazy<ImmutableDictionary<uint, Client110OptionChangeRule>> _materialChanges;
    private readonly Lazy<WeaponCloneTables> _weaponClones;
    private readonly Lazy<WeaponCloneTables> _skinClones;
    private readonly Lazy<OptionDropTables> _optionDropTables;
    private readonly Lazy<CustomEquipmentLotteryPools> _customEquipmentLotteryPools;
    private readonly Lazy<Client110EquipmentSpecificityTable> _equipmentSpecificityTable;
    private readonly ConcurrentDictionary<uint, Client110GrowthItemMeta> _stackableMeta = new();
    private readonly ConcurrentDictionary<uint, Client110GrowthEquipmentMeta> _equipmentMeta = new();
    private readonly ConcurrentDictionary<uint, string?> _equipmentHashes = new();

    private static readonly Regex CreateRandomOptionRegex = new(
        @"\[create random option\]\s*(-?\d+)\s+(-?\d+)\s+(-?\d+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ImportAbilityScriptRegex = new(
        @"\[import ability script\]\s*(\d+)\s*`([^`]+)`",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex EquipmentMinimumLevelRegex = new(
        @"\[minimum level\]\s*(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SpecificityRequiredLevelRegex = new(
        @"\[required option level\]([\s\S]*?)\[/?required option level\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SpecificityGroupBlockRegex = new(
        @"\[group\]\s*(\d+)([\s\S]*?)\[/group\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SpecificityTierBlockRegex = new(
        @"\[Specificityindex\]\s*(\d+)\s*\[list\]([\s\S]*?)\[/list\]\s*\[/Specificityindex\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SpecificityInviolabilityRegex = new(
        @"\[inviolability bonus\]([\s\S]*?)\[/inviolability bonus\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Client110GrowthEquipmentMeta EmptyEquipmentMeta = new(HasGrowthOptions: false);

    public static Client110GrowthCatalog Default { get; } = new();

    private Client110GrowthCatalog()
    {
        _materialChanges = new(() => ImmutableDictionary<uint, Client110OptionChangeRule>.Empty);
        _levelTables = new(() => new OptionTables(DefaultLevel105Exp, DefaultSeon110Exp, DefaultLevel105Exp[^1], DefaultSeon110Exp[^1]));
        _collections = new(() => new CollectionTables(
            ImmutableDictionary<ushort, ImmutableArray<ushort>>.Empty,
            ImmutableDictionary<uint, ImmutableArray<ushort>>.Empty,
            ImmutableDictionary<ushort, ImmutableHashSet<ushort>>.Empty));
        _weaponClones = new(() => new WeaponCloneTables(
            ImmutableHashSet<uint>.Empty,
            ImmutableDictionary<byte, ImmutableArray<uint>>.Empty,
            ImmutableArray<uint>.Empty));
        _skinClones = new(() => new WeaponCloneTables(
            ImmutableHashSet<uint>.Empty,
            ImmutableDictionary<byte, ImmutableArray<uint>>.Empty,
            ImmutableArray<uint>.Empty));
        _optionDropTables = new(() => new OptionDropTables(
            ImmutableDictionary<(int, int, int), ImmutableArray<ImmutableArray<(int, ulong)>>>.Empty,
            ImmutableDictionary<int, int>.Empty,
            ImmutableDictionary<int, (int, int)>.Empty));
        _customEquipmentLotteryPools = new(() => new CustomEquipmentLotteryPools(
            ImmutableArray<uint>.Empty,
            ImmutableArray<uint>.Empty));
        _equipmentSpecificityTable = new(() => Client110EquipmentSpecificityTable.Default);
        InitEquipmentBookTables();
    }

    public Client110GrowthCatalog(PvfResourceProvider? resources, LocalPvfItemTemplates? templates = null)
    {
        _resources = resources is { BudgetPolicy.IsClient110: true } ? new CommerceResourceTexts(resources) : null;
        _templates = templates;
        _levelTables = new(LoadLevelTables);
        _collections = new(LoadCollections);
        _materialChanges = new(LoadMaterialChanges);
        _weaponClones = new(LoadWeaponClones);
        _skinClones = new(LoadSkinClones);
        _optionDropTables = new(LoadOptionDropTables);
        _customEquipmentLotteryPools = new(LoadCustomEquipmentLotteryPools);
        _equipmentSpecificityTable = new(LoadEquipmentSpecificityTable);
        InitEquipmentBookTables();
    }

    public Client110EquipmentSpecificityTable GetEquipmentSpecificityTable()
        => _equipmentSpecificityTable.Value;

    public ulong Lv75Exp => ExpForLevel(75, isSeon110: false);

    public ulong ExpForLevel(int level, bool isSeon110 = false)
    {
        var tables = _levelTables.Value;
        ulong[] curve = isSeon110 ? tables.Seon110Exp : tables.Level105Exp;
        if (curve.Length <= 1) return 0;
        int clamped = Math.Clamp(level, 1, curve.Length - 1);
        return curve[clamped];
    }

    public int LevelForExp(ulong exp, bool isSeon110 = false)
    {
        var tables = _levelTables.Value;
        ulong[] curve = isSeon110 ? tables.Seon110Exp : tables.Level105Exp;
        int lv = 1;
        for (int i = 1; i < curve.Length; i++)
        {
            if (exp >= curve[i]) lv = i;
            else break;
        }
        return lv;
    }

    public ulong MaxExp(bool isSeon110 = false)
        => isSeon110 ? _levelTables.Value.MaxSeon110Exp : _levelTables.Value.Max105Exp;

    public bool IsValidCollectionOption(ushort wornSlot, ushort optionId)
    {
        if (optionId == 0) return false;
        var col = _collections.Value;
        return col.AllBySlot.TryGetValue(wornSlot, out var set) && set.Contains(optionId);
    }

    public bool IsCustomEpic(uint templateId)
    {
        if (templateId == 0) return false;
        var unique = _collections.Value.UniqueByTemplate;
        if (unique.ContainsKey(templateId)) return true;
        return InspectEquipment(templateId) is { ImportedTemplateId: > 0 } meta && unique.ContainsKey(meta.ImportedTemplateId);
    }

    public bool HasCollectionCatalog => !_collections.Value.AllBySlot.IsEmpty;

    public ImmutableArray<uint> CustomEquipmentLotteryCandidates(bool isSeon110 = false)
    {
        var pools = _customEquipmentLotteryPools.Value;
        return isSeon110 ? pools.Level110 : pools.Level105;
    }

    public Client110OptionChangeRule? FindMaterialOptionChange(uint templateId)
        => _materialChanges.Value.GetValueOrDefault(templateId);

    private ImmutableDictionary<uint, Client110OptionChangeRule> LoadMaterialChanges()
    {
        if (_resources?.OptionalText("etc/newrandomoption/lotteryfornewrandomoption.cos") is not { } lottery)
            return ImmutableDictionary<uint, Client110OptionChangeRule>.Empty;
        return ParseMaterialChanges(lottery, _resources.Text("etc/newrandomoption/randomoptiondropgroup.etc"),
            id => _resources.TryResolve("equipment", id) is { } path ? _resources.Text(path) : null);
    }

    // 领域之主在 item group 的第 0 组。组 1 为晶体洗练，不能套用组 0 的费用或次数。
    internal static ImmutableDictionary<uint, Client110OptionChangeRule> ParseMaterialChanges(
        string lottery, string dropGroups, Func<uint, string?> equipment)
    {
        var ids = ParseUInts(ExtractBlock(lottery, "item group"));
        if (ids.Length % 3 != 0) throw new InvalidDataException("Malformed option change item groups");
        var limit = Regex.Match(ExtractBlock(lottery, "option random change limit"), @"(?m)^[ \t]*0\s+(\d+)\s*$");
        if (!byte.TryParse(limit.Groups[1].Value, out byte maxChanges) || maxChanges == 0)
            throw new InvalidDataException("Invalid option change limit");
        var costs = new Client110OptionChangeCost[4];
        foreach (string row in ExtractBlock(lottery, "option random change required materials").Split('\n'))
        {
            var values = ParseUInts(row);
            if (values.Length == 0 || values[0] != 0) continue;
            if (values.Length != 9 || values[1] > 3 || values[2] != 3 || values[3] != 0 || values[4] == 0
                || values[5] == 0 || values[6] == 0 || values[7] == 0 || values[8] == 0 || costs[values[1]] != null)
                throw new InvalidDataException("Invalid option change material price");
            costs[values[1]] = new(values[4], [new(values[5], values[6]), new(values[7], values[8])]);
        }
        if (costs.Any(c => c is null)) throw new InvalidDataException("Missing lock price for option change");
        var prices = costs.ToImmutableArray();
        var pools = new Dictionary<uint, ImmutableArray<ushort>>();
        foreach (Match block in Regex.Matches(dropGroups, @"(?is)\[random option type group\](.*?)\[/random option type group\]"))
        {
            var entries = ParseUInts(block.Groups[1].Value);
            if (entries.Length < 9 || entries.Length % 2 == 0) continue;
            // All 12 domain pools in 110CN have uniform positive weights.
            var options = ImmutableArray.CreateBuilder<ushort>();
            for (int i = 1; i < entries.Length; i += 2)
            {
                if (entries[i] is 0 or > ushort.MaxValue || entries[i+1] == 0 || entries[i+1] != entries[2]) break;
                options.Add((ushort)entries[i]);
            }
            if (options.Count == entries.Length / 2 && options.Distinct().Count() == options.Count)
                pools[entries[0]] = options.ToImmutable();
        }
        var rules = ImmutableDictionary.CreateBuilder<uint, Client110OptionChangeRule>();
        for (int i = 0; i < ids.Length; i += 3)
        {
            if (ids[i+1] != 0) continue;
            var slots = CreateRandomOptionRegex.Matches(equipment(ids[i]) ?? "");
            if (slots.Count != 4 || !uint.TryParse(slots[0].Groups[2].Value, out uint group)
                || !pools.TryGetValue(group, out var pool)
                || slots.Any(m => m.Groups[2].Value != slots[0].Groups[2].Value || m.Groups[3].Value != "-1"))
                throw new InvalidDataException($"Invalid material option pool for {ids[i]}");
            rules.Add(ids[i], new(maxChanges, prices, pool));
        }
        return rules.ToImmutable();
    }

    public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot)
    {
        var col = _collections.Value;
        col.CommonBySlot.TryGetValue(wornSlot, out var common);
        col.UniqueByTemplate.TryGetValue(templateId, out var unique);
        if (unique.IsDefaultOrEmpty && InspectEquipment(templateId) is { ImportedTemplateId: > 0 } meta)
            col.UniqueByTemplate.TryGetValue(meta.ImportedTemplateId, out unique);
        if (common.IsDefaultOrEmpty && unique.IsDefaultOrEmpty)
            return ImmutableArray<ushort>.Empty;
        if (unique.IsDefaultOrEmpty) return common;
        if (common.IsDefaultOrEmpty) return unique;
        var merged = new HashSet<ushort>(common);
        foreach (ushort id in unique) merged.Add(id);
        return merged.Order().ToImmutableArray();
    }

    public Client110GrowthItemMeta? InspectStackable(uint templateId)
    {
        if (templateId == 0 || _resources is null) return null;
        return _stackableMeta.GetOrAdd(templateId, LoadStackableMeta);
    }

    public Client110GrowthEquipmentMeta? InspectEquipment(uint templateId)
    {
        if (templateId == 0 || _resources is null) return null;
        return _equipmentMeta.GetOrAdd(templateId, LoadEquipmentMeta);
    }

    public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId)
    {
        if (templateId == 0 || _templates is null) return null;
        if (_templates.Get(templateId) is { } existing) return existing;
        try
        {
            _templates.Prepare([templateId]);
            return _templates.Get(templateId);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }

    public bool IsWeaponCloneMaterial(uint templateId)
    {
        var table = _weaponClones.Value;
        return table.MaterialWeapons.Contains(templateId) || table.AllTargets.Contains(templateId);
    }

    public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(
        byte job,
        uint sourceTemplateId,
        uint mode,
        uint requestedTargetTemplateId,
        int seed) => ResolveCloneTarget(_weaponClones.Value, job, sourceTemplateId, mode, requestedTargetTemplateId, seed);

    public bool IsSkinCloneMaterial(uint templateId)
    {
        var table = _skinClones.Value;
        return table.MaterialWeapons.Contains(templateId) || table.AllTargets.Contains(templateId);
    }

    public Client110WeaponCloneTarget? ResolveSkinCloneTarget(
        byte job,
        uint sourceTemplateId,
        uint mode,
        uint requestedTargetTemplateId,
        int seed) => ResolveCloneTarget(_skinClones.Value, job, sourceTemplateId, mode, requestedTargetTemplateId, seed);

    private Client110WeaponCloneTarget? ResolveCloneTarget(
        WeaponCloneTables table,
        byte job,
        uint sourceTemplateId,
        uint mode,
        uint requestedTargetTemplateId,
        int seed)
    {
        if (!table.MaterialWeapons.IsEmpty && !table.MaterialWeapons.Contains(sourceTemplateId)
            && !table.AllTargets.Contains(sourceTemplateId))
        {
            return null;
        }

        ImmutableArray<uint> candidates = table.TargetsByJob.TryGetValue(job, out var jobList) && !jobList.IsDefaultOrEmpty
            ? jobList
            : table.AllTargets;

        uint chosenId;
        if (mode == 2)
        {
            if (requestedTargetTemplateId == 0)
                return null;
            if (!table.AllTargets.IsDefaultOrEmpty && !table.AllTargets.Contains(requestedTargetTemplateId))
                return null;
            chosenId = requestedTargetTemplateId;
        }
        else
        {
            if (candidates.IsDefaultOrEmpty)
                return null;
            int idx = (int)((uint)seed % (uint)candidates.Length);
            chosenId = candidates[idx];
        }

        string? hash = ResolveEquipmentHash(chosenId);
        if (string.IsNullOrEmpty(hash))
            return null;
        return new Client110WeaponCloneTarget(chosenId, hash);
    }

    private string? ResolveEquipmentHash(uint templateId)
    {
        if (_resources is null) return null;
        return _equipmentHashes.GetOrAdd(templateId, id =>
        {
            if (_resources.TryResolve("equipment", id) is not { } path)
                return null;
            try { return _resources.Hash(path); }
            catch (IOException) { return null; }
        });
    }

    private Client110GrowthEquipmentMeta LoadEquipmentMeta(uint templateId)
    {
        if (_resources?.TryResolve("equipment", templateId) is not { } path)
            return EmptyEquipmentMeta;
        try
        {
            string text = _resources.Text(path);
            var parsed = ParseEquipmentMeta(text, ResolveImportedEquipmentText);
            if (!parsed.HasGrowthOptions)
            {
                var unique = _collections.Value.UniqueByTemplate;
                if (unique.ContainsKey(templateId)
                    || (parsed.ImportedTemplateId > 0 && unique.ContainsKey(parsed.ImportedTemplateId)))
                {
                    return parsed with { HasGrowthOptions = true };
                }
            }
            return parsed;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return EmptyEquipmentMeta;
        }
    }

    private string? ResolveImportedEquipmentText(uint importedId, string relativePath)
    {
        if (_resources is null) return null;
        if (importedId > 0 && _resources.TryResolve("equipment", importedId) is { } byId)
            return _resources.OptionalText(byId);
        string normalized = relativePath.Replace('\\', '/').TrimStart('/');
        string full = normalized.StartsWith("equipment/", StringComparison.OrdinalIgnoreCase)
            ? normalized
            : "equipment/" + normalized;
        return _resources.OptionalText(full);
    }

    internal static Client110GrowthEquipmentMeta ParseEquipmentMeta(
        string text,
        Func<uint, string, string?>? resolveImport = null,
        int depth = 0)
    {
        if (string.IsNullOrWhiteSpace(text))
            return EmptyEquipmentMeta;

        bool onlyGrowth = text.Contains("[new random option only growth]", StringComparison.OrdinalIgnoreCase);
        bool isInviolability = text.Contains("[sacrosanct]", StringComparison.OrdinalIgnoreCase)
            || text.Contains("[inviolability]", StringComparison.OrdinalIgnoreCase);
        int minLevel = 0;
        var minLvMatch = EquipmentMinimumLevelRegex.Match(text);
        if (minLvMatch.Success)
            int.TryParse(minLvMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out minLevel);
        bool hasGrowth = false;
        ushort[] fixedOpts = new ushort[4];

        foreach (Match m in CreateRandomOptionRegex.Matches(text))
        {
            hasGrowth = true;
            if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot)
                && int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mode)
                && int.TryParse(m.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int optId)
                && slot is >= 1 and <= 4
                && mode == -1
                && optId is > 0 and <= ushort.MaxValue)
            {
                fixedOpts[slot - 1] = (ushort)optId;
            }
        }

        uint importedId = 0;
        if (!hasGrowth && depth < 3)
        {
            var importMatch = ImportAbilityScriptRegex.Match(text);
            if (importMatch.Success)
            {
                uint.TryParse(importMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out importedId);
                string relPath = importMatch.Groups[2].Value.Trim();
                if (resolveImport is not null && resolveImport(importedId, relPath) is { Length: > 0 } importedText)
                {
                    var child = ParseEquipmentMeta(importedText, resolveImport, depth + 1);
                    return child with
                    {
                        OnlyGrowthMaterial = onlyGrowth || child.OnlyGrowthMaterial,
                        ImportedTemplateId = child.ImportedTemplateId != 0 ? child.ImportedTemplateId : importedId,
                        MinimumLevel = minLevel > 0 ? minLevel : child.MinimumLevel,
                        IsInviolability = isInviolability || child.IsInviolability
                    };
                }
            }
        }

        return new Client110GrowthEquipmentMeta(
            HasGrowthOptions: hasGrowth,
            OnlyGrowthMaterial: onlyGrowth,
            FixedOption0: fixedOpts[0],
            FixedOption1: fixedOpts[1],
            FixedOption2: fixedOpts[2],
            FixedOption3: fixedOpts[3],
            ImportedTemplateId: importedId,
            MinimumLevel: minLevel,
            IsInviolability: isInviolability);
    }

    private Client110EquipmentSpecificityTable LoadEquipmentSpecificityTable()
    {
        if (_resources is null)
            return Client110EquipmentSpecificityTable.Default;

        string? text = _resources.OptionalText("etc/newrandomoption/equipmentspecificity.etc");
        return string.IsNullOrWhiteSpace(text)
            ? Client110EquipmentSpecificityTable.Default
            : ParseEquipmentSpecificityTable(text);
    }

    internal static Client110EquipmentSpecificityTable ParseEquipmentSpecificityTable(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Client110EquipmentSpecificityTable.Default;

        var fallback = Client110EquipmentSpecificityTable.Default;

        // 1. [required option level]: tier(1..N) requiredLevel pairs
        var thresholds = fallback.RequiredOptionLevels;
        var reqMatch = SpecificityRequiredLevelRegex.Match(text);
        if (reqMatch.Success)
        {
            var nums = Regex.Matches(reqMatch.Groups[1].Value, @"-?\d+")
                .Select(m => int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0)
                .ToArray();
            var byTier = new SortedDictionary<int, int>();
            for (int i = 0; i + 1 < nums.Length; i += 2)
            {
                if (nums[i] is >= 1 and <= Client110EquipmentSpecificityTable.WireSlotCount && nums[i + 1] > 0)
                    byTier[nums[i]] = nums[i + 1];
            }
            if (byTier.Count > 0)
            {
                int maxTier = byTier.Keys.Max();
                var builder = ImmutableArray.CreateBuilder<int>(maxTier);
                for (int t = 1; t <= maxTier; t++)
                    builder.Add(byTier.TryGetValue(t, out int v) ? v : 0);
                thresholds = builder.ToImmutable();
            }
        }

        // 2. [group] 1..N -> [Specificityindex] 1..5 -> [list] nodeIds [/list]
        var catBuilder = ImmutableDictionary.CreateBuilder<byte, ImmutableArray<ImmutableHashSet<uint>>>();
        foreach (Match gm in SpecificityGroupBlockRegex.Matches(text))
        {
            if (!byte.TryParse(gm.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out byte cat) || cat == 0)
                continue;
            var tierMap = new SortedDictionary<int, ImmutableHashSet<uint>>();
            foreach (Match tm in SpecificityTierBlockRegex.Matches(gm.Groups[2].Value))
            {
                if (!int.TryParse(tm.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int tier)
                    || tier is < 1 or > Client110EquipmentSpecificityTable.WireSlotCount)
                    continue;
                var nodes = ImmutableHashSet.CreateBuilder<uint>();
                foreach (Match nm in Regex.Matches(tm.Groups[2].Value, @"\d+"))
                {
                    if (uint.TryParse(nm.Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint nodeId) && nodeId > 0)
                        nodes.Add(nodeId);
                }
                if (nodes.Count > 0)
                    tierMap[tier] = nodes.ToImmutable();
            }
            if (tierMap.Count > 0)
            {
                int maxTier = tierMap.Keys.Max();
                var tiers = ImmutableArray.CreateBuilder<ImmutableHashSet<uint>>(maxTier);
                for (int t = 1; t <= maxTier; t++)
                    tiers.Add(tierMap.TryGetValue(t, out var set) ? set : ImmutableHashSet<uint>.Empty);
                catBuilder[cat] = tiers.ToImmutable();
            }
        }

        // 3. [inviolability bonus]: optionLevel bonus pairs
        var invBuilder = ImmutableDictionary.CreateBuilder<int, int>();
        var invMatch = SpecificityInviolabilityRegex.Match(text);
        if (invMatch.Success)
        {
            var nums = Regex.Matches(invMatch.Groups[1].Value, @"-?\d+")
                .Select(m => int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0)
                .ToArray();
            for (int i = 0; i + 1 < nums.Length; i += 2)
            {
                if (nums[i] > 0 && nums[i + 1] > 0)
                    invBuilder[nums[i]] = nums[i + 1];
            }
        }

        return new Client110EquipmentSpecificityTable(
            RequiredOptionLevels: thresholds,
            TierNodesByCategory: catBuilder.Count > 0 ? catBuilder.ToImmutable() : fallback.TierNodesByCategory,
            InviolabilityBonusByLevel: invBuilder.Count > 0 ? invBuilder.ToImmutable() : fallback.InviolabilityBonusByLevel)
        {
            TierCosts = ParseSpecificityCosts(text, thresholds.Length)
        };
    }

    private static ImmutableArray<Client110EquipmentSpecificityCost> ParseSpecificityCosts(string text, int tiers)
    {
        const string tag = "required materials level";
        if (!text.Contains("[required materials level]", StringComparison.OrdinalIgnoreCase))
            return Client110EquipmentSpecificityTable.Default.TierCosts;
        var tokens = ExtractBlock(text, tag).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int cursor = 0;
        uint Next()
        {
            if (cursor >= tokens.Length || !uint.TryParse(tokens[cursor++], NumberStyles.None, CultureInfo.InvariantCulture, out uint value))
                throw new InvalidDataException("Malformed equipment specificity fee");
            return value;
        }

        var costs = ImmutableArray.CreateBuilder<Client110EquipmentSpecificityCost>(tiers);
        for (int tier = 1; tier <= tiers; tier++)
        {
            if (Next() != tier) throw new InvalidDataException("Missing equipment specificity fee tier");
            uint pairs = Next();
            long gold = 0;
            var materials = ImmutableArray.CreateBuilder<Client110MaterialRequirement>();
            var seen = new HashSet<uint>();
            for (uint i = 0; i < pairs; i++)
            {
                uint id = Next(), count = Next();
                if (!seen.Add(id) || count == 0) throw new InvalidDataException("Invalid equipment specificity material");
                if (id == 0) gold = count;
                else materials.Add(new(id, count));
            }
            if (gold == 0 || materials.Count == 0) throw new InvalidDataException("Incomplete equipment specificity fee");
            costs.Add(new(gold, materials.ToImmutable()));
        }
        if (cursor != tokens.Length) throw new InvalidDataException("Unexpected equipment specificity fee tail");
        return costs.MoveToImmutable();
    }

    private Client110GrowthItemMeta LoadStackableMeta(uint templateId)
    {
        if (_equipmentBook.Value.MistGearMaterials.Contains(templateId))
            return new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.MistGearMaterial);
        if (_resources?.TryResolve("stackable", templateId) is not { } path)
            return new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.None);
        try
        {
            string text = _resources.Text(path);
            var script = new GiftResourceScript(text);
            string action = script.Section("action type");
            if (string.IsNullOrWhiteSpace(action))
                return new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.None);

            var m = Regex.Match(action, @"^`\[([^\]]+)\]`(?<rest>.*)$", RegexOptions.Singleline);
            if (!m.Success)
                return new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.None);

            string tag = m.Groups[1].Value.ToLowerInvariant();
            uint[] args = GiftResourceScript.Integers(m.Groups["rest"].Value.Trim(), allowEmpty: true);

            return tag switch
            {
                "new random option growth system" => ParseGrowthSystemMeta(templateId, args),
                "new random option equip change system" => new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.EquipChangeTicket),
                "new random option lottery" or "new random option lottery include special option"
                    or "new random option lottery lock" or "new random option lottery 1lock"
                    or "new random option lottery 2lock" or "new random option lottery 3lock"
                    or "new random option change cube"
                    => ParseCrystalMeta(templateId, tag, args, script.Section("explain")),
                "new random option equipment lottery"
                    => new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.EquipmentLotteryCrystal, args.Length > 0 ? (int)args[0] : 0),
                "mistgear ticket" => new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.MistGearTicket)
                {
                    MistGearTargetTemplateId = _equipmentBook.Value.MistGearTicketTargets.GetValueOrDefault(templateId)
                },
                "weapon special skin register" when IsBakalWeaponEffectTicket(templateId, script)
                    => new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.BakalWeaponEffectRegistration),
                "transform weapon clone avartar" => new Client110GrowthItemMeta(
                    templateId, Client110GrowthItemKind.WeaponCloneTransform, args.Length > 0 ? (int)args[0] : 1),
                "transform skin clone avartar" => new Client110GrowthItemMeta(
                    templateId, Client110GrowthItemKind.SkinCloneTransform, args.Length > 0 ? (int)args[0] : 1),
                _ => new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.None)
            };
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.None);
        }
    }

    internal static Client110GrowthItemMeta ParseCrystalMeta(uint templateId, string tag, uint[] args, string explain)
    {
        int mode = args.Length > 1 ? (int)args[1] : 0;
        bool normal = tag == "new random option lottery" && mode == 0;
        bool special = tag == "new random option lottery include special option" && mode == 100;
        bool locking = tag == "new random option lottery" && mode is 1 or 2 or 3
            || tag is "new random option lottery lock" or "new random option lottery 1lock"
                or "new random option lottery 2lock" or "new random option lottery 3lock";
        // 仲裁者专属晶体与锁定晶体共享装备次数。普通扭曲晶体有相同动作但不同使用上限。
        bool limited = special || locking || normal && explain.Contains("各装备最多可以变更20次", StringComparison.Ordinal);
        return new(templateId, Client110GrowthItemKind.OptionLotteryCrystal, mode)
        {
            RejectTransferredOptions = normal || special,
            OptionChangeLimit = limited ? (byte)20 : (byte)0
        };
    }

    internal static bool IsBakalWeaponEffectTicket(uint templateId, GiftResourceScript script)
        => templateId == LocalClient110GrowthRules.BakalWeaponEffectTicketTemplate
            && script.Section("action type") == "`[weapon special skin register]` 0"
            && script.Section("stackable type") == "`[unlimited waste]` 0"
            && script.Section("action usable place") == "`[seria room]`"
            && script.Section("attach type") == "`[trade delete]`";

    private static Client110GrowthItemMeta ParseGrowthSystemMeta(uint templateId, uint[] args)
    {
        int mode = args.Length > 0 ? (int)args[0] : 0;
        int maxOptLv = args.Length > 2 ? (int)args[2] : 0;
        int targetEquipLv = args.Length > 3 ? (int)args[3] : 105;
        return mode switch
        {
            0 or 3 => new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.GrowthTicket, mode, maxOptLv, targetEquipLv),
            1 => new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.TransmitTicket, mode, maxOptLv, targetEquipLv),
            2 => new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.TransferTicket, mode, maxOptLv, targetEquipLv),
            _ => new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.None)
        };
    }

    private OptionTables LoadLevelTables()
    {
        string? text = _resources?.OptionalText("etc/newrandomoption/randomoptionleveldesign.etc");
        if (string.IsNullOrWhiteSpace(text))
            return new OptionTables(DefaultLevel105Exp, DefaultSeon110Exp, DefaultLevel105Exp[^1], DefaultSeon110Exp[^1]);

        return ParseLevelTables(text);
    }

    internal static OptionTables ParseLevelTables(string text)
    {
        ulong[] lv105 = (ulong[])DefaultLevel105Exp.Clone();
        ulong[] lv110 = (ulong[])DefaultSeon110Exp.Clone();
        ulong max105 = DefaultLevel105Exp[^1];
        ulong max110 = DefaultSeon110Exp[^1];

        var limitMatch = Regex.Match(text, @"(?ims)^\[random option limit exp\]\s*(.*?)^\[/random option limit exp\]");
        if (limitMatch.Success)
        {
            var nums = Regex.Matches(limitMatch.Groups[1].Value, @"\d+")
                .Select(m => ulong.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
            for (int i = 0; i + 1 < nums.Length; i += 2)
            {
                if (nums[i] == 0) max105 = nums[i + 1];
                else if (nums[i] == 110) max110 = nums[i + 1];
            }
        }

        foreach (Match block in Regex.Matches(text, @"(?ims)^\[random option level design info\]\s*(.*?)^\[/random option level design info\]"))
        {
            var nums = Regex.Matches(block.Groups[1].Value, @"\d+")
                .Select(m => ulong.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
            if (nums.Length < 3) continue;
            ulong group = nums[0];
            var map = new Dictionary<int, ulong>();
            int maxLv = 0;
            for (int i = 1; i + 1 < nums.Length; i += 2)
            {
                int lv = (int)nums[i];
                ulong exp = nums[i + 1];
                if (lv is >= 1 and <= 200)
                {
                    map[lv] = exp;
                    if (lv > maxLv) maxLv = lv;
                }
            }
            if (maxLv == 0) continue;
            if (group == 0)
            {
                int cap = Math.Min(maxLv, 80);
                lv105 = new ulong[cap + 1];
                for (int lv = 1; lv <= cap; lv++) lv105[lv] = map.GetValueOrDefault(lv);
            }
            else if (group == 110)
            {
                lv110 = new ulong[maxLv + 1];
                for (int lv = 1; lv <= maxLv; lv++) lv110[lv] = map.GetValueOrDefault(lv);
            }
        }

        return new OptionTables(lv105, lv110, max105, max110);
    }

    private CustomEquipmentLotteryPools LoadCustomEquipmentLotteryPools()
    {
        if (_resources is null)
            return new CustomEquipmentLotteryPools(ImmutableArray<uint>.Empty, ImmutableArray<uint>.Empty);

        var lv105 = ImmutableArray.CreateBuilder<uint>();
        var lv110 = ImmutableArray.CreateBuilder<uint>();
        foreach (uint templateId in _collections.Value.UniqueByTemplate.Keys.Order())
        {
            if (_resources.TryResolve("equipment", templateId) is not { } path)
                continue;
            string? text = _resources.OptionalText(path);
            if (string.IsNullOrWhiteSpace(text))
                continue;

            var rarMatch = Regex.Match(text, @"\[rarity\]\s*(\d+)", RegexOptions.CultureInvariant);
            if (!rarMatch.Success || rarMatch.Groups[1].Value != "4")
                continue;

            // 110CN PVF 中 5 大定制史诗每件有 2 套模板：普通定制版（[active dynamic part set]）
            // 与星辰百变套装版（静态 [part set index] 16073），变异的次元晶体仅限 55+55 普通定制史诗。
            if (text.Contains("[part set index]", StringComparison.OrdinalIgnoreCase))
                continue;

            var nameMatch = Regex.Match(text, @"\[name\]\s*`([^`]*)`", RegexOptions.CultureInvariant);
            if (!nameMatch.Success)
                continue;
            string name = nameMatch.Groups[1].Value.Trim();
            string normalized = name.StartsWith("神 :", StringComparison.Ordinal)
                ? name[3..].TrimStart()
                : name.StartsWith("神：", StringComparison.Ordinal)
                    ? name[2..].TrimStart()
                    : name;
            bool isFiveSeries = false;
            foreach (string prefix in MutatedCrystalCustomPrefixes)
            {
                if (normalized.StartsWith(prefix, StringComparison.Ordinal))
                {
                    isFiveSeries = true;
                    break;
                }
            }
            if (!isFiveSeries)
                continue;

            var lvMatch = Regex.Match(text, @"\[minimum level\]\s*(\d+)", RegexOptions.CultureInvariant);
            if (!lvMatch.Success || !int.TryParse(lvMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int minLv))
                continue;
            if (minLv >= 110)
                lv110.Add(templateId);
            else if (minLv == 105)
                lv105.Add(templateId);
        }

        return new CustomEquipmentLotteryPools(lv105.ToImmutable(), lv110.ToImmutable());
    }

    private CollectionTables LoadCollections()
    {
        string? text = _resources?.OptionalText("etc/newrandomoption/newrandomoptionmodifycollection.etc");
        if (string.IsNullOrWhiteSpace(text))
        {
            return new CollectionTables(
                ImmutableDictionary<ushort, ImmutableArray<ushort>>.Empty,
                ImmutableDictionary<uint, ImmutableArray<ushort>>.Empty,
                ImmutableDictionary<ushort, ImmutableHashSet<ushort>>.Empty);
        }
        return ParseCollections(text);
    }

    internal static CollectionTables ParseCollections(string text)
    {
        var common = new Dictionary<ushort, HashSet<ushort>>();
        var unique = new Dictionary<uint, HashSet<ushort>>();
        var allBySlot = new Dictionary<ushort, HashSet<ushort>>();

        foreach (Match block in Regex.Matches(text, @"(?ims)^\[type\]\s*`([^`]+)`(.*?)^\[/type\]"))
        {
            string typeName = block.Groups[1].Value.Trim().ToLowerInvariant();
            ushort wornSlot = typeName switch
            {
                "jacket" or "coat" => 14,
                "shoulder" => 15,
                "pants" => 16,
                "shoes" => 17,
                "waist" or "belt" => 18,
                "amulet" or "necklace" => 19,
                "wrist" or "bracelet" => 20,
                "ring" => 21,
                "support" => 22,
                "magic stone" or "magicstone" => 23,
                "earring" => 25,
                _ => 0
            };
            if (wornSlot == 0) continue;

            var optMatch = Regex.Match(block.Groups[2].Value, @"(?ims)^\[option\]\s*(.*?)^\[/option\]");
            if (!optMatch.Success) continue;

            // 格式：optionId eq0 eq1 eq2 eq3 `tag`
            foreach (Match entry in Regex.Matches(optMatch.Groups[1].Value, @"(\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+`[^`]*`"))
            {
                if (!ushort.TryParse(entry.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ushort optId) || optId == 0)
                    continue;
                if (!allBySlot.TryGetValue(wornSlot, out var slotAll)) allBySlot[wornSlot] = slotAll = [];
                slotAll.Add(optId);
                int e0 = int.Parse(entry.Groups[2].Value, CultureInfo.InvariantCulture);
                int e1 = int.Parse(entry.Groups[3].Value, CultureInfo.InvariantCulture);
                int e2 = int.Parse(entry.Groups[4].Value, CultureInfo.InvariantCulture);
                int e3 = int.Parse(entry.Groups[5].Value, CultureInfo.InvariantCulture);

                if (e0 < 0 && e1 < 0 && e2 < 0 && e3 < 0)
                {
                    if (!common.TryGetValue(wornSlot, out var set)) common[wornSlot] = set = [];
                    set.Add(optId);
                }
                else
                {
                    foreach (int eq in new[] { e0, e1, e2, e3 })
                    {
                        if (eq <= 0) continue;
                        uint tid = (uint)eq;
                        if (!unique.TryGetValue(tid, out var set)) unique[tid] = set = [];
                        set.Add(optId);
                    }
                }
            }
        }

        return new CollectionTables(
            common.ToImmutableDictionary(p => p.Key, p => p.Value.Order().ToImmutableArray()),
            unique.ToImmutableDictionary(p => p.Key, p => p.Value.Order().ToImmutableArray()),
            allBySlot.ToImmutableDictionary(p => p.Key, p => p.Value.ToImmutableHashSet()));
    }

    private WeaponCloneTables LoadWeaponClones()
    {
        string? text = _resources?.OptionalText("etc/transformweaponavatar.etc");
        if (string.IsNullOrWhiteSpace(text))
        {
            return new WeaponCloneTables(
                ImmutableHashSet<uint>.Empty,
                ImmutableDictionary<byte, ImmutableArray<uint>>.Empty,
                ImmutableArray<uint>.Empty);
        }
        return ParseWeaponClones(text);
    }

    private WeaponCloneTables LoadSkinClones()
    {
        string? text = _resources?.OptionalText("etc/transformskinavatar.etc");
        if (string.IsNullOrWhiteSpace(text))
        {
            return new WeaponCloneTables(
                ImmutableHashSet<uint>.Empty,
                ImmutableDictionary<byte, ImmutableArray<uint>>.Empty,
                ImmutableArray<uint>.Empty);
        }
        return ParseSkinClones(text);
    }

    internal static WeaponCloneTables ParseWeaponClones(string text)
        => ParseCloneTables(text, "Material Weapon", "Weapon Random");

    internal static WeaponCloneTables ParseSkinClones(string text)
        => ParseCloneTables(text, "Material Skin", "Skin Random");

    private static WeaponCloneTables ParseCloneTables(string text, string materialTag, string randomTag)
    {
        var materials = ImmutableHashSet.CreateBuilder<uint>();
        string escMat = Regex.Escape(materialTag);
        var matMatch = Regex.Match(text, $@"(?ims)^\[{escMat}\]\s*(.*?)^\[/{escMat}\]");
        if (matMatch.Success)
        {
            foreach (Match m in Regex.Matches(matMatch.Groups[1].Value, @"\d+"))
            {
                if (uint.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id > 0)
                    materials.Add(id);
            }
        }

        var byJob = new Dictionary<byte, HashSet<uint>>();
        var all = new HashSet<uint>();

        string escRand = Regex.Escape(randomTag);
        foreach (Match block in Regex.Matches(text, $@"(?ims)^\[{escRand}\]\s*(.*?)^\[/{escRand}\]"))
        {
            string inner = block.Groups[1].Value;
            var jobMatch = Regex.Match(inner, @"(?ims)^\[job\]\s*`([^`]+)`");
            var listMatch = Regex.Match(inner, @"(?ims)^\[list\]\s*(.*?)^\[/list\]");
            if (!jobMatch.Success || !listMatch.Success) continue;

            string jobTag = jobMatch.Groups[1].Value.Trim().ToLowerInvariant();
            var ids = Regex.Matches(listMatch.Groups[1].Value, @"\d+")
                .Select(m => uint.Parse(m.Value, CultureInfo.InvariantCulture))
                .Where(id => id > 0)
                .ToArray();
            if (ids.Length == 0) continue;

            foreach (uint id in ids) all.Add(id);
            if (jobTag == "all") continue;

            int jobIndex = Array.IndexOf(JobNames, jobTag);
            if (jobIndex >= 0)
            {
                byte job = (byte)jobIndex;
                if (!byJob.TryGetValue(job, out var set)) byJob[job] = set = [];
                foreach (uint id in ids) set.Add(id);
            }
        }

        return new WeaponCloneTables(
            materials.ToImmutable(),
            byJob.ToImmutableDictionary(p => p.Key, p => p.Value.Order().ToImmutableArray()),
            all.Order().ToImmutableArray());
    }

    public int? RollOptionLevel(LocalClient110OptionLevelRule rule, bool isSeon110 = false, Func<ulong, ulong>? random = null)
    {
        if (rule.FixedLevel > 0)
            return rule.FixedLevel;
        if (rule.GroupId <= 0 || rule.ColumnIndex < 0)
            return null;

        var designs = _optionDropTables.Value.Designs;
        if (designs.IsEmpty)
            return null;

        int rarity = rule.RarityCode is 4 or 6 ? rule.RarityCode : 4;
        ImmutableArray<ImmutableArray<(int Level, ulong Weight)>> columns = default;
        if (isSeon110 && designs.TryGetValue((rule.GroupId, rarity, 110), out var seonCols))
            columns = seonCols;
        else if (designs.TryGetValue((rule.GroupId, rarity, 0), out var baseCols))
            columns = baseCols;
        else if (rarity != 4 && designs.TryGetValue((rule.GroupId, 4, isSeon110 ? 110 : 0), out var epicCols))
            columns = epicCols;
        else if (rarity != 4 && isSeon110 && designs.TryGetValue((rule.GroupId, 4, 0), out var epicBaseCols))
            columns = epicBaseCols;

        // 部分 110CN 扩展列礼盒（如 gid=200 col=11..14）在 tier=110 表中定义了更宽列数；若 tier=0 越界则回退查 tier=110。
        if ((columns.IsDefaultOrEmpty || rule.ColumnIndex >= columns.Length)
            && !isSeon110
            && designs.TryGetValue((rule.GroupId, rarity, 110), out var widerSeonCols)
            && rule.ColumnIndex < widerSeonCols.Length)
        {
            columns = widerSeonCols;
        }

        if (columns.IsDefaultOrEmpty || rule.ColumnIndex >= columns.Length)
            return null;

        var distribution = columns[rule.ColumnIndex];
        if (distribution.IsDefaultOrEmpty)
            return null;
        if (distribution.Length == 1)
            return distribution[0].Level;

        ulong total = 0;
        foreach (var (_, weight) in distribution)
            total = checked(total + weight);
        if (total == 0)
            return null;

        ulong pick = random is not null
            ? random(total) % total
            : (ulong)Random.Shared.NextInt64(0, (long)Math.Min(total, (ulong)long.MaxValue));

        foreach (var (level, weight) in distribution)
        {
            if (pick < weight)
                return level;
            pick -= weight;
        }
        return distribution[^1].Level;
    }

    public int? RollDungeonOptionLevel(
        int dungeonId,
        byte difficulty,
        bool isSeon110 = false,
        int monsterId = 0,
        Func<ulong, ulong>? random = null)
        => RollDungeonOptionLevel(dungeonId, difficulty, isSeon110, monsterId, rarityCode: 4, arbitratorBalancePity: false, random);

    public int? RollDungeonOptionLevel(
        int dungeonId,
        byte difficulty,
        bool isSeon110,
        int monsterId,
        int rarityCode,
        bool arbitratorBalancePity,
        Func<ulong, ulong>? random = null)
    {
        var tables = _optionDropTables.Value;
        if (tables.Designs.IsEmpty)
            return null;

        int normalizedRarity = rarityCode is 4 or 6 ? rarityCode : 4;

        if (normalizedRarity == 4 && monsterId > 0 && tables.MonsterGroups.TryGetValue(monsterId, out var monsterRule))
        {
            if (RollOptionLevel(new LocalClient110OptionLevelRule(monsterRule.GroupId, 4, monsterRule.ColumnIndex), isSeon110, random) is { } monsterLv)
                return monsterLv;
        }

        if (!tables.DungeonGroups.TryGetValue(dungeonId, out int gid) && !TryResolveFallbackDungeonGroup(dungeonId, out gid))
            return null;

        ImmutableArray<ImmutableArray<(int Level, ulong Weight)>> columns = default;
        if (isSeon110 && tables.Designs.TryGetValue((gid, normalizedRarity, 110), out var seonCols))
            columns = seonCols;
        else if (tables.Designs.TryGetValue((gid, normalizedRarity, 0), out var baseCols))
            columns = baseCols;

        if (columns.IsDefaultOrEmpty)
            return null;

        // 均衡仲裁者 (gid=22, epic)：PVF randomoptiondropvalue.etc 3 列含义为
        // col 0 = 70~73 级 (各 166666)，col 1 = 74~75 级 (各 166666)，col 2 = 普通掉落 65~75 级 (各 90909)。
        // 天平蓄满 (arbitratorBalancePity) 合并 col 0 + col 1 精准产出 70~75 级；普通局使用 col 2 产出 65~75 级。
        if (gid == 22 && normalizedRarity == 4 && columns.Length >= 3)
        {
            if (arbitratorBalancePity)
                return RollMergedColumns(columns[0], columns[1], random);
            if (!columns[2].IsDefaultOrEmpty)
                return RollOptionLevel(new LocalClient110OptionLevelRule(gid, 4, 2), isSeon110, random);
        }

        int col = Math.Clamp((int)difficulty, 0, columns.Length - 1);
        if (columns[col].IsDefaultOrEmpty)
        {
            col = -1;
            for (int c = 0; c < columns.Length; c++)
            {
                if (!columns[c].IsDefaultOrEmpty)
                {
                    col = c;
                    break;
                }
            }
            if (col < 0)
                return null;
        }

        return RollOptionLevel(new LocalClient110OptionLevelRule(gid, normalizedRarity, col), isSeon110, random);
    }

    private static int? RollMergedColumns(
        ImmutableArray<(int Level, ulong Weight)> first,
        ImmutableArray<(int Level, ulong Weight)> second,
        Func<ulong, ulong>? random)
    {
        ulong total = 0;
        if (!first.IsDefaultOrEmpty)
        {
            foreach (var (_, weight) in first)
                total = checked(total + weight);
        }
        if (!second.IsDefaultOrEmpty)
        {
            foreach (var (_, weight) in second)
                total = checked(total + weight);
        }
        if (total == 0)
            return null;

        ulong pick = random is not null
            ? random(total) % total
            : (ulong)Random.Shared.NextInt64(0, (long)Math.Min(total, (ulong)long.MaxValue));

        if (!first.IsDefaultOrEmpty)
        {
            foreach (var (level, weight) in first)
            {
                if (pick < weight)
                    return level;
                pick -= weight;
            }
        }
        if (!second.IsDefaultOrEmpty)
        {
            foreach (var (level, weight) in second)
            {
                if (pick < weight)
                    return level;
                pick -= weight;
            }
        }
        return !second.IsDefaultOrEmpty ? second[^1].Level : first[^1].Level;
    }

    private static bool TryResolveFallbackDungeonGroup(int dungeonId, out int groupId)
    {
        // 未直接出现在 randomoptiondropvalue.etc [dungeon drop index] 中的 110CN 副本，按原版对应 gid 映射
        groupId = dungeonId switch
        {
            100003219 => 10,                                       // 机械崛起：开战 (55-80)
            >= 100002985 and <= 100002988 => 32,                   // 伊斯大陆四龙副本掉落 (63-80, PVF原版)
            >= 100003180 and <= 100003200 => 260,                  // 次元回廊副本掉落 (65-80, PVF原版)
            100003305 or 100003347 or 100003348 => 22,             // 均衡仲裁者 (65-75 / 天平 70-75)
            100003312 => 20,                                       // 白云溪谷 (65-76)
            100003318 => 21,                                       // 索利达里斯 (65-76)
            100003315 => 27,                                       // 贵族机要：暮色 (33-70)
            >= 100003322 and <= 100003325 => 26,                   // 代号：盖波加 (53-75)
            >= 100003380 and <= 100003434 => 29,                   // 幽暗岛副本掉落 (72-75, PVF原版)
            _ => 0
        };
        return groupId > 0;
    }

    private OptionDropTables LoadOptionDropTables()
    {
        string? text = _resources?.OptionalText("etc/newrandomoption/randomoptiondropvalue.etc");
        if (string.IsNullOrWhiteSpace(text))
        {
            return new OptionDropTables(
                ImmutableDictionary<(int, int, int), ImmutableArray<ImmutableArray<(int, ulong)>>>.Empty,
                ImmutableDictionary<int, int>.Empty,
                ImmutableDictionary<int, (int, int)>.Empty);
        }
        return ParseOptionDropTables(text);
    }

    internal static OptionDropTables ParseOptionDropTables(string text)
    {
        var result = new Dictionary<(int GroupId, int RarityCode, int Tier), ImmutableArray<ImmutableArray<(int Level, ulong Weight)>>>();
        foreach (Match block in Regex.Matches(text, @"(?ims)\[random option level design\]\s*(.*?)\[/random option level design\]"))
        {
            string body = block.Groups[1].Value;
            var header = Regex.Match(body, @"^\s*(-?\d+)\s+`([^`]+)`\s+(-?\d+)\s+(\d+)\s*");
            if (!header.Success)
                continue;

            int gid = int.Parse(header.Groups[1].Value, CultureInfo.InvariantCulture);
            string rarityName = header.Groups[2].Value.Trim().ToLowerInvariant();
            int rarityCode = rarityName switch
            {
                "epic" => 4,
                "legendary" => 6,
                _ => 0
            };
            if (rarityCode == 0)
                continue;

            int tier = int.Parse(header.Groups[3].Value, CultureInfo.InvariantCulture);
            int colCount = int.Parse(header.Groups[4].Value, CultureInfo.InvariantCulture);
            if (colCount is <= 0 or > 256)
                continue;

            string rest = body[header.Length..];
            var nums = Regex.Matches(rest, @"-?\d+")
                .Select(m => long.Parse(m.Value, CultureInfo.InvariantCulture))
                .ToArray();

            int stride = 1 + colCount;
            if (nums.Length < stride)
                continue;

            var builders = new ImmutableArray<(int Level, ulong Weight)>.Builder[colCount];
            for (int c = 0; c < colCount; c++)
                builders[c] = ImmutableArray.CreateBuilder<(int, ulong)>();

            int rows = nums.Length / stride;
            for (int r = 0; r < rows; r++)
            {
                int baseAt = r * stride;
                int lv = (int)nums[baseAt];
                if (lv <= 0) continue;
                for (int c = 0; c < colCount; c++)
                {
                    long w = nums[baseAt + 1 + c];
                    if (w > 0)
                        builders[c].Add((lv, (ulong)w));
                }
            }

            var cols = builders.Select(b => b.ToImmutable()).ToImmutableArray();
            var key = (gid, rarityCode, tier);
            // 同一 (gid, rarity, tier) 若在 PVF 中存在多段历史定义（如 gid=97/99），保留列数更宽的完整表。
            if (!result.TryGetValue(key, out var existing) || cols.Length >= existing.Length)
                result[key] = cols;
        }

        var dungeonGroups = new Dictionary<int, int>();
        foreach (Match block in Regex.Matches(text, @"(?ims)\[dungeon drop index\]\s*(.*?)\[/dungeon drop index\]"))
        {
            var nums = Regex.Matches(block.Groups[1].Value, @"-?\d+")
                .Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture))
                .ToArray();
            for (int i = 0; i + 1 < nums.Length; i += 2)
            {
                int did = nums[i];
                int gid = nums[i + 1];
                if (did > 0 && gid > 0)
                    dungeonGroups[did] = gid;
            }
        }

        var monsterGroups = new Dictionary<int, (int GroupId, int ColumnIndex)>();
        foreach (Match block in Regex.Matches(text, @"(?ims)\[monster drop index\]\s*(.*?)\[/monster drop index\]"))
        {
            var nums = Regex.Matches(block.Groups[1].Value, @"-?\d+")
                .Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture))
                .ToArray();
            for (int i = 0; i + 2 < nums.Length; i += 3)
            {
                int mid = nums[i];
                int gid = nums[i + 1];
                int col = nums[i + 2];
                if (mid > 0 && gid > 0 && col >= 0)
                    monsterGroups[mid] = (gid, col);
            }
        }

        return new OptionDropTables(
            result.ToImmutableDictionary(),
            dungeonGroups.ToImmutableDictionary(),
            monsterGroups.ToImmutableDictionary());
    }
}
