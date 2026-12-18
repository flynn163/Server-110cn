using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class SeriaExchangeTests
{
    internal const string Product="[name]\n`synthetic box`\n[grade]\n1\n[rarity]\n3\n[stackable type]\n`[booster]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stack limit]\n1000\n[expiration date]\n`2030-10-14 06:00:00`\n[booster info]\n[etc]\n1 490709559 1000 3\n[/etc]\n[/booster info]\n[purchase limit]\n`account` `daily` 1\n[/purchase limit]\n[need material]\n490709560 32\n[/need material]\n";
    internal const string Material="[name]\n`synthetic coin`\n[grade]\n1\n[rarity]\n2\n[stackable type]\n`[material]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[fatiguetime monthly delete]\n[stack in account common item inventory]\n";
    internal const string Shop="[NPC]\n2\n[type]\n`[etc shop]`\n[sell info]\n[tab]\n`coins`\n[item list]\n490709686\n[/item list]\n[/tab]\n[/sell info]\n[show account common inventory item on itemshop]\n490709560\n[/show account common inventory item on itemshop]\n";
    internal static LocalCommerceCatalog Catalog(string product=Product,string shop=Shop,ResourceBudgetPolicy? policy=null)
        =>CommerceTests.FixtureCatalog(budgetPolicy:policy,change:(texts,indices)=>
        {
            texts["town/local.twn"]="[area]\n1 `local.map`\n[permission]\n[need level]\n1\n[/permission]\n[/area]\n";
            texts["map/local.map"]="[NPC]\n2 `[left]` 455 125 0\n[/NPC]\n";
            texts["npc/seria.npc"]="[role]\n`[item shop]` 15\n[/role]\n";
            ((Dictionary<long,string>)indices["npc"])[2]="npc/seria.npc";
            ((Dictionary<long,string>)indices["itemshop"])[15]="itemshop/base.shp";
            texts["itemshop/base.shp"]=Shop.Replace("490709686","10");
            texts["itemshop/(r)equipmentshop7.shp"]=shop;
            foreach(var (id,text) in new[]{(490709686L,product),(490709560L,Material)})
            {string path=$"stackable/{id}.stk";texts[path]=text;((Dictionary<long,string>)indices["stackable"])[id]=path;}
        });
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Seria regional shop preserves native daily quota currency and rejects altered acquisition rules",Resources);
        yield return("110CN ordinary Seria shop has no legacy exchange and still rejects broken exchange rules",OrdinaryShop);
        yield return("110CN C21 Seria fallback cannot sell base-only products from a replaced shop",RegionalFallback);
        yield return("110CN C21 Seria exchange rejects generic checkout when currency validation fails",RejectedExchange);
    }
    private static Task RegionalFallback()
    {
        var c=new LocalCharacter(1,0,"test",0,20,0,1,new(ImmutableDictionary<string,long>.Empty),38,1,455,125,0,0,"");
        var regional=Catalog(policy:ResourceBudgetPolicy.Client110);
        Check.True(regional.SeriaExchange is not null);
        Check.True(!regional.NpcPurchaseOffers(c,2).Any(offer=>offer.TemplateId==10));
        Check.Throws<InvalidDataException>(()=>regional.ResolveNpc(c,2,15,10));
        Check.Throws<InvalidDataException>(()=>regional.ResolveNpc(c,0,15,10));
        Check.Throws<InvalidDataException>(()=>regional.ResolveNpc(c,0,15,LocalSeriaExchangeRules.Product));
        return Task.CompletedTask;
    }
    private static Task RejectedExchange()
    {
        var c=new LocalCharacter(1,0,"test",0,20,0,1,new(ImmutableDictionary<string,long>.Empty),38,1,455,125,0,0,"");
        var rejected=Catalog(shop:Shop.Replace("490709560","490708123"),policy:ResourceBudgetPolicy.Client110);
        Check.True(rejected.SeriaExchange is null);
        Check.True(rejected.MerchantGaps.Any(g=>g.Shop==15&&g.Stage=="ShopRules"));
        Check.Throws<InvalidDataException>(()=>rejected.ResolveNpc(c,2,15,LocalSeriaExchangeRules.Product));
        Check.Throws<InvalidDataException>(()=>rejected.ResolveNpc(c,0,15,LocalSeriaExchangeRules.Product));
        Check.True(!rejected.NpcPurchaseOffers(c,2).Any(offer=>offer.TemplateId==LocalSeriaExchangeRules.Product));
        var mixed=Catalog(shop:Shop.Replace("490709560","490708123").Replace("490709686","490709686 10"),policy:ResourceBudgetPolicy.Client110);
        Check.Equal(5u,mixed.ResolveNpc(c,2,15,10).UnitPrice);
        Check.Throws<InvalidDataException>(()=>mixed.ResolveNpc(c,2,15,LocalSeriaExchangeRules.Product));
        return Task.CompletedTask;
    }
    private static Task OrdinaryShop()
    {
        var policy=ResourceBudgetPolicy.Client110;
        string noCurrency=Shop[..Shop.IndexOf("[show account",StringComparison.Ordinal)];
        var regular=Catalog(shop:noCurrency.Replace("490709686","10"),policy:policy);
        Check.True(regular.SeriaExchange is null);
        Check.True(!regular.MerchantGaps.Any(g=>g.Shop==15),"Absent legacy exchange must not invalidate an ordinary shop");
        var c=new LocalCharacter(1,0,"test",0,20,0,1,new(ImmutableDictionary<string,long>.Empty),38,1,455,125,0,0,"");
        Check.Equal(5u,regular.ResolveNpc(c,2,15,10).UnitPrice);
        foreach(string invalid in new[]{noCurrency,Shop.Replace("490709560","490708123"),noCurrency+"[activation condition]\n1\n"})
        {
            var rejected=Catalog(shop:invalid,policy:policy);
            Check.True(rejected.SeriaExchange is null);
            Check.True(rejected.MerchantGaps.Any(g=>g.Shop==15&&g.Stage=="ShopRules"));
        }
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Seria exchange atomic MySQL coins gift quota rollback capacity replay reconnect and daily reset",Storage);
        yield return("Seria exchange real TCP21 and707 complete grant common inventory quota and cold reconnect",CommerceIntegrationTests.SeriaExchangeTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Seria actual regional PVF product gift and monthly account coin remain complete",Actual);}
    private static Task Resources()
    {
        var catalog=Catalog();var offer=catalog.SeriaExchange??throw new Exception(string.Join(";",catalog.MerchantGaps));
        Check.Equal(32u,offer.Cost);Check.Equal(1u,offer.Limit);Check.True(offer.Material.AccountCommonInventory);
        Check.True(offer.Material.FatigueTimeMonthlyDeletion);Check.Equal(1918159200L,offer.Product.ResourceExpiration!.Value);
        Check.True(catalog.TemplateIds.Contains(490709686));Check.True(catalog.TemplateIds.Contains(490709560));
        foreach(string changed in new[]{Product.Replace("32","31"),Product.Replace("daily","weekly"),Product+"[price]\n1\n",Product+"[unknown metadata]\n1\n"})
            Check.True(Catalog(product:changed).SeriaExchange is null);
        Check.True(Catalog(shop:Shop+"[activation condition]\n1\n").SeriaExchange is null);
        Check.True(Catalog(shop:Shop.Replace("490709560","490708123")).SeriaExchange is null);
        return Task.CompletedTask;
    }
    internal sealed class Items(LocalSeriaExchangeOffer offer):ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==490709686?offer.Product:id==490709560?offer.Material:new CommerceIntegrationTests.Items().Get(id);}
    internal static async Task SeedCoins(QuestCinematicTests.Fixture f,LocalSeriaExchangeOffer offer,DateTimeOffset now,uint count=64)
    {
        await f.Position(38,1,395,236);
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(offer.Material,count,now)],new());
        using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
    }
    private static async Task Storage()
    {
        var catalog=Catalog();var offer=catalog.SeriaExchange!;
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var zone=TimeSpan.FromHours(8);
        var local=DateTimeOffset.UtcNow.ToOffset(zone);
        var day=local.Day<=26?local.Date:new DateTime(local.Year,local.Month,1).AddMonths(1);
        var now=new DateTimeOffset(day.AddHours(16),zone);
        await SeedCoins(f,offer,now);
        var request=new LocalNpcBuyCommand(170,490709686,1,2,15);var proof=new LocalSeriaExchangeProof(request,now);
        var before=f.Assets;var next=LocalSeriaExchangeRules.Plan(f.Account,before,proof,catalog);
        Check.Equal(32u,next.Items.Single(r=>r.Location==45).Count);Check.Equal(1u,next.CashPurchases[LocalSeriaExchangeRules.Counter].Count);
        // Generic writes and forged partial plans cannot advance the reserved account counter.
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(f.Account,before,f.Account.Selected!,next));
        Check.Throws<InvalidDataException>(()=>LocalSeriaExchangeRules.Validate(f.Account,before,f.Account.Selected!,next with {Gold=1},proof,catalog));
        foreach(var invalid in new[]{request with {Count=2},request with {Shop=2},request with {Npc=1}})
            Check.Throws<InvalidDataException>(()=>LocalSeriaExchangeRules.Plan(f.Account,before,new(invalid,now),catalog));
        foreach(var coins in new[]{before.Items.Single() with {Count=31},before.Items.Single() with {Attributes=before.Items.Single().Attributes with {Locked=true}},
            before.Items.Single() with {Attributes=before.Items.Single().Attributes with {ExpiresAt=now.ToUnixTimeSeconds()-1}}})
            Check.Throws<InvalidDataException>(()=>LocalSeriaExchangeRules.Plan(f.Account,before with {Items=[coins]},proof,catalog));
        var occupied=Enumerable.Range(65,56).Concat(Enumerable.Range(3,6)).Select(slot=>new LocalItemAsset(Guid.NewGuid(),offer.Product,1000,0,(ushort)slot,
            LocalGiftBoxRules.Grant(offer.Product,1000,now).Attributes,[],[]));
        Check.Throws<InvalidDataException>(()=>LocalSeriaExchangeRules.Plan(f.Account,before with {Items=before.Items.AddRange(occupied)},proof,catalog));
        string facts=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_seria BEFORE INSERT ON local_cash_purchases FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='quota rollback'
            """);
        var executor=new LocalCommerceExecutor(f.AssetsStore,catalog,new Items(offer),new FoundationExecutor(),clock:()=>now);
        try
        {
            var failed=await executor.ExecuteAsync(request,f.Context(),default);
            Check.Equal(LocalCommerceStatus.PersistenceFailure,((LocalCommerceOutcome)failed.Outcome!).Result);
            Check.Equal(facts,await f.ReadFactsAsync());
            Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_seria");}
        var effect=await executor.ExecuteAsync(request,f.Context(),default);using(var prepared=effect.Prepared!)
        {Check.True(prepared is not null);Check.True(prepared!.Commit() is null);var result=(LocalCommerceOutcome)prepared.Success.Outcome!;f.Account=result.Account;f.Assets=result.Assets!;
            var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),f.Account).Add(typeof(LocalAssetsSnapshot),f.Assets).Add(typeof(LocalCommerceReplay),result.Replay!);
            var replay=await executor.ExecuteAsync(request,new(f.Account.OwnerGuid,new(true,0,null,states)),default);
            Check.Equal(LocalCommerceStatus.Replayed,((LocalCommerceOutcome)replay.Outcome!).Result);}
        Check.Equal(32u,f.Assets.Items.Single(r=>r.Location==45).Count);Check.Equal(1u,f.Assets.Items.Single(r=>r.Location==0).Count);
        var gift=f.Assets.Items.Single(r=>r.Location==0);Check.True(gift.InstanceId!=Guid.Empty);Check.Equal(offer.Product.ResourceExpiration,gift.Attributes.ExpiresAt);
        await f.Reconnect(Guid.NewGuid());Check.Equal(1u,LocalSeriaExchangeRules.Purchased(f.Assets,now));
        Check.Throws<InvalidDataException>(()=>LocalSeriaExchangeRules.Plan(f.Account,f.Assets,proof,catalog));
        // Account quota also follows a different selected character in a read-only rule snapshot.
        var other=f.Account.Selected! with {Id=2};var account=f.Account with {Selected=other,Characters=[other]};
        Check.Throws<InvalidDataException>(()=>LocalSeriaExchangeRules.Plan(account,f.Assets with {CharacterId=2},proof,catalog));
        now=now.AddDays(1);Check.Equal(0u,LocalSeriaExchangeRules.Purchased(f.Assets,now));
        var reset=await executor.ExecuteAsync(request with {Sequence=171},f.Context(),default);
        using(var pending=reset.Prepared!){Check.True(pending is not null);now=now.AddDays(1);Check.True(pending!.Commit() is not null);}
        Check.Equal(32u,(await f.AssetsStore.ReadAssetsAsync(f.Account,default)).Items.Single(r=>r.Location==45).Count);
    }
    private static Task Actual()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=new LocalCommerceCatalog(resources);catalog.Prepare();
        var offer=catalog.SeriaExchange??throw new Exception(string.Join(";",catalog.MerchantGaps.Where(g=>g.Npc==2)));
        Check.Equal(490709686u,offer.Product.TemplateId);Check.Equal(32u,offer.Cost);Check.True(offer.Material.FatigueTimeMonthlyDeletion);
        var items=new LocalPvfItemTemplates(resources);catalog.PrepareGiftBoxes([490709686],items);
        Check.True(items.Get(490709686) is not null);Check.True(catalog.FindGiftBox(490709686) is not null);
        return Task.CompletedTask;
    }
}
