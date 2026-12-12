using System.Reflection;
using MySqlConnector;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlSnapshotBatchTests
{
    private static async Task<LocalAccountSnapshot> VerifyPartialProfileReuse(MySqlStateStore store,
        MySqlConnection db, MySqlCommand cmd, LocalAccountSnapshot owner, CancellationToken token)
    {
        int coldProfileBytes=await ScopedProfileBytes(store,db,owner.Account,token);
        Check.True(coldProfileBytes>200000);
        var snapshot=await store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,token);
        Check.Equal(0,await ScopedProfileBytes(store,db,owner.Account,token));
        await store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,token);

        cmd.CommandText="""
            UPDATE local_entry_characters SET gameplay_json=JSON_SET(CONVERT(gameplay_json USING utf8mb4),'$.Padding',REPEAT('y',200000)) WHERE id=65000;
            INSERT IGNORE INTO local_asset_identity_lookup(source,row_key,kind,token,account,reference)
                VALUES(5,'65000',0,UNHEX(@uid),'cloud:1',65000);
            """;
        await cmd.ExecuteNonQueryAsync(token);
        Check.Equal(coldProfileBytes,await ScopedProfileBytes(store,db,owner.Account,token));
        await store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,token);
        Check.Equal(0,await ScopedProfileBytes(store,db,owner.Account,token));
        cmd.CommandText = """
            UPDATE local_character_mail_rows SET payload=CONCAT('invalid:',payload)
                WHERE character_id=65000 AND kind=0;
            """;
        await cmd.ExecuteNonQueryAsync(token);
        await Check.ThrowsAsync<InvalidDataException>(()=>store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,token));
        cmd.CommandText = """
            UPDATE local_character_mail_rows SET payload=SUBSTRING(payload,9)
                WHERE character_id=65000 AND kind=0;
            """;
        await cmd.ExecuteNonQueryAsync(token);
        Console.WriteLine($"Scoped profile payload cold/warm: {coldProfileBytes}/0 bytes");
        return snapshot;
    }

    private static async Task<int> ScopedProfileBytes(MySqlStateStore store, MySqlConnection db, string account, CancellationToken token)
    {
        using var cmd=db.CreateCommand();
        cmd.Parameters.AddWithValue("@account",account);
        const BindingFlags flags=BindingFlags.Static|BindingFlags.Instance|BindingFlags.NonPublic;
        var scopedSql=typeof(MySqlStateStore).GetField("ScopedAssetIdentitySql",flags)!.GetValue(null);
        cmd.CommandText=(string)typeof(MySqlStateStore).GetMethod("GlobalIdentityQuery",flags)!
            .Invoke(store,[cmd,null,scopedSql,null])!;
        await using var reader=await cmd.ExecuteReaderAsync(token);
        int bytes=0;
        while(await reader.ReadAsync(token))
            if(reader.GetInt32(4)==2&&!reader.IsDBNull(0))
                bytes+=checked((int)reader.GetBytes(0,0,null,0,0));
        return bytes;
    }
}
