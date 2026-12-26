using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public sealed class LocalPvfLotteryCatalog:ILocalLotteryCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly LocalEquipmentCraftCatalog _ozmaFilms;
    private readonly object _gate=new();
    private readonly HashSet<uint> _prepared=[];
    private ImmutableDictionary<uint,LocalLotteryDefinition> _definitions=ImmutableDictionary<uint,LocalLotteryDefinition>.Empty;
    private ImmutableDictionary<uint,LocalItemTemplate> _templates=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private ImmutableDictionary<uint,string> _unavailable=ImmutableDictionary<uint,string>.Empty;
    public LocalPvfLotteryCatalog(PvfResourceProvider provider):this(new CommerceResourceTexts(provider)){}
    internal LocalPvfLotteryCatalog(CommerceResourceTexts resources)
    {_resources=resources;_ozmaFilms=new(resources);}
    public LocalLotteryDefinition? FindLottery(uint template)
    {
        if(_definitions.TryGetValue(template,out var found))return found;
        if(_resources.BudgetPolicy.IsClient110)
        {
            Prepare([template]);
            return _definitions.GetValueOrDefault(template);
        }
        return null;
    }
    public IReadOnlyDictionary<uint,LocalLotteryDefinition> Definitions=>_definitions;
    public IReadOnlyDictionary<uint,string> Unavailable=>_unavailable;
    public IEnumerable<LocalItemTemplate> Templates=>_templates.Values;
    private static readonly HashSet<string> SourceFields=new(StringComparer.Ordinal)
    {"name","name2","explain","flavor text","grade","attach type","rarity","weight","value","usable job","minimum level",
        "icon","icon mark","field image","stackable type","price","move wav","int data","stack limit","expiration date","usable period",
        "need material","purchase limit","purchase minimum level","use custom buy confirm msg","lottery use material","lottery use cost","lottery use need item","fix upgrade","broadcast type","daily delete item","weekly delete item","action usable place","item category"};
    private static readonly HashSet<string> Client110ExtraSourceFields=new(StringComparer.Ordinal)
    {"icon marks","action type","impossible contents","cool time","item drop effect","hide booster info",
        "additional effect ani","daily purchase limit","sell price","trade limit","item group name",
        "mist gear lottery open confirm","smart drop group id","bidding start price","add price",
        "confirm to use","fatiguetime monthly delete","set trade limit","set disjoint instance type","usable channel kind name","medal"};
    private sealed record CachedLotteryBatch(
        Dictionary<uint,LocalLotteryDefinition> Definitions,
        Dictionary<uint,LocalItemTemplate> Templates,
        Dictionary<uint,string> Unavailable);

    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_gate)
        {
            var pending=new List<(uint Id,string Path)>();
            foreach(uint id in roots.Distinct())
            {
                if(!_prepared.Add(id))continue;
                if(_prepared.Count>32768)throw new InvalidDataException("Lottery source preparation exceeds its bounded root snapshot");
                string? path=_resources.TryResolve("stackable",id);if(path is null)continue;
                pending.Add((id,path));
            }
            if(pending.Count==0)return _definitions.Count;
            bool isClient110=_resources.BudgetPolicy.IsClient110;
            CachedLotteryBatch ParsePending()
            {
                var foundDefinitions=new Dictionary<uint,LocalLotteryDefinition>();
                var foundTemplates=new Dictionary<uint,LocalItemTemplate>();
                var foundUnavailable=new Dictionary<uint,string>();
                (uint Id,LocalLotteryDefinition? Definition,LocalItemTemplate? Source,Dictionary<uint,LocalItemTemplate>? Dependencies,string? Error) ParseOne((uint Id,string Path) row)
                {
                    var (id,path)=row;
                    string rawText=_resources.Text(path);
                    if(!rawText.Contains("[upgradable legacy]",StringComparison.Ordinal))return default;
                    var script=new GiftResourceScript(rawText);
                    if(!script.Fields.Any(f=>f.Name=="stackable type"&&f.Value=="`[upgradable legacy]` 1"))return default;
                    try
                    {
                        var source=LocalPvfGiftItemTemplates.ParseLotteryUseSource(id,rawText,_resources.Hash(path),isClient110);
                        var dependencies=new Dictionary<uint,LocalItemTemplate>();
                        foreach(var field in script.Fields.Where(f=>!f.Name.StartsWith('/')))
                            if(!SourceFields.Contains(field.Name)&&!(isClient110&&Client110ExtraSourceFields.Contains(field.Name)))
                                throw new InvalidDataException("Lottery source requires an additional verified rule: "+field.Name);
                        RequireAcquisitionMaterials(script);
                        RequireDefaultFixedUpgrade(script,isClient110);
                        RequireDefaultBroadcast(script,isClient110);
                        RequireDeletionCalendar(script);
                        bool forbidScene8=RequireTownPlaces(script);
                        RequireEventCategory(script);
                        uint goldCost=0;var materials=ImmutableArray<LocalGiftBoxMaterial>.Empty;
                        var costFields=script.Fields.Where(x=>x.Name=="lottery use cost").ToArray();
                        if(costFields.Length!=0)
                        {
                            uint[] cost=GiftResourceScript.Integers(script.Section("lottery use cost"));
                            if(costFields.Length!=1||cost.Length!=1||cost[0]>int.MaxValue)
                                throw new InvalidDataException("Lottery use gold must be one nonnegative signed-I32 value");
                            goldCost=cost[0];
                        }
                        var costItems=script.Fields.Where(x=>x.Name is "lottery use need item" or "lottery use material").ToArray();
                        if(costItems.Length>0)
                        {
                            if(costItems.Length!=1)throw new InvalidDataException("Lottery opening material fields overlap");
                            if(costItems[0].Name=="lottery use material"&&script.Fields.Count(f=>f.Name=="/lottery use material")!=1)
                                throw new InvalidDataException("Lottery opening material list is incomplete");
                            var pairs=GiftResourceScript.Integers(costItems[0].Value);
                            if(pairs.Length==0||pairs.Length%2!=0||pairs.Length>510||pairs.Any(x=>x is 0 or >int.MaxValue)
                                ||costItems[0].Name=="lottery use need item"&&pairs.Length!=2)
                                throw new InvalidDataException("Invalid lottery opening material requirements");
                            var costs=ImmutableArray.CreateBuilder<LocalGiftBoxMaterial>();
                            for(int i=0;i<pairs.Length;i+=2)
                            {
                                uint materialId=pairs[i];
                                string materialPath=_resources.Resolve("stackable",materialId);
                                var material=isClient110
                                    ?LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(materialId,false,_resources.Text(materialPath),_resources.Hash(materialPath),isClient110:true)
                                    :LocalPvfGiftItemTemplates.Parse(materialId,false,_resources.Text(materialPath),_resources.Hash(materialPath));
                                if(material.Kind!=LocalItemKind.Stackable||material.PetConsumable||!dependencies.TryAdd(materialId,material))
                                    throw new InvalidDataException("Invalid or repeated lottery opening material");
                                costs.Add(new(materialId,pairs[i+1]));
                            }
                            materials=costs.ToImmutable();
                        }
                        if(script.Fields.Count(f=>f.Name=="int data")!=1)
                            throw new InvalidDataException("Lottery requires one complete int data pool");
                        uint[] values=GiftResourceScript.Integers(script.Section("int data"));
                        if(values.Length==0||values.Length%3!=0||values.Length>32768*3)
                            throw new InvalidDataException("Lottery triple table is malformed or exceeds its bound");
                        var entries=ImmutableArray.CreateBuilder<LocalGiftBoxRandomEntry>();ulong total=0;
                        bool hasSmartDrop=isClient110&&script.Fields.Any(f=>f.Name=="smart drop group id");
                        for(int at=0;at<values.Length;at+=3)
                        {
                            uint rewardId=values[at],weight=values[at+1],count=values[at+2];
                            if(rewardId is 0 or uint.MaxValue||count==0||(!isClient110&&count!=1))
                                throw new InvalidDataException("Lottery wallet or multiple-quantity reward requires its separate result contract");
                            string? equipmentPath=_resources.TryResolve("equipment",rewardId);
                            if(hasSmartDrop&&rewardId==490000001u&&equipmentPath is null&&_resources.TryResolve("stackable",rewardId) is null)
                                continue;
                            string rewardPath=equipmentPath??_resources.Resolve("stackable",rewardId);
                            if(!dependencies.TryGetValue(rewardId,out var template)&&!_templates.TryGetValue(rewardId,out template))
                            {
                                var text=_resources.Text(rewardPath);
                                var tokens=LocalPvfItemTemplates.HasQualificationField(text)?_resources.WeaponRequirementTokens(rewardPath):null;
                                template=isClient110
                                    ?LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(rewardId,equipmentPath is not null,text,_resources.Hash(rewardPath),tokens,isClient110:true)
                                    :LocalPvfGiftItemTemplates.Parse(rewardId,equipmentPath is not null,text,_resources.Hash(rewardPath),tokens);
                                template=_ozmaFilms.PrepareGiftOzmaFilm(template);
                            }
                            if(!LocalLotteryRules.SupportsReward(template))
                                throw new InvalidDataException("Lottery reward requires an unsupported complete instance owner");
                            if(count!=1&&(template.Kind!=LocalItemKind.Stackable||count>template.StackLimit))
                                throw new InvalidDataException("Lottery wallet or multiple-quantity reward requires its separate result contract");
                            dependencies[rewardId]=template;total=checked(total+weight);
                            entries.Add(new(weight,new(rewardId,count,template)));
                        }
                        if(total==0)throw new InvalidDataException("Lottery pool has no positive weight");
                        LocalClient110OptionLevelRule? optionLevelRule=isClient110?ParseClient110LotteryOptionRule(script,id):null;
                        var def=new LocalLotteryDefinition(new(source,-1,[]){RandomUse=true,RandomPools=[new(1,entries.ToImmutable())],Materials=materials,OptionLevelRule=optionLevelRule},goldCost){ForbidScene8=forbidScene8};
                        return (id,def,source,dependencies,null);
                    }
                    catch(Exception ex) when(ex is InvalidDataException or OverflowException)
                    {return (id,null,null,null,ex.Message);}
                }
                void Merge((uint Id,LocalLotteryDefinition? Definition,LocalItemTemplate? Source,Dictionary<uint,LocalItemTemplate>? Dependencies,string? Error) res)
                {
                    if(res.Id==0)return;
                    if(res.Error is not null){foundUnavailable[res.Id]=res.Error;return;}
                    if(res.Definition is not null)
                    {
                        foundDefinitions[res.Id]=res.Definition;
                        if(res.Source is not null)foundTemplates[res.Id]=res.Source;
                        if(res.Dependencies is not null)
                            foreach(var dep in res.Dependencies)foundTemplates[dep.Key]=dep.Value;
                    }
                }
                if(pending.Count>128)ResourcePreparationBatch.Run(pending,ParseOne,Merge);
                else foreach(var row in pending)Merge(ParseOne(row));
                return new(foundDefinitions,foundTemplates,foundUnavailable);
            }
            // 110CN 下袖珍罐整表序列化超过 95 MB 且已改为开服后后台并行预热与按需解析，不写入持久准备缓存以避免拖慢读盘和撑高 RSS。
            var batch=ParsePending();
            if(batch.Definitions.Count>0||batch.Templates.Count>0||batch.Unavailable.Count>0)
            {
                var definitions=_definitions.ToBuilder();var templates=_templates.ToBuilder();var unavailable=_unavailable.ToBuilder();
                foreach(var (id,def) in batch.Definitions)definitions[id]=def;
                foreach(var (id,tpl) in batch.Templates)templates[id]=tpl;
                foreach(var (id,err) in batch.Unavailable)unavailable[id]=err;
                _definitions=definitions.ToImmutable();_templates=templates.ToImmutable();_unavailable=unavailable.ToImmutable();
            }
            return _definitions.Count;
        }
    }

    internal static LocalClient110OptionLevelRule? ParseClient110LotteryOptionRule(GiftResourceScript script,uint sourceTemplateId)
    {
        var action=script.Fields.FirstOrDefault(f=>f.Name=="action type");
        if(action is not null
            && LocalPvfGiftBoxCatalog.ParseClient110OptionLevelActionValue(action.Value.Trim(),sourceTemplateId) is {} explicitRule)
            return explicitRule;
        // PVF 中少数 105 专属途径袖珍罐未显式写 [action type]，按其所属原版副本 gid 映射，避免退化至 Lv.30 兜底
        return sourceTemplateId switch
        {
            >= 10332487u and <= 10332490u => new LocalClient110OptionLevelRule(32,4,0), // 伊斯大陆四龙途径袖珍罐 (63~80)
            >= 10337581u and <= 10337584u => new LocalClient110OptionLevelRule(10,4,0), // 机械崛起：开战途径袖珍罐 (55~80)
            >= 10339581u and <= 10339586u => new LocalClient110OptionLevelRule(33,4,0), // 次元回廊途径袖珍罐 (68~80)
            _ => null
        };
    }

    internal static void RequireDefaultFixedUpgrade(GiftResourceScript script,bool isClient110=false)
    {
        var fields=script.Fields.Where(x=>x.Name is "fix upgrade" or "/fix upgrade").ToArray();
        if(fields.Length==0)return;
        // Native052F420E writes resource+10. Reset052C1510 calls052C0AD0,
        // whose052C0B47 zeros that same field. Explicit0 is the native default;
        // this does not infer any nonzero upgrade/quality/reinforcement meaning.
        if(isClient110)
        {
            var open=fields.Where(x=>x.Name=="fix upgrade").ToArray();
            if(open.Length>=1&&fields.All(x=>x.Name=="fix upgrade"||x.Value.Length==0)&&open.All(f=>GiftResourceScript.Integers(f.Value).All(v=>v==0)))return;
        }
        if(fields.Length!=1||fields[0].Name!="fix upgrade"
            ||GiftResourceScript.Integers(fields[0].Value) is not [0u])
            throw new InvalidDataException("Nondefault lottery fix upgrade requires its verified result contract");
    }

    internal static void RequireDefaultBroadcast(GiftResourceScript script,bool isClient110=false)
    {
        var fields=script.Fields.Where(x=>x.Name is "broadcast type" or "/broadcast type").ToArray();
        if(fields.Length==0)return;
        if(isClient110)
        {
            if(fields.Length==1&&fields[0].Name=="broadcast type"&&GiftResourceScript.Integers(fields[0].Value).Length==1)
                return;
        }
        // Native052C2478 defaults resource+1880 to1;052DF318 overwrites
        // that same I32. This accepts equality with the existing default,
        // not a guessed client/server notification contract for another value.
        if(fields.Length!=1||fields[0].Name!="broadcast type"
            ||GiftResourceScript.Integers(fields[0].Value) is not [1u])
            throw new InvalidDataException("Nondefault lottery broadcast type requires its verified effect contract");
    }

    internal static void RequireDeletionCalendar(GiftResourceScript script)
    {
        // Acquisition already preserves these fields through GiftItemTemplates and
        // Grant. C27 delegates to GiftBoxRules, which checks the saved instance
        // deadline before drawing; opening never grants a new lifetime to the source.
        bool daily=false,weekly=false;
        foreach(string name in new[]{"daily delete item","weekly delete item"})
        {
            var fields=script.Fields.Where(x=>x.Name==name||x.Name=="/"+name).ToArray();
            if(fields.Length==0)continue;
            if(fields.Length!=1||fields[0].Name!=name)
                throw new InvalidDataException("Lottery deletion calendar must be one unclosed scalar field");
            if(name=="daily delete item")
            {
                if(fields[0].Value!="1")throw new InvalidDataException("Lottery daily deletion mode is unsupported");
                daily=true;
            }
            else {LocalPvfDeletionCalendar.Weekly(fields[0].Value);weekly=true;}
        }
        if(daily&&weekly)throw new InvalidDataException("Lottery combines daily and weekly deletion calendars");
    }

    internal static void RequireEventCategory(GiftResourceScript script)
    {
        var fields=script.Fields.ToArray();var categories=fields.Where(x=>x.Name is "item category" or "/item category").ToArray();
        if(categories.Length==0)return;
        // Same admitted category as the existing experience/fatigue sources.
        // Other categories can encode eligibility (for example PC-bang use),
        // so an arbitrary category is never reduced to a presentation label.
        if(categories.Length!=2||categories[0].Name!="item category"||categories[1].Name!="/item category"
            ||categories[1].Value.Length!=0||Array.IndexOf(fields,categories[1])!=Array.IndexOf(fields,categories[0])+1
            ||categories[0].Value.Trim() is not ("" or "`event`"))
            throw new InvalidDataException("Lottery source requires an additional native category qualification");
    }

    internal static bool RequireTownPlaces(GiftResourceScript script)
    {
        var fields=script.Fields.ToArray();var placeFields=fields.Where(x=>x.Name is "action usable place" or "/action usable place").ToArray();
        if(placeFields.Length==0)return false;
        if(placeFields.Length!=2||placeFields[0].Name!="action usable place"||placeFields[1].Name!="/action usable place"
            ||placeFields[1].Value.Length!=0||Array.IndexOf(fields,placeFields[1])!=Array.IndexOf(fields,placeFields[0])+1)
            throw new InvalidDataException("Lottery usable-place block must be complete and unique");
        string text=placeFields[0].Value.Trim();var matches=Regex.Matches(text,@"\G\s*`(\[[^\]]+\])`\s*",RegexOptions.CultureInvariant);
        var tags=matches.Select(x=>x.Groups[1].Value).ToArray();
        if(matches.Count==0||matches[^1].Index+matches[^1].Length!=text.Length||tags.Distinct().Count()!=tags.Length
            ||!tags.Contains("[village]")||!tags.Contains("[seria room]")
            ||tags.Any(x=>x is not ("[village]" or "[seria room]" or "[dont use assult]")))
            throw new InvalidDataException("Lottery source requires a separate native place owner");
        return tags.Contains("[dont use assult]");
    }

    private static void RequireAcquisitionMaterials(GiftResourceScript script)
    {
        // Same native ordinary base: resource+78 -> instance+358 -> NPC04A9B2A0.
        // Actual lottery use fields are distinct resource+1150/+1178/+117C.
        // Validate the complete exchange price without charging it again on use.
        var fields=script.Fields.ToArray();var materials=fields.Where(x=>x.Name is "need material" or "/need material").ToArray();
        if(materials.Length==0)return;
        if(materials.Length!=2||materials[0].Name!="need material"||materials[1].Name!="/need material"
            ||materials[1].Value.Length!=0||Array.IndexOf(fields,materials[1])!=Array.IndexOf(fields,materials[0])+1)
            throw new InvalidDataException("Lottery acquisition material block is incomplete");
        uint[] pairs=GiftResourceScript.Integers(materials[0].Value);
        if(pairs.Length==0||pairs.Length%2!=0||pairs.Any(x=>x is 0 or >int.MaxValue)
            ||Enumerable.Range(0,pairs.Length/2).Select(x=>pairs[x*2]).Distinct().Count()!=pairs.Length/2)
            throw new InvalidDataException("Lottery acquisition material pairs are invalid");
    }
}
