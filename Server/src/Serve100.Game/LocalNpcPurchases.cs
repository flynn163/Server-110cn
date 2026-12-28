using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalNpcPayment(LocalItemTemplate Template,uint Count);
public sealed record LocalNpcPurchaseLimit(bool Account,LocalCashPurchasePeriod Period,uint Count,bool Legacy=false)
{
    public DayOfWeek? WeeklyReset {get;init;}
}
public sealed record LocalNpcPurchaseDefinition(LocalItemTemplate Product,ImmutableArray<LocalNpcPayment> Payments,
    LocalNpcPurchaseLimit? Limit,byte MinimumLevel)
{
    public ImmutableArray<LocalNpcPurchaseLimit> AdditionalLimits {get;init;}=[];
    public uint RefundProduct {get;init;}
    public uint AccountLimitProduct {get;init;}
    // A sealed account box can be bought for a different character. Never widen
    // the actual inventory template: the opening path still checks [usable job].
    public bool AccountGiftBox {get;init;}
    public long? ShelfWeek {get;init;}
    public byte? RequiredGuildMaxGrade {get;init;}
}
public abstract record LocalNpcTradeProof(DateTimeOffset PurchasedAt);
public sealed record LocalNpcPurchaseProof(LocalNpcBuyCommand Request,DateTimeOffset PurchasedAt,uint QualitySeed)
    : LocalNpcTradeProof(PurchasedAt)
{
    public LocalDungeonState? Dungeon {get;init;}
    public LocalChannelTownScene? TownScene {get;init;}
    public LocalChallengeShopScene? ChallengeShop {get;init;}
}
public sealed record LocalNpcPurchasePlan(LocalCharacter Character,LocalAssetsSnapshot Assets)
{
    public long? QuotaNotBefore {get;init;}
    public long? QuotaDeadline {get;init;}
}

public sealed partial record LocalGameplayProfile
{
    public ImmutableDictionary<uint,LocalCashPurchaseCount> NpcPurchases {get;init;}=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty;
}

public static class LocalNpcPurchaseRules
{
    // Preserve the already released Seria key; cash restriction IDs are signed-positive.
    public static uint Counter(uint product)=>product is >0 and <=int.MaxValue?0x80000000u|product
        :throw new InvalidDataException("NPC purchase product identity is outside the native signed range");
    public static bool IsCounter(uint key)=>(key&0x80000000u)!=0;
    public static LocalCashPurchaseWindow Window(LocalCharacter buyer,LocalAssetsSnapshot assets,uint product,
        LocalNpcPurchaseLimit limit,DateTimeOffset now)
        =>LocalCashPurchaseLimits.Resolve(limit.Period,now,limit.Account?assets.CashPurchases.GetValueOrDefault(Counter(product))
            :buyer.Gameplay.NpcPurchases.GetValueOrDefault(product),limit.WeeklyReset);

    public static LocalNpcPurchasePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalNpcPurchaseProof proof,ILocalCommerceCatalog catalog)
    {
        LocalAssetsRules.Validate(before,account);
        var buyer=account.Selected!;var request=proof.Request;
        var offer=Resolve(account,proof,catalog);
        var rule=offer.Purchase??throw new InvalidDataException("NPC purchase rule is unavailable");
        // 110CN 时空石商店的同一个商品由 C21 buyKind 选择支付方式：
        // buyKind 2 扣 [need material]，0/1 扣 [item list] 金币价；两者共用 .stk 的 [daily purchase limit]。
        var tradingMaterial=offer.TradingSystem&&(offer.UnitPrice==0||request.BuyKind==LocalTradingSystemTrade.MaterialBuyKind);
        var payments=offer.TradingSystem&&!tradingMaterial?ImmutableArray<LocalNpcPayment>.Empty:rule.Payments;
        var unitPrice=tradingMaterial?0:offer.UnitPrice;
        var product=rule.Product;
        uint count=offer.Equipment&&request.Count==0?1:request.Count;
        var limits=Limits(rule);
        // Check the displayed, quoted and charged weeks together, including commands queued over reset.
        if(rule.ShelfWeek is {} week && (request.DisplayedWeek!=week
            ||rule.Limit is not {Period:LocalCashPurchasePeriod.Weekly,WeeklyReset:{} reset}
            ||LocalCashPurchaseLimits.WeekStart(proof.PurchasedAt,reset)!=week))
            throw new InvalidDataException("Weekly NPC shelf needs refresh");
        if(product.TemplateId!=request.Template||offer.TemplateId!=request.Template
            ||count is <1 or >ushort.MaxValue||offer.Equipment!=(product.Kind!=LocalItemKind.Stackable)
            ||offer.Equipment&&count!=1
            ||!LocalItemRules.PermitsJob(product,buyer.Job)
                &&!(rule.AccountGiftBox&&!offer.Equipment&&product.PvfGiftItem&&rule.Limit is {Account:true})
            ||buyer.Level<(offer.Equipment?rule.MinimumLevel:Math.Max(product.MinimumLevel,rule.MinimumLevel))
            ||proof.QualitySeed!=(product.Kind==LocalItemKind.Stackable?0:proof.QualitySeed)
            ||product.Kind!=LocalItemKind.Stackable&&proof.QualitySeed is 0 or >=999999999
            ||rule.Payments.IsDefault||rule.Payments.Length>2
            ||rule.Payments.Select(p=>p.Template.TemplateId).Distinct().Count()!=rule.Payments.Length
            ||rule.Payments.Any(p=>p.Count==0||p.Template.Kind!=LocalItemKind.Stackable||p.Template.TemplateId==product.TemplateId)
            ||unitPrice==0&&payments.IsEmpty&&limits.IsEmpty)
            throw new InvalidDataException("NPC product, buyer, quantity or payment rules are invalid");
        if(rule.RequiredGuildMaxGrade is byte maxGuildGrade
            && (buyer.Gameplay.Guild is not {Id:>0} guild || guild.Grade==0 || guild.Grade>maxGuildGrade))
            throw new InvalidDataException("NPC product requires guild membership or higher guild grade");
        long gold=checked((long)unitPrice*count);
        if(gold>before.Gold)throw new InvalidDataException("Insufficient NPC purchase gold");
        long? notBefore=null,deadline=null;
        foreach(var limit in limits)
        {
            var window=Window(buyer,before,QuotaProduct(rule,limit),limit,proof.PurchasedAt);
            IncludeWindow(limit,window);
            if(window.Future||count>limit.Count||window.Used>limit.Count-count)
                throw new InvalidDataException("NPC purchase limit reached");
        }
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var allItems=LocalItemRules.All(before);
        foreach(var payment in payments)
        {
            ulong left=checked((ulong)payment.Count*count);
            if(payment.Template.AccountMaterialInventory)
            {
                DebitLocation(allItems,LocalAccountMaterialInventory.Location,payment,ref left,debits,proof.PurchasedAt);
            }
            else if(payment.Template.AccountCommonInventory)
            {
                DebitLocation(allItems,45,payment,ref left,debits,proof.PurchasedAt);
            }
            else
            {
                DebitLocation(allItems,0,payment,ref left,debits,proof.PurchasedAt);
                if(left!=0&&catalog.AllowsAccountCargoPurchaseMaterials)
                    DebitLocation(allItems,12,payment,ref left,debits,proof.PurchasedAt);
            }
            if(left!=0)throw new InvalidDataException("Insufficient eligible NPC purchase material: "+payment.Template.TemplateId);
        }
        var grant=LocalGiftBoxRules.Grant(product,count,proof.PurchasedAt,proof.QualitySeed);
        var next=LocalAssetMutations.PlanPurchase(account,before,debits.ToImmutable(),[grant],new(Gold:-gold));
        foreach(var quota in limits)
        {
            uint quotaProduct = QuotaProduct(rule,quota);
            var window=Window(buyer,before,quotaProduct,quota,proof.PurchasedAt);
            var purchased=new LocalCashPurchaseCount(window.Start,checked(window.Used+count));
            if(quota.Account)next=next with {CashPurchases=next.CashPurchases.SetItem(Counter(quotaProduct),purchased)};
            else buyer=buyer with {Gameplay=buyer.Gameplay with {NpcPurchases=buyer.Gameplay.NpcPurchases.SetItem(product.TemplateId,purchased)}};
        }
        if(rule.RefundProduct!=0)
        {
            uint original=rule.RefundProduct;
            if(rule.Payments.Length!=1||rule.Payments[0].Count!=1||rule.Payments[0].Template.TemplateId!=original)
                throw new InvalidDataException("Raid refund requires the original product in the exact quantity");
            var originalOffer=Resolve(account,proof with {Request=request with {Template=original}},catalog);
            var quotas=originalOffer.Purchase is {} originalRule?Limits(originalRule):[];
            if(quotas.IsEmpty&&!catalog.AllowsAccountCargoPurchaseMaterials)
                throw new InvalidDataException("Raid refund source has no visible purchase limit");
            foreach(var quota in quotas)
            {
                var window=Window(buyer,before,original,quota,proof.PurchasedAt);
                if(window.Future)throw new InvalidDataException("Raid refund source has a future purchase window");
                IncludeWindow(quota,window);
                // Traded or older source items can be returned without creating quota credit.
                if(window.Used==0)continue;
                uint remaining=window.Used-Math.Min(window.Used,count);
                var counts=quota.Account?next.CashPurchases:buyer.Gameplay.NpcPurchases;
                uint key=quota.Account?Counter(original):original;
                counts=counts.SetItem(key,new(window.Start,remaining));
                if(quota.Account)next=next with {CashPurchases=counts};
                else buyer=buyer with {Gameplay=buyer.Gameplay with {NpcPurchases=counts}};
            }
        }
        return new(buyer,next){QuotaNotBefore=notBefore,QuotaDeadline=deadline};

        // A refund also changes its source item's counters, which may reset on a different day.
        void IncludeWindow(LocalNpcPurchaseLimit limit,LocalCashPurchaseWindow window)
        {
            if(limit.Period==LocalCashPurchasePeriod.Lifetime)return;
            notBefore=Math.Max(notBefore??long.MinValue,window.CommitStart);
            deadline=Math.Min(deadline??long.MaxValue,window.Reset);
        }
    }

    private static void DebitLocation(ImmutableArray<LocalItemAsset> allItems,byte location,LocalNpcPayment payment,
        ref ulong left,ImmutableArray<LocalAssetDebit>.Builder debits,DateTimeOffset purchasedAt)
    {
        foreach(var row in allItems.Where(r=>r.Location==location&&r.Template.TemplateId==payment.Template.TemplateId).OrderBy(r=>r.Slot))
        {
            // NPC 兑换消耗已有材料。合法交易后转为账号绑定的实例仍可使用。
            if(row.Attributes.Locked||LocalFixedExpirationPolicy.IsExpired(row,purchasedAt.ToUnixTimeSeconds())
                ||!LocalItemRules.SameBoxSourceTemplate(row.Template,payment.Template)||!LocalItemRules.OrdinaryUsable(row))continue;
            uint take=(uint)Math.Min(left,row.Count);if(take==0)continue;
            debits.Add(new(row.InstanceId,take,row));left-=take;if(left==0)break;
        }
    }

    private static uint QuotaProduct(LocalNpcPurchaseDefinition purchase,LocalNpcPurchaseLimit limit)
        => limit.Account && purchase.AccountLimitProduct != 0 ? purchase.AccountLimitProduct : purchase.Product.TemplateId;

    public static ImmutableArray<LocalNpcPurchaseLimit> Limits(LocalNpcPurchaseDefinition definition)
    {
        if(definition.AdditionalLimits.IsDefault)throw new InvalidDataException("NPC additional quota is invalid");
        var limits=definition.Limit is {} first?definition.AdditionalLimits.Insert(0,first):definition.AdditionalLimits;
        if(limits.Length>2||limits.Select(l=>l.Account).Distinct().Count()!=limits.Length
            ||limits.Any(l=>l.Count is 0 or >int.MaxValue||l.Legacy))
            throw new InvalidDataException("NPC purchase quotas must have distinct native scopes");
        return limits;
    }

    public static LocalNpcOffer Resolve(LocalAccountSnapshot account,LocalNpcPurchaseProof proof,ILocalCommerceCatalog catalog)
    {
        var request=proof.Request;
        if(proof.ChallengeShop is {} scene)
        {
            if(proof.TownScene is not null||proof.Dungeon is not null||!LocalChallengeShopRules.IsProduct(request))
                throw new InvalidDataException("Challenge lobby exchange requires its exact NPC shop and product");
            return catalog.ResolveNpc(LocalChallengeShopRules.Buyer(account,scene),request.Npc,request.Shop,request.Template);
        }
        if(LocalChallengeShopRules.IsProduct(request))
            throw new InvalidDataException("Challenge lobby exchange requires its confirmed shop scene");
        if(proof.Dungeon is null)
        {
            if(!LocalChannelTownScene.ReadyTown(account,proof.TownScene))
                throw new InvalidDataException("NPC purchase requires a ready town");
            return catalog.ResolveNpc(proof.TownScene?.TownCharacter(account)??account.Selected!,request.Npc,request.Shop,request.Template);
        }
        if(proof.TownScene is not null)throw new InvalidDataException("Dungeon purchase cannot also use a town merchant");
        var room=LocalDungeonCommerceRules.CurrentRoom(account,proof.Dungeon);
        if(room is null && LocalDungeonCommerceRules.IsLostLandMaterialShop(request.Npc, request.Shop))
            room=LocalDungeonCommerceRules.PlacedShopRoom(account, proof.Dungeon, null, request.Npc);
        if(room is null)throw new InvalidDataException("NPC purchase dungeon is not cleared and ready");
        return catalog.ResolveDungeonNpc(account.Selected!,proof.Dungeon.Definition!,room,request.Npc,request.Shop,request.Template);
    }

    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,LocalNpcTradeProof proof,ILocalCommerceCatalog catalog)
    {
        var expected=proof switch
        {
            LocalNpcPurchaseProof purchase => Plan(account,before,purchase,catalog),
            LocalValorTraceGoldProof sale => LocalValorTraceTrade.PlanGold(account,before,sale,catalog),
            LocalTradingSystemSaleProof sale => LocalTradingSystemTrade.PlanSale(account,before,sale,catalog),
            _ => throw new InvalidDataException("NPC trade proof is unavailable")
        };
        if(!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=character})
            ||!LocalItemRules.SameProfile(expected.Character.Gameplay,character.Gameplay)||!LocalItemRules.SameAssets(expected.Assets,next))
            throw new InvalidDataException("NPC purchase must save its exact payments, complete product and quota together");
    }

    public static void RequireUnchanged(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,LocalNpcTradeProof? proof,LocalSeriaExchangeProof? seria)
    {
        if(account.Selected!.Gameplay.NpcPurchases is null||character.Gameplay.NpcPurchases is null
            ||character.Gameplay.NpcPurchases.Any(p=>p.Key is 0 or >int.MaxValue||p.Value is null||p.Value.Count>int.MaxValue||p.Value.PeriodStart<0))
            throw new InvalidDataException("NPC character purchase history is invalid");
        if(proof is not null)return; // The exact entire plan is checked by Validate.
        if(!account.Selected.Gameplay.NpcPurchases.OrderBy(p=>p.Key).SequenceEqual(character.Gameplay.NpcPurchases.OrderBy(p=>p.Key))
            ||!before.CashPurchases.Where(p=>IsCounter(p.Key)&&(seria is null||p.Key!=LocalSeriaExchangeRules.Counter)).OrderBy(p=>p.Key)
                .SequenceEqual(next.CashPurchases.Where(p=>IsCounter(p.Key)&&(seria is null||p.Key!=LocalSeriaExchangeRules.Counter)).OrderBy(p=>p.Key)))
            throw new InvalidDataException("NPC quota changes require their exact purchase proof");
    }

    public static ImmutableArray<LocalFateExchangeCount> Counts(LocalCharacter buyer,LocalAssetsSnapshot assets,
        IEnumerable<LocalNpcOffer> offers,DateTimeOffset now)
        =>offers.Where(o=>o.Purchase is not null).DistinctBy(o=>o.TemplateId).OrderBy(o=>o.TemplateId).SelectMany(o=>Limits(o.Purchase!).Select(limit=>
        {
            var window=Window(buyer,assets,QuotaProduct(o.Purchase!,limit),limit,now);
            return new LocalFateExchangeCount(o.TemplateId,checked((int)Math.Min(limit.Count,window.Future?limit.Count:window.Used)))
                {Group=limit.Account?(byte)2:(byte)0};
        })).ToImmutableArray();
}
