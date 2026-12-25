using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Startup preparation of complete talisman/rune rewards and native random-box resource tables.</summary>
public sealed class LocalRuneGiftCatalog
{
    private const int MaximumProducts=32768,MaximumSources=32768;
    private readonly object _gate=new();
    private readonly CommerceResourceTexts _resources;
    private ImmutableDictionary<uint,LocalGiftSpecialProduct> _products=ImmutableDictionary<uint,LocalGiftSpecialProduct>.Empty;
    private ImmutableDictionary<uint,LocalRuneRandomBoxDefinition> _boxes=ImmutableDictionary<uint,LocalRuneRandomBoxDefinition>.Empty;
    private ImmutableDictionary<uint,string> _unavailable=ImmutableDictionary<uint,string>.Empty;
    private ImmutableArray<LocalRuneGiftCandidate> _candidates;
    private ImmutableArray<LocalRuneGiftCandidate> _stoneCandidates;
    private ImmutableDictionary<(byte Group,uint Index),RandomRule>? _rules;
    private sealed record RandomRule(uint OwnClassChance,ImmutableArray<LocalRuneRarityWeight> Rarities);
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter",
        "at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader","archer"];
    private static readonly HashSet<string> ProductFields=new(StringComparer.Ordinal)
    {
        "name","basic explain","detail explain","flavor text","add talisman basic explain","add talisman detail explain",
        "buff basic explain","buff detail explain","add talisman buff basic explain","add talisman buff detail explain",
        "grade","rarity","usable job","/usable job","attach type","minimum level","price","value","creation rate",
        "icon","field image","equipment type","move wav","weight","item group name","cool time",
        "useable growtype","/useable growtype","rune skillIndex","impossible contents","/impossible contents",
        "item category","/item category","talisman group","skill data up","/skill data up",
        "add talisman option","/add talisman option","buff option","/buff option"
    };
    private static readonly HashSet<string> SourceFields=new(StringComparer.Ordinal)
    {
        "name","explain","explain detail","flavor text","grade","rarity","usable job","/usable job","attach type",
        "minimum level","stack limit","stackable type","icon","icon mark","field image","move wav","weight","price","value",
        "cool time","cooltime group","action type","/action type","action usable place","/action usable place",
        "expiration date","usable period","daily delete item","weekly delete item","fatiguetime monthly delete",
        "item category","/item category","need material","/need material","daily purchase limit","purchase limit","/purchase limit"
    };
    public LocalRuneGiftCatalog(PvfResourceProvider provider):this(new CommerceResourceTexts(provider)) { }
    internal LocalRuneGiftCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public IReadOnlyDictionary<uint,string> Unavailable=>_unavailable;
    public LocalRuneRandomBoxDefinition? GetRandomBox(uint id)=>_boxes.GetValueOrDefault(id);
    public LocalGiftSpecialProduct? GetProduct(uint id)=>_products.GetValueOrDefault(id);

    internal ImmutableArray<LocalRuneGiftCandidate> PrepareSynthesisCandidates()=>PrepareSynthesisCandidates(_resources.BudgetPolicy.IsClient110);
    internal ImmutableArray<LocalRuneGiftCandidate> PrepareSynthesisCandidates(bool isClient110)
    {
        lock(_gate)
        {
            var products=_products.ToBuilder();PrepareCandidates(products,isClient110);PrepareStoneCandidates(products,isClient110);
            _products=products.ToImmutable();return _candidates.AddRange(_stoneCandidates);
        }
    }

    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_gate)
        {
            var boxes=_boxes.ToBuilder();var products=_products.ToBuilder();var unavailable=_unavailable.ToBuilder();
            foreach(uint id in roots.Distinct())
            {
                if(boxes.ContainsKey(id)||products.ContainsKey(id)||unavailable.ContainsKey(id))continue;
                if(boxes.Count+unavailable.Count>=MaximumSources)throw new InvalidDataException("Rune source preparation exceeds its template budget");
                try
                {
                    string? equipment=_resources.TryResolve("equipment",id);
                    if(equipment is not null)
                    {
                        string text=_resources.Text(equipment);
                        if(new GiftResourceScript(text).Section("equipment type")!="`[talisman]` 16")continue;
                        if(products.Count>=MaximumProducts)throw new InvalidDataException("Rune product preparation exceeds its template budget");
                        products[id]=ParseProduct(id,text,_resources.Hash(equipment));continue;
                    }
                    string? path=_resources.TryResolve("stackable",id);if(path is null)continue;
                    string sourceText=_resources.Text(path);var script=new GiftResourceScript(sourceText);
                    if(script.Fields.Any(field=>field.Name=="stackable type"&&field.Value=="`[rune]` 0"))
                    {
                        if(products.Count>=MaximumProducts)throw new InvalidDataException("Rune product preparation exceeds its template budget");
                        products[id]=LocalRuneStoneResources.ParseProduct(id,sourceText,_resources.Hash(path));continue;
                    }
                    if(!RequireSourceMetadata(script,id))continue;
                    uint[] action=Action(script);byte group=checked((byte)action[0]);uint index=action[1];
                    _rules??=ParseRules(_resources.Text("etc/runesystem.etc"),_resources.BudgetPolicy.IsClient110);
                    if(!_rules.TryGetValue((group,index),out var rule))throw new InvalidDataException("Rune random box has no complete native probability rule");
                    if(group==0)PrepareStoneCandidates(products,_resources.BudgetPolicy.IsClient110);else PrepareCandidates(products,_resources.BudgetPolicy.IsClient110);
                    var candidates=(group==0?_stoneCandidates:_candidates).Where(candidate=>candidate.Group==group).ToImmutableArray();
                    if(candidates.IsEmpty||rule.Rarities.Any(r=>!candidates.Any(c=>c.Rarity==r.Rarity)))
                        throw new InvalidDataException("Rune random box has an incomplete rarity candidate pool");
                    var source=LocalPvfGiftItemTemplates.Parse(id,false,sourceText,_resources.Hash(path));
                    boxes[id]=new(source,group,index,rule.OwnClassChance,rule.Rarities,candidates);
                }
                catch(InvalidDataException error){unavailable[id]=error.Message;}
            }
            _boxes=boxes.ToImmutable();_products=products.ToImmutable();_unavailable=unavailable.ToImmutable();return _boxes.Count;
        }
    }

    private void PrepareStoneCandidates(ImmutableDictionary<uint,LocalGiftSpecialProduct>.Builder products,bool isClient110=false)
    {
        if(!_stoneCandidates.IsDefault)
        {foreach(var candidate in _stoneCandidates)products[candidate.TemplateId]=candidate.Product;return;}
        var rows=new GiftResourceScript(_resources.Text("etc/runebook.etc")).Fields;
        var result=ImmutableArray.CreateBuilder<LocalRuneGiftCandidate>();var seen=new HashSet<uint>();
        var professions=new HashSet<(int Job,uint Grow,uint Skill)>();
        for(int at=0;at<rows.Count;at++)
        {
            var row=rows[at];if(row.Name!="rune skill info")continue;
            if(at+1>=rows.Count||rows[at+1].Name!="/rune skill info"||rows[at+1].Value.Length!=0)
                throw new InvalidDataException("Rune book stone row is not closed");
            var match=Regex.Match(row.Value,@"^`\[([^\]]+)\]`\s+(\d+)\s+(\d+)\s+(.+)$",RegexOptions.CultureInvariant);
            if(!match.Success)throw new InvalidDataException("Rune book stone row grammar is invalid");
            string jobLabel=match.Groups[1].Value;
            int job=Array.IndexOf(Jobs,jobLabel);uint grow=Unsigned(match.Groups[2].Value),skill=Unsigned(match.Groups[3].Value);
            uint[] ids=GiftResourceScript.Integers(match.Groups[4].Value);
            if(job<0||grow>5||(job is 9 or 10?grow!=0:grow==0)||skill is 0 or >ushort.MaxValue||ids.Length!=20
                ||!professions.Add((job,grow,skill)))
                throw new InvalidDataException("Rune book stone profession, skill or candidate count is invalid or duplicated");
            var combinations=new HashSet<(byte Camp,byte Rarity)>();
            foreach(uint id in ids)
            {
                if(!seen.Add(id)||result.Count>=MaximumProducts)
                    throw new InvalidDataException("Rune book stone candidates are repeated or exceed their budget");
                LocalGiftSpecialProduct product;
                if(!products.TryGetValue(id,out product!))
                {
                    try
                    {
                        string path=_resources.Resolve("stackable",id);product=LocalRuneStoneResources.ParseProduct(id,_resources.Text(path),_resources.Hash(path));
                    }
                    catch(InvalidDataException) when(isClient110){continue;}
                }
                var facts=product.Template.RuneStone;
                if(facts is null||facts.Job!=job||facts.GrowTypes!=(1<<checked((int)grow))||facts.SkillIndex!=skill
                    ||!combinations.Add((facts.Camp,facts.Rarity)))
                {
                    if(isClient110)continue;
                    throw new InvalidDataException("Rune book stone candidate does not match its frozen profession, skill, camp and rarity");
                }
                result.Add(new(id,facts.Job,(byte)grow,facts.Rarity,0,facts.SkillIndex,product));
            }
        }
        if(result.Count==0)throw new InvalidDataException("Rune book has no complete stone candidates");
        if(products.Keys.Concat(seen).Distinct().Count()>MaximumProducts)
            throw new InvalidDataException("Rune product preparation exceeds its template budget");
        // A failed dependency invalidates the entire pool; no candidate is dropped or reweighted.
        _stoneCandidates=result.ToImmutable();foreach(var candidate in _stoneCandidates)products[candidate.TemplateId]=candidate.Product;
    }

    private void PrepareCandidates(ImmutableDictionary<uint,LocalGiftSpecialProduct>.Builder products,bool isClient110=false)
    {
        if(!_candidates.IsDefault)
        {foreach(var candidate in _candidates)products[candidate.TemplateId]=candidate.Product;return;}
        var rows=new GiftResourceScript(_resources.Text("etc/runebook.etc")).Fields;
        var result=ImmutableArray.CreateBuilder<LocalRuneGiftCandidate>();var seen=new HashSet<uint>();
        for(int at=0;at<rows.Count;at++)
        {
            var row=rows[at];if(row.Name!="talisman skill info")continue;
            if(at+1>=rows.Count||rows[at+1].Name!="/talisman skill info"||rows[at+1].Value.Length!=0)
                throw new InvalidDataException("Rune book talisman row is not closed");
            var match=Regex.Match(row.Value,@"^`\[([^\]]+)\]`\s+(\d+)\s+(\d+)\s+(.+)$",RegexOptions.CultureInvariant);
            if(!match.Success)throw new InvalidDataException("Rune book talisman row grammar is invalid");
            string jobLabel=match.Groups[1].Value;
            int job=Array.IndexOf(Jobs,jobLabel);uint grow=Unsigned(match.Groups[2].Value),skill=Unsigned(match.Groups[3].Value);
            uint[] ids=GiftResourceScript.Integers(match.Groups[4].Value);
            if(job<0||grow>5||skill==0||ids.Length is not (2 or 4))throw new InvalidDataException("Rune book talisman profession or candidate count is invalid");
            foreach(uint id in ids)
            {
                if(!seen.Add(id)||result.Count>=MaximumProducts)throw new InvalidDataException("Rune book talisman candidates are repeated or exceed their budget");
                LocalGiftSpecialProduct product;
                if(!products.TryGetValue(id,out product!))
                {
                    try
                    {
                        string path=_resources.Resolve("equipment",id);product=ParseProduct(id,_resources.Text(path),_resources.Hash(path));
                    }
                    catch(InvalidDataException) when(isClient110){continue;}
                }
                var facts=product.Template.Rune!;
                if(facts.Job!=job||facts.GrowType!=grow||facts.SkillIndex!=skill)
                {
                    if(isClient110)continue;
                    throw new InvalidDataException("Rune book candidate does not match its frozen equipment profession and skill");
                }
                result.Add(new(id,facts.Job,facts.GrowType,facts.Rarity,facts.Group,facts.SkillIndex,product));
            }
        }
        if(result.Count==0)throw new InvalidDataException("Rune book has no complete talisman candidates");
        // Publish the entire pool only after every dependency was verified; never silently drop a failed candidate.
        if(products.Keys.Concat(seen).Distinct().Count()>MaximumProducts)
            throw new InvalidDataException("Rune product preparation exceeds its template budget");
        _candidates=result.ToImmutable();foreach(var candidate in _candidates)products[candidate.TemplateId]=candidate.Product;
    }

    public static LocalGiftSpecialProduct ParseProduct(uint id,string definition,string hash)
    {
        var script=new GiftResourceScript(definition);
        if(script.Fields.FirstOrDefault(field=>!ProductFields.Contains(field.Name)) is {} unknown)
            throw new InvalidDataException("Rune totem requires unsupported instance or resource metadata: "+unknown.Name);
        foreach(var duplicate in script.Fields.GroupBy(field=>field.Name,StringComparer.Ordinal))
            if(duplicate.Count()>1&&duplicate.Key is not ("skill data up" or "/skill data up" or "buff option" or "/buff option"))
                throw new InvalidDataException("Rune totem has duplicated resource metadata: "+duplicate.Key);
        var scopes=new Stack<string>();
        foreach(var field in script.Fields)
        {
            if(field.Name.StartsWith('/'))
            {
                if(scopes.Count==0||scopes.Pop()!=field.Name[1..]||field.Value.Length!=0)
                    throw new InvalidDataException("Rune totem resource block is unbalanced");
            }
            else if(field.Name is "usable job" or "useable growtype" or "impossible contents" or "item category"
                or "skill data up" or "buff option" or "add talisman option")scopes.Push(field.Name);
        }
        if(scopes.Count!=0)throw new InvalidDataException("Rune totem resource block is unclosed");
        if(script.Section("equipment type")!="`[talisman]` 16"||script.Section("attach type")!="`[trade]`")
            throw new InvalidDataException("Rune totem requires native talisman subtype16 and the complete permanent trade state");
        foreach(string block in new[]{"usable job","useable growtype"})RequireBlock(script,block,true);
        var job=Regex.Match(script.Section("usable job"),@"^`\[([^\]]+)\]`$",RegexOptions.CultureInvariant);
        int jobIndex=job.Success?Array.IndexOf(Jobs,job.Groups[1].Value):-1;
        uint grow=Unsigned(script.Section("useable growtype")),rarity=Unsigned(script.Section("rarity"));
        uint skill=Unsigned(script.Section("rune skillIndex")),minimum=Unsigned(script.Section("minimum level"));
        byte group=script.Section("talisman group") switch {""=>1,"`exile`"=>2,_=>throw new InvalidDataException("Rune totem regional group is unsupported")};
        if(jobIndex<0||grow>5||(jobIndex is 9 or 10?grow!=0:grow==0)||rarity is not (2 or 3)||skill is 0 or >ushort.MaxValue
            ||minimum!=(group==1?95u:100u))throw new InvalidDataException("Rune totem profession, rarity, skill or level is invalid");
        foreach(string field in new[]{"price","value","weight","creation rate"})
            if(script.Section(field) is {Length:>0} value&&Unsigned(value)!=0)throw new InvalidDataException("Rune totem acquisition baseline is unsupported: "+field);
        var facts=new LocalRuneTemplate((byte)jobIndex,(byte)grow,(byte)rarity,group,skill);
        ushort usableJobs=jobIndex<16?(ushort)(1<<jobIndex):ushort.MaxValue;
        var template=new LocalSpecialTemplate(id,LocalSpecialItemKind.RuneTotem,34,0,(byte)minimum,usableJobs,hash){Rune=facts};
        if(!LocalSpecialAssetsRules.ValidTemplate(template))throw new InvalidDataException("Rune totem complete special template is invalid");
        return new(template,ImmutableDictionary<byte,ushort>.Empty,0,0,1);
    }

    internal static bool RequireSourceMetadata(GiftResourceScript script,uint sourceId=0)
    {
        if(!script.Fields.Any(field=>field.Name=="action type"&&field.Value.StartsWith("`[rune random box]`",StringComparison.Ordinal)))return false;
        if(script.Section("stackable type")!="`[legacy]` 0")return false;
        _=Action(script);
        if(script.Fields.FirstOrDefault(field=>!SourceFields.Contains(field.Name)) is {} unknown)
            throw new InvalidDataException("Rune random source has unsupported acquisition metadata: "+unknown.Name);
        foreach(var group in script.Fields.GroupBy(field=>field.Name,StringComparer.Ordinal))
            if(group.Count()!=1)throw new InvalidDataException("Rune random source has duplicated metadata: "+group.Key);
        foreach(string block in new[]{"action type","usable job"})RequireBlock(script,block,true);
        foreach(string block in new[]{"action usable place","item category","need material","purchase limit"})RequireBlock(script,block,false);
        foreach(string field in new[]{"grade","rarity","minimum level","cool time","cooltime group","weight","price","value","stack limit"})
            if(script.Section(field) is {Length:>0} value)_=Unsigned(value);
        if(script.Section("minimum level") is "" or "0"||script.Section("attach type") is not ("`[trade]`" or "`[account]`"))
            throw new InvalidDataException("Rune random source has unsupported level or attachment metadata");
        // Reuse the ordinary job grammar; this does not create an instance or execute a draw.
        _=LocalPvfItemTemplates.Parse(100,false,"[stackable type]\n`[material]` 0\n[usable job]\n"+LocalEvildomWarGiftCompatibility.Jobs(sourceId,script)+"\n[/usable job]\n",new string('A',64));
        string places=script.Section("action usable place");
        if(places.Length!=0&&!Regex.IsMatch(places,
            @"^(?:`\[village\]`(?:\s+`\[seria room\]`)?|`\[seria room\]`\s+`\[village\]`)$",RegexOptions.CultureInvariant))
            throw new InvalidDataException("Rune random source use place is unsupported");
        string category=script.Section("item category");if(category.Length!=0&&category!="`event`")throw new InvalidDataException("Rune random source item category is unsupported");
        if(script.Section("need material") is {Length:>0} materials)
        {
            uint[] values=GiftResourceScript.Integers(materials);
            if(values.Length%2!=0||values.Any(v=>v is 0 or >int.MaxValue)
                ||Enumerable.Range(0,values.Length/2).Select(i=>values[i*2]).Distinct().Count()!=values.Length/2)
                throw new InvalidDataException("Rune random source NPC material requirements are invalid");
        }
        if(script.Section("purchase limit").StartsWith("`character`",StringComparison.Ordinal))
        {
            // 490708141 declares a character cumulative NPC purchase. These
            // acquisition facts remain intact and are never charged on use.
            var purchase=Regex.Match(script.Section("purchase limit"),@"^`character`\s+`accumulate`\s+(\d+)$",RegexOptions.CultureInvariant);
            if(!purchase.Success||Unsigned(purchase.Groups[1].Value)==0||script.Fields.Any(field=>field.Name=="daily purchase limit")
                ||script.Section("need material").Length==0)
                throw new InvalidDataException("Rune random source character cumulative purchase metadata is invalid");
            RequireBlock(script,"purchase limit",true);RequireBlock(script,"need material",true);
        }
        else LocalPvfNpcSourcePurchaseMetadata.RequireCashAcquisition(script,allowWeekly:true);
        return true;
    }
    private static uint[] Action(GiftResourceScript script)
    {
        var match=Regex.Match(script.Section("action type"),@"^`\[rune random box\]`\s+([012])\s+(\d+)$",RegexOptions.CultureInvariant);
        if(!match.Success)throw new InvalidDataException("Rune random source requires exactly two supported action parameters");
        return [Unsigned(match.Groups[1].Value),Unsigned(match.Groups[2].Value)];
    }
    private static ImmutableDictionary<(byte Group,uint Index),RandomRule> ParseRules(string text,bool isClient110=false)
    {
        var rows=new GiftResourceScript(text).Fields;var result=ImmutableDictionary.CreateBuilder<(byte,uint),RandomRule>();
        for(int at=0;at<rows.Count;at++)
        {
            if(rows[at].Name!="random choose info")continue;
            if(at+1>=rows.Count||rows[at+1].Name!="/random choose info"||rows[at+1].Value.Length!=0)
                throw new InvalidDataException("Rune random probability rule is not closed");
            uint[] values=GiftResourceScript.Integers(rows[at].Value);
            if(values.Length<5||values.Length%2!=1||values[0]>2||values[1]>int.MaxValue||values[2]>10000)
                throw new InvalidDataException("Rune random probability rule grammar is invalid");
            var rarity=ImmutableArray.CreateBuilder<LocalRuneRarityWeight>();
            for(int i=3;i<values.Length;i+=2)
            {
                if(values[i]>3||values[i+1] is 0 or >10000||rarity.Any(row=>row.Rarity==values[i]))
                    throw new InvalidDataException("Rune random rarity probability is invalid or duplicated");
                rarity.Add(new((byte)values[i],values[i+1]));
            }
            long totalWeight=rarity.Sum(row=>(long)row.Weight);
            // 110CN 原版 etc/runesystem.etc 第 118 行 (0, 12) 为三等分 3333+3333+3333=9999，需按原表放行。
            bool validTotal=totalWeight==10000||(isClient110&&totalWeight==9999);
            if(!validTotal||!result.TryAdd(((byte)values[0],values[1]),new(values[2],rarity.ToImmutable())))
                throw new InvalidDataException("Rune random probability rule is incomplete or duplicated");
        }
        return result.ToImmutable();
    }
    private static uint Unsigned(string value)=>uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint number)&&number<=int.MaxValue
        ?number:throw new InvalidDataException("Rune resource integer is outside its native signed-I32 range");
    private static void RequireBlock(GiftResourceScript script,string name,bool required)
    {
        var fields=script.Fields.ToArray();int start=Array.FindIndex(fields,f=>f.Name==name),end=Array.FindIndex(fields,f=>f.Name=="/"+name);
        if(start<0&&end<0&&!required)return;
        if(start<0||end!=start+1||fields[end].Value.Length!=0)throw new InvalidDataException("Rune resource block is missing or unclosed: "+name);
    }
}
