using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAvatarCloneTemplate(uint Id,string Hash,ushort Slot,bool IsClone);
public interface ILocalAvatarCloneCatalog
{LocalAvatarCloneTemplate? Get(uint id);}
public sealed record LocalAvatarCloneMovePlan(LocalAssetMove Request,bool AllowPremium,LocalCharacter Character,
    LocalAssetMoveResult Result,ILocalAvatarCloneCatalog Catalog)
{public LocalChannelTownScene? TownScene {get;init;}}

public static class LocalAvatarCloneMoveRules
{
    public static LocalAvatarCloneMovePlan Plan(LocalAccountSnapshot account,LocalAssetMove request,ILocalAvatarCloneCatalog catalog,bool allowPremium=true,
        LocalChannelTownScene? townScene=null)
    {
        townScene?.RequireTown(account);
        var character=account.Selected??throw new InvalidDataException("Clone move requires a selected character");
        var move=LocalSpecialMoveRules.Plan(account,character.Gameplay,request,allowPremium);
        var prior=character.Gameplay.SpecialAssets.Items;
        var next=move.Next.SpecialAssets.Items.ToBuilder();
        for(int index=0;index<next.Count;index++)
        {
            var row=next[index];
            if(row.Location!=3||row.Slot>10||row.Avatar is null)continue;
            var original=prior.Single(x=>x.InstanceId==row.InstanceId);
            if(original.Location==row.Location&&original.Slot==row.Slot)continue;
            var rule=Checked(row,catalog);
            if(!rule.IsClone)continue;
            var donor=prior.SingleOrDefault(x=>x.Location==3&&x.Slot==row.Slot);
            uint appearance=0;
            if(donor is not null && !LocalFixedExpirationPolicy.IsExpired(donor,DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            {
                if(donor.Avatar is null)throw new InvalidDataException("Clone appearance donor is not an avatar");
                var donorRule=Checked(donor,catalog);
                appearance=donorRule.IsClone?donor.Avatar.Option:donor.Template.TemplateId;
                if(appearance!=0)
                {
                    var visual=catalog.Get(appearance);
                    if(visual is null||visual.Slot!=row.Slot||visual.IsClone)
                        throw new InvalidDataException("Clone appearance must resolve to a normal same-part resource");
                }
            }
            next[index]=row with {Avatar=row.Avatar with {Option=appearance}};
        }
        return new(request,allowPremium,character with {Gameplay=move.Next with
            {SpecialAssets=move.Next.SpecialAssets with {Items=next.ToImmutable()}}},move.Result,catalog){TownScene=townScene};
    }
    private static LocalAvatarCloneTemplate Checked(LocalSpecialAsset row,ILocalAvatarCloneCatalog catalog)
    {
        var rule=catalog.Get(row.Template.TemplateId);
        if(rule is null||rule.Hash!=row.Template.ResourceHash||rule.Slot!=row.Template.WornSlot||rule.Slot!=row.Slot)
            throw new InvalidDataException("Avatar clone resource does not match the frozen worn instance");
        return rule;
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAvatarCloneMovePlan plan)
    {
        LocalAssetsRules.Validate(before,account);
        var expected=Plan(account,plan.Request,plan.Catalog,plan.AllowPremium,plan.TownScene);
        if(expected.Result!=plan.Result||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Clone move changes unrelated instances, details or profile facts");
        LocalAssetsRules.ValidateGameplayPlan(account,before,LocalAvatarDyeRules.RestoreDetails(plan.Character,account.Selected!),before);
    }
}
