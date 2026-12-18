using System.Collections.Immutable;
using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110SkinStorageStore
{
    private IClient110SkinStorageCatalog? _client110SkinStorageCatalog;
    private ILocalTownRoutes? _client110SkinStorageTowns;

    internal void InitializeClient110SkinStorage(
        IClient110SkinStorageCatalog catalog,
        ILocalTownRoutes? towns = null)
    {
        _client110SkinStorageCatalog = catalog;
        _client110SkinStorageTowns = towns;
    }

    private static string SkinStorageAccountKey(string account) => "client110-skin-storage:v1:account:" + account;
    private static string SkinStorageCharacterKey(ushort characterId) => "client110-skin-storage:v1:char:" + characterId;

    private async Task<Client110SkinStorageSnapshot> ReadSkinStorageCoreAsync(
        MySqlConnection db,
        MySqlTransaction tx,
        LocalAccountSnapshot current,
        long nowUnix,
        CancellationToken token)
    {
        var selected = current.Selected ?? throw new LocalEntryLeaseException();
        var rawAccount = await ReadReturnValueAsync<Client110AccountSkinStorageState>(
            db, tx, SkinStorageAccountKey(current.Account), token)
            ?? Client110AccountSkinStorageState.Empty;
        var rawChar = await ReadReturnValueAsync<Client110CharacterSkinStorageState>(
            db, tx, SkinStorageCharacterKey(selected.Id), token)
            ?? Client110CharacterSkinStorageState.Empty;

        var accountState = Client110SkinStorageRules.NormalizeAccount(rawAccount, nowUnix);
        var charState = Client110SkinStorageRules.MergeLegacyDamageFonts(rawChar, selected.Gameplay.DamageFonts, nowUnix);
        var merged = new Client110SkinStorageSnapshot(selected.Id, accountState, charState);
        var sanitized = Client110SkinStorageRules.SanitizeSelections(merged, selected.Job, nowUnix, _client110SkinStorageCatalog);
        return merged with { Character = sanitized };
    }

    public async Task<IReadOnlyDictionary<ushort, uint>> ReadRosterWeaponSkinsAsync(
        string account,
        IReadOnlyList<ushort> characterIds,
        CancellationToken token)
    {
        if (characterIds.Count == 0 || !LocalAccountIdentity.IsValid(account))
            return ImmutableDictionary<ushort, uint>.Empty;
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            // Skin keys only contain a character ID. Resolve ownership and job in the same read view.
            var requested = characterIds.ToHashSet();
            var jobs = new Dictionary<ushort, byte>();
            using (var query = new MySqlCommand("SELECT id, job FROM local_entry_characters WHERE account=@account", db, tx))
            {
                query.Parameters.AddWithValue("@account", account);
                await using var reader = await query.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token))
                {
                    ushort id = reader.GetUInt16(0);
                    if (id != 0 && requested.Contains(id))
                        jobs.Add(id, reader.GetByte(1));
                }
            }
            long nowUnix = _clock.GetUtcNow().ToUnixTimeSeconds();
            Client110AccountSkinStorageState? shared = null;
            var map = new Dictionary<ushort, uint>(jobs.Count);
            foreach (var (charId, job) in jobs)
            {
                var rawChar = await ReadReturnValueAsync<Client110CharacterSkinStorageState>(
                    db, tx, SkinStorageCharacterKey(charId), token);
                if (rawChar is not { WeaponSkin: > 0 })
                    continue;
                shared ??= await ReadReturnValueAsync<Client110AccountSkinStorageState>(
                    db, tx, SkinStorageAccountKey(account), token) ?? Client110AccountSkinStorageState.Empty;
                uint weapon = Client110SkinStorageRules.SelectedWeaponSkin(
                    new(charId, shared, rawChar), job, nowUnix, _client110SkinStorageCatalog);
                if (weapon != 0)
                    map.Add(charId, weapon);
            }
            await tx.CommitAsync(token);
            return map;
        }
        catch (MySqlException)
        {
            return ImmutableDictionary<ushort, uint>.Empty;
        }
    }

    public async Task<Client110SkinStorageSnapshot> ReadSkinStorageAsync(
        LocalAccountSnapshot expected, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var current = await ReadLocalSnapshot(db, tx, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();
            long nowUnix = _clock.GetUtcNow().ToUnixTimeSeconds();
            var snapshot = await ReadSkinStorageCoreAsync(db, tx, current, nowUnix, token);
            await tx.CommitAsync(token);
            return snapshot;
        }
        catch (MySqlException error) { throw new LocalEntryPersistenceException("Client110SkinStorageRead", error); }
    }

    public async ValueTask<IPreparedCommandEffect> PrepareVoucherUseAsync(
        LocalAccountSnapshot expected,
        Client110SkinVoucherUseCommand command,
        LocalChannelTownScene? townScene,
        CancellationToken token)
    {
        var catalog = _client110SkinStorageCatalog
            ?? throw new Client110SkinStorageRefusal(3, "110CN skin storage catalog unavailable");

        MySqlWriteTransaction? write = null;
        IPreparedLocalAssetsWrite? assetsWrite = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            ushort charId = expected.Selected?.Id ?? throw new LocalEntryLeaseException();
            await LockAssetCharactersAsync(write, charId, null, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch
                || current.Selected?.Id != charId)
                throw new LocalEntryLeaseException();

            var character = current.Selected!;
            bool inTown = LocalChannelTownScene.ReadyTown(current, townScene)
                || current.Phase == LocalEntryPhase.TownReady;
            if (!inTown || !character.Gameplay.Initialized || character.Gameplay.Progression.Hp == 0)
                throw new Client110SkinStorageRefusal(3, "Skin voucher requires a living town character");

            if (command.List != 0 || command.Reserved != 0)
                throw new Client110SkinStorageRefusal(3, "Skin voucher must be used from the ordinary bag");

            var before = await ReadAssets(write.Connection, write.Transaction, current, token);
            var source = LocalItemRules.All(before).SingleOrDefault(r => r.Location == 0 && r.Slot == command.Slot && r.Count > 0)
                ?? throw new Client110SkinStorageRefusal(3, "Skin voucher source slot is empty");

            if (source.Attributes.Locked)
                throw new Client110SkinStorageRefusal(3, "Skin voucher is locked");

            var definition = catalog.GetVoucher(source.Template.TemplateId)
                ?? throw new Client110SkinStorageRefusal(3, $"Item {source.Template.TemplateId} is not a supported 110CN skin voucher");

            bool isEmotionAction = command.Action == 264;
            if (isEmotionAction != definition.IsEmotionExpression)
                throw new Client110SkinStorageRefusal(3, $"Action {command.Action} does not match voucher {source.Template.TemplateId}");

            long nowUnix = _clock.GetUtcNow().ToUnixTimeSeconds();
            if (LocalFixedExpirationPolicy.EffectiveExpiry(source) is { } itemExpiry && itemExpiry <= nowUnix)
                throw new Client110SkinStorageRefusal(17, "Skin voucher has expired");
            if (LocalFixedExpirationPolicy.EffectiveResourceExpiration(definition.Template) is { } resExpiry && resExpiry <= nowUnix)
                throw new Client110SkinStorageRefusal(17, "Skin voucher has expired");

            if (character.Level < definition.Template.MinimumLevel)
                throw new Client110SkinStorageRefusal(19, "Character level is below voucher requirement");
            if (!LocalItemRules.PermitsJob(definition.Template.UsableJobs, character.Job))
                throw new Client110SkinStorageRefusal(19, "Character job cannot use this skin voucher");

            if (_client110SkinStorageTowns is { } towns && !definition.Places.IsDefaultOrEmpty)
            {
                var placeChar = townScene?.TownCharacter(current) ?? character;
                Client110SkinStorageRules.RequireVoucherPlace(definition,
                    townScene?.IsSeriaRoom ?? towns.IsRoom(placeChar.Town, placeChar.Area));
            }

            long skinExpiresAt = Client110SkinStorageRules.ComputeExpiresAt(definition.ExpirationKind, definition.ExpirationValue, nowUnix);
            if (skinExpiresAt > 0 && skinExpiresAt <= nowUnix)
                throw new Client110SkinStorageRefusal(17, "Skin entitlement date has already passed");

            var skinIds = definition.SkinType == Client110SkinStorageRules.TypeSkillCutIn
                ? definition.SkinIds.Select(catalog.ToCutInGroupId).Distinct().ToImmutableArray()
                : definition.SkinIds;

            var snap = await ReadSkinStorageCoreAsync(write.Connection, write.Transaction, current, nowUnix, token);

            var nextAccountState = snap.Account;
            var nextCharState = snap.Character;
            ImmutableArray<uint> granted;

            if (definition.IsAccount)
            {
                if (!Client110SkinStorageRules.TryMergeOwned(snap.Account.Owned, definition.SkinType, skinIds, skinExpiresAt, nowUnix, out var mergedOwned, out granted))
                    throw new Client110SkinStorageRefusal(20, "All skins in this voucher are already permanently owned on this account");
                nextAccountState = snap.Account with { Owned = mergedOwned };
            }
            else
            {
                if (!Client110SkinStorageRules.TryMergeOwned(snap.Character.Owned, definition.SkinType, skinIds, skinExpiresAt, nowUnix, out var mergedOwned, out granted))
                    throw new Client110SkinStorageRefusal(20, "All skins in this voucher are already permanently owned on this character");
                nextCharState = snap.Character with { Owned = mergedOwned };
            }

            nextCharState = nextCharState with
            {
                RecentAdded = Client110SkinStorageRules.AppendRecentAdded(nextCharState.RecentAdded, definition.SkinType, granted)
            };

            var proposed = LocalAssetMutations.PlanChange(
                current,
                before,
                [new LocalAssetDebit(source.InstanceId, 1, source)],
                [],
                new());
            assetsWrite = await PrepareGameplayChangeCore(
                current, before, character, proposed, null, token, sharedWrite: write);

            if (definition.IsAccount)
                await SaveReturnValueAsync(write, SkinStorageAccountKey(current.Account), nextAccountState, token);
            await SaveReturnValueAsync(write, SkinStorageCharacterKey(character.Id), nextCharState, token);

            var nextSnap = new Client110SkinStorageSnapshot(character.Id, nextAccountState, nextCharState);
            return new PreparedSkinStorageWrite(
                write,
                assetsWrite,
                new Client110SkinStorageOutcome(
                    0,
                    nextSnap,
                    Account: assetsWrite.ProposedAccount,
                    Assets: assetsWrite.ProposedAssets,
                    AffectedSkinType: definition.SkinType,
                    GrantedSkins: granted,
                    TouchedOrdinaryBag: true));
        }
        catch (Exception error)
        {
            if (assetsWrite is not null) assetsWrite.Dispose();
            else DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110SkinStorageVoucherUse", error);
            throw;
        }
    }

    public async ValueTask<IPreparedCommandEffect> PrepareSelectAsync(
        LocalAccountSnapshot expected,
        Client110SkinSelectCommand command,
        CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            ushort charId = expected.Selected?.Id ?? throw new LocalEntryLeaseException();
            await LockAssetCharactersAsync(write, charId, null, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch
                || current.Selected?.Id != charId)
                throw new LocalEntryLeaseException();

            var character = current.Selected!;
            long nowUnix = _clock.GetUtcNow().ToUnixTimeSeconds();
            var snap = await ReadSkinStorageCoreAsync(write.Connection, write.Transaction, current, nowUnix, token);

            var (nextChar, ackSkins, appearanceChanged) = Client110SkinStorageRules.ApplySelect(
                snap, command, character.Job, nowUnix, _client110SkinStorageCatalog);

            await SaveReturnValueAsync(write, SkinStorageCharacterKey(character.Id), nextChar, token);
            var nextSnap = snap with { Character = nextChar };
            return new PreparedSkinStorageWrite(
                write,
                assets: null,
                new Client110SkinStorageOutcome(
                    0,
                    nextSnap,
                    AffectedSkinType: checked((byte)command.Type),
                    AppliedSkins: ackSkins,
                    AppearanceChanged: appearanceChanged));
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110SkinStorageSelect", error);
            throw;
        }
    }

    public async ValueTask<IPreparedCommandEffect> PrepareMakeWeaponSkinAsync(
        LocalAccountSnapshot expected,
        Client110MakeWeaponSkinCommand command,
        CancellationToken token)
    {
        var catalog = _client110SkinStorageCatalog;
        if (command.SkinType != Client110SkinStorageRules.TypeWeaponSkin || command.ListType != 0)
            throw new Client110SkinStorageRefusal(3, "Unsupported make-skin target or bag");

        var recipe = catalog?.GetWeaponSkinRecipe(command.MakeMode) ?? command.MakeMode switch
        {
            1 => new Client110WeaponSkinRecipe(1, 490012391, 490704427, 1),
            2 => new Client110WeaponSkinRecipe(2, 10308800, 490704411, 1),
            _ => null
        };
        if (recipe is null)
            throw new Client110SkinStorageRefusal(3, $"Unsupported weapon skin make mode {command.MakeMode}");

        MySqlWriteTransaction? write = null;
        IPreparedLocalAssetsWrite? assetsWrite = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            ushort charId = expected.Selected?.Id ?? throw new LocalEntryLeaseException();
            await LockAssetCharactersAsync(write, charId, null, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch
                || current.Phase != LocalEntryPhase.TownReady || current.Selected?.Id != charId)
                throw new LocalEntryLeaseException();

            var character = current.Selected!;
            var before = await ReadAssets(write.Connection, write.Transaction, current, token);
            var weapon = LocalItemRules.All(before).SingleOrDefault(r => r.Location == 0 && r.Slot == command.ItemSlot && r.Count > 0)
                ?? throw new Client110SkinStorageRefusal(3, "Source weapon slot is empty");

            var now = _clock.GetUtcNow();
            long nowUnix = now.ToUnixTimeSeconds();
            if (weapon.Template.Kind != LocalItemKind.Weapon || weapon.Template.RentalWeapon || weapon.Attributes.Locked)
                throw new Client110SkinStorageRefusal(101, "Selected item cannot be converted to a weapon skin");
            if (LocalFixedExpirationPolicy.IsExpired(weapon, nowUnix))
                throw new Client110SkinStorageRefusal(101, "The source weapon has expired");
            if (command.MakeMode == 2 && !LocalItemRules.PermitsJob(weapon.Template.UsableJobs, character.Job))
                throw new Client110SkinStorageRefusal(101, "Character job cannot convert this weapon with a character-bound mold");
            if (catalog is not null && !catalog.IsWeaponSkinCandidate(weapon.Template.TemplateId))
                throw new Client110SkinStorageRefusal(101, "Selected weapon is not eligible for weapon skin");

            var snap = await ReadSkinStorageCoreAsync(write.Connection, write.Transaction, current, nowUnix, token);

            // makeMode=1 (秘传模具) grants account-wide weapon skin; makeMode=2 (神奇模具) grants character-bound weapon skin.
            bool isAccount = command.MakeMode == 1;
            var nextAccountState = snap.Account;
            var nextCharState = snap.Character;
            ImmutableArray<uint> granted;

            if (isAccount)
            {
                if (!Client110SkinStorageRules.TryMergeOwned(snap.Account.Owned, Client110SkinStorageRules.TypeWeaponSkin, [weapon.Template.TemplateId], 0, nowUnix, out var mergedOwned, out granted))
                    throw new Client110SkinStorageRefusal(20, "Weapon skin is already owned on this account");
                nextAccountState = snap.Account with { Owned = mergedOwned };
            }
            else
            {
                if (!Client110SkinStorageRules.TryMergeOwned(snap.Character.Owned, Client110SkinStorageRules.TypeWeaponSkin, [weapon.Template.TemplateId], 0, nowUnix, out var mergedOwned, out granted))
                    throw new Client110SkinStorageRefusal(20, "Weapon skin is already owned on this character");
                nextCharState = snap.Character with { Owned = mergedOwned };
            }

            // Collect mold material stacks from ordinary bag (location 0).
            var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>();
            debits.Add(new LocalAssetDebit(weapon.InstanceId, 1, weapon));

            uint remainingMat = recipe.MaterialCount;
            foreach (var mat in LocalItemRules.All(before)
                .Where(r => r.Location == 0 && r.Template.TemplateId == recipe.MaterialItemId && r.Count > 0
                    && !r.Attributes.Locked && !LocalFixedExpirationPolicy.IsExpired(r, nowUnix))
                .OrderBy(r => r.Slot))
            {
                if (remainingMat == 0) break;
                uint take = Math.Min(remainingMat, mat.Count);
                debits.Add(new LocalAssetDebit(mat.InstanceId, take, mat));
                remainingMat -= take;
            }
            if (remainingMat > 0)
                throw new Client110SkinStorageRefusal(104, $"Insufficient usable mold material {recipe.MaterialItemId}, missing {remainingMat}");

            nextCharState = nextCharState with
            {
                RecentAdded = Client110SkinStorageRules.AppendRecentAdded(nextCharState.RecentAdded, Client110SkinStorageRules.TypeWeaponSkin, granted)
            };

            var proposed = LocalAssetMutations.PlanChange(current, before, debits.ToImmutable(), [], new(), debitTime: now);
            assetsWrite = await PrepareGameplayChangeCore(current, before, character, proposed, null, token, sharedWrite: write);

            if (isAccount)
                await SaveReturnValueAsync(write, SkinStorageAccountKey(current.Account), nextAccountState, token);
            await SaveReturnValueAsync(write, SkinStorageCharacterKey(character.Id), nextCharState, token);

            var nextSnap = new Client110SkinStorageSnapshot(character.Id, nextAccountState, nextCharState);
            return new PreparedSkinStorageWrite(
                write,
                assetsWrite,
                new Client110SkinStorageOutcome(
                    0,
                    nextSnap,
                    Account: assetsWrite.ProposedAccount,
                    Assets: assetsWrite.ProposedAssets,
                    AffectedSkinType: Client110SkinStorageRules.TypeWeaponSkin,
                    GrantedSkins: granted,
                    TouchedOrdinaryBag: true));
        }
        catch (Exception error)
        {
            if (assetsWrite is not null) assetsWrite.Dispose();
            else DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110SkinStorageMakeWeapon", error);
            throw;
        }
    }

    public async ValueTask<IPreparedCommandEffect> PrepareEmoticonShortcutSaveAsync(
        LocalAccountSnapshot expected,
        Client110EmoticonShortcutSaveCommand command,
        CancellationToken token)
    {
        if (command.Entries.Length > Client110SkinStorageRules.MaxEmoticonShortcuts)
            throw new Client110SkinStorageRefusal(3, "Too many emoticon shortcut entries");

        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            ushort charId = expected.Selected?.Id ?? throw new LocalEntryLeaseException();
            await LockAssetCharactersAsync(write, charId, null, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch
                || current.Selected?.Id != charId)
                throw new LocalEntryLeaseException();

            long nowUnix = _clock.GetUtcNow().ToUnixTimeSeconds();
            var snap = await ReadSkinStorageCoreAsync(write.Connection, write.Transaction, current, nowUnix, token);

            foreach (var entry in command.Entries)
            {
                if (entry.SkinId != 0 && !Client110SkinStorageRules.OwnsSkin(snap, Client110SkinStorageRules.TypeEmoticon, entry.SkinId, nowUnix))
                    throw new Client110SkinStorageRefusal(21, $"Emoticon {entry.SkinId} is not owned");
            }

            var nextAccountState = snap.Account;
            var nextCharState = snap.Character;
            if (command.IsAccount)
            {
                nextAccountState = snap.Account with { EmoticonShortcuts = command.Entries };
                await SaveReturnValueAsync(write, SkinStorageAccountKey(current.Account), nextAccountState, token);
            }
            else
            {
                nextCharState = snap.Character with { EmoticonShortcuts = command.Entries };
                await SaveReturnValueAsync(write, SkinStorageCharacterKey(charId), nextCharState, token);
            }

            var nextSnap = new Client110SkinStorageSnapshot(charId, nextAccountState, nextCharState);
            return new PreparedSkinStorageWrite(write, assets: null, new Client110SkinStorageOutcome(0, nextSnap));
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110SkinStorageEmoticonShortcut", error);
            throw;
        }
    }

    public async ValueTask<IPreparedCommandEffect> PrepareChangeEmotionAsync(
        LocalAccountSnapshot expected,
        Client110ChangeEmotionCommand command,
        CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            ushort charId = expected.Selected?.Id ?? throw new LocalEntryLeaseException();
            await LockAssetCharactersAsync(write, charId, null, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch
                || current.Selected?.Id != charId)
                throw new LocalEntryLeaseException();

            long nowUnix = _clock.GetUtcNow().ToUnixTimeSeconds();
            var snap = await ReadSkinStorageCoreAsync(write.Connection, write.Transaction, current, nowUnix, token);

            if (command.EmotionId != 0)
            {
                if (_client110SkinStorageCatalog is { } cat)
                {
                    if (!cat.IsKnownEmotion(command.EmotionId, out bool requiresUnlock))
                        throw new Client110SkinStorageRefusal(3, $"Unknown emotion {command.EmotionId}");
                    if (requiresUnlock
                        && !Client110SkinStorageRules.OwnsSkin(snap, Client110SkinStorageRules.TypeEmotionExpression, command.EmotionId, nowUnix))
                        throw new Client110SkinStorageRefusal(1, $"Emotion {command.EmotionId} is not unlocked");
                }
            }

            var nextCharState = snap.Character with { EmotionId = command.EmotionId };
            await SaveReturnValueAsync(write, SkinStorageCharacterKey(charId), nextCharState, token);
            var nextSnap = snap with { Character = nextCharState };
            return new PreparedSkinStorageWrite(
                write,
                assets: null,
                new Client110SkinStorageOutcome(0, nextSnap, AppliedEmotionId: command.EmotionId));
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110SkinStorageEmotion", error);
            throw;
        }
    }

    private sealed class PreparedSkinStorageWrite(
        MySqlWriteTransaction write,
        IPreparedLocalAssetsWrite? assets,
        Client110SkinStorageOutcome outcome) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; } = new("Client110SkinStorage", outcome);

        public CommandEffect? Commit()
        {
            try
            {
                if (assets is not null) assets.Commit();
                else write.Commit();
                return null;
            }
            catch (MySqlException error) { throw new LocalEntryPersistenceException("Client110SkinStorageCommit", error); }
        }

        public void Dispose()
        {
            if (assets is not null) assets.Dispose();
            else write.Dispose();
        }
    }
}
