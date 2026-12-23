using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Declared variant IDs in EQU option order, not inferred range indices.
/// Matched inventory119 stores these five bytes at offsets114..118.</summary>
public sealed record LocalMythologyState(string SourceHash,byte Count,byte First,byte Second,byte Third,byte Fourth=0,byte Fifth=0)
{
    public byte[] Bytes()=>[First,Second,Third,Fourth,Fifth];
    public bool Valid=>SourceHash is {Length:64}&&SourceHash.All(Uri.IsHexDigit)&&Count is 3 or 4
        &&Fifth==0&&(Count==4||Fourth==0);
}
public static class LocalMythologyRules
{
    public static bool Valid(LocalItemTemplate template,LocalMythologyState? state)=>template.MythologyHash is null
        ?state is null&&template.MythologyOptions==0
        // 110CN 的神话装备也有 105 级版本，沿用 LocalItemRules.ValidTemplate 的等级范围。
        :template.Kind==LocalItemKind.Equipment&&template.MinimumLevel is >=100 and <=110&&state is {Valid:true}
            &&state.SourceHash==template.MythologyHash&&state.Count==template.MythologyOptions;
    public static ImmutableArray<byte> Raw(LocalMythologyState? state)
    {
        if(state is null)return default;
        if(!state.Valid)throw new InvalidDataException("Mythology variants lack their complete five-byte state");
        var raw=new byte[119];state.Bytes().CopyTo(raw,114);return raw.ToImmutableArray();
    }
    public static void Validate(LocalItemAsset row)
    {
        if(!Valid(row.Template,row.Attributes.Mythology))throw new InvalidDataException("Mythology instance differs from its frozen EQU profile");
        if(row.Attributes.Mythology is {} state&&(row.Raw119.Length!=119||!row.Raw119.AsSpan(114,5).SequenceEqual(state.Bytes())))
            throw new InvalidDataException("Mythology typed variants differ from the inventory119 tail");
    }
    public static bool SupportedNew(LocalItemAsset row)
    {
        if(row.Attributes.Mythology is not {} state||!Valid(row.Template,state)||row.Raw119.Length!=119
            ||!row.Raw119.AsSpan(114,5).SequenceEqual(state.Bytes()))return false;
        var raw=row.Raw119.ToArray();Array.Clear(raw,114,5);
        return LocalItemRules.OrdinaryNew(row with {Template=row.Template with {MythologyHash=null,MythologyOptions=0},
            Attributes=row.Attributes with {Mythology=null},Raw119=raw.ToImmutableArray()});
    }
    public static void ValidateNewWear(LocalAssetsSnapshot before,LocalAssetsSnapshot next,ILocalItemTemplates? templates=null)
    {
        var worn=next.Worn.Where(row=>row.Template.MythologyHash is not null||row.Attributes.Mythology is not null
            ||templates?.IsMythology(row.Template)==true).ToArray();
        if(worn.Length<=1)return;
        // Preserve old saves for reading and removing excess gear; every new wear must leave
        // at most one mythic, including both sides of a whole-instance exchange.
        var previous=before.Worn;
        if(worn.Any(row=>!previous.Any(old=>old.InstanceId==row.InstanceId&&old.Slot==row.Slot)))
            throw new InvalidDataException("A character can wear only one mythology equipment item");
    }
}
