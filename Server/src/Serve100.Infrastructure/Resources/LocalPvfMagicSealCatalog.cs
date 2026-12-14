using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Prepares the PVF parameters used by the explicitly temporary Game sampling policy. Get performs no I/O.</summary>
public sealed class LocalPvfMagicSealCatalog : ILocalMagicSealCatalog
{
    private const string Prefix="etc/randomoption/";
    private readonly CommerceResourceTexts _resources;
    private Tables? _tables;
    private ImmutableDictionary<uint,LocalMagicSealDefinition> _definitions=ImmutableDictionary<uint,LocalMagicSealDefinition>.Empty;
    internal LocalPvfMagicSealCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public LocalPvfMagicSealCatalog(IReadOnlyDictionary<string,string> texts)
        :this(new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>())){}
    public LocalMagicSealDefinition? GetMagicSeal(uint template)=>_definitions.GetValueOrDefault(template);

    public bool Prepare(uint id,string equipmentDefinition,string resourceHash)
    {
        if(_definitions.ContainsKey(id))return true;
        if(CommerceResourceTexts.Section(equipmentDefinition,"random option").Trim()!="1")return false;
        int rarity=Scalar(equipmentDefinition,"rarity"),level=Scalar(equipmentDefinition,"minimum level");
        if(rarity is not (2 or 3) || level is <1 or >255)return false;
        string[] labels=Tokens(CommerceResourceTexts.Section(equipmentDefinition,"item group name"));
        if(labels.Length!=1 || !labels[0].StartsWith('`'))return false;
        string label=labels[0][1..^1];
        var tables=_tables??=Load();
        if(!tables.Cost.TryGetValue((rarity,level,1),out int cost)
            || !tables.Types.TryGetValue((rarity,-1,level),out int[]? weights))return false;
        var tiers=ImmutableArray.CreateBuilder<LocalMagicSealTier>(3);
        for(int tier=1;tier<=3;tier++)
        {
            if(!tables.Quantity.TryGetValue((rarity,-1,tier,level),out var quantity)
                || !tables.Quality.TryGetValue((rarity,tier),out var quality)
                || !tables.Selection.TryGetValue((rarity,-1,label,tier),out var groups))return false;
            var choices=groups.Select(x=>new LocalMagicSealGroup(x.Weight,tables.Groups[x.Value])).ToImmutableArray();
            if(choices.Where(x=>x.Weight>0).SelectMany(x=>x.Options).Where(x=>x.Weight>0).Select(x=>x.Value).Distinct().Count()<quantity.Max)
                throw new InvalidDataException("Magic seal option pools cannot supply distinct options");
            tiers.Add(new(tier,weights[tier-1],quantity.Min,quantity.Max,quality.Min,quality.Max,choices));
        }
        var counts=tables.Counts[rarity];
        foreach(var tier in tiers)
            if(!counts.Any(x=>x.Weight>0 && x.Value>=tier.MinimumCount && x.Value<=tier.MaximumCount))
                throw new InvalidDataException("Magic seal quantity range has no positive configured weight");
        _definitions=_definitions.Add(id,new(id,resourceHash,(uint)cost,tiers.ToImmutable(),counts,tables.Bands,
            checked((uint)ModificationCost(tables,rarity,level))));
        return true;
    }

    private sealed class Tables
    {
        public readonly Dictionary<(int,int,int),int> Cost=[];
        public readonly Dictionary<int,(int Common,int Unique)> Modify=[];
        public readonly Dictionary<(int,int,int),int[]> Types=[];
        public readonly Dictionary<(int,int,int,int),(int Min,int Max)> Quantity=[];
        public readonly Dictionary<(int,int),(int Min,int Max)> Quality=[];
        public readonly Dictionary<(int,int,string,int),ImmutableArray<LocalMagicSealWeight>> Selection=[];
        public readonly Dictionary<int,ImmutableArray<LocalMagicSealWeight>> Groups=[];
        public readonly Dictionary<int,ImmutableArray<LocalMagicSealWeight>> Counts=[];
        public ImmutableArray<LocalMagicSealQualityBand> Bands=[];
    }
    private Tables Load()
    {
        var result=new Tables();
        string overall1=_resources.Text(Prefix+"RandomizedOptionOverall1.etc");
        string overall2=_resources.Text(Prefix+"RandomizedOptionOverall2.etc");
        foreach(int[] row in Rows(CommerceResourceTexts.Section(overall2,"break seal cost"),4))
        { Require(row[3]>=0,"negative fee");Add(result.Cost,(row[0],row[1],row[2]),row[3]); }
        foreach(int[] row in Rows(CommerceResourceTexts.Section(overall2,"option modification"),3))
        { Require(row[1]>=0 && row[2]>=0,"negative modification fee");Add(result.Modify,row[0],(row[1],row[2])); }
        foreach(int[] row in Rows(CommerceResourceTexts.Section(overall1,"option type"),6))
        { Weights(row[3..]);Add(result.Types,(row[0],row[1],row[2]),row[3..]); }
        foreach(int[] row in Rows(CommerceResourceTexts.Section(overall2,"different weight"),4))
        { Require(row[2]>=0 && row[3]>=row[2] && row[3]<=100,"quality interval");Add(result.Quality,(row[0],row[1]),(row[2],row[3])); }
        string quantity=_resources.Text(Prefix+"OptionQuantity.etc");
        foreach(int[] row in Rows(CommerceResourceTexts.Section(quantity,"option quantity"),6))
        { Require(row[4]>=1 && row[5]>=row[4] && row[5]<=3,"quantity interval");Add(result.Quantity,(row[0],row[1],row[2],row[3]),(row[4],row[5])); }
        string ratios=CommerceResourceTexts.Block(quantity,"quantity ratio");
        foreach(var (rarity,tag) in new[]{(2,"common"),(3,"unique")})
        {
            var counts=Rows(CommerceResourceTexts.Section(ratios,tag),2).Select(x=>new LocalMagicSealWeight(x[0],x[1])).ToImmutableArray();
            Require(counts.Length==3 && counts.Select(x=>x.Value).Order().SequenceEqual(new[]{1,2,3}),"count identities");
            Weights(counts.Select(x=>x.Weight));result.Counts.Add(rarity,counts);
        }
        string[] index=Tokens(_resources.Text(Prefix+"RandomOption.lst"));
        Require(index.Length>0 && index.Length%2==0,"option index shape");var ids=new HashSet<int>();
        for(int i=0;i<index.Length;i+=2)
        { int id=Int(index[i]);Require(id is >=1 and <=255 && ids.Add(id) && index[i+1].StartsWith('`'),"option index identity"); }
        string grouping=_resources.Text(Prefix+"OptionGrouping.etc");
        var blocks=Regex.Matches(grouping,@"(?ims)^\[option group\]\s*(.*?)^\[/option group\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        Require(blocks.Count>0,"option groups absent");
        foreach(Match block in blocks)
        {
            int[] values=Integers(block.Groups[1].Value);Require(values.Length>=3 && values.Length%2==1,"option group shape");
            var options=ImmutableArray.CreateBuilder<LocalMagicSealWeight>();var unique=new HashSet<int>();
            for(int i=1;i<values.Length;i+=2)
            { Require(ids.Contains(values[i]) && unique.Add(values[i]),"option group identity");options.Add(new(values[i],values[i+1])); }
            Weights(options.Select(x=>x.Weight));Add(result.Groups,values[0],options.ToImmutable());
        }
        string[] selection=Tokens(CommerceResourceTexts.Section(_resources.Text(Prefix+"OptionGroupSelection.etc"),"choose option group"));
        Require(selection.Length>0,"group selection absent");
        for(int i=0;i<selection.Length;)
        {
            Require(selection.Length-i>=5,"group selection header");int rarity=Int(selection[i++]),job=Int(selection[i++]);string label=selection[i++];
            Require(label.StartsWith('`'),"group selection label");int tier=Int(selection[i++]),count=Int(selection[i++]);
            Require(count is >=1 and <=3 && selection.Length-i>=2*count,"group selection size");
            var choices=ImmutableArray.CreateBuilder<LocalMagicSealWeight>(count);
            for(int j=0;j<count;j++)
            { int group=Int(selection[i+j]);Require(result.Groups.ContainsKey(group),"missing option group");choices.Add(new(group,Int(selection[i+count+j]))); }
            Weights(choices.Select(x=>x.Weight));Add(result.Selection,(rarity,job,label[1..^1],tier),choices.ToImmutable());i+=2*count;
        }
        string[] bands=Tokens(CommerceResourceTexts.Section(_resources.Text(Prefix+"OptionNumbering.etc"),"option value ratio"));
        Require(bands.Length>0 && bands.Length%3==0,"quality ratio shape");var parsed=ImmutableArray.CreateBuilder<LocalMagicSealQualityBand>();
        for(int i=0;i<bands.Length;i+=3)
        {
            double min=Number(bands[i]),max=Number(bands[i+1]);int weight=Int(bands[i+2]);
            Require(min>=0 && max>=min && max<=1,"quality ratio interval");parsed.Add(new(min,max,weight));
        }
        Weights(parsed.Select(x=>x.Weight));result.Bands=parsed.ToImmutable();return result;
    }
    private static int ModificationCost(Tables tables,int rarity,int level)
    {
        int best=-1,common=0,unique=0;
        foreach(var pair in tables.Modify)
            if(pair.Key<=level && pair.Key>=best){best=pair.Key;common=pair.Value.Common;unique=pair.Value.Unique;}
        int cost=rarity==3?unique:common;
        Require(best>=0 && cost>0,"modification fee");
        return cost;
    }
    private static string[] Tokens(string value)
    {
        var matches=Regex.Matches(value,@"\G\s*(`[^`\r\n]*`|-?\d+(?:\.\d+)?)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int end=matches.Count==0?0:matches[^1].Index+matches[^1].Length;
        Require(string.IsNullOrWhiteSpace(value[end..]),"unexpected resource token");return matches.Select(x=>x.Groups[1].Value).ToArray();
    }
    private static int Scalar(string text,string tag)
    { string[] tokens=Tokens(CommerceResourceTexts.Section(text,tag));return tokens.Length==1?Int(tokens[0]):-1; }
    private static int Int(string text)=>int.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int value)?value:throw new InvalidDataException("Magic seal integer is invalid");
    private static double Number(string text)=>double.TryParse(text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double value) && double.IsFinite(value)?value:throw new InvalidDataException("Magic seal ratio is invalid");
    private static int[] Integers(string text)=>Tokens(text).Select(Int).ToArray();
    private static IEnumerable<int[]> Rows(string text,int width)
    { int[] values=Integers(text);Require(values.Length>0 && values.Length%width==0,"table row width");for(int i=0;i<values.Length;i+=width)yield return values[i..(i+width)]; }
    private static void Weights(IEnumerable<int> values)
    { long sum=0;foreach(int value in values){Require(value>=0,"negative weight");sum+=value;}Require(sum is >0 and <=int.MaxValue,"weight total"); }
    private static void Add<TKey,TValue>(Dictionary<TKey,TValue> map,TKey key,TValue value) where TKey:notnull
    { Require(map.TryAdd(key,value),"duplicate table key"); }
    private static void Require(bool condition,string reason)
    { if(!condition)throw new InvalidDataException("Magic seal PVF: "+reason); }
}
