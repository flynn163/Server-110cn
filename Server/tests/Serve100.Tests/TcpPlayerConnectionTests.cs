using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// Loopback TCP exercises the actual authenticated binding and outbound pump, using owned source copies.
internal static class TcpPlayerConnectionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("players TCP HMAC and Opened admit exact real owners; bad proof and Channel excluded",Admission);
        yield return("players TCP generic transport dispatches without promoting a snapshot to an opened player",WithoutLifecycle);
        yield return("players TCP receipt is pending through Sending and completes only after full write",Receipt);
        yield return("players TCP stale send guard discards whole queued frame and leaves healthy connection",StaleGuard);
        yield return("players TCP projection guard rechecks shared subject version before first byte",ProjectionGuard);
        yield return("players TCP throwing initial projection guard fails its real receipt and joins the connection",()=>ThrowingGuard(1));
        yield return("players TCP throwing prewrite projection guard fails its real receipt and joins the connection",()=>ThrowingGuard(2));
        yield return("players TCP close completes in-flight and unconsumed frame receipts",CloseReceipts);
        yield return("players TCP diagnostic send failure completes receipt and joins directory",DiagnosticFailure);
        yield return("players TCP send failure completes receipt awaited inside dispatch before joining dispatch",()=>InternalReceiptCleanup(false));
        yield return("players TCP send failure cancels dispatch receipt already dequeued in same batch",()=>InternalReceiptCleanup(true));
        yield return("players TCP unread socket actually blocks receipt while healthy owner progresses",SlowSocket);
    }
    private sealed record Publish(LocalAccountSnapshot Account,LocalChannelState Channel):SessionCommand;
    private sealed record Published(LocalAccountSnapshot Account,LocalChannelState Channel):IModuleOutcome
    {public string Status=>"SyntheticTcpPlayer";public ImmutableArray<IModuleState> StateChanges=>[Account,Channel];}
    private sealed class Executor:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {var seed=(Publish)command;return ValueTask.FromResult(new CommandEffect("SyntheticTcpPlayer",new Published(seed.Account,seed.Channel)));}
    }
    private sealed class Lifecycle:IConnectionLifecycle
    {
        public readonly ConcurrentDictionary<Guid,RouteContext> Contexts=new();
        public TaskCompletionSource? HoldOpened;
        public bool RejectOpened;
        public int Closed;
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            if(transport!=TransportKind.Game)return;
            ushort uid=checked((ushort)(100+uint.Parse(context.AuthenticatedAccount[6..])));
            var character=new LocalCharacter(uid,0,"Tcp"+uid,0,100,1,1,new(ImmutableDictionary<string,long>.Empty),1,0,100,200,1,0,"synthetic");
            var account=new LocalAccountSnapshot(context.AuthenticatedAccount,context.Session.Id,1,LocalEntryPhase.TownReady,[character],character);
            var channel=new LocalChannelState(context.ChannelId==50?LocalChannelKind.Prey:LocalChannelKind.Town,true){SelectionGeneration=1};
            await context.Session.SubmitAsync(new Publish(account,channel),token);Contexts.TryAdd(context.Session.Id,context);
            if(HoldOpened is {} hold)await hold.Task.WaitAsync(token);
            if(RejectOpened)throw new IOException("Synthetic admission failure");
        }
        public ValueTask ClosedAsync(TransportKind transport,GameSession session){Interlocked.Increment(ref Closed);return ValueTask.CompletedTask;}
    }
    private sealed class Sink:IDiagnosticSink
    {
        public ConcurrentQueue<FrameTrace> Traces=new();
        public ushort? HoldOpcode,FailSentOpcode;
        public TaskCompletionSource Sending=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _held,_failed;
        public async ValueTask RecordAsync(FrameTrace trace,CancellationToken token)
        {
            Traces.Enqueue(trace);
            if(trace.Outcome=="Sending"&&trace.Opcode==HoldOpcode&&Interlocked.CompareExchange(ref _held,1,0)==0)
            {Sending.TrySetResult();await Release.Task;}
            if(trace.Outcome=="Sent"&&trace.Opcode==FailSentOpcode&&Interlocked.CompareExchange(ref _failed,1,0)==0)
                throw new IOException("Synthetic Sent diagnostic failure");
        }
        public int Count(string outcome,ushort? opcode=null)=>Traces.Count(t=>t.Outcome==outcome&&(opcode==null||t.Opcode==opcode));
    }
    private sealed class Harness:IAsyncDisposable
    {
        public static readonly byte[] Key=Enumerable.Range(1,32).Select(i=>(byte)i).ToArray();
        public readonly Sink Sink=new();public readonly Lifecycle Lifecycle=new();
        public readonly LocalPlayerConnections Directory=new(6);
        public TcpServer Server=null!;
        public static async Task<Harness> New(IFrameHandler? receiptRoute=null,bool withLifecycle=true)
        {
            var routes=new List<KeyValuePair<RouteKey,IFrameHandler>>();
            if(receiptRoute!=null)routes.Add(new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1900),receiptRoute));
            var h=new Harness();h.Server=new(new(){ChannelPort=0,GamePort=0,MaximumConnections=6,SendQueueCapacity=4,AdditionalGameChannels={{50,0}}},
                new RouteRegistry(routes),h.Sink,NullLogger.Instance,()=>new GameSession(4,new Executor()),withLifecycle?h.Lifecycle:null,
                cloudAdmission:new(Key),playerConnections:h.Directory);
            await h.Server.StartAsync();return h;
        }
        public async Task<Socket> Connect(string account,bool channel=false,bool bad=false)
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true,ReceiveBufferSize=1024};
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback,channel?Server.ChannelPort:Server.GameChannelPort(50));
                var proof=CloudTunnelTicket.Create(Key,account,DateTimeOffset.UtcNow);if(bad)proof[^3]=(byte)(proof[^3]=='A'?'B':'A');
                await Write(socket,proof);if(!bad)
                {
                    byte[] accepted=new byte[Encoding.ASCII.GetByteCount(CloudTunnelTicket.Accepted)];await Read(socket,accepted);
                    Equal(CloudTunnelTicket.Accepted,Encoding.ASCII.GetString(accepted));
                }
                return socket;
            }
            catch{socket.Dispose();throw;}
        }
        public async Task<LocalPlayerConnectionView> Player(ushort uid)
        {await Until(()=>Directory.FindUid(uid,50)!=null);return Directory.FindUid(uid,50)!;}
        public async ValueTask DisposeAsync()
        {Sink.Release.TrySetResult();try{await Server.DisposeAsync();}finally{await Directory.DisposeAsync();}}
    }
    private static async Task Admission()
    {
        await using var h=await Harness.New();h.Lifecycle.HoldOpened=new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var a=await h.Connect("cloud:1");await Until(()=>h.Lifecycle.Contexts.Count==1);Equal(0,h.Directory.CurrentPlayers().Count);
        h.Lifecycle.HoldOpened.TrySetResult();var player=await h.Player(101);Equal("cloud:1",player.Identity.Account);
        using var b=await h.Connect("cloud:2");var other=await h.Player(102);True(!ReferenceEquals(player.Identity.Session,other.Identity.Session));
        using var channel=await h.Connect("cloud:3",channel:true);Equal(2,h.Directory.CurrentPlayers().Count);
        long before=h.Server.ClosedConnections;using var bad=await h.Connect("cloud:4",bad:true);await Until(()=>h.Server.ClosedConnections>before);
        True(h.Directory.FindUid(104,50) is null);Equal(2,h.Directory.CurrentPlayers().Count);
        h.Lifecycle.RejectOpened=true;before=h.Server.ClosedConnections;using var rejected=await h.Connect("cloud:5");
        await Until(()=>h.Server.ClosedConnections>before);True(h.Directory.FindUid(105,50) is null);
    }
    private static byte[] Frame(ushort opcode,int bytes=3)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,0,new byte[bytes]);
    private static async Task Receipt()
    {
        await using var h=await Harness.New();using var socket=await h.Connect("cloud:1");var player=await h.Player(101);h.Sink.HoldOpcode=1000;
        var frame=Frame(1000);var sending=h.Directory.SendCompletedAsync(player.Identity,frame,default).AsTask();await h.Sink.Sending.Task;
        True(!sending.IsCompleted);Equal(0,h.Sink.Count("Sent",1000));
        h.Sink.Release.TrySetResult();await sending;byte[] read=new byte[frame.Length];await Read(socket,read);True(frame.SequenceEqual(read));Equal(1,h.Sink.Count("Sent",1000));
        True(h.Lifecycle.Contexts[player.Identity.Session.Id].SendCompletedAsync!=null);
    }
    private static async Task StaleGuard()
    {
        await using var h=await Harness.New();using var socket=await h.Connect("cloud:1");var player=await h.Player(101);h.Sink.HoldOpcode=1001;
        var stale=h.Directory.SendCompletedAsync(player.Identity,Frame(1001),default).AsTask();await h.Sink.Sending.Task;
        await player.Identity.Session.SubmitAsync(new Publish(player.Account,player.Channel with {SelectionGeneration=2}));
        h.Sink.Release.TrySetResult();await Failed(stale);Equal(0,h.Sink.Count("Sent",1001));
        var current=await h.Player(101);var frame=Frame(1002);await h.Directory.SendCompletedAsync(current.Identity,frame,default);
        var read=new byte[frame.Length];await Read(socket,read);True(frame.SequenceEqual(read));
    }
    private static async Task CloseReceipts()
    {
        await using var h=await Harness.New();using var socket=await h.Connect("cloud:1");var player=await h.Player(101);h.Sink.HoldOpcode=1003;
        var first=h.Directory.SendCompletedAsync(player.Identity,Frame(1003),default).AsTask();await h.Sink.Sending.Task;
        var queued=h.Directory.SendCompletedAsync(player.Identity,Frame(1004),default).AsTask();await Until(()=>h.Sink.Count("SendEnqueued",1004)==1);
        var stop=h.Server.StopAsync();h.Sink.Release.TrySetResult();await stop;
        await Failed(first);await Failed(queued);await h.Directory.StopAsync();Equal(0,h.Directory.CurrentPlayers().Count);Equal(0,h.Server.ActiveConnections);
    }
    private static async Task ProjectionGuard()
    {
        await using var h=await Harness.New();using var socket=await h.Connect("cloud:1");var player=await h.Player(101);h.Sink.HoldOpcode=1008;
        bool version=true;var stale=h.Directory.SendCompletedAsync(player.Identity,Frame(1008),()=>version,default).AsTask();await h.Sink.Sending.Task;
        version=false;h.Sink.Release.TrySetResult();
        try{await stale;throw new Exception("Expected stale projection");}catch(LocalPlayerProjectionStaleException){}
        True(h.Directory.IsCurrent(player.Identity));True(!h.Directory.Close(player.Identity with {BindingGeneration=player.Identity.BindingGeneration+1}));
        var frame=Frame(1009);await h.Directory.SendCompletedAsync(player.Identity,frame,default);var read=new byte[frame.Length];await Read(socket,read);True(frame.SequenceEqual(read));
    }
    private static async Task ThrowingGuard(int failAt)
    {
        var h=await Harness.New();using var socket=await h.Connect("cloud:1");var player=await h.Player(101);
        int calls=0;var context=h.Lifecycle.Contexts[player.Identity.Session.Id];
        // Use the actual transport receipt directly. On RED this lets owned
        // pumps/owner/directory join even while demonstrating its lost receipt.
        Task receipt=context.SendCompletedAsync!(Frame(1013),()=>Interlocked.Increment(ref calls)==failAt
            ?throw new InvalidOperationException("Synthetic projection guard failure"):true,default).AsTask();
        try
        {
            try {await receipt.WaitAsync(TimeSpan.FromSeconds(2));throw new Exception("Throwing guard unexpectedly sent a frame");}
            catch(InvalidOperationException error)when(error.Message=="Synthetic projection guard failure") { }
            await Until(()=>h.Server.ActiveConnections==0);Equal(0,h.Sink.Count("Sent",1013));
            Equal(1,h.Sink.Count("SendFailed",1013));Equal(0,h.Directory.RegisteredSessions().Count);
        }
        finally {await h.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));}
    }
    private static async Task DiagnosticFailure()
    {
        var h=await Harness.New();using var socket=await h.Connect("cloud:1");var player=await h.Player(101);h.Sink.FailSentOpcode=1005;
        try
        {
            var send=h.Directory.SendCompletedAsync(player.Identity,Frame(1005),default).AsTask();await Failed(send);
            await Until(()=>h.Server.ActiveConnections==0);await h.Directory.StopAsync();Equal(0,h.Directory.CurrentPlayers().Count);
        }
        finally{try{await h.DisposeAsync();}catch(IOException error)when(error.Message=="Synthetic Sent diagnostic failure"){} }
    }
    private sealed class GenericSeedRoute:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var character=new LocalCharacter(101,0,"Tcp101",0,100,1,1,new(ImmutableDictionary<string,long>.Empty),1,0,100,200,1,0,"synthetic");
            var account=new LocalAccountSnapshot(context.AuthenticatedAccount,context.Session.Id,1,LocalEntryPhase.TownReady,[character],character);
            await context.Session.SubmitAsync(new Publish(account,new(LocalChannelKind.Prey,true){SelectionGeneration=1}),token);
            return new("GenericSeed");
        }
    }
    private static async Task WithoutLifecycle()
    {
        await using var h=await Harness.New(new GenericSeedRoute(),withLifecycle:false);
        using var socket=await h.Connect("cloud:1");
        await Write(socket,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1900,0,[]));
        await Until(()=>h.Sink.Count("DispatchCompleted",1900)==1);
        Equal((ushort)101,h.Directory.RegisteredSessions().Single().Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id);
        Equal(0,h.Directory.CurrentPlayers().Count);Equal(0,h.Lifecycle.Contexts.Count);
    }
    private sealed class AwaitedReceiptRoute:IFrameHandler,IDisposable
    {
        // Test-only escape cancels the *handler's wait*, never the production
        // receipt. It lets the RED run unblock dispatch and join all original
        // socket/owner tasks after observing the shutdown timeout.
        public readonly CancellationTokenSource CleanupRelease=new();
        public readonly TaskCompletionSource Waiting=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task? Receipt;
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            Receipt=context.SendCompletedAsync!(Frame(1012),null,token).AsTask();
            Waiting.TrySetResult();
            await Receipt.WaitAsync(CleanupRelease.Token);
            return new("ReceiptCompleted");
        }
        public void Dispose()=>CleanupRelease.Dispose();
    }
    private static async Task InternalReceiptCleanup(bool sameBatch)
    {
        using var route=new AwaitedReceiptRoute();var h=await Harness.New(route);
        Socket? socket=null;Task? first=null,stop=null;
        try
        {
            socket=await h.Connect("cloud:1");var player=await h.Player(101);
            h.Sink.HoldOpcode=sameBatch?(ushort)1010:(ushort)1011;h.Sink.FailSentOpcode=1011;
            // Hold the preceding write so that both 1011 and 1012 leave the
            // channel together. A queue drain alone cannot reach 1012 then.
            Task? preceding=null;
            if(sameBatch)
            {
                preceding=h.Directory.SendCompletedAsync(player.Identity,Frame(1010),default).AsTask();
                await h.Sink.Sending.Task.WaitAsync(TimeSpan.FromSeconds(3));
            }
            first=h.Directory.SendCompletedAsync(player.Identity,Frame(1011),default).AsTask();
            await h.Sink.Sending.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Until(()=>h.Sink.Count("SendEnqueued",1011)==1);
            await Write(socket,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1900,0,[]));
            await route.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Until(()=>h.Sink.Count("SendEnqueued",1012)==1);True(!route.Receipt!.IsCompleted);
            h.Sink.Release.TrySetResult();
            if(preceding!=null)await preceding.WaitAsync(TimeSpan.FromSeconds(3));
            // The failed receipt is a stable fact. ClosingConnections is a
            // transient count and may already be zero after a healthy cleanup.
            try
            {await first.WaitAsync(TimeSpan.FromSeconds(3));throw new InvalidOperationException("Synthetic Sent failure did not fail its receipt");}
            catch(IOException error)when(error.Message=="Synthetic Sent diagnostic failure") { }
            Equal(1,h.Sink.Count("Sent",1011));
            stop=h.Server.StopAsync();
            try{await ExpectedDiagnosticStop(stop,TimeSpan.FromSeconds(2));}
            catch(TimeoutException error)
            {throw new InvalidOperationException("Shutdown waits for DispatchJoin before completing the queued receipt awaited by that dispatch",error);}
            True(route.Receipt.IsCanceled);Equal(0,h.Sink.Count("Sent",1012));
            Equal(0,h.Server.ActiveConnections);Equal(0,h.Directory.RegisteredSessions().Count);
        }
        finally
        {
            // Release only the test wait, even when a lost receipt is unreachable.
            route.CleanupRelease.Cancel();h.Sink.Release.TrySetResult();socket?.Dispose();
            await ExpectedDiagnosticStop(stop??h.Server.StopAsync(),TimeSpan.FromSeconds(3));
            if(first!=null)await Failed(first.WaitAsync(TimeSpan.FromSeconds(3)));
            if(route.Receipt is {IsCompleted:true})await Failed(route.Receipt);
            try{await h.DisposeAsync();}catch(IOException error)when(error.Message=="Synthetic Sent diagnostic failure"){}
        }
    }
    private static async Task ExpectedDiagnosticStop(Task stop,TimeSpan timeout)
    {
        try{await stop.WaitAsync(timeout);}
        catch(IOException error)when(error.Message=="Synthetic Sent diagnostic failure"){}
    }
    private static async Task SlowSocket()
    {
        await using var h=await Harness.New();using var slow=await h.Connect("cloud:1");using var healthy=await h.Connect("cloud:2");
        var a=await h.Player(101);var b=await h.Player(102);Task? blocked=null;
        for(int i=0;i<32;i++)
        {
            var send=h.Directory.SendCompletedAsync(a.Identity,Frame(1006,256*1024),default).AsTask();
            if(await Task.WhenAny(send,Task.Delay(50))!=send){blocked=send;break;}await send;
        }
        True(blocked!=null);int sent=h.Sink.Count("Sent",1006);await Task.Delay(100);True(!blocked!.IsCompleted);Equal(sent,h.Sink.Count("Sent",1006));
        var frame=Frame(1007);await h.Directory.SendCompletedAsync(b.Identity,frame,default);var read=new byte[frame.Length];await Read(healthy,read);True(read.SequenceEqual(frame));
        slow.Dispose();await Failed(blocked);await Until(()=>h.Directory.FindUid(101,50) is null);True(h.Directory.IsCurrent(b.Identity));
    }
    private static async Task Read(Socket socket,byte[] buffer)
    {using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));int offset=0;while(offset<buffer.Length){int n=await socket.ReceiveAsync(buffer.AsMemory(offset),SocketFlags.None,timeout.Token);if(n==0)throw new EndOfStreamException();offset+=n;}}
    private static async Task Write(Socket socket,byte[] buffer)
    {using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));int offset=0;while(offset<buffer.Length){int n=await socket.SendAsync(buffer.AsMemory(offset),SocketFlags.None,timeout.Token);if(n==0)throw new EndOfStreamException();offset+=n;}}
    private static async Task Failed(Task task){try{await task;}catch(Exception){return;}throw new Exception("Expected failed or canceled receipt");}
    private static void True(bool value){if(!value)throw new Exception("Expected true");}
    private static void Equal<T>(T expected,T actual){if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new Exception($"Expected {expected}, actual {actual}");}
    private static async Task Until(Func<bool> condition){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));while(!condition()){timeout.Token.ThrowIfCancellationRequested();await Task.Delay(5,timeout.Token);}}
}
