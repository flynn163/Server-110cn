using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalAssetsTests
{
    internal const string SnapshotCommandsCase="MySQL gameplay snapshot batching preserves complete rollback and reduces projection commands";
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL C2053 material change cargo rollback and cold read", Client110ItemsAndGrowthTests.MaterialChangeMySql);
        yield return ("MySQL C2152 Bakal weapon effect rollback and cold read", Client110ItemsAndGrowthTests.WeaponEffectRegistrationMySql);
        yield return ("MySQL scoped death fences progression luck versions and skips bag carry reads", DeathFences);
        yield return ("MySQL scoped pickup fences current capacity wallet health versions and complete bag readback", PickupFences);
        yield return ("MySQL scoped container moves verify SHA2 profile digest row mailbox capacities premium town point and cross-account wear", ContainerMoveScopedFences);
        yield return ("MySQL gold pickup retains worn jade weight rules for the following material pickup", PickupAfterGoldWithJade);
        yield return ("MySQL single-character gameplay reads only selected profile and worn rows before and after mutation", SelectedCharacterSnapshot);
        yield return ("MySQL selected character rejects mismatched worn weapon and equipment owners before reads and writes", WornOwnership);
        yield return (SnapshotCommandsCase, SnapshotCommands);
        yield return ("MySQL global identity reads bound warm foreign profile allocations and detect changed SQL bytes", GlobalProfileCost);
        yield return ("MySQL assets, receipt, wallets and UID rollback together and a stale writer cannot replay them", AtomicGrant);
        yield return ("MySQL bounded asset batches preserve mixed-case keys slot cycles and rollback after a later row fails", BatchedRows);
    }

    private static async Task BatchedRows()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        var store = new MySqlStateStore(lease);
        var account = await MySqlLocalEntryTests.Roster(store, Guid.NewGuid());
        var template = new LocalCharacterTemplate(0, new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)), new string('a',64));
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "批量验证", template, 100, token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single() }, false, token));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,
            "UPDATE local_entry_characters SET bag_expansion=8", token);
        var before = await store.ReadAssetsAsync(account, token);
        var first = new LocalItemTemplate(101, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, new string('b',64));
        var second = first with { TemplateId = 102, FirstBagSlot = 121, LastBagSlot = 176 };
        var plan = LocalAssetsRules.PlanChange(account, before, [],
            [new(first,40,new(0,0)), new(second,40,new(0,0))], new(), preferQuickSlots:false);
        var watch = Stopwatch.StartNew();
        using (var prepared = await store.PrepareGameplayChangeAsync(account, before, account.Selected!, plan, token))
        {
            prepared.Commit();
            account = prepared.ProposedAccount;
            before = prepared.ProposedAssets;
        }
        Console.WriteLine($"Storage batch grant80 prepare+COMMIT ms={watch.Elapsed.TotalMilliseconds:F3}");
        Check.Equal(80, before.Items.Length);
        await MySqlCounterTests.ExecuteAsync(fixture.Factory, "UPDATE local_item_assets SET instance_id=UPPER(instance_id)", token);
        var moved = before with { Items = before.Items.Select(row => row with
        {
            Slot = (ushort)(row.Template.FirstBagSlot + (row.Slot-row.Template.FirstBagSlot+1)%40)
        }).ToImmutableArray() };
        watch.Restart();
        using (var prepared = await store.PrepareAssetsAsync(account, before, moved, token))
        {
            prepared.Commit();
            account = prepared.ProposedAccount;
            before = prepared.ProposedAssets;
        }
        Console.WriteLine($"Storage batch cycle80 prepare+COMMIT ms={watch.Elapsed.TotalMilliseconds:F3}");
        var cold = new MySqlStateStore(lease);
        Check.True(LocalItemRules.SameAssets(before, await cold.ReadAssetsAsync(account, token)));
        await using var db = await fixture.Factory.OpenAsync(token);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM local_item_assets WHERE instance_id<>UPPER(instance_id) OR location=255";
        Check.Equal(0L, Convert.ToInt64(await command.ExecuteScalarAsync(token)));
        command.CommandText = """
            CREATE TRIGGER fail_late_batch BEFORE UPDATE ON local_item_assets FOR EACH ROW
            BEGIN
                IF NEW.location<>255 AND NEW.template_json LIKE '%102%' THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic late batch row failure';
                END IF;
            END
            """;
        await command.ExecuteNonQueryAsync(token);
        var retry = before with { Items = before.Items.Select(row => row with
        {
            Slot = (ushort)(row.Template.FirstBagSlot + (row.Slot-row.Template.FirstBagSlot+1)%40)
        }).ToImmutableArray() };
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async () =>
        {
            using var rejected = await store.PrepareAssetsAsync(account, before, retry, token);
        });
        Check.True(LocalItemRules.SameAssets(before, await cold.ReadAssetsAsync(account, token)));
        command.CommandText = "SELECT COUNT(*) FROM local_item_assets WHERE location=255";
        Check.Equal(0L, Convert.ToInt64(await command.ExecuteScalarAsync(token)));
    }

    private static async Task AtomicGrant()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        var store = new MySqlStateStore(lease);
        var account = await MySqlLocalEntryTests.Roster(store, Guid.NewGuid());
        var template = new LocalCharacterTemplate(0,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty.Add("Hp", 250)), new string('a', 64));
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "领取验证", template, 100, default));
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single() }, false, default));
        var character = account.Selected!;
        var before = await store.ReadAssetsAsync(account, default);
        var seal = new LocalItemTemplate(3051, LocalItemKind.Stackable, 121, 176,
            ushort.MaxValue, uint.MaxValue, 0, 1, ushort.MaxValue, new string('b', 64));
        var plan = LocalAssetMutations.PlanGrant(account, before, [new(seal, 5, new(0, 0))]);
        var receipt = new LocalRewardReceipt("atomic-grant", "{}", "{}");
        plan = plan with
        {
            Cera = before.Cera + 10,
            Gold = before.Gold + 30,
            Receipts = before.Receipts.Add(receipt.Key, receipt)
        };

        await using var db = await fixture.Factory.OpenAsync(default);
        using var sql = db.CreateCommand();
        sql.CommandText = """
            CREATE TRIGGER fail_asset BEFORE INSERT ON local_item_assets FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic late asset write failure'
            """;
        await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async () =>
        {
            using var rejected = await store.PrepareGameplayChangeAsync(account, before, character, plan, default);
        });
        var rolledBack = await store.ReadAssetsAsync(account, default);
        Check.True(LocalItemRules.SameAssets(before, rolledBack));
        sql.CommandText = "SELECT COUNT(*) FROM local_asset_uid_registry";
        Check.Equal(0L, Convert.ToInt64(await sql.ExecuteScalarAsync()));
        sql.CommandText = "DROP TRIGGER fail_asset";
        await sql.ExecuteNonQueryAsync();

        sql.CommandText = """
            CREATE TRIGGER alter_receipt_bytes BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
            SET NEW.receipts_json = CONCAT(NEW.receipts_json, _binary ' ')
            """;
        await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var rejected = await store.PrepareGameplayChangeAsync(account, before, character, plan, default);
        });
        sql.CommandText = "SELECT HEX(receipts_json) FROM local_character_receipts WHERE character_id=1";
        Check.Equal("7B7D", (string)(await sql.ExecuteScalarAsync())!);
        sql.CommandText = "DROP TRIGGER alter_receipt_bytes";
        await sql.ExecuteNonQueryAsync();

        var normalized = plan with
        {
            Receipts = plan.Receipts.SetItem(receipt.Key, receipt with { Input = "\uD800" })
        };
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var rejected = await store.PrepareGameplayChangeAsync(account, before, character, normalized, default);
        });
        Check.True(LocalItemRules.SameAssets(before, await store.ReadAssetsAsync(account, default)));
        sql.CommandText = "SELECT HEX(receipts_json) FROM local_character_receipts WHERE character_id=1";
        Check.Equal("7B7D", (string)(await sql.ExecuteScalarAsync())!);

        LocalAccountSnapshot committed;
        using (var prepared = await store.PrepareGameplayChangeAsync(account, before, character, plan, default))
        {
            var stale = store.PrepareGameplayChangeAsync(account, before, character, plan, default).AsTask();
            prepared.Commit();
            committed = prepared.ProposedAccount;
            await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
            {
                using var rejected = await stale;
            });
        }

        var saved = await store.ReadAssetsAsync(committed, default);
        var item = saved.Items.Single();
        Check.Equal(5U, item.Count);
        Check.Equal(before.Cera + 10, saved.Cera);
        Check.Equal(before.Gold + 30, saved.Gold);
        Check.Equal(before.AccountRevision + 1, saved.AccountRevision);
        Check.Equal(before.Revision + 1, saved.Revision);
        Check.Equal(item.InstanceId, saved.Receipts[receipt.Key].Grants.Single().InstanceId);
        sql.CommandText = "SELECT uid FROM local_asset_uid_registry";
        var persisted = (byte[])(await sql.ExecuteScalarAsync())!;
        Check.Equal(item.InstanceId, new Guid(persisted, bigEndian: true));
    }
}
