using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalCashCartPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,bool RefreshPets,ImmutableArray<uint> QualitySeeds)
{
    public LocalContractGrantProof? ContractGrant {get;init;}
    internal (long Start,long End)? CommitWindow {get;init;}
}

// C64 checkout and its dedicated premium writer share one complete asset planner.
public static class LocalCashCartRules
{
    public static LocalCashCartPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalCashBuySelection> cashLines,DateTimeOffset purchaseTime,ILocalCommerceCatalog catalog,
        ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,ImmutableArray<uint>? frozenSeeds=null,ILocalSkillCatalog? skills=null)
    {
        LocalAssetsRules.Validate(before,account);
        if(cashLines.IsDefaultOrEmpty||cashLines.Length>255||cashLines.Any(row=>row is null||row.Commodity is 0 or uint.MaxValue||row.AvatarFlag>1)
            ||purchaseTime.ToUnixTimeSeconds()<=0||frozenSeeds is {} seeds&&(seeds.IsDefault||seeds.Length>65535))
            throw new InvalidDataException("Cash cart identity, time or quality proof is invalid");
        var character=account.Selected!;var nextCharacter=character;bool refreshPets=false;
        var chosen=ImmutableArray.CreateBuilder<uint>();int seedIndex=0;
        uint Seed()
        {
            uint value=frozenSeeds is {} values?(seedIndex<values.Length?values[seedIndex]:throw new InvalidDataException("Cash quality proof is incomplete"))
                :(uint)RandomNumberGenerator.GetInt32(1,999999999);
            if(value is 0 or >=999999999)throw new InvalidDataException("Cash quality seed is outside native bounds");
            seedIndex++;chosen.Add(value);return value;
        }
        LocalItemTemplate Template(uint id)=>templates.Get(id)??throw new InvalidDataException("Cash item template is unavailable");
        LocalAssetGrant Grant(uint id,uint count)
        {var t=Template(id);return new(t,count,new(t.Kind==LocalItemKind.Stackable?0u:Seed(),t.MaximumDurability));}
        var ordinaryLines=cashLines.Where(row=>row.Ordinary).ToImmutableArray();
        var cashOffers=ordinaryLines.Select(row=>catalog.ResolveCash(character,row.Commodity,row.CouponTemplate)).ToImmutableArray();
        if(cashLines.Select(row=>row.MileagePage).Distinct().Count()!=1
            ||cashLines.Any(row=>row.MileagePage&&!row.Ordinary)
            ||cashLines.Any(row=>!row.Ordinary&&(row.CouponTemplate!=0||row.CouponSlot!=0))
            ||cashOffers.Where((offer,index)=>offer.MileageOnly!=ordinaryLines[index].MileagePage).Any())
            throw new InvalidDataException("Cash cart page does not match every frozen currency quote");
        // Native basket validation admits at most one character-slot service per checkout.
        if(cashOffers.Count(offer=>offer.CharacterSlot is not null)>1)
            throw new InvalidDataException("Only one character slot expansion is allowed per checkout");
        if(cashOffers.Where((offer,i)=>offer.Commodity!=ordinaryLines[i].Commodity||offer.Count==0
            ||!offer.MileageOnly&&!offer.NativeFreePointOnly&&(offer.Cera==0&&offer.Gold==0||offer.Cera!=0&&offer.Gold!=0)).Any())
            throw new InvalidDataException("Cash offer differs from the requested complete cart");
        foreach(var offer in cashOffers)
        {
            LocalCashPaymentRules.RequireOffer(offer);LocalCashOwnedItems.RequirePurchase(before,offer);
            LocalFestivalPurchaseBonusRules.RequireOffer(offer);
        }
        var festivals=cashOffers.Where(offer=>offer.FestivalBonus is not null).Select(offer=>offer.FestivalBonus!).ToArray();
        if(festivals.GroupBy(rule=>rule.Campaign).Any(group=>group.Skip(1).Any(rule=>!LocalFestivalPurchaseBonusRules.Same(group.First(),rule))))
            throw new InvalidDataException("Festival products disagree on their shared account reward table");
        var couponDebits=LocalCashCouponRules.Debits(account,before,ordinaryLines,cashOffers,purchaseTime);
        if(cashOffers.Any(offer=>offer.TargetAvatarExpansion!=0||offer.TargetAccountCargoCapacity!=0||offer.TargetPersonalCargoCapacity!=0||offer.TargetExtendedPersonalCargoCapacity!=0||offer.TargetBagExpansion!=0))
        {
            if(cashLines.Length!=1||!cashLines[0].Ordinary||cashLines[0].MileagePage||!couponDebits.IsEmpty
                ||cashOffers[0].FestivalBonus is not null||frozenSeeds is {} containerSeeds&&!containerSeeds.IsEmpty)
                throw new InvalidDataException("Container expansion requires its complete single-product quote");
            var offer=cashOffers[0];LocalAssetsSnapshot expanded;LocalCharacter expandedCharacter=character;
            if(offer.TargetAvatarExpansion!=0)
            {var plan=LocalCashAvatarCapacityRules.PlanPurchase(account,before,offer);expanded=plan.Assets;expandedCharacter=plan.Character;}
            else if(offer.TargetAccountCargoCapacity!=0)expanded=LocalCashAccountCargoRules.PlanPurchase(account,before,offer);
            else if(offer.TargetPersonalCargoCapacity!=0)expanded=LocalCashCargoRules.PlanPurchase(account,before,offer);
            else if(offer.TargetExtendedPersonalCargoCapacity!=0)expanded=LocalCashCargoRules.PlanExtendedPurchase(account,before,offer);
            else expanded=LocalInventoryExpansionRules.PlanPurchase(account,before,offer);
            return new(expandedCharacter,ApplyMileageAward(before,expanded,offer,catalog),false,[]);
        }
        for(int i=0;i<cashOffers.Length;i++)if(cashOffers[i].NameTag is {} tag)
        {
            var offer=cashOffers[i];
            if(cashLines.Length!=1||ordinaryLines[i].PurchaseModel is not (0 or 255)||offer.TemplateId!=tag.Template.TemplateId||offer.Commodity!=tag.Commodity
                ||offer.Cera!=tag.Cera||offer.Count!=1||offer.BonusItems.Length!=0||offer.RevivalCoins||offer.PetTemplate is not null
                ||offer.AccountRestriction!=0||offer.CharacterRestriction!=0)
                throw new InvalidDataException("Name tag requires its verified single immediate purchase");
            LocalCashNameTagRules.RequireBuyer(character,tag);
        }
        long cashDebit=0,goldDebit=0,coinCredit=0,mileageDebit=0;var cashGrants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        var mileage=before.Mileage;
        var petGrants=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
        var premiumState=before.Premium;
        var purchases=before.CashPurchases;
        var characterPurchases=character.Gameplay.CharacterCashPurchases;
        long validFrom=0,validUntil=long.MaxValue;
        void IncludeWindow(LocalCashPurchasePeriod period,LocalCashPurchaseWindow window)
        {
            // Keep the effective period, including any still-active legacy weekly bucket.
            if(period==LocalCashPurchasePeriod.Lifetime)return;
            validFrom=Math.Max(validFrom,window.CommitStart);
            validUntil=Math.Min(validUntil,window.Reset);
        }
        foreach(var cashOffer in cashOffers)
        {
            cashDebit=checked(cashDebit+cashOffer.Cera);
            goldDebit=checked(goldDebit+cashOffer.Gold);
            mileageDebit=checked(mileageDebit+cashOffer.MileagePrice);
            if(!cashOffer.MileageOnly&&cashOffer.Cera>0&&catalog.PurchaseMileage(cashOffer.Commodity,cashOffer.Cera) is >0 and var mileageAward)
                mileage=LocalMileageRules.AddPurchase(mileage,mileageAward,catalog.MileagePurchaseLimit);
            if(cashOffer.CharacterRestriction!=0)
            {
                if(cashOffer.AccountRestriction!=0 || cashOffer.AccountLimit!=0
                    || cashOffer.CharacterRestriction>int.MaxValue || cashOffer.CharacterDailyLimit is 0 or >byte.MaxValue
                    || characterPurchases is null || characterPurchases.Count>4096
                    || characterPurchases.Any(row=>row.Key is 0 or >int.MaxValue || row.Value is null
                        || row.Value.PeriodStart<=0 || row.Value.Count>byte.MaxValue))
                    throw new InvalidDataException("Cash character restriction or saved counter is invalid");
                if(cashOffer.CharacterPeriod is not (LocalCashPurchasePeriod.Daily or LocalCashPurchasePeriod.Lifetime))
                    throw new InvalidDataException("Character cash purchase period is unsupported");
                var previous=characterPurchases.GetValueOrDefault(cashOffer.CharacterRestriction);
                var characterWindow=LocalCashPurchaseLimits.Resolve(cashOffer.CharacterPeriod,purchaseTime,previous);
                IncludeWindow(cashOffer.CharacterPeriod,characterWindow);
                if(characterWindow.Future)
                    throw new InvalidDataException("Character cash purchase period cannot move backwards");
                uint bought=checked(characterWindow.Used+1);
                if(bought>cashOffer.CharacterDailyLimit)
                    throw new InvalidDataException("Character daily cash purchase limit is reached");
                if(!characterPurchases.ContainsKey(cashOffer.CharacterRestriction) && characterPurchases.Count>=4096)
                    throw new InvalidDataException("Character cash restriction state capacity is full");
                characterPurchases=characterPurchases.SetItem(cashOffer.CharacterRestriction,new(characterWindow.Start,bought));
            }
            else if(cashOffer.CharacterDailyLimit!=0)
                throw new InvalidDataException("Character cash limit has no restriction identity");
            if(cashOffer.AccountRestriction!=0)
            {
                if(cashOffer.AccountRestriction>int.MaxValue || cashOffer.AccountLimit is 0 or >byte.MaxValue
                    ||(cashOffer.AccountPeriod==LocalCashPurchasePeriod.Lifetime
                        ?cashOffer.MileageOnly?!LocalMileagePurchaseRules.IsCounter(cashOffer.AccountRestriction):cashOffer.AccountLimit!=1||!catalog.AccountPurchaseCodes.Contains(cashOffer.AccountRestriction)
                        :cashOffer.AccountPeriod is not (LocalCashPurchasePeriod.Weekly or LocalCashPurchasePeriod.Monthly)
                            &&!(cashOffer.MileageOnly&&cashOffer.AccountPeriod==LocalCashPurchasePeriod.Daily)))
                    throw new InvalidDataException("Cash account restriction definition is invalid");
                var previousPurchase=purchases.GetValueOrDefault(cashOffer.AccountRestriction);
                var window=LocalCashPurchaseLimits.Resolve(cashOffer.AccountPeriod,purchaseTime,previousPurchase);
                IncludeWindow(cashOffer.AccountPeriod,window);
                if(window.Future)throw new InvalidDataException("Cash purchase period cannot move backwards");
                uint bought=checked(window.Used+1);
                if(cashOffer.AccountLimit==0 || bought>cashOffer.AccountLimit)
                    throw new InvalidDataException("Account cash purchase limit is reached");
                purchases=purchases.SetItem(cashOffer.AccountRestriction,new(window.Start,bought));
            }
            if(cashOffer.CharacterSlot is not null)
            {premiumState=LocalCharacterSlots.Buy(premiumState,cashOffer);continue;}
            if(cashOffer.BattlePass is not null)
            {premiumState=LocalBattlePassRules.Buy(premiumState,cashOffer);continue;}
            if(cashOffer.Premium is {} premium)
            {LocalPremiumRules.RequireOffer(cashOffer);premiumState=LocalPremiumRules.Extend(premiumState,premium,purchaseTime);continue;}
            if(cashOffer.SkillStyle is not null)
            {
                LocalSkillStyles.RequireOffer(cashOffer);
                nextCharacter=nextCharacter with {Gameplay=LocalSkillStyles.Grant(nextCharacter,
                    skills??throw new InvalidDataException("Skill style resources are unavailable"))};
                continue;
            }
            if(cashOffer.NameTag is not null)continue;
            if(cashOffer.RevivalCoins)
            {
                if(cashOffer.TemplateId!=1 || cashOffer.TargetBagExpansion!=0)
                    throw new InvalidDataException("Revival coin offer has an invalid delivery target");
                coinCredit=checked(coinCredit+cashOffer.Count);continue;
            }
            if(cashOffer.PetTemplate is {} pet)
            {
                if(cashOffer.Count!=1 || pet.TemplateId!=cashOffer.TemplateId || pet.Kind!=LocalSpecialItemKind.Pet
                    || !LocalSpecialAssetsRules.ValidTemplate(pet) || character.Level<pet.MinimumLevel || !LocalItemRules.PermitsJob(pet.UsableJobs,character.Job))
                    throw new InvalidDataException("Cash pet egg product does not permit selected character");
                var core=new byte[153];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),pet.TemplateId);
                petGrants.Add(new(pet,new(0,0),core.ToImmutableArray(),Pet:new(Guid.Empty,0,"",1,0,100,0,0,0,0,0)));
                continue;
            }
            var cashTemplate=Template(cashOffer.TemplateId);
            if(cashOffer.NativeFreePointOnly&&(!cashTemplate.PvfGiftItem||cashTemplate.CashPackage))
                throw new InvalidDataException("Free point-only cash product requires a complete ordinary source");
            if(cashTemplate.Kind!=LocalItemKind.Stackable || character.Level<cashTemplate.MinimumLevel || !LocalItemRules.PermitsJob(cashTemplate,character.Job))
                throw new InvalidDataException("Cash recovery product does not permit selected character");
            if(cashTemplate.CashPackage)
            {
                long? expiry=LocalFixedExpirationPolicy.EffectiveResourceExpiration(cashTemplate);
                if(expiry is {} deadline && deadline<=purchaseTime.ToUnixTimeSeconds())throw new InvalidDataException("Cash package has expired");
                var raw=new byte[119];if(expiry is {} value)System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)value));
                cashGrants.Add(new(cashTemplate,cashOffer.Count,new(0,0,ExpiresAt:expiry),raw.ToImmutableArray()));
            }
            else if(cashTemplate.PvfGiftItem)cashGrants.Add(LocalGiftBoxRules.Grant(cashTemplate,cashOffer.Count,purchaseTime));
            else cashGrants.Add(Grant(cashOffer.TemplateId,cashOffer.Count));
            if(cashOffer.BonusItems.IsDefault || cashOffer.BonusItems.Length>255 || cashOffer.BonusItems.Any(bonus=>bonus.Count==0))
                throw new InvalidDataException("Cash product bonus list is unavailable");
            foreach(var bonus in cashOffer.BonusItems)cashGrants.Add(Grant(bonus.TemplateId,bonus.Count));
            if(cashOffer.FestivalBonus is {} festival)
            {
                var bonusPlan=LocalFestivalPurchaseBonusRules.Advance(festival,purchases);
                purchases=purchases.SetItem(bonusPlan.Counter,bonusPlan.Purchase);
                foreach(var reward in bonusPlan.Rewards)
                {
                    var template=Template(reward.TemplateId);
                    if(template.TemplateId!=reward.TemplateId)throw new InvalidDataException("Festival reward template identity differs from its table");
                    cashGrants.Add(LocalGiftBoxRules.Grant(template,reward.Count,purchaseTime,template.Kind==LocalItemKind.Stackable?null:Seed()));
                }
            }
        }
        var avatarLines=cashLines.Where(row=>!row.Ordinary).ToImmutableArray();
        var avatarOffers=avatarLines.Select(row=>
        {
            var offer=(avatars??throw new InvalidDataException("Cash avatar delivery is unavailable"))
                .Resolve(character,row.Commodity,row.AvatarFlag,row.AbilityId,row.PurchaseModel);
            if(offer.Commodity!=row.Commodity||offer.AvatarFlag!=row.AvatarFlag||offer.AbilityId!=row.AbilityId||offer.PurchaseModel!=row.PurchaseModel)
                throw new InvalidDataException("Cash avatar quote differs from requested identity");
            return offer;
        }).ToImmutableArray();
        for(int i=0;i<avatarOffers.Length;i++)
        {
            var avatarOffer=avatarOffers[i];
            LocalCashAvatarRules.RequireOffer(avatarOffer);
            cashDebit=checked(cashDebit+avatarOffer.Cera);
            if(avatarOffer.Cera>0&&catalog.PurchaseMileage(avatarOffer.Commodity,avatarOffer.Cera) is >0 and var award)
                mileage=LocalMileageRules.AddPurchase(mileage,award,catalog.MileagePurchaseLimit);
        }
        couponDebits=couponDebits.AddRange(LocalCashCouponRules.AvatarVoucherDebits(character,before,avatarOffers,purchaseTime));
        foreach(var debit in couponDebits)
        {
            if(debit.Expected is not {} source)continue;
            // Match coupon qualification: a historical stamp can be suppressed by the 110CN lifetime policy.
            if(LocalFixedExpirationPolicy.EffectiveExpiry(source) is {} expires)validUntil=Math.Min(validUntil,expires);
            if(LocalFixedExpirationPolicy.EffectiveResourceExpiration(source.Template) is {} fixedEnd)validUntil=Math.Min(validUntil,fixedEnd);
        }
        if(before.Cera<cashDebit)throw Funds(11);
        if(before.Gold<goldDebit)throw Funds(20);
        if(!avatarOffers.IsEmpty)nextCharacter=nextCharacter with {Gameplay=LocalSpecialAssetsRules.PlanGrant(nextCharacter.Gameplay,avatarOffers.Select(offer=>LocalCashAvatarRules.Grant(offer,purchaseTime,Seed())).ToImmutableArray())};
        var nameTags=cashOffers.Where(offer=>offer.NameTag is not null).Select(offer=>offer.NameTag!).ToImmutableArray();
        if(!nameTags.IsEmpty)nextCharacter=nextCharacter with {Gameplay=LocalCashNameTagRules.Append(nextCharacter.Gameplay,nameTags,purchaseTime)};
        if(petGrants.Count!=0)
        {
            nextCharacter=nextCharacter with {Gameplay=LocalSpecialAssetsRules.PlanGrant(nextCharacter.Gameplay,petGrants.ToImmutable())};
            refreshPets=true;
        }
        nextCharacter=nextCharacter with {Gameplay=nextCharacter.Gameplay with {CharacterCashPurchases=characterPurchases}};
        var next=LocalAssetMutations.PlanPurchase(account,before,couponDebits,cashGrants.ToImmutable(),new(Gold:-goldDebit,Coin:coinCredit,Cera:-cashDebit),nextCharacter:nextCharacter)
            with {CashPurchases=purchases,Premium=premiumState,Mileage=LocalMileageRules.Spend(mileage,checked((uint)mileageDebit))};
        LocalContractGrantProof? contractGrant=null;
        if(!cashOffers.Any(offer=>offer.NativeFreePointOnly))
            (next,contractGrant)=LocalContractActivation.ActivateNewInventoryContracts(before,next,purchaseTime);
        if(frozenSeeds is {} supplied&&seedIndex!=supplied.Length)throw new InvalidDataException("Cash quality proof contains unused values");
        return new(nextCharacter,next,refreshPets,chosen.ToImmutable())
            {ContractGrant=contractGrant,CommitWindow=validUntil==long.MaxValue?null:(validFrom,validUntil)};
    }
    private static InvalidDataException Funds(ushort error)
    {var ex=new InvalidDataException("Insufficient funds for complete cart");ex.Data["CashError"]=error;return ex;}
    internal static LocalAssetsSnapshot ApplyMileageAward(LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalCashOffer offer,ILocalCommerceCatalog catalog)
    {
        uint award=catalog.PurchaseMileage(offer.Commodity,offer.Cera);
        return award==0?next:next with {Mileage=LocalMileageRules.AddPurchase(before.Mileage,award,catalog.MileagePurchaseLimit)};
    }
}
