using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed class Client110SeriaShelf(LocalCommerceCatalog commerce, Func<DateTimeOffset> clock)
{
    internal bool Available => !commerce.SeriaOffers.IsDefaultOrEmpty;
    internal static bool Matches(LocalNpcBuyRequest buy) => Client110SeriaStore.Matches(buy.Npc, buy.Shop);

    internal static byte[] Goods(ImmutableArray<LocalNpcOffer> shelf)
    {
        var body = new PacketWriter(8 + 20 * shelf.Length)
            .U16(1).U32(Client110SeriaStore.Npc).U16(checked((ushort)shelf.Length));
        foreach (var offer in shelf)
            body.U32(offer.TemplateId).U32(0).U32(Client110SeriaStore.Limit.Count).U32(offer.UnitPrice).I32(0);
        return body.Bytes();
    }

    internal static byte[] Counts(ImmutableArray<LocalNpcOffer> shelf, LocalCharacter buyer,
        LocalAssetsSnapshot assets, DateTimeOffset now)
    {
        var body = new PacketWriter(2 + 8 * shelf.Length).U16(checked((ushort)shelf.Length));
        foreach (var offer in shelf)
        {
            var window = LocalNpcPurchaseRules.Window(buyer, assets, offer.TemplateId, Client110SeriaStore.Limit, now);
            body.U32(offer.TemplateId).U32(window.Future ? 1u : Math.Min(1u, window.Used));
        }
        return body.Bytes();
    }

    internal async ValueTask ProjectAsync(RouteContext context, ushort sequence, LocalCharacter buyer,
        LocalAssetsSnapshot assets, DateTimeOffset now, CancellationToken token, bool sendGoods = true)
    {
        if (!Available) return;
        var shelf = commerce.SeriaOffers;
        if (sendGoods)
            await Client110FestivalItemsModule.SendNoticeAsync(context, 2242, sequence, Goods(shelf), token);
        await Client110FestivalItemsModule.SendNoticeAsync(context, 2243, sequence, Counts(shelf, buyer, assets, now), token);
    }

    internal async ValueTask RefreshAsync(RouteContext context, ushort sequence, CancellationToken token)
    {
        var snapshot = context.Session.Snapshot;
        var account = snapshot.Get<LocalAccountSnapshot>();
        var assets = snapshot.Get<LocalAssetsSnapshot>();
        if (account?.Selected is { } buyer && LocalEntryRules.Owns(account, context.Session.Id)
            && account.Phase == LocalEntryPhase.TownReady && assets is not null && assets.Owner == account.OwnerGuid
            && assets.Epoch == account.Epoch && assets.CharacterId == buyer.Id)
            await ProjectAsync(context, sequence, buyer, assets, clock(), token, sendGoods: false);
    }
}
