using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed record MySqlReleaseInitializationReport(
    Guid DatabaseId, string Account, long Cera, int Characters, string Policy, string MarkerSha256, bool Replayed);

internal static class MySqlReleaseInitialization
{
    internal const string Manifest = "foundation,local-entry";
    private const string Account = "local";
    private const string Policy = "release-local-account/v1";
    private const long Cera = 1_000_000;
    internal const long InitialAccountCera = Cera;
    private const int Characters = 0;
    private const int CharacterHighWater = 0;
    private const int NextPetSerial = 1;
    private static readonly byte[] MarkerKey = "release-local-account/mysql-v1"u8.ToArray();
    private static readonly byte[] MarkerKeyHash = SHA256.HashData(MarkerKey);
    private static readonly string[] AllTables = Manifest.Split(',')
        .SelectMany(MySqlSchemaDefinition.ForModule).Select(table => table.Name)
        .Append(MySqlSchemaMigrations.ImportLedgerTable.Name).ToArray();
    private static readonly string[] UnseededTables = AllTables.Except(
        ["local_entry_accounts", "local_character_id_sequence", "local_asset_sequences", "local_guild_state",
            "foundation_key_buckets", "foundation_state"], StringComparer.Ordinal).ToArray();

    internal static bool IsReleaseManifest(string manifest) => manifest is Manifest or CloudAccountSchema.Manifest;

    // Credential rows belong to the optional auth module. They do not change
    // the pristine game seed, while their table is validated before admission.
    // The explicit fresh-release entry point leaves the writer gate closed.
    internal static async Task<MySqlReleaseInitializationReport> InitializeAsync(
        MySqlConnectionFactory factory, Guid databaseId, CancellationToken token, string expectedManifest = Manifest)
    {
        if (!IsReleaseManifest(expectedManifest))
            throw new ArgumentException("The release module manifest is unsupported.", nameof(expectedManifest));
        if (databaseId == Guid.Empty)
            throw new ArgumentException("A MySQL logical database identity is required.", nameof(databaseId));

        var db = await factory.OpenAsync(token, dedicated: true);
        MySqlTransaction? transaction = null;
        Exception? failure = null;
        try
        {
            await MySqlSchemaMigrations.AcquireMaintenanceLockAsync(db, MySqlSchemaMigrations.LockName(factory), token);
            await MySqlSchemaValidator.ValidateTableAsync(db, MySqlSchemaMigrations.StateTable, token);
            await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, expectedManifest, token);
            transaction = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var state = await MySqlSchemaMigrations.ReadStateAsync(db, transaction, " FOR UPDATE", token);
            if (state is null || state.DatabaseId != databaseId || state.Modules != expectedManifest)
                throw new InvalidDataException("The release target's logical database identity or module manifest differs.");
            if (state is not
                {
                    Phase: MySqlStoragePhase.SchemaReady or MySqlStoragePhase.Validated,
                    WriterGeneration: 0, WriterConnection: null, WriteAdmissionOpened: false
                })
                throw new InvalidDataException("Release initialization requires a prepared target with a closed writer gate.");

            byte[] marker = CreateMarker(databaseId);
            bool replay = state.Phase == MySqlStoragePhase.Validated;
            if (!replay)
            {
                await RequireEmptyAsync(db, transaction, AllTables, token);
                await WriteSeedAsync(db, transaction, marker, token);
                await RecordValidationAsync(db, transaction, databaseId, expectedManifest, token);
            }

            await VerifyPristineAsync(db, transaction, marker, foundationRows: 1, token);
            if (await MySqlSchemaMigrations.ReadStateAsync(db, transaction, "", token) !=
                state with { Phase = MySqlStoragePhase.Validated })
                throw new InvalidDataException("The release validation state differs from the expected readback.");

            token.ThrowIfCancellationRequested();
            // After an uncertain COMMIT, a new explicit invocation can verify the exact receipt and rows.
            await transaction.CommitAsync(CancellationToken.None);
            return new(databaseId, Account, Cera, Characters, Policy, Convert.ToHexString(SHA256.HashData(marker)), replay);
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            try
            {
                if (transaction is not null)
                    await transaction.DisposeAsync();
            }
            catch (Exception cleanup) when (failure is not null)
            {
                failure.Data["MySqlReleaseTransactionCleanup"] = cleanup.GetType().FullName;
            }
            finally
            {
                try { await db.DisposeAsync(); }
                catch (Exception cleanup) when (failure is not null)
                {
                    failure.Data["MySqlReleaseConnectionCleanup"] = cleanup.GetType().FullName;
                }
            }
        }
    }

    private static async Task RequireEmptyAsync(
        MySqlConnection db, MySqlTransaction transaction, string[] tables, CancellationToken token)
    {
        string occupied = string.Join(" OR ", tables.Select(table => table=="local_guild_state"
            ?"EXISTS(SELECT 1 FROM local_guild_state WHERE singleton<>1 OR high_water<>0)":$"EXISTS(SELECT 1 FROM `{table}`)"));
        using var command = new MySqlCommand("SELECT " + occupied, db, transaction);
        if (Convert.ToInt64(await command.ExecuteScalarAsync(token)) != 0)
            throw new InvalidDataException("The release target contains unexpected business rows or an import ledger.");
    }

    private static async Task WriteSeedAsync(
        MySqlConnection db, MySqlTransaction transaction, byte[] marker, CancellationToken token)
    {
        using var command = new MySqlCommand("""
            INSERT INTO local_entry_accounts(account,phase,cera) VALUES(@account,@phase,@cera);
            INSERT INTO local_character_id_sequence(account,high_water) VALUES(@account,@high_water);
            INSERT INTO local_asset_sequences(name,`next`) VALUES('pet_serial',@next_pet_serial);
            INSERT INTO foundation_key_buckets(key_hash) VALUES(@key_hash);
            INSERT INTO foundation_state(key_hash,ordinal,`key`,`value`) VALUES(@key_hash,1,@marker_key,@marker);
            """, db, transaction);
        AddSeedParameters(command, marker);
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task RecordValidationAsync(
        MySqlConnection db, MySqlTransaction transaction, Guid databaseId, string manifest, CancellationToken token)
    {
        using var command = new MySqlCommand("""
            UPDATE s9a1_storage_state SET phase='Validated'
            WHERE singleton=1 AND database_id=@database_id AND modules=@manifest AND phase='SchemaReady'
                AND writer_generation=0 AND writer_connection IS NULL AND write_admission_opened=0
            """, db, transaction);
        command.Parameters.AddWithValue("@database_id", databaseId.ToByteArray());
        command.Parameters.AddWithValue("@manifest", manifest);
        if (await command.ExecuteNonQueryAsync(token) != 1)
            throw new InvalidDataException("The release target state changed before validation.");
    }

    internal static byte[] CreateMarker(Guid databaseId) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            Policy, DatabaseId = databaseId, Account, Cera, Characters, CharacterHighWater, NextPetSerial
        });

    internal static async Task VerifyPristineAsync(MySqlConnection db, MySqlTransaction transaction,
        byte[] marker, int foundationRows, CancellationToken token,IReadOnlySet<string>? preGuildTables=null)
    {
        var guildNames=MySqlSchemaDefinition.GuildTables.Concat(MySqlSchemaDefinition.GuildCargoTables).Concat(MySqlSchemaDefinition.GuildServicesTables).Concat(MySqlSchemaDefinition.GuildProgressTables).Select(t=>t.Name).ToHashSet(StringComparer.Ordinal);
        if(preGuildTables is not null&&preGuildTables.Any(t=>!guildNames.Contains(t)))throw new InvalidDataException("Pre-guild verification may omit only guild schema objects");
        var empty=preGuildTables is null?UnseededTables:UnseededTables.Where(t=>!guildNames.Contains(t)||preGuildTables.Contains(t)).ToArray();
        // Authentication/release preflight may inspect an exact older schema
        // before the separately authorized quick-chat maintenance step.
        using(var legacy=new MySqlCommand("SELECT format_version<4 AND NOT EXISTS(SELECT 1 FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='local_account_quick_chat') FROM s9a1_storage_state WHERE singleton=1",db,transaction))
            if(Convert.ToInt64(await legacy.ExecuteScalarAsync(token))==1)
                empty=empty.Where(table=>table!=MySqlSchemaDefinition.QuickChat.Name).ToArray();
        foreach(var table in MySqlSchemaDefinition.Format5Tables.Append(MySqlSchemaDefinition.MailboxRows)
            .Concat(MySqlSchemaDefinition.AuctionIndexTables).Append(MySqlSchemaDefinition.InventoryAudit)
            .Append(MySqlSchemaDefinition.Client110Options).Append(MySqlSchemaDefinition.Client110Keys))
        {
            using var legacy=new MySqlCommand("SELECT format_version<@format AND NOT EXISTS(SELECT 1 FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@name) FROM s9a1_storage_state WHERE singleton=1",db,transaction);
            legacy.Parameters.AddWithValue("@format",table==MySqlSchemaDefinition.Client110Keys?16:table==MySqlSchemaDefinition.Client110Options?10:table==MySqlSchemaDefinition.InventoryAudit?9:MySqlSchemaDefinition.AuctionIndexTables.Contains(table)?7:table==MySqlSchemaDefinition.MailboxRows?6:5);
            legacy.Parameters.AddWithValue("@name",table.Name);
            if(Convert.ToInt64(await legacy.ExecuteScalarAsync(token))==1)empty=empty.Where(name=>name!=table.Name).ToArray();
        }
        await RequireEmptyAsync(db, transaction, empty, token);
        string guildState=preGuildTables is null
            ?"AND EXISTS(SELECT 1 FROM local_guild_state WHERE singleton=1 AND high_water=0) AND (SELECT COUNT(*) FROM local_guild_state)=1"
            :preGuildTables.Contains("local_guild_state")?"AND NOT EXISTS(SELECT 1 FROM local_guild_state WHERE singleton<>1 OR high_water<>0)":"";
        using var command = new MySqlCommand($"""
            SELECT EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=@account AND cera=@cera
                AND owner IS NULL AND epoch=0 AND phase=@phase AND selected_id IS NULL AND asset_revision=0
                AND cargo_capacity=0 AND OCTET_LENGTH(game_options)=0 AND treasure_gauge=0
                AND oculus_guide_bindings_json=X'5B5D' AND unique_avatar_gauge=0 AND character_slot_expansion=0
                AND cargo_gold=0 AND OCTET_LENGTH(hotkeys)=0)
                AND (SELECT COUNT(*) FROM local_entry_accounts)=1
                AND EXISTS(SELECT 1 FROM local_character_id_sequence WHERE account=@account AND high_water=@high_water)
                AND (SELECT COUNT(*) FROM local_character_id_sequence)=1
                AND EXISTS(SELECT 1 FROM local_asset_sequences WHERE name='pet_serial' AND `next`=@next_pet_serial)
                AND (SELECT COUNT(*) FROM local_asset_sequences)=1
                {guildState}
                AND (SELECT COUNT(*) FROM foundation_key_buckets)=@foundation_rows
                AND EXISTS(SELECT 1 FROM foundation_key_buckets WHERE key_hash=@key_hash)
                AND (SELECT COUNT(*) FROM foundation_state)=@foundation_rows
                AND EXISTS(SELECT 1 FROM foundation_state
                    WHERE key_hash=@key_hash AND ordinal=1 AND `key`=@marker_key AND `value`=@marker)
            """, db, transaction);
        AddSeedParameters(command, marker);
        command.Parameters.AddWithValue("@foundation_rows", foundationRows);
        if (Convert.ToInt64(await command.ExecuteScalarAsync(token)) != 1)
            throw new InvalidDataException("The release marker or initial business rows differ from the expected readback.");
    }

    private static void AddSeedParameters(MySqlCommand command, byte[] marker)
    {
        command.Parameters.AddWithValue("@account", Account);
        command.Parameters.AddWithValue("@phase", (int)LocalEntryPhase.Exited);
        command.Parameters.AddWithValue("@cera", Cera);
        command.Parameters.AddWithValue("@high_water", CharacterHighWater);
        command.Parameters.AddWithValue("@next_pet_serial", NextPetSerial);
        command.Parameters.AddWithValue("@key_hash", MarkerKeyHash);
        command.Parameters.AddWithValue("@marker_key", MarkerKey);
        command.Parameters.AddWithValue("@marker", marker);
    }
}
