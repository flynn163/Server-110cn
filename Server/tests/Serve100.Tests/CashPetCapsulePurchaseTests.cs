using MySqlConnector;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CashPetCapsulePurchaseTests
{
    internal const uint Sku=102237,Source=2683241,Code=70052;
    internal const string Row="102237 2683241 1 0 0 9800 `capsule` 0 70052";
    internal const string Definition="[name]\n`Synthetic empty pet capsule`\n[stackable type]\n`[etc]` 0\n[attach type]\n`[trade]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[impossible contents]\n`gift`\n[/impossible contents]\n";
    internal static LocalItemTemplate Template=>LocalPvfGiftItemTemplates.Parse(Source,false,Definition,
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Definition))));
    internal sealed class Items:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==Source?Template:new CommerceIntegrationTests.Items().Get(id);}
    internal static LocalCommerceCatalog Catalog(string row=Row,string policy="",string definition=Definition)
        =>CashOrdinaryPurchaseTests.Catalog(row:row,policy:policy,definition:definition,source:Source,section:"creature");
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Pet capsule MySQL atomic purchase rollback duplicate cross-character cold history and N68 restoration",CommerceIntegrationTests.PetCapsulePurchase);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Pet capsule PVF price complete source and account-once code exclude unrelated policies",Resources);
        yield return("Pet capsule capacity and funds refusals leave account-once qualification untouched",Rejections);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual pet capsule SKU102237 prepares price source and N68 account code without N851",Actual);}
    private static Task Resources()
    {
        var catalog=Catalog();var offer=catalog.ResolveCash(CashOwlPurchaseTests.Character,Sku);
        Check.Equal(Source,offer.TemplateId);Check.Equal(1u,offer.Count);Check.Equal(9800u,offer.Cera);
        Check.Equal(Code,offer.AccountRestriction);Check.Equal(1u,offer.AccountLimit);Check.Equal(LocalCashPurchasePeriod.Lifetime,offer.AccountPeriod);
        Check.True(catalog.AccountPurchaseCodes.SetEquals(new[]{Code}));Check.True(!catalog.CashPurchaseLimits.ContainsKey(Code)&&!catalog.CashPurchasePolicies.ContainsKey(Code));
        Check.Equal(9700u,Catalog(row:Row.Replace("9800","9700")).ResolveCash(CashOwlPurchaseTests.Character,Sku).Cera);
        foreach(string row in new[]{Row.Replace("70052","70053"),Row.Replace("2683241 1","2683241 2"),Row.Replace("0 70052","99 70052"),Row.Replace("1 0 0 9800","1 1 0 9800")})
            Check.Throws<InvalidDataException>(()=>Catalog(row:row).ResolveCash(CashOwlPurchaseTests.Character,Sku));
        foreach(string policy in new[]{"[buy restrict item]\n7 102237 101 1 1\n[/buy restrict item]\n","[buy only cera point]\n2683241\n[/buy only cera point]\n","[return user buy restrict code]\n70052\n[/return user buy restrict code]\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(policy:policy).ResolveCash(CashOwlPurchaseTests.Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(definition:Definition.Replace("`[etc]` 0","`[creature]` 1")).ResolveCash(CashOwlPurchaseTests.Character,Sku));
        Check.Bytes(Convert.FromHexString("000100A4110100"),LocalCommercePackets.PurchasedCodes([Code]));
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.PurchasedCodes([Code,Code]));
        return Task.CompletedTask;
    }
    private static Task Rejections()
    {
        var owner=Guid.NewGuid();var character=CashOwlPurchaseTests.Character;
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(owner,1,character.Id,0,[]){Cera=100000};var catalog=Catalog();var items=new Items();
        ImmutableArray<LocalCashBuySelection> cart=[new(Sku,0,0,0)];
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,assets with {Cera=9799},cart,DateTimeOffset.UtcNow,catalog,items,null));
        var filler=new CommerceIntegrationTests.Items().Get(10)!;
        var full=assets with {Items=Enumerable.Range(65,56).Select(slot=>new LocalItemAsset(Guid.NewGuid(),filler,1,0,(ushort)slot,new(0,0),new byte[119].ToImmutableArray(),[])).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(account,full,cart,DateTimeOffset.UtcNow,catalog,items,null));
        Check.True(assets.CashPurchases.IsEmpty&&full.CashPurchases.IsEmpty);Check.Equal(100000L,full.Cera);
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();var items=new LocalPvfItemTemplates(provider);
        catalog.PrepareGiftBoxes(catalog.TemplateIds,items);items.Prepare(catalog.TemplateIds);
        var offer=catalog.ResolveCash(CashOwlPurchaseTests.Character,Sku);Check.Equal(Source,offer.TemplateId);Check.Equal(9800u,offer.Cera);Check.Equal(1u,offer.Count);
        Check.Equal(Code,offer.AccountRestriction);Check.Equal(LocalCashPurchasePeriod.Lifetime,offer.AccountPeriod);
        Check.True(catalog.AccountPurchaseCodes.Contains(Code)&&!catalog.CashPurchaseLimits.ContainsKey(Code));
        var template=items.Get(Source)!;Check.True(template.PvfGiftItem&&!template.PetConsumable&&!template.CashPackage);
        Check.Equal((ushort)65,template.FirstBagSlot);Check.Equal((ushort)120,template.LastBagSlot);
        Check.True(template.ResourceExpiration is null&&template.RelativeLifetimeSeconds==0);
        Check.Equal("64483CC115FF38495FF316CDB60150C20600735FE72D4FFB2236D174227E0D2F",template.ResourceHash);
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    private sealed class CapsuleProjectionInner:IFrameHandler
    {public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>ValueTask.FromResult(new RouteResult("CapsuleProjectionFixture"));}
    internal static async Task PetCapsulePurchase()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await SeedOwl(path);
        var store=(await path.OpenStoreAsync());var catalog=CashPetCapsulePurchaseTests.Catalog();var items=new CashPetCapsulePurchaseTests.Items();
        var now=new DateTimeOffset(2026,10,19,12,0,0,TimeSpan.FromHours(8));
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,120);
        var handler=LocalCommerceModule.WithCatalog([new(key,new CapsuleProjectionInner())],catalog).Single().Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,120,1,[]),TransportKind.Game,PacketDirection.ClientToServer);
        var frames=new List<WirePacket>();bool fail=false;Guid capsuleUid=Guid.Empty;
        ValueTask Send(byte[] bytes,CancellationToken token)
        {var frame=PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);if(fail&&frame.Opcode==68)throw new IOException("capsule send failure");frames.Add(frame);return ValueTask.CompletedTask;}
        await using(var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,items,new LocalEntryExecutor(store,new Characters()),clock:()=>now)))
        {
            await Enter(owner);var context=new RouteContext(owner,Send,(_,_)=>ValueTask.CompletedTask);
            await handler.HandleAsync(packet,context,default);Check.Equal(0,frames.Count);
            var before=await store.ReadAssetsAsync(Account(owner),default);string facts=CashCartFacts(path);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(3500,[102237,102237]))).Result);
            Check.Equal(facts,CashCartFacts(path));
            Sql(path,"CREATE TRIGGER reject_capsule BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='capsule rollback'");
            Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(owner,new LocalCashBuyCommand(3501,102237))).Result);
            Check.Equal(facts,CashCartFacts(path));Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            Sql(path,"DROP TRIGGER reject_capsule");
            var bought=await Run(owner,new LocalCashBuyCommand(3502,102237));Check.Equal(LocalCommerceStatus.CashBought,bought.Result);
            Check.Equal(90200L,bought.Assets!.Cera);Check.Equal(new LocalCashPurchaseCount(1,1),bought.Assets.CashPurchases[70052]);
            var item=bought.Assets.Items.Single();capsuleUid=item.InstanceId;Check.Equal(2683241u,item.Template.TemplateId);Check.Equal(1u,item.Count);Check.Equal((byte)0,item.Location);
            Check.True(item.Detail.IsEmpty&&item.Attributes.ExpiresAt is null);Check.Equal((ushort)65,item.Slot);
            Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,new LocalCashBuyCommand(3502,102237))).Result);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(3503,102237))).Result);
            await handler.HandleAsync(packet,context,default);Check.Bytes(Convert.FromHexString("000100A4110100"),frames.Single().Body);frames.Clear();
            await handler.HandleAsync(packet,context,default);Check.Equal(0,frames.Count);
            Check.True(!CashOwlPurchaseTests.Read851(LocalCommerceModule.CashLimitsPacket(bought.Assets,catalog.CashPurchaseLimits,policies:catalog.CashPurchasePolicies)).ContainsKey(70052));
            await owner.SubmitAsync(new LocalReturnCommand());await OwlSelect(owner,1);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(3504,102237))).Result);
            Check.Equal(90200L,(await store.ReadAssetsAsync(Account(owner),default)).Cera);
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        // Offline test-owned source removal proves the history is independent of item possession.
        Sql(path,$"DELETE FROM local_item_assets WHERE instance_id='{capsuleUid:N}'");
        var cold=(await path.RestartStoreAsync());await cold.InitializeLocalEntryAsync(default);now=now.AddYears(1);
        await using var reopened=new GameSession(8,new LocalCommerceExecutor(cold,catalog,items,new LocalAssetsExecutor(cold,new LocalEntryExecutor(cold,new Characters())),clock:()=>now));
        await Enter(reopened);Check.True((await cold.ReadAssetsAsync(Account(reopened),default)).Items.IsEmpty);
        // Production's initial-town route loads and publishes assets before WithCatalog projects history.
        await reopened.SubmitAsync(new LocalAssetsReadCommand());
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(reopened,new LocalCashBuyCommand(3505,102237))).Result);
        var nextContext=new RouteContext(reopened,Send,(_,_)=>ValueTask.CompletedTask);fail=true;
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,nextContext,default));
        fail=false;await handler.HandleAsync(packet,nextContext,default);Check.Bytes(Convert.FromHexString("000100A4110100"),frames.Single().Body);frames.Clear();
        await handler.HandleAsync(packet,nextContext,default);Check.Equal(0,frames.Count);
        Check.Equal(new LocalCashPurchaseCount(1,1),(await cold.ReadAssetsAsync(Account(reopened),default)).CashPurchases[70052]);
    }
}
