using System.Collections.Immutable;

namespace Serve100.Game;

// Use effects keep their own scene, resource rules and outcome projection.
internal static class LocalConsumableUse
{
    internal static async Task<LocalAssetsSnapshot> ReadAsync(ILocalAssetsStore store,
        LocalAccountSnapshot account, LocalAssetsSnapshot? published, CancellationToken token)
    {
        var assets = await store.ReadAssetsAsync(account, published?.BelongsTo(account) == true ? published : null, token);
        token.ThrowIfCancellationRequested();
        LocalAssetsRules.Validate(assets, account);
        return assets;
    }

    internal static bool MatchesReplay(LocalAssetsSnapshot assets, string scene, string previousScene,
        long characterRevision, long accountRevision) =>
        previousScene == scene && characterRevision == assets.Revision && accountRevision == assets.AccountRevision;

    internal static LocalItemAsset Source(LocalAssetsSnapshot assets, byte location, ushort slot, string emptyMessage)
    {
        // Look up ordinary rows directly. Weapons need conversion only when
        // the request actually refers to a weapon occupying this slot.
        var item = assets.Items.SingleOrDefault(row => row.Location == location && row.Slot == slot);
        var weapon = assets.Weapons.SingleOrDefault(row => row.Location == location && row.Slot == slot);
        if (item is not null && weapon is not null)
            throw new InvalidDataException("Consumable source slot has multiple occupants");
        return item ?? (weapon is not null ? LocalItemRules.FromWeapon(weapon) : throw new InvalidDataException(emptyMessage));
    }

    internal static bool UsableOrdinaryStack(LocalItemAsset item) =>
        item.InstanceId != Guid.Empty && item.Count != 0 && item.Template.Kind == LocalItemKind.Stackable
        && !item.Attributes.Locked && LocalItemRules.OrdinaryNew(item);

    internal static LocalAssetsSnapshot Plan(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalItemAsset source, LocalCharacter character, bool preserveStack = false,
        ImmutableArray<LocalAssetGrant> grants = default, LocalWalletChange? wallet = null,
        LocalRewardReceipt? receipt = null, DateTimeOffset? debitTime = null) =>
        LocalAssetsRules.PlanChange(account, before, preserveStack ? [] : [new(source.InstanceId, 1, source)],
            grants.IsDefault ? [] : grants, wallet ?? new(), receipt, character, debitTime: debitTime);

    internal static async ValueTask<CommandEffect> PrepareAsync(ILocalAssetsStore store, LocalAccountSnapshot account,
        LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot plan, LocalChannelTownScene? townScene,
        Func<LocalAccountSnapshot, LocalAssetsSnapshot, IModuleOutcome> used, CommandEffect rolledBack, CancellationToken token)
    {
        var write = townScene is null
            ? await store.PrepareGameplayChangeAsync(account, before, character, plan, token)
            : await store.PrepareTownSceneGameplayChangeAsync(account, before, character, plan, townScene, token);
        try
        {
            LocalPreparedGameplayProof.Validate(write, account, before, character, plan);
            var success = new CommandEffect(rolledBack.Name, used(write.ProposedAccount, write.ProposedAssets));
            return new(rolledBack.Name, Prepared: new LocalDungeonPreparedEffect(write, success, rolledBack));
        }
        catch
        {
            write.Dispose();
            throw;
        }
    }
}
