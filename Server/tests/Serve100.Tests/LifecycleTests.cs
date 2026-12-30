using System.Collections.Concurrent;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LifecycleTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Route duplicate startup rejection and direction/class separation",Routes);
        yield return ("Session serial execution and bounded queue backpressure",Serial);
        yield return ("Late effects cannot commit after session exit",Late);
        yield return ("PVF actual pinned reader, bounded read and dispose",Pvf);
        yield return ("Complete frame diagnostic JSON persisted and drained",Diagnostics);
        yield return ("Service watch isolates pauses from relay errors and resets quiet windows",ServiceWatch);
        yield return ("Archive waits through combat, settlement and quick retries",ReceiptMaintenanceTests.BattleWindow);
        yield return ("Archive rechecks both queues before each candidate without losing progress",ReceiptMaintenanceTests.BothQueues);
        yield return ("Archive shutdown cancels battle wait without opening storage",ReceiptMaintenanceTests.Shutdown);
    }
    private static Task ServiceWatch()
    {
        var window = new ServiceWatchWindow(100, 10, 3, 5);
        for (int i = 1; i <= 50; i++)
            Check.True(window.Sample(100 + i * 100, 10, 3, 5) is null);
        Check.True(window.Sample(5450, 12, 3, 5) is null);
        Check.True(window.Sample(6650, 1012, 3, 5) is null);
        for (int i = 1; i <= 34; i++)
            Check.True(window.Sample(6650 + i * 100, 1012, 3, 5) is null);
        var delay = window.Sample(10100, 1012, 3, 5)!.Value;
        Check.Equal(1200L, delay.MaxGapMs);
        Check.Equal(3450L, delay.SinceGapMs);
        Check.Equal(1012L - 10, delay.GcPauseMs);
        Check.Equal(2, delay.LongGaps);
        Check.Equal(0L, delay.TcpDrops);
        Check.Equal(0L, delay.UdpErrors);
        for (int i = 1; i < 50; i++)
            Check.True(window.Sample(10100 + i * 100, 1012, 4, 7) is null);
        var relay = window.Sample(15100, 1012, 4, 7)!.Value;
        Check.Equal(0, relay.LongGaps);
        Check.Equal(0L, relay.GcPauseMs);
        Check.Equal(1L, relay.TcpDrops);
        Check.Equal(2L, relay.UdpErrors);
        for (int i = 1; i <= 50; i++)
            Check.True(window.Sample(15100 + i * 100, 1012, 4, 7) is null);
        var stalled = window.Sample(26100, 7012, 4, 7)!.Value;
        Check.Equal(6000L, stalled.WindowMs);
        Check.Equal(1, stalled.LongGaps);
        Check.Equal(6000L, stalled.GcPauseMs);
        return Task.CompletedTask;
    }
    private static Task Routes()
    {
        var h=new NoopHandler();var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,4);
        Check.Throws<InvalidOperationException>(()=>new RouteRegistry([new(key,h),new(key,h)]));
        var other=key with {Direction=PacketDirection.ServerToClient};var registry=new RouteRegistry([new(key,h),new(other,h)]);
        Check.True(registry.TryGet(key,out _));Check.True(registry.TryGet(other,out _));Check.True(!registry.TryGet(key with {Class=0},out _));return Task.CompletedTask;
    }
    private static async Task Serial()
    {
        var executor=new GateExecutor();await using var session=new GameSession(1,executor);
        Task<SessionResult> first=session.SubmitAsync(new ObserveFrameCommand("one"));await executor.Entered.Task;
        var second=session.SubmitAsync(new ObserveFrameCommand("two"));var third=session.SubmitAsync(new ObserveFrameCommand("three"));
        await Task.Delay(50);Check.Equal(1,executor.Calls);Check.Equal(1,session.QueuedCommands);Check.Equal(0L,session.Snapshot.ProcessedCommands);
        executor.Release.TrySetResult();await Task.WhenAll(first,second,third);
        Check.Equal(1,executor.MaximumConcurrency);Check.Equal(3L,session.Snapshot.ProcessedCommands);
        Check.Equal("one,two,three",string.Join(',',executor.Order));
    }
    private static async Task Late()
    {
        var executor=new GateExecutor(ignoreCancellation:true);await using var session=new GameSession(1,executor);
        var first=session.SubmitAsync(new ObserveFrameCommand("late"));await executor.Entered.Task;
        var queued=session.SubmitAsync(new ObserveFrameCommand("queued"));session.Cancel();Check.True(!session.Snapshot.Active);
        executor.Release.TrySetResult();await Check.ThrowsAsync<OperationCanceledException>(async()=>await first);
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await queued);await session.Completion;
        Check.Equal(0L,session.Snapshot.ProcessedCommands);Check.Equal(1,executor.Calls);
        await Check.ThrowsAsync<OperationCanceledException>(async()=>await session.SubmitAsync(new ObserveFrameCommand("after-exit")));
    }
    private static Task Pvf()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);string path=config.PvfPath,probe=config.PvfProbe;
        var resources=new PvfResourceProvider(path,config.ClientProfilePath);
        try
        {
            // Identify the external input independently before asserting its
            // envelope. The public reference is NKPI; the currently verified
            // client copy has an SK envelope with the same pinned probe bytes.
            using var input=File.OpenRead(path);
            string inputHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
            string expectedFormat=inputHash switch
            {
                "C54B5AE9845E068D6AB9F5EC03CF2B6D5984DABC3539ACF9231384CEF8DB8348"=>"client100_nkpi",
                "8D305CF207B2372A4E73FD308F3964ECCFCDCD65F7A2F097B22C42C70EF3A465"=>"client100_sk_nkpi",
                _=>throw new InvalidDataException("Actual PVF has no independently identified envelope fixture")
            };
            var result=resources.Probe(probe);Check.Equal(expectedFormat,result.Format);
            Check.True(result.FileCount>0 && result.Bytes>0);Check.Equal(64,result.Sha256.Length);
            if(probe=="character/exptable.tbl")
            {Check.Equal(1050,result.Bytes);Check.Equal("4890A0A848A6E086F3F241548E57DBDE83BD1F7DDF51486533C440FB7F2C82B7",result.Sha256);}
            byte[] raw=resources.Read(probe,1024*1024);Check.Equal(result.Bytes,raw.Length);
            Check.Throws<InvalidDataException>(()=>resources.Read(probe,0));
            Check.Throws<FileNotFoundException>(()=>resources.Read("not-a-real-file/in-phase-one",100));
            File.WriteAllText(Path.Combine(Program.Work,"pvf-probe.json"),JsonSerializer.Serialize(new{InputSha256=inputHash,Probe=result}));
        }
        finally {resources.Dispose();}
        Check.Throws<ObjectDisposedException>(()=>resources.Read(probe,100));
        string bad=Path.Combine(Program.Work,"short.pvf");File.WriteAllBytes(bad,[1,2,3]);using var invalid=new PvfResourceProvider(bad);
        Check.Throws<InvalidOperationException>(()=>invalid.Probe(probe));File.Move(bad,bad+".released");return Task.CompletedTask;
    }
    private static async Task Diagnostics()
    {
        string path=Path.Combine(Program.Work,"frames.jsonl");var sink=new JsonLinesDiagnosticSink(path,1);
        byte[] raw=ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin");
        byte[] body=raw[13..],plain=Enumerable.Range(0,40000).Select(i=>(byte)i).ToArray();
        string expectedBody=Convert.ToHexString(body),expectedPlain=Convert.ToHexString(plain);
        await sink.RecordAsync(new(DateTimeOffset.UtcNow,"fixture","Game","ClientToServer",1,4,raw,"PENDING",
            Payload:new("Decoded",17,false,body,plain,"wire")),default);raw[0]=255;body[0]=255;plain[0]=255;
        await sink.DisposeAsync();Check.True(sink.Completion.IsCompletedSuccessfully);
        using var line=JsonDocument.Parse(File.ReadLines(path).Single());Check.Equal("fixture",line.RootElement.GetProperty("Connection").GetString());
        Check.Equal(Convert.ToHexString(ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin")),line.RootElement.GetProperty("RawHex").GetString());
        Check.Equal("PENDING",line.RootElement.GetProperty("Outcome").GetString());Check.True(line.RootElement.GetProperty("Time").GetDateTimeOffset()!=default);
        Check.Equal(expectedBody,line.RootElement.GetProperty("BodyHex").GetString());
        Check.Equal(expectedPlain,line.RootElement.GetProperty("PlainBodyHex").GetString());Check.Equal(40000,line.RootElement.GetProperty("PlainBodyLength").GetInt32());
        Check.Equal("Decoded",line.RootElement.GetProperty("DecodeStatus").GetString());Check.Equal(17,line.RootElement.GetProperty("Sequence").GetInt32());
        Check.True(!line.RootElement.GetProperty("Compressed").GetBoolean());Check.Equal("wire",line.RootElement.GetProperty("PlainBodyEncoding").GetString());
        Check.Equal(JsonValueKind.Null,line.RootElement.GetProperty("DecodeError").ValueKind);
    }
    private sealed class NoopHandler:IFrameHandler
    {public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>ValueTask.FromResult(new RouteResult("TestOnly"));}
}
internal sealed class GateExecutor(bool ignoreCancellation=false):ICommandExecutor
{
    public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Calls,MaximumConcurrency;
    private int _concurrency;
    public ConcurrentQueue<string> Order {get;}=new();
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        Interlocked.Increment(ref Calls);int active=Interlocked.Increment(ref _concurrency);MaximumConcurrency=Math.Max(MaximumConcurrency,active);Entered.TrySetResult();
        try { if(ignoreCancellation)await Release.Task;else await Release.Task.WaitAsync(token);var name=((ObserveFrameCommand)command).Name;Order.Enqueue(name);return new(name); }
        finally {Interlocked.Decrement(ref _concurrency);}
    }
}
