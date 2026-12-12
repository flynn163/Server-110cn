using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class PvfPreparationCacheTests
{
    private sealed record Value(string Name,int Number);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("PVF prepared cache reopens exact typed results and invalidates identity and corrupt snapshots",Roundtrip);
        yield return ("PVF prepared cache holds source leases through parsing and rejects changed and closed owners",Lease);
        yield return ("PVF prepared cache bounds admission, preserves failures and does not publish unfinished snapshots",Boundaries);
        yield return ("PVF prepared cache prunes stale categories on flush and evicts unused categories under byte pressure",PruneAndEvictStaleCategories);
        yield return ("MySQL slow diagnostic reports threshold breaches and isolates callback exceptions",MySqlSlowDiagnosticThresholdAndSafety);
        yield return ("MySQL slow diagnostic lazy stage metrics and expanded receipt cache limit prevent thrashing",MySqlSlowStageMetricsAndReceiptCacheLimit);
    }
    private static Task Roundtrip()
    {
        string root=Path.Combine(Program.Work,"prepared-roundtrip");int calls=0;
        var template=new LocalItemTemplate(22,LocalItemKind.Equipment,0,63,13,1,30,10,ushort.MaxValue,new string('A',64))
            {WornSlotIsNative=true,PvfGiftItem=true,RelativeLifetimeSeconds=123,WeeklyDeletionDay=3,InitialSealed=true};
        var candidate=new LocalDungeonDropCandidate(22,10,10,3,25,template.ResourceHash,template)
            {CanRandomUpgrade=true,RequiresMagicSeal=true};
        using(var cache=new PvfPreparationCache(root,"source+parser-A"))
        {
            Check.Equal(candidate,cache.Cached("drop","22",()=>{calls++;return candidate;}));cache.Flush();
        }
        using(var cache=new PvfPreparationCache(root,"source+parser-A"))
        {
            var actual=cache.Cached<LocalDungeonDropCandidate>("drop","22",()=>throw new Exception("Unexpected parse"));
            Check.Equal(JsonSerializer.Serialize(candidate),JsonSerializer.Serialize(actual));Check.Equal(1L,cache.Info.Hits);
        }
        using(var changed=new PvfPreparationCache(root,"source+parser-B"))
        {changed.Cached("drop","22",()=>{calls++;return candidate;});Check.Equal(2,calls);}
        string file=Path.Combine(root,"pvf-prepared-v1.bin");byte[] intact=File.ReadAllBytes(file);
        foreach(bool truncate in new[]{false,true})
        {
            byte[] broken=(byte[])intact.Clone();broken[^1]^=1;File.WriteAllBytes(file,truncate?broken[..^8]:broken);
            using var corrupt=new PvfPreparationCache(root,"source+parser-A");
            corrupt.Cached("drop","22",()=>{calls++;return candidate;});Check.Equal(0L,corrupt.Info.Hits);corrupt.Flush();
        }
        using(var repaired=new PvfPreparationCache(root,"source+parser-A"))
            Check.Equal(candidate,repaired.Cached<LocalDungeonDropCandidate>("drop","22",()=>throw new Exception("Repair missing")));
        return Task.CompletedTask;
    }
    private static async Task Lease()
    {
        string source=ResourceCacheTests.Write("prepared-lease",("synthetic/a.txt",System.Text.Encoding.ASCII.GetBytes("value"),0));
        string sha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source)));
        var provider=new PvfResourceProvider(source,null,Path.Combine(Program.Work,"prepared-lease-cache"),sha);
        using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        var read=Task.Run(()=>provider.Cached("slow","1",()=>{entered.Set();if(!release.Wait(TimeSpan.FromSeconds(5)))throw new TimeoutException();return new Value("valid",1);}));
        Task? close=null;
        try
        {
            Check.True(entered.Wait(TimeSpan.FromSeconds(5)));
            close=Task.Run(provider.Dispose);await Task.Delay(40);Check.True(!close.IsCompleted);
        }
        finally{release.Set();await read.WaitAsync(TimeSpan.FromSeconds(5));if(close is not null)await close.WaitAsync(TimeSpan.FromSeconds(5));else provider.Dispose();}
        Check.Throws<ObjectDisposedException>(()=>provider.Cached("slow","1",()=>new Value("bad",1)));
        using var changed=new PvfResourceProvider(source,null,Path.Combine(Program.Work,"prepared-changed-cache"),sha);
        changed.Cached("value","1",()=>new Value("valid",1));
        File.SetLastWriteTimeUtc(source,File.GetLastWriteTimeUtc(source).AddSeconds(2));
        Check.Throws<IOException>(()=>changed.Cached("value","1",()=>new Value("bad",1)));
    }
    private static Task Boundaries()
    {
        string root=Path.Combine(Program.Work,"prepared-bounds");int calls=0;
        using(var cache=new PvfPreparationCache(root,"identity",maxEntries:1,maxBytes:512))
        {
            Check.Throws<InvalidDataException>(()=>cache.Cached<Value>("rejected","1",()=>throw new InvalidDataException("original")));
            Check.Equal(0,cache.Info.Entries);
            cache.Cached("accepted","1",()=>new Value("valid",1));
            cache.Cached("oversized","2",()=>new Value(new string('x',1024),2));
            Check.Equal(1,cache.Info.Entries);Check.True(cache.Info.Bytes<=512);
            // No Flush on Dispose: a failed startup cannot replace the last completed preparation.
        }
        Check.True(!File.Exists(Path.Combine(root,"pvf-prepared-v1.bin")));
        using(var cache=new PvfPreparationCache(root,"identity"))
        {
            cache.Cached<Value>("nullable","1",()=>null!);cache.Flush();
        }
        using(var reopened=new PvfPreparationCache(root,"identity"))
        {
            Check.True(reopened.Cached<Value>("nullable","1",()=>{calls++;return new Value("bad",0);}) is null);
            Check.Equal(0,calls);
        }
        var closed=new PvfPreparationCache(root,"identity");closed.Dispose();
        Check.Throws<ObjectDisposedException>(()=>closed.Cached("closed","1",()=>new Value("bad",0)));
        return Task.CompletedTask;
    }
    private static Task PruneAndEvictStaleCategories()
    {
        string root=Path.Combine(Program.Work,"prepared-prune-"+Guid.NewGuid().ToString("N"));
        // 1) 写入旧版本分类 v5 与保留分类 probe
        using(var v1=new PvfPreparationCache(root,"id-110"))
        {
            v1.Cached("gift-template-v5","490714331",()=>new Value("old-no-archer",1));
            v1.Cached("ordinary-template-110-v6","490714331",()=>new Value("old-ord",2));
            v1.Cached("probe","p1",()=>new Value("keep-probe",3));
            v1.Flush();
        }
        // 2) 新版本启动只访问 v6/v7/probe，并在 Flush(pruneUnusedCategories:true) 时自动清掉僵尸 v5/v6
        using(var v2=new PvfPreparationCache(root,"id-110"))
        {
            Check.Equal("keep-probe",v2.Cached<Value>("probe","p1",()=>throw new Exception("probe should hit")).Name);
            Check.Equal("new-archer",v2.Cached("gift-template-v6","490714331",()=>new Value("new-archer",10)).Name);
            v2.Flush(pruneUnusedCategories:true);
            Check.Equal(2,v2.Pruned.Entries);
            Check.True(v2.Pruned.Bytes>0);
            Check.Equal(2,v2.Info.Entries);
        }
        // 3) 重开验证旧 v5 已被彻底移除、新 v6 与 probe 均命中
        using(var v3=new PvfPreparationCache(root,"id-110"))
        {
            int misses=0;
            Check.Equal("new-archer",v3.Cached<Value>("gift-template-v6","490714331",()=>throw new Exception("v6 must hit")).Name);
            Check.Equal("keep-probe",v3.Cached<Value>("probe","p1",()=>throw new Exception("probe must hit")).Name);
            v3.Cached("gift-template-v5","490714331",()=>{misses++;return new Value("rebuilt",99);});
            Check.Equal(1,misses);
        }
        // 4) 字节预算紧绷时，新分类写入优先淘汰未访问的旧僵尸分类，绝不静默跳过新分类也不误删本轮活跃分类
        string pressureRoot=Path.Combine(Program.Work,"prepared-pressure-"+Guid.NewGuid().ToString("N"));
        using(var seed=new PvfPreparationCache(pressureRoot,"id-p",maxEntries:4,maxBytes:400))
        {
            seed.Cached("stale-v1","a",()=>new Value(new string('A',90),1));
            seed.Cached("stale-v1","b",()=>new Value(new string('B',90),2));
            seed.Flush();
        }
        using(var upgrade=new PvfPreparationCache(pressureRoot,"id-p",maxEntries:4,maxBytes:400))
        {
            upgrade.Cached("active-v2","x",()=>new Value(new string('X',110),10));
            upgrade.Cached("active-v2","y",()=>new Value(new string('Y',110),20));
            Check.True(upgrade.Pruned.Entries>=2,"Stale unused categories must be evicted to admit new category under pressure");
            Check.Equal("",upgrade.Skipped);
            upgrade.Flush(pruneUnusedCategories:true);
        }
        using(var verify=new PvfPreparationCache(pressureRoot,"id-p",maxEntries:4,maxBytes:400))
        {
            Check.Equal(10,verify.Cached<Value>("active-v2","x",()=>throw new Exception("active x must hit")).Number);
            Check.Equal(20,verify.Cached<Value>("active-v2","y",()=>throw new Exception("active y must hit")).Number);
        }
        return Task.CompletedTask;
    }
    private static Task MySqlSlowDiagnosticThresholdAndSafety()
    {
        var factory=new MySqlConnectionFactory(
            "Server=127.0.0.1;Port=3306;Database=dnf100_test;User ID=tester;Password=secret;SslMode=Required;",
            "dnf100_test",Guid.NewGuid());
        var events=new List<MySqlSlowEvent>();
        factory.AttachSlowDiagnostic(ev=>events.Add(ev),thresholdMilliseconds:500);
        // 刚记录的起始时间戳远低于 500ms 阈值 -> 不应触发
        factory.ObserveSlow("write_transaction",Stopwatch.GetTimestamp(),"fast");
        Check.Equal(0,events.Count);
        // 构造超过 1200ms 的单调起始时间戳 -> 必须触发
        long slowStart=Stopwatch.GetTimestamp()-(long)(Stopwatch.Frequency*1.2);
        factory.ObserveSlow("write_transaction",slowStart,"lock-a");
        Check.Equal(1,events.Count);
        Check.Equal("write_transaction",events[0].Stage);
        Check.True(events[0].ElapsedMilliseconds>=1000);
        Check.Equal("lock-a",events[0].Detail);
        // 诊断回调抛出异常时必须被安全隔离
        factory.AttachSlowDiagnostic(_=>throw new InvalidOperationException("sink failure"),thresholdMilliseconds:0);
        factory.ObserveSlow("commit",slowStart,"lock-b");
        return Task.CompletedTask;
    }
    private static Task MySqlSlowStageMetricsAndReceiptCacheLimit()
    {
        // 1) 回执缓存上限扩至 256 MB / 96 条，4 个 16 MB 大号同时在线不应互相踢出
        Check.Equal(256*1024*1024,MySqlStateStore.ReceiptJsonCacheLimit);
        Check.Equal(96,MySqlStateStore.ReceiptJsonCacheEntryLimit);
        var cache=new MySqlStateStore.ReceiptJsonMemoCache(MySqlStateStore.ReceiptJsonCacheLimit,MySqlStateStore.ReceiptJsonCacheEntryLimit);
        for(long cid=1;cid<=4;cid++)
        {
            var memo=new MySqlStateStore.ReceiptJson(cid,16*1024*1024,200,"digest",
                System.Collections.Immutable.ImmutableDictionary<string,LocalRewardReceipt>.Empty,[],16*1024*1024);
            cache.Put(memo);
        }
        Check.Equal(4,cache.Count);
        Check.Equal(64*1024*1024,cache.RetainedBytes);
        for(long cid=1;cid<=4;cid++)
            Check.True(cache.Get(cid) is not null);

        // 2) 惰性 detailFactory 在未超过阈值时绝不执行，超阈值时输出分阶段耗时
        var factory=new MySqlConnectionFactory(
            "Server=127.0.0.1;Port=3306;Database=dnf100_test;User ID=tester;Password=secret;SslMode=Required;",
            "dnf100_test",Guid.NewGuid());
        var events=new List<MySqlSlowEvent>();
        factory.AttachSlowDiagnostic(ev=>events.Add(ev),thresholdMilliseconds:500);
        int factoryCalls=0;
        factory.ObserveSlow("write_transaction",Stopwatch.GetTimestamp(),factoryCalls,_=>{factoryCalls++;return "never";});
        Check.Equal(0,factoryCalls);
        Check.Equal(0,events.Count);

        long freq=Stopwatch.Frequency;
        long t0=Stopwatch.GetTimestamp()-freq;
        var inactive=new MySqlWriteTransaction.WriteStageMetrics();
        Check.Equal("BeginLocalAccountWriteAsync(lock)",inactive.FormatDetail("BeginLocalAccountWriteAsync(lock)",t0,t0+freq));

        var metrics=new MySqlWriteTransaction.WriteStageMetrics
        {
            Active=true,
            CharacterId=49,
            Flags=MySqlWriteTransaction.WriteStageMetrics.FlagFastReused|MySqlWriteTransaction.WriteStageMetrics.FlagSelectedOnly,
            ReceiptCount=7080,
            NewReceipts=1,
            GameplayBytes=144229,
            BeginDone=t0+freq/1000*2,
            LockDone=t0+freq/1000*3,
            ReadDone=t0+freq/1000*8,
            AssetPlanDone=t0+freq/1000*14,
            AssetIdentityDone=t0+freq/1000*25,
            ValidateDone=t0+freq/1000*28,
            ReceiptDone=t0+freq/1000*528,
            WriteDone=t0+freq/1000*548,
            ObserveDone=t0+freq/1000*553,
            CommitStart=t0+freq/1000*554,
        };
        long tEnd=t0+freq/1000*560;
        factory.ObserveSlow("write_transaction",t0,(Metrics:metrics,Start:t0,End:tEnd),
            static s=>s.Metrics.FormatDetail("BeginLocalAccountWriteAsync(lock)",s.Start,s.End));
        Check.Equal(1,events.Count);
        string detail=events[0].Detail!;
        Check.True(detail.Contains("char=49",StringComparison.Ordinal),detail);
        Check.True(detail.Contains("fast=1 sel=1 scope=full",StringComparison.Ordinal),detail);
        Check.True(detail.Contains("rcpt=7080(+1) gp=144229B",StringComparison.Ordinal),detail);
        Check.True(detail.Contains("val=20ms val_plan=6ms val_identity=11ms val_position=3ms",StringComparison.Ordinal),detail);
        Check.True(detail.Contains("rcpt_w=500ms",StringComparison.Ordinal),detail);
        Check.True(detail.Contains("commit=6ms",StringComparison.Ordinal),detail);
        return Task.CompletedTask;
    }
}
