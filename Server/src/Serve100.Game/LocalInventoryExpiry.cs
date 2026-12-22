using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalInventoryExpiryCommand : SessionCommand
{
    public bool ValorTracesOnly { get; init; }
}

public static class LocalInventoryExpiryRules
{
    private static bool InScope(LocalItemAsset row,bool valorTracesOnly)
        => row.Location is 0 or 2 or 3 or 12
            ? !valorTracesOnly || LocalValorTraceTrade.IsWeeklyTrace(row.Template)
            : row.Location==LocalItemRules.ExtendedPersonalCargoLocation && LocalValorTraceTrade.IsWeeklyTrace(row.Template);

    public static bool HasRetirableExpired(LocalAssetsSnapshot before,DateTimeOffset now,bool valorTracesOnly=false)
    {
        long nowSeconds=now.ToUnixTimeSeconds();
        return LocalItemRules.All(before).Any(row=>InScope(row,valorTracesOnly)
            && LocalFixedExpirationPolicy.EffectiveExpiry(row) is {} end && end>0 && end<=nowSeconds
            && (row.Attributes.CompoundEmblemDeadline
                || row.Template.RentalWeapon
                || (row.Template.DailyDeletion || row.Template.WeeklyDeletionDay is not null)
                    && row.Template.Kind==LocalItemKind.Stackable
                    && LocalItemRules.OrdinaryNew(LocalInventorySortRules.WithoutBagSortLock(row))));
    }
    // Retirement uses the original instance deadline and a matching prepared resource.
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ILocalItemTemplates templates,DateTimeOffset now,ILocalWeaponRentalCatalog? rentals=null,bool valorTracesOnly=false)
    {
        LocalAssetsRules.Validate(before,account);
        HashSet<Guid>? received=null;
        bool Retire(LocalItemAsset row,long deadline)
        {
            if(row.Attributes.CompoundEmblemDeadline)return true;
            if(row.Template.RentalWeapon||(row.Template.DailyDeletion||row.Template.WeeklyDeletionDay is not null)
                &&row.Template.Kind==LocalItemKind.Stackable&&LocalItemRules.OrdinaryNew(LocalInventorySortRules.WithoutBagSortLock(row)))
                return true;
            if(!LocalItemTradeRules.SupportedDeadline(row,deadline-1))return false;
            received??=account.Characters.SelectMany(c=>c.Gameplay.PlayerTradeReceipts.Values)
                .SelectMany(r=>r.Destinations).Select(d=>d.InstanceId).ToHashSet();
            return received.Contains(row.InstanceId);
        }
        var expired=LocalItemRules.All(before).Where(row=>InScope(row,valorTracesOnly)
            && LocalFixedExpirationPolicy.EffectiveExpiry(row) is {} end && end>0 && end<=now.ToUnixTimeSeconds() && Retire(row,end)
            && ((row.Template.RentalWeapon?rentals?.Template(row.Template.TemplateId):null)??templates.Get(row.Template.TemplateId)) is {} prepared
            && LocalFatigueItemRules.SameSource(row.Template,row.Attributes.CompoundEmblemDeadline?prepared with {PvfGiftItem=row.Template.PvfGiftItem}:prepared,
                (templates as ILocalFatigueItemCatalog)?.GetFatigueItem(row.Template.TemplateId))).ToArray();
        if(expired.Length==0)return before;
        var ids=expired.Select(row=>row.InstanceId).ToHashSet();
        var receipts=before.Receipts;
        foreach(var row in expired)
        {
            string prefix=row.Attributes.CompoundEmblemDeadline?"inventory:emblem-compound-expiry:":row.Template.RentalWeapon?"inventory:rental-expiry:":row.Template.DailyDeletion?"inventory:daily-expiry:":
                row.Template.WeeklyDeletionDay is not null?"inventory:weekly-expiry:":"inventory:trade-expiry:";
            string key=prefix+row.InstanceId.ToString("N");
            if(receipts.ContainsKey(key))throw new InvalidDataException("Expired asset still exists after its retirement receipt");
            receipts=receipts.Add(key,new(key,JsonSerializer.Serialize(row),
                JsonSerializer.Serialize(new {Removed=row.Count,CheckedAt=now.ToUnixTimeSeconds()})));
        }
        return LocalItemRules.WithItems(before,LocalItemRules.All(before).Where(row=>!ids.Contains(row.InstanceId)))
            with {Receipts=receipts};
    }
}
