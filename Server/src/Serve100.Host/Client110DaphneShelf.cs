using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed class Client110DaphneShelf(LocalCommerceCatalog commerce, Func<DateTimeOffset> clock)
{
    private sealed record Stamp(Guid Owner, long Epoch, ushort Character, long Week);
    private readonly ConditionalWeakTable<GameSession, Stamp> _sessions = new();

    internal bool Available => commerce.Daphne is not null && commerce.DaphneEnabled;

    internal static byte[] Goods(ImmutableArray<LocalNpcOffer> shelf)
    {
        if (shelf.Length != Client110DaphneStore.Count) throw new InvalidDataException("Daphne needs eight goods");
        var body = new PacketWriter(66).U16(Client110DaphneStore.Count);
        foreach (var offer in shelf) body.U32(offer.TemplateId).U32(offer.UnitPrice);
        return body.Bytes();
    }

    // N2467 reads exactly 8 records without a count, including unpurchased goods.
    internal static byte[] Counts(ImmutableArray<LocalNpcOffer> shelf, LocalCharacter buyer,
        LocalAssetsSnapshot assets, DateTimeOffset now)
    {
        if (shelf.Length != Client110DaphneStore.Count) throw new InvalidDataException("Daphne needs eight quotas");
        var body = new PacketWriter(64);
        foreach (var offer in shelf)
        {
            var window = LocalNpcPurchaseRules.Window(buyer, assets, Client110DaphneStore.Quota(offer.TemplateId),
                Client110DaphneStore.Limit, now);
            body.U32(offer.TemplateId).U32(window.Future ? 1u : Math.Min(1u, window.Used));
        }
        return body.Bytes();
    }

    internal async ValueTask ProjectAsync(RouteContext context, ushort sequence, LocalCharacter buyer,
        LocalAssetsSnapshot assets, DateTimeOffset now, CancellationToken token, bool sendGoods = true)
    {
        if (!Available || commerce.Daphne is not { } catalog) return;
        var shelf = catalog.Offers(now);
        if (sendGoods)
            await Client110FestivalItemsModule.SendNoticeAsync(context, 2466, sequence, Goods(shelf), token);
        await Client110FestivalItemsModule.SendNoticeAsync(context, 2467, sequence, Counts(shelf, buyer, assets, now), token);
        _sessions.AddOrUpdate(context.Session, new(assets.Owner, assets.Epoch, buyer.Id, Client110DaphneStore.Week(now)));
        await context.RecordResultAsync("Client110DaphneShelf", $"Goods={sendGoods}; Week={Client110DaphneStore.Week(now)}; Count={shelf.Length}");
    }

    internal long? CurrentWeek(RouteContext context)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        long week = Client110DaphneStore.Week(clock());
        return Available && account?.Selected is { } buyer && account.Phase == LocalEntryPhase.TownReady
            && LocalEntryRules.Owns(account, context.Session.Id)
            && _sessions.TryGetValue(context.Session, out var stamp)
            && stamp == new Stamp(account.OwnerGuid, account.Epoch, buyer.Id, week) ? week : null;
    }

    internal async ValueTask RefreshAsync(RouteContext context, ushort sequence, long? shownWeek, CancellationToken token)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        if (account?.Selected is { } buyer && LocalEntryRules.Owns(account, context.Session.Id)
            && account.Phase == LocalEntryPhase.TownReady && assets is not null && assets.Owner == account.OwnerGuid
            && assets.Epoch == account.Epoch && assets.CharacterId == buyer.Id)
        {
            var now = clock();
            await ProjectAsync(context, sequence, buyer, assets, now, token,
                sendGoods: shownWeek != Client110DaphneStore.Week(now));
        }
    }
}
