using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Bounded, read-only projection of PVF drop resources that do not share the
/// ordinary monster-death grammar.  The service freezes the native rows and
/// hashes here; the matching server owners decide when each channel is rolled.
/// </summary>
public sealed class LocalDungeonSecondaryDropSource
{
    public enum SourceKind { MonsterExtra, MonsterHell, Object, TowerClearReward, Control }
    public static readonly ImmutableArray<string> Paths =
    [
        "etc/itemdropinfo_monseter_extra.etc",
        "etc/itemdropinfo_monster_hell.etc",
        "etc/itemdropinfo_object.etc",
        "etc/itemdropinfo_togclearreward.etc",
        "etc/itemdropinfo_control.etc"
    ];
    private const int Budget=1024*1024;

    public sealed record Profile(string Name,ImmutableArray<decimal> Values);
    public sealed record ProbabilityRow(byte MinimumLevel,byte MaximumLevel,ImmutableArray<uint> Values);
    public sealed record ItemDropWindow(byte Level,int Down,byte Up);
    // [control of equipment drop prob per level range] stores two unsigned
    // bounds followed by one native rate for each of the five difficulty
    // columns. Keep the bounds wider than a byte: the 100 PVF uses 0..1000
    // as its open-ended level window.
    public sealed record EquipmentLevelControl(uint MinimumLevel,uint MaximumLevel,ImmutableArray<uint> Rates);
    public sealed record MarketProfile(ImmutableArray<double> Thresholds,ImmutableArray<double> Rates);
    public sealed record GoldLevelCoefficient(byte Level,int Coefficient);
    // The Party-named integer views predate the native market consumer audit.
    // Preserve them for source compatibility only when conversion is lossless.
    // The floating profiles below are authoritative and never mean party size.
    public sealed record ControlSnapshot(ImmutableArray<uint> GoldPartyKeys,ImmutableArray<decimal> GoldPartyRates,
        ImmutableArray<uint> GoldLevelRates,ImmutableArray<uint> EquipmentPartyKeys,ImmutableArray<decimal> EquipmentPartyRates,
        ImmutableArray<uint> EquipmentLevelRates,ImmutableArray<EquipmentLevelControl> EquipmentLevelControls,
        ImmutableArray<uint> DurabilityKeys,ImmutableArray<decimal> DurabilityRates)
    {
        public MarketProfile GoldMarket {get;init;}=new([],[]);
        public MarketProfile EquipmentMarket {get;init;}=new([],[]);
        public MarketProfile DurabilityMarket {get;init;}=new([],[]);
        public ImmutableArray<GoldLevelCoefficient> NativeGoldLevels {get;init;}=[];
    }
    public sealed record Snapshot(string Path,string Hash,SourceKind Kind,string ProbabilityTag,int DeclaredCount,
        ImmutableArray<Profile> Profiles,ImmutableHashSet<string> Sections)
    {
        // These are the native numeric rows consumed by the service-side
        // secondary channels.  The original text remains the source of truth;
        // this projection only freezes bounded PVF values and never invents a
        // denominator or an item identity.
        public ImmutableArray<ProbabilityRow> ProbabilityRows {get;init;}=[];
        public ImmutableArray<uint> RarityThresholds {get;init;}=[];
        public ImmutableArray<decimal> DifficultyBonus {get;init;}=[];
        public ImmutableArray<decimal> PartyBonus {get;init;}=[];
        public ImmutableArray<decimal> MonsterBonus {get;init;}=[];
        public ImmutableArray<int> ItemDropRefTable {get;init;}=[];
        // Freeze this native adjustment row into the rule identity. Its
        // internal shift semantics are not proven by an original server trace,
        // so no guessed rarity adjustment is applied at runtime.
        public ImmutableArray<int> RarityControl {get;init;}=[];
        public ImmutableArray<ItemDropWindow> ItemDropWindows {get;init;}=[];
        public ControlSnapshot? Control {get;init;}
        public LocalDungeonClearRewardSource? TowerClearReward {get;init;}
    }

    private readonly ImmutableArray<Snapshot> _sources;
    private LocalDungeonSecondaryDropSource(ImmutableArray<Snapshot> sources)=>_sources=sources;
    public ImmutableArray<Snapshot> Sources=>_sources;

    public static LocalDungeonSecondaryDropSource Prepare(PvfResourceProvider resources)
    {
        bool isClient110=resources.BudgetPolicy.IsClient110;
        int budget=isClient110?resources.BudgetPolicy.MaxScriptBytes:Budget;
        return Parse(Paths.Select(path=>(path,resources.ReadText(path,budget),resources.Probe(path).Sha256)),isClient110);
    }

    public static LocalDungeonSecondaryDropSource Parse(IEnumerable<(string Path,string Text,string SourceHash)> sources)
        =>Parse(sources,isClient110:false);

    internal static LocalDungeonSecondaryDropSource Parse(IEnumerable<(string Path,string Text,string SourceHash)> sources,bool isClient110)
    {
        var result=sources.Take(Paths.Length+1).Select(source=>Parse(source.Path,source.Text,source.SourceHash,isClient110)).ToImmutableArray();
        if(result.IsEmpty||result.Length>Paths.Length||result.Select(source=>source.Kind).Distinct().Count()!=result.Length)
            throw new InvalidDataException("PVF secondary source kinds are empty, repeated or exceed the registered set");
        return new(result.OrderBy(source=>source.Kind).ToImmutableArray());
    }

    public static Snapshot Parse(string path,string text,string sourceHash)
        =>Parse(path,text,sourceHash,isClient110:false);

    internal static Snapshot Parse(string path,string text,string sourceHash,bool isClient110)
    {
        int maxLen=isClient110?ResourceBudgetPolicy.Client110MaxScriptBytes:Budget;
        if(string.IsNullOrWhiteSpace(path)||text.Length>maxLen||!ValidHash(sourceHash))
            throw new InvalidDataException("PVF secondary drop source lacks a bounded text or byte hash");
        var sections=SectionNames(text);
        SourceKind kind=path.EndsWith("itemdropinfo_monseter_extra.etc",StringComparison.OrdinalIgnoreCase)?SourceKind.MonsterExtra:
            path.EndsWith("itemdropinfo_monster_hell.etc",StringComparison.OrdinalIgnoreCase)?SourceKind.MonsterHell:
            path.EndsWith("itemdropinfo_object.etc",StringComparison.OrdinalIgnoreCase)?SourceKind.Object:
            path.EndsWith("itemdropinfo_togclearreward.etc",StringComparison.OrdinalIgnoreCase)?SourceKind.TowerClearReward:
            path.EndsWith("itemdropinfo_control.etc",StringComparison.OrdinalIgnoreCase)?SourceKind.Control:
            throw new InvalidDataException("PVF secondary drop source is not registered");
        if(path.EndsWith("itemdropinfo_control.etc",StringComparison.OrdinalIgnoreCase))
        {
            string controlHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path+"|"+sourceHash.ToUpperInvariant()+"\n"+text)));
            return new Snapshot(path,controlHash,kind,"control",0,[],sections){Control=ParseControl(text)};
        }
        string probabilityTag=sections.Contains("drop prob")?"drop prob":
            sections.Contains("dungeon difficulty drop prob")?"dungeon difficulty drop prob":
            throw new InvalidDataException("PVF secondary drop source has no probability section");
        string[] countTokens=Body(text,"drop prob count").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(countTokens.Length!=1||!int.TryParse(countTokens[0],NumberStyles.None,CultureInfo.InvariantCulture,out int count)||count<=0||count>64)
            throw new InvalidDataException("PVF secondary drop probability count is invalid");
        var profiles=ParseProfiles(Body(text,probabilityTag));
        if(profiles.IsDefaultOrEmpty||profiles.Any(profile=>profile.Values.IsDefaultOrEmpty))
            throw new InvalidDataException("PVF secondary drop probability rows are empty");
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path+"|"+sourceHash.ToUpperInvariant()+"\n"+text)));
        Snapshot snapshot;
        try
        {
            snapshot=new Snapshot(path,hash,kind,probabilityTag,count,profiles,sections)
            {
                ProbabilityRows=ProbabilityRows(probabilityTag,profiles,count),
                RarityThresholds=RarityValues(text,probabilityTag,count),
                DifficultyBonus=OptionalDecimals(text,"dungeon difficulty drop bonusrate",25),
                PartyBonus=path.EndsWith("itemdropinfo_togclearreward.etc",StringComparison.OrdinalIgnoreCase)
                    ?[]:OptionalDecimals(text,"party member drop bonusrate",20),
                MonsterBonus=OptionalDecimals(text,"monster type drop bonusrate",20),
                ItemDropRefTable=ItemDropRefValues(text,kind==SourceKind.MonsterHell),
                RarityControl=OptionalSigned(text,"item drop rarity control")
            };
            snapshot=snapshot with {ItemDropWindows=ParseItemDropWindows(snapshot.ItemDropRefTable,kind==SourceKind.MonsterHell)};
        }
        catch(InvalidDataException error){throw new InvalidDataException(path+": "+error.Message,error);}
        if(path.EndsWith("itemdropinfo_togclearreward.etc",StringComparison.OrdinalIgnoreCase))
        {
            // The ToG table is a clear-reward grammar, not a monster death
            // table.  Parse it with the same bounded clear-reward reader so its
            // profile, party, difficulty and map-count rows are available to
            // settlement without treating them as ordinary ground drops.
            snapshot=snapshot with {TowerClearReward=LocalDungeonClearRewardSource.Parse(text,sourceHash,allowZeroTail:true,isClient110:isClient110)};
        }
        return snapshot;
    }

    private static ImmutableArray<Profile> ParseProfiles(string body)
    {
        var result=ImmutableArray.CreateBuilder<Profile>();
        var matches=Regex.Matches(body,"`(?<name>[^`]*)`(?<values>[^`]*)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(matches.Count==0)
        {
            result.Add(new("",Numbers(body,"secondary drop probability")));
            return result.ToImmutable();
        }
        foreach(Match match in matches)
        {
            string name=match.Groups["name"].Value;
            if(name.Length==0||result.Any(profile=>profile.Name==name))
                throw new InvalidDataException("PVF secondary drop profile is unnamed or repeated");
            result.Add(new(name,Numbers(match.Groups["values"].Value,"secondary drop probability")));
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<ProbabilityRow> ProbabilityRows(string tag,ImmutableArray<Profile> profiles,int declared)
    {
        // A named ToG profile stores four-field level ranges and is deliberately
        // kept as a settlement profile.  Monster/object/hell tables use the
        // seven-field (min,max,five native columns) row grammar.
        var values=profiles.SelectMany(row=>row.Values).ToImmutableArray();
        if(values.Length!=declared*7)return [];
        var rows=ImmutableArray.CreateBuilder<ProbabilityRow>(declared);
        int expected=1;
        for(int at=0;at<values.Length;at+=7)
        {
            decimal minimumValue=values[at],maximumValue=values[at+1];
            if(minimumValue!=decimal.Truncate(minimumValue)||maximumValue!=decimal.Truncate(maximumValue)
                ||minimumValue is <=0 or >byte.MaxValue||maximumValue<minimumValue||maximumValue>byte.MaxValue
                ||minimumValue!=expected||values.Skip(at+2).Take(5).Any(value=>value!=decimal.Truncate(value)||value>10000))return [];
            uint minimum=checked((uint)minimumValue),maximum=checked((uint)maximumValue);
            rows.Add(new((byte)minimum,(byte)maximum,values.Skip(at+2).Take(5).Select(value=>checked((uint)value)).ToImmutableArray()));
            expected=checked((int)maximum+1);
        }
        return rows.ToImmutable();
    }

    private static ImmutableArray<uint> OptionalUnsigned(string text,string tag)
    {
        if(!HasSection(text,tag))return [];
        string[] tokens=Body(text,tag).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Any(token=>!uint.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out _)))
            throw new InvalidDataException("PVF secondary drop section contains an invalid unsigned value: "+tag);
        return tokens.Select(token=>uint.Parse(token,NumberStyles.None,CultureInfo.InvariantCulture)).ToImmutableArray();
    }
    private static ImmutableArray<int> OptionalSigned(string text,string tag)
    {
        if(!HasSection(text,tag))return [];
        string[] tokens=Body(text,tag).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length==0||tokens.Length%5!=0
            ||tokens.Any(token=>!int.TryParse(token,NumberStyles.Integer,CultureInfo.InvariantCulture,out _)))
            throw new InvalidDataException("PVF secondary drop section contains an invalid signed value: "+tag);
        return tokens.Select(token=>int.Parse(token,NumberStyles.Integer,CultureInfo.InvariantCulture)).ToImmutableArray();
    }
    private static ImmutableArray<uint> RarityValues(string text,string probabilityTag,int declared)
    {
        var values=OptionalUnsigned(text,"basis of rarity dicision");
        // monster_hell prefixes the rarity profiles with their native profile
        // count; the other secondary tables store the threshold rows directly.
        if(probabilityTag=="dungeon difficulty drop prob"&&values.Length==declared*8+1&&values[0]==declared)
            return values[1..];
        return values;
    }
    private static ImmutableArray<int> ItemDropRefValues(string text,bool hell)
    {
        string tag="item drop ref table";
        if(!HasSection(text,tag))return [];
        string[] tokens=Body(text,tag).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        NumberStyles style=hell?NumberStyles.AllowLeadingSign:NumberStyles.None;
        if(tokens.Any(token=>!int.TryParse(token,style,CultureInfo.InvariantCulture,out _)))
            throw new InvalidDataException("PVF secondary item drop window contains an invalid numeric value");
        return tokens.Select(token=>int.Parse(token,style,CultureInfo.InvariantCulture)).ToImmutableArray();
    }
    private static ImmutableArray<ItemDropWindow> ParseItemDropWindows(ImmutableArray<int> values,bool hell)
    {
        if(values.IsEmpty)return [];
        if(values.Length%3!=0||values.Length/3>255)
            throw new InvalidDataException("PVF secondary item drop ref table is incomplete");
        var rows=ImmutableArray.CreateBuilder<ItemDropWindow>(values.Length/3);
        int expected=1;
        for(int at=0;at<values.Length;at+=3)
        {
            int level=values[at],down=values[at+1],up=values[at+2];
            // The current US-derived classic Hell windows can raise the lower
            // bound above the monster's grade (negative Down). No other
            // source, nor the level/upper-offset field, accepts a signed value.
            if(level!=expected||level>byte.MaxValue||down>byte.MaxValue||down<(hell?-byte.MaxValue:0)
                ||up is <0 or >byte.MaxValue||down<0&&down+up<=0)
                throw new InvalidDataException("PVF secondary item drop ref table is not contiguous or has an invalid offset");
            rows.Add(new((byte)level,down,(byte)up));
            expected=checked(level+1);
        }
        return rows.ToImmutable();
    }
    private static ImmutableArray<decimal> OptionalDecimals(string text,string tag,int expected)
    {
        if(!HasSection(text,tag))return [];
        string body=Body(text,tag);
        // ToG stores [dungeon type] child blocks inside its party section;
        // that grammar is parsed by LocalDungeonClearRewardSource below.
        if(body.Contains('[',StringComparison.Ordinal))return [];
        string[] tokens=body.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length!=expected&&!(expected==25&&tokens.Length==5)
            ||tokens.Any(token=>!decimal.TryParse(token,NumberStyles.Float,CultureInfo.InvariantCulture,out decimal value)||value<0))
            throw new InvalidDataException("PVF secondary drop section is incomplete: "+tag);
        return tokens.Select(token=>decimal.Parse(token,NumberStyles.Float,CultureInfo.InvariantCulture)).ToImmutableArray();
    }
    private static ControlSnapshot ParseControl(string text)
    {
        static (ImmutableArray<uint> Keys,ImmutableArray<decimal> Rates,MarketProfile Native) Pair(string body,string name)
        {
            string[] tokens=body.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(tokens.Length!=10)throw new InvalidDataException("PVF market control requires five thresholds and five rates: "+name);
            var values=tokens.Select(token=>double.TryParse(token,NumberStyles.Float,CultureInfo.InvariantCulture,out double value)
                &&double.IsFinite(value)&&value>=0?value:throw new InvalidDataException("PVF market control numeric value is invalid: "+name)).ToImmutableArray();
            var thresholds=values[..5];var nativeRates=values[5..];
            var keys=thresholds.All(value=>value<=uint.MaxValue&&value==Math.Truncate(value))
                ?thresholds.Select(value=>(uint)value).ToImmutableArray():ImmutableArray<uint>.Empty;
            var rates=Enumerable.Range(0,5).All(i=>decimal.TryParse(tokens[5+i],NumberStyles.Float,CultureInfo.InvariantCulture,out decimal value)&&(double)value==nativeRates[i])
                ?tokens[5..].Select(token=>decimal.Parse(token,NumberStyles.Float,CultureInfo.InvariantCulture)).ToImmutableArray():ImmutableArray<decimal>.Empty;
            return (keys,rates,new(thresholds,nativeRates));
        }
        var gold=Pair(Body(text,"control of gold drop amount rate"),"gold amount");
        var goldTokens=HasSection(text,"control of gold drop amount rate per level")
            ?Body(text,"control of gold drop amount rate per level").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries):[];
        if(goldTokens.Length%2!=0||goldTokens.Length>8192)throw new InvalidDataException("PVF gold level coefficients are incomplete or too large");
        var nativeGold=ImmutableArray.CreateBuilder<GoldLevelCoefficient>();
        for(int at=0;at<goldTokens.Length;at+=2)
        {
            if(!byte.TryParse(goldTokens[at],NumberStyles.None,CultureInfo.InvariantCulture,out byte level)||level is <1 or >200
                ||!int.TryParse(goldTokens[at+1],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int coefficient))
                throw new InvalidDataException("PVF gold level coefficient is invalid");
            nativeGold.Add(new(level,coefficient)); // Preserve repeated assignments in source order.
        }
        var goldLevel=nativeGold.All(row=>row.Coefficient>=0)
            ?nativeGold.SelectMany(row=>new[]{(uint)row.Level,(uint)row.Coefficient}).ToImmutableArray():ImmutableArray<uint>.Empty;
        var equipment=Pair(Body(text,"control of equipment drop prob"),"equipment probability");
        var equipmentLevel=OptionalUnsigned(text,"control of equipment drop prob per level range");
        var durability=Pair(Body(text,"control of durability decrease rate"),"durability");
        var controls=EquipmentLevelControls(equipmentLevel);
        return new(gold.Keys,gold.Rates,goldLevel,equipment.Keys,equipment.Rates,equipmentLevel,controls,durability.Keys,durability.Rates)
            {GoldMarket=gold.Native,EquipmentMarket=equipment.Native,DurabilityMarket=durability.Native,NativeGoldLevels=nativeGold.ToImmutable()};
    }
    private static ImmutableArray<EquipmentLevelControl> EquipmentLevelControls(ImmutableArray<uint> values)
    {
        if(values.IsEmpty)return [];
        if(values.Length%7!=0||values.Length/7>256)
            throw new InvalidDataException("PVF equipment level control rows are incomplete");
        var rows=ImmutableArray.CreateBuilder<EquipmentLevelControl>(values.Length/7);
        uint next=values[0];
        for(int at=0;at<values.Length;at+=7)
        {
            uint minimum=values[at],maximum=values[at+1];
            if(minimum>maximum||minimum!=next||values.Skip(at+2).Take(5).Any(rate=>rate>10000))
                throw new InvalidDataException("PVF equipment level control ranges are not contiguous");
            rows.Add(new(minimum,maximum,values.Skip(at+2).Take(5).ToImmutableArray()));
            if(maximum==uint.MaxValue)break;
            next=checked(maximum+1);
        }
        return rows.ToImmutable();
    }

    private static ImmutableArray<decimal> Numbers(string text,string label)
    {
        string[] tokens=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length==0||tokens.Any(token=>!decimal.TryParse(token,NumberStyles.Float,CultureInfo.InvariantCulture,out decimal value)||value<0))
            throw new InvalidDataException(label+" contains an invalid numeric token");
        return tokens.Select(token=>decimal.Parse(token,NumberStyles.Float,CultureInfo.InvariantCulture)).ToImmutableArray();
    }

    private static string Body(string text,string tag)
    {
        Match match=Regex.Match(text,"(?ms)^\\["+Regex.Escape(tag)+"\\]\\s*(.*?)(?=^\\[|\\z)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!match.Success)throw new InvalidDataException("PVF secondary drop section is missing: "+tag);
        return match.Groups[1].Value;
    }
    private static bool HasSection(string text,string tag)
        =>Regex.IsMatch(text,"(?m)^\\["+Regex.Escape(tag)+"\\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    private static ImmutableHashSet<string> SectionNames(string text)
        =>Regex.Matches(text,"(?m)^\\[([^/\\r\\n][^\\r\\n]*)\\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))
            .Select(match=>match.Groups[1].Value.Trim()).ToImmutableHashSet(StringComparer.Ordinal);
    private static bool ValidHash(string hash)=>hash is {Length:64}&&hash.All(Uri.IsHexDigit);
}
