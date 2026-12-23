using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record Client110SeriaProduct(uint TemplateId, uint? Gold);

public static class Client110SeriaStore
{
    public const ushort EventId = 521;
    public const uint Npc = 2;
    public static readonly LocalNpcPurchaseLimit Limit = new(true, LocalCashPurchasePeriod.Lifetime, 1);
    public static bool Matches(uint npc, uint shop) => npc == Npc && shop == uint.MaxValue;

    internal static ImmutableArray<Client110SeriaProduct> Validate(List<Client110SeriaProduct?>? rows)
    {
        if (rows is null || rows.Count == 0) return [];
        if (rows.Count > 64) throw new InvalidDataException("Seria shelf exceeds 64 rows");
        var ids = new HashSet<uint>();
        var result = ImmutableArray.CreateBuilder<Client110SeriaProduct>(rows.Count);
        foreach (var row in rows)
        {
            if (row is null || row.TemplateId is <= 2 or > int.MaxValue || row.Gold is null or > int.MaxValue
                || !ids.Add(row.TemplateId))
                throw new InvalidDataException("Invalid or duplicate Seria shelf row");
            result.Add(row);
        }
        return result.MoveToImmutable();
    }

    internal static LocalNpcOffer Offer(Client110SeriaProduct row, LocalItemTemplate product)
    {
        if (row.TemplateId != product.TemplateId || product.Kind != LocalItemKind.Stackable)
            throw new InvalidDataException("Expected a Seria PVF gift box");
        return new LocalNpcOffer(row.TemplateId, row.Gold!.Value, false)
        {
            Purchase = new LocalNpcPurchaseDefinition(product, [], Limit, 0) { AccountLimitProduct = row.TemplateId }
        };
    }

    internal static LocalNpcOffer Resolve(ImmutableArray<LocalNpcOffer> offers, LocalCharacter buyer, uint template)
    {
        if (buyer is { Town: 38, Area: 1 })
            foreach (var offer in offers)
                if (offer.TemplateId == template) return offer;
        throw new InvalidDataException("Seria event offer unavailable here");
    }
}

public sealed partial class LocalCommerceCatalog
{
    public ImmutableArray<Client110SeriaProduct> SeriaProducts { get; init; } = [];
    public ImmutableArray<LocalNpcOffer> SeriaOffers { get; private set; } = [];

    internal void PrepareSeriaShop()
    {
        if (!_resources.BudgetPolicy.IsClient110 || SeriaProducts.IsDefaultOrEmpty) return;
        // 入包模板也支持普通材料。特别商店须使用开盒目录确认过的源模板。
        _giftBoxes ??= new(_resources);
        _giftBoxes.Prepare(SeriaProducts.Select(row => row.TemplateId));
        SeriaOffers = SeriaProducts.Select(row =>
        {
            var box = FindGiftBox(row.TemplateId) ?? throw new InvalidDataException(
                $"Seria shelf item {row.TemplateId} has no prepared PVF gift box definition: "
                + GiftBoxUnavailableReasons.GetValueOrDefault(row.TemplateId, "not a gift box"));
            return Client110SeriaStore.Offer(row, box.Template);
        }).ToImmutableArray();
    }
}
