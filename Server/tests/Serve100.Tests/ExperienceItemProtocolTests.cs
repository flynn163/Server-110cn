using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ExperienceItemProtocolTests
{
    private const ushort Sequence=0x3456;
    internal static readonly string Hash=new('A',64);
    internal static readonly byte[] Use=Convert.FromHexString("41000004030201591B000000000000");
    internal static readonly byte[] Accepted=Convert.FromHexString("0141000004030201591B0000");
    internal static readonly byte[] Rejected=Convert.FromHexString("0000000004030201591B0000");
    internal static LocalItemTemplate Template=>new(7001,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,Hash);
    internal sealed class Catalog:ILocalExperienceItemCatalog
    {
        public LocalExperienceItemDefinition? GetExperienceItem(uint id)=>id==7001
            ?new(Template,LocalExperienceItemKind.Fixed,450,[],99,10000,0,[]):null;
    }
    internal sealed class Progression:ILocalProgressionCatalog
    {
        public long ThresholdForNext(byte level)=>(long)level*(level+1)*50;
        public ushort SkillPointsAtLevel(byte level)=>2;
        public ushort TraitPointsAtLevel(byte level)=>(ushort)(level>=3?1:0);
        public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)=>saved;
    }
    internal sealed class Skills:ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>null;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)=>[];
    }
    internal sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Experience item independent native15B use and12B accepted rejection vectors reject malformed input",Vectors);
        yield return("Experience item Host44 intercept preserves potion fallback unrelated routes and request fields",Routes);
        yield return("Experience item Host town and dungeon projection replay refusal rejection lease loss and send failures",Projection);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Experience item native44 real TCP MySQL once-only growth replay potion compatibility and reconnect",CommerceIntegrationTests.ExperienceItemTcp);
    }
    private static Task Vectors()
    {
        Check.Equal(15,Use.Length);var use=LocalPotionPackets.Read(Use);
        Check.Equal(new LocalPotionUseRequest(65,0,0x01020304,7001,0),use);
        Check.Equal(12,Accepted.Length);Check.Equal(12,Rejected.Length);
        Check.Bytes(Accepted,LocalPotionPackets.Accepted(use));Check.Bytes(Rejected,LocalPotionPackets.Rejected(use));
        // Both routes read the same logical body. The 110CN transport also
        // accepts one zero padding byte. Effect-specific argument checks run in Game.
        foreach(var (body, expected) in new (string, LocalPotionUseRequest)[]
        {
            ("41000000000000591B000000000000",use with {NativeReference=0}),
            ("41000004030201591B000001000000",use with {Reserved=1})
        })
        {
            byte[] logicalBody=Convert.FromHexString(body);
            Check.Equal(expected,LocalPotionPackets.Read(logicalBody));
            Check.Equal(expected,Client110FestivalItemsPackets.ReadPotion110([..logicalBody,0]));
        }
        foreach(byte[] malformed in new[]{Use[..14],
            Convert.FromHexString("41000104030201591B000000000000"),
            Convert.FromHexString("D7000704030201591B000000000000"),
            Convert.FromHexString("410000040302010000000000000000"),
            Convert.FromHexString("41000004030201FFFFFFFF00000000")})
        {
            Check.Throws<ProtocolException>(()=>LocalPotionPackets.Read(malformed));
            Check.Throws<ProtocolException>(()=>Client110FestivalItemsPackets.ReadPotion110(malformed));
        }
        Check.Throws<ProtocolException>(()=>LocalPotionPackets.Read([..Use,0]));
        Check.Equal(use,Client110FestivalItemsPackets.ReadPotion110([..Use,0]));
        Check.Throws<ProtocolException>(()=>Client110FestivalItemsPackets.ReadPotion110([..Use,1]));
        Check.Throws<ProtocolException>(()=>Client110FestivalItemsPackets.ReadPotion110([..Use,0,0]));
        return Task.CompletedTask;
    }
    private sealed class Original:IFrameHandler
    {
        public int Calls;public WirePacket? Last;
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {token.ThrowIfCancellationRequested();Calls++;Last=packet;return ValueTask.FromResult(new RouteResult("Original"));}
    }
    private sealed class Owner:ICommandExecutor
    {
        public LocalExperienceItemStatus Status=LocalExperienceItemStatus.Rejected;
        public LocalAccountSnapshot Account=null!;public LocalAssetsSnapshot? Assets;public bool InDungeon;
        public List<SessionCommand> Commands {get;}=[];
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();Commands.Add(command);
            return ValueTask.FromResult(new CommandEffect("SyntheticExperience",new LocalExperienceItemOutcome(Status,Account,Assets,
                "Synthetic result",ExperienceAward:450,InDungeon:InDungeon)));
        }
    }
    private static WirePacket Packet(ushort opcode,byte[] body)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,Sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static (IFrameHandler Experience,IFrameHandler Other,Original Inner) Handlers()
    {
        var original=new Original();var routes=new LocalExperienceItemModule(new Catalog(),new LocalGameplayRulesTests.QuestCatalog()).Routes(
            [new(new(TransportKind.Game,PacketDirection.ClientToServer,1,44),original),
                new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1422),original)]).ToArray();
        Check.Equal(3,routes.Length);Check.True(routes.Any(r=>r.Key.Opcode==30));_ =new RouteRegistry(routes);
        return(routes.Single(r=>r.Key.Opcode==44).Value,routes.Single(r=>r.Key.Opcode==1422).Value,original);
    }
    private static async Task Routes()
    {
        var owner=new Owner{Account=LocalAccountSnapshot.Empty(Guid.NewGuid())};await using var session=new GameSession(8,owner);
        var frames=new List<WirePacket>();var context=new RouteContext(session,(raw,_)=>
        {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handlers=Handlers();Check.True(ReferenceEquals(handlers.Inner,handlers.Other));
        foreach(uint id in new uint[]{10,11,7002})
        {
            byte[] body=Use.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),id);
            Check.Equal("Original",(await handlers.Experience.HandleAsync(Packet(44,body),context,default)).Outcome);
            Check.Bytes(body,handlers.Inner.Last!.Body);
        }
        await handlers.Other.HandleAsync(Packet(1422,[]),context,default);Check.Equal(4,handlers.Inner.Calls);
        Check.Equal(0,owner.Commands.Count);Check.Equal(0,frames.Count);
        await handlers.Experience.HandleAsync(Packet(44,Use),context,default);
        Check.Equal(new LocalExperienceItemCommand(Sequence,65,0,0x01020304,7001),owner.Commands.Single());
        Check.Bytes(Rejected,frames.Single().Body);
        byte[] opaque=Use.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(opaque,ushort.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(opaque.AsSpan(3),0xAABBCCDD);
        await handlers.Experience.HandleAsync(Packet(44,opaque),context,default);
        Check.Equal(new LocalExperienceItemCommand(Sequence,ushort.MaxValue,0,0xAABBCCDD,7001),owner.Commands.Last());
        foreach(byte[] malformed in new[]{Use[..14],Use.Concat(new byte[]{0}).ToArray()})
            await Check.ThrowsAsync<ProtocolException>(async()=>await handlers.Experience.HandleAsync(Packet(44,malformed),context,default));
        Check.Equal(2,owner.Commands.Count);Check.Equal(4,handlers.Inner.Calls);
    }
    private static async Task Projection()
    {
        var owner=new Owner();await using var session=new GameSession(8,owner);
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Experience",0,100,1,1,template.Stats,38,0,450,234,5,0,template.SourceHash)
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Skills=[new(197,1,3)],
                Progression=LocalProgressionState.Empty with {GrowType=1,Experience=5317313722UL,Sp=100,Tp=10,Hp=100,Mp=80}}};
        owner.Account=new("local",session.Id,1,LocalEntryPhase.TownReady,[character],character);
        owner.Assets=new(session.Id,1,1,1,[]){PersonalCargoCapacity=0};
        var frames=new List<WirePacket>();int failAfter=-1;var sendFailure=new IOException("Synthetic experience partial send failure");
        var context=new RouteContext(session,(raw,_)=>
        {
            Check.True(owner.Commands.Count>0,"Projection preceded the committed owner outcome");
            if(frames.Count==failAfter)throw sendFailure;
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var handler=Handlers().Experience;var packet=Packet(44,Use);
        foreach(bool dungeon in new[]{false,true})
        foreach(var status in new[]{LocalExperienceItemStatus.Used,LocalExperienceItemStatus.Replay})
        {
            owner.Status=status;owner.InDungeon=dungeon;frames.Clear();await handler.HandleAsync(packet,context,default);
            (byte,ushort)[] expected=dungeon?[(1,44),(0,37),(0,14)]:
                [(1,44),(0,2),(0,2),(0,19),(0,356),(0,561),(0,21),(0,14)];
            Check.True(frames.Select(f=>(f.Class,f.Opcode)).SequenceEqual(expected));
            Check.Bytes(status==LocalExperienceItemStatus.Used?Accepted:Rejected,frames[0].Body);
            if(dungeon)
            {
                Check.Bytes(Convert.FromHexString("64BAC4EF3C0100000000000000640064000A000A00"+new string('0',140)),frames[1].Body);
                Check.True(frames.All(f=>f.Opcode is not (2 or 19 or 13 or 53)));
            }
            else
            {
                Check.Equal((byte)0,frames[1].Body[0]);Check.Equal((byte)1,frames[2].Body[0]);
                Check.Equal(5317313722UL,BinaryPrimitives.ReadUInt64LittleEndian(frames[2].Body.AsSpan(23)));
            }
            Check.True(frames.All(f=>f.Compressed?f.Opcode==356&&f.Sequence==0:f.Sequence==Sequence));
        }
        // A committed 450 EXP award crosses the 1 -> 2 threshold with 1 EXP left.
        var earned=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with
            {Experience=5319353723UL,ExperiencePresentation=new Level100ProgressionTests.Catalog().ExperiencePresentation}}};
        owner.Account=owner.Account with {Characters=[earned],Selected=earned};
        owner.InDungeon=false;
        foreach(var status in new[]{LocalExperienceItemStatus.Used,LocalExperienceItemStatus.Replay})
        {
            owner.Status=status;frames.Clear();await handler.HandleAsync(packet,context,default);
            var actorIndex=frames.FindIndex(f=>f.Class==0&&f.Opcode==2&&f.Body[0]==0);
            Check.True(actorIndex>0);
            Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(frames[actorIndex].Body.AsSpan(^32)));
            var notices=frames.Where(f=>f.Class==0&&f.Opcode==37).ToArray();
            if(status==LocalExperienceItemStatus.Used)
            {
                var notice=notices.Single();
                Check.True(frames.IndexOf(notice)<actorIndex);
                Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(notice.Body.AsSpan(59)));
                Check.Equal(1UL,BinaryPrimitives.ReadUInt64LittleEndian(notice.Body.AsSpan(63)));
            }
            else Check.Equal(0,notices.Length);
        }
        foreach(var status in new[]{LocalExperienceItemStatus.Rejected,LocalExperienceItemStatus.PersistenceFailure})
        {
            owner.Status=status;frames.Clear();await handler.HandleAsync(packet,context,default);
            Check.Equal(1,frames.Count);Check.Bytes(Rejected,frames.Single().Body);
        }
        owner.Status=LocalExperienceItemStatus.LeaseLost;frames.Clear();
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(packet,context,default));Check.Equal(0,frames.Count);
        owner.Status=LocalExperienceItemStatus.Used;owner.InDungeon=false;
        foreach(int at in new[]{0,2})
        {
            frames.Clear();failAfter=at;int calls=owner.Commands.Count;Exception? observed=null;
            try{await handler.HandleAsync(packet,context,default);}catch(IOException ex){observed=ex;}
            Check.True(ReferenceEquals(sendFailure,observed));Check.Equal(calls+1,owner.Commands.Count);Check.Equal(at,frames.Count);
        }
        failAfter=-1;frames.Clear();owner.Assets=owner.Assets! with {CharacterId=2};
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await handler.HandleAsync(packet,context,default));Check.Equal(0,frames.Count);
    }
}
