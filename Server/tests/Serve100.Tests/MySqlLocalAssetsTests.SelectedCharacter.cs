using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalAssetsTests
{
    private static async Task SelectedCharacterSnapshot()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=deadline.Token;
        await using var database=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(database);var store=new MySqlStateStore(lease);
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        var template=new LocalCharacterTemplate(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('a',64));
        account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"当前角色",template,100,token));
        account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"其他角色",template,101,token));
        // Select the second row to catch accidental replacement by roster index zero.
        account=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[1]},false,token));
        var other=account.Characters[0];
        string profile=JsonSerializer.Serialize(other.Gameplay);
        byte[] padded=Encoding.UTF8.GetBytes(profile[..^1]+",\"UnrelatedHistory\":\""+new string('P',200_000)+"\"}");
        await using var db=await database.Factory.OpenAsync(token);using var sql=db.CreateCommand();
        sql.CommandText="UPDATE local_entry_characters SET gameplay_json=@json WHERE id=@id";
        var json=sql.Parameters.AddWithValue("@json",padded);var id=sql.Parameters.AddWithValue("@id",other.Id);
        Check.Equal(1,await sql.ExecuteNonQueryAsync(token));
        account=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        other=account.Characters[0];var before=await store.ReadAssetsAsync(account,token);
        var next=LocalAssetsRules.PlanChange(account,before,[],[],new(Gold:17),new("selected-scope","input","result"));
        var commands=new ConcurrentQueue<string>();
        using var scope=new Activity("SelectedCharacterSnapshot").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var listener=new ActivityListener
        {
            ShouldListenTo=source=>source.Name=="MySqlConnector",
            Sample=(ref ActivityCreationOptions<ActivityContext> _)=>ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped=activity=>
            {
                if(activity.TraceId!=scope.TraceId)return;
                var text=(activity.GetTagItem("db.query.text")??activity.GetTagItem("db.statement")) as string;
                if(text?.Contains("SELECT owner,epoch,phase,selected_id",StringComparison.Ordinal)==true)commands.Enqueue(text);
            }
        };
        ActivitySource.AddActivityListener(listener);
        // Same prepared reward and rollback on every iteration, including the baseline run.
        using(var warm=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,token)){}
        commands.Clear();long allocated=GC.GetTotalAllocatedBytes(true);var watch=Stopwatch.StartNew();
        for(int i=0;i<5;i++)
            using(var prepared=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,token))
            {
                Check.Equal(before.Gold+17,prepared.ProposedAssets.Gold);
                Check.True(ReferenceEquals(other,prepared.ProposedAccount.Characters[0]));
                Check.True(ReferenceEquals(prepared.ProposedAccount.Selected,prepared.ProposedAccount.Characters[1]));
            }
        watch.Stop();allocated=GC.GetTotalAllocatedBytes(true)-allocated;
        Console.WriteLine($"SELECTED_SNAPSHOT iterations=5 unrelatedProfileBytes={padded.Length} elapsedMs={watch.Elapsed.TotalMilliseconds:F3} allocatedBytes={allocated}");
        Check.Equal(10,commands.Count);
        foreach(var command in commands)
        {
            // The mailbox header join sits between the character table and the owner filter.
            var profiles=command.Split(';').Where(sql=>sql.Contains("SELECT id,storage_slot,name,job,level",StringComparison.Ordinal)).ToArray();
            Check.Equal(1,profiles.Length);
            Check.True(profiles[0].Contains("FROM local_entry_characters c ",StringComparison.Ordinal)
                && profiles[0].Contains("WHERE account=@account AND c.id=@id ORDER BY storage_slot,id",StringComparison.Ordinal),
                "A single-character mutation must not fetch the complete roster gameplay.");
            foreach(var table in new[]{"local_weapon_assets","local_item_assets"})
            {
                var reads=command.Split(';').Where(sql=>sql.Contains("FROM "+table,StringComparison.OrdinalIgnoreCase)).ToArray();
                Check.True(reads.Length>0 && reads.All(sql=>sql.Contains("character_id=@id",StringComparison.OrdinalIgnoreCase)),
                    $"Each {table} projection must restrict character-owned rows to the selected ID.");
            }
        }
        // Unrelated malformed state must not be parsed or overwritten by this character's reward.
        string malformed=profile.Replace("\"Skills\":[]","\"Skills\":{}",StringComparison.Ordinal);
        Check.True(malformed!=profile);
        json.Value=Encoding.UTF8.GetBytes(malformed);Check.Equal(1,await sql.ExecuteNonQueryAsync(token));
        using(var prepared=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,token))
        {prepared.Commit();account=prepared.ProposedAccount;next=prepared.ProposedAssets;}
        sql.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=@id";
        Check.Bytes((byte[])json.Value,(byte[])(await sql.ExecuteScalarAsync(token))!);
        // Current-character corruption still rejects without publishing or committing.
        id.Value=account.Selected!.Id;byte[] selected=(byte[])(await sql.ExecuteScalarAsync(token))!;
        sql.CommandText="UPDATE local_entry_characters SET gameplay_json=@json WHERE id=@id";
        Check.Equal(1,await sql.ExecuteNonQueryAsync(token));
        await Check.ThrowsAsync<JsonException>(async()=>
        {using var rejected=await store.PrepareGameplayChangeAsync(account,next,account.Selected!,next,token);});
        json.Value=selected;Check.Equal(1,await sql.ExecuteNonQueryAsync(token));
        id.Value=other.Id;json.Value=padded;Check.Equal(1,await sql.ExecuteNonQueryAsync(token));
        var cold=new MySqlStateStore(lease);
        var restored=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        Check.True(LocalAssetsRules.SameAccountFacts(account,restored));
        Check.True(LocalItemRules.SameAssets(next,await cold.ReadAssetsAsync(restored,token)));
        // Keep write-after-read validation of the selected row, including SQL-side mutations.
        sql.CommandText="""
            CREATE TRIGGER corrupt_selected BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            SET NEW.level=NEW.level+1
            """;
        await sql.ExecuteNonQueryAsync(token);
        var reward=LocalAssetsRules.PlanChange(account,next,[],[],new(Gold:1));
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var rejected=await store.PrepareGameplayChangeAsync(account,next,account.Selected!,reward,token);});
        sql.CommandText="DROP TRIGGER corrupt_selected";await sql.ExecuteNonQueryAsync(token);
        Check.True(LocalAssetsRules.SameAccountFacts(account,await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token)));
        Check.True(LocalItemRules.SameAssets(next,await cold.ReadAssetsAsync(account,token)));
    }
}
