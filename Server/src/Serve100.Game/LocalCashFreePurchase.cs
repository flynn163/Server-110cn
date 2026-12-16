using System.Collections.Immutable;

namespace Serve100.Game;

// An ephemeral checkout input, never a saved flag that bypasses payment validation.
public sealed record LocalCashFreePurchaseProof(ImmutableArray<LocalCashBuySelection> Lines,DateTimeOffset PurchasedAt);

public static class LocalCashFreePurchaseRules
{
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,
        LocalCashFreePurchaseProof proof,ILocalCommerceCatalog catalog,ILocalItemTemplates templates)
    {
        var buyer=account.Selected??throw new InvalidDataException("Free checkout requires a selected character");
        if(!before.Current(account)||proof.Lines.IsDefaultOrEmpty||proof.Lines.Length>255
            ||proof.Lines.Any(row=>row is null||!row.Ordinary||row.Commodity is 0 or uint.MaxValue||row.CouponTemplate!=0||row.CouponSlot!=0)
            ||!LocalAssetsRules.SameAccountFacts(account,account with {Selected=character}))
            throw new InvalidDataException("Free checkout changes its buyer or native cart qualification");
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();var purchases=before.CashPurchases;long gold=0;bool free=false;
        foreach(var line in proof.Lines)
        {
            var offer=catalog.ResolveCash(buyer,line.Commodity);
            LocalCashPaymentRules.RequireOffer(offer);
            if(offer.Commodity!=line.Commodity||offer.Count==0||offer.Cera!=0||!offer.NativeFreePointOnly&&offer.Gold==0)
                throw new InvalidDataException("Free checkout differs from its current catalog quote");
            if(offer.Premium is not null)
            {LocalPremiumRules.RequireOffer(offer);gold=checked(gold+offer.Gold);continue;}
            var template=templates.Get(offer.TemplateId)??throw new InvalidDataException("Free checkout source is unavailable");
            if(template.Kind!=LocalItemKind.Stackable||!template.PvfGiftItem||template.CashPackage
                ||buyer.Level<template.MinimumLevel||!LocalItemRules.PermitsJob(template.UsableJobs,buyer.Job))
                throw new InvalidDataException("Free checkout requires a complete ordinary source qualified for its buyer");
            gold=checked(gold+offer.Gold);
            grants.Add(LocalGiftBoxRules.Grant(template,offer.Count,proof.PurchasedAt));
            if(!offer.NativeFreePointOnly)continue;
            free=true;
            var window=LocalCashPurchaseLimits.Resolve(offer.AccountPeriod,proof.PurchasedAt,purchases.GetValueOrDefault(offer.AccountRestriction));
            uint bought=checked(window.Used+1);
            if(window.Future||bought>offer.AccountLimit)throw new InvalidDataException("Free checkout exceeds its account period limit");
            purchases=purchases.SetItem(offer.AccountRestriction,new(window.Start,bought));
        }
        var expected=LocalAssetMutations.PlanPurchase(account,before,[],grants.ToImmutable(),new(Gold:-gold)) with {CashPurchases=purchases};
        if(!free||LocalItemRules.SameCashPurchases(before,next)||!LocalItemRules.SameAssets(expected,next))
            throw new InvalidDataException("Free checkout must save exactly its grants wallet and account counters together");
    }
}
