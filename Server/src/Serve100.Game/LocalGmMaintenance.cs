using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public enum LocalGmMaintenanceKind
{
    WalletDelta = 1,
    RestoreFatigue = 2,
    SetContract = 3,
    DeleteMails = 4,
    EditItem = 5,
    SetSkillPoints = 6,
    SetJob = 7,
    FillCollectBox = 8,
    FillTalismanRunes = 9,
    FillStorageCapacity = 10,
    SetLevel = 11,
    UnlockEquipmentSlots = 12
}

public sealed record LocalGmMaintenanceCommand(
    string Account,
    ushort Character,
    LocalGmMaintenanceKind Kind,
    Guid OperationId,
    string Reason) : SessionCommand
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long CeraDelta { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long GoldDelta { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long CoinDelta { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte ContractType { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ContractDays { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<long> MailIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ForceDelete { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalGmItemEdit? ItemEdit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Sp { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Tp { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Job { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? GrowType { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Level { get; init; }
}

public sealed record LocalGmMaintenanceAuditInput(
    string Source,
    string Version,
    LocalGmMaintenanceCommand Intent);

public sealed record LocalGmMaintenanceAuditResult(
    LocalGmMaintenanceKind Kind,
    long CeraBefore,
    long CeraAfter,
    long GoldBefore,
    long GoldAfter,
    long CoinBefore,
    long CoinAfter,
    ushort FatigueBefore,
    ushort FatigueAfter,
    ushort FatigueLimit,
    byte ContractType,
    long ContractExpiresAt,
    int DeletedMails,
    string Summary)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? ItemCountBefore { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SpBefore { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SpAfter { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TpBefore { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TpAfter { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LevelBefore { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LevelAfter { get; init; }
}

public static class LocalGmMaintenanceRules
{
    public const string Source = "LocalOperator";
    public const string Version = "AuthorizedGmMaintenance/v1";

    /// <summary>Host 启动时绑定：按目标职业/转职阶段重建技能与属性。入参 (角色, 目标 Job, 目标 GrowType)。</summary>
    public static Func<LocalCharacter, byte, byte, LocalCharacter>? JobChangeResolver { get; set; }

    /// <summary>Host 启动时绑定：填满当前角色所有已开放收集箱页签。</summary>
    public static Func<LocalCharacter, DateTimeOffset, (LocalGameplayProfile Profile, string Summary)>? CollectBoxFillResolver { get; set; }

    /// <summary>Host 启动时绑定：向护石/符文背包发放满级护石与符文。</summary>
    public static Func<LocalCharacter, DateTimeOffset, (LocalGameplayProfile Profile, string Summary)>? TalismanRuneFillResolver { get; set; }

    /// <summary>Host 启动时绑定：调整角色等级（同步经验、成长属性与升级 SP/TP）。入参 (角色, 目标等级)。</summary>
    public static Func<LocalCharacter, byte, (LocalCharacter Character, string Summary)>? LevelChangeResolver { get; set; }

    public static string ReceiptKey(Guid operationId) => $"gm-maint:{operationId:N}";

    public static string Input(LocalGmMaintenanceCommand command)
        => JsonSerializer.Serialize(new LocalGmMaintenanceAuditInput(Source, Version, command));

    public static void ValidateIntent(LocalGmMaintenanceCommand command)
    {
        if (!LocalAccountIdentity.IsValid(command.Account) || command.Character == 0
            || command.OperationId == Guid.Empty || !Enum.IsDefined(command.Kind)
            || string.IsNullOrWhiteSpace(command.Reason) || command.Reason.Length > 256
            || command.Reason.Any(char.IsControl))
            throw new InvalidDataException("Invalid bounded GM maintenance intent");
        if (command.Kind != LocalGmMaintenanceKind.EditItem && command.ItemEdit is not null)
            throw new InvalidDataException("Unrelated GM item edit fields");
        if (command.Kind != LocalGmMaintenanceKind.SetSkillPoints && (command.Sp is not null || command.Tp is not null))
            throw new InvalidDataException("Unrelated GM skill point fields");
        if (command.Kind != LocalGmMaintenanceKind.SetJob && (command.Job is not null || command.GrowType is not null))
            throw new InvalidDataException("Unrelated GM class change fields");
        if (command.Kind != LocalGmMaintenanceKind.SetLevel && command.Level is not null)
            throw new InvalidDataException("Unrelated GM level fields");
        switch (command.Kind)
        {
            case LocalGmMaintenanceKind.SetLevel:
                if (command.Level is null)
                    throw new InvalidDataException("Level maintenance requires target level");
                if (command.Level is < 1 or > 110)
                    throw new InvalidDataException("Level must be within 1..110");
                if (command.CeraDelta != 0 || command.GoldDelta != 0 || command.CoinDelta != 0
                    || command.ContractType != 0 || command.ContractDays != 0
                    || !command.MailIds.IsDefaultOrEmpty || command.ForceDelete)
                    throw new InvalidDataException("Level maintenance contains unrelated fields");
                break;
            case LocalGmMaintenanceKind.FillCollectBox:
            case LocalGmMaintenanceKind.FillTalismanRunes:
            case LocalGmMaintenanceKind.FillStorageCapacity:
            case LocalGmMaintenanceKind.UnlockEquipmentSlots:
                if (command.CeraDelta != 0 || command.GoldDelta != 0 || command.CoinDelta != 0
                    || command.ContractType != 0 || command.ContractDays != 0
                    || !command.MailIds.IsDefaultOrEmpty || command.ForceDelete)
                    throw new InvalidDataException("Fill maintenance contains unrelated fields");
                break;
            case LocalGmMaintenanceKind.SetJob:
                if (command.Job is null && command.GrowType is null)
                    throw new InvalidDataException("Class change requires Job or GrowType");
                if (command.Job is < 0 or > 16)
                    throw new InvalidDataException("Job must be within 0..16");
                if (command.GrowType is { } g && (g is < 1 or > 0x35 || (g & 15) is < 1 or > 5 || (g >> 4) > 3))
                    throw new InvalidDataException("GrowType must be packed as stage(0..3)<<4 | branch(1..5)");
                if (command.CeraDelta != 0 || command.GoldDelta != 0 || command.CoinDelta != 0
                    || command.ContractType != 0 || command.ContractDays != 0
                    || !command.MailIds.IsDefaultOrEmpty || command.ForceDelete)
                    throw new InvalidDataException("Class change contains unrelated fields");
                break;
            case LocalGmMaintenanceKind.SetSkillPoints:
                if (command.Sp is null && command.Tp is null)
                    throw new InvalidDataException("Skill point maintenance requires SP or TP");
                if (command.Sp is < 0 or > 65535 || command.Tp is < 0 or > 65535)
                    throw new InvalidDataException("SP/TP must be within 0..65535");
                if (command.CeraDelta != 0 || command.GoldDelta != 0 || command.CoinDelta != 0
                    || command.ContractType != 0 || command.ContractDays != 0
                    || !command.MailIds.IsDefaultOrEmpty || command.ForceDelete)
                    throw new InvalidDataException("Skill point maintenance contains unrelated fields");
                break;
            case LocalGmMaintenanceKind.EditItem:
                if (command.ItemEdit is not { } edit || command.CeraDelta != 0 || command.GoldDelta != 0
                    || command.CoinDelta != 0 || command.ContractType != 0 || command.ContractDays != 0
                    || !command.MailIds.IsDefaultOrEmpty || command.ForceDelete)
                    throw new InvalidDataException("Missing GM item edit or unrelated fields");
                edit.Validate();
                break;
            case LocalGmMaintenanceKind.WalletDelta:
                if (command.CeraDelta == 0 && command.GoldDelta == 0 && command.CoinDelta == 0)
                    throw new InvalidDataException("Wallet maintenance requires at least one non-zero delta");
                if (command.CeraDelta is < -int.MaxValue or > int.MaxValue
                    || command.GoldDelta is < -int.MaxValue or > int.MaxValue
                    || command.CoinDelta is < -1_000_000 or > 1_000_000)
                    throw new InvalidDataException("Wallet maintenance delta exceeds bounded limits");
                if (command.ContractType != 0 || command.ContractDays != 0 || !command.MailIds.IsDefaultOrEmpty || command.ForceDelete)
                    throw new InvalidDataException("Wallet maintenance contains unrelated fields");
                break;
            case LocalGmMaintenanceKind.RestoreFatigue:
                if (command.CeraDelta != 0 || command.GoldDelta != 0 || command.CoinDelta != 0
                    || command.ContractType != 0 || command.ContractDays != 0
                    || !command.MailIds.IsDefaultOrEmpty || command.ForceDelete)
                    throw new InvalidDataException("Restore fatigue contains unrelated fields");
                break;
            case LocalGmMaintenanceKind.SetContract:
                if (command.ContractType is not (LocalPremiumRules.Conqueror or LocalPremiumRules.SkillMaster
                    or LocalPremiumRules.BlackDiamond or LocalPremiumRules.Crystal or LocalPremiumRules.Growth))
                    throw new InvalidDataException("Unsupported account contract type (allowed: 22/27/56/84/97)");
                if (command.ContractDays is < 0 or > 3650)
                    throw new InvalidDataException("Contract days must be within 0..3650");
                if (command.CeraDelta != 0 || command.GoldDelta != 0 || command.CoinDelta != 0
                    || !command.MailIds.IsDefaultOrEmpty || command.ForceDelete)
                    throw new InvalidDataException("Contract maintenance contains unrelated fields");
                break;
            case LocalGmMaintenanceKind.DeleteMails:
                if (command.MailIds.IsDefaultOrEmpty || command.MailIds.Length > 100
                    || command.MailIds.Any(id => id <= 0)
                    || command.MailIds.Distinct().Count() != command.MailIds.Length)
                    throw new InvalidDataException("Mail cleanup requires 1..100 distinct positive mail IDs");
                if (command.CeraDelta != 0 || command.GoldDelta != 0 || command.CoinDelta != 0
                    || command.ContractType != 0 || command.ContractDays != 0)
                    throw new InvalidDataException("Mail cleanup contains unrelated fields");
                break;
            default:
                throw new InvalidDataException("Unsupported GM maintenance kind");
        }
    }

    public static LocalRewardReceipt? Receipt(LocalAssetsSnapshot assets, LocalGmMaintenanceCommand command)
    {
        string key = ReceiptKey(command.OperationId);
        if (!assets.Receipts.TryGetValue(key, out var receipt)) return null;
        if (receipt.Revision <= 0 || receipt.Revision > assets.Revision)
            throw new InvalidDataException("GM maintenance receipt is outside the committed asset revision");
        if (receipt.Key != key || receipt.Input != Input(command))
            throw new InvalidDataException("GM maintenance operation conflicts with its committed intent");
        var result = JsonSerializer.Deserialize<LocalGmMaintenanceAuditResult>(receipt.Result)
            ?? throw new InvalidDataException("GM maintenance result is absent");
        if (result.Kind != command.Kind || receipt.Result != JsonSerializer.Serialize(result))
            throw new InvalidDataException("GM maintenance receipt has an invalid committed result");
        // The shared asset transaction records only positive stack deltas. A later
        // replay must compare the original quantity, not today's inventory.
        if (command is { Kind: LocalGmMaintenanceKind.EditItem, ItemEdit: { Action: "Count", Count: { } after } edit })
        {
            if (result.ItemCountBefore is not { } before || before == 0 || before == after)
                throw new InvalidDataException("GM item receipt has no valid original count");
            if (after > before)
            {
                var grant = new LocalAssetGrantResult(edit.InstanceId, edit.TemplateId, edit.Location, edit.Slot, after - before);
                if (receipt.Grants.IsDefault || receipt.Grants.Length != 1 || receipt.Grants[0] != grant)
                    throw new InvalidDataException("GM item grant conflicts with the committed increase");
                return receipt;
            }
        }
        else if (result.ItemCountBefore.HasValue)
            throw new InvalidDataException("Unrelated GM item quantity in receipt");
        if (receipt.Grants.IsDefault || !receipt.Grants.IsEmpty)
            throw new InvalidDataException("GM maintenance receipt has unexpected item grants");
        return receipt;
    }

    public static LocalGmOfflineGrantPlan Plan(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalGmMaintenanceCommand command, DateTimeOffset now)
    {
        ValidateIntent(command);
        LocalAssetsRules.Validate(before, account);
        if (account.Account != command.Account || account.Selected is not { Gameplay.Initialized: true } character
            || character.Id != command.Character)
            throw new InvalidDataException("GM maintenance target differs from the loaded character");
        string key = ReceiptKey(command.OperationId);
        string input = Input(command);
        var nextChar = character;
        var nextAssets = before;
        LocalGmMaintenanceAuditResult audit;
        switch (command.Kind)
        {
            case LocalGmMaintenanceKind.WalletDelta:
            {
                long cera = checked(before.Cera + command.CeraDelta);
                long gold = checked(before.Gold + command.GoldDelta);
                long coin = checked(before.Coin + command.CoinDelta);
                if (cera < 0 || cera > int.MaxValue || gold < 0 || gold > int.MaxValue || coin < 0 || coin > uint.MaxValue)
                    throw new InvalidDataException("货币调整后超出原生余额范围（不能为负或超过上限）");
                audit = new(command.Kind, before.Cera, cera, before.Gold, gold, before.Coin, coin,
                    character.Gameplay.Progression.Fatigue, character.Gameplay.Progression.Fatigue,
                    character.Gameplay.Progression.FatigueLimit, 0, 0, 0,
                    $"点券 {before.Cera}->{cera}，金币 {before.Gold}->{gold}，复活币 {before.Coin}->{coin}");
                nextAssets = LocalAssetMutations.PlanChange(account, before, [], [],
                    new(Gold: command.GoldDelta, Coin: command.CoinDelta, Cera: command.CeraDelta),
                    new(key, input, JsonSerializer.Serialize(audit)), nextChar) with { LastMove = before.LastMove };
                break;
            }
            case LocalGmMaintenanceKind.RestoreFatigue:
            {
                var refreshed = LocalProgressionRules.SyncFatigue(character.Gameplay.Progression, before.Premium, now);
                if (refreshed.FatigueLimit == 0)
                    throw new InvalidDataException("角色没有有效的疲劳上限");
                nextChar = character with
                {
                    Gameplay = character.Gameplay with
                    {
                        Progression = refreshed with { Fatigue = refreshed.FatigueLimit }
                    }
                };
                audit = new(command.Kind, before.Cera, before.Cera, before.Gold, before.Gold, before.Coin, before.Coin,
                    character.Gameplay.Progression.Fatigue, refreshed.FatigueLimit, refreshed.FatigueLimit, 0, 0, 0,
                    $"疲劳 {character.Gameplay.Progression.Fatigue}->{refreshed.FatigueLimit}/{refreshed.FatigueLimit}");
                nextAssets = LocalAssetMutations.PlanChange(account, before, [], [], new(),
                    new(key, input, JsonSerializer.Serialize(audit)), nextChar) with { LastMove = before.LastMove };
                break;
            }
            case LocalGmMaintenanceKind.SetContract:
            {
                long nowSec = now.ToUnixTimeSeconds();
                if (nowSec <= 0) throw new InvalidDataException("Invalid maintenance timestamp");
                long deadline = command.ContractDays == 0 ? 0 : checked(nowSec + (long)command.ContractDays * 86400L);
                var nextPremium = command.ContractType switch
                {
                    LocalPremiumRules.Conqueror => before.Premium with { ConquerorExpiresAt = deadline },
                    LocalPremiumRules.SkillMaster => before.Premium with { SkillMasterExpiresAt = deadline },
                    LocalPremiumRules.BlackDiamond => before.Premium with { BlackDiamondExpiresAt = deadline },
                    LocalPremiumRules.Crystal => before.Premium with { CrystalExpiresAt = deadline },
                    LocalPremiumRules.Growth => before.Premium with { GrowthExpiresAt = deadline },
                    _ => throw new InvalidDataException("Unsupported account contract type")
                };
                LocalPremiumRules.Validate(nextPremium);
                string label = command.ContractType switch
                {
                    LocalPremiumRules.Conqueror => "霸王之契约",
                    LocalPremiumRules.SkillMaster => "达人之契约",
                    LocalPremiumRules.BlackDiamond => "黑钻会员",
                    LocalPremiumRules.Crystal => "晶之契约",
                    LocalPremiumRules.Growth => "成长之契约",
                    _ => "契约"
                };
                if (command.ContractType == LocalPremiumRules.BlackDiamond)
                {
                    var synced = LocalProgressionRules.SyncFatigue(character.Gameplay.Progression, nextPremium, now);
                    if (synced != character.Gameplay.Progression)
                        nextChar = character with { Gameplay = character.Gameplay with { Progression = synced } };
                }
                audit = new(command.Kind, before.Cera, before.Cera, before.Gold, before.Gold, before.Coin, before.Coin,
                    character.Gameplay.Progression.Fatigue, nextChar.Gameplay.Progression.Fatigue,
                    nextChar.Gameplay.Progression.FatigueLimit, command.ContractType, deadline, 0,
                    command.ContractDays == 0 ? $"{label}已清空" : $"{label}设为 {command.ContractDays} 天");
                nextAssets = LocalAssetMutations.PlanChange(account, before, [], [], new(),
                    new(key, input, JsonSerializer.Serialize(audit)), nextChar) with { Premium = nextPremium, LastMove = before.LastMove };
                break;
            }
            case LocalGmMaintenanceKind.EditItem:
            {
                var result = command.ItemEdit!.Apply(account, before, now);
                nextChar = result.Character;
                var progression = character.Gameplay.Progression;
                audit = new(command.Kind, before.Cera, before.Cera, before.Gold, before.Gold, before.Coin, before.Coin,
                    progression.Fatigue, progression.Fatigue, progression.FatigueLimit, 0, 0, 0, result.Summary);
                if (command.ItemEdit.Action == "Count")
                    audit = audit with { ItemCountBefore = LocalItemRules.All(before).Single(i => i.InstanceId == command.ItemEdit.InstanceId).Count };
                nextAssets = LocalAssetMutations.PlanChange(account, before, [], [], new(),
                    new(key, input, JsonSerializer.Serialize(audit)), nextChar) with
                {
                    Items = result.Assets.Items, Weapons = result.Assets.Weapons, LastMove = null
                };
                break;
            }
            case LocalGmMaintenanceKind.SetSkillPoints:
            {
                var progression = character.Gameplay.Progression;
                int sp = command.Sp ?? progression.Sp;
                int tp = command.Tp ?? progression.Tp;
                nextChar = character with
                {
                    Gameplay = character.Gameplay with
                    {
                        Progression = progression with { Sp = checked((ushort)sp), Tp = checked((ushort)tp) }
                    }
                };
                audit = new(command.Kind, before.Cera, before.Cera, before.Gold, before.Gold, before.Coin, before.Coin,
                    progression.Fatigue, progression.Fatigue, progression.FatigueLimit, 0, 0, 0,
                    $"SP {progression.Sp}->{sp}，TP {progression.Tp}->{tp}")
                { SpBefore = progression.Sp, SpAfter = sp, TpBefore = progression.Tp, TpAfter = tp };
                nextAssets = LocalAssetMutations.PlanChange(account, before, [], [], new(),
                    new(key, input, JsonSerializer.Serialize(audit)), nextChar) with { LastMove = before.LastMove };
                break;
            }
            case LocalGmMaintenanceKind.SetJob:
            {
                byte currentJob = character.Job;
                byte currentGrow = character.Gameplay.Progression.GrowType;
                byte targetJob = checked((byte)(command.Job ?? currentJob));
                byte targetGrow = checked((byte)(command.GrowType ?? currentGrow));
                if (targetJob == currentJob && targetGrow == currentGrow)
                    throw new InvalidDataException("目标职业与转职阶段均未改变");
                var resolver = JobChangeResolver
                    ?? throw new InvalidDataException("职业转职资源尚未就绪，请稍后重试");
                nextChar = resolver(character, targetJob, targetGrow);
                foreach (var worn in LocalItemRules.All(before))
                {
                    if (worn.Location != 3) continue;
                    if (nextChar.Job > 16 || !LocalItemRules.PermitsJob(worn.Template, nextChar.Job)
                        && !(nextChar.Job == 16 && worn.Template.UsableJobs != 0))
                        throw new InvalidDataException($"转职失败：已穿戴装备 #{worn.Template.TemplateId} 不适用于目标职业，请先脱下");
                }
                var nextProgression = nextChar.Gameplay.Progression;
                audit = new(command.Kind, before.Cera, before.Cera, before.Gold, before.Gold, before.Coin, before.Coin,
                    character.Gameplay.Progression.Fatigue, nextProgression.Fatigue, nextProgression.FatigueLimit, 0, 0, 0,
                    $"职业 {currentJob}->{nextChar.Job}，转职阶段 {currentGrow}->{nextProgression.GrowType}，SP/TP {nextProgression.Sp}/{nextProgression.Tp}");
                nextAssets = LocalAssetMutations.PlanChange(account, before, [], [], new(),
                    new(key, input, JsonSerializer.Serialize(audit)), nextChar) with { LastMove = before.LastMove };
                break;
            }
            case LocalGmMaintenanceKind.SetLevel:
            {
                byte targetLevel = checked((byte)command.Level!.Value);
                if (targetLevel == character.Level)
                    throw new InvalidDataException("目标等级与当前等级一致，无需调整");
                var resolver = LevelChangeResolver
                    ?? throw new InvalidDataException("角色成长目录尚未就绪，请稍后重试");
                LocalCharacter changed;
                string levelSummary;
                try { (changed, levelSummary) = resolver(character, targetLevel); }
                catch (InvalidDataException) { throw; }
                catch (Exception error) when (error is InvalidOperationException or ArgumentOutOfRangeException or OverflowException)
                { throw new InvalidDataException("等级调整失败：" + error.Message); }
                nextChar = changed;
                var nextProgression = changed.Gameplay.Progression;
                audit = new(command.Kind, before.Cera, before.Cera, before.Gold, before.Gold, before.Coin, before.Coin,
                    character.Gameplay.Progression.Fatigue, nextProgression.Fatigue, nextProgression.FatigueLimit, 0, 0, 0,
                    levelSummary)
                {
                    LevelBefore = character.Level, LevelAfter = nextChar.Level,
                    SpBefore = character.Gameplay.Progression.Sp, SpAfter = nextProgression.Sp,
                    TpBefore = character.Gameplay.Progression.Tp, TpAfter = nextProgression.Tp
                };
                nextAssets = LocalAssetMutations.PlanChange(account, before, [], [], new(),
                    new(key, input, JsonSerializer.Serialize(audit)), nextChar) with { LastMove = before.LastMove };
                break;
            }
            case LocalGmMaintenanceKind.FillCollectBox:
            {
                var resolver = CollectBoxFillResolver
                    ?? throw new InvalidDataException("收集箱配置尚未就绪，请稍后重试");
                var (profile, summary) = resolver(character, now);
                nextChar = character with { Gameplay = profile };
                var progression = character.Gameplay.Progression;
                audit = new(command.Kind, before.Cera, before.Cera, before.Gold, before.Gold, before.Coin, before.Coin,
                    progression.Fatigue, progression.Fatigue, progression.FatigueLimit, 0, 0, 0, summary);
                nextAssets = LocalAssetMutations.PlanChange(account, before, [], [], new(),
                    new(key, input, JsonSerializer.Serialize(audit)), nextChar) with { LastMove = before.LastMove };
                break;
            }
            case LocalGmMaintenanceKind.FillTalismanRunes:
            {
                var resolver = TalismanRuneFillResolver
                    ?? throw new InvalidDataException("护石符文配置尚未就绪，请稍后重试");
                var (profile, summary) = resolver(character, now);
                nextChar = character with { Gameplay = profile };
                var progression = character.Gameplay.Progression;
                audit = new(command.Kind, before.Cera, before.Cera, before.Gold, before.Gold, before.Coin, before.Coin,
                    progression.Fatigue, progression.Fatigue, progression.FatigueLimit, 0, 0, 0, summary);
                nextAssets = LocalAssetMutations.PlanChange(account, before, [], [], new(),
                    new(key, input, JsonSerializer.Serialize(audit)), nextChar) with { LastMove = before.LastMove };
                break;
            }
            case LocalGmMaintenanceKind.FillStorageCapacity:
            {
                // 110CN etc/accountcargo.etc 最高阶段为 240 格，超过 240 会导致客户端点击存入金币时查表空指针闪退
                const ushort maxPersonal = 264, maxExtended = 264, maxAccount = 240;
                const byte maxBag = 24;
                bool hasLegacyHighAccountSlot = LocalItemRules.All(before).Any(x => x.Location == 12 && x.Slot >= maxAccount);
                ushort targetAccount = before.AccountCargoCapacity > maxAccount && hasLegacyHighAccountSlot
                    ? before.AccountCargoCapacity
                    : maxAccount;
                if (before.PersonalCargoCapacity >= maxPersonal && before.ExtendedPersonalCargoCapacity >= maxExtended
                    && before.AccountCargoCapacity == targetAccount && before.BagExpansion >= maxBag)
                    throw new InvalidDataException("仓库与背包容量已经全部拉满");
                audit = new(command.Kind, before.Cera, before.Cera, before.Gold, before.Gold, before.Coin, before.Coin,
                    character.Gameplay.Progression.Fatigue, character.Gameplay.Progression.Fatigue,
                    character.Gameplay.Progression.FatigueLimit, 0, 0, 0,
                    $"仓库容量已拉满：个人仓库 {before.PersonalCargoCapacity}->{maxPersonal}，扩展仓库 {before.ExtendedPersonalCargoCapacity}->{maxExtended}，账号金库 {before.AccountCargoCapacity}->{targetAccount}，背包扩展 {before.BagExpansion}->{maxBag}");
                nextAssets = LocalAssetMutations.PlanChange(account, before, [], [], new(),
                    new(key, input, JsonSerializer.Serialize(audit)), nextChar) with
                {
                    PersonalCargoCapacity = maxPersonal,
                    ExtendedPersonalCargoCapacity = maxExtended,
                    AccountCargoCapacity = targetAccount,
                    BagExpansion = maxBag,
                    LastMove = before.LastMove
                };
                break;
            }
            case LocalGmMaintenanceKind.UnlockEquipmentSlots:
            {
                var quests = character.Gameplay.Quests;
                byte beforeMask = LocalEquipmentSlotRules.UnlockMask(quests);
                const byte fullMask = 0x01 | 0x02 | 0x10;
                if ((beforeMask & fullMask) == fullMask)
                    throw new InvalidDataException("辅助装备、魔法石、耳环三个槽位均已解锁");
                var cleared = quests.Cleared.SetItem((ushort)649, 1).SetItem((ushort)650, 1).SetItem((ushort)2636, 1);
                var active = quests.Active.Remove((ushort)649).Remove((ushort)650).Remove((ushort)2636);
                nextChar = character with { Gameplay = character.Gameplay with { Quests = quests with { Cleared = cleared, Active = active } } };
                var progression = character.Gameplay.Progression;
                var parts = new List<string>(3);
                if ((beforeMask & 0x01) == 0) parts.Add("辅助装备");
                if ((beforeMask & 0x02) == 0) parts.Add("魔法石");
                if ((beforeMask & 0x10) == 0) parts.Add("耳环");
                audit = new(command.Kind, before.Cera, before.Cera, before.Gold, before.Gold, before.Coin, before.Coin,
                    progression.Fatigue, progression.Fatigue, progression.FatigueLimit, 0, 0, 0,
                    $"已解锁装备槽位：{string.Join("、", parts)}（任务 649/650/2636 已完成）");
                nextAssets = LocalAssetMutations.PlanChange(account, before, [], [], new(),
                    new(key, input, JsonSerializer.Serialize(audit)), nextChar) with { LastMove = before.LastMove };
                break;
            }
            case LocalGmMaintenanceKind.DeleteMails:
            {
                uint at = checked((uint)now.ToUnixTimeSeconds());
                var mailbox = character.Gameplay.Mailbox;
                var targetIds = command.MailIds.ToHashSet();
                var mails = mailbox.Mails.ToArray();
                int deleted = 0;
                for (int i = 0; i < mails.Length; i++)
                {
                    var mail = mails[i];
                    if (mail.Deleted || !targetIds.Contains(mail.MailId)) continue;
                    bool hasUnclaimedGold = mail.Gold > 0 && !mail.GoldClaimed;
                    bool hasUnexpiredAttachment = mail.Attachments.Any(a => !a.Claimed
                        && !LocalFixedExpirationPolicy.IsExpired(a.Asset, at));
                    if (!command.ForceDelete && (hasUnclaimedGold || hasUnexpiredAttachment))
                        throw new InvalidDataException($"邮件 #{mail.MailId} 仍有未领取的金币或未过期附件；如确认丢弃请勾选强制删除");
                    var clearedAttachments = mail.Attachments.Select(a => a.Claimed ? a : a with { Claimed = true }).ToImmutableArray();
                    mails[i] = mail with { Read = true, GoldClaimed = true, Attachments = clearedAttachments, Deleted = true };
                    deleted++;
                }
                if (deleted == 0)
                    throw new InvalidDataException("未找到可删除的指定邮件（可能已被删除）");
                var nextMailbox = mailbox with { Mails = mails.ToImmutableArray() };
                LocalMailboxRules.Validate(nextMailbox);
                nextChar = character with { Gameplay = character.Gameplay with { Mailbox = nextMailbox } };
                audit = new(command.Kind, before.Cera, before.Cera, before.Gold, before.Gold, before.Coin, before.Coin,
                    character.Gameplay.Progression.Fatigue, character.Gameplay.Progression.Fatigue,
                    character.Gameplay.Progression.FatigueLimit, 0, 0, deleted,
                    command.ForceDelete ? $"强制清理邮件 {deleted} 封" : $"清理已领/过期邮件 {deleted} 封");
                nextAssets = LocalAssetMutations.PlanChange(account, before, [], [], new(),
                    new(key, input, JsonSerializer.Serialize(audit)), nextChar) with { LastMove = before.LastMove };
                break;
            }
            default:
                throw new InvalidDataException("Unsupported GM maintenance kind");
        }
        return new(nextChar, nextAssets);
    }

    internal static bool IsExactOperatorGoldBypass(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalAssetsSnapshot next, LocalCharacter? character)
        => MatchesMaintenanceReceipt(account, before, next, character, LocalGmMaintenanceKind.WalletDelta,
            (intent, audit) => intent.GoldDelta > 0 && checked(before.Gold + intent.GoldDelta) == next.Gold
                && checked(before.Cera + intent.CeraDelta) == next.Cera
                && checked(before.Coin + intent.CoinDelta) == next.Coin
                && next.Gold <= int.MaxValue && next.Cera <= int.MaxValue && next.Coin <= uint.MaxValue
                && audit.GoldAfter == next.Gold && audit.CeraAfter == next.Cera && audit.CoinAfter == next.Coin);

    internal static bool IsExactOperatorContractGrant(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalAssetsSnapshot next, LocalCharacter? character)
        => MatchesMaintenanceReceipt(account, before, next, character, LocalGmMaintenanceKind.SetContract,
            (intent, audit) =>
            {
                var expectedPremium = intent.ContractType switch
                {
                    LocalPremiumRules.Conqueror => before.Premium with { ConquerorExpiresAt = audit.ContractExpiresAt },
                    LocalPremiumRules.SkillMaster => before.Premium with { SkillMasterExpiresAt = audit.ContractExpiresAt },
                    LocalPremiumRules.BlackDiamond => before.Premium with { BlackDiamondExpiresAt = audit.ContractExpiresAt },
                    LocalPremiumRules.Crystal => before.Premium with { CrystalExpiresAt = audit.ContractExpiresAt },
                    LocalPremiumRules.Growth => before.Premium with { GrowthExpiresAt = audit.ContractExpiresAt },
                    _ => null
                };
                return expectedPremium is not null && next.Premium == expectedPremium
                    && audit.ContractType == intent.ContractType
                    && (intent.ContractDays == 0 ? audit.ContractExpiresAt == 0 : audit.ContractExpiresAt > 0);
            });

    private static bool MatchesMaintenanceReceipt(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalAssetsSnapshot next, LocalCharacter? character, LocalGmMaintenanceKind kind,
        Func<LocalGmMaintenanceCommand, LocalGmMaintenanceAuditResult, bool> verify)
    {
        if (!LocalAccountIdentity.IsValid(account.Account) || account.Selected is not { } selected
            || character is not null && !LocalAssetsRules.SameAccountFacts(account, account with
            {
                Selected = character,
                Characters = account.Characters.Select(c => c.Id == character.Id ? character : c).ToImmutableArray()
            })
            || next.Receipts.Count != before.Receipts.Count + 1
            || before.Receipts.Any(p => !next.Receipts.TryGetValue(p.Key, out var prior) || !LocalItemRules.SameReceipt(p.Value, prior))
            || !LocalItemRules.SameAssets(before, next with
            {
                Gold = before.Gold, Cera = before.Cera, Coin = before.Coin,
                Premium = before.Premium, Receipts = before.Receipts
            }))
            return false;
        var added = next.Receipts.Where(p => !before.Receipts.ContainsKey(p.Key)).ToArray();
        if (added.Length != 1) return false;
        var receipt = added[0].Value;
        try
        {
            var input = JsonSerializer.Deserialize<LocalGmMaintenanceAuditInput>(receipt.Input);
            if (input is null || input.Source != Source || input.Version != Version || input.Intent is not { } intent)
                return false;
            if (intent.Kind != kind || intent.Account != account.Account || intent.Character != selected.Id)
                return false;
            ValidateIntent(intent);
            if (receipt.Key != ReceiptKey(intent.OperationId) || added[0].Key != receipt.Key
                || receipt.Input != Input(intent) || receipt.Revision != 0
                || receipt.Grants.IsDefault || !receipt.Grants.IsEmpty)
                return false;
            var audit = JsonSerializer.Deserialize<LocalGmMaintenanceAuditResult>(receipt.Result);
            if (audit is null || audit.Kind != kind || receipt.Result != JsonSerializer.Serialize(audit))
                return false;
            return verify(intent, audit);
        }
        catch (Exception error) when (error is JsonException or OverflowException or ArgumentException or InvalidDataException)
        {
            return false;
        }
    }
}

internal static class LocalGmMaintenanceExecution
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store, LocalGmPolicy policy,
        LocalGmMaintenanceCommand command, CommandContext context, CancellationToken token)
    {
        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var assets = context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGmStatus status, string? reason = null) => new("LocalGm",
            new LocalGmOutcome(status, account, assets, Reason: reason));
        if (!LocalEntryRules.Owns(account, context.SessionId)) return Result(LocalGmStatus.LeaseLost);
        if (command.Kind == LocalGmMaintenanceKind.EditItem) return Result(LocalGmStatus.Rejected, "物品编辑仅允许离线操作");
        if (!policy.CanOperate(account.Account)) return Result(LocalGmStatus.Forbidden, "Account is not authorized for GM maintenance");
        if (command.Account != account.Account || account.Selected is not { Gameplay.Initialized: true } character
            || character.Id != command.Character)
            return Result(LocalGmStatus.Rejected, "Operator target is not the currently selected character");
        try
        {
            LocalGmMaintenanceRules.ValidateIntent(command);
            assets = await store.ReadAssetsAsync(account, token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets, account);
            if (LocalGmMaintenanceRules.Receipt(assets, command) is not null)
                return new("LocalGm", new LocalGmOutcome(LocalGmStatus.Replay, account, assets));
            var plan = LocalGmMaintenanceRules.Plan(account, assets, command, DateTimeOffset.UtcNow);
            var write = await store.PrepareGameplayChangeAsync(account, assets, plan.Character, plan.Assets, token);
            try
            {
                LocalPreparedGameplayProof.Validate(write, account, assets, plan.Character, plan.Assets);
                var success = new CommandEffect("LocalGm",
                    new LocalGmOutcome(LocalGmStatus.Granted, write.ProposedAccount, write.ProposedAssets, Apply: true));
                return new("LocalGm", Prepared: new LocalDungeonPreparedEffect(write, success,
                    Result(LocalGmStatus.PersistenceFailure, "Commit rolled back")));
            }
            catch { write.Dispose(); throw; }
        }
        catch (LocalEntryLeaseException) { return Result(LocalGmStatus.LeaseLost); }
        catch (LocalEntryPersistenceException ex) { return Result(LocalGmStatus.PersistenceFailure, ex.Phase); }
        catch (InvalidDataException ex) { return Result(LocalGmStatus.Rejected, ex.Message); }
        catch (JsonException) { return Result(LocalGmStatus.Rejected, "GM maintenance receipt JSON is invalid"); }
        catch (OverflowException) { return Result(LocalGmStatus.Rejected, "GM maintenance value overflows native limits"); }
    }
}
