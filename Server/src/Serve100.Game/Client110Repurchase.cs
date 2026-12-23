using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record Client110RepurchaseCommand(ushort Seq,byte Index,uint Npc,long? Position) : LocalCommerceCommand(Seq)
{
    [JsonIgnore] public bool? IsNew {get;init;}
}

public sealed record Client110RepurchaseEntry(uint Npc,uint Shop,uint Price,LocalItemAsset Sold);

// Entries are published with the committed inventory, never reconstructed from an N292 row.
public sealed class Client110RepurchaseLedger : IModuleState
{
    private readonly Guid _owner;
    private readonly string _account;
    private readonly long _epoch,_selection;
    private readonly ushort _character;
    public ImmutableArray<Client110RepurchaseEntry> Entries {get;}

    private Client110RepurchaseLedger(LocalAccountSnapshot account,long selection,ImmutableArray<Client110RepurchaseEntry> entries)
    {
        _account=account.Account;_owner=account.OwnerGuid;_epoch=account.Epoch;_character=account.Selected!.Id;_selection=selection;Entries=entries;
    }
    public static Client110RepurchaseLedger Current(SessionSnapshot snapshot,LocalAccountSnapshot account)
    {
        var selection=snapshot.Get<LocalChannelState>()?.SelectionGeneration??0;
        return snapshot.Get<Client110RepurchaseLedger>() is {} ledger&&ledger._account==account.Account&&ledger._owner==account.OwnerGuid
            &&ledger._epoch==account.Epoch&&ledger._character==account.Selected!.Id&&ledger._selection==selection
            ?ledger:new(account,selection,[]);
    }
    internal Client110RepurchaseLedger Add(LocalAccountSnapshot account,LocalSellCommand sale,LocalItemAsset source,uint count,long price)
    {
        // 整理锁只固定原背包中的物品。部分出售时保留原堆的锁，新实例不继承。
        source=LocalInventorySortRules.WithoutBagSortLock(source);
        if(source.InstanceId==Guid.Empty||source.Location!=0||price is <0 or >int.MaxValue
            ||source.Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.Equipment or LocalItemKind.Weapon)
            ||source.Template.RentalWeapon||LocalItemRules.GrantLocation(source.Template)!=0
            ||LocalSharedMaterialRules.TrySlot(source.Template.TemplateId,out _)
            ||!LocalItemRules.SupportedNew(source with {InstanceId=Guid.Empty}))return this;
        var rows=Entries.Length==12?Entries.RemoveAt(0):Entries;
        return new(account,_selection,rows.Add(new(sale.Npc,sale.Shop,(uint)price,source with {Count=count})));
    }
    internal Client110RepurchaseLedger Remove(LocalAccountSnapshot account,byte index)
        =>new(account,_selection,Entries.RemoveAt(index));

    internal static LocalAssetsSnapshot PlanReturn(LocalAccountSnapshot account,LocalAssetsSnapshot before,Client110RepurchaseEntry entry)
    {
        var sold=entry.Sold;
        var wallet=new LocalWalletChange(Gold:-(long)entry.Price);
        // Prefer one existing destination, especially the same partial stack, even if an
        // earlier compatible stack would have accepted a fraction of the returned count.
        if(sold.Template.Kind==LocalItemKind.Stackable)
        {
            var rows=LocalItemRules.All(before);
            uint capacity=LocalItemRules.StackCapacity(sold.Template);
            var target=rows.Where(r=>LocalItemQuickSlots.OpenInventory(r,before)&&r.Count<=capacity-sold.Count&&LocalItemRules.CanReceiveStack(r,sold))
                .OrderByDescending(r=>r.InstanceId==sold.InstanceId).ThenBy(r=>r.Slot).FirstOrDefault();
            if(target is not null)
            {
                var paid=LocalAssetMutations.PlanPurchase(account,before,[],[],wallet,account.Selected);
                var result=LocalItemRules.WithItems(paid,rows.Select(r=>r.InstanceId==target.InstanceId
                    ?r with {Count=checked(r.Count+sold.Count)}:r));
                LocalAssetCarryingRules.ValidateTransition(account,before,result,account.Selected);
                return result;
            }
        }
        // A sold UID is never assigned to a new row. The store owns new identities.
        return LocalAssetMutations.PlanPurchase(account,before,[],
            [new(sold.Template,sold.Count,sold.Attributes,sold.Raw119,sold.Detail)],wallet,account.Selected);
    }

    internal static void ValidateReturn(LocalAssetsSnapshot before,LocalAssetsSnapshot restored,
        ImmutableArray<LocalAssetGrantResult> grants,Client110RepurchaseEntry entry)
    {
        // ACK310 identifies the first destination. N13 synchronizes all split stacks.
        var sold=entry.Sold;
        if(grants.IsDefaultOrEmpty||grants.Any(g=>g.Location!=0||g.TemplateId!=sold.Template.TemplateId)
            ||grants.Sum(g=>(long)g.Granted)!=sold.Count||restored.Gold!=before.Gold-entry.Price)
            throw new InvalidDataException("Repurchase changed the original price, product or quantity");
        var prior=LocalItemRules.All(before).ToDictionary(r=>r.InstanceId);
        var current=LocalItemRules.All(restored).ToDictionary(r=>r.InstanceId);
        foreach(var grant in grants)
        {
            var row=current[grant.InstanceId];
            if(grant.Slot!=row.Slot||!LocalItemQuickSlots.OpenInventory(row,before))
                throw new InvalidDataException("Repurchase destination is not an open inventory slot");
            if(prior.TryGetValue(grant.InstanceId,out var original)
                ?!LocalItemRules.CanReceiveStack(original,sold)||!LocalItemRules.Same(original with {Count=checked(original.Count+grant.Granted)},row)
                :row.InstanceId==sold.InstanceId||!LocalItemRules.Same(sold with {InstanceId=row.InstanceId,Slot=row.Slot,Count=grant.Granted},row))
                throw new InvalidDataException("Repurchase changed the sold item or merged into an incompatible stack");
        }
    }
}
