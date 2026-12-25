using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalCashCargoStage(uint Commodity,uint TemplateId,ushort PreviousCapacity,ushort Capacity);

/// <summary>Native personal-cargo checkout changes capacity immediately and never creates a bag item.</summary>
public static class LocalCashCargoRules
{
    // Native02BF7600 uses the current capacity-table index to select the next SKU and display template.
    // Keep the legacy list unchanged. The extra 110CN service is admitted only when present in the shop.
    public static ImmutableArray<LocalCashCargoStage> Stages {get;}=
    [
        new(100064,57,24,40),new(100065,58,40,56),new(100066,59,56,72),
        new(100067,60,72,88),new(100068,61,88,104),new(100069,62,104,120),
        new(101062,2660235,120,136),new(101063,2660236,136,152),
        new(103662,10098631,152,168),new(103663,10098632,168,184),new(103664,10098633,184,200),
        new(104889,10304724,200,216),new(104890,10304725,216,232),
        new(104891,10304726,232,248),new(104892,10304727,248,264)
    ];

    public static ImmutableArray<LocalCashCargoStage> Client110Stages {get;}=
        [new(100063,50,8,24), .. Stages];

    // 110CN's second vault has no product at index 0 (8 slots). Index 1 is the first purchasable stage.
    public const ushort Client110ExtendedOpeningCapacity=24;
    public static ushort ExtendedCapacityFromStorage(ushort stored,bool client110)
        =>client110 && stored==8 ? Client110ExtendedOpeningCapacity : stored;

    public static ImmutableArray<LocalCashCargoStage> ExtendedStages {get;}=
    [
        new(106378,10333160,Client110ExtendedOpeningCapacity,40),new(106379,10333161,40,56),new(106380,10333162,56,72),
        new(106381,10333163,72,88),new(106382,10333164,88,104),new(106383,10333165,104,120),
        new(106384,10333166,120,136),new(106385,10333167,136,152),
        new(106386,10333168,152,168),new(106387,10333169,168,184),new(106388,10333170,184,200),
        new(106389,10333171,200,216),new(106390,10333172,216,232),
        new(106391,10333173,232,248),new(106392,10333174,248,264)
    ];

    public static ushort Target(uint commodity,uint template)
        =>Client110Stages.FirstOrDefault(stage=>stage.Commodity==commodity && stage.TemplateId==template)?.Capacity??0;

    public static ushort ExtendedTarget(uint commodity,uint template)
        =>ExtendedStages.FirstOrDefault(stage=>stage.Commodity==commodity && stage.TemplateId==template)?.Capacity??0;

    public static LocalAssetsSnapshot PlanPurchase(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCashOffer offer)
    {
        LocalAssetsRules.Validate(before,account);
        var stage=Client110Stages.FirstOrDefault(row=>row.Commodity==offer.Commodity && row.TemplateId==offer.TemplateId);
        bool stageMatched=stage is not null && (before.PersonalCargoCapacity==stage.PreviousCapacity
            ||(before.PersonalCargoCapacity==8 && stage.Commodity==100064));
        if(stage is null || offer.TargetPersonalCargoCapacity!=stage.Capacity || offer.TargetExtendedPersonalCargoCapacity!=0 || !stageMatched
            || offer.Count!=1 || offer.Cera is 0 or >int.MaxValue || offer.TargetBagExpansion!=0 || offer.TargetAccountCargoCapacity!=0
            || offer.TargetAvatarExpansion!=0 || offer.NameTag is not null || offer.RevivalCoins
            || offer.PetTemplate is not null || offer.BonusItems.IsDefault || !offer.BonusItems.IsEmpty
            || offer.AccountRestriction!=0 || offer.AccountLimit!=0 || offer.CharacterRestriction!=0 || offer.CharacterDailyLimit!=0)
            throw new InvalidDataException("Personal cargo purchase requires its next matched native stage and complete cash offer");
        if(before.Cera<offer.Cera)throw new InvalidDataException("Insufficient CERA");
        return LocalAssetMutations.PlanChange(account,before,[],[],new(Cera:-(long)offer.Cera))
            with {PersonalCargoCapacity=stage.Capacity};
    }

    public static LocalAssetsSnapshot PlanExtendedPurchase(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCashOffer offer)
    {
        LocalAssetsRules.Validate(before,account);
        var stage=ExtendedStages.FirstOrDefault(row=>row.Commodity==offer.Commodity && row.TemplateId==offer.TemplateId);
        bool stageMatched=stage is not null && (before.ExtendedPersonalCargoCapacity==stage.PreviousCapacity
            ||(before.ExtendedPersonalCargoCapacity==8 && stage.Commodity==106378));
        if(stage is null || offer.TargetExtendedPersonalCargoCapacity!=stage.Capacity || offer.TargetPersonalCargoCapacity!=0 || !stageMatched
            || offer.Count!=1 || offer.Cera is 0 or >int.MaxValue || offer.TargetBagExpansion!=0 || offer.TargetAccountCargoCapacity!=0
            || offer.TargetAvatarExpansion!=0 || offer.NameTag is not null || offer.RevivalCoins
            || offer.PetTemplate is not null || offer.BonusItems.IsDefault || !offer.BonusItems.IsEmpty
            || offer.AccountRestriction!=0 || offer.AccountLimit!=0 || offer.CharacterRestriction!=0 || offer.CharacterDailyLimit!=0)
            throw new InvalidDataException("Extended personal cargo purchase requires its next matched native stage and complete cash offer");
        if(before.Cera<offer.Cera)throw new InvalidDataException("Insufficient CERA");
        return LocalAssetMutations.PlanChange(account,before,[],[],new(Cera:-(long)offer.Cera))
            with {ExtendedPersonalCargoCapacity=stage.Capacity};
    }

    public static void ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
    {
        if(LocalAssetsRules.NewGmMaintenanceKind(before,next)==LocalGmMaintenanceKind.FillStorageCapacity)return;
        var previous=account.Selected!;
        if(next.PersonalCargoCapacity!=before.PersonalCargoCapacity)
        {
            bool validStep=Client110Stages.Any(stage=>stage.PreviousCapacity==before.PersonalCargoCapacity && stage.Capacity==next.PersonalCargoCapacity)
                ||(before.PersonalCargoCapacity==8 && next.PersonalCargoCapacity==40);
            if(!validStep
                || next.Cera>=before.Cera
                || !LocalItemRules.SameAssets(before,next with {Cera=before.Cera,PersonalCargoCapacity=before.PersonalCargoCapacity})
                || character.Level!=previous.Level || character.State!=previous.State
                || !character.Stats.Values.OrderBy(pair=>pair.Key).SequenceEqual(previous.Stats.Values.OrderBy(pair=>pair.Key))
                || !LocalItemRules.SameProfile(character.Gameplay,previous.Gameplay))
                throw new InvalidDataException("Personal cargo expansion must purchase exactly its next stage without changing unrelated facts");
        }
        if(next.ExtendedPersonalCargoCapacity!=before.ExtendedPersonalCargoCapacity)
        {
            bool validStep=ExtendedStages.Any(stage=>stage.PreviousCapacity==before.ExtendedPersonalCargoCapacity && stage.Capacity==next.ExtendedPersonalCargoCapacity)
                ||(before.ExtendedPersonalCargoCapacity==8 && next.ExtendedPersonalCargoCapacity==40);
            if(!validStep
                || next.Cera>=before.Cera
                || !LocalItemRules.SameAssets(before,next with {Cera=before.Cera,ExtendedPersonalCargoCapacity=before.ExtendedPersonalCargoCapacity})
                || character.Level!=previous.Level || character.State!=previous.State
                || !character.Stats.Values.OrderBy(pair=>pair.Key).SequenceEqual(previous.Stats.Values.OrderBy(pair=>pair.Key))
                || !LocalItemRules.SameProfile(character.Gameplay,previous.Gameplay))
                throw new InvalidDataException("Extended personal cargo expansion must purchase exactly its next stage without changing unrelated facts");
        }
    }
}
