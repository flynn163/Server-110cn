using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110MallGiftModule
{
    private sealed class CeraQueryHandler(IFrameHandler? inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            RouteResult result;
            if (inner is not null)
            {
                result = await inner.HandleAsync(packet, context, token);
            }
            else
            {
                LocalEntryPackets.ReadEmptyRequest(packet.Body);
                result = new RouteResult("Client110CeraQueried");
            }

            if (context.Client110Bridge)
            {
                var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                long cera = assets?.Cera ?? account?.Cera ?? 0;
                await SendNoticeAsync(context, Client110MallGiftPackets.CeraWalletNoticeOpcode, packet.Sequence,
                    LocalEntryPackets.AccountWallet(cera), token);
            }

            return result;
        }
    }

    private sealed class CashBuyHandler(
        ILocalCommerceCatalog? commerce,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock,
        ConditionalWeakTable<GameSession, EntryProjectionState> entryStates,
        ILocalQuestCatalog? quests,
        bool unlockSpecialChannelQuests,
        LocalContentPhase contentPhase = LocalContentPhase.Cap110Full) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var effectiveContext = ApplyCommerceContext(context, commerce);
            if (effectiveContext.Client110Bridge)
                await Client110DungeonModule.EnsureTownRecoveryConfirmedAsync(effectiveContext, packet.Sequence, quests, token, "Town C64", unlockSpecialChannelQuests);
            LocalCashSelection[] cash;
            try
            {
                var trimmed = Client110MallGiftPackets.TrimCashBuyPadding(packet.Body);
                cash = LocalCommercePackets.ReadCashSelections(trimmed);
            }
            catch (ProtocolException ex)
            {
                uint commodity = packet.Body.Length >= 11 ? BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(7, 4)) : 0u;
                await SendAckAsync(effectiveContext, Client110MallGiftPackets.CashBuyOpcode, packet.Sequence,
                    LocalCommercePackets.CashRejected(commodity), token);
                await effectiveContext.RecordResultAsync("Client110CashBuyRejected", ex.Message);
                return new("Client110CashBuyRejected", ex.Message);
            }

            foreach (var row in cash)
            {
                if (!LocalContentPhaseRules.IsCashOfferAllowed(contentPhase, row.Commodity, out string? phaseReason))
                {
                    await SendAckAsync(effectiveContext, Client110MallGiftPackets.CashBuyOpcode, packet.Sequence,
                        LocalCommercePackets.CashRejected(row.Commodity, 20), token);
                    if (!string.IsNullOrWhiteSpace(phaseReason))
                        await SendNoticeAsync(effectiveContext, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement(phaseReason), token);
                    await effectiveContext.RecordResultAsync("Client110CashBuyPhaseLocked",
                        $"commodity={row.Commodity}, phase={contentPhase}");
                    return new("Client110CashBuyPhaseLocked", phaseReason);
                }
            }

            var beforeAccount = effectiveContext.Session.Snapshot.Get<LocalAccountSnapshot>();
            var beforeAssets = effectiveContext.Session.Snapshot.Get<LocalAssetsSnapshot>();

            var command = new LocalCashBuyCommand(packet.Sequence, cash.Select(row => row.Commodity).ToImmutableArray())
            {
                AllowAnyDeathRevivalCoinSku = true,
                AllowLivingDungeonPurchase = effectiveContext.Client110Bridge,
                Selections = cash.Select(row => new LocalCashBuySelection(row.Commodity, row.AvatarFlag, row.AbilityId, row.PurchaseModel)
                {
                    CouponTemplate = row.CouponTemplate,
                    CouponSlot = row.CouponSlot,
                    MileagePage = row.MileagePage
                }).ToImmutableArray()
            };

            var effect = await effectiveContext.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("Cash buy owner omitted its result");

            await effectiveContext.RecordResultAsync("Client110CashBuy" + outcome.Result, JsonSerializer.Serialize(new
            {
                Opcode = Client110MallGiftPackets.CashBuyOpcode,
                Commodities = command.Commodities,
                outcome.Reason,
                Error = outcome.FailureError,
                Character = outcome.Account.Selected?.Id,
                Revision = outcome.Account.Selected?.Revision
            }));

            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("Cash buy account owner is retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                ushort error = outcome.Result == LocalCommerceStatus.PersistenceFailure
                    ? (ushort)20
                    : outcome.Error is 4 or 11 or 20 or 21 ? outcome.Error : (ushort)20;
                await SendAckAsync(effectiveContext, Client110MallGiftPackets.CashBuyOpcode, packet.Sequence,
                    LocalCommercePackets.CashRejected(command.Commodity, error), token);
                return new("Client110CashBuy" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("Cash buy omitted its committed assets");
            var now = clock();

            var (bonuses, festivalCounts) = ResolveCashBonuses(
                commerce, beforeAccount?.Selected ?? outcome.Account.Selected, beforeAssets, assets, command, outcome);

            // ACK 64 per cart row; attach multi-buy/bonus items on the last cart row.
            for (int i = 0; i < command.Commodities.Length; i++)
            {
                bool last = i == command.Commodities.Length - 1;
                int deliveryCategory = command.Lines[i].Ordinary ? -1 : 0;
                byte[] ackBody = Client110MallGiftPackets.CashBoughtWithBonus(
                    command.Commodities[i],
                    (uint)i,
                    (uint)(command.Commodities.Length - 1),
                    deliveryCategory,
                    last ? bonuses : null);
                await SendAckAsync(effectiveContext, Client110MallGiftPackets.CashBuyOpcode, packet.Sequence, ackBody, token);
            }

            // Wallet N53 (13B) + Mileage N413 (13B)
            await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.CeraWalletNoticeOpcode, packet.Sequence,
                LocalEntryPackets.AccountWallet(assets.Cera), token);
            await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.MileageNoticeOpcode, packet.Sequence,
                LocalMileagePackets.Snapshot(assets.Mileage.Balance, assets.Mileage.ByCashshop, assets.Mileage.Today), token);

            // Account purchased codes N68
            var entryState = entryStates.GetOrCreateValue(effectiveContext.Session);
            await SendAccountPurchasedCodesAsync(effectiveContext, packet.Sequence, commerce, assets, entryState, token);

            // Multi-buy bonus notices N843 (13B each) + buy-count progress N1026/N1037 (4B)
            foreach (var bonus in bonuses)
            {
                await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.CeraBonusNoticeOpcode, packet.Sequence,
                    Client110MallGiftPackets.CeraBonusNoticeN843(bonus.TemplateId, bonus.Count), token);
            }
            if (festivalCounts.Count > 0)
            {
                await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.BuyCountNoticeOpcode, packet.Sequence,
                    Client110MallGiftPackets.BuyCountNoticeN1026(festivalCounts[0]), token);
            }
            if (festivalCounts.Count > 1)
            {
                await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.BuyCountExtraNoticeOpcode, packet.Sequence,
                    Client110MallGiftPackets.BuyCountExtraNoticeN1037(festivalCounts[1]), token);
            }

            // Cash purchase limits N851
            if (assets.CashPurchases.Count != 0
                || effectiveContext.CashPurchaseLimits?.Count > 0
                || effectiveContext.CharacterCashPurchaseLimits?.Count > 0
                || effectiveContext.CashPurchasePolicies?.Count > 0)
            {
                await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.CashPurchaseLimitNoticeOpcode, packet.Sequence,
                    LocalCommerceModule.CashLimitsPacket(assets, effectiveContext.CashPurchaseLimits, now,
                        outcome.Account.Selected, effectiveContext.CharacterCashPurchaseLimits,
                        effectiveContext.CashPurchasePolicies, effectiveContext.CharacterCashPurchasePolicies), token);
            }

            // Contracts, character slots & Battle Pass updates
            if (outcome.RefreshCharacterSlots)
            {
                await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.PremiumNoticeOpcode, packet.Sequence,
                    LocalPremiumPackets.CharacterSlots(LocalCharacterSlots.Capacity(assets.Premium)), token);
            }
            if (outcome.PremiumChanged
                || beforeAssets?.Premium.Services != assets.Premium.Services
                || beforeAssets?.Premium.BattlePass != assets.Premium.BattlePass)
            {
                await ProjectPremiumContractsAsync(effectiveContext, packet.Sequence, assets.Premium, now,
                    includeZeroCharSlots: false, token,
                    previousSkillMasterExpiresAt: beforeAssets?.Premium.SkillMasterExpiresAt);
                if (battlePass?.Invoke() is { } passDefinition)
                {
                    await SendBattlePassCodesAsync(effectiveContext, packet.Sequence, assets.Premium.BattlePass, passDefinition, entryState, token);
                    await ProjectBattlePass110Async(effectiveContext, packet.Sequence, outcome.Account, passDefinition, token);
                }
            }

            // 188B inventory (N14 delta triggers native acquisition toast & chat log) & special container refresh
            await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(effectiveContext, packet.Sequence, beforeAssets, assets, token);
            if (outcome.RefreshPersonalCargo && assets.PersonalCargoCapacity > 0)
                await SendNoticeAsync(effectiveContext, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence, CargoPacket110(assets, 2), token);
            if (outcome.RefreshExtendedPersonalCargo && assets.ExtendedPersonalCargoCapacity > 0)
                await SendNoticeAsync(effectiveContext, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence, CargoPacket110(assets, LocalItemRules.ExtendedPersonalCargoLocation), token);
            if (outcome.RefreshAccountCargo && assets.AccountCargoCapacity > 0)
                await SendNoticeAsync(effectiveContext, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence, CargoPacket110(assets, 12), token);

            if (outcome.Account.Selected is { } selected)
            {
                var special = selected.Gameplay.SpecialAssets;
                if (outcome.RefreshAvatarCapacity || command.Lines.Any(row => !row.Ordinary))
                {
                    var avatars = special.Items.Where(row => row.Location == 1 && row.Avatar is not null)
                        .Select(LocalSpecialAssetsModule.ItemView).ToArray();
                    await SendNoticeAsync(effectiveContext, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence,
                        Client110MallGiftPackets.AvatarBag188(avatars, special.AvatarExpansion), token);
                }
                if (outcome.RefreshPets || assets.Items.Any(row => row.Location == 7))
                {
                    await ProjectPetContainerAsync(effectiveContext, packet.Sequence, selected, assets, token);
                }
                await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(
                    effectiveContext, packet.Sequence, beforeAssets, assets, token,
                    force: outcome.RefreshCommonInventory);
                if (outcome.RefreshNameTag || outcome.RefreshSkillStyles)
                {
                    var actor = LocalEntryModule.View(selected);
                    await SendNoticeAsync(effectiveContext, 2, packet.Sequence, LocalActorProjection.Mode0(effectiveContext, actor), token);
                    await SendNoticeAsync(effectiveContext, 2, packet.Sequence, LocalActorProjection.Mode1(effectiveContext, actor, full: true, assets), token);
                    await Client110AssetsSkillsModule.ProjectAllWorn188Async(effectiveContext, packet.Sequence, selected, assets, token);
                    if (outcome.RefreshSkillStyles)
                        await LocalSkillsModule.ProjectAsync(effectiveContext, packet.Sequence, selected, token);
                }
            }

            return new("Client110CashBuy" + outcome.Result, outcome.Reason);
        }
    }

    private sealed class ShopPurchaseCountHandler(ILocalCommerceCatalog? commerce) : IFrameHandler
    {
        // 110CN HUD automatically queries the global Fatigue-Mileage remote UI shop on town entry
        // (Npc/400001265_Fatigue_Mileage.npc / ItemShop/400000190_Fatigue_Mileage.shp), which is not
        // placed in any static town map. Project empty 6-table counts instead of rejecting.
        private const string NoVisibleShopReason = "NPC has no visible qualified shop in the current area/story phase";
        private const string NoMerchantSceneReason = "NPC count query requires a qualified merchant scene";

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalFateExchangeCountsRequest request;
            try
            {
                var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(Client110MallGiftPackets.ShopPurchaseCountOpcode, packet.Body, 4);
                request = LocalFateExchangePackets.ReadCounts707(trimmed);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110MallGiftPackets.ShopPurchaseCountOpcode, packet.Sequence,
                    Client110MallGiftPackets.ShopPurchaseCountRejected(0), token);
                await context.RecordResultAsync("Client110ShopPurchaseCountRejected", ex.Message);
                return new("Client110ShopPurchaseCountRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalFateExchangeQueryCommand(request.Npc), token);
            if (effect.Outcome is LocalFateExchangeQueryOutcome outcome)
            {
                if (outcome.Result == LocalFateExchangeQueryStatus.LeaseLost)
                    throw new ProtocolException("Shop purchase-count account owner is retired");

                if (outcome.Result == LocalFateExchangeQueryStatus.Rejected
                    && (string.Equals(outcome.Reason, NoVisibleShopReason, StringComparison.Ordinal)
                        || string.Equals(outcome.Reason, NoMerchantSceneReason, StringComparison.Ordinal)))
                {
                    const string remoteReason = "Client110 remote/extended UI shop empty count projection";
                    byte[] emptyReply = Client110MallGiftPackets.ShopPurchaseCount6Tables();
                    await SendAckAsync(context, Client110MallGiftPackets.ShopPurchaseCountOpcode, packet.Sequence, emptyReply, token);
                    await context.RecordResultAsync("Client110ShopPurchaseCountRemoteEmpty", JsonSerializer.Serialize(new
                    {
                        Opcode = Client110MallGiftPackets.ShopPurchaseCountOpcode,
                        request.Npc,
                        CountRows = 0,
                        Reason = remoteReason
                    }));
                    return new("Client110ShopPurchaseCountRemoteEmpty", remoteReason);
                }

                (byte Group, uint Product, int Purchased)[] rows;
                if (outcome.Result == LocalFateExchangeQueryStatus.Projected && !outcome.Counts.IsDefaultOrEmpty)
                {
                    rows = outcome.Counts.Select(r => (r.Group, r.Product, r.Purchased)).ToArray();
                }
                else
                {
                    var assets = outcome.Assets ?? context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                    rows = BuildSnapshotPurchaseCounts(outcome.Account, assets, commerce);
                }

                byte[] reply = Client110MallGiftPackets.ShopPurchaseCount6Tables(rows);
                await SendAckAsync(context, Client110MallGiftPackets.ShopPurchaseCountOpcode, packet.Sequence, reply, token);
                await context.RecordResultAsync("Client110ShopPurchaseCount" + outcome.Result, JsonSerializer.Serialize(new
                {
                    Opcode = Client110MallGiftPackets.ShopPurchaseCountOpcode,
                    request.Npc,
                    CountRows = rows.Length,
                    outcome.Reason
                }));
                return new("Client110ShopPurchaseCount" + outcome.Result, outcome.Reason);
            }

            // Fallback when the session executor does not handle LocalFateExchangeQueryCommand:
            // project directly from the authoritative LocalAssetsSnapshot.CashPurchases / NpcPurchases.
            var fallbackAccount = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var fallbackAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var fallbackRows = BuildSnapshotPurchaseCounts(fallbackAccount, fallbackAssets, commerce);
            await SendAckAsync(context, Client110MallGiftPackets.ShopPurchaseCountOpcode, packet.Sequence,
                Client110MallGiftPackets.ShopPurchaseCount6Tables(fallbackRows), token);
            await context.RecordResultAsync("Client110ShopPurchaseCountProjected", $"npc={request.Npc}; rows={fallbackRows.Length}");
            return new("Client110ShopPurchaseCountProjected", $"rows={fallbackRows.Length}");
        }
    }


    private static RouteContext ApplyCommerceContext(RouteContext context, ILocalCommerceCatalog? commerce)
        => commerce is null
            ? context
            : context with
            {
                CashPurchaseLimits = commerce.CashPurchaseLimits,
                CashPurchasePolicies = commerce.CashPurchasePolicies,
                CharacterCashPurchaseLimits = commerce.CharacterCashPurchaseLimits,
                CharacterCashPurchasePolicies = commerce.CharacterCashPurchasePolicies
            };

    private static (List<Client110CashBonusItem> Bonuses, List<uint> FestivalCounts) ResolveCashBonuses(
        ILocalCommerceCatalog? commerce,
        LocalCharacter? buyer,
        LocalAssetsSnapshot? before,
        LocalAssetsSnapshot after,
        LocalCashBuyCommand command,
        LocalCommerceOutcome outcome)
    {
        var bonuses = new List<Client110CashBonusItem>();
        var festivalCounts = new List<uint>();
        var increasedCampaigns = new Dictionary<uint, (uint Previous, uint Current)>();

        foreach (var pair in after.CashPurchases.OrderBy(p => p.Key))
        {
            if (!LocalFestivalPurchaseBonusRules.IsCounter(pair.Key) || pair.Value is null || pair.Value.Count == 0)
                continue;

            uint prev = before?.CashPurchases.GetValueOrDefault(pair.Key)?.Count ?? 0;
            if (pair.Value.Count > prev)
            {
                uint campaign = pair.Key & 0xFFFFu;
                increasedCampaigns[campaign] = (prev, pair.Value.Count);
                festivalCounts.Add(pair.Value.Count);
            }
        }

        if (commerce is not null && buyer is not null)
        {
            var consumedCampaigns = new HashSet<uint>();
            foreach (var line in command.Lines)
            {
                if (!line.Ordinary)
                    continue;
                LocalCashOffer offer;
                try
                {
                    offer = commerce.ResolveCash(buyer, line.Commodity, line.CouponTemplate);
                }
                catch (InvalidDataException)
                {
                    continue;
                }

                if (!offer.BonusItems.IsDefaultOrEmpty)
                {
                    foreach (var item in offer.BonusItems)
                    {
                        if (item.TemplateId is > 0 and < uint.MaxValue && item.Count > 0)
                            bonuses.Add(new Client110CashBonusItem(item.TemplateId, item.Count));
                    }
                }

                if (offer.FestivalBonus is { } festival
                    && increasedCampaigns.TryGetValue(festival.Campaign, out var delta)
                    && consumedCampaigns.Add(festival.Campaign))
                {
                    for (uint step = delta.Previous + 1; step <= delta.Current; step++)
                    {
                        foreach (var threshold in festival.Thresholds)
                        {
                            if (threshold.PurchaseCount != step)
                                continue;
                            foreach (var reward in threshold.Rewards)
                            {
                                if (reward.TemplateId is > 0 and < uint.MaxValue && reward.Count > 0)
                                    bonuses.Add(new Client110CashBonusItem(reward.TemplateId, reward.Count));
                            }
                        }
                        if (festival.Tail is { } tail && step >= tail.FromPurchaseCount)
                        {
                            foreach (var reward in tail.Rewards)
                            {
                                if (reward.TemplateId is > 0 and < uint.MaxValue && reward.Count > 0)
                                    bonuses.Add(new Client110CashBonusItem(reward.TemplateId, reward.Count));
                            }
                        }
                    }
                }
            }
        }

        // Fallback for synthetic executors or catalogs without ResolveCash festival metadata:
        // when festival counter incremented and extra grants exist beyond cart size, surface them as bonuses.
        if (bonuses.Count == 0 && increasedCampaigns.Count > 0 && !outcome.Grants.IsDefaultOrEmpty
            && outcome.Grants.Length > command.Lines.Length)
        {
            for (int i = command.Lines.Length; i < outcome.Grants.Length; i++)
            {
                var grant = outcome.Grants[i];
                if (grant.TemplateId is > 0 and < uint.MaxValue && grant.Granted > 0)
                    bonuses.Add(new Client110CashBonusItem(grant.TemplateId, grant.Granted));
            }
        }

        return (bonuses, festivalCounts);
    }

    private static (byte Group, uint Product, int Purchased)[] BuildSnapshotPurchaseCounts(
        LocalAccountSnapshot? account,
        LocalAssetsSnapshot? assets,
        ILocalCommerceCatalog? commerce)
    {
        var rows = new Dictionary<(byte Group, uint Product), int>();

        if (account?.Selected is { } character)
        {
            foreach (var entry in character.Gameplay.NpcPurchases)
            {
                if (entry.Key is > 0 and <= int.MaxValue && entry.Value is { Count: > 0 })
                    rows[(0, entry.Key)] = (int)Math.Min(entry.Value.Count, (uint)int.MaxValue);
            }

            if (character.Gameplay.CharacterCashPurchases is { } charCash)
            {
                foreach (var entry in charCash)
                {
                    if (entry.Key is > 0 and <= int.MaxValue && entry.Value is { Count: > 0 } && !rows.ContainsKey((0, entry.Key)))
                        rows[(0, entry.Key)] = (int)Math.Min(entry.Value.Count, (uint)int.MaxValue);
                }
            }
        }

        if (account is not null && assets is not null && assets.Current(account) && assets.AccountRevision == account.AssetRevision)
        {
            foreach (var entry in assets.CashPurchases)
            {
                if (entry.Value is not { Count: > 0 })
                    continue;
                int purchased = (int)Math.Min(entry.Value.Count, (uint)int.MaxValue);

                if (LocalNpcPurchaseRules.IsCounter(entry.Key))
                {
                    uint product = entry.Key & 0x7FFFFFFFu;
                    // N2269 and N2467 use their own quota identities. Only exclude Daphne
                    // counters confirmed by its loaded catalog, not a broad range of item IDs.
                    if (product is LocalValorTraceTrade.GoldQuotaProduct or LocalValorTraceTrade.MedalQuotaProduct
                        || commerce?.IsDaphneQuota(product) == true
                        || commerce?.TradingSystemTrade?.IsSaleQuota(product) == true)
                        continue;
                    if (product is > 0 and <= int.MaxValue)
                        rows[(2, product)] = purchased;
                }
                else if (!LocalFestivalPurchaseBonusRules.IsCounter(entry.Key)
                    && !LocalMileagePurchaseRules.IsCounter(entry.Key)
                    && entry.Key is > 0 and <= int.MaxValue
                    && !rows.ContainsKey((2, entry.Key)))
                {
                    rows[(2, entry.Key)] = purchased;
                }
            }
        }

        return rows.Select(kvp => (kvp.Key.Group, kvp.Key.Product, kvp.Value))
            .OrderBy(r => r.Group).ThenBy(r => r.Product)
            .ToArray();
    }


    private static async ValueTask SendAccountPurchasedCodesAsync(
        RouteContext context,
        ushort seq,
        ILocalCommerceCatalog? commerce,
        LocalAssetsSnapshot assets,
        EntryProjectionState state,
        CancellationToken token)
    {
        if (commerce is null || commerce.AccountPurchaseCodes.Count == 0)
            return;

        uint[] codes = commerce.AccountPurchaseCodes
            .Where(code => !LocalFestivalPurchaseBonusRules.IsCounter(code)
                && assets.CashPurchases.TryGetValue(code, out var purchase)
                && purchase.Count > 0
                && !state.SentAccountCodes.Contains(code))
            .Order()
            .ToArray();
        if (codes.Length == 0)
            return;

        await SendNoticeAsync(context, Client110MallGiftPackets.PurchasedCodesNoticeOpcode, seq,
            LocalCommercePackets.PurchasedCodes(codes), token);
        state.SentAccountCodes.UnionWith(codes);
    }


    private static async ValueTask SendFestivalBuyCountsAsync(
        RouteContext context,
        ushort seq,
        LocalAssetsSnapshot assets,
        CancellationToken token)
    {
        uint[] counts = assets.CashPurchases
            .Where(pair => LocalFestivalPurchaseBonusRules.IsCounter(pair.Key) && pair.Value is { Count: > 0 })
            .OrderBy(pair => pair.Key)
            .Select(pair => pair.Value.Count)
            .ToArray();
        if (counts.Length > 0)
        {
            await SendNoticeAsync(context, Client110MallGiftPackets.BuyCountNoticeOpcode, seq,
                Client110MallGiftPackets.BuyCountNoticeN1026(counts[0]), token);
        }
        if (counts.Length > 1)
        {
            await SendNoticeAsync(context, Client110MallGiftPackets.BuyCountExtraNoticeOpcode, seq,
                Client110MallGiftPackets.BuyCountExtraNoticeN1037(counts[1]), token);
        }
    }

}
