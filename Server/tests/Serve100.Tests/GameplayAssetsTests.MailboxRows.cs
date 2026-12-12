using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task BatchMailboxClaim()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = deadline.Token;
        await using var database = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var (setup, account) = await NewMySql(lease);
        var before = await setup.ReadAssetsAsync(account, token);
        LocalItemTemplate[] templates = Enumerable.Range(0, 20)
            .Select(index => Stack with { TemplateId = (uint)(600 + index) }).ToArray();
        var seeded = LocalAssetsRules.PlanChange(account, before, [],
            templates.Select(item => new LocalAssetGrant(item, 1, new(0, 0))).ToImmutableArray(), new());
        (account, before) = await Write(setup, account, before, seeded);
        var mailbox = LocalMailboxState.Empty;
        for (int i = 0; i < 75; i++)
        {
            var attachment = new LocalAssetGrant(templates[i % templates.Length], 1, new(0, 0));
            mailbox = LocalMailboxRules.Deliver(account.Selected!.Id, mailbox, $"batch:{i}",
                new("System", "Reward", new string('x', 300), 0, [attachment]), (uint)(1000 + i)).Next;
        }
        (account, before) = await Write(setup, account, before, before, account.Selected!.Gameplay with { Mailbox = mailbox });
        var store = new MySqlStateStore(lease, fastRuntimePath: true);
        account = await store.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, token);
        before = await store.ReadAssetsAsync(account, token);
        var ids = LocalMailboxRules.Project(account.Selected!.Gameplay.Mailbox).Mails
            .Select(mail => mail.Attachments.Single().ClaimId).ToImmutableArray();
        Check.Equal(20, ids.Length);
        var (claim, after) = LocalMailboxRules.ClaimIntoInventory(account, before, ids);
        var profile = account.Selected.Gameplay with { Mailbox = claim.Mailbox };
        var commands = new System.Collections.Concurrent.ConcurrentQueue<(string Sql, double Ms)>();
        using var capture = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "MySqlConnector",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if ((activity.GetTagItem("db.query.text") ?? activity.GetTagItem("db.statement")) is string sql)
                    commands.Enqueue((sql, activity.Duration.TotalMilliseconds));
            }
        };
        ActivitySource.AddActivityListener(capture);
        database.Factory.AttachSlowDiagnostic(row =>
        {
            if (row.Stage == "write_transaction") Console.WriteLine($"MAIL_STAGES {row.ElapsedMilliseconds}ms {row.Detail}");
        }, thresholdMilliseconds: 0);
        var timer = Stopwatch.StartNew();
        var planned = account.Selected with { Gameplay = profile };
        using var write = await store.PrepareGameplayChangeAsync(account, before, planned, after, token);
        double prepareMs = timer.Elapsed.TotalMilliseconds;
        var savedAccount = write.ProposedAccount;
        var savedAssets = write.ProposedAssets;
        LocalCommerceExecutor.ValidatePrepared(account, before, planned, after, savedAccount, savedAssets);
        double beforeCommitMs = timer.Elapsed.TotalMilliseconds;
        write.Commit();
        Console.WriteLine($"MAIL_SAVE prepare={prepareMs:F2}ms prepared_proof={beforeCommitMs-prepareMs:F2}ms total={timer.Elapsed.TotalMilliseconds:F2}ms");
        foreach (var (sql, ms) in commands)
        {
            var firstLine = sql.Split('\n', 2)[0].Trim();
            Console.WriteLine($"MAIL_SQL {ms:F2}ms {firstLine[..Math.Min(110, firstLine.Length)]}");
        }
        database.Factory.AttachSlowDiagnostic(null);
        capture.Dispose();
        Check.True(savedAssets.Items.All(row => row.Count == 2));
        var cold = await new MySqlStateStore(lease).ReadLocalEntryAsync(savedAccount.OwnerGuid, savedAccount.Epoch, token);
        Check.Equal(20, cold.Selected!.Gameplay.Mailbox.ClaimTransfers.Count);
        Check.Equal(75, cold.Selected.Gameplay.Mailbox.Mails.Length);
        Check.Equal(20, cold.Selected.Gameplay.Mailbox.Mails.Count(mail => mail.FullyClaimed));
        var identity = commands.Single(command => command.Sql.Contains("@identityScope", StringComparison.Ordinal)).Sql;
        Check.True(identity.Contains("@currentProfileSha", StringComparison.Ordinal),
            "The changed-identity query must offer the already read raw profile and exact mailbox generation");

        await using var db = await database.Factory.OpenAsync(token);
        using var query = db.CreateCommand();
        query.Parameters.AddWithValue("@id", savedAccount.Selected!.Id);
        async Task<int> ProfileBytes()
        {
            using var command = db.CreateCommand();
            command.Parameters.AddWithValue("@id", savedAccount.Selected.Id);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            const string sql = "SELECT gameplay_json,level,job FROM local_entry_characters c WHERE c.id=@id";
            command.CommandText = (string)typeof(MySqlStateStore).GetMethod("GlobalIdentityQuery", flags)!
                .Invoke(store, [command, null, sql, savedAccount.Selected])!;
            await using var reader = await command.ExecuteReaderAsync(token);
            Check.True(await reader.ReadAsync(token));
            return reader.IsDBNull(0) ? 0 : checked((int)reader.GetBytes(0, 0, null, 0, 0));
        }
        Check.Equal(0, await ProfileBytes());
        query.CommandText = "UPDATE local_character_mail_rows SET payload=LOWER(REPLACE(UUID(),'-','')) WHERE character_id=@id AND kind=0";
        await query.ExecuteNonQueryAsync(token);
        Check.True(await ProfileBytes() > 100_000);
    }

    private static async Task MailboxHistoryRows()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account)=await NewMySql(lease);
        await using var db=await database.Factory.OpenAsync(default);
        ushort id=account.Selected!.Id;
        var letters=Enumerable.Range(1,512).Select(i=>new LocalMail(i,"delivery-"+i,"fingerprint-"+i,
            "系统","历史",new string('x',200),0,(uint)i,[],Deleted:i>2)).ToImmutableArray();
        var receipts=letters.ToImmutableDictionary(m=>m.DeliveryKey,m=>new LocalMailDeliveryReceipt(m.Fingerprint,m.MailId));
        string historicalKey=new string('旧',700)+"/\"";
        var mailbox=new LocalMailboxState(letters,receipts.Add(historicalKey,new("legacy-key",letters[0].MailId)));
        var raw=JsonNode.Parse(await ReadGameplayJson(db,id))!.AsObject();
        raw["Mailbox"]=JsonSerializer.SerializeToNode(mailbox);
        raw["FutureMailboxSibling"]=new JsonObject {["value"]=314};
        byte[] legacy=JsonSerializer.SerializeToUtf8Bytes(raw);
        await PutGameplayJson(db,id,legacy);
        account=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var assets=await store.ReadAssetsAsync(account,default);
        LocalGameplayProfile Change(LocalAccountSnapshot owner,long mail,ushort state)=>owner.Selected!.Gameplay with
            {Mailbox=LocalMailboxRules.Change(owner.Selected.Gameplay.Mailbox,[mail],state)};
        var read=Change(account,1,2);
        using(var rollback=await store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Gameplay=read},assets,default))
            Check.True(rollback.ProposedAccount.Selected!.Gameplay.Mailbox.Mails[0].Read);
        Check.Bytes(legacy,await ReadGameplayJson(db,id));
        (account,assets)=await Write(store,account,assets,assets,read);
        var compact=await ReadGameplayJson(db,id);
        Check.True(compact.Length<legacy.Length/3,"Changing a legacy letter must externalize its history");
        Check.Equal(314,JsonNode.Parse(compact)!["FutureMailboxSibling"]!["value"]!.GetValue<int>());
        LocalAccountSnapshot MoveTo(ushort town)
        {
            var moved=account.Selected! with {Town=town,Revision=checked(account.Selected.Revision+1)};
            return account with {Selected=moved,Characters=account.Characters.Select(c=>c.Id==id?moved:c).ToImmutableArray()};
        }
        account=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var beforeMove=account.Selected!.Gameplay.Mailbox;
        var timer=System.Diagnostics.Stopwatch.StartNew();
        account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,MoveTo(39),false,default));
        double reusedMs=timer.Elapsed.TotalMilliseconds;
        Check.True(ReferenceEquals(beforeMove,account.Selected!.Gameplay.Mailbox));
        Check.Bytes(compact,await ReadGameplayJson(db,id));
        using(var change=db.CreateCommand())
        {
            // Simulate a row-backed mailbox update between two town snapshots.
            change.CommandText="""
                UPDATE local_character_mail_rows SET payload=JSON_SET(CONVERT(payload USING utf8mb4),'$.Title','Fresh title')
                WHERE character_id=@id AND kind=1 AND entry_key=_binary'1';
                UPDATE local_character_mail_rows SET payload=LOWER(REPLACE(UUID(),'-',''))
                WHERE character_id=@id AND kind=0
                """;
            change.Parameters.AddWithValue("@id",id);
            await change.ExecuteNonQueryAsync();
        }
        account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,MoveTo(40),false,default));
        Check.Equal("Fresh title",account.Selected!.Gameplay.Mailbox.Mails[0].Title);
        Check.Equal("历史",beforeMove.Mails[0].Title);
        Check.Equal(512,account.Selected.Gameplay.Mailbox.Mails.Length);
        Check.Bytes(compact,await ReadGameplayJson(db,id));
        assets=await store.ReadAssetsAsync(account,default);
        Console.WriteLine($"Town save with 512 row-backed letters and verified generation: {reusedMs:F1} ms.");
        // Updating more than the one selected letter or touching any existing receipt must fail.
        await using(var guard=db.CreateCommand())
        {
            guard.CommandText="""
                CREATE TRIGGER assert_single_mail_update BEFORE UPDATE ON local_character_mail_rows FOR EACH ROW
                BEGIN IF OLD.kind<>0 AND (OLD.kind<>1 OR OLD.entry_key<>_binary'2')
                    THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='unrelated mail row rewritten'; END IF; END
                """;
            await guard.ExecuteNonQueryAsync();
        }
        (account,assets)=await Write(store,account,assets,assets,Change(account,2,3));
        Check.Bytes(compact,await ReadGameplayJson(db,id));
        var cold=new MySqlStateStore(lease);
        var saved=(await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Gameplay.Mailbox;
        Check.Equal(512,saved.Mails.Length);Check.Equal(513,saved.DeliveryReceipts.Count);
        Check.Equal("legacy-key",saved.DeliveryReceipts[historicalKey].Fingerprint);
        Check.True(saved.Mails[0].Read && saved.Mails[1].Saved && saved.Mails.Skip(2).All(m=>m.Deleted));
        Check.True(saved.Mails.Select(m=>m.MailId).SequenceEqual(letters.Select(m=>m.MailId)));
        Check.Equal(2,LocalMailboxRules.Project(saved).Mails.Length);
        using(var mutate=db.CreateCommand())
        {
            mutate.CommandText="""
                CREATE TRIGGER change_mail_payload BEFORE UPDATE ON local_character_mail_rows FOR EACH ROW
                BEGIN IF NEW.kind=1 THEN SET NEW.payload=CONCAT(NEW.payload,0x20); END IF; END
                """;
            await mutate.ExecuteNonQueryAsync();
        }
        await Check.ThrowsAsync<InvalidDataException>(async()=>{_ = await Write(store,account,assets,assets,Change(account,2,0));});
        Check.True(!(await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default)).Selected!.Gameplay.Mailbox.Mails[1].Deleted);
        Console.WriteLine($"Mailbox history: 512 letters, legacy profile {legacy.Length} bytes, row-backed profile {compact.Length} bytes.");
    }

    private static async Task MailboxUpgrade()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        string[] modules=["foundation","local-entry"];
        var initial=await MySqlSchemaMigrations.PrepareAsync(database.Factory,modules,default);
        await using var db=await database.Factory.OpenAsync(default);
        using var query=db.CreateCommand();
        query.CommandText="""
            DROP TABLE local_character_mail_rows;
            UPDATE s9a1_storage_state SET format_version=5,phase='Active',write_admission_opened=1,writer_generation=17 WHERE singleton=1;
            INSERT INTO local_entry_accounts(account,phase,cera) VALUES('local',5,1234)
            """;
        await query.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,string.Join(',',modules),default));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{await MySqlSchemaMigrations.PrepareAsync(database.Factory,modules,default,initial.DatabaseId);});
        var upgraded=await MySqlSchemaMigrations.PrepareAsync(database.Factory,modules,default,initial.DatabaseId,activeCloudOnly:true);
        Check.Equal(17L,upgraded.WriterGeneration);Check.Equal(initial.DatabaseId,upgraded.DatabaseId);
        query.CommandText="SELECT cera FROM local_entry_accounts WHERE account='local'";
        Check.Equal(1234L,Convert.ToInt64(await query.ExecuteScalarAsync()));
        query.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
        Check.Equal((long)MySqlSchemaMigrations.FormatVersion,Convert.ToInt64(await query.ExecuteScalarAsync()));
        query.CommandText="DROP TABLE local_character_mail_rows";await query.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<InvalidDataException>(async()=>{await MySqlSchemaMigrations.PrepareAsync(database.Factory,modules,default,initial.DatabaseId,activeCloudOnly:true);});
    }
}
