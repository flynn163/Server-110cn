using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class UniqueAvatarActionTests
{
    private sealed class Catalog:ILocalUniqueAvatarActionCatalog
    {
        public bool Client110 {get;set;}
        public void Prepare(IEnumerable<uint> ids) { }
        public Dictionary<uint,LocalUniqueAvatarActionPart> Parts=Enumerable.Range(0,8).ToDictionary(i=>(uint)(100+i),
            i=>new LocalUniqueAvatarActionPart((uint)(100+i),new('A',64),5,1005,(byte)i));
        public LocalUniqueAvatarActionPart? Part(uint id)=>Parts.GetValueOrDefault(id);
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint f,LocalTownPoint t,byte l)=>false;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Unique avatar action native20B opaque prefix and full140 profile retain all existing bytes",Wire);
        yield return("Unique avatar action eight exact worn parts owner expiry mixed sets and cancellation",Rules);
        yield return("Unique avatar action real TCP absolute state replay no writes send failure and cold owner",Tcp);
        yield return("110CN unique avatar action 196B profile distinguishes no suit from kind zero and archer",Client110Wire);
        yield return("110CN unique avatar action actual beast angel third season and archer resources",Client110Resources);
        yield return("110CN unique avatar action passive self and peer, ride, reset, unequip, denial and re-equip",Client110Town);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF beast and angel avatar action parts retain native type set hash and clone rejection",Actual);}
    private static byte[] Request(byte action)
    {var body=Enumerable.Repeat((byte)0xAB,20).ToArray();BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(16),action);return body;}
    private static Task Wire()
    {
        foreach(byte action in new byte[]{1,2,3,4})Check.Equal(action,LocalUniqueAvatarActionPackets.Read(Request(action)));
        Check.Throws<ProtocolException>(()=>LocalUniqueAvatarActionPackets.Read(Request(0)));
        Check.Throws<ProtocolException>(()=>LocalUniqueAvatarActionPackets.Read(Request(5)));
        Check.Throws<ProtocolException>(()=>LocalUniqueAvatarActionPackets.Read(new byte[19]));
        Check.Bytes([0,19,0],LocalUniqueAvatarActionPackets.Rejected());
        var c=new LocalCharacterView(7,"Actor",0,1,0,0,new byte[92],false);var legacy=LocalEntryPackets.Mode0(c);
        Check.Equal((byte)7,legacy[^20]);
        foreach(byte kind in new byte[]{5,19})foreach(byte action in new byte[]{1,2,3})
        {
            var next=LocalEntryPackets.Mode0(c with {UniqueAvatarAction=new(action,kind)},true);
            Check.Equal((byte)7,next[^20]);
            Check.Equal(legacy.Length+69,next.Length);Check.Bytes(legacy[..76],next[..76]);
            Check.Equal(action,next[5+131]);Check.Equal(kind,next[5+132]);Check.Bytes(legacy[76..],next[145..]);
        }
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode0(c with {UniqueAvatarAction=new(2,5)}));
        var normal=LocalEntryPackets.Mode0(c,true);Check.Equal((byte)1,normal[136]);Check.Equal((byte)0,normal[137]);
        return Task.CompletedTask;
    }
    private static async Task<(QuestCinematicTests.Fixture,Catalog)> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("unique-avatar-action");var catalog=new Catalog();
        var grants=Enumerable.Range(0,8).Select(i=>LocalGiftSpecialRewards.Avatar(new(
            SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,(ushort)i,(uint)(100+i)),
            new Dictionary<byte,ushort>{{0,ushort.MaxValue}}.ToImmutableDictionary()){Model=3},0,DateTimeOffset.UtcNow,1234567)).ToImmutableArray();
        await f.Save(f.Account.Selected! with {Gameplay=LocalSpecialAssetsRules.PlanGrant(f.Account.Selected.Gameplay,grants)});
        var c=f.Account.Selected!;
        await f.Save(c with {Gameplay=c.Gameplay with {SpecialAssets=c.Gameplay.SpecialAssets with
            {Items=c.Gameplay.SpecialAssets.Items.Select(x=>x with {Location=3,Slot=x.Template.WornSlot}).ToImmutableArray()}}});
        return(f,catalog);
    }
    private static async Task Rules()
    {
        var(f,c)=await Create();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var state=LocalUniqueAvatarActionRules.Plan(f.Account,2,c,now);Check.True(state.Current(f.Account,now));
        Check.True(!state.Current(f.Account with {Epoch=f.Account.Epoch+1},now));
        var selected=f.Account.Selected!;var first=selected.Gameplay.SpecialAssets.Items[0];
        LocalAccountSnapshot Alter(LocalSpecialAsset row)=>f.Account with {Selected=selected with {Gameplay=selected.Gameplay with
            {SpecialAssets=selected.Gameplay.SpecialAssets with {Items=selected.Gameplay.SpecialAssets.Items.SetItem(0,row)}}}};
        foreach(var row in new[]{first with {Location=1},first with {InstanceId=Guid.Empty},first with {Attributes=first.Attributes with {ExpiresAt=now}},
            first with {Template=first.Template with {ResourceHash=new('B',64)}}})
        {
            Check.Throws<InvalidDataException>(()=>LocalUniqueAvatarActionRules.Plan(Alter(row),2,c,now));Check.True(!state.Current(Alter(row),now));
        }
        c.Parts[100]=c.Parts[100] with {Kind=19,Set=1014};
        Check.Throws<InvalidDataException>(()=>LocalUniqueAvatarActionRules.Plan(f.Account,3,c,now));
        Check.Equal((byte)1,LocalUniqueAvatarActionRules.Plan(Alter(first with {Location=1}),4,c,now).Action);
        Check.Equal((byte)1,LocalUniqueAvatarActionRules.Plan(f.Account,1,c,now).Action);
    }
    private sealed record Boot(QuestCinematicTests.Fixture Fixture,long Selection=0):IModuleOutcome
    {public string Status=>"UniqueActionBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=Selection}];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)=>c is ObserveFrameCommand {Name:"UniqueActionBoot"}
        ?ValueTask.FromResult(new CommandEffect("UniqueActionBoot",new Boot(f,(context.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??-1)+1))):inner.ExecuteAsync(c,context,token);}
    private static async Task Tcp()
    {
        var(f,c)=await Create();await using var owner=new GameSession(8,new Bootstrap(f,new LocalUniqueAvatarActionExecutor(f.Store,c,new Towns(),new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("UniqueActionBoot"));string facts=f.Facts();
        // A write would fail: all accepted cosmetic actions must stay read-only.
        f.Sql("CREATE TRIGGER no_action_write BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'cosmetic write'); END;");
        var registry=new RouteRegistry(LocalUniqueAvatarActionModule.Routes(_=>{}));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},registry,new MemorySink(),NullLogger.Instance,()=>owner,
            nativeChannelInformation:true,nativeTownProfile140:true);
        await server.StartAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        ushort sequence=90;
        foreach(byte action in new byte[]{2,2,3,1,3,4})
        {
            await LocalEntryTests.Send(socket,1786,Request(action),sequence);
            var body=(await LocalEntryTests.ReadExpected(socket,0,2,sequence++)).Body;
            Check.Equal(action is 1 or 4?(byte)1:action,body[136]);Check.Equal(action is 1 or 4?(byte)0:(byte)5,body[137]);
            Check.Equal((byte)19,body[4]);Check.Equal(facts,f.Facts());
        }
        var handler=LocalUniqueAvatarActionModule.Routes(_=>{}).Single().Value;
        var context=new RouteContext(owner,(_,_)=>throw new IOException("synthetic send failure"),(_,_)=>ValueTask.CompletedTask){NativeTownProfile140=true};
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1786,99,Request(2)),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
        Check.Equal((byte)2,owner.Snapshot.Get<LocalUniqueAvatarActionState>()!.Action);Check.Equal(facts,f.Facts());
        WirePacket? rejected=null;
        await handler.HandleAsync(packet,context with {NativeTownProfile140=false,SendAsync=(raw,_)=>
            {rejected=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);return ValueTask.CompletedTask;}},default);
        Check.Equal((ushort)1786,rejected!.Opcode);Check.Bytes([0,19,0],rejected.Body);
        Check.Equal((byte)2,owner.Snapshot.Get<LocalUniqueAvatarActionState>()!.Action);Check.Equal(facts,f.Facts());
        var old=owner.Snapshot.Get<LocalUniqueAvatarActionState>()!;await server.StopAsync();
        f.Sql("DROP TRIGGER no_action_write;");
        await f.Reconnect(Guid.NewGuid());Check.True(!old.Current(f.Account,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));Check.Equal(facts,f.Facts());
    }
    private static Task Client110Wire()
    {
        Check.Equal((byte)1,LocalUniqueAvatarActionPackets.Read(Request(0),client110:true));
        var c=new LocalCharacterView(7,"Actor",0,1,0,0,new byte[92],false){Fame=123456,WeaponSkinId=333};
        var normal=Client110EntryPackets.Mode0(c);
        Check.Bytes([0,255],normal.AsSpan(5+0x7a,2).ToArray());
        foreach(byte kind in new byte[]{0,14,28,42})foreach(byte action in new byte[]{1,2,3})
        {
            var expected=normal.ToArray();
            expected[5+0x7a]=action;expected[5+0x7b]=kind;
            Check.Bytes(expected,Client110EntryPackets.Mode0(c with {UniqueAvatarAction=new(action,kind)}));
        }
        Check.Throws<ProtocolException>(()=>Client110EntryPackets.Mode0(c with {UniqueAvatarAction=new(2,43)}));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode0(c with {UniqueAvatarAction=new(2,42)},true));
        return Task.CompletedTask;
    }
    private static Task Client110Resources()
    {
        var pvf=Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        var profile=Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if(!File.Exists(pvf)||!File.Exists(profile))return Task.CompletedTask;
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalUniqueAvatarActionCatalog(provider);
        var templates=new LocalPvfSpecialTemplates(provider);
        foreach(var (kind,set,ids) in new (byte,int,uint[])[]
        {
            (0,1000,[401550200,401560131,401570102,401500166,401510139,401540136,401520115,401530109]),
            (14,1014,[401550235,401560163,401570127,401500203,401510172,401540172,401520151,401530138]),
            (28,1031,[401550323,401560236,401570197,401500295,401510252,401540253,401520227,401530211]),
            (42,1045,[417550025,417560023,417570023,417500023,417510023,417540023,417520023,417530022])
        })
        {
            catalog.Prepare(ids);templates.Prepare(ids);
            for(byte i=0;i<8;++i)
            {
                var part=catalog.Part(ids[i])!;
                Check.Equal(kind,part.Kind);Check.Equal(set,part.Set);Check.Equal(i,part.Slot);
                Check.Equal(templates.Get(ids[i])!.ResourceHash,part.Hash);
            }
        }
        return Task.CompletedTask;
    }
    private sealed record PeerBoot(LocalAccountSnapshot Account):IModuleOutcome
    {
        public string Status=>"PeerBoot";
        public ImmutableArray<IModuleState> StateChanges=>[Account,new LocalChannelState(LocalChannelKind.Town,Ready:true)];
    }
    private sealed class PeerExecutor(QuestCinematicTests.Fixture f):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)
        {
            var peer=f.Account.Selected! with {Id=333,Name="Viewer"};
            return ValueTask.FromResult(new CommandEffect("PeerBoot",new PeerBoot(f.Account with
                {OwnerGuid=context.SessionId,Selected=peer,Characters=[peer]})));
        }
    }
    private static async Task Client110Town()
    {
        var(f,catalog)=await Create();
        await using var fixture=f;
        catalog.Client110=true;
        void SetKind(byte kind,int set)
        {
            foreach(var id in catalog.Parts.Keys.ToArray())catalog.Parts[id]=catalog.Parts[id] with {Kind=kind,Set=set};
        }
        SetKind(42,1045);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Check.Throws<InvalidDataException>(()=>LocalUniqueAvatarActionRules.Plan(f.Account,2,catalog,now));
        var archer=f.Account with {Selected=f.Account.Selected! with {Job=16}};
        Check.Equal((byte)42,LocalUniqueAvatarActionRules.Plan(archer,2,catalog,now).Kind);
        SetKind(28,1031);
        Check.Throws<InvalidDataException>(()=>LocalUniqueAvatarActionRules.Plan(archer,2,catalog,now));
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalUniqueAvatarActionExecutor(
            f.Store,catalog,new Towns(),new LocalSpecialAssetsExecutor(f.Store,new FoundationExecutor()))));
        await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new ObserveFrameCommand("UniqueActionBoot"));
        await using var peer=new GameSession(8,new PeerExecutor(f));
        await peer.SubmitAsync(new ObserveFrameCommand("PeerBoot"));
        var self=new List<WirePacket>();var others=new List<WirePacket>();
        static WirePacket Decode(byte[] bytes)=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);
        var viewer=new RouteContext(peer,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
        {
            Client110Bridge=true,NativeChannelInformation=true,Client110AvatarActions=catalog,
            TrySendBatch=(batch,guard)=>{Check.True(guard());others.AddRange(batch.Select(Decode));return true;}
        };
        var source=new RouteContext(owner,(raw,_)=>{self.Add(Decode(raw));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask)
        {
            Client110Bridge=true,NativeChannelInformation=true,Client110AvatarActions=catalog,OnlinePeers=()=>[viewer]
        };
        var handlers=LocalUniqueAvatarActionModule.Routes().Concat(Client110AssetsSkillsModule.CommandRoutes().Where(x=>x.Key.Opcode==19))
            .ToDictionary(x=>x.Key.Opcode,x=>Client110SocialModule.WrapAvatarAppearance(x.Value));
        ushort sequence=40;
        async Task Dispatch(ushort op,byte[] body)
        {
            self.Clear();others.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,sequence++,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            await handlers[op].HandleAsync(packet,source,default);
        }
        static byte[] Fields(byte[] body)=>body.AsSpan(5+0x7a,2).ToArray();
        void CheckBoth(byte action,byte kind)
        {
            var frame=self.Single(p=>p.Class==0&&p.Opcode==2&&p.Body[0]==0);
            Check.Bytes([action,kind],Fields(frame.Body));Check.Bytes(frame.Body,others.Single().Body);
        }
        var view=LocalEntryModule.View(f.Account.Selected!);
        Check.Bytes([1,28],Fields(LocalActorProjection.Mode0(source,view)));
        Check.Bytes([1,28],Fields(LocalActorProjection.Client110Mode0(viewer,owner.Snapshot,view)));
        var facts=f.Facts();
        foreach(byte action in new byte[]{2,0,3,1,2,3})
        {
            await Dispatch(1786,Request(action));CheckBoth(action==0?(byte)1:action,28);
            Check.Equal(1,self.Count);Check.Equal(facts,f.Facts());
        }
        static byte[] Move(byte from,byte to)=>new PacketWriter(28).U8(from).U16(0).U32(100).U32(1)
            .U8(to).U16(0).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
        await Dispatch(19,Move(3,1));CheckBoth(0,255);
        await Dispatch(1786,Request(3));Check.Equal(0,others.Count);Check.Bytes([0,19,0],self.Single().Body);
        await Dispatch(19,Move(1,3));CheckBoth(1,28);
        viewer=viewer with {ChannelId=20};
        await Dispatch(1786,Request(2));Check.Equal(0,others.Count);Check.Bytes([2,28],Fields(self.Single().Body));
        f.Sync(owner);
        await owner.SubmitAsync(new ObserveFrameCommand("UniqueActionBoot"));
        Check.Bytes([1,28],Fields(LocalActorProjection.Mode0(source,LocalEntryModule.View(f.Account.Selected!))));
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalUniqueAvatarActionCatalog(provider);
        uint[][] sets=[[405550179,405560107,405570076,405500143,405510116,405540115,405520097,405530088],
            [405550209,405560135,405570097,405500174,405510145,405540147,405520129,405530113]];
        for(int i=0;i<sets.Length;i++)
        {
            catalog.Prepare(sets[i]);
            for(byte slot=0;slot<8;slot++){var p=catalog.Part(sets[i][slot])!;Check.Equal(slot,p.Slot);Check.Equal(i==0?(byte)5:(byte)19,p.Kind);Check.Equal(i==0?1005:1014,p.Set);Check.Equal(64,p.Hash.Length);}
        }
        catalog.Prepare([405550180]);Check.True(catalog.Part(405550180) is null);return Task.CompletedTask;
    }
}
