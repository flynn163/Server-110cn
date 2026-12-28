using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record NpcProductGap(uint Npc,uint Shop,uint Item,string Path,string Reason);

public sealed partial class LocalCommerceCatalog
{
    private readonly List<NpcProductGap> _npcProductGaps=[];
    public ImmutableArray<NpcProductGap> ProductGaps=>_npcProductGaps.ToImmutableArray();
    public ImmutableArray<LocalItemTemplate> NpcPurchaseTemplates=>_npc.Values.Concat(_raidOffers.Values).Concat(_dungeonNpc.Values).Concat(_valorTraceMedals.Values)
        .Concat(_tradingSystem.Values)
        .Where(offer=>offer.Purchase is not null)
        .SelectMany(offer=>offer.Purchase!.Payments.Select(payment=>payment.Template).Append(offer.Purchase.Product))
        .Concat(Daphne?.Templates ?? [])
        .Concat(SeriaOffers.Select(offer => offer.Purchase!.Product))
        .DistinctBy(template=>template.TemplateId).ToImmutableArray();

    public ImmutableArray<LocalNpcOffer> NpcPurchaseOffers(LocalCharacter character,uint npc)
    {
        Ready();
        var shops=_townShops.Where(row=>row.Key.Npc==npc
            && row.Value.Any(placed=>_townScenes!.HasNpc(character,placed)&&_visibility!.Allows(character,placed)))
            .Select(row=>row.Key.Shop).ToHashSet();
        if(shops.Count==0&&_resources.BudgetPolicy.IsClient110)
            shops=_townShops.Keys.Where(key=>key.Npc==npc).Select(key=>key.Shop).ToHashSet();
        var raidOffers=_raidOffers.Where(row=>row.Key.Npc==npc&&row.Key.Job==character.Job).Select(row=>row.Value).ToArray();
        // 110CN 时空石商店没有 npcshop 摊位，限购计数由 tradingsystem.etc 的商品提供（ACK707 刷新依赖它）。
        var tradingOffers=_tradingSystem.Where(row=>row.Key.Npc==npc
            &&LocalItemRules.PermitsJob(row.Value.Purchase!.Product,character.Job))
            .Select(row=>row.Value).ToArray();
        if(shops.Count==0&&(_valorTraceMerchants.Contains(npc)||_tradingSystemMerchants.Contains(npc)))
            return raidOffers.Concat(tradingOffers).DistinctBy(offer=>offer.TemplateId).OrderBy(offer=>offer.TemplateId).ToImmutableArray();
        if(shops.Count==0)
        {
            if(raidOffers.Length==0)throw new InvalidDataException("NPC has no visible qualified shop in the current area/story phase");
            return raidOffers.DistinctBy(offer=>offer.TemplateId).OrderBy(offer=>offer.TemplateId).ToImmutableArray();
        }
        return _npc.Where(row=>row.Key.Npc==npc&&row.Key.Job==character.Job&&shops.Contains(row.Key.Shop)
            &&ExpertOfferAllowed(character,npc,row.Key.Shop,row.Key.Item))
            .Select(row=>row.Value).Concat(raidOffers).Concat(tradingOffers)
            .DistinctBy(offer=>offer.TemplateId).OrderBy(offer=>offer.TemplateId).ToImmutableArray();
    }

    public ImmutableArray<LocalNpcOffer> DungeonPurchaseOffers(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc)
    {
        Ready();
        var shops=_dungeonNpc.Keys.Where(key=>key.Npc==npc).Select(key=>key.Shop)
            .Concat(_dungeonShops.Where(key=>key.Npc==npc).Select(key=>key.Shop))
            .Distinct()
            .Where(shop=>HasDungeonMerchant(dungeon,room,npc,shop)).ToHashSet();
        if(shops.Count==0)throw new InvalidDataException("NPC has no supported shop in the current dungeon room");
        foreach(uint shop in shops)RequireDungeonShop(character,dungeon,room,npc,shop);
        return _dungeonNpc.Where(row=>row.Key.Npc==npc&&row.Key.Job==character.Job&&shops.Contains(row.Key.Shop))
            .Select(row=>row.Value).DistinctBy(offer=>offer.TemplateId).OrderBy(offer=>offer.TemplateId).ToImmutableArray();
    }

    public LocalNpcOffer ResolveSummonedDelilah(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint template)
    {
        RequireSummonedDelilah(dungeon,room);
        var offer=_dungeonNpc.GetValueOrDefault((LocalDungeonMerchantSummons.Npc,LocalDungeonMerchantSummons.Shop,character.Job,template));
        if(offer is not {TemplateId:2600655,UnitPrice:0,Equipment:false,Purchase:null}
            || offer.Materials.IsDefault || offer.Materials.Length!=1 || offer.Materials[0] is not {TemplateId:3037,Count:20})
            throw new InvalidDataException("Summoned Delilah product lacks the prepared material exchange");
        return offer;
    }

    private LocalNpcOffer UpgradeNpcPurchase(LocalNpcOffer ordinary,Dictionary<uint,LocalItemTemplate> templates)
    {
        // Keep the exact existing DPL contract and its dedicated grant path.
        if(ordinary.TemplateId is 490016725 or 490016727)return ordinary;
        string resource=_resources.Resolve(ordinary.Equipment?"equipment":"stackable",ordinary.TemplateId);
        var source=new GiftResourceScript(_resources.Text(resource));
        bool required=source.Fields.Any(field=>field.Name is "stack in account common item inventory" or "fatiguetime monthly delete"
            or "daily delete item" or "weekly delete item" or "expiration date" or "usable period");
        LocalNpcOffer full;
        try{full=ReadNpcPurchase(ordinary.TemplateId,templates);}
        catch(InvalidDataException) when(!required){return ordinary;}
        var product=full.Purchase!.Product;
        return required||product.PvfGiftItem||product.AccountCommonInventory||product.InitialSealed||product.AccountAfterFirstTrade
            ||product.ResourceExpiration is not null||product.RelativeLifetimeSeconds!=0||product.DailyDeletion
            ||product.WeeklyDeletionDay is not null||product.FatigueTimeMonthlyDeletion?full:ordinary;
    }

    private static GiftResourceScript NpcAcquisitionScript(string definition)
    {
        var source=new GiftResourceScript(definition);
        var starts=source.Fields.Where(field=>field.Name=="booster info").ToArray();
        var ends=source.Fields.Where(field=>field.Name=="/booster info").ToArray();
        if(starts.Length==0&&ends.Length==0)return source;
        if(starts.Length!=1||ends.Length!=1||starts[0].Start>=ends[0].Start)
            throw new InvalidDataException("NPC product has an ambiguous booster contents block");
        // A box's [cera] section describes its later opening rewards, not a
        // second purchase wallet. Preserve it in the full acquisition template.
        string text=definition.Replace("\r","");
        return new GiftResourceScript(text.Remove(starts[0].Start,ends[0].End-starts[0].Start));
    }

    private LocalNpcOffer ReadNpcPurchase(uint item,Dictionary<uint,LocalItemTemplate> templates,bool raidShop=false)
    {
        string? path=_resources.TryResolve("equipment",item);bool equipment=path is not null;
        path??=_resources.Resolve("stackable",item);
        string definition=_resources.Text(path);
        var script=NpcAcquisitionScript(definition);
        // These are acquisition rules only. Item use effects continue to belong
        // to their existing typed owner; no purchase executes a use script.
        string[] acquisition=["price","need material","purchase limit","daily purchase limit","reset daily purchase item",
            "reset monthly purchase item","purchase minimum level","expiration date","usable period","use custom buy confirm msg"];
        bool allowRefund=raidShop||_resources.BudgetPolicy.IsClient110;
        foreach(var field in script.Fields.Where(field=>!field.Name.StartsWith('/')))
            if(Regex.IsMatch(field.Name,@"(?i)purchase|buy|currency|cash|cera|exchange|need material|trade price|coin price|price type|price unit|limit count|sell limit|one a day|usable period|expiration date")
                &&!acquisition.Contains(field.Name,StringComparer.Ordinal)
                &&!(allowRefund&&field.Name=="refund purchase item")
                &&!(_resources.BudgetPolicy.IsClient110&&field.Name=="purchase usable condition")
                // "set disjoint/epic exchange instance type" are empty native instance
                // markers rendered by the client, not acquisition pricing rules; the
                // shop still grants the intact source and later use keeps its own owner.
                &&!Regex.IsMatch(field.Name,@"(?i)^set .+ instance type$"))
                throw new InvalidDataException("NPC product requires unsupported acquisition rule: "+field.Name);
        string materialText=script.Section("need material");
        if(materialText.Length==0&&script.Fields.Any(field=>field.Name=="need material"))
            throw new InvalidDataException("NPC material-cost definition is empty");
        var materialIds=GiftResourceScript.Integers(materialText,allowEmpty:true);
        // The matched BUY21 client evaluates at most two fixed material pairs.
        if(materialIds.Length is not (0 or 2 or 4)||materialIds.Any(value=>value==0))
            throw new InvalidDataException("NPC product needs one or two positive static material/count pairs");
        var payments=ImmutableArray.CreateBuilder<LocalNpcPayment>();
        for(int index=0;index<materialIds.Length;index+=2)
        {
            uint id=materialIds[index];
            if(id==item||payments.Any(payment=>payment.Template.TemplateId==id))
                throw new InvalidDataException("NPC product contains repeated or self-referencing material costs");
            if(id is 1 or 2 or 10002606 || _resources.TryResolve("equipment",id) is not null)
                throw new InvalidDataException("NPC material requires a separate wallet or equipment consumption owner");
            var template=ReadTemplate(id);
            if(template.Kind!=LocalItemKind.Stackable)throw new InvalidDataException("NPC payment template is not stackable");
            payments.Add(new(template,materialIds[index+1]));
        }
        uint refundProduct=0;
        if(allowRefund&&script.Fields.Any(field=>field.Name=="refund purchase item"))
        {
            refundProduct=Number(script.Section("refund purchase item"),"refund purchase item");
            if(payments.Count!=1||payments[0].Template.TemplateId!=refundProduct||payments[0].Count!=1)
                throw new InvalidDataException("Raid quota refund must consume one exact original product");
        }
        string priceText=script.Section("price");
        if(priceText.Length==0&&script.Fields.Any(field=>field.Name=="price"))
            throw new InvalidDataException("NPC gold-cost definition is empty");
        uint price=priceText.Length==0?0:Number(priceText,"price");
        // 110CN 林赛等材料兑换装备把抵扣写在 [add price]。保留材料校验，单纯金币商品另有定价入口。
        if(_resources.BudgetPolicy.IsClient110&&equipment&&payments.Count!=0&&script.Fields.Any(field=>field.Name=="add price"))
        {
            if(!int.TryParse(script.Section("add price"),NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,out int adjustment))
                throw new InvalidDataException("NPC material equipment has an invalid price adjustment");
            long total=(long)price+adjustment;
            if(total is <0 or >uint.MaxValue)
                throw new InvalidDataException("NPC material equipment price is outside the supported range");
            price=(uint)total;
        }
        var limits=ReadNpcPurchaseLimits(script);
        if(price==0&&payments.Count==0&&(!_resources.BudgetPolicy.IsClient110||limits.Length==0))
            throw new InvalidDataException("NPC product has no positive static gold or material cost");
        string minimum=script.Section("purchase minimum level");
        uint minimumLevel=minimum.Length==0?0:Number(minimum,"purchase minimum level");
        if(minimumLevel>byte.MaxValue)throw new InvalidDataException("NPC purchase minimum level is outside native range");
        byte? requiredGuildMaxGrade=null;
        if(_resources.BudgetPolicy.IsClient110)
        {
            string purchaseCond=script.Section("purchase usable condition");
            string actionCond=script.Section("action usable condition");
            if(purchaseCond.Contains("[guildmaster]",StringComparison.OrdinalIgnoreCase))requiredGuildMaxGrade=1;
            else if(purchaseCond.Contains("[subguildmaster and over]",StringComparison.OrdinalIgnoreCase))requiredGuildMaxGrade=2;
            else if(purchaseCond.Contains("[guildmember]",StringComparison.OrdinalIgnoreCase)
                || actionCond.Contains("[guildmember]",StringComparison.OrdinalIgnoreCase))requiredGuildMaxGrade=byte.MaxValue;
        }
        var product=ReadTemplate(item,shopProduct:true);
        return new(item,price,equipment)
        {
            Materials=payments.Select(payment=>new LocalNpcMaterialCost(payment.Template.TemplateId,payment.Count)).ToImmutableArray(),
            Purchase=new(product,payments.ToImmutable(),limits.FirstOrDefault(),(byte)minimumLevel)
            {
                AdditionalLimits=limits.Skip(1).ToImmutableArray(),
                RefundProduct=refundProduct,
                RequiredGuildMaxGrade=requiredGuildMaxGrade
            }
        };

        LocalItemTemplate ReadTemplate(uint id,bool shopProduct=false)
        {
            if(id==490011648&&id==item)throw new InvalidDataException("Guild coin acquisition requires its guild-cap owner");
            if(templates.TryGetValue(id,out var ready))return ready;
            string? resource=_resources.TryResolve("equipment",id);bool isEquipment=resource is not null;
            resource??=_resources.Resolve("stackable",id);
            string text=_resources.Text(resource);
            if(id==490011648)
            {
                // Native 52F2612/52F27EE overwrite the same raw+7BC field;
                // this resource ends as quest kind8, ordinary inventory0.
                // Only debit the existing coin; guild acquisition caps are separate.
                var types=new GiftResourceScript(text).Fields.Where(field=>field.Name=="stackable type").ToArray();
                if(id==item||types.Length!=2||types[0].Value!="`[material]` 0"||types[1].Value!="`[quest]` 0")
                    throw new InvalidDataException("Guild coin requires its confirmed payment-only classification");
                text=text.Replace("\r","").Remove(types[0].Start,types[0].End-types[0].Start);
            }
            var tokens=LocalPvfItemTemplates.HasQualificationField(text)?_resources.WeaponRequirementTokens(resource):null;
            LocalItemTemplate template;
            try{template=LocalPvfGiftItemTemplates.Parse(id,isEquipment,text,_resources.Hash(resource),tokens,shopProductSource:shopProduct);}
            catch(InvalidDataException ex)
            {
                if(_resources.BudgetPolicy.IsClient110&&id is not (0 or 1 or 2))
                {
                    try{template=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(id,isEquipment,text,_resources.Hash(resource),tokens,isClient110:true);}
                    catch(InvalidDataException){throw new InvalidDataException($"NPC {(id==item?"product":"payment")} {id} has an incomplete acquisition template: {ex.Message}",ex);}
                }
                else
                {
                    throw new InvalidDataException($"NPC {(id==item?"product":"payment")} {id} has an incomplete acquisition template: {ex.Message}",ex);
                }
            }
            templates.Add(id,template);return template;
        }
    }

    private static ImmutableArray<LocalNpcPurchaseLimit> ReadNpcPurchaseLimits(GiftResourceScript script)
    {
        string current=script.Section("purchase limit"),legacy=script.Section("daily purchase limit");
        bool daily=script.Fields.Any(field=>field.Name=="reset daily purchase item");
        bool monthly=script.Fields.Any(field=>field.Name=="reset monthly purchase item");
        if(current.Length!=0)
        {
            if(legacy.Length!=0||daily||monthly)throw new InvalidDataException("NPC product mixes old and new purchase limits");
            const string grammar=@"`(account|character)`\s+`(daily|weekly|monthly|accumulate)`\s+([1-9]\d*)(?=\s|$)";
            var rows=Regex.Matches(current,grammar,RegexOptions.CultureInvariant);
            if(rows.Count is <1 or >2||Regex.Replace(current,grammar,"",RegexOptions.CultureInvariant).Trim().Length!=0
                ||rows.Select(row=>row.Groups[1].Value).Distinct().Count()!=rows.Count)
                throw new InvalidDataException("NPC purchase limit scope, period or count is unsupported or repeated");
            return rows.Select(match=>new LocalNpcPurchaseLimit(match.Groups[1].Value=="account",match.Groups[2].Value switch
            {
                "daily"=>LocalCashPurchasePeriod.Daily,"weekly"=>LocalCashPurchasePeriod.Weekly,
                "monthly"=>LocalCashPurchasePeriod.Monthly,_=>LocalCashPurchasePeriod.Lifetime
            },Number(match.Groups[3].Value,"purchase limit"))).ToImmutableArray();
        }
        if(legacy.Length==0)
        {
            if(daily||monthly||script.Fields.Any(field=>field.Name is "purchase limit" or "daily purchase limit"))
                throw new InvalidDataException("NPC reset marker or empty purchase limit has no valid counter definition");
            return [];
        }
        if(daily&&monthly)throw new InvalidDataException("NPC legacy purchase limit has conflicting reset periods");
        foreach(string name in new[]{"reset daily purchase item","reset monthly purchase item"})
            if(script.Fields.Count(field=>field.Name==name)>1||script.Section(name).Length!=0)
                throw new InvalidDataException("NPC legacy reset requires one empty marker");
        var old=Regex.Match(legacy,@"^`(account|character|charac)`\s+([1-9]\d*)$",RegexOptions.CultureInvariant);
        if(!old.Success)throw new InvalidDataException("NPC legacy purchase limit scope or count is unsupported");
        // AF044 stores an accumulate counter unless an explicit reset marker
        // changes the period. The legacy field's name does not imply daily.
        return [new(old.Groups[1].Value=="account",daily?LocalCashPurchasePeriod.Daily:monthly?LocalCashPurchasePeriod.Monthly:LocalCashPurchasePeriod.Lifetime,
            Number(old.Groups[2].Value,"daily purchase limit"))];
    }

    private static uint Number(string value,string field)
        =>uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint number)?number
            :throw new InvalidDataException("NPC field must contain exactly one nonnegative integer: "+field);
}
