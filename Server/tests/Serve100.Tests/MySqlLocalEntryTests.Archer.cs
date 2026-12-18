using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalEntryTests
{
    private static async Task ArcherSchemaMigration()
    {
        await using var fixture=await MySqlTestDatabase.CreateAsync();
        Guid databaseId;
        LocalCharacter oldCharacter;
        await using(var lease=await Activate(fixture))
        {
            var store=new MySqlStateStore(lease);
            var list=await Roster(store,Guid.NewGuid());
            list=Commit(await store.PrepareCreateAsync(list,"原有角色",Template,100,default));
            oldCharacter=list.Characters.Single();
            // Fresh schema permits Archer; abandoning the prepared write rolls back ID and row.
            using(var abandoned=await store.PrepareCreateAsync(list,"未提交弓手",Template with {Job=16},101,default))
                Check.Equal((byte)16,abandoned.Proposed.Characters.Last().Job);
            Check.Equal(1,(await store.ReadLocalEntryAsync(list.OwnerGuid,list.Epoch,default)).Characters.Length);
            await store.ReleaseOwnerAsync(list.OwnerGuid,default);
        }
        await using(var db=await fixture.Factory.OpenAsync(default))
        {
            databaseId=(await MySqlSchemaMigrations.ReadStateAsync(db,null,"",default))!.DatabaseId;
            using var sql=db.CreateCommand();
            // Restore the published predecessor, not a format-12 job limit on a
            // format-14 character table. Keep the character and all its children.
            sql.CommandText="""
                ALTER TABLE local_entry_characters DROP CHECK local_entry_characters_chk_4,
                    DROP CHECK local_entry_characters_chk_28, DROP COLUMN extended_cargo_capacity,
                    ADD CONSTRAINT local_entry_characters_chk_4 CHECK ((`job` between 0 and 15));
                DROP TABLE local_account_client110_keys;
                UPDATE s9a1_storage_state SET format_version=12 WHERE singleton=1
                """;
            await sql.ExecuteNonQueryAsync();
            var published=MySqlSchemaDefinition.BeforeArcher;
            await MySqlSchemaValidator.ValidateTableAsync(db,published.Single(t=>t.Name=="local_entry_characters"),default);
            // The same stopped upgrade crosses the later premium, cargo and material constraints.
            foreach(var (name,checks) in new (string Table,int[] Checks)[]
            {
                ("local_account_premium",[1]), ("local_item_assets",[5,11]),
                ("local_weapon_assets",[16]), ("local_asset_position_registry",[2])
            })
            {
                var table=published.Single(t=>t.Name==name);
                foreach(int number in checks)
                {
                    string check=$"{name}_chk_{number}";
                    string expression=MySqlSchemaDefinition.AccountMaterialCheck(table,check);
                    sql.CommandText=$"ALTER TABLE `{name}` DROP CHECK `{check}`, ADD CONSTRAINT `{check}` CHECK ({expression})";
                    await sql.ExecuteNonQueryAsync();
                }
                await MySqlSchemaValidator.ValidateTableAsync(db,table,default);
            }
            sql.CommandText="UPDATE local_entry_characters SET job=16 WHERE id=@id";
            sql.Parameters.AddWithValue("@id",oldCharacter.Id);
            try{await sql.ExecuteNonQueryAsync();throw new Exception("Old CHECK unexpectedly accepted Archer");}
            catch(MySqlException error){Check.Equal(3819,error.Number);}
        }
        await Check.ThrowsAsync<InvalidDataException>(async()=>
            await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,databaseId));
        await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,databaseId,activeCloudOnly:true);
        // The completed upgrade is restartable and does not rewrite old gameplay.
        await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,databaseId,activeCloudOnly:true);
        await using(var lease=await MySqlWriteLease.AcquireAsync(fixture.Factory,databaseId,default))
        {
            var store=new MySqlStateStore(lease);var list=await Roster(store,Guid.NewGuid());
            Check.Equal(System.Text.Json.JsonSerializer.Serialize(oldCharacter),System.Text.Json.JsonSerializer.Serialize(list.Characters.Single()));
            list=Commit(await store.PrepareCreateAsync(list,"新建弓手",Template with {Job=16},102,default));
            var cold=await store.ReadLocalEntryAsync(list.OwnerGuid,list.Epoch,default);
            Check.Equal((byte)16,cold.Characters.Single(c=>c.Name=="新建弓手").Job);
            Check.Equal(oldCharacter.Id+1,cold.Characters.Single(c=>c.Job==16).Id);
            await Check.ThrowsAsync<ArgumentException>(async()=>
                await store.PrepareCreateAsync(list,"非法职业",Template with {Job=17},103,default));
            await store.ReleaseOwnerAsync(list.OwnerGuid,default);
        }
        await using(var db=await fixture.Factory.OpenAsync(default))
        {
            using var sql=db.CreateCommand();
            sql.CommandText="SELECT format_version FROM s9a1_storage_state WHERE singleton=1";
            Check.Equal(MySqlSchemaMigrations.FormatVersion,Convert.ToInt32(await sql.ExecuteScalarAsync()));
            sql.CommandText="SELECT extended_cargo_capacity FROM local_entry_characters WHERE id=@id";
            sql.Parameters.AddWithValue("@id",oldCharacter.Id);
            Check.Equal(8L,Convert.ToInt64(await sql.ExecuteScalarAsync()));
            sql.CommandText="UPDATE local_entry_characters SET job=17";
            try{await sql.ExecuteNonQueryAsync();throw new Exception("New CHECK unexpectedly accepted job 17");}
            catch(MySqlException error){Check.Equal(3819,error.Number);}
            // A wider, unpublished constraint is drift, not an accepted predecessor.
            sql.CommandText="""
                ALTER TABLE local_entry_characters DROP CHECK local_entry_characters_chk_4,
                    ADD CONSTRAINT local_entry_characters_chk_4 CHECK ((`job` between 0 and 17))
                """;
            await sql.ExecuteNonQueryAsync();
        }
        await Check.ThrowsAsync<InvalidDataException>(async()=>
            await MySqlSchemaMigrations.PrepareAsync(fixture.Factory,["foundation","local-entry"],default,databaseId,activeCloudOnly:true));
    }
}
