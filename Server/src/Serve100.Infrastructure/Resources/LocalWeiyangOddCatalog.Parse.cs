using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalWeiyangOddCatalog
{
    private static readonly string[] Slots=["[real]","[virtual_red]","[virtual_blue]","[virtual_green]"];
    private sealed record Field(string Name,ImmutableArray<string> Tokens);
    private sealed class Script
    {
        public LocalWeiyangOddSource Source {get;}
        public ImmutableArray<Field> Fields {get;}
        public Script(string text,LocalWeiyangOddSource source)
        {
            Source=source;text=text.Replace("\r","");
            var matches=Regex.Matches(text,@"(?m)^\[([^\]\n]+)\][ \t]*$");
            if(matches.Count>32768)throw new InvalidDataException("Weiyang resource has too many fields");
            var fields=ImmutableArray.CreateBuilder<Field>();
            for(int n=0;n<matches.Count;n++)
            {
                var match=matches[n];int end=n+1<matches.Count?matches[n+1].Index:text.Length;
                fields.Add(new(match.Groups[1].Value,Tokenize(text[(match.Index+match.Length)..end])));
            }
            Fields=fields.ToImmutable();
        }
        public Script(ImmutableArray<Field> fields,LocalWeiyangOddSource source){Fields=fields;Source=source;}
        public ImmutableArray<string> Value(string name,bool nativeRepeatedEnd=false)
        {
            var fields=Fields.Where(f=>f.Name==name).ToArray();
            // This exact compound resource uses an empty opening tag as the closing fusion-rate marker.
            if(nativeRepeatedEnd&&fields.Length==2&&fields[1].Tokens.IsEmpty)return fields[0].Tokens;
            if(fields.Length!=1)throw new InvalidDataException("Missing or repeated Weiyang resource field: "+name);
            return fields[0].Tokens;
        }
        public ImmutableArray<string> ClosedValue(string name)=>Block(name).Value(name);
        public Script Block(string name)
        {
            var all=Blocks(name).ToArray();if(all.Length!=1)throw new InvalidDataException("Missing or repeated Weiyang block: "+name);return all[0];
        }
        public IEnumerable<Script> Blocks(string name)
        {
            for(int i=0;i<Fields.Length;i++)if(Fields[i].Name==name)
            {
                int last=i+1;while(last<Fields.Length&&Fields[last].Name!="/"+name)last++;
                if(last==Fields.Length)throw new InvalidDataException("Unclosed Weiyang block: "+name);
                if(!Fields[last].Tokens.IsEmpty)throw new InvalidDataException("Weiyang closing tag contains unexpected data");
                yield return new(Fields[i..last],Source);i=last;
            }
        }
    }
    private static ImmutableArray<string> Tokenize(string text)
    {
        var result=ImmutableArray.CreateBuilder<string>();
        for(int at=0;at<text.Length;)
        {
            if(char.IsWhiteSpace(text[at])){at++;continue;}
            if(text[at]=='/'&&at+1<text.Length&&text[at+1]=='/')
            {while(at<text.Length&&text[at]!='\n')at++;continue;}
            int start=at;
            if(text[at]=='`')
            {int end=text.IndexOf('`',at+1);if(end<0)throw new InvalidDataException("Unclosed Weiyang string");at=end+1;}
            else while(at<text.Length&&!char.IsWhiteSpace(text[at]))at++;
            if(result.Count>=262144)throw new InvalidDataException("Weiyang token budget exceeded");
            result.Add(text[start..at]);
        }
        return result.ToImmutable();
    }
    private static string String(string token)=>token.Length>=2&&token[0]=='`'&&token[^1]=='`'
        ?token[1..^1]:throw new InvalidDataException("Weiyang field requires a quoted string");
    private static int Int(string token)=>int.TryParse(token,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int value)
        ?value:throw new InvalidDataException("Weiyang integer is invalid");
    private static uint UInt(string token)=>uint.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)
        ?value:throw new InvalidDataException("Weiyang unsigned integer is invalid");
    private static void Count(ImmutableArray<string> tokens,int count,string name)
    {if(tokens.Length!=count)throw new InvalidDataException("Weiyang field width is invalid: "+name);}
    private static int OneInt(Script script,string name)
    {var value=script.Value(name);Count(value,1,name);return Int(value[0]);}
    private static string OneString(Script script,string name)
    {var value=script.Value(name);Count(value,1,name);return String(value[0]);}
    private static void Weights(IEnumerable<uint> weights,long expected,string name)
    {if(weights.Sum(n=>(long)n)!=expected)throw new InvalidDataException("Weiyang weights do not cover their resource resolution: "+name);}
    private static LocalWeiyangOddTemplate ParseTemplate(uint id,Script script)
    {
        var type=script.Value("equipment type");Count(type,2,"equipment type");
        int sub=OneInt(script,"sub type"),rarity=OneInt(script,"rarity");
        string attach=OneString(script,"attach type");
        var slots=script.Block("odd data info").ClosedValue("mounting slot").Select(String).ToImmutableArray();
        if(String(type[0])!="[odd]"||Int(type[1])!=16||sub is <0 or >1||rarity is not (2 or 3 or 4 or 6)
            ||attach is not ("[trade]" or "[sealing]")||slots.IsEmpty||slots.Length>4||slots.Any(s=>!Slots.Contains(s))
            ||sub==0&&(slots.Length!=1||slots[0]!="[real]")||sub==1&&slots.Contains("[real]"))
            throw new InvalidDataException("Weiyang odd template classification is invalid");
        return new(id,(byte)sub,(byte)rarity,attach,slots,script.Source);
    }
    private static LocalWeiyangOddOptionResources ParseOptions(Script script,bool isClient110=false)
    {
        int separation=OneInt(script,"odd power separation"),hp=OneInt(script,"increase hp per odd power");
        if(separation<=0||hp<0)throw new InvalidDataException("Weiyang global odd parameters are invalid");
        var definitions=ImmutableDictionary.CreateBuilder<(string Key,string Slot),LocalWeiyangOddOptionDefinition>();
        foreach(string group in new[]{"real odd data","virtual odd data"})
        {
            var rows=script.ClosedValue(group);
            // 110CN odddata.etc appends a 10th tier/fame column (paired with [max fame by tier]) after the 7 native columns.
            int stride=isClient110&&!rows.IsEmpty&&rows.Length%10==0&&(rows.Length<=10||rows[10].StartsWith('`'))
                ?10:9;
            if(rows.IsEmpty||rows.Length%stride!=0)throw new InvalidDataException("Weiyang option dictionary row is incomplete");
            for(int n=0;n<rows.Length;n+=stride)
            {
                string key=String(rows[n]),slot=String(rows[n+1]);
                if(key.Length==0||!Slots.Contains(slot)||(group=="real odd data")!=(slot=="[real]"))throw new InvalidDataException("Weiyang option mounting slot is invalid");
                var columns=rows.Skip(n+2).Take(7).Select(Int).ToImmutableArray();
                int fameTier=stride==10?Int(rows[n+9]):0;
                if(!definitions.TryAdd((key,slot),new LocalWeiyangOddOptionDefinition(key,slot,columns,script.Source){FameTier=fameTier}))
                    throw new InvalidDataException("Repeated Weiyang option dictionary key");
            }
        }
        var maxFame=ImmutableDictionary.CreateBuilder<int,int>();
        try
        {
            var pairs=script.Value("max fame by tier");
            for(int i=0;i+1<pairs.Length;i+=2)maxFame[Int(pairs[i])]=Int(pairs[i+1]);
        }
        catch(InvalidDataException){}
        return new(separation,hp,definitions.ToImmutable(),script.Source){MaxFameByTier=maxFame.ToImmutable()};
    }
    private static LocalWeiyangOddDisjointResources ParseDisjointClient110(Script script)
    {
        var rows=ImmutableArray.CreateBuilder<LocalWeiyangOddDisjointReward>();
        var keys=new HashSet<(string,string)>();
        foreach(var (field,type) in new[]{("real odd disjoint result","odd real"),("virtual odd disjoint result","odd virtual")})
        {
            var values=script.ClosedValue(field);
            if(values.IsEmpty)throw new InvalidDataException("Weiyang disjoint row is incomplete");
            // 110CN real odd disjoint result uses 4-column rows: `rarity` templateId count `sealing`|`trade`.
            bool hasTradeAxis=type=="odd real"&&values.Length%4==0&&values.Length>=4&&values[3].StartsWith('`');
            if(hasTradeAxis)
            {
                var tradeKeys=new HashSet<(string,string)>();
                var byRarity=new Dictionary<string,LocalWeiyangOddDisjointReward>(StringComparer.Ordinal);
                for(int n=0;n<values.Length;n+=4)
                {
                    string rarity=String(values[n]);uint template=UInt(values[n+1]),count=UInt(values[n+2]);string tradeFlag=String(values[n+3]);
                    if(!Rarity(rarity)||template is 0 or uint.MaxValue||count==0
                        ||tradeFlag is not ("sealing" or "trade")||!tradeKeys.Add((rarity,tradeFlag)))
                        throw new InvalidDataException("Weiyang disjoint result is invalid");
                    // Keep one canonical reward per (oddType, rarity) so LocalWeiyangOddPlanner.Disjoint's SingleOrDefault remains unique.
                    if(!byRarity.ContainsKey(rarity)||tradeFlag=="trade")
                        byRarity[rarity]=new(type,rarity,new(template,count));
                }
                foreach(var entry in byRarity.Values)
                {
                    if(!keys.Add((type,entry.Rarity)))throw new InvalidDataException("Weiyang disjoint result is invalid");
                    rows.Add(entry);
                }
                continue;
            }
            if(values.Length%3!=0)throw new InvalidDataException("Weiyang disjoint row is incomplete");
            for(int n=0;n<values.Length;n+=3)
            {
                string rarity=String(values[n]);uint template=UInt(values[n+1]),count=UInt(values[n+2]);
                if(!Rarity(rarity)||template is 0 or uint.MaxValue||count==0||!keys.Add((type,rarity)))throw new InvalidDataException("Weiyang disjoint result is invalid");
                rows.Add(new(type,rarity,new(template,count)));
            }
        }
        return new(rows.ToImmutable(),script.Source);
    }
    private static ImmutableArray<LocalWeiyangOddOptionBand> Bands(ImmutableArray<string> rows)
    {
        if(rows.IsEmpty||rows.Length%4!=0)throw new InvalidDataException("Weiyang option band row is incomplete");
        var bands=ImmutableArray.CreateBuilder<LocalWeiyangOddOptionBand>();
        for(int n=0;n<rows.Length;n+=4)
        {
            string key=String(rows[n]);int min=Int(rows[n+1]),max=Int(rows[n+2]);uint weight=UInt(rows[n+3]);
            if(key.Length==0||min>max)throw new InvalidDataException("Weiyang option band range is invalid");
            bands.Add(new(key,min,max,weight));
        }
        Weights(bands.Select(b=>b.Weight),10000000,"option pool");return bands.ToImmutable();
    }
    private static LocalWeiyangOddFloorPool ParseFloor(int floor,Script script)
    {
        var pools=ImmutableDictionary.CreateBuilder<string,ImmutableArray<LocalWeiyangOddOptionBand>>();
        foreach(var (field,slot) in new[]{("real","[real]"),("virtual red","[virtual_red]"),("virtual blue","[virtual_blue]"),("virtual green","[virtual_green]")})
            pools.Add(slot,Bands(script.ClosedValue(field)));
        var special=script.ClosedValue("special virtual red");if(special.Length<6||(special.Length-2)%4!=0)throw new InvalidDataException("Weiyang special red header is invalid");
        var bands=ImmutableArray.CreateBuilder<LocalWeiyangOddOptionBand>();
        for(int n=2;n<special.Length;n+=4)
        {
            int min=Int(special[n+1]),max=Int(special[n+2]);if(min>max)throw new InvalidDataException("Weiyang special range is invalid");
            bands.Add(new(String(special[n]),min,max,UInt(special[n+3])));
        }
        var header=ImmutableArray.Create(Int(special[0]),Int(special[1]));
        if(header.Any(n=>n<0))throw new InvalidDataException("Weiyang special red header is negative");
        Weights(bands.Select(b=>b.Weight),header[1],"special red pool");
        return new(floor,pools.ToImmutable(),new(header,bands.ToImmutable()),script.Source);
    }
    private static void ValidateReferences(ImmutableDictionary<uint,LocalWeiyangOddTemplate> templates,
        ImmutableDictionary<(string Key,string Slot),LocalWeiyangOddOptionDefinition> definitions,
        IEnumerable<LocalWeiyangOddFloorPool> floors,LocalWeiyangOddCompoundResources compound)
    {
        foreach(var template in templates.Values)foreach(string slot in template.MountingSlots)
            if(!definitions.Keys.Any(k=>k.Slot==slot))throw new InvalidDataException("Weiyang template has no prepared option slot");
        foreach(var floor in floors)
        {
            foreach(var pool in floor.Pools)foreach(var band in pool.Value)
                if(!definitions.ContainsKey((band.Key,pool.Key)))throw new InvalidDataException("Weiyang option pool references an unknown property");
            foreach(var band in floor.SpecialRed.Bands)
                if(!definitions.ContainsKey((band.Key,"[virtual_red]")))throw new InvalidDataException("Weiyang special red property is unknown");
        }
        foreach(var (rows,subtype) in new[]{(compound.RealOutputs,0),(compound.VirtualOutputs,1)})foreach(var row in rows)
        {
            if(!templates.TryGetValue(row.TemplateId,out var template)||template.SubType!=subtype
                ||row.TradeType=="trade"!=(template.AttachType=="[trade]"))throw new InvalidDataException("Weiyang compound output template is unavailable or mismatched");
            // Template labels identify supported colors, not option multiplicity or instance order.
            if(subtype==1&&!row.MountingSlots.Distinct().Order(StringComparer.Ordinal).SequenceEqual(template.MountingSlots.Distinct().Order(StringComparer.Ordinal)))
                throw new InvalidDataException("Weiyang compound output colors do not match their template");
        }
    }
}
