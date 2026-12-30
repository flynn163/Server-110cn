using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalAuctionItemInfo(byte Rarity,byte Level,ushort Category,int Extra0,int Extra1,int Extra2);
public sealed partial class LocalAuctionCatalog : ILocalAuctionCatalog
{
    private readonly LocalPlayerMailPolicy _mail;
    private readonly CommerceResourceTexts _resources;
    private readonly object _permissionGate=new();
    private ImmutableDictionary<uint,LocalAuctionItemPermission> _permissions=ImmutableDictionary<uint,LocalAuctionItemPermission>.Empty;
    private readonly Lazy<ImmutableDictionary<uint,long>> _gold;
    private readonly Lazy<ImmutableDictionary<uint,LocalAuctionItemInfo>> _items;
    private readonly Lazy<ImmutableDictionary<ushort,ImmutableHashSet<byte>>> _optionCategories;
    public LocalAuctionCatalog(PvfResourceProvider resources,LocalPlayerMailPolicy mail)
    {
        _mail=mail;_resources=new(resources);
        _gold=new(()=>ParseGoldAmounts(resources.ReadCommerceIndex("stackable").Entries));
        _items=new(()=>ParseItemInfo(resources.ReadAuctionItemInfo(),resources.BudgetPolicy.MaxCommerceTextBytes));
        _optionCategories=new(()=>LocalAuctionItemCatalog.ParseOptionCategories(resources.ReadText("etc/randomoption/auctionrandomcategory.etc",1024*1024)));
    }
    public long GoldAmount(uint templateId)=>_gold.Value.GetValueOrDefault(templateId);
    public LocalAuctionItemInfo? ItemInfo(uint templateId)=>_items.Value.GetValueOrDefault(templateId);
    public ImmutableHashSet<byte>? OptionIds(ushort key)=>_optionCategories.Value.GetValueOrDefault(key);
    LocalAuctionSearchItem? ILocalAuctionCatalog.ItemInfo(uint templateId)=>ItemInfo(templateId) is {} info?new(info.Rarity,info.Level,info.Category):null;
    public IEnumerable<KeyValuePair<uint,LocalAuctionSearchItem>> SearchItems()
        =>_items.Value.Select(pair=>new KeyValuePair<uint,LocalAuctionSearchItem>(pair.Key,new(pair.Value.Rarity,pair.Value.Level,pair.Value.Category)));
    public long GoldCarryLimit(byte level)=>_mail.GoldCarryLimit(level);
    public long ItemWeight(uint templateId)=>_mail.ItemWeight(templateId);
    public LocalPlayerMailAttachmentPolicy? Attachment(uint templateId)=>_mail.Attachment(templateId);
    public LocalItemTemplate? TradeTemplate(uint templateId)=>_mail.TradeTemplate(templateId);
    public LocalItemTemplate? WeiyangTradeTemplate(uint templateId)=>_mail.WeiyangTradeTemplate(templateId);
    public bool AllowClient110ExtendedMail=>_mail.AllowClient110ExtendedMail;
    public LocalAuctionItemPermission? AuctionAttachment(uint templateId)=>_permissions.GetValueOrDefault(templateId);
    public void Prepare(IEnumerable<uint> templates)
    {
        uint[] ids=templates.Distinct().ToArray();_mail.Prepare(ids);
        lock(_permissionGate)
        {
            var next=_permissions.ToBuilder();
            foreach(uint id in ids)
            {
                if(next.ContainsKey(id)||_mail.Attachment(id) is not {} existing)continue;
                string? path=_resources.TryResolve("equipment",id)??_resources.TryResolve("stackable",id);
                if(path is null)continue;
                var permission=LocalAuctionItemCatalog.ParsePermission(id,_resources.Text(path),_resources.Hash(path),
                    existing.TradeOnlyAuction?_mail.WearLimitedEquipment(id):null);
                if(permission.ResourceHash!=existing.ResourceHash)throw new InvalidDataException("Auction permission and frozen template resource differ");
                next.Add(id,permission);
            }
            _permissions=next.ToImmutable();
        }
    }
    public static ImmutableDictionary<uint,long> ParseGoldAmounts(IReadOnlyDictionary<long,string> index)
    {
        var result=ImmutableDictionary.CreateBuilder<uint,long>();
        foreach(var pair in index)
        {
            var match=Regex.Match(pair.Value.Replace('\\','/'),@"\Astackable/cash/chn_trade_gold/gold_([1-9][0-9]*)m\.stk\z",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(!match.Success)continue;
            if(pair.Key is <=0 or >int.MaxValue||!long.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out long millions)
                ||millions>int.MaxValue/1_000_000)throw new InvalidDataException("Auction gold denomination is outside the native wallet range");
            result.Add((uint)pair.Key,millions*1_000_000);
        }
        return result.ToImmutable();
    }
    public static ImmutableDictionary<uint,LocalAuctionItemInfo> ParseItemInfo(string text,int maxBytes=2*1024*1024)
    {
        if(text.Length>maxBytes)throw new InvalidDataException("Auction item metadata exceeds its admission limit");
        var result=ImmutableDictionary.CreateBuilder<uint,LocalAuctionItemInfo>();
        var rows=Regex.Matches(text,@"\G\s*(-?[0-9]+)\s+([0-9]+)\s+([0-9]+)\s+`[^`]*`\s+`[^`]*`\s+([0-9]+)\s+([0-9]+)\s+([0-9]+)\s+([0-9]+)",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(3));
        int consumed=0;
        foreach(Match row in rows)
        {
            if(!long.TryParse(row.Groups[1].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long id)
                ||id is 0 or < -int.MaxValue or >int.MaxValue
                ||!byte.TryParse(row.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte rarity)
                ||!byte.TryParse(row.Groups[3].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte level)
                ||!ushort.TryParse(row.Groups[4].Value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort category)
                ||!int.TryParse(row.Groups[5].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int extra0)
                ||!int.TryParse(row.Groups[6].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int extra1)
                ||!int.TryParse(row.Groups[7].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int extra2))
                throw new InvalidDataException("Auction metadata integer is outside its field range");
            if(id>0&&!result.TryAdd((uint)id,new(rarity,level,category,extra0,extra1,extra2)))
                throw new InvalidDataException("Auction metadata repeats an item identity");
            consumed=row.Index+row.Length;
        }
        if(!string.IsNullOrWhiteSpace(text[consumed..]))throw new InvalidDataException("Auction metadata must contain complete nine-field records");
        return result.ToImmutable();
    }
}
