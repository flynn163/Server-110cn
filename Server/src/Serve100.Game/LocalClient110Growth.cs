using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public enum Client110GrowthItemKind
{
    None,
    GrowthTicket,         // [new random option growth system] 0/3 (普通/完美成长券)
    TransmitTicket,       // [new random option growth system] 1 (属性传送券)
    TransferTicket,       // [new random option growth system] 2 (属性等级转移券)
    EquipChangeTicket,       // [new random option equip change system] (装备一键转移券)
    OptionLotteryCrystal,    // [new random option lottery] / 锁词条晶体 / 魔方
    EquipmentLotteryCrystal, // [new random option equipment lottery] (变异的次元晶体，变换定制史诗本体与4词条)
    MistGearTicket,          // [mistgear ticket] (星辰百变装备兑换券)
    MistGearMaterial,        // etc/epicitemexchange.etc [available basic item] (璀璨的星辰百变装备原料 10342938)
    WeaponCloneTransform, // [transform weapon clone avartar] 1/2 (精致/完美武器变换器)
    SkinCloneTransform,   // [transform skin clone avartar] 1/2 (精致/完美皮肤变换器)
    BakalWeaponEffectRegistration
}

public sealed record Client110GrowthItemMeta(
    uint TemplateId,
    Client110GrowthItemKind Kind,
    int SubMode = 0,
    int MaxOptionLevel = 0,
    int TargetEquipmentLevel = 0)
{
    public uint MistGearTargetTemplateId { get; init; }
    public bool RejectTransferredOptions { get; init; }
    public byte OptionChangeLimit { get; init; }
}

public sealed record Client110WeaponCloneTarget(uint TemplateId, string ResourceHash);

public readonly record struct LocalClient110OptionLevelRule(
    int GroupId,
    int RarityCode,
    int ColumnIndex,
    int FixedLevel = 0);

public sealed record Client110GrowthEquipmentMeta(
    bool HasGrowthOptions,
    bool OnlyGrowthMaterial = false,
    ushort FixedOption0 = 0,
    ushort FixedOption1 = 0,
    ushort FixedOption2 = 0,
    ushort FixedOption3 = 0,
    uint ImportedTemplateId = 0,
    int MinimumLevel = 0,
    bool IsInviolability = false)
{
    public bool HasFixedOptions => FixedOption0 != 0 || FixedOption1 != 0 || FixedOption2 != 0 || FixedOption3 != 0;
}

public sealed record Client110OptionChangeCost(long Gold, ImmutableArray<Client110MaterialRequirement> Materials);
public sealed record Client110OptionChangeRule(byte Limit, ImmutableArray<Client110OptionChangeCost> Costs,
    ImmutableArray<ushort> OptionPool);

public interface ILocalClient110GrowthCatalog
{
    Client110OptionChangeRule? FindMaterialOptionChange(uint templateId) => null;
    ulong Lv75Exp { get; }
    ulong ExpForLevel(int level, bool isSeon110 = false);
    int LevelForExp(ulong exp, bool isSeon110 = false);
    ulong MaxExp(bool isSeon110 = false);
    ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot);
    ImmutableArray<uint> CustomEquipmentLotteryCandidates(bool isSeon110 = false) => ImmutableArray<uint>.Empty;
    bool HasCollectionCatalog => false;
    bool IsCustomEpic(uint templateId) => false;
    bool IsValidCollectionOption(ushort wornSlot, ushort optionId) => optionId >= 40_000;
    Client110GrowthItemMeta? InspectStackable(uint templateId);
    Client110GrowthEquipmentMeta? InspectEquipment(uint templateId) => null;
    int? RollOptionLevel(LocalClient110OptionLevelRule rule, bool isSeon110 = false, Func<ulong, ulong>? random = null) => null;
    int? RollDungeonOptionLevel(int dungeonId, byte difficulty, bool isSeon110 = false, int monsterId = 0, Func<ulong, ulong>? random = null) => null;
    int? RollDungeonOptionLevel(
        int dungeonId,
        byte difficulty,
        bool isSeon110,
        int monsterId,
        int rarityCode,
        bool arbitratorBalancePity,
        Func<ulong, ulong>? random = null)
        => RollDungeonOptionLevel(dungeonId, difficulty, isSeon110, monsterId, random);
    LocalItemTemplate? PrepareEquipmentTemplate(uint templateId);
    LocalItemTemplate? PrepareStackableTemplate(uint templateId) => null;
    bool IsWeaponCloneMaterial(uint templateId);
    Client110WeaponCloneTarget? ResolveWeaponCloneTarget(
        byte job,
        uint sourceTemplateId,
        uint mode,
        uint requestedTargetTemplateId,
        int seed);
    bool IsSkinCloneMaterial(uint templateId) => false;
    Client110WeaponCloneTarget? ResolveSkinCloneTarget(
        byte job,
        uint sourceTemplateId,
        uint mode,
        uint requestedTargetTemplateId,
        int seed) => null;

    // 110CN 装备之力魔法书扩展目录接口（提供安全默认实现，不破坏既有单测桩）
    Client110SeonUpgradeRule? FindSeonUpgrade(uint sourceTemplateId) => null;
    Client110SeonUpgradeRule? FindSeonDowngrade(uint seonTemplateId) => null;
    Client110FusionUpgradeRule? FindFusionUpgrade(uint sourceFusionId) => null;
    Client110FusionExchangeRule? FindFusionExchange(uint exchangeType) => null;
    Client110FusionRecipe? FindFusionRecipe(uint donorTemplateId) => null;
    bool IsFusionSource(uint templateId) => false;
    Client110CarvingRule? GetCarvingRule() => null;
    Client110BakalWeaponRules? GetBakalWeaponRules() => null;
    (byte Option0, byte Option1)? GetBakalWeaponDefaultOptions(uint templateId) => null;
    int? InspectEquipmentRarity(uint templateId) => null;
    Client110EquipmentSpecificityTable GetEquipmentSpecificityTable() => Client110EquipmentSpecificityTable.Default;
}

// ======================== 6 条 110CN 核心养成原子命令 ========================

public sealed record LocalClient110OptionGrowthCommand(
    ushort Sequence,
    byte TargetList,
    ushort TargetSlot,
    uint TargetItemId,
    ushort MaterialSlot,
    uint MaterialItemId,
    byte GrowType,
    ushort TicketSlot,
    uint IsPerfectOrTransfer) : SessionCommand;

public sealed record LocalClient110OptionTransmitCommand(
    ushort Sequence,
    byte TargetList,
    ushort TargetSlot,
    uint TargetItemId,
    byte TargetOptionSlot,
    ushort MaterialSlot,
    uint MaterialItemId,
    byte MaterialOptionSlot,
    ushort TicketSlot,
    uint DictionaryOptionId) : SessionCommand;

public sealed record LocalClient110EquipChangeCommand(
    ushort Sequence,
    ImmutableArray<int> NewEquipSlots,
    ImmutableArray<int> NewEquipItemIds,
    byte TicketList,
    int TicketSlot) : SessionCommand;

public sealed record LocalClient110OptionLotteryCommand(
    ushort Sequence,
    byte TargetList,
    ushort TargetSlot,
    uint TargetItemId,
    byte LockedOptionMask,
    ushort CrystalSlot = ushort.MaxValue,
    bool IsLevelReroll = false,
    byte SingleChangeSlot = byte.MaxValue,
    ushort SingleChangeOptionId = 0,
    bool IsEquipmentLottery = false) : SessionCommand;

public sealed record LocalClient110MistGearExchangeCommand(
    ushort Sequence,
    uint SourceSlot,
    uint SourceItemId,
    byte SourceList,
    uint TargetItemId,
    uint ExchangeType,
    ushort Option0,
    ushort Option1,
    ushort Option2,
    ushort Option3,
    byte ExtraOptionFlag) : SessionCommand;

public sealed record LocalClient110WeaponCloneTransformCommand(
    ushort Sequence,
    uint TransformMode,
    ushort TicketSlot,
    uint TicketItemId,
    byte SelectedAbilityIndex,
    uint SelectedTargetTemplateId,
    ushort AvatarSlot,
    uint SourceAvatarTemplateId,
    bool IsSkin = false) : SessionCommand;

public sealed record LocalClient110CollectionExtractCommand(
    ushort Sequence,
    uint ItemId,
    uint Slot) : SessionCommand;

public sealed record LocalClient110CollectionExchangeCommand(
    ushort Sequence,
    uint GroupId,
    uint OptionId,
    uint ExchangeCount) : SessionCommand;

public sealed record LocalClient110EquipmentSpecificitySaveCommand(
    ushort Sequence,
    byte Category,
    byte SelectedCount,
    uint Slot0,
    uint Slot1,
    uint Slot2,
    uint Slot3,
    uint Slot4,
    uint Slot5) : SessionCommand;

public enum LocalClient110GrowthStatus { Succeeded, Rejected, LeaseLost, PersistenceFailure }

public sealed record LocalClient110GrowthResult(
    byte ResultFlag = 0,
    uint ExchangeType = 0,
    uint ResultItemId = 0,
    uint ResultSlot = 0,
    ushort NewAbilityIndex = 0,
    uint LotteryPityCount = 0)
{
    public ushort ReturnSlot { get; init; }
    public uint ReturnItemId { get; init; }
    public byte CandidateOption0 { get; init; }
    public byte CandidateOption1 { get; init; }
    public byte CandidateOption2 { get; init; }
    public uint AutoRollValue { get; init; }
    public byte ResultList { get; init; }
    public uint RewardCount { get; init; }
}

public sealed record LocalClient110GrowthPlan(
    SessionCommand Request,
    long UsedAt,
    int Seed,
    LocalCharacter Character,
    LocalAssetsSnapshot Assets,
    LocalClient110GrowthResult Result,
    ILocalClient110GrowthCatalog Catalog)
{
    public bool AllowSpecialLobby { get; init; }
}

public sealed record LocalClient110GrowthOutcome(
    LocalClient110GrowthStatus StatusKind,
    LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,
    LocalAssetsSnapshot? BeforeAssets = null,
    LocalClient110GrowthResult? Applied = null,
    string? Reason = null,
    ushort ErrorCode = 19,
    bool Apply = false,
    LocalBakalPendingRoll? PendingBakalRoll = null) : IModuleOutcome
{
    public string Status => StatusKind.ToString();
    public ImmutableArray<IModuleState> StateChanges => !Apply || Assets is null
        ? []
        : PendingBakalRoll is null
            ? [Account, Assets]
            : [Account, Assets, PendingBakalRoll];
}

// ======================== 110CN 核心养成领域规则 ========================

public static partial class LocalClient110GrowthRules
{
    public const string OptionChangeLimitReached = "Option change limit reached";
    public const long OptionGrowthBaseGoldCost = 12_500L;
    public const long StandardGrowthGoldCost = 50_000L;
    public const long PerfectGrowthGoldCost = 200_000L;
    public const long StandardTransmitGoldCost = 50_000L;
    public const uint BerylMaterialId = 10312876u; // 金绿柱石
    public const int DefaultUnseededFeedLevel = 30;

    /// <summary>
    /// 110CN 属性成长金币消耗（对齐 Script.pvf etc/newrandomoption/newrandomoptiongrowthsystem.cos
    /// [perfectgrow required materials] 与 DNF.exe 0x141130e74..0x141130ee9）：
    /// 基础费 12,500 + 非共鸣灵力材料按词条等级分段附加费；共鸣灵力材料无附加费（仅 12,500）。
    /// </summary>
    public static long ComputeOptionGrowthGoldCost(int materialLevel, bool materialIsSeon110, bool materialIsOnlyGrowth)
    {
        if (materialIsOnlyGrowth)
            return OptionGrowthBaseGoldCost;

        int lv = Math.Max(1, materialLevel);
        long extra = materialIsSeon110
            ? lv switch
            {
                <= 5 => 130_000L,
                <= 10 => 140_000L,
                <= 15 => 150_000L,
                <= 20 => 160_000L,
                <= 25 => 170_000L,
                <= 30 => 180_000L,
                <= 35 => 190_000L,
                _ => 200_000L
            }
            : lv switch
            {
                <= 10 => 10_000L,
                <= 20 => 15_000L,
                <= 30 => 20_000L,
                <= 40 => 25_000L,
                <= 45 => 50_000L,
                <= 50 => 60_000L,
                <= 55 => 70_000L,
                <= 60 => 80_000L,
                <= 65 => 90_000L,
                <= 70 => 100_000L,
                <= 75 => 110_000L,
                _ => 120_000L
            };
        return OptionGrowthBaseGoldCost + extra;
    }

    /// <summary>
    /// 解析 105/110 成长装备的有效词条与经验状态（兼容历史存档与未初始化发放装备）：
    /// - 非成长装备或离线目录返回原值，零污染；
    /// - 105/110 成长装备缺失词条时按 PVF 固定词条或确定性自定义词条池补齐，缺失经验时补齐保底等级经验
    ///   （105 史诗/共鸣材料默认 Lv.30，110 仙界史诗默认神·Lv.1）。
    /// </summary>
    public static LocalEpic110OptionState? ResolveEffectiveOptions(
        LocalItemAsset row,
        ILocalClient110GrowthCatalog catalog)
    {
        var existing = row.Attributes.Epic110Options;
        if (row.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
            return existing;

        var meta = catalog.InspectEquipment(row.Template.TemplateId);
        if (meta is not { HasGrowthOptions: true })
            return existing;

        if (existing is { HasCustomOptions: true, OptionExp: > 0 })
            return existing;

        ulong defaultExp = row.Template.MinimumLevel >= 110
            ? catalog.ExpForLevel(1, isSeon110: true)
            : catalog.ExpForLevel(DefaultUnseededFeedLevel, isSeon110: false);
        ulong optionExp = existing is { OptionExp: > 0 } ? existing.OptionExp : defaultExp;

        ushort o0 = existing?.Option0 ?? 0;
        ushort o1 = existing?.Option1 ?? 0;
        ushort o2 = existing?.Option2 ?? 0;
        ushort o3 = existing?.Option3 ?? 0;

        if (existing is null || !existing.HasCustomOptions)
        {
            if (meta.HasFixedOptions)
            {
                o0 = meta.FixedOption0;
                o1 = meta.FixedOption1;
                o2 = meta.FixedOption2;
                o3 = meta.FixedOption3;
            }
            else
            {
                var pool = catalog.ValidCustomOptions(row.Template.TemplateId, row.Template.WornSlot);
                if (!pool.IsDefaultOrEmpty)
                {
                    var picked = PickDeterministicCustomOptions(pool, DeterministicOptionSeed(row));
                    o0 = picked[0];
                    o1 = picked[1];
                    o2 = picked[2];
                    o3 = picked[3];
                }
            }
        }

        if (o0 == 0 && o1 == 0 && o2 == 0 && o3 == 0 && optionExp == 0)
            return existing;

        var baseState = existing ?? new LocalEpic110OptionState();
        return baseState with
        {
            OptionExp = optionExp,
            Option0 = o0,
            Option1 = o1,
            Option2 = o2,
            Option3 = o3
        };
    }

    /// <summary>
    /// 按礼盒指定的词条等级为新发放的 105/110 成长装备初始化 OptionExp（及固定词条）。
    /// 非成长装备返回 null，保持零污染；自定义史诗仅写入 OptionExp，词条交由 ResolveEffectiveOptions 按真实 InstanceId 确定性补齐。
    /// </summary>
    public static LocalEpic110OptionState? BuildSeededOptions(
        LocalItemTemplate template,
        ILocalClient110GrowthCatalog catalog,
        int level)
    {
        if (level <= 0 || template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
            return null;

        var meta = catalog.InspectEquipment(template.TemplateId);
        if (meta is not { HasGrowthOptions: true })
            return null;

        bool isSeon110 = template.MinimumLevel >= 110;
        ulong exp = catalog.ExpForLevel(level, isSeon110);
        if (exp == 0)
            return null;

        return meta.HasFixedOptions
            ? new LocalEpic110OptionState(
                OptionExp: exp,
                Option0: meta.FixedOption0,
                Option1: meta.FixedOption1,
                Option2: meta.FixedOption2,
                Option3: meta.FixedOption3)
            : new LocalEpic110OptionState(OptionExp: exp);
    }

    private static uint DeterministicOptionSeed(LocalItemAsset row)
    {
        uint hash = 2166136261u;
        if (row.InstanceId != Guid.Empty)
        {
            Span<byte> bytes = stackalloc byte[16];
            row.InstanceId.TryWriteBytes(bytes);
            foreach (byte b in bytes)
                hash = (hash ^ b) * 16777619u;
        }
        else
        {
            hash = (hash ^ row.Template.TemplateId) * 16777619u;
            hash = (hash ^ row.Attributes.QualitySeed) * 16777619u;
        }
        return hash;
    }

    private static ushort[] PickDeterministicCustomOptions(ImmutableArray<ushort> pool, uint seed)
    {
        var result = new ushort[4];
        var remaining = new List<ushort>(pool.Length);
        foreach (ushort id in pool)
        {
            if (id != 0) remaining.Add(id);
        }
        uint state = seed == 0 ? 1u : seed;
        for (int i = 0; i < 4 && remaining.Count > 0; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            int idx = (int)(state % (uint)remaining.Count);
            result[i] = remaining[idx];
            remaining.RemoveAt(idx);
        }
        return result;
    }

    public static LocalClient110GrowthPlan Plan(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        SessionCommand command,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed,
        bool allowSpecialLobby = false)
    {
        LocalAssetsRules.Validate(before, account);
        if (!before.Current(account))
            throw new LocalEntryLeaseException();
        var character = account.Selected ?? throw new InvalidDataException("No selected character");
        bool readyTownOrSpecialLobby = account.Phase == LocalEntryPhase.TownReady
            || (allowSpecialLobby && account.Phase == LocalEntryPhase.Selected);
        if (!readyTownOrSpecialLobby || !character.Gameplay.Initialized || character.Gameplay.Progression.Hp == 0)
            throw new InvalidDataException("110CN equipment growth requires a ready town character");

        var plan = command switch
        {
            LocalClient110OptionGrowthCommand growth => PlanOptionGrowth(account, before, character, growth, catalog, now, seed),
            LocalClient110OptionTransmitCommand transmit => PlanOptionTransmit(account, before, character, transmit, catalog, now, seed),
            LocalClient110EquipChangeCommand change => PlanEquipChange(account, before, character, change, catalog, now, seed),
            LocalClient110OptionLotteryCommand lottery => PlanOptionLottery(account, before, character, lottery, catalog, now, seed),
            LocalClient110MistGearExchangeCommand mist => PlanMistGearExchange(account, before, character, mist, catalog, now, seed),
            LocalClient110WeaponCloneTransformCommand transform => PlanWeaponCloneTransform(account, before, character, transform, catalog, now, seed),
            LocalClient110CollectionExtractCommand extract => PlanCollectionExtract(account, before, character, extract, catalog, now, seed),
            LocalClient110CollectionExchangeCommand exchange => PlanCollectionExchange(account, before, character, exchange, catalog, now, seed),
            LocalClient110SeonUpgradeCommand seon => PlanSeonUpgrade(account, before, character, seon, catalog, now, seed),
            LocalClient110CarvingOrFusionUpgradeCommand carving => PlanCarvingOrFusionUpgrade(account, before, character, carving, catalog, now, seed),
            LocalClient110FusionCommand fusion => PlanFusion(account, before, character, fusion, catalog, now, seed),
            LocalClient110SeparationCommand separate => PlanSeparation(account, before, character, separate, catalog, now, seed),
            LocalClient110FusionRerollCommand reroll => PlanFusionReroll(account, before, character, reroll, catalog, now, seed),
            LocalClient110BakalWeaponCraftCommand bakalCraft => PlanBakalWeaponCraft(account, before, character, bakalCraft, catalog, now, seed),
            LocalClient110BakalWeaponOptionChangeCommand bakalOpt => PlanBakalWeaponOptionChange(account, before, character, bakalOpt, catalog, now, seed),
            LocalClient110BakalWeaponFlameRollCommand bakalRoll => PlanBakalWeaponFlameRoll(account, before, character, bakalRoll, catalog, now, seed),
            LocalClient110BakalWeaponFlameApplyCommand bakalApply => PlanBakalWeaponFlameApply(account, before, character, bakalApply, catalog, now, seed),
            LocalClient110BakalWeaponAutoRollCommand bakalAuto => PlanBakalWeaponAutoRoll(account, before, character, bakalAuto, catalog, now, seed),
            LocalClient110BakalWeaponEffectCommand bakalEffect => PlanBakalWeaponEffect(account, before, character, bakalEffect, catalog, now, seed),
            LocalClient110EquipmentSpecificitySaveCommand specificity => PlanEquipmentSpecificitySave(account, before, character, specificity, catalog, now, seed),
            _ => throw new InvalidDataException("Unsupported 110CN growth command")
        };
        return allowSpecialLobby ? plan with { AllowSpecialLobby = true } : plan;
    }

    public static void ValidatePlan(LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalClient110GrowthPlan plan)
    {
        var expected = Plan(account, before, plan.Request, plan.Catalog, plan.UsedAt, plan.Seed, plan.AllowSpecialLobby);
        if (expected.Result != plan.Result
            || !LocalItemRules.SameAssets(expected.Assets, plan.Assets)
            || !LocalItemRules.SameProfile(expected.Character.Gameplay, plan.Character.Gameplay))
        {
            throw new InvalidDataException("110CN growth plan differs from its deterministic transaction");
        }
        ValidatePlannedAssets(account with { AccountCargoGold = expected.Assets.AccountCargoGold }, plan.Character, plan.Assets);
    }

    private static void ValidatePlannedAssets(LocalAccountSnapshot account, LocalCharacter nextCharacter, LocalAssetsSnapshot next)
    {
        var all = LocalItemRules.All(next);
        if (all.Any(r => r.InstanceId == Guid.Empty))
        {
            // 待持久化物化的新增装备（如星辰百变兑换券发新史诗）尚未分配最终 InstanceId，按 pending 语义逐行校验。
            var positions = new HashSet<(byte, ushort)>();
            foreach (var row in all)
            {
                LocalItemRules.Validate(row, next, pending: row.InstanceId == Guid.Empty);
                if (!positions.Add((row.Location, row.Slot)))
                    throw new InvalidDataException("Planned asset position is duplicated");
            }
            return;
        }
        var synced = nextCharacter with { Weapon = next.Equipped, Worn = next.Worn };
        LocalAssetsRules.Validate(next, account with { Selected = synced });
    }

    private static LocalClient110GrowthPlan PlanOptionGrowth(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110OptionGrowthCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.TargetList is not (0 or 3) || cmd.GrowType is not (0 or 2))
            throw new InvalidDataException("Unsupported option growth target list or type");
        if (cmd.TargetList == 0 && cmd.TargetSlot == cmd.MaterialSlot)
            throw new InvalidDataException("Option growth target and material cannot be the same slot");

        var rows = LocalItemRules.All(before);
        var target = rows.SingleOrDefault(r => r.Location == cmd.TargetList && r.Slot == cmd.TargetSlot)
            ?? throw new InvalidDataException("Option growth target equipment is absent");
        var material = rows.SingleOrDefault(r => r.Location == 0 && r.Slot == cmd.MaterialSlot)
            ?? throw new InvalidDataException("Option growth material equipment is absent");

        RequireGrowthEquipment(target, cmd.TargetItemId);
        RequireGrowthEquipment(material, cmd.MaterialItemId);
        if (catalog.InspectEquipment(target.Template.TemplateId) is { OnlyGrowthMaterial: true })
            throw new InvalidDataException("Only-growth material equipment cannot be used as growth target");
        if (target.InstanceId == material.InstanceId || material.Attributes.Locked)
            throw new InvalidDataException("Option growth material equipment is locked or identical to target");

        bool isTransfer = cmd.GrowType == 2;
        bool isPerfect = isTransfer || cmd.IsPerfectOrTransfer != 0;

        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        if (!isTransfer)
        {
            if (material.Attributes.Amalgamation is not null)
                throw new InvalidDataException("Fused equipment cannot be consumed as growth material");
            debits.Add(new LocalAssetDebit(material.InstanceId, 1, material));
        }

        var targetOpt = ResolveEffectiveOptions(target, catalog) ?? new LocalEpic110OptionState();
        var matOpt = ResolveEffectiveOptions(material, catalog) ?? new LocalEpic110OptionState();
        bool isOnlyGrowthMaterial = catalog.InspectEquipment(material.Template.TemplateId) is { OnlyGrowthMaterial: true };
        ulong matBaseExp = matOpt.OptionExp > 0 ? matOpt.OptionExp : catalog.ExpForLevel(DefaultUnseededFeedLevel);
        bool matIsSeon110 = material.Template.MinimumLevel >= 110
            || matBaseExp > catalog.MaxExp(isSeon110: false);
        int matLevel = catalog.LevelForExp(matBaseExp, matIsSeon110);
        long goldCost = 0;

        if (cmd.TicketSlot > 0)
        {
            var ticket = rows.SingleOrDefault(r => r.Location == 0 && r.Slot == cmd.TicketSlot)
                ?? throw new InvalidDataException("Option growth ticket is absent");
            RequireUsableTicket(ticket, before, now);
            var meta = catalog.InspectStackable(ticket.Template.TemplateId);
            if (isTransfer)
            {
                if (meta is not { Kind: Client110GrowthItemKind.TransferTicket })
                    throw new InvalidDataException("Slot item is not a valid option level transfer ticket");
            }
            else
            {
                if (meta is not { Kind: Client110GrowthItemKind.GrowthTicket })
                    throw new InvalidDataException("Slot item is not a valid option growth ticket");
                if (meta.SubMode == 3)
                    isPerfect = true;
            }
            debits.Add(new LocalAssetDebit(ticket.InstanceId, 1, ticket));
        }
        else
        {
            goldCost = isTransfer
                ? StandardGrowthGoldCost
                : ComputeOptionGrowthGoldCost(matLevel, matIsSeon110, isOnlyGrowthMaterial);
            if (before.Gold < goldCost)
                throw new InvalidDataException("Insufficient gold for option growth");
        }

        ulong maxExp = catalog.MaxExp(isSeon110: true);
        ulong newExp;
        if (isTransfer)
        {
            newExp = Math.Min(maxExp, Math.Max(targetOpt.OptionExp, matBaseExp));
        }
        else
        {
            bool sameTemplate = target.Template.TemplateId == material.Template.TemplateId;
            double rate = (isPerfect || sameTemplate || isOnlyGrowthMaterial) ? 1.0 : 0.3;
            ulong added = Math.Max(1UL, (ulong)Math.Round(matBaseExp * rate));
            newExp = targetOpt.OptionExp >= maxExp ? maxExp : Math.Min(maxExp, checked(targetOpt.OptionExp + added));
        }

        byte nextFlags = targetOpt.ExtraFlags;
        if (newExp >= catalog.MaxExp(isSeon110: false))
            nextFlags |= 0x01; // 达 80 级及以上激活高词条荣誉流光

        var nextOpt = targetOpt with { OptionExp = newExp, ExtraFlags = nextFlags };

        LocalItemAsset updatedTarget;
        LocalItemAsset? updatedMaterial = null;
        LocalGameplayProfile nextGameplay;

        if (isTransfer)
        {
            // 110CN DNF.exe 0x1411347f0 (0x1413ef8a0 / 0x1413ef810) 实证规则：
            // 1) 属性等级转移不销毁材料装备，也不收录词条图鉴；材料留在背包原格且词条经验归 Lv.1；
            // 2) 当材料为神界 110 级而目标为 105 级时，目标按 equipmentupgrade.etc 正向升神为 110 级模板，
            //    材料按反向表降级退回 105 级原版模板，且材料经验按降级后模板重置为 105 级 Lv.1；
            // 3) 同部位且双方均无未净化异界气息时，双向互换强化/增幅/锻造/附魔/徽章/融合贴膜。
            bool targetIsSeon110 = target.Template.MinimumLevel >= 110
                || catalog.FindSeonDowngrade(target.Template.TemplateId) is not null;
            bool materialIsSeon110 = material.Template.MinimumLevel >= 110
                || catalog.FindSeonDowngrade(material.Template.TemplateId) is not null;

            LocalItemAsset effectiveTarget = target;
            LocalItemAsset effectiveMaterial = material;
            if (materialIsSeon110 && !targetIsSeon110)
            {
                if (catalog.FindSeonUpgrade(target.Template.TemplateId) is { } upRule
                    && catalog.PrepareEquipmentTemplate(upRule.TargetTemplateId) is { } seonTargetTemplate)
                {
                    effectiveTarget = ReplaceTemplatePreservingAll(target, seonTargetTemplate);
                }
                if (catalog.FindSeonDowngrade(material.Template.TemplateId) is { } downRule
                    && catalog.PrepareEquipmentTemplate(downRule.SourceTemplateId) is { } baseMaterialTemplate)
                {
                    effectiveMaterial = ReplaceTemplatePreservingAll(material, baseMaterialTemplate);
                }
            }

            bool resetMatAsSeon110 = effectiveMaterial.Template.MinimumLevel >= 110
                || catalog.FindSeonDowngrade(effectiveMaterial.Template.TemplateId) is not null;
            ulong resetMatExp = catalog.ExpForLevel(1, isSeon110: resetMatAsSeon110);
            var nextMatOpt = matOpt with
            {
                OptionExp = resetMatExp,
                ExtraFlags = (byte)(matOpt.ExtraFlags & ~0x01)
            };

            bool canSwapUpgrades = effectiveTarget.Template.WornSlot == effectiveMaterial.Template.WornSlot
                && !effectiveTarget.Attributes.HasUnidentifiedAmplification
                && !effectiveMaterial.Attributes.HasUnidentifiedAmplification;
            if (canSwapUpgrades)
            {
                (updatedTarget, updatedMaterial) = SwapCraftUpgradesWithOptions(effectiveTarget, effectiveMaterial, nextOpt, nextMatOpt);
            }
            else
            {
                updatedTarget = effectiveTarget with { Attributes = effectiveTarget.Attributes with { Epic110Options = nextOpt } };
                updatedMaterial = effectiveMaterial with { Attributes = effectiveMaterial.Attributes with { Epic110Options = nextMatOpt } };
            }

            nextGameplay = character.Gameplay;
        }
        else
        {
            updatedTarget = target with { Attributes = target.Attributes with { Epic110Options = nextOpt } };
            nextGameplay = LocalCustomOptionCollectionRules.CollectFromCustomEquipment(character.Gameplay, material, catalog);
        }

        var nextCharacter = ReferenceEquals(nextGameplay, character.Gameplay) ? character : character with { Gameplay = nextGameplay };

        var next = LocalAssetMutations.PlanChange(account, before, debits.ToImmutable(), [], new(Gold: -goldCost), nextCharacter: nextCharacter);
        next = LocalItemRules.WithItems(next, LocalItemRules.All(next).Select(r =>
            r.InstanceId == target.InstanceId ? updatedTarget
            : updatedMaterial is not null && r.InstanceId == updatedMaterial.InstanceId ? updatedMaterial
            : r));
        ValidatePlannedAssets(account, nextCharacter, next);
        return new LocalClient110GrowthPlan(cmd, now, seed, nextCharacter, next, new LocalClient110GrowthResult(ResultFlag: 0), catalog);
    }

    private static LocalClient110GrowthPlan PlanOptionTransmit(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110OptionTransmitCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.TargetList is not (0 or 3) || cmd.TargetOptionSlot > 3)
            throw new InvalidDataException("Invalid option transmit target");

        var rows = LocalItemRules.All(before);
        var target = rows.SingleOrDefault(r => r.Location == cmd.TargetList && r.Slot == cmd.TargetSlot)
            ?? throw new InvalidDataException("Option transmit target equipment is absent");
        RequireGrowthEquipment(target, cmd.TargetItemId);
        if (target.Location == 0 && !LocalItemQuickSlots.OpenInventory(target, before))
            throw new InvalidDataException("Option transmit target slot is not open");

        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var nextGameplay = character.Gameplay;
        var validPool = catalog.ValidCustomOptions(target.Template.TemplateId, target.Template.WornSlot);
        ushort incomingOptionId;
        if (cmd.DictionaryOptionId > 0)
        {
            if (cmd.DictionaryOptionId > ushort.MaxValue)
                throw new InvalidDataException("Dictionary option ID exceeds native U16 range");
            incomingOptionId = (ushort)cmd.DictionaryOptionId;
            nextGameplay = LocalCustomOptionCollectionRules.ConsumeOption(nextGameplay, target.Template.WornSlot, incomingOptionId, 1);
        }
        else
        {
            if (cmd.TargetList == 0 && cmd.TargetSlot == cmd.MaterialSlot)
                throw new InvalidDataException("Option transmit material cannot be target itself");
            if (cmd.MaterialOptionSlot > 3)
                throw new InvalidDataException("Option transmit material slot index is out of range");
            var material = rows.SingleOrDefault(r => r.Location == 0 && r.Slot == cmd.MaterialSlot)
                ?? throw new InvalidDataException("Option transmit material equipment is absent");
            RequireGrowthEquipment(material, cmd.MaterialItemId);
            if (material.InstanceId == target.InstanceId || material.Attributes.Locked)
                throw new InvalidDataException("Option transmit material is locked or identical to target");
            if (!LocalItemQuickSlots.OpenInventory(material, before) || material.Attributes.Amalgamation is not null)
                throw new InvalidDataException("Option transmit cannot consume fused or inaccessible equipment");

            incomingOptionId = ResolveEffectiveOptions(material, catalog)?.GetOption(cmd.MaterialOptionSlot) ?? 0;
            if (incomingOptionId == 0)
            {
                var matPool = catalog.ValidCustomOptions(material.Template.TemplateId, material.Template.WornSlot);
                if (matPool.IsDefaultOrEmpty)
                    throw new InvalidDataException("Material equipment has no transferable custom option");
                incomingOptionId = matPool[cmd.MaterialOptionSlot % matPool.Length];
            }
            debits.Add(new LocalAssetDebit(material.InstanceId, 1, material));
            nextGameplay = LocalCustomOptionCollectionRules.CollectFromCustomEquipment(
                nextGameplay, material, catalog, excludeOptionSlot: cmd.MaterialOptionSlot);
        }

        if (!validPool.IsDefaultOrEmpty && !validPool.Contains(incomingOptionId))
            throw new InvalidDataException("Transferred option is not valid for the target equipment");

        long goldCost = 0;
        if (cmd.TicketSlot > 0)
        {
            var ticket = rows.SingleOrDefault(r => r.Location == 0 && r.Slot == cmd.TicketSlot)
                ?? throw new InvalidDataException("Option transmit ticket is absent");
            RequireUsableTicket(ticket, before, now);
            var meta = catalog.InspectStackable(ticket.Template.TemplateId);
            if (meta is not { Kind: Client110GrowthItemKind.TransmitTicket })
                throw new InvalidDataException("Slot item is not a valid option transmit ticket");
            debits.Add(new LocalAssetDebit(ticket.InstanceId, 1, ticket));
        }
        else
        {
            goldCost = StandardTransmitGoldCost;
            if (before.Gold < goldCost)
                throw new InvalidDataException("Insufficient gold for option transmit");
        }

        var targetOpt = ResolveEffectiveOptions(target, catalog) ?? new LocalEpic110OptionState();
        // 禁止重复同一自定义词条出现在其他槽位
        for (int i = 0; i < 4; i++)
        {
            if (i != cmd.TargetOptionSlot && targetOpt.GetOption(i) == incomingOptionId)
                throw new InvalidDataException("Target equipment already carries this custom option");
        }
        byte nextMask = (byte)(targetOpt.TransferredMask | (1 << cmd.TargetOptionSlot));
        var nextOpt = targetOpt.WithOption(cmd.TargetOptionSlot, incomingOptionId) with { TransferredMask = nextMask };
        var updatedTarget = target with { Attributes = target.Attributes with { Epic110Options = nextOpt } };
        var nextCharacter = ReferenceEquals(nextGameplay, character.Gameplay) ? character : character with { Gameplay = nextGameplay };

        var next = LocalAssetMutations.PlanChange(account, before, debits.ToImmutable(), [], new(Gold: -goldCost), nextCharacter: nextCharacter);
        next = LocalItemRules.WithItems(next, LocalItemRules.All(next).Select(r => r.InstanceId == target.InstanceId ? updatedTarget : r));
        ValidatePlannedAssets(account, nextCharacter, next);
        return new LocalClient110GrowthPlan(cmd, now, seed, nextCharacter, next, new LocalClient110GrowthResult(), catalog);
    }

    private static LocalClient110GrowthPlan PlanEquipChange(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110EquipChangeCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.NewEquipSlots.Length != 14 || cmd.NewEquipItemIds.Length != 14 || cmd.TicketList != 0
            || cmd.TicketSlot is < 0 or > ushort.MaxValue)
            throw new InvalidDataException("Invalid one-click equip change request");

        var rows = LocalItemRules.All(before);
        var ticket = rows.SingleOrDefault(r => r.Location == 0 && r.Slot == (ushort)cmd.TicketSlot)
            ?? throw new InvalidDataException("Equip change ticket is absent");
        RequireUsableTicket(ticket, before, now);
        var meta = catalog.InspectStackable(ticket.Template.TemplateId);
        if (meta is not { Kind: Client110GrowthItemKind.EquipChangeTicket })
            throw new InvalidDataException("Slot item is not a valid equip change ticket");

        var debits = ImmutableArray.Create(new LocalAssetDebit(ticket.InstanceId, 1, ticket));
        var next = LocalAssetMutations.PlanChange(account, before, debits, [], new());
        var mutable = LocalItemRules.All(next).ToList();
        var usedNewIds = new HashSet<Guid>();
        int changedParts = 0;

        for (int i = 0; i < 14; i++)
        {
            int bagSlot = cmd.NewEquipSlots[i];
            int itemId = cmd.NewEquipItemIds[i];
            if (bagSlot < 0) continue;
            if (bagSlot > ushort.MaxValue)
                throw new InvalidDataException("One-click equip change source slot is out of range");

            ushort wornSlot = checked((ushort)(12 + i));
            if (wornSlot is 13 or 24)
                throw new InvalidDataException($"Unsupported one-click equip change part slot {wornSlot}");

            var newEquip = mutable.SingleOrDefault(r => r.Location == 0 && r.Slot == (ushort)bagSlot)
                ?? throw new InvalidDataException($"One-click equip change source slot {bagSlot} is empty");
            if (itemId > 0 && newEquip.Template.TemplateId != (uint)itemId)
                throw new InvalidDataException("One-click equip change item template mismatch");
            if (newEquip.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
                || newEquip.Template.WornSlot != wornSlot
                || !LocalItemQuickSlots.OpenInventory(newEquip, before)
                || newEquip.Attributes.Locked || LocalFixedExpirationPolicy.IsExpired(newEquip, now)
                || !usedNewIds.Add(newEquip.InstanceId))
            {
                throw new InvalidDataException("One-click equip change target item is invalid or duplicate");
            }

            var oldWorn = mutable.SingleOrDefault(r => r.Location == 3 && r.Slot == wornSlot);
            if (oldWorn is not null && (oldWorn.Attributes.Locked || LocalFixedExpirationPolicy.IsExpired(oldWorn, now)))
                throw new InvalidDataException("One-click equip change cannot transfer locked or expired worn equipment");
            mutable.Remove(newEquip);
            if (oldWorn is not null)
            {
                mutable.Remove(oldWorn);
                var (swappedNew, swappedOld) = SwapCraftAndOptionExp(newEquip, oldWorn, catalog);
                mutable.Add(swappedNew with { Location = 3, Slot = wornSlot });
                mutable.Add(swappedOld with { Location = 0, Slot = (ushort)bagSlot });
            }
            else
            {
                mutable.Add(newEquip with { Location = 3, Slot = wornSlot });
            }
            changedParts++;
        }

        if (changedParts == 0)
            throw new InvalidDataException("One-click equip change requires at least one selected slot");

        next = LocalItemRules.WithItems(next, mutable);
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(cmd, now, seed, character, next, new LocalClient110GrowthResult(), catalog);
    }

    private static (LocalItemAsset NewEquip, LocalItemAsset OldWorn) SwapCraftAndOptionExp(
        LocalItemAsset newEquip, LocalItemAsset oldWorn, ILocalClient110GrowthCatalog catalog)
    {
        var newOptBase = ResolveEffectiveOptions(newEquip, catalog) ?? new LocalEpic110OptionState();
        var oldOptBase = ResolveEffectiveOptions(oldWorn, catalog) ?? new LocalEpic110OptionState();

        bool newIsSeon110 = newEquip.Template.MinimumLevel >= 110
            || catalog.FindSeonDowngrade(newEquip.Template.TemplateId) is not null;
        bool oldIsSeon110 = oldWorn.Template.MinimumLevel >= 110
            || catalog.FindSeonDowngrade(oldWorn.Template.TemplateId) is not null;

        LocalItemAsset effectiveNew = newEquip;
        LocalItemAsset effectiveOld = oldWorn;
        if (oldIsSeon110 && !newIsSeon110)
        {
            if (catalog.FindSeonUpgrade(newEquip.Template.TemplateId) is { } upRule
                && catalog.PrepareEquipmentTemplate(upRule.TargetTemplateId) is { } seonNewTemplate)
            {
                effectiveNew = ReplaceTemplatePreservingAll(newEquip, seonNewTemplate);
            }
            if (catalog.FindSeonDowngrade(oldWorn.Template.TemplateId) is { } downRule
                && catalog.PrepareEquipmentTemplate(downRule.SourceTemplateId) is { } baseOldTemplate)
            {
                effectiveOld = ReplaceTemplatePreservingAll(oldWorn, baseOldTemplate);
            }
        }
        else if (newIsSeon110 && !oldIsSeon110)
        {
            if (catalog.FindSeonUpgrade(oldWorn.Template.TemplateId) is { } upRule
                && catalog.PrepareEquipmentTemplate(upRule.TargetTemplateId) is { } seonOldTemplate)
            {
                effectiveOld = ReplaceTemplatePreservingAll(oldWorn, seonOldTemplate);
            }
            if (catalog.FindSeonDowngrade(newEquip.Template.TemplateId) is { } downRule
                && catalog.PrepareEquipmentTemplate(downRule.SourceTemplateId) is { } baseNewTemplate)
            {
                effectiveNew = ReplaceTemplatePreservingAll(newEquip, baseNewTemplate);
            }
        }

        ulong max105Exp = catalog.MaxExp(isSeon110: false);
        byte swappedNewFlags = oldOptBase.OptionExp >= max105Exp
            ? (byte)(newOptBase.ExtraFlags | 0x01)
            : (byte)(newOptBase.ExtraFlags & ~0x01);
        byte swappedOldFlags = newOptBase.OptionExp >= max105Exp
            ? (byte)(oldOptBase.ExtraFlags | 0x01)
            : (byte)(oldOptBase.ExtraFlags & ~0x01);

        var swappedNewOpt = newOptBase with { OptionExp = oldOptBase.OptionExp, ExtraFlags = swappedNewFlags };
        var swappedOldOpt = oldOptBase with { OptionExp = newOptBase.OptionExp, ExtraFlags = swappedOldFlags };
        return SwapCraftUpgradesWithOptions(effectiveNew, effectiveOld, swappedNewOpt, swappedOldOpt);
    }

    private static (LocalItemAsset Target, LocalItemAsset Material) SwapCraftUpgradesWithOptions(
        LocalItemAsset target,
        LocalItemAsset material,
        LocalEpic110OptionState nextTargetOpt,
        LocalEpic110OptionState nextMaterialOpt)
    {
        var aTarget = target.Attributes;
        var aMat = material.Attributes;

        bool targetHasHazy = LocalMistGearRules.IsHazyMistGearFusion(target);
        bool matHasHazy = LocalMistGearRules.IsHazyMistGearFusion(material);
        bool targetIsPureMist = !targetHasHazy && nextTargetOpt.IsMistGear;
        bool matIsPureMist = !matHasHazy && nextMaterialOpt.IsMistGear;
        if ((targetIsPureMist && matHasHazy) || (matIsPureMist && targetHasHazy))
            throw new InvalidDataException("Cannot swap MistGear part fusion onto pure MistGear equipment");

        // Group 19 朦胧星辰百变的视觉标志 IsMistGear 必须随 Amalgamation(Group 19) 同步迁移，
        // 严禁转移走 Amalgamation 后在源装备遗留 IsMistGear=true 导致分解+提炼 1 变 2 刷部件。
        nextTargetOpt = nextTargetOpt with { IsMistGear = targetIsPureMist || matHasHazy };
        nextMaterialOpt = nextMaterialOpt with { IsMistGear = matIsPureMist || targetHasHazy };

        var nextTargetAttr = aTarget with
        {
            Reinforcement = aMat.Reinforcement,
            Forge = aMat.Forge,
            AmplificationType = aMat.AmplificationType,
            AmplificationValue = aMat.AmplificationValue,
            InitialAmplification = aMat.InitialAmplification,
            Enchantment = aMat.Enchantment,
            EnchantUpgradeCount = aMat.EnchantUpgradeCount,
            Amalgamation = aMat.Amalgamation,
            Inherited = aMat.Inherited || aMat.Reinforcement > 0 || aMat.Forge > 0 || aMat.AmplificationType > 0 || aMat.Enchantment > 0,
            Epic110Options = nextTargetOpt.IsDefault ? null : nextTargetOpt
        };
        var nextMatAttr = aMat with
        {
            Reinforcement = aTarget.Reinforcement,
            Forge = aTarget.Forge,
            AmplificationType = aTarget.AmplificationType,
            AmplificationValue = aTarget.AmplificationValue,
            InitialAmplification = aTarget.InitialAmplification,
            Enchantment = aTarget.Enchantment,
            EnchantUpgradeCount = aTarget.EnchantUpgradeCount,
            Amalgamation = aTarget.Amalgamation,
            Inherited = aTarget.Inherited,
            Epic110Options = nextMaterialOpt.IsDefault ? null : nextMaterialOpt
        };

        var updatedTarget = LocalEquipmentCraftRules.WithAttributes(target, nextTargetAttr);
        var updatedMat = LocalEquipmentCraftRules.WithAttributes(material, nextMatAttr);

        // 同步互换原生徽章槽块（offset 71..82）与融合属性词条块（offset 114..118，含巴卡尔融合武器焚烬龙焰 3 词条）
        var rawTarget = updatedTarget.Raw119.ToArray();
        var rawMat = updatedMat.Raw119.ToArray();
        byte[] tmpSockets = rawTarget.AsSpan(LocalEquipmentSocketRules.BlockOffset, LocalEquipmentSocketRules.BlockSize).ToArray();
        rawMat.AsSpan(LocalEquipmentSocketRules.BlockOffset, LocalEquipmentSocketRules.BlockSize)
            .CopyTo(rawTarget.AsSpan(LocalEquipmentSocketRules.BlockOffset, LocalEquipmentSocketRules.BlockSize));
        tmpSockets.CopyTo(rawMat.AsSpan(LocalEquipmentSocketRules.BlockOffset, LocalEquipmentSocketRules.BlockSize));

        const int fusionAbilityOffset = 0x72;
        const int fusionAbilityLength = 5;
        byte[] tmpFusionAbilities = rawTarget.AsSpan(fusionAbilityOffset, fusionAbilityLength).ToArray();
        rawMat.AsSpan(fusionAbilityOffset, fusionAbilityLength)
            .CopyTo(rawTarget.AsSpan(fusionAbilityOffset, fusionAbilityLength));
        tmpFusionAbilities.CopyTo(rawMat.AsSpan(fusionAbilityOffset, fusionAbilityLength));

        updatedTarget = updatedTarget with { Raw119 = rawTarget.ToImmutableArray() };
        updatedMat = updatedMat with { Raw119 = rawMat.ToImmutableArray() };
        return (updatedTarget, updatedMat);
    }

    private static LocalClient110GrowthPlan PlanOptionLottery(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110OptionLotteryCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.TargetList is not (0 or 3) || (cmd.LockedOptionMask & ~0x0F) != 0)
            throw new InvalidDataException("Invalid option lottery target or lock mask");
        bool single = cmd.SingleChangeSlot != byte.MaxValue || cmd.SingleChangeOptionId != 0;
        if (single && (cmd.SingleChangeSlot > 3 || cmd.SingleChangeOptionId == 0 || cmd.IsLevelReroll
                       || cmd.IsEquipmentLottery || cmd.LockedOptionMask != 0))
            throw new InvalidDataException("Invalid single option crystal selection");
        if (cmd.LockedOptionMask == 0x0F)
            throw new InvalidDataException("At least one option must be available to reroll");

        var rows = LocalItemRules.All(before);
        var target = rows.SingleOrDefault(r => r.Location == cmd.TargetList && r.Slot == cmd.TargetSlot)
            ?? throw new InvalidDataException("Option lottery target equipment is absent");
        if (cmd.TargetItemId != 0 && target.Template.TemplateId != cmd.TargetItemId)
            throw new InvalidDataException("Option lottery target item template changed");
        if (target.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
            throw new InvalidDataException("Option lottery requires equipment");

        // 领域之主属于材料组，不能用指定晶体消耗或覆盖这件装备的材料变更次数。
        if (!cmd.IsLevelReroll && !cmd.IsEquipmentLottery
            && catalog.FindMaterialOptionChange(target.Template.TemplateId) is { } rule)
        {
            if (cmd.CrystalSlot != ushort.MaxValue || single)
                throw new InvalidDataException("Material option change equipment cannot use an option crystal");
            RequireGrowthEquipment(target, cmd.TargetItemId);
            int locks = System.Numerics.BitOperations.PopCount(cmd.LockedOptionMask);
            if (cmd.TargetItemId == 0 || target.Attributes.Locked || target.Attributes.Binding != 0
                || target.Raw119[13] != 0 || LocalFixedExpirationPolicy.IsExpired(target, now)
                || locks >= 4 || locks >= rule.Costs.Length)
                throw new InvalidDataException("Invalid material option change target or locks");
            var options = ResolveEffectiveOptions(target, catalog)
                ?? throw new InvalidDataException("Material option change requires growth options");
            if (options.UsedCount >= rule.Limit)
                throw new InvalidDataException(OptionChangeLimitReached);
            var price = rule.Costs[locks];
            long carried = Math.Min(price.Gold, before.Gold);
            long cargo = price.Gold - carried;
            if (price.Gold <= 0 || price.Materials.IsDefaultOrEmpty ||
                cargo > 0 && (before.AccountCargoCapacity == 0 || cargo > before.AccountCargoGold))
                throw NativeError(22, "Insufficient gold for option change");
            var materials = ImmutableArray.CreateBuilder<LocalAssetDebit>();
            DebitMaterials(before, rows, materials, price.Materials, now);
            var changed = RerollOptions(options, rule.OptionPool, cmd.LockedOptionMask, seed)
                with { UsedCount = checked((byte)(options.UsedCount + 1)) };
            var paid = LocalAssetMutations.PlanChange(account, before, materials.ToImmutable(), [],
                new(Gold: -carried), debitTime: DateTimeOffset.FromUnixTimeSeconds(now));
            paid = paid with { AccountCargoGold = checked(before.AccountCargoGold - cargo) };
            var updated = target with { Attributes = target.Attributes with { Epic110Options = changed } };
            paid = LocalItemRules.WithItems(paid, LocalItemRules.All(paid).Select(r => r.InstanceId == target.InstanceId ? updated : r));
            ValidatePlannedAssets(account with { AccountCargoGold = paid.AccountCargoGold }, character, paid);
            return new(cmd, now, seed, character, paid,
                new LocalClient110GrowthResult(ResultItemId: target.Template.TemplateId, ResultSlot: target.Slot), catalog);
        }

        // 定位要消耗的次元晶体
        var requiredKind = cmd.IsEquipmentLottery
            ? Client110GrowthItemKind.EquipmentLotteryCrystal
            : Client110GrowthItemKind.OptionLotteryCrystal;
        LocalItemAsset crystal;
        Client110GrowthItemMeta crystalMeta;
        if (cmd.CrystalSlot != ushort.MaxValue)
        {
            crystal = rows.SingleOrDefault(r => r.Location == 0 && r.Slot == cmd.CrystalSlot)
                ?? throw new InvalidDataException("Option lottery crystal slot is empty");
            RequireUsableTicket(crystal, before, now);
            if (catalog.InspectStackable(crystal.Template.TemplateId) is not { } meta || meta.Kind != requiredKind)
                throw new InvalidDataException("Slot item is not a valid dimensional crystal");
            crystalMeta = meta;
        }
        else
        {
            int lockCount = System.Numerics.BitOperations.PopCount(cmd.LockedOptionMask);
            var selected = rows.Where(r => UsableTicket(r, before, now))
                .Select(r => (Item: r, Meta: catalog.InspectStackable(r.Template.TemplateId)))
                .Where(candidate => candidate.Meta?.Kind == requiredKind)
                .OrderBy(candidate => candidate.Meta?.SubMode == lockCount ? 0 : 1)
                .ThenBy(candidate => candidate.Item.Slot)
                .FirstOrDefault();
            crystalMeta = selected.Meta ?? throw new InvalidDataException("No usable dimensional crystal found in inventory");
            crystal = selected.Item;
        }

        var currentOpt = ResolveEffectiveOptions(target, catalog) ?? new LocalEpic110OptionState();
        LocalItemAsset updatedTarget;

        if (cmd.IsEquipmentLottery)
        {
            // C507 Action=343 [new random option equipment lottery] 变异的次元晶体：
            // 仅限背包内的 5 大定制史诗装备（恩特精灵/蓝灵绿玉石/森林之魔女/深潜迷航/海湾侠踪），
            // 变换为除放入装备之外的另一件同级定制史诗，重随全部 4 条可传送词条，保留属性等级与装备品级。
            if (cmd.TargetList != 0)
                throw new InvalidDataException("Equipment lottery requires an inventory equipment");
            if (target.Attributes.Locked)
                throw new InvalidDataException("Equipment lottery target equipment is locked");
            if (currentOpt.IsMistGear)
                throw new InvalidDataException("MistGear cannot be transformed by mutated dimensional crystal");
            // 变异结果可能跨部位或重置打造。先分离贴膜，避免按随机结果决定是否扣费。
            if (target.Attributes.Amalgamation is not null)
                throw new InvalidDataException("Separate the fusion equipment before using a mutated crystal");

            bool isSeon110 = target.Template.MinimumLevel >= 110;
            var pool = catalog.CustomEquipmentLotteryCandidates(isSeon110);
            var targetMeta = catalog.InspectEquipment(target.Template.TemplateId);
            uint canonicalTargetId = targetMeta?.ImportedTemplateId is > 0
                ? targetMeta.ImportedTemplateId
                : target.Template.TemplateId;
            if (pool.IsDefaultOrEmpty || !pool.Contains(canonicalTargetId))
                throw new InvalidDataException("Target equipment is not an eligible custom epic for mutated crystal");

            var otherIds = pool.Where(id => id != target.Template.TemplateId && id != canonicalTargetId).ToArray();
            if (otherIds.Length == 0)
                throw new InvalidDataException("No alternative custom epic template available for transformation");

            var rng = new Random(seed);
            LocalItemTemplate? newTemplate = null;
            ImmutableArray<ushort> newOptionPool = default;
            int startIdx = rng.Next(otherIds.Length);
            for (int attempt = 0; attempt < otherIds.Length; attempt++)
            {
                uint candidateId = otherIds[(startIdx + attempt) % otherIds.Length];
                var candidateTpl = catalog.PrepareEquipmentTemplate(candidateId);
                if (candidateTpl is null || candidateTpl.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
                    continue;
                var candidateOpts = catalog.ValidCustomOptions(candidateTpl.TemplateId, candidateTpl.WornSlot);
                if (candidateOpts.IsDefaultOrEmpty || candidateOpts.Length < 4)
                    continue;
                newTemplate = candidateTpl;
                newOptionPool = candidateOpts;
                break;
            }
            if (newTemplate is null)
                throw new InvalidDataException("Failed to resolve alternative custom epic template and option pool");

            var candidates = newOptionPool.ToList();
            var chosen = new ushort[4];
            for (int i = 0; i < 4; i++)
            {
                int pick = rng.Next(candidates.Count);
                chosen[i] = candidates[pick];
                candidates.RemoveAt(pick);
            }

            var nextOpt = new LocalEpic110OptionState(
                OptionExp: currentOpt.OptionExp,
                Option0: chosen[0],
                Option1: chosen[1],
                Option2: chosen[2],
                Option3: chosen[3],
                TransferredMask: 0,
                IsMistGear: false,
                ExtraFlags: 0) { UsedCount = currentOpt.UsedCount };

            // 账号绑定版 (10343547) 或跨部位变换时重置打造与防具材质，仅保留品级与属性等级；同部位保留打造
            bool resetUpgrades = crystal.Template.TemplateId == 10343547u
                || newTemplate.WornSlot != target.Template.WornSlot;
            if (resetUpgrades)
            {
                var attrs = new LocalItemAttributes(target.Attributes.QualitySeed, newTemplate.MaximumDurability)
                {
                    Epic110Options = nextOpt
                };
                var raw = new byte[119];
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), newTemplate.TemplateId);
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), target.Attributes.QualitySeed);
                BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), newTemplate.MaximumDurability);
                updatedTarget = target with
                {
                    Template = newTemplate,
                    Attributes = attrs,
                    Raw119 = raw.ToImmutableArray()
                };
            }
            else
            {
                ushort durability = Math.Min(target.Attributes.Durability, newTemplate.MaximumDurability);
                var raw = target.Raw119.ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), newTemplate.TemplateId);
                BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), durability);
                updatedTarget = target with
                {
                    Template = newTemplate,
                    Attributes = target.Attributes with { Durability = durability, Epic110Options = nextOpt },
                    Raw119 = raw.ToImmutableArray()
                };
            }
        }
        else
        {
            LocalEpic110OptionState nextOpt;

            if (cmd.IsLevelReroll)
            {
                // C2054 词条等级重随：在 [Lv.50..Lv.75] 间抽取不低于当前经验的新等级（若已 >= Lv.75 则至少 +1 级至上限）
                int currentLv = catalog.LevelForExp(currentOpt.OptionExp);
                int minLv = Math.Clamp(Math.Max(50, currentLv), 1, 75);
                int rolledLv = minLv + (int)((uint)seed % (uint)(80 - minLv + 1));
                ulong rolledExp = Math.Max(currentOpt.OptionExp, catalog.ExpForLevel(rolledLv));
                nextOpt = currentOpt with { OptionExp = rolledExp };
            }
            else if (single)
            {
                // C507 Action=344 指定更改单条词条魔方
                var validPool = catalog.ValidCustomOptions(target.Template.TemplateId, target.Template.WornSlot);
                if (!validPool.IsDefaultOrEmpty && !validPool.Contains(cmd.SingleChangeOptionId))
                    throw new InvalidDataException("Selected option ID is not valid for target equipment");
                for (int i = 0; i < 4; i++)
                {
                    if (i != cmd.SingleChangeSlot && currentOpt.GetOption(i) == cmd.SingleChangeOptionId)
                        throw new InvalidDataException("Equipment already contains selected option");
                }
                nextOpt = currentOpt.WithOption(cmd.SingleChangeSlot, cmd.SingleChangeOptionId);
            }
            else
            {
                // C2053 / C507 324/325/342 扭曲/锁词条次元晶体洗练 4 词条
                if (crystalMeta.RejectTransferredOptions && currentOpt.TransferredMask != 0)
                    throw new InvalidDataException("Crystal cannot reroll equipment with transferred options");
                if (crystalMeta.OptionChangeLimit > 0 && currentOpt.UsedCount >= crystalMeta.OptionChangeLimit)
                    throw new InvalidDataException(OptionChangeLimitReached);
                var validPool = catalog.ValidCustomOptions(target.Template.TemplateId, target.Template.WornSlot);
                nextOpt = RerollOptions(currentOpt, validPool, cmd.LockedOptionMask, seed);
                if (crystalMeta.OptionChangeLimit > 0)
                    nextOpt = nextOpt with { UsedCount = checked((byte)(currentOpt.UsedCount + 1)) };
            }

            updatedTarget = target with { Attributes = target.Attributes with { Epic110Options = nextOpt } };
        }

        var debits = ImmutableArray.Create(new LocalAssetDebit(crystal.InstanceId, 1, crystal));
        var next = LocalAssetMutations.PlanChange(account, before, debits, [], new());
        next = LocalItemRules.WithItems(next, LocalItemRules.All(next).Select(r => r.InstanceId == target.InstanceId ? updatedTarget : r));
        ValidatePlannedAssets(account, character, next);
        return new LocalClient110GrowthPlan(cmd, now, seed, character, next,
            new LocalClient110GrowthResult(LotteryPityCount: 1, ResultItemId: updatedTarget.Template.TemplateId, ResultSlot: updatedTarget.Slot), catalog);
    }

    private static LocalEpic110OptionState RerollOptions(LocalEpic110OptionState currentOpt,
        ImmutableArray<ushort> validPool, byte lockedMask, int seed)
    {
        if (validPool.IsDefaultOrEmpty || validPool.Length < 4)
            throw new InvalidDataException("Target equipment has no custom random option pool");

        var chosen = new ushort[4];
        var used = new HashSet<ushort>();
        for (int i = 0; i < 4; i++)
        {
            if ((lockedMask & (1 << i)) != 0)
            {
                ushort kept = currentOpt.GetOption(i);
                if (kept == 0)
                    throw new InvalidDataException("Cannot lock an uninitialized option slot");
                chosen[i] = kept;
                used.Add(kept);
            }
        }

        var candidates = validPool.Where(id => !used.Contains(id)).ToList();
        if (candidates.Count < 4 - used.Count)
            throw new InvalidDataException("Not enough distinct custom options in pool");

        var rng = new Random(seed);
        for (int i = 0; i < 4; i++)
        {
            if ((lockedMask & (1 << i)) != 0) continue;
            int pick = rng.Next(candidates.Count);
            chosen[i] = candidates[pick];
            candidates.RemoveAt(pick);
        }

        // 未锁定时清除传送标记；锁定时仅保留已锁定槽位的传送标记
        byte nextMask = (byte)(currentOpt.TransferredMask & lockedMask);
        return currentOpt with
        {
            Option0 = chosen[0],
            Option1 = chosen[1],
            Option2 = chosen[2],
            Option3 = chosen[3],
            TransferredMask = nextMask
        };
    }

    private static LocalClient110GrowthPlan PlanMistGearExchange(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110MistGearExchangeCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        // C1561 复用分流：魔法书「融合装备变换」(组 6/7/8/9/18 等) 走同系列融合变换，避免污染为星辰百变装
        if (cmd.ExchangeType is not (10 or 11 or 13 or 14)
            && catalog.FindFusionExchange(cmd.ExchangeType) is { } fusionExchange)
        {
            return PlanFusionExchange(account, before, character, cmd, fusionExchange, catalog, now, seed);
        }

        if (cmd.SourceList is not (0 or 3) || cmd.SourceSlot > ushort.MaxValue)
            throw new InvalidDataException("MistGear exchange source slot is invalid");

        var rows = LocalItemRules.All(before);
        var source = rows.SingleOrDefault(r => r.Location == cmd.SourceList && r.Slot == (ushort)cmd.SourceSlot)
            ?? throw new InvalidDataException("MistGear exchange source item is absent");
        if (cmd.SourceItemId != 0 && source.Template.TemplateId != cmd.SourceItemId)
            throw new InvalidDataException("MistGear exchange source item template changed");
        if (source.Attributes.Locked)
            throw new InvalidDataException("MistGear exchange source item is locked");

        var targetTemplate = catalog.PrepareEquipmentTemplate(cmd.TargetItemId)
            ?? throw new InvalidDataException("MistGear target equipment template is unavailable");
        if (targetTemplate.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
            throw new InvalidDataException("MistGear target must be equipment");
        if (catalog.HasCollectionCatalog && !catalog.IsCustomEpic(targetTemplate.TemplateId)
            || catalog.InspectEquipment(targetTemplate.TemplateId) is { OnlyGrowthMaterial: true } or { HasFixedOptions: true })
            throw new InvalidDataException("MistGear exchange requires a custom epic target");

        // 校验或补齐 4 条自选自定义词条
        var validPool = catalog.ValidCustomOptions(targetTemplate.TemplateId, targetTemplate.WornSlot);
        if (validPool.IsDefaultOrEmpty || validPool.Length < 4)
            throw new InvalidDataException("MistGear target equipment requires 4 valid custom options");
        ushort[] opts = [cmd.Option0, cmd.Option1, cmd.Option2, cmd.Option3];
        var chosen = new HashSet<ushort>();
        for (int i = 0; i < 4; i++)
        {
            if (opts[i] != 0)
            {
                if (!validPool.Contains(opts[i]))
                    throw new InvalidDataException($"Selected MistGear option {opts[i]} is invalid for target equipment");
                if (!chosen.Add(opts[i]))
                    throw new InvalidDataException("Selected MistGear options must be distinct");
            }
        }
        if (chosen.Count < 4)
        {
            foreach (ushort cand in validPool)
            {
                if (chosen.Count == 4) break;
                if (cand != 0 && chosen.Add(cand))
                {
                    for (int i = 0; i < 4; i++)
                    {
                        if (opts[i] == 0) { opts[i] = cand; break; }
                    }
                }
            }
        }

        if (chosen.Count != 4)
            throw new InvalidDataException("MistGear target requires four distinct nonzero options");
        bool isTicket = source.Template.Kind == LocalItemKind.Stackable;
        if (isTicket)
        {
            RequireUsableTicket(source, before, now);
            var meta = catalog.InspectStackable(source.Template.TemplateId);
            if (meta is not { Kind: Client110GrowthItemKind.MistGearTicket or Client110GrowthItemKind.MistGearMaterial })
                throw new InvalidDataException("Source stackable is not a MistGear exchange ticket");
            if (meta.Kind == Client110GrowthItemKind.MistGearTicket
                && (meta.MistGearTargetTemplateId == 0 || meta.MistGearTargetTemplateId != targetTemplate.TemplateId))
                throw new InvalidDataException("MistGear ticket does not match the requested equipment");

            // 璀璨的星辰百变装备原料 (10342938) 免材料/金币，但按客户端图鉴规则扣减所选 4 条图鉴属性各 1 个；小百变兑换券直出免扣图鉴
            var nextGameplay = character.Gameplay;
            if (meta.Kind == Client110GrowthItemKind.MistGearMaterial)
            {
                for (int i = 0; i < 4; i++)
                    nextGameplay = LocalCustomOptionCollectionRules.ConsumeOption(nextGameplay, targetTemplate.WornSlot, opts[i], 1);
            }
            var nextCharacter = ReferenceEquals(nextGameplay, character.Gameplay)
                ? character
                : character with { Gameplay = nextGameplay };

            // 生成全新 75 级星辰百变史诗放入背包
            uint qualitySeed = (uint)((Math.Abs(seed) % 999_999_997) + 1);
            var mistOptions = new LocalEpic110OptionState(
                OptionExp: catalog.Lv75Exp,
                Option0: opts[0],
                Option1: opts[1],
                Option2: opts[2],
                Option3: opts[3],
                TransferredMask: 0,
                IsMistGear: true,
                ExtraFlags: 0x01);
            var attrs = new LocalItemAttributes(qualitySeed, targetTemplate.MaximumDurability)
            {
                Epic110Options = mistOptions
            };
            var raw = new byte[119];
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), targetTemplate.TemplateId);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), qualitySeed);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), targetTemplate.MaximumDurability);

            var grant = new LocalAssetGrant(targetTemplate, 1, attrs, raw.ToImmutableArray());
            var debits = ImmutableArray.Create(new LocalAssetDebit(source.InstanceId, 1, source));
            var next = LocalAssetMutations.PlanChange(account, before, debits, [grant], new(), nextCharacter: nextCharacter);
            var grantedRow = LocalItemRules.All(next).Single(r =>
                r.Template.TemplateId == targetTemplate.TemplateId
                && r.Attributes.Epic110Options == mistOptions
                && !rows.Any(old => old.InstanceId == r.InstanceId));
            ValidatePlannedAssets(account, nextCharacter, next);
            return new LocalClient110GrowthPlan(cmd, now, seed, nextCharacter, next,
                new LocalClient110GrowthResult(
                    ExchangeType: cmd.ExchangeType,
                    ResultItemId: targetTemplate.TemplateId,
                    ResultSlot: grantedRow.Slot),
                catalog);
        }
        else
        {
            // 纯净星辰百变仍可能带普通贴膜。穿戴中或未分离贴膜时只能同部位变换。
            var oldOpt = source.Attributes.Epic110Options;
            if (oldOpt is null || !LocalMistGearRules.IsPureMistGear(source))
                throw new InvalidDataException("Source equipment is not a pure MistGear item");
            if ((cmd.SourceList == 3 || source.Attributes.Amalgamation is not null)
                && targetTemplate.WornSlot != source.Template.WornSlot)
                throw new InvalidDataException("Worn or fused MistGear cannot change equipment slot");

            // 已有星辰百变装备原地切换形态/词条（保留打造、徽章与经验等级，不低于 Lv.75），并按 PVF 扣减所选 4 条图鉴属性各 1 个
            var nextGameplay = character.Gameplay;
            for (int i = 0; i < 4; i++)
                nextGameplay = LocalCustomOptionCollectionRules.ConsumeOption(nextGameplay, targetTemplate.WornSlot, opts[i], 1);
            var nextCharacter = character with { Gameplay = nextGameplay };

            ulong keptExp = Math.Max(oldOpt.OptionExp, catalog.Lv75Exp);
            var nextOpt = oldOpt with
            {
                OptionExp = keptExp,
                Option0 = opts[0],
                Option1 = opts[1],
                Option2 = opts[2],
                Option3 = opts[3],
                TransferredMask = 0,
                IsMistGear = true,
                ExtraFlags = (byte)(oldOpt.ExtraFlags | 0x01)
            };
            var raw = source.Raw119.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), targetTemplate.TemplateId);
            ushort durability = Math.Min(source.Attributes.Durability, targetTemplate.MaximumDurability);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), durability);

            var updated = source with
            {
                Template = targetTemplate,
                Attributes = source.Attributes with { Durability = durability, Epic110Options = nextOpt },
                Raw119 = raw.ToImmutableArray()
            };
            var next = LocalItemRules.WithItems(before, rows.Select(r => r.InstanceId == source.InstanceId ? updated : r));
            ValidatePlannedAssets(account, nextCharacter, next);
            return new LocalClient110GrowthPlan(cmd, now, seed, nextCharacter, next,
                new LocalClient110GrowthResult(
                    ExchangeType: cmd.ExchangeType,
                    ResultItemId: targetTemplate.TemplateId,
                    ResultSlot: updated.Slot),
                catalog);
        }
    }

    private static LocalClient110GrowthPlan PlanWeaponCloneTransform(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110WeaponCloneTransformCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.TransformMode is not (1 or 2) || cmd.SelectedAbilityIndex > 3)
            throw new InvalidDataException("Invalid weapon clone transform mode or ability index");

        var bagRows = LocalItemRules.All(before);
        var ticket = bagRows.SingleOrDefault(r => r.Location == 0 && r.Slot == cmd.TicketSlot)
            ?? throw new InvalidDataException("Weapon clone transform ticket is absent");
        if (cmd.TicketItemId != 0 && ticket.Template.TemplateId != cmd.TicketItemId)
            throw new InvalidDataException("Weapon clone transform ticket template mismatch");
        RequireUsableTicket(ticket, before, now);

        var meta = catalog.InspectStackable(ticket.Template.TemplateId);
        var expectedKind = cmd.IsSkin ? Client110GrowthItemKind.SkinCloneTransform : Client110GrowthItemKind.WeaponCloneTransform;
        if (meta is null || meta.Kind != expectedKind)
            throw new InvalidDataException(cmd.IsSkin
                ? "Slot item is not a skin clone avatar transformer"
                : "Slot item is not a weapon clone avatar transformer");
        if (meta.SubMode is 1 or 2 && (uint)meta.SubMode != cmd.TransformMode)
            throw new InvalidDataException("Transformer mode differs from ticket resource");

        var specialItems = character.Gameplay.SpecialAssets.Items;
        var avatar = specialItems.SingleOrDefault(x => x.Location == 1 && x.Slot == cmd.AvatarSlot && x.Avatar is not null)
            ?? throw new InvalidDataException("Target clone avatar is absent from avatar bag");
        if (cmd.SourceAvatarTemplateId != 0 && avatar.Template.TemplateId != cmd.SourceAvatarTemplateId)
            throw new InvalidDataException("Source clone avatar template mismatch");
        if (avatar.Attributes.Locked)
            throw new InvalidDataException("Source clone avatar is locked");

        var resolved = (cmd.IsSkin
            ? catalog.ResolveSkinCloneTarget(character.Job, avatar.Template.TemplateId, cmd.TransformMode, cmd.SelectedTargetTemplateId, seed)
            : catalog.ResolveWeaponCloneTarget(character.Job, avatar.Template.TemplateId, cmd.TransformMode, cmd.SelectedTargetTemplateId, seed))
            ?? throw new InvalidDataException("Clone transform target template could not be resolved");

        // 保留双彩色徽章 Sockets、原克隆复制外观 Option 与染色 Colors；
        // 更新 TemplateId/ResourceHash，并将 SelectedAbilityIndex (0..3) 写入 Durability (Core153[11..13])。
        var core = avatar.Core153.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2, 4), resolved.TemplateId);
        BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(11, 2), cmd.SelectedAbilityIndex);

        var updatedAvatar = avatar with
        {
            Template = avatar.Template with
            {
                TemplateId = resolved.TemplateId,
                ResourceHash = resolved.ResourceHash
            },
            Attributes = avatar.Attributes with { Durability = cmd.SelectedAbilityIndex },
            Core153 = core.ToImmutableArray()
        };

        var updatedSpecials = specialItems.Select(x => x.InstanceId == avatar.InstanceId ? updatedAvatar : x).ToImmutableArray();
        var nextCharacter = character with
        {
            Gameplay = character.Gameplay with
            {
                SpecialAssets = character.Gameplay.SpecialAssets with { Items = updatedSpecials }
            }
        };

        var debits = ImmutableArray.Create(new LocalAssetDebit(ticket.InstanceId, 1, ticket));
        var next = LocalAssetsRules.PlanChange(account, before, debits, [], new(), nextCharacter: nextCharacter);
        ValidatePlannedAssets(account, nextCharacter, next);

        return new LocalClient110GrowthPlan(cmd, now, seed, nextCharacter, next,
            new LocalClient110GrowthResult(
                ResultItemId: resolved.TemplateId,
                ResultSlot: avatar.Slot,
                NewAbilityIndex: cmd.SelectedAbilityIndex),
            catalog);
    }

    private static LocalClient110GrowthPlan PlanCollectionExtract(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110CollectionExtractCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.Slot > ushort.MaxValue)
            throw new InvalidDataException("Collection extract slot is out of range");

        var rows = LocalItemRules.All(before);
        var source = rows.SingleOrDefault(r => r.Location == 0 && r.Slot == (ushort)cmd.Slot)
            ?? throw new InvalidDataException("Collection extract source equipment is absent");
        RequireGrowthEquipment(source, cmd.ItemId);
        if (!LocalItemQuickSlots.OpenInventory(source, before) || source.Attributes.Locked
            || LocalFixedExpirationPolicy.IsExpired(source, now))
            throw new InvalidDataException("Collection extract source equipment is unavailable");
        if (source.Attributes.Amalgamation is not null)
            throw new InvalidDataException("Separate the fusion before extracting custom options");
        if (!LocalCustomOptionCollectionRules.IsCustomCollectibleEquipment(source, catalog))
            throw new InvalidDataException("Equipment does not carry extractable custom options");

        ushort wornSlot = source.Template.WornSlot;
        var nextGameplay = LocalCustomOptionCollectionRules.CollectFromCustomEquipment(character.Gameplay, source, catalog);
        if (!LocalCustomOptionCollectionRules.HasChanged(character.Gameplay, nextGameplay))
            throw new InvalidDataException("No custom options could be added to collection");

        uint resonanceId = LocalCustomOptionCollectionRules.ResonanceTemplateForSlot(wornSlot);
        var resonanceTpl = catalog.PrepareEquipmentTemplate(resonanceId)
            ?? throw new InvalidDataException($"Resonance equipment template {resonanceId} is unavailable");

        var srcOpt = ResolveEffectiveOptions(source, catalog) ?? new LocalEpic110OptionState();
        uint qualitySeed = source.Attributes.QualitySeed is > 0 and < 999_999_999
            ? source.Attributes.QualitySeed
            : (uint)((Math.Abs(seed) % 999_999_997) + 1);
        var resOpt = new LocalEpic110OptionState(OptionExp: srcOpt.OptionExp);
        var resAttrs = new LocalItemAttributes(qualitySeed, resonanceTpl.MaximumDurability)
        {
            Epic110Options = resOpt
        };
        var raw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), resonanceTpl.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), qualitySeed);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), resonanceTpl.MaximumDurability);

        var nextCharacter = character with { Gameplay = nextGameplay };
        var debits = ImmutableArray.Create(new LocalAssetDebit(source.InstanceId, 1, source));
        var grants = ImmutableArray.Create(new LocalAssetGrant(resonanceTpl, 1, resAttrs, raw.ToImmutableArray()));
        var next = LocalAssetMutations.PlanChange(account, before, debits, grants, new(), nextCharacter: nextCharacter);
        var grantedRow = LocalItemRules.All(next).Single(r =>
            r.Template.TemplateId == resonanceTpl.TemplateId
            && !rows.Any(old => old.InstanceId == r.InstanceId));
        ValidatePlannedAssets(account, nextCharacter, next);
        return new LocalClient110GrowthPlan(cmd, now, seed, nextCharacter, next,
            new LocalClient110GrowthResult(
                ResultItemId: resonanceTpl.TemplateId,
                ResultSlot: grantedRow.Slot),
            catalog);
    }

    private static LocalClient110GrowthPlan PlanCollectionExchange(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110CollectionExchangeCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        if (cmd.GroupId > ushort.MaxValue || cmd.OptionId is 0 or > ushort.MaxValue || cmd.ExchangeCount is 0 or > 2000)
            throw new InvalidDataException("Invalid custom option collection exchange request");

        ushort groupId = (ushort)cmd.GroupId;
        ushort optionId = (ushort)cmd.OptionId;
        if (!LocalCustomOptionCollectionRules.IsSupportedGroup(groupId))
            throw new InvalidDataException("Unsupported custom option collection group");
        if (catalog.HasCollectionCatalog && !catalog.IsValidCollectionOption(groupId, optionId))
            throw new InvalidDataException("Option ID is not in this equipment group's custom collection");

        uint consumeAmount = checked(cmd.ExchangeCount * LocalCustomOptionCollectionRules.ExchangeCostPerReward);
        var nextGameplay = LocalCustomOptionCollectionRules.ConsumeOption(character.Gameplay, groupId, optionId, consumeAmount);
        var nextCharacter = character with { Gameplay = nextGameplay };

        var rewardTpl = catalog.PrepareStackableTemplate(LocalCustomOptionCollectionRules.ExchangeRewardItemId)
            ?? throw new InvalidDataException($"Collection exchange reward {LocalCustomOptionCollectionRules.ExchangeRewardItemId} is unavailable");
        if (rewardTpl.Kind != LocalItemKind.Stackable)
            throw new InvalidDataException("Collection exchange reward must be a stackable item");

        var rewardGrant = new LocalAssetGrant(
            rewardTpl,
            cmd.ExchangeCount,
            new LocalItemAttributes(0, 0));
        var next = LocalAssetMutations.PlanChange(account, before, [], [rewardGrant], new(), nextCharacter: nextCharacter);
        ValidatePlannedAssets(account, nextCharacter, next);
        return new LocalClient110GrowthPlan(cmd, now, seed, nextCharacter, next,
            new LocalClient110GrowthResult(ResultItemId: rewardTpl.TemplateId) { RewardCount = cmd.ExchangeCount },
            catalog);
    }

    private static LocalClient110GrowthPlan PlanEquipmentSpecificitySave(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalCharacter character,
        LocalClient110EquipmentSpecificitySaveCommand cmd,
        ILocalClient110GrowthCatalog catalog,
        long now,
        int seed)
    {
        uint totalOptionLevel = LocalEquipmentSpecificityRules.ComputeTotalOptionLevel(before.Worn, catalog);
        var table = catalog.GetEquipmentSpecificityTable();
        Span<uint> slots = [cmd.Slot0, cmd.Slot1, cmd.Slot2, cmd.Slot3, cmd.Slot4, cmd.Slot5];
        var selection = LocalEquipmentSpecificityRules.ValidateAndNormalizeSelection(
            totalOptionLevel,
            cmd.Category,
            cmd.SelectedCount,
            slots,
            table);

        var nextGameplay = LocalEquipmentSpecificityRules.WithSelection(character.Gameplay, selection);
        var nextCharacter = character with { Gameplay = nextGameplay };
        ValidatePlannedAssets(account, nextCharacter, before);
        return new LocalClient110GrowthPlan(
            cmd, now, seed, nextCharacter, before,
            new LocalClient110GrowthResult(ResultFlag: 1),
            catalog);
    }

    private static void RequireGrowthEquipment(LocalItemAsset row, uint expectedTemplateId)
    {
        if (expectedTemplateId != 0 && row.Template.TemplateId != expectedTemplateId)
            throw new InvalidDataException("Equipment template ID changed");
        if (row.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment) || row.Count != 1)
            throw new InvalidDataException("Growth requires a single weapon or equipment item");
    }

    private static bool UsableTicket(LocalItemAsset row, LocalAssetsSnapshot before, long now)
        => row.Template.Kind == LocalItemKind.Stackable && row.Count > 0
            && LocalItemQuickSlots.OpenInventory(row, before) && LocalItemRules.OrdinaryUsable(row)
            && !LocalFixedExpirationPolicy.IsExpired(row, now);

    private static void RequireUsableTicket(LocalItemAsset row, LocalAssetsSnapshot before, long now)
    {
        if (!UsableTicket(row, before, now))
            throw new InvalidDataException("Growth ticket is unavailable in the current inventory");
    }
}

// ======================== 110CN 核心养成事务执行器 ========================

public sealed class LocalClient110GrowthExecutor(
    ILocalAssetsStore store,
    ILocalClient110GrowthCatalog catalog,
    ICommandExecutor inner,
    Func<long>? clock = null,
    Func<int>? seedGenerator = null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not (LocalClient110OptionGrowthCommand
            or LocalClient110OptionTransmitCommand
            or LocalClient110EquipChangeCommand
            or LocalClient110OptionLotteryCommand
            or LocalClient110MistGearExchangeCommand
            or LocalClient110WeaponCloneTransformCommand
            or LocalClient110CollectionExtractCommand
            or LocalClient110CollectionExchangeCommand
            or LocalClient110SeonUpgradeCommand
            or LocalClient110CarvingOrFusionUpgradeCommand
            or LocalClient110FusionCommand
            or LocalClient110SeparationCommand
            or LocalClient110FusionRerollCommand
            or LocalClient110BakalWeaponCraftCommand
            or LocalClient110BakalWeaponOptionChangeCommand
            or LocalClient110BakalWeaponFlameRollCommand
            or LocalClient110BakalWeaponFlameApplyCommand
            or LocalClient110BakalWeaponAutoRollCommand
            or LocalClient110BakalWeaponEffectCommand
            or LocalClient110EquipmentSpecificitySaveCommand))
        {
            return await inner.ExecuteAsync(command, context, token);
        }

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var before = context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalClient110GrowthStatus status, string? reason = null, ushort err = 19)
            => new("LocalClient110Growth", new LocalClient110GrowthOutcome(status, account, before, before, Reason: reason, ErrorCode: err));

        if (!LocalEntryRules.Owns(account, context.SessionId))
            return Reject(LocalClient110GrowthStatus.LeaseLost, "Account lease lost");

        if (command is LocalClient110BakalWeaponEffectCommand
            && context.Snapshot.Get<LocalTownRecovery>() is { } recovery && recovery.Current(account))
        {
            return Reject(LocalClient110GrowthStatus.Rejected, "Weapon effect registration is unavailable during town recovery");
        }

        if (command is LocalClient110EquipmentSpecificitySaveCommand or LocalClient110BakalWeaponEffectCommand
            && context.Snapshot.Get<LocalDungeonState>() is { } activeRun
            && activeRun.Current(account)
            && activeRun.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
        {
            return Reject(LocalClient110GrowthStatus.Rejected, "Equipment registration cannot be changed inside a dungeon", err: 1);
        }

        try
        {
            before = await store.ReadAssetsAsync(account, token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(before, account);

            // DNF.exe 实证: C2092 byte[19]==0(0x140875bf0 右按钮「应用转换属性」)应用新词条,
            // byte[19]==1(0x140875af0->0x1408761b0 左按钮「应用当前属性」/关窗)保留旧词条。
            if (command is LocalClient110BakalWeaponFlameApplyCommand applyCmd)
            {
                var pendingRoll = context.Snapshot.Get<LocalBakalPendingRoll>();
                if (pendingRoll is null || pendingRoll.WeaponInstanceId == Guid.Empty
                    || pendingRoll.Owner?.Matches(account, context.Snapshot.Get<LocalChannelState>()) != true)
                    throw new InvalidDataException("No Bakal flame roll belongs to the current selection");
                command = applyCmd with
                {
                    ExpectedRoll = pendingRoll,
                    CandidateOption0 = pendingRoll.CandidateOption0,
                    CandidateOption1 = pendingRoll.CandidateOption1,
                    CandidateOption2 = pendingRoll.CandidateOption2
                };
            }

            long now = (clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds()))();
            int seed = (seedGenerator ?? (() => RandomNumberGenerator.GetInt32(1, int.MaxValue)))();
            bool allowSpecialLobby = LocalSpecialChannelRules.CanProjectAssets(account, context.Snapshot.Get<LocalChannelState>());
            var plan = LocalClient110GrowthRules.Plan(account, before, command, catalog, now, seed, allowSpecialLobby);
            var write = await store.PrepareClient110GrowthAsync(account, before, plan, token);
            try
            {
                LocalPreparedGameplayProof.Validate(write, account, before, plan.Character, plan.Assets);
                LocalBakalPendingRoll? nextPending = null;
                if (command is LocalClient110BakalWeaponFlameRollCommand or LocalClient110BakalWeaponAutoRollCommand)
                {
                    var weaponRow = LocalItemRules.All(plan.Assets)
                        .SingleOrDefault(r => r.Location == plan.Result.ResultList && r.Slot == plan.Result.ResultSlot)
                        ?? throw new InvalidDataException("Rolled Bakal weapon is absent");
                    nextPending = new LocalBakalPendingRoll(
                        weaponRow.InstanceId,
                        plan.Result.ResultItemId,
                        plan.Result.CandidateOption0,
                        plan.Result.CandidateOption1,
                        plan.Result.CandidateOption2)
                    {
                        Owner = new(account.Account, account.OwnerGuid, account.Epoch, account.Selected!.Id,
                            context.Snapshot.Get<LocalChannelState>()?.SelectionGeneration ?? 0),
                        WeaponCore = weaponRow.Raw119
                    };
                }
                else if (command is LocalClient110BakalWeaponFlameApplyCommand)
                {
                    nextPending = new LocalBakalPendingRoll(Guid.Empty, 0, 0, 0, 0);
                }

                var success = new CommandEffect("LocalClient110Growth", new LocalClient110GrowthOutcome(
                    LocalClient110GrowthStatus.Succeeded,
                    write.ProposedAccount,
                    write.ProposedAssets,
                    before,
                    plan.Result,
                    Apply: true,
                    PendingBakalRoll: nextPending));
                return new CommandEffect("LocalClient110Growth",
                    Prepared: new LocalDungeonPreparedEffect(write, success, Reject(LocalClient110GrowthStatus.PersistenceFailure, "Commit rolled back")));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch (LocalEntryLeaseException) { return Reject(LocalClient110GrowthStatus.LeaseLost, "Lease lost"); }
        catch (LocalEntryPersistenceException ex) { return Reject(LocalClient110GrowthStatus.PersistenceFailure, ex.Phase); }
        catch (InvalidDataException ex) { return Reject(LocalClient110GrowthStatus.Rejected, ex.Message, ex.Data[LocalEquipmentCraftRules.NativeErrorKey] as ushort? ?? 19); }
        catch (OverflowException) { return Reject(LocalClient110GrowthStatus.Rejected, "Growth value overflow"); }
    }
}
