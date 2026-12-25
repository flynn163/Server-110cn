using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalFameBreakdownRow(string Category, string Label, long Value);
public sealed record LocalFameBreakdown(uint Total, ImmutableArray<LocalFameBreakdownRow> Rows);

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
        /// <summary>Top-level [fame value] N outside [level section ability] / [enchant table].</summary>
        public int DirectFameValue { get; init; }
        /// <summary>[unique option fame value] N — base fame of 105/110 unique-option (custom epic) gear.</summary>
        public int UniqueOptionFame { get; init; }
        /// <summary>冒险家名望 +N mentioned in [explain] (collection box beads).</summary>
        public int ExplainedFame { get; init; }
        /// <summary>[grade] value — emblem quality tier (0 黯淡 … 7 玲珑, 4 legendary platinum).</summary>
        public int Grade { get; init; }
        /// <summary>Emblem targets the [S socket] (platinum emblem).</summary>
        public bool PlatinumSocket { get; init; }
        /// <summary>[name] text (used to distinguish 光芒圣痕 talismans).</summary>
        public string ItemName { get; init; } = "";
        /// <summary>([level section ability] level, [fame value]) pairs for level-scaled equipments such as growth starter gear.</summary>
        public ImmutableArray<(int Level, int Fame)> LevelSectionFame { get; init; } = [];
        public int ResolveLevelSectionFame(int characterLevel)
        {
            if (LevelSectionFame.IsDefaultOrEmpty) return 0;
            int bestLevel = int.MinValue, fame = 0;
            foreach (var (level, value) in LevelSectionFame)
            {
                if (level <= characterLevel && level >= bestLevel) { bestLevel = level; fame = value; }
            }
            if (bestLevel == int.MinValue)
            {
                foreach (var (level, value) in LevelSectionFame)
                {
                    if (level < bestLevel || bestLevel == int.MinValue) { bestLevel = level; fame = value; }
                }
            }
            return fame;
        }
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
    private readonly Client110AccountFlagCatalog _accountFlags;
    private readonly ILocalWeiyangOddCatalog? _weiyangOdd;
    private readonly FameTables _tables;
    private readonly Lazy<IReadOnlyDictionary<long, string>> _equipmentIndex;
    private readonly Lazy<IReadOnlyDictionary<long, string>> _stackableIndex;
    private readonly ConcurrentDictionary<uint, ItemFameMeta> _equipmentCache = new();
    private readonly ConcurrentDictionary<uint, ItemFameMeta> _stackableCache = new();

    public Client110FameCatalog(PvfResourceProvider? resources, ILocalClient110GrowthCatalog? growthCatalog = null,
        Client110AccountFlagCatalog? accountFlags = null, ILocalWeiyangOddCatalog? weiyangOdd = null)
    {
        _resources = resources;
        _growthCatalog = growthCatalog;
        _accountFlags = accountFlags ?? Client110AccountFlagCatalog.Default;
        _weiyangOdd = weiyangOdd;
        _tables = LoadTables(resources);
        _equipmentIndex = new(() => LoadIndex(resources, "equipment"));
        _stackableIndex = new(() => LoadIndex(resources, "stackable"));
    }

    public static Client110FameCatalog FromScriptText(string fameValueInfoText, ILocalClient110GrowthCatalog? growthCatalog = null)
        => new(fameValueInfoText, growthCatalog);

    private Client110FameCatalog(string fameValueInfoText, ILocalClient110GrowthCatalog? growthCatalog)
    {
        _growthCatalog = growthCatalog;
        _accountFlags = Client110AccountFlagCatalog.Default;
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
        => ComputeFameBreakdown(account, character, assets, collectBoxes).Total;

    private static string WornSlotName(ushort slot) => slot switch
    {
        12 => "武器", 13 => "称号", 14 => "上衣", 15 => "头肩", 16 => "下装", 17 => "鞋",
        18 => "腰带", 19 => "项链", 20 => "手镯", 21 => "戒指", 22 => "辅助装备", 23 => "魔法石",
        25 => "耳环", _ => $"部位{slot}"
    };

    private static string SpecialKindName(LocalSpecialItemKind kind) => kind switch
    {
        LocalSpecialItemKind.Avatar => "时装",
        LocalSpecialItemKind.Pet => "宠物",
        LocalSpecialItemKind.PetArtifact => "宠物装备",
        LocalSpecialItemKind.RuneTotem => "护石",
        LocalSpecialItemKind.RuneStone => "符文",
        _ => "特殊"
    };

    public LocalFameBreakdown ComputeFameBreakdown(
        LocalAccountSnapshot? account,
        LocalCharacter character,
        LocalAssetsSnapshot? assets = null,
        ILocalCollectBoxes? collectBoxes = null)
    {
        ArgumentNullException.ThrowIfNull(character);

        var rows = ImmutableArray.CreateBuilder<LocalFameBreakdownRow>();
        long total = 0;
        void Add(string category, string label, long value)
        {
            rows.Add(new(category, label, value));
            total += value;
        }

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
            string name = GetEquipmentMeta(item.Template.TemplateId).ItemName;
            Add("穿戴装备", $"{WornSlotName(item.Slot)} · {(string.IsNullOrWhiteSpace(name) ? $"#{item.Template.TemplateId}" : name)}",
                ComputeOrdinaryItemFame(item, wornFusionIds, character.Level));
        }

        // 2. Worn special assets: avatars (coat/hair/aura/skin/weapon avatar), pet, pet artifacts, talismans/runes.
        // Pure cosmetic skin slots (11 = aura skin, 33 = pet skin) never grant stats, emblem fame, or adventurer fame.
        foreach (var special in character.Gameplay.SpecialAssets.Items)
        {
            if (special.Location != 3 || special.Slot is 11 or 33)
                continue;
            string name = GetEquipmentMeta(special.Template.TemplateId).ItemName;
            Add("时装 / 宠物 / 护石符文",
                $"{SpecialKindName(special.Template.Kind)} · {(string.IsNullOrWhiteSpace(name) ? $"#{special.Template.TemplateId}" : name)}",
                ComputeSpecialItemFame(special));
        }

        // 2.5 Quick-slot charm equipment (快捷栏装备/符咒, bag slots 3..8). Not part of assets.Worn,
        // so it must be read from the ordinary bag rows; only the first charm by slot is active.
        if (assets is not null && assets.CharacterId == character.Id)
        {
            var quickCharm = LocalEquipmentDurabilityRules.FindQuickSlotCharm(assets);
            if (quickCharm is not null)
            {
                string name = GetEquipmentMeta(quickCharm.Template.TemplateId).ItemName;
                Add("快捷栏符咒", (string.IsNullOrWhiteSpace(name) ? $"#{quickCharm.Template.TemplateId}" : name) + $"（格位 {quickCharm.Slot}）",
                    ComputeOrdinaryItemFame(quickCharm, wornFusionIds, character.Level));
            }
        }

        // 2.6 Account-wide adventure medal (冒险团勋章) + 4 guardian gems + reinforcement.
        // Values from official 110CN data: medal tiers 235..708, gems 46..106 each, +1..+12 = 24..283.
        if (account is not null && character.Level >= _accountFlags.LimitLevel)
            Add("冒险团勋章", "勋章 + 4 守护珠 + 强化", ComputeAccountFlagFame(account));

        // 3. Worn Weiyang jade (location 47, slots 200..208).
        if (assets is not null && assets.CharacterId == character.Id)
        {
            foreach (var item in assets.Items)
            {
                if (item.Location == LocalWeiyangAssetRules.OddInventory
                    && item.Slot is >= 200 and <= 208)
                {
                    string name = GetEquipmentMeta(item.Template.TemplateId).ItemName;
                    bool yurong = item.Template.Weiyang is { NativeSubType: not 0 };
                    string label = (yurong ? "玉荣（不计名望）· " : "辟邪玉 · ") + (string.IsNullOrWhiteSpace(name) ? $"#{item.Template.TemplateId}" : name);
                    Add("辟邪玉", label, ComputeWeiyangJadeFame(item));
                }
            }
        }

        // 4. Collection box fame (per-bead 冒险家名望 from PVF [explain], tag fallback).
        if (account is not null && collectBoxes is not null)
        {
            byte selectedBox = account.Selected?.Gameplay.CollectBox?.Selected ?? 0;
            Add("收集箱", selectedBox == 0 ? "未选择收集箱页签" : $"当前页签 #{selectedBox}",
                ComputeCollectBoxFame(account, collectBoxes, DateTimeOffset.UtcNow));
        }

        // 4.5. 110CN equipment specificity (神界装备特性 / 天赋书) fame ([equipment specificity fame value]).
        var specificitySnapshot = LocalEquipmentSpecificityRules.BuildSnapshot(
            character.Gameplay, wornOrdinary, _growthCatalog ?? Client110GrowthCatalog.Default);
        int specificityFame = LookupEquipmentSpecificityFame(specificitySnapshot.ActiveTierCount);
        if (specificityFame != 0 || specificitySnapshot.ActiveTierCount > 0)
            Add("装备特性", $"已激活 {specificitySnapshot.ActiveTierCount} 档", specificityFame);

        // 5. Preserve explicit/GM stored fame override if higher than computed sum.
        if (character.Stats.Values.TryGetValue("fame", out long stored) && stored > total)
        {
            long diff = stored - total;
            Add("存档覆盖", $"存档内已存名望 {stored} 高于计算值，自动补差", diff);
        }

        if (total < 0) total = 0;
        if (total > int.MaxValue) total = int.MaxValue;
        return new LocalFameBreakdown((uint)total, rows.ToImmutable());
    }


    private long ComputeOrdinaryItemFame(LocalItemAsset item, HashSet<uint>? wornFusionIds, int characterLevel)
    {
        long fame = 0;
        var meta = GetEquipmentMeta(item.Template.TemplateId);
        bool isTitle = item.Slot == 13
            || string.Equals(meta.EquipmentType, "[title name]", StringComparison.OrdinalIgnoreCase);

        // Explicit base fame from PVF .equ. Native 110CN sources:
        //  - [fame table] + [add fame value] (titles, legacy tables)
        //  - [level section ability] ... [fame value] (growth equipment; scales with character level)
        //  - [unique option fame value] (105/110 custom epic base 748)
        //  - top-level [fame value] (low level ordinary gear)
        //  - [add fame value] alone (100-level era gear)
        // Only fall back to the level/rarity estimate when the script carries no explicit base.
        int tableFame = meta.FameTableType is not null && meta.FameTableKey is { } key
            ? LookupTable(meta.FameTableType, key)
            : 0;
        int levelSectionFame = meta.ResolveLevelSectionFame(characterLevel);
        int baseFame;
        if (tableFame > 0)
            baseFame = tableFame + meta.AddFameValue;
        else if (levelSectionFame > 0)
            baseFame = levelSectionFame + meta.AddFameValue;
        else if (meta.UniqueOptionFame > 0)
            baseFame = meta.UniqueOptionFame + meta.AddFameValue;
        else if (meta.DirectFameValue > 0)
            baseFame = meta.DirectFameValue + meta.AddFameValue;
        else if (meta.AddFameValue > 0)
            baseFame = meta.AddFameValue;
        else if (!isTitle && LocalItemRules.WearSlot(item))
        {
            int level = Math.Max(meta.MinimumLevel, item.Template.MinimumLevel);
            baseFame = EstimateEquipmentBaseFame(level, meta.Rarity, item.Attributes.Mythology is not null);
        }
        else baseFame = 0;
        fame += baseFame;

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
        fame += tableFame + meta.AddFameValue + meta.UniqueOptionFame + meta.DirectFameValue;

        if (tableFame == 0 && meta.AddFameValue == 0 && meta.UniqueOptionFame == 0 && meta.DirectFameValue == 0)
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
                    LocalSpecialItemKind.RuneTotem => meta.Rarity switch
                    {
                        // 光芒圣痕神器护石 185；普通/圣痕神器护石 120；圣痕稀有 134；荧光(魔界大战)稀有 87。
                        3 when meta.ItemName.Contains("光芒圣痕", StringComparison.Ordinal) => 185,
                        3 => 120,
                        _ when meta.MinimumLevel >= 100 => 134,
                        _ => 87
                    },
                    // 符文：普通15 / 高级18 / 稀有21 / 神器46。
                    LocalSpecialItemKind.RuneStone => meta.Rarity switch
                    {
                        >= 3 => 46,
                        2 => 21,
                        1 => 18,
                        _ => 15
                    },
                    _ => 0
                };
            }
        }

        // 宠物附魔（creature enchant）：卡片/宝珠附魔存储在宠物 Attributes.Enchantment。
        if (item.Template.Kind == LocalSpecialItemKind.Pet && item.Attributes.Enchantment != 0)
        {
            var enchantMeta = GetStackableMeta(item.Attributes.Enchantment);
            int enchantFame = ResolveEnchantmentFame(enchantMeta, item.Attributes.EnchantUpgradeCount);
            if (enchantFame > 0) fame += enchantFame;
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

    private static readonly int[] AccountFlagTierFame = [235, 315, 415, 509, 606, 708];
    private static readonly int[] GuardianGemTierFame = [46, 58, 72, 88, 106];
    private static readonly int[] AccountFlagUpgradeFame = [0, 24, 47, 71, 94, 118, 142, 165, 189, 212, 236, 259, 283];

    private long ComputeAccountFlagFame(LocalAccountSnapshot account)
    {
        var flag = _accountFlags.ResolveEffective(account.Adventure.AccountFlag);
        long fame = 0;
        int flagRank = ChainRank(_accountFlags.FlagAdvancements, _accountFlags.DefaultFlagItemId, flag.FlagItemId);
        if (flagRank >= 0 && flagRank < AccountFlagTierFame.Length)
            fame += AccountFlagTierFame[flagRank];
        for (int slot = 0; slot < 4; slot++)
        {
            uint gemId = flag.GetGem(slot);
            int gemRank = -1;
            foreach (uint start in _accountFlags.DefaultGemItemIds)
            {
                int rank = ChainRank(_accountFlags.GemAdvancements, start, gemId);
                if (rank >= 0) { gemRank = rank; break; }
            }
            if (gemRank >= 0 && gemRank < GuardianGemTierFame.Length)
                fame += GuardianGemTierFame[gemRank];
        }
        if (flag.UpgradeLevel < AccountFlagUpgradeFame.Length)
            fame += AccountFlagUpgradeFame[flag.UpgradeLevel];
        return fame;
    }

    private static int ChainRank(IReadOnlyDictionary<uint, Client110AccountFlagAdvancementRule> advancements, uint start, uint target)
    {
        uint current = start;
        for (int rank = 0; rank < 16; rank++)
        {
            if (current == target) return rank;
            if (!advancements.TryGetValue(current, out var rule)) return -1;
            current = rule.NextItemId;
        }
        return -1;
    }

    private long ComputeCollectBoxFame(LocalAccountSnapshot account, ILocalCollectBoxes boxes, DateTimeOffset now)
    {
        byte selected = account.Selected?.Gameplay.CollectBox?.Selected ?? 0;
        if (selected == 0) return 0;
        LocalCollectBoxDefinition? box = null;
        foreach (var candidate in boxes.Boxes)
        {
            if (candidate.Enabled && candidate.Index == selected) { box = candidate; break; }
        }
        if (box is null) return 0;
        long total = 0;
        foreach (var bead in LocalCollectBoxRules.Visible(account, box, now))
        {
            int fame = GetStackableMeta(bead.Item.Template.TemplateId).ExplainedFame;
            if (fame <= 0 && bead.Position < box.OptionTags.Length)
            {
                fame = box.OptionTags[bead.Position] switch
                {
                    8 => 15, 9 => 20, 10 => 8, 11 => 10, 12 => 20, 13 => 25, _ => 0
                };
            }
            total += fame;
        }
        return total;
    }

    private long ComputeWeiyangJadeFame(LocalItemAsset item)
    {
        // 玉荣 (virtual subtype 1, slots 201..208) only works inside 未央幻境 and grants no adventurer fame.
        if (item.Template.Weiyang is { NativeSubType: not 0 })
            return 0;
        var meta = GetEquipmentMeta(item.Template.TemplateId);
        // 辟邪玉品级基础名望（官方固定值：稀有30 / 神器45 / 传说67 / 史诗93）。
        long fame = meta.Rarity switch
        {
            4 => 93, // 史诗
            6 => 67, // 传说
            3 => 45, // 神器
            2 => 30, // 稀有
            _ => 0
        };
        // 词条名望：正词条按 value/maxValue * 该词条档位满值名望（76/68/56）向下取整；负词条不计。
        if (_weiyangOdd is not null && item.Attributes.WeiyangOdd is { } odd)
        {
            var resources = _weiyangOdd.GetOptionResources();
            foreach (var option in odd.EnumerateOptions())
            {
                if (option.Value <= 0) continue;
                if (!LocalWeiyangOddNativeTypes.TryGetKey(option.TypeId, out string key)) continue;
                string slot = option.MountingId switch
                {
                    0 => "[real]",
                    1 => "[virtual_red]",
                    2 => "[virtual_blue]",
                    3 => "[virtual_green]",
                    _ => string.Empty
                };
                if (slot.Length == 0) continue;
                var definition = _weiyangOdd.GetOption(key, slot);
                if (definition is null || definition.NativeColumns.Length < 2 || definition.FameTier <= 0) continue;
                int maxValue = definition.NativeColumns[1];
                int maxFame = resources.MaxFameByTier.GetValueOrDefault(definition.FameTier);
                if (maxValue <= 0 || maxFame <= 0) continue;
                int value = Math.Min(option.Value, maxValue);
                fame += (long)value * maxFame / maxValue;
            }
        }
        return fame;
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
        // 110CN emblem fame by native [grade] (PVF has no fame tag on emblems):
        // 0 黯淡 23 / 1 闪耀 26 / 2 华丽 30 / 3 灿烂 36 / 7 玲珑 46;
        // [S socket] platinum: grade>=4 传说 232, otherwise 高级 109.
        if (meta.PlatinumSocket)
            return meta.Grade >= 4 ? 232 : 109;
        return meta.Grade switch
        {
            0 => 23,
            1 => 26,
            2 => 30,
            3 => 36,
            4 => 36,
            5 => 46,
            6 => 46,
            7 => 46,
            _ => meta.Grade >= 7 ? 46 : 23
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

        // [level section ability] blocks carry per-character-level [fame value] entries
        // (growth starter equipment). Collect them separately and strip the blocks so
        // their inner [fame value] is not mistaken for a flat top-level tag.
        var levelSectionFame = ImmutableArray.CreateBuilder<(int Level, int Fame)>();
        string flatText = text;
        if (text.Contains("[level section ability]", StringComparison.OrdinalIgnoreCase))
        {
            foreach (Match section in LevelSectionBlockRegex().Matches(text))
            {
                if (!int.TryParse(section.Groups["level"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sectionLevel))
                    continue;
                var fameMatch = DirectFameValueRegex().Match(section.Groups["body"].Value);
                if (!fameMatch.Success
                    || !int.TryParse(fameMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sectionFame))
                    continue;
                levelSectionFame.Add((sectionLevel, sectionFame));
            }
            flatText = LevelSectionBlockRegex().Replace(text, " ");
        }

        int addFame = 0;
        var addMatch = AddFameValueRegex().Match(flatText);
        if (addMatch.Success && int.TryParse(addMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int af))
            addFame += af;

        int directFame = 0;
        var directMatch = DirectFameValueRegex().Match(flatText);
        if (directMatch.Success && int.TryParse(directMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int df))
            directFame = df;

        int uniqueOptionFame = 0;
        var uniqueMatch = UniqueOptionFameValueRegex().Match(text);
        if (uniqueMatch.Success && int.TryParse(uniqueMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int uf))
            uniqueOptionFame = uf;

        int explainedFame = 0;
        var explainMatch = ExplainedFameValueRegex().Match(text);
        if (explainMatch.Success && int.TryParse(explainMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ef))
            explainedFame = ef;

        int grade = 0;
        var gradeMatch = GradeRegex().Match(text);
        if (gradeMatch.Success)
            int.TryParse(gradeMatch.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out grade);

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

        string itemName = "";
        var nameMatch = ItemNameRegex().Match(text);
        if (nameMatch.Success) itemName = nameMatch.Groups["name"].Value.Trim();

        var (enchantTableType, enchantKeys, enchantAddFame) = ReadEnchantmentFameStages(text);
        return new(tableType, tableKey, addFame, rarity, minLevel, eqType)
        {
            EnchantmentTableType = enchantTableType,
            EnchantmentKeys = enchantKeys,
            EnchantmentAddFame = enchantAddFame,
            DirectFameValue = directFame,
            UniqueOptionFame = uniqueOptionFame,
            ExplainedFame = explainedFame,
            Grade = grade,
            PlatinumSocket = text.Contains("[S socket]", StringComparison.OrdinalIgnoreCase),
            ItemName = itemName,
            LevelSectionFame = levelSectionFame.ToImmutable()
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

    [GeneratedRegex(@"\[unique option fame value\]\s*(?<val>-?\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex UniqueOptionFameValueRegex();

    [GeneratedRegex(@"\[level section ability\]\s*(?<level>-?\d+)(?<body>[\s\S]*?)\[/level section ability\]", RegexOptions.IgnoreCase)]
    private static partial Regex LevelSectionBlockRegex();

    [GeneratedRegex(@"\[fame value\]\s*(?<val>-?\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex DirectFameValueRegex();

    [GeneratedRegex(@"冒险家名望\s*\+\s*(?<val>\d+)")]
    private static partial Regex ExplainedFameValueRegex();

    [GeneratedRegex(@"\[grade\]\s*(?<val>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex GradeRegex();

    [GeneratedRegex(@"\[name\]\s*`(?<name>[^`]*)`", RegexOptions.IgnoreCase)]
    private static partial Regex ItemNameRegex();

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
