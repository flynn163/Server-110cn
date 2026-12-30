using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// Synthetic vectors from the E33229FD event registration and field consumers.
internal static class Client110FateProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN Fate C1944 C1894..1896 and scoped C681 retain significant zero fields", Requests);
        yield return ("110CN Fate N2055 N28 and N40 carry native widths and preserve the legacy layouts", Notices);
        yield return ("110CN Fate does not capture other event, ordinary dungeon or discard commands", Routes);
    }

    private static Task Requests()
    {
        foreach(var (op,hex) in new (ushort,string)[]
        {
            (1944,"A0A1A2A3A4A5A6A7A8A9AAABAC040300000000"),
            (1894,"1234567800000000"),(1895,"6500000000000000"),(1896,"000000000200000000000000"),
            (681,"4B10000003000000"),(681,"4B10000006000000"),(681,"4B10000007000000"),
            (681,"4B1000000900000000000000"),(681,"4B1000000100000002000000"),
            (681,"4B10000008000000010000005B0000006400000000000000")
        })
        {
            var body=Convert.FromHexString(hex);
            int block=Client110PacketCrypto.BlockSize(op);
            var padded=new byte[(body.Length+block-1)/block*block];
            body.CopyTo(padded,0);
            Check.Bytes(body,Client110PacketCodec.TrimKnownC2SPadding(1,op,padded));
            if(padded.Length==body.Length)continue;
            padded[^1]=1;
            Check.Bytes(padded,Client110PacketCodec.TrimKnownC2SPadding(1,op,padded));
        }
        var other=Convert.FromHexString("53030000090000000000000000000000");
        Check.Bytes(other,Client110PacketCodec.TrimKnownC2SPadding(1,681,other));
        Check.True(!LocalFatePackets.IsEvent110(other));
        Check.True(LocalFatePackets.IsRetreat110([1,2,0]) && !LocalFatePackets.IsResultExit110([1,2,0]));
        Check.True(LocalFatePackets.IsResultExit110([2,2,0]) && LocalFatePackets.IsResultExit110([1,2,1]));
        Check.True(!LocalFatePackets.IsResultExit110([1,3,1]) && !LocalFatePackets.IsRetreat110([1,1,0]));
        return Task.CompletedTask;
    }

    private static Task Notices()
    {
        var state=new LocalFateWireState(33,[2,0,0,0,0,0,0],[0,0,0,0,0,0,1],20,[101,0,103],true,2,4);
        var body=LocalFatePackets.State182(state);
        Check.Equal(182,body.Length);
        foreach(var (offset,value) in new[]{(1,33),(17,1),(21,2),(73,20),(125,7),(129,1),
                    (134,101),(142,103),(152,2),(170,4),(178,0)})
            Check.Equal(value,BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(offset)));
        Check.Equal((byte)1,body[151]);
        Check.Bytes([1,1,0,0,0,0],body[156..162]);
        Check.Equal(178,LocalFatePackets.State178(state).Length);

        var info=LocalFatePackets.Info110(new(400001963,0,1,2,0,0,400005147,7,[]));
        Check.Equal(41,info.Length);
        Check.Equal(400001963U,BinaryPrimitives.ReadUInt32LittleEndian(info));
        Check.Bytes([11,255,255,255,255],info[18..23]);
        Check.Equal((byte)0,info[30]);

        var core=new byte[153];
        core[2]=0x56;core[6]=1;core[152]=0xAA;
        var ground=LocalFatePackets.Ground40(21,22,23,24,core,client110:true);
        Check.Equal(201,ground.Length);
        Check.Bytes([21,0,22,0,23,0,24,0,0,0],ground[..10]);
        Check.Bytes(core,ground[10..163]);
        Check.Bytes(new byte[35],ground[163..198]);
        Check.Bytes([0,21,0],ground[198..]);
        Check.Equal(166,LocalFatePackets.Ground40(21,22,23,24,core).Length);
        return Task.CompletedTask;
    }

    private sealed class Catalog:ILocalFateCatalog
    {
        public LocalFateDefinition? Definition {get;}=FateRulesTests.Definition();
    }

    private sealed class Ordinary:IFrameHandler,ICommandExecutor
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("Ordinary"));
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>throw new InvalidOperationException("Ordinary input reached the activity owner");
    }

    private static async Task Routes()
    {
        var ordinary=new Ordinary();
        ushort[] shared=[15,16,18,37,39,40,41,42,43,45,46,69,70,71,72,117,132,449,681,1426,2055];
        var table=new RouteTableBuilder();
        foreach(ushort op in shared)table.AddUnique(RouteTableBuilder.GameKey(op),ordinary,"Ordinary");
        LocalFateModule.Apply110(table,new Catalog());
        var routes=table.Build().ToDictionary(p=>p.Key.Opcode,p=>p.Value);
        Check.True(routes.Keys.ToHashSet().SetEquals([..shared,1894,1895,1896,1943,1944]));
        await using var session=new GameSession(8,ordinary);
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){Client110Bridge=true};
        foreach(ushort op in shared)
        {
            byte[] body=op switch
            {
                18=>Convert.FromHexString("040000001000200000"),
                681=>Convert.FromHexString("53030000090000000000000000000000"),
                _=>[]
            };
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,op,2,false,body,[]);
            Check.Equal("Ordinary",(await routes[op].HandleAsync(packet,context,default)).Outcome);
        }
        Check.Equal(0,frames.Count);
        // A nonzero extra field must not turn a malformed faction into a successful mutation.
        var bad=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,681,3,false,
            Convert.FromHexString("4B100000090000000000000001000000"),[]);
        await routes[681].HandleAsync(bad,context,default);
        var failure=frames.Single();
        Check.Equal((ushort)681,failure.Opcode);
        Check.Equal(47,failure.Body.Length);
        Check.Bytes([0,0,0,0x4B,0x10,0,0],failure.Body[..7]);
    }
}
