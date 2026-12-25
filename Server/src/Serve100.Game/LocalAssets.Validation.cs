using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalAssetsRules
{
    public static void ValidateGameplayPlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,
        ILocalCommerceCatalog? repairCatalog=null,ILocalEquipmentCraftCatalog? craftCatalog=null,ILocalItemTemplates? craftTemplates=null,
        LocalCashFreePurchaseProof? freePurchase=null,ILocalCommerceCatalog? freeCatalog=null,ILocalItemTemplates? freeTemplates=null,LocalSeriaExchangeProof? seriaPurchase=null,ILocalCommerceCatalog? seriaCatalog=null,LocalNpcTradeProof? npcPurchase=null,ILocalCommerceCatalog? npcCatalog=null,
        ImmutableHashSet<Guid>? socketedAvatars=null,ImmutableHashSet<Guid>? socketedItems=null,LocalContractGrantProof? contractGrant=null,bool rentalGrant=false,bool expertJobOperation=false,ImmutableHashSet<uint>? expertJobBeads=null,
        LocalChannelTownScene? townScene=null,bool allowSpecialRemoval=false,bool allowPetArtifactDisassembly=false,
        ILocalItemTemplates? moveTemplates=null)
    {
        if(expertJobBeads is not null&&!expertJobOperation)throw new InvalidDataException("Expert bead products require a dedicated operation proof");
        LocalExpertJobRules.ValidateTransition(account,before,character,next,expertJobOperation);
        LocalAuctionRules.RequireUnchanged(account.Selected!.Gameplay,character.Gameplay);
        LocalPlayerTradeRules.RequireReceiptsUnchanged(account.Selected!.Gameplay,character.Gameplay);
        LocalGuildRules.RequireUnchanged(account.Selected!.Gameplay,character.Gameplay);
        LocalNpcPurchaseRules.RequireUnchanged(account,before,character,next,npcPurchase,seriaPurchase);
        if(npcPurchase is not null)LocalNpcPurchaseRules.Validate(account,before,character,next,npcPurchase,
            npcCatalog??throw new InvalidDataException("NPC catalog is absent"));
        if(seriaPurchase is not null)LocalSeriaExchangeRules.Validate(account,before,character,next,seriaPurchase,
            seriaCatalog??throw new InvalidDataException("Seria catalog is absent"));
        if(before.CashPurchases.GetValueOrDefault(LocalSeriaExchangeRules.Counter)!=next.CashPurchases.GetValueOrDefault(LocalSeriaExchangeRules.Counter)&&seriaPurchase is null&&npcPurchase is null)
            throw new InvalidDataException("Seria quota changes require their exact purchase proof");
        if(freePurchase is not null)LocalCashFreePurchaseRules.Validate(account,before,character,next,freePurchase,
            freeCatalog??throw new InvalidDataException("Free checkout catalog is absent"),
            freeTemplates??throw new InvalidDataException("Free checkout templates are absent"));
        if(next.AccountCargoGold!=before.AccountCargoGold)throw new InvalidDataException("Account cargo gold requires its dedicated transfer proof");
        if(next.Mileage!=before.Mileage)throw new InvalidDataException("Mileage wallet changes require their dedicated item or checkout proof");
        if(next.Summer2021!=before.Summer2021)throw new InvalidDataException("Midsummer collection changes require their dedicated draw or claim proof");
        if(!LocalBackgroundRules.Same(next.Backgrounds,before.Backgrounds))throw new InvalidDataException("Background directory changes require their dedicated account proof");
        if(!LocalEpicBookRules.Same(next,before))throw new InvalidDataException("Epic book changes require their selected gift proof");
        if(next.UniqueAvatarGauge!=before.UniqueAvatarGauge)throw new InvalidDataException("Unique avatar gauge requires its dedicated proof");
        var previous=account.Selected!;
        LocalCargoTransportRules.RequireUsageUnchanged(previous.Gameplay,character.Gameplay);
        LocalCrystalContractRules.RequireUnchanged(previous.Gameplay,character.Gameplay);
        if(!ReferenceEquals(previous.Gameplay.CollectBox,character.Gameplay.CollectBox)
            &&!LocalCollectBoxRules.Same(previous.Gameplay.CollectBox,character.Gameplay.CollectBox)
            &&NewGmMaintenanceKind(before,next)!=LocalGmMaintenanceKind.FillCollectBox)
            throw new InvalidDataException("Collection changes require a dedicated transfer proof");
        LocalCharacterServiceRules.Validate(account.Premium.Services,character.Gameplay.CharacterServices);
        if(character.Gameplay.CharacterServices!=previous.Gameplay.CharacterServices)
            throw new InvalidDataException("Character service uses require their dedicated atomic proof");
        if(before.Premium!=next.Premium&&(contractGrant is null||next.Premium!=contractGrant.Premium)
            &&!LocalGmMaintenanceRules.IsExactOperatorContractGrant(account,before,next,character))
            throw new InvalidDataException("Account premium changes require their dedicated purchase proof");
        LocalCharacterRenameRules.RequireUnchanged(previous,character);
        if(previous.Gameplay.AuraSkinUnlocked!=character.Gameplay.AuraSkinUnlocked||previous.Gameplay.PetSkinUnlocked!=character.Gameplay.PetSkinUnlocked)
            throw new InvalidDataException("Aura skin unlock requires its dedicated ticket proof");
        if(!LocalDamageFontRules.Same(previous.Gameplay.DamageFonts,character.Gameplay.DamageFonts))
            throw new InvalidDataException("Damage-font ownership and selection require their dedicated character proof");
        if(before.TreasureGauge!=next.TreasureGauge)throw new InvalidDataException("Treasure gauge changes require their dedicated lucky-box proof");
        if(before.RentalPoints!=next.RentalPoints)throw new InvalidDataException("Rental points require their dedicated purchase proof");
        LocalPremiumRules.ValidateNewWear(account,before,character,next);
        LocalMythologyRules.ValidateNewWear(before,next);
        LocalSkillBuilds.Validate(character.Gameplay);
        LocalSkillStyles.ValidateTransition(previous.Gameplay,character.Gameplay,previous.Level!=character.Level);
        LocalGoldExpansionRules.ValidateTransition(account,before,character,next);
        Guid unsealed=LocalMagicSealRules.ValidateTransition(account,before,character,next);
        var repaired=LocalEquipmentRepairRules.ValidateTransition(account,before,character,next,repairCatalog);
        var crafted=LocalEquipmentCraftRules.ValidateTransition(account,before,character,next,craftCatalog,craftTemplates,townScene);
        LocalSharedMaterialRules.ValidateImports(previous,character,before,next);
        LocalFateExchangeRules.ValidateTransition(account,before,character,next);
        LocalFateRules.ValidateCollectionTransition(account,before,character,next);
        LocalSpecialAssetsRules.ValidateSpecialTransition(previous.Gameplay,character.Gameplay,socketedAvatars,allowRemoval:allowSpecialRemoval,allowPetArtifactDisassembly:allowPetArtifactDisassembly,
            allowPendingRuneEquip:NewGmMaintenanceKind(before,next)==LocalGmMaintenanceKind.FillTalismanRunes);
        LocalCashCargoRules.ValidateTransition(account,before,character,next);
        LocalCashAccountCargoRules.ValidateTransition(account,before,character,next);
        LocalCashAvatarCapacityRules.ValidateTransition(account,before,character,next);
        LocalCashNameTagRules.ValidateTransition(account,before,character,next);
        if((character with {Level=previous.Level,Stats=previous.Stats,Gameplay=previous.Gameplay,Revision=previous.Revision,Weapon=previous.Weapon,Worn=previous.Worn,State=previous.State})!=previous
            || character.State!=previous.State && character.State!=0
            || character.Level==0 || next.Revision!=before.Revision && next.Revision!=checked(before.Revision+1)
            || next.AccountRevision!=before.AccountRevision)
            throw new InvalidDataException("Gameplay mutation changes unrelated character facts or revision");
        if(next.BagExpansion!=before.BagExpansion
            && NewGmMaintenanceKind(before,next)!=LocalGmMaintenanceKind.FillStorageCapacity
            && (next.BagExpansion!=before.BagExpansion+8 || next.BagExpansion>24 || next.Cera>=before.Cera
                || !LocalItemRules.SameAssets(before,next with {Cera=before.Cera,BagExpansion=before.BagExpansion})
                || character.Level!=previous.Level || character.State!=previous.State
                || !character.Stats.Values.OrderBy(p=>p.Key).SequenceEqual(previous.Stats.Values.OrderBy(p=>p.Key))
                || !LocalItemRules.SameProfile(character.Gameplay,previous.Gameplay)))
            throw new InvalidDataException("Inventory expansion must buy one next stage without changing any other character or asset fact");
        var receiptAdditions=LocalReceiptChanges.NewReceipts(before,next);
        if(before.CashPurchases.Any(p=>!next.CashPurchases.TryGetValue(p.Key,out var current) || current.PeriodStart<p.Value.PeriodStart
                || current.PeriodStart==p.Value.PeriodStart && current.Count<p.Value.Count && !(npcPurchase is not null&&LocalNpcPurchaseRules.IsCounter(p.Key)))
            || next.CashPurchases.Any(p=>p.Key==0 || (LocalNpcPurchaseRules.IsCounter(p.Key)?p.Value.Count>int.MaxValue:p.Value.Count==0) || p.Value.PeriodStart<0)
            || !LocalItemRules.SameCashPurchases(before,next) && next.Cera>=before.Cera && freePurchase is null && seriaPurchase is null && npcPurchase is null)
            throw new InvalidDataException("Account cash purchase history must advance with the same committed payment");
        foreach(var receipt in receiptAdditions)
        {
            if(string.IsNullOrWhiteSpace(receipt.Key) || receipt.Key.Length>256 || !LocalRewardReceiptRules.BoundedInput(receipt.Key,receipt.Input)
                || receipt.Result.Length>65536 || receipt.Revision!=0 || !receipt.Grants.IsEmpty
                || !receipt.PlannedGrants.IsDefault&&!receipt.Key.StartsWith("dungeon-pickup:",StringComparison.Ordinal))
                throw new InvalidDataException("New receipt must contain a bounded frozen input/result and no uncommitted identities");
            LocalSpecialReceiptRules.ValidatePending(receipt.SpecialGrants);
        }
        var oldItems=LocalItemRules.All(before);var oldReserved=previous.Gameplay.ReservedAssets();
        ValidateMailHistory(previous.Gameplay.Mailbox,character.Gameplay.Mailbox);
        var transferred=ValidateMailTransfers(previous.Gameplay.Mailbox,character.Gameplay.Mailbox,before,next,contractGrant);
        bool sameInventoryCollections=before.Weapons==next.Weapons&&before.Items==next.Items;
        bool sameReservedCollections=ReferenceEquals(previous.Gameplay.Mailbox,character.Gameplay.Mailbox)
            &&ReferenceEquals(previous.Gameplay.Auction,character.Gameplay.Auction)
            &&ReferenceEquals(previous.Gameplay.TitleBook,character.Gameplay.TitleBook);
        // Only exact, newly claimed Weiyang (odd/compass) escrow identities may join inventory 47/48.
        // The existing complete transfer receipt proves their immutable payload and quantity.
        if(!sameInventoryCollections||transferred.Count>0)
            LocalWeiyangAssetRules.RequireUnchanged(before,LocalItemRules.WithItems(next,
                LocalItemRules.All(next).Where(row=>!LocalWeiyangAssetRules.IsWeiyang(row.Template)||!transferred.Contains(row.InstanceId))));
        var inventory=sameInventoryCollections?oldItems:LocalItemRules.All(next);
        var reserved=sameReservedCollections?oldReserved:character.Gameplay.ReservedAssets();
        var original=new Dictionary<Guid,LocalItemAsset>(oldItems.Length+oldReserved.Length);
        foreach(var x in oldItems)original.Add(x.InstanceId,x);
        foreach(var x in oldReserved)original.Add(x.InstanceId,x);
        if(!sameInventoryCollections)
        {
            if(!rentalGrant&&inventory.Any(row=>row.Template.RentalWeapon&&!original.ContainsKey(row.InstanceId)))
                throw new InvalidDataException("New rental weapons require their dedicated payment proof");
            foreach(var row in inventory.Where(row=>row.Location==0&&LocalMedalInventory.Owns(row.Template)))
                if(!oldItems.Any(old=>LocalItemRules.Same(old,row)))
                    throw new InvalidDataException("A medal grant or move must use its native inventory38");
            var previouslyWornWeapons=oldItems.Where(row=>row.Location==3&&row.Template.Kind==LocalItemKind.Weapon)
                .Select(row=>row.InstanceId).ToHashSet();
            foreach(var row in inventory.Where(row=>row.Location==3&&row.Template.Kind==LocalItemKind.Weapon
                &&!previouslyWornWeapons.Contains(row.InstanceId)))
                if(!row.Template.WeaponQualification.Allows(character.Job,character.Gameplay.Skills))
                    throw new InvalidDataException("A newly worn weapon requires its current positive job skill");
            foreach(var row in inventory.Where(a=>a.Location==0 && a.Slot>LocalItemRules.BagLastSlot(a,next)))
            {
                var old=oldItems.SingleOrDefault(a=>a.InstanceId==row.InstanceId && a.Location==0 && a.Slot==row.Slot);
                if(old is null || row.Count>old.Count)
                    throw new InvalidDataException("A new or increased bag destination must be within the character's opened capacity");
            }
        }
        var futureIds=new HashSet<Guid>(inventory.Length+reserved.Length);
        foreach(var x in inventory)
            if(x.InstanceId!=Guid.Empty&&!futureIds.Add(x.InstanceId))
                throw new InvalidDataException("Gameplay mutation duplicates a reserved or inventory identity");
        foreach(var x in reserved)
            if(x.InstanceId!=Guid.Empty&&!futureIds.Add(x.InstanceId))
                throw new InvalidDataException("Gameplay mutation duplicates a reserved or inventory identity");
        if(sameInventoryCollections&&sameReservedCollections)
        {
            foreach(var row in inventory)LocalItemRules.Validate(row,next,pending:true);
            foreach(var row in reserved)LocalItemRules.Validate(row,next,pending:true);
            return;
        }
        var oldReservedIds=oldReserved.Length==0?null:new HashSet<Guid>(oldReserved.Select(x=>x.InstanceId));
        var future=inventory.Concat(reserved).ToArray();
        foreach(var row in future)
        {
            LocalItemRules.Validate(row,next,pending:true);
            if(row.InstanceId==Guid.Empty)
            {
                bool split=oldItems.Any(old=>old.Template.Kind==LocalItemKind.Stackable
                    && (Frozen(old,row)||LocalAssetsRules.IsLegacyMaterialToConsumableMigration(old.Template,row.Template)&&Frozen(old with {Template=row.Template},row))
                    && row.Count<=old.Count);
                if(!LocalItemRules.SupportedNew(row)&&!split&&!LocalExpertJobProductRules.SupportedBead(row,expertJobBeads))throw new InvalidDataException("New asset has unsupported special attributes, opaque core or detail");
            }
            else if(!original.TryGetValue(row.InstanceId,out var old)
                || (!ReferenceEquals(old,row) && !Frozen(old,row)
                    && !(LocalAssetsRules.IsLegacyMaterialToConsumableMigration(old.Template,row.Template)
                        && Frozen(old with {Template=row.Template},row))
                    && !(row.Location==3 && old.Location!=3 && old.Attributes.Binding==1 && row.Attributes.Binding==0
                        && old.Raw119.Length==119 && row.Raw119.Length==119
                        && Frozen(old with {Attributes=old.Attributes with {Binding=0},Raw119=old.Raw119.SetItem(13,0)},row))
                    && !(moveTemplates is not null && next.LastMove is not null && row.Attributes.TradeState is {BoundByWear:true}
                        && Frozen(LocalItemTradeRules.BindByWear(old,row.Location,moveTemplates),row))
                    && !LocalInventorySortRules.IsOnlyBagSortLockChange(old,row)
                    && !LocalItemLockRules.IsOnlyItemLockChange(old,row)
                    && !(socketedItems is {} socketed && socketed.Contains(row.InstanceId)
                        && (LocalEmblemRules.SameExceptEquipmentSockets(old,row)||LocalMedalGemRules.SameExceptGuardianGems(old,row)))
                    && row.InstanceId!=unsealed && !repaired.Contains(row.InstanceId) && !crafted.Contains(row.InstanceId))
                || oldReservedIds is not null && oldReservedIds.Contains(row.InstanceId) && row.Count!=old.Count && !transferred.Contains(row.InstanceId))
                throw new InvalidDataException("Gameplay mutation forges an identity or changes a frozen asset");
        }
        if(oldReserved.Length>0)
        {
            var reservedById=new Dictionary<Guid,LocalItemAsset>(reserved.Length);
            foreach(var x in reserved)if(x.InstanceId!=Guid.Empty)reservedById[x.InstanceId]=x;
            var inventoryById=new Dictionary<Guid,LocalItemAsset>(inventory.Length);
            foreach(var x in inventory)if(x.InstanceId!=Guid.Empty)inventoryById[x.InstanceId]=x;
            foreach(var old in oldReserved)
                if(!(reservedById.TryGetValue(old.InstanceId,out var sameRes)&&(ReferenceEquals(old,sameRes)||LocalItemRules.Same(old,sameRes)))
                    && !(inventoryById.TryGetValue(old.InstanceId,out var sameInv)&&Frozen(old,sameInv)&&sameInv.Count==old.Count)
                    && !transferred.Contains(old.InstanceId))
                    throw new InvalidDataException("An unclaimed reserved asset must remain saved or transfer in full to inventory");
        }
        // Only items that are newly added, modified in frozen content, or increased in count
        // can cause any preserved special asset group to exceed its prior total quantity.
        var increased=new List<LocalItemAsset>();
        foreach(var row in future)
        {
            if(row.InstanceId==Guid.Empty
                ||!original.TryGetValue(row.InstanceId,out var prev)
                ||(!ReferenceEquals(prev,row)&&(!Frozen(prev,row)||row.Count>prev.Count)))
                increased.Add(row);
        }
        if(increased.Count>0)
        {
            foreach(var old in original.Values.Where(row=>!LocalItemRules.SupportedNew(LocalItemLockRules.WithoutItemLock(row))&&!LocalExpertJobProductRules.SupportedBead(row,expertJobBeads)))
                if(increased.Any(row=>QuantityCompatible(old,row))
                    &&future.Where(row=>QuantityCompatible(old,row)).Sum(row=>(long)row.Count)>original.Values.Where(row=>QuantityCompatible(old,row)).Sum(row=>(long)row.Count))
                    throw new InvalidDataException("A preserved special asset cannot be duplicated by a new grant or stack split");
        }
    }

    private static void ValidateMailHistory(LocalMailboxState previous,LocalMailboxState next)
    {
        LocalMailboxRules.Validate(previous);
        if(ReferenceEquals(previous,next))return;
        LocalMailboxRules.Validate(next);
        var byId=next.Mails.ToDictionary(mail=>mail.MailId);
        foreach(var pair in previous.DeliveryReceipts)
            if(!next.DeliveryReceipts.TryGetValue(pair.Key,out var retained) || retained!=pair.Value)
                throw new InvalidDataException("A committed mail delivery receipt cannot be removed or overwritten");
        foreach(var old in previous.Mails)
        {
            var current=byId.GetValueOrDefault(old.MailId);
            if(ReferenceEquals(old,current))continue;
            if(current is null || current.Attachments.Length!=old.Attachments.Length
                || (current with {Attachments=old.Attachments,Read=old.Read,Saved=old.Saved,Deleted=old.Deleted,GoldClaimed=old.GoldClaimed})!=old
                || old.Read && !current.Read || old.Deleted && !current.Deleted || old.GoldClaimed && !current.GoldClaimed)
                throw new InvalidDataException("A committed mail payload or terminal claim state cannot be removed, changed or reversed");
            for(int index=0;index<old.Attachments.Length;index++)
            {
                var source=old.Attachments[index];var retained=current.Attachments[index];
                if(source.ClaimId!=retained.ClaimId || !LocalItemRules.Same(source.Asset,retained.Asset) || source.Claimed && !retained.Claimed)
                    throw new InvalidDataException("A committed mail attachment core or claim state cannot be changed or reversed");
            }
        }
    }

    private static HashSet<Guid> ValidateMailTransfers(LocalMailboxState previous,LocalMailboxState next,
        LocalAssetsSnapshot before,LocalAssetsSnapshot after,LocalContractGrantProof? contractGrant=null)
    {
        if(ReferenceEquals(previous,next))return [];
        foreach(var pair in previous.ClaimTransfers)
            if(!next.ClaimTransfers.TryGetValue(pair.Key,out var retained) || !SameTransfer(pair.Value,retained))
                throw new InvalidDataException("A committed mail transfer receipt cannot be removed or overwritten");
        foreach(var pair in previous.ExpiredDiscards)
            if(!next.ExpiredDiscards.TryGetValue(pair.Key,out var retained) || retained.ClaimId!=pair.Value.ClaimId
                || retained.DiscardedAt!=pair.Value.DiscardedAt || !LocalItemRules.Same(retained.Source,pair.Value.Source))
                throw new InvalidDataException("A committed expired mail discard cannot be removed or overwritten");
        var sources=new HashSet<Guid>();var deltas=new Dictionary<Guid,long>();
        var inventory=LocalItemRules.All(after);var oldInventory=LocalItemRules.All(before);
        foreach(var pair in next.ExpiredDiscards.Where(p=>!previous.ExpiredDiscards.ContainsKey(p.Key)))
        {
            var receipt=pair.Value;
            var old=previous.Mails.SelectMany(m=>m.Attachments).SingleOrDefault(a=>a.ClaimId==pair.Key && !a.Claimed);
            var mail=next.Mails.SingleOrDefault(m=>m.Attachments.Any(a=>a.ClaimId==pair.Key));
            var current=mail?.Attachments.Single(a=>a.ClaimId==pair.Key);
            if(receipt.ClaimId!=pair.Key || old is null || current is not {Claimed:true} || mail is null || !mail.Deleted && !mail.Read
                || !LocalItemRules.Same(old.Asset,receipt.Source) || !LocalItemRules.Same(current.Asset,receipt.Source)
                // Only new discards must qualify under the active policy. Historical receipts remain immutable.
                || LocalFixedExpirationPolicy.EffectiveExpiry(receipt.Source) is not {} expiry || expiry>receipt.DiscardedAt
                || receipt.DiscardedAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds() || !sources.Add(receipt.Source.InstanceId)
                || oldInventory.Any(a=>a.InstanceId==receipt.Source.InstanceId) || inventory.Any(a=>a.InstanceId==receipt.Source.InstanceId))
                throw new InvalidDataException("Expired mail discard does not consume one exact expired escrow asset");
        }
        var newTransfers=next.ClaimTransfers.Where(p=>!previous.ClaimTransfers.ContainsKey(p.Key)).ToArray();
        var retainedSources=newTransfers.Select(p=>p.Value).Where(r=>!r.Targets.IsDefaultOrEmpty && r.Targets.Any(t=>t.InstanceId==r.Source.InstanceId))
            .GroupBy(r=>r.Source.InstanceId).ToDictionary(g=>g.Key,g=>g.ToArray());
        foreach(var pair in newTransfers)
        {
            var receipt=pair.Value;
            var candidates=previous.Mails.SelectMany(m=>m.Attachments).Where(a=>!a.Claimed && a.ClaimId==pair.Key).ToArray();
            var committed=next.Mails.SelectMany(m=>m.Attachments).SingleOrDefault(a=>a.ClaimId==pair.Key);
            if(receipt.ClaimId!=pair.Key || candidates.Length!=1 || committed is null || !committed.Claimed
                || !LocalItemRules.Same(candidates[0].Asset,receipt.Source) || !LocalItemRules.Same(committed.Asset,receipt.Source)
                || !sources.Add(receipt.Source.InstanceId) || receipt.Targets.IsDefaultOrEmpty
                || receipt.Targets.Select(t=>t.InstanceId).Distinct().Count()!=receipt.Targets.Length
                || receipt.Targets.Sum(t=>(long)t.Count)!=receipt.Source.Count)
                throw new InvalidDataException("Mail transfer receipt does not consume one exact committed claim");
            foreach(var target in receipt.Targets)
            {
                var row=inventory.SingleOrDefault(a=>a.InstanceId==target.InstanceId);
                var old=oldInventory.SingleOrDefault(a=>a.InstanceId==target.InstanceId);
                var retained=retainedSources.GetValueOrDefault(target.InstanceId);
                bool batchTarget=old is null && retained is {Length:1} && LocalItemRules.Stack(retained[0].Source,receipt.Source);
                bool activatedContract=row is null
                    && contractGrant is not null
                    && LocalContractRegistry.TryGet(receipt.Source.Template.TemplateId,out _)
                    && contractGrant.ConsumedItems.TryGetValue(target.InstanceId,out uint consumedCount)
                    && consumedCount>=target.Count;
                if(target.Count==0)
                    throw new InvalidDataException("Mail transfer target is not an exact existing stack or the retained source identity");
                if(!activatedContract)
                {
                    byte expectedLocation=receipt.Source.Template.AccountCommonInventory
                        ?LocalItemRules.CommonInventoryLocation
                        :LocalItemRules.BagLocation(receipt.Source.Template);
                    if(row is null || row.Location!=expectedLocation || row.Slot!=target.Slot
                        || LocalWeiyangAssetRules.IsWeiyang(receipt.Source.Template)
                            && (row.Slot<LocalWeiyangAssetRules.FirstBagSlot(receipt.Source.Template)||row.Slot>LocalWeiyangAssetRules.LastBagSlot(receipt.Source.Template))
                        ||!(target.InstanceId==receipt.Source.InstanceId?Frozen(receipt.Source,row):LocalItemRules.CanReceiveStack(row,receipt.Source))
                        || target.InstanceId!=receipt.Source.InstanceId && !(old is not null && LocalItemRules.CanReceiveStack(old,receipt.Source) || batchTarget)
                        || target.InstanceId==receipt.Source.InstanceId && old is not null)
                        throw new InvalidDataException("Mail transfer target is not an exact existing stack or the retained source identity");
                }
                deltas[target.InstanceId]=checked(deltas.GetValueOrDefault(target.InstanceId)+target.Count);
            }
        }
        foreach(var pair in deltas)
        {
            var row=inventory.SingleOrDefault(a=>a.InstanceId==pair.Key);
            var old=oldInventory.SingleOrDefault(a=>a.InstanceId==pair.Key);
            uint consumed=contractGrant is not null&&contractGrant.ConsumedItems.TryGetValue(pair.Key,out uint c)?c:0u;
            if((long)(row?.Count??0u)+consumed-(old?.Count??0)!=pair.Value)
                throw new InvalidDataException("Mail transfer target quantity differs from its complete receipt");
        }
        return sources;
        static bool SameTransfer(LocalMailTransferReceipt a,LocalMailTransferReceipt b)=>a.ClaimId==b.ClaimId
            && LocalItemRules.Same(a.Source,b.Source) && a.Targets.SequenceEqual(b.Targets);
    }

    // Plans keep pending identities internal; only a prepared transaction may materialize them.
    public static bool MatchesMaterialization(LocalAssetsSnapshot before,LocalAssetsSnapshot planned,LocalAssetsSnapshot actual)
    {
        var actualAll=LocalItemRules.All(actual);
        var plannedAll=LocalItemRules.All(planned);
        if(actualAll.Length!=plannedAll.Length)return false;
        var byId=new Dictionary<Guid,LocalItemAsset>(actualAll.Length);
        bool uniqueActual=true;
        foreach(var item in actualAll)
            if(item.InstanceId==Guid.Empty||!byId.TryAdd(item.InstanceId,item)){uniqueActual=false;break;}
        if(uniqueActual)
        {
            List<LocalItemAsset>? pending=null;
            foreach(var row in plannedAll)
            {
                if(row.InstanceId==Guid.Empty){(pending??=[]).Add(row);continue;}
                if(!byId.Remove(row.InstanceId,out var matched)||!LocalItemRules.Same(row,matched))return false;
            }
            if(pending is not null)
            {
                var remaining=byId.Values.ToList();
                foreach(var row in pending)
                {
                    int index=remaining.FindIndex(other=>LocalItemRules.Same(row with {InstanceId=other.InstanceId},other));
                    if(index<0)return false;remaining.RemoveAt(index);
                }
                if(remaining.Count!=0)return false;
            }
            else if(byId.Count!=0)return false;
        }
        else
        {
            var candidates=actualAll.ToList();
            foreach(var row in plannedAll)
            {
                int index=candidates.FindIndex(other=>LocalItemRules.Same(row.InstanceId==Guid.Empty?row with {InstanceId=other.InstanceId}:row,other));
                if(index<0)return false;candidates.RemoveAt(index);
            }
            if(candidates.Count!=0)return false;
        }
        if(actual.Revision!=checked(before.Revision+1) || actual.Owner!=planned.Owner || actual.Epoch!=planned.Epoch
            || actual.CharacterId!=planned.CharacterId || actual.Gold!=planned.Gold || actual.AccountCargoGold!=planned.AccountCargoGold || actual.Coin!=planned.Coin || actual.Cera!=planned.Cera || actual.Mileage!=planned.Mileage || actual.Summer2021!=planned.Summer2021 || !LocalBackgroundRules.Same(actual.Backgrounds,planned.Backgrounds)
            || actual.PersonalCargoCapacity!=planned.PersonalCargoCapacity || actual.ExtendedPersonalCargoCapacity!=planned.ExtendedPersonalCargoCapacity
            || actual.AccountCargoCapacity!=planned.AccountCargoCapacity
            || actual.UniqueAvatarGauge!=planned.UniqueAvatarGauge || actual.BagExpansion!=planned.BagExpansion || !LocalItemRules.SameCashPurchases(actual,planned)
            || !LocalOculusGuideBindingRules.Same(actual,planned) || !LocalEpicBookRules.Same(actual,planned)
            || actual.Receipts.Count!=planned.Receipts.Count || actual.LastMove!=planned.LastMove || actual.Premium!=planned.Premium || actual.TreasureGauge!=planned.TreasureGauge || actual.RentalPoints!=planned.RentalPoints)return false;
        bool shared=LocalMidsummer2021Rules.HasNewStage2023Receipt(before,planned)||before.RentalPoints!=planned.RentalPoints || before.AccountCargoGold!=planned.AccountCargoGold || before.UniqueAvatarGauge!=planned.UniqueAvatarGauge || before.Cera!=planned.Cera || before.Mileage!=planned.Mileage || before.Summer2021!=planned.Summer2021 || !LocalBackgroundRules.Same(before.Backgrounds,planned.Backgrounds) || before.Premium!=planned.Premium || before.TreasureGauge!=planned.TreasureGauge || before.AccountCargoCapacity!=planned.AccountCargoCapacity
            || !LocalItemRules.SameCashPurchases(before,planned) || !LocalOculusGuideBindingRules.Same(before,planned) || !LocalEpicBookRules.Same(before,planned)
            || !LocalItemRules.SameSharedAssets(before,planned);
        if(actual.AccountRevision!=before.AccountRevision+(shared?1:0))return false;
        var grants=LocalAssetMutations.Granted(before,actual);
        try
        {
            var additions=LocalReceiptChanges.NewReceipts(before,planned);
            var actualAdditions=LocalReceiptChanges.NewReceipts(before,actual);
            if(additions.Length!=actualAdditions.Length)return false;
            bool matches=additions.All(pending=>actual.Receipts.TryGetValue(pending.Key,out var receipt)
                && pending.Input==receipt.Input && pending.Result==receipt.Result && receipt.Revision==actual.Revision
                && receipt.Grants.SequenceEqual(LocalReceiptChanges.MaterializedGrants(pending,actual,grants))
                && LocalSpecialReceiptRules.Matches(pending.SpecialGrants,receipt.SpecialGrants));
            if(matches)LocalReceiptChanges.ValidatePickupGrantTotals(additions,actual,grants);
            return matches;
        }
        catch(InvalidDataException){return false;}
    }
    private static bool Frozen(LocalItemAsset a,LocalItemAsset b)=>a.Template==b.Template && a.Attributes==b.Attributes
        && LocalItemRules.Bytes(a.Raw119,b.Raw119) && LocalItemRules.Bytes(a.Detail,b.Detail);
    private static bool QuantityCompatible(LocalItemAsset a,LocalItemAsset b)
        =>a.Template.Kind==LocalItemKind.Stackable?LocalItemRules.Stack(a,b):Frozen(a,b);

    // 识别本次计划中新增的 GM 维护回执，用于放行一键满收集箱、一键满护石符文、一键满仓库等专用变更。
    internal static LocalGmMaintenanceKind? NewGmMaintenanceKind(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        foreach(var pair in next.Receipts)
        {
            if(before.Receipts.ContainsKey(pair.Key) || !pair.Key.StartsWith("gm-maint:",StringComparison.Ordinal))continue;
            try
            {
                var input=System.Text.Json.JsonSerializer.Deserialize<LocalGmMaintenanceAuditInput>(pair.Value.Input);
                if(input?.Intent is {} intent)return intent.Kind;
            }
            catch(System.Text.Json.JsonException){}
        }
        return null;
    }
}
