using Serve100.Protocol;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using System.Collections.Immutable;
using System.Text;

namespace Serve100.Tests;

internal static partial class SpecialChannelTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN hotkeys restore after scene and first ready across all 32 channels",HotkeysAllChannels);
        yield return ("110CN hotkeys isolate characters and follow C198 across lobby reconnects",HotkeysSwitchCharacters);
        yield return ("Raid lobby first synchronization restores saved inventory gold skills and quests once",RaidHostProjection);
        yield return ("Special channel native login type69 retains fixed login layout",LoginBytes);
        yield return ("Special channel catalog and listeners share native identities",Catalog);
        yield return ("Special lobby keeps movement transient and rejects combat area and missing eligibility",Owner);
        yield return ("Special lobby host sends native identity and complete first scene without PvP room notices",HostProjection);
        yield return ("Special lobby native NPC transfer rejects through C36 and preserves the current owner",NpcTransferRejected);
        yield return ("Channel script displays dungeon names while directory retains native numeric routing keys",DisplayNames);
    }

    private static async Task NpcTransferRejected()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var character=TownRouteCatalogTests.Character(100) with {Town=76,Area=0,X=1863,Y=295};
        character=character with {Gameplay=character.Gameplay with {Initialized=true}};
        var store=new Boundary(character);var routes=new Routes(67,1);
        await using var owner=new GameSession(8,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates(),routes));
        await owner.SubmitAsync(new LocalLoginCommand(LocalChannelKind.SpecialLobby,SpecialChannelId:54),timeout.Token);
        await owner.SubmitAsync(new LocalListCommand(),timeout.Token);
        await owner.SubmitAsync(new LocalSelectCommand(0),timeout.Token);
        await owner.SubmitAsync(new LocalTownSyncCommand(),timeout.Token);
        await owner.SubmitAsync(new LocalTownSyncCommand(),timeout.Token);
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;var channel=owner.Snapshot.Get<LocalChannelState>()!;
        Check.Equal(new LocalTownPoint(67,0,474,234,5),channel.Position!);
        int saves=store.Saves;var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){ChannelId=54};
        using var module=new LocalEntryModule(store,[],()=>10054);
        // Observed run a733..., C36 sequence44. Native NPC400000025 asks
        // to leave67/0 for39/0; special lobbies currently permit only roads.
        byte[] body=Convert.FromHexString("27000000004F01C300054300000000001984D71700");
        Check.Equal(400000025U,LocalEntryPackets.ReadTownChangeRequest(body).CanonicalTargetNpcId);
        var result=await Dispatch(body,44);
        Check.Equal("LocalEntryRejected",result.Outcome);Check.Equal(1,frames.Count);
        Check.Equal((ushort)36,frames[0].Opcode);Check.Equal((ushort)44,frames[0].Sequence);
        Check.Bytes(Convert.FromHexString("0000002700000000"),frames[0].Body);
        Check.Equal(account,owner.Snapshot.Get<LocalAccountSnapshot>()!);
        Check.Equal(channel,owner.Snapshot.Get<LocalChannelState>()!);Check.Equal(saves,store.Saves);
        frames.Clear();await Dispatch(Convert.FromHexString("430000000164002C01054300000000000000000000"),45);
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{23,24}));
        Check.Equal(new LocalTownPoint(67,1,100,300,5),owner.Snapshot.Get<LocalChannelState>()!.Position!);
        Check.Equal(account,owner.Snapshot.Get<LocalAccountSnapshot>()!);Check.Equal(saves,store.Saves);
        async Task<RouteResult> Dispatch(byte[] request,ushort sequence)
        {
            var frame=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,36,sequence,request),TransportKind.Game,PacketDirection.ClientToServer);
            return await module.Routes().Single(route=>route.Key.Transport==TransportKind.Game&&route.Key.Opcode==36).Value.HandleAsync(frame,context,timeout.Token);
        }
    }

    private static async Task DisplayNames()
    {
        const string script="[server]\n0\n19 `#ch.19` 22 `[town]` 0 0 0 0 0 1 100\n501 `free` 13 `[pvp]` 0 0 0 0 0 50 100\n252 `rank` 8 `[pvp]` 0 0 0 0 0 50 100\n[/server]\n";
        var catalog=LocalChannelCatalog.Parse(script,true,true);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string published=Encoding.GetEncoding(54936).GetString(catalog.ChannelScript);
        Check.True(published.Contains("69 `未央幻境` 69",StringComparison.Ordinal),"The native channel caption reads the script label, independently of the directory routing key");
        Check.True(catalog.ChannelScript.AsSpan().IndexOf(Convert.FromHexString("36392060CEB4D1EBBBC3BEB360203639"))>=0,"Channel script must contain native Chinese bytes, not UTF-8");
        byte[] directory=catalog.Directory(id=>10000+id);
        int index=catalog.Entries.ToList().FindIndex(row=>row.Id==69);
        Check.Bytes(Convert.FromHexString("2363682E36390000000000000000000000000000"),directory.AsSpan(12+index*48,20).ToArray());
        Check.Equal(10069u,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(12+index*48+44,4)));
        foreach(var entry in catalog.Entries)
        {
            Check.True(published.Contains($"{entry.Id} `{entry.Name}` {entry.Type}",StringComparison.Ordinal));
            int row=catalog.Entries.ToList().IndexOf(entry);
            Check.Equal("#ch."+entry.Id,Encoding.ASCII.GetString(directory,12+row*48,20).TrimEnd('\0'));
        }
        byte[] material=new byte[334];
        byte[] information=LocalChannelInformationPackets.Create(69,1800000000,material,"未央幻境");
        Check.Bytes(Convert.FromHexString("2208CEB4D1EBBBC3BEB3"),information.AsSpan(343,10).ToArray());
        Check.Equal(69UL,LocalEntryTests.ReadClock(information,out _)[8]);
        foreach(string invalid in new[]{"", "bad\0name","bad\nname",new string('界',10),new string('x',20),"\ud800"})
        {
            Check.Throws<ProtocolException>(()=>LocalChannelInformationPackets.Create(69,1800000000,material,invalid));
        }
        foreach(bool cached in new[]{false,true})
        {
            var store=new Boundary(TownRouteCatalogTests.Character(100));
            await using var owner=new GameSession(8,new ChannelEntryExecutor(new FoundationExecutor()));
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(frame,_)=>{frames.Add(PacketCodec.Decode(frame,TransportKind.Channel,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            using var module=new LocalEntryModule(store,catalog.ChannelScript,()=>10019,catalog,id=>10000+id);
            await Dispatch(11,new byte[32]);
            string key=Encoding.ASCII.GetString(frames.Single().Body,4,32).TrimEnd('\0');
            if(!cached)
            {
                await Dispatch(9,[]);
                string labels=Encoding.GetEncoding(54936).GetString(ChannelProtection.Unprotect(frames.Last().Body,key)).TrimEnd('\0');
                Check.Equal(published,labels);
                Check.True(labels.Contains("69 `未央幻境` 69",StringComparison.Ordinal));
            }
            await Dispatch(17,new byte[24]);
            byte[] directoryReply=ChannelProtection.Unprotect(frames.Last().Body,key);
            Check.Bytes(directory,directoryReply[..directory.Length]);
            Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(cached?new ushort[]{12,18}:new ushort[]{12,10,18}));
            async Task Dispatch(byte opcode,byte[] body)
            {
                var request=PacketCodec.Decode(PacketCodec.EncodeChannel(PacketDirection.ClientToServer,opcode,body),TransportKind.Channel,PacketDirection.ClientToServer);
                await module.Routes().Single(route=>route.Key.Transport==TransportKind.Channel&&route.Key.Opcode==opcode).Value.HandleAsync(request,context,default);
            }
        }
    }

    private static async Task HostProjection()
    {
        const string script="[server]\n0\n19 `normal` 22 `[town]` 0 0 0 0 0 1 100\n501 `free` 13 `[pvp]` 0 0 0 0 0 50 100\n252 `rank` 8 `[pvp]` 0 0 0 0 0 50 100\n[/server]\n";
        var catalog=LocalChannelCatalog.Parse(script,true,true);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        foreach(var definition in LocalSpecialChannelRules.Channels)
        foreach(ushort first in new ushort[]{120,143})
        {
            var character=TownRouteCatalogTests.Character(100,definition.RequiredQuest);
            character=character with {Gameplay=character.Gameplay with {Initialized=true}};
            var store=new Boundary(character);
            var routes=new LocalFateTownRoutes(new Routes(definition.Town,definition.LobbyArea,definition.Id==69?(byte)2:null),new ActivityCatalog());
            await using var owner=new GameSession(8,new LocalMailboxPresentationExecutor(new LocalSpecialAssetsExecutor(store,new LocalAssetsExecutor(store,
                new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates(),routes)))));
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(frame,_)=>{frames.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask)
                {ChannelId=definition.Id,NativeChannelInformation=true,NativePartyNotices=true};
            using var module=new LocalEntryModule(store,catalog.ChannelScript,()=>10019,catalog,id=>10000+id);
            var handlers=LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes(module.Routes())).ToArray();
            await module.OpenedAsync(TransportKind.Game,context,timeout.Token);
            await Dispatch(1,[0]);
            Check.Equal(definition.Type,frames.Single(p=>p.Class==1&&p.Opcode==1).Body[3]);
            var notification=frames.Single(p=>p.Class==0&&p.Opcode==1).Body;
            Check.Equal((byte)0x22,notification[343]);
            Check.Equal(definition.Name,Encoding.GetEncoding(54936).GetString(notification,345,notification[344]));
            Check.Equal(LocalChannelKind.SpecialLobby,owner.Snapshot.Get<LocalChannelState>()!.Kind);
            await owner.SubmitAsync(new LocalListCommand(),timeout.Token);
            await Dispatch(4,[0,0]);
            Check.Equal(LocalAssetsStatus.Rejected,((LocalAssetsOutcome)(await owner.SubmitAsync(new LocalAssetsReadCommand(),timeout.Token)).Outcome!).Result);
            frames.Clear();await Dispatch(first,first==143?Convert.FromHexString("002400000001"):[]);
            var town=frames.Single(p=>p.Class==0&&p.Opcode==24);
            Check.Equal((byte)definition.Town,town.Body[0]);Check.Equal((byte)0,town.Body[1]);
            Check.True(frames.Any(p=>p.Class==0&&p.Opcode==120));
            Check.True(!frames.Any(p=>p.Opcode==41||p.Opcode==9));
            Check.Equal(2,frames.Count(p=>p.Class==0&&p.Opcode==2));
            var bag=frames.SingleOrDefault(p=>p.Class==0&&p.Opcode==13&&p.Body[0]==0);
            Check.True(bag is not null,"Special lobby must restore ordinary bag and gold on first scene");
            Check.Equal(123456U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bag!.Body.AsSpan(11,4)));
            Check.Equal(3,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(3,2)));
            Check.Equal(1001U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bag.Body.AsSpan(313,4)));
            Check.True(frames.Any(p=>p.Class==0&&p.Opcode==13&&p.Body[0]==1),"Avatar inventory must be synchronized");
            Check.True(frames.Any(p=>p.Class==0&&p.Opcode==13&&p.Body[0]==7),"Pet inventory must be synchronized");
            Check.True(frames.Any(p=>p.Class==0&&p.Opcode==105));
            Check.Equal(LocalEntryPhase.Selected,store.Current.Phase);
            int saves=store.Saves,reads=store.AssetReads;
            frames.Clear();await Dispatch(120,[]);
            Check.True(!frames.Any(p=>p.Opcode==24));
            Check.True(!frames.Any(p=>p.Class==0&&p.Opcode==13),"Repeated synchronization must not reset the bag");
            Check.Equal(reads,store.AssetReads);Check.Equal(saves,store.Saves);
            Check.Equal(LocalAssetsStatus.Rejected,((LocalAssetsOutcome)(await owner.SubmitAsync(new LocalSharedMaterialImportCommand(),timeout.Token)).Outcome!).Result);
            Check.Equal(LocalAssetsStatus.Rejected,((LocalAssetsOutcome)(await owner.SubmitAsync(new LocalInventoryExpiryCommand(),timeout.Token)).Outcome!).Result);
            store.LeaseLost=true;
            Check.Equal(LocalAssetsStatus.LeaseLost,((LocalAssetsOutcome)(await owner.SubmitAsync(new LocalAssetsReadCommand(),timeout.Token)).Outcome!).Result);
            store.LeaseLost=false;
            if(definition.Id==72)
            {
                var channel=owner.Snapshot.Get<LocalChannelState>()!;
                frames.Clear();
                await Dispatch(623,Convert.FromHexString("FFFF0000058700030000000000"));
                Check.Equal(channel,owner.Snapshot.Get<LocalChannelState>()!);
                Check.Equal(0,frames.Count);
                // The body is structurally valid. The owner ignores the invalid
                // state/parameter pair without disconnecting or moving the player.
                await Dispatch(623,Convert.FromHexString("F4014A01058700030100000000"));
                Check.Equal(channel,owner.Snapshot.Get<LocalChannelState>()!);
                Check.Equal(0,frames.Count);
                Check.Equal(saves,store.Saves);
                // A non-zero reserved trailer is still a protocol error.
                await Check.ThrowsAsync<ProtocolException>(()=>Dispatch(623,Convert.FromHexString("F4014A01058700030000010000")));
                await Dispatch(623,Convert.FromHexString("F4014A01058700030000000000"));
                Check.Equal(channel.Position! with {X=500,Y=330},owner.Snapshot.Get<LocalChannelState>()!.Position!);
            }
            if(definition.Id==69)
            {
                await Dispatch(36,Convert.FromHexString("7E0000000164002C01057E00000000000000000000"));
                frames.Clear();
                await Dispatch(36,Convert.FromHexString("7E0000000264002C01057E00000001000000000000"));
                Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{23,24}));
                Check.Equal((byte)2,frames.Single(p=>p.Opcode==24).Body[1]);
                Check.Equal(new LocalTownPoint(126,2,100,300,5),owner.Snapshot.Get<LocalChannelState>()!.Position!);
                Check.Equal(LocalEntryPhase.Selected,store.Current.Phase);
                Check.Equal(character.Town,store.Current.Selected!.Town);
                frames.Clear();await Dispatch(120,[]);
                Check.True(!frames.Any(p=>p.Opcode==24));
                Check.Equal((ushort)2,owner.Snapshot.Get<LocalChannelState>()!.Position!.Area);
            }
            async Task Dispatch(ushort opcode,byte[] body)
            {
                var frame=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,1,body),TransportKind.Game,PacketDirection.ClientToServer);
                await handlers.Single(route=>route.Key.Transport==TransportKind.Game&&route.Key.Opcode==opcode).Value.HandleAsync(frame,context,timeout.Token);
            }
        }
    }

    private static async Task RaidHostProjection()
    {
        var raids=new RaidRecruitTcpTests.Catalog();
        var quests=new LocalGameplayRulesTests.QuestCatalog();
        foreach(var raid in raids.Lobbies)
        foreach(ushort first in new ushort[]{120,143})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var actor=TownRouteCatalogTests.Character(100,raid.RequiredQuest);
            actor=actor with {Gameplay=actor.Gameplay with {Initialized=true,Skills=[new(10,1,8)],
                Progression=actor.Gameplay.Progression with {Hp=1,Mp=1},
                Tutorial=new(777,new('A',64),new(38,1,450,234,5),true)}};
            var store=new Boundary(actor);
            var entry=new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates(),new Routes(raid.RecruitingPoint.Town,1),raids:raids);
            var skills=new LocalSkillsExecutor(store,new LocalGameplayRulesTests.SlotSkillsCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),entry);
            await using var owner=new GameSession(8,new LocalMailboxPresentationExecutor(new LocalSpecialAssetsExecutor(store,
                new LocalAssetsExecutor(store,new LocalRaidExecutor(store,raids,skills)))));
            using var module=new LocalEntryModule(store,[],()=>10019);
            var handlers=LocalSkillsModule.Routes(new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync)
                .Routes(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes(module.Routes())))).Select(LocalGoldExpansionModule.WithState).ToArray();
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){ChannelId=raid.ChannelType};
            var kind=raid.RaidType switch {3=>LocalChannelKind.Prey,6=>LocalChannelKind.Siroco,_=>LocalChannelKind.Ozma};
            await owner.SubmitAsync(new LocalLoginCommand(kind),deadline.Token);
            await owner.SubmitAsync(new LocalListCommand(),deadline.Token);
            await owner.SubmitAsync(new LocalSelectCommand(0),deadline.Token);
            if(raid.RaidType==6)
            {
                var channel=owner.Snapshot.Get<LocalChannelState>()!;
                await Dispatch(623,Convert.FromHexString("F4014A01058700030000000000"));
                Check.Equal(channel,owner.Snapshot.Get<LocalChannelState>()!);
                Check.Equal(0,frames.Count);
            }
            await Dispatch(first,first==143?Convert.FromHexString("002400000001"):[]);
            var bag=frames.SingleOrDefault(p=>p.Class==0&&p.Opcode==13&&p.Body[0]==0);
            Check.True(bag is not null,$"Raid channel {raid.ChannelType}, C{first}: missing initial bag");
            Check.Equal(123456U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bag!.Body.AsSpan(11)));
            Check.Equal(1001U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bag.Body.AsSpan(313)));
            Check.True(frames.Any(p=>p.Opcode==13&&p.Body[0]==1)&&frames.Any(p=>p.Opcode==13&&p.Body[0]==7));
            Check.Bytes(LocalSkillsModule.SkillsBody(actor),frames.Single(p=>p.Class==0&&p.Opcode==19).Body);
            Check.Bytes(LocalQuestsPackets.Cleared(actor.Gameplay.Quests.Cleared),frames.Single(p=>p.Opcode==356).Body);
            Check.True(frames.Any(p=>p.Opcode==LocalGoldExpansionPackets.StateOpcode));
            frames.Clear();
            await Dispatch(120,[]);
            Check.Equal(LocalEntryPhase.TownReady,store.Current.Phase);
            Check.True(!frames.Any(p=>p.Class==0&&p.Opcode is 13 or 19 or 356));
            Check.Equal(actor.Revision,store.Current.Selected!.Revision);
            async Task Dispatch(ushort opcode,byte[] body)
            {
                var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,1,body),
                    TransportKind.Game,PacketDirection.ClientToServer);
                await handlers.Single(r=>r.Key.Transport==TransportKind.Game&&r.Key.Opcode==opcode).Value.HandleAsync(packet,context,deadline.Token);
            }
        }
    }

    private static Task LoginBytes()
    {
        var baseline=LocalEntryPackets.Login(10019);
        var special=LocalEntryPackets.Login(10069,69);
        Check.Equal(baseline.Length,special.Length);
        Check.Equal((byte)69,special[3]);
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Login(10200,200));
        return Task.CompletedTask;
    }

    private static Task Catalog()
    {
        Check.Equal((ushort)67,LocalSpecialChannelRules.Find(54)!.Town);
        Check.Equal((ushort)124,LocalSpecialChannelRules.Find(66)!.Town);
        const string source="[server]\n0\n19 `normal` 22 `[town]` 0 0 0 0 0 1 100\n501 `free` 13 `[pvp]` 0 0 0 0 0 50 100\n252 `rank` 8 `[pvp]` 0 0 0 0 0 50 100\n[/server]\n";
        var catalog=LocalChannelCatalog.Parse(source,true,true);
        var options=new ServerOptions();options.ConfigureLocalGameChannels(true);
        Check.Equal(18,catalog.Entries.Count);Check.Equal(17,options.AdditionalGameChannels.Count);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Check.Bytes(catalog.ChannelScript,LocalChannelCatalog.Parse(Encoding.GetEncoding(54936).GetString(catalog.ChannelScript),true,true).ChannelScript);
        foreach(var profile in LocalSpecialChannelRules.Channels)
        {
            Check.True(catalog.Entries.Any(c=>c.Id==profile.Id&&c.Type==profile.Type));
            Check.Equal(profile.Port,options.AdditionalGameChannels[profile.Id]);
            Check.Equal(profile.Type,LocalEntryPackets.Login((uint)profile.Port,profile.Type)[3]);
            Check.True(Encoding.GetEncoding(54936).GetString(catalog.ChannelScript).Contains($"{profile.Id} `{profile.Name}` {profile.Type} `[town]` 0 0 0 0 0 {profile.MinimumLevel} 100",StringComparison.Ordinal));
        }
        return Task.CompletedTask;
    }

    private static async Task Owner()
    {
        foreach(var definition in LocalSpecialChannelRules.Channels)
        {
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
            var character=new LocalCharacter(7,0,"LOBBY",0,100,1,12,template.Stats,8,2,345,456,3,0,template.SourceHash,
                RoomReturnPoint:new(2,1,123,234,7))
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
                    {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(definition.RequiredQuest,1)}}};
            var store=new Boundary(character);
            var routes=new LocalFateTownRoutes(new Routes(definition.Town,definition.LobbyArea,definition.Id==69?(byte)2:null),new ActivityCatalog());
            await using var owner=new GameSession(8,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates(),routes));
            await Status(new LocalLoginCommand(LocalChannelKind.SpecialLobby,SpecialChannelId:definition.Id),LocalEntryStatus.LoggedIn);
            await Status(new LocalListCommand(),LocalEntryStatus.List);
            await Status(new LocalSelectCommand(0),LocalEntryStatus.Selected);
            int saves=store.Saves;
            await Status(new LocalTownSyncCommand(),LocalEntryStatus.SpecialLobbyLoading);
            await Status(new LocalTownSyncCommand(),LocalEntryStatus.SpecialLobbyReady);
            await Status(new LocalPositionCommand(0,0,5),LocalEntryStatus.SpecialLobbyArrival);
            Check.Equal(new LocalTownPoint(definition.Town,0,474,234,5),owner.Snapshot.Get<LocalChannelState>()!.Position!);
            await Status(new LocalPositionCommand(500,250,5),LocalEntryStatus.SpecialLobbyMovement);
            var change=new LocalTownChangeCommand(definition.Town,definition.LobbyArea,600,300,5,definition.Town,0);
            await Status(change,LocalEntryStatus.SpecialLobbyAreaChanged);
            await Status(change,LocalEntryStatus.SpecialLobbyAreaChanged);
            if(definition.Id==69)
            {
                var entrance=change with {Area=2,PreviousArea=definition.LobbyArea};
                await Status(entrance with {PreviousArea=0},LocalEntryStatus.Invalid);
                await Status(entrance,LocalEntryStatus.SpecialLobbyAreaChanged);
                await Status(entrance,LocalEntryStatus.SpecialLobbyAreaChanged);
                await Status(new LocalPositionCommand(700,300,5),LocalEntryStatus.SpecialLobbyMovement);
                await Status(new LocalTownSyncCommand(),LocalEntryStatus.SpecialLobbyReady);
                Check.Equal(new LocalTownPoint(126,2,700,300,5),owner.Snapshot.Get<LocalChannelState>()!.Position!);
                await Status(change with {PreviousArea=2},LocalEntryStatus.SpecialLobbyAreaChanged);
                await Status(change with {Area=3},LocalEntryStatus.Invalid);
            }
            else await Status(change with {Area=2},LocalEntryStatus.Invalid);
            await Status(change with {Town=8},LocalEntryStatus.Invalid);
            await Status(change with {PreviousTown=8},LocalEntryStatus.Invalid);
            await Status(new LocalPositionCommand(32000,250,5),LocalEntryStatus.Invalid);
            await Status(new LocalRoomReturnCommand(),LocalEntryStatus.InvalidPhase);
            Check.Equal(saves,store.Saves);Check.Equal(character,store.Current.Selected!);
            Check.Equal(LocalEntryPhase.Selected,store.Current.Phase);
            var channel=owner.Snapshot.Get<LocalChannelState>()!;
            Check.Equal(new LocalTownPoint(definition.Town,definition.LobbyArea,600,300,5),channel.Position!);
            Check.True(LocalSpecialChannelRules.Entry(channel,character with {Level=(byte)(definition.MinimumLevel-1)},routes) is null);
            if(definition.RequiredQuest!=0)Check.True(LocalSpecialChannelRules.Entry(channel,character with
                {Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty}},routes) is null);
            store.LeaseLost=true;
            await Status(new LocalPositionCommand(500,250,5),LocalEntryStatus.LeaseLost);
            Check.Equal(channel,owner.Snapshot.Get<LocalChannelState>()!);
            store.LeaseLost=false;
            await Status(new LocalReturnCommand(),LocalEntryStatus.Returned);
            Check.Equal(character,store.Current.Characters.Single());
            Check.True(owner.Snapshot.Get<LocalChannelState>() is {Ready:false,Position:null});

            async Task Status(SessionCommand command,LocalEntryStatus expected)
                =>Check.Equal(expected,((LocalEntryOutcome)(await owner.SubmitAsync(command)).Outcome!).Status);
        }
    }

    private sealed class ActivityCatalog : ILocalFateCatalog
    {public LocalFateDefinition? Definition {get;}=FateRulesTests.Definition();}

    private sealed class Routes(ushort town,byte lobbyArea,byte? entranceArea=null):ILocalTownRoutes
    {
        public bool IsRoom(ushort value,ushort area)=>false;
        public LocalTownPoint? ChannelEntry(ushort value,LocalCharacter character)=>value==town?new(town,0,474,234,5):null;
        public bool AllowsPosition(ushort value,ushort area,byte level,ushort x,ushort y)=>value==town&&(area==0||area==lobbyArea||area==entranceArea)&&x<2000&&y<600;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>from.Town==town&&to.Town==town&&from.Area!=to.Area
            &&(entranceArea is null||Math.Abs(from.Area-to.Area)==1)&&AllowsPosition(to.Town,to.Area,level,to.X,to.Y);
        public LocalTownPoint? RoomExit(ushort value,ushort area,byte level)=>null;
    }

    private sealed class Boundary(LocalCharacter character):ILocalEntryStore,ILocalAssetsStore
    {
        public Boundary(LocalCharacter first,LocalCharacter second):this(first)
            =>Current=Current with {Characters=[first,second]};
        public LocalAccountSnapshot Current {get;private set;}=new("local",Guid.Empty,0,LocalEntryPhase.Exited,[character],null);
        public int Saves {get;private set;}
        public bool LeaseLost {get;set;}
        public int AssetReads {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {
            if(LeaseLost||Current.OwnerGuid!=expected.OwnerGuid||Current.Epoch!=expected.Epoch)throw new LocalEntryLeaseException();
            AssetReads++;
            var template=new LocalItemTemplate(1001,LocalItemKind.Stackable,57,104,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
            return Task.FromResult(new LocalAssetsSnapshot(expected.OwnerGuid,expected.Epoch,expected.Selected!.Id,expected.Selected.Revision,[])
                {Gold=123456,Items=[new(Guid.Parse("AC0DAB6A-A69E-4A10-B798-DF454EC8DA10"),template,9,0,57,new(0,0),ImmutableArray.CreateRange(new byte[119]),[])]});
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>throw new InvalidOperationException("Lobby projection must not write assets");
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {if(LeaseLost||Current.OwnerGuid!=owner||Current.Epoch!=epoch)throw new LocalEntryLeaseException();return Task.FromResult(Current);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)
            =>ValueTask.FromResult<IPreparedLocalEntryWrite>(new Write(this,Current with {OwnerGuid=owner,Epoch=Current.Epoch+1,Phase=LocalEntryPhase.Authenticated}));
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)
        {Saves++;return ValueTask.FromResult<IPreparedLocalEntryWrite>(new Write(this,next));}
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
        private sealed class Write(Boundary store,LocalAccountSnapshot next):IPreparedLocalEntryWrite
        {public LocalAccountSnapshot Proposed=>next;public void Commit()=>store.Current=next;public void Dispose(){}}
    }
}
