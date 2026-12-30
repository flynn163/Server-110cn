using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// The store owns this opaque, immutable evidence. Game never interprets database tokens.
public interface ILocalReceiptStoreSnapshot
{
    ImmutableDictionary<string,LocalRewardReceipt> Receipts {get;}
}

public sealed partial record LocalAssetsSnapshot
{
    [JsonIgnore]
    public ILocalReceiptStoreSnapshot? ReceiptStoreSnapshot {get;init;}
    [JsonIgnore]
    public LocalReceiptDelta? ReceiptDelta {get;internal init;}
}

// A proof of construction, not a caller-supplied list of alleged differences.
// It retains dictionary roots only, never previous snapshots or delta objects.
public sealed class LocalReceiptDelta
{
    internal LocalReceiptDelta(ImmutableDictionary<string,LocalRewardReceipt> original,
        ImmutableDictionary<string,LocalRewardReceipt> result,long revision,
        ImmutableArray<LocalRewardReceipt> additions,bool pending)
        =>(Base,Result,BaseRevision,Additions,Pending)=(original,result,revision,additions,pending);
    public ImmutableDictionary<string,LocalRewardReceipt> Base {get;}
    public ImmutableDictionary<string,LocalRewardReceipt> Result {get;}
    public long BaseRevision {get;}
    public ImmutableArray<LocalRewardReceipt> Additions {get;}
    internal bool Pending {get;}
}

public static class LocalReceiptChanges
{
    public static LocalAssetsSnapshot Add(LocalAssetsSnapshot assets,LocalRewardReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var result=assets.Receipts.Add(receipt.Key,receipt);
        // Re-adding an identical value is a no-op, including inside a larger batch.
        if(ReferenceEquals(result,assets.Receipts))return assets;
        var prior=assets.ReceiptDelta;
        bool extend=prior is {Pending:true}&&prior.BaseRevision==assets.Revision&&ReferenceEquals(prior.Result,assets.Receipts);
        var original=extend?prior!.Base:assets.Receipts;
        var additions=(extend?prior!.Additions:ImmutableArray<LocalRewardReceipt>.Empty).Add(receipt);
        LocalDungeonReceiptHistory.Advance(assets.Receipts,result,[receipt]);
        return assets with {Receipts=result,ReceiptDelta=new(original,result,assets.Revision,additions,true)};
    }

    public static bool TryGet(LocalAssetsSnapshot before,LocalAssetsSnapshot next,out ImmutableArray<LocalRewardReceipt> additions)
    {
        if(ReferenceEquals(before.Receipts,next.Receipts)){additions=[];return true;}
        if(next.ReceiptDelta is {} proof&&proof.BaseRevision==before.Revision
            &&ReferenceEquals(proof.Base,before.Receipts)&&ReferenceEquals(proof.Result,next.Receipts))
        {additions=proof.Additions;return true;}
        additions=default;return false;
    }

    // Old/general callers retain the complete immutability check. A dictionary
    // replaced through a record 'with' cannot reuse a proof for another root.
    public static ImmutableArray<LocalRewardReceipt> NewReceipts(LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        if(TryGet(before,next,out var additions))return additions;
        foreach(var pair in before.Receipts)
            if(!next.Receipts.TryGetValue(pair.Key,out var receipt)||!LocalItemRules.SameReceipt(pair.Value,receipt))
                throw new InvalidDataException("A permanent reward receipt cannot be removed or overwritten");
        return next.Receipts.Where(pair=>!before.Receipts.ContainsKey(pair.Key)).Select(pair=>
        {
            if(pair.Key!=pair.Value.Key)throw new InvalidDataException("Receipt key differs from its dictionary identity");
            return pair.Value;
        }).ToImmutableArray();
    }

    public static LocalAssetsSnapshot MapNewReceipts(LocalAssetsSnapshot before,LocalAssetsSnapshot planned,
        Func<LocalRewardReceipt,LocalRewardReceipt> map)
    {
        var additions=NewReceipts(before,planned);
        if(additions.IsEmpty)return planned;
        var changed=additions.Select(receipt=>
        {
            var next=map(receipt);
            if(next.Key!=receipt.Key||next.Input!=receipt.Input||next.Result!=receipt.Result)
                throw new InvalidDataException("Receipt materialization changes its frozen event");
            return next;
        }).ToImmutableArray();
        var result=before.Receipts.AddRange(changed.Select(receipt=>new KeyValuePair<string,LocalRewardReceipt>(receipt.Key,receipt)));
        LocalDungeonReceiptHistory.Advance(planned.Receipts,result,changed);
        return planned with {Receipts=result,ReceiptDelta=new(before.Receipts,result,before.Revision,changed,false)};
    }

    public static ImmutableArray<LocalAssetGrantResult> MaterializedGrants(LocalRewardReceipt planned,
        LocalAssetsSnapshot actual,ImmutableArray<LocalAssetGrantResult> completeGrants)
    {
        if(planned.MetadataOnly)return [];
        if(planned.PlannedGrants.IsDefault)return completeGrants;
        if(!planned.Key.StartsWith("dungeon-pickup:",StringComparison.Ordinal))
            throw new InvalidDataException("Per-object grants require a dungeon pickup receipt");
        var rows=LocalItemRules.All(actual);
        return planned.PlannedGrants.Select(grant=>
        {
            var row=rows.SingleOrDefault(row=>row.Template.TemplateId==grant.TemplateId&&row.Location==grant.Location&&row.Slot==grant.Slot);
            if(row is null||row.InstanceId==Guid.Empty||grant.Granted==0||grant.Granted>row.Count
                ||grant.InstanceId!=Guid.Empty&&grant.InstanceId!=row.InstanceId)
                throw new InvalidDataException("Pickup grant differs from its materialized inventory row");
            return grant with {InstanceId=row.InstanceId};
        }).ToImmutableArray();
    }

    public static void ValidatePickupGrantTotals(ImmutableArray<LocalRewardReceipt> receipts,
        LocalAssetsSnapshot materialized,ImmutableArray<LocalAssetGrantResult> completeGrants)
    {
        var pickups=receipts.Where(receipt=>!receipt.PlannedGrants.IsDefault).ToArray();
        if(pickups.Length==0)return;
        if(receipts.Any(receipt=>receipt.PlannedGrants.IsDefault&&!receipt.MetadataOnly))
            throw new InvalidDataException("A pickup batch cannot mix whole-operation and per-object grants");
        static Dictionary<(Guid,uint,byte,ushort),ulong> Totals(IEnumerable<LocalAssetGrantResult> grants)
            =>grants.GroupBy(grant=>(grant.InstanceId,grant.TemplateId,grant.Location,grant.Slot))
                .ToDictionary(group=>group.Key,group=>group.Aggregate(0UL,(sum,grant)=>checked(sum+grant.Granted)));
        var expected=Totals(completeGrants);var actual=Totals(pickups.SelectMany(receipt=>materialized.Receipts[receipt.Key].Grants));
        if(expected.Count!=actual.Count||expected.Any(pair=>actual.GetValueOrDefault(pair.Key)!=pair.Value))
            throw new InvalidDataException("Pickup receipts do not partition the actual committed grants");
    }
}
