using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class LocalGuildAuthenticationUpgradeTests
{
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Registered cloud authentication preflights exact services-v1 memo and medal schemas and preserves populated local guild assets",ServicesV1);
        yield return("Pristine unregistered services-v1 cloud authentication upgrades exact empty guild tables and first-writer policy",PristineServicesV1);
    }
    private static async Task ServicesV1()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        var prepared=await MySqlSchemaMigrations.PrepareAsync(database.Factory,CloudAccountSchema.Manifest.Split(','),token,freshCloudOnly:true);
        await MySqlReleaseInitialization.InitializeAsync(database.Factory,prepared.DatabaseId,token,CloudAccountSchema.Manifest);
        await MySqlStorageActivation.ActivateFreshCloudAsync(database.Factory,prepared.DatabaseId,token,CloudAccountSchema.Manifest);
        LocalSocialParticipant saved;LocalGuildSnapshot guild;
        await using(var writer=await MySqlWriteLease.AcquireAsync(database.Factory,prepared.DatabaseId,token,expectedModules:CloudAccountSchema.Manifest))
        {
            var store=LocalGuildMembershipMySqlTests.Store(writer);
            saved=await LocalGuildMembershipMySqlTests.Create(store,Guid.NewGuid(),"local","AuthGuildOwner",token);
            using(var create=await store.PrepareGuildCreateAsync(saved.Account,saved.Assets!,"AuthGuild",LocalGuildMembershipMySqlTests.Definition,token))
            {create.Commit();saved=new(create.ProposedAccount,create.ProposedAssets);}
            guild=(await store.ReadGuildAsync(saved.Account,token))!;
            using(var notice=await store.PrepareGuildServicesAsync(saved.Account,LocalGuildServicesRules.Plan(saved.Account,guild,new(154,"Preserved authentication notice")),token))
            {notice.Commit();guild=notice.Guild;}
            using(var memo=await store.PrepareGuildServicesAsync(saved.Account,LocalGuildServicesRules.Plan(saved.Account,guild,new(224,"Saved auth memo")),token))
            {memo.Commit();guild=memo.Guild;}
            var grant=LocalGiftBoxRules.Grant(MedalDropTests.Template,1,DateTimeOffset.UtcNow);
            var next=LocalAssetsRules.PlanGrant(saved.Account,saved.Assets!,grant);
            using var items=await store.PrepareGameplayChangeAsync(saved.Account,saved.Assets!,saved.Account.Selected!,next,token);
            items.Commit();saved=new(items.ProposedAccount,items.ProposedAssets);
        }
        await using var db=await database.Factory.OpenAsync(token);
        using var sql=db.CreateCommand();
        // The original services schema predates the format-6 identity triggers.
        await LocalGuildTests.RestoreEmptyLegacyWeapons(db);
        sql.CommandText=LocalGuildGrowthMySqlTests.RemoveProgressSql+LocalGuildGrowthMySqlTests.RestoreOldMemoCheck
            +LocalGuildGrowthMySqlTests.RestoreOldItemSlots+"UPDATE s9a1_storage_state SET format_version=5 WHERE singleton=1;";
        await sql.ExecuteNonQueryAsync(token);
        foreach(string name in new[]{"local_entry_accounts","local_guild_services","local_item_assets"})
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(table=>table.Name==name),token);
        sql.CommandText="SELECT COUNT(*) FROM local_entry_accounts WHERE account<>'local'";
        Check.Equal(0L,Convert.ToInt64(await sql.ExecuteScalarAsync(token)));
        var state=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token))!;
        var extended=await MySqlSchemaMigrations.EnableCloudAuthenticationAsync(database.Factory,state.DatabaseId,token);
        Check.Equal(state with{Modules=CloudAccountSchema.Manifest},extended);
        // Registering the module does not authorise a writer on the old inventory layout.
        Check.Equal(extended,await MySqlSchemaMigrations.PrepareAsync(database.Factory,extended.Modules.Split(','),
            token,state.DatabaseId,activeCloudOnly:true));
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,extended.Modules,token);
        Check.Equal(extended,await MySqlSchemaMigrations.EnableCloudAuthenticationAsync(database.Factory,state.DatabaseId,token));
        sql.CommandText="SELECT COUNT(*) FROM accounts";Check.Equal(0L,Convert.ToInt64(await sql.ExecuteScalarAsync(token)));
        sql.CommandText="SELECT COUNT(*) FROM local_entry_accounts WHERE account<>'local'";
        Check.Equal(0L,Convert.ToInt64(await sql.ExecuteScalarAsync(token)));
        await database.Factory.ClearPoolAsync();
        await using var restarted=await MySqlWriteLease.AcquireAsync(database.Factory,state.DatabaseId,token,expectedModules:CloudAccountSchema.Manifest);
        var restored=LocalGuildMembershipMySqlTests.Store(restarted);
        var account=await restored.ReadLocalEntryAsync(saved.Account.OwnerGuid,saved.Account.Epoch,token);
        Check.True(LocalAssetsRules.SameAccountFacts(saved.Account,account));
        Check.True(LocalItemRules.SameAssets(saved.Assets!,await restored.ReadAssetsAsync(account,token)));
        var current=(await restored.ReadGuildAsync(account,token))!;
        Check.True(LocalGuildLifecycleRules.SameGuild(guild,current));
        Check.Equal(guild.Notice,current.Notice);Check.Equal(guild.MemberMemos[saved.Account.Selected!.Id],current.MemberMemos[saved.Account.Selected.Id]);
        Check.True(LocalGuildGrowthRules.Same(LocalGuildProgressState.Empty(guild.Id),current.Progress));
    }
    private static async Task PristineServicesV1()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        var prepared=await MySqlSchemaMigrations.PrepareAsync(database.Factory,["foundation","local-entry"],token);
        await MySqlReleaseInitialization.InitializeAsync(database.Factory,prepared.DatabaseId,token);
        await MySqlStorageActivation.ActivateFreshCloudAsync(database.Factory,prepared.DatabaseId,token);
        await using var db=await database.Factory.OpenAsync(token);using var sql=db.CreateCommand();
        // The original services schema predates the format-6 identity triggers.
        await LocalGuildTests.RestoreEmptyLegacyWeapons(db);
        sql.CommandText=LocalGuildGrowthMySqlTests.RemoveProgressSql+LocalGuildGrowthMySqlTests.RestoreOldMemoCheck
            +LocalGuildGrowthMySqlTests.RestoreOldItemSlots+"UPDATE s9a1_storage_state SET format_version=5 WHERE singleton=1;";
        await sql.ExecuteNonQueryAsync(token);
        foreach(string name in new[]{"local_entry_accounts","local_guild_services","local_item_assets"})
            await MySqlSchemaValidator.ValidateTableAsync(db,MySqlSchemaDefinition.PreGuildProgressLocalEntry.Single(table=>table.Name==name),token);
        sql.CommandText="SELECT (SELECT COUNT(*) FROM local_guilds)+(SELECT COUNT(*) FROM local_guild_services)+(SELECT COUNT(*) FROM local_item_assets)";
        Check.Equal(0L,Convert.ToInt64(await sql.ExecuteScalarAsync(token)));
        var state=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",token))!;
        Check.Equal(1L,state.WriterGeneration);Check.Equal(MySqlReleaseInitialization.Manifest,state.Modules);
        var extended=await MySqlSchemaMigrations.EnableCloudAuthenticationAsync(database.Factory,state.DatabaseId,token);
        Check.Equal(state with{Modules=CloudAccountSchema.Manifest},extended);
        // Registering the module does not authorise a writer on the old inventory layout.
        Check.Equal(extended,await MySqlSchemaMigrations.PrepareAsync(database.Factory,extended.Modules.Split(','),
            token,state.DatabaseId,activeCloudOnly:true));
        await MySqlSchemaMigrations.ValidateBusinessTablesAsync(db,extended.Modules,token);
        Check.Equal(extended,await MySqlSchemaMigrations.EnableCloudAuthenticationAsync(database.Factory,state.DatabaseId,token));
        sql.CommandText="SELECT COUNT(*) FROM local_entry_accounts WHERE account='local' AND cera=1000000";
        Check.Equal(1L,Convert.ToInt64(await sql.ExecuteScalarAsync(token)));
        sql.CommandText="SELECT (SELECT COUNT(*) FROM accounts)+(SELECT COUNT(*) FROM local_entry_accounts WHERE account<>'local')";
        Check.Equal(0L,Convert.ToInt64(await sql.ExecuteScalarAsync(token)));
        await using var writer=await MySqlWriteLease.AcquireAsync(database.Factory,state.DatabaseId,token,expectedModules:CloudAccountSchema.Manifest);
        Check.Equal(2L,writer.Generation);
    }
}
