using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    public LocalGameplayProfile MaterializePendingAssets(Func<Guid> allocate)
    {
        var next=CollectBox?.Beads.Any(b=>b.Item.InstanceId==Guid.Empty)==true
            ?MapCollectionItems(item=>item.InstanceId==Guid.Empty?item with {InstanceId=allocate()}:item):this;
        if(next.TitleBook?.Entries.Any(e=>e.Item.InstanceId==Guid.Empty)==true)
            next=next.MapTitleBookItems(item=>item.InstanceId==Guid.Empty?item with {InstanceId=allocate()}:item);
        MaterializeReservedAssets(allocate,ref next);
        if(!next.Auction.Listings.Any(l=>l.Status==LocalAuctionStatus.Active&&l.Item is {InstanceId:var id}&&id==Guid.Empty))
            return next;
        return next with {Auction=next.Auction with {Listings=next.Auction.Listings.Select(l=>l.Status==LocalAuctionStatus.Active&&l.Item is {InstanceId:var id}&&id==Guid.Empty?l with {Item=l.Item with {InstanceId=allocate()}}:l).ToImmutableArray()}};
    }
    public ImmutableArray<LocalItemAsset> ReservedAssets()
    {LocalAuctionRules.Validate(Auction);var rows=new List<LocalItemAsset>();AppendReservedAssets(rows);if(CollectBox is {} collection)rows.AddRange(collection.Beads.Select(b=>b.Item));if(TitleBook is {} titleBook&&!titleBook.Entries.IsDefault)rows.AddRange(titleBook.Entries.Select(e=>e.Item));rows.AddRange(Auction.Listings.Where(l=>l.Status==LocalAuctionStatus.Active&&l.Item is not null).Select(l=>l.Item!));return rows.ToImmutableArray();}
    public LocalGameplayProfile MapReservedAssets(Func<LocalItemAsset,LocalItemAsset> map)
    {var next=MapCollectionItems(map).MapTitleBookItems(map);MapReservedAssets(map,ref next);return next with {Auction=next.Auction with {Listings=next.Auction.Listings.Select(l=>l.Status==LocalAuctionStatus.Active&&l.Item is {} item?l with {Item=map(item)}:l).ToImmutableArray()}};}
    partial void MapReservedAssets(Func<LocalItemAsset,LocalItemAsset> map,ref LocalGameplayProfile next);
    partial void MaterializeReservedAssets(Func<Guid> allocate,ref LocalGameplayProfile next);
    partial void AppendReservedAssets(List<LocalItemAsset> assets);
}

public static partial class LocalAssetsRules
{
    internal const string MoveSnapshotMismatch="Move templates or destination count do not match the complete current snapshot";
    internal static bool IsLegacyMaterialToConsumableMigration(LocalItemTemplate before,LocalItemTemplate after)
        =>before.Kind==LocalItemKind.Stackable&&before.FirstBagSlot==121&&before.LastBagSlot==176
            &&!before.AccountCommonInventory&&!before.PetConsumable&&!before.FateCollection
            &&after==before with {FirstBagSlot=65,LastBagSlot=120};
    private static LocalItemAsset NormalizeLegacyConsumableForMove(LocalItemAsset row,byte destinationList,ushort destinationSlot,ILocalItemTemplates? templates)
    {
        if(row.Template.Kind!=LocalItemKind.Stackable||row.Template.FirstBagSlot!=121||row.Template.LastBagSlot!=176
            ||row.Template.AccountCommonInventory||row.Template.PetConsumable||row.Template.FateCollection
            ||LocalSharedMaterialRules.IsShared(row))
            return row;
        bool targetsConsumableBag=destinationList==0&&(destinationSlot is (>=65 and <=120) or ushort.MaxValue);
        bool targetsCargo=destinationList is 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation;
        if(!targetsConsumableBag&&!targetsCargo)return row;
        if(templates?.IsConsumableBagItem(row.Template)!=true)return row;
        return row with {Template=row.Template with {FirstBagSlot=65,LastBagSlot=120}};
    }
    // Only inventory-move writers may accept the native equip-time unseal
    // or the authoritative legacy [etc] (121..176 -> 65..120) bag-range migration.
    // General quantity conservation remains strict for every other asset path.
    public static bool ConservesMoveQuantities(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalItemTemplates? templates=null)
    {
        if(LocalItemRules.SameQuantities(before,next))return true;
        if(next.LastMove is not {} receipt)
        {
            // 110CN C705/C706 bag sort-lock toggles only Raw119[0x60] (0/1) on an existing item in place.
            var beforeAll=LocalItemRules.All(before);
            var nextAll=LocalItemRules.All(next);
            if(beforeAll.Length!=nextAll.Length)return false;
            var byId=new Dictionary<Guid,LocalItemAsset>(beforeAll.Length);
            foreach(var item in beforeAll)
                if(item.InstanceId==Guid.Empty||!byId.TryAdd(item.InstanceId,item))return false;
            int lockChanges=0;
            foreach(var row in nextAll)
            {
                if(!byId.Remove(row.InstanceId,out var old))return false;
                if(LocalItemRules.Same(old,row))continue;
                if(!LocalInventorySortRules.IsOnlyBagSortLockChange(old,row)&&!LocalItemLockRules.IsOnlyItemLockChange(old,row))return false;
                lockChanges++;
            }
            return lockChanges>0&&byId.Count==0;
        }
        var original=LocalItemRules.All(before);
        foreach(var row in LocalItemRules.All(next))
        {
            var old=original.SingleOrDefault(item=>item.InstanceId==row.InstanceId);
            if(old is null)continue;
            if(IsLegacyMaterialToConsumableMigration(old.Template,row.Template))
            {
                if(templates is not null&&!templates.IsConsumableBagItem(old.Template))return false;
                if(!LocalItemRules.Same(old with {Location=row.Location,Slot=row.Slot,Count=row.Count,Template=row.Template},row))return false;
                continue;
            }
            if(old.Attributes.Binding==row.Attributes.Binding)continue;
            if(old.Location==3||row.Location!=3||old.Attributes.Binding!=1||row.Attributes.Binding!=0
                ||old.Raw119.Length!=119||old.Raw119[13]!=1||row.Raw119.Length!=119||row.Count!=1
                ||!LocalItemRules.Same(old with {Location=row.Location,Slot=row.Slot,
                    Attributes=old.Attributes with {Binding=0},Raw119=old.Raw119.SetItem(13,0)},row))return false;
        }
        try{return LocalItemRules.SameAssets(PlanContainerMove(account,before,receipt.Request,templates:templates).Next,next);}
        catch(InvalidDataException){return false;}
    }
    public static LocalAccountSnapshot ProposedGameplayAccount(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next)
    {
        Validate(before,account);
        if(character.Id!=account.Selected!.Id || character.Revision!=before.Revision && character.Revision!=checked(before.Revision+1)
            || next.Owner!=before.Owner || next.Epoch!=before.Epoch || next.CharacterId!=before.CharacterId
            || next.Revision!=before.Revision && next.Revision!=checked(before.Revision+1))
            throw new InvalidDataException("Gameplay change does not retain the selected owner and revision");
        var selected=character with {Revision=checked(before.Revision+1),Weapon=next.Equipped,Worn=next.Worn};
        return account with {Adventure=LocalMidsummer2021Rules.ApplyStage2023(LocalStormWrathWeeklyRules.Apply(LocalAdventureEarnings.Apply(account,before,next),before,next),before,next),Selected=selected,Cera=next.Cera,Mileage=next.Mileage,Summer2021=next.Summer2021,Backgrounds=next.Backgrounds,AccountCargoGold=next.AccountCargoGold,Exchange=next.Exchange,Premium=next.Premium,
            AssetRevision=next.AccountRevision,Characters=account.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()};
    }
    public static LocalAssetsSnapshot PlanGrant(LocalAccountSnapshot account,LocalAssetsSnapshot before,params LocalAssetGrant[] grants)
        =>LocalAssetMutations.PlanGrant(account,before,grants);
    public static LocalAssetsSnapshot Consume(LocalAccountSnapshot account,LocalAssetsSnapshot before,params LocalAssetDebit[] debits)
        =>LocalAssetMutations.Consume(account,before,debits);
    public static LocalAssetsSnapshot PlanChange(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalAssetDebit> debits,ImmutableArray<LocalAssetGrant> grants,LocalWalletChange wallet,
        LocalRewardReceipt? receipt=null,LocalCharacter? nextCharacter=null,bool preferQuickSlots=true,DateTimeOffset? debitTime=null)
        =>LocalAssetMutations.PlanChange(account,before,debits,grants,wallet,receipt,nextCharacter,preferQuickSlots,debitTime);

    public static (LocalAssetsSnapshot Next,LocalAssetMoveResult Result) PlanContainerMove(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalAssetMove request,bool allowPremium=true,ILocalItemTemplates? templates=null)
    {
        if(LocalWeiyangMoveRules.Handles(request))
        {
            var plan=LocalWeiyangMoveRules.Plan(account,before,request);return(plan.Assets,plan.Result);
        }
        Validate(before,account);
        if(request.ActorIndex!=uint.MaxValue || request.State0!=0 || request.State1!=0
            || request.SourceList is not (0 or 2 or 3 or 7 or 12 or 38 or LocalItemRules.ExtendedPersonalCargoLocation)
            || request.DestinationList is not (0 or 2 or 3 or 7 or 12 or 38 or LocalItemRules.ExtendedPersonalCargoLocation)
            || request.SourceList==request.DestinationList && request.SourceSlot==request.DestinationSlot)
            throw new InvalidDataException("Unsupported inventory/container move fields");
        var rows=LocalItemRules.All(before).ToList();
        ushort sourceSlot=request.SourceSlot;
        var source=rows.SingleOrDefault(x=>x.Location==request.SourceList && x.Slot==sourceSlot);
        // 若源实例正处于背包材料栏 (>120) 且本次仅部分拆分，留在原槽的余量必须保留旧模板范围，
        // 仅在整组搬运或源实例位于仓库/金库 (Location != 0) 时同步归一化为权威消耗品栏 (65..120)。
        if(source is not null && (source.Location!=0 || request.Count==0 || request.Count>=source.Count))
        {
            var normalizedSource=NormalizeLegacyConsumableForMove(source,request.DestinationList,request.DestinationSlot,templates);
            if(!ReferenceEquals(normalizedSource,source))
            {
                rows[rows.IndexOf(source)]=normalizedSource;
                source=normalizedSource;
            }
        }
        if(source?.Template.RentalWeapon==true&&request.DestinationList is not (0 or 3)
            ||rows.Any(x=>x.Location==request.DestinationList&&x.Slot==request.DestinationSlot&&x.Template.RentalWeapon)
                &&request.SourceList is not (0 or 3))
            throw new InvalidDataException("租赁武器不能存入仓库或转移到其他容器");
        ushort destination=request.DestinationSlot;
        bool automatic=destination==ushort.MaxValue;
        if(destination==ushort.MaxValue)
        {
            if(source is null || request.DestinationList==3 || request.DestinationTemplate!=0)
                throw new InvalidDataException("Automatic container destination is invalid");
            int first=request.DestinationList is 0 or 7 or 38?LocalItemRules.BagFirstSlot(source.Template):0;
            int last=request.DestinationList is 0 or 7 or 38?LocalItemRules.BagLastSlot(source.Template,before):(request.DestinationList==2?before.PersonalCargoCapacity:request.DestinationList==LocalItemRules.ExtendedPersonalCargoLocation?before.ExtendedPersonalCargoCapacity:before.AccountCargoCapacity)-1;
            if(last<first)throw new InvalidDataException("Destination container has no capacity");
            var merge=request.Count>0?rows.Where(x=>x.Location==request.DestinationList
                && (x.Slot>=first && x.Slot<=last || request.SourceList is 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation && request.DestinationList==0
                    && CargoMergeSlot(source.Template,request.DestinationList,x.Slot,first,last))
                && x.InstanceId!=source.InstanceId && LocalItemRules.CanReceiveStack(x,source)
                && (request.SourceList!=request.DestinationList && request.SourceList is 0 or 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation
                    && request.DestinationList is 0 or 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation?x.Count<x.Template.StackLimit:request.Count<=x.Template.StackLimit-x.Count))
                .OrderBy(x=>x.Slot).FirstOrDefault():null;
            int free=merge?.Slot??Enumerable.Range(first,last-first+1).FirstOrDefault(n=>rows.All(x=>x.Location!=request.DestinationList||x.Slot!=n),-1);
            if(free<0)throw new InvalidDataException("Destination container is full");destination=checked((ushort)free);
        }
        var target=rows.SingleOrDefault(x=>x.Location==request.DestinationList&&x.Slot==destination);
        // 110CN client auto-unequip on town entry (DNF.exe 0x142ec4b80 / 0x1427bc860 -> 0x1446815f0)
        // scans local bag from slot 9 before N13 finishes and sends SourceList=0, SourceSlot=9,
        // SourceTemplate=0, Count=1 -> DestList=3, DestSlot=wornSlot, DestTemplate=wornTid.
        // If that bag slot is already occupied, deterministically relocate the unequipped worn item
        // to the first real empty ordinary bag slot without touching the existing occupant.
        if(source is not null && !automatic
            && request.SourceList==0 && request.SourceTemplate==0 && request.Count==1
            && request.DestinationList==3 && request.DestinationStack==0
            && target is not null && target.Template.TemplateId==request.DestinationTemplate
            && LocalItemRules.BagLocation(target.Template)==0 && LocalItemRules.WearSlot(target))
        {
            int first=LocalItemRules.BagFirstSlot(target.Template);
            int last=LocalItemRules.BagLastSlot(target.Template,before);
            int free=Enumerable.Range(first,last-first+1).FirstOrDefault(n=>rows.All(x=>x.Location!=0||x.Slot!=n),-1);
            if(free>=0)
            {
                sourceSlot=checked((ushort)free);
                source=null;
            }
        }
        // Native 03B2B900 writes destinationTemplate by looking up destinationSlot
        // in the SOURCE container (03B2C1DA..03B2C276), then always writes stack0.
        // Validate that hint against the same snapshot, but use the real target
        // for compatibility/capacity. It cannot authorize an unrelated swap.
        uint sourceSlotHint=request.SourceList==0 && destination is 1 or 2?destination:
            rows.SingleOrDefault(x=>x.Location==request.SourceList&&x.Slot==destination)?.Template.TemplateId??0;
        bool cargoHint=request.Count>0 && request.SourceList!=request.DestinationList
            && request.SourceList is 0 or 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation && request.DestinationList is 0 or 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation
            && request.DestinationStack==0 && source is not null
            && (request.DestinationTemplate==sourceSlotHint
                || request.DestinationTemplate==source.Template.TemplateId
                || request.DestinationTemplate==0);
        if((source?.Template.TemplateId??0)!=request.SourceTemplate
            || !automatic && !cargoHint && (target?.Template.TemplateId??0)!=request.DestinationTemplate
            || source is null && target is null || request.DestinationStack!=0 && request.DestinationStack!=target?.Count)
            throw new InvalidDataException(MoveSnapshotMismatch);
        if(cargoHint && target is not null
            && (!LocalItemRules.CanReceiveStack(target,source!) || target.Count>=target.Template.StackLimit))
        {
            // A full stack, even a locked one, is only an obstacle. Resolve the actual
            // receiving slot before checking whether the destination would change a lock.
            // The native count>0 cargo ACK can move into an empty slot or add
            // to a compatible stack; it cannot swap unrelated occupied rows.
            // Validate the sender's original hint above, then select the real
            // destination without modifying the item under the mouse.
            destination=SelectCargoDestination(rows,before,source!,request.DestinationList);
            target=rows.SingleOrDefault(x=>x.Location==request.DestinationList&&x.Slot==destination);
        }
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // Expiry forbids wearing an item, not removing it: expired worn gear must
        // still be swapable/unequippable. Owner-local 110 wear swaps retain the instance lock.
        bool LockBlocks(LocalItemAsset row) => row.Attributes.Locked && !(request.Client110WearMove
            && (request.SourceList, request.DestinationList) is (0,3) or (3,0)
            && row.Template.Kind is LocalItemKind.Equipment or LocalItemKind.Weapon && row.Count == 1);
        bool Expired(LocalItemAsset item)=>LocalFixedExpirationPolicy.IsExpired(item,now);
        bool stackingIntoLockedTarget=request.Count>0&&source is not null&&!source.Attributes.Locked&&target is not null
            &&LocalItemRules.CanReceiveStack(target,source)&&target.Count<target.Template.StackLimit;
        if(source is not null && (LockBlocks(source) || Expired(source) && request.DestinationList==3))
            throw new InvalidDataException("Move source is locked or expired");
        if(target is not null && (!stackingIntoLockedTarget && LockBlocks(target) || Expired(target) && request.SourceList==3))
            throw new InvalidDataException("Move source is locked or expired");
        void Position(LocalItemAsset row,byte list,ushort slot)
        {
            var moved=row with {Location=list,Slot=slot};
            if(!LocalItemRules.Position(moved,before) || list==0&&LocalMedalInventory.Owns(row.Template)
                || list==0 && !LocalSharedMaterialRules.IsShared(moved) && slot>LocalItemRules.BagLastSlot(moved,before)
                || list==3 && (row.Attributes.HasUnidentifiedAmplification
                || !LocalPremiumRules.AllowsLevel(account,row.Template.MinimumLevel,
                    LocalPremiumRules.Eligible(row.Template),DateTimeOffset.FromUnixTimeSeconds(now),allowPremium)
                || (account.Selected!.Job<=15?(row.Template.UsableJobs&(1<<account.Selected.Job))==0:row.Template.UsableJobs==0)
                || row.Template.Kind==LocalItemKind.Weapon && !row.Template.WeaponQualification.Allows(account.Selected.Job,account.Selected.Gameplay.Skills)
                || slot==LocalOffhandWeaponRules.Slot&&!LocalOffhandWeaponRules.Allows(account.Selected!,row.Template)
                || !LocalQuestRewardWeapons.CanEquip(row.Template.TemplateId,account.Selected)))throw new InvalidDataException("Asset does not fit destination category, capacity or wearer");
        }
        uint count=request.Count;
        uint acknowledgedCount=count;
        LocalItemAsset MoveWhole(LocalItemAsset row,byte destList,ushort slot)
        {
            var moved=destList==3 && row.Location!=3 && row.Attributes.Binding==1 && row.Raw119.Length==119 && row.Raw119[13]==1
                ?row with {Attributes=row.Attributes with {Binding=0},Raw119=row.Raw119.SetItem(13,0)}
                :LocalItemTradeRules.BindByWear(row,destList,templates);
            if(destList==12&&moved.Attributes.TradeState is {BoundByWear:true})
                throw new InvalidDataException("Wear-bound equipment cannot enter account cargo");
            return moved with {Location=destList,Slot=slot};
        }
        if(count==0)
        {
            if(source is not null)Position(source,request.DestinationList,destination);
            if(target is not null)Position(target,request.SourceList,request.SourceSlot);
            if(source is not null)rows[rows.IndexOf(source)]=MoveWhole(source,request.DestinationList,destination);
            if(target is not null)rows[rows.IndexOf(target)]=MoveWhole(target,request.SourceList,request.SourceSlot);
        }
        else if(source is null && target is not null && request.SourceList==LocalItemRules.BagLocation(target.Template) && request.DestinationList==3
            && count==1 && LocalItemRules.WearSlot(target))
        {
            // Native ordinary unequip puts the empty bag slot first and the worn
            // instance second, with count1. It is a whole-instance exchange,
            // not a request to debit a nonexistent source stack.
            Position(target,request.SourceList,sourceSlot);
            rows[rows.IndexOf(target)]=MoveWhole(target,request.SourceList,sourceSlot);
        }
        else
        {
            if(source is null || count>source.Count)throw new InvalidDataException("Move quantity exceeds its current source");
            Position(source,request.DestinationList,destination);
            if(source.Template.Kind==LocalItemKind.Stackable && request.SourceList!=request.DestinationList
                && request.SourceList is 0 or 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation
                && request.DestinationList is 0 or 2 or 12 or LocalItemRules.ExtendedPersonalCargoLocation
                && (target is null || LocalItemRules.CanReceiveStack(target,source)))
            {
                (destination,acknowledgedCount)=MergeCargoStacks(rows,before,source,target,request,destination,Position);
            }
            else if(source.Template.Kind==LocalItemKind.Stackable && (target is null || LocalItemRules.CanReceiveStack(target,source)))
            {
                uint total=checked((target?.Count??0)+count);if(total>source.Template.StackLimit)throw new InvalidDataException("Merged stack exceeds template capacity");
                rows.Remove(source);if(target is not null)rows.Remove(target);
                if(count<source.Count)rows.Add(source with {Count=source.Count-count});
                rows.Add((target??source) with {InstanceId=target?.InstanceId??(count==source.Count?source.InstanceId:Guid.Empty),
                    Location=request.DestinationList,Slot=destination,Count=total});
            }
            else
            {
                if(count!=source.Count)throw new InvalidDataException("Partial equipment or incompatible stack swap is unsupported");
                if(target is not null)Position(target,request.SourceList,request.SourceSlot);
                rows[rows.IndexOf(source)]=MoveWhole(source,request.DestinationList,destination);
                if(target is not null)rows[rows.IndexOf(target)]=MoveWhole(target,request.SourceList,request.SourceSlot);
            }
        }
        long revision=checked(before.Revision+1);var result=new LocalAssetMoveResult(request.SourceList,sourceSlot,acknowledgedCount,request.DestinationList,destination);
        var next=LocalItemRules.WithItems(before,rows) with {Revision=revision,LastMove=new(request,result,revision)};
        LocalMythologyRules.ValidateNewWear(before,next,templates);
        LocalAssetCarryingRules.ValidateTransition(account,before,next);
        return(next,result);
    }
}
