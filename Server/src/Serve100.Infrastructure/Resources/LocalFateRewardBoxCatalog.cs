using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Startup-only use facts for the legacy and 110CN deterministic event4171 exchange boxes.</summary>
public sealed class LocalFateRewardBoxCatalog : ILocalFateRewardBoxCatalog
{
    private const int Budget=1024*1024;
    private const string Expiration="2030-11-11 06:00:00";
    // Matching native attach parser stores [trade] as1 and [account] as5; neither is a Raw119 binding byte.
    private const byte TradeAttachType=1;
    private readonly object _gate=new();
    private PvfResourceProvider? _provider;
    private LocalFateExchangeDefinition? _exchange;
    private IReadOnlyDictionary<string,string>? _texts;
    private IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>>? _indices;
    private bool _prepared;
    private LocalFateRewardBoxDefinition? _definition;
    private ImmutableArray<ResourceProbe> _probes=[];

    // Borrow the shared provider; the exchange dependency is supplied after Fate and exchange preparation.
    public LocalFateRewardBoxCatalog(PvfResourceProvider resources,LocalFateExchangeDefinition? exchange=null)
    {_provider=resources??throw new ArgumentNullException(nameof(resources));_exchange=exchange;}
    internal LocalFateRewardBoxCatalog(IReadOnlyDictionary<string,string> texts,
        IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices,LocalFateExchangeDefinition? exchange)
    {_texts=texts;_indices=indices;_exchange=exchange;}
    public LocalFateRewardBoxDefinition? Definition {get{lock(_gate)return _definition;}}
    public ImmutableArray<ResourceProbe> ResourceProbes {get{lock(_gate)return _probes;}}
    public int Prepare(LocalFateExchangeDefinition? exchange)
    {lock(_gate){if(!_prepared)_exchange=exchange;return Prepare();}}
    public int Prepare()
    {
        lock(_gate)
        {
            if(_prepared)return _definition is null?0:1;
            if(_exchange is null){ReleaseInputs();_prepared=true;return 0;}
            var source=new Source(_provider,_texts,_indices);
            var definition=Read(source,_exchange);
            LocalFateRewardBoxRules.ValidateDefinition(definition);
            _definition=definition;_probes=source.Probes;
            ReleaseInputs();_prepared=true;return 1;
        }
    }
    private void ReleaseInputs(){_provider=null;_exchange=null;_texts=null;_indices=null;}

    private static LocalFateRewardBoxDefinition Read(Source source,LocalFateExchangeDefinition exchange)
    {
        LocalFateExchangeRules.ValidateDefinition(exchange);
        var boxes=ImmutableDictionary.CreateBuilder<uint,LocalFateBoxRule>();
        bool client110=source.IsClient110 && HasClient110Boxes(source.ResolveText(490023504,ItemPath(490023504)));
        var products=client110?LocalFateRewardBoxRules.Client110Products:LocalFateRewardBoxRules.Products;
        foreach(var pair in products.OrderBy(pair=>pair.Key))
        {
            var row=(Source:pair.Key,pair.Value.Reward,pair.Value.Count);
            string path=ItemPath(row.Source),text=source.ResolveText(row.Source,path);
            var parsed=Item(source,row.Source,text,path,parent:true);
            // Do not mint a second acquisition identity for an already-purchased or mailed source instance.
            Require(parsed==exchange.Offers[row.Source].Product,"Reward box source differs from its prepared exchange acquisition template");
            uint weight=RequirePool(text,row.Source,client110);
            const int hide=1;
            string rewardPath=client110?FormattableString.Invariant($"stackable/{row.Reward/1000*1000+1}/{row.Reward}.stk"):ItemPath(row.Reward);
            string rewardText=source.ResolveText(row.Reward,rewardPath);
            var reward=client110?source.Client110Reward(row.Reward,row.Count,rewardText,rewardPath)
                :Item(source,row.Reward,rewardText,rewardPath,parent:false);
            byte attach=row.Reward==490023505? (byte)5:TradeAttachType;
            boxes.Add(row.Source,new(exchange.Offers[row.Source].Product,reward,row.Count,hide){RewardAttachType=attach});
            source.Semantic(row.Source,FormattableString.Invariant($"draw=1;reward={row.Reward};weight={weight};count={row.Count};hide={hide};attach={attach};source-stack={parsed.StackLimit};reward-stack={reward.StackLimit};reward-bag={reward.FirstBagSlot}..{reward.LastBagSlot};kind=stackable;durability=0;min=1;jobs=65535;qualification=none"));
        }
        return new(boxes.ToImmutable(),source.RuleHash(),ArchivedEventReactivated:true){Client110=client110};
    }

    // Both releases include 504. Select one whole catalog, then reject any mixture of old and new pools.
    internal static bool HasClient110Boxes(string first)
    {
        var previous=LocalFateRewardBoxRules.Products[490023504];
        var current=LocalFateRewardBoxRules.Client110Products[490023504];
        uint[] pool=Integers(Block(Block(first,"booster info"),"etc"));
        if(pool.SequenceEqual(new[]{1u,previous.Reward,1000u,previous.Count}))return false;
        Require(pool.SequenceEqual(new[]{1u,current.Reward,1000u,current.Count}),"Unknown 110CN Fate exchange revision");
        return true;
    }

    internal static uint RequirePool(string text,uint id,bool client110)
    {
        var product=(client110?LocalFateRewardBoxRules.Client110Products:LocalFateRewardBoxRules.Products)[id];
        uint weight=!client110 && id==490023507?10000u:1000u;
        string booster=Block(text,"booster info");
        Require(Tokens(WithoutBlocks(booster,"etc")).Length==0,"Reward box booster contains an unsupported pool field");
        Require(Integers(Block(booster,"etc")).SequenceEqual(new[]{1u,product.Reward,weight,product.Count}),
            "Reward box requires its complete reviewed single-candidate pool");
        Require(Scalar(text,"hide booster info")==1,"Reward box hide booster info differs from the source integer");
        if(client110)Require(Quoted(Block(text,"item category"))=="event","110CN Fate box must belong to the event category");
        return weight;
    }

    private static LocalItemTemplate Item(Source source,uint id,string text,string path,bool parent)
    {
        bool eventIcon=source.IsClient110 && id!=10319615;
        if(eventIcon)LocalFateCatalog.ValidateClient110IconMarks(text);
        string[] common=["name","explain","flavor text","grade","rarity","usable job","attach type","minimum level",
            "icon",eventIcon?"icon marks":"icon mark","stackable type","move wav","expiration date","item category","stack limit","weight","field image"];
        string[] specific=parent?["booster info","etc","hide booster info","action usable place","purchase limit","need material"]
            :id switch
            {
                490023505=>["string data","action type","except input item","action usable place"],
                490023508=>["price","action type","transformation mythology info","transformation input","transformation output",
                    "additional effect ani","except input item","action usable place"],
                10319615=>["need material"],
                _=>throw new InvalidDataException("Unreviewed reward acquisition type")
            };
        KnownTags(text,common.Concat(specific));
        string expectedType=parent?"`[booster]` 0":id switch
            {490023505=>"`[etc]` 0",490023508=>"`[waste]` 0",10319615=>"`[material]` 0",_=>""};
        string expectedAttach=parent || id==490023505?"`[account]`":"`[trade]`";
        Require(Section(text,"stackable type")==expectedType && Section(text,"attach type")==expectedAttach
            && Tokens(Block(text,"usable job")).SequenceEqual(new[]{"`[all]`"}) && Scalar(text,"minimum level")==1,
            "Reward acquisition type, ownership or qualification differs");
        string expiry=Section(text,"expiration date",optional:true);
        Require(id==10319615
            ?expiry.Length==0 && HeaderCount(text,"expiration date")==0
            :(expiry.Length==0 && HeaderCount(text,"expiration date")==0 && LocalFixedExpirationPolicy.DisableFixedExpirations) || Quoted(expiry)==Expiration,
            "Reward acquisition static source expiration differs");
        string stack=Section(text,"stack limit",optional:true);
        Require(stack.Length>0 || HeaderCount(text,"stack limit")==0,"Present reward stack limit must contain a value");
        uint limit=stack.Length==0?uint.MaxValue:One(stack);Require(limit>0,"Reward stack limit must be positive");
        if(!parent)RequireChildAcquisition(text,id);
        // The complete member hash freezes the source script, including future-use actions and expiration.
        // Reviewed local reopening creates an ordinary zero core/detail with no instance expiration override.
        var item=new LocalItemTemplate(id,LocalItemKind.Stackable,id==10319615?(ushort)121:(ushort)65,
            id==10319615?(ushort)176:(ushort)120,ushort.MaxValue,limit,0,1,ushort.MaxValue,source.Hash(path))
            {WeaponQualification=parent?LocalWeaponQualification.Unknown:LocalWeaponQualification.None};
        Require(LocalItemRules.ValidTemplate(item),"Reward acquisition template is invalid");return item;
    }

    private static void RequireChildAcquisition(string text,uint id)
    {
        switch(id)
        {
            case 490023505:
                Require(Tokens(Block(text,"action type")).SequenceEqual(new[]{"`[change to max ability]`"}),
                    "Reward child action source differs");
                Require(Section(text,"except input item").Length==0,"Reward child input exclusion must be presence-only");
                Require(Tokens(Block(text,"action usable place")).SequenceEqual(new[]{"`[village]`","`[seria room]`","`[dont use assult]`"}),
                    "Reward child source action locations differ");
                Require(Tokens(Block(text,"string data")).Length==1 && Quoted(Block(text,"string data")).Length>0,
                    "Reward child source string is invalid");
                break;
            case 490023508:
                Require(Scalar(text,"price")==0 && Tokens(Block(text,"action type")).SequenceEqual(new[]{"`[transformation mythology]`","283"}),
                    "Reward child action or price source differs");
                Require(Section(text,"except input item").Length==0,"Reward child input exclusion must be presence-only");
                Require(Tokens(Block(text,"action usable place")).SequenceEqual(new[]{"`[seria room]`","`[village]`"}),
                    "Reward child source action locations differ");
                Require(Quoted(Section(text,"additional effect ani")).Equals("equipment/character/Effect/100Lv_mythology.ani",StringComparison.Ordinal),
                    "Reward child source animation differs");
                string transformations=Block(text,"transformation mythology info");
                string[] inputs=Blocks(transformations,"transformation input"),outputs=Blocks(transformations,"transformation output");
                Require(inputs.Length==6 && outputs.Length==6,"Reward child transformation source table is incomplete");
                Require(Tokens(WithoutBlocks(WithoutBlocks(transformations,"transformation input"),"transformation output")).Length==0,
                    "Reward child transformation source contains an unsupported field");
                for(int at=0;at<inputs.Length;at++)
                {
                    uint[] input=Integers(inputs[at]),output=Integers(outputs[at]);
                    Require(input.Length is >0 and <=64 && input.All(value=>value>0) && input.Distinct().Count()==input.Length
                        && output.Length is >0 and <=128 && output.Length%2==0,
                        "Reward child transformation source row is invalid");
                    Require(output.Chunk(2).All(pair=>pair[0]>0 && pair[1]==100)
                        && output.Chunk(2).Select(pair=>pair[0]).Distinct().Count()==output.Length/2,
                        "Reward child transformation source outputs differ");
                }
                break;
            case 10319615:
                // This is a purchase cost of the child material, not a cost of consuming the parent box.
                Require(Integers(Block(text,"need material")).SequenceEqual(new[]{490023247u,1u}),
                    "Reward material acquisition source cost differs");
                break;
        }
    }
    private static string ItemPath(uint id)=>id==10319615?"stackable/10319001/10319615.stk"
        :"stackable/490023001/chn_"+id.ToString(CultureInfo.InvariantCulture)+".stk";
    private static void KnownTags(string text,IEnumerable<string> tags)
    {
        var allowed=tags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var blocks=new HashSet<string>(["usable job","icon marks","booster info","etc","purchase limit","need material","item category",
            "string data","action type","action usable place","transformation mythology info","transformation input","transformation output"],
            StringComparer.OrdinalIgnoreCase);
        var scope=new Stack<string>();
        foreach(var match in Matches(text,@"^[ \t]*\[(/?[^\]\r\n]+)\]([^\r\n]*)$"))
        {
            string tag=match.Groups[1].Value;
            Require(string.IsNullOrWhiteSpace(match.Groups[2].Value) && allowed.Contains(match.Groups[1].Value.TrimStart('/')),
                "Reward resource contains an unsupported acquisition, core or detail field");
            if(tag.StartsWith('/'))
            {
                Require(scope.Count>0 && string.Equals(scope.Pop(),tag[1..],StringComparison.OrdinalIgnoreCase),
                    "Reward resource block scopes are unmatched");continue;
            }
            string? expected=tag.ToLowerInvariant() switch
                {"etc"=>"booster info","transformation input" or "transformation output"=>"transformation mythology info",_=>null};
            Require(expected is null?scope.Count==0:scope.Count==1 && string.Equals(scope.Peek(),expected,StringComparison.OrdinalIgnoreCase),
                "Reward resource field is in an unsupported scope");
            if(blocks.Contains(tag))scope.Push(tag);
        }
        Require(scope.Count==0,"Reward resource contains an incomplete block scope");
    }
    private static uint Scalar(string text,string tag)=>One(Section(text,tag));
    private static uint One(string value)=>uint.TryParse(value.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out uint number)
        ?number:throw new InvalidDataException("Reward field must be one unsigned integer");
    private static uint[] Integers(string text)=>Tokens(text).Select(One).ToArray();
    private static string[] Tokens(string text)=>Matches(text,@"`[^`]*`|[^\s]+").Select(match=>match.Value).ToArray();
    private static string Quoted(string text)
    {string[] tokens=Tokens(text);Require(tokens.Length==1 && tokens[0].StartsWith('`') && tokens[0].EndsWith('`'),"Invalid reward string");return tokens[0][1..^1];}
    private static int HeaderCount(string text,string tag)=>Matches(text,@"^[ \t]*\["+Regex.Escape(tag)+@"\][ \t]*(?:\n|\z)").Length;
    private static string Section(string text,string tag,bool optional=false)
    {
        var headers=Matches(text,@"^[ \t]*\["+Regex.Escape(tag)+@"\][ \t]*(?:\n|\z)");
        Require(headers.Length==(optional && headers.Length==0?0:1),"Missing or ambiguous reward field: "+tag);
        if(headers.Length==0)return "";
        int at=headers[0].Index+headers[0].Length;var end=Match(text[at..],@"^[ \t]*\[");
        return (end.Success?text.Substring(at,end.Index):text[at..]).Trim();
    }
    private static string Block(string text,string tag)
    {string[] values=Blocks(text,tag);Require(values.Length==1,"Missing or ambiguous reward block: "+tag);return values[0];}
    private static string[] Blocks(string text,string tag)
    {
        var matches=Matches(text,BlockExpression(tag));
        Require(HeaderCount(text,tag)==HeaderCount(text,"/"+tag) && matches.Length==HeaderCount(text,tag),
            "Reward block boundary differs: "+tag);
        return matches.Select(match=>match.Groups[1].Value).ToArray();
    }
    private static string BlockExpression(string tag)=>@"^[ \t]*\["+Regex.Escape(tag)+@"\][ \t]*\n(.*?)^[ \t]*\[/"+Regex.Escape(tag)+@"\][ \t]*(?=\n|\z)";
    private static string WithoutBlocks(string text,string tag)
    {foreach(var match in Matches(text,BlockExpression(tag)).Reverse())text=text.Remove(match.Index,match.Length);return text;}
    private static string Path(string path)
    {
        path=path.Replace('\\','/').ToLowerInvariant();
        Require(path.Length is >0 and <=512 && !path.StartsWith('/') && !path.Contains(':') && !path.Any(char.IsControl)
            && path.Split('/').All(part=>part.Length>0 && part is not "." and not ".."),"Invalid reward source path");return path;
    }
    private static Match Match(string text,string expression)=>Regex.Match(text,expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));
    private static Match[] Matches(string text,string expression)=>Regex.Matches(text,expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1)).Cast<Match>().ToArray();
    private static void Require(bool condition,string message){if(!condition)throw new InvalidDataException(message);}

    // Temporary startup owner: six legacy members or seven boxes and six 110CN rewards, at most one Mi characters.
    // Successful/null preparation drops all borrowed input references; gameplay reads only the immutable definition.
    private sealed class Source(PvfResourceProvider? provider,IReadOnlyDictionary<string,string>? texts,
        IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>>? indices)
    {
        private IReadOnlyDictionary<long,string>? _index;
        private readonly Dictionary<string,string> _texts=new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string,ResourceProbe> _probes=new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string,string> _identity=new(StringComparer.Ordinal);
        private int _characters;
        private LocalPvfItemTemplates? _items;
        public LocalItemTemplate Client110Reward(uint id,uint count,string text,string path)
        {
            if(!IsClient110 || provider is null)throw new InvalidDataException("Missing 110CN Fate item provider");
            _items??=new LocalPvfItemTemplates(provider);
            var template=_items.Get(id)??throw new InvalidDataException($"Missing 110CN Fate exchange reward {id}");
            string expectedType=id switch
            {
                10336286=>"`[town and dungeon]` 0",
                10345004=>"`[material]` 1",
                10327281 or 10327282 or 10334795 or 10344910=>"`[material]` 0",
                _=>throw new InvalidDataException("Unreviewed 110CN Fate exchange reward")
            };
            Require(template.TemplateId==id && template.ResourceHash==Hash(path) && !template.InitialSealed
                && !template.FatigueTimeMonthlyDeletion && count>0 && count<=LocalItemRules.StackCapacity(template)
                && Section(text,"stackable type")==expectedType && Section(text,"attach type")=="`[trade]`"
                && Tokens(Block(text,"usable job")).SequenceEqual(new[]{"`[all]`"}) && Scalar(text,"minimum level")==1,
                $"110CN Fate exchange reward {id} has an unsupported type, count, ownership or qualification");
            return template;
        }
        public bool IsClient110=>provider?.BudgetPolicy.IsClient110==true;
        public ImmutableArray<ResourceProbe> Probes=>_probes.Values.OrderBy(probe=>probe.Path,StringComparer.Ordinal).ToImmutableArray();
        public string ResolveText(uint id,string expected)
        {
            _index??=provider is null?indices!.TryGetValue("stackable",out var found)?found:throw new InvalidDataException("Synthetic reward stackable index missing")
                :provider.ReadIndex("stackable",Budget).Entries;
            Require(_index.TryGetValue(id,out string? raw),"Reward source identity is missing");
            string path=Path(raw!);Require(path==expected,"Reward identity maps to an unreviewed member");
            _identity["stackable:"+id.ToString(CultureInfo.InvariantCulture)]=path;return Text(path);
        }
        private string Text(string path)
        {
            if(_texts.TryGetValue(path,out string? cached))return cached;
            string text=provider is null?texts!.TryGetValue(path,out var found)?found:throw new InvalidDataException("Synthetic reward resource missing")
                :provider.ReadText(path,Budget);
            text=text.Replace("\r","");
            Require(text.Length<=Budget && _texts.Count<(IsClient110?13:6) && checked(_characters+text.Length)<=Budget,"Reward startup text working set exceeds its bound");
            _characters+=text.Length;_texts.Add(path,text);
            var probe=provider is null?new ResourceProbe("synthetic",texts!.Count,path,Encoding.UTF8.GetByteCount(text),
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))):provider.Probe(path);
            _probes.Add(path,probe);_identity[path]=probe.Sha256;return text;
        }
        public string Hash(string path)=>_probes[path].Sha256;
        public void Semantic(uint source,string value)=>_identity["use:"+source.ToString(CultureInfo.InvariantCulture)]=value;
        public string RuleHash()
        {
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(Encoding.UTF8.GetBytes("FateRewardBoxUse:v1:ArchivedEventReactivated:ordinary-zero-core-detail:no-instance-expiration:no-additional-use-cost:child-actions-unavailable\n"));
            foreach(var pair in _identity.OrderBy(pair=>pair.Key,StringComparer.Ordinal))
                hash.AppendData(Encoding.UTF8.GetBytes(pair.Key+"\0"+pair.Value+"\n"));
            return Convert.ToHexString(hash.GetHashAndReset());
        }
    }
}
