namespace Serve100.Game;

public sealed record LocalWeiyangMovePlan(LocalAssetMove Request,LocalAssetsSnapshot Assets,LocalAssetMoveResult Result)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeiyangAssetScene? Scene {get;init;}
}
public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangSortAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,SessionCommand command,LocalChannelTownScene? scene,CancellationToken token)
        =>throw new NotSupportedException("Weiyang sorting requires its own permutation proof");
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangMoveAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalWeiyangMovePlan plan,CancellationToken token)
        =>throw new NotSupportedException("Weiyang channel moves require their frozen native scene proof");
}

public static class LocalWeiyangMoveRules
{
    // Re-run the bounded operation against the locked rows before allowing a list 47/48 mutation.
    public static void ValidateSort(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,
        SessionCommand command)
    {
        var expected=command switch
        {
            LocalClient110PermutationSortCommand {List:47} sort=>LocalInventorySortRules.PlanClient110Permutation(account,before,sort),
            LocalClient110BagSortLockCommand {List:47 or 48} pin=>LocalInventorySortRules.PlanClient110BagSortLock(before,pin),
            _=>throw new InvalidDataException("Unsupported Weiyang sort operation")
        };
        if(expected.Revision!=next.Revision||expected.LastMove!=next.LastMove||!LocalItemRules.SameAssets(expected,next))
            throw new InvalidDataException("Weiyang sort differs from the locked inventory");
    }

    public static bool Handles(LocalAssetMove request)=>request.SourceList is 47 or 48||request.DestinationList is 47 or 48;
    public static LocalWeiyangMovePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetMove request,
        LocalWeiyangAssetScene? scene=null)
    {
        LocalAssetsRules.Validate(before,account);
        scene?.Require(account);
        if(request.SourceList!=request.DestinationList||request.SourceList is not (47 or 48)
            ||request.SourceSlot==request.DestinationSlot||request.ActorIndex!=uint.MaxValue
            ||request.State0!=0||request.State1!=0||request.Count>1||request.DestinationStack is not (0 or 1))
            throw new InvalidDataException("Unsupported Weiyang whole-instance move");
        var rows=LocalItemRules.All(before).ToList();
        var source=rows.SingleOrDefault(r=>r.Location==request.SourceList&&r.Slot==request.SourceSlot);
        ushort destination=request.DestinationSlot;
        if(destination==ushort.MaxValue&&request.Client110WearMove&&source is not null
            &&LocalWeiyangAssetRules.Worn(source)&&request.DestinationTemplate==0&&request.DestinationStack==0)
        {
            // Auto-return chooses only a free slot of the same subtype. Keep the wire request for replay.
            for(ushort slot=source.Template.FirstBagSlot;slot<=source.Template.LastBagSlot;slot++)
                if(!rows.Any(r=>r.Location==source.Location&&r.Slot==slot)){destination=slot;break;}
            if(destination==ushort.MaxValue)throw new InvalidDataException("No free odd inventory slot");
        }
        var target=rows.SingleOrDefault(r=>r.Location==request.DestinationList&&r.Slot==destination);
        if((source?.Template.TemplateId??0)!=request.SourceTemplate||(target?.Template.TemplateId??0)!=request.DestinationTemplate
            ||source is null&&target is null||request.DestinationStack!=0&&target is null)
            throw new InvalidDataException("Weiyang move does not match the complete source and target");
        Move(source,destination);Move(target,request.SourceSlot);
        long revision=checked(before.Revision+1);
        var result=new LocalAssetMoveResult(request.SourceList,request.SourceSlot,request.Count,request.DestinationList,destination);
        var next=LocalItemRules.WithItems(before,rows) with {Revision=revision,LastMove=new(request,result,revision)};
        return new(request,next,result){Scene=scene};

        void Move(LocalItemAsset? row,ushort slot)
        {
            if(row is null)return;
            var moved=row with {Slot=slot};
            if(!LocalWeiyangAssetRules.Position(moved)||row.Attributes.Locked
                ||LocalWeiyangAssetRules.Worn(moved)&&!LocalWeiyangAssetRules.FitsWear(moved,slot))
                throw new InvalidDataException("Weiyang move violates the source lock binding capacity or worn color");
            // Explicit local first-wear policy: unseal in the same move
            // transaction, retaining the UID and every generated option.
            if(LocalWeiyangAssetRules.Worn(moved)&&moved.Attributes.Binding==1)
            {
                if(moved.Template.Weiyang?.AttachType!="[sealing]")throw new InvalidDataException("Odd cannot be unsealed by wearing");
                moved=moved with {Attributes=moved.Attributes with {Binding=0},Raw119=moved.Raw119.SetItem(13,0)};
            }
            LocalWeiyangAssetRules.ValidateState(moved);
            rows[rows.IndexOf(row)]=moved;
        }
    }
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangMovePlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Scene);
        if(expected.Result!=plan.Result||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||expected.Assets.LastMove!=plan.Assets.LastMove||expected.Assets.Revision!=plan.Assets.Revision)
            throw new InvalidDataException("Weiyang move differs from its frozen complete-instance plan");
    }
}
