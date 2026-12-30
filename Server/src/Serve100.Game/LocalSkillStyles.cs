using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// Skills/Progression own the active ordinary page. DuelSkills remains a
// separate channel build; the complete ordinary CommandLocks belongs to both
// native pages together and is never swapped or copied into Other.
public sealed record LocalSkillStyleOffer(string ResourceHash);
public sealed record LocalSkillStyleLegacySource(LocalItemAsset Item,string PurchaseEvidenceSha256,Guid Operation=default);
public sealed record LocalSkillStylePurchase(ImmutableArray<LocalCashBuySelection> Lines,DateTimeOffset PurchasedAt,
    ImmutableArray<uint> QualitySeeds)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalSkillStyleLegacySource? LegacySource {get;init;}
}
public static class LocalSkillStyles
{
    public const uint Commodity=100494,TemplateId=821,Cera=5800;
    public const string SourceHash="AD89AC933FCCD2B9A780019D9E185D532F4F7594EA32A7676538DF65F6616FA1";
    public const string Client110SourceHash="85E27CDC1CAC5F69556709CCD816C7A6042BECFECAA14B737312127D81C5884B";
    public static byte NativeIndex(LocalGameplayProfile profile)=>profile.SkillStyles?.Active??255;
    public static LocalSkillBuild CapturePage(LocalGameplayProfile profile)=>new(profile.Skills,profile.Progression.Sp,profile.Progression.Tp);
    public static void Validate(LocalGameplayProfile profile)
    {
        if(profile.SkillStyles is not {} state)return;
        if(!profile.Initialized||state.Active>1||state.Other is null||state.Other.CommandLocks is not null)
            throw new InvalidDataException("Invalid ordinary skill style entitlement");
        LocalSkillsRules.Validate(profile.Skills);LocalSkillsRules.Validate(state.Other.Skills);
        LocalSkillCommandLocks.Validate(profile.CommandLocks);
    }
    public static LocalGameplayProfile Other(LocalGameplayProfile profile)
    {
        Validate(profile);var other=profile.SkillStyles?.Other??throw new LocalSkillRuleException("Second skill style is locked",1);
        return profile with {Skills=other.Skills,Progression=profile.Progression with {Sp=other.Sp,Tp=other.Tp},SkillStyles=null,DuelSkills=null};
    }
    public static LocalSkillBuild Page(LocalGameplayProfile profile,byte page)
    {
        Validate(profile);if(page>1)throw new InvalidDataException("Invalid skill page");
        return profile.SkillStyles is {} state&&state.Active!=page?state.Other:CapturePage(profile);
    }
    public static void RequireSelected(LocalGameplayProfile profile,byte requested)
    {
        Validate(profile);
        if(profile.SkillStyles is {} state&&requested!=255&&requested!=state.Active)
            throw new LocalSkillRuleException("Skill request targets an inactive ordinary style",19);
    }
    public static void ValidateTransition(LocalGameplayProfile before,LocalGameplayProfile after,bool sharedProgression=false)
    {
        Validate(before);Validate(after);
        if((before.SkillStyles is null)!=(after.SkillStyles is null))
            throw new InvalidDataException("Generic gameplay updates cannot grant or remove a skill style entitlement");
        if(before.SkillStyles is {} old&&after.SkillStyles is {} next&&old.Active!=next.Active)
        {
            var switched=Switch(before,old.Active);
            if(!LocalItemRules.SameProfile(switched,after))throw new InvalidDataException("Skill style switch must preserve both exact builds and all other progression");
        }
        else if(before.SkillStyles is {} prior&&after.SkillStyles is {} result
            &&(prior.Other.Sp!=result.Other.Sp||prior.Other.Tp!=result.Other.Tp||!prior.Other.Skills.SequenceEqual(result.Other.Skills)))
        {
            // The existing shared advancement/quest planners own grants and
            // refunds. Training and resets cannot copy into the inactive page.
            bool common=sharedProgression||before.Progression.Experience!=after.Progression.Experience
                ||before.Progression.GrowType!=after.Progression.GrowType
                ||System.Text.Json.JsonSerializer.Serialize(before.Quests)!=System.Text.Json.JsonSerializer.Serialize(after.Quests);
            bool earned=prior.Other.Skills.SequenceEqual(result.Other.Skills)&&before.Skills.SequenceEqual(after.Skills)
                &&after.Progression.Sp>=before.Progression.Sp&&after.Progression.Tp>=before.Progression.Tp
                &&result.Other.Sp-prior.Other.Sp==after.Progression.Sp-before.Progression.Sp
                &&result.Other.Tp-prior.Other.Tp==after.Progression.Tp-before.Progression.Tp;
            bool profession=prior.Other.Sp==result.Other.Sp&&prior.Other.Tp==result.Other.Tp
                &&before.ExpertJob is {} expert&&(after.ExpertJob is null||after.ExpertJob.Job==expert.Job)
                &&LocalExpertJobSkills.UpdatePage(prior.Other.Skills,LocalExpertJobSkills.SkillId(expert.Job),
                    grant:after.ExpertJob is not null,required:false).SequenceEqual(result.Other.Skills);
            if(!common&&!earned&&!profession)throw new InvalidDataException("Inactive skill page changes require matching shared progression");
        }
    }
    public static LocalGameplayProfile Switch(LocalGameplayProfile profile,byte current)
    {
        Validate(profile);
        var state=profile.SkillStyles??throw new LocalSkillRuleException("Second skill style is locked",1);
        if(current>1||current!=state.Active)throw new LocalSkillRuleException("Stale skill style switch",19);
        return Other(profile) with {DuelSkills=profile.DuelSkills,SkillStyles=new((byte)(current^1),CapturePage(profile))};
    }
    public static LocalGameplayProfile Grant(LocalCharacter character,ILocalSkillCatalog catalog)
    {
        var profile=character.Gameplay;Validate(profile);
        if(!profile.Initialized||profile.SkillStyles is not null)
            throw new LocalSkillRuleException("Skill style is uninitialized or already purchased",19);
        foreach(var row in profile.Skills)
            if(catalog.Get(character.Job,row.Id) is null)
                throw new LocalSkillRuleException("Skill point provenance is unavailable",21);
        // User-confirmed 2026-10-21: both pages have equal total budgets and
        // independently spend/save points. Derive the unallocated budget from
        // the existing saved balance and verified refundable ranks; never mint
        // lifetime points from level or replace the first page.
        var reset=LocalSkillResetRules.Reset(character.Job,character.Level,profile,0,catalog);
        var baseline=profile with {Skills=catalog.Initial(character.Job),SkillStyles=null,DuelSkills=null,
            Progression=profile.Progression with {Sp=reset.Sp,Tp=reset.Tp}};
        baseline=LocalSkillsRules.Advance(character.Job,character.Level,baseline,profile.Progression.GrowType,catalog);
        var result=LocalExpertJobSkills.Restore(profile with {SkillStyles=new(0,CapturePage(baseline))});
        Validate(result);
        return result;
    }
    public static void RequireOffer(LocalCashOffer offer)
    {
        if(offer.Commodity!=Commodity||offer.TemplateId!=TemplateId||offer.Count!=1||offer.Cera!=Cera||offer.Gold!=0
            ||offer.SkillStyle?.ResourceHash is not (SourceHash or Client110SourceHash)||offer.BattlePass is not null||offer.Premium is not null||offer.NativeFreePointOnly
            ||offer.TargetBagExpansion!=0||offer.TargetPersonalCargoCapacity!=0||offer.TargetExtendedPersonalCargoCapacity!=0||offer.TargetAccountCargoCapacity!=0||offer.TargetAvatarExpansion!=0
            ||offer.NameTag is not null||offer.PetTemplate is not null||offer.RevivalCoins||offer.AccountRestriction!=0||offer.CharacterRestriction!=0
            ||offer.AccountLimit!=0||offer.CharacterDailyLimit!=0||offer.OriginalCommodity!=0||offer.BonusItems.IsDefault||!offer.BonusItems.IsEmpty
            ||offer.RequiredCouponTemplates.IsDefault||!offer.RequiredCouponTemplates.IsEmpty||offer.OwnedItemExclusions.IsDefault||!offer.OwnedItemExclusions.IsEmpty)
            throw new InvalidDataException("Skill style product differs from the complete verified service");
    }
    public static void ValidatePurchase(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,
        LocalSkillStylePurchase purchase,ILocalCommerceCatalog catalog,ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,ILocalSkillCatalog skills)
    {
        if(purchase.LegacySource is not null)
        {
            var redemption=PlanLegacyRedemption(account,before,purchase,catalog,templates,skills);
            if(!LocalItemRules.SameAssets(redemption.Assets,next)
                ||!LocalAssetsRules.SameAccountFacts(account with {Selected=redemption.Character},account with {Selected=character}))
                throw new InvalidDataException("Legacy skill style redemption must consume its exact source and grant only the second page");
            return;
        }
        if(purchase.Lines.IsDefaultOrEmpty||purchase.QualitySeeds.IsDefault
            ||purchase.Lines.Any(line=>line is null)
            ||purchase.Lines.Count(line=>line.Ordinary&&catalog.ResolveCash(account.Selected!,line.Commodity).SkillStyle is not null)!=1)
            throw new InvalidDataException("A complete skill style cart must grant exactly one character entitlement");
        var plan=LocalCashCartRules.Plan(account,before,purchase.Lines,purchase.PurchasedAt,catalog,templates,avatars,purchase.QualitySeeds,skills);
        if(!LocalItemRules.SameAssets(plan.Assets,next)||!LocalAssetsRules.SameAccountFacts(account with {Selected=plan.Character},account with {Selected=character}))
            throw new InvalidDataException("Skill style purchase must commit exactly its complete cart and both skill pages");
    }
    public static LocalCashCartPlan PlanLegacyRedemption(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalSkillStylePurchase purchase,ILocalCommerceCatalog catalog,ILocalItemTemplates templates,ILocalSkillCatalog skills)
    {
        if(purchase.LegacySource is not {} proof||purchase.Lines.IsDefault||!purchase.Lines.IsEmpty
            ||purchase.QualitySeeds.IsDefault||!purchase.QualitySeeds.IsEmpty||purchase.PurchasedAt.ToUnixTimeSeconds()<=0
            ||proof.Item is null||string.IsNullOrEmpty(proof.PurchaseEvidenceSha256)
            ||proof.PurchaseEvidenceSha256.Length!=64||proof.PurchaseEvidenceSha256.Any(c=>!Uri.IsHexDigit(c)))
            throw new InvalidDataException("Legacy skill style redemption requires a complete frozen source and purchase evidence");
        var character=account.Selected??throw new InvalidDataException("Legacy skill style redemption needs a selected character");
        var offer=catalog.ResolveCash(character,Commodity);RequireOffer(offer);
        if(offer.SkillStyle!.ResourceHash!=Client110SourceHash)
            throw new InvalidDataException("Legacy skill style redemption belongs to the matched 110CN service");
        var source=LocalItemRules.All(before).SingleOrDefault(row=>row.InstanceId==proof.Item.InstanceId);
        var template=templates.Get(TemplateId)??throw new InvalidDataException("Legacy skill style source template is unavailable");
        long now=purchase.PurchasedAt.ToUnixTimeSeconds();
        if(source is null||source.InstanceId==Guid.Empty||!LocalItemRules.Same(source,proof.Item)
            ||source.Template.TemplateId!=TemplateId||source.Template.ResourceHash!=Client110SourceHash
            ||source.Template.Kind!=LocalItemKind.Stackable||source.Count==0
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Attributes.Locked
            ||LocalFixedExpirationPolicy.IsExpired(source,now)||LocalFixedExpirationPolicy.EffectiveExpiry(source) is not null
            ||!LocalItemRules.SameBoxSourceTemplate(source.Template,template)||!LocalItemRules.OrdinaryNew(source))
            throw new InvalidDataException("Legacy skill style source is missing changed locked expired or unsupported");
        string key="skill-style:legacy821:"+source.InstanceId.ToString("N");
        if(before.Receipts.ContainsKey(key))throw new InvalidDataException("Legacy skill style source was already redeemed");
        var nextCharacter=character with {Gameplay=Grant(character,skills)};
        var next=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:nextCharacter,debitTime:purchase.PurchasedAt);
        next=LocalReceiptChanges.Add(next,new(key,JsonSerializer.Serialize(new {Source=source,proof.PurchaseEvidenceSha256,proof.Operation,purchase.PurchasedAt}),
            JsonSerializer.Serialize(new {SourceCount=source.Count-1,SkillStyle=(byte)0})));
        return new(nextCharacter,next,false,[]);
    }
}
