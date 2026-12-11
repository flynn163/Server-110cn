namespace Serve100.Game;

public static partial class LocalAssetsRules
{
    private static bool CargoMergeSlot(LocalItemTemplate template,byte list,ushort slot,int first,int last)
        =>slot>=first&&slot<=last || list==0&&LocalItemQuickSlots.Slot(slot)&&LocalItemQuickSlots.Eligible(template);

    private static ushort SelectCargoDestination(List<LocalItemAsset> rows,LocalAssetsSnapshot before,
        LocalItemAsset source,byte destinationList)
    {
        int first=destinationList==0?source.Template.FirstBagSlot:0;
        int last=destinationList==0?LocalItemRules.BagLastSlot(source.Template,before)
            :(destinationList==2?before.PersonalCargoCapacity:destinationList==LocalItemRules.ExtendedPersonalCargoLocation?before.ExtendedPersonalCargoCapacity:before.AccountCargoCapacity)-1;
        if(last<first)throw new InvalidDataException("Destination container has no capacity");
        var merge=source.Template.Kind==LocalItemKind.Stackable?rows.Where(row=>row.Location==destinationList
            && CargoMergeSlot(source.Template,destinationList,row.Slot,first,last) && LocalItemRules.CanReceiveStack(row,source) && row.Count<row.Template.StackLimit)
            .OrderBy(row=>row.Slot).FirstOrDefault():null;
        int slot=merge?.Slot??Enumerable.Range(first,last-first+1)
            .FirstOrDefault(n=>rows.All(row=>row.Location!=destinationList||row.Slot!=n),-1);
        if(slot<0)throw new InvalidDataException("Destination container is full");
        return checked((ushort)slot);
    }

    // Cross-container transfers fill compatible destination stacks even when
    // the drag names an empty slot. Same-container sorting/splitting stays local.
    private static (ushort Destination,uint Count) MergeCargoStacks(List<LocalItemAsset> rows,
        LocalAssetsSnapshot before,LocalItemAsset source,LocalItemAsset? target,LocalAssetMove request,
        ushort requestedSlot,Action<LocalItemAsset,byte,ushort> position)
    {
        uint remaining=request.Count,firstCount=0;ushort firstSlot=0;
        int first=request.DestinationList==0?source.Template.FirstBagSlot:0;
        int last=request.DestinationList==0?LocalItemRules.BagLastSlot(source.Template,before)
            :(request.DestinationList==2?before.PersonalCargoCapacity:request.DestinationList==LocalItemRules.ExtendedPersonalCargoLocation?before.ExtendedPersonalCargoCapacity:before.AccountCargoCapacity)-1;
        foreach(var row in rows.Where(row=>row.Location==request.DestinationList && CargoMergeSlot(source.Template,request.DestinationList,row.Slot,first,last)
            && LocalItemRules.CanReceiveStack(row,source) && row.Count<row.Template.StackLimit)
            .OrderBy(row=>row.InstanceId==target?.InstanceId?0:1).ThenBy(row=>row.Slot).ToArray())
        {
            position(row,request.DestinationList,row.Slot);
            uint added=Math.Min(remaining,row.Template.StackLimit-row.Count);
            rows[rows.IndexOf(row)]=row with {Count=checked(row.Count+added)};
            if(firstCount==0){firstSlot=row.Slot;firstCount=added;}
            remaining-=added;if(remaining==0)break;
        }
        if(remaining>0)
        {
            // Only an explicitly selected empty quick slot may receive a new
            // stack. Automatic fallback still allocates ordinary bag slots.
            int slot=CargoMergeSlot(source.Template,request.DestinationList,requestedSlot,first,last)
                && rows.All(row=>row.Location!=request.DestinationList||row.Slot!=requestedSlot)?requestedSlot:
                Enumerable.Range(first,last-first+1).FirstOrDefault(n=>rows.All(row=>row.Location!=request.DestinationList||row.Slot!=n),-1);
            if(slot<0)throw new InvalidDataException("Destination container is full");
            position(source,request.DestinationList,checked((ushort)slot));
            rows.Add(source with {InstanceId=request.Count==source.Count?source.InstanceId:Guid.Empty,
                Location=request.DestinationList,Slot=checked((ushort)slot),Count=remaining});
            if(firstCount==0){firstSlot=checked((ushort)slot);firstCount=remaining;}
        }
        rows.Remove(source);
        if(request.Count<source.Count)rows.Add(source with {Count=source.Count-request.Count});
        // ACK19 describes one changed destination. Absolute N13 snapshots then
        // publish all spill rows and the final source count in the same response.
        return(firstSlot,firstCount);
    }
}
