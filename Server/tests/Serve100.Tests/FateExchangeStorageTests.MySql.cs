using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class FateExchangeStorageTests
{
    public static IEnumerable<(string, Func<Task>)> MySqlCases()
    {
        yield return ("MySQL Fate exchange preserves account quotas, grant identity and dual revisions across cold reads", Purchases);
        yield return ("MySQL Fate exchange rolls back character, account, debit, reward and receipt write faults", WriteFailures);
        yield return ("MySQL Fate exchange rejects hidden history written inside the prepared transaction", HiddenHistory);
        yield return ("MySQL Fate exchange rolls back a lost prepared connection and surfaces the commit error", CommitDisconnect);
        yield return ("MySQL Fate exchange disposal, cancellation, stale shared facts and reconnect preserve atomic purchase", PreparedRollback);
        yield return ("MySQL Fate exchange rejects forged receipt input, results, grants and calendar keys at the SQL boundary", ForgedReceipt);
        yield return ("MySQL Fate exchange rejects updates to a permanent receipt at the SQL boundary",
            () => PermanentReceipt("UPDATE local_fate_exchange_purchases SET purchased=1"));
        yield return ("MySQL Fate exchange rejects deletion of a permanent receipt at the SQL boundary",
            () => PermanentReceipt("DELETE FROM local_fate_exchange_purchases"));
        yield return ("MySQL Fate exchange maintenance replays fresh guards and rejects missing or altered definitions", GuardMetadata);
    }

    private static readonly DateTimeOffset ExchangeNow = new(2026, 10, 14, 7, 0, 0, TimeSpan.FromHours(8));
    private const uint DailyProduct = 490023506;

    internal sealed class MySqlFixture(MySqlTestDatabase database, MySqlWriteLease lease)
        : TransactionFixture<MySqlStateStore>(new(lease)), IAsyncDisposable
    {
        public static async Task<MySqlFixture> Create(LocalItemTemplate? material=null)
        {
            var database = await MySqlTestDatabase.CreateAsync();
            MySqlWriteLease? lease = null;
            try
            {
                lease = await MySqlLocalEntryTests.Activate(database);
                var fixture = new MySqlFixture(database, lease);
                await fixture.Seed(material);
                return fixture;
            }
            catch
            {
                try { if (lease is not null) await lease.DisposeAsync(); }
                finally { await database.DisposeAsync(); }
                throw;
            }
        }

        public string Schema => database.Schema;
        public string DiagnosticPath => Path.Combine(Program.Work, "fate-exchange-" + Schema);
        public MySqlStateStore ReopenStore() => new(lease);
        public Task<MySqlConnection> Open() => database.Factory.OpenAsync(default);
        internal Task ExecuteAsync(string sql) => Execute(this, sql);
        internal Task<string> ReadFactsAsync(bool includeOwner = true) => Durable(this, includeOwner);
        internal async Task AssertWriterAvailableAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var write = await Store.PrepareLoginAsync(Guid.NewGuid(), timeout.Token);
            Check.Equal(2, write.Proposed.Characters.Length);
        }

        public async ValueTask DisposeAsync()
        {
            try { await lease.DisposeAsync(); }
            finally { await database.DisposeAsync(); }
        }
    }

    private static async Task Purchases()
    {
        await using var f = await MySqlFixture.Create();
        await f.Save(LocalAssetsRules.PlanGrant(f.Account, f.Assets, new LocalAssetGrant(Product(DailyProduct), 2, new(0, 0))));
        var before = f.Assets;
        var source = before.Items.Single(i => i.Location == 45);
        var target = before.Items.Single(i => i.Location == 0);
        Check.True(target.Slot is >= 3 and <= 8);
        var planned = f.Plan(DailyProduct, ExchangeNow);
        Check.Equal(Hash, planned.PendingExchange!.ResourceHash);
        Check.Equal(ProductHash, planned.PendingExchange.Offer.Product.ResourceHash);
        Check.Equal(MaterialHash, planned.PendingExchange.Offer.Material.ResourceHash);
        using (var write = await f.Store.PrepareGameplayChangeAsync(f.Account, before, f.Account.Selected!, planned, default))
        {
            Check.True(LocalAssetsRules.MatchesMaterialization(before, planned, write.ProposedAssets));
            Check.Equal(before.Revision + 1, write.ProposedAssets.Revision);
            Check.Equal(before.AccountRevision + 1, write.ProposedAssets.AccountRevision);
            Check.True(write.ProposedAssets.PendingExchange is null);
            Check.Equal(1L, write.ProposedAccount.Exchange.Total);
            var receipt = write.ProposedAssets.Exchange.Latest.Single().Receipt;
            Check.Equal(target.InstanceId, receipt.Grants.Single().InstanceId);
            Check.Equal(write.ProposedAssets.Revision, receipt.Revision);
            Check.Equal(0, write.ProposedAssets.Receipts.Count);
            write.Commit();
            f.Account = write.ProposedAccount;
            f.Assets = write.ProposedAssets;
        }
        Check.Equal(target.InstanceId, f.Assets.Items.Single(i => i.Location == 0).InstanceId);
        Check.Equal(3U, f.Assets.Items.Single(i => i.Location == 0).Count);
        Check.Equal(source.InstanceId, f.Assets.Items.Single(i => i.Location == 45).InstanceId);
        Check.Equal(985U, f.Assets.Items.Single(i => i.Location == 45).Count);

        string durable = await Durable(f);
        for (int i = 0; i < 3; i++)
        {
            var cold = f.ReopenStore();
            var account = await cold.ReadLocalEntryAsync(f.Account.OwnerGuid, f.Account.Epoch, default);
            var assets = await cold.ReadAssetsAsync(account, default);
            Check.Equal(1, LocalFateExchangeRules.Purchased(account.Exchange, DailyProduct, ExchangeNow));
            Check.True(LocalFateExchangeRules.Same(account.Exchange, assets.Exchange));
        }
        Check.Equal(durable, await Durable(f));
        Check.Throws<InvalidDataException>(() => f.Plan(DailyProduct, ExchangeNow));
        await f.Select(1);
        await f.MoveShop(true);
        Check.Equal(1L, f.Assets.Exchange.Total);
        Check.Throws<InvalidDataException>(() => f.Plan(DailyProduct, ExchangeNow));
        await f.Save(f.Plan(DailyProduct, ExchangeNow.AddDays(1)));
        Check.Equal(2L, f.Account.Exchange.Total);
        Check.Equal("20261015", f.Account.Exchange.Latest.Single().PeriodKey);
        Check.Equal(2L, await Number(f, "SELECT COUNT(*) FROM local_fate_exchange_purchases"));
        Check.Equal(1L, await Number(f, "SELECT COUNT(*) FROM local_fate_exchange_purchases WHERE period_key='20261014'"));

        await f.Select(0);
        await f.Save(f.Plan(490023507, ExchangeNow));
        await f.Save(f.Plan(490023507, ExchangeNow.AddDays(1)));
        Check.Equal(4L, f.Account.Exchange.Total);
        Check.Equal(2, f.Account.Exchange.Latest.Length);
        f.Account = MySqlLocalEntryTests.Commit(await f.Store.PrepareSaveAsync(f.Account,
            f.Account with { Selected = null, Phase = LocalEntryPhase.CharacterList }, false, default));
        Check.Equal(4L, f.Account.Exchange.Total);
        var login = MySqlLocalEntryTests.Commit(await f.ReopenStore().PrepareLoginAsync(Guid.NewGuid(), default));
        Check.True(login.Selected is null);
        Check.True(LocalFateExchangeRules.Same(f.Account.Exchange, login.Exchange));
        await AssertNoPreparedConnection(f);
    }

    private static async Task WriteFailures()
    {
        string[] faults =
        [
            "AFTER UPDATE ON local_entry_characters FOR EACH ROW",
            "AFTER UPDATE ON local_entry_accounts FOR EACH ROW",
            "AFTER UPDATE ON local_item_assets FOR EACH ROW",
            "AFTER INSERT ON local_item_assets FOR EACH ROW",
            "AFTER INSERT ON local_fate_exchange_purchases FOR EACH ROW"
        ];
        foreach (string stage in faults)
        {
            await using var f = await MySqlFixture.Create();
            string before = await Durable(f);
            await Execute(f, $"CREATE TRIGGER exchange_fault {stage} SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='exchange fault fixture'");
            var plan = f.Plan(DailyProduct, ExchangeNow.AddDays(1));
            var error = await PrepareFailure<LocalEntryPersistenceException>(f, plan);
            Check.True(error.InnerException is MySqlException { SqlState: "45000" } injected &&
                injected.Message.Contains("exchange fault fixture", StringComparison.Ordinal));
            Check.Equal(before, await Durable(f));
            await Execute(f, "DROP TRIGGER exchange_fault");
            await f.Save(plan);
            Check.Equal(1L, f.Account.Exchange.Total);
        }
    }

    private static async Task HiddenHistory()
    {
        await using var f = await MySqlFixture.Create();
        await f.Save(LocalAssetsRules.PlanGrant(f.Account, f.Assets, new LocalAssetGrant(Product(DailyProduct), 2, new(0, 0))));
        string before = await Durable(f);
        var past = f.Plan(DailyProduct, new DateTimeOffset(2026, 1, 1, 7, 0, 0, TimeSpan.FromHours(8)));
        var materialized = past with { AccountRevision = f.Assets.AccountRevision, Revision = f.Assets.Revision + 1 };
        var history = LocalFateExchangeRules.Materialize(f.Assets, past, materialized).Latest.Single();
        // MySQL forbids a trigger from writing the table that fired it. Inject
        // the extra valid historical row during the preceding material debit.
        await Execute(f, FormattableString.Invariant($"""
            CREATE TRIGGER exchange_hidden AFTER UPDATE ON local_item_assets FOR EACH ROW
            BEGIN
                IF NEW.location=45 THEN
                    INSERT INTO local_fate_exchange_purchases(account,event_id,product_id,period,period_key,purchased,buyer_character_id,
                        account_revision,character_revision,receipt_key,receipt_input_json,receipt_result_json,receipt_grants_json)
                    VALUES ('local',4171,{history.Product},{history.Period},X'{Hex(history.PeriodKey)}',1,{history.Buyer},
                        {history.AccountRevision},{history.Receipt.Revision},X'{Hex(history.Receipt.Key)}',X'{Hex(history.Receipt.Input)}',
                        X'{Hex(history.Receipt.Result)}',X'{Convert.ToHexString(JsonSerializer.SerializeToUtf8Bytes(history.Receipt.Grants))}');
                END IF;
            END
            """));
        await PrepareFailure<InvalidDataException>(f, f.Plan(DailyProduct, ExchangeNow.AddDays(1)));
        Check.Equal(before, await Durable(f));
        Check.Equal(0L, await Number(f, "SELECT COUNT(*) FROM local_fate_exchange_purchases"));
        await Execute(f, "DROP TRIGGER exchange_hidden");
        await f.Save(f.Plan(DailyProduct, ExchangeNow.AddDays(1)));
        Check.Equal(1L, f.Account.Exchange.Total);
    }

    private static async Task CommitDisconnect()
    {
        await using var f = await MySqlFixture.Create();
        string before = await Durable(f);
        // Tag the prepared transaction's exact session with a fixture-specific
        // advisory lock; never select a victim by a process-list guess.
        string name = f.Schema + "_fate_commit";
        await Execute(f, $"""
            CREATE TRIGGER exchange_commit_probe AFTER INSERT ON local_fate_exchange_purchases FOR EACH ROW
            DO GET_LOCK('{name}', 0)
            """);
        using (var write = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!,
            f.Plan(490023504, ExchangeNow), default))
        {
            Check.Equal(1L, write.ProposedAccount.Exchange.Total);
            await using var observer = await f.Open();
            using var command = observer.CreateCommand();
            command.CommandText = "SELECT IS_USED_LOCK(@name)";
            command.Parameters.AddWithValue("@name", name);
            ulong session = Convert.ToUInt64(await command.ExecuteScalarAsync());
            var state = await MySqlSchemaMigrations.ReadStateAsync(observer, null, "", default);
            Check.True(session > 0 && state?.WriterConnection is ulong writer && session != writer && session != (ulong)observer.ServerThread);
            command.Parameters.Clear();
            command.CommandText = FormattableString.Invariant($"KILL CONNECTION {session}");
            await command.ExecuteNonQueryAsync();
            Check.Throws<MySqlException>(write.Commit);
        }
        Check.Equal(before, await Durable(f));
        Check.Equal(0L, await Number(f, "SELECT COUNT(*) FROM local_fate_exchange_purchases"));
        await Execute(f, "DROP TRIGGER exchange_commit_probe");
        await f.Save(f.Plan(490023504, ExchangeNow));
        Check.Equal(1L, f.Account.Exchange.Total);
    }

    private static async Task PreparedRollback()
    {
        await using var f = await MySqlFixture.Create();
        string before = await Durable(f);
        var plan = f.Plan(DailyProduct, ExchangeNow.AddDays(1));
        using (var write = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, plan, default))
            Check.Equal(1L, write.ProposedAssets.Exchange.Total);
        Check.Equal(before, await Durable(f));
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(async () =>
            {
                using var write = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, plan, cancellation.Token);
            });
        }
        using (var cancellation = new CancellationTokenSource())
        {
            using var write = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, plan, cancellation.Token);
            cancellation.Cancel();
            Check.Throws<OperationCanceledException>(write.Commit);
        }
        Check.Equal(before, await Durable(f));
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var write = await f.Store.PrepareAssetsAsync(f.Account, f.Assets, plan, default);
        });
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var write = await f.Store.PrepareSaveAsync(f.Account, f.Account with { Exchange = plan.Exchange }, false, default);
        });
        var oldAccount = f.Account;
        var oldAssets = f.Assets;
        await f.Save(plan);
        Check.Equal(1L, f.Account.Exchange.Total);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
        {
            using var write = await f.Store.PrepareGameplayChangeAsync(oldAccount, oldAssets, oldAccount.Selected!, plan, default);
        });
        f.Account = MySqlLocalEntryTests.Commit(await f.ReopenStore().PrepareLoginAsync(Guid.NewGuid(), default));
        Check.Equal(1L, f.Account.Exchange.Total);
        await f.Select(1);
        Check.Throws<InvalidDataException>(() => f.Plan(DailyProduct, ExchangeNow.AddDays(1)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async () => await f.Store.ReadAssetsAsync(oldAccount, default));
        await AssertNoPreparedConnection(f);
    }

    private static async Task ForgedReceipt()
    {
        await using var f = await MySqlFixture.Create();
        await f.Save(f.Plan(DailyProduct, ExchangeNow));
        string before = await Durable(f);
        var old = f.Account.Exchange.Latest.Single();
        var input = JsonNode.Parse(old.Receipt.Input)!.AsObject();
        var result = JsonNode.Parse(old.Receipt.Result)!.AsObject();
        var grants = JsonSerializer.SerializeToNode(old.Receipt.Grants)!.AsArray();
        input["PeriodKey"] = "20261015";
        input["PlannedAt"] = ExchangeNow.AddDays(1).ToUnixTimeSeconds();
        string validInput = input.ToJsonString();
        string validResult = result.ToJsonString();
        string validGrants = grants.ToJsonString();
        result["Template"]!["ResourceHash"] = new string('D', 64);
        await Reject("ck_fate_result", validInput, result.ToJsonString(), validGrants);
        input["Request"]!["Template"] = 490023507;
        await Reject("ck_fate_input", input.ToJsonString(), validResult, validGrants);
        input["Request"]!["Template"] = DailyProduct;
        input["ResourceHash"] = "invalid-hash";
        await Reject("ck_fate_input", input.ToJsonString(), validResult, validGrants);
        grants[0]!["InstanceId"] = Guid.Empty.ToString("D");
        await Reject("ck_fate_grants", validInput, validResult, grants.ToJsonString());
        input = JsonNode.Parse(validInput)!.AsObject();
        input["PeriodKey"] = "20260230";
        await Reject("ck_fate_date", input.ToJsonString(), validResult, validGrants, "20260230");
        Check.Equal(before, await Durable(f));

        async Task Reject(string constraint, string inputJson, string resultJson, string grantJson, string date = "20261015")
        {
            await using var db = await f.Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                INSERT INTO local_fate_exchange_purchases(account,event_id,product_id,period,period_key,purchased,buyer_character_id,
                    account_revision,character_revision,receipt_key,receipt_input_json,receipt_result_json,receipt_grants_json)
                VALUES ('local',4171,@product,@period,@date,1,@buyer,@accountRevision,@characterRevision,@key,@input,@result,@grants)
                """;
            command.Parameters.AddWithValue("@product", old.Product);
            command.Parameters.AddWithValue("@period", old.Period);
            command.Parameters.AddWithValue("@date", date);
            command.Parameters.AddWithValue("@buyer", old.Buyer);
            command.Parameters.AddWithValue("@accountRevision", old.AccountRevision + 1);
            command.Parameters.AddWithValue("@characterRevision", old.Receipt.Revision);
            command.Parameters.AddWithValue("@key", FormattableString.Invariant($"fate-exchange:4171:{old.Product}:{old.Period}:{date}"));
            command.Parameters.AddWithValue("@input", Encoding.UTF8.GetBytes(inputJson));
            command.Parameters.AddWithValue("@result", Encoding.UTF8.GetBytes(resultJson));
            command.Parameters.AddWithValue("@grants", Encoding.UTF8.GetBytes(grantJson));
            try { await command.ExecuteNonQueryAsync(); }
            catch (MySqlException error)
            {
                Check.Equal(3819, error.Number);
                Check.True(error.Message.Contains(constraint, StringComparison.Ordinal));
                return;
            }
            throw new InvalidOperationException("The Fate Exchange SQL guard accepted a forged receipt.");
        }
    }

    private static async Task PermanentReceipt(string mutation)
    {
        await using var f = await MySqlFixture.Create();
        await f.Save(f.Plan(DailyProduct, ExchangeNow));
        string before = await Durable(f);
        await Check.ThrowsAsync<MySqlException>(() => Execute(f, mutation));
        Check.Equal(before, await Durable(f));
    }

    private static async Task GuardMetadata()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        string[] modules = ["foundation", "local-entry"];
        var ready = await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, modules, default);
        Check.Equal(ready, await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, modules, default, ready.DatabaseId));

        await using var db = await fixture.Factory.OpenAsync(default);
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, ready.Modules, default);
        using var command = db.CreateCommand();
        command.CommandText = """
            DROP TRIGGER next_fate_exchange_no_update;
            CREATE TRIGGER next_fate_exchange_no_update BEFORE UPDATE ON local_fate_exchange_purchases FOR EACH ROW DO 1
            """;
        await command.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaMigrations.ValidateBusinessTablesAsync(db, ready.Modules, default));
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaMigrations.PrepareAsync(fixture.Factory, modules, default, ready.DatabaseId));
        command.CommandText = "DROP TRIGGER next_fate_exchange_no_update";
        await command.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<InvalidDataException>(() => MySqlSchemaMigrations.PrepareAsync(fixture.Factory, modules, default, ready.DatabaseId));

        // A stopped preparation can create a missing guard before publishing
        // SchemaReady. A completed target cannot silently repair guard drift.
        command.CommandText = "UPDATE s9a1_storage_state SET phase='Preparing' WHERE singleton=1";
        await command.ExecuteNonQueryAsync();
        Check.Equal(ready, await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, modules, default, ready.DatabaseId));
    }

    private static async Task<T> PrepareFailure<T>(MySqlFixture f, LocalAssetsSnapshot plan) where T : Exception
    {
        try
        {
            using var write = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, plan, default);
        }
        catch (T expected) { return expected; }
        throw new InvalidOperationException("The prepared Fate exchange unexpectedly accepted a fault fixture.");
    }

    private static string Hex(string value) => Convert.ToHexString(Encoding.UTF8.GetBytes(value));

    private static async Task Execute(MySqlFixture f, string sql)
    {
        await using var db = await f.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> Number(MySqlFixture f, string sql)
    {
        await using var db = await f.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task AssertNoPreparedConnection(MySqlFixture f)
    {
        // A second write locks the same account and checks that a prior
        // prepared transaction cannot still hold it after disposal/reconnect.
        using var write = await f.ReopenStore().PrepareLoginAsync(Guid.NewGuid(), default);
        Check.Equal(1, write.Proposed.Characters.Count(c => c.StorageSlot == 0));
    }

    private static async Task<string> Durable(MySqlFixture f, bool includeOwner = true)
    {
        (string Table, string Key)[] rows =
        [
            ("local_entry_accounts", "account"), ("local_entry_characters", "id"),
            ("local_character_receipts", "character_id"), ("local_weapon_assets", "instance_id"),
            ("local_item_assets", "instance_id"), ("local_shared_material_assets", "account,slot"),
            ("local_asset_uid_registry", "uid"), ("local_asset_position_registry", "account,location,slot"),
            ("local_asset_sequences", "name"), ("local_fate_exchange_purchases", "account,account_revision")
        ];
        await using var db = await f.Open();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true);
        var snapshot = new List<string>();
        foreach (var (table, key) in rows)
        {
            using var command = db.CreateCommand();
            command.Transaction = tx;
            command.CommandText = table == "local_entry_accounts" && !includeOwner
                ? "SELECT asset_revision,cera,cargo_capacity FROM local_entry_accounts ORDER BY account"
                : $"SELECT * FROM {table} ORDER BY {key}";
            await using var reader = await command.ExecuteReaderAsync();
            snapshot.Add(table);
            while (await reader.ReadAsync())
            {
                object[] fields = new object[reader.FieldCount];
                reader.GetValues(fields);
                snapshot.Add(JsonSerializer.Serialize(fields.Select(field => field is DBNull ? null : field)));
            }
        }
        await tx.CommitAsync();
        return string.Join('\n', snapshot);
    }
}
