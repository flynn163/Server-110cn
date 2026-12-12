using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// Synthetic traffic isolates the shared transport contract from account/party rules.
// All bytes still pass through the real listener, bounded outbound queue and socket pump.
internal static class LocalPartyTransportTests
{
    private const ushort PublishOpcode=65061,BarrierOpcode=65062,NoticeOpcode=65063,GateOpcode=65064;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Party real TCP blocked recipient overflow retires only that connection and preserves publisher ACKs",()=>SlowRecipient(8));
        yield return("Party real TCP queue slot overflow isolates a blocked recipient below its byte budget",()=>SlowRecipient(1));
        yield return("Party real TCP rechecks queued and prewrite guards without closing the usable connection",SupersededBeforeWrite);
        yield return("Party real TCP enqueues a required multi-frame projection atomically within its byte bound",AtomicBatch);
        yield return("Party real TCP queues a guarded projection in one slot and calls Sent only on its final frame",AtomicProjection);
    }

    private static async Task AtomicBatch()
    {
        await using var fixture=await Fixture.Create();var peer=await fixture.Open();
        fixture.Sink.ArmGate(peer.Context.Session.Id,GateOpcode,1);
        Check.True(peer.Context.TrySendBatch!([PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,GateOpcode,1,[1])],()=>true));
        try
        {
            await fixture.Sink.GateEntered.Task.WaitAsync(fixture.Token);
            var batch=Enumerable.Range(2,fixture.Options.SendQueueCapacity+1).Select(sequence=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                NoticeOpcode,(ushort)sequence,[(byte)sequence])).ToArray();
            Check.True(peer.Context.TrySendBatch!(batch,()=>true),"A bounded required batch must occupy one queue slot, even while the preceding frame awaits I/O");
            Check.True(peer.Context.Session.Snapshot.Active,"A healthy recipient was mistaken for a saturated connection inside one batch");
        }
        finally{fixture.Sink.ReleaseGate();}
        await Expect(peer.Socket,0,GateOpcode,1,[1],fixture.Token);
        for(ushort sequence=2;sequence<=fixture.Options.SendQueueCapacity+2;sequence++)await Expect(peer.Socket,0,NoticeOpcode,sequence,[(byte)sequence],fixture.Token);
        await Barrier(peer,20,fixture.Token);
        var large=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,NoticeOpcode,21,new byte[WireRules.MaximumFrameBytes-16]);
        Check.Throws<ProtocolException>(()=>peer.Context.TrySendBatch!([large,large],()=>true));
        Check.Throws<ArgumentOutOfRangeException>(()=>peer.Context.TrySendBatch!(Enumerable.Repeat(large,33).ToArray(),()=>true));
        Check.True(peer.Context.Session.Snapshot.Active);
        await Barrier(peer,22,fixture.Token);await fixture.StopAndAssert(1);
    }

    private static async Task AtomicProjection()
    {
        await using var f=await Fixture.Create();var peer=await f.Open();
        var session=peer.Context.Session.Id;
        int capacity=f.Options.SendQueueCapacity;
        ushort last=(ushort)(capacity+2);
        int sent=0,completedAt=0;
        byte[] Frame(ushort sequence)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,NoticeOpcode,sequence,[(byte)sequence]);
        void Sent()
        {
            Interlocked.Increment(ref sent);
            int completed=Enumerable.Range(2,capacity+1).Count(sequence=>f.Sink.Has(session,"Sent",NoticeOpcode,(ushort)sequence));
            Volatile.Write(ref completedAt,completed);
        }

        f.Sink.ArmGate(session,GateOpcode,1);
        Check.True(peer.Context.TrySendBatch!([PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,GateOpcode,1,[1])],()=>true));
        try
        {
            await f.Sink.GateEntered.Task.WaitAsync(f.Token);
            var projection=Enumerable.Range(2,capacity+1).Select(sequence=>Frame((ushort)sequence)).ToArray();
            Check.True(peer.Context.TrySendProjection!(projection,()=>true,Sent),"A guarded projection larger than the queue capacity must fit in one slot");
            foreach(byte[] raw in projection)Array.Clear(raw);
            for(ushort offset=1;offset<capacity;offset++)
                Check.True(peer.Context.TrySendBatch!([Frame((ushort)(last+offset))],()=>true));
            Check.Equal(0,Volatile.Read(ref sent));
            Check.True(peer.Context.Session.Snapshot.Active);
        }
        finally {f.Sink.ReleaseGate();}
        await Expect(peer.Socket,0,GateOpcode,1,[1],f.Token);
        for(ushort sequence=2;sequence<last+capacity;sequence++)
            await Expect(peer.Socket,0,NoticeOpcode,sequence,[(byte)sequence],f.Token);
        await Barrier(peer,40,f.Token);
        Check.Equal(1,Volatile.Read(ref sent));
        Check.Equal(capacity+1,Volatile.Read(ref completedAt));

        bool Guard()=>!f.Sink.Has(session,"Sent",NoticeOpcode,41);
        Check.True(peer.Context.TrySendProjection!([Frame(41),Frame(42),Frame(43)],Guard,Sent));
        await Expect(peer.Socket,0,NoticeOpcode,41,[41],f.Token);
        await Barrier(peer,44,f.Token);
        Check.True(f.Sink.Has(session,"PartyProjectionSuperseded",NoticeOpcode,42));
        Check.True(f.Sink.Has(session,"PartyProjectionSuperseded",NoticeOpcode,43));
        Check.Equal(1,Volatile.Read(ref sent));
        Check.True(!peer.Context.TrySendProjection!([Frame(45)],Guard,Sent));

        var large=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,NoticeOpcode,46,new byte[WireRules.MaximumFrameBytes-16]);
        Check.Throws<ProtocolException>(()=>peer.Context.TrySendProjection!([Frame(47),large],()=>true,Sent));
        Check.Throws<ArgumentOutOfRangeException>(()=>peer.Context.TrySendProjection!(Enumerable.Repeat(Frame(48),33).ToArray(),()=>true,Sent));
        Check.Throws<ArgumentOutOfRangeException>(()=>peer.Context.TrySendProjection!([],()=>true,Sent));
        await Barrier(peer,49,f.Token);
        Check.Equal(1,Volatile.Read(ref sent));
        await f.StopAndAssert(1);
    }

    private static async Task SlowRecipient(int sendQueueCapacity)
    {
        await using var f=await Fixture.Create(sendQueueCapacity);
        var publisher=await f.Open();var healthy=await f.Open();var slow=await f.Open(smallReceiveBuffer:true);
        Check.Equal(3,publisher.Context.OnlinePeers!().Count);
        Check.True(publisher.Context.OnlinePeers!().All(peer=>peer.TrySendBatch is not null));
        ushort blocked=0,sequence=0;

        // Publish only one frame at a time until a real socket write stops completing.
        // A 1 MiB frame can fill kernel buffers; an unread small packet cannot prove this.
        for(int attempt=0;attempt<64;attempt++)
        {
            sequence++;
            await Publish(publisher,healthy,sequence,queued:2,rejected:0,f.Token);
            if(sequence==1)
            {
                byte[] prefix=new byte[17];await ReadExactly(slow.Socket,prefix,f.Token);
                Check.Equal((byte)0,prefix[0]);Check.Equal(NoticeOpcode,BinaryPrimitives.ReadUInt16LittleEndian(prefix.AsSpan(1)));
                Check.Equal(WireRules.MaximumFrameBytes,BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(3)));
                Check.Equal(sequence,BinaryPrimitives.ReadUInt16LittleEndian(prefix.AsSpan(11)));
                Check.Equal((byte)0xA7,prefix[16]); // The socket has actually started delivering the large frame.
            }
            ushort candidate=sequence;
            await Until(()=>f.Sink.Has(slow.Context.Session.Id,"Sending",NoticeOpcode,candidate),f.Token);
            if(f.Sink.Has(slow.Context.Session.Id,"Sent",NoticeOpcode,candidate))continue;

            // Exercise both other receive/dispatch/send pumps while this sink is completely
            // unblocked. The observation interval distinguishes a pending write from scheduling.
            await Barrier(publisher,(ushort)(1000+sequence),f.Token);
            await Barrier(healthy,(ushort)(2000+sequence),f.Token);
            if(await CompletesWithin(()=>f.Sink.Has(slow.Context.Session.Id,"Sent",NoticeOpcode,candidate),
                TimeSpan.FromMilliseconds(250),f.Token))continue;
            blocked=candidate;break;
        }
        Check.True(blocked!=0,"Could not establish actual socket backpressure within 64 maximum-sized frames; isolation was not proved");
        Check.True(!f.Sink.GateEntered.Task.IsCompleted,"Slow-recipient evidence must come from socket I/O, not the diagnostic gate");

        // No further reads from slow: the current socket write owns one frame and every
        // following publication now consumes the existing bounded recipient queue.
        int capacity=Math.Min(f.Options.SendQueueCapacity,f.Options.MaxOutboundPendingBytes/WireRules.MaximumFrameBytes);
        Check.True(capacity>0);
        for(int queued=0;queued<capacity;queued++)
        {
            Check.True(!f.Sink.Has(slow.Context.Session.Id,"Sent",NoticeOpcode,blocked),"The observed blocked frame unexpectedly completed before overflow");
            await Publish(publisher,healthy,++sequence,queued:2,rejected:0,f.Token);
        }
        await Publish(publisher,healthy,++sequence,queued:1,rejected:1,f.Token);
        Check.True(!slow.Context.Session.Snapshot.Active,"Overflow must synchronously retire the saturated recipient");
        await Until(()=>f.Server.ActiveConnections==2&&f.Lifecycle.Closed.ContainsKey(slow.Context.Session.Id),f.Token);
        Check.Equal(1L,f.Server.ClosedConnections);
        Check.True(publisher.Context.Session.Snapshot.Active&&healthy.Context.Session.Snapshot.Active);
        Check.True(f.Sink.Has(slow.Context.Session.Id,"SendFailed",NoticeOpcode,blocked),"The pending real send must be canceled and joined on recipient retirement");

        // A publication following retirement still reaches the remaining peer and ACKs its
        // publisher; barriers on both sockets also prove their framing and dispatch survived.
        await Publish(publisher,healthy,++sequence,queued:1,rejected:0,f.Token);
        await Barrier(publisher,4000,f.Token);await Barrier(healthy,4001,f.Token);
        Check.Equal(2,publisher.Context.OnlinePeers!().Count);
        await DrainClosed(slow.Socket,f.Token);
        await f.StopAndAssert(3);
    }

    private static async Task SupersededBeforeWrite()
    {
        await using var f=await Fixture.Create();var peer=await f.Open();int current=1;
        bool Guard()=>Volatile.Read(ref current)==1;
        f.Sink.ArmGate(peer.Context.Session.Id,GateOpcode,1);
        byte[] first=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,GateOpcode,1,[0x11]);
        byte[] queued=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,NoticeOpcode,2,[0x22]);
        Check.True(peer.Context.TrySendBatch!([first],Guard));
        try
        {
            await f.Sink.GateEntered.Task.WaitAsync(f.Token);
            Check.True(peer.Context.TrySendBatch!([queued],Guard));
            await Write(peer.Socket,Request(BarrierOpcode,3),f.Token);
            await Until(()=>f.Sink.Has(peer.Context.Session.Id,"SendEnqueued",BarrierOpcode,3),f.Token);
            // The first frame has passed its initial guard and is inside awaited Sending
            // diagnostics, but no socket write has started. The second remains queued.
            Volatile.Write(ref current,0);
        }
        finally {f.Sink.ReleaseGate();}

        // This unguarded ACK is behind both stale frames. Receiving it first proves neither
        // old frame reached the wire; a timed absence of data would not establish that.
        await Expect(peer.Socket,1,BarrierOpcode,3,[0xBA],f.Token);
        await Until(()=>f.Sink.Has(peer.Context.Session.Id,"PartyProjectionSuperseded",GateOpcode,1)
            &&f.Sink.Has(peer.Context.Session.Id,"PartyProjectionSuperseded",NoticeOpcode,2),f.Token);
        Check.True(!f.Sink.Has(peer.Context.Session.Id,"Sent",GateOpcode,1));
        Check.True(!f.Sink.Has(peer.Context.Session.Id,"Sending",NoticeOpcode,2));
        Check.True(!peer.Context.TrySendBatch!([queued],Guard),"A stale batch must also be refused before enqueue");
        await Barrier(peer,4,f.Token);
        Check.True(peer.Context.Session.Snapshot.Active);Check.Equal(1,f.Server.ActiveConnections);
        await f.StopAndAssert(1);
    }

    private static async Task Publish(Peer publisher,Peer healthy,ushort sequence,byte queued,byte rejected,CancellationToken token)
    {
        await Write(publisher.Socket,Request(PublishOpcode,sequence),token);
        WirePacket notice=await Read(healthy.Socket,token);
        Check.Equal((byte)0,notice.Class);Check.Equal(NoticeOpcode,notice.Opcode);Check.Equal(sequence,notice.Sequence);
        Check.Equal(WireRules.MaximumFrameBytes-16,notice.Body.Length);
        Check.True(notice.Body.All(value=>value==0xA7),"Healthy peer must receive the complete independent synthetic payload");
        await Expect(publisher.Socket,1,PublishOpcode,sequence,[queued,rejected],token);
    }

    private static async Task Barrier(Peer peer,ushort sequence,CancellationToken token)
    {await Write(peer.Socket,Request(BarrierOpcode,sequence),token);await Expect(peer.Socket,1,BarrierOpcode,sequence,[0xBA],token);}

    private static byte[] Request(ushort opcode,ushort sequence)=>PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,[]);
    private static async Task Write(Socket socket,byte[] bytes,CancellationToken token)
    {
        int sent=0;
        while(sent<bytes.Length)
        {int count=await socket.SendAsync(bytes.AsMemory(sent),SocketFlags.None,token);Check.True(count>0);sent+=count;}
    }
    private static async Task ReadExactly(Socket socket,Memory<byte> bytes,CancellationToken token)
    {
        int read=0;
        while(read<bytes.Length)
        {int count=await socket.ReceiveAsync(bytes[read..],SocketFlags.None,token);Check.True(count>0,"Unexpected EOF in a required complete frame");read+=count;}
    }
    private static async Task<WirePacket> Read(Socket socket,CancellationToken token)
    {
        byte[] header=new byte[16];await ReadExactly(socket,header,token);
        int length=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(3));
        Check.True(length>=16&&length<=WireRules.MaximumFrameBytes,"Synthetic reply declared an invalid frame size");
        byte[] raw=new byte[length];header.CopyTo(raw,0);await ReadExactly(socket,raw.AsMemory(16),token);
        return PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
    }
    private static async Task Expect(Socket socket,byte cls,ushort opcode,ushort sequence,byte[] body,CancellationToken token)
    {
        var actual=await Read(socket,token);Check.Equal(cls,actual.Class);Check.Equal(opcode,actual.Opcode);
        Check.Equal(sequence,actual.Sequence);Check.Bytes(body,actual.Body);
    }
    private static async Task Until(Func<bool> condition,CancellationToken token)
    {while(!condition())await Task.Delay(5,token);}
    private static async Task<bool> CompletesWithin(Func<bool> condition,TimeSpan interval,CancellationToken token)
    {
        var watch=Stopwatch.StartNew();
        while(!condition())
        {token.ThrowIfCancellationRequested();if(watch.Elapsed>=interval)return false;await Task.Delay(5,token);}
        return true;
    }
    private static async Task DrainClosed(Socket socket,CancellationToken token)
    {
        byte[] buffer=new byte[65536];
        try {while(await socket.ReceiveAsync(buffer,SocketFlags.None,token)>0){} }
        catch(SocketException error) when(error.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.Shutdown) { }
    }

    private sealed record Peer(Socket Socket,RouteContext Context);

    private sealed class Fixture:IAsyncDisposable
    {
        private readonly CancellationTokenSource _deadline=new(TimeSpan.FromSeconds(40));
        private readonly List<Socket> _clients=[];
        public CancellationToken Token=>_deadline.Token;
        public ServerOptions Options {get;}
        public ContextLifecycle Lifecycle {get;}=new();
        public ProbeSink Sink {get;}
        public TcpServer Server {get;}
        private Fixture(int sendQueueCapacity)
        {
            // Keep the slot limit below the native 32-frame batch limit, independent of production defaults.
            Options=new(){ChannelPort=0,GamePort=0,SendQueueCapacity=sendQueueCapacity};
            Sink=new(Token);var handler=new SyntheticPublisher();
            Server=new(Options,new RouteRegistry([
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,PublishOpcode),handler),
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,BarrierOpcode),handler)]),Sink,NullLogger.Instance,
                lifecycle:Lifecycle);
        }
        public static async Task<Fixture> Create(int sendQueueCapacity=8)
        {
            var fixture=new Fixture(sendQueueCapacity);
            try {await fixture.Server.StartAsync(fixture.Token);return fixture;}
            catch {await fixture.DisposeAsync();throw;}
        }
        public async Task<Peer> Open(bool smallReceiveBuffer=false)
        {
            int index=Lifecycle.Opened.Count;
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            _clients.Add(socket);
            if(smallReceiveBuffer)socket.ReceiveBufferSize=1024; // Set before Connect to limit the negotiated window too.
            await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort,Token);
            await Until(()=>Lifecycle.Opened.Count>index,Token);
            return new(socket,Lifecycle.Opened.ToArray()[index]);
        }
        public async Task StopAndAssert(int connections)
        {
            int game=Server.GamePort,channel=Server.ChannelPort;
            await Server.StopAsync().WaitAsync(Token);
            Check.Equal(0,Server.ActiveConnections);Check.Equal((long)connections,Server.ClosedConnections);
            Check.Equal(connections,Lifecycle.Closed.Count);Check.Equal(0,Sink.Count("ConnectionFailure"));
            using var first=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            using var second=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            first.Bind(new IPEndPoint(IPAddress.Loopback,game));second.Bind(new IPEndPoint(IPAddress.Loopback,channel));
        }
        public async ValueTask DisposeAsync()
        {
            Sink.ReleaseGate();foreach(var socket in _clients)socket.Dispose();
            using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try {await Server.DisposeAsync().AsTask().WaitAsync(cleanup.Token);}
            finally {_deadline.Cancel();_deadline.Dispose();}
        }
    }

    private sealed class ContextLifecycle:IConnectionLifecycle
    {
        public ConcurrentQueue<RouteContext> Opened {get;}=new();
        public ConcurrentDictionary<Guid,bool> Closed {get;}=new();
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {Check.Equal(TransportKind.Game,transport);Opened.Enqueue(context);return ValueTask.CompletedTask;}
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {Closed.TryAdd(session.Id,true);return ValueTask.CompletedTask;}
    }

    private sealed class SyntheticPublisher:IFrameHandler
    {
        private readonly byte[] _largeBody=Enumerable.Repeat((byte)0xA7,WireRules.MaximumFrameBytes-16).ToArray();
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await context.Session.SubmitAsync(new ObserveFrameCommand("synthetic-party-transport"),token);
            byte[] reply=[0xBA];
            if(packet.Opcode==PublishOpcode)
            {
                byte queued=0,rejected=0;
                byte[] notice=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,NoticeOpcode,packet.Sequence,_largeBody);
                foreach(var peer in context.OnlinePeers!())
                {
                    if(peer.Session.Id==context.Session.Id)continue;
                    if(peer.TrySendBatch!([notice],()=>true))queued++;else rejected++;
                }
                reply=[queued,rejected];
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,reply),token);
            return new("TestOnlySyntheticPartyTransport");
        }
    }

    private sealed record Observation(Guid? Session,string Outcome,ushort? Opcode,ushort Sequence);
    private sealed class ProbeSink(CancellationToken deadline):IDiagnosticSink
    {
        // Keep only identifiers: retaining all 1 MiB diagnostic payloads would distort this test.
        private readonly ConcurrentQueue<Observation> _observations=new();
        private readonly TaskCompletionSource _release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Guid? _gateSession;private ushort _gateOpcode,_gateSequence;private int _gateClaimed;
        public TaskCompletionSource GateEntered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void ArmGate(Guid session,ushort opcode,ushort sequence)
        {_gateSession=session;_gateOpcode=opcode;_gateSequence=sequence;}
        public void ReleaseGate()=>_release.TrySetResult();
        public bool Has(Guid session,string outcome,ushort opcode,ushort sequence)=>_observations.Any(row=>
            row.Session==session&&row.Outcome==outcome&&row.Opcode==opcode&&row.Sequence==sequence);
        public int Count(string outcome)=>_observations.Count(row=>row.Outcome==outcome);
        public async ValueTask RecordAsync(FrameTrace trace,CancellationToken token)
        {
            ushort sequence=trace.Raw.Length>=13?BinaryPrimitives.ReadUInt16LittleEndian(trace.Raw.AsSpan(11)):(ushort)0;
            _observations.Enqueue(new(trace.Context?.SessionId,trace.Outcome,trace.Opcode,sequence));
            if(trace.Outcome=="Sending"&&trace.Context?.SessionId==_gateSession&&trace.Opcode==_gateOpcode
                &&sequence==_gateSequence&&Interlocked.Exchange(ref _gateClaimed,1)==0)
            {GateEntered.TrySetResult();await _release.Task.WaitAsync(deadline);}
        }
    }
}
