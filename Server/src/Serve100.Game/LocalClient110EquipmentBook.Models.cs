using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// ======================== 110CN 装备之力魔法书：领域数据模型 ========================

/// <summary>
/// 110CN 材料需求（支持 PVF [replace need item] 自动替代，例如 10327283 金绿柱石 ↔ 10334795 无法交易金绿柱石）。
/// </summary>
public sealed record Client110MaterialRequirement(
    uint MaterialId,
    uint Count,
    ImmutableArray<uint> ReplaceMaterialIds = default);

/// <summary>
/// 105 → 110 仙界装备升神规则（etc/newrandomoption/equipmentupgrade.etc）。
/// </summary>
public sealed record Client110SeonUpgradeRule(
    uint SourceTemplateId,
    uint TargetTemplateId,
    ulong RequiredOptionExp,
    long GoldCost,
    ImmutableArray<Client110MaterialRequirement> Materials);

/// <summary>
/// 105 → 110 贴膜融合升级规则（etc/110lvability/amalgamationupgrade.cos）。
/// </summary>
public sealed record Client110FusionUpgradeRule(
    int Group,
    uint SourceFusionId,
    uint TargetFusionId,
    long GoldCost,
    ImmutableArray<Client110MaterialRequirement> Materials);

/// <summary>
/// 110CN 融合装备同系列变换规则（etc/epicitemexchange.etc + etc/equipmentgrouping.etc 组 6/7/8/9/18）。
/// </summary>
public sealed record Client110FusionExchangeRule(
    uint ExchangeType,
    ImmutableHashSet<uint> EquipmentPool,
    long GoldCost,
    ImmutableArray<Client110MaterialRequirement> Materials,
    bool BanTransportStone = true);

/// <summary>
/// 110CN 装备融合 / 分离规则（etc/equipmentupgradesystem.etc Group 5/6/7/8/15/16/18/19 + mistgearupgrade.etc）。
/// </summary>
public sealed record Client110FusionRecipe(
    byte Group,
    uint DonorTemplateId,
    int MinTargetLevel,
    int MaxTargetLevel,
    ImmutableHashSet<int> TargetRarities,
    bool IgnoreArmorTexture,
    bool IsWeaponFusion,
    bool IsMistGearPart,
    long GoldCost,
    ImmutableArray<Client110MaterialRequirement> Materials,
    long SeparateGoldCost,
    ImmutableArray<Client110MaterialRequirement> SeparateMaterials,
    uint SeparateReturnItemId = 0);

/// <summary>
/// 110CN 装备铭刻规则（etc/equipmentupgradesystem.etc [equip carving]）。
/// </summary>
public sealed record Client110CarvingRule(
    long GoldCost,
    uint MaterialId,
    uint MaterialCount,
    ImmutableArray<(int SourceMin, int SourceMax, int TargetMin, int TargetMax)> LevelPairs,
    ImmutableHashSet<int> SourceRarities,
    ImmutableHashSet<int> TargetRarities);

/// <summary>
/// 110CN 巴卡尔融合武器系统全套规则（etc/customability/bakalsraid/bakalsraidweapon.cos + .lst + upgrade.lst）。
/// </summary>
public sealed record Client110BakalWeaponRules(
    ImmutableHashSet<uint> Slot0Weapons,
    ImmutableHashSet<uint> Slot1Weapons,
    ImmutableHashSet<uint> Slot2Weapons,
    ImmutableDictionary<int, uint> OutputByKey,
    ImmutableArray<uint> OutputWeapons,
    ImmutableArray<Client110MaterialRequirement> CraftMaterials,
    ImmutableArray<Client110MaterialRequirement> ChangeOptionMaterials,
    ImmutableArray<byte> NormalOptionPool,
    ImmutableArray<byte> UpgradeOptionPool,
    ImmutableDictionary<byte, byte> NormalToUpgradeConflict,
    ImmutableHashSet<uint> OpenCubeIds,
    ImmutableHashSet<uint> RerollCubeIds,
    byte DefaultUpgradeOption = 181);

/// <summary>
/// 巴卡尔武器龙焰第 3 词条待确认候选态（暂存于角色 Gameplay 或会话，C2091 生成、C2092 确认保留/应用）。
/// </summary>
public sealed record LocalBakalPendingRoll(
    Guid WeaponInstanceId,
    uint WeaponTemplateId,
    byte CandidateOption0,
    byte CandidateOption1,
    byte CandidateOption2) : IModuleState
{
    internal LocalCommerceOwnerScope? Owner { get; init; }
    internal ImmutableArray<byte> WeaponCore { get; init; }
}

// ======================== 110CN 装备之力魔法书：8 条新增原子命令 ========================

/// <summary>C2134：105 史诗升神 → 110 仙界装备。</summary>
public sealed record LocalClient110SeonUpgradeCommand(
    ushort Sequence,
    byte TargetList,
    ushort TargetSlot) : SessionCommand;

/// <summary>C1721：铭刻 (CarvingType=0/1) &amp; 融合升级/贴膜升神 (CarvingType=2)。</summary>
public sealed record LocalClient110CarvingOrFusionUpgradeCommand(
    ushort Sequence,
    byte CarvingType,
    ushort SourceSlot,
    uint SourceItemId,
    ushort TargetSlot,
    uint TargetItemId,
    byte KeepFlag0,
    byte KeepFlag1,
    byte KeepFlag2,
    int CostType,
    byte SourceList,
    byte TargetList,
    int PortableTemplateId) : SessionCommand;

/// <summary>C1738：110CN 装备融合 (IsMistGear=0) &amp; 星辰百变赋予 (IsMistGear=1)。</summary>
public sealed record LocalClient110FusionCommand(
    ushort Sequence,
    ushort TargetSlot,
    uint TargetItemId,
    byte TargetList,
    ushort MaterialSlot,
    uint MaterialItemId,
    byte MaterialList,
    int ExtraParam,
    byte IsMistGearFlag) : SessionCommand;

/// <summary>C1739：110CN 装备分离 (IsMistGear=0) &amp; 星辰百变提炼 (IsMistGear=1)。</summary>
public sealed record LocalClient110SeparationCommand(
    ushort Sequence,
    ushort TargetSlot,
    uint TargetItemId,
    byte TargetList,
    byte IsMistGearFlag) : SessionCommand;

/// <summary>C1740：110CN 老融合武器/装备属性变更。</summary>
public sealed record LocalClient110FusionRerollCommand(
    ushort Sequence,
    ushort TargetSlot,
    byte TargetList,
    byte Mode,
    ushort MaterialSlot) : SessionCommand;

/// <summary>C2074：巴卡尔融合武器制作（3 把龙武 + 材料 → 焚烬龙焰）。</summary>
public sealed record LocalClient110BakalWeaponCraftCommand(
    ushort Sequence,
    ushort WeaponSlot0,
    ushort WeaponSlot1,
    ushort WeaponSlot2,
    ushort MaterialSlot0,
    ushort MaterialSlot1,
    ushort MaterialSlot2,
    ushort SelectedTargetIndex) : SessionCommand;

/// <summary>C2075：巴卡尔融合武器第 1/2 条自选属性变更。</summary>
public sealed record LocalClient110BakalWeaponOptionChangeCommand(
    ushort Sequence,
    ushort TargetSlot,
    uint TargetItemId,
    byte TargetList,
    byte OptionIndex,
    byte NewOptionId) : SessionCommand;

/// <summary>C2091：巴卡尔融合武器龙焰第 3 词条赋予/洗练（生成候选属性）。</summary>
public sealed record LocalClient110BakalWeaponFlameRollCommand(
    ushort Sequence,
    byte TargetList,
    ushort WeaponSlot,
    ushort CubeSlot) : SessionCommand;

/// <summary>C2092：巴卡尔融合武器龙焰洗练结果应用(0)/保留(1)。</summary>
public sealed record LocalClient110BakalWeaponFlameApplyCommand(
    ushort Sequence,
    ushort TargetSlot,
    uint TargetItemId,
    byte ApplyNewOption,
    byte CandidateOption0 = 0,
    byte CandidateOption1 = 0,
    byte CandidateOption2 = 0) : SessionCommand
{
    internal LocalBakalPendingRoll? ExpectedRoll { get; init; }
}

/// <summary>C1903：巴卡尔融合武器龙焰自动连续洗练（在目标词条集合内连洗至命中或晶体耗尽）。</summary>
public sealed record LocalClient110BakalWeaponAutoRollCommand(
    ushort Sequence,
    byte SubType,
    byte Kind,
    ushort WeaponSlot,
    byte WeaponList,
    ushort CubeSlot,
    ImmutableArray<uint> TargetOptionIds) : SessionCommand;
