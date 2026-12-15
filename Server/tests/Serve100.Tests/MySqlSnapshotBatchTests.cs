using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlSnapshotBatchTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("MySQL town scene preserves a rich own mailbox and audits identity once",OwnRichMailboxTownScene);
        yield return("MySQL row mailbox preserves 17-digit pet clock double precision across outdoor room selection",RowMailboxPreservesPetClockDoublePrecisionOnRoomSelection);
        yield return("MySQL scoped identity skips unrelated row mailbox and still audits full mail",MailboxUnrelatedScopedProfile);
        yield return("MySQL mailbox identity lookup finds external retired assets during account reads and scoped writes",MailboxScopedIdentity);
        yield return("MySQL identity lookup limits normal reads to related instances and retains explicit global audit",ScopedIdentityLookup);
        yield return("MySQL identity lookup schema5 maintenance backfills actual rows preserves tombstones and rejects marked loss",IdentityLookupUpgrade);
        yield return("MySQL account identity candidates include retired Fate grants before foreign UNION owners",IdentityHistorySourceOrder);
        yield return("MySQL selected gameplay snapshot returns each worn payload once per read and per write projection",SelectedWornPayload);
        yield return("MySQL base gameplay requires the current mailbox header and root marker to agree even on warm reads",BaseMailboxMarker);
        yield return("MySQL complete snapshot batches roster and grouped identity reads in one command preserving complete rows",PopulatedSnapshot);
        yield return("MySQL complete snapshot batch consumes empty roster facts and global result sets",EmptySnapshot);
        yield return("MySQL snapshot without global validation batches nine SELECTs and retains missing-account recovery",SnapshotWithoutGlobal);
        yield return("MySQL independent global index batches three SELECTs and retains deep corruption and missing-table failures",IndependentGlobal);
        yield return("MySQL snapshot multi-result reader cancellation releases pending results and keeps its transaction connection usable",ReaderCancellation);
    }

    private static async Task BaseMailboxMarker()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        var template=new LocalCharacterTemplate(0,new(ImmutableDictionary<string,long>.Empty),new string('A',64));
        account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"MailMarker",template,100,token));
        await using var db=await fixture.Factory.OpenAsync(token);
        using var cmd=db.CreateCommand();
        cmd.Parameters.AddWithValue("@id",account.Characters.Single().Id);
        var blob=cmd.Parameters.Add("@blob",MySqlDbType.LongBlob);
        async Task Set(string json,string extra="")
        {
            cmd.CommandText="UPDATE local_entry_characters SET gameplay_json=@blob WHERE id=@id;"+extra;
            blob.Value=Encoding.UTF8.GetBytes(json);
            await cmd.ExecuteNonQueryAsync(token);
        }
        Task<LocalAccountSnapshot> Read()=>store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        const string nested="""{"Extra":{"Mailbox":{"RowsVersion":1}}}""";
        const string valid="""{"Mail\u0062ox":{"Rows\u0056ersion":1}}""";
        await Set(nested);
        await Read();
        await Set(valid);
        // An entry parsed without the base-column check cannot prove that the header exists.
        store.ReadGameplayJson(valid,restoreWeapons:false);
        await Check.ThrowsAsync<InvalidDataException>(Read);
        await Set(valid,"INSERT INTO local_character_mail_rows VALUES(@id,0,X'',0,REPLACE(UUID(),'-',''))");
        await Read();
        await Read();
        store.ReadGameplayJson("{}",partial:true);
        foreach(string bad in new[]{nested,"{}", """{"Mailbox":{"RowsVersion":2}}""",
            """{"Mailbox":{"RowsVersion":"1"}}""", """{"Mailbox":{"RowsVersion":1,"RowsVersion":1}}"""})
        {
            await Set(bad);
            await Check.ThrowsAsync<InvalidDataException>(Read);
        }
        await Set(valid,"DELETE FROM local_character_mail_rows WHERE character_id=@id");
        await Check.ThrowsAsync<InvalidDataException>(Read);
        await Set(nested);
        await Read();
    }

    private static async Task PopulatedSnapshot()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        var template=new LocalCharacterTemplate(0,new(ImmutableDictionary<string,long>.Empty.Add("hp max",9007199254740993)),new string('A',64));
        account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"BatchFirst",template,100,token));
        account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"BatchSecond",template,101,token));
        ushort first=account.Characters[0].Id,second=account.Characters[1].Id;
        account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,token));
        Guid weaponId=Guid.NewGuid(),itemId=Guid.NewGuid();
        var armor=new LocalItemTemplate(900002,LocalItemKind.Equipment,9,64,13,1,50,1,1,new string('B',64))
            {WornSlotIsNative=true};
        var attributes=new LocalItemAttributes(123456,40);
        byte[] raw=new byte[119];raw[^1]=0xA5;
        byte[] detail=[0,0xFF,0x81],options=new byte[372],hotkeys=[0,0xFF,0x81,0x7F];options[^1]=0x81;
        await using(var db=await fixture.Factory.OpenAsync(token))
        using(var seed=db.CreateCommand())
        {
            seed.CommandText="""
                UPDATE local_entry_accounts SET cera=321,asset_revision=7,cargo_gold=99,game_options=@options,hotkeys=@hotkeys,
                    character_slot_expansion=68 WHERE account='local';
                INSERT INTO local_weapon_assets(character_id,instance_id,template_id,quality_seed,durability,maximum_durability,
                    minimum_level,usable_jobs,resource_hash,location,slot,raw119,detail)
                    VALUES(@id,@weapon,900001,123456,40,50,1,1,REPEAT('B',64),3,12,@raw,@detail);
                INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                    VALUES(@id,@item,@template,1,3,13,@attributes,@raw,@detail)
                """;
            seed.Parameters.AddWithValue("@id",first);
            seed.Parameters.AddWithValue("@weapon",Encoding.ASCII.GetBytes(weaponId.ToString("N")));
            seed.Parameters.AddWithValue("@item",Encoding.ASCII.GetBytes(itemId.ToString("N")));
            seed.Parameters.AddWithValue("@template",JsonSerializer.SerializeToUtf8Bytes(armor));
            seed.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(attributes));
            seed.Parameters.AddWithValue("@raw",raw);seed.Parameters.AddWithValue("@detail",detail);
            seed.Parameters.AddWithValue("@options",options);seed.Parameters.AddWithValue("@hotkeys",hotkeys);
            await seed.ExecuteNonQueryAsync(token);
        }

        var (snapshot,commands)=await TraceSnapshot(()=>store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token));
        Check.Equal(account.OwnerGuid,snapshot.OwnerGuid);Check.Equal(account.Epoch,snapshot.Epoch);
        Check.Equal(LocalEntryPhase.TownReady,snapshot.Phase);Check.Equal(321L,snapshot.Cera);
        Check.Equal(7L,snapshot.AssetRevision);Check.Equal(99L,snapshot.AccountCargoGold);
        Check.Equal((byte)68,snapshot.Premium.CharacterSlotExpansion);
        Check.Bytes(options,snapshot.GameOptions.ToArray());Check.Bytes(hotkeys,snapshot.Hotkeys.ToArray());
        Check.Equal(2,snapshot.Characters.Length);Check.Equal(first,snapshot.Characters[0].Id);Check.Equal(second,snapshot.Characters[1].Id);
        Check.True(ReferenceEquals(snapshot.Characters[0],snapshot.Selected));
        Check.Equal("BatchFirst",snapshot.Selected!.Name);Check.Equal(100U,snapshot.Selected.Created);
        Check.Equal(9007199254740993L,snapshot.Selected.Stats.Get("hp max"));
        Check.Equal(weaponId,snapshot.Selected.Weapon!.InstanceId);Check.Equal(2,snapshot.Selected.Worn.Length);
        var wornWeapon=snapshot.Selected.Worn.Single(row=>row.InstanceId==weaponId);
        var wornArmor=snapshot.Selected.Worn.Single(row=>row.InstanceId==itemId);
        Check.Equal((ushort)12,wornWeapon.Slot);Check.Equal((ushort)13,wornArmor.Slot);
        Check.Equal(armor,wornArmor.Template);Check.Equal(attributes,wornArmor.Attributes);
        Check.Bytes(raw,wornWeapon.Raw119.ToArray());Check.Bytes(detail,wornWeapon.Detail.ToArray());
        Check.Bytes(raw,wornArmor.Raw119.ToArray());Check.Bytes(detail,wornArmor.Detail.ToArray());
        Check.Equal(0,snapshot.Characters[1].Worn.Length);Check.True(snapshot.Characters[1].Weapon is null);
        RequireOneSnapshotCommand(commands);
    }

    private static async Task EmptySnapshot()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        var (snapshot,commands)=await TraceSnapshot(()=>store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token));
        Check.Equal(account.OwnerGuid,snapshot.OwnerGuid);Check.Equal(account.Epoch,snapshot.Epoch);
        Check.Equal(0,snapshot.Characters.Length);Check.True(snapshot.Selected is null);
        Check.Equal(LocalEntryPhase.CharacterList,snapshot.Phase);
        Check.Equal(0L,snapshot.Exchange.Total);Check.Equal(LocalAccountPremium.Empty,snapshot.Premium);
        RequireOneSnapshotCommand(commands);
    }

    private static async Task ReaderCancellation()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var db=await fixture.Factory.OpenAsync(token);
        using(var seed=db.CreateCommand())
        {
            seed.CommandText="CREATE TABLE cancellation_probe(id int PRIMARY KEY) ENGINE=InnoDB; INSERT INTO cancellation_probe VALUES(1)";
            await seed.ExecuteNonQueryAsync(token);
        }
        await using var transaction=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,token);
        using(var command=db.CreateCommand())
        {
            // Standalone SELECT SLEEP returns 1 on interruption without an
            // error. Make SLEEP part of a real query so cancellation interrupts
            // the statement instead of exercising that documented exception.
            command.Transaction=transaction;command.CommandText="SELECT 1; SELECT id FROM cancellation_probe WHERE SLEEP(5)=0";
            await using var reader=await command.ExecuteReaderAsync(token);
            Check.True(await reader.ReadAsync(token));Check.Equal(1L,Convert.ToInt64(reader.GetValue(0)));
            using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);
            cancellation.CancelAfter(TimeSpan.FromMilliseconds(150));
            await Check.ThrowsAsync<OperationCanceledException>(async()=>
            {
                // Servers can send the second result header before evaluating
                // SLEEP. Await its row too so cancellation always interrupts
                // active command execution after the first result was consumed.
                if(await reader.NextResultAsync(cancellation.Token))
                    await reader.ReadAsync(cancellation.Token);
            });
            Check.True(cancellation.IsCancellationRequested);
        }
        // The same physical session and transaction must accept another
        // command after disposal, rather than hiding a poisoned pooled slot.
        using(var healthy=db.CreateCommand())
        {
            healthy.Transaction=transaction;healthy.CommandText="SELECT 1";
            Check.Equal(1L,Convert.ToInt64(await healthy.ExecuteScalarAsync(token)));
        }
        await transaction.RollbackAsync(token);
    }

    private static async Task SnapshotWithoutGlobal()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        await using var db=await fixture.Factory.OpenAsync(token);
        await SeedInvalidForeignProfile(db,token);
        await using var transaction=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,token);
        using(var change=db.CreateCommand())
        {
            change.Transaction=transaction;
            change.CommandText="UPDATE local_entry_accounts SET character_slot_expansion=7 WHERE account=@account";
            change.Parameters.AddWithValue("@account",account.Account);
            Check.Equal(1,await change.ExecuteNonQueryAsync(token));
        }
        var (snapshot,commands)=await TraceSnapshot(()=>ReadSnapshot(store,db,transaction,account.Account,token));
        Check.Equal(account.OwnerGuid,snapshot.OwnerGuid);Check.Equal(0,snapshot.Characters.Length);
        Check.Equal((byte)7,snapshot.Premium.CharacterSlotExpansion);
        // Skipping the global pass must not silently add one: the foreign
        // profile is malformed while this account's complete snapshot is valid.
        await Check.ThrowsAsync<InvalidDataException>(()=>ReadGlobal(store,db,transaction,snapshot,token));
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>ReadSnapshot(store,db,transaction,"cloud:2",token));
        await Healthy(db,transaction,token);
        await transaction.RollbackAsync(token);
        await using var restored=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,token);
        Check.Equal(account.Premium.CharacterSlotExpansion,(await ReadSnapshot(store,db,restored,account.Account,token)).Premium.CharacterSlotExpansion);
        await restored.CommitAsync(token);
        RequireOneSnapshotCommand(commands,includeGlobal:false);
    }

    private static async Task IndependentGlobal()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var token=deadline.Token;
        await using var fixture=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(fixture);
        var store=new MySqlStateStore(lease);
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        await using var db=await fixture.Factory.OpenAsync(token);
        await SeedInvalidForeignProfile(db,token);
        string[] commands;
        await using(var transaction=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,token))
        {
            await Check.ThrowsAsync<InvalidDataException>(()=>ReadGlobal(store,db,transaction,account,token));
            await Healthy(db,transaction,token);
            using(var repair=db.CreateCommand())
            {
                repair.Transaction=transaction;repair.CommandText="UPDATE local_entry_characters SET gameplay_json='{}' WHERE id=65000";
                Check.Equal(1,await repair.ExecuteNonQueryAsync(token));
            }
            var (index,traced)=await TraceSnapshot(()=>ReadGlobal(store,db,transaction,account,token));commands=traced;
            Check.Equal(0,index.Identities.Count);Check.Equal(0,index.Serials.Count);
            // This fixture repairs only its synthetic profile; persist that
            // repair before testing a missing result source in a new transaction.
            await transaction.CommitAsync(token);
        }
        using(var drop=db.CreateCommand())
        {drop.CommandText="DROP TABLE local_fate_exchange_purchases";await drop.ExecuteNonQueryAsync(token);}
        await using(var transaction=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,token))
        {
            await Check.ThrowsAsync<MySqlException>(()=>ReadGlobal(store,db,transaction,account,token));
            await Healthy(db,transaction,token);
            await transaction.RollbackAsync(token);
        }
        RequireOneSnapshotCommand(commands,globalOnly:true);
    }

    private static Task<LocalAccountSnapshot> ReadSnapshot(MySqlStateStore store,MySqlConnection db,
        MySqlTransaction transaction,string account,CancellationToken token)=>(Task<LocalAccountSnapshot>)
        typeof(MySqlStateStore).GetMethod("ReadLocalSnapshot",BindingFlags.NonPublic|BindingFlags.Instance)!
            .Invoke(store,[db,transaction,token,account,false,default(ImmutableArray<LocalCharacter>)])!;

    private static Task<(HashSet<Guid> Identities,HashSet<uint> Serials)> ReadGlobal(MySqlStateStore store,MySqlConnection db,
        MySqlTransaction transaction,LocalAccountSnapshot account,CancellationToken token)=>(Task<(HashSet<Guid>,HashSet<uint>)>)
        typeof(MySqlStateStore).GetMethod("ReadGlobalAssetIdentityIndex",BindingFlags.NonPublic|BindingFlags.Instance)!
            .Invoke(store,[db,transaction,account,token])!;

    private static async Task SeedInvalidForeignProfile(MySqlConnection db,CancellationToken token)
    {
        using var seed=db.CreateCommand();seed.CommandText="""
            INSERT INTO local_entry_accounts(account,phase) VALUES('cloud:1',5);
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json)
                VALUES(65000,'cloud:1',0,'BatchForeign','batchforeign',0,1,1,0,'{"Values":{}}',REPEAT('A',64),38,1,450,234,5,0,100,'null');
            INSERT INTO local_character_receipts(character_id) VALUES(65000)
            """;
        await seed.ExecuteNonQueryAsync(token);
    }

    private static async Task Healthy(MySqlConnection db,MySqlTransaction transaction,CancellationToken token)
    {
        using var command=db.CreateCommand();command.Transaction=transaction;command.CommandText="SELECT 1";
        Check.Equal(1L,Convert.ToInt64(await command.ExecuteScalarAsync(token)));
    }

    internal static async Task<(T Snapshot,string[] Commands)> TraceSnapshot<T>(Func<Task<T>> read)
    {
        // Reuse the connector 2.6.2 ActivitySource contract already exercised by
        // MainlineCommunicatorTests: one Execute activity per command, scoped
        // by this trace so unrelated test/heartbeat connections cannot count.
        using var scope=new Activity("SnapshotBatchProbe").SetIdFormat(ActivityIdFormat.W3C).Start();
        var trace=scope.TraceId;var commands=new ConcurrentQueue<string>();
        using var listener=new ActivityListener
        {
            ShouldListenTo=source=>source.Name=="MySqlConnector",
            Sample=(ref ActivityCreationOptions<ActivityContext> options)=>
                options.TraceId==trace?ActivitySamplingResult.AllData:ActivitySamplingResult.None,
            ActivityStopped=activity=>
            {
                if(activity.TraceId==trace&&activity.OperationName=="Execute"
                    &&(activity.GetTagItem("db.query.text")??activity.GetTagItem("db.statement")) is string sql)
                    commands.Enqueue(sql);
            }
        };
        ActivitySource.AddActivityListener(listener);
        var snapshot=await read();
        return(snapshot,commands.ToArray());
    }

    private static void RequireOneSnapshotCommand(string[] commands,bool includeGlobal=true,bool globalOnly=false)
    {
        string[] markers=
        [
            "SELECT owner,epoch,phase,selected_id,cera,asset_revision",
            "SELECT id,storage_slot,name,job,level,created,revision,stats_json",
            "FROM local_weapon_assets w JOIN local_entry_characters c",
            "FROM local_item_assets i JOIN local_entry_characters c",
            "SELECT COUNT(*) FROM local_fate_exchange_purchases WHERE account=@account",
            "SELECT p.product_id,p.period,p.period_key,p.buyer_character_id",
            "SELECT premium_type,expires_at FROM local_account_premium WHERE account=@account",
            "SELECT slot,expires_at FROM local_account_character_services WHERE account=@account",
            "SELECT state_json FROM local_account_battle_pass WHERE account=@account",
            globalOnly?"SELECT instance_id,location FROM local_weapon_assets":"SELECT w.instance_id,w.location,w.account=@account FROM related",
            globalOnly?"SELECT receipt_grants_json FROM local_fate_exchange_purchases":"UNION ALL SELECT p.receipt_grants_json,0,p.account=@account,NULL,1 FROM related",
            // Complete profiles authenticate the base bytes and mailbox generation. Scoped rows may omit unrelated mail.
            globalOnly?",level,job,CONCAT(OCTET_LENGTH(gameplay_json),':',SHA2(gameplay_json,256),IF(mh.payload IS NULL,'',CONCAT(':',CONVERT(mh.payload USING ascii)))) FROM local_entry_characters c LEFT JOIN local_character_mail_rows mh ON mh.character_id=c.id AND mh.kind=0 AND mh.entry_key=X'' WHERE account<>@account":
                ",level,job,CASE WHEN mh.payload IS NOT NULL AND r.has_mail_match=0 THEN CONCAT('scope-no-mail:',CONCAT(OCTET_LENGTH(gameplay_json),':',SHA2(gameplay_json,256),IF(mh.payload IS NULL,'',CONCAT(':',CONVERT(mh.payload USING ascii))))) ELSE CONCAT(OCTET_LENGTH(gameplay_json),':',SHA2(gameplay_json,256),IF(mh.payload IS NULL,'',CONCAT(':',CONVERT(mh.payload USING ascii)))) END,2 FROM (SELECT reference,MAX(source=6) AS has_mail_match FROM related"
        ];
        var matched=commands.Select(sql=>Regex.Replace(sql,@"\s+"," ").Trim())
            .Where(sql=>markers.Any(marker=>sql.Contains(marker,StringComparison.OrdinalIgnoreCase))).ToArray();
        // A missing tracer must fail clearly instead of making zero commands
        // look like a successful reduction in database round trips.
        Check.True(matched.Length>0,"MySqlConnector Execute activities did not expose snapshot SQL.");
        Check.Equal(1,matched.Length);
        string[] expected=globalOnly?markers[9..]:includeGlobal?markers:markers[..9];
        foreach(string marker in expected)
            Check.True(matched[0].Contains(marker,StringComparison.OrdinalIgnoreCase),"The one snapshot command omitted a required result set: "+marker);
        var statements=matched[0].Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        // The scoped query returns the physical, grant and profile sources in one
        // tagged result set. The standalone global audit still returns three.
        Check.Equal(globalOnly?3:includeGlobal?10:9,statements.Length);
        if(!globalOnly)Check.True(statements[0].Contains("character_slot_expansion",StringComparison.OrdinalIgnoreCase));
    }
}
