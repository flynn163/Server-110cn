using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>GM delivery through the character mailbox. The attachment is never placed in a bag slot.</summary>
public sealed record LocalGmMailGrantCommand(string Account, ushort Character, uint TemplateId, uint Count,
    Guid OperationId, string Reason) : SessionCommand
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalGmWeiyangMailSpec? Weiyang { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? Sender { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? Body { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint Gold { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte QualityPercent { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte Reinforcement { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte Forge { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte AmplificationType { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort AmplificationValue { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalGmCustomEpicMailSpec? CustomEpic { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint Enchantment { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte EnchantUpgrade { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalGmAmalgamationMailSpec? Amalgamation { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<uint> Emblems { get; init; }

    [JsonIgnore]
    public bool IsGoldOnly => TemplateId == 0 && Count == 0 && Gold > 0 && Weiyang is null && CustomEpic is null
        && Enchantment == 0 && EnchantUpgrade == 0 && Amalgamation is null && (Emblems.IsDefaultOrEmpty);
    [JsonIgnore]
    public bool HasEquipmentCraft => Reinforcement != 0 || Forge != 0 || AmplificationType != 0 || AmplificationValue != 0;
    [JsonIgnore]
    public bool HasGraduationFinish => Enchantment != 0 || EnchantUpgrade != 0 || Amalgamation is not null || !Emblems.IsDefaultOrEmpty;
    [JsonIgnore]
    public bool HasExtendedOptions => Sender is not null || Title is not null || Body is not null || Gold != 0
        || QualityPercent != 0 || HasEquipmentCraft || CustomEpic is not null || HasGraduationFinish;
}
public sealed record LocalGmWeiyangMailSpec(LocalWeiyangOddState State);
/// <summary>GM 成品装备的贴膜/融合态：SourceTemplateId 为贴膜源道具，Group 7（巴卡尔武器）需两条自定义词条槽。</summary>
public sealed record LocalGmAmalgamationMailSpec(uint SourceTemplateId, byte Group, byte Option0 = 0, byte Option1 = 0, byte Option2 = 0);
/// <summary>GM custom epic mail: four pool option IDs plus the growth level and its precomputed OptionExp.</summary>
public sealed record LocalGmCustomEpicMailSpec(ushort Option0, ushort Option1, ushort Option2, ushort Option3, int GrowthLevel, ulong OptionExp);
public sealed record LocalGmMailAuditResult(long MailId, uint TemplateId, uint Count, string ResourceHash)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint Gold { get; init; }
}

public interface ILocalGmRosterMailStore
{
    Task<(LocalAccountSnapshot Target, LocalAssetsSnapshot Assets)> ReadGmMailTargetAsync(
        LocalAccountSnapshot owner, ushort target, CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareGmRosterMailAsync(LocalAccountSnapshot owner,
        LocalAccountSnapshot target, LocalAssetsSnapshot before, LocalGmOfflineGrantPlan plan,
        LocalGmMailGrantCommand command, LocalItemTemplate? template, DateTimeOffset now, CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareGmRosterSpecialMailAsync(LocalAccountSnapshot owner,
        LocalAccountSnapshot target, LocalAssetsSnapshot before, LocalGmOfflineGrantPlan plan,
        LocalGmMailGrantCommand command, LocalGiftSpecialProduct special, DateTimeOffset now, CancellationToken token)
        => throw new NotSupportedException("Roster rune and talisman direct grants are unavailable");
}

internal static class LocalGmMailExecution
{
    public static async ValueTask<CommandEffect> ExecuteAsync(
        ILocalAssetsStore store, LocalGmPolicy policy, Func<uint, LocalItemTemplate?> items,
        LocalGmMailGrantCommand command, CommandContext context, CancellationToken token,LocalGmWeiyangMailRules? weiyang=null,
        Func<uint, LocalGiftSpecialProduct?>? specialItems=null)
    {
        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var assets = context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGmStatus status, string? reason = null) => new("LocalGm",
            new LocalGmOutcome(status, account, assets, LocalGmOperation.Item, command.TemplateId, command.Count, reason));
        if (!LocalEntryRules.Owns(account, context.SessionId)) return Result(LocalGmStatus.LeaseLost);
        if (!policy.CanOperate(account.Account)) return Result(LocalGmStatus.Forbidden, "Account is not authorized for GM mail grants");
        bool selected = account.Selected?.Id == command.Character;
        var rosterStore = policy.OperatorAllAccounts && !selected ? store as ILocalGmRosterMailStore : null;
        if (command.Account != account.Account || (selected
            ? account.Selected is not { Gameplay.Initialized: true }
            : rosterStore is null || !account.Characters.Any(row => row.Id == command.Character && row.Gameplay.Initialized)))
            return Result(LocalGmStatus.Rejected, "Operator target is not available on the current account owner");
        if ((!command.IsGoldOnly && (command.TemplateId == 0 || command.Count == 0 || command.Count > 1_000_000))
            || command.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(command.Reason)
            || command.Reason.Length > 256 || command.Reason.Any(char.IsControl))
            return Result(LocalGmStatus.Rejected, "Invalid bounded GM mail intent");
        try
        {
            var target = account;
            if (rosterStore is null) assets = await store.ReadAssetsAsync(account, token);
            else (target, assets) = await rosterStore.ReadGmMailTargetAsync(account, command.Character, token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets, target);
            var template = command.IsGoldOnly ? null
                : command.Weiyang is null ? items(command.TemplateId)
                : (weiyang ?? throw new InvalidDataException("Custom odd mail resources are not ready")).Template(command.TemplateId);
            if(!command.IsGoldOnly && template is null && command.Weiyang is null
                && specialItems?.Invoke(command.TemplateId) is { } special
                && special.Template.Kind is LocalSpecialItemKind.RuneStone or LocalSpecialItemKind.RuneTotem
                    or LocalSpecialItemKind.Avatar or LocalSpecialItemKind.Pet or LocalSpecialItemKind.PetArtifact)
            {
                LocalGmOfflineGrantRules.ValidateSpecialMailIntent(command, special);
                if (LocalGmOfflineGrantRules.SpecialMailReceipt(assets, command, special) is not null)
                    return new("LocalGm", new LocalGmOutcome(LocalGmStatus.Replay, account, assets,
                        LocalGmOperation.Item, command.TemplateId, command.Count) { RefreshSpecialAssets = rosterStore is null });
                var specialNow = DateTimeOffset.UtcNow;
                var specialPlan = LocalGmOfflineGrantRules.SpecialMailForOwner(target, assets, command, special, specialNow, context.SessionId);
                var specialWrite = rosterStore is null
                    ? await store.PrepareGameplayChangeAsync(target, assets, specialPlan.Character, specialPlan.Assets, token)
                    : await rosterStore.PrepareGmRosterSpecialMailAsync(account, target, assets, specialPlan, command, special, specialNow, token);
                try
                {
                    LocalCommerceExecutor.ValidatePrepared(target, assets, specialPlan.Character, specialPlan.Assets,
                        specialWrite.ProposedAccount, specialWrite.ProposedAssets);
                    var oldIds = target.Selected!.Gameplay.SpecialAssets.Items.Select(row => row.InstanceId).ToHashSet();
                    var actual = specialWrite.ProposedAccount.Selected!.Gameplay.SpecialAssets.Items
                        .Where(row => !oldIds.Contains(row.InstanceId)).ToImmutableArray();
                    if (actual.Length != command.Count || actual.Any(row => row.InstanceId == Guid.Empty
                        || row.Template != special.Template || LocalSpecialAssetsRules.DetailIdentity(row) == Guid.Empty))
                        throw new InvalidDataException("GM special direct transaction omitted materialized identities");
                    var proposedSpecial = rosterStore is null ? specialWrite.ProposedAccount : account with
                    {
                        Characters = account.Characters.Select(row => row.Id == command.Character
                            ? specialWrite.ProposedAccount.Selected! : row).ToImmutableArray()
                    };
                    var specialSuccess = new CommandEffect("LocalGm", new LocalGmOutcome(LocalGmStatus.Granted,
                        proposedSpecial, specialWrite.ProposedAssets, LocalGmOperation.Item, command.TemplateId, command.Count, Apply: true)
                        { PublishRosterOnly = rosterStore is not null, SpecialGrants = actual, RefreshSpecialAssets = rosterStore is null });
                    return new("LocalGm", Prepared: new LocalDungeonPreparedEffect(specialWrite, specialSuccess,
                        Result(LocalGmStatus.PersistenceFailure, "Commit rolled back")));
                }
                catch { specialWrite.Dispose(); throw; }
            }
            if (!command.IsGoldOnly && template is null)
                throw new InvalidDataException("PVF item or equipment ID is unknown or unsupported");
            LocalGmOfflineGrantRules.ValidateMailIntent(command,template,weiyang);
            if (LocalGmOfflineGrantRules.MailReceipt(assets,command,template,weiyang) is not null)
            {
                return new("LocalGm", new LocalGmOutcome(LocalGmStatus.Replay, account, assets,
                    LocalGmOperation.Item, command.TemplateId, command.Count));
            }
            var now = DateTimeOffset.UtcNow;
            var plan = LocalGmOfflineGrantRules.MailForOwner(target, assets, command, template, now, context.SessionId, weiyang);
            var write = rosterStore is null
                ? await store.PrepareGameplayChangeAsync(target, assets, plan.Character, plan.Assets, token)
                : await rosterStore.PrepareGmRosterMailAsync(account, target, assets, plan, command, template, now, token);
            try
            {
                // Mail attachments receive their durable instance IDs inside the prepared transaction.
                // Use the existing mailbox proof, which verifies those IDs and all unrelated facts.
                LocalCommerceExecutor.ValidatePrepared(target, assets, plan.Character, plan.Assets, write.ProposedAccount, write.ProposedAssets);
                var proposed = rosterStore is null ? write.ProposedAccount : account with
                {
                    Characters = account.Characters.Select(row => row.Id == command.Character
                        ? write.ProposedAccount.Selected! : row).ToImmutableArray()
                };
                var success = new CommandEffect("LocalGm", new LocalGmOutcome(LocalGmStatus.Granted,
                    proposed, write.ProposedAssets, LocalGmOperation.Item, command.TemplateId, command.Count, Apply: true)
                    { PublishRosterOnly = rosterStore is not null });
                return new("LocalGm", Prepared: new LocalDungeonPreparedEffect(write, success,
                    Result(LocalGmStatus.PersistenceFailure, "Commit rolled back")));
            }
            catch { write.Dispose(); throw; }
        }
        catch (LocalEntryLeaseException) { return Result(LocalGmStatus.LeaseLost); }
        catch (LocalEntryPersistenceException ex) { return Result(LocalGmStatus.PersistenceFailure, ex.Phase); }
        catch (InvalidDataException ex) { return Result(LocalGmStatus.Rejected, ex.Message); }
        catch (JsonException) { return Result(LocalGmStatus.Rejected, "GM mail receipt JSON is invalid"); }
        catch (OverflowException) { return Result(LocalGmStatus.Rejected, "GM mail quantity exceeds native limits"); }
    }
}
