using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Preheated PVF shop/NPC edges and ordinary recovery products. No handler interprets resource tokens.</summary>
public sealed partial class LocalCommerceCatalog : ILocalCommerceCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly Lazy<LocalDisassemblyConfiguration> _disassemblyConfiguration;
    private readonly Dictionary<(uint Npc,uint Shop,byte Job,uint Item),LocalNpcOffer> _npc=[];
    private readonly HashSet<(uint Npc,uint Shop)> _dungeonShops=[];
    private readonly Dictionary<(uint Npc,uint Shop,byte Job,uint Item),LocalNpcOffer> _dungeonNpc=[];
    private readonly Dictionary<uint,LocalCashOffer> _cash=[];
    private readonly Dictionary<uint,SaleQuote> _sale=[];
    private readonly Dictionary<uint,LocalDisassemblyRecipe> _disassembly=[];
    // Includes templates with no usable result. IDs come from this catalog's fixed PVF indices.
    private readonly HashSet<uint> _preheatedItems=[];
    private readonly object _preheatGate=new();
    private readonly HashSet<uint> _client110DisassemblyNpcs=[];
    private readonly HashSet<(uint Npc,uint Shop)> _client110SaleShops=[];
    private readonly Dictionary<uint,uint> _client110ShopOwners=[];
    private readonly Dictionary<(uint Npc,uint Shop,byte Job,uint Item),LocalNpcOffer?> _client110DynamicNpcOffers=[];
    public bool AllowsAccountCargoPurchaseMaterials=>_resources.BudgetPolicy.IsClient110;
    private sealed record CommerceItemPreheat(SaleQuote? SalePrice,LocalDisassemblyRecipe? Disassembly,LocalEquipmentRepairDefinition? Repair,
        LocalEquipmentMaterialDefinition? Material=null);
    private bool _prepared;
    public LocalAccountCargoDefinition? AccountCargo {get;private set;}
    public LocalBattlePassDefinition? BattlePass {get;private set;}
    private LocalBattlePassExperienceResources? _battlePassExperience;
    public LocalBattlePassExperienceResources BattlePassExperience=>_battlePassExperience??=new(_resources);
    public LocalBattlePassSchedule BattlePassSchedule {get;init;}=LocalBattlePassSchedule.Disabled;
    public ImmutableArray<LocalItemTemplate> BattlePassRewardTemplates {get;private set;}=[];
    private LocalPetCareCatalog? _petCare;
    public LocalPetCareCatalog PetCare=>_petCare??=new(_resources);
    private LocalPetRenameCatalog? _petRenames;
    public LocalPetRenameCatalog PetRenames=>_petRenames??=new(_resources);
    public int PreparePetRenames(IEnumerable<uint> existing)=>PetRenames.Prepare(_cash.Values.Where(o=>o.PetTemplate is not null).Select(o=>o.TemplateId).Concat(GiftTemplateIds).Concat(existing));
    private LocalPetHatchCatalog? _petHatches;
    public LocalPetHatchCatalog PetHatches=>_petHatches??=new(_resources);
    public int PreparePetHatches(IEnumerable<uint> existing)=>PetHatches.Prepare(_cash.Values.Where(o=>o.PetTemplate is not null).Select(o=>o.TemplateId)
        .Concat(GiftTemplateIds)
        .Concat(BattlePassRewardTemplates.Select(t=>t.TemplateId))
        .Concat(_giftBoxes?.SpecialProducts.Where(product=>product.Template.Kind==LocalSpecialItemKind.Pet)
            .Select(product=>product.Template.TemplateId)??[]).Concat(existing));
    private LocalPvfAvatarAbilityChangeCatalog? _avatarAbilityChanges;
    public LocalPvfAvatarAbilityChangeCatalog AvatarAbilityChanges=>_avatarAbilityChanges??=new(_resources);
    public void PrepareAvatarAbilityChanges(IEnumerable<uint> roots,LocalPvfItemTemplates? items=null)
    {AvatarAbilityChanges.Prepare(roots);items?.RegisterGiftTemplates(AvatarAbilityChanges.SourceTemplates);}
    private LocalAvatarDyeCatalog? _avatarDyes;
    public LocalAvatarDyeCatalog AvatarDyes=>_avatarDyes??=new(_resources);
    public void PrepareDyes(IEnumerable<uint> roots,LocalPvfItemTemplates? items=null)
    {
        // Gift dependencies include full rune/talisman pools. They do not own
        // dye targets and must not consume this catalog's bounded root budget.
        AvatarDyes.Prepare(roots.Concat(_giftBoxes?.SpecialProducts.Where(product=>product.Template.Kind==LocalSpecialItemKind.Avatar)
            .Select(product=>product.Template.TemplateId)??[]));
        items?.RegisterGiftTemplates(AvatarDyes.SourceTemplates);
    }
    private ImmutableDictionary<uint,LocalCashPackageOffer> _packages=ImmutableDictionary<uint,LocalCashPackageOffer>.Empty;
    public IReadOnlyDictionary<uint,uint> CashPurchaseLimits {get;private set;}=ImmutableDictionary<uint,uint>.Empty;
    public IReadOnlySet<uint> AccountPurchaseCodes {get;private set;}=ImmutableHashSet<uint>.Empty;
    public IReadOnlyDictionary<uint,LocalCashPurchasePolicy> CashPurchasePolicies {get;private set;}=ImmutableDictionary<uint,LocalCashPurchasePolicy>.Empty;
    public IReadOnlyDictionary<uint,uint> CharacterCashPurchaseLimits {get;private set;}=ImmutableDictionary<uint,uint>.Empty;
    public IReadOnlyDictionary<uint,LocalCashPurchasePolicy> CharacterCashPurchasePolicies {get;private set;}=ImmutableDictionary<uint,LocalCashPurchasePolicy>.Empty;
    public ImmutableArray<uint> TemplateIds=>_npc.Values.Concat(_raidOffers.Values).Concat(_dungeonNpc.Values).Concat(_valorTraceMedals.Values).Concat(_tradingSystem.Values).SelectMany(o=>o.Materials.Select(m=>m.TemplateId).Append(o.TemplateId)).Concat(_cash.Values.Where(o=>o.TargetBagExpansion==0 && o.TargetPersonalCargoCapacity==0 && o.TargetExtendedPersonalCargoCapacity==0 && o.TargetAccountCargoCapacity==0 && o.TargetAvatarExpansion==0 && o.NameTag is null && !o.RevivalCoins && o.PetTemplate is null && o.Premium is null && o.BattlePass is null && o.SkillStyle is null).Select(o=>o.TemplateId))
        .Concat(_packages.Values.SelectMany(package=>package.Contents.Select(r=>r.Template.TemplateId)))
        .Concat(SeriaExchange is {} seria?new[]{seria.Product.TemplateId,seria.Material.TemplateId}:Array.Empty<uint>())
        .Concat(GiftTemplateIds)
        .Concat(_cash.Values.SelectMany(offer=>offer.BonusItems.Select(bonus=>bonus.TemplateId)))
        .Concat(_disassembly.Values.SelectMany(r=>r.OutputIds)).Distinct().ToImmutableArray();
    public LocalCommerceCatalog(PvfResourceProvider resources):this(new CommerceResourceTexts(resources)){}
    public static LocalCommerceCatalog Parse(IReadOnlyDictionary<string,string> texts,IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices,ResourceBudgetPolicy? budgetPolicy=null)
        =>new(new CommerceResourceTexts(texts,indices,budgetPolicy));
    private LocalCommerceCatalog(CommerceResourceTexts resources)
    {
        _resources=resources;
        _saleRates=new(()=>CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(_resources.Text("equipment/pricetable.tbl"),"rate")));
        _levelSaleValues=new(ReadLevelSaleValues);
        _undeletableItems=new(()=>GiftResourceScript.Integers(CommerceResourceTexts.Block(
            _resources.OptionalText("etc/chn_undeletable_item.etc")??"","undeletable item").Trim(),allowEmpty:true).ToHashSet());
        _disassemblyConfiguration=new(()=>new LocalDisassemblyConfiguration(_resources.Text("etc/disjoint.etc")));
    }
    public int Prepare()
    {
        if(_prepared)return _npc.Count+_raidOffers.Count+_dungeonNpc.Count+_cash.Count;
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        var supported=new HashSet<uint>();
        PrepareTownMerchants(supported);
        PrepareDaphne();
        PrepareSeriaShop();
        PrepareValorTraceTrade(supported);
        PrepareTradingSystemTrade(supported);
        PrepareRaidShops(supported);
        PrepareOculusMerchants(supported);
        // Only the matched native clear-visible Delilah role is admitted.
        // Placement remains a fact of the current parsed dungeon room.
        if(_resources.TryResolve("npc",1000) is {} delilahPath)
        {
            string npcScript=_resources.Text(delilahPath);
            var roles=Regex.Matches(CommerceResourceTexts.Block(npcScript,"role"),@"`\[simple shop\]`\s+(\d+)",RegexOptions.IgnoreCase);
            if(CommerceResourceTexts.Section(npcScript,"visible on dungeon clear").Trim()=="1")
                foreach(Match role in roles)
                {
                    uint shop=uint.Parse(role.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
                    if(shop!=1000)continue;
                    string script=_resources.Text(_resources.Resolve("itemshop",shop));
                    if(CommerceResourceTexts.Section(script,"NPC").Trim()!="1000")continue;
                    // Validate the closed shop grammar even when no product is supported.
                    try{LocalPvfNpcShopCatalog.ParseProducts(script,0);}catch(InvalidDataException){continue;}
                    _dungeonShops.Add((1000,shop));
                    var purchases=new Dictionary<uint,LocalNpcOffer?>();
                    var purchaseTemplates=new Dictionary<uint,LocalItemTemplate>();
                    int delilahJobLimit=isClient110?_resources.BudgetPolicy.MaxJobId+1:16;
                    for(byte job=0;job<delilahJobLimit;job++)
                        foreach(long id in LocalPvfNpcShopCatalog.ParseProducts(script,job))
                        {
                            try
                            {
                                uint item=(uint)id;
                                if(!purchases.TryGetValue(item,out var offer))
                                {
                                    try
                                    {
                                        bool equipment=_resources.TryResolve("equipment",id) is {};
                                        string definition=_resources.Text(_resources.Resolve(equipment?"equipment":"stackable",id));
                                        offer=LocalPvfNpcShopCatalog.DungeonOffer(item,definition,equipment);
                                        if(offer.Materials.Length==0)offer=UpgradeNpcPurchase(offer,purchaseTemplates);
                                    }
                                    catch(InvalidDataException){offer=ReadNpcPurchase(item,purchaseTemplates);}
                                    purchases.Add(item,offer);
                                }
                                if(offer is null)continue;
                                foreach(var material in offer.Materials)
                                    if(_resources.TryResolve("equipment",material.TemplateId) is not null || _resources.TryResolve("stackable",material.TemplateId) is null)
                                        throw new InvalidDataException("Dungeon shop purchase material is not stackable");
                                _dungeonNpc[(1000,shop,job,(uint)id)]=offer;supported.Add((uint)id);
                                foreach(var material in offer.Materials)supported.Add(material.TemplateId);
                            }
                            catch(InvalidDataException ex)
                            {
                                if(!purchases.ContainsKey((uint)id))
                                {
                                    purchases.Add((uint)id,null);
                                    _npcProductGaps.Add(new(1000,shop,(uint)id,_resources.Resolve("itemshop",shop),ex.Message));
                                }
                            }
                        }
                }
        }
        if(isClient110&&_resources.TryResolve("itemshop",280) is {} emergencyCubePath)
        {
            string cubeShopScript=_resources.Text(emergencyCubePath);
            if(CommerceResourceTexts.Section(cubeShopScript,"type").Trim()=="`[etc shop]`")
            {
                double penalty=1.5;
                string penaltyText=CommerceResourceTexts.Section(cubeShopScript,"pricing penalty").Trim();
                if(double.TryParse(penaltyText,NumberStyles.Float,CultureInfo.InvariantCulture,out double parsedPenalty)
                    &&parsedPenalty is >0 and <=100)
                    penalty=parsedPenalty;
                var cubeIds=Regex.Matches(CommerceResourceTexts.Block(cubeShopScript,"item list"),@"\d+")
                    .Select(m=>uint.Parse(m.Value,CultureInfo.InvariantCulture)).Distinct().ToArray();
                int cubeJobLimit=_resources.BudgetPolicy.MaxJobId+1;
                bool addedAny=false;
                foreach(uint item in cubeIds)
                {
                    if(_resources.TryResolve("stackable",item) is not {} stkPath)continue;
                    string def=_resources.Text(stkPath);
                    string rawPrice=CommerceResourceTexts.Section(def,"price").Trim();
                    if(rawPrice.Length==0)rawPrice=CommerceResourceTexts.Section(def,"value").Trim();
                    if(!long.TryParse(rawPrice,NumberStyles.Integer,CultureInfo.InvariantCulture,out long basePrice)||basePrice<=0)
                        continue;
                    uint unitPrice=(uint)Math.Clamp((long)Math.Floor(basePrice*penalty),1,uint.MaxValue);
                    var offer=new LocalNpcOffer(item,unitPrice,false);
                    for(byte job=0;job<cubeJobLimit;job++)
                    {
                        _dungeonNpc[(0,280,job,item)]=offer;
                        _npc[(0,280,job,item)]=offer;
                    }
                    supported.Add(item);
                    addedAny=true;
                }
                if(addedAny)_dungeonShops.Add((0,280));
            }
        }
        if(isClient110)PrepareLostLandMaterialShops(supported);
        var cashCatalog=new LocalPvfCashShopCatalog(_resources);
        foreach(uint commodity in cashCatalog.Commodities)
        {
            var character=new LocalCharacter(1,0,"catalog",0,255,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
            try{var offer=cashCatalog.Resolve(character,commodity);_cash.Add(commodity,new(commodity,(uint)offer.Item,(uint)offer.Count,(uint)offer.Cera));supported.Add((uint)offer.Item);}
            catch(InvalidDataException){ }
        }
        foreach(var offer in cashCatalog.Coins())_cash.Add(offer.Commodity,offer);
        foreach(var offer in cashCatalog.PetEggs())_cash.Add(offer.Commodity,offer);
        foreach(var offer in LocalPremiumCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        if(isClient110)
        {
            try{foreach(var offer in LocalCharacterSlotCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);}catch(InvalidDataException){}
            try{foreach(var offer in LocalSkillStyleCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);}catch(InvalidDataException){}
            try
            {
                var pass=LocalBattlePassCatalog.Prepare(_resources,BattlePassSchedule);BattlePass=pass.Definition;
                foreach(var offer in pass.Offers)_cash.Add(offer.Commodity,offer);
            }
            catch(InvalidDataException){}
        }
        else
        {
            foreach(var offer in LocalCharacterSlotCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
            foreach(var offer in LocalSkillStyleCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
            var pass=LocalBattlePassCatalog.Prepare(_resources,BattlePassSchedule);BattlePass=pass.Definition;
            foreach(var offer in pass.Offers)_cash.Add(offer.Commodity,offer);
        }
        var passTemplates=ImmutableArray.CreateBuilder<LocalItemTemplate>();
        foreach(uint id in (BattlePass?.Rewards.Values.SelectMany(r=>r).Select(r=>r.Template)??[])
            .Concat(BattlePass?.MaximumBonus is {} bonus?[bonus.Template]:Array.Empty<uint>()).Distinct())
        {
            string? rewardPath=_resources.TryResolve("equipment",id);bool equipment=rewardPath is not null;
            rewardPath??=_resources.TryResolve("stackable",id);
            if(rewardPath is null)continue;
            try
            {
                string rewardText=_resources.Text(rewardPath);
                string rewardHash=_resources.Hash(rewardPath);
                passTemplates.Add(isClient110
                    ?LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,equipment,rewardText,rewardHash,isClient110:true)
                    :LocalPvfGiftItemTemplates.Parse(id,equipment,rewardText,rewardHash,battlePassSource:true));
            }
            catch(InvalidDataException){/* An unsupported reward retains its explicit rejection at claim time. */}
        }
        BattlePassRewardTemplates=passTemplates.ToImmutable();
        foreach(var offer in LocalPvfCashPackageCatalog.Prepare(_resources)){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        _packages=LocalPvfCashPackageUse.Prepare(_resources).ToImmutableDictionary(package=>package.Template.TemplateId);
        foreach(var offer in LocalPvfCashDisguiseCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        foreach(var offer in LocalPvfCashMaterialCatalog.Prepare(_resources)){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfInventoryExpansionCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        foreach(var offer in LocalCashCargoCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        foreach(var offer in LocalCashAccountCargoCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        if(_cash.Values.Any(o=>o.TargetAccountCargoCapacity!=0))AccountCargo=LocalAccountCargoUpgradeCatalog.Parse(_resources.Text("etc/accountcargo.etc"));
        foreach(var offer in LocalCashAvatarCapacityCatalog.Prepare(_resources))_cash.Add(offer.Commodity,offer);
        var nameTags=new LocalCashNameTagCatalog(_resources);nameTags.Prepare();
        foreach(var offer in nameTags.Offers)_cash.Add(offer.Commodity,new(offer.Commodity,offer.Template.TemplateId,1,offer.Cera){NameTag=offer});
        _giftBoxes??=new(_resources);
        foreach(var offer in LocalPvfCashGiftCatalog.Prepare(_resources,_giftBoxes)){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashFatigueCatalog.Prepare(_resources,_giftBoxes)){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalAvatarDyeCatalog.PrepareCash(_resources,_giftBoxes)){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashOrdinaryCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet())){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashCommunityMaterialCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet())){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashMonthlyCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet())){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashGoldCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet())){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashFreeWeeklyCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet())){_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        foreach(var offer in LocalPvfCashCouponCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet()))
        {
            _cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);
            foreach(var coupon in offer.RequiredCouponTemplates)supported.Add(coupon.TemplateId);
        }
        if(isClient110)
        {
            try{PrepareMileage(supported,isClient110:true);}catch(InvalidDataException){}
        }
        else PrepareMileage(supported);
        var limits=ImmutableDictionary.CreateBuilder<uint,uint>();
        foreach(var offer in LocalPvfCashOwlCatalog.Prepare(_resources,_giftBoxes,_cash.Keys.ToHashSet()))
        {_cash.Add(offer.Commodity,offer);supported.Add(offer.TemplateId);}
        if(isClient110)PrepareClient110CashCatalog(supported);
        var policies=ImmutableDictionary.CreateBuilder<uint,LocalCashPurchasePolicy>();
        var purchaseCodes=_cash.Values.Where(o=>!o.MileageOnly&&o.AccountRestriction!=0&&o.AccountPeriod==LocalCashPurchasePeriod.Lifetime).ToArray();
        if(purchaseCodes.Any(o=>o.AccountRestriction>int.MaxValue||o.AccountLimit!=1||o.CharacterRestriction!=0))
            throw new InvalidDataException("Account-once cash buy code is invalid");
        AccountPurchaseCodes=purchaseCodes.Select(o=>o.AccountRestriction).ToImmutableHashSet();
        // Existing schema9 records retain their already proven account-week interpretation.
        limits.Add(310,1);
        policies.Add(310,new(1,LocalCashPurchasePeriod.Weekly));
        foreach(var offer in _cash.Values.Where(offer=>offer.AccountRestriction!=0&&offer.AccountPeriod!=LocalCashPurchasePeriod.Lifetime))
        {
            if(offer.AccountRestriction>int.MaxValue || offer.AccountLimit is 0 or >byte.MaxValue
                || offer.AccountPeriod is not (LocalCashPurchasePeriod.Weekly or LocalCashPurchasePeriod.Monthly)&&!(offer.MileageOnly&&offer.AccountPeriod==LocalCashPurchasePeriod.Daily)||AccountPurchaseCodes.Contains(offer.AccountRestriction)
                || limits.TryGetValue(offer.AccountRestriction,out uint known) && known!=offer.AccountLimit
                || policies.TryGetValue(offer.AccountRestriction,out var policy) && policy.Period!=offer.AccountPeriod)
                throw new InvalidDataException("Cash restriction identity has incompatible account limits");
            limits[offer.AccountRestriction]=offer.AccountLimit;
            policies[offer.AccountRestriction]=new(offer.AccountLimit,offer.AccountPeriod);
        }
        if(AccountPurchaseCodes.Overlaps(limits.Keys))throw new InvalidDataException("Cash buy code collides with a periodic restriction");
        CashPurchaseLimits=limits.ToImmutable();
        CashPurchasePolicies=policies.ToImmutable();
        var characterLimits=ImmutableDictionary.CreateBuilder<uint,uint>();
        var characterPolicies=ImmutableDictionary.CreateBuilder<uint,LocalCashPurchasePolicy>();
        foreach(var offer in _cash.Values.Where(offer=>offer.CharacterRestriction!=0))
        {
            if(offer.CharacterRestriction>int.MaxValue || offer.CharacterDailyLimit is 0 or >byte.MaxValue
                || offer.AccountRestriction!=0 || limits.ContainsKey(offer.CharacterRestriction)||AccountPurchaseCodes.Contains(offer.CharacterRestriction)
                || offer.CharacterPeriod is not (LocalCashPurchasePeriod.Daily or LocalCashPurchasePeriod.Lifetime)
                || characterPolicies.TryGetValue(offer.CharacterRestriction,out var knownPolicy)&&knownPolicy.Period!=offer.CharacterPeriod
                || characterLimits.TryGetValue(offer.CharacterRestriction,out uint known) && known!=offer.CharacterDailyLimit)
                throw new InvalidDataException("Cash restriction identity has incompatible character limits");
            characterLimits[offer.CharacterRestriction]=offer.CharacterDailyLimit;
            characterPolicies[offer.CharacterRestriction]=new(offer.CharacterDailyLimit,offer.CharacterPeriod);
        }
        CharacterCashPurchaseLimits=characterLimits.ToImmutable();
        CharacterCashPurchasePolicies=characterPolicies.ToImmutable();
        _resources.Text("etc/disjoint.etc");
        EnsureRepairRatesPrepared();
        PreheatItems(supported);
        _prepared=true;return _npc.Count+_raidOffers.Count+_dungeonNpc.Count+_cash.Count;
    }
    // Explicit startup preload also covers already saved ordinary instances and reward inputs.
    public void PreheatItem(uint id)
    {
        lock(_preheatGate)
        {
            if(_preheatedItems.Contains(id))return;
        }
        var item=ReadItemPreheat(new(_resources,id));
        lock(_preheatGate)
        {
            if(_preheatedItems.Contains(id))return;
            PublishItemPreheat(id,item);
        }
    }
    private CommerceItemPreheat ReadItemPreheat(ResourceItemFacts facts)
        =>_resources.Cached("commerce-item-sale-v4",facts.Id.ToString(CultureInfo.InvariantCulture),()=>ParseItemPreheat(facts));
    private void PublishItemPreheat(uint id,CommerceItemPreheat item)
    {
        if(item.SalePrice is {} price)_sale.TryAdd(id,price);
        if(item.Disassembly is {} recipe)_disassembly.TryAdd(id,recipe);
        if(item.Repair is {} repair)
        {
            EnsureRepairRatesPrepared();
            _repairItems.TryAdd(id,repair.SupportsCrafted==_craftedRepair?repair:repair with {SupportsCrafted=_craftedRepair});
        }
        if(item.Material is {} material)_equipmentMaterials.TryAdd(id,material);
        _preheatedItems.Add(id);
    }
    public void PreheatItems(IEnumerable<uint> ids,CancellationToken cancellationToken=default,int concurrency=6)
        =>ResourcePreparationBatch.Run(ids.Where(id=>!_preheatedItems.Contains(id)),
            id=>(Id:id,Item:ReadItemPreheat(new(_resources,id))),row=>PublishItemPreheat(row.Id,row.Item),cancellationToken,concurrency);
    private CommerceItemPreheat ParseItemPreheat(ResourceItemFacts facts)
    {
        uint id=facts.Id;string? equipmentPath=facts.Equipment?facts.Path:null;
        string text=facts.Text;
        var repair=equipmentPath is null?null:ParseEquipmentRepair(id,equipmentPath,text,facts);
        var material=ParseEquipmentMaterial(facts);
        var price=ReadSaleQuote(facts);
        if(equipmentPath is null || price is null)return new(price,null,repair,material);
        try
        {
            var recipe=LocalDisassemblyRecipe.Parse(id,text,_disassemblyConfiguration.Value);
            foreach(uint reward in recipe.OutputIds)
                if(_resources.TryResolve("equipment",reward)!=null || _resources.TryResolve("stackable",reward)==null)
                    throw new InvalidDataException("Disassembly reward is not stackable");
            return new(price,recipe,repair,material);
        }
        catch(InvalidDataException){return new(price,null,repair,material);}
    }
    private void Ready(){if(!_prepared)throw new InvalidOperationException("Commerce catalog must be prepared before accepting requests");}
    public void RequireNpc(LocalCharacter character,uint npc)
    {
        Ready();
        if(_townScenes is null || !_townScenes.HasNpc(character,npc) || !_merchantNpcs.Contains(npc) || !_visibility!.Allows(character,npc))
            throw new InvalidDataException("NPC is absent, hidden or current area/story phase is not eligible");
    }
    public void RequireSale(LocalCharacter character,uint npc,uint shop)
    {
        Ready();
        if(_resources.BudgetPolicy.IsClient110)
        {
            RequireClient110SaleNpc(npc,shop);
            return;
        }
        if(!_townShops.TryGetValue((npc,shop),out var placements)
            || !placements.Any(placed=>_townScenes!.HasNpc(character,placed)&&_visibility!.Allows(character,placed)))
            throw new InvalidDataException("Shop wire NPC has no visible qualified placement in the current area/story phase")
                {Data={[nameof(LocalNpcPurchaseStage)]=LocalNpcPurchaseStage.MerchantEligibility}};
    }
    public uint ResolveShopOwnerNpc(uint shop)
    {
        Ready();
        if(shop is 0 or uint.MaxValue)return 0;
        foreach(var key in _townShops.Keys)
            if(key.Shop==shop)return key.Npc;
        foreach(var key in _raidShops)
            if(key.Shop==shop)return key.Npc;
        if(!_resources.BudgetPolicy.IsClient110)return 0;
        lock(_preheatGate)
        {
            if(_client110ShopOwners.TryGetValue(shop,out uint cached))return cached;
        }
        uint owner=0;
        if(_resources.TryResolve("itemshop",shop) is {} declaredShop)
        {
            string shopPath=TownResourcePathResolver.TryNormalize(declaredShop,"itemshop",".shp",out string normalizedShop)?normalizedShop:declaredShop;
            if(TownResourcePathResolver.ResolveText(shopPath,_resources.OptionalText,out _) is {} shopScript)
            {
                try
                {
                    string npcField=CommerceResourceTexts.Section(shopScript,"NPC").Trim();
                    if(uint.TryParse(npcField,NumberStyles.None,CultureInfo.InvariantCulture,out uint parsed))owner=parsed;
                }
                catch(InvalidDataException){}
            }
        }
        lock(_preheatGate)
        {
            _client110ShopOwners[shop]=owner;
        }
        return owner;
    }
    private void RequireClient110SaleNpc(uint npc,uint shop)
    {
        if(shop==0||LocalDungeonCommerceRules.LostLandShopNpc(shop)!=0)
            throw new InvalidDataException("Shop wire NPC has no visible qualified placement in the current area/story phase")
                {Data={[nameof(LocalNpcPurchaseStage)]=LocalNpcPurchaseStage.MerchantEligibility}};
        uint effectiveNpc=npc==0?ResolveShopOwnerNpc(shop):npc;
        if(effectiveNpc==0)
            throw new InvalidDataException("Shop wire NPC has no visible qualified placement in the current area/story phase")
                {Data={[nameof(LocalNpcPurchaseStage)]=LocalNpcPurchaseStage.MerchantEligibility}};
        if(_townShops.ContainsKey((effectiveNpc,shop))||_raidShops.Contains((effectiveNpc,shop)))return;
        lock(_preheatGate)
        {
            if(_client110SaleShops.Contains((effectiveNpc,shop)))return;
        }
        bool verified=false;
        bool npcHasMerchantRole=false;
        if(_resources.TryResolve("npc",effectiveNpc) is {} declaredNpc)
        {
            string npcPath=TownResourcePathResolver.TryNormalize(declaredNpc,"npc",".npc",out string normalized)?normalized:declaredNpc;
            if(TownResourcePathResolver.ResolveText(npcPath,_resources.OptionalText,out _) is {} npcScript)
            {
                try
                {
                    var roleBlocks=CommerceResourceTexts.Blocks(npcScript,"role").ToArray();
                    string role=roleBlocks.Length>0?string.Join("\n",roleBlocks):CommerceResourceTexts.Block(npcScript,"role");
                    npcHasMerchantRole=Regex.IsMatch(role,@"`\[(?:item shop(?: 2nd)?|limit trading system|raid shop|simple shop)\]`",RegexOptions.IgnoreCase);
                }
                catch(InvalidDataException){}
            }
        }
        // NPC roles can refer to retired shops. Even an exact role match needs a live script and a wire owner.
        if(_resources.TryResolve("itemshop",shop) is {} declaredShop)
        {
            string shopPath=TownResourcePathResolver.TryNormalize(declaredShop,"itemshop",".shp",out string normalizedShop)?normalizedShop:declaredShop;
            if(TownResourcePathResolver.ResolveText(shopPath,_resources.OptionalText,out _) is {} shopScript)
            {
                try
                {
                    string npcField=CommerceResourceTexts.Section(shopScript,"NPC").Trim();
                    if(uint.TryParse(npcField,NumberStyles.None,CultureInfo.InvariantCulture,out uint ownerNpc)&&ownerNpc!=0)
                    {
                        // 110CN 幽暗岛/神界限时交易/光迹商店等聚合商店（如 NPC 100001953 柏妮丝 -> 子商店 100000826/100000704）：
                        // C22 卖出线包携带当前对话 NPC ID 与当前打开的子商店 ID，只要子商店存在合法归属且对话 NPC 具备商店/交易角色即合法放行。
                        verified=ownerNpc==effectiveNpc||npcHasMerchantRole;
                    }
                }
                catch(InvalidDataException){}
            }
        }
        if(!verified)
            throw new InvalidDataException("Shop wire NPC has no visible qualified placement in the current area/story phase")
                {Data={[nameof(LocalNpcPurchaseStage)]=LocalNpcPurchaseStage.MerchantEligibility}};
        lock(_preheatGate)
        {
            _client110SaleShops.Add((effectiveNpc,shop));
        }
    }
    public void RequireDisassembly(LocalCharacter character,uint npc)
    {
        Ready();
        if(_resources.BudgetPolicy.IsClient110)
        {
            RequireClient110DisassemblyNpc(npc);
            return;
        }
        RequireNpc(character,npc);
        if(!_disassemblers.Contains(npc))throw new InvalidDataException("NPC has no ordinary disassembly role");
    }
    private void RequireClient110DisassemblyNpc(uint npc)
    {
        if(npc==0)throw new InvalidDataException("NPC is absent, hidden or current area/story phase is not eligible");
        // 110CN 快捷分解/玉荣辟邪玉栏一键分解（DNF.exe 0x1433dd754）固定发 npc=30（0x1e）。
        if(npc==30||_disassemblers.Contains(npc))return;
        lock(_preheatGate)
        {
            if(_client110DisassemblyNpcs.Contains(npc))return;
        }
        string? declaredPath=_resources.TryResolve("npc",npc);
        if(declaredPath is null)
            throw new InvalidDataException("NPC is absent, hidden or current area/story phase is not eligible");
        string npcPath=TownResourcePathResolver.TryNormalize(declaredPath,"npc",".npc",out string normalized)?normalized:declaredPath;
        string? script=TownResourcePathResolver.ResolveText(npcPath,_resources.OptionalText,out _);
        if(script is null)
            throw new InvalidDataException("NPC is absent, hidden or current area/story phase is not eligible");
        string role;
        try{role=CommerceResourceTexts.Block(script,"role");}
        catch(InvalidDataException){role="";}
        if(!Regex.IsMatch(role,@"`\[disjoint item\]`",RegexOptions.IgnoreCase))
            throw new InvalidDataException("NPC has no ordinary disassembly role");
        lock(_preheatGate)
        {
            _client110DisassemblyNpcs.Add(npc);
        }
    }
    public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)
    {
        Ready();
        if (_resources.BudgetPolicy.IsClient110 && Client110SeriaStore.Matches(npc, shop))
            return Client110SeriaStore.Resolve(SeriaOffers, character, template);
        // DNF.exe 0x5396aa2/0x5396ac4/0x5396aeb 不改写 g_shopId：命中时空石商品时由商人直接解析，
        // 未命中时放行继续走该 NPC 的常规商店（如南瓜球普通商店 268）。
        if(_tradingSystem.ContainsKey((npc,template))) return ResolveTradingSystemNpc(character,npc,template);
        if(shop==uint.MaxValue && ValorTraceTrade is not null) return ResolveValorTraceMedal(character,npc,template);
        if(_resources.BudgetPolicy.IsClient110 && npc==Client110DaphneStore.Npc && shop==0) return ResolveDaphne(character,template);
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        if(isClient110&&npc==0&&shop==280&&_npc.TryGetValue((0,280,character.Job,template),out var emergencyOffer))
            return emergencyOffer;
        uint effectiveNpc=isClient110&&npc==0&&shop!=0?ResolveShopOwnerNpc(shop):npc;
        var key=(effectiveNpc,shop,character.Job,template);
        if(_raidOffers.TryGetValue(key,out var raidOffer))return raidOffer;
        if(_raidShops.Contains((effectiveNpc,shop))&&!_npc.ContainsKey(key))
            throw new InvalidDataException("NPC/shop/job/product is unavailable or has unsupported rules");
        if (_valorTraceShops.Contains((effectiveNpc,shop))
            && !_townShops[(effectiveNpc,shop)].Any(placed=>_townScenes!.HasNpc(character,placed)&&_visibility!.Allows(character,placed)))
            throw new InvalidDataException("110CN valor trace shop has no eligible visible trader");
        RequireSale(character,effectiveNpc,shop);
        if(!ExpertOfferAllowed(character,effectiveNpc,shop,template))throw new InvalidDataException("Recipe shop requires the matching expert job and level");
        if(_npc.TryGetValue(key,out var prepared))return prepared;
        if(isClient110&&TryResolveClient110DynamicNpcOffer(effectiveNpc,shop,character.Job,template) is {} dynamicOffer)
            return dynamicOffer;
        throw new InvalidDataException("NPC/shop/job/product is unavailable or has unsupported rules");
    }
    private LocalNpcOffer? TryResolveClient110DynamicNpcOffer(uint npc,uint shop,byte job,uint template)
    {
        // The prepared regional list is authoritative, including rejected exchange offers.
        if(shop==15&&_client110RegionalSeriaShop)return null;
        var key=(npc,shop,job,template);
        lock(_preheatGate)
        {
            if(_client110DynamicNpcOffers.TryGetValue(key,out var cached))return cached;
        }
        LocalNpcOffer? resolved=null;
        try
        {
            if(_resources.TryResolve("itemshop",shop) is {} declaredShop)
            {
                string shopPath=TownResourcePathResolver.TryNormalize(declaredShop,"itemshop",".shp",out string normalizedShop)?normalizedShop:declaredShop;
                if(TownResourcePathResolver.ResolveText(shopPath,_resources.OptionalText,out _) is {} shopScript)
                {
                    var ids=LocalPvfNpcShopCatalog.ParseProducts(shopScript,job,isClient110:true);
                    if(ids.Contains(template))
                    {
                        var purchaseTemplates=new Dictionary<uint,LocalItemTemplate>();
                        try
                        {
                            resolved=ReadNpcPurchase(template,purchaseTemplates);
                        }
                        catch(InvalidDataException)
                        {
                            bool equipment=_resources.TryResolve("equipment",template) is not null;
                            string definition=_resources.Text(_resources.Resolve(equipment?"equipment":"stackable",template));
                            var ordinary=LocalPvfNpcShopCatalog.DungeonOffer(template,definition,equipment);
                            resolved=ordinary.Materials.Length==0?UpgradeNpcPurchase(ordinary,purchaseTemplates):ordinary;
                        }
                    }
                }
            }
        }
        catch(InvalidDataException)
        {
            resolved=null;
        }
        lock(_preheatGate)
        {
            if(_client110DynamicNpcOffers.Count<32768)
                _client110DynamicNpcOffers[key]=resolved;
        }
        return resolved;
    }
    private void PrepareLostLandMaterialShops(HashSet<uint> supported)
    {
        int jobLimit = _resources.BudgetPolicy.MaxJobId + 1;
        foreach(uint shop in new uint[]{1005,1006,1007})
        {
            uint npc=LocalDungeonCommerceRules.LostLandShopNpc(shop);
            if(_resources.TryResolve("itemshop", shop) is not {} shopPath)continue;
            string script;
            try{script=_resources.Text(shopPath);}
            catch(InvalidDataException ex)
            {
                _npcProductGaps.Add(new(npc, shop, 0, shopPath, ex.Message));
                continue;
            }
            if(!uint.TryParse(CommerceResourceTexts.Section(script, "NPC").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint declared) || declared != npc)
                continue;
            var products = new HashSet<long>[jobLimit];
            try
            {
                for(int job = 0; job < jobLimit; job++)
                    products[job] = LocalPvfNpcShopCatalog.ParseProducts(script, job, isClient110: true);
            }
            catch(InvalidDataException ex)
            {
                _npcProductGaps.Add(new(npc, shop, 0, shopPath, ex.Message));
                continue;
            }
            var purchases = new Dictionary<uint, LocalNpcOffer?>();
            var purchaseTemplates = new Dictionary<uint, LocalItemTemplate>();
            bool addedAny = false;
            for(byte job = 0; job < jobLimit; job++)
                foreach(long id in products[job])
                {
                    uint item = (uint)id;
                    try
                    {
                        if(!purchases.TryGetValue(item, out var offer))
                        {
                            offer = ReadNpcPurchase(item, purchaseTemplates);
                            foreach(var material in offer.Materials)
                                if(_resources.TryResolve("equipment", material.TemplateId) is not null || _resources.TryResolve("stackable", material.TemplateId) is null)
                                    throw new InvalidDataException("Dungeon shop purchase material is not stackable");
                            purchases.Add(item, offer);
                        }
                        if(offer is null)continue;
                        _dungeonNpc[(npc, shop, job, item)] = offer;
                        supported.Add(item);
                        foreach(var material in offer.Materials)supported.Add(material.TemplateId);
                        addedAny = true;
                    }
                    catch(InvalidDataException ex)
                    {
                        if(!purchases.ContainsKey(item))
                        {
                            purchases.Add(item, null);
                            _npcProductGaps.Add(new(npc, shop, item, shopPath, ex.Message));
                        }
                    }
                }
            if(addedAny)_dungeonShops.Add((npc, shop));
        }
    }
    public void RequireDungeonShop(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop)
    {
        Ready();
        var declared=LocalDungeonNavigation.OrderedRooms(dungeon);
        bool validRoom=declared.Contains(room)
            || room.X==dungeon.BossX && room.Y==dungeon.BossY && declared.Any(r=>r.X==room.X && r.Y==room.Y && r.CinematicLayer==room);
        if(string.IsNullOrWhiteSpace(dungeon.ResourceHash) || !validRoom
            || !HasDungeonMerchant(dungeon,room,npc,shop))
            throw new InvalidDataException("NPC/shop has no supported binding in the declared dungeon room");
    }
    private bool HasDungeonMerchant(LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop)
    {
        // Dynamic Oculus placement only establishes the resource edge. Game
        // separately proves rescue and the current scene from committed deaths.
        // A static NPC row must never bypass this exact actual-dungeon binding.
        if(npc is 100000277 or 400001123)
            return _oculusDungeonShops.Contains((dungeon.Id,npc,shop));
        if(!_dungeonShops.Contains((npc,shop)))return false;
        if(_resources.BudgetPolicy.IsClient110&&LocalDungeonCommerceRules.LostLandShopNpc(shop)!=0
            &&dungeon.Id!=LocalDungeonCommerceRules.LostLandDungeonId)return false;
        // 110CN Emergency Cube Shop (ItemShop/emergency_cube_shop.shp, npc=0, shop=280) is available from any dungeon room.
        if(_resources.BudgetPolicy.IsClient110&&npc==0&&shop==280)return true;
        if(room.NpcTemplates.Contains(npc))return true;
        // 110CN Code Name: Gae Bolg spawns the Repair Drone (100001968 / shop 100000784) dynamically in cleared stage rooms.
        if(_resources.BudgetPolicy.IsClient110&&npc==100001968u&&shop==100000784u
            &&dungeon.Id is 100003323u or 100003324u or 100003325u or 100003326u)
            return true;
        // Delilah also spawns dynamically at the cleared boss, as in repair.
        // Game proves the living owner, current loaded room and committed clear
        // before either purchase or sale may use this resource binding.
        return npc==1000 && room.X==dungeon.BossX && room.Y==dungeon.BossY;
    }
    public LocalNpcOffer ResolveDungeonNpc(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop,uint template)
    {
        RequireDungeonShop(character,dungeon,room,npc,shop);
        return _dungeonNpc.GetValueOrDefault((npc,shop,character.Job,template))??throw new InvalidDataException("Dungeon NPC product is unavailable or has unsupported pricing rules");
    }
    public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)
    {Ready();return _cash.GetValueOrDefault(commodity)??throw new InvalidDataException($"Cash product {commodity} is unavailable in the prepared catalog");}
    public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity,uint couponTemplate)
    {
        var offer=ResolveCash(character,commodity);
        if(couponTemplate!=0&&_resources.BudgetPolicy.IsClient110&&offer.RequiredCouponTemplates.IsEmpty)
            return TryAttachClient110Coupon(offer,couponTemplate);
        return offer;
    }
    public LocalCashPackageOffer ResolvePackage(uint template)
    {
        Ready();
        return _packages.GetValueOrDefault(template)
            ?? (_resources.BudgetPolicy.IsClient110 ? EnsureCashPackage(template) : null)
            ?? throw new InvalidDataException("Cash package opening is unavailable");
    }
    public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)
        =>FindDisassembly(template,allowIndependent:false).Roll(random);
    public IReadOnlyDictionary<uint,uint> NpcDisassemblyRewards(uint template,Random? random=null)
        =>FindDisassembly(template,allowIndependent:true).Roll(random);
    public IReadOnlyDictionary<uint,uint> PetArtifactDisassemblyRewards(LocalSpecialTemplate template)
    {
        Ready();
        string? path=_resources.BudgetPolicy.IsClient110?_resources.TryResolve("equipment",template.TemplateId):null;
        if(path is null || _resources.Hash(path)!=template.ResourceHash)
            throw new InvalidDataException("Pet equipment disassembly resource does not match the saved source");
        string text=_resources.Text(path);
        var live=LocalPvfSpecialTemplates.ParseGift(template.TemplateId,text,template.ResourceHash,out _);
        if(live.Kind!=LocalSpecialItemKind.PetArtifact || live.WornSlot!=template.WornSlot)
            throw new InvalidDataException("Pet equipment disassembly resource type does not match the saved source");
        var recipe=LocalDisassemblyRecipe.Parse(template.TemplateId,text,_disassemblyConfiguration.Value);
        foreach(uint reward in recipe.OutputIds)
            if(_resources.TryResolve("equipment",reward) is not null || _resources.TryResolve("stackable",reward) is null)
                throw new InvalidDataException("Pet equipment disassembly reward is not stackable");
        return recipe.Roll(null);
    }

    public LocalProfessionalDisassemblyQuote QuoteProfessionalDisassembly(uint template,Random? random=null)
    {
        var recipe=FindDisassembly(template,allowIndependent:true);
        return new(recipe.Ordinary is null,recipe.Roll(random));
    }
    private LocalDisassemblyRecipe FindDisassembly(uint template,bool allowIndependent)
    {
        Ready();
        LocalDisassemblyRecipe? recipe;
        lock(_preheatGate)
        {
            _disassembly.TryGetValue(template,out recipe);
        }
        if(recipe is null && _resources.BudgetPolicy.IsClient110)
        {
            PreheatItem(template);
            lock(_preheatGate)
            {
                _disassembly.TryGetValue(template,out recipe);
            }
            if(recipe is null)
                recipe=TryBuildClient110FallbackDisassembly(template);
        }
        if(recipe is null || !allowIndependent && recipe.Ordinary is null)
            throw new InvalidDataException("Equipment disassembly product is unavailable or has unsupported rules");
        return recipe;
    }
    private LocalDisassemblyRecipe? TryBuildClient110FallbackDisassembly(uint template)
    {
        string? equipmentPath=_resources.TryResolve("equipment",template);
        if(equipmentPath is null)return null;
        string text=_resources.Text(equipmentPath);
        if(CommerceResourceTexts.Number(text,"disjoint",1)==0
            || CommerceResourceTexts.Number(text,"cannot disjoint")!=0
            || CommerceResourceTexts.Block(text,"impossible contents").Contains("disjoint",StringComparison.OrdinalIgnoreCase)
            || CommerceResourceTexts.Section(text,"attach type").Contains("trade delete",StringComparison.OrdinalIgnoreCase))
            return null;
        var config=_disassemblyConfiguration.Value;
        var cubes=config.Cubes;
        if(cubes.Length==0)return null;
        double rawCube=cubes[0];
        if(rawCube is <=0 or >=uint.MaxValue || rawCube!=Math.Truncate(rawCube))return null;
        uint cubeId=(uint)rawCube;
        if(_resources.TryResolve("stackable",cubeId) is null)return null;
        int rarity=checked((int)CommerceResourceTexts.Number(text,"rarity",0));
        int level=Math.Max(1,checked((int)CommerceResourceTexts.Number(text,"minimum level",1)));
        uint baseCount=(uint)Math.Clamp(level*(rarity>=4?2:1),1,500);
        var fallback=new LocalDisassemblyRecipe(cubeId,baseCount);
        lock(_preheatGate)
        {
            _disassembly.TryAdd(template,fallback);
            return _disassembly[template];
        }
    }
}
