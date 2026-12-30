using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class FateLoginTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate camp selection uses its frozen Seria return before ACK4 and preserves activity and regional facts",Selection);
        yield return("Fate remembered camp room door and1418 preserve complete origin without granting camp or replacing wedding NPC authority",CampDoorReturn);
    }
    private static async Task CampDoorReturn()
    {
        var definition=FateRulesTests.Definition();var ordinary=CampDoorCatalog();
        var routes=new LocalFateTownRoutes(ordinary,new Catalog(definition));
        // This complete saved point is independent of the definition's NPC
        // arrival (454,207,5), and must not be replaced with that arrival.
        var camp=new LocalTownPoint(135,0,557,273,7);
        var home=new LocalTownPoint(38,1,450,234,5);
        var actor=TownRouteCatalogTests.Character(100,8884,8885) with
        {
            Town=38,Area=1,X=450,Y=234,Direction=5,RoomReturnPoint=camp,
            Gameplay=LocalGameplayProfile.Empty with {Initialized=true,
                Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(8884,1).Add(8885,1)},
                Fate=LocalFateProfile.Empty with {ArchangelPoints=480,StoryCount=2,FullClears=1,DailyClaims=ImmutableHashSet.Create("20261112:0")},
                Tutorial=new(777,new('A',64),home,true)}
        };
        byte[] door=new PacketWriter().U32(135).U8(0).U16(999).U16(333).U8(1).U32(38).U8(1).Raw(new byte[6]).Bytes();

        // No remembered camp and a remembered ordinary district must both
        // refuse choosing the camp through the ordinary front door.
        await HostReturn(actor with {RoomReturnPoint=null},36,door,accepted:false);
        await HostReturn(actor with {RoomReturnPoint=new(38,0,433,311,5)},36,door,accepted:false);

        var wedding=new LocalTownPoint(101,0,601,244,5);
        Check.Equal(wedding,routes.ResolveTransition(actor,home,wedding)!);
        var noWedding=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=actor.Gameplay.Quests.Cleared.Remove(8885)}}};
        Check.True(routes.ResolveTransition(noWedding,home,wedding) is null,"Camp memory cannot replace the wedding's own quest gate");
        Check.True(routes.AllowsNpcTransition(home,definition.Town.Camp,actor,definition.Town.CampNpc));
        Check.True(!routes.AllowsNpcTransition(home,definition.Town.Camp,actor,definition.Town.EntryNpc));
        var noEntryQuest=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=actor.Gameplay.Quests.Cleared.Remove(8884)}}};
        Check.True(!routes.AllowsNpcTransition(home,definition.Town.Camp,noEntryQuest,definition.Town.CampNpc),"Camp memory cannot replace NPC entry quest8884");
        Check.True(routes.ResolveTransition(actor with {Level=99},home,camp) is null);
        Check.True(new LocalFateTownRoutes(ordinary,new Catalog(null)).ResolveTransition(actor,home,camp) is null);

        await HostReturn(actor,1418,[],accepted:true);
        await HostReturn(actor,36,door,accepted:true);

        async Task HostReturn(LocalCharacter saved,ushort opcode,byte[] body,bool accepted)
        {
            var store=new Store(saved);
            await using var owner=new GameSession(8,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates(),routes));
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(frame,_)=>{frames.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){ChannelId=19};
            using var module=new LocalEntryModule(store,[],()=>10019);
            await module.OpenedAsync(TransportKind.Game,context,default);
            await owner.SubmitAsync(new LocalListCommand());await owner.SubmitAsync(new LocalSelectCommand(0));
            await owner.SubmitAsync(new LocalTownSyncCommand());Check.Equal(LocalEntryPhase.TownReady,store.Current.Phase);
            var before=store.Current;long revision=before.Selected!.Revision;frames.Clear();
            var handler=module.Routes().Single(row=>row.Key.Transport==TransportKind.Game&&row.Key.Opcode==opcode).Value;
            await Handle(40);
            if(!accepted)
            {
                Check.Bytes([0,0,0,135,0,0,0,0],frames.Single().Body);
                Check.True(ReferenceEquals(before,store.Current));return;
            }
            Check.Equal(camp,LocalTownRules.Point(store.Current.Selected!));
            Check.Equal(camp,store.Current.Selected!.RoomReturnPoint);Check.Equal(revision+1,store.Current.Selected.Revision);
            Check.Equal(saved.Gameplay,store.Current.Selected.Gameplay);
            Check.Bytes([1,0,135,0,0,0,0,45,2,17,1,7,0],frames.Single(frame=>frame.Class==0&&frame.Opcode==23).Body);
            Check.Bytes([135,0,1,0,1,0,45,2,17,1,7,0],frames.Single(frame=>frame.Class==0&&frame.Opcode==24).Body);
            if(opcode==1418)Check.Bytes([1,255,255,255,255],frames.Single(frame=>frame.Class==1&&frame.Opcode==1418).Body);
            frames.Clear();await Handle(41);Check.Equal(revision+1,store.Current.Selected.Revision);
            Check.Equal(camp,LocalTownRules.Point(store.Current.Selected));Check.Equal(saved.Gameplay,store.Current.Selected.Gameplay);
            Check.True(owner.Snapshot.Active);

            async Task Handle(ushort sequence)
            {
                var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
                await handler.HandleAsync(request,context,default);
            }
        }
    }
    private static LocalTownRoutes CampDoorCatalog() => LocalTownRoutes.ParseCatalog(new Dictionary<ushort,string>
    {
        [38]="[area]\n0 `synthetic/camp-door-out.map`\n[/area]\n[area]\n1 `synthetic/camp-door-home.map`\n`[gate]` 450 234\n[/area]\n",
        [101]="[area]\n0 `synthetic/camp-door-wedding.map`\n[permission]\n[need quest]\n8885\n[/need quest]\n[/permission]\n[/area]\n",
        [135]="[area]\n0 `synthetic/camp-door-camp.map`\n[/area]\n"
    },new Dictionary<string,string>
    {
        ["synthetic/camp-door-out.map"]="[town movable area]\n433 311 0 0 38 1\n[/town movable area]\n",
        ["synthetic/camp-door-home.map"]="[town movable area]\n858 103 30 300 38 0\n49 224 34 52 101 0\n433 311 0 0 -1 -1\n[/town movable area]\n",
        ["synthetic/camp-door-wedding.map"]="[town movable area]\n[/town movable area]\n",
        ["synthetic/camp-door-camp.map"]="[town movable area]\n[/town movable area]\n"
    });
    private static async Task Selection()
    {
        var definition=FateRulesTests.Definition();var ordinary=TownEpisodeTests.Catalog();
        var routes=new LocalFateTownRoutes(ordinary,new Catalog(definition));
        var actor=TownRouteCatalogTests.Character(100,3779,8884,8885) with {Town=135,Area=0,X=557,Y=273};
        actor=actor with {Gameplay=actor.Gameplay with {Initialized=true,
            Progression=actor.Gameplay.Progression with {GrowType=0x35,Sp=265,Tp=1},
            Fate=LocalFateProfile.Empty with {ArchangelPoints=480,StoryCount=2,FullClears=1,DailyClaims=ImmutableHashSet.Create("20261112:0")},
            Tutorial=new(777,new('A',64),new(38,0,450,234,5),true)}};
        Check.Equal(definition.Town.Seria,routes.RoomEntry(actor)!);
        Check.True(routes.RoomEntry(135,0,100) is null); // Login placement does not invent an ordinary road.
        Check.True(routes.AllowsPosition(actor,LocalTownRules.Point(actor)));
        foreach(var invalid in new[]{actor with {Level=99},actor with {Direction=8},actor with {X=32768}})
            Check.True(routes.RoomEntry(invalid) is null);
        Check.True(new LocalFateTownRoutes(ordinary,new Catalog(null)).RoomEntry(actor) is null);
        foreach(bool withReturn in new[]{true,false})
        {
            var saved=actor with {RoomReturnPoint=withReturn?new(22,4,611,244,5):null};
            LocalTownPoint? expectedReturn=withReturn?new(22,4,640,230,5):null;
            Check.Equal(expectedReturn,routes.LoginRoomReturnPoint(saved));
            var store=new Store(saved);
            await using var owner=new GameSession(8,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates(),routes));
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(frame,_)=>{frames.Add(PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){ChannelId=19};
            using var module=new LocalEntryModule(store,[],()=>10019);
            await module.OpenedAsync(TransportKind.Game,context,default);
            await owner.SubmitAsync(new LocalListCommand());frames.Clear();
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,4,1,[0,0]),TransportKind.Game,PacketDirection.ClientToServer);
            await module.Routes().Single(row=>row.Key.Transport==TransportKind.Game&&row.Key.Opcode==4).Value.HandleAsync(request,context,default);
            var ack=frames.Single(row=>row.Class==1&&row.Opcode==4).Body;
            Check.Equal((byte)1,ack[0]);Check.Equal((byte)38,ack[222]);
            var selected=store.Current.Selected!;
            Check.Equal(definition.Town.Seria,LocalTownRules.Point(selected));Check.Equal(expectedReturn,selected.RoomReturnPoint);
            Check.Equal(saved.Gameplay,selected.Gameplay);Check.Equal(saved.Revision+1,selected.Revision);
            Check.Equal(selected,store.Current.Characters.Single());
        }
    }
    private sealed class Catalog(LocalFateDefinition? definition):ILocalFateCatalog
    {public LocalFateDefinition? Definition=>definition;}
    internal sealed class Store(LocalCharacter actor):ILocalEntryStore
    {
        public LocalAccountSnapshot Current {get;private set;}=new("local",Guid.Empty,0,LocalEntryPhase.Exited,[actor],null);
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {if(Current.OwnerGuid!=owner||Current.Epoch!=epoch)throw new LocalEntryLeaseException();return Task.FromResult(Current);}
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>ValueTask.FromResult<IPreparedLocalEntryWrite>(new Write(this,Current with {OwnerGuid=owner,Epoch=Current.Epoch+1,Phase=LocalEntryPhase.Authenticated}));
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,bool releaseOwner,CancellationToken token)=>ValueTask.FromResult<IPreparedLocalEntryWrite>(new Write(this,next));
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
        private sealed class Write(Store store,LocalAccountSnapshot next):IPreparedLocalEntryWrite
        {public LocalAccountSnapshot Proposed=>next;public void Commit()=>store.Current=next;public void Dispose(){}}
    }
}
