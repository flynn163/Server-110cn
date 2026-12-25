using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalEntryTests
{
    internal static async Task RestoreOriginalRaidReferences(MySqlConnection db)
    {
        using var sql = db.CreateCommand();
        foreach (var legacy in MySqlSchemaDefinition.RaidTables)
        {
            string? constraint = MySqlSchemaDefinition.RaidCharacterConstraint(legacy.Name);
            if (constraint is null)
                continue;
            sql.CommandText = $"""
                ALTER TABLE {legacy.Name} DROP FOREIGN KEY {MySqlSchemaDefinition.CurrentRaidCharacterConstraint(constraint)},
                    ADD CONSTRAINT {constraint} FOREIGN KEY (character_id) REFERENCES local_entry_characters (id)
                """;
            await sql.ExecuteNonQueryAsync();
        }
    }

    private static async Task RaidIdentityMigration()
    {
        await using var fixture = await MySqlTestDatabase.CreateAsync();
        await using var db = await fixture.Factory.OpenAsync(default);
        using var sql = db.CreateCommand();
        Guid databaseId;
        ushort existing;
        await using (var lease = await Activate(fixture, 56))
        {
            ILocalEntryStore store = new MySqlStateStore(lease);
            var roster = await Roster(store, Guid.NewGuid());
            roster = Commit(await store.PrepareCreateAsync(roster, "旧角色", Template, 100, default));
            existing = roster.Characters.Single().Id;
            databaseId = (await MySqlSchemaMigrations.ReadStateAsync(db, null, "", default))!.DatabaseId;
            sql.Parameters.AddWithValue("@uid", existing);
            sql.CommandText = """
                INSERT INTO local_raid_attempts(raid_id,character_id,account,raid_type,source_identity,
                    admission_manifest,admission_receipt,runtime_lease,retry_policy_json,policy_json,
                    admitted_day_start,admitted_week_start,day_start,week_start,state,credited,close_manifest)
                VALUES(REPEAT('a',32),@uid,'local',3,REPEAT('b',64),
                    REPEAT('c',64),'{}',REPEAT('d',32),'{}','{}',100,0,100,0,2,1,'finished')
                """;
            await sql.ExecuteNonQueryAsync();
        }

        await RestoreOriginalRaidReferences(db);
        sql.CommandText = """
            DROP TABLE local_raid_bidding_credits;
            DROP TRIGGER next_raid_character_identity_insert;
            DROP TABLE local_raid_character_identities;
            UPDATE s9a1_storage_state SET format_version=10;
            CREATE TRIGGER next_raid_character_identity_insert BEFORE INSERT ON local_entry_characters FOR EACH ROW
                SET NEW.id=NEW.id
            """;
        await sql.ExecuteNonQueryAsync();

        string[] manifest = ["foundation", "local-entry"];
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, manifest, default, databaseId);
        });
        // Interrupt validation after the DDL by leaving a conflicting trigger.
        try
        {
            await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, manifest, default, databaseId, activeCloudOnly: true);
            throw new InvalidOperationException("An altered identity trigger should prevent publication");
        }
        catch (InvalidDataException error) when (error.Message == "Raid character identity trigger definition differs")
        {
        }
        sql.CommandText = "SELECT format_version FROM s9a1_storage_state";
        Check.Equal(10, Convert.ToInt32(await sql.ExecuteScalarAsync()));
        sql.CommandText = "SELECT account FROM local_raid_character_identities WHERE character_id=@uid";
        Check.Equal("local", System.Text.Encoding.UTF8.GetString((byte[])(await sql.ExecuteScalarAsync())!));
        // Leave only part of the ordered FK changes committed, as they
        // would be after an interruption between individual ALTER statements.
        sql.CommandText = """
            DROP TRIGGER next_raid_character_identity_insert;
            ALTER TABLE local_raid_bidding_credits
                DROP FOREIGN KEY local_raid_bidding_credits_ibfk_2_identity,
                ADD CONSTRAINT local_raid_bidding_credits_ibfk_2 FOREIGN KEY (character_id)
                    REFERENCES local_entry_characters(id),
                ADD COLUMN drift int NULL
            """;
        await sql.ExecuteNonQueryAsync();
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, manifest, default, databaseId, activeCloudOnly: true);
        });
        sql.CommandText = "ALTER TABLE local_raid_bidding_credits DROP COLUMN drift";
        await sql.ExecuteNonQueryAsync();

        await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, manifest, default, databaseId, activeCloudOnly: true);
        await MySqlSchemaMigrations.PrepareAsync(fixture.Factory, manifest, default, databaseId, activeCloudOnly: true);
        await using var upgraded = await MySqlWriteLease.AcquireAsync(fixture.Factory, databaseId, default);
        ILocalEntryStore upgradedStore = new MySqlStateStore(upgraded);
        var owned = await Roster(upgradedStore, Guid.NewGuid());
        Check.Equal(existing, owned.Characters.Single().Id);
        _ = Commit(await upgradedStore.PrepareDeleteCharacterAsync(owned, owned.Characters.Single(), default));
        sql.CommandText = "SELECT close_manifest FROM local_raid_attempts WHERE character_id=@uid";
        Check.Equal("finished", await sql.ExecuteScalarAsync() as string);
    }
}
