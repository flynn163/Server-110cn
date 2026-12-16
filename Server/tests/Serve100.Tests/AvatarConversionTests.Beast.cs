using MySqlConnector;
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

internal static partial class AvatarConversionTests
{
    internal const uint BeastTicket=490706393;
    internal static string BeastDefinition=>CashActionSourceTests.Avatar.Replace("`Intact action source`","`神器装扮变更券[神兽]`",StringComparison.Ordinal)
        +"[grade]\n1\n[rarity]\n3\n[price]\n10000\n[value]\n1\n";
    internal static LocalCommerceCatalog BeastShop()=>CommerceTests.FixtureCatalog(change:(texts,indices)=>
    {
        texts["stackable/local.stk"]=BeastDefinition;
        ((Dictionary<long,string>)indices["stackable"])[BeastTicket]="stackable/local.stk";
        indices["town"]=new Dictionary<long,string>{{40,"town/local.twn"}};
        texts["town/local.twn"]=texts["town/local.twn"].Replace("0 `local.map`","3 `local.map`",StringComparison.Ordinal);
        texts["map/local.map"]=texts["map/local.map"].Replace("1 `[left]`","30 `[left]`",StringComparison.Ordinal);
        indices["npc"]=new Dictionary<long,string>{{30,"npc/local.npc"}};
        texts["npc/local.npc"]=texts["npc/local.npc"].Replace("`[item shop]` 2","`[item shop]` 33",StringComparison.Ordinal);
        indices["itemshop"]=new Dictionary<long,string>{{33,"itemshop/local.shp"}};
        texts["itemshop/local.shp"]=texts["itemshop/local.shp"].Replace("[NPC]\n1\n","[NPC]\n30\n",StringComparison.Ordinal)
            .Replace("[item list]\n10\n","[item list]\n490706393\n",StringComparison.Ordinal);
    });
    private static async Task BeastMetadataAndRules()
    {
        var actualRequest=LocalQuestTicketPackets.Read(Convert.FromHexString("04000000000000410000000100000000000000"));
        Check.Equal((ushort)4,actualRequest.Slot);Check.Equal(65u,actualRequest.Action);Check.Equal(0u,actualRequest.Argument1);
        var source=LocalAvatarConversionCatalog.ParseSource(BeastTicket,BeastDefinition,new('A',64));
        Check.Equal(400002u,source.Replacements[400001]);Check.Equal(2,source.Replacements.Count);
        Check.True(source.Source.PvfGiftItem);Check.Equal((ushort)65,source.Source.FirstBagSlot);
        Check.Equal(2,LocalAvatarConversionCatalog.ParseSource(BeastTicket,BeastDefinition.Replace("神器装扮变更券[神兽]","Renamed same native conversion",StringComparison.Ordinal),new('A',64)).Replacements.Count);
        foreach(string changed in new[]{BeastDefinition.Replace("[price]\n10000","[price]\n-1",StringComparison.Ordinal),
            BeastDefinition.Replace("[value]\n1","[value]\n1.5",StringComparison.Ordinal),BeastDefinition+"[price]\n10000\n",
            BeastDefinition.Replace("400001 400002 0 5","400001 400002 0 6",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalAvatarConversionCatalog.ParseSource(BeastTicket,changed,new('A',64)));
        var shop=BeastShop();var buyer=TownRouteCatalogTests.Character(100) with {Town=40,Area=3};
        var offer=shop.ResolveNpc(buyer,30,33,BeastTicket);Check.Equal(10000u,offer.UnitPrice);Check.True(offer.Purchase is not null);
        Check.True(shop.NpcPurchaseTemplates.Any(t=>t.TemplateId==BeastTicket&&t.PvfGiftItem));
        Check.Throws<InvalidDataException>(()=>shop.ResolveNpc(buyer with {Area=0},30,33,BeastTicket));
        var (f,c)=await Create();c.Input=c.Input with {Grade=4,IsClone=true};c.Output=c.Output with {Grade=4};
        f.Sql("UPDATE local_entry_characters SET gameplay_json=json_set(gameplay_json,'$.SpecialAssets.Items[0].Avatar.Option',400099)");
        await f.Reconnect(Guid.NewGuid());var original=Avatar(f.Account);Check.Equal(400099u,original.Avatar!.Option);
        var plan=Plan(f,c);Check.Equal(0u,Avatar(f.Account with {Selected=plan.Character}).Avatar!.Option);
        Check.True(LocalSpecialAssetsRules.Same(original with {Template=c.Output.Template,Avatar=original.Avatar with {Option=0}},Avatar(f.Account with {Selected=plan.Character})));
        using(var write=await f.Store.PrepareAvatarConversionAsync(f.Account,f.Assets,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());Check.Equal(0u,Avatar(f.Account).Avatar!.Option);Check.Equal(original.InstanceId,Avatar(f.Account).InstanceId);
        // A rejected target still releases the native pending action and explains why.
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarConversionExecutor(f.Store,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("ConversionBoot"));
        var routes=LocalAvatarConversionModule.Routes(LocalCommunicatorModule.Routes([]),(_,_)=>throw new InvalidDataException("This ticket does not list the selected avatar"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(routes),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
        var before=f.Assets;await LocalEntryTests.Send(socket,507,Convert.FromHexString("41000000000000410000000100000000000000"),91);
        Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,1,507,91)).Body[0]);
        Check.Bytes(LocalServerNoticePackets.Announcement("所选装扮不在该变更券的转换清单中，请核对券说明和目标装扮。"),
            (await LocalEntryTests.ReadExpected(socket,0,488,91)).Body);
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
    }
    private static Task BeastActual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalAvatarConversionCatalog(provider);catalog.Prepare(BeastTicket,405560108);
        var source=catalog.GetConversion(BeastTicket)!;Check.Equal(112,source.Replacements.Count);Check.Equal(405560107u,source.Replacements[405560108]);
        Check.True(!source.Replacements.ContainsKey(405560107));Check.True(catalog.GetTarget(405560108)!.IsClone);Check.True(!catalog.GetTarget(405560107)!.IsClone);
        Check.Equal((byte)4,catalog.GetTarget(405560107)!.Grade);
        var shop=new LocalCommerceCatalog(provider);shop.Prepare();var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates(shop.NpcPurchaseTemplates);items.Prepare([BeastTicket]);
        var buyer=TownRouteCatalogTests.Character(100,3159) with {Town=40,Area=3};var offer=shop.ResolveNpc(buyer,30,33,BeastTicket);
        Check.Equal(10000u,offer.UnitPrice);Check.True(offer.Purchase is not null);Check.Equal(source.Source,items.Get(BeastTicket)!);
        Check.Equal(source.Source,offer.Purchase!.Product);return Task.CompletedTask;
    }
}
internal static partial class CommerceIntegrationTests
{
    internal static async Task BeastTicketPurchaseTcp()
    {
        string folder=Path.Combine(Program.Work,"beast-ticket-purchase");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();
        await Seed(path);Sql(path,"UPDATE local_entry_characters SET gold=50000,town=40,area=3");var catalog=AvatarConversionTests.BeastShop();
        var buyer=TownRouteCatalogTests.Character(100) with {Town=40,Area=3};var offer=catalog.ResolveNpc(buyer,30,33,AvatarConversionTests.BeastTicket);Guid uid;
        await using(var f=await Fixture.Create(folder,path,commerce:catalog,items:new NpcPurchaseTests.Items(offer)))
        {
            using var socket=await f.Open();await Enter(socket);byte[] request=Convert.FromHexString("D9953F1D01000000210000001E00000000");
            Sql(path,"CREATE TRIGGER reject_beast_purchase BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic grant rollback'");
            await Send(socket,21,request,40);Check.Equal((byte)0,(await Expected(socket,1,21,40)).Body[0]);
            Check.Bytes(LocalServerNoticePackets.Announcement("购买未完成，请稍后重试。"),(await Expected(socket,0,488,40)).Body);
            Check.Equal(50000L,(await f.Store.ReadAssetsAsync(f.Account,default)).Gold);Sql(path,"DROP TRIGGER reject_beast_purchase");
            await Send(socket,21,request,41);var ack=(await Expected(socket,1,21,41)).Body;Check.Equal((byte)1,ack[0]);Check.Equal(40000u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(1)));
            Check.Equal(AvatarConversionTests.BeastTicket,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(19)));await Expected(socket,0,13,41);
            var saved=await f.Store.ReadAssetsAsync(f.Account,default);var item=saved.Items.Single(x=>x.Template.TemplateId==AvatarConversionTests.BeastTicket);uid=item.InstanceId;
            Check.Equal(1u,item.Count);Check.Equal((ushort)65,item.Slot);Check.Equal(item.Slot,BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(17)));long revision=saved.Revision;
            await Send(socket,21,request,41);Check.Equal((byte)1,(await Expected(socket,1,21,41)).Body[0]);await Expected(socket,0,13,41);
            Check.Equal(revision,(await f.Store.ReadAssetsAsync(f.Account,default)).Revision);
        }
        await using(var f=await Fixture.Create(folder,path,commerce:catalog,items:new NpcPurchaseTests.Items(offer)))
        {
            using var socket=await f.Open();await Enter(socket);var saved=await f.Store.ReadAssetsAsync(f.Account,default);
            Check.Equal(40000L,saved.Gold);Check.Equal(uid,saved.Items.Single(x=>x.Template.TemplateId==AvatarConversionTests.BeastTicket).InstanceId);
        }
    }
}
