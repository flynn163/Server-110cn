using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class FateRulesTests
{
    private sealed class OtherRoute : IFrameHandler
    {
        public int Count { get; private set; }
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            Count++;
            return ValueTask.FromResult(new RouteResult("OtherRoute"));
        }
    }

    private static async Task Client110HostReplay()
    {
        var definition=Restored110Definition();
        await using var db=await Fixture.Create(definition);
        var catalog=new Catalog(definition);
        var builder=new RouteTableBuilder();
        var ordinary=new OtherRoute();
        foreach(ushort op in new ushort[]{15,16,18,37,39,40,41,42,43,45,46,69,70,71,72,117,132,449,681,1426})
            builder.AddUnique(RouteTableBuilder.GameKey(op),ordinary,"existing");
        LocalFateModule.Apply110(builder,catalog);
        var handlers=builder.Build().ToDictionary(t=>t.Key.Opcode,t=>t.Value);
        Check.True(!handlers.ContainsKey(1918) && !handlers.ContainsKey(1919));
        var replies=new List<WirePacket>();
        var context=new RouteContext(db.Session,(frame,_)=>{
            replies.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){Client110Bridge=true,Client110Fate=catalog};
        ushort seq=0;
        async Task Send(ushort opcode,byte[] body)
        {
            replies.Clear();
            await handlers[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,++seq,false,body,[]),context,default);
        }
        WirePacket Ack(ushort op)=>replies.Single(r=>r.Class==1 && r.Opcode==op);
        WirePacket Notice(ushort op)=>replies.Single(r=>r.Class==0 && r.Opcode==op);

        async Task<byte[]> List44(LocalAssetsSnapshot snapshot)
        {
            replies.Clear();
            await Client110AssetsSkillsModule.ProjectBagAsync(context,++seq,snapshot,default);
            return replies.Single(frame=>frame.Opcode==13 && frame.Body[0]==44).Body;
        }
        var empty=db.Assets with {Items=[]};
        Check.Bytes([44,0,0],await List44(empty));
        var collectible=definition.Collection[0];
        var onlyFate=empty with {Items=[new(Guid.NewGuid(),collectible.Template,1,44,collectible.Slot,
            new(0,0),[..new byte[119]],[])]};
        var row44=await List44(onlyFate);
        Check.Equal(3+Client110CommercePackets.ItemRow110Bytes,row44.Length);
        Check.Equal(collectible.Template.TemplateId,BinaryPrimitives.ReadUInt32LittleEndian(row44.AsSpan(5)));
        Check.Bytes([44,0,0],await List44(empty));

        await Send(681,new PacketWriter().I32(851).I32(1).I32(0).I32(0).Bytes());
        await Send(15,new byte[4]);
        Check.Equal(2,ordinary.Count);
        await Send(1943,[]);
        Check.Equal(15,Ack(1943).Body.Length);
        Check.Equal(182,Notice(2055).Body.Length);
        Check.True(Notice(13).Body[0]==44 && Notice(5).Body.Length>0);
        var presets=Ack(1943).Body;
        await Send(1943,[]);
        Check.Bytes(presets,Ack(1943).Body);
        await Send(15,BitConverter.GetBytes(definition.DungeonId));
        Check.Equal((byte)1,Ack(15).Body[0]);
        var body=new byte[25];
        BinaryPrimitives.WriteUInt32LittleEndian(body,definition.DungeonId);
        body[9]=body[10]=255;
        await Send(16,body);
        Check.Equal((byte)1,Ack(16).Body[0]);
        Check.Equal((byte)11,Notice(28).Body[18]);
        Check.True(replies.Take(5).Select(frame=>(int)frame.Opcode).SequenceEqual(new[]{27,16,5,2,2}));
        Check.Equal((byte)1,Notice(29).Body[2]);
        Check.True(replies.All(frame=>frame.Opcode!=1774));
        var runId=db.Run.RunId;
        await Send(16,body);
        Check.Equal(runId,db.Run.RunId);
        Check.Equal(1,replies.Count);
        await Send(37,new byte[8]);
        Check.True(replies.Select(r=>(int)r.Opcode).SequenceEqual(new[]{37,37,30,120,36,3}));
        var node=new byte[19];
        await Send(1944,node);
        Check.Bytes([1],Ack(1944).Body);
        var state=Notice(2055).Body;
        await Send(1896,new PacketWriter().U32(0).U32(1).U32(23).Bytes());
        Check.Equal(0,replies.Count);
        await Send(1944,node);
        Check.Bytes(state,Notice(2055).Body);
        await Send(1426,[]);
        Check.True(replies.Count==0 && db.Run.RunId==runId);
        await Send(1894,[1,0,0,0,0,0,0,0]);
        Check.Equal(57,Ack(1894).Body.Length);
        Check.True(db.Character.Gameplay.Fate.Run is {Settled:false});
        await Send(72,[1,2,0]);
        Check.Equal((byte)1,Ack(72).Body[0]);
        Check.True(Notice(23).Body.Length>0 && Notice(24).Body.Length>0);
        Check.Equal(LocalDungeonPhase.Idle,db.Run.Phase);
        Check.Equal(2,ordinary.Count);
    }
}
