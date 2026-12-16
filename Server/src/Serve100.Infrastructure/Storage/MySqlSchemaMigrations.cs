using System.Security.Cryptography;
using System.Text;
using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal enum MySqlStoragePhase
{
    Preparing,
    SchemaReady,
    Validated,
    Active,
    Failed
}

internal sealed record MySqlStorageState(Guid DatabaseId, string Modules, MySqlStoragePhase Phase,
    long WriterGeneration, ulong? WriterConnection, bool WriteAdmissionOpened);

internal static partial class MySqlSchemaMigrations
{
    internal const int FormatVersion = 16;
    private static readonly string[] ModuleOrder = ["foundation", "counter", "adjustment", "local-entry", CloudAccountSchema.Module];
    internal static readonly MySqlTableDefinition StateTable = new("s9a1_storage_state", """
        CREATE TABLE `s9a1_storage_state` (
          `singleton` tinyint NOT NULL,
          `format_version` int NOT NULL,
          `database_id` binary(16) NOT NULL,
          `modules` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
          `phase` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL,
          `writer_generation` bigint NOT NULL,
          `writer_connection` bigint unsigned DEFAULT NULL,
          `write_admission_opened` tinyint NOT NULL,
          PRIMARY KEY (`singleton`),
          CONSTRAINT `ck_s9a1_state_activation` CHECK (((`phase` = _utf8mb4'Active') = `write_admission_opened`)),
          CONSTRAINT `ck_s9a1_state_generation` CHECK ((`writer_generation` >= 0)),
          CONSTRAINT `ck_s9a1_state_phase` CHECK ((`phase` in (_utf8mb4'Preparing',_utf8mb4'SchemaReady',_utf8mb4'Validated',_utf8mb4'Active',_utf8mb4'Failed'))),
          CONSTRAINT `ck_s9a1_state_singleton` CHECK ((`singleton` = 1)),
          CONSTRAINT `ck_s9a1_state_version` CHECK ((`format_version` > 0))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);
    internal static readonly MySqlTableDefinition ImportLedgerTable = new("s9a1_import_ledger", """
        CREATE TABLE `s9a1_import_ledger` (
          `batch_no` bigint NOT NULL,
          `migration_id` binary(32) NOT NULL,
          `source_sha256` binary(32) NOT NULL,
          `table_name` varbinary(64) NOT NULL,
          `payload_sha256` binary(32) NOT NULL,
          `row_count` bigint NOT NULL,
          PRIMARY KEY (`batch_no`),
          CONSTRAINT `ck_s9a1_import_batch` CHECK ((`batch_no` >= 0)),
          CONSTRAINT `ck_s9a1_import_rows` CHECK ((`row_count` >= 0))
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_bin
        """);

    public static async Task<MySqlStorageState> PrepareAsync(
        MySqlConnectionFactory factory, IReadOnlyCollection<string> modules, CancellationToken token,
        Guid? expectedDatabaseId = null, bool freshCloudOnly = false, bool activeCloudOnly = false)
    {
        if(activeCloudOnly&&(freshCloudOnly||expectedDatabaseId is null))
            throw new InvalidDataException("Cloud upgrade requires its existing logical database identity.");
        string[] ordered = OrderModules(modules);
        string manifest = string.Join(',', ordered);
        var definitions = ordered.SelectMany(MySqlSchemaDefinition.ForModule).Prepend(ImportLedgerTable).ToArray();
        if (ordered.Any(module => MySqlSchemaDefinition.ForModule(module).Count == 0))
            throw new InvalidOperationException("A requested MySQL module has no published schema definition.");
        var expected = definitions.Select(t => t.Name).Append(StateTable.Name).ToHashSet(StringComparer.Ordinal);

        await using var db = await factory.OpenAsync(token, dedicated: true);
        await AcquireMaintenanceLockAsync(db, LockName(factory), token);
        var present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
        if (present.Keys.Any(name => !expected.Contains(name)) ||
            (present.Count > 0 && !present.ContainsKey(StateTable.Name)))
            throw new InvalidDataException("MySQL preparation requires a new or recognized S9A1 schema.");
        if (present.Count == 0 && expectedDatabaseId is not null)
            throw new InvalidDataException("The expected logical database is absent from the target schema.");
        if (freshCloudOnly)
            await RequireFreshCloudPreparationAsync(db, present, definitions, manifest, expectedDatabaseId, token);
        if (present.Count == 0)
            await ExecuteAsync(db, StateTable.CreateSql, token);
        await MySqlSchemaValidator.ValidateTableAsync(db, StateTable, token);

        var state = await ReadStateAsync(db, null, "", token);
        // This maintenance mode owns the writer's advisory lock before any DDL.
        // It upgrades a stopped cloud database without initializing or activating it.
        if(activeCloudOnly&&(state is null||state.Phase!=MySqlStoragePhase.Active||!state.WriteAdmissionOpened
            ||!MySqlReleaseInitialization.IsReleaseManifest(manifest)||state.Modules!=manifest))
            throw new InvalidDataException("Cloud upgrade requires an active release database under its maintenance lock.");
        if (state is null)
        {
            if (expectedDatabaseId is not null)
                throw new InvalidDataException("The expected logical database is absent from the target schema.");
            if (present.Keys.Any(name => name != StateTable.Name))
                throw new InvalidDataException("MySQL schema objects exist without the preparation record.");
            await CreatePreparationRecordAsync(db, manifest, token);
            state = await ReadStateAsync(db, null, "", token)
                ?? throw new InvalidDataException("MySQL preparation record could not be read back.");
        }
        if (expectedDatabaseId is Guid id && state.DatabaseId != id)
            throw new InvalidDataException("The prepared logical database identity differs.");
        if (state.Modules != manifest || state.Phase == MySqlStoragePhase.Failed)
            throw new InvalidDataException("MySQL preparation record does not match the requested modules or is marked failed.");

        if (ordered.Contains("local-entry"))
        {
            int marked = await ReadFormatVersionAsync(db, token);
            if (marked < FormatVersion && state.Phase == MySqlStoragePhase.Active && !activeCloudOnly)
                throw new InvalidDataException("The older local-entry schema requires explicit stopped database maintenance");
            await UpgradeCloudAccountsV2Async(db, present, token);
            await UpgradeArcherCharactersAsync(db, present, token);
            await UpgradeBlackDiamondPremiumAsync(db, present, token);
            await UpgradeMileageV3Async(db,present,token);
            // Receipt upgrades validate the complete current asset schema.
            // Upgrade both inventory tables before checking append/digest layouts.
            if (marked < 15)
                await UpgradeAccountMaterialsAsync(db, present, deferEarlierLayouts: marked < 14, token);
            await UpgradeWeiyangInventoriesAsync(db,present,token);
            await UpgradeGuildAsync(db,present,state.Phase==MySqlStoragePhase.Preparing,token);
            if (marked < FormatVersion || state.Phase == MySqlStoragePhase.Preparing)
            {
                await UpgradeExtendedCargoAsync(db, present, token);
                await UpgradeExtendedCargoCapacityAsync(db, present, token);
                if (marked < 14)
                    await UpgradeAccountMaterialsAsync(db, present, deferEarlierLayouts: false, token);
            }
            await UpgradeReceiptAppendsAsync(db, present, state.Phase == MySqlStoragePhase.Preparing, token);
            present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
            var preRaidDefinitions=definitions.Where(table=>table!=MySqlSchemaDefinition.RentalBalance
                &&table!=MySqlSchemaDefinition.ReceiptArchive&&table!=MySqlSchemaDefinition.QuickChat&&table!=MySqlSchemaDefinition.AssetIdentityLookup&&table!=MySqlSchemaDefinition.MailboxRows
                &&table!=MySqlSchemaDefinition.InventoryAudit&&table!=MySqlSchemaDefinition.Client110Options&&table!=MySqlSchemaDefinition.Client110Keys&&table!=MySqlSchemaDefinition.RaidCharacterIdentities&&!MySqlSchemaDefinition.AuctionIndexTables.Contains(table)&&!MySqlSchemaDefinition.Format5Tables.Contains(table)&&!MySqlSchemaDefinition.RaidTables.Any(raid=>raid.Name==table.Name)).ToArray();
            await UpgradeReceiptDigestsAsync(db, present, preRaidDefinitions, state.Phase == MySqlStoragePhase.Preparing, token);
            await UpgradeReceiptGenerationsAsync(db, present, preRaidDefinitions, state.Phase == MySqlStoragePhase.Preparing, token);
            present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
            await UpgradeRaidLedgersAsync(db,present,marked,state.Phase==MySqlStoragePhase.Preparing,activeCloudOnly,token);
            var rental=MySqlSchemaDefinition.RentalBalance;
            if(!present.ContainsKey(rental.Name)&&activeCloudOnly)
            {
                using var version=db.CreateCommand();
                version.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
                if(Convert.ToInt32(await version.ExecuteScalarAsync(token))!=1)
                    throw new InvalidDataException("The marked rental balance table is missing; restore the account balances.");
                await ExecuteAsync(db,rental.CreateSql,token);
            }
            present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
            await UpgradeReceiptArchiveAsync(db, present, state.Phase == MySqlStoragePhase.Preparing, token);
            present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
            var earlierDefinitions = present.ContainsKey(MySqlSchemaDefinition.RaidCharacterIdentities.Name)
                ? definitions : MySqlSchemaDefinition.BeforeRaidCharacterIdentities(definitions);
            var beforeClient110Options=earlierDefinitions.Where(table=>table!=MySqlSchemaDefinition.Client110Options&&table!=MySqlSchemaDefinition.Client110Keys).ToArray();
            var beforeAudit=beforeClient110Options.Where(table=>table!=MySqlSchemaDefinition.InventoryAudit).ToArray();
            var beforeAuction=beforeAudit.Except(MySqlSchemaDefinition.AuctionIndexTables).ToArray();
            var identityDefinitions=beforeAuction.Where(t=>t!=MySqlSchemaDefinition.MailboxRows).ToArray();
            var format5Definitions=identityDefinitions.Where(t=>t!=MySqlSchemaDefinition.AssetIdentityLookup).ToArray();
            await UpgradeQuickChatAsync(db,present,format5Definitions.Except(MySqlSchemaDefinition.Format5Tables).ToArray(),state.Phase,activeCloudOnly,token);
            present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
            await UpgradeFormat5Async(db,present,format5Definitions,state.Phase,activeCloudOnly,token);
            present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
            await UpgradeAssetIdentityLookupAsync(db,present,identityDefinitions,state.Phase,activeCloudOnly,token);
            present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
            await UpgradeMailboxRowsAsync(db,present,identityDefinitions,state.Phase,activeCloudOnly,token);
            present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
            await UpgradeAuctionIndexesAsync(db,present,beforeAuction,state.Phase,activeCloudOnly,token);
            present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
            await UpgradeInventoryAuditAsync(db,present,beforeAudit,state.Phase,activeCloudOnly,token);
            present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
            await UpgradeClient110OptionsAsync(db,present,beforeClient110Options,state.Phase,activeCloudOnly,token);
            await UpgradeRaidCharacterIdentitiesAsync(db, present, marked, state.Phase == MySqlStoragePhase.Preparing, token);
            present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
            var keys=MySqlSchemaDefinition.Client110Keys;
            if(state.Phase!=MySqlStoragePhase.Preparing && marked<16)
            {
                foreach(var definition in definitions.Where(d=>d!=keys))
                    await MySqlSchemaValidator.ValidateTableAsync(db,definition,token);
                if(!present.ContainsKey(keys.Name))
                    await ExecuteAsync(db,keys.CreateSql,token);
                await MySqlSchemaValidator.ValidateTableAsync(db,keys,token);
                using var rows=new MySqlCommand("SELECT EXISTS(SELECT 1 FROM local_account_client110_keys)",db);
                if(Convert.ToInt32(await rows.ExecuteScalarAsync(token))!=0)
                    throw new InvalidDataException("The unfinished character hotkey migration contains data");
            }
        }

        foreach (var table in definitions)
        {
            if (!present.ContainsKey(table.Name) && state.Phase == MySqlStoragePhase.Preparing)
                await ExecuteAsync(db, table.CreateSql, token);
            // Existing definitions are rechecked before advancing a previously interrupted step.
            await MySqlSchemaValidator.ValidateTableAsync(db, table, token);
        }
        if (ordered.Contains("local-entry"))
        {
            await RequireGuildSequenceAsync(db,state.Phase==MySqlStoragePhase.Preparing,token);
            await EnsureFateExchangeGuardsAsync(db, createMissing: state.Phase == MySqlStoragePhase.Preparing, token);
            await EnsureReceiptGenerationGuardsAsync(db, createMissing: state.Phase == MySqlStoragePhase.Preparing, token);
            await ValidateReceiptGenerationRowsAsync(db, token);
            await EnsureAssetIdentityGuardsAsync(db,createMissing:state.Phase==MySqlStoragePhase.Preparing,token);
            using var version=db.CreateCommand();
            version.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
            bool upgrading=Convert.ToInt32(await version.ExecuteScalarAsync(token))<8;
            await EnsureMailIdentityGuardsAsync(db,state.Phase==MySqlStoragePhase.Preparing||upgrading,token);
            if(upgrading)await RebuildMailIdentityLookupAsync(db,token);
            await EnsureRaidCharacterIdentityGuardAsync(db,
                createMissing: state.Phase == MySqlStoragePhase.Preparing || await ReadFormatVersionAsync(db, token) < 11, token);
        }
        // Publish the new format only after the whole schema has been verified.
        if(ordered.Contains("local-entry"))
        {
            await PublishAuctionFormatAsync(db,token);
            await ExecuteAsync(db,"UPDATE s9a1_storage_state SET format_version=9 WHERE singleton=1 AND format_version=8",token);
            await ExecuteAsync(db,"UPDATE s9a1_storage_state SET format_version=10 WHERE singleton=1 AND format_version=9",token);
            await ExecuteAsync(db,"UPDATE s9a1_storage_state SET format_version=11 WHERE singleton=1 AND format_version=10",token);
            await ExecuteAsync(db,"UPDATE s9a1_storage_state SET format_version=12 WHERE singleton=1 AND format_version=11",token);
            await ExecuteAsync(db,"UPDATE s9a1_storage_state SET format_version=13 WHERE singleton=1 AND format_version=12",token);
            await ExecuteAsync(db,"UPDATE s9a1_storage_state SET format_version=14 WHERE singleton=1 AND format_version=13",token);
            await ExecuteAsync(db,"UPDATE s9a1_storage_state SET format_version=15 WHERE singleton=1 AND format_version=14",token);
            await ExecuteAsync(db,"UPDATE s9a1_storage_state SET format_version=16 WHERE singleton=1 AND format_version=15",token);
        }
        if (state.Phase != MySqlStoragePhase.Preparing)
            return state;

        using var complete = db.CreateCommand();
        complete.CommandText = """
            UPDATE s9a1_storage_state SET phase='SchemaReady'
            WHERE singleton=1 AND phase='Preparing' AND write_admission_opened=0
            """;
        if (await complete.ExecuteNonQueryAsync(token) != 1)
            throw new InvalidDataException("MySQL preparation state changed before schema validation completed.");
        return state with { Phase = MySqlStoragePhase.SchemaReady };
    }

    private static async Task UpgradeReceiptArchiveAsync(MySqlConnection db,
        IReadOnlyDictionary<string, (string Type, string? Engine)> present, bool preparing, CancellationToken token)
    {
        var table=MySqlSchemaDefinition.ReceiptArchive;
        if(present.ContainsKey(table.Name))
        {
            await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
            return;
        }
        if(preparing)return;
        using var version=db.CreateCommand();
        version.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
        int marked=Convert.ToInt32(await version.ExecuteScalarAsync(token));
        if(marked>=3)
            throw new InvalidDataException("The marked receipt archive is missing; restore the archived blocks.");
        await ExecuteAsync(db,table.CreateSql,token);
        await MySqlSchemaValidator.ValidateTableAsync(db,table,token);
    }

    internal static async Task ValidateBusinessTablesAsync(
        MySqlConnection db, string manifest, CancellationToken token, bool validateFateExchangeGuards = true)
    {
        string[] ordered = OrderModules(manifest.Split(','));
        if (manifest != string.Join(',', ordered))
            throw new InvalidDataException("The MySQL module manifest is not in its published order.");
        var definitions = ordered.SelectMany(MySqlSchemaDefinition.ForModule).Prepend(ImportLedgerTable).ToArray();
        if (ordered.Any(module => MySqlSchemaDefinition.ForModule(module).Count == 0))
            throw new InvalidDataException("The MySQL module manifest is not supported by this build.");
        var present = await MySqlSchemaValidator.ReadTablesAsync(db, token);
        if(ordered.Contains("local-entry"))
        {
            using var version=db.CreateCommand();version.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
            if(Convert.ToInt32(await version.ExecuteScalarAsync(token))<FormatVersion)
                throw new InvalidDataException("The recognized older schema requires explicit account schema maintenance before this writer can start.");
        }
        if (present.Count != definitions.Length + 1 || !present.ContainsKey(StateTable.Name))
            throw new InvalidDataException("The MySQL schema has missing or unexpected objects.");
        foreach (var table in definitions)
            await MySqlSchemaValidator.ValidateTableAsync(db, table, token);
        if(ordered.Contains("local-entry"))await MySqlAuctionIndex.VerifyAsync(db,null,token);
        if (validateFateExchangeGuards && ordered.Contains("local-entry"))
        {
            await RequireGuildSequenceAsync(db,false,token);
            await EnsureFateExchangeGuardsAsync(db, createMissing: false, token);
            await EnsureReceiptGenerationGuardsAsync(db, createMissing: false, token);
            await ValidateReceiptGenerationRowsAsync(db, token);
            await EnsureAssetIdentityGuardsAsync(db,false,token);
            await EnsureMailIdentityGuardsAsync(db,false,token);
            await EnsureRaidCharacterIdentityGuardAsync(db, createMissing: false, token);
        }
    }

    internal static string LockName(MySqlConnectionFactory factory)
    {
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(factory.Database));
        // MySQL lock names are limited to 64 characters and scoped to one server.
        return "s9a1:" + Convert.ToHexString(digest)[..59];
    }

    internal static async Task AcquireMaintenanceLockAsync(MySqlConnection db, string name, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.CommandText = "SELECT GET_LOCK(@name,0)";
        command.Parameters.AddWithValue("@name", name);
        if (Convert.ToInt32(await command.ExecuteScalarAsync(token)) != 1)
            throw new InvalidOperationException("Another process holds the S9A1 MySQL schema or writer lock.");
    }

    internal static async Task<MySqlStorageState?> ReadStateAsync(
        MySqlConnection db, MySqlTransaction? transaction, string lockClause, CancellationToken token)
        => (await ReadStateWithLockHolderAsync(db, transaction, lockClause, lockName: null, token)).State;

    internal static async Task<(MySqlStorageState? State, object? LockHolder)> ReadStateWithLockHolderAsync(
        MySqlConnection db, MySqlTransaction? transaction, string lockClause, string? lockName, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        string lockSelect = lockName is null ? "" : ",IS_USED_LOCK(@lockName)";
        command.CommandText = $"""
            SELECT format_version,database_id,modules,phase,writer_generation,
                   writer_connection,write_admission_opened{lockSelect}
            FROM s9a1_storage_state WHERE singleton=1
            """ + lockClause;
        if (lockName is not null)
            command.Parameters.AddWithValue("@lockName", lockName);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            return (null, null);
        string phaseName = reader.GetString(3);
        if (reader.GetInt32(0) is <1 or >FormatVersion ||
            !Enum.TryParse(phaseName, out MySqlStoragePhase phase) || !Enum.IsDefined(phase) || phase.ToString() != phaseName)
            throw new InvalidDataException("The MySQL storage baseline or lifecycle state is unsupported.");
        Guid id = new(reader.GetFieldValue<byte[]>(1));
        bool writeAdmissionOpened = reader.GetInt32(6) == 1;
        if (id == Guid.Empty || writeAdmissionOpened != (phase == MySqlStoragePhase.Active))
            throw new InvalidDataException("The MySQL storage identity or activation state is invalid.");
        object? holder = lockName is null ? null : (reader.IsDBNull(7) ? null : reader.GetValue(7));
        return (new(id, reader.GetString(2), phase, reader.GetInt64(4),
            reader.IsDBNull(5) ? null : reader.GetUInt64(5), writeAdmissionOpened), holder);
    }

    private static async Task CreatePreparationRecordAsync(MySqlConnection db, string manifest, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO s9a1_storage_state
                (singleton,format_version,database_id,modules,phase,writer_generation,write_admission_opened)
            VALUES (1,@version,@id,@modules,'Preparing',0,0)
            """;
        command.Parameters.AddWithValue("@version", manifest.Split(',').Contains("local-entry")?FormatVersion:1);
        command.Parameters.AddWithValue("@id", Guid.NewGuid().ToByteArray());
        command.Parameters.AddWithValue("@modules", manifest);
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task ExecuteAsync(MySqlConnection db, string sql, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }

    private static string[] OrderModules(IReadOnlyCollection<string> modules)
    {
        var requested = modules.ToHashSet(StringComparer.Ordinal);
        string[] ordered = ModuleOrder.Where(requested.Contains).ToArray();
        if (requested.Count != modules.Count || ordered.Length != requested.Count ||
            !requested.Contains("foundation") ||
            (requested.Contains("adjustment") && !requested.Contains("counter")) ||
            (requested.Contains(CloudAccountSchema.Module) && !requested.Contains("local-entry")))
            throw new ArgumentException("The MySQL schema module set is invalid.", nameof(modules));
        return ordered;
    }
}
