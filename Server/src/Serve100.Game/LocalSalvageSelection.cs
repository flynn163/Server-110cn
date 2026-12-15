using System.Collections.Immutable;

namespace Serve100.Game;

// Revalidate against the owner's fresh read inside the existing commerce queue.
// The launcher only sends slot numbers and the digest of the preview.
public sealed record LocalSalvageSelection(Guid Operation, LocalCommerceOwnerScope Scope, long Revision,
    long AccountRevision, ImmutableArray<Guid> Instances)
{
    public static bool Eligible(LocalCharacter character, LocalItemAsset item)
    {
        if (item is not { Location:0,Slot:>=9 and <=64,Count:1,Raw119.Length:119 }
            || item.InstanceId == Guid.Empty || item.Template.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon)
            || item.Template.WornSlot == 13 || character.Gameplay.BuffRegistration?.Items.ContainsValue(item.InstanceId)==true)
            return false;
        var a = item.Attributes;
        if (a.Locked || a.UnlockAt != null || a.DisjointRestricted || a.Amalgamation != null ||
            a.Reinforcement!=0 || a.Forge!=0 || a.AmplificationType!=0 || a.AmplificationValue!=0 ||
            a.InitialAmplification || a.Enchantment!=0 || a.EnchantUpgradeCount!=0 || a.TitleEnchant!=null ||
            a.Inherited || a.BakalWeaponEffectRegistered || a.Mythology!=null || a.EpicExchangeInstance ||
            a.Selection!=null || a.ExpiresAt!=null || item.Template.TradePolicy!=null || a.TradeState!=null)
            return false;
        if (a.Epic110Options is { } e && (e.IsMistGear || e.TransferredMask!=0 || e.UsedCount!=0 ||
            e.ExtraFlags!=0 || e.SpecialEquipMode!=0 || e.TransformationFlag!=0 || e.OptionExp!=0))
            return false;
        return LocalDisassemblySource.From(item).MatchesCore();
    }

    public bool Matches(LocalDisassembleCommand request, LocalAccountSnapshot account, LocalChannelState? channel,
        LocalAssetsSnapshot before)
    {
        if (Operation==Guid.Empty || request is not {List:0,Tool:ushort.MaxValue,Npc:30,AllowClient110PetArtifacts:false}
            || channel is not {Kind:LocalChannelKind.Town} || !Scope.Matches(account,channel)
            || account.Selected is not {} character || before.Revision!=Revision || before.AccountRevision!=AccountRevision
            || Instances.IsDefaultOrEmpty || Instances.Length!=request.Slots.Length || Instances.Length>56)
            return false;
        var items=LocalItemRules.All(before).Where(x=>x.Location==0).ToDictionary(x=>x.Slot);
        for(int i=0;i<Instances.Length;i++)
            if(!items.TryGetValue(request.Slots[i],out var item) || item.InstanceId!=Instances[i] || !Eligible(character,item))
                return false;
        return true;
    }
}
