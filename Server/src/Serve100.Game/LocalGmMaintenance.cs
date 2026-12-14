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
    EditItem = 5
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
}

public static class LocalGmMaintenanceRules
{
    public const string Source = "LocalOperator";
    public const string Version = "AuthorizedGmMaintenance/v1";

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
        switch (command.Kind)
        {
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
