using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalAuraEmblemMoveTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Aura233 native1647 six I32 values and independent ACK boundaries",Packets);
        yield return("Aura233 consumes material aura and coupon while preserving destination identity and rejecting invalid transfers",Rules);
        yield return("Aura233 freezes the complete ticket metadata and excludes other actions",Resources);
        yield return("110CN Aura transfer C1647 (32B zero-padded + 490713676), C2055 ACK unlock and C783/C1718 silent bridge routes",Client110AuraAndBridgeAux);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF aura233 ticket and Golden2021 box auras transfer complete owned detail",ActualResources);}
    private static Task Packets()
    {
        var raw=Convert.FromHexString("410000007B00000002000000C80100000300000015030000");
        var value=LocalAuraEmblemMovePackets.Read(raw);
        Check.Equal((ushort)65,value.CouponSlot);Check.Equal(123u,value.CouponReference);
        Check.Equal((ushort)2,value.SourceSlot);Check.Equal(456u,value.SourceReference);
        Check.Equal((ushort)3,value.DestinationSlot);Check.Equal(789u,value.DestinationReference);
        Check.Bytes([1],LocalAuraEmblemMovePackets.Accepted());Check.Bytes([0,1,0],LocalAuraEmblemMovePackets.Rejected());
        foreach(int length in new[]{0,23,25,40})Check.Throws<ProtocolException>(()=>LocalAuraEmblemMovePackets.Read(new byte[length]));
        raw[0]=255;raw[1]=255;Check.Throws<ProtocolException>(()=>LocalAuraEmblemMovePackets.Read(raw));
        // Live 110CN C1647 wire body (24B + 8B TweakedAnubis zero pad = 32B)
        var live110=Convert.FromHexString("490000004CB23F1D4100000010C8EF173F000000DEC7EF170000000000000000");
        var dto110=LocalAuraEmblemMovePackets.Read110(live110);
        Check.Equal((ushort)73,dto110.CouponSlot);Check.Equal(490713676u,dto110.CouponReference);
        Check.Equal((ushort)65,dto110.SourceSlot);Check.Equal(401590288u,dto110.SourceReference);
        Check.Equal((ushort)63,dto110.DestinationSlot);Check.Equal(401590238u,dto110.DestinationReference);
        return Task.CompletedTask;
    }
    private static async Task Client110AuraAndBridgeAux()
    {
        // 1) 110CN scene supports PVF-validated alternate [emblem move] ticket 490713676 while 100-cap stays locked to 490709660
        var(account,assets,catalog,_)=Seed();
        var ticket110=new LocalItemTemplate(490713676u,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash)
            {PvfGiftItem=true,ResourceExpiration=2000000000};
        var catalog110=new Catalog110(catalog,new(ticket110,["village","seria room"]));
        assets=LocalAssetsRules.PlanGrant(account,assets with {Items=[]},LocalGiftBoxRules.Grant(ticket110,1,DateTimeOffset.UtcNow));
        assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(x=>x with {InstanceId=Guid.NewGuid()}));
        var req100=new LocalAuraEmblemMoveCommand(1,assets.Items.Single().Slot,490713676u,2,401590288u,3,401590238u,Client110Bridge:false);
        var req110=req100 with {Client110Bridge=true};
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var towns=new LocalDamageFontTests.Towns();
        Check.Throws<InvalidDataException>(()=>LocalAuraEmblemMoveRules.Plan(account,assets,req100,catalog110,towns,now,townScene:null));
        var plan110=LocalAuraEmblemMoveRules.Plan(account,assets,req110,catalog110,towns,now,townScene:null);
        LocalAuraEmblemMoveRules.ValidatePlan(account,assets,plan110);
        Check.Equal(0,plan110.Assets.Items.Length);
        Check.Equal(1,plan110.Character.Gameplay.SpecialAssets.Items.Length);

        // 2) C2055 (event 0xa64) returns exact 9B ACK2055([1], U32(op), U32(missionIndex)); C783/C1718 observed silently
        var routes=Client110BridgeModule.Routes().ToDictionary(k=>k.Key.Opcode,v=>v.Value);
        await using var session=new GameSession(8,new FoundationExecutor());
        var sent=new List<WirePacket>();
        var ctx=new RouteContext(session,(raw,_)=>{
            sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){Client110Bridge=true};
        byte[] c2055Live=Convert.FromHexString("00002F00FB79A8526972C1540001000000050000000100000000000000000000");
        var res2055=await routes[2055].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,2055,11,false,c2055Live,[]),ctx,default);
        Check.Equal("Client110ReturnChnMissionAcknowledged",res2055.Outcome);
        var ack2055=sent.Single();
        Check.Equal((byte)1,ack2055.Class);Check.Equal((ushort)2055,ack2055.Opcode);Check.Equal((ushort)11,ack2055.Sequence);
        Check.Equal(9,ack2055.Body.Length);
        Check.Equal((byte)1,ack2055.Body[0]);
        Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(ack2055.Body.AsSpan(1,4)));
        Check.Equal(5u,BinaryPrimitives.ReadUInt32LittleEndian(ack2055.Body.AsSpan(5,4)));

        sent.Clear();
        Check.False(routes.ContainsKey(Client110WeeklyDungeonPackets.SetConfigOpcode));
        Check.Equal("Client110AuxiliaryObserved",(await routes[1718].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1718,13,false,new byte[16],[]),ctx,default)).Outcome);
        Check.Equal(0,sent.Count);
    }
    private sealed class Catalog110(Catalog inner,LocalAuraEmblemMoveDefinition alt):ILocalAuraEmblemMoveCatalog
    {
        public LocalAuraEmblemMoveDefinition? Source=>inner.Source;
        public LocalAuraEmblemMoveDefinition? SourceFor(uint templateId)=>templateId==alt.Template.TemplateId?alt:((ILocalAuraEmblemMoveCatalog)inner).SourceFor(templateId);
        public LocalSpecialTemplate? Aura(uint id)=>inner.Aura(id);
        public int EmblemColor(uint id)=>inner.EmblemColor(id);
    }
    internal sealed class Catalog:ILocalAuraEmblemMoveCatalog
    {
        public LocalAuraEmblemMoveDefinition? Source {get;set;}=new(new LocalItemTemplate(490709660,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash)
            {PvfGiftItem=true,ResourceExpiration=2000000000},["village","seria room"]);
        public LocalSpecialTemplate? Aura(uint id)=>id is 401590070 or 401590071?Template(id):null;
        public int EmblemColor(uint id)=>id is 2500000 or 2500001?1:id==2510000?2:0;
    }
    internal static LocalSpecialTemplate Template(uint id)=>new(id,LocalSpecialItemKind.Avatar,9,100,1,ushort.MaxValue,Hash)
        {InitialAvatarSocketCount=2,InitialAvatarSocketType=0xFFEF};
    internal static LocalSpecialAsset Aura(uint id,ushort slot,int first,int second)
    {
        var template=Template(id);var sockets=LocalSpecialAssetsRules.InitialAvatarSockets(template).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(sockets.AsSpan(2,4),first);BinaryPrimitives.WriteInt32LittleEndian(sockets.AsSpan(8,4),second);
        return new(Guid.NewGuid(),template,1,slot,new(1234567,37),new byte[153].ToImmutableArray(),
            new(Guid.NewGuid(),sockets.ToImmutableArray(),[1,2],17));
    }
    internal static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,Catalog Catalog,LocalAuraEmblemMoveCommand Request) Seed()
    {
        var(account,assets,_)=LocalDamageFontTests.Seed();var catalog=new Catalog();
        var character=account.Selected! with {Gameplay=account.Selected!.Gameplay with {SpecialAssets=new([Aura(401590070,2,2500000,-1),Aura(401590071,3,2500001,2510000)])}};
        account=account with {Selected=character,Characters=[character]};assets=assets with {Items=[]};
        assets=LocalAssetsRules.PlanGrant(account,assets,LocalGiftBoxRules.Grant(catalog.Source!.Template,2,DateTimeOffset.UtcNow));
        assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(x=>x with {InstanceId=Guid.NewGuid()}));
        return(account,assets,catalog,new(1,assets.Items.Single().Slot,123,2,456,3,789));
    }
    private static Task Rules()
    {
        var(account,assets,catalog,request)=Seed();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var towns=new LocalDamageFontTests.Towns();
        var original=account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Slot==3);
        var plan=LocalAuraEmblemMoveRules.Plan(account,assets,request,catalog,towns,now);
        LocalAuraEmblemMoveRules.ValidatePlan(account,assets,plan);
        Check.Equal(1u,plan.Assets.Items.Single().Count);Check.Equal(assets.Items.Single().InstanceId,plan.Assets.Items.Single().InstanceId);
        var target=plan.Character.Gameplay.SpecialAssets.Items.Single();Check.Equal(original.InstanceId,target.InstanceId);Check.Equal(original.Avatar!.DetailId,target.Avatar!.DetailId);
        Check.Equal(2500000,BinaryPrimitives.ReadInt32LittleEndian(target.Avatar.Sockets.AsSpan(2,4)));
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(target.Avatar.Sockets.AsSpan(8,4)));
        Check.True(LocalSpecialAssetsRules.Same(original,target with {Avatar=target.Avatar with {Sockets=original.Avatar.Sockets}}));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,assets,plan.Character,plan.Assets));
        Check.Throws<InvalidDataException>(()=>LocalAuraEmblemMoveRules.ValidatePlan(account,assets,plan with {Assets=plan.Assets with {Gold=1}}));
        foreach(var invalid in new[]{request with {DestinationSlot=2},request with {SourceSlot=4},request with {CouponSlot=0},request with {SourceReference=0}})
            Check.Throws<InvalidDataException>(()=>LocalAuraEmblemMoveRules.Plan(account,assets,invalid,catalog,towns,now));
        LocalAccountSnapshot Change(Func<LocalSpecialAsset,LocalSpecialAsset> change)
        {var c=account.Selected with {Gameplay=account.Selected.Gameplay with {SpecialAssets=new(account.Selected.Gameplay.SpecialAssets.Items.Select(change).ToImmutableArray())}};return account with {Selected=c,Characters=[c]};}
        var locked=Change(x=>x.Slot==2?x with {Attributes=x.Attributes with {Locked=true}}:x);
        Check.Throws<InvalidDataException>(()=>LocalAuraEmblemMoveRules.Plan(locked,assets,request,catalog,towns,now));
        var empty=Change(x=>x.Slot==2?x with {Avatar=x.Avatar! with {Sockets=LocalSpecialAssetsRules.InitialAvatarSockets(x.Template)}}:x);
        Check.Throws<InvalidDataException>(()=>LocalAuraEmblemMoveRules.Plan(empty,assets,request,catalog,towns,now));
        var noSockets=Change(x=>x.Slot==3?x with {Avatar=x.Avatar! with {Sockets=[]}}:x);
        Check.Throws<InvalidDataException>(()=>LocalAuraEmblemMoveRules.Plan(noSockets,assets,request,catalog,towns,now));
        var expired=Change(x=>x.Slot==2?x with {Attributes=x.Attributes with {ExpiresAt=now-1}}:x);
        Check.Throws<InvalidDataException>(()=>LocalAuraEmblemMoveRules.Plan(expired,assets,request,catalog,towns,now));
        var moved=account with {Selected=plan.Character,Characters=[plan.Character]};
        Check.Throws<InvalidDataException>(()=>LocalAuraEmblemMoveRules.Plan(moved,plan.Assets,request,catalog,towns,now));
        Check.Throws<InvalidDataException>(()=>LocalAuraEmblemMoveRules.Plan(account,assets,request,catalog,towns,2000000001));
        return Task.CompletedTask;
    }
    private static Task Resources()
    {
        const string text="""
            [name]
            `光环徽章转移器`
            [explain]
            `转移后材料消失`
            [grade]
            1
            [rarity]
            3
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [cool time]
            1000
            [icon]
            `Item/stackable/cash.img` 3261
            [stackable type]
            `[etc]` 1
            [expiration date]
            `2030-12-09 06:00:00`
            [action type]
            `[emblem move]`
            [/action type]
            [action usable place]
            `[seria room]` `[village]` `[dont use assult]`
            [/action usable place]
            [need material]
            490709629 150
            [/need material]
            [daily purchase limit]
            `account` 2
            """;
        var parsed=LocalAuraEmblemMoveCatalog.ParseSource(text,Hash);Check.Equal(490709660u,parsed.Template.TemplateId);
        Check.Throws<InvalidDataException>(()=>LocalAuraEmblemMoveCatalog.ParseSource(text.Replace("[emblem move]","[change avatar]"),Hash));
        Check.Throws<InvalidDataException>(()=>LocalAuraEmblemMoveCatalog.ParseSource(text+"\n[unknown]\n1",Hash));
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence is required");
        using var resources=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalAuraEmblemMoveCatalog(resources);catalog.PrepareSource();catalog.Prepare(401590070,401590071,[]);
        Check.Equal(490709660u,catalog.Source!.Template.TemplateId);Check.Equal((ushort)9,catalog.Aura(401590070)!.WornSlot);Check.Equal((ushort)9,catalog.Aura(401590071)!.WornSlot);
        var gifts=new LocalPvfGiftBoxCatalog(resources);gifts.Prepare([490709622]);
        var products=gifts.Get(490709622)!.Categories.SelectMany(x=>x.Rewards).Select(x=>x.SpecialProduct!).Take(2).ToArray();
        Check.Equal(401590134u,products[0].Template.TemplateId);Check.Equal(401590135u,products[1].Template.TemplateId);
        var(account,assets,_,_)=Seed();var now=DateTimeOffset.UtcNow;
        LocalSpecialAsset Create(LocalGiftSpecialProduct product,ushort slot,int emblem)
        {
            var grant=LocalGiftSpecialRewards.Create(product,product.Abilities.Keys.FirstOrDefault(),now,12345);
            var layout=grant.Avatar!.Sockets.ToArray();BinaryPrimitives.WriteInt32LittleEndian(layout.AsSpan(2,4),emblem);
            return new(Guid.NewGuid(),grant.Template,1,slot,grant.Attributes,grant.Core153,grant.Avatar with {DetailId=Guid.NewGuid(),Sockets=layout.ToImmutableArray()});
        }
        var source=Create(products[0],2,2500000);var destination=Create(products[1],3,2500001);
        var character=account.Selected! with {Gameplay=account.Selected!.Gameplay with {SpecialAssets=new([source,destination])}};
        account=account with {Selected=character,Characters=[character]};
        assets=LocalAssetsRules.PlanGrant(account,assets with {Items=[]},LocalGiftBoxRules.Grant(catalog.Source.Template,2,now));
        assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(x=>x with {InstanceId=Guid.NewGuid()}));
        catalog.Prepare(source.Template.TemplateId,destination.Template.TemplateId,[2500000,2500001]);
        var plan=LocalAuraEmblemMoveRules.Plan(account,assets,new(1,assets.Items.Single().Slot,123,2,456,3,789),catalog,new LocalDamageFontTests.Towns(),now.ToUnixTimeSeconds());
        LocalAuraEmblemMoveRules.ValidatePlan(account,assets,plan);
        var moved=plan.Character.Gameplay.SpecialAssets.Items.Single();
        Check.Equal(1u,plan.Assets.Items.Single().Count);Check.Equal(destination.InstanceId,moved.InstanceId);Check.Equal(destination.Avatar!.DetailId,moved.Avatar!.DetailId);
        Check.Equal(2500000,BinaryPrimitives.ReadInt32LittleEndian(moved.Avatar.Sockets.AsSpan(2,4)));
        Check.True(LocalSpecialAssetsRules.Same(destination,moved with {Avatar=moved.Avatar with {Sockets=destination.Avatar.Sockets}}));
        return Task.CompletedTask;
    }
}
