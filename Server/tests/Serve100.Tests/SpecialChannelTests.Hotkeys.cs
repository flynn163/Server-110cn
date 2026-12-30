using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialChannelTests
{
    private sealed class HotkeyRaids : ILocalRaidLobbyCatalog
    {
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies { get; } =
        [
            new(0,23,100,12829,new(19,1,820,200,5),new(19,2,900,260,5),767,768,1,4,false,false,new('A',64)),
            new(1,32,86,2903,new(32,3,820,200,5),new(32,4,900,260,5),767,768,1,4,false,false,new('A',64)),
            new(2,45,90,8672,new(57,1,820,200,5),new(57,2,900,260,5),767,768,1,4,false,false,new('A',64)),
            .. new RaidRecruitTcpTests.Catalog().Lobbies
        ];
        public LocalRaidLobbyDefinition? Get(byte type)=>Lobbies.FirstOrDefault(row=>row.RaidType==type);
    }

    private static LocalChannelCatalog HotkeyChannels()=>LocalChannelCatalog.Parse(
        "[server]\n0\n19 `normal` 22 `[town]` 0 0 0 0 0 1 100\n501 `free` 13 `[pvp]` 0 0 0 0 0 50 100\n252 `rank` 8 `[pvp]` 0 0 0 0 0 50 100\n[/server]\n",
        includeOculus:true,includeSpecialLobbies:true,includeRaids:true,includeClient110:true);

    private static LocalCharacter HotkeyCharacter()
    {
        var actor=TownRouteCatalogTests.Character(100,12167,12829,2903,8672,8935,12312,12361,12392,12422);
        return actor with {Gameplay=actor.Gameplay with
        {
            Initialized=true,Skills=[new(10,1,8)],
            Progression=new LocalProgressionState(0,200,0,0,156,156,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow),100,80),
            Tutorial=new(777,new('A',64),new(38,1,450,234,5),true)
        }};
    }

    private sealed class HotkeySession : IAsyncDisposable
    {
        private readonly LocalEntryModule _module;
        private readonly RouteContext _context;
        private readonly CancellationToken _token;
        private readonly List<WirePacket> _frames=[];
        private ushort _sequence;

        public HotkeySession(LocalEntryModule module,Boundary store,int id,CancellationToken token)
        {
            _module=module;
            _token=token;
            var raids=new HotkeyRaids();
            var raid=raids.Lobbies.FirstOrDefault(r=>r.ChannelType==id||id==68&&r.RaidType==6||id==78&&r.RaidType==7);
            var lobby=LocalSpecialChannelRules.Find(id);
            var routes=new Routes(raid?.RecruitingPoint.Town??lobby?.Town??38,
                checked((byte)(raid?.RecruitingPoint.Area??lobby?.LobbyArea??1)));
            var entry=new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates(),routes,
                oculus:new OculusPartyTests.Catalog(),raids:raids);
            var owner=new GameSession(16,new LocalRaidExecutor(store,raids,entry));
            _context=new RouteContext(owner,(raw,_)=>{
                _frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask)
            {ChannelId=id,NativeChannelInformation=true,Client110Bridge=true,SkillCatalog=new LocalGameplayRulesTests.SlotSkillsCatalog()};
        }

        public async Task Login(byte? accountKey)
        {
            await _module.OpenedAsync(TransportKind.Game,_context,_token);
            await Send(1,[1,2,3,4]);
            Expect(accountKey is null ? [] : [440]);
            if(accountKey is byte key)Check.Bytes([1,1,0,0,0,key],_frames.Single(p=>p.Opcode==440).Body);
        }

        public async Task Send(ushort op,byte[] body)
        {
            _frames.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++_sequence,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            var handler=_module.Routes().Single(r=>r.Key.Transport==TransportKind.Game&&r.Key.Opcode==op).Value;
            await handler.HandleAsync(packet,_context,_token);
            if(op is 4 or 7 or 198)Expect([]);
            if(op==198)Check.Equal(0,_frames.Count);
        }

        public void Expect(ushort[] expected)
        {
            var actual=_frames.Where(p=>p.Opcode is 440 or 2302).ToArray();
            Check.True(actual.Select(p=>p.Opcode).SequenceEqual(expected),
                $"Channel {_context.ChannelId} sequence {_sequence} expected [{string.Join(',',expected)}], got [{string.Join(',',actual.Select(p=>p.Opcode))}]");
            Check.True(actual.All(p=>p.Class==0&&p.Sequence==_sequence));
        }

        public void Restored(byte layout,byte accountKey,byte? personalKey,bool initial,bool hasOverrides=true)
        {
            Expect(hasOverrides ? [440,2302] : [440]);
            int keys=_frames.FindIndex(p=>p.Opcode==440);
            int actor=_frames.FindLastIndex(p=>p.Class==0&&p.Opcode==2);
            Check.True(actor>=0&&actor<keys);
            if(initial)
            {
                int town=_frames.FindIndex(p=>p.Opcode==24);
                Check.True(town>actor&&town<keys);
            }
            Check.Bytes([layout,1,0,0,0,accountKey],_frames[keys].Body);
            if(hasOverrides)
            {
                Check.Equal((ushort)2302,_frames[keys+1].Opcode);
                Check.Bytes(personalKey is byte key ? [1,1,0,0,0,key,0] : [0,0],_frames[keys+1].Body);
            }
            if(_context.Session.Snapshot.Get<LocalChannelState>()!.Kind is LocalChannelKind.SpecialLobby or LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel)
                Check.False(_frames.Any(p=>p.Opcode is 173 or 1363 or 1331));
            else Check.Equal((ushort)173,_frames[keys-1].Opcode);
        }

        public async ValueTask DisposeAsync()
        {
            await _module.ClosedAsync(TransportKind.Game,_context.Session);
            await _context.Session.DisposeAsync();
        }
    }

    private static async Task HotkeysAllChannels()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var catalog=HotkeyChannels();
        Check.Equal(32,catalog.Entries.Select(row=>row.Id).Distinct().Count());
        var actor=HotkeyCharacter();
        var store=new Boundary(actor);
        using var module=new LocalEntryModule(store,catalog.ChannelScriptFor(true),()=>28019,catalog,id=>28000+id,raidLobbies:true);
        await using(var seed=new HotkeySession(module,store,19,deadline.Token))
        {
            await seed.Login(null);
            await seed.Send(4,[0,0]);
            await seed.Send(120,[]);
            seed.Expect([]);
            await seed.Send(198,[1,0,0,0,65,1,1]);
            await seed.Send(198,[1,0,0,0,66,0,2]);
            await seed.Send(7,[]);
        }
        foreach(var row in catalog.Entries)
        {
            bool transient=row.Id is 52 or 69 or 72 or 73 or 80 or 81 or 82 or 83 or 84 or 87 or 88 or 91 or 251 or 252;
            await using var h=new HotkeySession(module,store,row.Id,deadline.Token);
            await h.Login(65);
            await h.Send(4,[0,0]);
            int saves=store.Saves;
            await h.Send(120,[]);
            h.Restored(2,65,66,initial:true);
            await h.Send(120,[]);
            if(transient)h.Restored(2,65,66,initial:false);
            else h.Expect([]);
            await h.Send(120,[]);
            h.Expect([]);
            if(transient)Check.Equal(saves,store.Saves);
            await h.Send(7,[]);
            await h.Send(4,[0,0]);
            await h.Send(143,[0,36,0,0,0,1]);
            if(transient)h.Restored(2,65,66,initial:true);
            else h.Expect([]);
            await h.Send(120,[]);
            h.Restored(2,65,66,initial:false);
            await h.Send(143,[0,36,0,0,0,1]);
            h.Expect([]);
            await h.Send(7,[]);
        }
    }

    private static async Task HotkeysSwitchCharacters()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var catalog=HotkeyChannels();
        var actor=HotkeyCharacter();
        var store=new Boundary(actor,actor with {Id=7,Name="OTHER",StorageSlot=1});
        using var module=new LocalEntryModule(store,catalog.ChannelScriptFor(true),()=>28019,catalog,id=>28000+id,raidLobbies:true);
        await using(var h=new HotkeySession(module,store,91,deadline.Token))
        {
            await h.Login(null);
            await h.Send(4,[0,0]);
            await h.Send(198,[1,0,0,0,66,0,2]);
            await h.Send(120,[]);
            h.Restored(2,66,66,initial:true);
            await h.Send(198,[1,0,0,0,65,1,1]);
            await h.Send(198,[1,0,0,0,67,0,3]);
            await h.Send(120,[]);
            h.Restored(3,65,67,initial:false);
            await h.Send(7,[]);
            await h.Send(4,[1,0]);
            await h.Send(120,[]);
            h.Restored(1,65,null,initial:true);
            await h.Send(198,[1,0,0,0,68,0,4]);
            await h.Send(120,[]);
            h.Restored(4,65,68,initial:false);
            await h.Send(7,[]);
        }
        foreach(int channel in new[]{91,82,251,19})
        {
            await using var h=new HotkeySession(module,store,channel,deadline.Token);
            await h.Login(65);
            await h.Send(4,[0,0]);
            await h.Send(120,[]);
            h.Restored(3,65,67,initial:true);
            await h.Send(7,[]);
            await h.Send(4,[1,0]);
            await h.Send(120,[]);
            h.Restored(4,65,68,initial:true);
            if(channel==19)
            {
                await h.Send(198,[1,0,0,0,69,1,1]);
                Check.True(store.Current.KeyProfiles110.Characters.IsEmpty);
            }
            await h.Send(7,[]);
        }
        await using var last=new HotkeySession(module,store,252,deadline.Token);
        await last.Login(69);
        await last.Send(4,[0,0]);
        await last.Send(120,[]);
        last.Restored(1,69,null,initial:true,hasOverrides:false);
    }
}
