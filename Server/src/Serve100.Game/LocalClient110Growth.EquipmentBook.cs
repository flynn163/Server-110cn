using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>
/// 110CN「装备之力魔法书」全套领域事务规则（严格确定性纯函数，原生支持 SQLite + MySQL 双库原子提交）：
/// 1. C2134 105→110 仙界装备升神
/// 2. C1721 铭刻 (type=0/1) &amp; 融合升级/贴膜升神 (type=2)
/// 3. C1561 融合装备同系列变换分流 (组 6/7/8/9/18)
/// 4. C1738/C1739/C1740 110CN 装备融合/分离/星辰赋予提炼/融合属性重调
/// 5. C2074/C2075/C2091/C2092/C1903 巴卡尔融合武器制作/属性变更/龙焰洗练与自动连洗
/// </summary>
public static partial class LocalClient110GrowthRules
{
    private const int FusionOptionOffset = 0x72; // ItemRow[114..116]

    private static InvalidDataException NativeError(ushort code, string message)
    {
        var ex = new InvalidDataException(message);
        ex.Data[LocalEquipmentCraftRules.NativeErrorKey] = code;
        return ex;
    }

    // ======================== 通用材料扣除（含共享材料栏 & 替代材料自动组合） ========================

    private static void DebitMaterials(
        LocalAssetsSnapshot before,
        ImmutableArray<LocalItemAsset> allRows,
        ImmutableArray<LocalAssetDebit>.Builder debits,
        ImmutableArray<Client110MaterialRequirement> requirements,
        long now)
    {
        if (requirements.IsDefaultOrEmpty) return;

        // 同一笔事务中避免对同一物品槽重复扣超，记录每个 InstanceId 的剩余可扣数
        var remainingById = new Dictionary<Guid, uint>(allRows.Length);
        foreach (var row in allRows)
            remainingById[row.InstanceId] = row.Count;
        foreach (var debit in debits)
        {
            if (remainingById.TryGetValue(debit.InstanceId, out uint left))
                remainingById[debit.InstanceId] = left > debit.Count ? left - debit.Count : 0;
        }

        foreach (var req in requirements)
        {
            if (req.MaterialId == 0 || req.Count == 0) continue;
            uint need = req.Count;

            // 优先消耗不可交易替代材料（如 10334795 [无法交易]金绿柱石），不足时再消耗主材料（10327283 金绿柱石）
            var priorityIds = new List<uint>();
            if (!req.ReplaceMaterialIds.IsDefaultOrEmpty)
                priorityIds.AddRange(req.ReplaceMaterialIds);
            priorityIds.Add(req.MaterialId);

            foreach (uint matId in priorityIds)
            {
                if (need == 0) break;
                // 优先扣除角色普通背包与共享材料栏 (Location==0)，不足时回退扣除账号金库 (12)、个人仓库 (2) 与扩展个人仓库 (0x31)
                // DNF.exe 0x140987360 -> 0x14467c1c0 实证：装备升神等魔法书 UI 启用自动使用金库材料后汇总 0/2/0x31/12
                foreach (byte loc in (ReadOnlySpan<byte>)[0, 12, 2, LocalItemRules.ExtendedPersonalCargoLocation])
                {
                    if (need == 0) break;
                    foreach (var row in allRows
                        .Where(r => r.Location == loc
                            && r.Template.TemplateId == matId
                            && r.Template.Kind == LocalItemKind.Stackable
                            && (loc == 12 && r.Slot < before.AccountCargoCapacity
                                || loc == 2 && r.Slot < before.PersonalCargoCapacity
                                || loc == LocalItemRules.ExtendedPersonalCargoLocation && r.Slot < before.ExtendedPersonalCargoCapacity
                                || loc == 0 && (LocalItemQuickSlots.OpenInventory(r, before) || LocalSharedMaterialRules.IsShared(r)))
                            && !r.Attributes.Locked
                            && !LocalFixedExpirationPolicy.IsExpired(r, now))
                        .OrderBy(r => r.Slot))
                    {
                        uint avail = remainingById.TryGetValue(row.InstanceId, out uint rem) ? rem : row.Count;
                        if (avail == 0) continue;
                        uint take = Math.Min(need, avail);
                        debits.Add(new LocalAssetDebit(row.InstanceId, take, row));
                        remainingById[row.InstanceId] = avail - take;
                        need -= take;
                        if (need == 0) break;
                    }
                }
            }

            if (need != 0)
                throw NativeError(22, $"Insufficient material {req.MaterialId} (missing {need})");
        }
    }

    private static void RequireGold(LocalAssetsSnapshot before, long goldCost)
    {
        if (goldCost < 0) throw new InvalidDataException("Negative gold cost");
        if (before.Gold < goldCost)
            throw NativeError(22, $"Insufficient gold (need {goldCost}, have {before.Gold})");
    }

    private static LocalItemAsset ReplaceTemplatePreservingAll(
        LocalItemAsset source,
        LocalItemTemplate targetTemplate,
        LocalItemAttributes? updatedAttributes = null,
        byte[]? customRaw119 = null)
    {
        byte[] raw = customRaw119 ?? source.Raw119.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), targetTemplate.TemplateId);
        var attrs = updatedAttributes ?? source.Attributes;
        ushort durability = Math.Min(attrs.Durability, targetTemplate.MaximumDurability);
        if (durability != attrs.Durability)
        {
            attrs = attrs with { Durability = durability };
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), durability);
        }
        return source with
        {
            Template = targetTemplate,
            Attributes = attrs,
            Raw119 = raw.ToImmutableArray()
        };
    }

    private static LocalItemAsset UpgradeEquipmentAt(
        LocalAssetsSnapshot before, ImmutableArray<LocalItemAsset> rows, byte list, ushort slot)
    {
        var item = rows.SingleOrDefault(r => r.Location == list && r.Slot == slot)
            ?? throw new InvalidDataException("Upgrade or carving equipment is absent");
        if (item.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment) || item.Count != 1
            || !(LocalItemQuickSlots.OpenInventory(item, before) || list == 3 && LocalItemRules.WearSlot(item)))
            throw new InvalidDataException("Upgrade or carving requires equipment in an open inventory or worn slot");
        return item;
    }

    // ======================== 1. C2134: 105 → 110 仙界装备升神 ========================

    private static LocalClient110GrowthPlan PlanSeonUpgrade(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110SeonUpgradeCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        var rows = LocalItemRules.All(before);
        var source = UpgradeEquipmentAt(before, rows, cmd.TargetList, cmd.TargetSlot);
        if (source.Attributes.Locked)
            throw NativeError(214, "Seon upgrade equipment is locked");

        var rule = catalog.FindSeonUpgrade(source.Template.TemplateId)
            ?? throw new InvalidDataException("Equipment is not eligible for Seon 110 upgrade");
        var targetTemplate = catalog.PrepareEquipmentTemplate(rule.TargetTemplateId)
            ?? throw new InvalidDataException("Seon 110 target equipment template is unavailable");

        var effOpt = ResolveEffectiveOptions(source, catalog) ?? new LocalEpic110OptionState();
        if (effOpt.OptionExp < rule.RequiredOptionExp)
            throw new InvalidDataException($"Seon upgrade requires option exp >= {rule.RequiredOptionExp} (current {effOpt.OptionExp})");

        RequireGold(before, rule.GoldCost);
        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        DebitMaterials(before, rows, debits, rule.Materials, now);

        ulong seonStartExp = Math.Max(effOpt.OptionExp, catalog.ExpForLevel(1, isSeon110: true));
        var nextOpt = effOpt with { OptionExp = seonStartExp, ExtraFlags = (byte)(effOpt.ExtraFlags | 0x01) };
        var upgraded = ReplaceTemplatePreservingAll(
            source,
            targetTemplate,
            source.Attributes with { Epic110Options = nextOpt });

        var next = LocalAssetMutations.PlanChange(account, before, debits.ToImmutable(), [], new(Gold: -rule.GoldCost));
        next = LocalItemRules.WithItems(next, LocalItemRules.All(next).Select(r => r.InstanceId == source.InstanceId ? upgraded : r));
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(
            cmd, now, seed, character, next,
            new LocalClient110GrowthResult(ResultItemId: targetTemplate.TemplateId, ResultSlot: upgraded.Slot)
            { ResultList = cmd.TargetList },
            catalog);
    }

    // ======================== 2. C1721: 铭刻 (type=0/1) & 融合升级/贴膜升神 (type=2) ========================

    private static LocalClient110GrowthPlan PlanCarvingOrFusionUpgrade(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110CarvingOrFusionUpgradeCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.CarvingType == 2)
            return PlanFusionUpgrade(account, before, character, cmd, catalog, now, seed);
        if (cmd.CarvingType is 0 or 1)
            return PlanEquipmentCarving(account, before, character, cmd, catalog, now, seed);
        throw new InvalidDataException($"Unsupported C1721 carving type {cmd.CarvingType}");
    }

    private static LocalClient110GrowthPlan PlanFusionUpgrade(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110CarvingOrFusionUpgradeCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        var rows = LocalItemRules.All(before);
        var source = UpgradeEquipmentAt(before, rows, cmd.SourceList, cmd.SourceSlot);
        if (cmd.SourceItemId != 0 && source.Template.TemplateId != cmd.SourceItemId)
            throw new InvalidDataException("Fusion upgrade source template mismatch");
        if (source.Attributes.Locked)
            throw NativeError(214, "Fusion upgrade equipment is locked");

        var attached = source.Attributes.Amalgamation;
        var rule = catalog.FindFusionUpgrade(attached?.SourceTemplateId ?? source.Template.TemplateId)
            ?? throw new InvalidDataException("Equipment or attached fusion is ineligible for fusion upgrade");

        // 已融合时，原生预览的前后两栏可以都是承载贴膜的装备本体。
        bool sameBasePreview = attached is not null && cmd.TargetSlot == ushort.MaxValue
            && cmd.SourceItemId == source.Template.TemplateId && cmd.TargetItemId == source.Template.TemplateId;
        if (cmd.TargetItemId != 0 && cmd.TargetItemId != rule.TargetFusionId && !sameBasePreview)
            throw new InvalidDataException("Requested fusion upgrade target differs from PVF mapping");

        RequireGold(before, rule.GoldCost);
        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        DebitMaterials(before, rows, debits, rule.Materials, now);

        LocalItemAsset updated;
        if (attached is not null)
        {
            byte nextGroup = catalog.FindFusionRecipe(rule.TargetFusionId)?.Group
                ?? (rule.Group == 1 ? (byte)15 : (byte)16);
            updated = source with
            {
                Attributes = source.Attributes with
                {
                    Amalgamation = attached with { SourceTemplateId = rule.TargetFusionId, Group = nextGroup }
                }
            };
        }
        else
        {
            var nextTemplate = catalog.PrepareEquipmentTemplate(rule.TargetFusionId)
                ?? throw new InvalidDataException("Upgraded Seon fusion template is unavailable");
            updated = ReplaceTemplatePreservingAll(source, nextTemplate);
        }

        var next = LocalAssetMutations.PlanChange(account, before, debits.ToImmutable(), [], new(Gold: -rule.GoldCost));
        next = LocalItemRules.WithItems(next, LocalItemRules.All(next).Select(r => r.InstanceId == source.InstanceId ? updated : r));
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(
            cmd, now, seed, character, next,
            new LocalClient110GrowthResult(ResultFlag: cmd.CarvingType,
                ResultItemId: sameBasePreview ? updated.Template.TemplateId : rule.TargetFusionId, ResultSlot: updated.Slot)
            { ResultList = cmd.SourceList },
            catalog);
    }

    private static LocalClient110GrowthPlan PlanEquipmentCarving(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110CarvingOrFusionUpgradeCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.SourceList == cmd.TargetList && cmd.SourceSlot == cmd.TargetSlot)
            throw new InvalidDataException("Equipment carving source and target slots are invalid");

        var rows = LocalItemRules.All(before);
        var donor = UpgradeEquipmentAt(before, rows, cmd.SourceList, cmd.SourceSlot);
        var target = UpgradeEquipmentAt(before, rows, cmd.TargetList, cmd.TargetSlot);
        if (cmd.SourceItemId != 0 && donor.Template.TemplateId != cmd.SourceItemId
            || cmd.TargetItemId != 0 && target.Template.TemplateId != cmd.TargetItemId)
            throw new InvalidDataException("Carving equipment template changed");
        if (donor.InstanceId == target.InstanceId || donor.Attributes.Locked || target.Attributes.Locked)
            throw NativeError(214, "Carving equipment is locked or identical");
        if (donor.Template.Kind != target.Template.Kind || donor.Template.WornSlot != target.Template.WornSlot)
            throw new InvalidDataException("Carving requires same-part equipment");

        var rule = catalog.GetCarvingRule() ?? new Client110CarvingRule(
            25_000, 10312876u, 5,
            [(95, 95, 96, 100), (96, 100, 105, 105), (105, 105, 110, 110), (105, 110, 105, 110)],
            [3, 4, 6, 7], [3, 4, 6, 7]);
        bool levelOk = rule.LevelPairs.Any(p =>
            donor.Template.MinimumLevel >= p.SourceMin && donor.Template.MinimumLevel <= p.SourceMax
            && target.Template.MinimumLevel >= p.TargetMin && target.Template.MinimumLevel <= p.TargetMax);
        if (!levelOk)
            throw new InvalidDataException("Carving level range is ineligible");

        var a = donor.Attributes;
        bool hasSockets = donor.Raw119.Length == 119 && donor.Raw119[60] > 0;
        if (!hasSockets && a.Reinforcement == 0 && a.Forge == 0 && a.Enchantment == 0 && a.AmplificationType == 0)
            throw new InvalidDataException("Carving donor has no crafting attributes to transfer");

        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        long goldCost = 0;
        if (cmd.PortableTemplateId > 0)
        {
            uint pid = (uint)cmd.PortableTemplateId;
            var voucher = rows.Where(r => r.Template.TemplateId == pid && r.Template.Kind == LocalItemKind.Stackable
                    && r.Count > 0 && LocalItemQuickSlots.OpenInventory(r, before)
                    && LocalItemRules.OrdinaryUsable(r) && !LocalFixedExpirationPolicy.IsExpired(r, now))
                .OrderBy(r => r.Slot).FirstOrDefault()
                ?? throw new InvalidDataException("Portable carving voucher is absent or unavailable");
            debits.Add(new LocalAssetDebit(voucher.InstanceId, 1, voucher));
        }
        else
        {
            // 110CN [equip carving] [material] 为单选消耗（例如 0=25,000 金币 或 10312876=5 堇青石）。
            // 同时兼容客户端传材料模板 ID (0 / 10312876) 或选项下标 (0 / 1)。
            bool useMaterial = rule.MaterialId != 0 && rule.MaterialCount != 0
                && (cmd.CostType == (int)rule.MaterialId || cmd.CostType == 1 || (cmd.CostType < 0 && rule.GoldCost <= 0));
            if (useMaterial)
            {
                DebitMaterials(before, rows, debits, [new Client110MaterialRequirement(rule.MaterialId, rule.MaterialCount)], now);
            }
            else if (cmd.CostType is 0 or < 0)
            {
                goldCost = rule.GoldCost;
                RequireGold(before, goldCost);
            }
            else
            {
                throw new InvalidDataException($"Unsupported carving cost option {cmd.CostType}");
            }
        }

        bool moveUpgrade = cmd.KeepFlag0 != 0 || (cmd.KeepFlag0 == 0 && cmd.KeepFlag1 == 0 && cmd.KeepFlag2 == 0);
        bool moveEnchant = cmd.KeepFlag1 != 0 || (cmd.KeepFlag0 == 0 && cmd.KeepFlag1 == 0 && cmd.KeepFlag2 == 0);
        bool moveForge = cmd.KeepFlag2 != 0 || (cmd.KeepFlag0 == 0 && cmd.KeepFlag1 == 0 && cmd.KeepFlag2 == 0);

        var nextDonorAttr = a with
        {
            Reinforcement = moveUpgrade ? (byte)0 : a.Reinforcement,
            AmplificationType = moveUpgrade ? (byte)0 : a.AmplificationType,
            AmplificationValue = moveUpgrade ? (ushort)0 : a.AmplificationValue,
            InitialAmplification = false,
            Enchantment = moveEnchant ? 0u : a.Enchantment,
            EnchantUpgradeCount = moveEnchant ? (byte)0 : a.EnchantUpgradeCount,
            Forge = moveForge ? (byte)0 : a.Forge
        };
        var nextTargetAttr = target.Attributes with
        {
            Reinforcement = moveUpgrade ? a.Reinforcement : target.Attributes.Reinforcement,
            AmplificationType = moveUpgrade ? a.AmplificationType : target.Attributes.AmplificationType,
            AmplificationValue = moveUpgrade ? a.AmplificationValue : target.Attributes.AmplificationValue,
            InitialAmplification = false,
            Enchantment = moveEnchant ? a.Enchantment : target.Attributes.Enchantment,
            EnchantUpgradeCount = moveEnchant ? a.EnchantUpgradeCount : target.Attributes.EnchantUpgradeCount,
            Forge = moveForge ? a.Forge : target.Attributes.Forge,
            Inherited = true
        };

        var clearedDonor = SyncCraftCore(donor, nextDonorAttr);
        var carvedTarget = SyncCraftCore(target, nextTargetAttr);
        (clearedDonor, carvedTarget) = LocalEquipmentSocketRules.MoveForInheritance(clearedDonor, carvedTarget);

        var next = LocalAssetMutations.PlanChange(account, before, debits.ToImmutable(), [], new(Gold: -goldCost));
        next = LocalItemRules.WithItems(next, LocalItemRules.All(next).Select(r =>
            r.InstanceId == donor.InstanceId ? clearedDonor :
            r.InstanceId == target.InstanceId ? carvedTarget : r));
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(
            cmd, now, seed, character, next,
            new LocalClient110GrowthResult(ResultFlag: cmd.CarvingType, ResultItemId: carvedTarget.Template.TemplateId, ResultSlot: carvedTarget.Slot)
            { ResultList = cmd.TargetList },
            catalog);
    }

    private static LocalItemAsset SyncCraftCore(LocalItemAsset row, LocalItemAttributes attrs)
    {
        byte[] raw = row.Raw119.ToArray();
        raw[10] = attrs.Reinforcement;
        raw[0x57] = attrs.Forge;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14), attrs.Enchantment);
        raw[18] = attrs.EnchantUpgradeCount;
        raw[19] = attrs.VisibleAmplificationType;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20), attrs.VisibleAmplificationValue);
        return row with { Attributes = attrs, Raw119 = raw.ToImmutableArray() };
    }

    // ======================== 3. C1561 分流：融合装备同系列变换 ========================

    private static LocalClient110GrowthPlan PlanFusionExchange(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110MistGearExchangeCommand cmd,
        Client110FusionExchangeRule rule,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.SourceList is not (0 or 3) || cmd.SourceSlot > ushort.MaxValue)
            throw new InvalidDataException("Fusion exchange source slot is invalid");

        var rows = LocalItemRules.All(before);
        var source = rows.SingleOrDefault(r => r.Location == cmd.SourceList && r.Slot == (ushort)cmd.SourceSlot)
            ?? throw new InvalidDataException("Fusion exchange source item is absent");
        if (cmd.SourceItemId != 0 && source.Template.TemplateId != cmd.SourceItemId)
            throw new InvalidDataException("Fusion exchange source template changed");
        if (source.Attributes.Locked)
            throw NativeError(214, "Fusion exchange source equipment is locked");
        if (!rule.EquipmentPool.Contains(source.Template.TemplateId))
            throw new InvalidDataException("Source equipment does not belong to this fusion exchange series");
        if (!rule.EquipmentPool.Contains(cmd.TargetItemId) || cmd.TargetItemId == source.Template.TemplateId)
            throw new InvalidDataException("Target equipment is invalid or identical to source");

        var targetTemplate = catalog.PrepareEquipmentTemplate(cmd.TargetItemId)
            ?? throw new InvalidDataException("Fusion exchange target equipment template is unavailable");

        RequireGold(before, rule.GoldCost);
        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        DebitMaterials(before, rows, debits, rule.Materials, now);

        byte[] raw = source.Raw119.ToArray();
        // 巴卡尔融合武器变换(组 9)：若源武器尚未初始化前两条词条则补默认 (1,2)，否则完整保留原 3 条词条
        if (rule.ExchangeType == 9 && raw[FusionOptionOffset] == 0 && raw[FusionOptionOffset + 1] == 0)
        {
            var (d0, d1) = catalog.GetBakalWeaponDefaultOptions(targetTemplate.TemplateId) ?? ((byte)1, (byte)2);
            raw[FusionOptionOffset] = d0;
            raw[FusionOptionOffset + 1] = d1;
        }

        var updated = ReplaceTemplatePreservingAll(
            source,
            targetTemplate,
            source.Attributes with { BanTransportStone = source.Attributes.BanTransportStone || rule.BanTransportStone },
            raw);

        var next = LocalAssetMutations.PlanChange(account, before, debits.ToImmutable(), [], new(Gold: -rule.GoldCost));
        next = LocalItemRules.WithItems(next, LocalItemRules.All(next).Select(r => r.InstanceId == source.InstanceId ? updated : r));
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(
            cmd, now, seed, character, next,
            new LocalClient110GrowthResult(
                ExchangeType: cmd.ExchangeType,
                ResultItemId: targetTemplate.TemplateId,
                ResultSlot: updated.Slot)
            { ResultList = cmd.SourceList },
            catalog);
    }

    // ======================== 4. C1738/C1739/C1740: 110CN 融合 / 分离 / 星辰赋予提炼 ========================

    private static LocalClient110GrowthPlan PlanFusion(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110FusionCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.TargetList is not (0 or 3) || cmd.MaterialList is not (0 or 3)
            || (cmd.TargetList == cmd.MaterialList && cmd.TargetSlot == cmd.MaterialSlot))
            throw new InvalidDataException("Invalid fusion target or material slot");

        var rows = LocalItemRules.All(before);
        var target = rows.SingleOrDefault(r => r.Location == cmd.TargetList && r.Slot == cmd.TargetSlot)
            ?? throw new InvalidDataException("Fusion target equipment is absent");
        var donor = rows.SingleOrDefault(r => r.Location == cmd.MaterialList && r.Slot == cmd.MaterialSlot)
            ?? throw new InvalidDataException("Fusion donor material is absent");
        if (cmd.TargetItemId != 0 && target.Template.TemplateId != cmd.TargetItemId
            || cmd.MaterialItemId != 0 && donor.Template.TemplateId != cmd.MaterialItemId)
            throw new InvalidDataException("Fusion equipment or material template changed");
        if (target.InstanceId == donor.InstanceId || target.Attributes.Locked || donor.Attributes.Locked)
            throw NativeError(214, "Fusion equipment or material is locked");
        if (target.Location == 0 && !LocalItemQuickSlots.OpenInventory(target, before)
            || donor.Location == 0 && !LocalItemQuickSlots.OpenInventory(donor, before) && !LocalSharedMaterialRules.IsShared(donor))
            throw new InvalidDataException("Fusion target or material slot is not open");
        if (target.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment) || target.Count != 1)
            throw new InvalidDataException("Fusion target must be weapon or equipment");
        if (catalog.IsFusionSource(target.Template.TemplateId))
            throw new InvalidDataException("A fusion donor cannot be fused as a target");

        var recipe = catalog.FindFusionRecipe(donor.Template.TemplateId)
            ?? throw new InvalidDataException("Material item is not a supported fusion source");
        if (target.Template.MinimumLevel < recipe.MinTargetLevel || target.Template.MinimumLevel > recipe.MaxTargetLevel)
            throw new InvalidDataException($"Target level {target.Template.MinimumLevel} is outside fusion range {recipe.MinTargetLevel}..{recipe.MaxTargetLevel}");
        if (catalog.InspectEquipmentRarity(target.Template.TemplateId) is { } rarity && !recipe.TargetRarities.Contains(rarity))
            throw new InvalidDataException("Target equipment rarity is ineligible for fusion");

        bool isMistGear = recipe.IsMistGearPart;
        if (cmd.IsMistGearFlag > 1 || (cmd.IsMistGearFlag != 0 && !isMistGear)
            || isMistGear && donor.Template.TemplateId != LocalMistGearRules.MistGearPartTemplateId)
            throw new InvalidDataException("Fusion mode does not match donor");
        var attached = target.Attributes.Amalgamation;
        if (attached is not null)
        {
            LocalAmalgamationCore.Validate(target);
            bool compatible = isMistGear
                ? LocalAmalgamationState.SupportsMistGearPart(attached.Group) && !attached.HasMistGearPart
                : !recipe.IsWeaponFusion && LocalAmalgamationState.SupportsMistGearPart(recipe.Group)
                    && attached is { Group: 19, SourceTemplateId: LocalMistGearRules.MistGearPartTemplateId }
                    && target.Attributes.Epic110Options is { IsMistGear: true };
            if (!compatible)
                throw new InvalidDataException("Target equipment is already fused");
        }
        byte[] raw = target.Raw119.ToArray();
        LocalItemAttributes nextAttrs;

        if (isMistGear)
        {
            if (donor.Template.Kind != LocalItemKind.Stackable || donor.Count == 0)
                throw new InvalidDataException("MistGear upgrade requires stackable fusion part");
            var effOpt = ResolveEffectiveOptions(target, catalog) ?? new LocalEpic110OptionState();
            if (effOpt.IsMistGear || LocalMistGearRules.IsPureMistGear(target))
                throw new InvalidDataException("Pure MistGear cannot receive MistGear part fusion");
            nextAttrs = target.Attributes with
            {
                Amalgamation = attached is null
                    ? new LocalAmalgamationState(donor.Template.TemplateId) { Group = 19 }
                    : attached with { HasMistGearPart = true },
                Epic110Options = effOpt with { IsMistGear = true, ExtraFlags = (byte)(effOpt.ExtraFlags | 0x01) },
                BanTransportStone = true
            };
        }
        else if (recipe.IsWeaponFusion)
        {
            if (target.Template.Kind != LocalItemKind.Weapon || target.Template.WornSlot != 12)
                throw new InvalidDataException("Weapon fusion requires a weapon target");

            if (recipe.Group == 7)
            {
                // 巴卡尔融合武器贴膜：将焚烬龙焰 3 条属性 (Raw119[114..116]) 完整迁移到主武器
                if (donor.Template.Kind != LocalItemKind.Weapon || donor.Count != 1)
                    throw new InvalidDataException("Bakal weapon fusion requires a Bakal fusion weapon donor");
                byte opt0 = donor.Raw119[FusionOptionOffset];
                byte opt1 = donor.Raw119[FusionOptionOffset + 1];
                byte opt2 = donor.Raw119[FusionOptionOffset + 2];
                if (opt0 == 0 || opt1 == 0)
                {
                    var (d0, d1) = catalog.GetBakalWeaponDefaultOptions(donor.Template.TemplateId) ?? ((byte)1, (byte)2);
                    if (opt0 == 0) opt0 = d0;
                    if (opt1 == 0) opt1 = d1;
                }
                raw[FusionOptionOffset] = opt0;
                raw[FusionOptionOffset + 1] = opt1;
                raw[FusionOptionOffset + 2] = opt2;
                raw[FusionOptionOffset + 3] = 0;
                raw[FusionOptionOffset + 4] = 0;
                nextAttrs = target.Attributes with
                {
                    Amalgamation = new LocalAmalgamationState(donor.Template.TemplateId) { Group = 7 },
                    BanTransportStone = true
                };
            }
            else
            {
                // 100 级希洛克残香等老武器融合兼容
                raw[FusionOptionOffset] = 1;
                raw[FusionOptionOffset + 1] = 1;
                nextAttrs = target.Attributes with
                {
                    Amalgamation = new LocalAmalgamationState(donor.Template.TemplateId) { Group = 0 },
                    BanTransportStone = true
                };
            }
        }
        else
        {
            // 防具 / 首饰 / 特殊装备贴膜 (Group 5/6/8/15/16/18 以及兼容 2/4)
            if (donor.Template.Kind != LocalItemKind.Equipment || donor.Count != 1
                || donor.Template.WornSlot != target.Template.WornSlot)
                throw new InvalidDataException("Fusion donor must match target equipment slot");
            if (donor.Attributes.Amalgamation is not null)
                throw new InvalidDataException("Fusion donor cannot already carry a fusion");

            byte storedGroup = LocalAmalgamationState.SupportsMistGearPart(recipe.Group) ? recipe.Group : (byte)0;
            if (storedGroup == 0)
                donor.Raw119.AsSpan(FusionOptionOffset, 5).CopyTo(raw.AsSpan(FusionOptionOffset));
            else
                raw.AsSpan(FusionOptionOffset, 5).Clear();

            nextAttrs = target.Attributes with
            {
                Amalgamation = new LocalAmalgamationState(donor.Template.TemplateId)
                    { Group = storedGroup, HasMistGearPart = attached is not null },
                BanTransportStone = true
            };
        }

        RequireGold(before, recipe.GoldCost);
        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        debits.Add(new LocalAssetDebit(donor.InstanceId, 1, donor));
        DebitMaterials(before, rows, debits, recipe.Materials, now);

        var updatedTarget = target with { Attributes = nextAttrs, Raw119 = raw.ToImmutableArray() };
        LocalAmalgamationCore.Validate(updatedTarget);

        var next = LocalAssetMutations.PlanChange(account, before, debits.ToImmutable(), [], new(Gold: -recipe.GoldCost));
        next = LocalItemRules.WithItems(next, LocalItemRules.All(next).Select(r => r.InstanceId == target.InstanceId ? updatedTarget : r));
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(
            cmd, now, seed, character, next,
            new LocalClient110GrowthResult(ResultFlag: cmd.IsMistGearFlag, ResultItemId: updatedTarget.Template.TemplateId, ResultSlot: updatedTarget.Slot)
            { ResultList = cmd.TargetList },
            catalog);
    }

    private static LocalClient110GrowthPlan PlanSeparation(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110SeparationCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.TargetList is not (0 or 3))
            throw new InvalidDataException("Separation target list must be 0 or 3");

        var rows = LocalItemRules.All(before);
        var target = rows.SingleOrDefault(r => r.Location == cmd.TargetList && r.Slot == cmd.TargetSlot)
            ?? throw new InvalidDataException("Separation target equipment is absent");
        if (cmd.TargetItemId != 0 && target.Template.TemplateId != cmd.TargetItemId)
            throw new InvalidDataException("Separation target template changed");
        if (target.Attributes.Locked)
            throw NativeError(214, "Separation target equipment is locked");
        if (target.Location == 0 && !LocalItemQuickSlots.OpenInventory(target, before))
            throw new InvalidDataException("Separation target slot is not open");
        var fusion = target.Attributes.Amalgamation
            ?? throw new InvalidDataException("Target equipment has no fusion to separate");

        LocalAmalgamationCore.Validate(target);
        bool isMistGear = cmd.IsMistGearFlag == 1;
        if (cmd.IsMistGearFlag > 1 || (isMistGear ? !LocalMistGearRules.IsHazyMistGearFusion(target)
                : fusion.Group == 19 || fusion.SourceTemplateId == LocalMistGearRules.MistGearPartTemplateId))
            throw new InvalidDataException("Requested fusion layer is absent");
        uint sourceId = isMistGear ? LocalMistGearRules.MistGearPartTemplateId : fusion.SourceTemplateId;
        var recipe = catalog.FindFusionRecipe(sourceId);
        if (isMistGear && recipe is not { IsMistGearPart: true })
            throw new InvalidDataException("MistGear separation recipe is unavailable");
        long sepGold = recipe?.SeparateGoldCost ?? (isMistGear ? 250_000L : 0L);
        var sepMats = recipe?.SeparateMaterials ?? ImmutableArray<Client110MaterialRequirement>.Empty;

        RequireGold(before, sepGold);
        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        DebitMaterials(before, rows, debits, sepMats, now);

        uint returnId = isMistGear && recipe is { SeparateReturnItemId: > 0 }
            ? recipe.SeparateReturnItemId
            : sourceId;

        LocalAssetGrant returnGrant;
        byte[]? returnedFusionLanes = null;
        if (isMistGear || returnId == LocalAmalgamationCore.ScentTemplateId)
        {
            var stackTpl = catalog.PrepareStackableTemplate(returnId)
                ?? throw new InvalidDataException($"Separation return stackable template {returnId} is unavailable");
            returnGrant = new LocalAssetGrant(stackTpl, 1, new LocalItemAttributes(0, 0));
        }
        else
        {
            var equipTpl = catalog.PrepareEquipmentTemplate(returnId)
                ?? throw new InvalidDataException($"Separation return equipment template {returnId} is unavailable");
            uint qualitySeed = (uint)((Math.Abs(seed) % 999_999_997) + 1);
            var retRaw = new byte[119];
            BinaryPrimitives.WriteUInt32LittleEndian(retRaw.AsSpan(2), equipTpl.TemplateId);
            BinaryPrimitives.WriteUInt32LittleEndian(retRaw.AsSpan(6), qualitySeed);
            BinaryPrimitives.WriteUInt16LittleEndian(retRaw.AsSpan(11), equipTpl.MaximumDurability);
            // 先以干净的 Raw119[114..118]=0 通过 PlanChange 新物品校验，分配槽位后再回写巴卡尔/老融合词条！
            if (fusion.Group == 7 || target.Template.Kind == LocalItemKind.Weapon)
                returnedFusionLanes = target.Raw119.AsSpan(FusionOptionOffset, 3).ToArray();
            else if (fusion.Group == 0)
                returnedFusionLanes = target.Raw119.AsSpan(FusionOptionOffset, 5).ToArray();
            returnGrant = new LocalAssetGrant(
                equipTpl, 1,
                new LocalItemAttributes(qualitySeed, equipTpl.MaximumDurability),
                retRaw.ToImmutableArray());
        }

        // 只拆请求指定的一层。保留另一层的来源，重复请求不能退掉另一件物品。
        byte[] clearedRaw = target.Raw119.ToArray();
        if (!isMistGear) clearedRaw.AsSpan(FusionOptionOffset, 5).Clear();
        LocalAmalgamationState? remaining = !fusion.HasMistGearPart ? null
            : isMistGear ? fusion with { HasMistGearPart = false }
            : new LocalAmalgamationState(LocalMistGearRules.MistGearPartTemplateId) { Group = 19 };
        var nextAttrs = target.Attributes with { Amalgamation = remaining };
        if (isMistGear && nextAttrs.Epic110Options is { } opt)
            nextAttrs = nextAttrs with { Epic110Options = opt with { IsMistGear = false } };
        var updatedTarget = target with { Attributes = nextAttrs, Raw119 = clearedRaw.ToImmutableArray() };

        var next = LocalAssetMutations.PlanChange(account, before, debits.ToImmutable(), [returnGrant], new(Gold: -sepGold));
        var afterRows = LocalItemRules.All(next);
        var returnedRow = afterRows.FirstOrDefault(r =>
            r.Location == 0
            && r.Template.TemplateId == returnId
            && (!rows.Any(old => old.InstanceId == r.InstanceId) || r.Count > (rows.SingleOrDefault(old => old.InstanceId == r.InstanceId)?.Count ?? 0)))
            ?? throw new InvalidDataException("Failed to locate separated fusion return item in inventory");

        LocalItemAsset finalReturned = returnedRow;
        if (returnedFusionLanes is { Length: > 0 })
        {
            byte[] retRaw = returnedRow.Raw119.ToArray();
            returnedFusionLanes.CopyTo(retRaw.AsSpan(FusionOptionOffset));
            finalReturned = returnedRow with { Raw119 = retRaw.ToImmutableArray() };
        }

        next = LocalItemRules.WithItems(next, afterRows.Select(r =>
            r.InstanceId == target.InstanceId ? updatedTarget :
            ReferenceEquals(r, returnedRow) ? finalReturned : r));
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(
            cmd, now, seed, character, next,
            new LocalClient110GrowthResult(ResultFlag: cmd.IsMistGearFlag, ResultItemId: updatedTarget.Template.TemplateId, ResultSlot: updatedTarget.Slot)
            {
                ResultList = cmd.TargetList,
                ReturnSlot = returnedRow.Slot,
                ReturnItemId = returnId
            },
            catalog);
    }

    private static LocalClient110GrowthPlan PlanFusionReroll(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110FusionRerollCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.TargetList is not (0 or 3))
            throw new InvalidDataException("Fusion reroll target list must be 0 or 3");

        var rows = LocalItemRules.All(before);
        var target = rows.SingleOrDefault(r => r.Location == cmd.TargetList && r.Slot == cmd.TargetSlot)
            ?? throw new InvalidDataException("Fusion reroll target is absent");
        if (target.Attributes.Locked)
            throw NativeError(214, "Fusion reroll target is locked");
        if (target.Attributes.Amalgamation is not { Group: 0 })
            throw new InvalidDataException("Legacy fusion reroll cannot replace modern fusion options");

        var mat = rows.SingleOrDefault(r => r.Location == 0 && r.Slot == cmd.MaterialSlot)
            ?? throw new InvalidDataException("Fusion reroll material is absent");
        if (mat.Template.Kind != LocalItemKind.Stackable || mat.Count == 0 || mat.Attributes.Locked || LocalFixedExpirationPolicy.IsExpired(mat, now))
            throw new InvalidDataException("Fusion reroll material is unavailable");

        byte[] raw = target.Raw119.ToArray();
        uint s = (uint)Math.Abs(seed);
        raw[FusionOptionOffset] = (byte)(1 + (s % 18));
        raw[FusionOptionOffset + 1] = (byte)(1 + ((s / 19) % 18));
        var updated = target with { Raw119 = raw.ToImmutableArray() };

        var next = LocalAssetMutations.PlanChange(account, before, [new LocalAssetDebit(mat.InstanceId, 1, mat)], [], new());
        next = LocalItemRules.WithItems(next, LocalItemRules.All(next).Select(r => r.InstanceId == target.InstanceId ? updated : r));
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(cmd, now, seed, character, next, new LocalClient110GrowthResult(), catalog);
    }

    // ======================== 5. 巴卡尔融合武器全系统 (C2074 / C2075 / C2091 / C2092 / C1903) ========================

    private static bool IsBakalWeaponTarget(LocalItemAsset row, Client110BakalWeaponRules rules)
    {
        if (row.Template.Kind != LocalItemKind.Weapon || row.Count != 1)
            return false;
        return row.Attributes.Amalgamation is { Group: 7 } film
            ? rules.OutputWeapons.Contains(film.SourceTemplateId)
            : rules.OutputWeapons.Contains(row.Template.TemplateId);
    }

    private static (byte Opt0, byte Opt1, byte Opt2) ReadBakalOptions(LocalItemAsset row, ILocalClient110GrowthCatalog catalog)
    {
        byte o0 = row.Raw119[FusionOptionOffset];
        byte o1 = row.Raw119[FusionOptionOffset + 1];
        byte o2 = row.Raw119[FusionOptionOffset + 2];
        if (o0 == 0 || o1 == 0)
        {
            uint bakalTid = row.Attributes.Amalgamation is { Group: 7 } f ? f.SourceTemplateId : row.Template.TemplateId;
            var (d0, d1) = catalog.GetBakalWeaponDefaultOptions(bakalTid) ?? ((byte)1, (byte)2);
            if (o0 == 0) o0 = d0;
            if (o1 == 0) o1 = d1;
        }
        return (o0, o1, o2);
    }

    private static byte RollBakalFlameOption(
        Client110BakalWeaponRules rules,
        byte opt0,
        byte opt1,
        byte currentOpt2,
        uint seed,
        IReadOnlySet<byte>? excluded = null)
    {
        byte ban0 = rules.NormalToUpgradeConflict.TryGetValue(opt0, out byte c0) ? c0 : (byte)0;
        byte ban1 = rules.NormalToUpgradeConflict.TryGetValue(opt1, out byte c1) ? c1 : (byte)0;
        var candidates = new List<byte>(rules.UpgradeOptionPool.Length);
        foreach (byte id in rules.UpgradeOptionPool)
        {
            if (id != 0 && id != ban0 && id != ban1 && id != currentOpt2
                && (excluded is null || !excluded.Contains(id)))
                candidates.Add(id);
        }
        if (candidates.Count == 0 && excluded is { Count: > 0 })
        {
            foreach (byte id in rules.UpgradeOptionPool)
                if (id != 0 && id != ban0 && id != ban1 && id != currentOpt2) candidates.Add(id);
        }
        if (candidates.Count == 0)
        {
            foreach (byte id in rules.UpgradeOptionPool)
                if (id != 0 && id != ban0 && id != ban1) candidates.Add(id);
        }
        if (candidates.Count == 0) return rules.DefaultUpgradeOption;
        return candidates[(int)(seed % (uint)candidates.Count)];
    }

    private static LocalClient110GrowthPlan PlanBakalWeaponCraft(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110BakalWeaponCraftCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        var rules = catalog.GetBakalWeaponRules()
            ?? throw new InvalidDataException("Bakal weapon craft rules are unavailable");

        if (cmd.WeaponSlot0 == cmd.WeaponSlot1 || cmd.WeaponSlot0 == cmd.WeaponSlot2 || cmd.WeaponSlot1 == cmd.WeaponSlot2)
            throw new InvalidDataException("Bakal weapon craft requires 3 distinct weapon slots");

        var rows = LocalItemRules.All(before);
        LocalItemAsset GetWeapon(ushort slot)
        {
            var r = rows.SingleOrDefault(x => x.Location == 0 && x.Slot == slot)
                ?? throw new InvalidDataException($"Bakal craft source weapon slot {slot} is empty");
            if (r.Template.Kind != LocalItemKind.Weapon || r.Count != 1 || r.Attributes.Locked)
                throw NativeError(214, "Bakal craft source weapon is invalid or locked");
            if (!LocalItemQuickSlots.OpenInventory(r, before) || LocalFixedExpirationPolicy.IsExpired(r, now))
                throw new InvalidDataException("Bakal craft source weapon is unavailable");
            if (r.Attributes.Amalgamation is not null)
                throw new InvalidDataException("Separate the fusion before using a dragon weapon for crafting");
            return r;
        }

        var w0 = GetWeapon(cmd.WeaponSlot0);
        var w1 = GetWeapon(cmd.WeaponSlot1);
        var w2 = GetWeapon(cmd.WeaponSlot2);

        // 校验恰好包含冰封之御(Slot0)、寂灭之信(Slot1)、怒战之意(Slot2)各一把（允许任意槽位顺序）
        LocalItemAsset[] weapons = [w0, w1, w2];
        bool has0 = weapons.Any(w => rules.Slot0Weapons.Contains(w.Template.TemplateId));
        bool has1 = weapons.Any(w => rules.Slot1Weapons.Contains(w.Template.TemplateId));
        bool has2 = weapons.Any(w => rules.Slot2Weapons.Contains(w.Template.TemplateId));
        if (!has0 || !has1 || !has2)
            throw new InvalidDataException("Bakal weapon craft requires one weapon from each of the 3 dragon weapon series");

        uint outputId;
        if (rules.OutputByKey.TryGetValue(cmd.SelectedTargetIndex, out uint mapped))
            outputId = mapped;
        else if (cmd.SelectedTargetIndex < rules.OutputWeapons.Length)
            outputId = rules.OutputWeapons[cmd.SelectedTargetIndex];
        else
            throw new InvalidDataException($"Unknown Bakal weapon output key {cmd.SelectedTargetIndex}");

        var outputTemplate = catalog.PrepareEquipmentTemplate(outputId)
            ?? throw new InvalidDataException($"Bakal output weapon template {outputId} is unavailable");

        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        debits.Add(new LocalAssetDebit(w0.InstanceId, 1, w0));
        debits.Add(new LocalAssetDebit(w1.InstanceId, 1, w1));
        debits.Add(new LocalAssetDebit(w2.InstanceId, 1, w2));
        DebitMaterials(before, rows, debits, rules.CraftMaterials, now);

        uint qualitySeed = (uint)((Math.Abs(seed) % 999_999_997) + 1);
        var (def0, def1) = catalog.GetBakalWeaponDefaultOptions(outputId) ?? ((byte)1, (byte)2);
        // 先以干净 Raw119 通过 PlanChange 新物品校验，分配背包槽后立刻写入默认 2 条巴卡尔属性 (Raw119[114..115])
        var raw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), outputTemplate.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), qualitySeed);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), outputTemplate.MaximumDurability);

        var grant = new LocalAssetGrant(
            outputTemplate, 1,
            new LocalItemAttributes(qualitySeed, outputTemplate.MaximumDurability),
            raw.ToImmutableArray());

        var next = LocalAssetMutations.PlanChange(account, before, debits.ToImmutable(), [grant], new());
        var afterCraftRows = LocalItemRules.All(next);
        var grantedRow = afterCraftRows.Single(r =>
            r.Location == 0 && r.Template.TemplateId == outputId && !rows.Any(old => old.InstanceId == r.InstanceId));
        var grantedRaw = grantedRow.Raw119.ToArray();
        grantedRaw[FusionOptionOffset] = def0;
        grantedRaw[FusionOptionOffset + 1] = def1;
        grantedRaw[FusionOptionOffset + 2] = 0;
        var initializedWeapon = grantedRow with { Raw119 = grantedRaw.ToImmutableArray() };
        next = LocalItemRules.WithItems(next, afterCraftRows.Select(r => ReferenceEquals(r, grantedRow) ? initializedWeapon : r));
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(
            cmd, now, seed, character, next,
            new LocalClient110GrowthResult(ResultItemId: outputId, ResultSlot: grantedRow.Slot),
            catalog);
    }

    private static LocalClient110GrowthPlan PlanBakalWeaponOptionChange(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110BakalWeaponOptionChangeCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        var rules = catalog.GetBakalWeaponRules()
            ?? throw new InvalidDataException("Bakal weapon option rules are unavailable");
        if (cmd.TargetList is not (0 or 3) || cmd.OptionIndex is not (0 or 1))
            throw new InvalidDataException("Invalid Bakal weapon option change parameters");
        if (!rules.NormalOptionPool.Contains(cmd.NewOptionId))
            throw new InvalidDataException($"Bakal weapon option {cmd.NewOptionId} is not in normal option pool");

        var rows = LocalItemRules.All(before);
        var target = rows.SingleOrDefault(r => r.Location == cmd.TargetList && r.Slot == cmd.TargetSlot)
            ?? throw new InvalidDataException("Bakal weapon target is absent");
        if (cmd.TargetItemId != 0 && target.Template.TemplateId != cmd.TargetItemId)
            throw new InvalidDataException("Bakal weapon template mismatch");
        if (target.Attributes.Locked)
            throw NativeError(214, "Bakal weapon is locked");
        if (!IsBakalWeaponTarget(target, rules))
            throw new InvalidDataException("Target item is neither a Bakal fusion weapon nor fused with one");
        if (target.Location == 0 && !LocalItemQuickSlots.OpenInventory(target, before)
            || LocalFixedExpirationPolicy.IsExpired(target, now))
            throw new InvalidDataException("Bakal weapon is unavailable for option changes");

        var (opt0, opt1, opt2) = ReadBakalOptions(target, catalog);
        if (cmd.NewOptionId == (cmd.OptionIndex == 0 ? opt0 : opt1))
            throw new InvalidDataException("The selected Bakal weapon option is already active");
        byte otherNormal = cmd.OptionIndex == 0 ? opt1 : opt0;
        if (otherNormal == cmd.NewOptionId)
            throw new InvalidDataException("Bakal weapon options 1 and 2 cannot be identical");
        if (opt2 != 0 && rules.NormalToUpgradeConflict.TryGetValue(cmd.NewOptionId, out byte conflict) && conflict == opt2)
            throw new InvalidDataException("Selected Bakal option conflicts with existing dragon flame 3rd option");

        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        DebitMaterials(before, rows, debits, rules.ChangeOptionMaterials, now);

        byte[] raw = target.Raw119.ToArray();
        raw[FusionOptionOffset] = cmd.OptionIndex == 0 ? cmd.NewOptionId : opt0;
        raw[FusionOptionOffset + 1] = cmd.OptionIndex == 1 ? cmd.NewOptionId : opt1;
        raw[FusionOptionOffset + 2] = opt2;
        var updated = target with { Raw119 = raw.ToImmutableArray() };

        var next = LocalAssetMutations.PlanChange(account, before, debits.ToImmutable(), [], new());
        next = LocalItemRules.WithItems(next, LocalItemRules.All(next).Select(r => r.InstanceId == target.InstanceId ? updated : r));
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(
            cmd, now, seed, character, next,
            new LocalClient110GrowthResult(ResultItemId: updated.Template.TemplateId, ResultSlot: updated.Slot)
            { ResultList = cmd.TargetList },
            catalog);
    }

    private static LocalClient110GrowthPlan PlanBakalWeaponFlameRoll(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110BakalWeaponFlameRollCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        var rules = catalog.GetBakalWeaponRules()
            ?? throw new InvalidDataException("Bakal weapon flame roll rules are unavailable");
        if (cmd.TargetList is not (0 or 3))
            throw new InvalidDataException("Invalid Bakal flame roll target list");

        var rows = LocalItemRules.All(before);
        var weapon = rows.SingleOrDefault(r => r.Location == cmd.TargetList && r.Slot == cmd.WeaponSlot)
            ?? throw new InvalidDataException("Bakal flame roll weapon is absent");
        if (weapon.Attributes.Locked)
            throw NativeError(214, "Bakal weapon is locked");
        if (!IsBakalWeaponTarget(weapon, rules))
            throw new InvalidDataException("Target item is not a Bakal fusion weapon");

        var cube = rows.SingleOrDefault(r => r.Location == 0 && r.Slot == cmd.CubeSlot)
            ?? throw new InvalidDataException("Bakal flame roll cube is absent");
        RequireUsableTicket(cube, before, now);

        bool isOpenCube = rules.OpenCubeIds.Contains(cube.Template.TemplateId);
        bool isRerollCube = rules.RerollCubeIds.Contains(cube.Template.TemplateId);
        if (!isOpenCube && !isRerollCube)
            throw new InvalidDataException("Selected item is not a Bakal flame open or reroll cube");

        var (opt0, opt1, opt2) = ReadBakalOptions(weapon, catalog);
        if (isOpenCube && opt2 != 0)
            throw new InvalidDataException("Bakal weapon already has 3rd dragon flame option unlocked");
        if (isRerollCube && opt2 == 0)
            throw new InvalidDataException("Unlock the 3rd dragon flame option with Bakal Furnace before rerolling");

        byte rolledOpt2 = RollBakalFlameOption(rules, opt0, opt1, opt2, (uint)Math.Abs(seed));

        var debits = ImmutableArray.Create(new LocalAssetDebit(cube.InstanceId, 1, cube));
        var next = LocalAssetMutations.PlanChange(account, before, debits, [], new());

        // 爆龙王冶炼台(OpenCube)：直接解锁写入第 3 词条（同时仍将 3 词条作为候选回包兼容客户端弹窗）
        if (isOpenCube)
        {
            byte[] raw = weapon.Raw119.ToArray();
            raw[FusionOptionOffset] = opt0;
            raw[FusionOptionOffset + 1] = opt1;
            raw[FusionOptionOffset + 2] = rolledOpt2;
            var updated = weapon with { Raw119 = raw.ToImmutableArray() };
            next = LocalItemRules.WithItems(next, LocalItemRules.All(next).Select(r => r.InstanceId == weapon.InstanceId ? updated : r));
        }

        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(
            cmd, now, seed, character, next,
            new LocalClient110GrowthResult(ResultItemId: weapon.Template.TemplateId, ResultSlot: weapon.Slot)
            {
                ResultList = cmd.TargetList,
                CandidateOption0 = opt0,
                CandidateOption1 = opt1,
                CandidateOption2 = rolledOpt2
            },
            catalog);
    }

    private static LocalClient110GrowthPlan PlanBakalWeaponFlameApply(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110BakalWeaponFlameApplyCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        var rules = catalog.GetBakalWeaponRules()
            ?? throw new InvalidDataException("Bakal weapon flame apply rules are unavailable");
        if (cmd.ApplyNewOption is not (0 or 1))
            throw new InvalidDataException("Invalid Bakal flame apply choice");

        var rows = LocalItemRules.All(before);
        // C2092 不带 list。背包与穿戴栏可能存在同格同模板的两把武器，按洗练时的实例区分。
        bool Matches(LocalItemAsset row) => row.Slot == cmd.TargetSlot
            && (cmd.TargetItemId == 0 || row.Template.TemplateId == cmd.TargetItemId)
            && (cmd.ExpectedRoll is null || row.InstanceId == cmd.ExpectedRoll.WeaponInstanceId);
        var weapon = rows.SingleOrDefault(r => r.Location == 0 && Matches(r))
            ?? rows.SingleOrDefault(r => r.Location == 3 && Matches(r))
            ?? throw new InvalidDataException("Bakal flame apply target weapon is absent");
        if (cmd.ExpectedRoll is { } roll && (weapon.Template.TemplateId != roll.WeaponTemplateId
            || !weapon.Raw119.AsSpan(FusionOptionOffset, 3).SequenceEqual(roll.WeaponCore.AsSpan(FusionOptionOffset, 3))))
            throw new InvalidDataException("Bakal weapon or fusion options changed after rolling");
        if (weapon.Attributes.Locked)
            throw NativeError(214, "Bakal weapon is locked");
        if (!IsBakalWeaponTarget(weapon, rules))
            throw new InvalidDataException("Target item is not a Bakal fusion weapon");

        // DNF.exe 实证: C2092 byte[19]==1 为左按钮「应用当前属性」/关窗放弃(0x140875af0->0x1408761b0)，
        // byte[19]==0 为右按钮「应用转换属性」(0x140875bf0)正式落盘新词条。
        if (cmd.ApplyNewOption == 1)
        {
            return new LocalClient110GrowthPlan(
                cmd, now, seed, character, before,
                new LocalClient110GrowthResult(ResultItemId: weapon.Template.TemplateId, ResultSlot: weapon.Slot)
                { ResultList = weapon.Location },
                catalog);
        }

        if (cmd.CandidateOption2 == 0 || !rules.UpgradeOptionPool.Contains(cmd.CandidateOption2))
            throw new InvalidDataException("No valid pending Bakal flame option to apply");

        var (cur0, cur1, _) = ReadBakalOptions(weapon, catalog);
        byte next0 = cmd.CandidateOption0 != 0 ? cmd.CandidateOption0 : cur0;
        byte next1 = cmd.CandidateOption1 != 0 ? cmd.CandidateOption1 : cur1;
        byte[] raw = weapon.Raw119.ToArray();
        raw[FusionOptionOffset] = next0;
        raw[FusionOptionOffset + 1] = next1;
        raw[FusionOptionOffset + 2] = cmd.CandidateOption2;
        var updated = weapon with { Raw119 = raw.ToImmutableArray() };

        var next = LocalItemRules.WithItems(before, rows.Select(r => r.InstanceId == weapon.InstanceId ? updated : r));
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(
            cmd, now, seed, character, next,
            new LocalClient110GrowthResult(ResultItemId: updated.Template.TemplateId, ResultSlot: updated.Slot)
            { ResultList = weapon.Location },
            catalog);
    }

    private static LocalClient110GrowthPlan PlanBakalWeaponAutoRoll(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110BakalWeaponAutoRollCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        var rules = catalog.GetBakalWeaponRules()
            ?? throw new InvalidDataException("Bakal weapon auto-roll rules are unavailable");
        if (cmd.WeaponList is not (0 or 3))
            throw new InvalidDataException("Invalid Bakal auto-roll weapon list");

        var rows = LocalItemRules.All(before);
        var weapon = rows.SingleOrDefault(r => r.Location == cmd.WeaponList && r.Slot == cmd.WeaponSlot)
            ?? throw new InvalidDataException("Bakal auto-roll weapon is absent");
        if (weapon.Attributes.Locked)
            throw NativeError(214, "Bakal weapon is locked");
        if (!IsBakalWeaponTarget(weapon, rules))
            throw new InvalidDataException("Target item is not a Bakal fusion weapon");

        var cube = rows.SingleOrDefault(r => r.Location == 0 && r.Slot == cmd.CubeSlot)
            ?? throw new InvalidDataException("Bakal auto-roll cube is absent");
        RequireUsableTicket(cube, before, now);
        if (!rules.RerollCubeIds.Contains(cube.Template.TemplateId))
            throw new InvalidDataException("Selected item is not a Bakal flame reroll cube");

        var (opt0, opt1, opt2) = ReadBakalOptions(weapon, catalog);
        if (opt2 == 0)
            throw new InvalidDataException("Unlock 3rd dragon flame option before auto-rolling");

        // 110CN DNF.exe 0x00875027 -> 0x00879580 -> 0x00875fe0 实证：
        // 龙焰晶体窗口 0x60d 点「属性变更」经保底排除窗 0x9f4 发 C1903(subType=1, kind=2)，
        // 每次仅消耗 1 个龙焰晶体，80×U32 为玩家勾选的排除词条列表，结果暂存 PendingBakalRoll，
        // 不直接覆盖武器 Raw119，由客户端收到 ACK2091 后在右侧「变更后属性」展示并经 C2092 二选一。
        var excluded = cmd.TargetOptionIds.Where(x => x is >= 101 and <= 255).Select(x => (byte)x).ToHashSet();
        uint rng = (uint)(seed == 0 ? 1 : Math.Abs(seed));
        rng ^= rng << 13;
        rng ^= rng >> 17;
        rng ^= rng << 5;
        byte candidateOpt2 = RollBakalFlameOption(rules, opt0, opt1, opt2, rng, excluded);

        var debits = ImmutableArray.Create(new LocalAssetDebit(cube.InstanceId, 1u, cube));
        var next = LocalAssetMutations.PlanChange(account, before, debits, [], new());
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(
            cmd, now, seed, character, next,
            new LocalClient110GrowthResult(ResultItemId: weapon.Template.TemplateId, ResultSlot: weapon.Slot)
            {
                ResultList = cmd.WeaponList,
                CandidateOption0 = opt0,
                CandidateOption1 = opt1,
                CandidateOption2 = candidateOpt2,
                AutoRollValue = candidateOpt2
            },
            catalog);
    }
}
