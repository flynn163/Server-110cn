using MySqlConnector;
namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static async Task TownShopTcp()
    {
        string folder=Path.Combine(Program.Work,"town-commerce-tcp");Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        Sql(path,"UPDATE local_entry_characters SET town=40,area=4,revision=revision+1");
        var catalog=TownCommerceTests.Fixture((texts,_)=>
        {
            texts["town/region.twn"]=texts["town/region.twn"].Replace(TownCommerceTests.Permission,"[need level]\n1\n");
            texts["itemshop/local.shp"]=texts["itemshop/local.shp"].Replace("[NPC]\n1","[NPC]\n2");
        });
        await using(var fixture=await Fixture.Create(folder,path,commerce:catalog))
        {
            using var socket=await fixture.Open();await Enter(socket);
            await Send(socket,21,Convert.FromHexString("0A00000008000000020000000200000000"),30);
            await Expected(socket,1,21,30);await Expected(socket,0,14,30);AssertBag((await Expected(socket,0,13,30)).Body,460,8);
            await Send(socket,22,Convert.FromHexString("0200000002000000010041000100000084000000"),31);
            Check.Bytes(Convert.FromHexString("01CE0100000100000000410001000000"),(await Expected(socket,1,22,31)).Body);
            AssertBag((await Expected(socket,0,13,31)).Body,462,7);long revision=fixture.Account.Selected!.Revision;
            await Send(socket,22,Convert.FromHexString("0200000003000000010041000100000084000000"),32);
            Check.Bytes([0,4,0],(await Expected(socket,1,22,32)).Body);Check.Equal(revision,fixture.Account.Selected!.Revision);
            Check.Bytes(Serve100.Protocol.LocalServerNoticePackets.Announcement("出售失败：当前商店不可用，请重新打开可交易的NPC商店。"),(await Expected(socket,0,488,32)).Body);
            byte[] batch=Convert.FromHexString("02000000020000000200410001000000840000000042000200000088000000");
            await Send(socket,22,batch,33);var ack=await Expected(socket,1,22,33);
            Check.Bytes(Convert.FromHexString("01D4010000020000000041000100000000420002000000"),ack.Body);
            AssertBag((await Expected(socket,0,13,33)).Body,468,4);revision=fixture.Account.Selected!.Revision;
            await Send(socket,22,batch,33);Check.Bytes(ack.Body,(await Expected(socket,1,22,33)).Body);
            AssertBag((await Expected(socket,0,13,33)).Body,468,4);Check.Equal(revision,fixture.Account.Selected!.Revision);
        }
        await using(var restarted=await Fixture.Create(folder,path,commerce:catalog))
        {using var socket=await restarted.Open();AssertBag((await Enter(socket)).Body,468,4);}
    }
}
