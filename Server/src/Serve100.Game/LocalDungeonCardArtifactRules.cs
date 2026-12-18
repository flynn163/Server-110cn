using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Frozen card artifact creation, owned by the existing gameplay transaction.</summary>
public static class LocalDungeonCardArtifactRules
{
    public const string FreePolicy="PVFFreeArtifactCard/v1";
    public const string PaidPolicy="PVFNormalPaidArtifactCard/v1";

    public static void Validate(LocalDungeonCardRewardPlan reward)
    {
        if(reward.Artifact is not {} artifact)
        {
            if(reward.Policy==FreePolicy)throw new InvalidDataException("Artifact card lost its frozen source");
            return;
        }
        if(reward.Policy is not (FreePolicy or LocalDungeonSettlementRules.ZeroGoldFreePolicy)||!reward.Items.IsDefaultOrEmpty)
            throw new InvalidDataException("Free artifact card lost its source or contains ordinary rewards");
        ValidateArtifact(artifact);
    }

    public static void Validate(LocalDungeonPaidCardRewardPlan reward)
    {
        bool source=LocalDungeonSettlementRules.OrdinaryPaidSource(reward.Policy,PaidPolicy);
        if(reward.Artifact is not {} artifact)
        {
            if(source)throw new InvalidDataException("Paid artifact card lost its frozen source");
            return;
        }
        if(!source||reward.Surprise||(!reward.BlackDiamondFree&&reward.Cost==0)||(reward.BlackDiamondFree&&reward.Cost!=0)
            ||reward.Gold!=0||reward.UnavailableReason is not null
            ||reward.Items.IsDefault||!reward.Items.IsEmpty)
            throw new InvalidDataException("Paid artifact card requires one complete ordinary-source award and price");
        ValidateArtifact(artifact);
    }

    private static void ValidateArtifact(LocalDungeonCardArtifactReward artifact)
    {
        var template=artifact.Template;
        if(artifact.QualitySeed is 0 or >=999999999||template is null||template.Kind!=LocalSpecialItemKind.PetArtifact
            ||!LocalSpecialAssetsRules.ValidTemplate(template)||template.ResourceExpiration is not null
            ||template.RelativeLifetimeSeconds!=0||template.DailyDeletion||template.WeeklyDeletionDay is not null)
            throw new InvalidDataException("Artifact card is outside its complete static creation source");
        _=LocalGiftSpecialRewards.Artifact(template,DateTimeOffset.UnixEpoch,artifact.QualitySeed);
    }

    public static LocalCharacter Grant(LocalCharacter character,LocalDungeonCardRewardPlan reward,out ImmutableArray<LocalSpecialAsset> grants)
    {Validate(reward);return Grant(character,reward.Artifact,out grants);}
    public static LocalCharacter Grant(LocalCharacter character,LocalDungeonPaidCardRewardPlan reward,out ImmutableArray<LocalSpecialAsset> grants)
    {Validate(reward);return Grant(character,reward.Artifact,out grants);}
    private static LocalCharacter Grant(LocalCharacter character,LocalDungeonCardArtifactReward? artifact,out ImmutableArray<LocalSpecialAsset> grants)
    {
        grants=default;if(artifact is null)return character;
        var gift=LocalGiftSpecialRewards.Artifact(artifact.Template,DateTimeOffset.UnixEpoch,artifact.QualitySeed);
        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[gift]);
        grants=profile.SpecialAssets.Items.Where(row=>row.InstanceId==Guid.Empty).ToImmutableArray();
        if(grants.Length!=1)throw new InvalidDataException("Artifact card did not prepare one complete special instance");
        return character with {Gameplay=profile};
    }

    public static void ValidateReceipt(LocalDungeonCardRewardPlan reward,ImmutableArray<LocalSpecialAsset> grants)
    {Validate(reward);ValidateReceipt(reward.Artifact,grants);}
    public static void ValidatePaidReceipt(LocalDungeonPaidCardRewardPlan? reward,ImmutableArray<LocalSpecialAsset> grants)
    {if(reward is not null)Validate(reward);ValidateReceipt(reward?.Artifact,grants);}
    private static void ValidateReceipt(LocalDungeonCardArtifactReward? artifact,ImmutableArray<LocalSpecialAsset> grants)
    {
        if(artifact is null)
        {
            if(!grants.IsDefault)throw new InvalidDataException("Ordinary card acquired an unexpected special instance");
            return;
        }
        if(grants.IsDefault||grants.Length!=1)throw new InvalidDataException("Artifact card has no committed special grant");
        var actual=grants[0];LocalSpecialAssetsRules.Validate(new(grants));
        var expected=LocalGiftSpecialRewards.Artifact(artifact.Template,DateTimeOffset.UnixEpoch,artifact.QualitySeed);
        var pending=new LocalSpecialAsset(Guid.Empty,artifact.Template,7,actual.Slot,expected.Attributes,expected.Core153,Artifact:expected.Artifact);
        if(actual.Template!=artifact.Template||actual.Location!=7||actual.Slot is <160 or >215||actual.InstanceId==Guid.Empty)
            throw new InvalidDataException("Artifact card grant does not match its frozen source");
        if(actual.Artifact is not {} detail||detail.DetailId==Guid.Empty||!LocalSpecialReceiptRules.Matches([pending],grants))
            throw new InvalidDataException("Artifact card grant lost its complete core or detail");
    }
}
