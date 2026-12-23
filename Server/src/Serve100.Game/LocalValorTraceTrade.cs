using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalValorTraceTrade(uint NotificationNpc,ImmutableHashSet<uint> Merchants,
    ImmutableDictionary<uint,uint> GoldPrices,uint MedalLimit,uint GoldLimit)
{
    // Reserved NPC-counter source identities, outside the live item template index.
    public const uint MedalQuotaProduct = int.MaxValue;
    public const uint GoldQuotaProduct = int.MaxValue - 1;
    public const DayOfWeek WeeklyResetDay = DayOfWeek.Thursday;

    // 伊斯大陆虽已下架，旧奖励仍按同一周删规则处理。奖章和其他周删道具不在此列。
    public static bool IsWeeklyTrace(LocalItemTemplate template)
        => template is { Kind: LocalItemKind.Stackable, PvfGiftItem: true, WeeklyDeletionDay: (byte)WeeklyResetDay,
            TemplateId: 10332475 or 10336319 or 10338517 or 10350727 };

    public bool IsGoldExchange(LocalAssetsSnapshot before,LocalSellCommand sale)
    {
        if (!Merchants.Contains(sale.Npc))
            return false;
        if (sale.Shop == uint.MaxValue)
            return true;
        if (sale.Rows is not [{ List: 0 } input])
            return false;
        var row = LocalItemRules.All(before).SingleOrDefault(item => item.Location == 0 && item.Slot == input.Slot);
        return row is { Template.Kind: LocalItemKind.Stackable } && GoldPrices.ContainsKey(row.Template.TemplateId);
    }

    public static LocalNpcPurchasePlan PlanGold(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalValorTraceGoldProof proof,ILocalCommerceCatalog catalog)
    {
        LocalAssetsRules.Validate(before,account);
        var trade = catalog.ValorTraceTrade ?? throw new InvalidDataException("110CN valor trace trader is unavailable");
        var sale = proof.Sale;
        // 110CN DNF.exe 0xd2cf70 -> 0x53a6a20 calls GetUI(0x18e) without checking visibility:
        // once any NPC shop has been opened in this session, C22 carries that residual ShopId instead of uint.MaxValue.
        if (!trade.Merchants.Contains(sale.Npc)
            || !LocalChannelTownScene.ReadyTown(account,proof.TownScene) || sale.Rows is not {Length:1})
            throw new InvalidDataException("110CN valor trace gold exchange requires its native merchant and one source stack");

        catalog.RequireNpc(proof.TownScene?.TownCharacter(account) ?? account.Selected!, sale.Npc);
        var input = sale.Rows[0];
        var row = LocalItemRules.All(before).SingleOrDefault(item => item.Location == 0 && item.Slot == input.Slot);
        uint count = input.Count;
        long? expiry = row is null ? null : LocalFixedExpirationPolicy.EffectiveDeadline(row);
        if (input.List != 0 || row is not {Template.Kind:LocalItemKind.Stackable} || count == 0 || count > row.Count
            || !LocalItemQuickSlots.OpenInventory(row,before) || row.Attributes.Locked || (expiry is { } end && end <= proof.PurchasedAt.ToUnixTimeSeconds())
            || !trade.GoldPrices.TryGetValue(row.Template.TemplateId,out var price))
            throw new InvalidDataException("110CN valor trace gold exchange has no eligible source");

        var window = Window(before,GoldQuotaProduct,proof.PurchasedAt);
        if (window.Future || count > trade.GoldLimit || window.Used > trade.GoldLimit - count)
            throw new InvalidDataException("110CN valor trace gold exchange limit reached");
        var plan = LocalAssetMutations.PlanChange(account,before,[new(row.InstanceId,count,row)],[],new(Gold:checked((long)count*price)));
        plan = plan with { CashPurchases = plan.CashPurchases.SetItem(LocalNpcPurchaseRules.Counter(GoldQuotaProduct),
            new(window.Start,checked(window.Used+count))) };
        return new(account.Selected!,plan){QuotaNotBefore=window.CommitStart,
            QuotaDeadline=expiry is { } exp ? Math.Min(window.Reset,exp) : window.Reset};
    }

    public static LocalCashPurchaseWindow Window(LocalAssetsSnapshot assets,uint quotaProduct,DateTimeOffset now)
        => LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Weekly,now,
            assets.CashPurchases.GetValueOrDefault(LocalNpcPurchaseRules.Counter(quotaProduct)),WeeklyResetDay);

    public LocalValorTraceCounts Counts(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        return new(NotificationNpc,Used(GoldQuotaProduct,GoldLimit),Used(MedalQuotaProduct,MedalLimit));

        ushort Used(uint product,uint limit)
        {
            var window=Window(assets,product,now);
            // The trade is closed while its saved week is ahead of the server clock.
            return (ushort)(window.Future ? limit : Math.Min(window.Used,limit));
        }
    }
}

public sealed record LocalValorTraceCounts(uint Npc,ushort GoldUsed,ushort MedalsUsed);

public sealed record LocalValorTraceGoldProof(LocalSellCommand Sale,DateTimeOffset PurchasedAt,LocalChannelTownScene? TownScene)
    : LocalNpcTradeProof(PurchasedAt);
