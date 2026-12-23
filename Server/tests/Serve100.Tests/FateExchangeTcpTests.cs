using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// Synthetic account/catalog with real file SQLite, TcpServer and PacketCodec.
// Entry setup is deliberately outside the wire assertion: its native flow is
// covered by CommerceIntegrationTests. These cases own exchange dispatch,
// complete response order, and reconnect after a committed but undelivered ACK.
internal static class FateExchangeTcpTests
{
    private static readonly uint[] Products=[490023504,490023506,490023507,490023509,490023510,490023514,490023515];
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Fate exchange real TCP native707 account quotas buy21 ordered full inventories replay and scoped refusal",OrderedPurchase);
        yield return("Fate exchange real TCP peer FIN after COMMIT before ACK new owner restores permanent quota and exact assets",LostAck);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()=>[];

    private static async Task OrderedPurchase()
    {
        await using var seed=await FateExchangeStorageTests.MySqlFixture.Create();await seed.MoveShop(false);var clock=new FateExchangeGameTests.Clock();
        // Existing permanent and weekly receipts make account group selection
        // observable; TCP performs only one representative daily purchase.
        await seed.Save(seed.Plan(490023510,clock.Now));await seed.Save(seed.Plan(490023509,clock.Now));
        await using var fixture=await Fixture.Create(seed,clock);using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (socket,owner)=await fixture.Open(deadline.Token);using(socket)
        {
            string initial=await seed.ReadFactsAsync(includeOwner:false);Guid materialUid=await ItemUid(seed,45,490023498);
            await Send(socket,707,U32(400001285),20,deadline.Token);
            Check.Bytes(Counts(490023509,490023510),(await Expected(socket,1,707,20,deadline.Token)).Body);
            Check.Equal(initial,await seed.ReadFactsAsync(includeOwner:false));
            long revision=Account(owner).Selected!.Revision,sharedRevision=Account(owner).AssetRevision;
            byte[] request=Buy(490023506,400001285,400000197);Check.Equal(17,request.Length);
            await Send(socket,21,request,21,deadline.Token);
            var frames=await Purchase(socket,21,deadline.Token);
            Check.Bytes(Ack(5,490023506),frames[0].Body);
            Check.Bytes(Counts(490023506,490023509,490023510),frames[1].Body);
            Check.Bytes(Common(765),frames[2].Body);
            Check.Bytes(Bag((3,490023510,1),(4,490023509,1),(5,490023506,1)),frames[3].Body);
            await AssertSaved(seed,owner,3,765,490023506,5,materialUid,revision+1,sharedRevision+1);
            string committed=await seed.ReadFactsAsync(includeOwner:false);
            await Send(socket,21,request,21,deadline.Token);
            var replay=await Purchase(socket,21,deadline.Token);
            for(int index=0;index<frames.Length;index++)Check.Bytes(frames[index].Raw,replay[index].Raw);
            Check.Equal(committed,await seed.ReadFactsAsync(includeOwner:false));

            // Both routes must reject another merchant's context without closing
            // the connection or inserting success inventory notifications.
            await Send(socket,707,U32(400001286),22,deadline.Token);
            Check.Bytes([0,0,0],(await Expected(socket,1,707,22,deadline.Token)).Body);
            await Send(socket,21,Buy(490023507,400001285,400000199),23,deadline.Token);
            Check.Bytes([0,0,0],(await Expected(socket,1,21,23,deadline.Token)).Body);
            Check.Bytes(LocalServerNoticePackets.Announcement("购买未完成，请稍后重试。"),(await Expected(socket,0,488,23,deadline.Token)).Body);
            await Send(socket,707,U32(400001285),24,deadline.Token);
            Check.Bytes(Counts(490023506,490023509,490023510),(await Expected(socket,1,707,24,deadline.Token)).Body);
            Check.Equal(committed,await seed.ReadFactsAsync(includeOwner:false));Check.Equal(1,fixture.Server.ActiveConnections);
            Check.Equal(0,fixture.Sink.Count("ConnectionFailure"));
        }
    }

    private static async Task LostAck()
    {
        await using var seed=await FateExchangeStorageTests.MySqlFixture.Create();await seed.MoveShop(true);var clock=new FateExchangeGameTests.Clock();
        var gate=new FirstAckGate();await using var fixture=await Fixture.Create(seed,clock,gate);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (socket,oldOwner)=await fixture.Open(deadline.Token);Guid materialUid=await ItemUid(seed,45,490023498);
        long revision=Account(oldOwner).Selected!.Revision,sharedRevision=Account(oldOwner).AssetRevision;
        byte[] request=Buy(490023504,400001286,400000199);string committed;
        try
        {
            await Send(socket,21,request,30,deadline.Token);
            var blocked=await gate.Entered.Task.WaitAsync(deadline.Token);
            Check.Equal(oldOwner.Id,blocked.Owner.Id);Check.Bytes(Ack(3,490023504),blocked.Ack.Body);
            await AssertSaved(seed,oldOwner,1,700,490023504,3,materialUid,revision+1,sharedRevision+1);
            committed=await seed.ReadFactsAsync(includeOwner:false);
            // The hook has reached the actual committed Host reply, before
            // calling TcpServer's send delegate. Real peer FIN cancels its wait.
            socket.Shutdown(SocketShutdown.Both);socket.Dispose();
            await oldOwner.Completion.WaitAsync(deadline.Token);
            await Check.Eventually(()=>fixture.Server.ActiveConnections==0,"Lost-ACK owner did not leave TCP");
            Check.Equal(0,fixture.Sink.Count("Sent"));Check.True(!oldOwner.Snapshot.Active);
            Check.Equal(committed,await seed.ReadFactsAsync(includeOwner:false));
        }
        finally {socket.Dispose();gate.Release.TrySetResult();}

        var (reconnected,newOwner)=await fixture.Open(deadline.Token);using(reconnected)
        {
            Check.True(newOwner.Id!=oldOwner.Id);Check.True(newOwner.Snapshot.Get<LocalCommerceReplay>() is null);
            Check.Equal(committed,await seed.ReadFactsAsync(includeOwner:false));
            await AssertSaved(seed,newOwner,1,700,490023504,3,materialUid,revision+1,sharedRevision+1);
            await Send(reconnected,707,U32(400001286),31,deadline.Token);
            Check.Bytes(Counts(490023504),(await Expected(reconnected,1,707,31,deadline.Token)).Body);
            // Same sequence/request cannot recreate the lost reply's purchase;
            // the new owner has only the permanently committed account fact.
            await Send(reconnected,21,request,30,deadline.Token);
            Check.Bytes([0,0,0],(await Expected(reconnected,1,21,30,deadline.Token)).Body);
            Check.Bytes(LocalServerNoticePackets.Announcement("购买未完成，请稍后重试。"),(await Expected(reconnected,0,488,30,deadline.Token)).Body);
            await Send(reconnected,707,U32(400001286),32,deadline.Token);
            Check.Bytes(Counts(490023504),(await Expected(reconnected,1,707,32,deadline.Token)).Body);
            Check.Equal(committed,await seed.ReadFactsAsync(includeOwner:false));Check.Equal(1,fixture.Server.ActiveConnections);
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await seed.Store.ReadAssetsAsync(Account(oldOwner),deadline.Token));
        }
    }

    // Expected bodies use independent offsets from the native707 four-I32-group
    // and ACK21 native153 contracts, never the production packet builders.
    private static byte[] U32(uint value){var bytes=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(bytes,value);return bytes;}
    private static byte[] Buy(uint product,uint npc,uint shop)
    {
        var bytes=new byte[17];U32(product).CopyTo(bytes,0);U32(1).CopyTo(bytes,4);U32(shop).CopyTo(bytes,8);U32(npc).CopyTo(bytes,12);return bytes;
    }
    private static byte[] Counts(params uint[] consumed)
    {
        var bytes=new byte[73];bytes[0]=1;BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(9),7);
        for(int index=0;index<Products.Length;index++)
        {BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(13+index*8),(int)Products[index]);BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(17+index*8),consumed.Contains(Products[index])?1:0);}
        return bytes;
    }
    private static byte[] Row(ushort slot,uint product,uint count)
    {
        var bytes=new byte[153];BinaryPrimitives.WriteUInt16LittleEndian(bytes,slot);U32(product).CopyTo(bytes,2);U32(count).CopyTo(bytes,6);return bytes;
    }
    private static byte[] Ack(ushort slot,uint product)
    {var bytes=new byte[171];bytes[0]=1;Row(slot,product,1).CopyTo(bytes,17);return bytes;}
    private static byte[] Common(uint count)
    {var bytes=new byte[156];bytes[0]=45;bytes[1]=1;Row(0,490023498,count).CopyTo(bytes,3);return bytes;}
    private static byte[] Bag(params (ushort Slot,uint Product,uint Count)[] items)
    {
        var bytes=new byte[5+(items.Length+2)*153];BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(3),(ushort)(items.Length+2));
        Row(1,1,10).CopyTo(bytes,158);
        for(int index=0;index<items.Length;index++)Row(items[index].Slot,items[index].Product,items[index].Count).CopyTo(bytes,311+index*153);
        return bytes;
    }
    private static async Task Send(Socket socket,ushort opcode,byte[] body,ushort sequence,CancellationToken token)
    {
        byte[] frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body);int at=0;
        while(at<frame.Length){int sent=await socket.SendAsync(frame.AsMemory(at),SocketFlags.None,token);if(sent==0)throw new EndOfStreamException();at+=sent;}
    }
    private static async Task<WirePacket> Expected(Socket socket,byte cls,ushort opcode,ushort sequence,CancellationToken token)
    {
        async Task Exact(Memory<byte> bytes)
        {int at=0;while(at<bytes.Length){int read=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,token);if(read==0)throw new EndOfStreamException();at+=read;}}
        byte[] header=new byte[16];await Exact(header);int length=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(3));
        Check.True(length is >=16 and <=4096,"Exchange response frame exceeds this fixture's bound");
        byte[] raw=new byte[length];header.CopyTo(raw,0);await Exact(raw.AsMemory(16));
        var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal(cls,packet.Class);Check.Equal(opcode,packet.Opcode);Check.Equal(sequence,packet.Sequence);Check.True(!packet.Compressed);return packet;
    }
    private static async Task<WirePacket[]> Purchase(Socket socket,ushort sequence,CancellationToken token)
        =>[await Expected(socket,1,21,sequence,token),await Expected(socket,1,707,sequence,token),
           await Expected(socket,0,13,sequence,token),await Expected(socket,0,13,sequence,token)];
    private static LocalAccountSnapshot Account(GameSession owner)=>owner.Snapshot.Get<LocalAccountSnapshot>()!;
    private static async Task<object> Value(FateExchangeStorageTests.MySqlFixture seed,string sql)
    {
        await using var db=await seed.Open();using var command=db.CreateCommand();command.CommandText=sql;
        return await command.ExecuteScalarAsync()??throw new InvalidDataException("Expected durable exchange fact is absent");
    }
    private static async Task<Guid> ItemUid(FateExchangeStorageTests.MySqlFixture seed,byte location,uint product)
        =>Guid.ParseExact((string)await Value(seed,FormattableString.Invariant($"SELECT CONVERT(instance_id USING ascii) FROM local_item_assets WHERE location={location} AND JSON_EXTRACT(CONVERT(template_json USING utf8mb4),'$.TemplateId')={product}")),"N");
    private static async Task AssertSaved(FateExchangeStorageTests.MySqlFixture seed,GameSession owner,long purchases,uint material,uint product,ushort slot,Guid materialUid,long revision,long sharedRevision)
    {
        Check.Equal(purchases,Convert.ToInt64(await Value(seed,"SELECT COUNT(*) FROM local_fate_exchange_purchases")));
        Check.Equal((long)material,Convert.ToInt64(await Value(seed,"SELECT count FROM local_item_assets WHERE location=45")));
        Check.Equal(1L,Convert.ToInt64(await Value(seed,$"SELECT count FROM local_item_assets WHERE location=0 AND JSON_EXTRACT(CONVERT(template_json USING utf8mb4),'$.TemplateId')={product}")));
        Check.Equal((long)slot,Convert.ToInt64(await Value(seed,$"SELECT slot FROM local_item_assets WHERE location=0 AND JSON_EXTRACT(CONVERT(template_json USING utf8mb4),'$.TemplateId')={product}")));
        Check.Equal(materialUid,await ItemUid(seed,45,490023498));Guid rewardUid=await ItemUid(seed,0,product);Check.True(rewardUid!=Guid.Empty);
        Check.Equal(rewardUid,Guid.Parse(Convert.ToString(await Value(seed,$"SELECT JSON_UNQUOTE(JSON_EXTRACT(CONVERT(receipt_grants_json USING utf8mb4),'$[0].InstanceId')) FROM local_fate_exchange_purchases WHERE product_id={product}"))!));
        Check.Equal(revision,Convert.ToInt64(await Value(seed,$"SELECT revision FROM local_entry_characters WHERE id={Account(owner).Selected!.Id}")));
        Check.Equal(sharedRevision,Convert.ToInt64(await Value(seed,"SELECT asset_revision FROM local_entry_accounts")));
        var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal(revision,assets.Revision);Check.Equal(sharedRevision,assets.AccountRevision);
        Check.Equal(material,assets.Items.Single(i=>i.Location==45).Count);Check.Equal(materialUid,assets.Items.Single(i=>i.Location==45).InstanceId);
        Check.Equal(rewardUid,assets.Items.Single(i=>i.Location==0 && i.Template.TemplateId==product).InstanceId);
        Check.Equal(purchases,Account(owner).Exchange.Total);Check.Equal(0L,assets.Gold);Check.Equal(0L,assets.Cera);
    }

    private sealed class BootLifecycle(Channel<GameSession> ready) : IConnectionLifecycle
    {
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {await context.Session.SubmitAsync(new FateExchangeGameTests.Boot(),token);await ready.Writer.WriteAsync(context.Session,token);}
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }
    private sealed class FirstAckGate : IFrameHandler
    {
        public IFrameHandler Inner {get;set;}=null!;
        public TaskCompletionSource<(GameSession Owner,WirePacket Ack)> Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _entered;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            return Inner.HandleAsync(packet,context with {SendAsync=async(raw,cancellation)=>
            {
                var outgoing=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
                if(outgoing.Class==1 && outgoing.Opcode==21 && outgoing.Body[0]==1 && Interlocked.CompareExchange(ref _entered,1,0)==0)
                {Entered.TrySetResult((context.Session,outgoing));await Release.Task.WaitAsync(cancellation);}
                await context.SendAsync(raw,cancellation);
            }},token);
        }
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required TcpServer Server;public required FateExchangeStorageTests.MySqlFixture Database;public required MemorySink Sink;
        private readonly Channel<GameSession> _ready=Channel.CreateBounded<GameSession>(2);
        private readonly ConcurrentQueue<GameSession> _sessions=new();private readonly ConcurrentBag<Socket> _sockets=[];
        public static async Task<Fixture> Create(FateExchangeStorageTests.MySqlFixture seed,FateExchangeGameTests.Clock clock,FirstAckGate? gate=null)
        {
            var fixture=new Fixture{Server=null!,Database=seed,Sink=new()};var routes=LocalCommerceModule.Routes().Concat(LocalFateExchangeModule.Routes()).ToArray();
            if(gate is not null)
            {int index=Array.FindIndex(routes,row=>row.Key.Opcode==21);gate.Inner=routes[index].Value;routes[index]=new(routes[index].Key,gate);}
            fixture.Server=new(new(){ChannelPort=0,GamePort=0,MaximumConnections=2,ReceiveQueueCapacity=4,SendQueueCapacity=4},
                new RouteRegistry(routes),fixture.Sink,NullLogger.Instance,()=>
                {var owner=FateExchangeGameTests.Session(seed.Store,clock);fixture._sessions.Enqueue(owner);return owner;},new BootLifecycle(fixture._ready));
            try{await fixture.Server.StartAsync();return fixture;}catch{await fixture.DisposeAsync();throw;}
        }
        public async Task<(Socket Socket,GameSession Owner)> Open(CancellationToken token)
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};_sockets.Add(socket);
            try{await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort,token);return(socket,await _ready.Reader.ReadAsync(token));}
            catch{socket.Dispose();throw;}
        }
        public async ValueTask DisposeAsync()
        {
            foreach(var socket in _sockets)socket.Dispose();int game=Server.GamePort,channel=Server.ChannelPort;
            try{await Server.DisposeAsync();}
            finally{await File.WriteAllLinesAsync(Database.DiagnosticPath+".tcp.jsonl",Sink.Traces.Select(row=>JsonSerializer.Serialize(row)));}
            Check.Equal(0,Server.ActiveConnections);Check.True(_sessions.All(owner=>owner.Completion.IsCompleted && !owner.Snapshot.Active));
            foreach(int port in new[]{game,channel}.Where(port=>port!=0))
            {using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);socket.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            await Database.AssertWriterAvailableAsync();
        }
    }
}
