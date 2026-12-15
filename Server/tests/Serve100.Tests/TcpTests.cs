using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class TcpTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Real TCP split/coalesced requests and no fake gameplay ACK",Replay);
        yield return ("Real TCP bounded send path using independent synthetic reply",Send);
        yield return ("Outbound frame validation accepts complete wire frames without allocating and rejects malformed frames",OutboundFrameValidation);
        yield return ("Real socket readable data drained by another receive is not peer EOF",ReadableDrainIsNotEof);
        yield return ("Real TCP concurrent synthetic traffic preserves live peers and complete replies",ConcurrentTraffic);
        yield return ("Real TCP wrong CRC and incomplete EOF rejection",Rejected);
        yield return ("Shared dungeon unclassified command refuses only its request and still rejects malformed input",SharedRefusal);
        yield return ("Real TCP disconnect cancels blocked command and late mutation",Disconnect);
        yield return ("Real TCP normal stop joins tasks and releases both ports",Stop);
        yield return ("Startup bind failure releases earlier listener",BindFailure);
        yield return ("Concurrent peer close and server stop release all tracked tasks",ConcurrentClose);
        yield return ("Received frame batch preserved while dispatch queue is backpressured",BatchClose);
        yield return ("Real TCP compressed frame diagnostics retain complete independent plaintext and decode errors",CompressedDiagnostics);
        yield return ("Real TCP channel diagnostics use handshake owner and preserve unavailable state",ChannelDiagnostics);
        yield return ("Aborted channel accept keeps the listener accepting the next client",AcceptResetKeepsListener);
    }
    private static ServerOptions Options()=>new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=1,SendQueueCapacity=1,SessionQueueCapacity=1};
    private static TcpServer Server(IDiagnosticSink sink,RouteRegistry? routes=null,Func<GameSession>? factory=null)=>
        new(Options(),routes??RouteRegistry.Foundation(),sink,NullLogger.Instance,factory);
    private static async Task<Socket> Client(int port,CancellationToken token=default)
    {
        var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        try {await client.ConnectAsync(IPAddress.Loopback,port,token);return client;}
        catch {client.Dispose();throw;}
    }
    private static async Task Write(Socket client,byte[] bytes,CancellationToken token=default)
    {int n=0;while(n<bytes.Length){int sent=await client.SendAsync(bytes.AsMemory(n),SocketFlags.None,token);Check.True(sent>0);n+=sent;}}
    private static async Task NoReply(Socket client)
    {using var timeout=new CancellationTokenSource(150);await Check.ThrowsAsync<OperationCanceledException>(async()=>await client.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}
    private sealed record UnclassifiedCommand : SessionCommand;
    private sealed class UnclassifiedHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalEntryPackets.ReadEmptyRequest(packet.Body);
            var result=await context.Session.SubmitAsync(new UnclassifiedCommand(),token);
            throw new ProtocolException("Unclassified command reached a handler expecting a module result: "+result.Status);
        }
    }
    private static async Task SharedRefusal()
    {
        await using var party=await LocalPartyDungeonCoordinatorTests.Fixture.Create(2,
            decorate:(_,inner)=>new LocalPartyDungeonGuardExecutor(inner));
        Check.True((await party.Enter()).Accepted);await party.Load();
        var session=party.Leader.Session;var before=session.Snapshot;
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,65000);
        var sink=new MemorySink();
        var next=key with {Opcode=65001};var reply=ProtocolTests.Sample("retry_pcap0856_S2C_op37.bin");
        var routes=new RouteRegistry([new(key,new UnclassifiedHandler()),new(next,new PayloadReplyHandler(reply,null))]);
        await using var server=Server(sink,routes,()=>session);
        await server.StartAsync();using var client=await Client(server.GamePort);
        await Write(client,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,key.Opcode,1,[]));
        await Check.Eventually(()=>sink.Count("LocalPartyDungeonRejected")+sink.Count("RejectedProtocol")>0);
        Check.Equal(1,sink.Count("LocalPartyDungeonRejected"));
        await Write(client,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,next.Opcode,2,[]));
        using var stream=new NetworkStream(client,ownsSocket:false);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        byte[] notice=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,1,
            LocalServerNoticePackets.Announcement("当前组队副本中无法执行此操作。"));
        var received=new byte[notice.Length+reply.Length];
        await stream.ReadExactlyAsync(received,timeout.Token);
        Check.Bytes([..notice,..reply],received);
        Check.True(session.Snapshot.Active&&before.Modules!.SequenceEqual(session.Snapshot.Modules!));
        Check.True(party.Players[1].Session.Snapshot.Active);
        await Write(client,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,key.Opcode,3,[1]));
        await Check.Eventually(()=>sink.Count("RejectedProtocol")==1&&sink.Count("Disconnected")==1);
    }
    private static async Task AcceptResetKeepsListener()
    {
        var sink=new MemorySink();await using var server=Server(sink);await server.StartAsync();
        for(int i=0;i<32;i++)
        {
            using var probe=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            probe.LingerState=new LingerOption(true,0);
            await probe.ConnectAsync(IPAddress.Loopback,server.ChannelPort);
        }
        using var channel=await Client(server.ChannelPort);
        await Write(channel,PacketCodec.EncodeChannel(PacketDirection.ClientToServer,9,[]));
        await Check.Eventually(()=>sink.Count("PENDING")>=1);
    }
    private static async Task Replay()
    {
        var sink=new MemorySink();await using var server=Server(sink);await server.StartAsync();using var client=await Client(server.GamePort);
        byte[] one=ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin"),two=ProtocolTests.Sample("retry_pcap0692_C2S_op19.bin");
        foreach(byte b in one)await Write(client,[b]);await Write(client,two.Concat(one).ToArray());
        await Check.Eventually(()=>sink.Count("PENDING")==3);Check.Equal(3,sink.Count("Received"));
        Check.True(sink.Traces.Where(t=>t.Outcome=="Received").All(t=>t.Raw.Length is 15 or 41));await NoReply(client);
        foreach(var trace in sink.Traces.Where(t=>t.Outcome is "Received" or "PENDING"))
        {Check.Equal("Decoded",trace.Payload!.DecodeStatus);Check.Equal("wire",trace.Payload.PlainBodyEncoding);Check.Bytes(trace.Raw[13..],trace.Payload.PlainBody!);}
        using var channel=await Client(server.ChannelPort);await Write(channel,PacketCodec.EncodeChannel(PacketDirection.ClientToServer,9,[]));
        await Check.Eventually(()=>sink.Count("PENDING")==4);await NoReply(channel);
        byte[] unknown=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,65500,0,[]);await Write(client,unknown);
        await Check.Eventually(()=>sink.Count("UnsupportedOpcode")==1);await NoReply(client);
    }
    private static async Task Send()
    {
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,37);var sink=new MemorySink();
        await using var server=Server(sink,new RouteRegistry([new(key,new SyntheticReplyHandler())]));await server.StartAsync();using var client=await Client(server.GamePort);
        await Write(client,ProtocolTests.Sample("retry_pcap0854_C2S_op37.bin"));byte[] actual=new byte[17];int read=0;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while(read<actual.Length){int n=await client.ReceiveAsync(actual.AsMemory(read),SocketFlags.None,timeout.Token);Check.True(n>0);read+=n;}
        Check.Bytes(ProtocolTests.Sample("retry_pcap0856_S2C_op37.bin"),actual);await Check.Eventually(()=>sink.Count("Sent")==1);
    }
    private static Task OutboundFrameValidation()
    {
        const PacketDirection direction=PacketDirection.ServerToClient;
        (TransportKind Kind,byte[] Raw)[] frames=[
            (TransportKind.Game,ProtocolTests.Sample("retry_pcap0856_S2C_op37.bin")),
            (TransportKind.Game,ProtocolTests.Sample("retry_pcap0224_S2C_op356.bin")),
            (TransportKind.Channel,ProtocolTests.Sample("public_channel_S2C_op12.bin"))];

        foreach(var (kind,raw) in frames)PacketCodec.Validate(raw,kind,direction,raw.Length);
        long start=GC.GetAllocatedBytesForCurrentThread();
        for(int round=0;round<32;round++)
            foreach(var (kind,raw) in frames)PacketCodec.Validate(raw,kind,direction,raw.Length);
        Check.Equal(0L,GC.GetAllocatedBytesForCurrentThread()-start);

        foreach(var (kind,raw) in frames)
            Check.Throws<ProtocolException>(()=>PacketCodec.Validate(raw,kind,direction,raw.Length-1));
        frames[0].Raw[^1]^=1;
        frames[1].Raw[7]^=1;
        frames[2].Raw[0]^=1;
        foreach(var (kind,raw) in frames)
            Check.Throws<ProtocolException>(()=>PacketCodec.Validate(raw,kind,direction));
        return Task.CompletedTask;
    }
    private static async Task ReadableDrainIsNotEof()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback,0));listener.Listen(1);
        using var client=await Client(((IPEndPoint)listener.LocalEndPoint!).Port,timeout.Token);
        using var peer=await listener.AcceptAsync(timeout.Token);Task monitor=Task.CompletedTask;
        try
        {
            await Write(client,[0xA5],timeout.Token);
            await Check.Eventually(()=>peer.Poll(0,SelectMode.SelectRead));
            bool readable=peer.Poll(0,SelectMode.SelectRead);Check.True(readable);
            // Force the production receive pump's legal interleaving between the two old checks.
            byte[] received=new byte[1];Check.Equal(1,await peer.ReceiveAsync(received,SocketFlags.None,timeout.Token));
            Check.Equal(0,peer.Available);Check.True(readable && peer.Available==0,"The old predicate falsely reports a live socket as EOF");
            monitor=TcpServer.WaitForPeerEofAsync(peer,timeout.Token);
            Check.True(!monitor.IsCompleted,"An empty live socket must wait, not cancel the owner");
            await Write(client,[0x5A],timeout.Token);
            Check.Equal(1,await peer.ReceiveAsync(received,SocketFlags.None,timeout.Token));Check.Equal((byte)0x5A,received[0]);
            Check.True(!monitor.IsCompleted,"Concurrent receive may drain data without establishing EOF");
            client.Shutdown(SocketShutdown.Send);await monitor.WaitAsync(timeout.Token);
        }
        finally
        {
            timeout.Cancel();peer.Dispose();
            try {await monitor;}catch(OperationCanceledException) when(timeout.IsCancellationRequested) { }
        }
    }
    private static Task ConcurrentTraffic()=>MeasureTraffic(4,192,TimeSpan.FromSeconds(10));

    internal static async Task MeasureTraffic(int peerCount,int requestsPerPeer,TimeSpan limit)
    {
        byte[] request=ProtocolTests.Sample("retry_pcap0854_C2S_op37.bin"),reply=ProtocolTests.Sample("retry_pcap0856_S2C_op37.bin");
        byte[] requests=Enumerable.Range(0,requestsPerPeer).SelectMany(_=>request).ToArray();
        byte[] expected=Enumerable.Range(0,requestsPerPeer).SelectMany(_=>reply).ToArray();
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,37);var sink=new MemorySink();
        var options=Options();
        options.MaximumConnections=Math.Max(options.MaximumConnections,peerCount);
        await using var server=new TcpServer(options,new RouteRegistry([new(key,new SyntheticReplyHandler())]),sink,NullLogger.Instance);
        await server.StartAsync();
        using var timeout=new CancellationTokenSource(limit);var clients=new List<Socket>();
        try
        {
            for(int index=0;index<peerCount;index++)clients.Add(await Client(server.GamePort,timeout.Token));
            async Task ReceiveReplies(Socket client)
            {
                byte[] actual=new byte[expected.Length];int count=0;
                while(count<actual.Length)
                {int read=await client.ReceiveAsync(actual.AsMemory(count),SocketFlags.None,timeout.Token);Check.True(read>0,"Live traffic must not receive premature EOF");count+=read;}
                Check.Bytes(expected,actual);
            }
            await Task.WhenAll(clients.SelectMany(client=>new[]{Write(client,requests,timeout.Token),ReceiveReplies(client)}));
            await Check.Eventually(()=>sink.Count("Sent")==peerCount*requestsPerPeer);
            Check.Equal(peerCount,server.ActiveConnections);Check.Equal(peerCount*requestsPerPeer,sink.Count("Received"));
            Check.Equal(0,sink.Count("PeerDisconnected"));Check.Equal(0,sink.Count("CanceledDuringDispatch"));Check.Equal(0,sink.Count("ConnectionFailure"));
            await server.StopAsync();Check.Equal(0,server.ActiveConnections);Check.Equal((long)peerCount,server.ClosedConnections);
        }
        finally {timeout.Cancel();foreach(var client in clients)client.Dispose();}
    }
    private static async Task Rejected()
    {
        string path=Path.Combine(Program.Work,"tcp-rejected-payloads-"+Guid.NewGuid().ToString("N")+".jsonl");await using var fileSink=new PersistedSink(path);
        var sink=fileSink.Memory;await using var server=Server(fileSink);await server.StartAsync();
        using(var client=await Client(server.GamePort))
        {
            byte[] bad=ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin");bad[^1]^=1;await Write(client,bad);await Check.Eventually(()=>sink.Count("RejectedProtocol")==1);
            var rejected=sink.Traces.Single(t=>t.Outcome=="RejectedProtocol");Check.Bytes(bad,rejected.Raw);
            Check.Equal("Invalid",rejected.Payload!.DecodeStatus);Check.Equal("CRC mismatch",rejected.Payload.DecodeError);Check.True(rejected.Payload.PlainBody==null);
        }
        using(var client=await Client(server.GamePort))
        {
            byte[] badFields=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,4,12,[0]);await Write(client,badFields);
            await Check.Eventually(()=>sink.Count("RejectedProtocol")==2);var rejected=sink.Traces.Single(t=>t.Outcome=="RejectedProtocol" && t.Raw.SequenceEqual(badFields));
            Check.Equal("Decoded",rejected.Payload!.DecodeStatus);Check.Bytes([0],rejected.Payload.PlainBody!);
            Check.Equal(rejected.Detail,rejected.Payload.ParseError);Check.True(!string.IsNullOrEmpty(rejected.Payload.ParseError));
        }
        using(var client=await Client(server.GamePort)){await Write(client,[1,4,0,15,0,0,0]);await Check.Eventually(()=>server.ActiveConnections==1);client.Shutdown(SocketShutdown.Send);}
        await Check.Eventually(()=>server.ActiveConnections==0);
        Check.True(sink.Traces.Any(t=>t.Outcome is "RejectedFraming" or "IncompleteFrameOnClose"),"Incomplete EOF must be diagnosed");
        Check.True(sink.Traces.Where(t=>t.Outcome is "RejectedFraming" or "IncompleteFrameOnClose").All(t=>t.Payload!.DecodeStatus=="Invalid"));
        await server.DisposeAsync();await fileSink.DisposeAsync();
        var persisted=File.ReadLines(path).Select(line=>JsonDocument.Parse(line)).ToArray();
        try
        {
            var rows=persisted.Select(document=>document.RootElement).Where(row=>row.GetProperty("Outcome").GetString()=="RejectedProtocol").ToArray();
            Check.Equal(2,rows.Length);Check.Equal("CRC mismatch",rows.Single(row=>row.GetProperty("DecodeStatus").GetString()=="Invalid").GetProperty("DecodeError").GetString());
            var parsed=rows.Single(row=>row.GetProperty("DecodeStatus").GetString()=="Decoded");
            Check.Equal("00",parsed.GetProperty("PlainBodyHex").GetString());Check.Equal(parsed.GetProperty("Detail").GetString(),parsed.GetProperty("ParseError").GetString());
            Check.True(rows.All(row=>!string.IsNullOrEmpty(row.GetProperty("RawHex").GetString())));
        }
        finally {foreach(var document in persisted)document.Dispose();}
    }
    private static async Task Disconnect()
    {
        var sink=new MemorySink();var executor=new GateExecutor(ignoreCancellation:true);GameSession? session=null;
        await using var server=Server(sink,factory:()=>session=new GameSession(1,executor));await server.StartAsync();var client=await Client(server.GamePort);
        await Write(client,ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin"));await executor.Entered.Task;
        client.Dispose();await Check.Eventually(()=>session!=null && !session.Snapshot.Active);
        executor.Release.TrySetResult();await Check.Eventually(()=>server.ActiveConnections==0);Check.Equal(0L,session!.Snapshot.ProcessedCommands);
        Check.Equal(1,executor.Calls);Check.True(sink.Count("CanceledDuringDispatch")==1);
    }
    private static async Task Stop()
    {
        var sink=new MemorySink();await using var server=Server(sink);await server.StartAsync();int channelPort=server.ChannelPort,gamePort=server.GamePort;
        using var c=await Client(channelPort);using var g=await Client(gamePort);await Check.Eventually(()=>server.ActiveConnections==2);
        await server.StopAsync();Check.Equal(0,server.ActiveConnections);Check.Equal(2L,server.ClosedConnections);
        using var a=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);a.Bind(new IPEndPoint(IPAddress.Loopback,channelPort));
        using var b=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);b.Bind(new IPEndPoint(IPAddress.Loopback,gamePort));Check.True(true);
    }
    private static async Task BindFailure()
    {
        using var occupied=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);occupied.Bind(new IPEndPoint(IPAddress.Loopback,0));occupied.Listen(1);
        var options=Options();options.GamePort=((IPEndPoint)occupied.LocalEndPoint!).Port;
        await using var server=new TcpServer(options,RouteRegistry.Foundation(),new MemorySink(),NullLogger.Instance);
        await Check.ThrowsAsync<SocketException>(()=>server.StartAsync());Check.Equal(0,server.ActiveConnections);
        using var check=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);check.Bind(new IPEndPoint(IPAddress.Loopback,server.ChannelPort));Check.True(true);
    }
    private sealed class SyntheticReplyHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {await context.SendAsync(ProtocolTests.Sample("retry_pcap0856_S2C_op37.bin"),token);return new("TestOnlySyntheticReply");}
    }
    private static async Task ConcurrentClose()
    {
        for(int run=0;run<4;run++)
        {
            var sink=new MemorySink();await using var server=Server(sink);await server.StartAsync();
            Socket[] clients=await Task.WhenAll(Enumerable.Range(0,8).Select(_=>Client(server.GamePort)));
            await Check.Eventually(()=>server.ActiveConnections==8);
            await Task.WhenAll(clients.Select(c=>Task.Run(c.Dispose)).Append(server.StopAsync()));
            Check.Equal(0,server.ActiveConnections);Check.Equal(8L,server.ClosedConnections);
            Check.Equal(0,sink.Count("ConnectionFailure"));
        }
    }
    private static async Task BatchClose()
    {
        var sink=new MemorySink();var executor=new GateExecutor(ignoreCancellation:true);GameSession? session=null;
        await using var server=Server(sink,factory:()=>session=new GameSession(1,executor));await server.StartAsync();using var client=await Client(server.GamePort);
        byte[] raw=ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin");await Write(client,raw);await executor.Entered.Task;
        await Write(client,Enumerable.Range(0,4).SelectMany(_=>raw).ToArray());
        try
        {
            await Check.Eventually(()=>sink.Count("Received")==5,"Entire recv batch must be diagnosed before queue waits");
            client.Shutdown(SocketShutdown.Send);
            await Check.Eventually(()=>sink.Count("PeerDisconnected")==1 && session!=null && !session.Snapshot.Active,
                "FIN must retire the owner while receive is blocked on the bounded queue");
            Check.True(!session!.Completion.IsCompleted,"The ignored cancellation remains owned until its executor exits");
        }
        finally {executor.Release.TrySetResult();}
        await Check.Eventually(()=>server.ActiveConnections==0);Check.Equal(0L,session!.Snapshot.ProcessedCommands);
        File.WriteAllLines(Path.Combine(Program.Work,"batch-close-traces.jsonl"),sink.Traces.Select(t=>System.Text.Json.JsonSerializer.Serialize(t)));
        Check.Equal(5,sink.Traces.Count(t=>t.Outcome.StartsWith("Canceled",StringComparison.Ordinal)));
        Check.Equal(1,sink.Count("PeerDisconnected"));Check.True(session.Completion.IsCompleted);
        Check.Equal(0,sink.Count("ConnectionFailure"));
    }
    private static JsonElement SampleMetadata(string name)
    {
        using var document=ProtocolTests.PublicJson();
        return document.RootElement.GetProperty("Samples").EnumerateArray().Single(row=>row.GetProperty("Name").GetString()==name).Clone();
    }
    private static async Task CompressedDiagnostics()
    {
        const string name="retry_pcap0224_S2C_op356.bin";
        byte[] raw=ProtocolTests.Sample(name),plain=Convert.FromHexString(SampleMetadata(name).GetProperty("ExpandedBodyHex").GetString()!);
        var decoded=await CaptureReply(raw,TransportKind.Game);
        Check.Equal("Decoded",decoded.Trace.Payload!.DecodeStatus);Check.Equal("zlib",decoded.Trace.Payload.PlainBodyEncoding);
        Check.Bytes(raw[16..],decoded.Trace.Payload.Body!);Check.Bytes(plain,decoded.Trace.Payload.PlainBody!);
        Check.True(decoded.Trace.Payload.Compressed==true);Check.Equal(Convert.ToHexString(plain),decoded.Row.GetProperty("PlainBodyHex").GetString());
        Check.True(plain.Length>4096);Check.Equal(plain.Length,decoded.Row.GetProperty("PlainBodyLength").GetInt32());
        byte[] bad=(byte[])raw.Clone();bad[^1]^=1;var invalid=await CaptureReply(bad,TransportKind.Game);
        Check.Equal("Invalid",invalid.Trace.Payload!.DecodeStatus);Check.True(!string.IsNullOrEmpty(invalid.Trace.Payload.DecodeError));
        Check.Equal(JsonValueKind.Null,invalid.Row.GetProperty("PlainBodyHex").ValueKind);Check.Equal(Convert.ToHexString(bad[16..]),invalid.Row.GetProperty("BodyHex").GetString());
    }
    private static async Task ChannelDiagnostics()
    {
        using var document=ProtocolTests.PublicJson();string key=document.RootElement.GetProperty("SyntheticChannelKey").GetString()!;
        foreach(string name in new[]{"public_channel_S2C_op10.bin","public_channel_S2C_op18.bin"})
        {
            byte[] raw=ProtocolTests.Sample(name),plain=Convert.FromHexString(SampleMetadata(name).GetProperty("ProtectedPlaintextHex").GetString()!);
            var decoded=await CaptureReply(raw,TransportKind.Channel,key);
            Check.Equal("Decoded",decoded.Trace.Payload!.DecodeStatus);Check.Equal("channel-zlib-aes",decoded.Trace.Payload.PlainBodyEncoding);
            Check.Bytes(raw[11..],decoded.Trace.Payload.Body!);Check.Bytes(plain,decoded.Trace.Payload.PlainBody!);
            Check.Equal(Convert.ToHexString(plain),decoded.Row.GetProperty("PlainBodyHex").GetString());
            Check.True(decoded.Row.GetProperty("Compressed").GetBoolean());Check.Equal(JsonValueKind.Null,decoded.Row.GetProperty("Sequence").ValueKind);
            Check.True(!decoded.Row.TryGetProperty("Key",out _));
        }
        byte[] reply=ProtocolTests.Sample("public_channel_S2C_op18.bin");var unavailable=await CaptureReply(reply,TransportKind.Channel);
        Check.Equal("Unavailable",unavailable.Trace.Payload!.DecodeStatus);Check.Equal(JsonValueKind.Null,unavailable.Row.GetProperty("PlainBodyHex").ValueKind);
        Check.Equal(Convert.ToHexString(reply[11..]),unavailable.Row.GetProperty("BodyHex").GetString());
        var unknown=await CaptureReply(PacketCodec.EncodeChannel(PacketDirection.ServerToClient,99,[1,2]),TransportKind.Channel);
        Check.Equal("Unavailable",unknown.Trace.Payload!.DecodeStatus);Check.Equal("Channel payload encoding is not confirmed",unknown.Row.GetProperty("DecodeError").GetString());
        Check.Equal(JsonValueKind.Null,unknown.Row.GetProperty("PlainBodyHex").ValueKind);Check.Equal("0102",unknown.Row.GetProperty("BodyHex").GetString());
        byte[] invalidReply=PacketCodec.EncodeChannel(PacketDirection.ServerToClient,18,Compression.Compress([1]));
        var invalid=await CaptureReply(invalidReply,TransportKind.Channel,key);
        Check.Equal("Invalid",invalid.Trace.Payload!.DecodeStatus);Check.Equal("Invalid AES block boundary",invalid.Row.GetProperty("DecodeError").GetString());
        Check.Equal(JsonValueKind.Null,invalid.Row.GetProperty("PlainBodyHex").ValueKind);
    }
    private static async Task<(FrameTrace Trace,JsonElement Row)> CaptureReply(byte[] reply,TransportKind kind,string? channelKey=null)
    {
        string path=Path.Combine(Program.Work,"tcp-payload-"+Guid.NewGuid().ToString("N")+".jsonl");await using var sink=new PersistedSink(path);
        var requestKey=new RouteKey(kind,PacketDirection.ClientToServer,kind==TransportKind.Game?(byte)1:(byte)0,kind==TransportKind.Game?(ushort)37:(ushort)9);
        await using var server=new TcpServer(Options(),new RouteRegistry([new(requestKey,new PayloadReplyHandler(reply,channelKey))]),sink,NullLogger.Instance,
            ()=>new GameSession(1,new ChannelEntryExecutor(new FoundationExecutor())));
        await server.StartAsync();using var client=await Client(kind==TransportKind.Game?server.GamePort:server.ChannelPort);
        await Write(client,kind==TransportKind.Game?ProtocolTests.Sample("retry_pcap0854_C2S_op37.bin"):PacketCodec.EncodeChannel(PacketDirection.ClientToServer,9,[]));
        byte[] actual=new byte[reply.Length];int count=0;using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while(count<actual.Length){int read=await client.ReceiveAsync(actual.AsMemory(count),SocketFlags.None,timeout.Token);Check.True(read>0);count+=read;}
        Check.Bytes(reply,actual);await Check.Eventually(()=>sink.Memory.Count("Sent")==1);await server.DisposeAsync();await sink.DisposeAsync();
        Check.Equal(0,sink.Memory.Count("ConnectionFailure"));var trace=sink.Memory.Traces.Single(t=>t.Outcome=="Sent");
        using var row=JsonDocument.Parse(File.ReadLines(path).Single(line=>line.Contains("\"Outcome\":\"Sent\"",StringComparison.Ordinal)));
        Check.Equal(Convert.ToHexString(reply),row.RootElement.GetProperty("RawHex").GetString());
        Check.Equal(trace.Payload!.DecodeStatus,row.RootElement.GetProperty("DecodeStatus").GetString());return (trace,row.RootElement.Clone());
    }
    private sealed class PayloadReplyHandler(byte[] reply,string? channelKey):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(channelKey!=null)await context.Session.SubmitAsync(new ChannelHandshakeCommand(11,channelKey),token);
            await context.SendAsync(reply,token);return new("TestOnlyPayloadReply");
        }
    }
    private sealed class PersistedSink(string path):IDiagnosticSink,IAsyncDisposable
    {
        private readonly JsonLinesDiagnosticSink _file=new(path,1);
        public MemorySink Memory {get;}=new();
        public async ValueTask RecordAsync(FrameTrace trace,CancellationToken token)
        {await Memory.RecordAsync(trace,token);await _file.RecordAsync(trace,token);}
        public ValueTask DisposeAsync()=>_file.DisposeAsync();
    }
}
internal sealed class MemorySink:IDiagnosticSink
{
    public ConcurrentQueue<FrameTrace> Traces {get;}=new();
    public ValueTask RecordAsync(FrameTrace trace,CancellationToken token){Traces.Enqueue(trace with {Raw=(byte[])trace.Raw.Clone()});return ValueTask.CompletedTask;}
    public int Count(string outcome)=>Traces.Count(t=>t.Outcome==outcome);
}
