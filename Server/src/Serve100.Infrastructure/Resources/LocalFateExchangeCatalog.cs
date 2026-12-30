using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Startup-only acquisition facts for the seven reviewed event4171 exchange products.</summary>
public sealed class LocalFateExchangeCatalog : ILocalFateExchangeCatalog
{
    private const int Budget=1024*1024;
    private const string Expiration="2030-11-11 06:00:00";
    private readonly object _gate=new();
    private PvfResourceProvider? _provider;
    private LocalFateDefinition? _fate;
    private IReadOnlyDictionary<string,string>? _texts;
    private IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>>? _indices;
    private bool _prepared;
    private LocalFateExchangeDefinition? _definition;
    private ImmutableArray<ResourceProbe> _probes=[];

    // Borrow the already-open provider and already-prepared Fate snapshot. This catalog never owns the archive.
    public LocalFateExchangeCatalog(PvfResourceProvider resources,LocalFateDefinition? fate)
    {_provider=resources??throw new ArgumentNullException(nameof(resources));_fate=fate;}
    internal LocalFateExchangeCatalog(IReadOnlyDictionary<string,string> texts,
        IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices,LocalFateDefinition? fate)
    {_texts=texts;_indices=indices;_fate=fate;}
    public LocalFateExchangeDefinition? Definition { get {lock(_gate)return _definition;} }
    public ImmutableArray<ResourceProbe> ResourceProbes { get {lock(_gate)return _probes;} }
    public int Prepare(LocalFateDefinition? fate)
    {lock(_gate){if(!_prepared)_fate=fate;return Prepare();}}
    public int Prepare()
    {
        lock(_gate)
        {
            if(_prepared)return _definition is null?0:1;
            if(_fate is null){ReleaseInputs();_prepared=true;return 0;}
            var source=new Source(_provider,_texts,_indices);
            var definition=Read(source,_fate);
            LocalFateExchangeRules.ValidateDefinition(definition);
            _definition=definition;_probes=source.Probes;
            ReleaseInputs();_prepared=true;return 1;
        }
    }
    private void ReleaseInputs(){_provider=null;_fate=null;_texts=null;_indices=null;}

    private static LocalFateExchangeDefinition Read(Source source,LocalFateDefinition fate)
    {
        Require(fate.EventId==4171 && fate.ArchivedEventReactivated && fate.Town.EntryNpc==400001285
            && fate.Town.CampNpc==400001286 && fate.Town.Seria is {Town:38,Area:1} && fate.Town.Camp is {Town:135,Area:0},
            "Exchange requires the prepared source event and town route");
        var shops=ImmutableArray.Create(new LocalFateExchangeShop(400001285,400000197,38,1),
            new LocalFateExchangeShop(400001286,400000199,135,0));
        foreach(var shop in shops)
        {
            string npc=source.ResolveText("npc",shop.Npc,NpcPath(shop.Npc));
            string role=Block(npc,"role");
            string expected=shop.Npc==400001285?"`[enter town]` 400001286 `[item shop]` 400000197"
                :"`[exit town]` 0 `[item shop]` 400000199 `[decisions unto destiny storybook open]` 0";
            Require(Tokens(role).SequenceEqual(Tokens(expected)),"Activity merchant role differs from the reviewed source");
            Require(Scalar(npc,"open visible event")==4171,"Activity merchant visibility event is unsupported");
            if(shop.Npc==400001285)Require(Scalar(npc,"event id")==4171,"Activity merchant event identity differs");
            string shopText=source.ResolveText("itemshop",shop.Shop,ShopPath(shop.Shop));
            KnownTags(shopText,["NPC","type","sell info","tab","item list","message","show account common inventory item on itemshop"]);
            Require(Scalar(shopText,"NPC")==shop.Npc && Section(shopText,"type")=="`[etc shop]`",
                "Exchange shop binding or type differs");
            string sell=Block(shopText,"sell info"),tab=Block(sell,"tab");
            uint[] products=Integers(Block(tab,"item list"));
            Require(products.Length==LocalFateExchangeRules.Products.Count && products.Distinct().Count()==products.Length
                && products.Order().SequenceEqual(LocalFateExchangeRules.Products.Keys.Order()),"Exchange shop requires the complete unique product list");
            Require(Integers(Block(shopText,"show account common inventory item on itemshop")).SequenceEqual(new uint[]{490023498}),
                "Exchange shop must display the reviewed common material");
            RequirePlacement(source.ResolveText("town",shop.Town),shop.Area,shop.Npc,source.Text,source.TryText);
        }
        string materialPath=ItemPath(490023498),materialText=source.ResolveText("stackable",490023498,materialPath);
        LocalItemTemplate material=Item(source,490023498,materialText,materialPath,common:true);
        Require(fate.StageBoxes.Count==5 && fate.StageBoxes.Values.All(box=>box.Reward==material),
            "Exchange material differs from the already-frozen phase box template");
        var offers=ImmutableDictionary.CreateBuilder<uint,LocalFateExchangeOffer>();
        bool client110Boxes=source.IsClient110 && LocalFateRewardBoxCatalog.HasClient110Boxes(
            source.ResolveText("stackable",490023504,ItemPath(490023504)));
        foreach(var pair in LocalFateExchangeRules.Products.OrderBy(pair=>pair.Key))
        {
            string path=ItemPath(pair.Key),text=source.ResolveText("stackable",pair.Key,path);
            LocalItemTemplate product=Item(source,pair.Key,text,path,common:false,client110Boxes:client110Boxes);
            if(source.IsClient110 && (client110Boxes || LocalFateRewardBoxRules.Products.ContainsKey(pair.Key)))
                LocalFateRewardBoxCatalog.RequirePool(text,pair.Key,client110Boxes);
            uint[] cost=Integers(Block(text,"need material"));
            Require(cost.Length==2 && cost[0]==material.TemplateId && cost[1]==pair.Value.Cost,
                "Exchange product has a different material cost");
            string[] limit=Tokens(Block(text,"purchase limit"));
            string period=pair.Value.Period switch {0=>"`accumulate`",1=>"`daily`",2=>"`weekly`",_=>throw new InvalidDataException("Unknown exchange period")};
            Require(limit.SequenceEqual(new[]{"`account`",period,"1"}),"Exchange product lacks its reviewed account maximum and period");
            offers.Add(pair.Key,new(product,material,cost[1],pair.Value.Period,Expiration));
        }
        return new(shops,offers.ToImmutable(),source.RuleHash(),ArchivedEventReactivated:true);
    }

    private static LocalItemTemplate Item(Source source,uint id,string text,string path,bool common,bool client110Boxes=false)
    {
        if(source.IsClient110)LocalFateCatalog.ValidateClient110IconMarks(text);
        string[] commonTags=["name","explain","flavor text","grade","rarity","usable job","attach type","minimum level",
            "icon",source.IsClient110?"icon marks":"icon mark","stackable type","move wav","expiration date","item category","stack limit","weight","field image"];
        string[] acquisitionTags=common?["stack in account common item inventory"]
            :client110Boxes?["booster info","etc","hide booster info"]
            :id switch
            {
                490023504 or 490023506 or 490023507=>["booster info","etc","hide booster info","action usable place"],
                490023510 or 490023514=>["booster selection num","booster select category","etc","stackable","hide booster info",
                    "default select auto job and growType","booster category num"],
                490023509=>["equipment amplify reinforcement ticket","action usable place","hide booster info"],
                490023515=>["action type","action expiration info","action usable place"],
                _=>throw new InvalidDataException("Unreviewed exchange acquisition type")
            };
        if(!client110Boxes && id==490023514)acquisitionTags=[..acquisitionTags,"booster category name","action usable place"];
        KnownTags(text,commonTags.Concat(acquisitionTags).Concat(common?Array.Empty<string>():new[]{"purchase limit","need material"}));
        string expectedType=common?"`[material]` 0":client110Boxes?"`[booster]` 0":id switch
        {490023504 or 490023506 or 490023507=>"`[booster]` 0",490023510 or 490023514=>"`[booster selection]` 0",
            490023509=>"`[etc]` 1",490023515=>"`[waste]` 0",_=>""};
        Require(Section(text,"stackable type")==expectedType && Section(text,"attach type")=="`[account]`"
            && Block(text,"usable job").Trim()=="`[all]`" && Scalar(text,"minimum level")==1,
            "Exchange acquisition type, ownership or qualification differs");
        string sourceExpiration=Section(text,"expiration date",optional:true);
        Require(sourceExpiration.Length==0||Quoted(sourceExpiration)==Expiration,"Exchange static source expiration differs");
        if(common)Require(Section(text,"stack in account common item inventory").Length==0,
            "Common inventory permission must be the native presence-only marker");
        string stack=Section(text,"stack limit",optional:true);
        Require(stack.Length>0 || !Match(text,@"^[ \t]*\[stack limit\][ \t]*(?:\n|\z)").Success,"Present exchange stack limit must contain a value");
        uint limit=stack.Length==0?uint.MaxValue:One(stack);
        Require(limit>0,"Exchange stack limit must be positive");
        // Uses exactly ActivityItem's defaults, including its existing Unknown qualification.
        // Expiry is retained above as source evidence; the explicit reopening policy creates no expiry override on saved instances.
        var item=new LocalItemTemplate(id,LocalItemKind.Stackable,common?(ushort)121:(ushort)65,common?(ushort)176:(ushort)120,
            ushort.MaxValue,common?Math.Min(limit,LocalItemRules.CommonInventoryMaximumCount):limit,0,1,ushort.MaxValue,source.Hash(path))
            {AccountCommonInventory=common};
        Require(LocalItemRules.ValidTemplate(item),"Exchange acquisition template is invalid");return item;
    }

    internal static void RequirePlacement(string town,ushort areaId,uint npc,Func<string,string> read,Func<string,string?> tryRead)
    {
        var areas=Blocks(town,"area").Where(area=>Regex.IsMatch(area,@"\A\s*"+areaId.ToString(CultureInfo.InvariantCulture)+@"\s+`",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))).ToArray();
        Require(areas.Length==1,"Activity merchant town area is absent or ambiguous");
        var header=Match(areas[0],@"\A\s*\d+\s+`([^`]+\.map)`");
        Require(header.Success,"Activity merchant area map is invalid");
        string MapPath(string raw){string value=Path(raw);return value.StartsWith("map/",StringComparison.Ordinal)
            || value.StartsWith("commonmap/",StringComparison.Ordinal) || value.StartsWith("live/",StringComparison.Ordinal)?value:"map/"+value;}
        var seen=new HashSet<string>(StringComparer.Ordinal);int merchants=0;bool hasPlacements=false;
        Visit(MapPath(header.Groups[1].Value),imported:false);
        Require(hasPlacements && merchants==1,"Activity merchant map requires one unique source NPC");
        void Visit(string path,bool imported)
        {
            Require(seen.Add(path) && seen.Count<=2,"Activity merchant map import is cyclic or exceeds its bound");
            string? map=imported?tryRead(path):read(path);
            if(map is null)
            {
                // Matched951DED ReadTravelNpcs/import resolver uses literal first,
                // then the resource (r) member; it never substitutes the (f) map.
                int split=path.LastIndexOf('/');string alternative=path[..(split+1)]+"(r)"+path[(split+1)..];
                Require(!path[(split+1)..].StartsWith("(r)",StringComparison.Ordinal),"Missing explicit resource import");
                map=read(alternative);
            }
            RequireTopLevelMapFields(map);
            string import=Section(map,"import script",optional:true);
            Require(!imported || import.Length==0,"Activity merchant dependency contains a further import");
            if(import.Length>0)Visit(MapPath(Quoted(import)),imported:true);
            foreach(string placements in Blocks(map,"NPC"))
            {
                var rows=Matches(placements,@"\G\s*(\d+)\s+`\[(?:left|right)\]`\s+-?\d+\s+-?\d+\s+-?\d+");
                int consumed=rows.Length==0?0:rows[^1].Index+rows[^1].Length;
                Require(string.IsNullOrWhiteSpace(placements[consumed..]),"Activity merchant placement has an unsupported condition");
                // The reference visits imports before the main map. A later
                // NPC block replaces the prior set rather than unioning it.
                merchants=rows.Count(row=>One(row.Groups[1].Value)==npc);hasPlacements=true;
            }
        }
    }
    private static void RequireTopLevelMapFields(string map)
    {
        var headers=Matches(map,@"^[ \t]*\[(/?[^\]\r\n]+)\][ \t]*(?:\n|\z)");
        var paired=headers.Where(header=>header.Groups[1].Value.StartsWith('/'))
            .Select(header=>header.Groups[1].Value[1..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scope=new Stack<string>();
        foreach(var header in headers)
        {
            string tag=header.Groups[1].Value;
            if(tag.StartsWith('/'))
            {
                Require(scope.Count>0 && string.Equals(scope.Pop(),tag[1..],StringComparison.OrdinalIgnoreCase),
                    "Activity merchant map has unmatched native block scopes");
                continue;
            }
            if(string.Equals(tag,"NPC",StringComparison.OrdinalIgnoreCase) || string.Equals(tag,"import script",StringComparison.OrdinalIgnoreCase))
                Require(scope.Count==0,"Activity merchant map contains a conditional NPC or nested import");
            if(paired.Contains(tag))scope.Push(tag);
        }
        Require(scope.Count==0,"Activity merchant map has an incomplete native block scope");
    }
    private static string NpcPath(uint id)=>id==400001285?"npc/400001285_overis_decisionsuntodestiny2_seria.npc"
        :"npc/400001286_overis_decisionsuntodestiny2_town.npc";
    private static string ShopPath(uint id)=>id==400000197?"itemshop/chn_decisionsuntodestiny2_00.shp":"itemshop/chn_decisionsuntodestiny2_01.shp";
    private static string ItemPath(uint id)=>"stackable/490023001/chn_"+id.ToString(CultureInfo.InvariantCulture)+".stk";
    private static void KnownTags(string text,IEnumerable<string> tags)
    {
        var allowed=tags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var match in Matches(text,@"^[ \t]*\[(/?[^\]\r\n]+)\]([^\r\n]*)$"))
            Require(string.IsNullOrWhiteSpace(match.Groups[2].Value) && allowed.Contains(match.Groups[1].Value.TrimStart('/')),
                "Exchange resource contains an unsupported acquisition or purchase field");
    }
    private static uint Scalar(string text,string tag)=>One(Section(text,tag));
    private static uint One(string value)=>uint.TryParse(value.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out uint number)
        ?number:throw new InvalidDataException("Exchange field must be one unsigned integer");
    private static uint[] Integers(string text)=>Tokens(text).Select(One).ToArray();
    private static string[] Tokens(string text)=>Matches(text,@"`[^`]*`|[^\s]+").Select(match=>match.Value).ToArray();
    private static string Quoted(string text)
    {string[] tokens=Tokens(text);Require(tokens.Length==1 && tokens[0].StartsWith('`') && tokens[0].EndsWith('`'),"Invalid exchange string");return tokens[0][1..^1];}
    private static string Section(string text,string tag,bool optional=false)
    {
        var headers=Matches(text,@"^[ \t]*\["+Regex.Escape(tag)+@"\][ \t]*(?:\n|\z)");
        Require(headers.Length==(optional && headers.Length==0?0:1),"Missing or ambiguous exchange field: "+tag);
        if(headers.Length==0)return "";
        int at=headers[0].Index+headers[0].Length;var end=Match(text[at..],@"^[ \t]*\[");
        return (end.Success?text.Substring(at,end.Index):text[at..]).Trim();
    }
    private static string Block(string text,string tag)
    {var values=Blocks(text,tag);Require(values.Length==1,"Missing or ambiguous exchange block: "+tag);return values[0];}
    private static string[] Blocks(string text,string tag)
    {
        int opens=Matches(text,@"^[ \t]*\["+Regex.Escape(tag)+@"\][ \t]*\n").Length;
        int closes=Matches(text,@"^[ \t]*\[/"+Regex.Escape(tag)+@"\][ \t]*(?:\n|\z)").Length;
        var matches=Matches(text,@"^[ \t]*\["+Regex.Escape(tag)+@"\][ \t]*\n(.*?)^[ \t]*\[/"+Regex.Escape(tag)+@"\][ \t]*(?=\n|\z)");
        Require(opens==closes && matches.Length==opens,"Exchange block boundary differs: "+tag);
        return matches.Select(match=>match.Groups[1].Value).ToArray();
    }
    private static string Path(string path)
    {
        path=path.Replace('\\','/').ToLowerInvariant();
        Require(path.Length is >0 and <=512 && !path.StartsWith('/') && !path.Contains(':') && !path.Any(char.IsControl)
            && path.Split('/').All(part=>part.Length>0 && part is not "." and not ".."),"Invalid exchange source path");return path;
    }
    private static Match Match(string text,string expression)=>Regex.Match(text,expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));
    private static Match[] Matches(string text,string expression)=>Regex.Matches(text,expression,
        RegexOptions.Multiline|RegexOptions.Singleline|RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1)).Cast<Match>().ToArray();
    private static void Require(bool condition,string message){if(!condition)throw new InvalidDataException(message);}

    // Temporary startup working set: four indices, at most thirty-two texts and four Mi characters. No gameplay closure retains it.
    private sealed class Source(PvfResourceProvider? provider,IReadOnlyDictionary<string,string>? texts,
        IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>>? indices)
    {
        private readonly Dictionary<string,IReadOnlyDictionary<long,string>> _indices=new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string,string> _texts=new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string,ResourceProbe> _probes=new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string,string> _identity=new(StringComparer.Ordinal);
        private int _characters;
        public bool IsClient110=>provider?.BudgetPolicy.IsClient110==true;
        public ImmutableArray<ResourceProbe> Probes=>_probes.Values.OrderBy(probe=>probe.Path,StringComparer.Ordinal).ToImmutableArray();
        public string ResolveText(string category,uint id,string? expected=null)
        {
            if(!_indices.TryGetValue(category,out var index))
            {
                Require(_indices.Count<4,"Exchange index working set exceeds its bound");
                index=provider is null?indices!.TryGetValue(category,out var found)?found:throw new InvalidDataException("Synthetic exchange index missing")
                    :provider.ReadIndex(category,Budget).Entries;
                _indices.Add(category,index);
            }
            Require(index.TryGetValue(id,out string? raw),"Exchange source identity is missing");
            string path=Path(raw!);
            Require(path.StartsWith(category+"/",StringComparison.Ordinal) && (expected is null || path==expected),"Exchange identity maps to an unreviewed member");
            _identity[category+":"+id.ToString(CultureInfo.InvariantCulture)]=path;return Text(path);
        }
        public string Text(string path)
        {
            path=Path(path);if(_texts.TryGetValue(path,out string? cached))return cached;
            string text=provider is null?texts!.TryGetValue(path,out var found)?found:throw new InvalidDataException("Synthetic exchange resource missing")
                :provider.ReadText(path,Budget);
            text=text.Replace("\r","");
            Require(text.Length<=Budget && _texts.Count<32 && checked(_characters+text.Length)<=4*Budget,"Exchange text working set exceeds its bound");
            _characters+=text.Length;_texts.Add(path,text);
            var probe=provider is null?new ResourceProbe("synthetic",texts!.Count,path,Encoding.UTF8.GetByteCount(text),
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))):provider.Probe(path);
            _probes.Add(path,probe);_identity[path]=probe.Sha256;return text;
        }
        public string? TryText(string path)
        {
            path=Path(path);
            if(provider is null && !texts!.ContainsKey(path))return null;
            try{return Text(path);}
            catch(FileNotFoundException error) when(string.Equals(error.FileName?.Replace('\\','/'),path,StringComparison.OrdinalIgnoreCase))
            {return null;}
        }
        public string Hash(string path)=>_probes[Path(path)].Sha256;
        public string RuleHash()
        {
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(Encoding.UTF8.GetBytes("FateExchangeAcquisition:v1:ArchivedEventReactivated\n"));
            foreach(var pair in _identity.OrderBy(pair=>pair.Key,StringComparer.Ordinal))
                hash.AppendData(Encoding.UTF8.GetBytes(pair.Key+"\0"+pair.Value+"\n"));
            return Convert.ToHexString(hash.GetHashAndReset());
        }
    }
}
