using System.Collections.Immutable;
using System.Diagnostics;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlAssetConcurrencyTests
{
    private const string AccountWait = "FROM local_entry_accounts WHERE account='local' FOR UPDATE";

    private static (LocalCharacter Character, LocalAssetsSnapshot Assets) PendingPet(
        LocalAccountSnapshot account, LocalAssetsSnapshot assets, string name, string receiptKey)
    {
        var profile = LocalAssetMutations.PlanSpecialGrant(account.Selected!.Gameplay,
            new LocalSpecialAssetGrant(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet, id: 200),
                new(0, 0), new byte[153].ToImmutableArray(), Pet: new(Guid.Empty, 0, name, 1, 0, 100, 0, 0, 0, 0, 0)));
        var pending = profile.SpecialAssets.Items.Where(p => p.InstanceId == Guid.Empty).ToImmutableArray();
        var character = account.Selected with { Gameplay = profile };
        var receipt = new LocalRewardReceipt(receiptKey, "{\"cost\":5}", "{\"pet\":200}") { SpecialGrants = pending };
        return (character, LocalAssetsRules.PlanChange(account, assets, [], [], new(Gold: -5), receipt, character));
    }

    private static async Task PetAllocation()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        await using var database = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var f = await PlayerMailTests.New(lease);
        int allProfiles = 0, serialRanges = 0;
        using var trace = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "MySqlConnector",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                var sql = (activity.GetTagItem("db.query.text") ?? activity.GetTagItem("db.statement")) as string;
                if (activity.OperationName == "Execute" && sql?.Contains("FROM local_entry_characters c", StringComparison.Ordinal) == true
                    && sql.Contains("account<>@account", StringComparison.Ordinal)
                    && !sql.Contains("local_asset_identity_lookup", StringComparison.Ordinal))
                    Interlocked.Increment(ref allProfiles);
                if (activity.OperationName == "Execute" && sql?.Contains("ORDER BY hit.token DESC LIMIT 1", StringComparison.Ordinal) == true)
                    Interlocked.Increment(ref serialRanges);
            }
        };
        ActivitySource.AddActivityListener(trace);
        var first = PendingPet(f.Account, f.Assets, "FIRST", "concurrent-pet:1");
        var other = PendingPet(f.Account, f.Assets, "SECOND", "concurrent-pet:2");
        Check.Equal(0u, first.Character.Gameplay.SpecialAssets.Items.Single().Pet!.NativeSerial);
        Check.Equal(0u, other.Character.Gameplay.SpecialAssets.Items.Single().Pet!.NativeSerial);
        var winner = await WinFrozenRace(database, "pet",
            () => f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, first.Character, first.Assets, token).AsTask(),
            () => f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, other.Character, other.Assets, token).AsTask(), token);
        var saved = await ReadCold(lease, f.Policy, winner.Account, winner.Assets, token);
        var pet = saved.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.Equal(1u, pet.Pet!.NativeSerial);
        Check.Equal("FIRST", pet.Pet.Name);
        Check.Equal(f.Assets.Gold - 5, saved.Assets.Gold);
        Check.Equal(1, saved.Assets.Receipts.Count);
        Check.True(LocalSpecialAssetsRules.Same(pet, saved.Assets.Receipts["concurrent-pet:1"].SpecialGrants.Single()));
        Check.True(!saved.Assets.Receipts.ContainsKey("concurrent-pet:2"));
        await AllocatorFacts(database, saved.Account, saved.Assets, 2, token);

        // The losing acquisition is rebuilt from durable facts. The original receipt key and
        // exact requested pet remain, while its slot/identity/serial are allocated by the writer.
        await MySqlCounterTests.ExecuteAsync(database.Factory, """
            UPDATE local_asset_sequences SET next=1 WHERE name='pet_serial';
            INSERT INTO local_asset_identity_lookup(source,row_key,kind,token,account,reference)
            VALUES(6,'unrelated mailbox metadata',1,UNHEX(LPAD('FFFFFFFF',32,'0')),'local',2),
                  (5,'unrelated character extension',1,UNHEX(LPAD('FFFFFFFE',32,'0')),'local',2);
            """, token);
        var retry = PendingPet(saved.Account, saved.Assets, "SECOND", "concurrent-pet:2");
        var completed = Commit(await f.Store.PrepareGameplayChangeAsync(saved.Account, saved.Assets,
            retry.Character, retry.Assets, token));
        var cold = await ReadCold(lease, f.Policy, completed.Account, completed.Assets, token);
        var pets = cold.Account.Characters.SelectMany(c => c.Gameplay.SpecialAssets.Items).Where(p => p.Pet is not null).ToArray();
        Check.Equal(2, pets.Length);
        Check.Equal(2, pets.Select(p => p.Pet!.NativeSerial).Distinct().Count());
        Check.Equal(2u, pets.Single(p => p.Pet!.Name == "SECOND").Pet!.NativeSerial);
        Check.True(LocalSpecialAssetsRules.Same(pet, pets.Single(p => p.Pet!.Name == "FIRST")));
        Check.Equal(f.Assets.Gold - 10, cold.Assets.Gold);
        Check.Equal(f.Assets.Cera, cold.Assets.Cera);
        Check.Equal(f.Assets.Coin, cold.Assets.Coin);
        Check.Equal(2, cold.Assets.Receipts.Count);
        foreach (var row in pets)
        {
            string key = row.Pet!.Name == "FIRST" ? "concurrent-pet:1" : "concurrent-pet:2";
            Check.True(LocalSpecialAssetsRules.Same(row, cold.Assets.Receipts[key].SpecialGrants.Single()));
        }
        await AllocatorFacts(database, cold.Account, cold.Assets, 3, token);
        Console.WriteLine($"PET_ALLOCATOR allProfiles={allProfiles} serialRanges={serialRanges}");
        Check.Equal(0, allProfiles);
        Check.Equal(2, serialRanges);
    }

    private static LocalAssetMove CargoMove(LocalItemAsset row)
        => new(31, row.Location, row.Slot, row.Template.TemplateId, row.Count, 12, 0, 0, 0, uint.MaxValue, 0, 0);

    private static async Task CargoAllocation()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        await using var database = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var f = await PlayerMailTests.New(lease);
        // Fixture capacity is seeded before either contender; all item placement uses the public writer.
        await MySqlCounterTests.ExecuteAsync(database.Factory, "UPDATE local_entry_accounts SET cargo_capacity=2 WHERE account='local'", token);
        var before = await f.Store.ReadAssetsAsync(f.Account, token);
        var template = before.Items.Single().Template;
        var seeded = Commit(await f.Store.PrepareGameplayChangeAsync(f.Account, before, f.Account.Selected!,
            LocalAssetsRules.PlanChange(f.Account, before, [], [new(template, 10, new(0, 0))], new(),
                new("concurrent-cargo:seed", "{}", "{}")), token));
        var sources = seeded.Assets.Items.OrderBy(r => r.Slot).ToArray();
        Check.Equal(2, sources.Length);
        Check.True(sources.All(r => r.Count == template.StackLimit));
        var first = LocalAssetsRules.Plan(seeded.Account, seeded.Assets, CargoMove(sources[0])).Next;
        var otherRequest = CargoMove(sources[1]);
        var other = LocalAssetsRules.Plan(seeded.Account, seeded.Assets, otherRequest).Next;
        Check.Equal((ushort)0, first.Items.Single(r => r.Location == 12).Slot);
        Check.Equal((ushort)0, other.Items.Single(r => r.Location == 12).Slot);
        var winner = await WinFrozenRace(database, "account cargo",
            () => f.Store.PrepareAssetsAsync(seeded.Account, seeded.Assets, first, token).AsTask(),
            () => f.Store.PrepareAssetsAsync(seeded.Account, seeded.Assets, other, token).AsTask(), token);
        var saved = await ReadCold(lease, f.Policy, winner.Account, winner.Assets, token);
        Check.Equal(sources[0].InstanceId, saved.Assets.Items.Single(r => r.Location == 12).InstanceId);
        Check.Equal(sources[1].InstanceId, saved.Assets.Items.Single(r => r.Location == 0).InstanceId);
        Check.Equal(seeded.Assets.AccountRevision + 1, saved.Assets.AccountRevision);
        var retry = LocalAssetsRules.Plan(saved.Account, saved.Assets, otherRequest).Next;
        Check.Equal((ushort)1, retry.Items.Single(r => r.InstanceId == sources[1].InstanceId).Slot);
        var completed = Commit(await f.Store.PrepareAssetsAsync(saved.Account, saved.Assets, retry, token));
        var cold = await ReadCold(lease, f.Policy, completed.Account, completed.Assets, token);
        Check.Equal(seeded.Assets.AccountRevision + 2, cold.Assets.AccountRevision);
        Check.Equal(2, cold.Assets.Items.Length);
        Check.True(cold.Assets.Items.All(r => r.Location == 12));
        Check.Equal(2, cold.Assets.Items.Select(r => r.Slot).Distinct().Count());
        foreach (var source in sources)
        {
            var final = cold.Assets.Items.Single(r => r.InstanceId == source.InstanceId);
            Check.True(LocalItemRules.Same(source with { Location = final.Location, Slot = final.Slot }, final));
        }
        Check.Equal(20L, cold.Assets.Items.Sum(r => (long)r.Count));
        Check.Equal(seeded.Assets.Gold, cold.Assets.Gold);
        Check.Equal(seeded.Assets.Cera, cold.Assets.Cera);
        Check.Equal(seeded.Assets.Coin, cold.Assets.Coin);
        Check.Equal(seeded.Assets.Receipts.Count, cold.Assets.Receipts.Count);
        Check.True(LocalItemRules.SameReceipt(seeded.Assets.Receipts["concurrent-cargo:seed"], cold.Assets.Receipts["concurrent-cargo:seed"]));
        await AllocatorFacts(database, cold.Account, cold.Assets, 1, token);
        await using var observer = await database.Factory.OpenAsync(token, dedicated: true);
        Check.Equal(2L, Convert.ToInt64(await Scalar(observer,
            "SELECT COUNT(*) FROM local_asset_position_registry WHERE account='local' AND location=12 AND slot IN(0,1)", token)));
    }

    private static async Task NativeUidCollision()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        await using var database = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var f = await PlayerMailTests.New(lease);
        var plan = LocalAssetsRules.PlanChange(f.Account, f.Assets, [], [new(f.Assets.Items.Single().Template, 1, new(0, 0))],
            new(Gold: -7), new("concurrent-uid:grant", "{}", "{}"));
        await using var observer = await database.Factory.OpenAsync(token, dedicated: true);
        await using var actor = await database.Factory.OpenAsync(token, dedicated: true);
        await database.Factory.ClearPoolAsync();
        var connections = await ConnectionIds(observer, token);
        var (prepared, commands) = await MySqlSnapshotBatchTests.TraceSnapshot(() =>
            f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, plan, token).AsTask());
        using var winner = prepared;
        Check.True(commands.Any(sql => sql.Contains("FOR UPDATE", StringComparison.Ordinal)),
            "Expected to observe the grant transaction");
        Check.True(!commands.Any(sql => sql.Contains("SELECT uid FROM local_asset_uid_registry", StringComparison.OrdinalIgnoreCase)),
            "A new item grant must not download the historical UID registry");
        ulong holder = await NewConnection(observer, connections, token);
        var grant = winner.ProposedAssets.Items.Single(r => f.Assets.Items.All(old => old.InstanceId != r.InstanceId));
        Check.True(grant.InstanceId != Guid.Empty);
        await using (var transaction = await actor.BeginTransactionAsync(token))
        using (var command = new MySqlCommand($"INSERT INTO local_asset_uid_registry(uid) VALUES(UNHEX('{grant.InstanceId:N}'))", actor, transaction))
        {
            // The normal API generates pending GUIDs itself. This competing insertion is explicitly
            // a native unique-index boundary proof, not a caller-selected business acquisition.
            var pending = command.ExecuteNonQueryAsync(token);
            try
            {
                ulong waiter = await WaitingConnection(observer, holder, pending,
                    "INSERT INTO local_asset_uid_registry(uid) VALUES", token);
                Check.Equal((ulong)actor.ServerThread, waiter);
                Console.WriteLine($"M04 native UID: holder={holder}, waiter={waiter}, observer={observer.ServerThread}");
                winner.Commit();
                try { _ = await pending; throw new InvalidOperationException("Duplicate native UID unexpectedly succeeded"); }
                catch (MySqlException error) { Check.Equal(1062, error.Number); }
            }
            finally
            {
                // On a failed barrier, release the prepared holder before draining the actor's
                // command; issuing ROLLBACK on a connection still running that command is invalid.
                if (!pending.IsCompleted) winner.Dispose();
                try { _ = await pending; } catch (Exception) when (pending.IsFaulted || pending.IsCanceled) { }
                await transaction.RollbackAsync(CancellationToken.None);
            }
        }
        var cold = await ReadCold(lease, f.Policy, winner.ProposedAccount, winner.ProposedAssets, token);
        Check.Equal(f.Assets.Gold - 7, cold.Assets.Gold);
        Check.Equal(1u, cold.Assets.Items.Single(r => r.InstanceId == grant.InstanceId).Count);
        Check.Equal(grant.InstanceId, cold.Assets.Receipts["concurrent-uid:grant"].Grants.Single().InstanceId);
        await AllocatorFacts(database, cold.Account, cold.Assets, 1, token);
        await AssertReleased(observer, token);
    }

    private static async Task NpcQuotaAllocation()
    {
        foreach (bool accountLimit in new[] { false, true })
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var token = deadline.Token;
            await using var database = await MySqlTestDatabase.CreateAsync(token);
            await using var lease = await MySqlLocalEntryTests.Activate(database);
            var source = await PlayerMailTests.New(lease);
            // Borrow only the existing seed/position API; this fixture does not own our database or lease.
            await using var f = new QuestCinematicTests.Fixture { EntryStore = source.Store, AssetsStore = source.Store,
                File = "", Account = source.Account, Assets = source.Assets };
            var catalog = NpcPurchaseTests.Catalog(NpcPurchaseTests.Quota(accountLimit, "daily"));
            await NpcPurchaseTests.Seed(f, catalog, NpcPurchaseTests.Now);
            // NPC purchases persist quota facts rather than reward receipts. Fund one coin through
            // the normal writer with a real pre-existing receipt to prove its raw bytes survive.
            const string receiptKey = "concurrent-npc:prior";
            var seeded = Commit(await f.AssetsStore.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!,
                LocalAssetsRules.PlanChange(f.Account, f.Assets, [], [], new(Coin: 1),
                    new(receiptKey, "{\"funding\": 1}", "{\"seeded\":true}")), token));
            var beforeAccount = seeded.Account;
            var before = seeded.Assets;
            await using var observer = await database.Factory.OpenAsync(token, dedicated: true);
            byte[] frozenReceipt = await ReceiptHistoryTestData.ReadAsync(observer, beforeAccount.Selected!.Id, token);
            Check.Equal(1, before.Receipts.Count);
            var offer = NpcPurchaseTests.Offer(catalog, beforeAccount.Selected!);
            var limit = offer.Purchase!.Limit!;
            Check.Equal(accountLimit, limit.Account);
            Check.Equal(LocalCashPurchasePeriod.Daily, limit.Period);
            Check.Equal(3u, limit.Count);
            var proof = new LocalNpcPurchaseProof(new(41, 10, 2, 1, 2), NpcPurchaseTests.Now, 0);
            var first = LocalNpcPurchaseRules.Plan(beforeAccount, before, proof, catalog);
            var otherProof = proof with { Request = proof.Request with { Sequence = 42 } };
            var other = LocalNpcPurchaseRules.Plan(beforeAccount, before, otherProof, catalog);
            var winner = await WinFrozenRace(database, accountLimit ? "account quota" : "character quota",
                () => f.AssetsStore.PrepareNpcPurchaseAsync(beforeAccount, before, first.Character, first.Assets, proof, catalog, token).AsTask(),
                () => f.AssetsStore.PrepareNpcPurchaseAsync(beforeAccount, before, other.Character, other.Assets, otherProof, catalog, token).AsTask(), token);
            var saved = await ReadCold(lease, source.Policy, winner.Account, winner.Assets, token);
            Check.Equal(2u, LocalNpcPurchaseRules.Window(saved.Account.Selected!, saved.Assets, 10, limit, NpcPurchaseTests.Now).Used);
            Check.Equal(2L, saved.Assets.Items.Where(r => r.Template.TemplateId == 10).Sum(r => (long)r.Count));
            Check.Equal(before.Gold - 2 * offer.UnitPrice, saved.Assets.Gold);
            Check.Bytes(frozenReceipt, await ReceiptHistoryTestData.ReadAsync(observer, beforeAccount.Selected!.Id, token));
            var product = saved.Assets.Items.Single(r => r.Template.TemplateId == 10);
            try
            {
                _ = LocalNpcPurchaseRules.Plan(saved.Account, saved.Assets, otherProof, catalog);
                throw new InvalidOperationException("The fresh two-unit NPC plan exceeded the remaining quota");
            }
            catch (InvalidDataException error) { Check.Equal("NPC purchase limit reached", error.Message); }
            var retryProof = otherProof with { Request = otherProof.Request with { Count = 1 } };
            var retry = LocalNpcPurchaseRules.Plan(saved.Account, saved.Assets, retryProof, catalog);
            var completed = Commit(await f.AssetsStore.PrepareNpcPurchaseAsync(saved.Account, saved.Assets,
                retry.Character, retry.Assets, retryProof, catalog, token));
            var cold = await ReadCold(lease, source.Policy, completed.Account, completed.Assets, token);
            Check.Equal(3u, LocalNpcPurchaseRules.Window(cold.Account.Selected!, cold.Assets, 10, limit, NpcPurchaseTests.Now).Used);
            Check.Equal(accountLimit ? 3u : 0u, LocalNpcPurchaseRules.Window(cold.Account.Characters[1], cold.Assets, 10, limit, NpcPurchaseTests.Now).Used);
            Check.Equal(product.InstanceId, cold.Assets.Items.Single(r => r.Template.TemplateId == 10).InstanceId);
            Check.Equal(3u, cold.Assets.Items.Single(r => r.Template.TemplateId == 10).Count);
            Check.Equal(before.Gold - 3 * offer.UnitPrice, cold.Assets.Gold);
            Check.Equal(before.Cera, cold.Assets.Cera);
            Check.Equal(before.Coin, cold.Assets.Coin);
            foreach (var payment in offer.Purchase.Payments)
                Check.Equal(before.Items.Where(r => r.Template.TemplateId == payment.Template.TemplateId).Sum(r => (long)r.Count) - 3L * payment.Count,
                    cold.Assets.Items.Where(r => r.Template.TemplateId == payment.Template.TemplateId).Sum(r => (long)r.Count));
            Check.Equal(before.Receipts.Count, cold.Assets.Receipts.Count);
            Check.True(LocalItemRules.SameReceipt(before.Receipts[receiptKey], cold.Assets.Receipts[receiptKey]));
            Check.Bytes(frozenReceipt, await ReceiptHistoryTestData.ReadAsync(observer, beforeAccount.Selected!.Id, token));
            Check.Equal(accountLimit, cold.Assets.CashPurchases.ContainsKey(LocalNpcPurchaseRules.Counter(10)));
            Check.Equal(!accountLimit, cold.Account.Selected!.Gameplay.NpcPurchases.ContainsKey(10));
            Check.Equal(accountLimit ? 1L : 0L, Convert.ToInt64(await Scalar(observer,
                $"SELECT COUNT(*) FROM local_cash_purchases WHERE restriction_id={LocalNpcPurchaseRules.Counter(10)} AND count=3", token)));
            await AllocatorFacts(database, cold.Account, cold.Assets, 1, token,
                LocalItemRules.All(before).Select(row => row.InstanceId));
            await AssertReleased(observer, token);
        }
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) Commit(IPreparedLocalAssetsWrite prepared)
    {
        using (prepared) { prepared.Commit(); return (prepared.ProposedAccount, prepared.ProposedAssets); }
    }

    private static async Task<(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets)> WinFrozenRace(MySqlTestDatabase database,
        string purpose, Func<Task<IPreparedLocalAssetsWrite>> first, Func<Task<IPreparedLocalAssetsWrite>> other, CancellationToken token)
    {
        await using var observer = await database.Factory.OpenAsync(token, dedicated: true);
        await database.Factory.ClearPoolAsync();
        var connections = await ConnectionIds(observer, token);
        using var prepared = await first();
        ulong holder = await NewConnection(observer, connections, token);
        var pending = other();
        try
        {
            ulong waiter = await WaitingConnection(observer, holder, pending, AccountWait, token);
            Console.WriteLine($"M04 public {purpose}: holder={holder}, waiter={waiter}, observer={observer.ServerThread}");
            prepared.Commit();
            string winner = await Facts(database, token);
            _ = await Failed<LocalEntryLeaseException>(pending);
            Check.Equal(winner, await Facts(database, token));
            await AssertReleased(observer, token);
            return (prepared.ProposedAccount, prepared.ProposedAssets);
        }
        finally
        {
            if (!pending.IsCompleted) prepared.Dispose();
            await Drain(pending);
        }
    }

    private static async Task<HashSet<ulong>> ConnectionIds(MySqlConnection observer, CancellationToken token)
    {
        using var command = observer.CreateCommand();
        command.CommandText = "SHOW FULL PROCESSLIST";
        await using var reader = await command.ExecuteReaderAsync(token);
        var ids = new HashSet<ulong>();
        while (await reader.ReadAsync(token))
            if (!reader.IsDBNull(3) && reader.GetString(3) == observer.Database)
                ids.Add(reader.GetUInt64(0));
        return ids;
    }

    private static async Task<ulong> NewConnection(MySqlConnection observer, HashSet<ulong> before, CancellationToken token)
    {
        var added = (await ConnectionIds(observer, token)).Except(before).ToArray();
        Check.Equal(1, added.Length);
        Check.True(added.Single() != (ulong)observer.ServerThread);
        return added.Single();
    }

    private static async Task<(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets)> ReadCold(MySqlWriteLease lease,
        PlayerMailTests.Policy policy, LocalAccountSnapshot expected, LocalAssetsSnapshot assets, CancellationToken token)
    {
        var store = new MySqlStateStore(lease);
        store.BindAssetCarryPolicy(policy);
        var account = await store.ReadLocalEntryAsync(expected.OwnerGuid, expected.Epoch, token);
        var loaded = await store.ReadAssetsAsync(account, token);
        Check.Equal(expected.OwnerGuid, account.OwnerGuid);
        Check.Equal(expected.Epoch, account.Epoch);
        Check.True(LocalAssetsRules.SameAccountFacts(expected with { LastSceneTransition = account.LastSceneTransition }, account));
        Check.True(LocalItemRules.SameAssets(assets, loaded));
        return (account, loaded);
    }

    private static async Task AllocatorFacts(MySqlTestDatabase database, LocalAccountSnapshot account,
        LocalAssetsSnapshot assets, long nextSerial, CancellationToken token, IEnumerable<Guid>? knownHistorical = null)
    {
        var specials = account.Characters.SelectMany(c => c.Gameplay.SpecialAssets.Items).ToArray();
        var uids = LocalItemRules.All(assets).Select(r => r.InstanceId)
            .Concat(specials.SelectMany(r => new[] { r.InstanceId, LocalSpecialAssetsRules.DetailIdentity(r) })).ToArray();
        Check.True(uids.All(id => id != Guid.Empty));
        Check.Equal(uids.Length, uids.Distinct().Count());
        var expected = uids.Concat(knownHistorical ?? []).ToHashSet();
        await using var db = await database.Factory.OpenAsync(token, dedicated: true);
        var registered = new HashSet<Guid>();
        using (var command = new MySqlCommand("SELECT uid FROM local_asset_uid_registry", db))
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
                registered.Add(new Guid(reader.GetFieldValue<byte[]>(0), bigEndian: true));
        Check.True(expected.SetEquals(registered), "Durable UID registry has missing or unexpected identities");
        Check.Equal(nextSerial, Convert.ToInt64(await Scalar(db, "SELECT `next` FROM local_asset_sequences WHERE name='pet_serial'", token)));
        foreach (string table in new[] { "local_item_assets", "local_weapon_assets" })
            Check.Equal(0L, Convert.ToInt64(await Scalar(db, $"SELECT COUNT(*) FROM {table} WHERE location=255", token)));
        Check.Equal((long)account.Characters.Max(c => c.Id), Convert.ToInt64(await Scalar(db,
            "SELECT high_water FROM local_character_id_sequence WHERE account='local'", token)));
    }
}
