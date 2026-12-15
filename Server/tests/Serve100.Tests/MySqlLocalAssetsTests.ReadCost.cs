using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class MySqlLocalAssetsTests
{
    private static async Task<LocalAccountSnapshot> CostCharacter(MySqlStateStore store, CancellationToken token)
    {
        var account=await MySqlLocalEntryTests.Roster(store,Guid.NewGuid());
        account=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account,"读取成本",
            new(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('a',64)),100,token));
        return MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token));
    }

    private static async Task SnapshotCommands()
    {
        // Creating an isolated schema can take longer than the read-cost budget on its own.
        using var setup=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var f=await MySqlTestDatabase.CreateAsync(setup.Token);
        await using var lease=await MySqlLocalEntryTests.Activate(f);var store=new MySqlStateStore(lease);
        var account=await CostCharacter(store,setup.Token);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=timeout.Token;
        var assets=await store.ReadAssetsAsync(account,token);
        int projections=0,batchedReceipts=0,separateReceipts=0,lockedReceipts=0,historyScans=0,newBlocks=0;bool measuring=false;
        using var listener=new ActivityListener
        {
            ShouldListenTo=s=>s.Name=="MySqlConnector",
            Sample=(ref ActivityCreationOptions<ActivityContext> _)=>ActivitySamplingResult.AllData,
            ActivityStopped=a=>
            {
                if(!measuring||a.OperationName!="Execute")return;
                var sql=(a.GetTagItem("db.query.text")??a.GetTagItem("db.statement")) as string;
                if(sql?.Contains("FROM local_character_receipt_appends",StringComparison.Ordinal)==true)
                {
                    if(sql.Contains("ORDER BY append_no",StringComparison.Ordinal))Interlocked.Increment(ref historyScans);
                    if(sql.Contains("AND append_no=@number FOR UPDATE",StringComparison.Ordinal))Interlocked.Increment(ref newBlocks);
                }
                if(sql is not null&&(sql.Contains("SELECT owner,epoch,phase,selected_id",StringComparison.Ordinal)
                    ||sql.Contains("SELECT instance_id,template_id,quality_seed",StringComparison.Ordinal)))
                {
                    Interlocked.Increment(ref projections);
                    if(sql.Contains("SELECT receipt_generation",StringComparison.Ordinal))
                        Interlocked.Increment(ref batchedReceipts);
                }
                else if(sql?.Contains("SELECT receipt_generation",StringComparison.Ordinal)==true)
                {
                    if(sql.Contains("FOR UPDATE",StringComparison.Ordinal))Interlocked.Increment(ref lockedReceipts);
                    else Interlocked.Increment(ref separateReceipts);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        var next=LocalAssetsRules.PlanChange(account,assets,[],[],new(Gold:17),new("read-cost","input","result"));
        measuring=true;
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,next,token))
        {
            Check.Equal(assets.Gold+17,write.ProposedAssets.Gold);
            // Dispose must still roll the complete proposed reward back.
        }
        measuring=false;
        Check.True(LocalItemRules.SameAssets(assets,await new MySqlStateStore(lease).ReadAssetsAsync(account,token)));
        Console.WriteLine($"SNAPSHOT_PROJECTIONS commands={projections} batchedReceipts={batchedReceipts} separateReceipts={separateReceipts} lockedReceipts={lockedReceipts} historyScans={historyScans} newBlocks={newBlocks} rollback=verified");
        Check.Equal(2,projections);
        Check.Equal(2,lockedReceipts); // Current seal fence and exact new block/seal readback.
        Check.Equal(2,batchedReceipts);
        Check.Equal(0,separateReceipts);
        Check.Equal(0,historyScans);Check.Equal(1,newBlocks);
    }

    private static async Task GlobalProfileCost()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=timeout.Token;
        await using var f=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(f);var store=new MySqlStateStore(lease);
        var account=await CostCharacter(store,token);
        var foreign=MySqlLocalEntryTests.Commit(await store.PrepareLoginAsync(Guid.NewGuid(),"cloud:9",token));
        foreign=MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(foreign,foreign with {Phase=LocalEntryPhase.CharacterList},false,token));
        foreign=MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(foreign,"外部历史",
            new(0,new(ImmutableDictionary<string,long>.Empty.Add("Hp",250)),new string('a',64)),101,token));
        string profile=JsonSerializer.Serialize(foreign.Characters.Single().Gameplay);
        string padded=profile[..^1]+",\"CostPadding\":\""+new string('P',200_000)+"\"}";
        await using var db=await f.Factory.OpenAsync(token);using var update=db.CreateCommand();
        update.CommandText="UPDATE local_entry_characters SET gameplay_json=@json WHERE id=@id";
        update.Parameters.AddWithValue("@id",foreign.Characters.Single().Id);
        var payload=update.Parameters.Add("@json",MySqlConnector.MySqlDbType.LongBlob);payload.Value=Encoding.UTF8.GetBytes(padded);
        Check.Equal(1,await update.ExecuteNonQueryAsync(token));
        for(int i=0;i<3;i++)await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        long allocated=GC.GetTotalAllocatedBytes(true);var watch=Stopwatch.StartNew();
        for(int i=0;i<10;i++)await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        allocated=GC.GetTotalAllocatedBytes(true)-allocated;
        Console.WriteLine($"GLOBAL_PROFILE_READ count=10 sourceBytes={Encoding.UTF8.GetByteCount(padded)} allocatedBytes={allocated} elapsedMs={watch.Elapsed.TotalMilliseconds:F3}");
        // Same physical byte count, changed SQL content: an old cache entry must not conceal malformed JSON.
        string invalid=padded.Replace("\"Skills\":[]","\"Skills\":{}",StringComparison.Ordinal);
        Check.True(invalid!=padded);Check.Equal(Encoding.UTF8.GetByteCount(padded),Encoding.UTF8.GetByteCount(invalid));
        payload.Value=Encoding.UTF8.GetBytes(invalid);Check.Equal(1,await update.ExecuteNonQueryAsync(token));
        // Unrelated documents are outside this owner's indexed validation scope.
        // Explicit global auditing must still read current bytes and reject it.
        await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        await using(var audit=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,token))
        {
            var method=typeof(MySqlStateStore).GetMethod("ReadGlobalAssetIdentityIndex",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
            await Check.ThrowsAsync<JsonException>(async()=>await (Task<(HashSet<Guid>,HashSet<uint>)>)method.Invoke(store,[db,audit,account,token])!);
            await audit.RollbackAsync(token);
        }
        payload.Value=Encoding.UTF8.GetBytes(padded);Check.Equal(1,await update.ExecuteNonQueryAsync(token));
        await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        Check.True(allocated<2_000_000,"Warm global checks must not allocate ten copies of the unchanged foreign JSON document.");
    }
}
