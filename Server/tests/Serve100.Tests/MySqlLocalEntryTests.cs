using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalEntryTests
{
    private static readonly LocalCharacterTemplate Template =
        new(0, new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("Hp", 250)), new string('a', 64));

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL dumpling steamer credits committed clears once and preserves stock across sessions", DumplingSteamerCredits);
        yield return ("MySQL dumpling4163 mission claim atomically saves rewards rollback and account claim history", DumplingMissionTransactions);
        yield return ("MySQL Archer format 13 upgrades the exact format 12 constraint and preserves characters", ArcherSchemaMigration);
        yield return ("MySQL pure motion avoids account writes and preserves rollback owner version and readback fences", PureMotion);
        yield return ("MySQL local entry preserves roster names, imported high water, location and owner fences", RosterAndOwner);
        yield return ("MySQL local entry rolls back ID and character if its receipt row cannot be born", CreateRollback);
        yield return ("MySQL 110CN C6 protects the lease and guild, rolls back children, and deletes the owned roster row", DeleteCharacter);
        yield return ("MySQL 110CN C781 sends only the authenticated account roster by N705", ServerCharacterList);
        yield return ("MySQL raid identity format 11 resumes a stopped format 10 upgrade and preserves completed ledgers", RaidIdentityMigration);
        yield return ("MySQL 110CN guild extension imports once and shares its transactional coin balance", GuildExtensionPersistence);
        yield return ("MySQL rename completes a saved entitlement, reserves its old name and keeps opaque gameplay facts", Rename);
        yield return ("MySQL cloud accounts isolate rosters wallets cargo assets and owner fences", CloudAccounts);
        yield return ("MySQL cloud account schema V2 upgrades the published V1 tables and preserves local data", CloudSchemaMigration);
    }

    internal static async Task<MySqlWriteLease> Activate(MySqlTestDatabase fixture, ushort highWater = 0)
    {
        var state = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], default);
        await using var db = await fixture.Factory.OpenAsync(default);
        using var seed = db.CreateCommand();
        seed.CommandText = """
            INSERT INTO local_entry_accounts(account,phase) VALUES('local',5);
            INSERT INTO local_character_id_sequence(account,high_water) VALUES('local',@high);
            INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',1);
            UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1
            """;
        seed.Parameters.AddWithValue("@high", highWater);
        await seed.ExecuteNonQueryAsync();
        return await MySqlWriteLease.AcquireAsync(fixture.Factory, state.DatabaseId, default);
    }

    private static async Task CloudAccounts()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        await using var lease = await Activate(fixture, 70);
        var store = new MySqlStateStore(lease);
        Guid firstOwner = Guid.NewGuid(), secondOwner = Guid.NewGuid();
        var first = Commit(await store.PrepareLoginAsync(firstOwner, "cloud:1", default));
        var second = Commit(await store.PrepareLoginAsync(secondOwner, "cloud:2", default));
        Check.Equal("cloud:1", first.Account);
        Check.Equal("cloud:2", second.Account);
        Check.Equal(1_000_000L, first.Cera);
        Check.Equal(0, first.Characters.Length);
        first = Commit(await store.PrepareSaveAsync(first, first with { Phase = LocalEntryPhase.CharacterList }, false, default));
        second = Commit(await store.PrepareSaveAsync(second, second with { Phase = LocalEntryPhase.CharacterList }, false, default));
        first = Commit(await store.PrepareCreateAsync(first, "云端甲", Template, 100, default));
        await using (var allocator = await fixture.Factory.OpenAsync(default))
        {
            using var behind = allocator.CreateCommand();
            behind.CommandText = "UPDATE local_character_id_sequence SET high_water=0 WHERE account='local'";
            await behind.ExecuteNonQueryAsync();
        }
        second = Commit(await store.PrepareCreateAsync(second, "云端乙", Template, 101, default));
        Check.Equal((ushort)71, first.Characters.Single().Id);
        Check.Equal((ushort)72, second.Characters.Single().Id);
        Check.True(!await store.IsLocalNameAvailableAsync(second, "云端甲", default));
        await Check.ThrowsAsync<LocalEntryNameTakenException>(async () =>
        {
            using var duplicate = await store.PrepareCreateAsync(second, "云端甲", Template, 102, default);
        });
        await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
        {
            var forgedAccount = first with { Account = second.Account };
            using var forged = await store.PrepareSaveAsync(forgedAccount, forgedAccount, false, default);
        });
        first = Commit(await store.PrepareSaveAsync(first, first with { Phase = LocalEntryPhase.TownReady, Selected = first.Characters.Single() }, false, default));
        second = Commit(await store.PrepareSaveAsync(second, second with { Phase = LocalEntryPhase.TownReady, Selected = second.Characters.Single() }, false, default));
        await using (var setup = await fixture.Factory.OpenAsync(default))
        {
            using var configure = setup.CreateCommand();
            configure.CommandText = """
                UPDATE local_entry_accounts SET cargo_gold=123,cargo_capacity=8 WHERE account='cloud:1';
                UPDATE local_entry_accounts SET cargo_gold=456,cargo_capacity=16 WHERE account='cloud:2';
                INSERT INTO local_account_character_services(account,slot,expires_at) VALUES('cloud:1',0,1900000000);
                """;
            await configure.ExecuteNonQueryAsync();
        }
        first = await store.ReadLocalEntryAsync(firstOwner, first.Epoch, default);
        second = await store.ReadLocalEntryAsync(secondOwner, second.Epoch, default);
        var before = await store.ReadAssetsAsync(first, default);
        var other = await store.ReadAssetsAsync(second, default);
        Check.Equal(123L, before.AccountCargoGold);
        Check.Equal(456L, other.AccountCargoGold);
        Check.Equal((ushort)8, before.AccountCargoCapacity);
        Check.Equal((ushort)16, other.AccountCargoCapacity);
        Check.True(first.Premium.Services != second.Premium.Services);
        var item = new LocalItemTemplate(3051, LocalItemKind.Stackable, 121, 176,
            ushort.MaxValue, uint.MaxValue, 0, 1, ushort.MaxValue, new string('b', 64));
        var plan = LocalAssetMutations.PlanGrant(first, before, [new(item, 5, new(0, 0))]);
        var receipt = new LocalRewardReceipt("cloud-account-grant", "{}", "{}");
        plan = plan with { Cera = before.Cera + 10, Gold = before.Gold + 30, Receipts = before.Receipts.Add(receipt.Key, receipt) };
        using (var grant = await store.PrepareGameplayChangeAsync(first, before, first.Selected!, plan, default))
        {
            grant.Commit();
            first = grant.ProposedAccount;
        }
        Check.Equal(5U, (await store.ReadAssetsAsync(first, default)).Items.Single().Count);
        Check.True(LocalItemRules.SameAssets(other, await store.ReadAssetsAsync(second, default)));
        Check.Equal("云端甲", (await store.ReadLocalEntryAsync(firstOwner, first.Epoch, default)).Characters.Single().Name);
        Check.Equal("云端乙", (await store.ReadLocalEntryAsync(secondOwner, second.Epoch, default)).Characters.Single().Name);
        await using var directoryConnection = await fixture.Factory.OpenAsync(default);
        var identity = await MySqlSchemaMigrations.ReadStateAsync(directoryConnection, null, "", default);
        var directory = await new MySqlCharacterDirectory(fixture.Factory, identity!.DatabaseId).ReadAsync(default);
        Check.Equal("cloud:1", directory.Characters.Single(character => character.CharacterId == 71).Account);
        Check.Equal("cloud:2", directory.Characters.Single(character => character.CharacterId == 72).Account);
        var replaced = Commit(await store.PrepareLoginAsync(Guid.NewGuid(), "cloud:1", default));
        Check.Equal(first.Cera, replaced.Cera);
        Check.Equal(first.AccountCargoGold, replaced.AccountCargoGold);
        await store.ReleaseOwnerAsync(firstOwner, default);
        Check.Equal(replaced.OwnerGuid, (await store.ReadLocalEntryAsync(replaced.OwnerGuid, replaced.Epoch, default)).OwnerGuid);
        Check.Equal(secondOwner, (await store.ReadLocalEntryAsync(secondOwner, second.Epoch, default)).OwnerGuid);
    }

    private static async Task CloudSchemaMigration()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        Guid databaseId = Guid.NewGuid();
        await using (var db = await fixture.Factory.OpenAsync(default))
        {
            using var sql = db.CreateCommand();
            foreach (var table in new[] { MySqlSchemaMigrations.StateTable, MySqlSchemaMigrations.ImportLedgerTable }
                .Concat(MySqlSchemaDefinition.ForModule("foundation")).Concat(MySqlSchemaDefinition.LocalEntryV1))
            {
                sql.CommandText = table.CreateSql;
                await sql.ExecuteNonQueryAsync();
            }
            sql.CommandText = """
                INSERT INTO s9a1_storage_state(singleton,format_version,database_id,modules,phase,writer_generation,write_admission_opened)
                VALUES(1,1,@id,'foundation,local-entry','Preparing',0,0);
                INSERT INTO local_entry_accounts(account,phase,cera) VALUES('local',5,321);
                INSERT INTO local_character_id_sequence(account,high_water) VALUES('local',0);
                INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',1);
                """;
            sql.Parameters.AddWithValue("@id", databaseId.ToByteArray());
            await sql.ExecuteNonQueryAsync();
        }
        var migrated = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], default, databaseId);
        Check.Equal(databaseId, migrated.DatabaseId);
        await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "local-entry"], default, databaseId);
        await using var verify = await fixture.Factory.OpenAsync(default);
        using var query = verify.CreateCommand();
        query.CommandText = "SELECT cera FROM local_entry_accounts WHERE account='local'";
        Check.Equal(321L, Convert.ToInt64(await query.ExecuteScalarAsync()));
        query.CommandText = "INSERT INTO local_entry_accounts(account,phase) VALUES('cloud:4294967295',5)";
        await query.ExecuteNonQueryAsync();
        foreach (string invalid in new[] { "cloud:0", "cloud:01", "cloud:4294967296", "cloud:-1", "cloud:abc" })
        {
            query.CommandText = "INSERT INTO local_entry_accounts(account,phase) VALUES(@account,5)";
            query.Parameters.Clear();
            query.Parameters.AddWithValue("@account", invalid);
            await Check.ThrowsAsync<MySqlException>(async () => await query.ExecuteNonQueryAsync());
        }
    }

    internal static LocalAccountSnapshot Commit(IPreparedLocalEntryWrite write)
    {
        using (write)
        {
            write.Commit();
            return write.Proposed;
        }
    }

    internal static async Task<LocalAccountSnapshot> Roster(ILocalEntryStore store, Guid owner)
    {
        var account = Commit(await store.PrepareLoginAsync(owner, default));
        return Commit(await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.CharacterList }, false, default));
    }

    private static async Task RosterAndOwner()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        await using var lease = await Activate(fixture, 163);
        ILocalEntryStore store = new MySqlStateStore(lease);
        await store.InitializeLocalEntryAsync(default);
        var owner = Guid.NewGuid();
        var list = await Roster(store, owner);
        list = Commit(await store.PrepareCreateAsync(list, "Éclair", Template, 100, default));
        list = Commit(await store.PrepareCreateAsync(list, "éclair", Template, 101, default));
        Check.Equal((ushort)164, list.Characters[0].Id);
        Check.Equal((ushort)165, list.Characters[1].Id);
        Check.Equal((ushort)0, list.Characters[0].Gameplay.SpecialAssets.AvatarExpansion);
        Check.True(!await store.IsLocalNameAvailableAsync(list, "ÉCLAIR", default));
        await Check.ThrowsAsync<LocalEntryNameTakenException>(async () =>
        {
            using var duplicate = await store.PrepareCreateAsync(list, "ÉCLAIR", Template, 102, default);
        });
        using (var abandoned = await store.PrepareCreateAsync(list, "雪山", Template, 103, default))
            Check.Equal((ushort)166, abandoned.Proposed.Characters[2].Id);
        list = Commit(await store.PrepareCreateAsync(list, "雪山", Template, 104, default));
        Check.Equal((ushort)166, list.Characters[2].Id);

        var selected = Commit(await store.PrepareSaveAsync(list,
            list with { Phase = LocalEntryPhase.Selected, Selected = list.Characters[0] }, false, default));
        var loading = Commit(await store.PrepareSaveAsync(selected,
            selected with { Phase = LocalEntryPhase.TownLoading }, false, default));
        var town = Commit(await store.PrepareSaveAsync(loading,
            loading with { Phase = LocalEntryPhase.TownReady }, false, default));
        var beforeMove = town.Selected ?? throw new InvalidDataException("Selected character is absent.");
        var moved = beforeMove with { X = 712, Y = 281, Revision = beforeMove.Revision + 1 };
        var keys = ImmutableArray.Create<byte>(1, 0, 255);
        var personal=Client110KeyProfiles.Apply(town with { Selected=moved,Hotkeys=keys },
            new LocalSaveHotkeysCommand([27,9,255]){Layout110=1,PerCharacter=true});
        var saved = Commit(await store.PrepareSaveAsync(town, personal, false, default));
        var updated=Client110KeyProfiles.Apply(saved,new LocalSaveHotkeysCommand([27,10]){Layout110=1});
        Check.True(updated.KeyProfiles110.Characters.IsEmpty && updated.KeyProfiles110.Layout==1);
        using(var rollback=await store.PrepareSaveAsync(saved,updated,false,default))
            Check.True(rollback.Proposed.KeyProfiles110.Characters.IsEmpty);
        var cold = await store.ReadLocalEntryAsync(owner, list.Epoch, default);
        Check.Equal((ushort)712, cold.Selected!.X);
        Check.Equal((ushort)0, cold.Selected.Gameplay.SpecialAssets.AvatarExpansion);
        Check.Equal(saved.Selected!.Revision, cold.Selected.Revision);
        Check.True(keys.AsSpan().SequenceEqual(cold.Hotkeys.AsSpan()));
        Check.True(cold.KeyProfiles110.Same(personal.KeyProfiles110));
        Check.Bytes([27,9,255],cold.KeyProfiles110.Characters[moved.Id].Keys.ToArray());
        Check.True(!cold.KeyProfiles110.Characters.ContainsKey(list.Characters[1].Id));

        var replacement = Commit(await store.PrepareLoginAsync(Guid.NewGuid(), default));
        Check.Equal(cold.Epoch + 1, replacement.Epoch);
        Check.True(replacement.Selected is null);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
        {
            using var stale = await store.PrepareSaveAsync(cold, cold with { Hotkeys = [] }, false, default);
        });
        await store.ReleaseOwnerAsync(owner, default);
        var afterRelease = await store.ReadLocalEntryAsync(replacement.OwnerGuid, replacement.Epoch, default);
        Check.True(keys.AsSpan().SequenceEqual(afterRelease.Hotkeys.AsSpan()));
    }

    private static async Task CreateRollback()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        await using var lease = await Activate(fixture, 21);
        ILocalEntryStore store = new MySqlStateStore(lease);
        var list = await Roster(store, Guid.NewGuid());
        await using var db = await fixture.Factory.OpenAsync(default);
        using var sql = db.CreateCommand();
        sql.CommandText = """
            CREATE TRIGGER fail_receipt BEFORE INSERT ON local_character_receipts FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic receipt failure'
            """;
        await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async () =>
        {
            using var rejected = await store.PrepareCreateAsync(list, "雪山", Template, 100, default);
        });
        sql.CommandText = "SELECT high_water FROM local_character_id_sequence";
        Check.Equal(21L, Convert.ToInt64(await sql.ExecuteScalarAsync()));
        sql.CommandText = "SELECT COUNT(*) FROM local_entry_characters";
        Check.Equal(0L, Convert.ToInt64(await sql.ExecuteScalarAsync()));
        sql.CommandText = "DROP TRIGGER fail_receipt";
        await sql.ExecuteNonQueryAsync();
        var created = Commit(await store.PrepareCreateAsync(list, "雪山", Template, 101, default));
        Check.Equal((ushort)22, created.Characters[0].Id);
        sql.CommandText = "SELECT character_id FROM local_character_receipts";
        Check.Equal(22L, Convert.ToInt64(await sql.ExecuteScalarAsync()));
    }

    private static async Task Rename()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        await using var lease = await Activate(fixture);
        var store = new MySqlStateStore(lease);
        var list = await Roster(store, Guid.NewGuid());
        list = Commit(await store.PrepareCreateAsync(list, "旧名", Template, 100, default));
        var character = list.Characters.Single();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var entitled = character.Gameplay with
        {
            CharacterRename = new(LocalCharacterRenameRules.PurchaseSource, now - 2, 0, 0)
        };
        string json = JsonSerializer.Serialize(entitled);
        byte[] withOpaque = Encoding.UTF8.GetBytes(json[..^1] + ""","unknownFuture":{"integer":18446744073709551615}}""");
        await using var db = await fixture.Factory.OpenAsync(default);
        using var sql = db.CreateCommand();
        sql.CommandText = "UPDATE local_entry_characters SET gameplay_json=@profile WHERE id=@id";
        sql.Parameters.AddWithValue("@profile", withOpaque);
        sql.Parameters.AddWithValue("@id", character.Id);
        await sql.ExecuteNonQueryAsync();
        list = await store.ReadLocalEntryAsync(list.OwnerGuid, list.Epoch, default);
        var renamed = Commit(await store.PrepareCharacterRenameAsync(list,
            new LocalCharacterRenameCommand(1, 0, "旧名", "雨夜", 1), now, default));
        var cold = await store.ReadLocalEntryAsync(renamed.OwnerGuid, renamed.Epoch, default);
        var changed = cold.Characters.Single();
        Check.Equal("雨夜", changed.Name);
        Check.Equal(character.Revision + 1, changed.Revision);
        Check.True(!LocalCharacterRenameRules.State(changed).Pending);
        Check.Equal(now + LocalCharacterRenameRules.CooldownSeconds, LocalCharacterRenameRules.State(changed).NextAllowedAt);
        Check.True(!await store.IsLocalNameAvailableAsync(cold, "旧名", default));
        sql.CommandText = "SELECT gameplay_json FROM local_entry_characters WHERE id=@id";
        using var facts = JsonDocument.Parse((byte[])(await sql.ExecuteScalarAsync())!);
        Check.Equal(ulong.MaxValue, facts.RootElement.GetProperty("unknownFuture").GetProperty("integer").GetUInt64());
        sql.CommandText = "SELECT expires_at FROM local_name_reservations";
        Check.Equal(now + LocalCharacterRenameRules.ReservationSeconds, Convert.ToInt64(await sql.ExecuteScalarAsync()));
    }
}
