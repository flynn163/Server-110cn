using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using DNF110.Danjin;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalAncientHeroLuckyBoxHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ancient hero lucky box host committed inventories precede result and failure has notice",Opening);
        yield return("Danjin assistant owner fence simultaneous clicks and read only receipt",Assistant);
        yield return("Danjin C2039 source failures refresh the exact slot before the failure response",DanjinSourceRefresh);
        yield return("Ancient hero lucky box window C1831 immediately projects the authoritative gauge",WindowGauge);
        yield return("Ancient hero lucky box does not send gauge on town heartbeat and still refreshes when opened",FinishAndHeartbeat);
        yield return("Ancient hero lucky box window drops a queued gauge for a retired selection",WindowSelectionFence);
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState? Run=null):SessionCommand;
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState? Run):IModuleOutcome
    {public string Status=>"Boot";public ImmutableArray<IModuleState> StateChanges=>Run is null?[Account,Assets,new LocalChannelState(LocalChannelKind.Town)]:[Account,Assets,Run];}
    private sealed class Executor:ICommandExecutor
    {
        public LocalAncientHeroLuckyBoxStatus Status=LocalAncientHeroLuckyBoxStatus.Opened;
        public string? Reason;
        public LocalLuckyBoxSourceRejection? SourceRejection;
        public int Opens,Reads;
        public LocalAssetsSnapshot? StoredAssets;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Seed seed)return ValueTask.FromResult(new CommandEffect("Seed",new Boot(seed.Account,seed.Assets,seed.Run)));
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
            if(command is LocalAssetsReadCommand)
            {
                Reads++;
                return ValueTask.FromResult(new CommandEffect("LocalAssets",
                    new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,StoredAssets!,Apply:true)));
            }
            if(command is LocalHeartbeatCommand)
                return ValueTask.FromResult(new CommandEffect("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.Heartbeat,account)));
            if(command is not LocalAncientHeroLuckyBoxOpenCommand)throw new InvalidOperationException("Unexpected host command");
            Opens++;
            if(command is LocalAncientHeroLuckyBoxOpenCommand {Batch:{} batch} open)
            {
                var before=context.Snapshot.Get<LocalAssetsSnapshot>()!;
                var item=before.Items.Single();
                var changed=before with {Items=[item with {Count=item.Count-(uint)batch.Count}]};
                var replay=new LocalAncientHeroLuckyBoxReplay(account.OwnerGuid,account.Epoch,account.Selected!.Id,
                    open,changed.Revision,changed.AccountRevision);
                return ValueTask.FromResult(new CommandEffect("LocalAncientHeroLuckyBox",
                    new LocalAncientHeroLuckyBoxOutcome(Status,account,changed,
                        Enumerable.Repeat(new LocalAncientHeroLuckyBoxResult(1,1,490709560,2,490709561,1),batch.Count).ToImmutableArray(),
                        Replay:replay)));
            }
            return ValueTask.FromResult(new CommandEffect("LocalAncientHeroLuckyBox",new LocalAncientHeroLuckyBoxOutcome(Status,
                account,context.Snapshot.Get<LocalAssetsSnapshot>(),[new(1,1,490709560,2,0,0)],Reason){SourceRejection=SourceRejection}));
        }
    }
    private static WirePacket Packet(ushort opcode,byte[] body)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,123,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static RouteContext Context(GameSession owner,List<WirePacket> frames)=>new(owner,(raw,_)=>
    {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);

    private static Seed TownSeed(Guid owner,uint gauge)
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Cinema",0,22,1,1,template.Stats,38,1,200,240,5,0,template.SourceHash);
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        return new(account,new(owner,account.Epoch,character.Id,character.Revision,[]){TreasureGauge=gauge});
    }

    private static async Task Assistant()
    {
        var executor=new Executor();
        await using var session=new GameSession(8,executor);
        var seed=TownSeed(session.Id,0);
        var source=new LocalItemAsset(Guid.NewGuid(),LocalAncientHeroLuckyBoxTests.Template(490711263),40,0,65,
            new(0,0),new byte[119].ToImmutableArray(),[]);
        await session.SubmitAsync(seed with {Assets=seed.Assets with {Items=[source]}},default);
        var frames=new List<WirePacket>();
        var context=Context(session,frames) with {Client110Bridge=true,AuthenticatedAccount="local"};
        Task<JarReply> Call(JarAction action)=>DanjinAssistant.ExecuteAsync(context,"local",action,default);
        Check.Equal("Offline",(await DanjinAssistant.ExecuteAsync(context,"other",new("list"),default)).State);
        var view=await Call(new("list"));
        Check.Equal("Ready",view.State);
        var stack=view.Stacks!.Single();
        var op=new JarAction("open",Guid.NewGuid(),stack.Preview,1);
        Check.Equal("Stale",(await Call(op with {Count=41})).State);
        Check.Equal("Stale",(await Call(op with {Preview=new string('A',64)})).State);
        Check.Equal(0,executor.Opens);
        var both=await Task.WhenAll(Call(op),Call(op));
        Check.True(both.All(result=>result.State=="Opened" && result.Debited==1));
        Check.Equal("Opened",(await Call(new("receipt",op.Operation))).State);
        Check.Equal("Unknown",(await Call(new("receipt",Guid.NewGuid()))).State);
        Check.Equal(1,executor.Opens);
        Check.True(frames.Any(f=>f.Opcode==14) && frames.All(f=>f.Opcode!=2039));
        Check.Equal(39u,both[0].Remaining);
        Check.Equal("Stale",(await Call(op with {Operation=Guid.NewGuid()})).State);
        Check.Equal(1,executor.Opens);
        var next=op with {Operation=Guid.NewGuid(),Preview=(await Call(new("list"))).Stacks!.Single().Preview,Count=10};
        var disconnected=context with {SendAsync=(_,_)=>throw new IOException("simulated disconnected game")};
        var result=await DanjinAssistant.ExecuteAsync(disconnected,"local",next,default);
        Check.Equal("Opened",result.State);
        Check.Equal(29u,result.Remaining);
        Check.Equal(20L,result.Rewards!.Single(r=>r.Template==490709560).Count);
        Check.Equal("Opened",(await Call(new("receipt",next.Operation))).State);
        Check.Equal(2,executor.Opens);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var dir=Directory.CreateTempSubdirectory("jar-test-");
        try
        {
            byte[] key=System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
            var id=Guid.NewGuid();
            var file=Path.Combine(dir.FullName,id.ToString("N")+".jar");
            DanjinMailbox.Write(file,new JarRequest(id,"local","binding",DateTimeOffset.UtcNow.AddSeconds(4),
                new("receipt",next.Operation)),key);
            var worker=DanjinAssistant.RunAsync(dir.FullName,key,(user,binding)=>
                user=="local" && binding=="binding"?context:null,
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,stop.Token);
            try
            {
                while(!File.Exists(file+".reply"))await Task.Delay(20,stop.Token);
                var reply=DanjinMailbox.Read<JarResponse>(file+".reply",key);
                Check.Equal(next.Operation,reply.Reply.Operation);
                Check.Equal(29u,reply.Reply.Remaining);
            }
            finally { stop.Cancel(); await worker; }
        }
        finally { dir.Delete(recursive:true); }
    }

    private static async Task Opening()
    {
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        await owner.SubmitAsync(TownSeed(owner.Id,990));
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        var handler=LocalAncientHeroLuckyBoxModule.Routes([]).Single(x=>x.Key.Opcode==1829).Value;
        var request=Packet(1829,Convert.FromHexString("8819D1840000000060C9DC6900006600A79C3F1D00000000"));
        await handler.HandleAsync(request,context,default);
        Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,13),(0,13),(1,1829),(0,1987)}));
        Check.Equal(194,frames[2].Body.Length);Check.Equal((byte)1,frames[2].Body[0]);Check.Bytes([222,3,0,0],frames[3].Body);
        foreach(var (status,reason,text) in new[]{
            (LocalAncientHeroLuckyBoxStatus.Rejected,"Asset destination category is full","物品栏对应分类空间不足，请整理背包后再开启。"),
            (LocalAncientHeroLuckyBoxStatus.PersistenceFailure,"prepare","保存失败，请稍后再试。"),
            (LocalAncientHeroLuckyBoxStatus.PersistenceFailure,"Commit rolled back","保存失败，本次开启已回滚。"),
            (LocalAncientHeroLuckyBoxStatus.Rejected,"untranslated","当前无法开启该箱子。")})
        {
            // Native error 210 is a security-mode popup, never an inventory-capacity error.
            executor.Status=status;executor.Reason=reason;frames.Clear();
            await handler.HandleAsync(request,context,default);
            Check.Bytes([0,0,0],frames.Single(x=>x.Class==1).Body);
            Check.Bytes(LocalServerNoticePackets.Announcement("圣者遗物箱开启失败："+text),frames.Single(x=>x.Opcode==488).Body);
        }
        executor.Status=LocalAncientHeroLuckyBoxStatus.Replay;executor.Reason=null;frames.Clear();
        await handler.HandleAsync(request,context,default);
        Check.True(frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{13,13,1829,1987}));
        Check.Bytes([0,0,0],frames.Single(x=>x.Class==1).Body);
        executor.Status=LocalAncientHeroLuckyBoxStatus.LeaseLost;frames.Clear();
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(request,context,default));Check.Equal(0,frames.Count);
    }

    private static async Task DanjinSourceRefresh()
    {
        const ushort sourceSlot=92;
        const uint jarId=490711263;
        var executor=new Executor
        {
            Status=LocalAncientHeroLuckyBoxStatus.Rejected,
            Reason="Lucky-box source quantity is below requested count",
            SourceRejection=new(LocalLuckyBoxSourceIssue.InsufficientQuantity,6)
        };
        await using var owner=new GameSession(8,executor);
        var seed=TownSeed(owner.Id,0);
        var jar=new LocalItemAsset(Guid.NewGuid(),LocalAncientHeroLuckyBoxTests.Template(jarId),6,0,sourceSlot,
            new(0,0),new byte[119].ToImmutableArray(),[]);
        var common=jar with {InstanceId=Guid.NewGuid(),Location=LocalItemRules.CommonInventoryLocation,Slot=0};
        seed=seed with {Assets=seed.Assets with {Items=[common]}};
        await owner.SubmitAsync(seed with {Assets=seed.Assets with {Items=[jar,common]}});
        var sent=new List<WirePacket>();
        string? recorded=null;
        var context=new RouteContext(owner,(raw,_) =>
        {
            sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,detail) => {recorded=detail;return ValueTask.CompletedTask;}) {Client110Bridge=true};
        var handler=LocalAncientHeroLuckyBoxModule.Routes([]).Single(r=>r.Key.Opcode==2039).Value;
        var packet=Packet(2039,new PacketWriter(20).Raw(new byte[13]).U8(1).U16(sourceSlot).U32(jarId).Bytes());

        async Task<byte[]> Rejected(string notice,bool replaced=false)
        {
            sent.Clear();
            Check.Equal("LocalAncientHeroLuckyBoxRejected",(await handler.HandleAsync(packet,context,default)).Outcome);
            ushort[] opcodes=replaced?[14,14,2039,488]:[14,2039,488];
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(opcodes));
            Check.Bytes([0,0,0],sent[^2].Body);
            Check.Bytes(LocalServerNoticePackets.Announcement("土罐的袖珍罐开启失败："+notice),sent[^1].Body);
            byte[] body=sent[^3].Body;
            Check.Equal(3+Client110AssetsPackets.ItemRowBytes,body.Length);
            Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
            Check.Equal(sourceSlot,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3)));
            return body;
        }

        var stock=await Rejected("所选格只有 6 个，本次开启需要 10 个。");
        Check.Equal(jarId,BinaryPrimitives.ReadUInt32LittleEndian(stock.AsSpan(5)));
        Check.Equal(6u,BinaryPrimitives.ReadUInt32LittleEndian(stock.AsSpan(9)));
        using(var diagnostics=JsonDocument.Parse(recorded!))
        {
            Check.Equal("InsufficientQuantity",diagnostics.RootElement.GetProperty("SourceIssue").GetString());
            Check.Equal(6,diagnostics.RootElement.GetProperty("SourceCount").GetInt32());
            Check.Equal(10,diagnostics.RootElement.GetProperty("RequestedCount").GetInt32());
        }

        await owner.SubmitAsync(seed);
        executor.Reason="Lucky-box source is absent";
        executor.SourceRejection=new(LocalLuckyBoxSourceIssue.Missing,0);
        var empty=await Rejected("所选背包格已空，请重新选择土罐的袖珍罐。");
        Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(empty.AsSpan(5)));

        const uint replacementId=123;
        var replacement=jar with {Template=LocalAncientHeroLuckyBoxTests.Template(replacementId)};
        await owner.SubmitAsync(seed with {Assets=seed.Assets with {Items=[replacement,common]}});
        executor.Reason="Lucky-box source template changed";
        executor.SourceRejection=new(LocalLuckyBoxSourceIssue.Changed,null);
        var replaced=await Rejected("所选背包格的物品已变化，请重新选择土罐的袖珍罐。",replaced:true);
        Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(5)));
        Check.Equal(replacementId,BinaryPrimitives.ReadUInt32LittleEndian(replaced.AsSpan(5)));
    }

    private static async Task WindowGauge()
    {
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        var seed=TownSeed(owner.Id,730);await owner.SubmitAsync(seed);
        var handler=LocalAncientHeroLuckyBoxModule.Routes([]).Single(route=>route.Key.Opcode==1831).Value;
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        var body=Convert.FromHexString("FEFFFFFFFFFFFFFFBF030F4501");
        async Task Window(byte[] prefix)=>await handler.HandleAsync(Packet(1831,prefix),context,default);
        await Window(body);await Window(Convert.FromHexString("10DA1400000000009EC5074501"));
        Check.Equal(2,frames.Count);
        foreach(var frame in frames)
        {
            Check.Equal((byte)0,frame.Class);Check.Equal((ushort)1987,frame.Opcode);
            Check.Equal((ushort)123,frame.Sequence);Check.Bytes([218,2,0,0],frame.Body);
        }
        Check.Equal(0,executor.Reads);Check.Equal(0,executor.Opens);
        Check.True(ReferenceEquals(seed.Assets,owner.Snapshot.Get<LocalAssetsSnapshot>()));
        frames.Clear();
        await Check.ThrowsAsync<ProtocolException>(()=>Window(body[..12]));
        await Check.ThrowsAsync<ProtocolException>(()=>Window(new byte[14]));
        Check.Equal(0,frames.Count);
        // The gauge belongs to the account. A current character revision alone is insufficient.
        var account=seed.Account with {AssetRevision=seed.Assets.AccountRevision+1};
        executor.StoredAssets=seed.Assets with {AccountRevision=account.AssetRevision,TreasureGauge=0};
        await owner.SubmitAsync(seed with {Account=account});
        await Window(body);
        Check.Equal(1,executor.Reads);Check.Bytes([0,0,0,0],frames.Single().Body);
        await owner.SubmitAsync(seed with {Account=account with {Phase=LocalEntryPhase.Selected}});
        frames.Clear();await Window(body);Check.Equal(0,frames.Count);Check.Equal(1,executor.Reads);Check.Equal(0,executor.Opens);
    }

    private static async Task WindowSelectionFence()
    {
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        var seed=TownSeed(owner.Id,730);await owner.SubmitAsync(seed);
        var handler=LocalAncientHeroLuckyBoxModule.Routes([]).Single(route=>route.Key.Opcode==1831).Value;
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        bool checkedAtSend=false;
        var delayed=context with {SendCompletedAsync=async (raw,guard,token)=>
        {
            Check.True(guard is not null&&guard());
            await owner.SubmitAsync(seed with {Account=seed.Account with {Phase=LocalEntryPhase.Selected}},token);
            Check.True(!guard!());
            checkedAtSend=true;
            throw new LocalPlayerProjectionStaleException();
        }};
        var result=await handler.HandleAsync(Packet(1831,new byte[13]),delayed,default);
        Check.True(checkedAtSend);
        Check.Equal("LocalAncientHeroLuckyBoxGaugeUnavailable",result.Outcome);
        Check.Equal(0,frames.Count);
        await owner.SubmitAsync(TownSeed(owner.Id,960));
        await handler.HandleAsync(Packet(1831,new byte[13]),context,default);
        Check.Bytes([192,3,0,0],frames.Single().Body);
    }

    private sealed class Ping:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await context.Session.SubmitAsync(new LocalHeartbeatCommand(),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1715,packet.Sequence,
                LocalEntryPackets.PingAccepted(123)),token);
            return new("LocalPing");
        }
    }
    private static async Task FinishAndHeartbeat()
    {
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        var seed=TownSeed(owner.Id,730);await owner.SubmitAsync(seed);
        var routes=LocalAncientHeroLuckyBoxModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1715),new Ping())]).ToArray();
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        var finish=routes.Single(x=>x.Key.Opcode==1830).Value;
        await finish.HandleAsync(Packet(1830,Enumerable.Repeat((byte)0xAA,13).ToArray()),context,default);
        Check.Equal(0,executor.Opens);Check.Equal(1,frames.Count);Check.Bytes([1],frames[0].Body);
        var ping=routes.Single(x=>x.Key.Opcode==1715).Value;frames.Clear();
        var window=routes.Single(x=>x.Key.Opcode==1831).Value;
        var run=new LocalDungeonState(owner.Id,seed.Account.Epoch,seed.Account.Selected!.Id,LocalDungeonPhase.Ready,1,[]);
        await owner.SubmitAsync(seed with {Run=run});
        await window.HandleAsync(Packet(1831,new byte[13]),context,default);
        Check.Equal(0,frames.Count);
        await ping.HandleAsync(Packet(1715,[]),context,default);
        Check.Equal((ushort)1715,frames.Single().Opcode);
        frames.Clear();
        await owner.SubmitAsync(seed with {Run=LocalDungeonState.Empty});
        for(int i=0;i<3;i++)await ping.HandleAsync(Packet(1715,[]),context,default);
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{1715,1715,1715}));
        frames.Clear();
        await window.HandleAsync(Packet(1831,new byte[13]),context,default);
        Check.Equal((ushort)1987,frames.Single().Opcode);
        Check.Bytes([218,2,0,0],frames[0].Body);
        // A selected character has no openable town UI; don't project before town ready.
        await owner.SubmitAsync(seed with {Account=seed.Account with {Phase=LocalEntryPhase.Selected}});
        frames.Clear();await ping.HandleAsync(Packet(1715,[]),context,default);Check.Equal(1,frames.Count);Check.Equal(0,executor.Opens);
    }
}
