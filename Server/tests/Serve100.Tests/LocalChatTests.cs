using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalChatTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN plain area chat separates Prey raids and expires on regroup",()=>RaidAreaChat(50,LocalChannelKind.Prey,59,4,5,true));
        yield return ("110CN linked area chat separates Ozma raids and expires on regroup",()=>RaidAreaChat(76,LocalChannelKind.Ozma,98,2,1,true,true));
        yield return ("110CN queued area and private chat cannot follow a new character selection",Selection110);
        yield return ("Prey area chat separates raid decks and invalidates queued messages on regroup",()=>RaidAreaChat(50,LocalChannelKind.Prey,59,4,5));
        yield return ("Siroco area chat separates waiting raids and invalidates queued messages on regroup",()=>RaidAreaChat(67,LocalChannelKind.Siroco,83,2,1));
        yield return ("Ozma area chat separates waiting raids",()=>RaidAreaChat(76,LocalChannelKind.Ozma,98,2,1));
        yield return ("Ozma guide area chat isolates the channel 78 waiting raids",()=>RaidAreaChat(78,LocalChannelKind.OzmaGuide,98,2,1));
        yield return ("Siroco guide area chat isolates the channel 68 waiting raids",()=>RaidAreaChat(68,LocalChannelKind.SirocoGuide,83,2,1));
        yield return ("Seria private room area chat stays with its owner while private messages remain available",PrivateRoomArea);
        yield return ("Chat native17 conditional strings and notification tails match independent vectors", Wire);
        yield return ("Chat area messages include the sender and stay within the current scene and channel", Area);
        yield return ("Chat private and one-to-one messages select each peer window and exclude bystanders", Private);
        yield return ("Chat offline and stale-owner private targets receive native failure without disconnecting the sender", Offline);
        yield return ("Chat queued messages reject obsolete receiver selection and changed area", Guards);
        yield return ("Chat recipient returning to selection during sender ACK cannot disconnect the sender", RecipientLeaves);
        yield return ("Chat party audience follows the existing roster and shared dungeon authorization remains read only", Party);
        yield return ("Guild chat distinguishes absent membership from an unavailable roster", GuildRoster);
        yield return ("Chat megaphone commits one exact source before broadcast and restores absolute inventory after native deduction", Megaphone);
        yield return ("Chat linked megaphone returns C416 failure without debit or broadcast while plain megaphones work", LinkedMegaphone);
        yield return ("Chat updated launcher receives the linked megaphone with native dispatch and a single debit", LinkedMegaphoneEnabled);
        yield return ("Chat native item labels require matching link counts and reject invalid controls", LinkedMarkers);
        yield return ("Chat malformed linked megaphone preserves its item and connection", LinkedRejected);
        yield return ("Chat megaphone rollback and unknown commit never publish a broadcast or retry a debit", CommitFailures);
        yield return ("Chat unsupported channels empty input and locked wrong low-level megaphones preserve assets", Rejections);
        yield return ("Chat real TCP preserves private audiences area broadcasts and megaphone ACK debit projection order", Transport);
        yield return ("Chat special lobby forwards area party and private messages while rejecting unplaced scenes and megaphones", ()=>SpecialLobbyChat(73));
        foreach(int channel in new[]{23,32,45,50,67,76})
            yield return ($"Chat area audience stays public in non-raid special lobby on channel {channel}",
                ()=>SpecialLobbyChat(channel,areaOnly:true));
    }
    private static async Task PrivateRoomArea()
    {
        await using var f=new Fixture();var first=await f.Add(1,1);var second=await f.Add(2,1);
        await f.Send(first,3);Check.Equal(0,f.Frames[second.Session].Count);
        Check.True(f.Frames[first.Session].Any(p=>p.Opcode==LocalChatPackets.AreaOpcode));
        f.Clear();await f.Send(first,1,target:"玩家2");Check.Equal(1,f.Frames[second.Session].Count);
    }
    private static async Task Selection110()
    {
        foreach(bool linked in new[]{false,true})
        {
            await using var f=new Fixture(client110:true,linked110:linked);
            var a=await f.Add(1);var b=await f.Add(2);
            f.Hold=true;
            foreach(byte kind in new byte[]{1,3,8})
            {
                f.Clear();await f.Send(a,kind,target:"玩家2");
                var guard=f.Pending.Single().Guard;
                Check.True(guard());
                var channel=b.Session.Snapshot.Get<LocalChannelState>()!;
                await f.Change(b,x=>x,channel with {SelectionGeneration=channel.SelectionGeneration+1});
                Check.True(!guard(),"Queued chat survived reselecting the same character");
            }
            f.Clear();
            await f.Change(a,x=>x,run:LocalDungeonState.Empty with {Phase=LocalDungeonPhase.Ready,RunId=Guid.NewGuid()});
            await f.Send(a,3);Check.Equal(0,f.Pending.Count);
            await f.Send(a,8);Check.Equal(1,f.Pending.Count);
        }
    }
    private static async Task RaidAreaChat(int channelId,LocalChannelKind kind,byte town,byte privateArea,byte nextArea,bool client110=false,bool linked110=false)
    {
        await using var f=new Fixture(client110:client110,linked110:linked110);
        var a=await f.Add(1,channel:channelId);var b=await f.Add(2,channel:channelId);var c=await f.Add(3,channel:channelId);
        var red=Guid.NewGuid();var blue=Guid.NewGuid();
        async Task Place(RouteContext peer,byte area,Guid team)
        {
            var account=peer.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            ushort uid=account.Selected!.Id;
            var channel=new LocalChannelState(kind,true,new(town,area,500,160,5)){SelectionGeneration=1};
            var raid=new LocalRaidState(account.OwnerGuid,account.Epoch,uid,1,team,1,LocalRaidLobbyRules.Type(kind),
                kind is LocalChannelKind.SirocoGuide or LocalChannelKind.OzmaGuide?LocalRaidMode.Guide:LocalRaidMode.Normal,
                LocalRaidPhase.Recruiting,[65],0,uid,[uid],Hash){ChannelType=(byte)channelId};
            await peer.Session.SubmitAsync(new Change(account,channel,Raid:raid));
        }
        if(kind is LocalChannelKind.SirocoGuide or LocalChannelKind.OzmaGuide)
        {
            await Place(a,1,red);await Place(b,1,blue);
            await f.Send(a,3);Check.Equal(1,f.Frames[b.Session].Count);f.Clear();
            await Place(a,privateArea,red);await Place(b,privateArea,blue);
            await f.Send(a,3);Check.Equal(0,f.Frames[b.Session].Count);
            return;
        }
        await Place(a,privateArea,red);await Place(b,privateArea,red);await Place(c,privateArea,blue);
        await f.Send(a,3);
        Check.Equal(1,f.Frames[b.Session].Count);Check.Equal(0,f.Frames[c.Session].Count);
        f.Clear();f.Hold=true;await f.Send(a,3);var guard=f.Pending.Single().Guard;
        await Place(a,nextArea,red);await Place(b,nextArea,red);
        Check.True(!guard(),"A message queued in a private area cannot follow both players into another area");
        await Place(a,privateArea,red);await Place(b,privateArea,red);
        await Place(b,privateArea,blue);Check.True(!guard());
        await Place(a,privateArea,blue);Check.True(!guard(),"Pending area chat belongs to the original raid");
        f.Clear();f.Hold=false;
        await Place(a,1,red);await Place(c,1,blue);await f.Send(a,3);Check.Equal(1,f.Frames[c.Session].Count);
    }
    private static Task Wire()
    {
        var area=Convert.FromHexString("03FFFF0000000002000000C4E3");
        Check.Equal(new LocalChatRequest(3,65535,0,"你"),LocalChatPackets.Read(area));
        var whisper=Convert.FromHexString("01FFFF0000000002000000C4E304000000B2E2CAD401");
        Check.Equal(new LocalChatRequest(1,65535,0,"你","测试",1),LocalChatPackets.Read(whisper));
        for(int size=0;size<whisper.Length;size++)Check.Throws<ProtocolException>(()=>LocalChatPackets.Read(whisper[..size]));
        Check.Throws<ProtocolException>(()=>LocalChatPackets.Read([..area,0]));
        Check.Throws<ProtocolException>(()=>LocalChatPackets.Read(Convert.FromHexString("03FFFF00000000FFFFFFFF")));
        Check.Bytes(Convert.FromHexString("0301000102000000C4E300000000"),LocalChatPackets.Area(3,1,"你"));
        Check.Bytes(Convert.FromHexString("010004000000B2E2CAD40102000000C4E300000000"),LocalChatPackets.Private(1,0,"测试","你"));
        Check.Bytes(Convert.FromHexString("260004000000B2E2CAD40102000000C4E30000000004000000B2E2CAD4"),LocalChatPackets.Private(38,0,"测试","你","测试"));
        Check.Bytes(Convert.FromHexString("0B010013010004000000B2E2CAD402000000C4E300000000"),LocalChatPackets.Megaphone(11,19,1,"测试","你"));
        Check.Throws<ProtocolException>(()=>LocalChatPackets.Area(3,1,new string('x',256)));
        Check.Throws<ProtocolException>(()=>LocalChatPackets.Private(38,0,"测试","你"));
        return Task.CompletedTask;
    }

    private static readonly string Hash=new('A',64);
    private sealed class Templates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id is 36 or 37 or 898 or 490709218
            ?new(id,LocalItemKind.Stackable,65,120,65535,1000,0,50,65535,Hash):null;
    }
    private sealed record Change(LocalAccountSnapshot Account,LocalChannelState? Channel=null,LocalDungeonState? Run=null,LocalRaidState? Raid=null) : SessionCommand;
    private sealed class Seed(Store store,ushort id,ushort area=0) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Change change)
            {
                store.Account=change.Account;ImmutableArray<IModuleState> states=[change.Account];
                if(change.Channel is {} channel)states=states.Add(channel);
                if(change.Run is {} run)states=states.Add(run);
                if(change.Raid is {} raid)states=states.Add(raid);
                return ValueTask.FromResult(new CommandEffect("Change",new LocalSocialOutcome("Changed",states)));
            }
            string[] keys=["hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"];
            var stats=new LocalCharacterStats(keys.ToImmutableDictionary(key=>key,key=>key=="inventory_limit"?10000L:100L));
            var character=new LocalCharacter(id,0,"玩家"+id,0,60,0,0,stats,38,area,100,100,0,0,Hash)
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=100}}};
            store.Account=new("cloud:"+id,context.SessionId,1,LocalEntryPhase.TownReady,[character],character);
            var rows=new uint[]{36,37,898,490709218}.Select((item,index)=>new LocalItemAsset(Guid.NewGuid(),new Templates().Get(item)!,3,0,(ushort)(65+index),new(0,0),ImmutableArray.CreateRange(new byte[119]),[])).ToImmutableArray();
            store.Assets=new(context.SessionId,1,id,0,[]){Items=rows};
            return ValueTask.FromResult(new CommandEffect("Boot",new LocalSocialOutcome("Boot",[store.Account,store.Assets,new LocalChannelState(LocalChannelKind.Town,true)])));
        }
    }
    private sealed class Store : ILocalEntryStore,ILocalAssetsStore
    {
        public LocalAccountSnapshot Account=null!;public LocalAssetsSnapshot Assets=null!;
        public int Writes;public bool FailCommit,UnknownCommit,Stale;
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {if(Stale)throw new LocalEntryLeaseException();return Task.FromResult(Account);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(Assets);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
            =>ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,LocalAssetsRules.ProposedGameplayAccount(expected,before,nextCharacter,next),next with {Revision=before.Revision+1}));
        private sealed class Write(Store store,LocalAccountSnapshot account,LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>account;public LocalAssetsSnapshot ProposedAssets=>assets;
            public void Commit()
            {
                if(store.FailCommit)throw new LocalEntryPersistenceException("Commit",new IOException("synthetic rollback"));
                if(store.UnknownCommit)throw new IOException("synthetic unknown commit");
                store.Writes++;store.Account=account;store.Assets=assets;
            }
            public void Dispose() { }
        }
    }
    private sealed class Fixture(bool linkedMegaphonesEnabled=false,bool client110=false,bool linked110=false) : IAsyncDisposable
    {
        public readonly LocalPartyWorld World=new();public readonly List<RouteContext> Peers=[];
        public readonly List<GameSession> Sessions=[];public readonly List<Store> Stores=[];
        public readonly Dictionary<GameSession,List<WirePacket>> Frames=[];
        public readonly List<(GameSession Session,Func<bool> Guard)> Pending=[];
        public bool Hold;
        public Func<GameSession,WirePacket,ValueTask>? Sending;
        public async Task<RouteContext> Add(ushort id,ushort area=0,int channel=19)
        {
            var store=new Store();var session=new GameSession(16,new LocalChatExecutor(store,store,new Templates(),new LocalPartyDungeonGuardExecutor(new Seed(store,id,area))));
            Sessions.Add(session);Stores.Add(store);Frames[session]=[];
            await session.SubmitAsync(new ObserveFrameCommand("Boot"));
            async ValueTask Send(byte[] frame,CancellationToken token)
            {
                var packet=PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);Frames[session].Add(packet);
                if(Sending is {} hook)await hook(session,packet);
            }
            var context=new RouteContext(session,Send,(_,_)=>ValueTask.CompletedTask){ChannelId=channel,Client110Bridge=client110,NativeChannelInformation=true,OnlinePeers=()=>Peers.ToArray(),
                TrySendBatch=(batch,guard)=>{Pending.Add((session,guard));if(!Hold&&guard())foreach(var frame in batch)Send(frame,default).GetAwaiter().GetResult();return true;}};
            Peers.Add(context);return context;
        }
        public Task<RouteResult> Send(RouteContext context,byte kind,string text="你好",string? target=null,ushort uid=65535,uint slot=0,ushort sequence=1,byte[]? links=null)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);var encoding=Encoding.GetEncoding(54936);
            var writer=new PacketWriter().U8(kind).U16(uid).U32(slot);
            if(!linked110)writer.Block(encoding.GetBytes(text));
            if(LocalChatPackets.NamesTarget(kind))writer.Block(encoding.GetBytes(target??"不存在")).U8(1);
            if(linked110)writer.U8(1).Raw(new byte[Client110SocialPackets.ItemLinkBytes]).Block(encoding.GetBytes(text));
            ushort opcode=links is null&&!linked110?(ushort)17:(ushort)416;
            if(links is not null)writer.Raw(links);
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,writer.Bytes()),TransportKind.Game,PacketDirection.ClientToServer);
            var routes=client110?Client110SocialModule.CommandRoutes(parties:World):new LocalChatModule(World,linkedMegaphonesEnabled:linkedMegaphonesEnabled).Routes();
            var handler=routes.SingleOrDefault(route=>route.Key.Opcode==opcode).Value;
            if(handler is null)throw new InvalidOperationException($"Missing chat route {opcode}");
            return handler.HandleAsync(packet,context,default).AsTask();
        }
        public async Task Change(RouteContext context,Func<LocalAccountSnapshot,LocalAccountSnapshot> change,LocalChannelState? channel=null,LocalDungeonState? run=null)
            =>_ = await context.Session.SubmitAsync(new Change(change(context.Session.Snapshot.Get<LocalAccountSnapshot>()!),channel,run));
        public void Clear(){foreach(var frames in Frames.Values)frames.Clear();Pending.Clear();}
        public async ValueTask DisposeAsync(){foreach(var session in Sessions)await session.DisposeAsync();await World.DisposeAsync();}
    }
    private static async Task Area()
    {
        await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);var c=await f.Add(3,1);var d=await f.Add(4,0,20);
        foreach(byte kind in new byte[]{3,5,8,48,49})
        {
            f.Clear();Check.Equal("LocalChatForwarded",(await f.Send(a,kind)).Outcome);
            Check.Equal(2,f.Frames[a.Session].Count);Check.Equal((ushort)17,f.Frames[a.Session][0].Opcode);
            Check.Equal((ushort)12,f.Frames[a.Session][1].Opcode);Check.Equal(1,f.Frames[b.Session].Count);
            Check.Equal(0,f.Frames[c.Session].Count);Check.Equal(0,f.Frames[d.Session].Count);
        }
        Check.Equal(0,f.Stores.Sum(store=>store.Writes));
        f.Clear();await f.Send(a with {RecordResultAsync=(_,_)=>ValueTask.CompletedTask},3);
        Check.Equal(2,f.Frames[a.Session].Count);
        f.Clear();await f.Send(a,2);Check.Equal(0,f.Frames[b.Session].Count);
    }
    private static async Task GuildRoster()
    {
        await using var f=new Fixture();var sender=await f.Add(1);var bystander=await f.Add(2);
        await AssertPrivateFailure("当前角色尚未加入公会，无法发送公会聊天。");
        await f.Change(sender,account=>
        {
            var actor=account.Selected!;
            actor=actor with{Gameplay=actor.Gameplay with{Guild=new(7,"Alpha",1,1)}};
            return account with{Selected=actor,Characters=[actor]};
        });
        await AssertPrivateFailure("暂时无法核实公会成员资格，请稍后重试。");
        async Task AssertPrivateFailure(string message)
        {
            f.Clear();await f.Send(sender,6);
            var frames=f.Frames[sender.Session];Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{17,488}));
            Check.Bytes([0,0,0],frames[0].Body);Check.Bytes(LocalServerNoticePackets.Announcement(message),frames[1].Body);
            Check.Equal(0,f.Frames[bystander.Session].Count);
        }
    }
    private static async Task Private()
    {
        await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2,1,20);var other=await f.Add(3);
        foreach(byte kind in new byte[]{1,38,42,43,68})
        {
            bool conversation=kind is 38 or 42;
            f.Clear();Check.Equal("LocalChatPrivateForwarded",(await f.Send(a,kind,target:"玩家2")).Outcome);
            Check.Equal(0,f.Frames[other.Session].Count);Check.Equal(1,f.Frames[b.Session].Count);
            var incoming=f.Frames[b.Session].Single();Check.Equal((ushort)65,incoming.Opcode);
            Check.Bytes(LocalChatPackets.Private(conversation?(byte)38:(byte)1,0,"玩家1","你好",conversation?"玩家1":null),incoming.Body);
            Check.Bytes(LocalChatPackets.Private(conversation?(byte)38:(byte)7,0,conversation?"玩家1":"玩家2","你好",conversation?"玩家2":null),f.Frames[a.Session][1].Body);
        }
    }
    private static async Task Offline()
    {
        await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);
        foreach(byte kind in new byte[]{1,38})
        {
            f.Clear();Check.Equal("LocalChatTargetOffline",(await f.Send(a,kind,target:"离线玩家")).Outcome);
            Check.True(a.Session.Snapshot.Active);Check.Equal(0,f.Frames[b.Session].Count);
            Check.Bytes(LocalChatPackets.Private(kind,1,"离线玩家","",kind==38?"离线玩家":null),f.Frames[a.Session][1].Body);
        }
        f.Clear();f.Stores[1].Stale=true;await f.Send(a,1,target:"玩家2");Check.True(!b.Session.Snapshot.Active);Check.True(a.Session.Snapshot.Active);
    }
    private static async Task Guards()
    {
        await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);f.Hold=true;
        await f.Send(a,3);var first=f.Pending.Single().Guard;Check.True(first());
        await f.Change(b,account=>account with {Epoch=account.Epoch+1});Check.True(!first());
        f.Clear();await f.Send(a,3);var second=f.Pending.Single().Guard;Check.True(second());
        await f.Change(b,account=>{var next=account.Selected! with {Area=1};return account with {Selected=next,Characters=[next]};});Check.True(!second());
        f.Clear();await f.Send(a,1,target:"玩家2");var privateGuard=f.Pending.Single().Guard;Check.True(privateGuard());
        await f.Change(b,account=>{var next=account.Selected! with {Revision=account.Selected.Revision+1,X=200};return account with {Selected=next,Characters=[next]};});
        Check.True(privateGuard(),"Movement or revision changed an otherwise current private-message identity");
        await f.Change(b,account=>account,new LocalChannelState(LocalChannelKind.Town,true){SelectionGeneration=1});Check.True(!privateGuard());
    }
    private static async Task Megaphone()
    {
        await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2,1);var c=await f.Add(3,0,20);
        Check.Equal("LocalChatMegaphoneForwarded",(await f.Send(a,11,slot:65)).Outcome);
        Check.Equal(1,f.Stores[0].Writes);Check.Equal(2u,f.Stores[0].Assets.Items.Single(row=>row.Slot==65).Count);
        Check.True(f.Frames[a.Session].Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{17,118,14}));
        Check.Equal((ushort)118,f.Frames[b.Session].Single().Opcode);Check.Equal((ushort)118,f.Frames[c.Session].Single().Opcode);
        f.Clear();Check.Equal("LocalChatReplay",(await f.Send(a,11,slot:65)).Outcome);Check.Equal(1,f.Stores[0].Writes);
        Check.Equal(1,f.Frames[a.Session].Count);Check.Equal(0,f.Frames[b.Session].Count);
        f.Clear();await f.Send(a,13,slot:66,sequence:2);Check.Equal(1,f.Frames[b.Session].Count);Check.Equal(0,f.Frames[c.Session].Count);
        foreach(var source in new (byte Kind,uint Slot,ushort Sequence)[]{(12,67,3),(61,68,4)})
        {
            f.Clear();await f.Send(a,source.Kind,slot:source.Slot,sequence:source.Sequence);
            Check.Equal((ushort)118,f.Frames[c.Session].Single().Opcode);
            Check.Equal(2u,f.Stores[0].Assets.Items.Single(item=>item.Slot==source.Slot).Count);
        }
        Check.Equal(4,f.Stores[0].Writes);
    }
    private static async Task LinkedMegaphone()
    {
        await using var f=new Fixture();var sender=await f.Add(1);var receiver=await f.Add(2,1,20);
        byte[] links=[1,..new byte[206]];
        for(int retry=0;retry<2;retry++)
        {
            f.Clear();
            var result=await f.Send(sender,61,slot:68,sequence:7,links:links);
            Check.Equal("LocalChatRejected",result.Outcome);
            Check.True(f.Frames[sender.Session].Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{416,488}));
            Check.Bytes([0,0,0],f.Frames[sender.Session][0].Body);
            Check.Equal(0,f.Frames[receiver.Session].Count);Check.Equal(0,f.Stores[0].Writes);
            Check.Equal(3u,f.Stores[0].Assets.Items.Single(row=>row.Slot==68).Count);
            Check.True(sender.Session.Snapshot.Active);
        }
        f.Clear();
        Check.Equal("LocalChatMegaphoneForwarded",(await f.Send(sender,61,slot:68,sequence:8)).Outcome);
        Check.Equal(1,f.Stores[0].Writes);
        Check.Equal((ushort)118,f.Frames[receiver.Session].Single().Opcode);
    }
    private static async Task LinkedMegaphoneEnabled()
    {
        await using var f=new Fixture(linkedMegaphonesEnabled:true);var sender=await f.Add(1);var receiver=await f.Add(2,1,20);
        byte[] links=new byte[207];links[0]=1;
        for(int i=1;i<links.Length;i++)links[i]=(byte)(i*17);
        Check.Equal("LocalChatMegaphoneForwarded",(await f.Send(sender,61,slot:68,sequence:7,links:links)).Outcome);
        Check.True(f.Frames[sender.Session].Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{416,358,14}));
        var plain=LocalChatPackets.Megaphone(61,19,1,"玩家1","你好");
        byte[] expected=[..plain[..^4],..links,..plain[^4..]];
        Check.Bytes(expected,f.Frames[sender.Session][1].Body);
        var received=LauncherCompatibility.ReceiveView(f.Frames[receiver.Session].Single());
        Check.Equal((ushort)358,received.NativeOpcode);Check.Bytes(expected,received.Body);
        Check.Equal(2u,f.Stores[0].Assets.Items.Single(row=>row.Slot==68).Count);
        Check.Equal(1,f.Stores[0].Writes);
        f.Clear();Check.Equal("LocalChatReplay",(await f.Send(sender,61,slot:68,sequence:7,links:links)).Outcome);
        Check.True(f.Frames[sender.Session].Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{416}));
        Check.Equal(0,f.Frames[receiver.Session].Count);Check.Equal(1,f.Stores[0].Writes);
        links[1]++;
        f.Clear();Check.Equal("LocalChatMegaphoneForwarded",(await f.Send(sender,61,slot:68,sequence:7,links:links)).Outcome);
        Check.Equal(2,f.Stores[0].Writes);Check.Equal(1u,f.Stores[0].Assets.Items.Single(row=>row.Slot==68).Count);
        Check.Bytes(LocalAssetsModule.ConsumableSlotPacket(f.Stores[0].Assets,68),f.Frames[sender.Session][2].Body);
        f.Clear();await f.Send(sender,61,slot:68,sequence:8,links:links);
        Check.True(f.Frames[sender.Session].Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{416,358,14}));
        Check.True(!f.Stores[0].Assets.Items.Any(row=>row.Slot==68));
        Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,[],[68]),f.Frames[sender.Session][2].Body);
    }
    private static Task LinkedMarkers()
    {
        const string marked="\u007f\u007f[+15 测试装备]\u007f";
        foreach(var (message,count) in new (string,byte)[]
            {(marked,0),(marked+"\n",1),("\u007f",1),(marked+marked,1),(new string('x',256)+marked,1)})
            Check.True(!LocalChatRules.ValidMessage(message,count));
        Check.True(LocalChatRules.ValidMessage(marked,1));
        Check.True(LocalChatRules.ValidMessage("看"+marked+"和"+marked,2));
        return Task.CompletedTask;
    }
    private static async Task LinkedRejected()
    {
        await using var f=new Fixture(linkedMegaphonesEnabled:true);var sender=await f.Add(1);
        foreach(var malformed in new byte[][]{[],[0],[1],[1,..new byte[148]],[1,..new byte[205]],[1,..new byte[206],0]})
        {
            f.Clear();Check.Equal("LocalChatRejected",(await f.Send(sender,61,slot:68,links:malformed)).Outcome);
            Check.Equal(0,f.Stores[0].Writes);Check.True(sender.Session.Snapshot.Active);
        }
        f.Clear();Check.Equal("LocalChatRejected",(await f.Send(sender,3,links:[1,..new byte[206]])).Outcome);
        Check.Equal(0,f.Stores[0].Writes);Check.True(sender.Session.Snapshot.Active);
    }
    private static async Task RecipientLeaves()
    {
        await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);
        f.Sending=async (session,packet)=>
        {
            if(session==a.Session&&packet.Class==1&&packet.Opcode==17)
                await f.Change(b,account=>account with {Selected=null,Phase=LocalEntryPhase.CharacterList});
        };
        Check.Equal("LocalChatForwarded",(await f.Send(a,3)).Outcome);
        Check.True(a.Session.Snapshot.Active);Check.Equal(0,f.Frames[b.Session].Count);
    }
    private static async Task Party()
    {
        await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2,1);var c=await f.Add(3);
        var leader=LocalPartyIdentity.Capture(a.Session,a.ChannelId)!;var member=LocalPartyIdentity.Capture(b.Session,b.ChannelId)!;
        Check.True((await f.World.InviteAsync(leader,member,7)).Accepted);Check.True((await f.World.AnswerAsync(member,leader.Character,true)).Accepted);
        a=a with {FindOnlinePeer=session=>f.Peers.SingleOrDefault(peer=>peer.Session.Id==session),
            OnlinePeers=()=>throw new InvalidOperationException("Party chat enumerated all connections")};
        foreach(byte kind in new byte[]{2,9})
        {f.Clear();await f.Send(a,kind);Check.Equal((ushort)12,f.Frames[b.Session].Single().Opcode);Check.Equal(0,f.Frames[c.Session].Count);}
        f.Clear();f.Hold=true;await f.Send(a,2);var guard=f.Pending.Single().Guard;Check.True(guard());
        await f.World.LeaveAsync(member);Check.True(!guard());
        Check.True((await f.World.InviteAsync(leader,member,7)).Accepted);
        Check.True((await f.World.AnswerAsync(member,leader.Character,true)).Accepted);
        Check.True(!guard(),"A rejoined member must not receive the prior membership's queued chat");
        a=f.Peers[0];
        var account=a.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        await f.Change(a,value=>value,run:LocalDungeonState.Empty with
            {Owner=account.OwnerGuid,Epoch=account.Epoch,CharacterId=account.Selected!.Id,Phase=LocalDungeonPhase.Ready,SharedPartyGeneration=Guid.NewGuid()});
        f.Hold=false;f.Clear();Check.Equal("LocalChatPrivateForwarded",(await f.Send(a,1,target:"玩家2")).Outcome);
        Check.Equal(0,f.Stores.Sum(store=>store.Writes));
        f.Clear();Check.Equal("LocalChatRejected",(await f.Send(a,11,slot:65)).Outcome);Check.Equal(0,f.Stores[0].Writes);
    }
    private static async Task CommitFailures()
    {
        await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);
        f.Stores[0].FailCommit=true;Check.Equal("LocalChatRejected",(await f.Send(a,11,slot:65)).Outcome);
        Check.Equal(3u,f.Stores[0].Assets.Items[0].Count);Check.Equal(0,f.Frames[b.Session].Count);Check.Equal(0,f.Stores[0].Writes);
        f.Clear();f.Stores[0].FailCommit=false;f.Stores[0].UnknownCommit=true;
        await Check.ThrowsAsync<IOException>(()=>f.Send(a,11,slot:65));Check.True(!a.Session.Snapshot.Active);
        Check.Equal(0,f.Frames[a.Session].Count);Check.Equal(0,f.Frames[b.Session].Count);
    }
    private static async Task Rejections()
    {
        await using var f=new Fixture();var a=await f.Add(1);var b=await f.Add(2);
        foreach(var test in new (byte Kind,uint Slot,string Text)[]{(6,0,"公会"),(0,0,"系统"),(11,65,""),(11,66,"错误物品"),(11,65536,"溢出槽位")})
        {f.Clear();await f.Send(a,test.Kind,test.Text,slot:test.Slot);Check.Bytes([0,0,0],f.Frames[a.Session][0].Body);Check.Equal(0,f.Frames[b.Session].Count);}
        var source=f.Stores[0].Assets.Items[0];
        var locked=f.Stores[0].Assets with {Items=f.Stores[0].Assets.Items.SetItem(0,source with {Attributes=source.Attributes with {Locked=true}})};
        Check.Throws<InvalidDataException>(()=>LocalChatRules.Consume(f.Stores[0].Account,locked,new(1,11,65,"消息"),new Templates()));
        var account=f.Stores[0].Account;var low=account.Selected! with {Level=49};
        Check.Throws<InvalidDataException>(()=>LocalChatRules.Consume(account with {Selected=low,Characters=[low]},f.Stores[0].Assets,new(1,11,65,"消息"),new Templates()));
        Check.Equal(0,f.Stores[0].Writes);
        await f.Change(a,account=>{var renamed=account.Selected! with {Name=new string('x',30)};return account with {Selected=renamed,Characters=[renamed]};});
        f.Clear();Check.Equal("LocalChatRejected",(await f.Send(a,11,slot:65)).Outcome);
        Check.True(a.Session.Snapshot.Active);Check.Equal(0,f.Stores[0].Writes);
        await f.Change(a,account=>account with {Phase=LocalEntryPhase.CharacterList,Selected=null});
        f.Clear();Check.Equal("LocalChatRejected",(await f.Send(a,3)).Outcome);
        Check.True(a.Session.Snapshot.Active);
    }
    private sealed class Sink : IDiagnosticSink
    {public ValueTask RecordAsync(FrameTrace trace,CancellationToken token)=>ValueTask.CompletedTask;}
    private sealed class Lifecycle : IConnectionLifecycle
    {
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            await context.Session.SubmitAsync(new ObserveFrameCommand("Boot"),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1,0,[1]),token);
        }
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }
    private sealed class Ping : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,8,0,[1]),token);return new("Ping");}
    }
    private static async Task Transport()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));var token=deadline.Token;
        await using var world=new LocalPartyWorld();int next=0;
        var routes=new LocalChatModule(world,linkedMegaphonesEnabled:true).Routes().Append(new(new(TransportKind.Game,PacketDirection.ClientToServer,1,8),new Ping()));
        var stores=new List<Store>();
        byte[] testKey=RandomNumberGenerator.GetBytes(32);
        await using var server=new TcpServer(new(){GamePort=0,ChannelPort=0,MaximumConnections=4},RouteRegistry.Foundation(routes,false),
            new Sink(),NullLogger.Instance,()=>
            {
                var store=new Store();stores.Add(store);ushort id=checked((ushort)Interlocked.Increment(ref next));
                return new GameSession(16,new LocalChatExecutor(store,store,new Templates(),new LocalPartyDungeonGuardExecutor(new Seed(store,id))));
            },new Lifecycle(),nativeChannelInformation:true,cloudAdmission:new CloudTunnelAdmission(testKey));
        await server.StartAsync(token);
        using var a=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        using var b=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        using var c=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try
        {
            foreach(var (socket,principal) in new[]{(a,"cloud:1"),(b,"cloud:2"),(c,"cloud:3")})
            {
                await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,token);
                using var stream=new NetworkStream(socket,ownsSocket:false);
                await stream.WriteAsync(CloudTunnelTicket.Create(testKey,principal,DateTimeOffset.UtcNow),token);
                byte[] accepted=new byte[Encoding.ASCII.GetByteCount(CloudTunnelTicket.Accepted)];
                await stream.ReadExactlyAsync(accepted,token);Check.Equal(CloudTunnelTicket.Accepted,Encoding.ASCII.GetString(accepted));
                Check.Equal((ushort)1,(await Read(socket)).Opcode);
            }
            await Send(a,17,Body(1,"玩家2"));Check.Equal((ushort)17,(await Read(a)).Opcode);
            Check.Equal((ushort)65,(await Read(a)).Opcode);Check.Equal((ushort)65,(await Read(b)).Opcode);
            await Send(c,8,[]);Check.Equal((ushort)8,(await Read(c)).Opcode);
            await Send(a,17,Body(38,"玩家2"));Check.Equal((ushort)17,(await Read(a)).Opcode);
            var echo=await Read(a);var incoming=await Read(b);Check.Equal((ushort)65,incoming.Opcode);
            Check.Bytes(LocalChatPackets.Private(38,0,"玩家1","消息","玩家2"),echo.Body);
            Check.Bytes(LocalChatPackets.Private(38,0,"玩家1","消息","玩家1"),incoming.Body);
            await Send(a,17,Body(3));Check.Equal((ushort)17,(await Read(a)).Opcode);
            foreach(var socket in new[]{a,b,c})Check.Equal((ushort)12,(await Read(socket)).Opcode);
            await Send(a,17,Body(11,slot:65),3);Check.Equal((ushort)17,(await Read(a)).Opcode);
            Check.Equal((ushort)118,(await Read(a)).Opcode);var updatedSlot=await Read(a);Check.Equal((ushort)14,updatedSlot.Opcode);
            Check.Bytes(LocalAssetsModule.ConsumableSlotPacket(stores[0].Assets,65),updatedSlot.Body);
            foreach(var socket in new[]{b,c})Check.Equal((ushort)118,(await Read(socket)).Opcode);
            Check.Equal(1,stores[0].Writes);Check.Equal(2u,stores[0].Assets.Items.Single(item=>item.Slot==65).Count);
            await Send(a,17,Body(11,slot:65),3);Check.Equal((ushort)17,(await Read(a)).Opcode);
            await Send(a,8,[]);Check.Equal((ushort)8,(await Read(a)).Opcode);
            foreach(var socket in new[]{b,c}){await Send(socket,8,[]);Check.Equal((ushort)8,(await Read(socket)).Opcode);}
            Check.Equal(1,stores[0].Writes);
            byte[] links=[1,..new byte[206]];
            byte[] linkedBody=[..Body(61,slot:68,message:"\u007f\u007f[测试物品]\u007f"),..links];
            await Send(a,416,linkedBody,4);
            var ack=await Read(a);Check.Equal((ushort)416,ack.Opcode);Check.Bytes([1],ack.Body);
            var notice=await Read(a);Check.Equal((ushort)358,notice.Opcode);
            Check.Equal((ushort)14,(await Read(a)).Opcode);
            foreach(var socket in new[]{b,c})
            {
                var receive=LauncherCompatibility.ReceiveView(await Read(socket));
                Check.Equal((ushort)358,receive.NativeOpcode);Check.Bytes(notice.Body,receive.Body);
            }
            await Send(a,416,linkedBody,4);Check.Bytes([1],(await Read(a)).Body);
            foreach(var socket in new[]{a,b,c}){await Send(socket,8,[]);Check.Equal((ushort)8,(await Read(socket)).Opcode);}
            Check.Equal(2,stores[0].Writes);Check.Equal(2u,stores[0].Assets.Items.Single(item=>item.Slot==68).Count);
        }
        finally{a.Dispose();b.Dispose();c.Dispose();await server.StopAsync();}
        Check.Equal(0,server.ActiveConnections);Check.Equal(4,server.AvailableConnectionSlots);
        byte[] Body(byte kind,string? name=null,uint slot=0,string message="消息")
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);var encoding=Encoding.GetEncoding(54936);
            var writer=new PacketWriter().U8(kind).U16(65535).U32(slot).Block(encoding.GetBytes(message));
            if(LocalChatPackets.NamesTarget(kind))writer.Block(encoding.GetBytes(name!)).U8(1);
            return writer.Bytes();
        }
        async Task Send(Socket socket,ushort opcode,byte[] body,ushort sequence=1)
        {
            var frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body);int at=0;
            while(at<frame.Length){int sent=await socket.SendAsync(frame.AsMemory(at),SocketFlags.None,token);if(sent==0)throw new EndOfStreamException();at+=sent;}
        }
        async Task<WirePacket> Read(Socket socket)
        {
            byte[] header=new byte[16];await Exact(header);int length=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(3));
            if(length is <16 or >1048576)throw new InvalidDataException("Invalid chat frame length");
            byte[] frame=new byte[length];header.CopyTo(frame,0);await Exact(frame.AsMemory(16));
            return PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
            async Task Exact(Memory<byte> bytes)
            {int at=0;while(at<bytes.Length){int size=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,token);if(size==0)throw new EndOfStreamException();at+=size;}}
        }
    }
    private static async Task SpecialLobbyChat(int channelId,bool areaOnly=false)
    {
        var definition=LocalSpecialChannelRules.Find(channelId)!;
        await using var f=new Fixture();
        var a=await f.Add(1,definition.LobbyArea,channelId);
        var b=await f.Add(2,definition.LobbyArea,channelId);
        var c=await f.Add(3,0,channelId);
        foreach(var (peer,area) in new[]{(a,(ushort)definition.LobbyArea),(b,(ushort)definition.LobbyArea),(c,(ushort)0)})
        {
            await f.Change(peer,account=>
            {
                var actor=account.Selected! with {Level=100,Gameplay=account.Selected.Gameplay with
                    {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.SetItem(definition.RequiredQuest,1)}}};
                return account with {Phase=LocalEntryPhase.Selected,Selected=actor,Characters=[actor]};
            },new(LocalChannelKind.SpecialLobby,true,new(definition.Town,area,500,330,5))
                {SpecialChannelId=definition.Id,SelectionGeneration=5});
        }
        f.Clear();Check.Equal("LocalChatForwarded",(await f.Send(a,3,"我组不了你啊")).Outcome);
        Check.Equal(2,f.Frames[a.Session].Count);Check.Equal((ushort)12,f.Frames[a.Session][1].Opcode);
        Check.Equal(1,f.Frames[b.Session].Count);Check.Equal((ushort)12,f.Frames[b.Session][0].Opcode);
        Check.Equal(0,f.Frames[c.Session].Count);

        if(areaOnly)return;

        var leader=LocalPartyIdentity.Capture(a.Session,a.ChannelId)!;
        var member=LocalPartyIdentity.Capture(b.Session,b.ChannelId)!;
        Check.True((await f.World.SetAsync(leader,LocalPartyPreferences.Default with {SemiRaidType=8,SemiRaidMode=0,Difficulty=5})).Accepted);
        Check.True((await f.World.InviteAsync(leader,member,9)).Accepted);
        Check.True((await f.World.AnswerAsync(member,leader.Character,true)).Accepted);
        f.Clear();Check.Equal("LocalChatForwarded",(await f.Send(a,2,"进队啦")).Outcome);
        Check.Equal(1,f.Frames[b.Session].Count);Check.Equal(0,f.Frames[c.Session].Count);

        f.Clear();Check.Equal("LocalChatPrivateForwarded",(await f.Send(a,1,"私聊",target:"玩家2")).Outcome);
        Check.Equal(1,f.Frames[b.Session].Count);

        f.Clear();Check.Equal("LocalChatRejected",(await f.Send(a,11,"喇叭",slot:65)).Outcome);
        Check.Equal(0,f.Stores[0].Writes);

        var channel=a.Session.Snapshot.Get<LocalChannelState>()!;
        await f.Change(a,account=>account,channel with {PendingPlacement=true});
        f.Clear();Check.Equal("LocalChatRejected",(await f.Send(a,3,"未落位")).Outcome);
        await f.Change(a,account=>account,channel,run:LocalDungeonState.Empty with
            {Owner=a.Session.Id,Epoch=1,CharacterId=1,Phase=LocalDungeonPhase.Loading});
        f.Clear();Check.Equal("LocalChatRejected",(await f.Send(a,3,"加载中")).Outcome);
    }
}
