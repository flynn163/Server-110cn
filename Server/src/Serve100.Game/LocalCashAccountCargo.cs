using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalCashAccountCargoStage(uint Commodity,uint TemplateId,ushort PreviousCapacity,ushort Capacity);

/// <summary>Account-cargo cash checkout immediately upgrades the shared bank; its display item is never granted.</summary>
public static class LocalCashAccountCargoRules
{
    // Native05B14010 selects the adjacent record in AccountCargo.etc, including the non-CERA records.
    // Required level60 is checked only when the bank is closed (native04C6832E); it does not gate these upgrades.
    public static ImmutableArray<LocalCashAccountCargoStage> Stages {get;}=
    [
        new(100534,2681921,8,16),new(102045,2682968,32,40),new(102108,2683046,40,48),
        new(102316,2683324,48,56),new(102659,2683926,56,64),
        new(103665,490700152,64,72),new(103666,490700153,72,80),new(103667,490700154,80,88),
        new(103668,490700155,88,96),new(103669,490700156,96,104),new(103670,490700157,104,112),
        new(103671,490700158,112,120),new(104893,490702625,120,128),new(104894,490702626,128,136),
        new(104895,490702627,136,144),new(104896,490702628,144,152),new(104897,490702629,152,160),
        new(104898,490702630,160,168),new(104899,490702631,168,176),new(104900,490702632,176,184),
        new(104901,490702633,184,192),new(104902,490702634,192,200),new(104903,490702635,200,208),
        new(104904,490702636,208,216),new(104905,490702637,216,224),new(104906,490702638,224,232),
        new(104907,490702639,232,240)
    ];

    public static ushort Target(uint commodity,uint template)
        =>Stages.FirstOrDefault(stage=>stage.Commodity==commodity && stage.TemplateId==template)?.Capacity??0;

    public static LocalAssetsSnapshot PlanPurchase(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCashOffer offer)
    {
        LocalAssetsRules.Validate(before,account);
        var stage=Stages.FirstOrDefault(row=>row.Commodity==offer.Commodity && row.TemplateId==offer.TemplateId);
        if(stage is null || offer.TargetAccountCargoCapacity!=stage.Capacity || before.AccountCargoCapacity!=stage.PreviousCapacity
            || offer.Count!=1 || offer.Cera is 0 or >int.MaxValue || offer.TargetBagExpansion!=0 || offer.TargetPersonalCargoCapacity!=0 || offer.TargetExtendedPersonalCargoCapacity!=0 || offer.TargetAvatarExpansion!=0
            || offer.NameTag is not null || offer.RevivalCoins || offer.PetTemplate is not null || offer.BonusItems.IsDefault || !offer.BonusItems.IsEmpty
            || offer.AccountRestriction!=0 || offer.AccountLimit!=0 || offer.CharacterRestriction!=0 || offer.CharacterDailyLimit!=0)
            throw new InvalidDataException("Account cargo purchase requires its next matched native stage and complete cash offer");
        if(before.Cera<offer.Cera)throw new InvalidDataException("Insufficient CERA");
        return LocalAssetMutations.PlanChange(account,before,[],[],new(Cera:-(long)offer.Cera))
            with {AccountCargoCapacity=stage.Capacity};
    }

    public static void ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
    {
        if(next.AccountCargoCapacity==before.AccountCargoCapacity)return;
        if(LocalAssetsRules.NewGmMaintenanceKind(before,next)==LocalGmMaintenanceKind.FillStorageCapacity)return;
        var previous=account.Selected!;
        if(!Stages.Any(stage=>stage.PreviousCapacity==before.AccountCargoCapacity && stage.Capacity==next.AccountCargoCapacity)
            || next.Cera>=before.Cera
            || !LocalItemRules.SameAssets(before,next with {Cera=before.Cera,AccountCargoCapacity=before.AccountCargoCapacity})
            || character.Level!=previous.Level || character.State!=previous.State
            || !character.Stats.Values.OrderBy(pair=>pair.Key).SequenceEqual(previous.Stats.Values.OrderBy(pair=>pair.Key))
            || !LocalItemRules.SameProfile(character.Gameplay,previous.Gameplay))
            throw new InvalidDataException("Account cargo expansion must purchase exactly its next stage without changing unrelated facts");
    }
}
