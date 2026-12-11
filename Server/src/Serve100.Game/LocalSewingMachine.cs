using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public static class LocalSewingMachineConstants
{
    public const uint SewingMachineTemplateId = 490712829u;
    public const uint ThreadTemplateId = 490712830u;
    public const uint DefaultThreadCount = 2u;
}

public sealed record LocalSewingMachineGroupEntry(uint ItemId, uint Weight, uint Count, bool Notice);

public sealed record LocalSewingMachineGroup(
    string Name,
    uint Rate,
    bool IsAvatar,
    ImmutableArray<LocalSewingMachineGroupEntry> Entries,
    ulong TotalWeight);

public sealed record LocalSewingMachineDefinition(
    LocalItemTemplate Source,
    LocalItemTemplate Key,
    uint KeyCount,
    ImmutableArray<LocalSewingMachineGroup> Groups,
    ulong TotalRate);

public interface ILocalSewingMachineCatalog
{
    LocalSewingMachineDefinition? FindSewingMachine(uint templateId);
    LocalItemTemplate? ResolveStackableReward(uint itemId);
    LocalAvatarBoxProduct? ResolveAvatarReward(uint itemId);
}

public sealed record LocalSewingMachineOpenCommand(
    ushort Sequence,
    ushort SourceSlot,
    uint SourceTemplateId,
    ushort KeySlot,
    uint KeyTemplateId) : SessionCommand;

public sealed record LocalSewingMachineReplay(
    Guid Owner,
    long Epoch,
    int Character,
    LocalSewingMachineOpenCommand Request,
    long Revision,
    long AccountRevision) : IModuleState;

public sealed record LocalSewingMachineOutcome(
    LocalRandomBoxStatus Result,
    LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,
    LocalItemAsset? StackableReward = null,
    LocalSpecialAsset? AvatarReward = null,
    string? Reason = null,
    LocalSewingMachineReplay? Replay = null) : IModuleOutcome
{
    public string Status => Result.ToString();

    public ImmutableArray<IModuleState> StateChanges =>
        Result == LocalRandomBoxStatus.Opened && Assets is not null && Replay is not null
            ? [Account, Assets, Replay]
            : [];
}

public sealed record LocalSewingMachinePlan(
    LocalCharacter Character,
    LocalAssetsSnapshot Assets,
    LocalItemAsset? StackableReward,
    LocalSpecialAsset? AvatarReward);

public static class LocalSewingMachineRules
{
    public static LocalSewingMachinePlan Plan(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalSewingMachineOpenCommand request,
        ILocalSewingMachineCatalog catalog,
        DateTimeOffset now,
        LocalChannelTownScene? townScene = null,
        Func<ulong, ulong>? random = null)
    {
        LocalAssetsRules.Validate(before, account);
        if (!before.Current(account))
            throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account, townScene);

        var definition = catalog.FindSewingMachine(request.SourceTemplateId)
            ?? throw new InvalidDataException("Sewing machine definition is unavailable");
        if (request.SourceSlot == request.KeySlot
            || request.SourceTemplateId != definition.Source.TemplateId
            || request.KeyTemplateId != definition.Key.TemplateId
            || definition.KeyCount == 0
            || definition.Groups.IsDefaultOrEmpty
            || definition.TotalRate == 0)
        {
            throw new InvalidDataException("Sewing machine source, key or pool configuration is invalid");
        }

        var source = RequireItem(before, account.Selected!, request.SourceSlot, definition.Source, 1, now);
        var key = RequireItem(before, account.Selected!, request.KeySlot, definition.Key, definition.KeyCount, now);

        var debits = ImmutableArray.Create(
            new LocalAssetDebit(source.InstanceId, 1, source),
            new LocalAssetDebit(key.InstanceId, definition.KeyCount, key));

        Func<ulong, ulong> roll = random ?? NextRandom;
        var group = PickGroup(definition, roll);

        for (int attempt = 0; attempt < 32; attempt++)
        {
            var entry = PickEntry(group, roll);
            if (!group.IsAvatar)
            {
                var rewardTemplate = catalog.ResolveStackableReward(entry.ItemId);
                if (rewardTemplate is null)
                    continue;
                uint count = entry.Count == 0 ? 1u : entry.Count;
                var grant = LocalGiftBoxRules.Grant(rewardTemplate, count, now);
                var nextAssets = LocalAssetMutations.PlanChange(account, before, debits, [grant], new());
                var grantedRow = FindGrantedStackable(before, nextAssets, rewardTemplate.TemplateId, count);
                return new(account.Selected!, nextAssets, grantedRow, null);
            }
            else
            {
                var avatarProduct = catalog.ResolveAvatarReward(entry.ItemId);
                if (avatarProduct is null || avatarProduct.Abilities.Count == 0)
                    continue;
                byte ability = PickAvatarAbility(avatarProduct, roll);
                var avatarGrant = LocalGiftSpecialRewards.Avatar(avatarProduct, ability, now);
                var beforeSpecialIds = account.Selected!.Gameplay.SpecialAssets.Items
                    .Select(x => x.InstanceId)
                    .ToHashSet();
                var nextGameplay = LocalSpecialAssetsRules.PlanGrant(account.Selected.Gameplay, [avatarGrant]);
                var nextCharacter = account.Selected with { Gameplay = nextGameplay };
                var nextAssets = LocalAssetMutations.PlanChange(account, before, debits, [], new(), nextCharacter: nextCharacter);
                var grantedAvatar = nextCharacter.Gameplay.SpecialAssets.Items
                    .FirstOrDefault(x => !beforeSpecialIds.Contains(x.InstanceId) && x.Template.TemplateId == avatarProduct.Template.TemplateId)
                    ?? throw new InvalidDataException("Granted sewing machine avatar could not be located");
                return new(nextCharacter, nextAssets, null, grantedAvatar);
            }
        }

        throw new InvalidDataException($"No resolvable sewing machine reward found in group {group.Name}");
    }

    private static LocalItemAsset RequireItem(
        LocalAssetsSnapshot before,
        LocalCharacter character,
        ushort slot,
        LocalItemTemplate template,
        uint requiredCount,
        DateTimeOffset now)
    {
        var row = LocalItemRules.All(before).SingleOrDefault(x => x.Location == 0 && x.Slot == slot)
            ?? throw new InvalidDataException("Sewing machine source or thread slot is empty");
        if (row.Template.TemplateId != template.TemplateId
            || row.Template.Kind != LocalItemKind.Stackable
            || row.Count < requiredCount
            || !LocalItemRules.OrdinaryUsable(row)
            || row.Attributes.Locked
            || (row.Attributes.ExpiresAt is { } end && end <= now.ToUnixTimeSeconds())
            || !LocalItemQuickSlots.OpenInventory(row, before)
            || character.Level < template.MinimumLevel)
        {
            throw new InvalidDataException("Sewing machine source or thread quantity, state or qualification is invalid");
        }
        return row;
    }

    private static LocalSewingMachineGroup PickGroup(LocalSewingMachineDefinition definition, Func<ulong, ulong> roll)
    {
        ulong pick = roll(definition.TotalRate);
        ulong cursor = 0;
        foreach (var group in definition.Groups)
        {
            cursor += group.Rate;
            if (pick < cursor)
                return group;
        }
        return definition.Groups[^1];
    }

    private static LocalSewingMachineGroupEntry PickEntry(LocalSewingMachineGroup group, Func<ulong, ulong> roll)
    {
        ulong pick = roll(group.TotalWeight);
        ulong cursor = 0;
        foreach (var entry in group.Entries)
        {
            cursor += entry.Weight;
            if (pick < cursor)
                return entry;
        }
        return group.Entries[^1];
    }

    private static byte PickAvatarAbility(LocalAvatarBoxProduct product, Func<ulong, ulong> roll)
    {
        var candidates = product.Abilities
            .Where(kv => (kv.Value & product.Template.UsableJobs) != 0)
            .Select(kv => kv.Key)
            .Order()
            .ToArray();
        if (candidates.Length == 0)
            candidates = product.Abilities.Keys.Order().ToArray();
        return candidates[(int)roll((ulong)candidates.Length)];
    }

    private static LocalItemAsset FindGrantedStackable(
        LocalAssetsSnapshot before,
        LocalAssetsSnapshot after,
        uint templateId,
        uint grantedCount)
    {
        var beforeById = LocalItemRules.All(before).ToDictionary(x => x.InstanceId, x => x.Count);
        var added = LocalItemRules.All(after)
            .Where(x => x.Location == 0 && x.Template.TemplateId == templateId
                && (!beforeById.TryGetValue(x.InstanceId, out uint prev) || x.Count > prev))
            .OrderBy(x => x.Slot)
            .FirstOrDefault();
        if (added is not null)
            return added with { Count = grantedCount };
        var fallback = LocalItemRules.All(after)
            .First(x => x.Location == 0 && x.Template.TemplateId == templateId);
        return fallback with { Count = grantedCount };
    }

    private static ulong NextRandom(ulong exclusiveMax)
    {
        if (exclusiveMax <= 1)
            return 0;
        return (ulong)RandomNumberGenerator.GetInt32(0, checked((int)Math.Min(exclusiveMax, int.MaxValue)));
    }
}

public sealed class LocalSewingMachineExecutor(
    ILocalAssetsStore store,
    ILocalSewingMachineCatalog catalog,
    ICommandExecutor inner,
    Func<DateTimeOffset>? clock = null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not LocalSewingMachineOpenCommand request)
            return await inner.ExecuteAsync(command, context, token);

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var assets = context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalRandomBoxStatus status, string? reason = null)
            => new("LocalSewingMachine", new LocalSewingMachineOutcome(status, account, assets, Reason: reason));

        if (!LocalEntryRules.Owns(account, context.SessionId))
            return Reject(LocalRandomBoxStatus.LeaseLost);

        var townScene = LocalChannelTownScene.CaptureTown(context, account);
        if ((LocalChannelTownScene.RequiresScene(context) && townScene is null)
            || (context.Snapshot.Get<LocalTownRecovery>() is { } recovery && recovery.Current(account))
            || (context.Snapshot.Get<LocalFateState>() is { } fate && fate.Current(account))
            || (context.Snapshot.Get<LocalDungeonState>() is { } run && run.Current(account)
                && run.Phase is not (LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting)))
        {
            return Reject(LocalRandomBoxStatus.Rejected, "Sewing machine requires the ordinary town owner");
        }

        try
        {
            assets = await store.ReadAssetsAsync(account, token);
            token.ThrowIfCancellationRequested();
            if (context.Snapshot.Get<LocalSewingMachineReplay>() is { } old
                && old.Owner == account.OwnerGuid
                && old.Epoch == account.Epoch
                && old.Character == account.Selected!.Id
                && old.Request == request
                && old.Revision == assets.Revision
                && old.AccountRevision == assets.AccountRevision)
            {
                return Reject(LocalRandomBoxStatus.Replay);
            }

            var now = (clock ?? (() => DateTimeOffset.UtcNow))();
            var plan = LocalSewingMachineRules.Plan(account, assets, request, catalog, now, townScene);
            var write = townScene is null
                ? await store.PrepareGameplayChangeAsync(account, assets, plan.Character, plan.Assets, token)
                : await store.PrepareTownSceneGameplayChangeAsync(account, assets, plan.Character, plan.Assets, townScene, token);
            try
            {
                LocalPreparedGameplayProof.Validate(write, account, assets, plan.Character, plan.Assets);
                var next = write.ProposedAccount;
                var rows = write.ProposedAssets;
                LocalItemAsset? persistedStackable = plan.StackableReward is { } stk
                    ? LocalItemRules.All(rows)
                        .Where(x => x.Location == 0 && x.Template.TemplateId == stk.Template.TemplateId)
                        .Select(x => (Row: x, Prior: LocalItemRules.All(assets).SingleOrDefault(y => y.InstanceId == x.InstanceId)?.Count ?? 0))
                        .Where(x => x.Row.Count > x.Prior)
                        .Select(x => x.Row with { Count = x.Row.Count - x.Prior })
                        .FirstOrDefault() ?? stk
                    : null;
                LocalSpecialAsset? persistedAvatar = plan.AvatarReward is { } av
                    ? next.Selected!.Gameplay.SpecialAssets.Items
                        .FirstOrDefault(x => x.Location == av.Location && x.Slot == av.Slot && x.Template.TemplateId == av.Template.TemplateId) ?? av
                    : null;
                var replay = new LocalSewingMachineReplay(
                    next.OwnerGuid,
                    next.Epoch,
                    next.Selected!.Id,
                    request,
                    rows.Revision,
                    rows.AccountRevision);
                var success = new CommandEffect(
                    "LocalSewingMachine",
                    new LocalSewingMachineOutcome(
                        LocalRandomBoxStatus.Opened,
                        next,
                        rows,
                        persistedStackable,
                        persistedAvatar,
                        Replay: replay));
                return new("LocalSewingMachine",
                    Prepared: new LocalDungeonPreparedEffect(write, success, Reject(LocalRandomBoxStatus.PersistenceFailure, "Commit rolled back")));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch (LocalEntryLeaseException)
        {
            return Reject(LocalRandomBoxStatus.LeaseLost);
        }
        catch (LocalEntryPersistenceException ex)
        {
            return Reject(LocalRandomBoxStatus.PersistenceFailure, ex.Message);
        }
        catch (InvalidDataException ex)
        {
            return Reject(LocalRandomBoxStatus.Rejected, ex.Message);
        }
    }
}
