using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    /// <summary>
    /// 110CN 神界「装备特性 / 天赋书」（EQUIPMENT_SPECIFICITY_SYSTEM）已保存方案。
    /// null 或空选点表示尚未选择特性。
    /// </summary>
    public LocalEquipmentSpecificitySelection? EquipmentSpecificity { get; init; }
}

/// <summary>
/// 角色持久化保存的装备特性分支与 6 槽节点（110CN 实际开放 5 层，Slot5 恒为 0）。
/// </summary>
public sealed record LocalEquipmentSpecificitySelection(
    byte Category,
    uint Slot0,
    uint Slot1,
    uint Slot2,
    uint Slot3,
    uint Slot4,
    uint Slot5 = 0)
{
    public static LocalEquipmentSpecificitySelection Empty { get; } = new(0, 0, 0, 0, 0, 0, 0);

    public uint GetSlot(int index) => index switch
    {
        0 => Slot0,
        1 => Slot1,
        2 => Slot2,
        3 => Slot3,
        4 => Slot4,
        5 => Slot5,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    public byte SelectedCount
    {
        get
        {
            byte count = 0;
            if (Slot0 > 0) count++;
            if (Slot1 > 0) count++;
            if (Slot2 > 0) count++;
            if (Slot3 > 0) count++;
            if (Slot4 > 0) count++;
            if (Slot5 > 0) count++;
            return count;
        }
    }

    public bool IsEmpty => Category == 0 || SelectedCount == 0;
}

/// <summary>
/// 实时计算后的角色装备特性快照（用于 N2432、N2 Mode1/Mode3 头部及名望计算）。
/// </summary>
public readonly record struct LocalEquipmentSpecificitySnapshot(
    uint TotalOptionLevel,
    byte UnlockedPoints,
    byte Category,
    byte SelectedCount,
    uint Slot0,
    uint Slot1,
    uint Slot2,
    uint Slot3,
    uint Slot4,
    uint Slot5)
{
    public static LocalEquipmentSpecificitySnapshot Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    public int ActiveTierCount => Math.Min(SelectedCount, UnlockedPoints);
}

public sealed record Client110EquipmentSpecificityCost(long Gold, ImmutableArray<Client110MaterialRequirement> Materials);

/// <summary>
/// 110CN PVF etc/newrandomoption/equipmentspecificity.etc 规则表（带实证离线默认值）。
/// </summary>
public sealed record Client110EquipmentSpecificityTable(
    ImmutableArray<int> RequiredOptionLevels,
    ImmutableDictionary<byte, ImmutableArray<ImmutableHashSet<uint>>> TierNodesByCategory,
    ImmutableDictionary<int, int> InviolabilityBonusByLevel)
{
    public const int WireSlotCount = 6;
    public const int DefaultTierCount = 5;

    public ImmutableArray<Client110EquipmentSpecificityCost> TierCosts { get; init; } =
        Enumerable.Repeat(new Client110EquipmentSpecificityCost(75_000, [new(10327283, 90), new(10344910, 156)]),
            DefaultTierCount).ToImmutableArray();

    private static readonly ImmutableArray<int> DefaultThresholds = [1, 120, 240, 360, 480];

    private static readonly ImmutableArray<ImmutableHashSet<uint>> DefaultCategoryTiers =
    [
        ImmutableHashSet.Create(1u, 2u, 3u, 4u),
        ImmutableHashSet.Create(13u, 14u),
        ImmutableHashSet.Create(5u, 6u, 7u, 8u),
        ImmutableHashSet.Create(17u, 18u),
        ImmutableHashSet.Create(9u, 10u, 11u, 12u)
    ];

    public static Client110EquipmentSpecificityTable Default { get; } = CreateDefault();

    private static Client110EquipmentSpecificityTable CreateDefault()
    {
        var categories = ImmutableDictionary.CreateBuilder<byte, ImmutableArray<ImmutableHashSet<uint>>>();
        for (byte cat = 1; cat <= 6; cat++)
            categories[cat] = DefaultCategoryTiers;

        var inviolability = ImmutableDictionary.CreateBuilder<int, int>();
        for (int lv = 61; lv <= 80; lv++)
            inviolability[lv] = (lv - 60) * 4;

        return new Client110EquipmentSpecificityTable(
            DefaultThresholds,
            categories.ToImmutable(),
            inviolability.ToImmutable());
    }

    public int LookupInviolabilityBonus(int optionLevel)
        => optionLevel > 0 && InviolabilityBonusByLevel.TryGetValue(optionLevel, out int bonus) && bonus > 0
            ? bonus
            : 0;
}

public static class LocalEquipmentSpecificityRules
{
    private const ulong DefaultMax105OptionExp = 2_808_799UL;

    public static LocalEquipmentSpecificitySelection ReadSelection(LocalGameplayProfile? profile)
        => profile?.EquipmentSpecificity is { IsEmpty: false } sel ? sel : LocalEquipmentSpecificitySelection.Empty;

    /// <summary>
    /// 复刻 DNF.exe 0x49f060：汇总角色穿戴装备对神界装备特性的等级贡献。
    /// - 110 仙界穿戴装备（group 110）：直接累加仙界词条等级 (1..40)
    /// - 领域之主（不可侵犯）穿戴装备：按 [inviolability bonus] 映射表累加 (61..80 -> 4..80)
    /// - 普通 105 未升神装备：贡献 0
    /// </summary>
    public static uint ComputeTotalOptionLevel(
        IReadOnlyList<LocalItemAsset> worn,
        ILocalClient110GrowthCatalog? catalog = null)
    {
        if (worn is null || worn.Count == 0)
            return 0u;

        var table = catalog?.GetEquipmentSpecificityTable() ?? Client110EquipmentSpecificityTable.Default;
        ulong max105Exp = catalog?.MaxExp(isSeon110: false) ?? DefaultMax105OptionExp;
        long total = 0;

        foreach (var item in worn)
        {
            if (item is null || item.Slot == 13 || !LocalItemRules.WearSlot(item))
                continue;

            var effectiveOpt = catalog is not null
                ? LocalClient110GrowthRules.ResolveEffectiveOptions(item, catalog)
                : item.Attributes.Epic110Options;
            if (effectiveOpt is not { OptionExp: > 0 })
                continue;

            var equipMeta = catalog?.InspectEquipment(item.Template.TemplateId);
            if (equipMeta is { IsInviolability: true })
            {
                int lv105 = catalog!.LevelForExp(effectiveOpt.OptionExp, isSeon110: false);
                total += table.LookupInviolabilityBonus(lv105);
                continue;
            }

            int minLevel = Math.Max(equipMeta?.MinimumLevel ?? 0, item.Template.MinimumLevel);
            bool isSeon110 = minLevel >= 110 || effectiveOpt.OptionExp > max105Exp;
            if (!isSeon110)
                continue;

            int seonLv = catalog is not null
                ? catalog.LevelForExp(effectiveOpt.OptionExp, isSeon110: true)
                : EstimateSeon110LevelFallback(effectiveOpt.OptionExp);
            if (seonLv > 0)
                total += seonLv;
        }

        if (total <= 0) return 0u;
        return total > int.MaxValue ? (uint)int.MaxValue : (uint)total;
    }

    /// <summary>
    /// 复刻 DNF.exe 0x49c380：按 [required option level] 门槛表计算最大可点层数 (0..5)。
    /// </summary>
    public static byte ComputeUnlockedPoints(
        uint totalOptionLevel,
        Client110EquipmentSpecificityTable? table = null)
    {
        var thresholds = (table ?? Client110EquipmentSpecificityTable.Default).RequiredOptionLevels;
        int limit = Math.Min(thresholds.Length, Client110EquipmentSpecificityTable.WireSlotCount);
        byte unlocked = 0;
        for (int i = 0; i < limit; i++)
        {
            int req = thresholds[i];
            if (req <= 0 || totalOptionLevel < (uint)req)
                break;
            unlocked = (byte)(i + 1);
        }
        return unlocked;
    }

    public static LocalEquipmentSpecificitySnapshot BuildSnapshot(
        LocalCharacter character,
        LocalAssetsSnapshot? assets = null,
        ILocalClient110GrowthCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(character);
        IReadOnlyList<LocalItemAsset> worn = assets is not null && assets.CharacterId == character.Id
            ? assets.Worn
            : character.Worn;
        return BuildSnapshot(character.Gameplay, worn, catalog);
    }

    public static LocalEquipmentSpecificitySnapshot BuildSnapshot(
        LocalGameplayProfile? profile,
        IReadOnlyList<LocalItemAsset> worn,
        ILocalClient110GrowthCatalog? catalog = null)
    {
        uint totalLevel = ComputeTotalOptionLevel(worn, catalog);
        var table = catalog?.GetEquipmentSpecificityTable() ?? Client110EquipmentSpecificityTable.Default;
        byte unlocked = ComputeUnlockedPoints(totalLevel, table);
        var sel = ReadSelection(profile);
        return new LocalEquipmentSpecificitySnapshot(
            TotalOptionLevel: totalLevel,
            UnlockedPoints: unlocked,
            Category: sel.Category,
            SelectedCount: sel.SelectedCount,
            Slot0: sel.Slot0,
            Slot1: sel.Slot1,
            Slot2: sel.Slot2,
            Slot3: sel.Slot3,
            Slot4: sel.Slot4,
            Slot5: sel.Slot5);
    }

    public static LocalEquipmentSpecificitySelection ValidateAndNormalizeSelection(
        uint totalOptionLevel,
        byte category,
        byte requestedSelectedCount,
        ReadOnlySpan<uint> slots,
        Client110EquipmentSpecificityTable? table = null)
    {
        if (slots.Length != Client110EquipmentSpecificityTable.WireSlotCount)
            throw new InvalidDataException("Equipment specificity requires exactly 6 slot entries");

        byte actualCount = 0;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] > 0)
                actualCount++;
        }

        if (actualCount != requestedSelectedCount)
            throw new InvalidDataException($"Equipment specificity selected count mismatch: header={requestedSelectedCount}, actual={actualCount}");

        // 全 0 槽位视为合法清空/重置（即使客户端仍携带当前页签 category）
        if (actualCount == 0)
            return LocalEquipmentSpecificitySelection.Empty;

        var rules = table ?? Client110EquipmentSpecificityTable.Default;
        if (!rules.TierNodesByCategory.TryGetValue(category, out var tiers) || tiers.IsDefaultOrEmpty)
            throw new InvalidDataException($"Unsupported equipment specificity category {category}");

        byte unlocked = ComputeUnlockedPoints(totalOptionLevel, rules);
        if (actualCount > unlocked)
            throw new InvalidDataException($"Equipment specificity points exceeded: requested={actualCount}, unlocked={unlocked}, totalOptionLevel={totalOptionLevel}");

        for (int i = 0; i < slots.Length; i++)
        {
            uint nodeId = slots[i];
            if (nodeId == 0)
                continue;

            if (i >= tiers.Length || !tiers[i].Contains(nodeId))
                throw new InvalidDataException($"Invalid equipment specificity node {nodeId} for category={category}, tier={i + 1}");
        }

        return new LocalEquipmentSpecificitySelection(
            Category: category,
            Slot0: slots[0],
            Slot1: slots[1],
            Slot2: slots[2],
            Slot3: slots[3],
            Slot4: slots[4],
            Slot5: slots[5]);
    }

    public static LocalGameplayProfile WithSelection(
        LocalGameplayProfile profile,
        LocalEquipmentSpecificitySelection selection)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var normalized = selection.IsEmpty ? null : selection;
        return profile with { EquipmentSpecificity = normalized };
    }

    // 离线无目录回退：仅按 110 仙 1..40 起点经验做保底估算（与 DefaultSeon110Exp[1] 对齐）
    private static int EstimateSeon110LevelFallback(ulong optionExp)
        => optionExp >= DefaultMax105OptionExp ? 1 : 0;
}
