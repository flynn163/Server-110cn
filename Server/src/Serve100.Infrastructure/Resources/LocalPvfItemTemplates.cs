using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public readonly record struct LocalItemRequirementToken(byte Type,int Value,string? Text=null);

/// <summary>Only ordinary typed instances with confirmed container/core semantics. Get never loads PVF.</summary>
public sealed partial class LocalPvfItemTemplates : ILocalItemTemplates, ILocalMagicSealCatalog, ILocalPotionCatalog, ILocalInventoryDiscardCatalog, ILocalExperienceItemCatalog, ILocalFatigueItemCatalog, ILocalLevelTicketCatalog, ILocalRidingPotionCatalog
{
    // Preparation visits many item definitions. Keep these new grammar checks out of
    // Regex's small shared cache so they do not evict the ordinary item parser's patterns.
    private static readonly Regex QualificationField=new(@"(?im)^\[/?required(?: job)? skill\]");
    private static readonly Regex QualificationStart=new(@"(?im)^\[required job skill\][ \t]*$");
    private static readonly Regex QualificationEnd=new(@"(?im)^\[/required job skill\][ \t]*$");
    private static readonly Regex LegacyQualificationField=new(@"(?im)^\[/?required skill\]");
    private static readonly Regex LegacyQualificationStart=new(@"(?im)^\[required skill\][ \t]*$");
    private static readonly Regex TitleEquipmentType=new(@"^`\[title name\]`(?:\s+\d+)?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static bool HasQualificationField(string definition)=>QualificationField.IsMatch(definition);
    private readonly object _gate=new();
    private readonly CommerceResourceTexts _resources;
    private readonly LocalPvfMagicSealCatalog _magicSeal;
    private readonly LocalPvfPotionCatalog _potions;
    private readonly LocalExperienceItemResources _experienceItems=new();
    private readonly LocalLevelTicketResources _levelTickets=new();
    private readonly LocalFatigueItemResources _fatigueItems=new();
    private volatile Dictionary<uint,LocalItemTemplate> _templates=[];
    private ImmutableDictionary<uint,string> _mythologyResources=ImmutableDictionary<uint,string>.Empty;
    private ImmutableDictionary<uint,string> _bindOnWear=ImmutableDictionary<uint,string>.Empty;
    private ImmutableDictionary<uint,LocalInventoryDiscardDefinition> _discard=ImmutableDictionary<uint,LocalInventoryDiscardDefinition>.Empty;
    public LocalTeleportCatalog Teleports {get;}
    public LocalPvfItemTemplates(PvfResourceProvider resources)
    {
        _resources=new(resources);
        _magicSeal=new(_resources);
        _potions=new(actor=>_resources.TryResolve("aicharacter",actor) is not null);
        Teleports=new(resources);
    }
    private sealed record PreparedOrdinaryTemplate(LocalItemTemplate? Template);
    public int Prepare(IEnumerable<uint> ids)
    {
        lock(_gate)
        {
        // Publish only after the whole batch is prepared. Batches containing
        // already registered or unsupported items need no replacement dictionary.
        Dictionary<uint,LocalItemTemplate>? next=null;
        ImmutableDictionary<uint,LocalInventoryDiscardDefinition>.Builder? nextDiscard=null;
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        var pending=new List<(uint Id,string Path,bool Equipment)>();
        var existing=_templates;
        foreach(uint id in ids.Distinct())
        {
            if(existing.ContainsKey(id))continue;
            string? path=_resources.TryResolve("equipment",id);bool equipment=path is not null;
            path??=_resources.TryResolve("stackable",id);if(path is null)continue;
            pending.Add((id,path,equipment));
        }
        if(pending.Count==0)return existing.Count;
        (uint Id,string Path,bool Equipment,string Definition,string? Hash,LocalItemTemplate? Template) ParseOne((uint Id,string Path,bool Equipment) entry)
        {
            var (id,path,equipment)=entry;
            string definition=_resources.Text(path);
            string? lazyHash=null;
            string Hash()=>lazyHash??=_resources.Hash(path);
            bool masteryCapsule=isClient110&&!equipment&&LocalExperienceBookResources.IsMasteryCapsule(definition);
            bool title=false;
            // Old ordinary-template snapshots synthesized 45-point title durability.
            // Fence only titles; malformed definitions still reach the normal parser rejection.
            if(equipment)
                try{title=TitleEquipmentType.IsMatch(CommerceResourceTexts.Section(definition,"equipment type").Trim());}
                catch(InvalidDataException){}
            string cacheKind = title ? isClient110?"ordinary-title-template-110-v1":"ordinary-title-template-v1"
                : id == LocalClient110GrowthRules.BakalWeaponEffectTicketTemplate
                ? "ordinary-template-bakal-effect-v1" : masteryCapsule ? "ordinary-template-110-achievement-capsule-v2"
                : isClient110 ? "ordinary-template-110-v9" : "ordinary-template";
            var parsed=_resources.Cached(cacheKind,id.ToString(CultureInfo.InvariantCulture)+"|"+path,()=>
            {
                string hash=Hash();
                try
                {
                var tokens=HasQualificationField(definition)?_resources.WeaponRequirementTokens(path):null;
                var template=!equipment&&definition.Contains("[teleport potion]",StringComparison.Ordinal)
                    &&new GiftResourceScript(definition).Section("stackable type")=="`[teleport potion]` 0"
                    ?ParseGm(id,false,definition,hash,tokens)!
                    :!equipment&&(LocalPvfPotionCatalog.IsOculusPotion(id)||LocalPrionPotionRules.IsItem(id)||LocalWisdomBuffPotionRules.IsItem(id)||LocalExperienceBookResources.IsBook(id)||LocalAuctionItemRules.DailyTicket(id)||id==490014289||id is LocalEquipmentCraftCatalog.TextureVoucherTemplateId or LocalEquipmentCraftCatalog.InheritanceVoucherTemplateId||id is LocalAmalgamationCore.ScentTemplateId or 10312876 or 10309021 or 10316031 or 10313061
                        ||masteryCapsule
                        ||id is 490021192 or 490709590 or 490709415 or 490023505 or LocalRaidEffectCoinExecutor.Item
                        ||definition.Contains("`[portable texture change]`",StringComparison.Ordinal)
                        ||definition.Contains("[stack in account common item inventory]",StringComparison.Ordinal)
                        ||definition.Contains("[daily delete item]",StringComparison.OrdinalIgnoreCase)
                        ||definition.Contains("[weekly delete item]",StringComparison.OrdinalIgnoreCase)
                        ||definition.Contains("[fatiguetime monthly delete]",StringComparison.OrdinalIgnoreCase)
                        ||definition.Contains("[trade limit]",StringComparison.Ordinal)
                            &&(definition.Contains("[expiration date]",StringComparison.Ordinal)||definition.Contains("[usable period]",StringComparison.Ordinal)))
                    ?LocalPvfGiftItemTemplates.Parse(id,false,definition,hash,tokens):Parse(id,equipment,definition,hash,tokens,isClient110);
                return new PreparedOrdinaryTemplate(template);
                }
                catch(InvalidDataException)
                {
                    var card=equipment?null:PrepareExistingCard(id,definition,hash);
                    if(card is not null)return new PreparedOrdinaryTemplate(card);
                    if(isClient110)
                    {
                        try
                        {
                            var tokens=HasQualificationField(definition)?_resources.WeaponRequirementTokens(path):null;
                            return new PreparedOrdinaryTemplate(ParseGm(id,equipment,definition,hash,tokens));
                        }
                        catch(InvalidDataException){ }
                    }
                    return new PreparedOrdinaryTemplate(null);
                }
            });
            return (id,path,equipment,definition,lazyHash,parsed.Template);
        }
        void Merge((uint Id,string Path,bool Equipment,string Definition,string? Hash,LocalItemTemplate? Template) row)
        {
            string? lazyHash=row.Hash;
            string Hash()=>lazyHash??=_resources.Hash(row.Path);
            if(row.Equipment)Teleports.PrepareAura(row.Id,row.Definition,Hash());
            if(row.Template is not {} parsedTemplate)
            {
                if(!row.Equipment&&!_discard.ContainsKey(row.Id)&&LocalPvfInventoryDiscard.ParseLegacyMainBagCompass(row.Id,row.Definition,Hash()) is {} legacyCompass)
                    (nextDiscard??=_discard.ToBuilder())[row.Id]=legacyCompass;
                return;
            }
            var prepared=WithOzmaFilmVariants(parsedTemplate);
            if(isClient110&&prepared.UsableJobs!=ushort.MaxValue
                &&CommerceResourceTexts.Block(row.Definition,"usable job").Contains("[archer]",StringComparison.OrdinalIgnoreCase))
                prepared=prepared with {ArcherPermitted=true};
            RememberEquipmentRules(prepared,row.Definition);
            (next??=new Dictionary<uint,LocalItemTemplate>(_templates))[row.Id]=prepared;
            if(row.Equipment&&row.Definition.Contains("[random option]",StringComparison.OrdinalIgnoreCase))
                _magicSeal.Prepare(row.Id,row.Definition,Hash());
            _potions.Prepare(prepared,row.Definition,isClient110);
            _experienceItems.Prepare(prepared,row.Definition,isClient110);
            _levelTickets.Prepare(prepared,row.Definition,isClient110);
            Teleports.Prepare(prepared,row.Definition);
            _fatigueItems.Prepare(prepared,row.Definition,isClient110);
            if(LocalPvfInventoryDiscard.Parse(prepared,row.Definition,isClient110) is {} discard)(nextDiscard??=_discard.ToBuilder())[row.Id]=discard;
        }
        if(pending.Count>128)ResourcePreparationBatch.Run(pending,ParseOne,Merge);
        else foreach(var entry in pending)Merge(ParseOne(entry));
        if(nextDiscard is not null)_discard=nextDiscard.ToImmutable();
        if(next is not null)_templates=next;
        return _templates.Count;
        }
    }
    private static LocalItemTemplate? PrepareExistingCard(uint id,string definition,string hash)
    {
        try
        {
            if(!definition.Contains("`monster card`",StringComparison.Ordinal)||IsOculusMonsterCard(id)||IsRubyMonsterCard(id))return null;
            var script=new GiftResourceScript(definition);
            if(!LocalCardUpgradeCatalog.IsCard(script)||script.Section("trade limit max").Length!=0)return null;
            string attach=script.Section("attach type");
            string limit=script.Section("trade limit");
            if(!((attach is "`[trade]`" or "`[free]`" && limit.Length==0)
                || attach=="`[account]`" && (limit.Length==0 || Regex.IsMatch(limit,@"^0\s+`\[account\]`$"))))
                return null;
            // Reuse the complete acquisition template so reloading a prepared card
            // agrees with instances already granted through gift or GM acquisition.
            return ParseGm(id,false,definition,hash);
        }
        catch(InvalidDataException){return null;}
    }
    public LocalItemTemplate? Get(uint template)
    {
        if(_templates.TryGetValue(template,out var found))return found;
        if(!_resources.BudgetPolicy.IsClient110||_resources.TryResolve("stackable",template) is null)return null;
        Prepare([template]);
        return _templates.GetValueOrDefault(template);
    }
    public bool IsMythology(LocalItemTemplate saved)=>saved.Kind==LocalItemKind.Equipment
        &&_mythologyResources.TryGetValue(saved.TemplateId,out var hash)&&hash==saved.ResourceHash;
    public bool IsConsumableBagItem(LocalItemTemplate saved)
    {
        if(saved.Kind!=LocalItemKind.Stackable)return false;
        var prepared=Get(saved.TemplateId)??GetGm(saved.TemplateId);
        if(prepared is null&&_resources.BudgetPolicy.IsClient110&&_resources.TryResolve("stackable",saved.TemplateId) is not null)
        {
            try{PrepareGm(saved.TemplateId);prepared=GetGm(saved.TemplateId);}
            catch(InvalidDataException){}
        }
        return prepared is {Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120}
            &&prepared.ResourceHash==saved.ResourceHash;
    }
    public bool BindsOnWear(LocalItemTemplate saved)=>saved.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
        &&_bindOnWear.TryGetValue(saved.TemplateId,out var hash)&&hash==saved.ResourceHash;
    internal static bool HasWearLimit110(string definition)
        =>definition.Contains("[account equipped not trade]",StringComparison.Ordinal)
            &&CommerceResourceTexts.Section(definition,"attach type").Trim().Length==0
            &&Regex.IsMatch(CommerceResourceTexts.Section(definition,"trade limit").Trim(),
                @"^1\s+`\[account equipped not trade\]`$",RegexOptions.CultureInvariant);
    private void RememberEquipmentRules(LocalItemTemplate template,string definition)
    {
        if(template.Kind==LocalItemKind.Equipment&&CommerceResourceTexts.Section(definition,"rarity").Trim()=="7")
            _mythologyResources=_mythologyResources.SetItem(template.TemplateId,template.ResourceHash);
        if(_resources.BudgetPolicy.IsClient110&&template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
            &&HasWearLimit110(definition))
            _bindOnWear=_bindOnWear.SetItem(template.TemplateId,template.ResourceHash);
    }
    public LocalInventoryDiscardDefinition? GetDiscard(uint template)
    {
        if(_discard.TryGetValue(template,out var found))return found;
        if(!_resources.BudgetPolicy.IsClient110)return null;
        Prepare([template]);
        return _discard.GetValueOrDefault(template);
    }
    public LocalPotionDefinition? GetPotion(uint template)
    {
        if(_potions.GetPotion(template) is {} found)return found;
        if(!_resources.BudgetPolicy.IsClient110)return null;
        Prepare([template]);
        return _potions.GetPotion(template);
    }
    public LocalExperienceItemDefinition? GetExperienceItem(uint template)
    {
        if(_experienceItems.GetExperienceItem(template) is {} found)return found;
        if(!_resources.BudgetPolicy.IsClient110)return null;
        Prepare([template]);
        return _experienceItems.GetExperienceItem(template);
    }
    public LocalLevelTicketDefinition? GetLevelTicket(uint template)
    {
        if(_levelTickets.GetLevelTicket(template) is {} found)return found;
        if(!_resources.BudgetPolicy.IsClient110)return null;
        Prepare([template]);
        return _levelTickets.GetLevelTicket(template);
    }
    public LocalFatigueItemDefinition? GetFatigueItem(uint template)
    {
        if(_fatigueItems.GetFatigueItem(template) is {} found)return found;
        if(!_resources.BudgetPolicy.IsClient110)return null;
        Prepare([template]);
        return _fatigueItems.GetFatigueItem(template);
    }
    public void RegisterGiftTemplates(IEnumerable<LocalItemTemplate> templates)
    {
        lock(_gate)
        {
        var next=new Dictionary<uint,LocalItemTemplate>(_templates);
        foreach(var supplied in templates)
        {
            var template=WithOzmaFilmVariants(supplied);
            if(!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Prepared gift template is invalid");
            if(next.TryGetValue(template.TemplateId,out var existing) && existing!=template)
            {
                bool client110SameSource=_resources.BudgetPolicy.IsClient110
                    &&existing.Kind==template.Kind&&existing.ResourceHash==template.ResourceHash;
                if(!AddsGiftLifetime(existing,template)&&!MatchesRentalBase(existing,template)&&!client110SameSource)
                    throw new InvalidDataException($"Gift acquisition differs from the prepared ordinary template: {template.TemplateId}");
                // Gift definitions own their complete creation policy. Keep existing shop/quest acquisition
                // contracts and saved templates intact instead of changing every unrelated grant path.
                PrepareDiscard(existing);
                continue;
            }
            if(existing is null && template.Kind!=LocalItemKind.Stackable)
            {
                // Registering a gift dependency must not bypass ordinary equipment preparation.
                string path=_resources.Resolve("equipment",template.TemplateId);
                _magicSeal.Prepare(template.TemplateId,_resources.Text(path),_resources.Hash(path));
            }
            next[template.TemplateId]=template;
            PrepareDiscard(template);
            if(template.Kind==LocalItemKind.Stackable && template.FirstBagSlot==65)
            {
                string definition=_resources.Text(_resources.Resolve("stackable",template.TemplateId));
                bool isClient110=_resources.BudgetPolicy.IsClient110;
                _potions.Prepare(template,definition,isClient110);
                _experienceItems.Prepare(template,definition,isClient110);
                _levelTickets.Prepare(template,definition,isClient110);
                Teleports.Prepare(template,definition);
                _fatigueItems.Prepare(template,definition,isClient110);
            }
        }
        _templates=next;
        }
    }
    private void PrepareDiscard(LocalItemTemplate template)
    {
        string path=_resources.Resolve(template.Kind==LocalItemKind.Stackable?"stackable":"equipment",template.TemplateId);
        string definition=_resources.Text(path);RememberEquipmentRules(template,definition);
        if(LocalPvfInventoryDiscard.Parse(template,definition,_resources.BudgetPolicy.IsClient110) is {} discard)
            _discard=_discard.SetItem(template.TemplateId,discard);
    }
    private static bool AddsGiftLifetime(LocalItemTemplate existing,LocalItemTemplate gift)
        =>!existing.PvfGiftItem && gift.PvfGiftItem && gift with
        {
            PvfGiftItem=false,ResourceExpiration=null,RelativeLifetimeSeconds=0,DailyDeletion=false,WeeklyDeletionDay=null,FatigueTimeMonthlyDeletion=false,InitialSealed=false
        }==existing;
    private static bool MatchesRentalBase(LocalItemTemplate existing,LocalItemTemplate ordinary)
        =>existing.RentalWeapon&&existing.PvfGiftItem&&existing.RelativeLifetimeSeconds==86400
            &&existing with {RentalWeapon=false,PvfGiftItem=false,RelativeLifetimeSeconds=0}==ordinary;
    public LocalMagicSealDefinition? GetMagicSeal(uint template)=>_magicSeal.GetMagicSeal(template);
    public IEnumerable<uint> PreparedTemplateIds=>_templates.Keys;
    public static LocalItemTemplate Parse(uint id,bool equipment,string definition,string hash,
        IReadOnlyList<LocalItemRequirementToken>? tokens=null,bool isClient110=false)
    {
        definition=definition.Replace("\r","");
        if(LocalMedalInventory.GuardianGemId(id))
            return LocalPvfGuardianGemTemplates.Parse(id,equipment,definition,hash);
        if(LocalQuestRewardItems.IsCollection(id))
            return LocalQuestRewardItems.Collection(id,equipment,definition,hash);
        if(id==10162711)return LocalQuestRewardItems.AlicesSpice(equipment,definition,hash);
        if(!equipment&&(CommerceResourceTexts.Section(definition,"hp recovery").Length!=0
                ||CommerceResourceTexts.Section(definition,"mp recovery").Length!=0
                ||CommerceResourceTexts.Section(definition,"active status recovery").Length!=0
                ||CommerceResourceTexts.Section(definition,"stat change").Length!=0)
            &&Regex.IsMatch(definition,@"(?im)^\[(daily delete item|weekly delete item|fatiguetime monthly delete|usable period|expiration date)\][ \t]*$"))
            throw new InvalidDataException("Recovery item requires complete lifetime acquisition metadata");
        if(!equipment && LocalPvfCashDisguiseTemplates.IsSupported(id))
            return LocalPvfCashDisguiseTemplates.Parse(id,definition,hash);
        if(!equipment && LocalPvfCashPackageUse.IsSupportedReward(id))
            return LocalPvfCashPackageUse.ParseReward(id,definition,hash);
        if(!equipment && CommerceResourceTexts.Section(definition,"stackable type").Trim()=="`[usable cera package]` 0")
            return LocalPvfCashPackageTemplates.Parse(id,definition,hash);
        string? emblemTarget=id switch {>=2500000 and <=2500004=>"`[A socket]`",>=2510000 and <=2510004=>"`[B socket]`",
            >=2520000 and <=2520004=>"`[C socket]`",>=2530000 and <=2530004=>"`[D socket]`",_=>null};
        bool emblem=emblemTarget is not null;
        bool questWeapon=LocalPvfQuestRewardWeapons.Validate(id,equipment,definition);
        bool monsterCard=!equipment&&MonsterCard(definition);
        bool portableTool=!equipment&&CommerceResourceTexts.Section(definition,"stackable type").Trim()=="`[town and dungeon]` 0"
            &&Regex.IsMatch(CommerceResourceTexts.Section(definition,"action type"),@"`\[portable (?:upgrade|amplify|inherit)\]`",RegexOptions.IgnoreCase);
        string stkTypeTrim=equipment?"":CommerceResourceTexts.Section(definition,"stackable type").Trim();
        bool unlimitedOwl=!equipment&&stkTypeTrim=="`[unlimited waste]` 0"
            &&CommerceResourceTexts.Section(definition,"cooltime group").Trim()=="70"
            &&!definition.Contains("[action type]",StringComparison.OrdinalIgnoreCase);
        bool bakalWeaponEffectTicket=!equipment&&id==LocalClient110GrowthRules.BakalWeaponEffectTicketTemplate
            &&Client110GrowthCatalog.IsBakalWeaponEffectTicket(id,new GiftResourceScript(definition));
        bool ordinarySpecialWaste=!equipment&&(stkTypeTrim is "`[avatar gift]` 0"
            || stkTypeTrim=="`[waste]` 0" && (definition.Contains("[item change]",StringComparison.OrdinalIgnoreCase)
                || definition.Contains("背景画面",StringComparison.Ordinal)));
        var avatarConditions=equipment&&definition.Contains("[avatar count in my pocket]",StringComparison.Ordinal)
            ?FieldsInScope(definition,"avatar count in my pocket",["/if"])
                .Where(field=>Regex.IsMatch(field.Value,@"^`(?:<|>|<=|>=)`\s+[0-9]+$")
                    &&int.TryParse(field.Value[(field.Value.LastIndexOf('`')+1)..].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out _))
                .Select(field=>field.Start).ToHashSet():[];
        foreach(Match tag in Regex.Matches(definition,@"(?im)^\[([^/\]\r\n]+)\][ \t]*$"))
            if(!(emblem && tag.Groups[1].Value.Equals("avatar emblem target type",StringComparison.OrdinalIgnoreCase))
                && !(ordinarySpecialWaste && tag.Groups[1].Value.Equals("avatar gift type",StringComparison.OrdinalIgnoreCase))
                && !avatarConditions.Contains(tag.Index)
                && !tag.Groups[1].Value.Equals("required skill",StringComparison.OrdinalIgnoreCase)
                && !tag.Groups[1].Value.Equals("required job skill",StringComparison.OrdinalIgnoreCase)
                && Regex.IsMatch(tag.Groups[1].Value,@"(?i)expiration|expiry|usable period|daily delete item|weekly delete item|fatiguetime monthly delete|avatar|creature|artifact|package|contract|required skill|required job skill|stack in account common item inventory"))
                throw new InvalidDataException("Item requires unsupported expiry, special detail or permission rules");
        uint minimum=Integer(CommerceResourceTexts.Section(definition,"minimum level"),1,255,fallback:1);
        uint jobsMask32=JobsMask32(CommerceResourceTexts.Section(definition,"usable job"));
        ushort jobs=JobsFromMask32(jobsMask32);
        // This admits purchase/storage of the pinned Daphne shop's ordinary
        // emblem core. Its enchant/socket resource effects remain unapplied.
        if(emblem && (equipment || minimum!=1 || jobs!=ushort.MaxValue
            || CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[avatar emblem]` 0"
            || CommerceResourceTexts.Section(definition,"minimum level").Trim()!="1"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`"
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[trade delete]`"
            || CommerceResourceTexts.Section(definition,"avatar emblem target type").Trim()!=emblemTarget))
            throw new InvalidDataException("Shop emblem requires its exact pinned ordinary core and permission shape");
        int sharedSubtype=id switch {3033 or 3034 or 3035 or 3036=>4,3037=>2,3262=>8,3051 or 3052=>10,
            10100115 or 10100116 or 10099773 or 10099774 or 10099775 or 10158124=>0,_=>-1};
        bool sharedMaterial=sharedSubtype>=0;
        bool elementCrystal=id is 3166 or 3167;
        // The level-100 farming material rows use the same ordinary
        // tradeable mineral-material shape as the already supported
        // 10313057 entry.  Keep all three PVF dungeon materials in this
        // ordinary template owner so the PVF completion catalog can prepare
        // them from secretshop.etc instead of silently dropping the rows.
        // Upgrade failure returns share the verified free-trade material shape
        // with contradictory crystals; both must exist before risky attempts.
        bool upgradeMaterial=id is 3242 or 3243 or 3244;
        bool craftMaterial=upgradeMaterial || id is 10313056 or 10313057 or 10313058 or 10313060;
        // 仅纳入无周期删除标记的 110CN 军团/团本普通材料；
        // 4 种带 [weekly delete item] 4 的勇者光迹 (10332475/10336319/10338517/10350727) 必须走 LocalPvfGiftItemTemplates 保留周删期限。
        bool legionEndgameMaterial=id is 10334652 or 10334653
            or 10336284 or 10336285 or 10337789
            or 10338507 or 10338508 or 10338518
            or 10345004 or 10345005 or 10345006
            or 10350666 or 10350667 or 10350728 or 10351577;
        bool oculusCard=!equipment&&OculusMonsterCard(id,definition,minimum,jobs);
        string? awakeningMaterialGroup=id switch {3137=>"`cloth stuff`",3141 or 3146=>"`animal stuff`",
            3150 or 3160=>"`mineral stuff`",3155=>"`stuff etc`",_=>null};
        if(awakeningMaterialGroup is not null && (equipment || minimum!=1 || jobs!=ushort.MaxValue
            || CommerceResourceTexts.Section(definition,"minimum level").Trim()!="1"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`"
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[free]`"
            || CommerceResourceTexts.Section(definition,"item group name").Trim()!=awakeningMaterialGroup
            || CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[material]` 1"))
            throw new InvalidDataException("Awakening hand-in material requires its verified ordinary material shape");
        if(craftMaterial && (equipment || minimum!=1 || jobs!=ushort.MaxValue
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!=(upgradeMaterial?"`[free]`":"`[trade]`")
            || CommerceResourceTexts.Section(definition,"item group name").Trim()!=(upgradeMaterial?"`stuff etc`":"`mineral stuff`")
            || CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[material]` 1"))
            throw new InvalidDataException("Craft material requires its verified ordinary material and attachment shape");
        if(legionEndgameMaterial && (equipment || minimum!=1 || jobs!=ushort.MaxValue
            || CommerceResourceTexts.Section(definition,"attach type").Trim() is not ("`[trade]`" or "`[account]`" or "`[free]`")
            || CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[material]` 1"))
            throw new InvalidDataException("110CN legion/endgame material requires its verified ordinary material shape");
        // The pinned rare/unique disassembly products use ordinary material
        // cores and personal bag slots; subtype 1 is not a special detail owner.
        if(elementCrystal && (equipment || minimum!=1 || jobs!=ushort.MaxValue
            || CommerceResourceTexts.Section(definition,"minimum level").Trim()!="1"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`"
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[free]`"
            || CommerceResourceTexts.Section(definition,"item group name").Trim()!="`element stuff`"
            || CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[material]` 1"))
            throw new InvalidDataException("Element crystal requires its exact pinned ordinary material shape");
        if(sharedMaterial && (equipment || minimum!=1 || jobs!=ushort.MaxValue
            || CommerceResourceTexts.Section(definition,"minimum level").Trim()!="1"
            || CommerceResourceTexts.Section(definition,"usable job").Trim()!="`[all]`"
            || CommerceResourceTexts.Section(definition,"attach type").Trim()!=(sharedSubtype==0?"`[account]`":"`[free]`")
            || sharedSubtype!=0 && CommerceResourceTexts.Section(definition,"item group name").Trim()!=(sharedSubtype==10?"`cloth stuff`":"`cube stuff`")))
            throw new InvalidDataException("Shared material requires its exact pinned permission and classification shape");
        bool finishPointRecovery=!equipment&&(id is 6500 or 6501);
        ushort first,last,worn=ushort.MaxValue,durability=0;uint limit;LocalItemKind kind;
        if(equipment)
        {
            string type=CommerceResourceTexts.Section(definition,"equipment type").Trim();
            var match=Regex.Match(type,@"^`\[([^\]]+)\]`(?:\s+\d+)?$");if(!match.Success)throw new InvalidDataException("Equipment type grammar unsupported");
            string label=match.Groups[1].Value.ToLowerInvariant();
            // Pinned100 CharacterPackets.ActorSlot converts source internal slots into the native worn space.
            worn=label switch {"weapon"=>12,"title name"=>13,"coat"=>14,"shoulder"=>15,"pants"=>16,"waist"=>18,"shoes"=>17,
                "amulet"=>19,"wrist"=>20,"ring"=>21,"support"=>22,"magic stone"=>23,"earring"=>25,"flag"=>32,
                "support weapon"=>24,"name tag"=>30,"charm"=>31,"talisman"=>34,"talisman addition"=>35,"talisman third"=>36,
                _=>throw new InvalidDataException("Special equipment requires an independent detail owner")};
            kind=label=="weapon"?LocalItemKind.Weapon:LocalItemKind.Equipment;first=9;last=64;limit=1;
            // Titles, accessories and special equipment have no native durability; do not synthesize 45/45.
            bool durabilityFree=label is "title name" or "amulet" or "wrist" or "ring" or "support" or "magic stone" or "earring";
            durability=checked((ushort)Integer(CommerceResourceTexts.Section(definition,"durability"),durabilityFree || label is "flag" or "weapon"?0u:1u,ushort.MaxValue,fallback:durabilityFree?0u:45u));
        }
        else
        {
            string type=CommerceResourceTexts.Section(definition,"stackable type").Trim();
            var match=Regex.Match(type,@"^`\[([^\]]+)\]`\s+(0|1|2|4|8|10)$");if(!match.Success)throw new InvalidDataException("Stackable type grammar unsupported");
            if(match.Groups[2].Value=="1" && !elementCrystal && !craftMaterial && !legionEndgameMaterial && !oculusCard && !monsterCard && awakeningMaterialGroup is null &&
                !(match.Groups[1].Value.Equals("waste",StringComparison.OrdinalIgnoreCase)&&(finishPointRecovery||BasicRecoveryPotion(definition))))
                throw new InvalidDataException("Stackable subtype requires a verified ordinary material template");
            if(sharedMaterial && (!match.Groups[1].Value.Equals("material",StringComparison.OrdinalIgnoreCase)
                || match.Groups[2].Value!=sharedSubtype.ToString(CultureInfo.InvariantCulture)))
                throw new InvalidDataException("Shared material type differs from its exact pinned template");
            if(!sharedMaterial && (match.Groups[2].Value is "2" or "8" or "10"))
                throw new InvalidDataException("Stackable subtype requires an unsupported material/detail owner");
            if(!sharedMaterial && match.Groups[2].Value=="4" &&
                (!match.Groups[1].Value.Equals("waste",StringComparison.OrdinalIgnoreCase) || !BasicRecoveryPotion(definition)))
                throw new InvalidDataException("Stackable subtype requires an unsupported use/detail owner");
            (int start,int end)=match.Groups[1].Value.ToLowerInvariant() switch
            {"waste"=>(65,120),"material"=>(121,176),"material expert job"=>(233,288),"quest"=>(177,232),
                // Acquisition retains the ordinary stack core. Actual use is
                // independently authorized by the prepared bead/card catalog.
                "enchant waste" when match.Groups[2].Value=="0"=>(65,120),
                "avatar emblem" when emblem=>(289,360),
                "avatar gift" when ordinarySpecialWaste=>(65,120),
                "etc" when ordinarySpecialWaste=>(65,120),
                "town and dungeon" when portableTool=>(65,120),
                "unlimited waste" when LocalCommunicatorResources.SupportsItem(id,definition,hash,isClient110)||unlimitedOwl||bakalWeaponEffectTicket=>(65,120),
                _=>throw new InvalidDataException("Stackable requires an unsupported use/detail owner")};
            first=(ushort)start;last=(ushort)end;
            kind=LocalItemKind.Stackable;limit=Integer(CommerceResourceTexts.Section(definition,"stack limit"),1,uint.MaxValue,fallback:uint.MaxValue);
        }
        var qualification=ParseQualification(definition,kind,jobsMask32,tokens,questWeapon);
        bool archerPermitted=jobsMask32!=uint.MaxValue&&(jobsMask32&(1u<<16))!=0;
        var template=new LocalItemTemplate(id,kind,first,last,worn,limit,durability,(byte)minimum,jobs,hash)
            {WornSlotIsNative=kind==LocalItemKind.Equipment,WeaponQualification=qualification,MonsterCard=monsterCard,ArcherPermitted=archerPermitted};
        if(unlimitedOwl)template=template with {PvfGiftItem=true};
        if(monsterCard||oculusCard||!equipment && CommerceResourceTexts.Section(definition,"stackable type").Trim()=="`[enchant waste]` 0")
        {
            string trade=CommerceResourceTexts.Section(definition,"trade limit").Trim();
            if(trade.Length!=0)
            {
                if(!Regex.IsMatch(trade,@"^1\s+`\[account\]`$")
                    || CommerceResourceTexts.Section(definition,"attach type").Trim() is not ("" or "`[free]`"))
                    throw new InvalidDataException(monsterCard?"Monster card trade policy requires its native account-bound shape":"Enchant bead trade policy requires its existing verified fresh-instance shape");
                template=template with {PvfGiftItem=true,AccountAfterFirstTrade=true,TradePolicy=new(1,true,hash)};
            }
        }
        if(!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Ordinary item template is invalid");
        if(finishPointRecovery)_=LocalPvfPotionCatalog.Parse(template,definition);
        return template;
    }
    // These nine acquired Oculus cards use the established personal profession
    // bag and fresh-instance first-trade policy. Card use/upgrading is a separate
    // owner; this does not turn cards into directly usable enchant beads.
    internal static bool IsOculusMonsterCard(uint id)=>OculusMonsterCardIndex(id)!=0;
    internal static bool IsRubyMonsterCard(uint id)=>id is 10320036 or 10320038 or 10320040;
    private static bool MonsterCard(string definition)
        =>CommerceResourceTexts.Section(definition,"item category").Trim()=="`monster card`"
            &&CommerceResourceTexts.Section(definition,"stackable type").Trim()=="`[material expert job]` 1"
            &&CommerceResourceTexts.Section(definition,"sub type").Trim()=="1"
            &&CommerceResourceTexts.Section(definition,"attach type").Trim().Length==0;
    private static uint OculusMonsterCardIndex(uint id)=>id switch {10312955=>526,10312957=>527,10312959=>528,
        10312985=>530,10312987=>529,10312989=>532,10312991=>531,10312993=>533,10312995=>534,_=>0};
    private static bool OculusMonsterCard(uint id,string definition,uint minimum,ushort jobs)
    {
        if(OculusMonsterCardIndex(id)==0)return false;
        return PinnedMonsterCard(id,definition,minimum,jobs);
    }
    private static bool PinnedMonsterCard(uint id,string definition,uint minimum,ushort jobs)
    {
        uint cardIndex=OculusMonsterCardIndex(id);
        if(cardIndex==0)cardIndex=id switch {10320036=>668,10320038=>669,10320040=>670,_=>0};
        if(cardIndex==0)return false;
        if(minimum!=1||jobs!=ushort.MaxValue
            ||new GiftResourceScript(definition).Fields.Any(field=>Regex.IsMatch(field.Name,
                @"(?i)usable period|trade limit max|spend trade|expiry|expiration|daily delete|weekly delete|monthly delete|create date|seal count|packagable"))
            ||CommerceResourceTexts.Section(definition,"stackable type").Trim()!="`[material expert job]` 1"
            ||CommerceResourceTexts.Section(definition,"sub type").Trim()!="1"
            ||CommerceResourceTexts.Section(definition,"int data").Trim()!=cardIndex.ToString(CultureInfo.InvariantCulture)
            ||CommerceResourceTexts.Section(definition,"item category").Trim()!="`monster card`"
            ||CommerceResourceTexts.Section(definition,"attach type").Trim().Length!=0
            ||!Regex.IsMatch(CommerceResourceTexts.Section(definition,"trade limit").Trim(),@"^1\s+`\[account\]`$"))
            throw new InvalidDataException("Monster card differs from its verified personal-bag and first-trade acquisition shape");
        return true;
    }
    private static LocalWeaponQualification ParseQualification(string definition,LocalItemKind kind,uint jobsMask32,
        IReadOnlyList<LocalItemRequirementToken>? tokens,bool pinnedQuest)
    {
        const string open="[required job skill]",close="[/required job skill]";
        int starts=QualificationStart.Matches(definition).Count;
        int ends=QualificationEnd.Matches(definition).Count;
        if(LegacyQualificationField.IsMatch(definition)
            ||tokens?.Any(t=>t.Type==3&&t.Text is "[required skill]" or "[/required skill]")==true)
        {
            if(starts!=0||ends!=0||tokens?.Any(t=>t.Type==3&&t.Text is open or close)==true)
                throw new InvalidDataException("Weapon cannot combine scalar and per-job skill qualifications");
            return ParseLegacyQualification(definition,kind,jobsMask32,tokens,pinnedQuest);
        }
        if(starts==0 && ends==0)
        {
            if(HasQualificationField(definition) || tokens?.Any(t=>t.Type==3 && t.Text is open or close)==true)
                throw new InvalidDataException("Malformed or mismatched weapon qualification field");
            return LocalWeaponQualification.None;
        }
        if(kind!=LocalItemKind.Weapon || starts!=1 || ends!=1 || tokens is null)
            throw new InvalidDataException("Weapon required-job-skill field must be unique and native");
        int start=-1,end=-1;
        for(int i=0;i<tokens.Count;i++)if(tokens[i].Type==3)
        {
            if(tokens[i].Text==open){if(start!=-1)throw new InvalidDataException("Duplicate weapon requirement");start=i;}
            if(tokens[i].Text==close){if(end!=-1)throw new InvalidDataException("Duplicate weapon requirement close");end=i;}
        }
        if(start<0 || end<=start+1 || (end-start-1)%2!=0 || end+1<tokens.Count && tokens[end+1].Type!=3)
            throw new InvalidDataException("Weapon requirement must be a nonempty closed job/skill vector");
        var rows=new List<LocalWeaponJobSkill>();var seen=new HashSet<byte>();
        for(int i=start+1;i<end;i+=2)
        {
            var job=tokens[i];var skill=tokens[i+1];int ordinal=Array.FindIndex(JobLabels,x=>job.Text=="["+x+"]");
            if(job.Type!=6 || ordinal<0 || skill.Type!=0 || skill.Value is <=0 or >=512 || !seen.Add((byte)ordinal))
                throw new InvalidDataException("Weapon requirement has an unknown, duplicate or invalid literal/I32 pair");
            rows.Add(new((byte)ordinal,(ushort)skill.Value));
        }
        string expected=string.Join(" ",rows.Select(row=>$"`[{JobLabels[row.Job]}]` {row.Skill}"));
        string actual=CommerceResourceTexts.Section(definition,"required job skill");
        if(Regex.Replace(actual.Trim(),@"\s+"," ")!=expected)
            throw new InvalidDataException("Decoded weapon requirement differs from its complete native vector");
        return new(true,rows.OrderBy(x=>x.Job).ToImmutableArray());
    }
    private static LocalWeaponQualification ParseLegacyQualification(string definition,LocalItemKind kind,uint jobsMask32,
        IReadOnlyList<LocalItemRequirementToken>? tokens,bool pinnedQuest)
    {
        // Native token0FF8 reads one I32 into equipment resource+748; the
        // instance copies that static skill requirement from its template.
        // Reuse the typed equip checks for the PVF's allowed jobs. A weapon
        // may restrict one of these native families to a single job (for
        // example a deep-abyss buff weapon); do not require the entire family.
        string value=CommerceResourceTexts.Section(definition,"required skill").Trim();
        if(kind!=LocalItemKind.Weapon||LegacyQualificationStart.Matches(definition).Count!=1
            ||LegacyQualificationField.Matches(definition).Count!=1
            ||FieldsInScope(definition,"required skill",[]).Count!=1
            ||!ushort.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort skill)
            ||!LegacySkillJobs(skill,jobsMask32))
            throw new InvalidDataException("Legacy weapon skill differs from its verified native job family");
        if(tokens is null)
        {
            // Preserve the existing exact-resource quest reward contract. Its
            // template/job/skill tuple was already validated before this call;
            // generic drop and gift candidates always require native tokens.
            if(!pinnedQuest)throw new InvalidDataException("Legacy weapon skill requires its native I32 token");
        }
        else
        {
            var starts=Enumerable.Range(0,tokens.Count).Where(i=>tokens[i].Type==3&&tokens[i].Text=="[required skill]").ToArray();
            int at=starts.Length==1?starts[0]:-1;
            if(at<0||at+1>=tokens.Count||tokens[at+1].Type!=0||tokens[at+1].Value!=skill
                ||at+2<tokens.Count&&tokens[at+2].Type!=3
                ||tokens.Any(t=>t.Type==3&&t.Text=="[/required skill]"))
                throw new InvalidDataException("Legacy weapon skill text and native scalar do not agree");
        }
        var rows=Enumerable.Range(0,17).Where(job=>(jobsMask32&(1u<<job))!=0)
            .Select(job=>new LocalWeaponJobSkill((byte)job,skill)).ToImmutableArray();
        return rows.IsEmpty?LocalWeaponQualification.None:new(true,rows);
    }
    private static bool LegacySkillJobs(ushort skill,uint jobsMask32)
    {
        uint family=skill switch
        {
            33=>(1u<<0)|(1u<<9),95=>1u<<11,
            34=>(1u<<1)|(1u<<7),91=>(1u<<3)|(1u<<8)|(1u<<10),83=>1u<<6,
            35=>1u<<16,_=>0u
        };
        return jobsMask32!=0 && (jobsMask32&family)==jobsMask32;
    }
    private static IReadOnlyList<GiftResourceScript.Field> FieldsInScope(string definition,string name,string[] enclosing)
    {
        // Only an actual condition inside a closed [if] belongs to equipment
        // effects; an avatar acquisition/detail field stays unsupported.
        var fields=new GiftResourceScript(definition).Fields;
        var closes=fields.Where(field=>field.Name.StartsWith('/')).Select(field=>field.Name).ToHashSet(StringComparer.Ordinal);
        var scopes=new Stack<string>();var found=new List<GiftResourceScript.Field>();
        foreach(var field in fields)
        {
            if(field.Name.StartsWith('/'))
            {
                if(scopes.Count==0||scopes.Pop()!=field.Name)throw new InvalidDataException("Item field has an unmatched scope");
                continue;
            }
            if(field.Name==name&&scopes.SequenceEqual(enclosing))found.Add(field);
            if(closes.Contains("/"+field.Name))scopes.Push("/"+field.Name);
            else if(field.Name is "if" or "then" or "multiple then")throw new InvalidDataException("Item effect scope is incomplete");
        }
        if(scopes.Count!=0)throw new InvalidDataException("Item field has an incomplete scope");
        return found;
    }
    private static readonly string[] JobLabels=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage",
        "demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader","archer"];
    internal static int JobOrdinal(string label)=>Array.FindIndex(JobLabels,job=>job.Equals(label,StringComparison.OrdinalIgnoreCase));
    // Pinned PVF 1107/1113 use waste subtype 4 with the ordinary inventory core.
    // This qualifies acquisition and storage; item-use effects are a separate command.
    internal static bool BasicRecoveryPotion(string definition)
    {
        if(CommerceResourceTexts.Section(definition,"item group name").Trim() is not ("" or "`potion`") ||
            CommerceResourceTexts.Section(definition,"attach type").Trim()!="`[free]`")return false;
        string hp=CommerceResourceTexts.Section(definition,"hp recovery").Trim();
        string mp=CommerceResourceTexts.Section(definition,"mp recovery").Trim();
        if((hp.Length==0 && Regex.IsMatch(definition,@"(?im)^\[hp recovery\][ \t]*$")) ||
            (mp.Length==0 && Regex.IsMatch(definition,@"(?im)^\[mp recovery\][ \t]*$")))return false;
        bool Recovery(string value)
        {
            if(value.Length==0)return true;
            var match=Regex.Match(value,@"^`[+%]`\s+(\d+(?:\.\d+)?)\s+\d+\s+`myself`$");
            return match.Success&&decimal.TryParse(match.Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal amount)&&amount>0;
        }
        return (hp.Length!=0 || mp.Length!=0) && Recovery(hp) && Recovery(mp);
    }
    private static uint Integer(string value,uint minimum,uint maximum,uint? fallback=null)
    {
        if(value.Trim().Length==0 && fallback is {} defaultValue)return defaultValue;
        return uint.TryParse(value.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out uint result) && result>=minimum && result<=maximum
            ?result:throw new InvalidDataException("Ordinary item integer is invalid");
    }
    internal static uint JobsMask32(string value)
    {
        if(value.Trim().Length==0)throw new InvalidDataException("Item usable-job policy absent");
        int consumed=0;uint jobs=0;
        while(consumed<value.Length)
        {
            while(consumed<value.Length&&char.IsWhiteSpace(value[consumed]))consumed++;
            if(consumed>=value.Length)break;
            if(value[consumed++]!='`'||consumed>=value.Length||value[consumed++]!='[')
                throw new InvalidDataException("Item usable-job grammar unsupported");
            int close=value.IndexOf(']',consumed);if(close<0||close==consumed)
                throw new InvalidDataException("Item usable-job grammar unsupported");
            string label=value[consumed..close];consumed=close+1;
            if(consumed>=value.Length||value[consumed++]!='`')
                throw new InvalidDataException("Item usable-job grammar unsupported");
            if(label.Equals("all",StringComparison.OrdinalIgnoreCase)||label.Equals("account",StringComparison.OrdinalIgnoreCase))jobs=uint.MaxValue;
            else {int index=JobOrdinal(label);if(index<0||index>=32)throw new InvalidDataException("Item usable-job label unknown");jobs|=1u<<index;}
        }
        if(jobs==0 || !string.IsNullOrWhiteSpace(value[consumed..]))throw new InvalidDataException("Item usable-job grammar unsupported");
        return jobs;
    }
    private static ushort Jobs(string value)=>JobsFromMask32(JobsMask32(value));
    public static bool TryParseUsableJobsMask(string value,out ushort mask)
    {
        try{mask=Jobs(value);return true;}
        catch(Exception error) when(error is InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            mask=ushort.MaxValue;return false;
        }
    }
    private static ushort JobsFromMask32(uint mask)
    {
        ushort low16=(ushort)(mask&ushort.MaxValue);
        // LocalItemTemplate.UsableJobs / LocalSpecialTemplate.UsableJobs are currently 16-bit ushort in Serve100.Game.
        // Preserve exact 0..15 job bits whenever present; for pure job>=16 labels (e.g. 110CN `[archer]` in
        // skill/abilitydatas.dat case 1650 or Archer-only resources), project a non-zero sentinel so 110CN startup
        // catalog preparation does not throw before Serve100.Game widens UsableJobs from ushort to uint.
        return low16!=0?low16:ushort.MaxValue;
    }
}
