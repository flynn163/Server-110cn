using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSeriaExchangeOffer(LocalItemTemplate Product,LocalItemTemplate Material,uint Cost,uint Limit);
public sealed record LocalSeriaExchangeProof(LocalNpcBuyCommand Request,DateTimeOffset PurchasedAt)
{public LocalChannelTownScene? TownScene {get;init;}}

public static class LocalSeriaExchangeRules
{
    public const uint Product=490709686,Material=490709560;
    // The native cash catalog uses signed-positive restriction IDs. Reserve a
    // disjoint key in the existing account purchase ledger; never project it as N851.
    public const uint Counter=0x80000000u|Product;
    public static uint Purchased(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        var window=LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Daily,now,assets.CashPurchases.GetValueOrDefault(Counter));
        return window.Future?uint.MaxValue:window.Used;
    }
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalSeriaExchangeProof proof,ILocalCommerceCatalog catalog)
    {
        LocalAssetsRules.Validate(before,account);
        var buyer=account.Selected!;var request=proof.Request;
        var offer=catalog.SeriaExchange??throw new InvalidDataException("Seria exchange product is unavailable");
        var sceneBuyer=proof.TownScene?.TownCharacter(account)??buyer;
        catalog.RequireSale(sceneBuyer,request.Npc,request.Shop);
        if(request.Npc!=2||request.Shop!=15||request.Template!=Product||request.Count!=1
            ||!LocalChannelTownScene.ReadyTown(account,proof.TownScene)
            ||(proof.TownScene is null?buyer.Town!=38||buyer.Area!=1:!proof.TownScene.IsSeriaRoom)
            ||offer.Product.TemplateId!=Product||offer.Material.TemplateId!=Material||offer.Cost!=32||offer.Limit!=1
            ||!offer.Product.PvfGiftItem||offer.Product.Kind!=LocalItemKind.Stackable||offer.Product.AccountCommonInventory
            ||!offer.Material.AccountCommonInventory
            ||buyer.Level<offer.Product.MinimumLevel||!LocalItemRules.PermitsJob(offer.Product.UsableJobs,buyer.Job))
            throw new InvalidDataException("Seria exchange buyer, product or purchase rules are invalid");
        var window=LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Daily,proof.PurchasedAt,before.CashPurchases.GetValueOrDefault(Counter));
        if(window.Future||window.Used>=offer.Limit)throw new InvalidDataException("Seria account daily purchase limit reached");
        var grant=LocalGiftBoxRules.Grant(offer.Product,1,proof.PurchasedAt);
        uint left=offer.Cost;var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        bool requireMonthlyExpiry=LocalFixedExpirationPolicy.EffectiveMonthlyDeletion(offer.Material);
        foreach(var row in LocalItemRules.All(before).Where(row=>row.Location==45&&row.Template.TemplateId==Material).OrderBy(row=>row.Slot))
        {
            long? effectiveExpiry=LocalFixedExpirationPolicy.EffectiveExpiry(row);
            if(!LocalItemRules.SameBoxSourceTemplate(row.Template,offer.Material)||row.Attributes.Locked
                ||(requireMonthlyExpiry?effectiveExpiry is not {} expiry||expiry<=proof.PurchasedAt.ToUnixTimeSeconds()
                    :effectiveExpiry is {} finite&&finite<=proof.PurchasedAt.ToUnixTimeSeconds()))continue;
            uint used=Math.Min(left,row.Count);debits.Add(new(row.InstanceId,used,row));left-=used;if(left==0)break;
        }
        if(left!=0)throw new InvalidDataException("Insufficient unexpired Seria account common coins");
        return LocalAssetMutations.PlanPurchase(account,before,debits.ToImmutable(),[grant],new()) with
            {CashPurchases=before.CashPurchases.SetItem(Counter,new(window.Start,checked(window.Used+1)))};
    }
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,LocalSeriaExchangeProof proof,ILocalCommerceCatalog catalog)
    {
        if(!LocalAssetsRules.SameAccountFacts(account,account with {Selected=character})
            ||!LocalItemRules.SameAssets(Plan(account,before,proof,catalog),next))
            throw new InvalidDataException("Seria purchase must atomically save its exact coins, complete gift and account quota");
    }
}
