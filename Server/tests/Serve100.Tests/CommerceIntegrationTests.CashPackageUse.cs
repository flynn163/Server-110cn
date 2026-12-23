using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static IEnumerable<(string,Func<Task>)> CashPackageUseCases()
    {
        yield return("110CN B104 shop unopened cash package cannot grant three rewards",()=>PackageSlot(97,0,false));
        yield return("110CN B104 shop unopened saint package cannot grant mixed rewards",()=>PackageSlot(97,0,true));
        yield return("110CN B104 shop expanded saint package grants all ten rewards",()=>PackageSlot(97,8,true));
        yield return("110CN B104 shop quick package grants all three rewards",()=>PackageSlot(3,0,false));
        yield return("Cash package open native510 vectors and exact expiry reward contract",()=>{PackageUseVectors();return Task.CompletedTask;});
    }
    private static Task PackageSlot(ushort slot,ushort expansion,bool saint)
    {
        var catalog=CommerceTests.FixtureCatalog(cashServices:true,saintPackage:saint);
        var offer=catalog.ResolvePackage(saint?490709585u:490709749u);
        var now=DateTimeOffset.FromUnixTimeSeconds(1800000000);
        var character=new LocalCharacter(1,0,"Package",0,110,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,100,100,5,0,new string('A',64));
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var grant=LocalGiftBoxRules.Grant(offer.Template,1,now);
        var source=new LocalItemAsset(Guid.NewGuid(),offer.Template,1,0,slot,grant.Attributes,grant.Raw119,[]);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]){Items=[source],BagExpansion=expansion};
        LocalAssetsRules.Validate(before,account);
        if(slot==97&&expansion==0)
            Check.Throws<InvalidDataException>(()=>LocalCashPackageRules.Open(account,before,slot,offer,now));
        else
        {
            var next=LocalCashPackageRules.Open(account,before,slot,offer,now);
            Check.Equal(saint?10:3,next.Items.Length);
            Check.True(next.Items.All(i=>i.InstanceId!=source.InstanceId));
            foreach(var expected in offer.Contents)
                Check.Equal(expected.Count,next.Items.Single(i=>i.Template.TemplateId==expected.Template.TemplateId).Count);
        }
        return Task.CompletedTask;
    }
    private static void PackageUseVectors()
    {
        Check.Equal((ushort)67,LocalCommercePackets.ReadCashPackageOpen(Convert.FromHexString("430000")));
        Check.Bytes(Convert.FromHexString("014300"),LocalCommercePackets.CashPackageOpened(67));
        Check.Bytes(Convert.FromHexString("001600"),LocalCommercePackets.Rejected(22));
        foreach(string bad in new[]{"4300","43000000","4300010100000000","400000"})
            Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashPackageOpen(Convert.FromHexString(bad)));
        var package=CommerceTests.FixtureCatalog(cashServices:true).ResolvePackage(490709749);
        Check.Equal(3,package.Contents.Length);Check.Equal((byte)100,package.Contents[1].Template.MinimumLevel);
        Check.Equal(1918159200L,package.Contents[0].Template.ResourceExpiration!.Value);
        Check.Equal(1919368800L,package.Contents[1].Template.ResourceExpiration!.Value);
        Check.Equal(2u,package.Contents[1].Count);
        var reward=package.Contents[0].Template;var raw=new byte[119];BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),1918159200);
        var row=new LocalItemAsset(Guid.NewGuid(),reward,1,0,65,new(0,0,ExpiresAt:1918159200),raw.ToImmutableArray(),[]);
        Check.True(LocalItemRules.OrdinaryNew(row));Check.True(!LocalItemRules.OrdinaryNew(row with {Attributes=row.Attributes with {ExpiresAt=1918159201}}));
        raw[60]=1;Check.True(!LocalItemRules.OrdinaryNew(row with {Raw119=raw.ToImmutableArray()}));
    }
    private static async Task PackageUseStorage(bool saint=false)
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        Sql(path,"UPDATE local_entry_accounts SET cera=40000,asset_revision=asset_revision+1");
        var store=(await path.OpenStoreAsync());var catalog=CommerceTests.FixtureCatalog(cashServices:true,saintPackage:saint);LocalAssetsSnapshot committed;
        await using(var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters()))))
        {
            await Enter(owner);var bought=await Run(owner,new LocalCashBuyCommand(800,saint?106034u:106036u));
            var before=bought.Assets!;var source=before.Items.Single();
            var fill=before with {Items=before.Items.AddRange(LocalItemQuickSlots.AcquisitionSlots(source.Template,before).Where(slot=>slot!=source.Slot).Select(slot=>new LocalItemAsset(Guid.NewGuid(),new Items().Get(10)!,5,0,(ushort)slot,new(0,0),new byte[119].ToImmutableArray(),[])))};
            Check.Throws<InvalidDataException>(()=>LocalCashPackageRules.Open(Account(owner),fill,source.Slot,catalog.ResolvePackage(source.Template.TemplateId),DateTimeOffset.UtcNow));
            Check.Throws<InvalidDataException>(()=>LocalCashPackageRules.Open(Account(owner),before with {Items=[source with {Attributes=source.Attributes with {Locked=true}}]},source.Slot,catalog.ResolvePackage(source.Template.TemplateId),DateTimeOffset.UtcNow));
            Check.Throws<InvalidDataException>(()=>LocalCashPackageRules.Open(Account(owner),before,source.Slot,catalog.ResolvePackage(source.Template.TemplateId),DateTimeOffset.FromUnixTimeSeconds(1918159200)));
            if(saint)
            {
                var material=catalog.ResolvePackage(490709585).Contents.Single(row=>row.Template.TemplateId==490709628).Template;
                var raw=new byte[119];BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)material.ResourceExpiration!.Value));
                var fullMaterials=before with {Items=before.Items.AddRange(Enumerable.Range(121,32).Select(slot=>
                    new LocalItemAsset(Guid.NewGuid(),material,material.StackLimit,0,(ushort)slot,new(0,0,ExpiresAt:material.ResourceExpiration),raw.ToImmutableArray(),[])))};
                Check.Throws<InvalidDataException>(()=>LocalCashPackageRules.Open(Account(owner),fullMaterials,source.Slot,catalog.ResolvePackage(490709585),DateTimeOffset.UtcNow));
            }
            Sql(path,"CREATE TRIGGER reject_package_reward BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')="+(saint?490709625:490709751)+" THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='package rollback'; END IF; END");
            var failed=await Run(owner,new LocalCashPackageOpenCommand(801,source.Slot));Check.True(failed.Result==LocalCommerceStatus.PersistenceFailure,failed.Result+": "+failed.Reason);
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            Sql(path,"DROP TRIGGER reject_package_reward");
            var opened=await Run(owner,new LocalCashPackageOpenCommand(801,source.Slot));Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);
            committed=opened.Assets!;Check.Equal(saint?10:3,committed.Items.Length);Check.Equal(saint?14u:4u,committed.Items.Aggregate(0u,(n,r)=>n+r.Count));
            Check.Equal(before.Cera,committed.Cera);Check.True(committed.Items.All(r=>r.InstanceId!=source.InstanceId));
            Check.Equal(saint?5u:2u,committed.Items.Single(r=>r.Template.TemplateId==(saint?490709628u:490709751u)).Count);
            if(saint)
            {
                Check.Equal((ushort)121,committed.Items.Single(r=>r.Template.TemplateId==490709628).Slot);
                Check.True(committed.Items.Where(r=>r.Template.TemplateId!=490709628).Select(r=>r.Slot).Order().SequenceEqual(new ushort[]{3,4,5,6,7,8,65,66,67}));
                Check.Equal(1902348000L,committed.Items.Single(r=>r.Template.TemplateId==490709586).Attributes.ExpiresAt!.Value);
                foreach(var row in committed.Items)
                {
                    Check.True(LocalItemRules.OrdinaryNew(row));Check.Equal((byte)0,row.Raw119[13]);
                    Check.Equal((int)row.Attributes.ExpiresAt!.Value,BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4)));
                }
            }
            Check.True(committed.Items.All(r=>r.Attributes.ExpiresAt==r.Template.ResourceExpiration));
            Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,new LocalCashPackageOpenCommand(801,source.Slot))).Result);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashPackageOpenCommand(802,source.Slot))).Result);
            Check.True(LocalItemRules.SameAssets(committed,await store.ReadAssetsAsync(Account(owner),default)));
        }
        await using var reopened=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters())));
        await Enter(reopened);var restored=await store.ReadAssetsAsync(Account(reopened),default);
        foreach(var row in committed.Items)Check.True(LocalItemRules.Same(row,restored.Items.Single(r=>r.InstanceId==row.InstanceId)));
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(reopened,new LocalCashPackageOpenCommand(801,65))).Result);
    }
    private static async Task PackageUseTcp(bool saint=false)
    {
        string folder=Path.Combine(Program.Work,saint?"saint-use-tcp":"package-use-tcp");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();
        await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cera=40000,asset_revision=asset_revision+1");
        await using var fixture=await Fixture.Create(folder,path,commerce:CommerceTests.FixtureCatalog(cashServices:true,saintPackage:saint));
        using(var socket=await fixture.Open())
        {
            await Enter(socket);await Send(socket,64,CommerceTests.CashCartBody(saint?106034u:106036u),810);
            await Expected(socket,1,64,810);await Expected(socket,0,53,810);AssertMileageSnapshot((await Expected(socket,0,413,810)).Body);await Expected(socket,0,13,810);
            if(!saint)await Expected(socket,0,851,810);
            await Send(socket,510,Convert.FromHexString("410000"),811);
            Check.Bytes(Convert.FromHexString("014100"),(await Expected(socket,1,510,811)).Body);
            byte[] bag=(await Expected(socket,0,13,811)).Body;Check.Equal(saint?(ushort)12:(ushort)5,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
            Check.Equal(saint?490709620u:490709750u,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(5+2*153+2)));
            await CashCartBarrier(socket,812);
        }
        using var reconnected=await fixture.Open();await Enter(reconnected,cashLimits:!saint);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(saint?10:3,saved.Items.Length);
        await Send(reconnected,510,Convert.FromHexString("410000"),813);
        await GiftRefused(reconnected,510,813);await CashCartBarrier(reconnected,814);
    }
    private static async Task DisguisePurchase()
    {
        string folder=Path.Combine(Program.Work,"cash-disguise-tcp");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();
        await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cera=60000,asset_revision=asset_revision+1");
        await using var fixture=await Fixture.Create(folder,path,commerce:CommerceTests.FixtureCatalog(cashServices:true));
        using var socket=await fixture.Open();await Enter(socket);string before=CashCartFacts(path);
        Sql(path,"CREATE TRIGGER reject_disguise_bonus BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')=490708134 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='bonus rollback'; END IF; END");
        await Send(socket,64,CommerceTests.CashCartBody(105875),820);
        Check.Bytes(CashCartFailure(105875,20),(await Expected(socket,1,64,820)).Body);await CashCartBarrier(socket,821);Check.Equal(before,CashCartFacts(path));
        Sql(path,"DROP TRIGGER reject_disguise_bonus");
        await Send(socket,64,CommerceTests.CashCartBody(105875),822);
        Check.Bytes(CashCartAck(105875,0,0),(await Expected(socket,1,64,822)).Body);
        Check.Equal(10000u,BinaryPrimitives.ReadUInt32LittleEndian((await Expected(socket,0,53,822)).Body.AsSpan(1)));AssertMileageSnapshot((await Expected(socket,0,413,822)).Body);
        await Expected(socket,0,13,822);await CashCartBarrier(socket,823);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(3,saved.Items.Length);
        foreach(uint id in new uint[]{490708126,490708133,490708134})Check.Equal(100u,saved.Items.Single(r=>r.Template.TemplateId==id).Count);
        Check.Equal((ushort)121,saved.Items.Single(r=>r.Template.TemplateId==490708134).Slot);
        await Send(socket,64,CommerceTests.CashCartBody(105875),822);await Expected(socket,1,64,822);await Expected(socket,0,53,822);AssertMileageSnapshot((await Expected(socket,0,413,822)).Body);await Expected(socket,0,13,822);
        await CashCartBarrier(socket,824);Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
    }
}
