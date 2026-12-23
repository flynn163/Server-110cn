using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalGiftBoxRules
{
    private readonly record struct GiftCapacityRange(byte Location,ushort First,ushort Last);
    private readonly record struct GiftCapacityKey(LocalItemTemplate Template,LocalItemAttributes Attributes);
    private sealed class GiftCapacityItem(LocalItemAsset sample)
    {
        public LocalItemAsset Sample {get;}=sample;
        public ulong Count {get;set;}
    }

    // Local policy: reserve an upper bound for every eligible pool before the first draw.
    // Independent category bounds may reserve mutually exclusive outcomes together; rejection never rerolls them.
    private static void EnsureRandomCapacity(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalAssetDebit> debits,IReadOnlyList<LocalGiftBoxRandomPool> eligible,
        ImmutableArray<LocalGiftBoxReward> bonus,DateTimeOffset now,uint openCount=1)
    {
        try
        {
            if(debits.IsDefault || bonus.IsDefault || bonus.Length>4096 || eligible.Sum(pool=>(long)pool.DrawCount)*openCount+bonus.Length>4096)
                throw new InvalidDataException("Gift random capacity inputs are invalid");
            var rows=LocalItemRules.All(before).ToDictionary(row=>row.InstanceId);
            foreach(var debit in debits)
            {
                if(!rows.TryGetValue(debit.InstanceId,out var row) || debit.Count==0 || debit.Count>row.Count
                    || debit.Expected is {} expected && !LocalItemRules.Same(row,expected))
                    throw new InvalidDataException("Gift random material capacity differs from its frozen debit");
                if(debit.Count==row.Count)rows.Remove(row.InstanceId);
                else rows[row.InstanceId]=row with {Count=row.Count-debit.Count};
            }
            var remaining=rows.Values.ToArray();var limits=before.CarryLimits;
            var samples=new Dictionary<GiftCapacityKey,GiftCapacityItem>();
            var slotUpper=new Dictionary<GiftCapacityRange,ulong>();
            var specialUpper=new Dictionary<LocalSpecialItemKind,ulong>();
            var units=new Dictionary<uint,long>();
            ulong gold=0,coin=0,weight=0,specialCount=0;
            long Unit(uint id)
            {
                if(limits is null)return 0;
                if(!units.TryGetValue(id,out long unit))
                {
                    unit=limits.Policy.ItemWeight(id);
                    if(unit<0)throw new InvalidDataException("Prepared gift item weight is negative");
                    units[id]=unit;
                }
                return unit;
            }
            // Match PlanChange: common materials use list 45 even if the PVF category is ordinary material.
            GiftCapacityRange Range(LocalItemTemplate template)=>template.AccountCommonInventory
                ?new(LocalItemRules.CommonInventoryLocation,0,LocalItemRules.CommonInventorySlotCount-1)
                :new(LocalItemRules.GrantLocation(template),LocalItemRules.BagFirstSlot(template),LocalItemRules.BagLastSlot(template,before));
            void Accumulate(IEnumerable<LocalGiftBoxReward> rewards,int draws)
            {
                var counts=new Dictionary<GiftCapacityKey,ulong>();var slots=new Dictionary<GiftCapacityRange,ulong>();
                var specials=new Dictionary<LocalSpecialItemKind,ulong>();
                ulong maximumGold=0,maximumCoin=0,maximumWeight=0,maximumSpecial=0;
                foreach(var reward in rewards)
                {
                    if(reward.Count==0)throw new InvalidDataException("Gift random complete reward count is invalid");
                    if(reward.Wallet is {} wallet)
                    {
                        if(!ValidWalletReward(reward,wallet))throw new InvalidDataException("Gift random wallet reward is invalid");
                        maximumGold=Math.Max(maximumGold,(ulong)wallet.Gold);maximumCoin=Math.Max(maximumCoin,(ulong)wallet.Coin);
                    }
                    else if(reward.SpecialProduct is {} product)
                    {
                        if(product.Template.TemplateId!=reward.TemplateId)throw new InvalidDataException("Gift random special identity is invalid");
                        byte ability=product.Template.Kind!=LocalSpecialItemKind.Avatar?(byte)0:
                            reward.FixedAbility??(product.Abilities.Count==1?product.Abilities.Keys.Single():(byte)255);
                        _=LocalGiftSpecialRewards.Create(product,ability,now,1);
                        specials[product.Template.Kind]=Math.Max(specials.GetValueOrDefault(product.Template.Kind),reward.Count);
                        maximumSpecial=Math.Max(maximumSpecial,reward.Count);
                    }
                    else if(reward.Template is {} template && template.TemplateId==reward.TemplateId)
                    {
                        var grant=Grant(template,reward.Count,now,1);
                        if((template.AccountCommonInventory||template.AccountMaterialInventory) && reward.Count>LocalItemRules.CommonInventoryMaximumCount)
                            throw Reject(LocalGiftFailure.UnavailableReward,"Gift random account inventory grant exceeds the signed count limit");
                        var range=Range(template);
                        var sample=new LocalItemAsset(Guid.Empty,template,1,range.Location,range.First,grant.Attributes,grant.Raw119,[]);
                        if(!LocalItemRules.OrdinaryNew(sample))throw new InvalidDataException("Gift random ordinary creation policy is invalid");
                        var key=new GiftCapacityKey(template,grant.Attributes);
                        if(!samples.ContainsKey(key))samples.Add(key,new(sample));
                        counts[key]=Math.Max(counts.GetValueOrDefault(key),reward.Count);
                        if(LocalSharedMaterialRules.TrySlot(template.TemplateId,out _))
                        {
                            if(!LocalSharedMaterialRules.Plain(sample))throw new InvalidDataException("Gift random shared material requires its plain fixed-slot core");
                        }
                        else
                        {
                            ulong needed=template.Kind==LocalItemKind.Stackable?Ceiling(reward.Count,LocalItemRules.StackCapacity(template)):reward.Count;
                            slots[range]=Math.Max(slots.GetValueOrDefault(range),needed);
                            if(range.Location==0)maximumWeight=Math.Max(maximumWeight,checked((ulong)Unit(template.TemplateId)*reward.Count));
                        }
                    }
                    else throw new InvalidDataException(reward.UnavailableReason??"Gift random complete reward is unavailable");
                }
                foreach(var pair in counts)samples[pair.Key].Count=checked(samples[pair.Key].Count+checked(pair.Value*(ulong)draws));
                foreach(var pair in slots)slotUpper[pair.Key]=checked(slotUpper.GetValueOrDefault(pair.Key)+checked(pair.Value*(ulong)draws));
                foreach(var pair in specials)specialUpper[pair.Key]=checked(specialUpper.GetValueOrDefault(pair.Key)+checked(pair.Value*(ulong)draws));
                gold=checked(gold+checked(maximumGold*(ulong)draws));coin=checked(coin+checked(maximumCoin*(ulong)draws));
                weight=checked(weight+checked(maximumWeight*(ulong)draws));specialCount=checked(specialCount+checked(maximumSpecial*(ulong)draws));
            }
            foreach(var pool in eligible)Accumulate(pool.Entries.Where(entry=>entry.Weight>0).Select(entry=>entry.Reward),checked(pool.DrawCount*(int)openCount));
            foreach(var reward in bonus)Accumulate([reward],1);

            if(gold>uint.MaxValue-(ulong)before.Gold)throw CapacityError("Gift random gold wallet is full",LocalAssetLimitKind.Gold);
            if(coin>uint.MaxValue-(ulong)before.Coin)throw Reject(LocalGiftFailure.CoinLimit,"Gift random coin wallet is full");
            if(limits is not null)
            {
                long goldLimit=LocalGoldExpansionRules.CarryLimit(account.Selected!,limits.Policy);
                if(goldLimit<0 || limits.MaximumWeight<0)throw new InvalidDataException("Prepared gift carrying policy contains a negative limit");
                if(gold>0 && checked((ulong)before.Gold+gold)>(ulong)goldLimit)
                    throw CapacityError("Gift random gold would exceed the prepared level limit",LocalAssetLimitKind.Gold);
                ulong afterDebitWeight=0;
                foreach(var row in remaining.Where(row=>row.Location==0 && !LocalSharedMaterialRules.IsShared(row)))
                    afterDebitWeight=checked(afterDebitWeight+checked((ulong)Unit(row.Template.TemplateId)*row.Count));
                ulong maximum=(ulong)Math.Max(limits.MaximumWeight,LocalAssetCarryingRules.Weight(before));
                if(checked(afterDebitWeight+weight)>maximum)
                    throw CapacityError("Gift random inventory weight would exceed the character limit",LocalAssetLimitKind.Weight);
            }
            var state=account.Selected!.Gameplay.SpecialAssets;
            if(specialCount>255 || checked((ulong)state.Items.Length+specialCount)>LocalRuneAssetsRules.MaximumSpecialAssets)
                throw CapacityError("Gift random special grant batch is full");
            foreach(var pair in specialUpper)
            {
                var bag=LocalSpecialAssetsRules.Bag(pair.Key,state.AvatarExpansion);
                int occupied=state.Items.Count(row=>row.Location==bag.List && row.Slot>=bag.First && row.Slot<=bag.Last);
                if(pair.Value>(ulong)(bag.Last-bag.First+1-occupied))throw Reject(LocalGiftFailure.Inventory,"Gift random special destination category is full");
            }

            var distinctSlots=new Dictionary<GiftCapacityRange,ulong>();var sharedSeen=new HashSet<ushort>();
            foreach(var item in samples.Values)
            {
                var sample=item.Sample;var template=sample.Template;
                if(LocalSharedMaterialRules.TrySlot(template.TemplateId,out ushort sharedSlot))
                {
                    // Different creation policies cannot coexist in the one native shared slot.
                    if(!sharedSeen.Add(sharedSlot))throw CapacityError("Gift random shared material creation variants cannot share the fixed slot");
                    var current=remaining.SingleOrDefault(row=>row.Location==0 && row.Slot==sharedSlot);
                    if(current is not null && !LocalItemRules.CanReceiveStack(current,sample))
                        throw new InvalidDataException("Gift reward is incompatible with the existing shared material");
                    if(item.Count>template.StackLimit-(ulong)(current?.Count??0))
                        throw Reject(LocalGiftFailure.MaterialLimit,"Gift random shared material destination is full");
                    continue;
                }
                var range=Range(template);
                ulong needed=item.Count;
                if(template.Kind==LocalItemKind.Stackable)
                {
                    uint capacity=LocalItemRules.StackCapacity(template);
                    ulong available=0;
                    foreach(var row in remaining.Where(row=>row.Location==range.Location && row.Slot<=range.Last
                        && row.Count<capacity && LocalItemRules.CanReceiveStack(row,sample)))available=checked(available+capacity-row.Count);
                    needed=Ceiling(item.Count>available?item.Count-available:0,capacity);
                }
                distinctSlots[range]=checked(distinctSlots.GetValueOrDefault(range)+needed);
            }
            // A per-draw slot bound and an all-identities quantity bound are both safe.
            // Taking the smaller avoids reserving 100 slots for 100 draws of one stackable item.
            var occupiedSlots=remaining.Select(row=>(row.Location,Slot:(int)row.Slot)).ToHashSet();
            foreach(var pair in slotUpper.OrderBy(pair=>pair.Key.Last).ThenBy(pair=>pair.Key.First))
            {
                ulong needed=Math.Min(pair.Value,distinctSlots.GetValueOrDefault(pair.Key));
                if(pair.Key.First==65 && pair.Key.Last<=120)
                    for(int slot=3;slot<=8 && needed>0;slot++)
                        if(occupiedSlots.Add((0,slot)))needed--;
                for(int slot=pair.Key.First;slot<=pair.Key.Last && needed>0;slot++)
                    if(occupiedSlots.Add((pair.Key.Location,slot)))needed--;
                if(needed!=0)throw Reject(LocalGiftFailure.Inventory,"Gift random ordinary destination category is full");
            }
        }
        catch(OverflowException ex){throw new InvalidDataException("Gift random capacity bound exceeds the supported range",ex);}
    }
    private static ulong Ceiling(ulong count,uint limit)=>count/limit+(count%limit==0?0UL:1UL);
    private static InvalidDataException CapacityError(string message,LocalAssetLimitKind? kind=null)
    {
        var error=new InvalidDataException(message);if(kind is {} limit)error.Data[nameof(LocalAssetLimitKind)]=limit;return error;
    }
}
