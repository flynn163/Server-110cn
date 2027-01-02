using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record TownCommerceGap(uint Npc,uint Shop,string Path,string Reason,string Stage="",string References="");

public sealed partial class LocalCommerceCatalog
{
    private TownRouteCatalog.CommerceScenes? _townScenes;
    private TownCommerceVisibility? _visibility;
    private readonly Dictionary<(uint Npc,uint Shop),HashSet<uint>> _townShops=[];
    private readonly HashSet<uint> _merchantNpcs=[];
    private readonly HashSet<uint> _disassemblers=[];
    private readonly List<TownCommerceGap> _townGaps=[];
    private readonly List<InactiveActivityNpcNote> _inactiveActivityNpcs=[];
    public int TownCount=>_townScenes?.TownCount??0;
    public int AreaCount=>_townScenes?.AreaCount??0;
    public int MerchantCount=>_merchantNpcs.Count;
    public int ShopCount=>_townShops.Count;
    public int SharedShopPlacementCount=>_townShops.Sum(row=>row.Value.Count(npc=>npc!=row.Key.Npc));
    public ImmutableArray<TownRoutingGap> SceneGaps=>_townScenes?.Gaps??[];
    public ImmutableArray<TownCommerceGap> MerchantGaps=>_townGaps.ToImmutableArray();
    public ImmutableArray<InactiveActivityNpcNote> InactiveActivityNpcs=>_inactiveActivityNpcs.ToImmutableArray();
    private sealed record PreparedShopProducts(long[] Values);
    // 2023 年耕耘/夏日/金秋/15周年/罪恶装备/噩梦回廊/奥特曼/新春等原生节日商店 NPC（2024 客户端城镇 .map 已撤下摆位，
    // 在 110CN 模式下仍按原生 NPC/商店 ID 预加载，便于客户端补丁摆回或活动入口无缝交易）。
    private static readonly uint[] Client110Festival2023ShopNpcs=[
        400001446u, // 2023新春 艾泽拉·洛伊 (400000253)
        400001449u, // 2023耕耘 罪恶装备大乱斗助手 (400000257)
        400001466u, // 2023耕耘 迷你婚纱礼服赛丽亚 (400000259)
        400001468u, // 2023夏日 15周年庆典向导(赛丽亚房) (400001468)
        400001478u, // 2023夏日 夏夜旅人 (400001470)
        400001484u, // 2023夏日 庆典女王比埃里娅 (400001476)
        400000025u, // 2020/2023金秋 金秋庆典花篮 (400000034)
        400001107u, // 2020新春 谋略家诺兰 (400000097)
        500000033u, // 2020五一 索尔菲德恩尔 (400000116)
        400001482u, // 2023金秋 噩梦回廊(赛丽亚房) (400001479)
        400001483u, // 2023金秋 噩梦回廊(城镇) (400001480)
        400001486u, // 2023金秋 全息赛罗奥特曼 (400001483)
        400001491u, // 2023金秋 硬币兑换窗口 (400001482/400001481)
        400001493u, 400001494u, 400001495u, 400001496u, 400001497u // 2023金秋 奥特曼战令商店 0~4 (400001484..400001488)
    ];

    private void PrepareTownMerchants(HashSet<uint> supported)
    {
        bool isClient110=_resources.BudgetPolicy.IsClient110;
        int jobLimit=isClient110?_resources.BudgetPolicy.MaxJobId+1:16;
        _townScenes=TownRouteCatalog.CommerceScenes.Read(_resources);
        PreparePlacedRepairs();
        var shops=new LocalPvfNpcShopCatalog(_resources);
        var scripts=new Dictionary<uint,string>();
        // Preparation-only cache, bounded by distinct IDs in the bounded shop
        // resources. No per-job reparse of the same item or entire product list.
        var products=new Dictionary<uint,LocalNpcOffer?>();
        var productFailures=new Dictionary<uint,string>();
        var purchaseTemplates=new Dictionary<uint,LocalItemTemplate>();
        var reportedProducts=new HashSet<(uint Npc,uint Shop,uint Item)>();
        IEnumerable<uint> npcsToScan=isClient110
            ?_townScenes.Npcs.Concat(Client110Festival2023ShopNpcs).Distinct().Order()
            :_townScenes.Npcs.Order();
        foreach(uint npc in npcsToScan)
        {
            string refs=_townScenes.FormatReferences(npc);
            if(string.IsNullOrEmpty(refs)&&isClient110)refs="client110/festival2023";
            string? declaredNpcPath=_resources.TryResolve("npc",npc);
            if(declaredNpcPath is null)
            {
                _townGaps.Add(new(npc,0,"list/npc.lst",
                    $"NPC {npc} is absent from list/npc.lst; referenced by {refs}",
                    Stage:"NpcIndex",References:refs));
                continue;
            }
            string npcPath=TownResourcePathResolver.TryNormalize(declaredNpcPath,"npc",".npc",out string normalizedNpc)
                ?normalizedNpc:declaredNpcPath;
            string? script=TownResourcePathResolver.ResolveText(npcPath,_resources.OptionalText,out string resolvedNpcPath);
            if(script is null)
            {
                _townGaps.Add(new(npc,0,npcPath,
                    $"NPC {npc} script '{npcPath}' is missing from PVF; referenced by {refs}",
                    Stage:"NpcScript",References:refs));
                continue;
            }
            var activity=TownCommerceVisibility.EvaluateNpcActivity(script,isClient110);
            if(activity.Status==TownCommerceVisibility.NpcActivityStatus.Inactive)
            {
                _inactiveActivityNpcs.Add(new(npc,activity.ActivityId,resolvedNpcPath,refs));
                continue;
            }
            if(activity.Status==TownCommerceVisibility.NpcActivityStatus.Unsupported)
            {
                _townGaps.Add(new(npc,0,resolvedNpcPath,activity.Reason,Stage:"Visibility",References:refs));
                continue;
            }
            string npcChain=$"{refs} -> npc {npc} ({resolvedNpcPath})";
            string role;
            try
            {
                if(isClient110)
                {
                    var roleBlocks=CommerceResourceTexts.Blocks(script,"role").ToArray();
                    role=roleBlocks.Length>0?string.Join("\n",roleBlocks):CommerceResourceTexts.Block(script,"role");
                }
                else role=CommerceResourceTexts.Block(script,"role");
            }
            catch(InvalidDataException ex){_townGaps.Add(new(npc,0,resolvedNpcPath,ex.Message,Stage:"NpcRole",References:npcChain));continue;}
            PrepareCraftNpc(npc,role);
            var roles=Regex.Matches(role,@"`\[item shop(?: 2nd)?\]`\s+(\d+)(?=\s|$)",RegexOptions.IgnoreCase);
            bool disassembly=isClient110
                ?Regex.IsMatch(role,@"`\[disjoint item\]`\s+\d+(?=\s|$)",RegexOptions.IgnoreCase)
                :Regex.IsMatch(role,@"`\[disjoint item\]`\s+0(?=\s|$)",RegexOptions.IgnoreCase);
            if(roles.Count==0&&!disassembly && !_craftNpcs.Values.Any(npcs=>npcs.Contains(npc)) && !_runeSynthesisNpcs.Values.Any(npcs=>npcs.Contains(npc)))continue;
            scripts.Add(npc,script);
            if(disassembly){_disassemblers.Add(npc);_merchantNpcs.Add(npc);}
            foreach(Match match in roles)
            {
                if(!uint.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint shop)||shop==0)continue;
                string? declaredShopPath=_resources.TryResolve("itemshop",shop);
                if(declaredShopPath is null)
                {
                    string shopIndexChain=$"{npcChain} -> shop {shop}";
                    _townGaps.Add(new(npc,shop,"list/itemshop.lst",
                        $"Shop {shop} is absent from list/itemshop.lst; referenced by {shopIndexChain}",
                        Stage:"ShopIndex",References:shopIndexChain));
                    continue;
                }
                string shopPath=SeriaShop(npc,shop,
                    TownResourcePathResolver.TryNormalize(declaredShopPath,"itemshop",".shp",out string normalizedShop)
                        ?normalizedShop:declaredShopPath);
                string? shopScript=TownResourcePathResolver.ResolveText(shopPath,_resources.OptionalText,out string resolvedShopPath);
                if(shopScript is null)
                {
                    string shopScriptChain=$"{npcChain} -> shop {shop} ({shopPath})";
                    _townGaps.Add(new(npc,shop,shopPath,
                        $"Shop {shop} script '{shopPath}' is missing from PVF; referenced by {shopScriptChain}",
                        Stage:"ShopScript",References:shopScriptChain));
                    continue;
                }
                string fullChain=$"{npcChain} -> shop {shop} ({resolvedShopPath})";
                if(!uint.TryParse(CommerceResourceTexts.Section(shopScript,"NPC").Trim(),out uint owner)||owner==0)
                {_townGaps.Add(new(npc,shop,resolvedShopPath,"Shop wire NPC binding is missing or zero",Stage:"ShopOwner",References:fullChain));continue;}
                if(_resources.TryResolve("npc",owner) is not {} ownerDeclaredPath)
                {_townGaps.Add(new(npc,shop,resolvedShopPath,$"Shop wire NPC {owner} is absent from list/npc.lst",Stage:"ShopOwner",References:fullChain));continue;}
                string ownerPath=TownResourcePathResolver.TryNormalize(ownerDeclaredPath,"npc",".npc",out string normalizedOwner)
                    ?normalizedOwner:ownerDeclaredPath;
                if(TownResourcePathResolver.ResolveText(ownerPath,_resources.OptionalText,out _) is null)
                {_townGaps.Add(new(npc,shop,resolvedShopPath,$"Shop wire NPC {owner} script '{ownerPath}' is missing from PVF",Stage:"ShopOwner",References:fullChain));continue;}
                // 02FCA4B9..4D2 sets A2114B0 from shop.NPC, not the placed
                // actor. BUY21 and SELL22 send that same canonical identity.
                if(!_townShops.TryGetValue((owner,shop),out var placements))_townShops.Add((owner,shop),placements=[]);
                placements.Add(npc);_merchantNpcs.Add(npc);
                _repairNpcs.Add(npc);
                if(npc==2&&shop==15&&resolvedShopPath.Equals("itemshop/(r)equipmentshop7.shp",StringComparison.OrdinalIgnoreCase))
                {
                    _client110RegionalSeriaShop=isClient110;
                    try{PrepareSeriaExchange(shopScript,supported);}
                    catch(InvalidDataException ex){_townGaps.Add(new(npc,shop,resolvedShopPath,ex.Message,Stage:"ShopRules",References:fullChain));}
                }
                // A failed 110CN regional exchange must not reappear through ordinary product registration.
                bool reserveSeriaExchange=owner==2&&shop==15&&(_client110RegionalSeriaShop||SeriaExchange is not null);
                if(CommerceResourceTexts.Section(shopScript,"type").Trim()=="`[expert shop]`")
                {
                    try{PrepareExpertShop(owner,shop,shopScript,supported,purchaseTemplates);}
                    catch(InvalidDataException ex){_townGaps.Add(new(npc,shop,resolvedShopPath,ex.Message,Stage:"ShopRules",References:fullChain));}
                    continue;
                }
                string? failure=null;
                uint? textureTab=TextureShopTab(npc,shop);
                var jobProductLists=new List<(byte Job,long[] Ids)>(jobLimit);
                var newItems=new List<uint>();
                var seenNew=new HashSet<uint>();
                for(byte job=0;job<jobLimit;job++)
                {
                    long[] ids;
                    try{ids=_resources.Cached(isClient110?"shop-products-110":"shop-products",resolvedShopPath+"|"+job.ToString(CultureInfo.InvariantCulture)+"|texture:"+textureTab,
                        ()=>new PreparedShopProducts(LocalPvfNpcShopCatalog.ParseProducts(shopScript,job,textureTab,isClient110).ToArray())).Values;}
                    catch(InvalidDataException ex){failure=ex.Message;break;}
                    jobProductLists.Add((job,ids));
                    foreach(long id in ids)
                    {
                        uint item=(uint)id;
                        if(reserveSeriaExchange&&item==LocalSeriaExchangeRules.Product)continue;
                        if(!products.ContainsKey(item)&&seenNew.Add(item))newItems.Add(item);
                    }
                }
                if(newItems.Count>0)
                {
                    (uint Item,LocalNpcOffer? Offer,Dictionary<uint,LocalItemTemplate>? Templates,string? Failure) ParseProduct(uint item)
                    {
                        var localTemplates=new Dictionary<uint,LocalItemTemplate>();
                        LocalNpcOffer? product=null;
                        string? err=null;
                        try
                        {
                            try
                            {
                                var offer=shops.ReadProduct(item);
                                product=UpgradeNpcPurchase(new(item,checked((uint)offer.UnitPrice),offer.Equipment),localTemplates);
                            }
                            catch(InvalidDataException)
                            {
                                product=ReadNpcPurchase(item,localTemplates);
                            }
                        }
                        catch(InvalidDataException ex){err=ex.Message;}
                        catch(FileNotFoundException){err="An offered item resource is unavailable";}
                        return (item,product,localTemplates.Count>0?localTemplates:null,err);
                    }
                    void MergeProduct((uint Item,LocalNpcOffer? Offer,Dictionary<uint,LocalItemTemplate>? Templates,string? Failure) res)
                    {
                        if(res.Failure is not null)productFailures[res.Item]=res.Failure;
                        if(res.Templates is not null)
                            foreach(var kv in res.Templates)purchaseTemplates.TryAdd(kv.Key,kv.Value);
                        products.Add(res.Item,res.Offer);
                    }
                    if(newItems.Count>64)ResourcePreparationBatch.Run(newItems,ParseProduct,MergeProduct);
                    else foreach(uint item in newItems)MergeProduct(ParseProduct(item));
                }
                foreach(var (job,ids) in jobProductLists)
                {
                    foreach(long id in ids)
                    {
                        uint item=(uint)id;
                        if(reserveSeriaExchange&&item==LocalSeriaExchangeRules.Product)continue;
                        var product=products.GetValueOrDefault(item);
                        if(product is null)
                        {
                            if(reportedProducts.Add((owner,shop,item)))
                                _npcProductGaps.Add(new(owner,shop,item,resolvedShopPath,productFailures.GetValueOrDefault(item,"Unsupported product")));
                            continue;
                        }
                        _npc[(owner,shop,job,item)]=product;supported.Add(item);
                        if(product.Purchase is {} purchase)
                            foreach(var payment in purchase.Payments)supported.Add(payment.Template.TemplateId);
                    }
                }
                if(failure is not null)_townGaps.Add(new(npc,shop,resolvedShopPath,failure,Stage:"ShopRules",References:fullChain));
            }
        }
        int gapStart=_townGaps.Count;
        _visibility=TownCommerceVisibility.Read(_resources,scripts,_townGaps,isClient110);
        for(int at=gapStart;at<_townGaps.Count;at++)
        {
            var gap=_townGaps[at];
            if(gap.Stage.Length==0)
                _townGaps[at]=gap with {Stage="Visibility",References=_townScenes.FormatReferences(gap.Npc)};
        }
    }
}
