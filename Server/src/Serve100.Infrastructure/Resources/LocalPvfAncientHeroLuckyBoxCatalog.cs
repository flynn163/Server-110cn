using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Freezes the entire native lucky-box pool. No reward is dropped and no weight is normalized.</summary>
public sealed class LocalPvfAncientHeroLuckyBoxCatalog:ILocalAncientHeroLuckyBoxCatalog
{
    public const string ConfigurationPath="etc/chn_luckyboxsystem.etc";
    public const string Client110ConfigurationPath="live/else/chn/common/danjinjar/chn_newluckyboxsystem.evt";
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private ImmutableDictionary<uint,LocalAncientHeroLuckyBoxDefinition> _definitions=ImmutableDictionary<uint,LocalAncientHeroLuckyBoxDefinition>.Empty;
    private ImmutableDictionary<uint,LocalItemTemplate> _templates=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private ImmutableDictionary<uint,string> _unavailable=ImmutableDictionary<uint,string>.Empty;
    private readonly HashSet<uint> _prepared=[];
    public LocalPvfAncientHeroLuckyBoxCatalog(PvfResourceProvider provider):this(new CommerceResourceTexts(provider)){}
    internal LocalPvfAncientHeroLuckyBoxCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public LocalAncientHeroLuckyBoxDefinition? FindLuckyBox(uint template)=>_definitions.GetValueOrDefault(template);
    public IEnumerable<LocalItemTemplate> Templates=>_templates.Values;
    public IReadOnlyDictionary<uint,string> Unavailable=>_unavailable;

    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_gate)
        {
            var definitions=_definitions.ToBuilder();var templates=_templates.ToBuilder();var unavailable=_unavailable.ToBuilder();
            foreach(uint id in roots.Distinct())
            {
                if(_prepared.Contains(id))continue;
                string? path=_resources.TryResolve("stackable",id);if(path is null)continue;
                string text=_resources.Text(path);var sourceScript=new GiftResourceScript(text);
                bool isClient110=_resources.BudgetPolicy.IsClient110;
                if(!sourceScript.Fields.Any(field=>field.Name=="stackable type"
                    &&(field.Value=="`[lucky box]` 1"
                        ||(isClient110&&field.Value is "`[new lucky box]` 1" or "`[new lucky box gold]` 1"))))continue;
                if(_prepared.Count>=4096)throw new InvalidDataException("Lucky-box source snapshot exceeds its bounded catalog");
                _prepared.Add(id);
                try
                {
                    string stype=sourceScript.Section("stackable type");
                    string actionType=sourceScript.Section("action type");
                    bool legacyBox=stype=="`[lucky box]` 1"&&actionType=="`[ancient hero lucky box]`";
                    bool client110DanjinJar=isClient110
                        &&(stype is "`[new lucky box]` 1" or "`[new lucky box gold]` 1")
                        &&actionType=="`[danjin jar lucky box]`";
                    if(!legacyBox&&!client110DanjinJar)continue;
                    string placePolicy=sourceScript.Section("action usable place");
                    bool allowTown=false;
                    if(legacyBox)
                    {
                        if(placePolicy!="`[seria room]` `[dont use assult]`")
                            throw new InvalidDataException("Lucky-box source requires an unverified place policy");
                    }
                    else
                    {
                        var tags=placePolicy.Split('`',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        var set=new HashSet<string>(tags,StringComparer.Ordinal);
                        if(!set.Contains("[seria room]")||!set.All(t=>t is "[seria room]" or "[village]" or "[dont use assult]"))
                            throw new InvalidDataException("Lucky-box source requires an unverified place policy");
                        allowTown=set.Contains("[village]");
                    }
                    var source=ParseRewardTemplate(id,text,_resources.Hash(path),allowClient110Fallback:client110DanjinJar);
                    var names=ImmutableDictionary.CreateBuilder<uint,string>();
                    void Remember(uint template,string script)
                    {
                        if(!client110DanjinJar)return;
                        string name=CommerceResourceTexts.Section(script,"name").Trim().Trim('`').Trim();
                        if(name.Length is >0 and <=96 && !name.Contains('\n'))names[template]=name;
                    }
                    Remember(id,text);
                    var pending=new Dictionary<uint,LocalItemTemplate>{{id,source}};
                    LocalItemTemplate Reward(uint rewardId)
                    {
                        if(pending.TryGetValue(rewardId,out var existing))return existing;
                        string rewardPath=_resources.Resolve("stackable",rewardId);
                        string rewardText=_resources.Text(rewardPath);
                        try
                        {
                            Remember(rewardId,rewardText);
                            LocalPvfContractResources.Register(_resources,rewardId,new GiftResourceScript(rewardText));
                            return pending[rewardId]=ParseRewardTemplate(rewardId,rewardText,_resources.Hash(rewardPath),allowClient110Fallback:client110DanjinJar);
                        }
                        catch(InvalidDataException ex){throw new InvalidDataException($"Lucky-box reward {rewardId} is incomplete: {ex.Message}",ex);}
                    }
                    byte MaxBeadUpgrade(uint rewardId)
                    {
                        if(!client110DanjinJar)return 0;
                        string? rewardPath=_resources.TryResolve("stackable",rewardId);
                        if(rewardPath is null)return 0;
                        string rewardText=_resources.Text(rewardPath);
                        if(CommerceResourceTexts.Section(rewardText,"stackable type").Trim()!="`[enchant waste]` 0")return 0;
                        try
                        {
                            uint cardId=LocalEquipmentCraftCatalog.EnchantCardIdentity(rewardText);
                            string? cardPath=_resources.TryResolve("stackable",cardId);
                            if(cardPath is null)return 0;
                            var levels=LocalEquipmentCraftCatalog.EnchantLevels(_resources.Text(cardPath));
                            return levels.IsDefaultOrEmpty?(byte)0:levels[^1];
                        }
                        catch(InvalidDataException){return 0;}
                    }
                    LocalAncientHeroLuckyBoxDefinition definition;
                    if(client110DanjinJar&&_resources.OptionalText(Client110ConfigurationPath) is {} danjinText)
                        definition=ParseClient110DanjinJar(source,danjinText,_resources.Hash(Client110ConfigurationPath),Reward,MaxBeadUpgrade);
                    else
                        definition=Parse(source,_resources.Text(ConfigurationPath),_resources.Hash(ConfigurationPath),Reward);
                    if(client110DanjinJar)definition=definition with {RewardNames=names.ToImmutable()};
                    if(allowTown)definition=definition with {AllowTown=true};
                    definitions.Add(id,definition);foreach(var pair in pending)templates[pair.Key]=pair.Value;
                }
                catch(Exception ex) when(ex is InvalidDataException or OverflowException){unavailable[id]=ex.Message;}
            }
            _definitions=definitions.ToImmutable();_templates=templates.ToImmutable();_unavailable=unavailable.ToImmutable();return _definitions.Count;
        }
    }

    internal static LocalAncientHeroLuckyBoxDefinition Parse(LocalItemTemplate source,string text,string hash,Func<uint,LocalItemTemplate> resolve)
    {
        var script=new GiftResourceScript(text);var fields=script.Fields;
        var allowed=new HashSet<string>(StringComparer.Ordinal){"lucky box type random","lucky box result grade random","result item group","result grade","item list",
            "treasure gage info","treasure gage max","multi open bonus multiply count","limited item random","new limited item info","new limited item info end date",
            "new limited item URL","old limited item info","box ani path","box open ani path","mini box ani path","box item ani path","mini box item ani path","back shine ani path"};
        foreach(var field in fields)
            if(!allowed.Contains(field.Name.TrimStart('/')))throw new InvalidDataException("Lucky-box configuration has an unverified field: "+field.Name);
        string Block(string name)
        {
            var positions=fields.Select((field,i)=>(field,i)).Where(x=>x.field.Name==name).ToArray();
            if(positions.Length!=1)throw new InvalidDataException("Lucky-box requires one complete block: "+name);
            int at=positions[0].i;
            if(at+1>=fields.Count||fields[at+1].Name!="/"+name||fields[at+1].Value.Length!=0)
                throw new InvalidDataException("Lucky-box block is not closed: "+name);
            return fields[at].Value;
        }
        var types=Pairs(Block("lucky box type random"),Type);
        RequireFour(types.Select(x=>x.Value));RequirePositiveTotal(types.Select(x=>x.Weight));
        var grades=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<LocalLuckyBoxWeight>>();
        var gradeTokens=Tokens(Block("lucky box result grade random"));
        if(gradeTokens.Length!=48)throw new InvalidDataException("Lucky-box requires every type/grade weight, including zero weights");
        var gradeRows=new Dictionary<byte,List<LocalLuckyBoxWeight>>();
        for(int i=0;i<gradeTokens.Length;i+=3)
        {
            byte type=Type(gradeTokens[i]);if(!gradeRows.TryGetValue(type,out var rows))gradeRows[type]=rows=[];
            rows.Add(new(Grade(gradeTokens[i+1]),Number(gradeTokens[i+2])));
        }
        RequireFour(gradeRows.Keys);
        foreach(var pair in gradeRows){RequireFour(pair.Value.Select(x=>x.Value));RequirePositiveTotal(pair.Value.Select(x=>x.Weight));grades[pair.Key]=pair.Value.ToImmutableArray();}
        var rewards=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<LocalLuckyBoxReward>>();
        foreach(string marker in new[]{"result item group","result grade","item list","/item list","/result item group"})
            if(fields.Count(x=>x.Name==marker)!=4)throw new InvalidDataException("Lucky-box requires four complete reward groups without orphan fields");
        for(int at=0;at<fields.Count;at++)
        {
            if(fields[at].Name!="result item group")continue;
            if(at+4>=fields.Count||fields[at].Value.Length!=0||fields[at+1].Name!="result grade"||fields[at+2].Name!="item list"
                ||fields[at+3].Name!="/item list"||fields[at+3].Value.Length!=0||fields[at+4].Name!="/result item group"||fields[at+4].Value.Length!=0)
                throw new InvalidDataException("Lucky-box result group is incomplete");
            byte grade=Grade(fields[at+1].Value);
            if(rewards.ContainsKey(grade))throw new InvalidDataException("Lucky-box result grade is duplicated");
            rewards[grade]=RewardPool(fields[at+2].Value,resolve);at+=4;
        }
        RequireFour(rewards.Keys);
        var gauge=Pairs(Block("treasure gage info"),Grade);RequireFour(gauge.Select(x=>x.Value));
        uint maximum=Number(script.Section("treasure gage max")),multiplier=Number(script.Section("multi open bonus multiply count"));
        if(maximum is 0 or >int.MaxValue||multiplier is 0 or >int.MaxValue||gauge.Any(x=>x.Weight>maximum))
            throw new InvalidDataException("Lucky-box gauge or selected-box multiplier is invalid");
        return new(source,hash,types,grades.ToImmutable(),rewards.ToImmutable(),gauge.ToImmutableDictionary(x=>x.Value,x=>x.Weight),maximum,multiplier,
            RewardPool(Block("limited item random"),resolve));
    }

    internal static LocalAncientHeroLuckyBoxDefinition ParseClient110DanjinJar(LocalItemTemplate source,string text,string hash,Func<uint,LocalItemTemplate> resolve,Func<uint,byte>? resolveBeadUpgrade=null)
    {
        var script=new GiftResourceScript(text);var fields=script.Fields;
        var allowed=new HashSet<string>(StringComparer.Ordinal){"reward mail info","lucky box result grade random","goods item pool",
            "result item group","result grade","item list","result item ani path","skip result ani state","result item ani interval"};
        foreach(var field in fields)
            if(!allowed.Contains(field.Name.TrimStart('/')))throw new InvalidDataException("Danjin jar configuration has an unverified field: "+field.Name);
        string Block(string name)
        {
            var positions=fields.Select((field,i)=>(field,i)).Where(x=>x.field.Name==name).ToArray();
            if(positions.Length!=1)throw new InvalidDataException("Danjin jar requires one complete block: "+name);
            int at=positions[0].i;
            if(at+1>=fields.Count||fields[at+1].Name!="/"+name||fields[at+1].Value.Length!=0)
                throw new InvalidDataException("Danjin jar block is not closed: "+name);
            return fields[at].Value;
        }
        var gradeTokens=Tokens(Block("lucky box result grade random"));
        if(gradeTokens.Length!=7||gradeTokens[0]!="`new lucky box`")
            throw new InvalidDataException("Danjin jar requires new lucky box tag followed by three grade weights (b/a/s)");
        var gradeRows=ImmutableArray.CreateBuilder<LocalLuckyBoxWeight>(3);
        for(int i=1;i<gradeTokens.Length;i+=2)
        {
            byte grade=Grade(gradeTokens[i]);
            if(grade is <1 or >3)throw new InvalidDataException("Danjin jar supports only grades b/a/s");
            gradeRows.Add(new(grade,Number(gradeTokens[i+1])));
        }
        var grades=gradeRows.ToImmutable();
        if(!grades.Select(x=>x.Value).Order().SequenceEqual(new byte[]{1,2,3}))
            throw new InvalidDataException("Danjin jar requires each of grades b/a/s exactly once");
        RequirePositiveTotal(grades.Select(x=>x.Weight));
        var rewards=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<LocalLuckyBoxReward>>();
        foreach(string marker in new[]{"result item group","result grade","item list","/item list","/result item group"})
            if(fields.Count(x=>x.Name==marker)!=3)throw new InvalidDataException("Danjin jar requires three complete reward groups");
        for(int at=0;at<fields.Count;at++)
        {
            if(fields[at].Name!="result item group")continue;
            if(at+4>=fields.Count||fields[at].Value.Length!=0||fields[at+1].Name!="result grade"||fields[at+2].Name!="item list"
                ||fields[at+3].Name!="/item list"||fields[at+3].Value.Length!=0||fields[at+4].Name!="/result item group"||fields[at+4].Value.Length!=0)
                throw new InvalidDataException("Danjin jar result group is incomplete");
            byte grade=Grade(fields[at+1].Value);
            if(grade is <1 or >3||rewards.ContainsKey(grade))throw new InvalidDataException("Danjin jar result grade is invalid or duplicated");
            rewards[grade]=RewardPool(fields[at+2].Value,resolve,resolveBeadUpgrade);at+=4;
        }
        if(!rewards.Keys.Order().SequenceEqual(new byte[]{1,2,3}))
            throw new InvalidDataException("Danjin jar requires reward pools for grades b/a/s");
        var goods=GoodsPool(Block("goods item pool"),resolve);
        var types=ImmutableArray.Create(new LocalLuckyBoxWeight(1,100000));
        var gradeMap=ImmutableDictionary<byte,ImmutableArray<LocalLuckyBoxWeight>>.Empty.Add(1,grades);
        var gauge=ImmutableDictionary<byte,uint>.Empty.Add(1,0u).Add(2,0u).Add(3,0u);
        return new(source,hash,types,gradeMap,rewards.ToImmutable(),gauge,1000u,1u,goods){IsClient110DanjinJar=true};
    }

    private static ImmutableArray<LocalLuckyBoxReward> GoodsPool(string value,Func<uint,LocalItemTemplate> resolve)
    {
        uint[] numbers=GiftResourceScript.Integers(value);
        if(numbers.Length==0||numbers.Length%3!=0||numbers.Length>16384)
            throw new InvalidDataException("Danjin jar goods pool tuple is incomplete or exceeds its bound");
        var result=ImmutableArray.CreateBuilder<LocalLuckyBoxReward>(numbers.Length/3);
        for(int i=0;i<numbers.Length;i+=3)
        {
            uint id=numbers[i],count=numbers[i+1],weight=numbers[i+2];
            if(id is 0 or uint.MaxValue||count is 0 or >int.MaxValue)
                throw new InvalidDataException("Danjin jar goods item identity or quantity is invalid");
            var template=resolve(id);
            if(template.TemplateId!=id||!LocalItemRules.ValidTemplate(template))
                throw new InvalidDataException("Danjin jar goods reward template is invalid");
            result.Add(new(template,count,weight,0));
        }
        RequirePositiveTotal(result.Select(x=>x.Weight));
        return result.ToImmutable();
    }

    private static LocalItemTemplate ParseRewardTemplate(uint id,string text,string hash,bool allowClient110Fallback)
    {
        try
        {
            string normalized=allowClient110Fallback?LocalPvfItemTemplates.NormalizeGmFields(text):text;
            var parsed=allowClient110Fallback
                ?LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,false,normalized,hash,null,isClient110:true)
                :LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
            if(parsed.Kind==LocalItemKind.Stackable&&LocalItemRules.ValidTemplate(parsed))return parsed;
        }
        catch(InvalidDataException)
        {
            if(!allowClient110Fallback)throw;
        }
        if(!allowClient110Fallback)throw new InvalidDataException("Lucky-box reward template must be a valid stackable item");
        string stackableType=CommerceResourceTexts.Section(text,"stackable type").Trim();
        bool isAccountCommon=Regex.IsMatch(text,@"(?im)^\s*\[stack in account common item inventory\]",RegexOptions.CultureInvariant);
        bool isMaterial=stackableType.StartsWith("`[material]`",StringComparison.OrdinalIgnoreCase);
        ushort firstSlot=isMaterial?(ushort)121:(ushort)65;
        ushort lastSlot=isMaterial?(ushort)176:(ushort)120;
        string rawExp=CommerceResourceTexts.Section(text,"expiration date").Trim().Trim('`');
        bool hasMonthly=Regex.IsMatch(text,@"(?im)^\s*\[fatiguetime monthly delete\]",RegexOptions.CultureInvariant);
        if(rawExp.Length!=0||hasMonthly)LocalFixedExpirationPolicy.MarkFixedExpirationTemplate(id);
        long? expiry=null;
        if(!LocalFixedExpirationPolicy.DisableFixedExpirations&&rawExp.Length!=0
            &&DateTime.TryParseExact(rawExp,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var dt))
        {
            long unix=new DateTimeOffset(DateTime.SpecifyKind(dt,DateTimeKind.Unspecified),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
            if(unix is >0 and <=int.MaxValue)expiry=unix;
        }
        byte minLevel=1;
        if(int.TryParse(CommerceResourceTexts.Section(text,"minimum level").Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int lv)&&lv is >=1 and <=110)
            minLevel=(byte)lv;
        uint stackLimit=1000;
        if(uint.TryParse(CommerceResourceTexts.Section(text,"stack limit").Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out uint sl)&&sl is >=1 and <=1000000)
            stackLimit=sl;
        var fallback=new LocalItemTemplate(id,LocalItemKind.Stackable,firstSlot,lastSlot,ushort.MaxValue,stackLimit,0,minLevel,ushort.MaxValue,hash)
        {
            PvfGiftItem=true,
            AccountCommonInventory=isAccountCommon,
            ResourceExpiration=expiry
        };
        if(!LocalItemRules.ValidTemplate(fallback))
            throw new InvalidDataException("Danjin jar 110CN fallback reward template is invalid");
        return fallback;
    }

    private static ImmutableArray<LocalLuckyBoxReward> RewardPool(string value,Func<uint,LocalItemTemplate> resolve,Func<uint,byte>? resolveBeadUpgrade=null)
    {
        uint[] numbers=GiftResourceScript.Integers(value);
        if(numbers.Length%4!=0||numbers.Length>16384)throw new InvalidDataException("Lucky-box reward tuple is incomplete or exceeds its bound");
        var result=ImmutableArray.CreateBuilder<LocalLuckyBoxReward>();
        for(int i=0;i<numbers.Length;i+=4)
        {
            uint id=numbers[i],count=numbers[i+1],weight=numbers[i+2],flag=numbers[i+3];
            if(id is 0 or uint.MaxValue||count is 0 or >int.MaxValue||flag>1)throw new InvalidDataException("Lucky-box reward identity, quantity or flag is invalid");
            var template=resolve(id);
            if(template.TemplateId!=id||!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Lucky-box complete reward template is invalid");
            byte beadUpgrade=resolveBeadUpgrade is null?(byte)0:resolveBeadUpgrade(id);
            result.Add(new(template,count,weight,flag){EnchantUpgradeCount=beadUpgrade});
        }
        RequirePositiveTotal(result.Select(x=>x.Weight));return result.ToImmutable();
    }
    private static ImmutableArray<LocalLuckyBoxWeight> Pairs(string value,Func<string,byte> kind)
    {
        string[] tokens=Tokens(value);if(tokens.Length%2!=0)throw new InvalidDataException("Lucky-box weighted labels are incomplete");
        var result=ImmutableArray.CreateBuilder<LocalLuckyBoxWeight>();
        for(int i=0;i<tokens.Length;i+=2)result.Add(new(kind(tokens[i]),Number(tokens[i+1])));
        return result.ToImmutable();
    }
    private static string[] Tokens(string value)
    {
        var matches=Regex.Matches(value,@"`[^`]*`|\d+",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(Regex.Replace(value,@"`[^`]*`|\d+","",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)).Trim().Length!=0)
            throw new InvalidDataException("Lucky-box tokens contain unsupported syntax");
        return matches.Select(x=>x.Value).ToArray();
    }
    private static byte Type(string value)=>value switch {"`rare`"=>1,"`unique`"=>2,"`epic`"=>3,"`mythology`"=>4,_=>throw new InvalidDataException("Unknown lucky-box type: "+value)};
    private static byte Grade(string value)=>value switch {"`grade b`"=>1,"`grade a`"=>2,"`grade s`"=>3,"`grade ss`"=>4,_=>throw new InvalidDataException("Unknown lucky-box grade: "+value)};
    private static uint Number(string value)=>uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint number)?number:throw new InvalidDataException("Lucky-box integer is invalid");
    private static void RequireFour(IEnumerable<byte> values)
    {if(!values.Order().SequenceEqual(new byte[]{1,2,3,4}))throw new InvalidDataException("Lucky-box requires each of its four native types or grades exactly once");}
    private static void RequirePositiveTotal(IEnumerable<uint> weights)
    {ulong total=weights.Aggregate(0UL,(sum,weight)=>checked(sum+weight));if(total is 0 or >int.MaxValue)throw new InvalidDataException("Lucky-box weight total is invalid");}
}
