using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalCashPackageContent(LocalItemTemplate Template,uint Count);
public sealed record LocalCashPackageOffer(LocalItemTemplate Template,ImmutableArray<LocalCashPackageContent> Contents);

public static class LocalCashPackageRules
{
    public static LocalAssetsSnapshot Open(LocalAccountSnapshot account,LocalAssetsSnapshot before,ushort slot,
        LocalCashPackageOffer offer,DateTimeOffset now)
    {
        var source=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0 && r.Slot==slot)
            ??throw LocalGiftBoxRules.Reject(LocalGiftFailure.MissingSource,"Cash package source slot is empty");
        if(!LocalItemQuickSlots.OpenInventory(source,before))
            throw LocalGiftBoxRules.Reject(LocalGiftFailure.MissingSource,"Cash package source slot is not open");
        var character=account.Selected!;long seconds=now.ToUnixTimeSeconds();
        LocalGiftBoxRules.CheckSource(source,character,seconds,allowArcher:offer.Template.ArcherPermitted);
        if(!source.Template.CashPackage || !LocalItemRules.SameBoxSourceTemplate(source.Template,offer.Template)
            || source.Template.ResourceExpiration is not null && !LocalFixedExpirationPolicy.DisableFixedExpirations && source.Attributes.ExpiresAt is null
            || !LocalItemRules.OrdinaryUsable(source)
            || offer.Contents.IsDefaultOrEmpty || offer.Contents.Length>255)
            throw new InvalidDataException("Cash package source, expiry or buyer is unavailable");
        var grants=offer.Contents.Select(content=>
        {
            var template=content.Template;
            long? deadline=LocalFixedExpirationPolicy.EffectiveResourceExpiration(template);
            if(!template.CashPackageReward || !LocalItemRules.ValidTemplate(template) || content.Count==0
                || deadline is {} end && end<=seconds)
                throw LocalGiftBoxRules.Reject(LocalGiftFailure.UnavailableReward,"Cash package complete reward is unavailable or expired");
            var raw=new byte[119];if(deadline is {} expiry)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)expiry));
            return new LocalAssetGrant(template,content.Count,new(0,0,ExpiresAt:deadline),raw.ToImmutableArray());
        }).ToImmutableArray();
        return LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source)],grants,new());
    }
}
