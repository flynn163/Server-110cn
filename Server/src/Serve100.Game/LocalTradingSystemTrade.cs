using System.Collections.Immutable;

namespace Serve100.Game;

// 110CN etc/tradingsystem.etc 的时空石商人投影（南瓜球 609、红尾乔纳森 476、459、624、
// 400001000、618、100000270、400001105、326）。
// DNF.exe 0x5396aa2 / 0x5396ac4 / 0x5396aeb 在时空石商店购买/交换时不改写 g_shopId，
// 因此判定只依赖 NPC 与物品，不依赖 C21/C22 携带的 Shop（可能是 0xFFFFFFFF 或残留 ShopId）。
public sealed record LocalTradingSystemTrade(
    ImmutableHashSet<uint> Merchants,
    ImmutableDictionary<uint,uint> SalePrices,
    ImmutableDictionary<uint,LocalNpcPurchaseLimit> SaleLimits,
    ImmutableDictionary<uint,uint> SaleQuotaProducts,
    ImmutableDictionary<uint,ImmutableArray<uint>> ParticularItems,
    ImmutableHashSet<uint> OwnedItems)
{
    // 出售限额占用账号侧保留编号，避开真实模板编号（与 LocalValorTraceTrade 相同做法）。
    public const uint SaleQuotaBase = int.MaxValue - 2;
    // 110CN C21 buyKind：2 走 [need material]，0/1 走金币。
    public const byte MaterialBuyKind = 2;

    public bool IsSaleQuota(uint product) => SaleQuotaProducts.ContainsValue(product);

    public ImmutableArray<uint> ParticularItemIds(uint npc)
        => ParticularItems.TryGetValue(npc,out var items) ? items : [];

    public bool IsOwned(uint template) => OwnedItems.Contains(template);

    // 0xd2cf70 -> 0x53a6a20 打开任意 NPC 商店后，C22 会带上该残留 ShopId 而不是 uint.MaxValue。
    // 因此只有 Shop 明确为残留值时才退回按物品判定。
    public bool IsGoldSale(LocalAssetsSnapshot before,LocalSellCommand sale)
    {
        if (!Merchants.Contains(sale.Npc))
            return false;
        if (sale.Shop == uint.MaxValue)
            return true;
        if (sale.Rows is not [{ List: 0 } input])
            return false;
        var row = LocalItemRules.All(before).SingleOrDefault(item => item.Location == 0 && item.Slot == input.Slot);
        return row is { Template.Kind: LocalItemKind.Stackable } && SalePrices.ContainsKey(row.Template.TemplateId);
    }

    public static LocalNpcPurchasePlan PlanSale(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalTradingSystemSaleProof proof,ILocalCommerceCatalog catalog)
    {
        LocalAssetsRules.Validate(before,account);
        var trade = catalog.TradingSystemTrade ?? throw new InvalidDataException("110CN trading system merchant is unavailable");
        var sale = proof.Sale;
        if (sale.NativeRequestIsNew==false || sale.NativeRequestPosition is {} position
            &&(position<0||unchecked((ushort)position)!=sale.Sequence))
            throw new InvalidDataException("Stale trading system sale or inconsistent request identity");
        if (!trade.Merchants.Contains(sale.Npc)
            || !LocalChannelTownScene.ReadyTown(account,proof.TownScene) || sale.Rows is not {Length:1})
            throw new InvalidDataException("110CN trading system sale requires its native merchant and one source stack");

        catalog.RequireNpc(proof.TownScene?.TownCharacter(account) ?? account.Selected!, sale.Npc);
        var input = sale.Rows[0];
        var row = LocalItemRules.All(before).SingleOrDefault(item => item.Location == 0 && item.Slot == input.Slot);
        uint count = input.Count;
        long? expiry = row is null ? null : LocalFixedExpirationPolicy.EffectiveDeadline(row);
        if (input.List != 0 || row is not {Template.Kind:LocalItemKind.Stackable} || count == 0 || count > row.Count
            || !LocalItemQuickSlots.OpenInventory(row,before) || row.Attributes.Locked || (expiry is { } end && end <= proof.PurchasedAt.ToUnixTimeSeconds())
            || !trade.SalePrices.TryGetValue(row.Template.TemplateId,out var price)
            || !trade.SaleLimits.TryGetValue(row.Template.TemplateId,out var limit)
            || !trade.SaleQuotaProducts.TryGetValue(row.Template.TemplateId,out var quotaProduct))
            throw new InvalidDataException("110CN trading system sale has no eligible source");

        var window = LocalNpcPurchaseRules.Window(account.Selected!,before,quotaProduct,limit,proof.PurchasedAt);
        if (window.Future || count > limit.Count || window.Used > limit.Count - count)
            throw new InvalidDataException("110CN trading system sale limit reached");
        // [impossible contents] ban redeemitem：时空石收购不写回购记录，也不得退化为普通出售。
        var plan = LocalAssetMutations.PlanChange(account,before,[new(row.InstanceId,count,row)],[],new(Gold:checked((long)count*price)));
        plan = plan with { CashPurchases = plan.CashPurchases.SetItem(LocalNpcPurchaseRules.Counter(quotaProduct),
            new(window.Start,checked(window.Used+count))) };
        return new(account.Selected!,plan){QuotaNotBefore=window.CommitStart,
            QuotaDeadline=expiry is { } exp ? Math.Min(window.Reset,exp) : window.Reset};
    }
}

public sealed record LocalTradingSystemSaleProof(LocalSellCommand Sale,DateTimeOffset PurchasedAt,LocalChannelTownScene? TownScene)
    : LocalNpcTradeProof(PurchasedAt);
