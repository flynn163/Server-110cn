using MySqlConnector;
using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task NpcPurchaseRejectionDiagnostics()
    {
        var catalog=NpcPurchaseTests.Catalog();
        await using var database=await CommerceTestDatabase.CreateAsync();await using var seeded=await QuestCinematicTests.Fixture.CreateMySql(database:database.Database);
        await NpcPurchaseTests.Seed(seeded,catalog,DateTimeOffset.UtcNow,12);
        var offer=NpcPurchaseTests.Offer(catalog,seeded.Account.Selected!);
        var product=offer.Purchase!.Product;
        uint slots=(uint)LocalItemQuickSlots.AcquisitionSlots(product,seeded.Assets).Count();
        var full=LocalAssetMutations.PlanChange(seeded.Account,seeded.Assets,[],
            [LocalGiftBoxRules.Grant(product,slots*product.StackLimit,DateTimeOffset.UtcNow)],new());
        using(var fill=await seeded.AssetsStore.PrepareGameplayChangeAsync(seeded.Account,seeded.Assets,seeded.Account.Selected!,full,default))
        {fill.Commit();seeded.Account=fill.ProposedAccount;seeded.Assets=fill.ProposedAssets;}
        await seeded.EntryStore.ReleaseOwnerAsync(seeded.Account.OwnerGuid,default);
        string folder=Path.Combine(Program.Work,"npc-rejection-diagnostics-tcp");
        Directory.CreateDirectory(folder);
        await seeded.DisposeAsync();
        (ushort Sequence,string Body,uint Template,uint Shop,string Stage,string? Message)[] requests=
        [
            (41,"0B00000001000000020000000100000000",11,2,"ProductCatalog","该商品在当前商店不可购买。"),
            (42,"0A00000001000000030000000100000000",10,3,"MerchantEligibility","当前地点或剧情阶段无法使用该商店。"),
            (43,"0A00000009000000020000000100000000",10,2,"PurchaseRules","购买所需材料不足。"),
            (44,"0A00000065000000020000000100000000",10,2,"PurchaseRules","购买所需金币不足。"),
            (45,"0A00000001000000020000000100000000",10,2,"PurchaseRules",null)
        ];
        byte job;
        await using(var fixture=await Fixture.Create(folder,database,commerce:catalog,items:new NpcPurchaseTests.Items(offer)))
        {
            using var socket=await fixture.Open();await Enter(socket,commonInventory:true);
            job=fixture.Account.Selected!.Job;
            var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            foreach(var request in requests)
            {
                await Send(socket,21,Convert.FromHexString(request.Body),request.Sequence);
                Check.Bytes([0,request.Message is null?(byte)4:(byte)0,0],(await Expected(socket,1,21,request.Sequence)).Body);
                if(request.Message is {} message)
                    Check.Bytes(Serve100.Protocol.LocalServerNoticePackets.Announcement(message),(await Expected(socket,0,488,request.Sequence)).Body);
            }
            var after=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.True(LocalItemRules.SameAssets(before,after));
            Check.Equal(before.Revision,after.Revision);
        }
        var traces=File.ReadLines(Path.Combine(folder,"frames.jsonl")).Select(line=>JsonSerializer.Deserialize<JsonElement>(line))
            .Where(row=>row.GetProperty("Opcode") is {ValueKind:JsonValueKind.Number} opcode&&opcode.GetInt32()==21).ToArray();
        foreach(var request in requests)
        {
            var requestTraces=traces.Where(row=>row.GetProperty("Context").GetProperty("RequestSequence").GetInt32()==request.Sequence).ToArray();
            var received=requestTraces.Single(row=>row.GetProperty("Outcome").GetString()=="Received");
            var sent=requestTraces.Single(row=>row.GetProperty("Outcome").GetString()=="Sent");
            var rejected=requestTraces.Single(row=>row.GetProperty("Outcome").GetString()=="LocalCommerceRejected"
                &&row.GetProperty("Detail").GetString()!.StartsWith('{'));
            using var detail=JsonDocument.Parse(rejected.GetProperty("Detail").GetString()!);
            var values=detail.RootElement;
            Check.True(values.TryGetProperty("Stage",out var stage),"NPC rejection is missing its structured stage");
            Check.Equal(request.Stage,stage.GetString());
            Check.Equal(1u,values.GetProperty("Npc").GetUInt32());
            Check.Equal(request.Shop,values.GetProperty("Shop").GetUInt32());
            Check.Equal(request.Template,values.GetProperty("Template").GetUInt32());
            Check.Equal(job,values.GetProperty("Job").GetByte());
            string? traceId=received.GetProperty("Context").GetProperty("TraceId").GetString();
            Check.True(!string.IsNullOrEmpty(traceId));
            Check.Equal(traceId,rejected.GetProperty("Context").GetProperty("RequestTraceId").GetString());
            Check.Equal(traceId,sent.GetProperty("Context").GetProperty("RequestTraceId").GetString());
        }
    }
    internal static async Task NpcCommonProductTcp()
    {
        var catalog=NpcPurchaseTests.Catalog(common:false,commonProduct:true);
        await using var database=await CommerceTestDatabase.CreateAsync();await using var seeded=await QuestCinematicTests.Fixture.CreateMySql(database:database.Database);await NpcPurchaseTests.Seed(seeded,catalog,DateTimeOffset.UtcNow,12);
        var offer=NpcPurchaseTests.Offer(catalog,seeded.Account.Selected!);Check.True(offer.Purchase!.Product.AccountCommonInventory);
        await seeded.EntryStore.ReleaseOwnerAsync(seeded.Account.OwnerGuid,default);
        string folder=Path.Combine(Program.Work,"npc-common-product-tcp");Directory.CreateDirectory(folder);await seeded.DisposeAsync();
        Guid item;
        await using(var fixture=await Fixture.Create(folder,database,commerce:catalog,items:new NpcPurchaseTests.Items(offer)))
        {
            using var socket=await fixture.Open();await Enter(socket);
            await Send(socket,21,Convert.FromHexString("0A00000002000000020000000100000000"),30);
            var ack=(await Expected(socket,1,21,30)).Body;Check.Equal(171,ack.Length);Check.Equal((byte)1,ack[0]);
            Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(17)));Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(19)));
            Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(23)));
            var common=(await Expected(socket,0,13,30)).Body;Check.Equal(156,common.Length);Check.Equal((byte)45,common[0]);
            Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(common.AsSpan(1)));Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(common.AsSpan(5)));
            Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(common.AsSpan(9)));Check.Equal((byte)0,(await Expected(socket,0,13,30)).Body[0]);
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var product=saved.Items.Single(r=>r.Template.TemplateId==10);
            item=product.InstanceId;Check.Equal((byte)45,product.Location);Check.Equal(490L,saved.Gold);Check.Equal(6L,saved.Items.Where(r=>r.Template.TemplateId==11).Sum(r=>(long)r.Count));
        }
        await using(var restarted=await Fixture.Create(folder,database,commerce:catalog,items:new NpcPurchaseTests.Items(offer)))
        {
            using var socket=await restarted.Open();await Enter(socket,commonInventory:true);
            var saved=await restarted.Store.ReadAssetsAsync(restarted.Account,default);var product=saved.Items.Single(r=>r.Template.TemplateId==10);
            Check.Equal(item,product.InstanceId);Check.Equal((byte)45,product.Location);Check.Equal(2u,product.Count);
        }
    }
    internal static async Task NpcPurchasesTcp()
    {
        foreach(bool limited in new[]{false,true})
        {
            var catalog=NpcPurchaseTests.Catalog(limited?NpcPurchaseTests.Quota(false,"weekly"):"");
            await using var database=await CommerceTestDatabase.CreateAsync();await using var seeded=await QuestCinematicTests.Fixture.CreateMySql(database:database.Database);await NpcPurchaseTests.Seed(seeded,catalog,DateTimeOffset.UtcNow,12);
            var offer=NpcPurchaseTests.Offer(catalog,seeded.Account.Selected!);
            await seeded.EntryStore.ReleaseOwnerAsync(seeded.Account.OwnerGuid,default);
            string folder=Path.Combine(Program.Work,"npc-purchase-tcp-"+limited);Directory.CreateDirectory(folder);
            await seeded.DisposeAsync();
            byte[] request=Convert.FromHexString("0A00000002000000020000000100000000");
            byte[] counts=Convert.FromHexString(limited?"01010000000A00000002000000000000000000000000000000":"0100000000000000000000000000000000");
            Guid item;
            await using(var fixture=await Fixture.Create(folder,database,commerce:catalog,items:new NpcPurchaseTests.Items(offer)))
            {
                using var socket=await fixture.Open();await Enter(socket,commonInventory:true);
                await Send(socket,21,request,30);var ack=(await Expected(socket,1,21,30)).Body;
                Check.Equal(171,ack.Length);Check.Equal((byte)1,ack[0]);Check.Equal(490u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(1)));
                Check.Equal((ushort)65,BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(17)));
                Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(19)));Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(23)));
                if(limited)Check.Bytes(counts,(await Expected(socket,1,707,30)).Body);
                Check.Equal((byte)45,(await Expected(socket,0,13,30)).Body[0]);Check.Equal((byte)0,(await Expected(socket,0,13,30)).Body[0]);
                await Send(socket,707,[1,0,0,0],31);Check.Bytes(counts,(await Expected(socket,1,707,31)).Body);
                var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var product=saved.Items.Single(r=>r.Template.TemplateId==10);item=product.InstanceId;
                Check.Equal(8u,saved.Items.Single(r=>r.Location==45).Count);Check.True(product.Attributes.ExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                if(limited)
                {
                    long revision=saved.Revision;await Send(socket,21,request,32);Check.Bytes([0,0,0],(await Expected(socket,1,21,32)).Body);
                    Check.Bytes(Serve100.Protocol.LocalServerNoticePackets.Announcement("该商品已达到购买上限。"),(await Expected(socket,0,488,32)).Body);
                    Check.Equal(revision,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Revision);
                }
            }
            await using(var restarted=await Fixture.Create(folder,database,commerce:catalog,items:new NpcPurchaseTests.Items(offer)))
            {
                using var socket=await restarted.Open();await Enter(socket,commonInventory:true);
                await Send(socket,707,[1,0,0,0],33);Check.Bytes(counts,(await Expected(socket,1,707,33)).Body);
                var saved=await restarted.Store.ReadAssetsAsync(restarted.Account,default);
                Check.Equal(item,saved.Items.Single(r=>r.Template.TemplateId==10).InstanceId);Check.Equal(490L,saved.Gold);
            }
        }
    }
}
