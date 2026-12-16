using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalEntryStore
{
    public async Task InitializeLocalEntryAsync(CancellationToken token)
    {
        await _lease.RequireOwnershipAsync(token);
        bool needsHighWaterSeed;
        await using (var db = await _factory.OpenAsync(token))
        await using (var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, token))
        {
            var state = await MySqlSchemaMigrations.ReadStateAsync(db, tx, "", token);
            if (state is null || !state.Modules.Split(',').Contains("local-entry", StringComparer.Ordinal))
                throw new InvalidOperationException("The MySQL schema has not enabled the local-entry module.");
            _ = await ReadLocalSnapshot(db, tx, token, LocalAccountSnapshot.LocalAccount, validateGlobalAssets: !_fastRuntimePath);
            needsHighWaterSeed = await CheckCharacterHighWaterNeedsSeedAsync(db, tx, token);
        }
        if (needsHighWaterSeed)
        {
            using var write = await _lease.BeginWriteAsync(token, operation: "InitializeLocalEntrySeed");
            _ = await ReadCharacterHighWaterAsync(write, token);
            write.Commit();
        }
    }

    public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token)
        => PrepareLoginAsync(owner, LocalAccountSnapshot.LocalAccount, token);

    public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, string accountName, CancellationToken token)
    {
        if (!LocalAccountIdentity.IsValid(accountName))
            throw new ArgumentException("Unsupported account identity.", nameof(accountName));
        if (owner == Guid.Empty)
            throw new ArgumentException("Local account ownership requires an actual session identity.", nameof(owner));
        return PreparePriorityLoginAsync(owner, accountName, token);
    }

    private ValueTask<IPreparedLocalEntryWrite> PrepareLoginWriteAsync(Guid owner, string accountName, CancellationToken token)
    {
        return PrepareLocalWriteAsync(async write =>
        {
            var before = await ReadLocalSnapshot(write.Connection, write.Transaction, token, accountName);
            long epoch = checked(before.Epoch + 1);
            using var command = LocalCommand(write, """
                UPDATE local_entry_accounts SET owner=@owner,epoch=@epoch,phase=@phase,selected_id=NULL
                WHERE account=@account AND epoch=@oldEpoch AND owner <=> @oldOwner
                """);
            command.Parameters.AddWithValue("@account", accountName);
            command.Parameters.AddWithValue("@owner", OwnerBytes(owner));
            command.Parameters.AddWithValue("@epoch", epoch);
            command.Parameters.AddWithValue("@phase", (int)LocalEntryPhase.Authenticated);
            command.Parameters.AddWithValue("@oldEpoch", before.Epoch);
            command.Parameters.AddWithValue("@oldOwner", PersistedOwner(before.OwnerGuid));
            await RequireLocalWriteAsync(command, token);
            var proposed = await ReadLocalSnapshot(write.Connection, write.Transaction, token, accountName);
            if (!SameSharedAccount(before, proposed))
                throw new InvalidDataException("Login cannot change shared account facts.");
            return proposed;
        }, token, accountName, createAccount: true);
    }

    public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected, string name,
        LocalCharacterTemplate template, uint created, CancellationToken token)
    {
        if (!LocalEntryRules.ValidName(name) || template.Job > 16)
            throw new ArgumentException("Invalid local character input.");
        if (template.Gameplay.CharacterRename is not null)
            throw new InvalidDataException("Character creation cannot grant rename entitlement.");
        return PrepareLocalWriteAsync(async write =>
        {
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account);
            Fence(current, expected);
            if (current.Phase != LocalEntryPhase.CharacterList)
                throw new LocalEntryLeaseException();
            int capacity = LocalCharacterSlots.Capacity(current.Premium);
            if (current.Characters.Length >= capacity)
                throw new LocalEntryCapacityException();
            if (await NameUnavailableAsync(write.Connection, write.Transaction, name, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), token))
                throw new LocalEntryNameTakenException();
            int slot = Enumerable.Range(0, capacity).First(index => current.Characters.All(c => c.StorageSlot != index));
            long before = await ReadCharacterHighWaterAsync(write, token);
            if (before == ushort.MaxValue)
                throw new LocalEntryCapacityException();
            long id = before + 1;
            using var sequence = LocalCommand(write, """
                UPDATE local_character_id_sequence SET high_water=@next WHERE account='local' AND high_water=@before
                """);
            sequence.Parameters.AddWithValue("@before", before);
            sequence.Parameters.AddWithValue("@next", id);
            await RequireLocalWriteAsync(sequence, token);

            var gameplay = LocalAccountStoryRules.Inherit(template.Gameplay,current.Adventure);
            var opening = gameplay.Tutorial;
            var point = opening?.ReturnPoint ?? new LocalTownPoint(38, 1, 450, 234, 5);
            using var create = LocalCommand(write, """
                INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,
                    stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json,bag_expansion,coin)
                SELECT @id,@account,@slot,@name,@nameKey,@job,1,@created,0,@stats,@hash,@town,@area,@x,@y,
                    @direction,@state,100,@gameplay,0,@coin
                WHERE EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner=@owner
                    AND epoch=@epoch AND phase=@phase)
                """);
            create.Parameters.AddWithValue("@id", id);
            create.Parameters.AddWithValue("@slot", slot);
            create.Parameters.AddWithValue("@name", name);
            create.Parameters.AddWithValue("@nameKey", StrictUtf8.GetBytes(LocalEntryRules.NameKey(name)));
            create.Parameters.AddWithValue("@job", template.Job);
            create.Parameters.AddWithValue("@created", (long)created);
            create.Parameters.AddWithValue("@stats", JsonSerializer.SerializeToUtf8Bytes(template.Stats));
            create.Parameters.AddWithValue("@hash", StrictUtf8.GetBytes(template.SourceHash));
            create.Parameters.AddWithValue("@town", point.Town);
            create.Parameters.AddWithValue("@area", point.Area);
            create.Parameters.AddWithValue("@x", point.X);
            create.Parameters.AddWithValue("@y", point.Y);
            create.Parameters.AddWithValue("@direction", point.Direction);
            create.Parameters.AddWithValue("@state", opening is null ? 3 : 0);
            create.Parameters.AddWithValue("@gameplay", JsonSerializer.SerializeToUtf8Bytes(gameplay));
            create.Parameters.AddWithValue("@coin", LocalEntryRules.InitialRevivalCoins);
            AddLocalExpected(create, expected);
            await RequireLocalWriteAsync(create, token);

            // Each character owns a separate receipt aggregate from its first commit.
            using var receipts = LocalCommand(write, """
                INSERT INTO local_character_receipts(character_id,receipts_json) VALUES(@id,0x7b7d)
                """);
            receipts.Parameters.AddWithValue("@id", id);
            await RequireLocalWriteAsync(receipts, token);
            var proposed = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account);
            if (!SameSharedAccount(expected, proposed))
                throw new InvalidDataException("Character creation cannot change shared account facts.");
            return proposed;
        }, token, expected.Account);
    }

    public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,
        LocalAccountSnapshot next, bool releaseOwner, CancellationToken token)
        => PrepareSaveCoreAsync(expected, next, releaseOwner, [], token);

    public ValueTask<IPreparedLocalEntryWrite> PrepareTownArrivalAsync(LocalAccountSnapshot expected,
        LocalAccountSnapshot next, ImmutableArray<LocalQuestDefinition> definitions, CancellationToken token)
    {
        if (definitions.IsDefaultOrEmpty || definitions.Length > 20 ||
            definitions.Select(q => q.Id).Distinct().Count() != definitions.Length ||
            expected.Selected is not { } previous || next.Selected is not { } selected || selected.Id != previous.Id ||
            selected.Revision != checked(previous.Revision + 1) ||
            expected.Phase != LocalEntryPhase.TownReady || next.Phase != LocalEntryPhase.TownReady)
            throw new ArgumentException("Range arrival requires a bounded owned town motion plan.");
        return PrepareSaveCoreAsync(expected, next, false, definitions, token);
    }

    private ValueTask<IPreparedLocalEntryWrite> PrepareSaveCoreAsync(LocalAccountSnapshot expected,
        LocalAccountSnapshot next, bool releaseOwner, ImmutableArray<LocalQuestDefinition> arrivals, CancellationToken token)
    {
        if (next.Account != expected.Account || next.Epoch != expected.Epoch ||
            (!releaseOwner && next.OwnerGuid != expected.OwnerGuid) ||
            (releaseOwner && (next.OwnerGuid != Guid.Empty || next.Phase != LocalEntryPhase.Exited || next.Selected is not null)))
            throw new ArgumentException("Invalid local ownership transition.");
        LocalQuickChatRules.Validate(next.QuickChat);
        if(!ReferenceEquals(expected.KeyProfiles110,next.KeyProfiles110))next.KeyProfiles110.Validate();
        if (!SameSharedAccount(expected, next))
            throw new InvalidDataException("Entry and position saves cannot change shared account facts.");
        if (!releaseOwner && arrivals.IsDefaultOrEmpty && IsPureMotion(expected, next))
            return PrepareMotionAsync(expected, next.Selected!, token);
        bool townSave=expected.Phase==LocalEntryPhase.TownReady&&next.Phase==LocalEntryPhase.TownReady;
        bool positionOnly = !releaseOwner && arrivals.IsDefaultOrEmpty && IsTownScenePositionOnly(expected, next);
        // Scene changes cannot alter asset identities. Audit the final durable
        // snapshot before COMMIT, after the existing ownership and position checks.
        bool canReuseEntryFast = _fastRuntimePath && !releaseOwner && arrivals.IsDefaultOrEmpty
            && expected.Selected is not null && next.Selected is not null
            && expected.Selected.Id == next.Selected.Id;
        return PrepareLocalWriteAsync(async write =>
        {
            var current = (canReuseEntryFast
                ? await TryReuseLockedMotionSnapshotAsync(write.Connection, write.Transaction, expected, token)
                : null)
                ?? await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account,
                    validateGlobalAssets: !positionOnly && !_fastRuntimePath,
                    mailboxCandidates: expected.Characters);
            Fence(current, expected);
            if (expected.Selected is { } previous &&
                current.Characters.SingleOrDefault(c => c.Id == previous.Id)?.Revision != previous.Revision)
                throw new LocalEntryLeaseException();
            LocalCharacter? updatedSelected = null;
            if (next.Selected is { } selected)
            {
                var persisted = current.Characters.SingleOrDefault(c => c.Id == selected.Id)
                    ?? throw new LocalEntryLeaseException();
                await SavePositionAsync(write, expected, next, persisted, selected, arrivals, token);
                updatedSelected = selected.Revision == persisted.Revision
                    ? persisted
                    : persisted with
                    {
                        Town = selected.Town, Area = selected.Area, X = selected.X, Y = selected.Y,
                        Direction = selected.Direction, State = selected.State, WireTail = selected.WireTail,
                        RoomReturnPoint = selected.RoomReturnPoint, Revision = selected.Revision
                    };
            }
            bool scenePositionOnly = positionOnly &&
                current.GameOptions.AsSpan().SequenceEqual(next.GameOptions.AsSpan()) &&
                current.Client110GameOptions.AsSpan().SequenceEqual(next.Client110GameOptions.AsSpan()) &&
                current.KeyProfiles110.Same(next.KeyProfiles110) &&
                current.Hotkeys.AsSpan().SequenceEqual(next.Hotkeys.AsSpan());
            // BeginLocalAccountWriteAsync already holds the account row lock,
            // and Fence checked the unchanged owner, phase and selected role.
            if (!scenePositionOnly)
            {
                using var account = LocalCommand(write, """
                    UPDATE local_entry_accounts SET phase=@nextPhase,selected_id=@selected,owner=@nextOwner,
                        game_options=@gameOptions,hotkeys=@hotkeys
                    WHERE account=@account AND owner=@owner AND epoch=@epoch AND phase=@phase AND selected_id <=> @beforeSelected
                    """);
                account.Parameters.AddWithValue("@nextPhase", (int)next.Phase);
                account.Parameters.AddWithValue("@selected", next.Selected is { } selectedValue ? selectedValue.Id : DBNull.Value);
                account.Parameters.AddWithValue("@nextOwner", releaseOwner ? DBNull.Value : OwnerBytes(expected.OwnerGuid));
                account.Parameters.AddWithValue("@gameOptions", next.GameOptions.ToArray());
                account.Parameters.AddWithValue("@hotkeys", next.Hotkeys.ToArray());
                account.Parameters.AddWithValue("@beforeSelected", expected.Selected is { } old ? old.Id : DBNull.Value);
                AddLocalExpected(account, expected);
                await RequireLocalWriteAsync(account, token);
                if(!LocalQuickChatRules.Same(current.QuickChat,next.QuickChat))
                {
                    using var chat=LocalCommand(write,"""
                        INSERT INTO local_account_quick_chat(account,block0,block1) VALUES(@account,@first,@second)
                        ON DUPLICATE KEY UPDATE block0=@first,block1=@second
                        """);
                    chat.Parameters.AddWithValue("@account",expected.Account);
                    chat.Parameters.AddWithValue("@first",next.QuickChat.First.ToArray());
                    chat.Parameters.AddWithValue("@second",next.QuickChat.Second.ToArray());
                    await chat.ExecuteNonQueryAsync(token);
                }
                if(!current.KeyProfiles110.Same(next.KeyProfiles110))
                {
                    using var keys110=LocalCommand(write,"""
                        INSERT INTO local_account_client110_keys(account,profiles) VALUES(@account,@profiles)
                        ON DUPLICATE KEY UPDATE profiles=@profiles
                        """);
                    keys110.Parameters.AddWithValue("@account",expected.Account);
                    keys110.Parameters.AddWithValue("@profiles",System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(next.KeyProfiles110));
                    await keys110.ExecuteNonQueryAsync(token);
                }
                if(!current.Client110GameOptions.AsSpan().SequenceEqual(next.Client110GameOptions.AsSpan()))
                {
                    using var options110=LocalCommand(write,"""
                        INSERT INTO local_account_client110_options(account,game_options) VALUES(@account,@client110Options)
                        ON DUPLICATE KEY UPDATE game_options=@client110Options
                        """);
                    options110.Parameters.AddWithValue("@account",expected.Account);
                    options110.Parameters.AddWithValue("@client110Options",next.Client110GameOptions.ToArray());
                    await options110.ExecuteNonQueryAsync(token);
                }
            }
            if (_fastRuntimePath && arrivals.IsDefaultOrEmpty)
            {
                var updatedCharacters = updatedSelected is null
                    ? current.Characters
                    : current.Characters.Select(c => c.Id == updatedSelected.Id ? updatedSelected : c).ToImmutableArray();
                var planned = current with
                {
                    OwnerGuid = releaseOwner ? Guid.Empty : expected.OwnerGuid,
                    Phase = next.Phase,
                    Selected = updatedSelected,
                    Characters = updatedCharacters,
                    GameOptions = scenePositionOnly ? current.GameOptions : next.GameOptions,
                    Client110GameOptions = scenePositionOnly ? current.Client110GameOptions : next.Client110GameOptions,
                    Hotkeys = scenePositionOnly ? current.Hotkeys : next.Hotkeys,
                    KeyProfiles110 = scenePositionOnly ? current.KeyProfiles110 : next.KeyProfiles110,
                    QuickChat = scenePositionOnly ? current.QuickChat : next.QuickChat
                };
                if (scenePositionOnly)
                    Fence(planned, expected);
                if (!SameSharedAccount(expected, planned))
                    throw new InvalidDataException("Entry and position saves changed shared account facts.");
                return planned;
            }
            var proposed = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account,
                mailboxCandidates:townSave?current.Characters:default);
            if (scenePositionOnly)
                Fence(proposed, expected);
            if (!SameSharedAccount(expected, proposed))
                throw new InvalidDataException("Entry and position saves changed shared account facts.");
            return proposed;
        }, token, expected.Account, onCommitted: _fastRuntimePath ? RememberCommittedEntrySave : null);
    }

    private async Task SavePositionAsync(MySqlWriteTransaction write, LocalAccountSnapshot expected,
        LocalAccountSnapshot next, LocalCharacter persisted, LocalCharacter selected,
        ImmutableArray<LocalQuestDefinition> arrivals, CancellationToken token)
    {
        LocalCharacterRenameRules.RequireUnchanged(persisted, selected);
        if (selected.Name != persisted.Name)
            throw new InvalidDataException("Entry save cannot change a character name.");
        if (expected.Selected is null && LocalCharacterRenameRules.State(persisted).Pending)
            throw new InvalidDataException("Pending character rename must finish before selection.");
        if (expected.Selected is { } previous && selected.Id != previous.Id)
            throw new ArgumentException("Changing an already selected character requires returning to the roster.");
        bool arrival = !arrivals.IsDefaultOrEmpty;
        if (arrival)
        {
            if (!LocalItemRules.SameProfile(persisted.Gameplay, expected.Selected!.Gameplay))
                throw new LocalEntryLeaseException();
            var motion = persisted with
            {
                Town = selected.Town, Area = selected.Area, X = selected.X, Y = selected.Y, Direction = selected.Direction,
                State = selected.State, WireTail = selected.WireTail, RoomReturnPoint = selected.RoomReturnPoint,
                Revision = selected.Revision
            };
            var qualified = LocalQuestTownRange.RevalidateSavedDestination(persisted, motion, arrivals);
            if (ReferenceEquals(qualified, motion) || JsonSerializer.Serialize(qualified) != JsonSerializer.Serialize(selected))
                throw new ArgumentException("Town motion may only append arrival facts proven by its actual destination.");
        }
        if (selected.Revision == persisted.Revision)
            return;
        bool townMotion = expected.Selected is not null && expected.Phase == LocalEntryPhase.TownReady &&
            next.Phase == LocalEntryPhase.TownReady;
        if (!(townMotion || IsRoomSelection(expected, next, persisted, selected)) ||
            selected.Revision != checked(persisted.Revision + 1) || selected.Direction > 7)
            throw new LocalEntryLeaseException();

        using var position = LocalCommand(write, $"""
            UPDATE local_entry_characters SET town=@town,area=@area,x=@x,y=@y,direction=@direction,state=@state,
                wire_tail=@wireTail,revision=@nextRevision{(arrival ? ",gameplay_json=@gameplay" : "")},
                return_town=@returnTown,return_area=@returnArea,return_x=@returnX,
                return_y=@returnY,return_direction=@returnDirection
            WHERE account=@account AND id=@id AND revision=@revision
                AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner=@owner
                    AND epoch=@epoch AND phase=@phase)
            """);
        position.Parameters.AddWithValue("@x", selected.X);
        position.Parameters.AddWithValue("@y", selected.Y);
        position.Parameters.AddWithValue("@town", selected.Town);
        position.Parameters.AddWithValue("@area", selected.Area);
        position.Parameters.AddWithValue("@state", selected.State);
        position.Parameters.AddWithValue("@direction", selected.Direction);
        position.Parameters.AddWithValue("@wireTail", selected.WireTail);
        if (arrival)
            position.Parameters.AddWithValue("@gameplay",
                await SerializeGameplayAsync(write.Connection, write.Transaction, selected.Id, selected.Gameplay, token));
        var point = selected.RoomReturnPoint;
        position.Parameters.AddWithValue("@returnTown", (object?)point?.Town ?? DBNull.Value);
        position.Parameters.AddWithValue("@returnArea", (object?)point?.Area ?? DBNull.Value);
        position.Parameters.AddWithValue("@returnX", (object?)point?.X ?? DBNull.Value);
        position.Parameters.AddWithValue("@returnY", (object?)point?.Y ?? DBNull.Value);
        position.Parameters.AddWithValue("@returnDirection", (object?)point?.Direction ?? DBNull.Value);
        position.Parameters.AddWithValue("@nextRevision", selected.Revision);
        position.Parameters.AddWithValue("@id", selected.Id);
        position.Parameters.AddWithValue("@revision", persisted.Revision);
        AddLocalExpected(position, expected);
        await RequireLocalWriteAsync(position, token);
    }

    private static bool IsRoomSelection(LocalAccountSnapshot expected, LocalAccountSnapshot next,
        LocalCharacter persisted, LocalCharacter selected)
    {
        if (expected.Selected is not null || expected.Phase is not (LocalEntryPhase.Authenticated or LocalEntryPhase.CharacterList) ||
            next.Phase != LocalEntryPhase.Selected || selected.Town != 38 || selected.Area != 1)
            return false;
        // Game validates the resource spawn. Selection may also recenter a
        // character already in the room; its saved scene flags stay unchanged.
        bool matchingPosition = selected.X <= short.MaxValue && selected.Y <= short.MaxValue &&
            selected.State == (persisted.Town == 38 && persisted.Area == 1 ? persisted.State : 0);
        bool validExit = selected.RoomReturnPoint == persisted.RoomReturnPoint || selected.RoomReturnPoint is null ||
            selected.RoomReturnPoint is { Town: <= byte.MaxValue, Area: <= byte.MaxValue, X: <= 32767, Y: <= 32767, Direction: <= 7 } exit &&
            !(exit.Town == 38 && exit.Area == 1);
        var restored = selected with
        {
            Town = persisted.Town, Area = persisted.Area, X = persisted.X, Y = persisted.Y,
            Direction = persisted.Direction, State = persisted.State, RoomReturnPoint = persisted.RoomReturnPoint,
            Revision = persisted.Revision
        };
        return matchingPosition && validExit
            && (restored with { Stats = persisted.Stats, Gameplay = persisted.Gameplay, Worn = persisted.Worn }) == persisted
            && restored.Stats.HasSameValues(persisted.Stats)
            && LocalItemRules.SameProfile(restored.Gameplay, persisted.Gameplay)
            && restored.Worn.Length == persisted.Worn.Length
            && restored.Worn.All(row => persisted.Worn.Any(other => LocalItemRules.Same(row, other)));
    }

    private static readonly int[] TransientLockRetryDelaysMs = [100, 250, 500];

    internal static bool IsTransientLockError(MySqlException error)
        => error.Number is 1205 or 1213;

    public async Task ReleaseOwnerAsync(Guid owner, CancellationToken token)
    {
        if (owner == Guid.Empty)
            return;
        for (int attempt = 0; ; attempt++)
        {
            MySqlWriteTransaction? write = null;
            bool commitAttempted = false;
            try
            {
                write = await _lease.BeginWriteAsync(token);
                string? accountName = await FindOwnerAccountAsync(write.Connection, write.Transaction, owner, token);
                if (accountName is null)
                    return;
                await LockLocalAccountAsync(write, accountName, token);
                var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, accountName);
                if (current.OwnerGuid != owner)
                    return;
                if (current.Selected is { } selected)
                {
                    var frozen = LocalPetCareRules.Freeze(selected.Gameplay, owner, current.Epoch, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    if (!LocalSpecialAssetsRules.SameState(frozen.SpecialAssets, selected.Gameplay.SpecialAssets))
                    {
                        using var pet = LocalCommand(write, """
                            UPDATE local_entry_characters SET gameplay_json=@profile,revision=revision+1
                            WHERE account=@account AND id=@id AND revision=@revision
                            """);
                        pet.Parameters.AddWithValue("@account", accountName);
                        pet.Parameters.AddWithValue("@profile",
                            await SerializeGameplayAsync(write.Connection, write.Transaction, selected.Id, frozen, token));
                        pet.Parameters.AddWithValue("@id", selected.Id);
                        pet.Parameters.AddWithValue("@revision", selected.Revision);
                        await RequireLocalWriteAsync(pet, token);
                    }
                }
                using var command = LocalCommand(write, """
                    UPDATE local_entry_accounts SET owner=NULL,phase=@exited,selected_id=NULL
                    WHERE account=@account AND owner=@owner AND epoch=@epoch AND phase=@phase
                    """);
                command.Parameters.AddWithValue("@exited", (int)LocalEntryPhase.Exited);
                AddLocalExpected(command, current);
                await RequireLocalWriteAsync(command, token);
                commitAttempted = true;
                write.Commit();
                return;
            }
            catch (MySqlException error) when (!commitAttempted && IsTransientLockError(error) && attempt < TransientLockRetryDelaysMs.Length)
            {
                DisposeFailedLocalWrite(write, error);
                write = null;
                await Task.Delay(TransientLockRetryDelaysMs[attempt], token);
            }
            finally
            {
                write?.Dispose();
            }
        }
    }

    public async Task<bool> IsLocalNameAvailableAsync(LocalAccountSnapshot expected, string name, CancellationToken token)
    {
        if (!LocalEntryRules.ValidName(name))
            return false;
        if (!LocalEntryRules.Owns(expected, expected.OwnerGuid))
            throw new LocalEntryLeaseException();
        try
        {
            await using var db = await _factory.OpenAsync(token);
            using var command = db.CreateCommand();
            // One consistent SELECT observes the lease and both global name
            // indexes. Availability is advisory; creation rechecks in its write.
            command.CommandText = """
                SELECT NOT (EXISTS(SELECT 1 FROM local_entry_characters WHERE name_key=@key)
                    OR EXISTS(SELECT 1 FROM local_name_reservations WHERE name_key=@key AND expires_at>@now))
                FROM local_entry_accounts
                WHERE account=@account AND owner=@owner AND epoch=@epoch AND phase=@phase
                    AND selected_id <=> @selected
                """;
            AddLocalExpected(command, expected);
            command.Parameters.AddWithValue("@selected", expected.Selected is { } selected ? selected.Id : DBNull.Value);
            command.Parameters.AddWithValue("@key", StrictUtf8.GetBytes(LocalEntryRules.NameKey(name)));
            command.Parameters.AddWithValue("@now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            object? available = await command.ExecuteScalarAsync(token);
            if (available is null or DBNull)
                throw new LocalEntryLeaseException();
            token.ThrowIfCancellationRequested();
            return Convert.ToInt64(available) != 0;
        }
        catch (MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("Query", error);
        }
    }

    private static async Task<bool> NameUnavailableAsync(MySqlConnection db, MySqlTransaction tx, string name,
        long now, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM local_entry_characters WHERE name_key=@key)
                OR EXISTS(SELECT 1 FROM local_name_reservations WHERE name_key=@key AND expires_at>@now)
            """;
        command.Parameters.AddWithValue("@key", StrictUtf8.GetBytes(LocalEntryRules.NameKey(name)));
        command.Parameters.AddWithValue("@now", now);
        return Convert.ToInt64(await command.ExecuteScalarAsync(token)) != 0;
    }

    private async ValueTask<IPreparedLocalEntryWrite> PrepareLocalWriteAsync(
        Func<MySqlWriteTransaction, Task<LocalAccountSnapshot>> plan, CancellationToken token,
        string accountName, bool createAccount = false, Action<LocalAccountSnapshot>? onCommitted = null)
    {
        MySqlWriteTransaction? write = null;
        try
        {
            write = await BeginLocalAccountWriteAsync(token, accountName, createAccount);
            var proposed = await plan(write);
            token.ThrowIfCancellationRequested();
            return new MySqlLocalEntryWrite(write, proposed, onCommitted);
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            token.ThrowIfCancellationRequested();
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Prepare", error);
            throw;
        }
    }

    private async Task<MySqlWriteTransaction> BeginLocalAccountWriteAsync(CancellationToken token,
        string accountName, bool createAccount = false, IsolationLevel isolation = IsolationLevel.ReadCommitted)
    {
        if (!LocalAccountIdentity.IsValid(accountName))
            throw new ArgumentException("Unsupported account identity.", nameof(accountName));
        for (int attempt = 0; ; attempt++)
        {
            var write = await _lease.BeginWriteAsync(token, isolation);
            try
            {
                if (createAccount && accountName != LocalAccountSnapshot.LocalAccount)
                    await EnsureCloudAccountAsync(write, accountName, token);
                await LockLocalAccountAsync(write, accountName, token);
                return write;
            }
            catch (MySqlException error) when (IsTransientLockError(error) && attempt < TransientLockRetryDelaysMs.Length)
            {
                DisposeFailedLocalWrite(write, error);
                await Task.Delay(TransientLockRetryDelaysMs[attempt], token);
            }
            catch (Exception error)
            {
                DisposeFailedLocalWrite(write, error);
                throw;
            }
        }
    }

    private static async Task LockLocalAccountAsync(MySqlWriteTransaction write, string accountName, CancellationToken token)
    {
        using var lockAccount = LocalCommand(write, "SELECT 1 FROM local_entry_accounts WHERE account=@account FOR UPDATE");
        lockAccount.Parameters.AddWithValue("@account", accountName);
        if (await lockAccount.ExecuteScalarAsync(token) is null)
            throw new InvalidDataException("The MySQL local account row is missing.");
    }

    private static async Task<bool> CheckCharacterHighWaterNeedsSeedAsync(MySqlConnection db, MySqlTransaction tx, CancellationToken token)
    {
        using var sequence = db.CreateCommand();
        sequence.Transaction = tx;
        sequence.CommandText = "SELECT high_water FROM local_character_id_sequence WHERE account='local'";
        object? value = await sequence.ExecuteScalarAsync(token);
        if (value is not long highWater || highWater < 0 || highWater > ushort.MaxValue)
            throw new InvalidDataException("The MySQL character ID sequence is missing or behind persisted characters.");
        using var maximum = db.CreateCommand();
        maximum.Transaction = tx;
        maximum.CommandText = "SELECT COALESCE(MAX(character_id),0) FROM local_raid_character_identities";
        long persisted = Convert.ToInt64(await maximum.ExecuteScalarAsync(token));
        if (persisted > ushort.MaxValue)
            throw new InvalidDataException("Persisted character IDs exceed the native identity range.");
        return persisted > highWater;
    }

    private static async Task<long> ReadCharacterHighWaterAsync(MySqlWriteTransaction write, CancellationToken token)
    {
        using var sequence = LocalCommand(write, """
            SELECT high_water FROM local_character_id_sequence WHERE account='local' FOR UPDATE
            """);
        object? value = await sequence.ExecuteScalarAsync(token);
        if (value is not long highWater || highWater < 0 || highWater > ushort.MaxValue)
            throw new InvalidDataException("The MySQL character ID sequence is missing or behind persisted characters.");
        using var maximum = LocalCommand(write, "SELECT COALESCE(MAX(character_id),0) FROM local_raid_character_identities");
        long persisted = Convert.ToInt64(await maximum.ExecuteScalarAsync(token));
        if (persisted > ushort.MaxValue)
            throw new InvalidDataException("Persisted character IDs exceed the native identity range.");
        if (persisted > highWater)
        {
            using var seed = LocalCommand(write, "UPDATE local_character_id_sequence SET high_water=@high WHERE account='local'");
            seed.Parameters.AddWithValue("@high", persisted);
            await RequireLocalWriteAsync(seed, token);
            highWater = persisted;
        }
        return highWater;
    }

    private static MySqlCommand LocalCommand(MySqlWriteTransaction write, string sql)
    {
        var command = write.Connection.CreateCommand();
        command.Transaction = write.Transaction;
        command.CommandText = sql;
        return command;
    }

    private static async Task RequireLocalWriteAsync(MySqlCommand command, CancellationToken token)
    {
        if (await command.ExecuteNonQueryAsync(token) != 1)
            throw new LocalEntryLeaseException();
    }

    private static void AddLocalExpected(MySqlCommand command, LocalAccountSnapshot expected)
    {
        command.Parameters.AddWithValue("@account", expected.Account);
        command.Parameters.AddWithValue("@owner", OwnerBytes(expected.OwnerGuid));
        command.Parameters.AddWithValue("@epoch", expected.Epoch);
        command.Parameters.AddWithValue("@phase", (int)expected.Phase);
    }

    private static object PersistedOwner(Guid owner) => owner == Guid.Empty ? DBNull.Value : OwnerBytes(owner);

    private static void Fence(LocalAccountSnapshot actual, Guid owner, long epoch)
    {
        if (!LocalEntryRules.Owns(actual, owner) || actual.Epoch != epoch)
            throw new LocalEntryLeaseException();
    }

    private static void Fence(LocalAccountSnapshot actual, LocalAccountSnapshot expected)
    {
        Fence(actual, expected.OwnerGuid, expected.Epoch);
        if (actual.Account != expected.Account || actual.Phase != expected.Phase || actual.Selected?.Id != expected.Selected?.Id ||
            !SameSharedAccount(actual, expected)||!LocalQuickChatRules.Same(actual.QuickChat,expected.QuickChat))
            throw new LocalEntryLeaseException();
    }

    private static bool SameSharedAccount(LocalAccountSnapshot left, LocalAccountSnapshot right)
        => left.Adventure.Same(right.Adventure) && left.Account == right.Account && left.Cera == right.Cera && left.Mileage==right.Mileage && left.Summer2021==right.Summer2021 && LocalBackgroundRules.Same(left.Backgrounds,right.Backgrounds) && left.AccountCargoGold == right.AccountCargoGold && left.Premium == right.Premium &&
            left.AssetRevision == right.AssetRevision && LocalFateExchangeRules.Same(left.Exchange, right.Exchange);

    private static void DisposeFailedLocalWrite(MySqlWriteTransaction? write, Exception error)
    {
        try { write?.Dispose(); }
        catch (Exception cleanup) { error.Data["MySqlLocalWriteCleanup"] = cleanup.GetType().FullName; }
    }

    private sealed class MySqlLocalEntryWrite(MySqlWriteTransaction write, LocalAccountSnapshot proposed, Action<LocalAccountSnapshot>? onCommitted = null)
        : IPreparedLocalEntryWrite
    {
        public LocalAccountSnapshot Proposed => proposed;
        public void Commit()
        {
            write.Commit();
            onCommitted?.Invoke(proposed);
        }
        public void Dispose() => write.Dispose();
    }
}
