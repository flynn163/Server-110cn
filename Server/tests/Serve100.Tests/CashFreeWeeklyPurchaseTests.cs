using MySqlConnector;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class CashFreeWeeklyPurchaseTests
{
    internal const uint Sku=700801,Source=822801,Restriction=960;
    internal const string Definition="[name]\n`free weekly box`\n[stackable type]\n`[booster]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[stack limit]\n1\n[usable period]\n15\n[booster info]\n[etc]\n1 822899 1000 1\n[/etc]\n[/booster info]\n[hide booster info]\n1\n";
    private static readonly LocalCharacter Character=new(1,0,"free",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
    internal static LocalItemTemplate Template=>LocalPvfGiftItemTemplates.Parse(Source,false,Definition,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Definition))));
    internal sealed class Items:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint id)=>id==Source?Template:new CashGoldPurchaseTests.Items().Get(id);}
    internal sealed class OfferOverride(ILocalCommerceCatalog inner):ILocalCommerceCatalog
    {
        private readonly LocalCommerceCatalog gold=CashGoldPurchaseTests.Catalog();
        public LocalCashOffer? Forged {get;set;}
        public IReadOnlyDictionary<uint,uint> CashPurchaseLimits=>inner.CashPurchaseLimits;
        public IReadOnlyDictionary<uint,LocalCashPurchasePolicy> CashPurchasePolicies=>inner.CashPurchasePolicies;
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity==CashGoldPurchaseTests.Sku?gold.ResolveCash(character,commodity):commodity==Sku&&Forged is {} forged?forged:inner.ResolveCash(character,commodity);
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>inner.ResolveNpc(character,npc,shop,template);
        public void RequireNpc(LocalCharacter character,uint npc)=>inner.RequireNpc(character,npc);
        public uint SalePrice(uint template)=>inner.SalePrice(template);
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>inner.DisassemblyRewards(template,random);
    }
    internal static LocalCommerceCatalog Catalog(string row="700801 822801 1 0 0 0 `free` 1 0",string restriction="960 700801 101 1 1",
        string points="822801",string extra="",string? definition=null,string coupon="",string bonus="")
        =>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["etc/(r)cerashop.etc"]+="[item event second category]\n"+row+"\n[/item event second category]\n[buy restrict item]\n"
                +restriction+"\n[/buy restrict item]\n[buy only cera point]\n"+points+"\n[/buy only cera point]\n"+extra;
            texts["stackable/free-weekly.stk"]=definition??Definition;
            ((Dictionary<long,string>)indices["stackable"])[Source]="stackable/free-weekly.stk";
            texts["etc/chn_coupon.etc"]=coupon;texts["etc/chn_cerashop_multibonus.etc"]=bonus;
        });
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Free weekly zero-wallet MySQL grant TTL rollback replay shared-account limit cold load and mixed cart stay atomic",CommerceIntegrationTests.CashFreeWeeklyStorage);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native free point-only weekly quote requires complete ordinary box and all currency and policy qualifications",Resources);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual free point-only105951 main catalog source preparation and complete weekly policy are preserved",Actual);
        yield return("Actual weekly material gift490709069 opens its full20 rewards with Thursday expiry",CommerceIntegrationTests.ActualWeeklyGiftMaterial);
    }
    private static Task Resources()
    {
        var catalog=Catalog();var offer=catalog.ResolveCash(Character,Sku);
        Check.True(offer.NativeFreePointOnly);Check.Equal(0u,offer.Cera);Check.Equal(0u,offer.Gold);Check.Equal(Source,offer.TemplateId);
        Check.Equal(1u,offer.Count);Check.Equal(Restriction,offer.AccountRestriction);Check.Equal(1u,offer.AccountLimit);
        Check.Equal(LocalCashPurchasePeriod.Weekly,offer.AccountPeriod);Check.Equal(1u,catalog.CashPurchaseLimits[Restriction]);
        Check.Equal(new LocalCashPurchasePolicy(1,LocalCashPurchasePeriod.Weekly),catalog.CashPurchasePolicies[Restriction]);
        Check.True(catalog.TemplateIds.Contains(Source));Check.Equal(1296000u,Template.RelativeLifetimeSeconds);
        // Missing reward822899 is not needed to buy the intact source. Its use remains independently qualified.
        Check.True(!catalog.TemplateIds.Contains(822899));
        var other=Catalog(row:"700802 822801 2 0 0 0 `other` 0 0",restriction:"961 700802 101 2 1").ResolveCash(Character,700802);
        Check.True(other.NativeFreePointOnly);Check.Equal(2u,other.Count);Check.Equal(2u,other.AccountLimit);
        foreach(string row in new[]{"700801 822801 0 0 0 0 `x` 1 0","700801 822801 1 1 0 0 `x` 1 0",
            "700801 822801 1 0 1 0 `x` 1 0","700801 822801 1 0 0 1 `x` 1 0",
            "700801 822801 1 0 0 0 `x` 2 0","700801 822801 1 0 0 0 `x` 1 70000"})
            Check.Throws<InvalidDataException>(()=>Catalog(row:row).ResolveCash(Character,Sku));
        foreach(string restriction in new[]{"","960 700801 102 1 1","960 700801 0 1 1","960 700801 101 1 0",
            "960 700801 101 0 1","960 700801 101 256 1","960 700801 101 1 1\n961 700801 101 1 1",
            "960 700801 101 1 1\n960 700802 101 1 1"})
            Check.Throws<InvalidDataException>(()=>Catalog(restriction:restriction).ResolveCash(Character,Sku));
        foreach(string points in new[]{"","822800","822801 822801"})
            Check.Throws<InvalidDataException>(()=>Catalog(points:points).ResolveCash(Character,Sku));
        foreach(string extra in new[]{"[discount list]\n700801 1\n[/discount list]\n","[buy only cera]\n822801\n[/buy only cera]\n",
            "[not stackable buy]\n700801\n[/not stackable buy]\n","[specific product mileage]\n700801 1\n[/specific product mileage]\n",
            "[return user buy restrict code]\n700801 1\n[/return user buy restrict code]\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(extra:extra).ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(coupon:"[coupon]\n79 700800 700801\n").ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(bonus:"700801 1").ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(definition:Definition+"[unknown acquisition metadata]\n1\n").ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(definition:Definition.Replace("`[booster]` 0","`[contract]` 0")).ResolveCash(Character,Sku));
        Check.Throws<InvalidDataException>(()=>Catalog(row:"700801 822801 1 0 0 0 `x` 1 0 trailing"));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();var offer=catalog.ResolveCash(Character,105951);
        Check.True(offer.NativeFreePointOnly);Check.Equal(490709083u,offer.TemplateId);Check.Equal(1u,offer.Count);
        Check.Equal(0u,offer.Cera);Check.Equal(0u,offer.Gold);Check.Equal(225u,offer.AccountRestriction);Check.Equal(1u,offer.AccountLimit);
        Check.Equal(LocalCashPurchasePeriod.Weekly,offer.AccountPeriod);Check.Equal(new LocalCashPurchasePolicy(1,LocalCashPurchasePeriod.Weekly),catalog.CashPurchasePolicies[225]);
        var items=new LocalPvfItemTemplates(provider);items.Prepare(catalog.TemplateIds);catalog.PrepareGiftBoxes(catalog.TemplateIds,items);
        var resources=new CommerceResourceTexts(provider);string path=resources.Resolve("stackable",offer.TemplateId);
        var raw=LocalPvfGiftItemTemplates.Parse(offer.TemplateId,false,resources.Text(path),resources.Hash(path));
        Check.True(items.Get(offer.TemplateId) is {} prepared&&LocalItemRules.SameBoxSourceTemplate(raw,prepared));
        Check.Equal(1296000u,raw.RelativeLifetimeSeconds);Check.Equal((byte)1,raw.MinimumLevel);Check.Equal(ushort.MaxValue,raw.UsableJobs);
        Check.True(new GiftResourceScript(resources.Text(path)).Section("stackable type")=="`[booster]` 0");
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task CashFreeWeeklyStorage()
    {
        const uint sku=CashFreeWeeklyPurchaseTests.Sku,restriction=CashFreeWeeklyPurchaseTests.Restriction;
        await using var path=await CommerceTestDatabase.CreateAsync();await MonthlyCashSeed(path);
        // A new zero-balance synthetic account can claim without creating a CERA Point or mileage wallet.
        Sql(path,"UPDATE local_entry_accounts SET cera=0,asset_revision=asset_revision+1; UPDATE local_entry_characters SET gold=0,revision=revision+1");
        var store=(await path.OpenStoreAsync());var ordinary=CashFreeWeeklyPurchaseTests.Catalog();var catalog=new CashFreeWeeklyPurchaseTests.OfferOverride(ordinary);
        var items=new CashFreeWeeklyPurchaseTests.Items();
        var now=new DateTimeOffset(2026,10,21,12,0,0,TimeSpan.FromHours(8));long initial=LocalCashPurchaseLimits.WeekStart(now);Guid uid;
        await using(var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,items,new LocalEntryExecutor(store,new Characters()),clock:()=>now)))
        {
            await Enter(owner);string original=MonthlyCashFacts(path);
            var quote=ordinary.ResolveCash(Account(owner).Selected!,sku);ushort forgedSequence=3180;
            foreach(var forged in new[]{quote with {NativeFreePointOnly=false},quote with {Cera=1},quote with {Gold=1},
                quote with {AccountRestriction=0,AccountLimit=0},quote with {AccountPeriod=LocalCashPurchasePeriod.Monthly},
                quote with {RevivalCoins=true},quote with {BonusItems=[new(10,1)]},
                quote with {OriginalCommodity=700800,RequiredCouponTemplates=[CashFreeWeeklyPurchaseTests.Template]}})
            {
                catalog.Forged=forged;var rejected=await Run(owner,new LocalCashBuyCommand(forgedSequence++,sku));
                Check.Equal(LocalCommerceStatus.Rejected,rejected.Result);
                Check.True(rejected.Reason?.Contains("Cash catalog offer",StringComparison.Ordinal)==true
                    ||rejected.Reason?.Contains("verified weekly acquisition policy",StringComparison.Ordinal)==true);
                Check.Equal(original,MonthlyCashFacts(path));
            }
            catalog.Forged=null;
            var account=Account(owner);var current=await store.ReadAssetsAsync(account,default);
            var proof=new LocalCashFreePurchaseProof([new(sku,0,255,255)],now);
            var planned=LocalAssetMutations.PlanChange(account,current,[],[LocalGiftBoxRules.Grant(items.Get(CashFreeWeeklyPurchaseTests.Source)!,1,now)],new(),preferQuickSlots:false)
                with {CashPurchases=current.CashPurchases.SetItem(restriction,new(initial,1))};
            // No payment exception exists on the general gameplay write path.
            bool rejectedUnproved=false;
            try {using var unexpected=await store.PrepareGameplayChangeAsync(account,current,account.Selected!,planned,default);}
            catch(InvalidDataException){rejectedUnproved=true;}
            Check.True(rejectedUnproved);Check.Equal(original,MonthlyCashFacts(path));
            foreach(var forgedPlan in new[]{planned with {Gold=1},planned with {Cera=1},planned with {Items=[]},
                planned with {Items=[planned.Items.Single() with {Slot=3}]},
                planned with {CashPurchases=planned.CashPurchases.SetItem(restriction,new(initial,2))}})
            {
                bool rejectedProof=false;
                try {using var unexpected=await store.PrepareFreeCashPurchaseAsync(account,current,account.Selected!,forgedPlan,proof,catalog,items,default);}
                catch(InvalidDataException){rejectedProof=true;}
                Check.True(rejectedProof);Check.Equal(original,MonthlyCashFacts(path));
            }
            using(var prepared=await store.PrepareFreeCashPurchaseAsync(account,current,account.Selected!,planned,proof,catalog,items,default))
                Check.Equal(1u,prepared.ProposedAssets.CashPurchases[restriction].Count);
            Check.Equal(original,MonthlyCashFacts(path));
            Sql(path,"CREATE TRIGGER reject_free_weekly BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='free weekly rollback'");
            Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Run(owner,new LocalCashBuyCommand(3200,sku))).Result);
            Check.Equal(original,MonthlyCashFacts(path));Sql(path,"DROP TRIGGER reject_free_weekly");
            var bought=await Run(owner,new LocalCashBuyCommand(3201,sku));Check.Equal(LocalCommerceStatus.CashBought,bought.Result);
            var assets=bought.Assets!;Check.Equal(0L,assets.Cera);Check.Equal(0L,assets.Gold);
            var source=assets.Items.Single();uid=source.InstanceId;Check.Equal(1u,source.Count);
            Check.True(LocalItemRules.SameBoxSourceTemplate(CashFreeWeeklyPurchaseTests.Template,source.Template));
            Check.Equal<long?>(now.AddDays(15).ToUnixTimeSeconds(),source.Attributes.ExpiresAt);
            Check.Equal(new LocalCashPurchaseCount(initial,1),assets.CashPurchases[restriction]);string paid=MonthlyCashFacts(path);
            Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,new LocalCashBuyCommand(3201,sku))).Result);Check.Equal(paid,MonthlyCashFacts(path));
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(3202,sku))).Result);Check.Equal(paid,MonthlyCashFacts(path));
            await owner.SubmitAsync(new LocalReturnCommand());await SelectMonthly(owner,1);
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalCashBuyCommand(3203,sku))).Result);
            Check.True((await store.ReadAssetsAsync(Account(owner),default)).Items.IsEmpty);
            await owner.SubmitAsync(new LocalReturnCommand());await SelectMonthly(owner,0);
            Check.Equal(uid,(await store.ReadAssetsAsync(Account(owner),default)).Items.Single().InstanceId);
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        Sql(path,"UPDATE local_entry_accounts SET cera=50,asset_revision=asset_revision+1");
        var coldStore=(await path.RestartStoreAsync());await coldStore.InitializeLocalEntryAsync(default);
        await using var cold=new GameSession(8,new LocalCommerceExecutor(coldStore,catalog,items,new LocalEntryExecutor(coldStore,new Characters()),clock:()=>now));
        await Enter(cold);var saved=await coldStore.ReadAssetsAsync(Account(cold),default);
        Check.Equal(50L,saved.Cera);Check.Equal(0L,saved.Gold);Check.Equal(uid,saved.Items.Single().InstanceId);
        Check.Equal(new LocalCashPurchaseCount(initial,1),saved.CashPurchases[restriction]);string before=MonthlyCashFacts(path);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(cold,new LocalCashBuyCommand(3201,sku))).Result);Check.Equal(before,MonthlyCashFacts(path));
        now=DateTimeOffset.FromUnixTimeSeconds(LocalCashPurchaseLimits.NextPeriodStart(LocalCashPurchasePeriod.Weekly,now));
        before=MonthlyCashFacts(path);
        // The first charged row and first eligible free row cannot survive the second free row's limit failure.
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(cold,new LocalCashBuyCommand(3204,[99,sku,sku]))).Result);
        Check.Equal(before,MonthlyCashFacts(path));Check.Equal(50L,(await coldStore.ReadAssetsAsync(Account(cold),default)).Cera);
        var next=await Run(cold,new LocalCashBuyCommand(3205,[99,sku]));Check.Equal(LocalCommerceStatus.CashBought,next.Result);
        Check.Equal(43L,next.Assets!.Cera);Check.Equal(0L,next.Assets.Gold);
        Check.Equal(2,next.Assets.Items.Count(row=>row.Template.TemplateId==CashFreeWeeklyPurchaseTests.Source));
        Check.True(next.Assets.Items.Any(row=>row.InstanceId==uid));
        Check.Equal(new LocalCashPurchaseCount(now.ToUnixTimeSeconds(),1),next.Assets.CashPurchases[restriction]);
        await cold.SubmitAsync(new LocalExitCommand(0));
        Sql(path,"UPDATE local_entry_accounts SET cera=0,asset_revision=asset_revision+1; UPDATE local_entry_characters SET gold=74,revision=revision+1");
        now=DateTimeOffset.FromUnixTimeSeconds(LocalCashPurchaseLimits.NextPeriodStart(LocalCashPurchasePeriod.Weekly,now));
        await using var goldOwner=new GameSession(8,new LocalCommerceExecutor(coldStore,catalog,items,new LocalEntryExecutor(coldStore,new Characters()),clock:()=>now));
        await Enter(goldOwner);before=MonthlyCashFacts(path);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(goldOwner,new LocalCashBuyCommand(3210,[CashGoldPurchaseTests.Sku,sku,sku]))).Result);
        Check.Equal(before,MonthlyCashFacts(path));
        var mixedGold=await Run(goldOwner,new LocalCashBuyCommand(3211,[CashGoldPurchaseTests.Sku,sku]));
        Check.Equal(LocalCommerceStatus.CashBought,mixedGold.Result);Check.Equal(0L,mixedGold.Assets!.Cera);Check.Equal(37L,mixedGold.Assets.Gold);
        Check.Equal(1u,mixedGold.Assets.Items.Single(row=>row.Template.TemplateId==CashGoldPurchaseTests.Source).Count);
        Check.Equal(new LocalCashPurchaseCount(now.ToUnixTimeSeconds(),1),mixedGold.Assets.CashPurchases[restriction]);
        await goldOwner.SubmitAsync(new LocalExitCommand(0));
    }
}
