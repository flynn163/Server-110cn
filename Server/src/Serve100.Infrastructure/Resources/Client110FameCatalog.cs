using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Native 110CN adventurer fame catalog backed by PVF etc/famevalueinfo.etc and lazy item metadata lookup.
/// Keeps startup overhead near zero by loading only the 11KB fame table upfront and caching worn item .equ/.stk scripts on demand.
/// </summary>
public sealed partial class Client110FameCatalog
{
    private sealed record AmalgamItemFameRule(
        HashSet<uint> Targets,
        HashSet<uint> Conditions,
        int BaseFame,
        int ConditionFame);

    private sealed record FameTables(
        Dictionary<string, Dictionary<int, int>> NamedTables,
        Dictionary<int, int> ForgeToUpgrade,
        Dictionary<int, Dictionary<int, int>> RandomOptionFameByGroup,
        Dictionary<int, int> AmalgamGroupFame,
        List<AmalgamItemFameRule> AmalgamItemRules,
        int[] EquipmentSpecificityTierFame);

    private static readonly int[] DefaultEquipmentSpecificityTierFame = [120, 60, 60, 60, 60];

    private static readonly Dictionary<int, int> DefaultAmalgamGroupFame = new()
    {
        [4] = 116,  // 奥兹玛融合
        [5] = 350,  // 伊斯大陆首饰贴膜 (105)
        [6] = 350,  // 巴卡尔防具贴膜 (105)
        [7] = 700,  // 巴卡尔融合武器贴膜 (105)
        [8] = 350,  // 次元回廊特殊装备贴膜 (105)
        [15] = 650, // 仙界升神首饰贴膜 (110)
        [16] = 650, // 仙界升神特殊装备贴膜 (110)
        [17] = 700, // 仙界贴膜组 17
        [18] = 700, // 仙界贴膜组 18 (幽暗岛等)
    };

    private sealed record ItemFameMeta(
        string? FameTableType,
        int? FameTableKey,
        int AddFameValue,
        int Rarity,
        int MinimumLevel,
        string? EquipmentType)
    {
        public string? EnchantmentTableType { get; init; }
        public IReadOnlyDictionary<byte, int>? EnchantmentKeys { get; init; }
        public IReadOnlyDictionary<byte, int>? EnchantmentAddFame { get; init; }
    }

    private static readonly int[] NormalUpgradeFame =
    [
        0, 12, 24, 36, 48, 60, 72, 84, 96, 108, 125,
        150, 200, 250, 300, 350, 400, 450, 500, 550, 600
    ];

    private static readonly int[] AmplifyExtraFame =
    [
        0, 10, 20, 30, 40, 50, 65, 80, 95, 110, 130,
        160, 195, 235, 280, 330, 380, 430, 480, 530, 580
    ];

    private readonly PvfResourceProvider? _resources;
    private readonly ILocalClient110GrowthCatalog? _growthCatalog;
    private readonly FameTables _tables;
    private readonly Lazy<IReadOnlyDictionary<long, string>> _equipmentIndex;
    private readonly Lazy<IReadOnlyDictionary<long, string>> _stackableIndex;
    private readonly ConcurrentDictionary<uint, ItemFameMeta> _equipmentCache = new();
    private readonly ConcurrentDictionary<uint, ItemFameMeta> _stackableCache = new();

    public Client110FameCatalog(PvfResourceProvider? resources, ILocalClient110GrowthCatalog? growthCatalog = null)
    {
        _resources = resources;
        _growthCatalog = growthCatalog;
        _tables = LoadTables(resources);
        _equipmentIndex = new(() => LoadIndex(resources, "equipment"));
        _stackableIndex = new(() => LoadIndex(resources, "stackable"));
    }

    public static Client110FameCatalog FromScriptText(string fameValueInfoText, ILocalClient110GrowthCatalog? growthCatalog = null)
        => new(fameValueInfoText, growthCatalog);

    private Client110FameCatalog(string fameValueInfoText, ILocalClient110GrowthCatalog? growthCatalog)
    {
        _growthCatalog = growthCatalog;
        _tables = ParseFameValueInfo(fameValueInfoText);
        _equipmentIndex = new(() => new Dictionary<long, string>());
        _stackableIndex = new(() => new Dictionary<long, string>());
    }

    public int LookupTable(string type, int key)
        => _tables.NamedTables.TryGetValue(type, out var table) && table.TryGetValue(key, out int value) ? value : 0;

    public int LookupRandomOptionFame(int group, int level)
    {
        if (level <= 0) return 0;
        if (_tables.RandomOptionFameByGroup.TryGetValue(group, out var table) && table.TryGetValue(level, out int value))
            return value;
        if (group == 110 && _tables.RandomOptionFameByGroup.TryGetValue(0, out var baseTable))
        {
            if (baseTable.TryGetValue(80 + level, out int combined))
                return combined;
            if (baseTable.TryGetValue(level, out int direct))
                return direct;
        }
        if (group != 0 && _tables.RandomOptionFameByGroup.TryGetValue(0, out var fallback) && fallback.TryGetValue(level, out int fb))
            return fb;
        return 0;
    }

    public int LookupAmalgamationGroupFame(int group)
    {
        if (group <= 0) return 0;
        if (_tables.AmalgamGroupFame.TryGetValue(group, out int value))
            return value;
        return DefaultAmalgamGroupFame.TryGetValue(group, out int fallback) ? fallback : 0;
    }

    public int LookupEquipmentSpecificityFame(int activeTierCount)
    {
        if (activeTierCount <= 0) return 0;
        int[] tiers = _tables.EquipmentSpecificityTierFame is { Length: > 0 } configured
            ? configured
            : DefaultEquipmentSpecificityTierFame;
        int count = Math.Min(activeTierCount, tiers.Length);
        int sum = 0;
        for (int i = 0; i < count; i++)
        {
            if (tiers[i] > 0)
                sum += tiers[i];
        }
        return sum;
    }

    public uint ComputeFame(
        LocalAccountSnapshot? account,
        LocalCharacter character,
        LocalAssetsSnapshot? assets = null,
        ILocalCollectBoxes? collectBoxes = null)
    {
        ArgumentNullException.ThrowIfNull(character);

        long total = 0;

        // 1. Ordinary worn equipment + title (slots 12..25, excluding offhand weapon slot 24). Prefer committed assets snapshot when current.
        IReadOnlyList<LocalItemAsset> wornOrdinary = assets is not null && assets.CharacterId == character.Id
            ? assets.Worn
            : character.Worn;
        HashSet<uint>? wornFusionIds = null;
        foreach (var item in wornOrdinary)
        {
            if (item.Slot == LocalOffhandWeaponRules.Slot)
                continue;
            if (item.Attributes.Amalgamation is { SourceTemplateId: > 0 } fusion)
                (wornFusionIds ??= []).Add(fusion.SourceTemplateId);
        }
        foreach (var item in wornOrdinary)
        {
            if (item.Slot == LocalOffhandWeaponRules.Slot)
                continue;
            total += ComputeOrdinaryItemFame(item, wornFusionIds);
        }

        // 2. Worn special assets: avatars (coat/hair/aura/skin/weapon avatar), pet, pet artifacts, talismans/runes.
        // Pure cosmetic skin slots (11 = aura skin, 33 = pet skin) never grant stats, emblem fame, or adventurer fame.
        foreach (var special in character.Gameplay.SpecialAssets.Items)
        {
            if (special.Location != 3 || special.Slot is 11 or 33)
                continue;
            total += ComputeSpecialItemFame(special);
        }

        // 3. Worn Weiyang jade (location 47, slots 200..208).
        if (assets is not null && assets.CharacterId == character.Id)
        {
            foreach (var item in assets.Items)
            {
                if (item.Location == LocalWeiyangAssetRules.OddInventory
                    && item.Slot is >= 200 and <= 208)
                {
                    total += ComputeWeiyangJadeFame(item);
                }
            }
        }

        // 4. Collection box fame.
        if (account is not null && collectBoxes is not null)
            total += LocalCollectBoxRules.Fame(account, collectBoxes, DateTimeOffset.UtcNow);

        // 4.5. 110CN equipment specificity (神界装备特性 / 天赋书) fame ([equipment specificity fame value]).
        var specificitySnapshot = LocalEquipmentSpecificityRules.BuildSnapshot(
            character.Gameplay, wornOrdinary, _growthCatalog ?? Client110GrowthCatalog.Default);
        total += LookupEquipmentSpecificityFame(specificitySnapshot.ActiveTierCount);

        // 5. Preserve explicit/GM stored fame override if higher than computed sum.
        if (character.Stats.Values.TryGetValue("fame", out long stored) && stored > total)
            total = stored;

        if (total < 0) return 0;
        return total > int.MaxValue ? int.MaxValue : (uint)total;
    }

    private long ComputeOrdinaryItemFame(LocalItemAsset item, HashSet<uint>? wornFusionIds)
    {
        long fame = 0;
        var meta = GetEquipmentMeta(item.Template.TemplateId);
        bool isTitle = item.Slot == 13
            || string.Equals(meta.EquipmentType, "[title name]", StringComparison.OrdinalIgnoreCase);

        // Explicit [fame table] + [add fame value] from PVF .equ
        int tableFame = meta.FameTableType is not null && meta.FameTableKey is { } key
            ? LookupTable(meta.FameTableType, key)
            : 0;
        fame += tableFame + meta.AddFameValue;

        // Base equipment fame for ordinary gear (weapons/armor/accessories/special equipment) without a [fame table]
        if (!isTitle && tableFame == 0 && LocalItemRules.WearSlot(item))
        {
            int level = Math.Max(meta.MinimumLevel, item.Template.MinimumLevel);
            fame += EstimateEquipmentBaseFame(level, meta.Rarity, item.Attributes.Mythology is not null);
        }

        // Reinforcement / Amplification / Forge
        int reinf = item.Attributes.Reinforcement;
        if (reinf > 0)
        {
            int clamped = Math.Min(reinf, NormalUpgradeFame.Length - 1);
            fame += NormalUpgradeFame[clamped];
            if (item.Attributes.AmplificationType != 0 && !item.Attributes.HasUnidentifiedAmplification)
                fame += AmplifyExtraFame[clamped];
        }

        if (item.Attributes.Forge > 0)
        {
            int equiv = _tables.ForgeToUpgrade.TryGetValue(item.Attributes.Forge, out int mapped)
                ? mapped
                : item.Attributes.Forge;
            if (equiv > reinf)
            {
                int clampedEquiv = Math.Min(equiv, NormalUpgradeFame.Length - 1);
                int clampedReinf = Math.Min(reinf, NormalUpgradeFame.Length - 1);
                fame += Math.Max(0, NormalUpgradeFame[clampedEquiv] - NormalUpgradeFame[clampedReinf]);
            }
        }

        // Enchantment card/bead
        if (item.Attributes.Enchantment != 0)
        {
            var enchantMeta = GetStackableMeta(item.Attributes.Enchantment);
            int enchantFame = ResolveEnchantmentFame(enchantMeta, item.Attributes.EnchantUpgradeCount);
            if (enchantFame == 0 && enchantMeta.FameTableType is { } legacyType && enchantMeta.FameTableKey is { } legacyKey)
                enchantFame = LookupTable(legacyType, legacyKey);
            fame += enchantFame > 0 ? enchantFame : EstimateEnchantFallbackFame(enchantMeta.Rarity);
        }

        // Title bead enchantment
        if (isTitle && item.Attributes.TitleEnchant is not null)
        {
            int titleEnchant = LookupTable("title enchant", 1);
            fame += titleEnchant > 0 ? titleEnchant : 114;
        }

        // Equipment emblem sockets (Raw119[60] count, Raw119[61 + i*4] U32 emblem templateId)
        if (item.Raw119.Length >= 69)
        {
            int socketCount = item.Raw119[60];
            if (socketCount is >= 1 and <= 2)
            {
                for (int i = 0; i < socketCount; i++)
                {
                    uint emblemId = BinaryPrimitives.ReadUInt32LittleEndian(item.Raw119.AsSpan(61 + i * 4, 4));
                    if (emblemId != 0)
                        fame += ComputeEmblemFame(emblemId);
                }
            }
        }

        // 105/110 epic merged option level fame ([random option fame value] in etc/famevalueinfo.etc)
        if (!isTitle && LocalItemRules.WearSlot(item))
        {
            var growthCatalog = _growthCatalog ?? Client110GrowthCatalog.Default;
            var effectiveOpt = _growthCatalog is not null
                ? LocalClient110GrowthRules.ResolveEffectiveOptions(item, _growthCatalog)
                : item.Attributes.Epic110Options;
            if (effectiveOpt is { OptionExp: > 0 })
            {
                bool isSeon110 = Math.Max(meta.MinimumLevel, item.Template.MinimumLevel) >= 110
                    || effectiveOpt.OptionExp >= growthCatalog.MaxExp(isSeon110: false);
                int optLevel = growthCatalog.LevelForExp(effectiveOpt.OptionExp, isSeon110: isSeon110);
                fame += LookupRandomOptionFame(isSeon110 ? 110 : 0, optLevel);
            }

            // Equipment fusion / amalgamation fame ([add equiped value] in etc/famevalueinfo.etc)
            if (item.Attributes.Amalgamation is { SourceTemplateId: > 0 } fusion)
                fame += ComputeAmalgamationFame(fusion, wornFusionIds);
        }

        return fame;
    }

    private int ComputeAmalgamationFame(LocalAmalgamationState fusion, HashSet<uint>? wornFusionIds)
    {
        byte group = fusion.Group;
        if (group == 0 && _growthCatalog is not null)
            group = _growthCatalog.FindFusionRecipe(fusion.SourceTemplateId)?.Group ?? 0;

        if (group != 0)
        {
            int groupFame = LookupAmalgamationGroupFame(group);
            if (groupFame > 0)
                return groupFame;
        }

        // Legacy Siroco target/condition rules ([add equiped value] -> [equiped info] with [target])
        foreach (var rule in _tables.AmalgamItemRules)
        {
            if (!rule.Targets.Contains(fusion.SourceTemplateId))
                continue;
            int value = rule.BaseFame;
            if (rule.ConditionFame > 0 && rule.Conditions.Count > 0 && wornFusionIds is not null)
            {
                foreach (uint condId in rule.Conditions)
                {
                    if (wornFusionIds.Contains(condId))
                    {
                        value += rule.ConditionFame;
                        break;
                    }
                }
            }
            return value;
        }

        return 0;
    }

    private long ComputeSpecialItemFame(LocalSpecialAsset item)
    {
        long fame = 0;
        var meta = GetEquipmentMeta(item.Template.TemplateId);

        int tableFame = meta.FameTableType is not null && meta.FameTableKey is { } key
            ? LookupTable(meta.FameTableType, key)
            : 0;
        fame += tableFame + meta.AddFameValue;

        if (tableFame == 0 && meta.AddFameValue == 0)
        {
            // When backed by real PVF data, aura (slot 9) and weapon avatar (slot 10) fame comes strictly
            // from their explicit [fame table] / [add fame value] tags; cosmetic-only entries without tags grant 0.
            bool skipAvatarFallback = _resources is not null
                && item.Template.Kind == LocalSpecialItemKind.Avatar
                && item.Slot is 9 or 10;
            if (!skipAvatarFallback)
            {
                fame += item.Template.Kind switch
                {
                    LocalSpecialItemKind.Avatar => EstimateAvatarFallbackFame(meta.Rarity, item.Slot),
                    LocalSpecialItemKind.Pet => EstimatePetFallbackFame(meta.Rarity),
                    LocalSpecialItemKind.PetArtifact => EstimateArtifactFallbackFame(meta.Rarity),
                    LocalSpecialItemKind.RuneTotem => 185,
                    LocalSpecialItemKind.RuneStone => 46,
                    _ => 0
                };
            }
        }

        // Avatar emblem sockets: 6 bytes per socket (U16 type + U32 emblemTemplateId)
        if (item.Avatar is { Sockets.IsDefaultOrEmpty: false } avatar && avatar.Sockets.Length % 6 == 0)
        {
            int count = Math.Min(avatar.Sockets.Length / 6, 5);
            for (int i = 0; i < count; i++)
            {
                uint emblemId = BinaryPrimitives.ReadUInt32LittleEndian(avatar.Sockets.AsSpan(i * 6 + 2, 4));
                if (emblemId != 0)
                    fame += ComputeEmblemFame(emblemId);
            }
        }

        return fame;
    }

    private long ComputeWeiyangJadeFame(LocalItemAsset item)
    {
        var meta = GetEquipmentMeta(item.Template.TemplateId);
        int tableFame = meta.FameTableType is not null && meta.FameTableKey is { } key
            ? LookupTable(meta.FameTableType, key)
            : 0;
        if (tableFame + meta.AddFameValue > 0)
            return tableFame + meta.AddFameValue;
        return meta.Rarity switch
        {
            >= 4 => 350,
            3 => 250,
            2 => 160,
            1 => 95,
            _ => 50
        };
    }

    private int ComputeEmblemFame(uint emblemTemplateId)
    {
        var meta = GetStackableMeta(emblemTemplateId);
        if (meta.FameTableType is not null && meta.FameTableKey is { } key)
        {
            int tf = LookupTable(meta.FameTableType, key);
            if (tf > 0) return tf + meta.AddFameValue;
        }
        if (meta.AddFameValue > 0)
            return meta.AddFameValue;
        // Standard 110CN emblem fame by rarity (0=dull 12, 1=bright 23, 2=gorgeous 35, 3=radiant 46, 4+=exquisite/platinum 69)
        return meta.Rarity switch
        {
            >= 4 => 69,
            3 => 46,
            2 => 35,
            1 => 23,
            _ => 12
        };
    }

    private static int EstimateEquipmentBaseFame(int minLevel, int rarity, bool isMythology)
    {
        if (isMythology) return 849;
        if (minLevel >= 100)
        {
            return rarity switch
            {
                >= 5 => 849, // Mythology
                4 => 748,    // Epic (100/105/110)
                3 => 601,    // Legendary
                2 => 491,    // Unique
                1 => 397,    // Rare
                _ => 315     // Uncommon/Common
            };
        }
        int baseVal = rarity switch
        {
            >= 4 => 450,
            3 => 340,
            2 => 250,
            1 => 170,
            _ => 100
        };
        int clampedLevel = Math.Clamp(minLevel, 1, 99);
        return Math.Max(20, baseVal * clampedLevel / 100);
    }

    private static int EstimateAvatarFallbackFame(int rarity, ushort slot)
    {
        // Slot 11 aura skin is purely cosmetic; slot 9 aura, slot 10 weapon avatar, slot 8 skin, slots 0..7 ordinary avatar.
        if (slot == 11) return 0;
        if (slot == 8) return 94;
        return rarity switch
        {
            >= 4 => 266, // Artifact (Dragon)
            3 => 166,    // Rare (Sky)
            2 => 94,     // Advanced / Festival
            _ => 72      // Common / Clone
        };
    }

    private static int EstimatePetFallbackFame(int rarity)
        => rarity switch
        {
            >= 4 => 889,
            3 => 731,
            2 => 601,
            1 => 491,
            _ => 397
        };

    private static int EstimateArtifactFallbackFame(int rarity)
        => rarity switch
        {
            >= 3 => 138,
            2 => 87,
            1 => 51,
            _ => 33
        };

    private static int EstimateEnchantFallbackFame(int rarity)
        => rarity switch
        {
            >= 3 => 178,
            2 => 130,
            1 => 86,
            _ => 69
        };

    public int ReadEquipmentEnchantmentFame(LocalItemAsset item)
        => item.Attributes.Enchantment == 0 ? 0
            : ResolveEnchantmentFame(GetStackableMeta(item.Attributes.Enchantment), item.Attributes.EnchantUpgradeCount);

    /// <summary>
    /// Computes the non-upgrade crafting fame checked by native 110CN [new equipped item] subtype 5
    /// (DNF.exe 0x143c5536f mode=2: fameA(bSkipOption=1) - upgradeFame(0x1413fefa0) - fameB(bOnlyBase=1,bSkipOption=1)),
    /// which sums equipment enchantment fame + socketed equipment emblems + fusion/amalgamation fame.
    /// </summary>
    public int ReadEquipmentGrowthGuideCraftFame(LocalItemAsset item, LocalAssetsSnapshot? assets = null)
    {
        long total = ReadEquipmentEnchantmentFame(item);

        if (item.Raw119.Length >= 69)
        {
            int socketCount = item.Raw119[60];
            if (socketCount is >= 1 and <= 2)
            {
                for (int i = 0; i < socketCount; i++)
                {
                    uint emblemId = BinaryPrimitives.ReadUInt32LittleEndian(item.Raw119.AsSpan(61 + i * 4, 4));
                    if (emblemId != 0)
                        total += ComputeEmblemFame(emblemId);
                }
            }
        }

        if (item.Attributes.Amalgamation is { SourceTemplateId: > 0 } fusion)
        {
            HashSet<uint>? wornFusionIds = null;
            if (assets is not null && !assets.Worn.IsDefaultOrEmpty)
            {
                foreach (var worn in assets.Worn)
                {
                    if (worn.Attributes.Amalgamation is { SourceTemplateId: > 0 } other)
                    {
                        wornFusionIds ??= new HashSet<uint>();
                        wornFusionIds.Add(other.SourceTemplateId);
                    }
                }
            }
            total += ComputeAmalgamationFame(fusion, wornFusionIds);
        }

        return (int)Math.Clamp(total, 0, int.MaxValue);
    }

    private int ResolveEnchantmentFame(ItemFameMeta meta, byte stage)
    {
        string tableType = meta.EnchantmentTableType ?? "enchant";
        int key = meta.EnchantmentKeys is { } keys ? keys.GetValueOrDefault(stage)
            : stage == 0 && meta.FameTableType is not null
                && (string.Equals(meta.FameTableType, "enchant", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(meta.FameTableType, "title enchant", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(meta.FameTableType, "creature enchant", StringComparison.OrdinalIgnoreCase))
                ? meta.FameTableKey.GetValueOrDefault() : 0;
        if (meta.EnchantmentKeys is null && meta.FameTableType is not null)
            tableType = meta.FameTableType;
        int tableFame = key > 0 ? LookupTable(tableType, key) : 0;
        int extraFame = meta.EnchantmentAddFame is { } adds ? adds.GetValueOrDefault(stage) : 0;
        return Math.Max(0, tableFame + extraFame);
    }

    private ItemFameMeta GetEquipmentMeta(uint templateId)
        => _equipmentCache.GetOrAdd(templateId, id => ReadItemMeta(_equipmentIndex.Value, id));

    private ItemFameMeta GetStackableMeta(uint templateId)
        => _stackableCache.GetOrAdd(templateId, id => ReadItemMeta(_stackableIndex.Value, id));

    private ItemFameMeta ReadItemMeta(IReadOnlyDictionary<long, string> index, uint templateId)
    {
        if (_resources is null || !index.TryGetValue(templateId, out string? path) || string.IsNullOrWhiteSpace(path))
            return new(null, null, 0, 0, 0, null);
        try
        {
            string text = _resources.ReadText(path, _resources.BudgetPolicy.MaxScriptBytes);
            return ParseItemScript(text);
        }
        catch
        {
            return new(null, null, 0, 0, 0, null);
        }
    }

    private static IReadOnlyDictionary<long, string> LoadIndex(PvfResourceProvider? resources, string category)
    {
        if (resources is null)
            return new Dictionary<long, string>();
        try
        {
            return resources.ReadIndex(category, resources.BudgetPolicy.MaxListBytes).Entries;
        }
        catch
        {
            return new Dictionary<long, string>();
        }
    }

    private static FameTables LoadTables(PvfResourceProvider? resources)
    {
        if (resources is null)
            return new(new(StringComparer.OrdinalIgnoreCase), new(), new(), new(), [], DefaultEquipmentSpecificityTierFame);
        try
        {
            string text = resources.ReadText("etc/famevalueinfo.etc", resources.BudgetPolicy.MaxScriptBytes);
            return ParseFameValueInfo(text);
        }
        catch
        {
            return new(new(StringComparer.OrdinalIgnoreCase), new(), new(), new(), [], DefaultEquipmentSpecificityTierFame);
        }
    }

    private static FameTables ParseFameValueInfo(string text)
    {
        var named = new Dictionary<string, Dictionary<int, int>>(StringComparer.OrdinalIgnoreCase);
        var forgeMap = new Dictionary<int, int>();
        var randomOptionFame = new Dictionary<int, Dictionary<int, int>>();
        var amalgamGroupFame = new Dictionary<int, int>();
        var amalgamItemRules = new List<AmalgamItemFameRule>();

        foreach (Match m in InfoBlockRegex().Matches(text))
        {
            string type = m.Groups["type"].Value.Trim();
            var ints = ParseInts(m.Groups["table"].Value);
            var map = named.TryGetValue(type, out var existing) ? existing : new Dictionary<int, int>();
            for (int i = 0; i + 1 < ints.Count; i += 2)
                map[ints[i]] = ints[i + 1];
            named[type] = map;
        }

        foreach (Match m in CorrespondBlockRegex().Matches(text))
        {
            string type = m.Groups["type"].Value.Trim();
            if (!string.Equals(type, "separate upgrade", StringComparison.OrdinalIgnoreCase))
                continue;
            var ints = ParseInts(m.Groups["formula"].Value);
            for (int i = 0; i + 1 < ints.Count; i += 2)
                forgeMap[ints[i]] = ints[i + 1];
        }

        foreach (Match m in RandomOptionFameBlockRegex().Matches(text))
        {
            var ints = ParseInts(m.Groups["body"].Value);
            if (ints.Count < 3) continue;
            int group = ints[0];
            var map = randomOptionFame.TryGetValue(group, out var existing) ? existing : new Dictionary<int, int>();
            for (int i = 1; i + 1 < ints.Count; i += 2)
                map[ints[i]] = ints[i + 1];
            randomOptionFame[group] = map;
        }

        foreach (Match addBlock in AddEquippedValueBlockRegex().Matches(text))
        {
            foreach (Match eqInfo in EquippedInfoBlockRegex().Matches(addBlock.Groups["body"].Value))
            {
                string body = eqInfo.Groups["body"].Value;
                int baseFame = 0;
                var baseMatch = BaseFameValueRegex().Match(body);
                if (baseMatch.Success)
                    int.TryParse(baseMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out baseFame);

                var groupMatch = TargetAmalgamGroupRegex().Match(body);
                if (groupMatch.Success
                    && int.TryParse(groupMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int groupId)
                    && baseFame > 0)
                {
                    amalgamGroupFame[groupId] = baseFame;
                    continue;
                }

                var targetMatch = TargetIdsBlockRegex().Match(body);
                if (!targetMatch.Success) continue;
                var targets = new HashSet<uint>();
                foreach (int id in ParseInts(targetMatch.Groups["body"].Value))
                {
                    if (id > 0) targets.Add((uint)id);
                }
                if (targets.Count == 0) continue;

                var conditions = new HashSet<uint>();
                var condMatch = ConditionIdsBlockRegex().Match(body);
                if (condMatch.Success)
                {
                    foreach (int id in ParseInts(condMatch.Groups["body"].Value))
                    {
                        if (id > 0) conditions.Add((uint)id);
                    }
                }

                int condFame = 0;
                var fameMatch = DirectFameValueRegex().Match(body);
                if (fameMatch.Success)
                    int.TryParse(fameMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out condFame);

                if (baseFame > 0 || condFame > 0)
                    amalgamItemRules.Add(new(targets, conditions, baseFame, condFame));
            }
        }

        int[] specificityTierFame = DefaultEquipmentSpecificityTierFame;
        var specMatch = EquipmentSpecificityFameBlockRegex().Match(text);
        if (specMatch.Success)
        {
            var ints = ParseInts(specMatch.Groups["body"].Value);
            if (ints.Count > 0)
                specificityTierFame = ints.ToArray();
        }

        return new(named, forgeMap, randomOptionFame, amalgamGroupFame, amalgamItemRules, specificityTierFame);
    }

    private static ItemFameMeta ParseItemScript(string text)
    {
        string? tableType = null;
        int? tableKey = null;
        var ftMatch = FameTableTagRegex().Match(text);
        if (ftMatch.Success && int.TryParse(ftMatch.Groups["key"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int key))
        {
            tableType = ftMatch.Groups["type"].Value.Trim();
            tableKey = key;
        }

        int addFame = 0;
        var addMatch = AddFameValueRegex().Match(text);
        if (addMatch.Success && int.TryParse(addMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int af))
            addFame += af;

        var directMatch = DirectFameValueRegex().Match(text);
        if (directMatch.Success && int.TryParse(directMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int df))
            addFame += df;

        int rarity = 0;
        var rarMatch = RarityRegex().Match(text);
        if (rarMatch.Success)
            int.TryParse(rarMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out rarity);

        int minLevel = 0;
        var lvlMatch = MinLevelRegex().Match(text);
        if (lvlMatch.Success)
            int.TryParse(lvlMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out minLevel);

        string? eqType = null;
        var eqMatch = EquipmentTypeRegex().Match(text);
        if (eqMatch.Success)
            eqType = eqMatch.Groups["type"].Value.Trim();

        var (enchantTableType, enchantKeys, enchantAddFame) = ReadEnchantmentFameStages(text);
        return new(tableType, tableKey, addFame, rarity, minLevel, eqType)
        {
            EnchantmentTableType = enchantTableType,
            EnchantmentKeys = enchantKeys,
            EnchantmentAddFame = enchantAddFame
        };
    }

    private static (string? TableType, IReadOnlyDictionary<byte, int>? Keys, IReadOnlyDictionary<byte, int>? AddFame) ReadEnchantmentFameStages(string text)
    {
        if (!text.Contains("[enchant table]", StringComparison.OrdinalIgnoreCase))
            return (null, null, null);

        GiftResourceScript card;
        try
        {
            card = new GiftResourceScript(text);
        }
        catch (InvalidDataException) { return (null, ImmutableDictionary<byte, int>.Empty, null); }

        string? resolvedType = null;
        var keys = new Dictionary<byte, int>();
        var addFame = new Dictionary<byte, int>();
        bool inTable = false;
        byte? stage = null;
        foreach (var field in card.Fields)
        {
            switch (field.Name)
            {
                case "enchant table": inTable = true; break;
                case "/enchant table": inTable = false; stage = null; break;
                case "enchant index" when inTable:
                    stage = byte.TryParse(field.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out byte parsedStage)
                        ? parsedStage : null;
                    break;
                case "/enchant index": stage = null; break;
                case "fame table" when stage is { } level:
                    var match = FameTableValueRegex().Match(field.Value);
                    if (match.Success
                        && int.TryParse(match.Groups["key"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int key)
                        && key > 0)
                    {
                        string t = match.Groups["type"].Value.Trim();
                        if (t.Equals("enchant", StringComparison.OrdinalIgnoreCase)
                            || t.Equals("title enchant", StringComparison.OrdinalIgnoreCase)
                            || t.Equals("creature enchant", StringComparison.OrdinalIgnoreCase))
                        {
                            resolvedType ??= t;
                            if (!keys.TryAdd(level, key))
                                return (resolvedType, ImmutableDictionary<byte, int>.Empty, null);
                        }
                    }
                    break;
                case "add fame value" when stage is { } level:
                    if (int.TryParse(field.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int bonus) && bonus != 0)
                        addFame[level] = addFame.GetValueOrDefault(level) + bonus;
                    break;
            }
        }
        return (resolvedType, keys, addFame.Count > 0 ? addFame : null);
    }

    private static List<int> ParseInts(string body)
    {
        var result = new List<int>();
        foreach (Match m in SignedIntRegex().Matches(body))
        {
            if (int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
                result.Add(v);
        }
        return result;
    }

    [GeneratedRegex(@"\[info\]\s*\[type\]\s*`(?<type>[^`]+)`\s*\[table\](?<table>[\s\S]*?)\[/table\]\s*\[/info\]", RegexOptions.IgnoreCase)]
    private static partial Regex InfoBlockRegex();

    [GeneratedRegex(@"\[correspond list\]\s*\[type\]\s*`(?<type>[^`]+)`\s*\[correspond type\]\s*`[^`]+`\s*\[formula\](?<formula>[\s\S]*?)\[/table\]\s*\[/correspond list\]", RegexOptions.IgnoreCase)]
    private static partial Regex CorrespondBlockRegex();

    [GeneratedRegex(@"\[random option fame value\](?<body>[\s\S]*?)\[/random option fame value\]", RegexOptions.IgnoreCase)]
    private static partial Regex RandomOptionFameBlockRegex();

    [GeneratedRegex(@"\[add equiped value\](?<body>[\s\S]*?)\[/add equiped value\]", RegexOptions.IgnoreCase)]
    private static partial Regex AddEquippedValueBlockRegex();

    [GeneratedRegex(@"\[equiped info\](?<body>[\s\S]*?)\[/equiped info\]", RegexOptions.IgnoreCase)]
    private static partial Regex EquippedInfoBlockRegex();

    [GeneratedRegex(@"\[target amalgam group\]\s*(?<val>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex TargetAmalgamGroupRegex();

    [GeneratedRegex(@"\[base fame value\]\s*(?<val>-?\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex BaseFameValueRegex();

    [GeneratedRegex(@"\[target\](?<body>[\s\S]*?)\[/target\]", RegexOptions.IgnoreCase)]
    private static partial Regex TargetIdsBlockRegex();

    [GeneratedRegex(@"\[condition\](?<body>[\s\S]*?)\[/condition\]", RegexOptions.IgnoreCase)]
    private static partial Regex ConditionIdsBlockRegex();

    [GeneratedRegex(@"\[fame table\]\s*`(?<type>[^`]+)`\s*(?<key>-?\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex FameTableTagRegex();

    [GeneratedRegex(@"^\s*`(?<type>[^`]+)`\s+(?<key>\d+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex FameTableValueRegex();

    [GeneratedRegex(@"\[add fame value\]\s*(?<val>-?\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex AddFameValueRegex();

    [GeneratedRegex(@"\[fame value\]\s*(?<val>-?\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex DirectFameValueRegex();

    [GeneratedRegex(@"\[rarity\]\s*(?<val>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex RarityRegex();

    [GeneratedRegex(@"\[minimum level\]\s*(?<val>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex MinLevelRegex();

    [GeneratedRegex(@"\[equipment type\]\s*`(?<type>[^`]+)`", RegexOptions.IgnoreCase)]
    private static partial Regex EquipmentTypeRegex();

    [GeneratedRegex(@"\[equipment specificity fame value\](?<body>[\s\S]*?)\[/equipment specificity fame value\]", RegexOptions.IgnoreCase)]
    private static partial Regex EquipmentSpecificityFameBlockRegex();

    [GeneratedRegex(@"-?\d+")]
    private static partial Regex SignedIntRegex();
}
