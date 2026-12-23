using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>
/// 契约道具折算出的账号特权增量。作为资产事务的专用证明传下去：
/// store 只用它放行 "premium 按契约时长递增" 这一种变更，其余情况仍然拒绝。
/// </summary>
public sealed record LocalContractGrantProof(LocalAccountPremium Premium,int Contracts)
{
    /// <summary>本次当场折算并移出主背包的已有实例数量（供邮件领取转移核验使用）。</summary>
    public ImmutableDictionary<Guid,uint> ConsumedItems {get;init;}=ImmutableDictionary<Guid,uint>.Empty;
}

/// <summary>
/// 契约道具自动生效公共规则：任何渠道（开礼盒/固定礼包/领邮件/任务奖励/NPC购买/战令领取）
/// 新进入主背包的已登记契约道具，均立即折算成账号到期时间并移出背包；
/// 对历史已落在背包里的契约道具，也支持右键直接使用激活。
/// </summary>
public static class LocalContractActivation
{
    internal static LocalAccountPremium Extend(LocalAccountPremium premium,LocalContractRegistry.ContractGrant grant,
        uint count,DateTimeOffset now)
    {
        long seconds=checked(grant.TotalSeconds*count);
        if(seconds<=0||seconds>int.MaxValue)
            throw new InvalidDataException("Contract grant quantity exceeds the supported range");
        return LocalPremiumRules.Grant(premium,grant.PremiumType,(int)seconds,now);
    }

    public static (LocalAssetsSnapshot Assets,LocalContractGrantProof? Proof) ActivateNewInventoryContracts(
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,DateTimeOffset now)
    {
        if(LocalContractRegistry.Count==0)return (next,null);
        var beforeById=before.Items
            .Where(r=>r.Location==0&&r.InstanceId!=Guid.Empty)
            .ToDictionary(r=>r.InstanceId,r=>r.Count);
        var premium=next.Premium;
        int granted=0;
        var consumed=ImmutableDictionary.CreateBuilder<Guid,uint>();
        var items=ImmutableArray.CreateBuilder<LocalItemAsset>(next.Items.Length);
        bool changed=false;
        foreach(var row in next.Items)
        {
            if(row.Location!=0||!LocalContractRegistry.TryGet(row.Template.TemplateId,out var grant))
            {
                items.Add(row);
                continue;
            }
            uint prior=row.InstanceId==Guid.Empty?0u:beforeById.GetValueOrDefault(row.InstanceId);
            if(row.Count<=prior)
            {
                items.Add(row);
                continue;
            }
            uint delta=row.Count-prior;
            premium=Extend(premium,grant,delta,now);
            granted=checked(granted+(int)Math.Min(delta,int.MaxValue));
            changed=true;
            if(row.InstanceId!=Guid.Empty)
                consumed[row.InstanceId]=checked(consumed.GetValueOrDefault(row.InstanceId)+delta);
            if(prior>0)
                items.Add(row with {Count=prior});
        }
        if(!changed||granted==0)return (next,null);
        var updated=next with {Items=items.ToImmutable(),Premium=premium};
        var proof=new LocalContractGrantProof(premium,granted){ConsumedItems=consumed.ToImmutable()};
        return (updated,proof);
    }

    public static (LocalAssetsSnapshot Assets,LocalContractGrantProof Proof) ActivateDirectSlot(
        LocalAccountSnapshot account,LocalAssetsSnapshot before,ushort slot,uint openCount,DateTimeOffset now)
    {
        var row=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0&&r.Slot==slot)
            ??throw LocalGiftBoxRules.Reject(LocalGiftFailure.MissingSource,"Contract source slot is empty");
        if(!LocalContractRegistry.TryGet(row.Template.TemplateId,out var grant))
            throw LocalGiftBoxRules.Reject(LocalGiftFailure.UnavailableReward,"Item is not a registered contract");
        if(!LocalItemQuickSlots.OpenInventory(row,before))
            throw LocalGiftBoxRules.Reject(LocalGiftFailure.MissingSource,"Contract source slot is not open");
        if(row.Template.Kind!=LocalItemKind.Stackable||!LocalItemRules.OrdinaryUsable(row))
            throw LocalGiftBoxRules.Reject(LocalGiftFailure.UnavailableReward,"Contract source is not a usable stack");
        if(openCount==0||openCount>row.Count)
            throw LocalGiftBoxRules.Reject(LocalGiftFailure.Quantity,"Contract activation quantity exceeds owned count");
        long seconds=checked(grant.TotalSeconds*openCount);
        if(seconds<=0||seconds>int.MaxValue)
            throw new InvalidDataException("Contract grant quantity exceeds the supported range");
        var debited=LocalAssetMutations.PlanChange(account,before,[new LocalAssetDebit(row.InstanceId,openCount,row)],[],new());
        var premium=LocalPremiumRules.Grant(debited.Premium,grant.PremiumType,(int)seconds,now);
        var updated=debited with {Premium=premium};
        var consumed=row.InstanceId==Guid.Empty
            ?ImmutableDictionary<Guid,uint>.Empty
            :ImmutableDictionary<Guid,uint>.Empty.Add(row.InstanceId,openCount);
        return (updated,new LocalContractGrantProof(premium,checked((int)openCount)){ConsumedItems=consumed});
    }
}
