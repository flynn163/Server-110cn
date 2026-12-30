using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Preparation alone reads resources. All owner and writer checks use frozen metadata.</summary>
public sealed class LocalPlayerMailPolicy : ILocalPlayerMailPolicy
{
    private readonly CommerceResourceTexts _resources;private readonly ILocalItemTemplates _templates;
    private readonly ILocalWeiyangAssetCatalog? _weiyang;
    private readonly object _prepareGate=new();
    private ImmutableDictionary<byte,long> _gold=ImmutableDictionary<byte,long>.Empty;
    private ImmutableDictionary<uint,long> _weight=ImmutableDictionary<uint,long>.Empty;
    private ImmutableDictionary<uint,LocalPlayerMailAttachmentPolicy> _attachments=ImmutableDictionary<uint,LocalPlayerMailAttachmentPolicy>.Empty;
    private ImmutableDictionary<uint,LocalItemTemplate> _tradeTemplates=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private sealed record MailItemWeight(long Value);
    private sealed record MailItemMetadata(long Weight,string ResourceHash,LocalMailAttachmentRule Rule,bool LifetimeRestricted,bool TradeOnlyAuction=false);
    public LocalPlayerMailPolicy(PvfResourceProvider resources,ILocalItemTemplates templates,ILocalWeiyangAssetCatalog? weiyang=null)
        :this(new CommerceResourceTexts(resources),templates) { _weiyang=weiyang; }
    private LocalPlayerMailPolicy(CommerceResourceTexts resources,ILocalItemTemplates templates)
    {_resources=resources;_templates=templates;}
    public static LocalPlayerMailPolicy Parse(IReadOnlyDictionary<string,string> texts,
        IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices,ILocalItemTemplates templates)
        =>new(new CommerceResourceTexts(texts,indices),templates);
    public int Prepare(IEnumerable<uint> ids)
    {
        lock(_prepareGate)return PrepareCore(ids);
    }
    internal void RequireSource(CommerceResourceTexts resources)
    {if(!_resources.SharesSourceWith(resources))throw new InvalidOperationException("Batched mail metadata requires the same resource provider owner");}
    private int PrepareCore(IEnumerable<uint> ids)
    {
        var preparation=BeginPreparation();
        ResourcePreparationBatch.Run(ids,id=>preparation.Read(new(_resources,id)),preparation.Merge);
        return preparation.Publish();
    }
    internal Preparation BeginPreparation()
    {
        if(_gold.Count==0)_gold=ParseGold(_resources.Text("etc/goldlimitbylevel.etc"),_resources.BudgetPolicy.IsClient110);
        return new(this);
    }
    internal sealed record PreparedMailItem(uint Id,long Weight,LocalPlayerMailAttachmentPolicy? Attachment,LocalItemTemplate? TradeTemplate=null);
    internal sealed class Preparation(LocalPlayerMailPolicy owner)
    {
        private readonly ImmutableDictionary<uint,long>.Builder _weights=owner._weight.ToBuilder();
        private readonly ImmutableDictionary<uint,LocalPlayerMailAttachmentPolicy>.Builder _attachments=owner._attachments.ToBuilder();
        private readonly ImmutableDictionary<uint,LocalItemTemplate>.Builder _tradeTemplates=owner._tradeTemplates.ToBuilder();
        internal PreparedMailItem? Read(ResourceItemFacts resource)
        {
            resource.RequireSource(owner._resources);
            uint id=resource.Id;
            if(id==0 || _weights.ContainsKey(id) && (_attachments.ContainsKey(id) || owner._templates.Get(id) is null))return null;
            // The current PVF equipment/stackable indices bound this owner-local snapshot.
            // A fixed template quota must not reject a larger, otherwise valid drop catalog.
            string path=resource.Path;
            var template=owner._templates.Get(id);
            // Saved unsupported templates still get authoritative weight; they acquire no new mail/grant permission.
            if(template is null)
            {
                long weight=owner._resources.Cached("mail-weight",path,()=>new MailItemWeight(ParseWeight(resource.Script))).Value;
                return new(id,weight,null);
            }
            var metadata=owner._resources.Cached("mail-attachment",template.PvfGiftItem?"gift:"+path:path,()=>owner.ReadItemMetadata(resource,template.PvfGiftItem));
            if(metadata.ResourceHash!=template.ResourceHash)
                throw new InvalidDataException("Mail attachment and ordinary template resource identities differ");
            // The ordinary material parser stores dungeon tickets without a finite
            // counter. Only the explicit free, one-trade PVF shape can supply it.
            bool material=owner.AllowClient110ExtendedMail
                &&metadata is {Rule:LocalMailAttachmentRule.TradeLimit,LifetimeRestricted:false,TradeOnlyAuction:false}
                &&template is {Kind:LocalItemKind.Stackable,FirstBagSlot:121,LastBagSlot:176,PvfGiftItem:false,
                    InitialSealed:false,AccountAfterFirstTrade:false,TradePolicy:null}
                &&resource.Script.Section("stackable type")=="`[material]` 0"&&resource.Script.Section("attach type")=="`[free]`"
                &&Regex.IsMatch(resource.Script.Section("trade limit"),@"^1\s+`\[account\]`$",RegexOptions.CultureInvariant);
            var trade=ExtendedTradeTemplate(resource,material?template with
                {PvfGiftItem=true,AccountAfterFirstTrade=true,TradePolicy=new(1,true,template.ResourceHash)}:template);
            var attachment=new LocalPlayerMailAttachmentPolicy(id,metadata.ResourceHash,metadata.Rule,metadata.LifetimeRestricted)
            {
                TradeOnlyAuction=metadata.TradeOnlyAuction,OneTradeMaterial=material&&trade is not null
            };
            if(trade?.TradePolicy is not null)
                attachment=attachment with {TradeEnchantLevels=owner.ReadTradeEnchantLevels(resource,trade)};
            return new(id,metadata.Weight,attachment,trade);
        }
        internal void Merge(PreparedMailItem? row)
        {if(row is not null){_weights[row.Id]=row.Weight;if(row.Attachment is not null)_attachments[row.Id]=row.Attachment;
            if(row.TradeTemplate is not null)_tradeTemplates[row.Id]=row.TradeTemplate;}}
        internal int Publish()
        {owner._weight=_weights.ToImmutable();owner._attachments=_attachments.ToImmutable();owner._tradeTemplates=_tradeTemplates.ToImmutable();return owner._weight.Count;}
    }
    private ImmutableArray<byte> ReadTradeEnchantLevels(ResourceItemFacts resource,LocalItemTemplate template)
    {
        try
        {
            if(template.MonsterCard)return LocalCardUpgradeCatalog.TargetLevels(resource.Script);
            if(resource.Script.Section("stackable type")!="`[enchant waste]` 0")return [];
            uint card=LocalEquipmentCraftCatalog.EnchantCardIdentity(resource.Text);
            if(_resources.TryResolve("stackable",card) is not {} path)return [];
            return LocalEquipmentCraftCatalog.ParseEnchant(resource.Id,resource.Text,resource.Hash,
                _resources.Text(path),_resources.Hash(path)).UpgradeLevels;
        }
        catch(InvalidDataException){return [];}
    }

    private static LocalItemTemplate? ExtendedTradeTemplate(ResourceItemFacts resource,LocalItemTemplate template)
    {
        if(template.Kind is not (LocalItemKind.Stackable or LocalItemKind.Equipment or LocalItemKind.Weapon)
            ||template.TradePolicy is null&&template.ResourceExpiration is null
            &&template.RelativeLifetimeSeconds==0&&!template.DailyDeletion&&template.WeeklyDeletionDay is null&&!template.FatigueTimeMonthlyDeletion)return null;
        try
        {
            var permission=LocalAuctionItemCatalog.ParsePermission(resource.Id,resource.Text,resource.Hash);
            if(permission.Rule is not (LocalMailAttachmentRule.Free or LocalMailAttachmentRule.TradeLimit)
                ||permission.TradeLimit!=(template.TradePolicy?.Limit??0)||permission.AccountAfterTrade!=(template.TradePolicy?.AccountAfterTrade??false))return null;
            bool timed=template.ResourceExpiration is not null||template.RelativeLifetimeSeconds>0||template.DailyDeletion
                ||template.WeeklyDeletionDay is not null||template.FatigueTimeMonthlyDeletion;
            if(permission.LifetimeRestricted!=timed||resource.Script.Fields.Any(f=>f.Name is "period" or "expire time" or "lifetime" or "equipment duration"
                or "monthly delete item" or "usable datetime" or "usable period after unsealing" or "title expiry date"))return null;
            if(timed)
            {
                var fields=resource.Script.Fields.Where(f=>f.Name is "expiration date" or "usable period" or "daily delete item"
                    or "weekly delete item" or "fatiguetime monthly delete").ToArray();
                long? expectedExpiration=LocalFixedExpirationPolicy.DisableFixedExpirations?null:LocalPvfGiftItemTemplates.Expiration(resource.Script.Section("expiration date"));
                bool expectedMonthly=!LocalFixedExpirationPolicy.DisableFixedExpirations&&fields.Any(f=>f.Name=="fatiguetime monthly delete");
                if(fields.Select(f=>f.Name).Distinct().Count()!=fields.Length
                    ||expectedExpiration!=template.ResourceExpiration
                    ||LocalPvfGiftItemTemplates.RelativeLifetime(resource.Script.Section("usable period"))!=template.RelativeLifetimeSeconds
                    ||fields.Any(f=>f.Name=="daily delete item")!=template.DailyDeletion
                    ||fields.Any(f=>f.Name=="daily delete item"&&f.Value!="1")
                    ||expectedMonthly!=template.FatigueTimeMonthlyDeletion
                    ||fields.Any(f=>f.Name=="fatiguetime monthly delete"&&f.Value.Length!=0))return null;
                byte? weekday=fields.Any(f=>f.Name=="weekly delete item")?LocalPvfDeletionCalendar.Weekly(resource.Script.Section("weekly delete item")):null;
                if(weekday!=template.WeeklyDeletionDay)return null;
            }
            return template;
        }
        catch(InvalidDataException){return null;}
    }
    public bool AllowClient110ExtendedMail=>_resources.BudgetPolicy.IsClient110;
    internal LocalItemTemplate? WearLimitedEquipment(uint id)
        =>AllowClient110ExtendedMail&&_templates.Get(id) is {} template&&_templates.BindsOnWear(template)?template:null;
    public LocalItemTemplate? TradeTemplate(uint templateId)
    {
        if(_tradeTemplates.TryGetValue(templateId,out var cached))return cached;
        if(_resources.BudgetPolicy.IsClient110 && templateId!=0 && !_attachments.ContainsKey(templateId))
            TryPrepareClient110OnDemand(templateId);
        return _tradeTemplates.GetValueOrDefault(templateId);
    }
    public LocalItemTemplate? WeiyangTradeTemplate(uint templateId)=>_weiyang?.Get(templateId);
    private MailItemMetadata ReadItemMetadata(ResourceItemFacts resource,bool giftItem=false)
    {
        string text=resource.Text;
        var script=resource.Script;
        long weight=ParseWeight(script,_resources.BudgetPolicy.IsClient110);
        string hash=resource.Hash;
        string attach=(giftItem?script.Section("attach type"):CommerceResourceTexts.Section(text,"attach type")).Trim();
        var rule=attach switch
        {
            "`[free]`"=>LocalMailAttachmentRule.Free,
            "`[account]`" or "`[account bound]`" or "`[account-bind]`"=>LocalMailAttachmentRule.Account,
            "`[sealing]`" or "`[seal]`" or "`[sealing trade]`"=>LocalMailAttachmentRule.Sealed,
            "`[trade limit]`"=>LocalMailAttachmentRule.TradeLimit,
            _=>LocalMailAttachmentRule.Unsupported
        };
        // Fresh zero-trade acquisition does not authorize a transfer that must update a finite trade counter.
        if(script.Fields.Any(field=>field.Name is "trade limit" or "trade limit max"))
            rule=LocalMailAttachmentRule.TradeLimit;
        string timedPattern=LocalFixedExpirationPolicy.DisableFixedExpirations
            ?@"(?im)^\[(?:usable period|period|expire time|lifetime|equipment duration|daily delete item|weekly delete item|monthly delete item)\][ \t]*$"
            :@"(?im)^\[(?:expiration date|usable period|period|expire time|lifetime|equipment duration|daily delete item|weekly delete item|monthly delete item)\][ \t]*$";
        bool timed=Regex.IsMatch(text,timedPattern,RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        bool tradeOnlyAuction=script.Fields.Any(field=>field.Name=="trade only auction"&&field.Value.Length==0);
        return new(weight,hash,rule,timed,tradeOnlyAuction);
    }
    public long GoldCarryLimit(byte level)=>_gold.TryGetValue(level,out long value)?value:throw new InvalidDataException("Asset gold limit requires a prepared actual level 0..100");
    public long ItemWeight(uint templateId)
    {
        if(_weight.TryGetValue(templateId,out long value))return value;
        // A gift/reward template acquired after startup is not in the frozen weight
        // snapshot. Its PVF row remains authoritative; weigh exactly that one template
        // on demand instead of failing the whole open. Never invent a default weight.
        lock(_prepareGate)
        {
            if(_weight.TryGetValue(templateId,out value))return value;
            // Startup preparation can already exceed former fixed cache quotas.
            // Only IDs in this owner's finite PVF indices may add a weight row.
            if(templateId==0)
                throw new InvalidDataException("Asset weight metadata was not prepared");
            string? path=_resources.TryResolve("equipment",templateId)??_resources.TryResolve("stackable",templateId);
            if(path is null)throw new InvalidDataException("Saved ordinary asset has no authoritative weight metadata");
            value=ParseWeight(_resources.Text(path));
            _weight=_weight.SetItem(templateId,value);
            return value;
        }
    }
    public LocalPlayerMailAttachmentPolicy? Attachment(uint templateId)
    {
        if(_attachments.TryGetValue(templateId,out var cached))return cached;
        if(_resources.BudgetPolicy.IsClient110 && templateId!=0)
            TryPrepareClient110OnDemand(templateId);
        return _attachments.GetValueOrDefault(templateId);
    }
    private void TryPrepareClient110OnDemand(uint templateId)
    {
        try
        {
            if(_templates.Get(templateId) is null && _templates is LocalPvfItemTemplates pvfTemplates)
                pvfTemplates.Prepare([templateId]);
            if(_templates.Get(templateId) is not null)
                Prepare([templateId]);
        }
        catch(Exception error) when(error is FileNotFoundException or InvalidDataException) { }
    }
    public static long ParseWeight(string text)=>ParseWeight(new GiftResourceScript(text),isClient110:false);
    private static long ParseWeight(GiftResourceScript script,bool isClient110=false)
    {
        // Native equipment052CE671 and stackable052F418B overwrite the same
        // resource+98 scalar for each weight tag, in script order.
        long weight=0;
        foreach(var field in script.Fields.Where(field=>field.Name=="weight"))
        {
            if(!long.TryParse(field.Value,NumberStyles.None,CultureInfo.InvariantCulture,out long value)||value<0||value>int.MaxValue)
            {
                if(isClient110)
                {
                    if(decimal.TryParse(field.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out decimal dec))
                        value=Math.Clamp((long)decimal.Truncate(dec),0L,int.MaxValue);
                    else continue;
                }
                else throw new InvalidDataException("Ordinary item weight metadata is invalid");
            }
            weight=value;
        }
        return weight;
    }
    public static ImmutableDictionary<byte,long> ParseGold(string text)=>ParseGold(text,isClient110:false);
    internal static ImmutableDictionary<byte,long> ParseGold(string text,bool isClient110)
    {
        var section=Regex.Match(text,@"\A\s*\[gold limit from level\]\s*(.*?)\[/gold limit from level\]\s*\z",RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!section.Success)throw new InvalidDataException("Missing complete authoritative gold limit table");
        string[] fields=section.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(!isClient110)
        {
            if(fields.Length!=202)throw new InvalidDataException("Gold limit table requires exactly level 0..100 pairs");
        }
        else if(fields.Length<202)
            throw new InvalidDataException("Gold limit table requires at least level 0..100 pairs");
        var values=ImmutableDictionary.CreateBuilder<byte,long>();
        for(int level=0;level<=100;level++)
        {
            if(!int.TryParse(fields[level*2],NumberStyles.Integer,CultureInfo.InvariantCulture,out int actual) || actual!=level
                || !long.TryParse(fields[level*2+1],NumberStyles.None,CultureInfo.InvariantCulture,out long maximum)
                || maximum<0 || maximum>int.MaxValue || level>0 && maximum==0)
                throw new InvalidDataException("Authoritative gold limit level/value is invalid");
            values.Add((byte)level,maximum);
        }
        if(isClient110&&fields.Length>202)
        {
            int pos=202,expectedLevel=101;
            int tailLen=fields.Length-pos;
            int stride=tailLen%4==0?4:tailLen%2==0?2:0;
            if(stride==0)throw new InvalidDataException("Authoritative 110CN gold limit tail has unsupported column width");
            while(pos<fields.Length)
            {
                if(expectedLevel>255
                    || !int.TryParse(fields[pos],NumberStyles.Integer,CultureInfo.InvariantCulture,out int actual) || actual!=expectedLevel
                    || !long.TryParse(fields[pos+1],NumberStyles.None,CultureInfo.InvariantCulture,out long maximum)
                    || maximum<=0 || maximum>int.MaxValue)
                    throw new InvalidDataException("Authoritative gold limit level/value is invalid");
                for(int k=2;k<stride;k++)
                    if(!long.TryParse(fields[pos+k],NumberStyles.None,CultureInfo.InvariantCulture,out long extra) || extra<=0 || extra>int.MaxValue)
                        throw new InvalidDataException("Authoritative gold limit tier value is invalid");
                values.Add((byte)expectedLevel,maximum);
                pos+=stride;expectedLevel++;
            }
        }
        return values.ToImmutable();
    }
}
