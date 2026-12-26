using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// 110CN etc/tradingsystem.etc：时空石商人（南瓜球 609、红尾乔纳森 476 等）的 [item list] 定价、
// [shop item] 商品、底部 [particular trade item list] 交换列表都由该文件声明；材料与限购取自各 .stk。
public sealed partial class LocalCommerceCatalog
{
    private const string TradingSystemPath = "etc/tradingsystem.etc";
    private readonly Dictionary<(uint Npc,uint Item),LocalNpcOffer> _tradingSystem=[];
    private readonly HashSet<uint> _tradingSystemMerchants=[];
    public LocalTradingSystemTrade? TradingSystemTrade { get; private set; }

    private void PrepareTradingSystemTrade(HashSet<uint> supported)
    {
        if(!_resources.BudgetPolicy.IsClient110||_resources.OptionalText(TradingSystemPath) is not {} source)
            return;

        var text=string.Join('\n',source.TrimEnd('\0').Split('\n',StringSplitOptions.TrimEntries));
        var prices=new Dictionary<uint,(uint SellPrice,uint BuyPrice)>();
        var npcItems=new Dictionary<uint,List<uint>>();
        var merchantOrder=new List<uint>();
        foreach(string block in CommerceResourceTexts.Blocks(text,"trade item list"))
        {
            uint npc=LeadingTokens(block,"trade merchant") is [var merchant,..] && merchant is >0 and <=int.MaxValue
                ?(uint)merchant:throw new InvalidDataException("Invalid 110CN trading system merchant");
            if(!merchantOrder.Contains(npc))merchantOrder.Add(npc);
            var items=npcItems.TryGetValue(npc,out var known)?known:(npcItems[npc]=[]);
            foreach(Match row in Regex.Matches(CommerceResourceTexts.Section(block,"item list"),
                @"(?m)^[ \t]*(\d+)[ \t]+(\d+)[ \t]+([0-9]+(?:\.[0-9]+)?)[ \t]+(\d+)[ \t]*$"))
            {
                uint item=Number(row.Groups[1].Value,"trade item");
                uint sellPrice=Number(row.Groups[2].Value,"trade item sell price");
                if(!decimal.TryParse(row.Groups[3].Value,NumberStyles.Number,CultureInfo.InvariantCulture,out decimal rate)
                    ||rate<=0||sellPrice==0||item is 0 or >int.MaxValue)
                    throw new InvalidDataException("Invalid 110CN trading system item price");
                // 原生按 sellPrice * buyRate 取整：10158700 -> 6666 * 1.25 = 8332。
                uint buyPrice=checked((uint)(sellPrice*rate));
                // 多个商人共享同一条定价（609 与 476 都卖时空石），只需保证数值一致。
                if(buyPrice==0||prices.TryGetValue(item,out var shared)&&shared!=(sellPrice,buyPrice))
                    throw new InvalidDataException("Invalid 110CN trading system item price");
                prices[item]=(sellPrice,buyPrice);
                if(!items.Contains(item))items.Add(item);
            }
            foreach(string token in CommerceResourceTexts.Section(block,"shop item")
                .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))
                if(uint.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out uint shopItem)
                    &&shopItem is >0 and <=int.MaxValue&&!items.Contains(shopItem))
                    items.Add(shopItem);
        }
        if(merchantOrder.Count is 0 or >64)
            throw new InvalidDataException("Invalid 110CN trading system merchant list");

        var particular=new Dictionary<uint,ImmutableArray<uint>>();
        foreach(string block in CommerceResourceTexts.Blocks(text,"particular trade item list"))
        {
            var tokens=LeadingTokens(block,"particular trade item");
            if(tokens.Length==0)continue;
            if(tokens[0] is <=0 or >int.MaxValue)throw new InvalidDataException("Invalid 110CN trading system particular merchant");
            uint npc=(uint)tokens[0];
            if(!merchantOrder.Contains(npc))merchantOrder.Add(npc);
            var ids=ImmutableArray.CreateBuilder<uint>();
            // 原生行是 npcId <opaque> itemId -1 itemId -1 ...；第二个字段语义未定，跳过它不影响解析。
            for(int at=2;at+1<tokens.Length;at+=2)
                if(tokens[at] is >0 and <=int.MaxValue&&!ids.Contains((uint)tokens[at]))
                    ids.Add((uint)tokens[at]);
            particular[npc]=ids.ToImmutable();
        }

        var goldOrMaterial=new HashSet<uint>();
        foreach(string block in CommerceResourceTexts.Blocks(text,"is enable only gold or material"))
            foreach(long id in LeadingTokens(block,"gold or material item"))
                if(id is >0 and <=int.MaxValue)
                    goldOrMaterial.Add((uint)id);

        var templates=new Dictionary<uint,LocalItemTemplate>();
        var owned=new HashSet<uint>(goldOrMaterial);
        foreach(uint npc in merchantOrder.Order())
        {
            // [item list]/[shop item] 与底部 [particular trade item list] 都是该商人的可购买项。
            IEnumerable<uint> items=npcItems.GetValueOrDefault(npc)??[];
            if(particular.TryGetValue(npc,out var extra)&&!extra.IsDefault)items=items.Concat(extra);
            // [trade item list] 商人（含 609 南瓜球、476 红尾乔纳森）必须全部解析通过；
            // 只出现在 [particular trade item list] 的商人允许按 PVF 差异记录缺口。
            bool required=npcItems.ContainsKey(npc);
            foreach(uint item in items.Distinct().Order().ToArray())
            {
                owned.Add(item);
                TryPrepareTradingSystemItem(npc,item,prices,templates,supported,required);
            }
        }

        // 收购：只有同时具备 [item list] 卖价与 .stk [sale limit] 的物品可以被该商人回收。
        var salePrices=ImmutableDictionary.CreateBuilder<uint,uint>();
        var saleLimits=ImmutableDictionary.CreateBuilder<uint,LocalNpcPurchaseLimit>();
        var saleQuotas=ImmutableDictionary.CreateBuilder<uint,uint>();
        foreach(var pair in prices.OrderBy(row=>row.Key))
        {
            if(ReadTradingSystemSaleLimit(pair.Key) is not {} limit)continue;
            salePrices.Add(pair.Key,pair.Value.SellPrice);
            saleLimits.Add(pair.Key,limit);
            saleQuotas.Add(pair.Key,checked(LocalTradingSystemTrade.SaleQuotaBase-(uint)saleQuotas.Count));
        }

        _tradingSystemMerchants.Clear();
        _tradingSystemMerchants.UnionWith(merchantOrder);
        _merchantNpcs.UnionWith(merchantOrder);
        TradingSystemTrade=new LocalTradingSystemTrade(_tradingSystemMerchants.ToImmutableHashSet(),
            salePrices.ToImmutable(),saleLimits.ToImmutable(),saleQuotas.ToImmutable(),
            particular.ToImmutableDictionary(),owned.ToImmutableHashSet());
    }

    private void TryPrepareTradingSystemItem(uint npc,uint item,Dictionary<uint,(uint SellPrice,uint BuyPrice)> prices,
        Dictionary<uint,LocalItemTemplate> templates,HashSet<uint> supported,bool required)
    {
        try
        {
            var offer=ReadNpcPurchase(item,templates);
            var purchase=offer.Purchase??throw new InvalidDataException("110CN trading system product has no acquisition rule");
            if(offer.Equipment||purchase.RefundProduct!=0)
                throw new InvalidDataException("110CN trading system product requires its stackable exchange rule");
            _tradingSystem[(npc,item)]=offer with
            {
                TradingSystem=true,
                UnitPrice=prices.TryGetValue(item,out var row)?row.BuyPrice:0
            };
            supported.Add(item);
            foreach(var material in offer.Materials)supported.Add(material.TemplateId);
        }
        catch(Exception error) when (error is InvalidDataException or IOException)
        {
            // 非目标商人（100000277/100000461/400001123）的 [particular trade item list] 存在无法解析的礼盒条目，
            // 记录缺口后继续；[trade item list] 商人（609/476 等）的商品仍必须完整解析。
            if(required)throw;
            _npcProductGaps.Add(new(npc,0,item,_resources.TryResolve("stackable",item)??"",error.Message));
        }
    }

    private LocalNpcPurchaseLimit? ReadTradingSystemSaleLimit(uint item)
    {
        string section;
        try
        {
            string path=_resources.TryResolve("equipment",item)??_resources.Resolve("stackable",item);
            section=CommerceResourceTexts.Section(_resources.Text(path),"sale limit");
        }
        catch(Exception error) when (error is InvalidDataException or FileNotFoundException)
        {
            return null;
        }
        if(section.Length==0)return null;
        var row=Regex.Match(section,@"^\s*`(account|character)`\s+`(daily|weekly|monthly|accumulate)`\s+([1-9]\d*)\s*$",
            RegexOptions.CultureInvariant);
        if(!row.Success)return null;
        uint count=Number(row.Groups[3].Value,"sale limit");
        if(count==0)return null;
        return new LocalNpcPurchaseLimit(row.Groups[1].Value=="account",row.Groups[2].Value switch
        {
            "daily"=>LocalCashPurchasePeriod.Daily,"weekly"=>LocalCashPurchasePeriod.Weekly,
            "monthly"=>LocalCashPurchasePeriod.Monthly,_=>LocalCashPurchasePeriod.Lifetime
        },count);
    }

    private LocalNpcOffer ResolveTradingSystemNpc(LocalCharacter character,uint npc,uint template)
    {
        RequireNpc(character,npc);
        if(!_tradingSystem.TryGetValue((npc,template),out var offer))
            throw new InvalidDataException("110CN trading system product is unavailable for this merchant");
        return offer;
    }

    // [particular trade item list] 的数量列原生写作 -1（不限量），因此按有符号整数读取。
    private static long[] LeadingTokens(string block,string context)
    {
        int end=block.IndexOf('\n');
        var tokens=new List<long>();
        foreach(string token in (end<0?block:block[..end]).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))
            tokens.Add(long.TryParse(token,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value)
                ?value:throw new InvalidDataException("Invalid 110CN trading system "+context));
        return [..tokens];
    }
}
