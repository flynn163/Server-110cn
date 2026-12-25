using Serve100.Game;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private LocalPvfGiftBoxCatalog? _giftBoxes;
    private readonly object _giftBoxGate=new();
    public LocalGiftBoxDefinition? FindGiftBox(uint template)=>_giftBoxes?.Get(template);
    private readonly object _gmSpecialGate=new();
    private ImmutableDictionary<uint,LocalGiftSpecialProduct> _gmSpecialItems=ImmutableDictionary<uint,LocalGiftSpecialProduct>.Empty;
    private ImmutableHashSet<uint> _nonRuneLegacyChecked=ImmutableHashSet<uint>.Empty;
    private long _gmSpecialBytes;
    private ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>? _gmAbilityCases;
    public LocalGiftSpecialProduct? FindGmSpecialItem(uint template)=>_gmSpecialItems.GetValueOrDefault(template)??_giftBoxes?.GetSpecialProduct(template);
    public void PrepareGmSpecialItem(uint template)
    {
        if(_gmSpecialItems.ContainsKey(template))return;
        lock(_gmSpecialGate)
        {
            if(_gmSpecialItems.ContainsKey(template))return;
            string? path=_resources.TryResolve("equipment",template)??_resources.Resolve("stackable",template);
            string text=_resources.Text(path);
            if(new GiftResourceScript(text).Fields.Any(f=>f.Name=="ability case index"))
                _gmAbilityCases??=LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
            var product=LocalPvfGmSpecialResources.Parse(template,text,_resources.Hash(path),_gmAbilityCases);
            int bytes=JsonSerializer.SerializeToUtf8Bytes(product).Length;
            if(_gmSpecialItems.Count>=32768||_gmSpecialBytes+bytes>16*1024*1024)throw new InvalidDataException("GM special catalog exceeds its prepared item budget");
            _gmSpecialItems=_gmSpecialItems.SetItem(template,product);_gmSpecialBytes+=bytes;
        }
    }
    /// <summary>GM 直发特殊资产（护石/符文/装扮/宠物/宠物装备）：按需解析并返回完整特殊模板。</summary>
    public LocalGiftSpecialProduct? TryPrepareGmSpecial(uint template)
    {
        if(FindGmSpecialItem(template) is {} existing)return existing;
        lock(_gmSpecialGate)
        {
            if(FindGmSpecialItem(template) is {} cached)return cached;
            try{PrepareGmSpecialItem(template);}
            catch(InvalidDataException){return null;}
            catch(IOException){return null;}
            return FindGmSpecialItem(template);
        }
    }
    /// <summary>尝试将模板识别为符文或护石特殊商品；非符文/护石或无法解析时静默返回 null 并缓存负结果。</summary>
    public LocalGiftSpecialProduct? TryPrepareGmRuneOrTalisman(uint template)
    {
        if(FindGmSpecialItem(template) is {} existing)
            return existing.Template.Kind is LocalSpecialItemKind.RuneStone or LocalSpecialItemKind.RuneTotem?existing:null;
        if(_nonRuneLegacyChecked.Contains(template))return null;
        lock(_gmSpecialGate)
        {
            if(FindGmSpecialItem(template) is {} cached)
                return cached.Template.Kind is LocalSpecialItemKind.RuneStone or LocalSpecialItemKind.RuneTotem?cached:null;
            if(_nonRuneLegacyChecked.Contains(template))return null;
            try
            {
                string? equipPath=_resources.TryResolve("equipment",template);
                string? path=equipPath??_resources.TryResolve("stackable",template);
                if(path is null){_nonRuneLegacyChecked=_nonRuneLegacyChecked.Add(template);return null;}
                string text=_resources.Text(path);
                bool isRuneOrTalisman=equipPath is not null
                    ?text.Contains("`[talisman]` 16",StringComparison.Ordinal)&&new GiftResourceScript(text).Section("equipment type")=="`[talisman]` 16"
                    :text.Contains("`[rune]` 0",StringComparison.Ordinal)&&new GiftResourceScript(text).Section("stackable type")=="`[rune]` 0";
                if(!isRuneOrTalisman){_nonRuneLegacyChecked=_nonRuneLegacyChecked.Add(template);return null;}
                var product=LocalPvfGmSpecialResources.Parse(template,text,_resources.Hash(path));
                if(product.Template.Kind is not (LocalSpecialItemKind.RuneStone or LocalSpecialItemKind.RuneTotem))
                {_nonRuneLegacyChecked=_nonRuneLegacyChecked.Add(template);return null;}
                int bytes=JsonSerializer.SerializeToUtf8Bytes(product).Length;
                if(_gmSpecialItems.Count>=32768||_gmSpecialBytes+bytes>16*1024*1024)return null;
                _gmSpecialItems=_gmSpecialItems.SetItem(template,product);_gmSpecialBytes+=bytes;
                return product;
            }
            catch(InvalidDataException){_nonRuneLegacyChecked=_nonRuneLegacyChecked.Add(template);return null;}
        }
    }
    public LocalQuestTicketDefinition? FindPreparedQuestTicket(uint template)=>_giftBoxes?.Tickets.GetValueOrDefault(template);

    public LocalQuestTicketDefinition? FindQuestTicket(uint template)
    {
        if(FindPreparedQuestTicket(template) is {} prepared)return prepared;
        if(!_resources.BudgetPolicy.IsClient110)return null;
        lock(_giftBoxGate)
        {
            if(_giftBoxes?.Tickets.GetValueOrDefault(template) is {} cached)return cached;
            if(_giftBoxes?.UnavailableReasons.ContainsKey(template)==true)return null;
            PrepareGiftBoxes([template]);
            return _giftBoxes?.Tickets.GetValueOrDefault(template);
        }
    }
    public LocalLevel100CapsuleDefinition? FindLevel100Capsule()=>_giftBoxes?.Level100Capsule;
    public LocalLevel100CapsuleDefinition? FindLevelCapsule(uint template)
    {
        if(_giftBoxes?.GetLevelCapsule(template) is {} prepared)return prepared;
        if(!_resources.BudgetPolicy.IsClient110)return null;
        lock(_giftBoxGate)
        {
            if(_giftBoxes?.GetLevelCapsule(template) is {} cached)return cached;
            if(_giftBoxes?.UnavailableReasons.ContainsKey(template)==true)return null;
            PrepareGiftBoxes([template]);
            return _giftBoxes?.GetLevelCapsule(template);
        }
    }
    public LocalClassTicketDefinition? FindClassTicket(uint template)=>_giftBoxes?.GetClassTicket(template);
    public IReadOnlyDictionary<uint,string> GiftBoxUnavailableReasons=>_giftBoxes?.UnavailableReasons
        ??System.Collections.Immutable.ImmutableDictionary<uint,string>.Empty;
    private bool _contractsScanned;
    // A box acquired after startup (storage/quest/another gift pool) is not part of
    // the frozen startup root set. Its row is still the authoritative resource; parse
    // this single template on demand instead of misrouting it to the fixed-package
    // owner. The prepare gate is idempotent and keeps each failure reason.
    public LocalGiftBoxDefinition? EnsureGiftBox(uint template)
    {
        if(FindGiftBox(template) is {} prepared)return prepared;
        lock(_giftBoxGate)
        {
            if(FindGiftBox(template) is {} cached)return cached;
            if(_giftBoxes?.UnavailableReasons.ContainsKey(template)==true)return null;
            PrepareGiftBoxes([template]);
            return FindGiftBox(template);
        }
    }
    public int PrepareGiftBoxes(IEnumerable<uint> roots,LocalPvfItemTemplates? items=null)
    {
        lock(_giftBoxGate)
        {
            _giftBoxes??=new(_resources);
            int count=_giftBoxes.Prepare(roots);
            // 礼包根集不一定覆盖全部契约礼包；直接扫 stackable/cash 契约定义把映射登记齐全。
            if(!_contractsScanned){_contractsScanned=true;LocalPvfContractResources.Scan(_resources);}
            items?.RegisterGiftTemplates(_giftBoxes.Templates.Values);
            return count;
        }
    }
    internal LocalPvfGiftBoxCatalog PrepareSystemRewardDependencies(IEnumerable<uint> roots)
    {
        lock(_giftBoxGate){PrepareGiftBoxes(roots);return _giftBoxes!;}
    }
    public LocalFirecrackerDefinition? Client110Firecracker {get;private set;}

    public void PrepareClient110Firecracker(LocalPvfItemTemplates items)
    {
        if(!_resources.BudgetPolicy.IsClient110)return;
        const uint sourceId=LocalRaidEffectCoinExecutor.DuskyIslandFirecracker;
        const uint giftId=LocalRaidEffectCoinExecutor.DuskyIslandGift;
        const uint potId=490034100;
        var path=_resources.TryResolve("stackable",sourceId);
        var giftPath=_resources.TryResolve("stackable",giftId);
        if(path is null||giftPath is null)return;
        var script=new GiftResourceScript(_resources.Text(path));
        var giftScript=new GiftResourceScript(_resources.Text(giftPath));
        if(script.Section("stackable type")!="`[random reward item]` 0"
            ||script.Section("action usable place")!="`[village]` `[dont use assult]`"
            ||script.Section("shared effect")!="1"
            ||script.Section("cool time")!=LocalRaidEffectCoinExecutor.FirecrackerCooldownMs.ToString(System.Globalization.CultureInfo.InvariantCulture)
            ||script.Fields.Any(field=>field.Name is "unlimited waste" or "impossible contents" or "action type")
            ||script.Section("chn random image percent")!=@"0 100000 490034101 `Event\Animation\chn_2014_6th_firework\20140617_6th_normal.ani` ``"
            ||giftScript.Section("attach type")!="`[account]`")return;

        var catalog=PrepareSystemRewardDependencies([sourceId,giftId]);
        if(!catalog.Templates.TryGetValue(sourceId,out var source)||source.ResourceHash!=_resources.Hash(path)
            ||catalog.Get(giftId) is not {RequestOpcode:160,RandomPools.Length:1} gift
            ||gift.RandomPools[0].Entries is not [ {Weight:>0,Reward:{TemplateId:potId,Count:1,Template:not null,UnavailableReason:null}} ])
            return;
        items.RegisterGiftTemplates(catalog.Templates.Values.Where(template=>template.TemplateId is sourceId or giftId or potId));
        Client110Firecracker=new(source,gift.Template);
    }

    public IEnumerable<uint> GiftTemplateIds=>_giftBoxes?.TemplateIds??[];
    private IEnumerable<uint> GiftSpecialTemplateIds=>_giftBoxes?.SpecialProducts.Select(product=>product.Template.TemplateId)??[];
}
