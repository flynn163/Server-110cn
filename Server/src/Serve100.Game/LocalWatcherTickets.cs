using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalWatcherPass(uint Item,string ResourceHash,bool Reusable);
public sealed record LocalWatcherTickets(uint Count,LocalWatcherPass Stone,ImmutableArray<LocalWatcherPass> Passes,string Hash)
{
    /// <summary>110CN 扩展的活动/期限时间引导石集合，优先于永久时间引导石（10312874）消耗并可混用补齐 27 个。</summary>
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<LocalWatcherPass> ExtraStones { get; init; } = default;
}
public sealed record LocalWatcherTicketSelection(ImmutableArray<LocalAssetDebit> Debits,LocalItemAsset? ReusablePass);
public static class LocalWatcherTicketRules
{
    public static bool TrySelect(LocalAssetsSnapshot assets,LocalWatcherTickets tickets,DateTimeOffset when,out LocalWatcherTicketSelection selection)
    {
        if(tickets is null||tickets.Count!=27||!Hash(tickets.Hash)||tickets.Stone is null
            ||tickets.Stone.Item!=10312874||tickets.Stone.Reusable||!Hash(tickets.Stone.ResourceHash)
            ||tickets.Passes.IsDefault||tickets.Passes.Length>128
            ||tickets.Passes.Any(pass=>pass is null||pass.Item is 0 or uint.MaxValue||pass.Item==tickets.Stone.Item||!Hash(pass.ResourceHash))
            ||tickets.Passes.Select(pass=>pass.Item).Distinct().Count()!=tickets.Passes.Length
            ||(!tickets.ExtraStones.IsDefaultOrEmpty
                && tickets.ExtraStones.Any(stone=>stone is null||stone.Reusable||stone.Item is 0 or uint.MaxValue||stone.Item==tickets.Stone.Item||!Hash(stone.ResourceHash))))
            throw new InvalidDataException("Watcher tickets lack their complete prepared source policy");
        selection=new([],null);long now=when.ToUnixTimeSeconds();var rows=LocalItemRules.All(assets);

        // 1. 无限制通行证优先（限时优先 -> 配置顺序 -> 栏位序）
        if(PickBestPass(reusable:true) is {} reusableHit)
        {selection=new([],reusableHit);return true;}

        // 2. 消耗型通行证次之（限时优先 -> 配置顺序 -> 栏位序）
        if(PickBestPass(reusable:false) is {} passHit)
        {selection=new([new(passHit.InstanceId,1,passHit)],null);return true;}

        // 3. 时间引导石：活动/期限引导石优先于永久引导石，且临近过期优先
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();uint remaining=tickets.Count;
        foreach(var source in rows.Where(row=>UsableStone(row))
            .OrderBy(row=>LocalFixedExpirationPolicy.EffectiveDeadline(row)??long.MaxValue)
            .ThenBy(row=>row.Template.TemplateId==tickets.Stone.Item?1:0)
            .ThenBy(row=>row.Slot).ThenBy(row=>row.InstanceId))
        {
            uint count=Math.Min(remaining,source.Count);debits.Add(new(source.InstanceId,count,source));remaining-=count;
            if(remaining==0){selection=new(debits.ToImmutable(),null);return true;}
        }
        return false;

        LocalItemAsset? PickBestPass(bool reusable)
        {
            LocalItemAsset? best=null;
            (int HasExp,long ExpAt,int PassIdx,ushort Slot,Guid Id) bestKey=default;
            for(int idx=0;idx<tickets.Passes.Length;idx++)
            {
                var pass=tickets.Passes[idx];
                if(pass.Reusable!=reusable)continue;
                foreach(var row in rows)
                {
                    if(!Usable(row,pass))continue;
                    var deadline=LocalFixedExpirationPolicy.EffectiveDeadline(row);
                    var key=(deadline.HasValue?0:1,deadline??long.MaxValue,idx,row.Slot,row.InstanceId);
                    if(best is null||key.CompareTo(bestKey)<0){best=row;bestKey=key;}
                }
            }
            return best;
        }
        bool UsableStone(LocalItemAsset row)
            =>Usable(row,tickets.Stone)
                ||(!tickets.ExtraStones.IsDefaultOrEmpty&&tickets.ExtraStones.Any(stone=>Usable(row,stone)));
        bool Usable(LocalItemAsset row,LocalWatcherPass source)=>row.InstanceId!=Guid.Empty&&row.Template.Kind==LocalItemKind.Stackable
            &&row.Template.TemplateId==source.Item&&row.Template.ResourceHash==source.ResourceHash
            &&row.Count>0&&row.Count<=LocalItemRules.StackCapacity(row.Template)&&LocalItemRules.ValidTemplate(row.Template)
            &&!row.Template.FateCollection&&!row.Template.AccountCommonInventory&&!row.Template.PetConsumable
            &&LocalItemQuickSlots.OpenInventory(row,assets)&&!row.Attributes.Locked&&LocalItemRules.OrdinaryUsable(row)
            &&!LocalFixedExpirationPolicy.IsExpired(row,now);
    }
    private static bool Hash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}
