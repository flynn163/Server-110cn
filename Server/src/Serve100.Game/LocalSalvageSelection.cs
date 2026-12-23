using System.Collections.Immutable;

namespace Serve100.Game;

// Revalidate against the owner's fresh read inside the existing commerce queue.
// The launcher only sends slot numbers and the digest of the preview.
public sealed record LocalSalvageSelection(Guid Operation, LocalCommerceOwnerScope Scope, long Revision,
    long AccountRevision, ImmutableArray<Guid> Instances)
{
    public static bool Eligible(LocalCharacter character, LocalItemAsset item) => ProtectionReason(character,item) is null;

    public static string? ProtectionReason(LocalCharacter character, LocalItemAsset item, LocalAssetsSnapshot assets)
        => LocalItemQuickSlots.OpenInventory(item,assets) ? ProtectionReason(character,item) : "背包格未开放";

    public static string? ProtectionReason(LocalCharacter character, LocalItemAsset item)
    {
        if (item is not { Location:0,Slot:>=9 and <=64,Count:1,Raw119.Length:119 }
            || item.InstanceId == Guid.Empty || item.Template.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon))
            return "装备位置或数据异常";
        if (item.Template.WornSlot == 13) return "称号";
        if (character.Gameplay.BuffRegistration?.Items.ContainsValue(item.InstanceId)==true) return "已登记换装";
        var a = item.Attributes;
        if (a.UnlockAt != null) return "解锁等待中";
        if (a.Locked) return "已锁定";
        if (a.DisjointRestricted) return "禁止分解";
        if (a.Amalgamation != null) return "已融合";
        if (a.Reinforcement!=0) return a.AmplificationType!=0 ? $"增幅 +{a.Reinforcement}" : $"强化 +{a.Reinforcement}";
        if (a.Forge!=0) return $"锻造 +{a.Forge}";
        if (a.Enchantment!=0 || a.EnchantUpgradeCount!=0 || a.TitleEnchant!=null) return "已附魔";
        if (a.Inherited) return "已继承";
        if (a.BakalWeaponEffectRegistered) return "已登记巴卡尔属性";
        if (a.Mythology!=null) return "神话装备";
        if (a.Selection!=null) return "带有自选属性";
        if (a.ExpiresAt!=null || item.Template.RentalWeapon || item.Template.ResourceExpiration!=null) return "限时或租赁装备";
        if (item.Template.TradePolicy!=null || a.TradeState!=null) return "特殊交易状态";
        if (a.EpicExchangeInstance && a.BanTransportStone) return "特殊兑换装备";
        if (a.Epic110Options is { } e && (e.IsMistGear || e.TransferredMask!=0 || e.UsedCount!=0 ||
            e.ExtraFlags!=0 || e.SpecialEquipMode!=0 || e.TransformationFlag!=0 || e.OptionExp!=0))
            return e.IsMistGear ? "百变装备" : "词条已成长或改造";
        if (a.HasUnidentifiedAmplification)
            return a.InitialAmplification && LocalExpertJobDisassemblyOperations.MatchesUpgrade(item)
                ? null : "异界气息数据不完整";
        if (a.AmplificationType!=0 || a.AmplificationValue!=0 || a.InitialAmplification) return "已有增幅属性";
        return LocalDisassemblySource.From(item).MatchesCore() ? null : "装备数据不一致";
    }

    // The assistant provides a public level-4 service, without personal-machine bonuses.
    public const byte MachineLevel = 4;
    public static bool SupportsUnidentified(ILocalExpertJobCatalog expert, uint template) =>
        expert.FindDisassemblyEquipment(template) is {} equipment &&
        expert.FindJob(3)?.Disassembly?.Rows.Any(r=>r.MachineIndex==MachineLevel-1 &&
            r.Rarity==equipment.Rarity && r.State==1)==true;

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
            if(!items.TryGetValue(request.Slots[i],out var item) || item.InstanceId!=Instances[i] || ProtectionReason(character,item,before) is not null)
                return false;
        return true;
    }
}
