using System.Diagnostics;
using System.Text.Json;
using MySqlConnector;
using Serve100.Host;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlSchemaLifecycleTests
{
    internal const string DdlPrefixesCase="MySQL every committed DDL prefix resumes with closed admission and preserves another schema";
    internal static readonly TimeSpan DdlPrefixesDeadline=TimeSpan.FromMinutes(3);
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        foreach(var test in MySqlQuickChatSchemaTests.Cases())yield return test;
        yield return ("MySQL schema preparation resumes a partial migration without opening writes", ResumePreparing);
        yield return ("MySQL schema preparation rejects an unowned schema and a changed protected table", RefuseUnknown);
        yield return ("MySQL inventory audit upgrades format 8 explicitly and rejects a missing marked table", UpgradeInventoryAudit);
        yield return ("MySQL account material inventory upgrades format 14 and resumes each constraint", UpgradeAccountMaterials);
        yield return ("MySQL 110CN hotkey format 15 upgrade preserves account keys and requires maintenance", UpgradeCharacterHotkeys);
        yield return ("MySQL writer lock and generation prevent an old writer from committing after losing ownership", WriterFence);
        yield return (DdlPrefixesCase, ResumeEveryDdlPrefix);
        yield return ("MySQL closed incomplete and unsupported lifecycle facts cannot acquire a writer", RefuseInvalidLifecycle);
        yield return ("MySQL killed dedicated holder fences an in-flight transaction before serialized takeover", KilledHolderTakeover);
    }

    private static async Task UpgradeCharacterHotkeys()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        var modules = CloudAccountSchema.Manifest.Split(',');
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var initial = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, modules, token);
        await using var db = await fixture.Factory.OpenAsync(token);
        await Execute(db, """
            INSERT INTO local_entry_accounts(account,phase,cera,game_options,hotkeys) VALUES('cloud:17',5,987,X'',X'1BFF');
            DROP TABLE local_account_client110_keys;
            UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,format_version=15;
            """, token);
        await Check.ThrowsAsync<InvalidDataException>(() =>
            MySqlSchemaMigrations.PrepareAsync(fixture.Factory, modules, token, initial.DatabaseId));
        // Exercise an older installation with SQL line endings opposite to this build.
        using var query = new MySqlCommand("""
            SELECT ACTION_STATEMENT FROM information_schema.TRIGGERS
            WHERE TRIGGER_SCHEMA=DATABASE() AND TRIGGER_NAME='next_mail_identity_insert'
            """, db);
        string original = (string)(await query.ExecuteScalarAsync(token))!;
        string other = original.Contains("\r\n", StringComparison.Ordinal)
            ? original.Replace("\r\n", "\n", StringComparison.Ordinal)
            : original.Replace("\n", "\r\n", StringComparison.Ordinal);
        Check.True(other != original);
        Task ReplaceGuard(string body) => Execute(db, $"""
            DROP TRIGGER next_mail_identity_insert;
            CREATE TRIGGER next_mail_identity_insert AFTER INSERT ON local_character_mail_rows FOR EACH ROW {body}
            """, token);
        await ReplaceGuard(other);
        Check.Equal(other, (string)(await query.ExecuteScalarAsync(token))!);
        var upgraded = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, modules, token, initial.DatabaseId, activeCloudOnly: true);
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, upgraded.Modules, token);
        using var check = new MySqlCommand("""
            SELECT CONCAT(format_version, '/', (SELECT HEX(hotkeys) FROM local_entry_accounts WHERE account='cloud:17'),
                '/', (SELECT COUNT(*) FROM local_account_client110_keys)) FROM s9a1_storage_state
            """, db);
        Check.Equal("16/1BFF/0", Convert.ToString(await check.ExecuteScalarAsync(token)));
        await ReplaceGuard(other.Replace("4294967295", "4294967294", StringComparison.Ordinal));
        await Check.ThrowsAsync<InvalidDataException>(() =>
            MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, upgraded.Modules, token));
        await ReplaceGuard(original);
        // A marked schema may already have overrides. Never repair a missing table by erasing them.
        await Execute(db, "DROP TABLE local_account_client110_keys", token);
        await Check.ThrowsAsync<InvalidDataException>(() =>
            MySqlSchemaMigrations.PrepareAsync(fixture.Factory, modules, token, initial.DatabaseId, activeCloudOnly: true));
    }

    private static async Task UpgradeAccountMaterials()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token=deadline.Token;
        var modules=CloudAccountSchema.Manifest.Split(',');
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        var initial=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,modules,token);
        await using var db=await fixture.Factory.OpenAsync(token);
        await Execute(db,"INSERT INTO local_entry_accounts(account,phase,cera,game_options,hotkeys) VALUES('cloud:17',5,987,X'',X'')",token);
        var checks=new[]{("local_item_assets","local_item_assets_chk_11"),("local_asset_position_registry","local_asset_position_registry_chk_2")};
        for(int remaining=2;remaining>=1;remaining--)
        {
            foreach(var (table,name) in checks.TakeLast(remaining))
            {
                var previous=MySqlSchemaDefinition.BeforeAccountMaterials.Single(t=>t.Name==table);
                string expression=MySqlSchemaDefinition.AccountMaterialCheck(previous,name);
                await Execute(db,$"ALTER TABLE `{table}` DROP CHECK `{name}`, ADD CONSTRAINT `{name}` CHECK ({expression})",token);
            }
            await Execute(db,"UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,format_version=14",token);
            await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(fixture.Factory,modules,token,initial.DatabaseId));
            var upgraded=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,modules,token,initial.DatabaseId,activeCloudOnly:true);
            await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,upgraded.Modules,token);
            using var version=new MySqlCommand("SELECT format_version FROM s9a1_storage_state",db);
            Check.Equal(MySqlSchemaMigrations.FormatVersion,Convert.ToInt32(await version.ExecuteScalarAsync(token)));
        }
        await Execute(db,"INSERT INTO local_asset_position_registry VALUES('cloud:17',44,63)",token);
        await Check.ThrowsAsync<MySqlException>(()=>Execute(db,"INSERT INTO local_asset_position_registry VALUES('cloud:17',44,64)",token));
        const string item="""
            INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
            VALUES('cloud:17',NULL,REPLACE(UUID(),'-',''),JSON_OBJECT('Kind',2,'TemplateId',@id,'AccountMaterialInventory',true),220,44,@slot,'{}',REPEAT(CHAR(0),119),X'')
            """;
        async Task Insert(int id,int slot)
        {
            using var q=new MySqlCommand(item,db);
            q.Parameters.AddWithValue("@id",id);q.Parameters.AddWithValue("@slot",slot);
            await q.ExecuteNonQueryAsync(token);
        }
        await Insert(10341835,24);await Insert(10341836,63);
        await Check.ThrowsAsync<MySqlException>(()=>Insert(10341835,23));
        await Check.ThrowsAsync<MySqlException>(()=>Insert(10341836,64));
        await Check.ThrowsAsync<MySqlException>(()=>Insert(10341837,25));
    }

    private static async Task UpgradeInventoryAudit()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token=deadline.Token;
        string[] modules=["foundation","local-entry"];
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        var initial=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,modules,token);
        await using var db=await fixture.Factory.OpenAsync(token);
        await Execute(db,"""
            INSERT INTO local_entry_accounts(account,phase,cera,game_options,hotkeys) VALUES('cloud:17',5,987,X'',X'');
            DROP TABLE local_inventory_audit;
            UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,writer_generation=17,format_version=8;
            """,token);
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(fixture.Factory,modules,token,initial.DatabaseId));
        var upgraded=await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,modules,token,initial.DatabaseId,activeCloudOnly:true);
        Check.Equal(17L,upgraded.WriterGeneration);
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,upgraded.Modules,token);
        using(var query=new MySqlCommand("""
            SELECT format_version,(SELECT COUNT(*) FROM local_inventory_audit),
                (SELECT cera FROM local_entry_accounts WHERE account='cloud:17') FROM s9a1_storage_state
            """,db))
        await using(var row=await query.ExecuteReaderAsync(token))
        {
            Check.True(await row.ReadAsync(token));
            Check.Equal(MySqlSchemaMigrations.FormatVersion,row.GetInt32(0));Check.Equal(0L,row.GetInt64(1));Check.Equal(987L,row.GetInt64(2));
        }
        await Execute(db,"UPDATE s9a1_storage_state SET format_version=8",token);
        Check.Equal(upgraded,await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,modules,token,initial.DatabaseId,activeCloudOnly:true));
        await Execute(db,"DROP TABLE local_inventory_audit",token);
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(fixture.Factory,modules,token,initial.DatabaseId,activeCloudOnly:true));
    }

    private static async Task ResumeEveryDdlPrefix()
    {
        using var deadline = new CancellationTokenSource(DdlPrefixesDeadline);
        var token = deadline.Token;
        string[] modules = ["foundation", "counter", "adjustment", "local-entry"];
        string manifest = string.Join(',', modules);
        var tables = modules.SelectMany(MySqlSchemaDefinition.ForModule)
            .Prepend(MySqlSchemaMigrations.ImportLedgerTable).ToArray();
        string[] guards =
        [
            "CREATE TRIGGER next_fate_exchange_no_update BEFORE UPDATE ON local_fate_exchange_purchases FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Account exchange receipts are immutable'",
            "CREATE TRIGGER next_fate_exchange_no_delete BEFORE DELETE ON local_fate_exchange_purchases FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Account exchange receipts are permanent'"
        ];
        await using var untouched = await MySqlTestDatabase.CreateAsync(token);
        await using var witness = await untouched.Factory.OpenAsync(token);
        await Execute(witness, "CREATE TABLE external_witness(id INT PRIMARY KEY, payload VARBINARY(8)) ENGINE=InnoDB; INSERT INTO external_witness VALUES(1,X'00FF1020')", token);

        // DDL is already committed at each boundary. Reproduce that catalog on
        // the server instead of treating a multi-statement migration as atomic.
        for (int prefix = 0; prefix <= tables.Length + guards.Length + 2; prefix++)
        {
            await using var fixture = await MySqlTestDatabase.CreateAsync(token);
            await using var db = await fixture.Factory.OpenAsync(token);
            Guid id = Guid.NewGuid();
            if (prefix >= 1)
                await Execute(db, MySqlSchemaMigrations.StateTable.CreateSql, token);
            if (prefix >= 2)
            {
                using var preparation = db.CreateCommand();
                preparation.CommandText = """
                    INSERT INTO s9a1_storage_state(singleton,format_version,database_id,modules,phase,writer_generation,write_admission_opened)
                    VALUES(1,1,@id,@modules,'Preparing',0,0)
                    """;
                preparation.Parameters.AddWithValue("@id", id.ToByteArray());
                preparation.Parameters.AddWithValue("@modules", manifest);
                await preparation.ExecuteNonQueryAsync(token);
            }
            foreach (var table in tables.Take(Math.Max(0, prefix - 2)))
                await Execute(db, table.CreateSql, token);
            foreach (string guard in guards.Take(Math.Max(0, prefix - 2 - tables.Length)))
                await Execute(db, guard, token);

            int tableCount = Math.Min(1, prefix) + Math.Clamp(prefix - 2, 0, tables.Length);
            Check.Equal(tableCount, (await MySqlSchemaValidator.ReadTablesAsync(db, token)).Count);
            await Check.ThrowsAsync<Exception>(async () =>
            {
                await using var unexpected = await MySqlWriteLease.AcquireAsync(fixture.Factory, id, token);
            });
            Check.Equal(tableCount, (await MySqlSchemaValidator.ReadTablesAsync(db, token)).Count);

            var resumed = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, modules, token);
            if (prefix >= 2)
                Check.Equal(id, resumed.DatabaseId);
            Check.Equal(manifest, resumed.Modules);
            Check.Equal(MySqlStoragePhase.SchemaReady, resumed.Phase);
            Check.True(!resumed.WriteAdmissionOpened && resumed.WriterConnection is null && resumed.WriterGeneration == 0);
            Check.Equal(tables.Length + 1, (await MySqlSchemaValidator.ReadTablesAsync(db, token)).Count);
            await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, manifest, token);
            Check.Equal(resumed, await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, modules, token));
            using var unchanged = witness.CreateCommand();
            unchanged.CommandText = "SELECT HEX(payload) FROM external_witness WHERE id=1";
            Check.Equal("00FF1020", (string?)await unchanged.ExecuteScalarAsync(token));
        }
    }

    private static async Task RefuseInvalidLifecycle()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var initial = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation"], token);
        await using var db = await fixture.Factory.OpenAsync(token);
        foreach (string phase in new[] { "SchemaReady", "Preparing", "Validated", "Failed" })
        {
            await Execute(db, $"UPDATE s9a1_storage_state SET phase='{phase}' WHERE singleton=1", token);
            await Check.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await using var unexpected = await MySqlWriteLease.AcquireAsync(fixture.Factory, initial.DatabaseId, token);
            });
            if (phase == "SchemaReady")
                await RejectHost("has not been activated");
        }
        await Execute(db, "UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1,format_version=2147483647 WHERE singleton=1", token);
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            await using var unexpected = await MySqlWriteLease.AcquireAsync(fixture.Factory, initial.DatabaseId, token);
        });
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation"], token));
        await RejectHost("baseline or lifecycle state is unsupported");
        await Execute(db, "UPDATE s9a1_storage_state SET format_version=1,modules='foundation,unknown' WHERE singleton=1", token);
        await Check.ThrowsAsync<ArgumentException>(async () =>
        {
            await using var unexpected = await MySqlWriteLease.AcquireAsync(fixture.Factory, initial.DatabaseId, token);
        });
        await Execute(db, "UPDATE s9a1_storage_state SET modules='foundation' WHERE singleton=1; DROP TABLE foundation_state", token);
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            await using var unexpected = await MySqlWriteLease.AcquireAsync(fixture.Factory, initial.DatabaseId, token);
        });
        Check.Equal(3, (await MySqlSchemaValidator.ReadTablesAsync(db, token)).Count);
        var unchanged = await MySqlSchemaMigrations.ReadStateAsync(db, null, "", token);
        Check.True(unchanged is { WriterGeneration: 0, WriterConnection: null });
        await RejectHost("missing or unexpected objects");

        async Task RejectHost(string reason)
        {
            string root = Path.Combine(Program.Work, "mysql-lifecycle-host", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "config"));
            const string variable = "S9A1_MYSQL_LIFECYCLE_FIXTURE";
            var (profile, _, _) = await MySqlTestDatabase.LoadProfileAsync(token);
            string configuration = new MySqlConnectionStringBuilder(profile) { Database = fixture.Schema }.ConnectionString;
            using var resource = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Program.Fixtures, "SyntheticPvf.json"), token));
            await File.WriteAllBytesAsync(Path.Combine(root, "synthetic.pvf"),
                Convert.FromHexString(resource.RootElement.GetProperty("RawHex").GetString()!), token);
            await File.WriteAllTextAsync(Path.Combine(root, "config", "server.json"), JsonSerializer.Serialize(new
            {
                Storage = new { Provider = "MySql", MySql = new { Database = fixture.Schema, fixture.Factory.ServerUuid,
                    DatabaseId = initial.DatabaseId, ConnectionStringEnvironmentVariable = variable } },
                Server = new { Address = "127.0.0.1", ChannelPort = 0, GamePort = 0 },
                Resources = new { Pvf = "synthetic.pvf", Probe = resource.RootElement.GetProperty("ResourcePath").GetString() },
                Diagnostics = new { Frames = "runtime/logs/frames.jsonl" },
                Lifecycle = new { StopFile = "runtime/stop.request" }
            }), token);
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
            };
            foreach (string key in start.Environment.Keys.Where(key => key.StartsWith(EffectiveConfiguration.EnvironmentPrefix, StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment[variable] = configuration;
            foreach (string argument in new[] { MySqlHostStartupTests.HostAssemblyPath, "--root", root })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the lifecycle Host fixture.");
            var stdout = process.StandardOutput.ReadToEndAsync(token);
            var stderr = process.StandardError.ReadToEndAsync(token);
            try
            {
                await process.WaitForExitAsync(token);
                string error = await stderr;
                Check.Equal(1, process.ExitCode);
                Check.True(error.Contains(reason, StringComparison.Ordinal), "Host rejected for an unexpected lifecycle reason.");
                Check.True(!error.Contains(configuration, StringComparison.Ordinal));
                Check.True(!(await stdout).Contains(configuration, StringComparison.Ordinal));
                Check.True(!File.Exists(ClientLaunchPreparation.ReadyPath(root)));
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
        }
    }

    private static async Task KilledHolderTakeover()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        var state = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation"], token);
        await using var observer = await fixture.Factory.OpenAsync(token, dedicated: true);
        await Execute(observer, "UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1", token);
        await using var first = await MySqlWriteLease.AcquireAsync(fixture.Factory, state.DatabaseId, token);
        Task<MySqlWriteLease>? pending = null;
        try
        {
            using (var stale = await first.BeginWriteAsync(token))
            {
                await Execute(stale.Connection, "INSERT INTO foundation_key_buckets VALUES(UNHEX(REPEAT('03',32)))", token, stale.Transaction);
                var active = await MySqlSchemaMigrations.ReadStateAsync(observer, null, "", token);
                await Execute(observer, FormattableString.Invariant($"KILL CONNECTION {active!.WriterConnection!.Value}"), token);
                pending = MySqlWriteLease.AcquireAsync(fixture.Factory, state.DatabaseId, token);
                // Observing the exact waiting FOR UPDATE is the causal barrier.
                // The old business transaction still owns its shared state lock.
                await WaitForTakeover(observer, MySqlSchemaMigrations.LockName(fixture.Factory), active.WriterConnection.Value, token);
                Check.True(!pending.IsCompleted);
                Check.Throws<InvalidOperationException>(stale.Commit);
                Check.Throws<InvalidOperationException>(stale.Commit);
            }
            await using var replacement = await pending;
            pending = null;
            Check.Equal(first.Generation + 1, replacement.Generation);
            await Check.ThrowsAsync<InvalidOperationException>(async () =>
            {
                using var unexpected = await first.BeginWriteAsync(token);
            });
            using (var valid = await replacement.BeginWriteAsync(token))
            {
                await Execute(valid.Connection, "INSERT INTO foundation_key_buckets VALUES(UNHEX(REPEAT('04',32)))", token, valid.Transaction);
                valid.Commit();
            }
            using var facts = observer.CreateCommand();
            facts.CommandText = "SELECT COUNT(*),MIN(HEX(key_hash)) FROM foundation_key_buckets";
            await using var rows = await facts.ExecuteReaderAsync(token);
            Check.True(await rows.ReadAsync(token));
            Check.Equal(1L, rows.GetInt64(0));
            Check.Equal(string.Concat(Enumerable.Repeat("04", 32)), rows.GetString(1));
        }
        finally
        {
            if (pending is not null)
            {
                try { await using var cleanup = await pending; }
                catch (Exception) when (token.IsCancellationRequested || pending.IsFaulted) { }
            }
        }
    }

    private static async Task WaitForTakeover(MySqlConnection observer, string lockName, ulong oldHolder, CancellationToken token)
    {
        while (true)
        {
            using var ownership = MySqlWriteTransaction.OwnershipCommand(observer, null, lockName);
            object? owner = await ownership.ExecuteScalarAsync(token);
            ulong holder = owner is null or DBNull ? 0 : Convert.ToUInt64(owner);
            using var command = observer.CreateCommand();
            command.CommandText = "SHOW FULL PROCESSLIST";
            await using (var rows = await command.ExecuteReaderAsync(token))
            {
                while (await rows.ReadAsync(token))
                {
                    if (holder != 0 && holder != oldHolder && rows.GetUInt64(0) == holder &&
                        !rows.IsDBNull(3) && rows.GetString(3) == observer.Database && !rows.IsDBNull(7) &&
                        rows.GetString(7).Contains("FROM s9a1_storage_state WHERE singleton=1 FOR UPDATE", StringComparison.Ordinal))
                        return;
                }
            }
            await Task.Delay(10, token);
        }
    }

    private static async Task Execute(MySqlConnection db, string sql, CancellationToken token, MySqlTransaction? transaction = null)
    {
        using var command = new MySqlCommand(sql, db, transaction);
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task ResumePreparing()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        var first = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation"], default);
        Check.Equal(MySqlStoragePhase.SchemaReady, first.Phase);
        Check.True(first.DatabaseId != Guid.Empty);
        Check.True(!first.WriteAdmissionOpened);

        await using (var db = await fixture.Factory.OpenAsync(default))
        {
            // Simulate interruption after the first protected table was created.
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE s9a1_storage_state SET phase='Preparing' WHERE singleton=1";
            await command.ExecuteNonQueryAsync();
            command.CommandText = "DROP TABLE foundation_state; DROP TABLE s9a1_import_ledger";
            await command.ExecuteNonQueryAsync();
        }

        var recovered = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation"], default);
        Check.Equal(first.DatabaseId, recovered.DatabaseId);
        Check.Equal(MySqlStoragePhase.SchemaReady, recovered.Phase);
        Check.True(!recovered.WriteAdmissionOpened);
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            _ = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation", "counter"], default);
        });
    }

    private static async Task RefuseUnknown()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        await using var db = await fixture.Factory.OpenAsync(default);
        using var command = db.CreateCommand();
        command.CommandText = "CREATE TABLE foreign_owner (id INT PRIMARY KEY) ENGINE=InnoDB";
        await command.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            _ = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation"], default);
        });
        command.CommandText = "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE()";
        Check.Equal(1L, Convert.ToInt64(await command.ExecuteScalarAsync()));

        command.CommandText = "DROP TABLE foreign_owner";
        await command.ExecuteNonQueryAsync();
        _ = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation"], default);
        command.CommandText = "ALTER TABLE foundation_state ADD COLUMN wrong_definition INT";
        await command.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            _ = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation"], default);
        });
        command.CommandText = "ALTER TABLE foundation_state DROP COLUMN wrong_definition";
        await command.ExecuteNonQueryAsync();
        command.CommandText = "ALTER TABLE s9a1_import_ledger ADD COLUMN wrong_definition INT";
        await command.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            _ = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation"], default);
        });
    }

    private static async Task WriterFence()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        var state = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, ["foundation"], default);
        await Check.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var invalid = await MySqlWriteLease.AcquireAsync(fixture.Factory, state.DatabaseId, default);
        });
        await using (var admin = await fixture.Factory.OpenAsync(default))
        {
            // The integration fixture represents a target whose data was already validated.
            using var activate = admin.CreateCommand();
            activate.CommandText = "UPDATE s9a1_storage_state SET phase='Active',write_admission_opened=1 WHERE singleton=1";
            await activate.ExecuteNonQueryAsync();
        }

        await using var first = await MySqlWriteLease.AcquireAsync(fixture.Factory, state.DatabaseId, default);
        await Check.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var second = await MySqlWriteLease.AcquireAsync(fixture.Factory, state.DatabaseId, default);
        });
        using (var stale = await first.BeginWriteAsync(default))
        {
            using var command = stale.Connection.CreateCommand();
            command.Transaction = stale.Transaction;
            command.CommandText = "INSERT INTO foundation_key_buckets VALUES (UNHEX(REPEAT('01',32)))";
            await command.ExecuteNonQueryAsync();
            await first.DisposeAsync();
            Check.Throws<InvalidOperationException>(stale.Commit);
        }
        await Check.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using var invalid = await first.BeginWriteAsync(default);
        });

        await using var replacement = await MySqlWriteLease.AcquireAsync(fixture.Factory, state.DatabaseId, default);
        Check.Equal(first.Generation + 1, replacement.Generation);
        using (var write = await replacement.BeginWriteAsync(default))
        {
            using var command = write.Connection.CreateCommand();
            command.Transaction = write.Transaction;
            command.CommandText = "INSERT INTO foundation_key_buckets VALUES (UNHEX(REPEAT('02',32)))";
            await command.ExecuteNonQueryAsync();
            write.Commit();
        }
        await using var read = await fixture.Factory.OpenAsync(default);
        using var count = read.CreateCommand();
        count.CommandText = "SELECT HEX(key_hash) FROM foundation_key_buckets";
        Check.Equal(string.Concat(Enumerable.Repeat("02", 32)), (string?)await count.ExecuteScalarAsync());
        count.CommandText = "SELECT COUNT(*) FROM foundation_key_buckets";
        Check.Equal(1L, Convert.ToInt64(await count.ExecuteScalarAsync()));
    }
}
