using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LocalGuildGrowthMySqlTests
{
    private static LocalGuildGrowthDefinition Definition=>LocalGuildGrowthCatalog.Parse(LocalGuildGrowthTests.GuildText,LocalGuildGrowthTests.GuardianReformText);
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Guild growth MySQL point purchases preserve personal revisions move receipt cargo UID and permanent replay",Purchases);
        yield return("Guild growth MySQL paid cargo and legacy donation conserve exact debits with rollback and cold replay",Payments);
        yield return("Guild guardian MySQL promotion rolls back both debits and cold-replays its deadline after commit",GuardianPromotion);
        yield return("Guild growth uncertain MySQL COMMIT preserves its original error and cold-recovers only durable debit and receipt",UnknownCommit);
        yield return("Guild growth exact services-v1 migration preserves guild cargo UID notice memo and wallets and rejects unsafe prefixes",Schema);
        yield return("Guild progress cold SQL reads reject missing required balances and unknown fields while preserving supported init defaults",ProgressDocuments);
    }
    private static async Task GuardianPromotion()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token=timeout.Token;
        await using var fixture=await Fixture.Create(token);
        await fixture.Sql("UPDATE local_guild_progress SET state_json=JSON_SET(CONVERT(state_json USING utf8mb4),'$.PublicFunds',100000,'$.GuildCrystal',1,'$.Experience',1350000)");
        var before=await fixture.Read();
        var time=DateTimeOffset.FromUnixTimeSeconds(2000000000);
        var request=new LocalGuildGrowthCommand(1762,LocalGuildGrowthRules.GuildGuardianNpc,70,70,true){HallTime=time};
        string facts=await fixture.Facts();
        using(var abandoned=await fixture.Store.PrepareGuildGrowthAsync(fixture.Account,fixture.Assets,before,request,Definition,token)){}
        Check.Equal(facts,await fixture.Facts());
        var changed=await fixture.Apply(request);
        Check.Equal(0U,changed.Progress.PublicFunds);
        Check.Equal(0U,changed.Progress.GuildCrystal);
        Check.Equal(time.AddDays(5).ToUnixTimeSeconds(),changed.Progress.Guardian!.UpgradeEndsAt);
        await fixture.Database.Factory.ClearPoolAsync();
        var cold=Store(fixture.Lease);
        var restored=await cold.ReadGuildGrowthAsync(fixture.Account,token);
        Check.True(LocalGuildGrowthRules.Same(changed.Progress,restored.Progress));
        using(var replay=await cold.PrepareGuildGrowthAsync(fixture.Account,fixture.Assets,before,
            request with{NativeRequestIsNew=false,HallTime=time.AddDays(6)},Definition,token))
        {
            Check.Equal(LocalGuildGrowthStatus.Replayed,replay.ResultKind);
            Check.Equal((byte)1,LocalGuildGrowthRules.Hall(replay.Progress,Definition,time.AddDays(6)).Class);
            replay.Commit();
        }
        Check.Equal(1L,await fixture.Count("SELECT COUNT(*) FROM local_guild_progress_receipts"));
    }
    private sealed class CargoPolicy:ILocalGuildCargoPolicy
    {
        public ushort InitialCapacity=>8;public ushort MaximumCapacity=>56;
        public void Prepare(IEnumerable<LocalItemAsset> rows){}
        public bool CanStore(LocalItemAsset row)=>true;
    }
    private static readonly CargoPolicy Policy=new();
    private static MySqlStateStore Store(MySqlWriteLease lease)
    {
        var store=LocalGuildMembershipMySqlTests.Store(lease);
        store.BindGuildCargoPolicy(Policy);store.BindGuildGrowthDefinition(Definition);return store;
    }
    internal sealed class Fixture(MySqlTestDatabase database,MySqlWriteLease lease,MySqlStateStore store,bool owns,CancellationToken token):IAsyncDisposable
    {
        public MySqlTestDatabase Database=>database;
        public MySqlWriteLease Lease=>lease;
        public MySqlStateStore Store=>store;
        public LocalSocialParticipant Participant {get;set;}=null!;
        public LocalAccountSnapshot Account=>Participant.Account;
        public LocalAssetsSnapshot Assets=>Participant.Assets!;
        public Task<LocalGuildGrowthSnapshot> Read()=>store.ReadGuildGrowthAsync(Account,token).AsTask();
        public async Task Sql(string sql)
        {await using var db=await database.Factory.OpenAsync(token);using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync(token);}
        public async Task<long> Count(string sql)
        {await using var db=await database.Factory.OpenAsync(token);using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToInt64(await command.ExecuteScalarAsync(token));}
        public async Task<string> Facts()=>JsonSerializer.Serialize(new{Personal=await store.ReadSocialParticipantAsync(Account,token),Growth=await Read(),
            Receipts=await Count("SELECT COUNT(*) FROM local_guild_progress_receipts")});
        public async Task<LocalGuildGrowthSnapshot> Apply(LocalGuildGrowthCommand command)
        {
            using var write=await store.PrepareGuildGrowthAsync(Account,Assets,await Read(),command,Definition,token);
            Check.Equal(LocalGuildGrowthStatus.Changed,write.ResultKind);write.Commit();Participant=new(write.ProposedAccount,write.ProposedAssets);
            return new(write.Guild,write.Progress,write.Cargo);
        }
        public async ValueTask DisposeAsync()
        {await lease.DisposeAsync();if(owns)await database.DisposeAsync();}
        public static async Task<Fixture> Create(CancellationToken token,MySqlTestDatabase? database=null,bool progress=true,Guid? owner=null)
        {
            bool owns=database is null;database??=await MySqlTestDatabase.CreateAsync(token);MySqlWriteLease? lease=null;
            try
            {
                lease=await MySqlLocalEntryTests.Activate(database);var store=LocalGuildGrowthMySqlTests.Store(lease);var f=new Fixture(database,lease,store,owns,token);
                var person=await LocalGuildMembershipMySqlTests.Create(store,owner??Guid.NewGuid(),"cloud:211","GrowthOwner",token);
                using(var guild=await store.PrepareGuildCreateAsync(person.Account,person.Assets!,"Growth",LocalGuildMembershipMySqlTests.Definition,token))
                {guild.Commit();person=new(guild.ProposedAccount,guild.ProposedAssets);}
                var actor=person.Account.Selected! with{Stats=new(person.Account.Selected!.Stats.Values.SetItem(LocalGuildGrowthRules.PowerWarStat,2500).SetItem("growth_unrelated",13))};
                var coupon=new LocalItemTemplate(3261,LocalItemKind.Stackable,57,104,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('B',64))
                    {WeaponQualification=LocalWeaponQualification.None};
                var held=new LocalItemTemplate(110,LocalItemKind.Stackable,57,104,ushort.MaxValue,100,0,1,1,new string('C',64))
                    {WeaponQualification=LocalWeaponQualification.None};
                var assets=LocalAssetMutations.PlanChange(person.Account,person.Assets!,[],
                    [new(coupon,2000,new(0,0)),new(held,5,new(0,0))],new(Gold:3000000-person.Assets!.Gold),nextCharacter:actor);
                using(var seed=await store.PrepareGameplayChangeAsync(person.Account,person.Assets!,actor,assets,token))
                {seed.Commit();person=new(seed.ProposedAccount,seed.ProposedAssets);}
                var cargo=await store.ReadGuildCargoAsync(person.Account,token);var bag=LocalItemRules.All(person.Assets!).Single(i=>i.Template.TemplateId==110);
                var plan=LocalGuildCargoRules.Plan(person.Account,person.Assets!,cargo,new(247,0,bag.Slot,110,5,0),Policy);
                using(var push=await store.PrepareGuildCargoAsync(person.Account,person.Assets!,cargo,plan,Policy,token))
                {push.Commit();person=new(push.ProposedAccount,push.ProposedAssets);}
                f.Participant=person;
                if(progress)
                {
                    var snapshot=await f.Read();var state=snapshot.Progress with{GuildPoints=1000000,PublicFunds=77,Experience=123,
                        DungeonGauges=ImmutableDictionary<uint,uint>.Empty.Add(8500,3)};
                    await using var db=await database.Factory.OpenAsync(token);using var sql=db.CreateCommand();
                    sql.CommandText="INSERT INTO local_guild_progress(guild_id,revision,state_json) VALUES(@guild,@revision,@state)";
                    sql.Parameters.AddWithValue("@guild",(long)state.GuildId);sql.Parameters.AddWithValue("@revision",state.Revision);
                    sql.Parameters.AddWithValue("@state",JsonSerializer.SerializeToUtf8Bytes(state));await sql.ExecuteNonQueryAsync(token);
                }
                return f;
            }
            catch{if(lease is not null)await lease.DisposeAsync();if(owns)await database.DisposeAsync();throw;}
        }
    }
    private static async Task Purchases()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var f=await Fixture.Create(token);var before=await f.Read();var account=f.Account;var assets=f.Assets;
        var move=new LocalAssetMove(1,0,57,3261,1,0,58,0,0,uint.MaxValue,0,0);
        f.Participant=f.Participant with{Assets=assets with{LastMove=new(move,new(0,57,1,0,58),assets.Revision)}};
        var moveReceipt=f.Assets.LastMove;var request=new LocalGuildGrowthCommand(753,11,10,10,true);
        var expanded=await f.Apply(request);
        Check.Equal((ushort)24,expanded.Cargo.Capacity);Check.Equal(990000U,expanded.Progress.GuildPoints);
        Check.Equal(account.Selected!.Revision,f.Account.Selected!.Revision);Check.Equal(assets.Revision,f.Assets.Revision);
        Check.True(LocalAssetsRules.SameAccountFacts(account,f.Account));Check.True(LocalItemRules.SameAssets(assets,f.Assets));Check.Equal(moveReceipt,f.Assets.LastMove);
        Check.True(LocalItemRules.Same(before.Cargo.Items.Single(),expanded.Cargo.Items.Single()));
        var membership=await f.Apply(new(753,16,11,11,true));Check.Equal((ushort)500,membership.Progress.MemberCapacity);
        string facts=await f.Facts();long revision=membership.Progress.Revision;
        using(var replay=await f.Store.PrepareGuildGrowthAsync(f.Account,f.Assets,before,request with{NativeRequestIsNew=false},Definition,token))
        {Check.Equal(LocalGuildGrowthStatus.Replayed,replay.ResultKind);Check.Equal(moveReceipt,replay.ProposedAssets.LastMove);replay.Commit();}
        Check.Equal(facts,await f.Facts());Check.Equal(revision,(await f.Read()).Progress.Revision);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var bad=await f.Store.PrepareGuildGrowthAsync(f.Account,f.Assets,await f.Read(),request with{Argument=12,NativeRequestIsNew=false},Definition,token);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var old=await f.Store.PrepareGuildGrowthAsync(f.Account,f.Assets,await f.Read(),new(753,12,12,12,false),Definition,token);});
        var next=new LocalGuildGrowthCommand(753,12,12,12,true);
        using(var abandoned=await f.Store.PrepareGuildGrowthAsync(f.Account,f.Assets,await f.Read(),next,Definition,token)){}
        Check.Equal(facts,await f.Facts());
        await f.Sql("CREATE TRIGGER guild_growth_fail BEFORE UPDATE ON local_guild_progress FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic guild growth rollback'");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await f.Store.PrepareGuildGrowthAsync(f.Account,f.Assets,await f.Read(),next,Definition,token);});Check.Equal(facts,await f.Facts());}
        finally{await f.Sql("DROP TRIGGER guild_growth_fail");}
        await f.Database.Factory.ClearPoolAsync();var cold=Store(f.Lease);var restored=await cold.ReadGuildGrowthAsync(f.Account,token);
        Check.True(LocalGuildGrowthRules.Same(membership.Progress,restored.Progress));Check.True(LocalGuildCargoRules.Same(membership.Cargo,restored.Cargo));
        Check.Equal((ushort)500,(await cold.ReadGuildAsync(f.Account,token))!.Progress.MemberCapacity);
    }
    private static async Task Payments()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var f=await Fixture.Create(token);var before=await f.Read();var account=f.Account;var assets=f.Assets;
        var coupons=LocalItemRules.All(assets).Where(i=>i.Template.TemplateId==3261).OrderBy(i=>i.Slot).ToArray();Check.Equal(2,coupons.Length);
        var upgrade=new LocalGuildGrowthCommand(265,0,20,20,true);string facts=await f.Facts();
        using(var abandoned=await f.Store.PrepareGuildGrowthAsync(account,assets,before,upgrade,Definition,token)){}
        Check.Equal(facts,await f.Facts());
        await f.Sql("CREATE TRIGGER guild_growth_payment_fail BEFORE UPDATE ON local_guild_progress FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic debit rollback'");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var failed=await f.Store.PrepareGuildGrowthAsync(account,assets,before,upgrade,Definition,token);});Check.Equal(facts,await f.Facts());}
        finally{await f.Sql("DROP TRIGGER guild_growth_payment_fail");}
        var paid=await f.Apply(upgrade);Check.Equal(2000000L,f.Assets.Gold);Check.Equal(500L,f.Account.Selected!.Stats.Values[LocalGuildGrowthRules.PowerWarStat]);
        Check.Equal(13L,f.Account.Selected.Stats.Values["growth_unrelated"]);Check.Equal((ushort)16,paid.Cargo.Capacity);
        var remaining=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==3261);Check.Equal(200U,remaining.Count);
        Check.Equal(coupons[1].InstanceId,remaining.InstanceId);Check.True(!LocalItemRules.All(f.Assets).Any(i=>i.InstanceId==coupons[0].InstanceId));
        Check.True(LocalItemRules.Same(coupons[1] with{Count=200},remaining));Check.True(LocalItemRules.Same(before.Cargo.Items.Single(),paid.Cargo.Items.Single()));
        Check.Equal(77U,paid.Progress.PublicFunds);Check.Equal(1000000U,paid.Progress.GuildPoints);Check.Equal(123UL,paid.Progress.Experience);
        var donation=new LocalGuildGrowthCommand(346,3000,21,21,true);var donated=await f.Apply(donation);
        Check.Equal(1997000L,f.Assets.Gold);Check.Equal(3000U,donated.Progress.LegacyGoldFund);Check.Equal(77U,donated.Progress.PublicFunds);
        Check.Equal(1000000U,donated.Progress.GuildPoints);Check.Equal(500L,f.Account.Selected!.Stats.Values[LocalGuildGrowthRules.PowerWarStat]);
        long assetRevision=f.Assets.Revision;long characterRevision=f.Account.Selected.Revision;facts=await f.Facts();
        foreach(var request in new[]{upgrade,donation})
        {
            using var replay=await f.Store.PrepareGuildGrowthAsync(f.Account,f.Assets,before,request with{NativeRequestIsNew=false},Definition,token);
            Check.Equal(LocalGuildGrowthStatus.Replayed,replay.ResultKind);replay.Commit();
        }
        Check.Equal(facts,await f.Facts());Check.Equal(assetRevision,f.Assets.Revision);Check.Equal(characterRevision,f.Account.Selected.Revision);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var changed=await f.Store.PrepareGuildGrowthAsync(f.Account,f.Assets,await f.Read(),donation with{Argument=4000,NativeRequestIsNew=false},Definition,token);});
        Check.Equal(facts,await f.Facts());await f.Database.Factory.ClearPoolAsync();var cold=Store(f.Lease);
        Check.True(LocalGuildGrowthRules.Same(donated.Progress,(await cold.ReadGuildGrowthAsync(f.Account,token)).Progress));
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(f.Account,token)));
    }
    // Removing guild columns alone leaves an impossible hybrid with the later
    // material and extended-cargo checks. Reuse the published pre-expansion DDL.
    internal static string LegacyCheck(string table, string check)
    {
        var definition=MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(t=>t.Name==table);
        var expression=MySqlSchemaDefinition.AccountMaterialCheck(definition,check);
        return $"ALTER TABLE {table} DROP CHECK {check}, ADD CONSTRAINT {check} CHECK ({expression});";
    }
    internal static string RestoreOldItemSlots => LegacyCheck("local_item_assets","local_item_assets_chk_5")
        + LegacyCheck("local_item_assets","local_item_assets_chk_11");
    internal static readonly string RemoveProgressSql="""
        DROP TABLE local_guild_progress_receipts;DROP TABLE local_guild_progress;
        ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_26,DROP COLUMN guild_progress_format;
        """+RestoreOldGuardianCheck;
    internal static string RestoreOldGuardianCheck
    {
        get
        {
            string sql=MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(t=>t.Name=="local_item_assets").CreateSql;
            int first=sql.IndexOf("CONSTRAINT `local_item_assets_chk_15`",StringComparison.Ordinal);
            int last=sql.IndexOf("CONSTRAINT `local_item_assets_chk_2`",first,StringComparison.Ordinal);
            return "ALTER TABLE local_item_assets DROP CHECK local_item_assets_chk_15, ADD "+sql[first..last].TrimEnd().TrimEnd(',')+";";
        }
    }
    private static async Task UnknownCommit()
    {
        foreach(bool committed in new[]{false,true})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
            await using var f=await Fixture.Create(token);var before=await f.Read();var account=f.Account;var assets=f.Assets;
            var request=new LocalGuildGrowthCommand(346,1000,40,40,true);
            var prepared=await f.Store.PrepareGuildGrowthAsync(account,assets,before,request,Definition,token);
            var transaction=(MySqlWriteTransaction)prepared.GetType().GetFields(BindingFlags.Instance|BindingFlags.NonPublic)
                .Single(field=>field.FieldType==typeof(MySqlWriteTransaction)).GetValue(prepared)!;
            if(committed)transaction.Transaction.Commit();else transaction.Transaction.Rollback();
            Exception? observed=null;try{prepared.Commit();}catch(Exception error){observed=error;}
            Check.True(observed is not null&&observed is not LocalEntryPersistenceException);
            var original=typeof(MySqlWriteTransaction).GetField("_commitFailure",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(transaction);
            Check.True(ReferenceEquals(original,observed));prepared.Dispose();
            await f.Database.Factory.ClearPoolAsync();var cold=Store(f.Lease);
            var coldAccount=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
            f.Participant=await cold.ReadSocialParticipantAsync(coldAccount,token);var restored=await cold.ReadGuildGrowthAsync(f.Account,token);
            Check.Equal(assets.Gold-(committed?1000:0),f.Assets.Gold);
            Check.Equal(committed?1000U:0U,restored.Progress.LegacyGoldFund);Check.Equal(77U,restored.Progress.PublicFunds);
            Check.Equal(committed?1L:0L,await f.Count("SELECT COUNT(*) FROM local_guild_progress_receipts"));
            Check.True(LocalGuildCargoRules.Same(before.Cargo,restored.Cargo));
            if(committed)
            {
                Check.True(LocalAssetsRules.SameAccountFacts(prepared.ProposedAccount,f.Account));
                Check.True(LocalItemRules.SameAssets(prepared.ProposedAssets,f.Assets));string facts=await f.Facts();
                using var replay=await cold.PrepareGuildGrowthAsync(f.Account,f.Assets,before,request with{NativeRequestIsNew=false},Definition,token);
                Check.Equal(LocalGuildGrowthStatus.Replayed,replay.ResultKind);replay.Commit();Check.Equal(facts,await f.Facts());
            }
            else
            {
                Check.True(LocalAssetsRules.SameAccountFacts(account,f.Account));Check.True(LocalItemRules.SameAssets(assets,f.Assets));
                await Check.ThrowsAsync<InvalidDataException>(async()=>{using var old=await cold.PrepareGuildGrowthAsync(f.Account,f.Assets,before,request with{NativeRequestIsNew=false},Definition,token);});
            }
        }
    }
    internal const string RestoreOldMemoCheck="ALTER TABLE local_guild_services DROP CHECK local_guild_services_chk_2, ADD CONSTRAINT local_guild_services_chk_2 CHECK ((length(`memos_json`) <= 16384));";
    private static async Task ProgressDocuments()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var f=await Fixture.Create(token);var before=await f.Read();string original=JsonSerializer.Serialize(before.Progress);
        async Task Set(string json)
        {
            await using var db=await f.Database.Factory.OpenAsync(token);using var command=db.CreateCommand();
            command.CommandText="UPDATE local_guild_progress SET state_json=@json WHERE guild_id=@guild";
            command.Parameters.AddWithValue("@json",System.Text.Encoding.UTF8.GetBytes(json));command.Parameters.AddWithValue("@guild",(long)before.Guild.Id);
            Check.Equal(1,await command.ExecuteNonQueryAsync(token));await f.Database.Factory.ClearPoolAsync();
        }
        try
        {
            foreach(string field in new[]{"GuildPoints","PublicFunds","Experience","MemberCapacity","PurchasedContents","Members"})
            {
                var json=System.Text.Json.Nodes.JsonNode.Parse(original)!.AsObject();Check.True(json.Remove(field));await Set(json.ToJsonString());
                var cold=Store(f.Lease);await Check.ThrowsAsync<InvalidDataException>(()=>cold.ReadGuildGrowthAsync(f.Account,token).AsTask());
            }
            var unknown=System.Text.Json.Nodes.JsonNode.Parse(original)!.AsObject();unknown["FutureCredit"]=123;await Set(unknown.ToJsonString());
            await Check.ThrowsAsync<InvalidDataException>(()=>Store(f.Lease).ReadGuildGrowthAsync(f.Account,token).AsTask());
            var supported=before.Progress with{LegacyGoldFund=0,DungeonGauges=ImmutableDictionary<uint,uint>.Empty};
            var older=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(supported))!.AsObject();
            Check.True(older.Remove("LegacyGoldFund"));Check.True(older.Remove("DungeonGauges"));await Set(older.ToJsonString());
            var restored=await Store(f.Lease).ReadGuildGrowthAsync(f.Account,token);
            Check.True(LocalGuildGrowthRules.Same(supported,restored.Progress));Check.Equal(before.Progress.GuildPoints,restored.Progress.GuildPoints);
            Check.Equal(before.Progress.PublicFunds,restored.Progress.PublicFunds);Check.Equal(before.Progress.Experience,restored.Progress.Experience);
        }
        finally{await Set(original);}
        Check.True(LocalGuildGrowthRules.Same(before.Progress,(await f.Read()).Progress));
    }
    private static async Task Schema()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(120));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        LocalAccountSnapshot account;LocalAssetsSnapshot assets;LocalGuildCargoSnapshot cargo;LocalGuildSnapshot guild;
        await using(var f=await Fixture.Create(token,database,progress:false))
        {
            guild=(await f.Read()).Guild;
            using(var notice=await f.Store.PrepareGuildServicesAsync(f.Account,LocalGuildServicesRules.Plan(f.Account,guild,new(154,"Preserved notice")),token))
            {notice.Commit();guild=notice.Guild;}
            using(var memo=await f.Store.PrepareGuildServicesAsync(f.Account,LocalGuildServicesRules.Plan(f.Account,guild,new(224,"Saved memo")),token))
            {memo.Commit();guild=memo.Guild;}
            account=f.Account;assets=f.Assets;cargo=(await f.Read()).Cargo;
        }
        async Task Sql(string text)
        {await using var db=await database.Factory.OpenAsync(token);using var sql=db.CreateCommand();sql.CommandText=text;await sql.ExecuteNonQueryAsync(token);}
        Guid databaseId;
        await using(var db=await database.Factory.OpenAsync(token))
            databaseId=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token))!.DatabaseId;
        await Sql(RemoveProgressSql+RestoreOldMemoCheck);
        var items=MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(t=>t.Name=="local_item_assets");
        await Sql(RestoreOldItemSlots);
        await using(var db=await database.Factory.OpenAsync(token))
        {
            // The pre-expansion slot guards require the legacy inventory upgrade path.
            using var version=db.CreateCommand();
            version.CommandText="UPDATE s9a1_storage_state SET format_version=13 WHERE singleton=1";
            Check.Equal(1,await version.ExecuteNonQueryAsync(token));
            await MySqlSchemaValidator.ValidateTableAsync(db,items,token);
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(t=>t.Name=="local_entry_accounts"),token);
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.GuildServicesTables.Single(),token);
        }
        // Resume after a crash created just the first empty progress table.
        await Sql(MySqlSchemaDefinition.GuildProgressTables[0].CreateSql);
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],token,databaseId));
        var state=await MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],token,databaseId,activeCloudOnly:true);
        Check.Equal(databaseId,state.DatabaseId);
        await using(var db=await database.Factory.OpenAsync(token))
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.ForModule("local-entry").Single(t=>t.Name=="local_item_assets"),token);
        await using(var lease=await MySqlWriteLease.AcquireAsync(database.Factory,state.DatabaseId,token))
        {
            var cold=Store(lease);var restored=await cold.ReadGuildGrowthAsync(account,token);
            Check.True(LocalGuildLifecycleRules.SameGuild(guild,restored.Guild));Check.True(LocalGuildCargoRules.Same(cargo,restored.Cargo));
            Check.Equal("Preserved notice",restored.Guild.Notice);Check.Equal("Saved memo",restored.Guild.MemberMemos[account.Selected!.Id]);
            Check.True(LocalItemRules.SameAssets(assets,await cold.ReadAssetsAsync(account,token)));
            Check.True(LocalAssetsRules.SameAccountFacts(account,(await cold.ReadSocialParticipantAsync(account,token)).Account));
            Check.True(LocalGuildGrowthRules.Same(LocalGuildProgressState.Empty(guild.Id),restored.Progress));
        }
        await Sql(RestoreOldGuardianCheck);
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],token,state.DatabaseId));
        await Sql("ALTER TABLE local_item_assets DROP CHECK local_item_assets_chk_15, ADD CONSTRAINT local_item_assets_chk_15 CHECK ("+MySqlSchemaDefinition.GuildGuardianGemCheck+")");
        await Sql(RestoreOldMemoCheck);
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],token,state.DatabaseId));
        await Sql("ALTER TABLE local_guild_services DROP CHECK local_guild_services_chk_2, ADD CONSTRAINT local_guild_services_chk_2 CHECK ((length(`memos_json`) <= 131072))");
        await Sql("DROP TABLE local_guild_progress_receipts");
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],token,state.DatabaseId));
        await Sql(MySqlSchemaDefinition.GuildProgressTables[1].CreateSql);
        await Sql("ALTER TABLE local_entry_accounts DROP CHECK local_entry_accounts_chk_26,DROP COLUMN guild_progress_format;");
        // The narrowed/widened memo check is also an allowed empty DDL prefix.
        await Sql($"INSERT INTO local_guild_progress_receipts(guild_id,source_key,character_id,created,input_json,result_json) VALUES({guild.Id},'unreviewed',{account.Selected!.Id},1,'{{}}','{{}}')");
        await Check.ThrowsAsync<InvalidDataException>(()=>MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],token,state.DatabaseId));
        await using(var db=await database.Factory.OpenAsync(token))
        {
            using var count=db.CreateCommand();count.CommandText="SELECT COUNT(*) FROM local_guild_progress_receipts";Check.Equal(1L,Convert.ToInt64(await count.ExecuteScalarAsync(token)));
            count.CommandText="SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='local_entry_accounts' AND COLUMN_NAME='guild_progress_format'";
            Check.Equal(0L,Convert.ToInt64(await count.ExecuteScalarAsync(token)));
        }
    }
}
