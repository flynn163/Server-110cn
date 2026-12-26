using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Startup-only, bounded dependency preparation of ordinary fixed and selection gifts.</summary>
public sealed class LocalPvfGiftBoxCatalog
{
    private const int MaximumTemplates=32768;
    private const int MaximumCategories=4096;
    private const int MaximumRewards=32768;
    private readonly object _prepareGate=new();
    private readonly CommerceResourceTexts _resources;
    private readonly LocalRuneGiftCatalog _runeGifts;
    private ImmutableHashSet<uint>? _epicPieces;
    private readonly LocalEquipmentCraftCatalog _ozmaFilms;
    private readonly HashSet<uint> _prepared=[];
    private ImmutableDictionary<uint,LocalGiftBoxDefinition> _definitions=ImmutableDictionary<uint,LocalGiftBoxDefinition>.Empty;
    private ImmutableDictionary<uint,LocalItemTemplate> _templates=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private ImmutableDictionary<uint,LocalQuestTicketDefinition> _tickets=ImmutableDictionary<uint,LocalQuestTicketDefinition>.Empty;
    private ImmutableDictionary<uint,LocalLevel100CapsuleDefinition> _levelCapsules=ImmutableDictionary<uint,LocalLevel100CapsuleDefinition>.Empty;
    private ImmutableDictionary<uint,LocalClassTicketDefinition> _classTickets=ImmutableDictionary<uint,LocalClassTicketDefinition>.Empty;
    public LocalClassTicketDefinition? GetClassTicket(uint template)=>_classTickets.GetValueOrDefault(template);
    private ImmutableDictionary<uint,byte> _attachTypes=ImmutableDictionary<uint,byte>.Empty;
    private readonly record struct SpecialKey(uint Id,uint Model,long Period);
    private ImmutableDictionary<SpecialKey,LocalGiftSpecialProduct> _specialProducts=ImmutableDictionary<SpecialKey,LocalGiftSpecialProduct>.Empty;
    private ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>? _abilityCases;
    private OneShotEquipmentBoxTable? _oneShotBoxes;
    private ImmutableDictionary<uint,string> _unavailable=ImmutableDictionary<uint,string>.Empty;
    public LocalPvfGiftBoxCatalog(PvfResourceProvider resources):this(new CommerceResourceTexts(resources)) { }
    internal LocalPvfGiftBoxCatalog(CommerceResourceTexts resources)
    {_resources=resources;_runeGifts=new(resources);_ozmaFilms=new(resources);}
    public IEnumerable<LocalGiftBoxDefinition> Definitions=>_definitions.Values;
    public IEnumerable<uint> TemplateIds=>_templates.Keys;
    public IReadOnlyDictionary<uint,LocalItemTemplate> Templates=>_templates;
    public ImmutableDictionary<uint,LocalQuestTicketDefinition> Tickets=>_tickets;
    public LocalLevel100CapsuleDefinition? Level100Capsule=>GetLevelCapsule(LocalLevel100CapsuleRules.TemplateId);
    public IReadOnlyDictionary<uint,LocalLevel100CapsuleDefinition> LevelCapsules=>_levelCapsules;
    public LocalLevel100CapsuleDefinition? GetLevelCapsule(uint template)=>_levelCapsules.GetValueOrDefault(template);
    public IEnumerable<LocalGiftSpecialProduct> SpecialProducts=>_specialProducts.Values;
    public IReadOnlyDictionary<uint,string> UnavailableReasons=>_unavailable;
    public LocalGiftBoxDefinition? Get(uint id)=>_definitions.GetValueOrDefault(id);
    public LocalGiftSpecialProduct? GetSpecialProduct(uint id)=>_specialProducts.GetValueOrDefault(new(id,0,0));
    public LocalGiftSpecialProduct? PrepareSpecialProduct(uint id)
    {
        lock(_prepareGate)
        {
            PrepareCore([],id);
            return GetSpecialProduct(id);
        }
    }

    private static ImmutableArray<LocalGiftUpgrade> ParseUpgrades(Dictionary<string,string> fields)
    {
        if(!fields.TryGetValue("booster equipment upgrade",out var text))throw new InvalidDataException("Missing upgrade selector");
        uint value=GiftResourceScript.Integers(text).Single();
        if(value!=255)
        {
            if(value>31 || fields.ContainsKey("random probability"))throw new InvalidDataException("Invalid fixed upgrade");
            return [new((byte)value,1)];
        }
        if(!fields.TryGetValue("random probability",out var table))throw new InvalidDataException("Missing random upgrade weights");
        var values=GiftResourceScript.Integers(table);
        if(values.Length==0 || values.Length%2!=0 || values.Length>64)throw new InvalidDataException("Invalid upgrade probability shape");
        var rows=ImmutableArray.CreateBuilder<LocalGiftUpgrade>();
        for(int i=0;i<values.Length;i+=2)
        {
            if(values[i]>31 || rows.Any(row=>row.Level==values[i]))throw new InvalidDataException("Invalid or repeated upgrade level");
            rows.Add(new((byte)values[i],values[i+1]));
        }
        if(rows.All(row=>row.Weight==0))throw new InvalidDataException("Upgrade probability has no positive weight");
        return rows.ToImmutable();
    }

    // The host supplies current stored/quest/shop/GM roots. No archive-wide scan and no request-time reads.
    // The instance owns only these bounded immutable snapshots and borrows the provider lifetime.
    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_prepareGate)return PrepareCore(roots);
    }
    private sealed record PreparedGiftTemplate(LocalItemTemplate? Template,string? Error,byte? AttachType,string? AttachError,bool NeedsScriptBody);
    private static bool IsContractCandidate(CommerceResourceTexts resources,GiftResourceScript script)
    {
        string type=script.Section("stackable type").Replace("\r","").Trim();
        if(!type.Equals("`[etc]` 0",StringComparison.OrdinalIgnoreCase)&&!type.Equals("`[contract]` 0",StringComparison.OrdinalIgnoreCase))
            return false;
        string raw=script.Section("name").Replace("\r","").Trim();
        if(raw.Length==0)return false;
        try{return LocalContractRegistry.Parse(resources.LocalizedText(raw),out _);}
        catch(InvalidDataException){return false;}
        catch(IOException){return false;}
    }
    private int PrepareCore(IEnumerable<uint> roots,uint? specialRoot=null)
    {
        int maximumSpecialVariants=_resources.BudgetPolicy.MaxGiftSpecialVariants;
        var definitions=_definitions.ToBuilder();var templates=_templates.ToBuilder();var unavailable=_unavailable.ToBuilder();
        var attachTypes=_attachTypes.ToBuilder();
        var specialProducts=_specialProducts.ToBuilder();
        var tickets=_tickets.ToBuilder();
        var capsules=_levelCapsules.ToBuilder();
        var classTickets=_classTickets.ToBuilder();
        var prepared=new HashSet<uint>(_prepared);
        var active=new HashSet<uint>();
        void Visit(uint id)
        {
            if(prepared.Contains(id))return;
            // Ordinary and special acquisitions each have their own bounded catalog.
            if(prepared.Count>=MaximumTemplates+maximumSpecialVariants)throw new InvalidDataException("Gift dependency preparation exceeds the combined template budget");
            prepared.Add(id);active.Add(id);
            try
            {
                string? path=_resources.TryResolve("equipment",id);bool equipment=path is not null;
                path??=_resources.TryResolve("stackable",id);
                if(path is null){unavailable[id]="Gift template is absent from the resource indices";return;}
                string? loadedText=null,loadedHash=null;
                GiftResourceScript? loadedScript=null;
                LocalItemTemplate template;
                PreparedGiftTemplate cachedTemplate;
                try
                {
                    cachedTemplate=_resources.Cached(_resources.BudgetPolicy.IsClient110?"gift-template-v9":"gift-template-v4",id.ToString(CultureInfo.InvariantCulture)+"|"+path,()=>
                    {
                        string rawText=_resources.Text(path),rawHash=_resources.Hash(path);
                        if(_resources.BudgetPolicy.IsClient110)rawText=LocalPvfItemTemplates.NormalizeGmFields(rawText);
                        loadedText=rawText;loadedHash=rawHash;
                        LocalItemTemplate parsedTemplate;
                        try
                        {
                            var tokens=LocalPvfItemTemplates.HasQualificationField(rawText)?_resources.WeaponRequirementTokens(path):null;
                            parsedTemplate=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,equipment,rawText,rawHash,tokens,_resources.BudgetPolicy.IsClient110);
                        }
                        catch(InvalidDataException error){return new PreparedGiftTemplate(null,error.Message,null,null,false);}
                        var rawScript=new GiftResourceScript(rawText);loadedScript=rawScript;
                        string attach=rawScript.Section("attach type");
                        byte? parsedAttach=null;string? attachError=null;
                        if(attach=="`[account]`" || (_resources.BudgetPolicy.IsClient110 && attach=="`[account`"))parsedAttach=5;
                        else if(attach is "" or "`[free]`")parsedAttach=0;
                        else if(attach=="`[trade]`")parsedAttach=1;
                        else if(equipment && attach=="`[avatar trade]`")parsedAttach=1;
                        else if(attach=="`[trade delete]`")parsedAttach=2;
                        else if(attach=="`[sealing]`")parsedAttach=3;
                        else if(equipment && attach=="`[sealing trade]`")parsedAttach=4;
                        else if(!equipment && (attach=="`[trade limit]`" || (_resources.BudgetPolicy.IsClient110 && attach=="`[trade limit] 1`")))parsedAttach=7;
                        else if(!equipment && attach=="`[trade limit account]`")parsedAttach=8;
                        else attachError="Gift reward requires an unsupported attachment or sealing state: "+attach;
                        bool needsBody=false;
                        if(!equipment)
                        {
                            string action=rawScript.Section("action type");
                            string stype=rawScript.Section("stackable type");
                            needsBody=IsContractCandidate(_resources,rawScript)
                                ||LocalQuestTicketResources.IsTicket(rawText)
                                ||action=="`[class change]`"||LocalLevel100CapsuleResources.IsCandidate(action,_resources.BudgetPolicy.IsClient110)
                                ||(_resources.BudgetPolicy.IsClient110 && TryParseOneShotBoxKey(action,out _))
                                ||LocalRuneGiftCatalog.RequireSourceMetadata(rawScript,id)
                                ||IsSelectionType(stype)||stype=="`[usable cera package]` 0"
                                ||LocalPvfRandomGiftPools.IsRandomType(stype);
                        }
                        return new PreparedGiftTemplate(parsedTemplate,null,parsedAttach,attachError,needsBody);
                    });
                    template=_ozmaFilms.PrepareGiftOzmaFilm(cachedTemplate.Template??throw new InvalidDataException(cachedTemplate.Error));
                    templates[id]=template;
                }
                catch(InvalidDataException ex){unavailable[id]=ex.Message;return;}
                if(cachedTemplate.AttachType is byte resolvedAttach)attachTypes[id]=resolvedAttach;
                else if(cachedTemplate.AttachError is not null)unavailable[id]=cachedTemplate.AttachError;
                if(equipment||!cachedTemplate.NeedsScriptBody)return;
                string text=loadedText??_resources.Text(path);
                string hash=loadedHash??_resources.Hash(path);
                var script=loadedScript??new GiftResourceScript(text);
                // 契约道具（霸王/达人/晶/成长）：登记到运行时契约表，开礼包时按天数激活。
                LocalPvfContractResources.Register(_resources,id,script);
                if(LocalQuestTicketResources.IsTicket(text))
                {
                    try{tickets[id]=LocalQuestTicketResources.Parse(id,text,hash,_resources.BudgetPolicy.IsClient110);}
                    catch(InvalidDataException ex){unavailable[id]=ex.Message;}
                }
                if(script.Section("action type")=="`[class change]`")
                {
                    try{classTickets[id]=LocalClassTicketResources.Parse(template,text);}
                    catch(InvalidDataException ex){unavailable[id]=ex.Message;}
                }
                if(LocalLevel100CapsuleResources.IsCandidate(script.Section("action type"),_resources.BudgetPolicy.IsClient110))
                {
                    try
                    {
                        var capsule=LocalLevel100CapsuleResources.Parse(template,text,_resources.BudgetPolicy.IsClient110);
                        if(capsule.UnsupportedReason is null)capsules[id]=capsule;
                        else unavailable[id]=capsule.UnsupportedReason;
                    }
                    catch(InvalidDataException ex){unavailable[id]=ex.Message;}
                }
                if(_resources.BudgetPolicy.IsClient110 && TryParseOneShotBoxKey(script.Section("action type"),out uint oneShotKey))
                {
                    try
                    {
                        var oneShot=ResolveOneShotEquipmentBox(template,oneShotKey,target=>
                        {
                            if(templates.TryGetValue(target,out var preparedReward) && attachTypes.TryGetValue(target,out byte preparedAttach))
                                return new(target,1,preparedReward){AttachType=preparedAttach};
                            if(active.Contains(target))return new(target,1,null,"One-shot box dependency cycle");
                            if(active.Count>=64)return new(target,1,null,"One-shot box dependency depth exceeded");
                            Visit(target);
                            if(templates.TryGetValue(target,out var reward) && attachTypes.TryGetValue(target,out byte attachType))
                                return new(target,1,reward){AttachType=attachType};
                            return new(target,1,null,unavailable.GetValueOrDefault(target,"One-shot box equipment reward is unavailable"));
                        });
                        if(oneShot is not null)definitions[id]=oneShot;
                        else unavailable[id]=$"One-shot equipment box key {oneShotKey} is absent from etc/oneshotequipmentbox.cos";
                    }
                    catch(InvalidDataException ex){unavailable[id]=ex.Message;}
                    return;
                }
                string type=script.Section("stackable type");
                if(LocalRuneGiftCatalog.RequireSourceMetadata(script,id))
                {
                    try
                    {
                        _runeGifts.Prepare([id]);
                        var rune=_runeGifts.GetRandomBox(id)??throw new InvalidDataException(
                            _runeGifts.Unavailable.GetValueOrDefault(id)??"Rune random box could not be completely prepared");
                        var usage=LocalPvfGiftUsagePolicies.Parse(script.Fields,(_,_,_)=>
                            throw new InvalidDataException("Rune box accumulated rewards require a complete prepared reward contract"));
                        definitions[id]=new(template,0,[]){RandomUse=true,RuneRandom=rune,Usage=usage};
                        foreach(var candidate in rune.Candidates)
                            specialProducts[new(candidate.TemplateId,0,0)]=candidate.Product;
                    }
                    catch(InvalidDataException error){unavailable[id]=error.Message;}
                    return;
                }
                if(!IsSelectionType(type) && type!="`[usable cera package]` 0"
                    && !LocalPvfRandomGiftPools.IsRandomType(type))return;
                try
                {
                    var parsed=Parse(template,text,(target,count,forcedReason)=>
                    {
                        if(forcedReason is not null)return new(target,count,null,forcedReason);
                        if(target==0)return new(target,count,null){Wallet=new(Gold:count)};
                        if(target==1)return new(target,count,null){Wallet=new(Coin:count)};
                        if(target==2)return new(target,count,null,"Gift virtual reward requires its verified wallet policy");
                        // Gift reward rows name item templates: 42 is the native 复活币
                        // consumable (stackable 42), so every source that grants it hands
                        // out the same unusable stackable while generic C2S30 item use is
                        // not implemented. A full stackable scan found only 复活币 rewards
                        // referencing 42, so credit the native coin wallet by item identity
                        // (same policy as native template id1) instead of listing boxes.
                        if(target==42)return new(1,count,null){Wallet=new(Coin:count)};
                        // A complete intact container reward does not require expanding its own contents.
                        if(templates.TryGetValue(target,out var preparedReward) && attachTypes.TryGetValue(target,out byte preparedAttach))
                            return new(target,count,preparedReward){AttachType=preparedAttach};
                        if(active.Contains(target))return new(target,count,null,"Gift dependency cycle cannot create an ordinary reward");
                        if(active.Count>=64)return new(target,count,null,"Gift dependency chain exceeds its preparation depth budget");
                        Visit(target);
                        if(templates.TryGetValue(target,out var reward) && attachTypes.TryGetValue(target,out byte attachType))
                            return new(target,count,reward){AttachType=attachType};
                        var special=ResolveSpecial(target,count,0,0);
                        if(!IsSelectionType(type) && special.SpecialProduct is {Template.Kind:LocalSpecialItemKind.Avatar} avatar)
                        {
                            if(avatar.Abilities.TryGetValue(0,out ushort abilityJobs) && (abilityJobs&avatar.Template.UsableJobs)!=0)
                                special=special with {FixedAbility=0};
                            else if(_resources.BudgetPolicy.IsClient110
                                && avatar.Abilities.Where(p=>(p.Value&avatar.Template.UsableJobs)!=0).OrderBy(p=>p.Key).FirstOrDefault() is {Value:not 0} fallbackAbility)
                                special=special with {FixedAbility=fallbackAbility.Key};
                            else if(type!="`[usable cera package]` 0" || avatar.Abilities.All(p=>(p.Value&avatar.Template.UsableJobs)==0))
                                return new(target,count,null,"Direct avatar reward has no legal native default ability zero");
                        }
                        return special;
                    },ResolveSpecial,_resources.BudgetPolicy.IsClient110);
                    if(parsed.Materials.Length!=0 && active.Count>=64)
                        throw new InvalidDataException("Gift material dependency chain exceeds its preparation depth budget");
                    foreach(var material in parsed.Materials)Visit(material.TemplateId);
                    if(parsed.SelectionCount==1&&parsed.Categories.Any(c=>c.Rewards.Any(r=>r.Template is {Kind:LocalItemKind.Stackable})))
                    {
                        _epicPieces??=ReadEpicPieces();
                        parsed=parsed with {Categories=parsed.Categories.Select(category=>category with
                        {
                            Rewards=category.Rewards.Select(reward=>reward.Template is {Kind:LocalItemKind.Stackable}
                                &&_epicPieces.Contains(reward.TemplateId)?reward with {EpicPiece=true}:reward).ToImmutableArray()
                        }).ToImmutableArray()};
                    }
                    definitions[id]=parsed;
                }
                catch(InvalidDataException ex){unavailable[id]=ex.Message;}
            }
            finally{active.Remove(id);}
        }
        LocalGiftBoxReward ResolveSpecial(uint target,uint count,uint model,long period)
        {
            if(active.Contains(target))return new(target,count,null,"Gift dependency cycle cannot create a special reward");
            if(active.Count>=64)return new(target,count,null,"Gift special dependency chain exceeds its preparation depth budget");
            Visit(target);var key=new SpecialKey(target,model,period);
            if(specialProducts.TryGetValue(key,out var cached))
                return new(target,count,null){SpecialProduct=cached,AttachType=cached.AttachType};
            if(specialProducts.Count>=maximumSpecialVariants)throw new InvalidDataException("Gift special product preparation exceeds its variant budget");
            string? path=_resources.TryResolve("equipment",target)??_resources.TryResolve("stackable",target);
            if(path is null)return new(target,count,null,"Gift special reward is absent from the resource indices");
            string text=_resources.Text(path);
            try
            {
                var script=new GiftResourceScript(text);
                if(model==0 && Regex.IsMatch(script.Section("equipment type"),@"^`\[[^\]]+ avatar\]`(?:\s+\d+)?$"))
                {
                    if(!PermanentThirdAvatarModel(script.Section("avatar type select"))
                        &&!LocalPvfGiftSpecialResources.HasDefaultAuraModel(text)
                        &&!(_resources.BudgetPolicy.IsClient110 && LocalPvfGiftSpecialResources.HasDefaultUnpricedAvatarModel(text)))
                        return new(target,count,null,"Direct avatar reward lacks an explicitly permanent third creation model");
                    model=3;
                }
                if(script.Fields.Any(f=>f.Name=="ability case index"))
                    _abilityCases??=LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
                var product=LocalPvfGiftSpecialResources.Parse(target,text,_resources.Hash(path),model,period,_abilityCases,
                    verifiedLifetimeSeconds:LocalPvfGiftItemTemplates.RelativeLifetime(script.Section("usable period")),
                    isClient110:_resources.BudgetPolicy.IsClient110);
                specialProducts[key]=product;
                return new(target,count,null){SpecialProduct=product,AttachType=product.AttachType};
            }
            catch(InvalidDataException ex)
            {
                string ordinary=unavailable.GetValueOrDefault(target,"");
                return new(target,count,null,ordinary.Length==0?ex.Message:ordinary+"; "+ex.Message);
            }
        }
        foreach(uint id in roots.Distinct())Visit(id);
        if(specialRoot is {} direct)ResolveSpecial(direct,1,0,0);
        if(specialProducts.Count>maximumSpecialVariants)throw new InvalidDataException("Gift special product preparation exceeds its variant budget");
        if(prepared.Count>MaximumTemplates)
        {
            // Runes and talismans are first probed as ordinary templates, then resolved by their special-item factory.
            var specialOnly=specialProducts.Keys.Select(key=>key.Id).Distinct().Count(id=>prepared.Contains(id)&&!templates.ContainsKey(id));
            if(prepared.Count-specialOnly>MaximumTemplates)throw new InvalidDataException("Gift dependency preparation exceeds its ordinary template budget");
        }
        _definitions=definitions.ToImmutable();_templates=templates.ToImmutable();_unavailable=unavailable.ToImmutable();
        _attachTypes=attachTypes.ToImmutable();
        _specialProducts=specialProducts.ToImmutable();
        _tickets=tickets.ToImmutable();
        _levelCapsules=capsules.ToImmutable();
        _classTickets=classTickets.ToImmutable();
        _prepared.UnionWith(prepared);return _definitions.Count;
    }

    private ImmutableHashSet<uint> ReadEpicPieces()
    {
        if(_resources.OptionalText("etc/epicpieceinfo.etc") is not {} text)return [];
        string block=CommerceResourceTexts.Block(text,"equipment piece drop info");
        var pairs=GiftResourceScript.Integers(CommerceResourceTexts.Section(block,"piece list").Trim());
        if(pairs.Length%2!=0||pairs.Contains(0u))throw new InvalidDataException("Epic book requires equipment and piece pairs");
        var pieces=pairs.Where((_,index)=>index%2==1).ToImmutableHashSet();
        if(pieces.Count!=pairs.Length/2)throw new InvalidDataException("Epic book has duplicate piece identities");
        return pieces;
    }

    private static bool PermanentThirdAvatarModel(string value)
    {
        // The special factory independently validates every flag and socket after this policy selection.
        var rows=Regex.Matches(value,@"\G\s*(\d+)\s+\d+\s+\d+\s+\d+\s+\d+\s+\d+\s+\d+(?:\s+`\[[^\]]+\]`)*");
        int consumed=rows.Count==0?0:rows[^1].Index+rows[^1].Length;
        return rows.Count>=3 && rows[2].Groups[1].Value=="0" && string.IsNullOrWhiteSpace(value[consumed..]);
    }

    public static LocalGiftBoxDefinition Parse(LocalItemTemplate template,string definition,
        Func<uint,uint,string?,LocalGiftBoxReward> resolve,
        Func<uint,uint,uint,long,LocalGiftBoxReward>? resolveSpecial=null)
        =>Parse(template,definition,resolve,resolveSpecial,isClient110:false);

    internal static LocalGiftBoxDefinition Parse(LocalItemTemplate template,string definition,
        Func<uint,uint,string?,LocalGiftBoxReward> resolve,
        Func<uint,uint,uint,long,LocalGiftBoxReward>? resolveSpecial,bool isClient110)
    {
        if(isClient110)definition=LocalPvfItemTemplates.NormalizeGmFields(definition);
        var script=new GiftResourceScript(definition);string type=script.Section("stackable type");
        if(LocalPvfRandomGiftPools.IsRandomType(type))return ParseRandom(template,script,resolve,resolveSpecial,isClient110);
        if(!IsSelectionType(type) && type!="`[usable cera package]` 0")
            throw new InvalidDataException("Gift use requires an unsupported fixed or selection type");
        var categories=ImmutableArray.CreateBuilder<LocalGiftBoxCategory>();int rewardCount=0;
        var coordinatesSeen=new Dictionary<(uint Index,uint SubIndex),int>();
        var top=new List<GiftResourceScript.Field>();
        for(int at=0;at<script.Fields.Count;at++)
        {
            var field=script.Fields[at];
            if(field.Name!="booster select category"){top.Add(field);continue;}
            int end=at+1;while(end<script.Fields.Count && script.Fields[end].Name!="/booster select category")end++;
            if(end==script.Fields.Count)throw new InvalidDataException("Gift selection category is not closed");
            if(categories.Count>=MaximumCategories)throw new InvalidDataException("Gift has too many selection categories");
            var coordinates=GiftResourceScript.Integers(field.Value);
            if(coordinates.Length!=2 || coordinates.Any(n=>n>byte.MaxValue))
                throw new InvalidDataException("Gift selection category coordinates are unsupported or duplicated");
            var coord=(coordinates[0],coordinates[1]);
            int replaceIndex=-1;
            if(coordinatesSeen.TryGetValue(coord,out int existingIndex))
            {
                // 110CN 官方脚本（如 490033768 成长型史诗防具套装礼盒）对未开放转职存在重复空占位类别块；
                // 仅允许跳过重复空块或用非空块覆盖空占位块，非空重复坐标仍严格拒绝。
                if(isClient110 && end==at+1)
                {
                    at=end;
                    continue;
                }
                if(isClient110 && categories[existingIndex].Rewards.IsEmpty)
                    replaceIndex=existingIndex;
                else
                    throw new InvalidDataException("Gift selection category coordinates are unsupported or duplicated");
            }
            var upgradeFields=new Dictionary<string,string>();
            var forcedAvatarAbilities=new Dictionary<uint,byte>();
            byte separateUpgrade=0;
            var rewards=ImmutableArray.CreateBuilder<LocalGiftBoxReward>();var required=ImmutableArray.CreateBuilder<uint>();string? reason=null;
            for(int inner=at+1;inner<end;inner++)
            {
                var child=script.Fields[inner];
                if(child.Name.StartsWith('/'))
                {
                    if(child.Value.Length!=0)reason??="Gift category has content after a closing field";
                    continue;
                }
                if(child.Name=="default select")
                {
                    try
                    {
                        uint[] defaultValues=GiftResourceScript.Integers(child.Value);
                        if(defaultValues[0]!=defaultValues.Length-1 || defaultValues.Skip(1).Any(v=>v==uint.MaxValue)
                            || defaultValues.Skip(1).Distinct().Count()!=defaultValues.Length-1)
                            throw new InvalidDataException("Gift default-selection identities are invalid");
                        required.AddRange(defaultValues.Skip(1));
                    }
                    catch(InvalidDataException ex){reason??=ex.Message;}
                    continue;
                }
                if(child.Name is "booster equipment upgrade" or "random probability" or "broadcast upgrade")
                {
                    if(!upgradeFields.TryAdd(child.Name,child.Value))reason??="Repeated gift equipment upgrade field";
                    if(child.Name=="random probability" && (inner+1>=end || script.Fields[inner+1].Name!="/random probability"))
                        reason??="Gift upgrade probability table is not closed";
                    continue;
                }
                if(isClient110 && child.Name is "booster equipment grade" or "max mythology grade" or "recommend")
                {
                    if(child.Value.Length>0)
                    {
                        try{_ = GiftResourceScript.Integers(child.Value);}
                        catch(InvalidDataException ex){reason??=ex.Message;}
                    }
                    continue;
                }
                if(isClient110 && child.Name=="booster equipment separate")
                {
                    try
                    {
                        uint forgeVal=GiftResourceScript.Integers(child.Value).Single();
                        if(forgeVal<=8)separateUpgrade=(byte)forgeVal;
                    }
                    catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException){reason??=ex.Message;}
                    continue;
                }
                if(isClient110 && child.Name=="force insert avatar option")
                {
                    if(inner+1>=end || script.Fields[inner+1].Name!="/force insert avatar option")
                    {reason??="Gift force-insert-avatar-option block is not closed";continue;}
                    try
                    {
                        uint[] pairsData=GiftResourceScript.Integers(child.Value,true);
                        if(pairsData.Length%2!=0)throw new InvalidDataException("Gift force-insert-avatar-option tuple width is invalid");
                        for(int i=0;i<pairsData.Length;i+=2)
                        {
                            if(pairsData[i+1]<=byte.MaxValue)forcedAvatarAbilities[pairsData[i]]=(byte)pairsData[i+1];
                        }
                    }
                    catch(InvalidDataException ex){reason??=ex.Message;}
                    continue;
                }
                if(isClient110 && child.Name is "impossible contents" or "hide booster info" or "item category"
                    or "possible job and grow type" or "booster category name" or "action usable place"
                    or "purchase limit" or "need material")
                {
                    continue;
                }
                bool pairs=child.Name is "etc" or "equipment" or "stackable" or "creature" || (isClient110 && child.Name=="cera");
                bool avatars=child.Name=="avatar";
                if(!pairs && !avatars){reason??="Gift category field is unsupported: "+child.Name;continue;}
                if(inner+1>=end || script.Fields[inner+1].Name!="/"+child.Name)
                {reason??="Gift category reward field is not closed: "+child.Name;continue;}
                if(avatars && isClient110)
                {
                    long[] signedValues;
                    try{signedValues=ParseAvatarTupleValues110(child.Value);}
                    catch(InvalidDataException ex){reason??=ex.Message;continue;}
                    if(signedValues.Length%4!=0){reason??="Gift category reward tuple width is unsupported";continue;}
                    for(int i=0;i<signedValues.Length;i+=4)
                    {
                        long rawId=signedValues[i],rawCount=signedValues[i+1],rawModel=signedValues[i+2],rawPeriod=signedValues[i+3];
                        if(rawId<=0 || rawId>=uint.MaxValue || rawCount<=0 || rawCount>uint.MaxValue || rawModel<0 || rawModel>uint.MaxValue
                            || rawPeriod<int.MinValue || rawPeriod>int.MaxValue)
                        {reason??="Gift category reward identity or quantity is invalid";continue;}
                        long normalizedPeriod=rawPeriod==-1?0:rawPeriod;
                        if(++rewardCount>MaximumRewards)throw new InvalidDataException("Gift has too many rewards");
                        rewards.Add(resolveSpecial is not null
                            ?resolveSpecial((uint)rawId,(uint)rawCount,(uint)rawModel,normalizedPeriod)
                            :resolve((uint)rawId,(uint)rawCount,"Avatar reward requires its independent complete detail and option selection"));
                    }
                    continue;
                }
                uint[] values;
                try{values=GiftResourceScript.Integers(child.Value,true);}
                catch(InvalidDataException ex){reason??=ex.Message;continue;}
                int stride=avatars?4:2;
                if(values.Length%stride!=0){reason??="Gift category reward tuple width is unsupported";continue;}
                for(int i=0;i<values.Length;i+=stride)
                {
                    if(values[i]==uint.MaxValue || avatars && values[i]==0 || values[i+1]==0)
                    {reason??="Gift category reward identity or quantity is invalid";continue;}
                    if(++rewardCount>MaximumRewards)throw new InvalidDataException("Gift has too many rewards");
                    rewards.Add(avatars && resolveSpecial is not null
                        ?resolveSpecial(values[i],values[i+1],values[i+2],values[i+3])
                        :resolve(values[i],values[i+1],avatars?"Avatar reward requires its independent complete detail and option selection":null));
                }
            }
            if(forcedAvatarAbilities.Count>0)
            {
                for(int i=0;i<rewards.Count;i++)
                {
                    if(rewards[i].SpecialProduct is {Template.Kind:LocalSpecialItemKind.Avatar}
                        && forcedAvatarAbilities.TryGetValue(rewards[i].TemplateId,out byte forcedAbility))
                        rewards[i]=rewards[i] with {FixedAbility=forcedAbility};
                }
            }
            if(upgradeFields.Count>0)
            {
                try
                {
                    var upgrades=ParseUpgrades(upgradeFields);
                    byte? broadcast=upgradeFields.TryGetValue("broadcast upgrade",out var broadcastText)?checked((byte)GiftResourceScript.Integers(broadcastText).Single()):null;
                    if(broadcast>31)throw new InvalidDataException("Gift upgrade broadcast threshold is outside the native range");
                    for(int i=0;i<rewards.Count;i++)
                    {
                        bool validUpgradeTarget=isClient110
                            ?rewards[i].Template is {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment}
                            :rewards[i].Template is {PvfGiftItem:true,Kind:not LocalItemKind.Stackable};
                        if(!validUpgradeTarget)
                            throw new InvalidDataException("Gift upgrade requires a complete ordinary equipment reward");
                        rewards[i]=rewards[i] with {Upgrades=upgrades,BroadcastUpgrade=broadcast};
                    }
                }
                catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException or OverflowException)
                {reason??="Gift equipment upgrade is invalid: "+ex.Message;}
            }
            if(separateUpgrade!=0)
            {
                for(int i=0;i<rewards.Count;i++)
                {
                    if(rewards[i].Template is {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment})
                        rewards[i]=rewards[i] with {Forge=separateUpgrade};
                }
            }
            if(rewards.Count==0)reason??="Gift selection category has no supported reward syntax";
            if(rewards.Select(r=>r.TemplateId).Distinct().Count()!=rewards.Count)
                reason??="Gift category repeats a reward identity that the native selection cannot distinguish";
            if(required.Any(id=>!rewards.Any(r=>r.TemplateId==id)))reason??="Gift default selection is absent from its reward category";
            var builtCategory=new LocalGiftBoxCategory(rewards.ToImmutable(),required.ToImmutable()){Index=(byte)coordinates[0],SubIndex=(byte)coordinates[1],UnavailableReason=reason};
            if(replaceIndex>=0)categories[replaceIndex]=builtCategory;
            else
            {
                coordinatesSeen[coord]=categories.Count;
                categories.Add(builtCategory);
            }
            at=end;
        }
        var source=ParseSource(top,type,resolve,template.MinimumLevel,isClient110,template.TemplateId);
        if(type=="`[usable cera package]` 0")
        {
            if(categories.Count!=0)throw new InvalidDataException("Fixed gift unexpectedly has selection categories");
            int packageAt=top.FindIndex(f=>f.Name=="package data");
            if(packageAt<0 || packageAt+1>=top.Count || top[packageAt+1].Name!="/package data")
                throw new InvalidDataException("Fixed gift package data is not closed");
            uint[] values=GiftResourceScript.Integers(script.Section("package data"));
            if(values.Length%2!=0 || values.Length/2>MaximumRewards)throw new InvalidDataException("Fixed gift reward tuple width or count is invalid");
            var rewards=ImmutableArray.CreateBuilder<LocalGiftBoxReward>();
            for(int i=0;i<values.Length;i+=2)
            {
                if(values[i]==uint.MaxValue || values[i+1]==0)throw new InvalidDataException("Fixed gift reward identity or quantity is invalid");
                rewards.Add(resolve(values[i],values[i+1],null));
            }
            return new(template,-1,[new(rewards.ToImmutable(),[])]){Materials=source.Materials,UsableFrom=source.UsableFrom,Usage=source.Usage,MaximumLevel=source.MaximumLevel,
                SetDisjointInstanceType=source.DisjointRestricted,SetBanTransportStone=source.BanTransportStone,OptionLevelRule=source.OptionLevelRule,Client110Verified=isClient110};
        }
        if(categories.Count==0)throw new InvalidDataException("Gift selection categories are absent");
        uint[] count=GiftResourceScript.Integers(script.Section("booster selection num"));
        if(count.Length!=1 || count[0]>255)throw new InvalidDataException("Gift selection count is unsupported");
        string categoryShape=script.Section("booster category num");
        if(categoryShape.Length!=0)
        {
            uint[] shape=GiftResourceScript.Integers(categoryShape);
            bool singleCount110=isClient110 && shape.Length==1 && shape[0] is >=1 and <=256;
            if(!singleCount110 && (shape[0]>2 || shape.Length!=shape[0]+1))throw new InvalidDataException("Gift category dimension grammar is unsupported");
            uint first=singleCount110?shape[0]:shape[0]==0?1:Math.Max(1,shape[1]),second=singleCount110||shape[0]<2?1:Math.Max(1,shape[2]);
            bool outOfDeclared=coordinatesSeen.Keys.Any(c=>c.Index>=first || c.SubIndex>=second);
            bool outOfHardBound=coordinatesSeen.Keys.Any(c=>c.Index>=256 || c.SubIndex>=256);
            if(first>256 || second>256 || outOfHardBound || (!isClient110 && outOfDeclared))
                throw new InvalidDataException("Gift category coordinates exceed their declared dimensions");
        }
        if(RuneSelectionMarker(top,type,isClient110))
        {
            var runeRewards=categories.SelectMany(c=>c.Rewards).ToArray();
            if(runeRewards.Length==0 || runeRewards.Any(r=>r.SpecialProduct?.Template is not {Kind:LocalSpecialItemKind.RuneTotem,Rune:{Group:1,Rarity:3}}))
                throw new InvalidDataException("Talisman selection action requires complete Pandemonium unique talisman rewards");
        }
        // These exact legacy boxes promise unlimited equipment exchanges while
        // omitting the explicit epic flag. The condensed chaos quest box uses
        // the same native acquisition bit as its ordinary/guide raid boosters.
        // Neither source may lend eligibility to other double-restricted gifts.
        bool purifiedSoul=template.TemplateId==10313457,condensedChaos=template.TemplateId==490021465;
        bool legacyExchange=purifiedSoul||condensedChaos;
        if(legacyExchange && (count[0]!=1||!source.DisjointRestricted||!source.BanTransportStone
            ||categories.SelectMany(category=>category.Rewards).Any(reward=>reward.Count!=1
                ||reward.Template?.Kind!=LocalItemKind.Equipment||reward.SpecialProduct is not null||reward.Wallet is not null)))
            throw new InvalidDataException("Legacy exchange box differs from its complete ordinary single-equipment acquisition contract");
        if(condensedChaos&&categories.SelectMany(category=>category.Rewards).Any(reward=>
            reward.Template is not {WornSlotIsNative:true,MinimumLevel:100} equipment
                ||!LocalOzmaFilmVariants.SupportsSlot(equipment.WornSlot)))
            throw new InvalidDataException("Condensed chaos box requires its native level100 Ozma equipment parts");
        return new(template,(int)count[0],categories.ToImmutable()){Materials=source.Materials,UsableFrom=source.UsableFrom,Usage=source.Usage,MaximumLevel=source.MaximumLevel,
            SetEpicExchangeInstanceType=source.EpicExchange||legacyExchange,SetDisjointInstanceType=source.DisjointRestricted,SetBanTransportStone=source.BanTransportStone,
            OptionLevelRule=source.OptionLevelRule,Client110Verified=isClient110};
    }

    private static LocalGiftBoxDefinition ParseRandom(LocalItemTemplate template,GiftResourceScript script,
        Func<uint,uint,string?,LocalGiftBoxReward> resolve,Func<uint,uint,uint,long,LocalGiftBoxReward>? resolveSpecial,bool isClient110)
    {
        int begin=-1,end=-1;
        for(int i=0;i<script.Fields.Count;i++)
            if(script.Fields[i].Name=="booster info")
            {
                if(begin>=0)throw new InvalidDataException("Random gift has ambiguous booster-info blocks");
                begin=i;
            }
            else if(script.Fields[i].Name=="/booster info")
            {
                if(end>=0)throw new InvalidDataException("Random gift has ambiguous booster-info endings");
                end=i;
            }
        if(begin<0 || end<=begin || script.Fields[begin].Value.Length!=0 || script.Fields[end].Value.Length!=0)
            throw new InvalidDataException("Random gift complete booster-info block is absent");
        var top=script.Fields.Take(begin).Concat(script.Fields.Skip(end+1)).ToArray();
        var source=ParseSource(top,script.Section("stackable type"),resolve,template.MinimumLevel,isClient110,template.TemplateId);
        var pools=LocalPvfRandomGiftPools.Parse(script.Fields.Skip(begin+1).Take(end-begin-1).ToArray(),resolve,resolveSpecial,isClient110);
        ValidateLotteryPresentation(top,pools,isClient110);
        // The legacy ushort job mask cannot represent the archer (job 16).
        bool archerOnly=isClient110 && template.TemplateId==490713901 && script.Section("usable job")=="`[archer]`";
        return new(template,-1,[]){ArcherOnly=archerOnly,RandomUse=true,RandomPools=pools,Materials=source.Materials,UsableFrom=source.UsableFrom,Usage=source.Usage,MaximumLevel=source.MaximumLevel,
            SetEpicExchangeInstanceType=source.EpicExchange,SetDisjointInstanceType=source.DisjointRestricted,SetBanTransportStone=source.BanTransportStone,
            OptionLevelRule=source.OptionLevelRule,Client110Verified=isClient110};
    }

    private static void ValidateLotteryPresentation(IReadOnlyList<GiftResourceScript.Field> fields,ImmutableArray<LocalGiftBoxRandomPool> pools,bool isClient110=false)
    {
        string[] names=["lottery ani type","lottery ani info","lottery jackpot","booster message show item","confirm to use item"];
        if(!fields.Any(field=>names.Contains(field.Name,StringComparer.Ordinal)))return;
        string Read(string name,bool closed=false)
        {
            var matches=fields.Where(field=>field.Name==name).ToArray();
            if(matches.Length!=1)throw new InvalidDataException("Lottery presentation field is absent or repeated: "+name);
            var field=matches[0];
            if(closed&&(fields.Count(end=>end.Name=="/"+name)!=1||!fields.Any(end=>end.Name=="/"+name&&end.Start==field.End&&end.Value.Length==0)))
                throw new InvalidDataException("Lottery presentation block is not closed: "+name);
            return field.Value;
        }
        var rewards=pools.SelectMany(pool=>pool.Entries).Where(entry=>entry.Weight>0).Select(entry=>entry.Reward.TemplateId).ToHashSet();
        // 110CN 节日神秘礼盒（如 2023 缘定永恒宝物神秘礼盒 490712686）仅携带开箱播报列表与播报模板，不含 2021 新春抽奖动画。
        bool hasLotteryAni=fields.Any(field=>field.Name is "lottery ani type" or "lottery ani info" or "lottery jackpot");
        if(isClient110 && !hasLotteryAni)
        {
            if(fields.Any(field=>field.Name=="booster message show item"))
            {
                uint[] shownOnly=GiftResourceScript.Integers(Read("booster message show item",true));
                if(shownOnly.Length==0||shownOnly.Length>255||shownOnly.Any(id=>!rewards.Contains(id)))
                    throw new InvalidDataException("Lottery presentation names rewards outside its complete pool");
            }
            if(fields.Any(field=>field.Name=="confirm to use item"))
            {
                string confirmMsg=Read("confirm to use item");
                if(confirmMsg.Length is <2 or >1024||confirmMsg[0]!='`'||confirmMsg[^1]!='`'||Regex.Matches(confirmMsg,"%s").Count!=2)
                    throw new InvalidDataException("Lottery confirmation presentation is unsupported");
            }
            return;
        }
        if(Read("lottery ani type")!="4")throw new InvalidDataException("Lottery animation type is unsupported");
        const string prefix="UI/Event/PackageAniBooster/PackageBox/";
        string expected="28 8 "+string.Join(" ",new[]{"00_newyear_box","01_start_newyear_A","01_start_newyear_B","02_loop_newyear_A","02_loop_newyear_B"}.Select(name=>"`"+prefix+name+".ani`"));
        if(!Regex.Replace(Read("lottery ani info",true),@"\s+"," ").Equals(expected,StringComparison.Ordinal))
            throw new InvalidDataException("Lottery animation definition differs from the supported package presentation");
        uint[] jackpot=GiftResourceScript.Integers(Read("lottery jackpot",true));
        uint[] shown=GiftResourceScript.Integers(Read("booster message show item",true));
        if(jackpot.Length==0||jackpot.Length>255||jackpot.Distinct().Count()!=jackpot.Length||jackpot.Any(id=>!rewards.Contains(id))||!shown.SequenceEqual(jackpot))
            throw new InvalidDataException("Lottery presentation names rewards outside its complete pool");
        string message=Read("confirm to use item");
        if(message.Length is <2 or >1024||message[0]!='`'||message[^1]!='`'||Regex.Matches(message,"%s").Count!=2)
            throw new InvalidDataException("Lottery confirmation presentation is unsupported");
    }

    private static (ImmutableArray<LocalGiftBoxMaterial> Materials,long? UsableFrom,LocalGiftBoxUsagePolicy? Usage,byte MaximumLevel,
        bool DisjointRestricted,bool BanTransportStone,bool EpicExchange,LocalClient110OptionLevelRule? OptionLevelRule) ParseSource(
        IReadOnlyList<GiftResourceScript.Field> fields,string type,Func<uint,uint,string?,LocalGiftBoxReward> resolve,byte minimumLevel,bool isClient110,uint sourceTemplateId=0)
    {
        bool allowedSelectionAction=RuneSelectionMarker(fields,type,isClient110)
            || isClient110 && Client110RandomOptionLevelAction(fields,type);
        foreach(var field in fields.Where(f=>!f.Name.StartsWith('/')))
            if(!AllowedSourceField(field.Name,type,isClient110) && !(allowedSelectionAction && field.Name=="action type"))
                throw new InvalidDataException("Gift use requires an unsupported source rule: "+field.Name);
        if(fields.Any(f=>f.Name.StartsWith('/') && f.Value.Length!=0))
            throw new InvalidDataException("Gift source has content after a closing field");
        string Unique(string name)
        {
            var found=fields.Where(f=>f.Name==name).ToArray();
            return found.Length switch {0=>"",1=>found[0].Value,_=>throw new InvalidDataException("Ambiguous gift source rule: "+name)};
        }
        bool EmptyFlag(string name)
        {
            bool present=fields.Any(f=>f.Name==name);
            if(present && Unique(name).Length!=0)throw new InvalidDataException("Gift instance restriction must be one empty flag: "+name);
            return present;
        }
        if(fields.Any(f=>f.Name=="raid booster item") &&
            (!uint.TryParse(Unique("raid booster item"),NumberStyles.None,CultureInfo.InvariantCulture,out uint raid)||raid==0))
            throw new InvalidDataException("Raid booster must identify a positive raid type");
        bool disjoint=EmptyFlag("set disjoint instance type"),banTransport=EmptyFlag("set ban transport stone");
        bool epicExchange=EmptyFlag("set epic exchange instance type");
        ValidatePlace(Unique("action usable place"),isClient110);
        // This is the source item's sale value, not a charge for opening it.
        // Keep the existing unsigned scalar contract used by ItemValue/PreheatItem.
        if(fields.Any(f=>f.Name=="value")
            && !uint.TryParse(Unique("value"),NumberStyles.None,CultureInfo.InvariantCulture,out _))
            throw new InvalidDataException("Gift source sale value must be one unsigned integer");
        byte maximumLevel=255;
        if(fields.Any(f=>f.Name=="maximum level"))
        {
            if(!uint.TryParse(Unique("maximum level"),NumberStyles.None,CultureInfo.InvariantCulture,out uint maximum)
                || maximum>255 || maximum<minimumLevel)
                throw new InvalidDataException("Gift maximum level is invalid or below its minimum level");
            maximumLevel=(byte)maximum;
        }
        var materials=ImmutableArray.CreateBuilder<LocalGiftBoxMaterial>();
        if(fields.Any(f=>f.Name=="need material"))
        {
            string rawMaterials=Unique("need material");
            int begin=Enumerable.Range(0,fields.Count).Single(i=>fields[i].Name=="need material");
            if(begin+1>=fields.Count || fields[begin+1].Name!="/need material")
                throw new InvalidDataException("Gift material debit list is not closed");
            uint[] values=GiftResourceScript.Integers(rawMaterials);
            if(values.Length%2!=0 || values.Length/2>255)throw new InvalidDataException("Gift material debit tuple width or count is invalid");
            for(int i=0;i<values.Length;i+=2)
            {
                if(values[i] is 0 or uint.MaxValue || values[i+1]==0)throw new InvalidDataException("Gift material debit identity or quantity is invalid");
                materials.Add(new(values[i],values[i+1]));
            }
            if(materials.Select(m=>m.TemplateId).Distinct().Count()!=materials.Count)
                throw new InvalidDataException("Gift material debit list repeats an identity");
        }
        // The original purchase and its quota belong to the shop exchange. Opening
        // the transferable refund jar grants only the ordinary PVF booster result.
        if(fields.Any(f=>f.Name=="refund purchase item")
            && (!uint.TryParse(Unique("refund purchase item"),NumberStyles.None,CultureInfo.InvariantCulture,out uint refunded)
                ||materials.Count!=1||materials[0]!=new LocalGiftBoxMaterial(refunded,1)))
            throw new InvalidDataException("Refund jar must name its single traded purchase item");
        long? usableFrom=null;string raw=Unique("usable datetime");
        if(raw.Length!=0)
        {
            if(!Regex.IsMatch(raw,@"^`\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}`$")
                || !DateTime.TryParseExact(raw.Trim('`'),"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
                throw new InvalidDataException("Gift usable-from absolute time is malformed");
            long seconds=new DateTimeOffset(DateTime.SpecifyKind(date,DateTimeKind.Unspecified),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
            if(seconds is <=0 or >int.MaxValue)throw new InvalidDataException("Gift usable-from time exceeds the native range");
            usableFrom=seconds;
        }
        // AF044: token4130 ->052F1149 fills resource+78;03B07EB0 copies it
        // to instance+358; NPC purchase04A9B2A0 consumes these price pairs.
        // Validate purchase metadata, but do not charge an owned box a second time.
        var optionLevelRule=isClient110?ParseClient110OptionLevelRule(fields,type,sourceTemplateId):null;
        return([],usableFrom,LocalPvfGiftUsagePolicies.Parse(fields,resolve,isClient110),maximumLevel,disjoint,banTransport,epicExchange,optionLevelRule);
    }

    internal static LocalClient110OptionLevelRule? ParseClient110OptionLevelActionValue(string trimmed,uint sourceTemplateId)
    {
        if(string.IsNullOrWhiteSpace(trimmed))return null;
        var match=Regex.Match(trimmed,
            @"^`\[(?:create random option level|special option create random option level)\]`\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)(?:\s+-?\d+)*$",
            RegexOptions.CultureInvariant);
        if(!match.Success)return null;
        int gid=int.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture);
        int rarity=int.Parse(match.Groups[2].Value,CultureInfo.InvariantCulture);
        int col=int.Parse(match.Groups[3].Value,CultureInfo.InvariantCulture);
        if(gid<=0 || col<0)return null;
        // 110CN 实证：客户端 PVF 的 randomoptiondropvalue.etc 中 gid=98 在 col=10 插入了韩服 30~40 区间列，
        // 国服特供 490xxxxxx 礼盒（如 490713519 固定 75 级礼盒配 98 4 14）沿用不含该列的索引，需 +1 对齐。
        if(sourceTemplateId>=490_000_000u && gid==98 && col is >=10 and <=15)
            col++;
        return new LocalClient110OptionLevelRule(gid,rarity,col);
    }

    private static LocalClient110OptionLevelRule? ParseClient110OptionLevelRule(
        IReadOnlyList<GiftResourceScript.Field> fields,string type,uint sourceTemplateId)
    {
        if(!Client110RandomOptionLevelAction(fields,type))return null;
        string trimmed=fields.Single(f=>f.Name=="action type").Value.Trim();
        return ParseClient110OptionLevelActionValue(trimmed,sourceTemplateId);
    }

    private static long[] ParseAvatarTupleValues110(string value)
    {
        if(value.Length==0)return [];
        if(!Regex.IsMatch(value,@"^-?\d+(?:\s+-?\d+)*$"))
            throw new InvalidDataException("Gift avatar integer list grammar is unsupported");
        return value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Select(v=>long.TryParse(v,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long n)?n:
                throw new InvalidDataException("Gift avatar integer is outside the supported range")).ToArray();
    }

    private static bool Client110RandomOptionLevelAction(IReadOnlyList<GiftResourceScript.Field> fields,string type)
    {
        var actions=fields.Where(f=>f.Name=="action type").ToArray();
        if((type is not ("`[booster selection]` 0" or "`[booster]` 0" or "`[booster]` 1" or "`[booster random]` 0" or "`[usable cera package]` 0")) || actions.Length!=1)
            return false;
        string trimmed=actions[0].Value.Trim();
        if(!Regex.IsMatch(trimmed,@"^`\[(?:create random option level|special option create random option level)\]`(?:\s+-?\d+)+$",RegexOptions.CultureInvariant)
            && !Regex.IsMatch(trimmed,@"^`\[(?:multi create random option level|territory combat item)\]`(?:\s+-?\d+)*$",RegexOptions.CultureInvariant))
            return false;
        int at=Enumerable.Range(0,fields.Count).Single(i=>fields[i].Name=="action type");
        return fields.Count(f=>f.Name=="/action type")==1 && at+1<fields.Count && fields[at+1].Name=="/action type" && fields[at+1].Value.Length==0;
    }

    private static bool RuneSelectionMarker(IReadOnlyList<GiftResourceScript.Field> fields,string type,bool isClient110=false)
    {
        var actions=fields.Where(f=>f.Name=="action type").ToArray();
        if(actions.Length==0)return false;
        if(isClient110 && Client110RandomOptionLevelAction(fields,type))return false;
        if(type!="`[booster selection]` 0" || actions.Length!=1 || actions[0].Value!="`[rune random box]` 1 5")
            throw new InvalidDataException("Gift selection action is outside the verified talisman selection UI contract");
        int at=Enumerable.Range(0,fields.Count).Single(i=>fields[i].Name=="action type");
        if(fields.Count(f=>f.Name=="/action type")!=1 || at+1>=fields.Count || fields[at+1].Name!="/action type" || fields[at+1].Value.Length!=0)
            throw new InvalidDataException("Talisman selection action must be one complete closed block");
        return true;
    }
    private static bool AllowedSourceField(string name,string type,bool isClient110=false)=>name switch
    {
        "name" or "name2" or "explain" or "flavor text" or "grade" or "rarity" or "usable job" or "attach type"
            or "minimum level" or "maximum level" or "icon" or "icon mark" or "icon marks" or "field image" or "stackable type" or "item group name"
            or "move wav" or "weight" or "price" or "value" or "stack limit" or "expiration date" or "booster category name"
            or "default select auto job and growType" or "default select auto growType"
            or "hide booster info" or "item category" or "impossible contents" or "npc gift disallowance"
            or "color tag explain" or "confirm to use" or "open confirm window on use" or "additional effect ani"
            or "item drop effect" or "item info to show together" or "recommend" or "recommand mark booster"
            or "suitable job" or "action usable place" or "need material" or "usable datetime" or "usable period"
            or "cool time" or "cooltime group" or "sub type" or "usable place"
            or "purchase limit" or "daily purchase limit" or "reset daily purchase item" or "reset monthly purchase item"
            or "purchase minimum level" or "use custom buy confirm msg"
            or "restrict buy level cashshop" or "npc buy on special weekdays" or "sell restriction servers" or "bidding start price"
            or "avatar package preview info" or "avatar booster preview" or "trade limit" or "trade limit max"=>true,
        // Pure display/UI metadata added in 110CN gift boxes (category labels, auto-select UI hints, broadcast/preview text).
        "add str" or "add category by str" or "add category by index" or "add category by index multiple"
            or "booster category name renewal" or "booster hide second category"
            or "booster auto select second category by growtype" or "booster category autoget from job"
            or "extension default select auto job and growType option" or "default select auto armor"
            or "dont draw trade limit icon mark" or "open confirm ui path" or "open confirm input message"
            or "show booster equipment grade" or "show booster equipment upgrade" or "show booster equipment separate"
            or "big window booster" or "dictionary text" or "scheduled flavor text"
            or "drop epic bim effect" or "broadcast type" or "use broadcast" or "open broadcasting info" or "booster message item"
            or "book of change package avatar preview" or "web download item icon index"
            or "deal recommend booster" or "use container booster result window" or "disable open at once"
            or "mileage item version" or "sell date limit item" or "level up spec target character buy alert"
            or "is event item" or "possible job and grow type" or "fix upgrade"
            or "usable expired item" or "category" or "only pass character" or "trade only auction"
            or "set trade limit" or "action usable server type" or "minimum fame value" or "seria welcome"
            or "random option unseal" or "impossible job and grow type" or "monster collection piece"
            or "booster material" or "booster result period restrict item" or "dungeon and life"
            or "monthly delete" or "is private server" or "instantly open" or "medal"
            or "usable first growtype" or "effect maintenance" or "action usable condition"
            or "string data" or "packagable" or "convert boost item" or "custom ability grade"
            or "only use level up spec target character" or "variable need material" or "material count" or "materials"
            or "upgrade ticket group no"
            or "minimum rank" or "smart drop group id"
            or "force insert avatar option" or "equipment random option" when isClient110=>true,
        // These source deadlines are parsed by LocalPvfGiftItemTemplates and enforced on the saved instance.
        "daily delete item" or "weekly delete item" or "fatiguetime monthly delete"=>true,
        "booster category num" or "booster selection num"=>IsSelectionType(type),
        "set epic exchange instance type"=>IsSelectionType(type)||type=="`[booster]` 0",
        "set disjoint instance type" or "set ban transport stone"=>true,
        "raid booster item"=>type=="`[booster]` 0"||(isClient110&&IsSelectionType(type)),
        "refund purchase item"=>type=="`[booster]` 0",
        "package data"=>type=="`[usable cera package]` 0",
        "lottery ani type" or "lottery ani info" or "lottery jackpot" or "booster message show item" or "confirm to use item"=>LocalPvfRandomGiftPools.IsRandomType(type),
        _=>LocalPvfGiftUsagePolicies.IsField(name)
    };
    private static bool IsSelectionType(string type)=>type is "`[booster selection]` 0" or "`[booster selection]` 6";
    private sealed record OneShotEquipmentBoxTable(
        ImmutableDictionary<uint,(uint EquipmentGroup,uint EmblemGroup,uint MonsterCardGroup)> Combinations,
        ImmutableDictionary<uint,ImmutableArray<(string Slot,uint EquipmentId)>> EquipmentGroups,
        ImmutableDictionary<uint,ImmutableDictionary<string,uint>> MonsterCardGroups);

    internal static bool TryParseOneShotBoxKey(string actionSection,out uint boxKey)
    {
        boxKey=0;
        if(string.IsNullOrWhiteSpace(actionSection))return false;
        var match=Regex.Match(actionSection.Trim(),@"^`\[one shot equipment box\]`\s+(\d+)$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
        return match.Success && uint.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out boxKey);
    }

    private LocalGiftBoxDefinition? ResolveOneShotEquipmentBox(LocalItemTemplate template,uint boxKey,Func<uint,LocalGiftBoxReward> resolveEquip)
    {
        if(_oneShotBoxes is null)
        {
            string? text=_resources.OptionalText("etc/oneshotequipmentbox.cos");
            _oneShotBoxes=text is null
                ?new(ImmutableDictionary<uint,(uint,uint,uint)>.Empty,ImmutableDictionary<uint,ImmutableArray<(string,uint)>>.Empty,ImmutableDictionary<uint,ImmutableDictionary<string,uint>>.Empty)
                :ParseOneShotEquipmentBoxTable(text);
        }
        if(!_oneShotBoxes.Combinations.TryGetValue(boxKey,out var combo)
            || !_oneShotBoxes.EquipmentGroups.TryGetValue(combo.EquipmentGroup,out var equips)
            || equips.IsDefaultOrEmpty)
            return null;
        _oneShotBoxes.MonsterCardGroups.TryGetValue(combo.MonsterCardGroup,out var cards);
        var rewards=ImmutableArray.CreateBuilder<LocalGiftBoxReward>(equips.Length);
        foreach(var (slot,equipId) in equips)
        {
            var reward=resolveEquip(equipId);
            if(cards is not null && cards.TryGetValue(slot,out uint cardId) && cardId!=0)
                reward=reward with {Enchantment=cardId};
            rewards.Add(reward);
        }
        return new(template,-1,[new(rewards.ToImmutable(),[])]){OneShotEquipmentBox=true,Client110Verified=_resources.BudgetPolicy.IsClient110};
    }

    private static OneShotEquipmentBoxTable ParseOneShotEquipmentBoxTable(string text)
    {
        static string SectionBody(string source,string tag)
        {
            var m=Regex.Match(source,@"\["+Regex.Escape(tag)+@"\](.*?)\[/"+Regex.Escape(tag)+@"\]",
                RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2));
            return m.Success?m.Groups[1].Value:"";
        }
        var combos=ImmutableDictionary.CreateBuilder<uint,(uint,uint,uint)>();
        var comboNums=Regex.Matches(SectionBody(text,"group combination"),@"\d+").Select(m=>uint.Parse(m.Value,CultureInfo.InvariantCulture)).ToArray();
        for(int i=0;i+3<comboNums.Length;i+=4)
            combos[comboNums[i]]=(comboNums[i+1],comboNums[i+2],comboNums[i+3]);

        var equipGroups=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<(string,uint)>>();
        foreach(Match grp in Regex.Matches(SectionBody(text,"equipment group"),@"\[group\](.*?)\[/group\]",
            RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2)))
        {
            string body=grp.Groups[1].Value;
            var keyMatch=Regex.Match(body,@"\[key\]\s*(\d+)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            if(!keyMatch.Success || !uint.TryParse(keyMatch.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint key))continue;
            var list=ImmutableArray.CreateBuilder<(string,uint)>();
            foreach(Match row in Regex.Matches(SectionBody(body,"list"),@"`\[([^\]]+)\]`\s+(\d+)",RegexOptions.CultureInvariant))
            {
                if(uint.TryParse(row.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id) && id>0)
                    list.Add((row.Groups[1].Value.Trim().ToLowerInvariant(),id));
            }
            if(list.Count>0)equipGroups[key]=list.ToImmutable();
        }

        var cardGroups=ImmutableDictionary.CreateBuilder<uint,ImmutableDictionary<string,uint>>();
        foreach(Match grp in Regex.Matches(SectionBody(text,"monster card group"),@"\[group\](.*?)\[/group\]",
            RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2)))
        {
            string body=grp.Groups[1].Value;
            var keyMatch=Regex.Match(body,@"\[key\]\s*(\d+)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            if(!keyMatch.Success || !uint.TryParse(keyMatch.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint key))continue;
            var map=ImmutableDictionary.CreateBuilder<string,uint>(StringComparer.OrdinalIgnoreCase);
            foreach(Match row in Regex.Matches(SectionBody(body,"list"),@"`\[([^\]]+)\]`\s+(\d+)",RegexOptions.CultureInvariant))
            {
                if(uint.TryParse(row.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id) && id>0)
                    map[row.Groups[1].Value.Trim().ToLowerInvariant()]=id;
            }
            if(map.Count>0)cardGroups[key]=map.ToImmutable();
        }

        return new(combos.ToImmutable(),equipGroups.ToImmutable(),cardGroups.ToImmutable());
    }
    private static void ValidatePlace(string place,bool isClient110=false)
    {
        if(place.Length==0)return;
        var matches=System.Text.RegularExpressions.Regex.Matches(place,@"`\[[^\]]+\]`");
        string residue=System.Text.RegularExpressions.Regex.Replace(place,@"`\[[^\]]+\]`","");
        if(!string.IsNullOrWhiteSpace(residue) || matches.Count==0
            || matches.Any(m=>m.Value is not ("`[seria room]`" or "`[village]`" or "`[dont use assult]`")
                && !(isClient110 && m.Value is "`[dungeon]`" or "`[dont open]`" or "`[pvp]`"))
            || (!isClient110 && !matches.Any(m=>m.Value=="`[village]`")))
            throw new InvalidDataException("Gift usable-place restriction is unsupported");
    }
}
