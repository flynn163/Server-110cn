using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public interface ILocalMagicSealCatalog { LocalMagicSealDefinition? GetMagicSeal(uint template); }
public sealed record LocalMagicSealDefinition(uint TemplateId,string ResourceHash,uint GoldCost,
    ImmutableArray<LocalMagicSealTier> Tiers,ImmutableArray<LocalMagicSealWeight> Counts,ImmutableArray<LocalMagicSealQualityBand> QualityBands,
    uint ModificationGoldCost=0);
public sealed record LocalMagicSealWeight(int Value,int Weight);
public sealed record LocalMagicSealTier(int Type,int Weight,int MinimumCount,int MaximumCount,int MinimumQuality,int MaximumQuality,
    ImmutableArray<LocalMagicSealGroup> Groups);
public sealed record LocalMagicSealGroup(int Weight,ImmutableArray<LocalMagicSealWeight> Options);
public sealed record LocalMagicSealQualityBand(double Minimum,double Maximum,int Weight);
public sealed record LocalMagicSealOption(byte Id,byte FirstRatio,byte SecondRatio);
public sealed record LocalMagicSealState(LocalMagicSealOption First,LocalMagicSealOption? Second,LocalMagicSealOption? Third,
    byte Seed,uint GoldCost,string ResourceHash,int PolicyVersion=1)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<LocalMagicSealOption> Options=>new[]{First,Second,Third}.OfType<LocalMagicSealOption>();
    public uint LastChangeCost { get; init; }
}
public sealed record LocalMagicSealCommand(ushort Seq,ushort Slot,ushort ScrollSlot) : LocalCommerceCommand(Seq);
public sealed record LocalMagicSealChangeCommand(ushort Seq,ushort Slot,byte OptionIndex) : LocalCommerceCommand(Seq);

/// <summary>PVF inputs with an explicitly provisional server sampling policy (version 1).</summary>
public static class LocalMagicSealRules
{
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalMagicSealCommand request,
        ILocalMagicSealCatalog catalog,Func<int,int>? random=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        if(request.ScrollSlot!=ushort.MaxValue)throw new InvalidDataException("Magic-seal scroll mode is not supported");
        var row=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0 && x.Slot==request.Slot)
            ??throw new InvalidDataException("Magic-seal equipment slot is empty");
        RequireSource(row);
        if(row.Slot>LocalItemRules.BagLastSlot(row,before))throw new InvalidDataException("Magic-seal source is outside opened bag capacity");
        var definition=catalog.GetMagicSeal(row.Template.TemplateId)??throw new InvalidDataException("Magic-seal PVF definition is unavailable");
        if(definition.TemplateId!=row.Template.TemplateId || definition.ResourceHash!=row.Template.ResourceHash || definition.GoldCost==0)
            throw new InvalidDataException("Magic-seal resource identity or price is invalid");
        if(before.Gold<definition.GoldCost)throw new InvalidDataException("Insufficient gold for magic-seal removal");
        var state=Roll(definition,random??RandomNumberGenerator.GetInt32);
        var next=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==row.InstanceId
            ?x with {Attributes=x.Attributes with {MagicSeal=state}}:x)) with {Gold=before.Gold-definition.GoldCost};
        ValidateTransition(account,before,account.Selected!,next);
        return next;
    }

    public static LocalAssetsSnapshot PlanChange(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalMagicSealChangeCommand request,
        ILocalMagicSealCatalog catalog,Func<int,int>? random=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var row=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0 && x.Slot==request.Slot)
            ??throw new InvalidDataException("Magic-seal equipment slot is empty");
        if(row.Attributes.MagicSeal is not {} state)throw new InvalidDataException("Magic-seal change requires an unsealed item");
        var options=state.Options.ToArray();
        if(request.OptionIndex>=options.Length)throw new InvalidDataException("Magic-seal option index is outside the item");
        if(row.Slot>LocalItemRules.BagLastSlot(row,before))throw new InvalidDataException("Magic-seal source is outside opened bag capacity");
        var definition=catalog.GetMagicSeal(row.Template.TemplateId)??throw new InvalidDataException("Magic-seal PVF definition is unavailable");
        if(definition.TemplateId!=row.Template.TemplateId || definition.ResourceHash!=row.Template.ResourceHash
            || definition.ModificationGoldCost==0 || state.ResourceHash!=definition.ResourceHash)
            throw new InvalidDataException("Magic-seal resource identity or change price is invalid");
        if(before.Gold<definition.ModificationGoldCost)throw new InvalidDataException("Insufficient gold for magic-seal change");
        var draw=random??RandomNumberGenerator.GetInt32;
        var replacement=RollReplacement(definition,options,request.OptionIndex,draw);
        if(replacement==options[request.OptionIndex])
            replacement=replacement with {FirstRatio=(byte)(replacement.FirstRatio==100?99:replacement.FirstRatio+1)};
        var updated=options.ToArray();updated[request.OptionIndex]=replacement;
        var nextState=state with
        {
            First=updated[0],Second=updated.Length>1?updated[1]:null,Third=updated.Length>2?updated[2]:null,
            LastChangeCost=definition.ModificationGoldCost
        };
        var next=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==row.InstanceId
            ?x with {Attributes=x.Attributes with {MagicSeal=nextState}}:x)) with {Gold=before.Gold-definition.ModificationGoldCost};
        ValidateState(LocalItemRules.All(next).Single(x=>x.InstanceId==row.InstanceId));
        ValidateTransition(account,before,account.Selected!,next);
        return next;
    }

    // This combination of PVF tables is a user-authorized local policy, not a recovered original server algorithm.
    public static LocalMagicSealState Roll(LocalMagicSealDefinition definition,Func<int,int> random)
    {
        var tier=Pick(definition.Tiers,x=>x.Weight,random);
        if(tier.MinimumCount<1 || tier.MaximumCount>3 || tier.MinimumCount>tier.MaximumCount
            || tier.MinimumQuality<0 || tier.MaximumQuality>100 || tier.MinimumQuality>tier.MaximumQuality)
            throw new InvalidDataException("Magic-seal tier bounds are invalid");
        int count=Pick(definition.Counts.Where(x=>x.Value>=tier.MinimumCount && x.Value<=tier.MaximumCount),x=>x.Weight,random).Value;
        var selected=new List<LocalMagicSealOption>();
        for(int index=0;index<count;index++)
        {
            var groups=tier.Groups.Select(g=>g with {Options=g.Options.Where(o=>selected.All(s=>s.Id!=o.Value)).ToImmutableArray()})
                .Where(g=>g.Options.Any(o=>o.Weight>0));
            var group=Pick(groups,g=>g.Weight,random);
            int id=Pick(group.Options,o=>o.Weight,random).Value;
            if(id is <1 or >255)throw new InvalidDataException("Magic-seal option does not fit the native field");
            byte quality=Quality(definition,tier,random);selected.Add(new((byte)id,quality,quality));
        }
        return new(selected[0],count>1?selected[1]:null,count>2?selected[2]:null,checked((byte)Draw(256,random)),
            definition.GoldCost,definition.ResourceHash);
    }
    private static LocalMagicSealOption RollReplacement(LocalMagicSealDefinition definition,LocalMagicSealOption[] options,int index,Func<int,int> random)
    {
        var used=options.Where((_,i)=>i!=index).Select(o=>(int)o.Id).ToHashSet();
        var pool=definition.Tiers.SelectMany(t=>t.Groups).SelectMany(g=>g.Options)
            .Where(o=>o.Weight>0 && o.Value is >=1 and <=255 && !used.Contains(o.Value))
            .GroupBy(o=>o.Value).Select(g=>g.MaxBy(o=>o.Weight)!).ToArray();
        var preferred=pool.Where(o=>o.Value!=options[index].Id).ToArray();
        var source=preferred.Length>0?preferred:pool;
        if(source.Length==0)throw new InvalidDataException("Magic-seal change has no replacement option");
        int id=Pick(source,o=>o.Weight,random).Value;
        var tier=definition.Tiers.First(t=>t.Groups.Any(g=>g.Options.Any(o=>o.Value==id && o.Weight>0)));
        byte quality=Quality(definition,tier,random);
        return new((byte)id,quality,quality);
    }
    private static byte Quality(LocalMagicSealDefinition definition,LocalMagicSealTier tier,Func<int,int> random)
    {
        var band=Pick(definition.QualityBands,b=>b.Weight,random);
        if(!double.IsFinite(band.Minimum) || !double.IsFinite(band.Maximum) || band.Minimum<0 || band.Maximum>1 || band.Minimum>band.Maximum)
            throw new InvalidDataException("Magic-seal quality band is invalid");
        double ratio=band.Minimum+(band.Maximum-band.Minimum)*Draw(10001,random)/10000.0;
        return checked((byte)Math.Clamp((int)Math.Round(tier.MinimumQuality+(tier.MaximumQuality-tier.MinimumQuality)*ratio,
            MidpointRounding.AwayFromZero),tier.MinimumQuality,tier.MaximumQuality));
    }
    private static T Pick<T>(IEnumerable<T> source,Func<T,int> weight,Func<int,int> random)
    {
        var rows=source.ToArray();if(rows.Any(r=>weight(r)<0))throw new InvalidDataException("Negative magic-seal weight");
        int total=checked(rows.Sum(weight));if(total<=0)throw new InvalidDataException("Magic-seal weighted pool is empty");
        int choice=Draw(total,random);
        foreach(var row in rows){choice-=weight(row);if(choice<0)return row;}
        throw new InvalidDataException("Magic-seal draw is outside its pool");
    }
    private static int Draw(int maximum,Func<int,int> random)
    {int value=random(maximum);return value>=0 && value<maximum?value:throw new InvalidDataException("Magic-seal random source is outside bounds");}
    private static void RequireSource(LocalItemAsset row)
    {
        if(row.Location!=0 || row.Template.Kind==LocalItemKind.Stackable || row.Count!=1 || row.InstanceId==Guid.Empty
            || row.Attributes.MagicSeal is not null || !LocalItemRules.MagicSealSource(row))
            throw new InvalidDataException("Magic-seal removal requires an unmodified unlocked sealed equipment instance");
    }
    public static void ValidateState(LocalItemAsset row)
    {
        if(row.Attributes.MagicSeal is not {} state)return;
        var options=state.Options.ToArray();
        if(state.First is null || state.Third is not null && state.Second is null || state.PolicyVersion!=1 || state.GoldCost==0
            || state.ResourceHash!=row.Template.ResourceHash || options.Any(o=>o.Id==0 || o.FirstRatio>100 || o.SecondRatio>100)
            || options.Select(o=>o.Id).Distinct().Count()!=options.Length || row.Template.Kind==LocalItemKind.Stackable
            || !LocalItemRules.MagicSealSource(row with {Attributes=row.Attributes with {MagicSeal=null}}))
            throw new InvalidDataException("Saved magic-seal state is invalid or conflicts with opaque equipment fields");
    }
    // The sole frozen-asset exception: one original bag UID, one typed first unseal, exact debit, no other mutation.
    public static Guid ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
    {
        var oldRows=LocalItemRules.All(before);var rows=LocalItemRules.All(next);
        if(oldRows.All(r=>r.Attributes.MagicSeal is null) && rows.All(r=>r.Attributes.MagicSeal is null))return Guid.Empty;
        var original=oldRows.ToDictionary(r=>r.InstanceId);
        var changed=rows.Where(r=>original.TryGetValue(r.InstanceId,out var old) && old.Attributes.MagicSeal!=r.Attributes.MagicSeal).ToArray();
        if(changed.Length==0)return Guid.Empty;
        if(changed.Length!=1)throw new InvalidDataException("Magic-seal mutation must target one instance");
        var row=changed[0];var old=oldRows.Single(o=>o.InstanceId==row.InstanceId);
        if(old.Attributes.MagicSeal is not null)return ValidateChange(account,before,character,next,old,row);
        RequireSource(old);ValidateState(row);
        var state=row.Attributes.MagicSeal??throw new InvalidDataException("Magic-seal state cannot be removed");
        var restored=LocalItemRules.WithItems(next,rows.Select(r=>r.InstanceId==old.InstanceId?r with {Attributes=old.Attributes}:r)) with {Gold=before.Gold};
        if((row.Attributes with {MagicSeal=null})!=old.Attributes || !LocalItemRules.Same(old,row with {Attributes=old.Attributes})
            || before.Gold<state.GoldCost || next.Gold!=before.Gold-state.GoldCost
            || !LocalItemRules.SameAssets(before,restored) || character!=account.Selected)
            throw new InvalidDataException("Magic-seal mutation changed unrelated assets, character facts or payment");
        return old.InstanceId;
    }
    private static Guid ValidateChange(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,
        LocalItemAsset old,LocalItemAsset row)
    {
        ValidateState(row);
        var previous=old.Attributes.MagicSeal??throw new InvalidDataException("Magic-seal change requires an unsealed item");
        var state=row.Attributes.MagicSeal??throw new InvalidDataException("Magic-seal state cannot be removed");
        var beforeOptions=previous.Options.ToArray();var afterOptions=state.Options.ToArray();
        int differences=beforeOptions.Length==afterOptions.Length?beforeOptions.Zip(afterOptions).Count(pair=>pair.First!=pair.Second):-1;
        var restored=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(r=>r.InstanceId==old.InstanceId?r with {Attributes=old.Attributes}:r)) with {Gold=before.Gold};
        if(differences!=1 || state.Seed!=previous.Seed || state.ResourceHash!=previous.ResourceHash || state.PolicyVersion!=previous.PolicyVersion
            || state.GoldCost!=previous.GoldCost || state.LastChangeCost==0 || before.Gold<state.LastChangeCost || next.Gold!=before.Gold-state.LastChangeCost
            || (row.Attributes with {MagicSeal=null})!=(old.Attributes with {MagicSeal=null}) || !LocalItemRules.Same(old,row with {Attributes=old.Attributes})
            || !LocalItemRules.SameAssets(before,restored) || character!=account.Selected)
            throw new InvalidDataException("Magic-seal change altered another option, asset or payment");
        return old.InstanceId;
    }
}
