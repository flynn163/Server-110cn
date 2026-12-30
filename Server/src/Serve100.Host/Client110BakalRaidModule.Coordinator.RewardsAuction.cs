using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110BakalRaidModule
{
    public sealed partial class Client110BakalRaidCoordinator
    {
        private const byte CardPresentationCompleteKind = 0xFE;
        private const int MaxPendingAuctionDebits = 1024;
        private readonly Dictionary<(string Account, ushort CharacterId), List<BakalPendingAuctionDebit>> _pendingAuctionDebits = [];
        private readonly HashSet<(string Account, ushort CharacterId)> _reconcilingAuctionDebitOwners = [];
        private int _pendingAuctionDebitCount;
        private readonly Dictionary<string, BakalFlipRewardPresentation> _pendingFlipRewardPresentations = new(StringComparer.Ordinal);

        private sealed record BakalFlipRewardPresentation(
            BakalRaidInstance Raid,
            BakalCardCompletion Completion,
            (string Account, ushort CharacterId) Owner);

        public async ValueTask<RouteResult> HandleSelectRewardCardAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadSelectRewardCard(packet.Body);
            if (req.CardKindRaw == CardPresentationCompleteKind)
                return await HandleCardCompletionAsync(packet, req, context, token);

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid))
                    raid.SelectedRewardCardSessions.Add(context.Session.Id);
            }

            await SendAckAsync(context, packet, Client110BakalRaidPackets.AckAccepted(), token);
            await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, token);
            await context.RecordResultAsync("Client110BakalRewardCardSelected",
                JsonSerializer.Serialize(new { req.CardKindRaw, req.SlotRaw }));
            return new("Client110BakalRewardCardSelected", $"kind={req.CardKindRaw}; slot={req.SlotRaw}");
        }

        private async ValueTask<RouteResult> HandleCardCompletionAsync(
            WirePacket packet, LocalRaidSelectRewardCardRequest request, RouteContext context, CancellationToken token)
        {
            uint wireRaidId = 0;
            lock (_gate)
            {
                if (_options.EventDrivenEndingEnabled && request.SlotRaw == 0
                    && TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw == RaidStateCleared
                    && raid.CardCompletion is { CardsStarted: true } completion
                    && (completion.CardRecipients.Contains(context.Session.Id) || completion.CardsSending.Contains(context.Session.Id))
                    && completion.PendingSessions.Contains(context.Session.Id))
                {
                    wireRaidId = raid.WireRaidId;
                }
            }

            await SendAckAsync(context, packet, Client110BakalRaidPackets.AckAccepted(), token);
            lock (_gate)
            {
                if (wireRaidId != 0 && _raidsByWireId.TryGetValue(wireRaidId, out var raid))
                {
                    if (raid.CardCompletion is { CardsStarted: true } completion
                        && (completion.CardRecipients.Contains(context.Session.Id) || completion.CardsSending.Contains(context.Session.Id))
                        && completion.PendingSessions.Remove(context.Session.Id))
                    {
                        completion.CardsDone.Add(context.Session.Id);
                        raid.PendingClearResultReplaySessions.Remove(context.Session.Id);
                    }
                    else
                        wireRaidId = 0;
                }
            }

            if (wireRaidId == 0)
                return new("Client110BakalCardCompletionIgnored");

            await TryOpenAuctionAfterCardsAsync(wireRaidId, context, token);
            await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, token);
            return new("Client110BakalCardCompletionRecorded", $"raid={wireRaidId}");
        }

        private async ValueTask TryOpenAuctionAfterCardsAsync(
            uint wireRaidId, RouteContext reference, CancellationToken token)
        {
            BakalCardCompletion completion;
            lock (_gate)
            {
                if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid) || raid.CardCompletion is not { } current)
                    return;
                completion = current;
            }
            HashSet<(string Account, ushort CharacterId)> rewardOwners;
            await completion.AdvanceGate.WaitAsync(token);
            try
            {
                lock (_gate)
                    if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid) || !ReferenceEquals(raid.CardCompletion, completion))
                        return;
                rewardOwners = await TryOpenAuctionAfterCardsCoreAsync(wireRaidId, reference);
            }
            finally { completion.AdvanceGate.Release(); }

            if (rewardOwners.Count == 0)
                return;

            var recipients = (reference.OnlinePeers?.Invoke() ?? [])
                .Prepend(reference)
                .Where(peer => peer.Session.Snapshot is { Active: true } snapshot
                    && snapshot.Get<LocalAccountSnapshot>() is { Selected: { } character } account
                    && rewardOwners.Contains((account.Account, character.Id))
                    && (_rewardGranter is not null || IsTownReadyForMail(peer)))
                .DistinctBy(peer => peer.Session.Id);
            await Task.WhenAll(recipients.Select(async peer =>
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await FlushQueuedRewardsIfReadyAsync(peer, 0, deadline.Token);
            }));
        }

        private async ValueTask<HashSet<(string Account, ushort CharacterId)>> TryOpenAuctionAfterCardsCoreAsync(
            uint wireRaidId, RouteContext reference)
        {
            if (wireRaidId == 0)
                return [];

            await AdvanceEndingPresentationAsync(wireRaidId, reference);

            List<(ushort Opcode, byte[] Body)> outbound = [];
            List<(RouteContext Peer, byte[][] Frames)> auctionRecipients = [];
            RouteContext anchor;
            string[] flipDeliveryKeys;
            HashSet<(string Account, ushort CharacterId)> rewardOwners;
            string? openingDetail = null;
            lock (_gate)
            {
                if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid)
                    || raid.StateRaw != RaidStateCleared || raid.CardCompletion is not { } completion)
                    return [];

                long now = _clock.GetUtcNow().ToUnixTimeSeconds();
                var online = ResolveEndingMembers(raid, reference);
                var ready = online.Where(peer => completion.CampReturned.Contains(peer.Session.Id)
                    && completion.CampReady.Contains(peer.Session.Id)
                    && completion.CardRecipients.Contains(peer.Session.Id)).ToArray();
                bool hasAuction = completion.PreparedAuction is not null && raid.GetRewardParticipants(now).Any(IsRewardEligible);
                var firstReady = ready.FirstOrDefault(peer => !hasAuction
                    || raid.FindMember(peer.Session.Id) is { } member && IsRewardEligible(member));
                if (firstReady is null)
                    return [];

                StartCardDeadlineLocked(completion, now);
                bool cardsExpired = now >= completion.CardsDueUnixSec;
                if (!cardsExpired && (!completion.PresentationSent
                    || raid.Members.Any(m => completion.PendingSessions.Contains(m.SessionId))))
                    return [];

                anchor = firstReady;
                if (hasAuction)
                {
                    AppendAuctionOpeningNoticesLocked(raid, outbound, waitForEndingMovie: false, graceSeconds: 0);
                    var auction = completion.PreparedAuction!;
                    openingDetail = $"raid={wireRaidId}; lotIds={string.Join(",", auction.Lots.Select(lot => lot.TemplateId))}; opened={now}; firstDue={auction.LotDueUnixSec}; eligibleReady={ready.Count(peer => raid.FindMember(peer.Session.Id) is { } member && IsRewardEligible(member))}; ready={ready.Length}; online={online.Length}";
                }
                else
                    outbound.Add((Client110BakalRaidPackets.StateNoticeOpcode, Client110BakalRaidPackets.State(RaidStateCleared, 0)));
                var flipRewards = _pendingFlipRewardPresentations
                    .Where(entry => ReferenceEquals(entry.Value.Completion, completion))
                    .ToArray();
                flipDeliveryKeys = flipRewards.Select(entry => entry.Key).ToArray();
                rewardOwners = flipRewards.Select(entry => entry.Value.Owner).ToHashSet();
                completion.StopTimer();
                raid.CardCompletion = null;
                byte[][] frames = outbound.Select(notice => EncodeNotice(notice.Opcode, 0, notice.Body)).ToArray();
                byte[][] framesWithPreview = hasAuction
                    ? [EncodeNotice(Client110BakalRaidPackets.BiddingItemsNoticeOpcode, 0,
                        Client110BakalRaidPackets.BiddingItems110(completion.PreparedAuction!.WireItems)), .. frames]
                    : frames;

                foreach (RouteContext peer in online)
                    if (!ready.Contains(peer))
                        raid.PendingEndingAuctionSessions.Add(peer.Session.Id);

                // A new connection needs the list, while a preloaded client keeps its existing auction state.
                foreach (RouteContext peer in ready)
                {
                    byte[][] peerFrames = completion.AuctionPreviewRecipients.Contains(peer.Session.Id) ? frames : framesWithPreview;
                    auctionRecipients.Add((peer, peerFrames));
                }
            }

            try
            {
                await Task.WhenAll(auctionRecipients.Select(async recipient =>
                {
                    var (peer, frames) = recipient;
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try
                    {
                        if (peer.TrySendBatchChunked(frames, () => peer.Session.Snapshot.Active))
                            return;
                        foreach (byte[] frame in frames)
                            await peer.SendAsync(frame, deadline.Token);
                    }
                    catch (Exception error)
                    {
                        await RecordAuctionDiagnosticAsync(peer, "Client110BakalAuctionOpeningFailed", error.Message);
                    }
                }));
            }
            finally
            {
                lock (_gate)
                    foreach (string deliveryKey in flipDeliveryKeys)
                        _pendingFlipRewardPresentations.Remove(deliveryKey);
                StartAuctionTimerLoop(wireRaidId, anchor);
            }
            if (openingDetail is not null)
                await RecordAuctionDiagnosticAsync(anchor, "Client110BakalAuctionOpening", openingDetail);
            return rewardOwners;
        }

        private bool IsRewardEligible(BakalMemberRecord member)
            => _options.MinimalDungeonClearCount == 0 || member.ClearedDungeonCount >= _options.MinimalDungeonClearCount;

        public async ValueTask<RouteResult> HandleBidAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadBid(packet.Body);
            bool insufficientGold = false;

            byte[]? bidAck = null;
            bool settleImmediately = false;
            bool alreadyHighestBidder = false;
            bool notEligibleForBidding = false;
            bool rejectedByInsufficientGold = false;
            ushort rejectError = 18;
            BakalMemberRecord[] members = [];
            BakalRaidInstance? bidRaid = null;
            BakalAuctionState? bidAuction = null;
            BakalAuctionLot? bidLot = null;

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.Auction is { Closed: false, InBreak: false } auction
                    && raid.FindMember(context.Session.Id) is { } bidder
                    && AuctionOwner(context, bidder) is not null)
                {
                    insufficientGold = context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } bidderAssets
                        && bidderAssets.Gold < req.Price;
                    if (!IsRewardEligible(bidder))
                    {
                        notEligibleForBidding = true;
                        rejectError = 18;
                    }
                    else if (insufficientGold)
                    {
                        rejectedByInsufficientGold = true;
                        rejectError = 18;
                    }
                    else
                    {
                        var lot = auction.CurrentLot;
                        var nowUtc = _clock.GetUtcNow();
                        long nowSec = nowUtc.ToUnixTimeSeconds();
                        long nowMs = nowUtc.ToUnixTimeMilliseconds();
                        if (lot is { Settled: false, DividendRecipients: null } && nowMs < auction.LotDueUtcMs)
                        {
                            if (raid.Members.Count > 1 && lot.HighestBidderUid == bidder.CharacterId && req.KindRaw == 0)
                            {
                                alreadyHighestBidder = true;
                                rejectError = 19;
                            }
                            else
                            {
                                ulong minRequired = lot.HighestBidderUid == 0
                                    ? lot.StartPrice
                                    : (ulong)lot.HighestPrice + _options.BiddingMinIncrement;

                                if (req.Price >= minRequired)
                                {
                                    lot.HighestBidderUid = bidder.CharacterId;
                                    lot.HighestBidderSessionId = bidder.SessionId;
                                    lot.HighestBidderAccount = bidder.Account;
                                    lot.HighestBidderNameBytes = bidder.NameBytes;
                                    lot.HighestPrice = req.Price;
                                    int currentLotIndex = auction.CurrentLotIndex;

                                    // 每次有效出价重置该件拍品的倒计时（对齐 bakal.etc [BIDDING TIME] 10s）
                                    auction.SetDueAfterSeconds(nowMs, Math.Max(1u, _options.AuctionBidSeconds));

                                    bidAck = Client110BakalRaidPackets.Ack1901BidAccepted(new LocalRaidBiddingBidView(
                                        bidder.CharacterId,
                                        TruncateBiddingName(bidder.NameBytes),
                                        checked((byte)currentLotIndex),
                                        RawA: 0,
                                        RawB: 0,
                                        Price: req.Price,
                                        Outcome: 0));

                                    // 单人团闭环友好（直接成交）或多人团一口价（>= 3 倍起拍价）立即结标
                                    if (raid.Members.Count <= 1 || (req.KindRaw == 1 && req.Price >= (ulong)lot.StartPrice * 3))
                                    {
                                        settleImmediately = true;
                                        lot.AdvanceImmediately = true;
                                        lot.Settling = true;
                                        FreezeAuctionDividendsLocked(raid, lot, nowSec);
                                    }

                                    members = raid.Members.ToArray();
                                    bidRaid = raid;
                                    bidAuction = auction;
                                    bidLot = lot;
                                }
                            }
                        }
                    }
                }
            }

            if (bidAck is null)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack1901BidRejected(rejectError), token);
                if (notEligibleForBidding)
                {
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement("通关地下城次数不足，无法参与本次攻坚战竞拍。"), token);
                }
                else if (rejectedByInsufficientGold || insufficientGold)
                {
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement("持有金币不足，无法出价。"), token);
                }
                else if (alreadyHighestBidder)
                {
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement("您当前已是最高出价者。"), token);
                }
                return new("Client110BakalBidRejected", notEligibleForBidding
                    ? "ineligible-clear-count"
                    : (rejectedByInsufficientGold || insufficientGold)
                        ? $"insufficient-gold; price={req.Price}"
                        : alreadyHighestBidder ? "already-highest" : $"price={req.Price}");
            }

            var recipients = CaptureAuctionRecipients(context, bidAuction!, members);
            await PublishAuctionFrameAsync(context, recipients, Client110BakalRaidPackets.BiddingBidOpcode,
                packet.Sequence, bidAck, acknowledgement: true, token);

            bool settled = false;
            if (settleImmediately)
                settled = await SettleCurrentAuctionLotInternalAsync(context, packet.Sequence, advanceImmediately: true, token,
                    bidRaid, bidAuction, bidLot, reservedByBid: true);

            return new("Client110BakalBidAccepted", $"price={req.Price}; settled={settled}");
        }

        /// <summary>
        /// 手动结算当前竞拍品并推进下一件（供多玩家定时器或集成测试调用）。
        /// </summary>
        public ValueTask<bool> SettleCurrentAuctionLotAsync(RouteContext context, ushort sequence, CancellationToken token)
            => SettleCurrentAuctionLotInternalAsync(context, sequence, advanceImmediately: true, token);

        /// <summary>
        /// 按当前时钟确定性步进该会话所在巴卡尔攻坚团的竞拍倒计时（到时自动结标/流拍并在间隔后推送下一件拍品）。
        /// </summary>
        public async ValueTask<bool> AdvanceAuctionTimerAsync(RouteContext context, ushort sequence, CancellationToken token)
        {
            uint raidId;
            lock (_gate)
                raidId = TryFindSessionRaidLocked(context.Session.Id, out var raid) ? raid.WireRaidId : 0;
            await TryOpenAuctionAfterCardsAsync(raidId, context, token);
            return await AdvanceAuctionTimerCoreAsync(context, sequence, token, null, null);
        }

        private async ValueTask<bool> AdvanceAuctionTimerCoreAsync(RouteContext context, ushort sequence, CancellationToken token,
            BakalRaidInstance? expectedRaid, BakalAuctionState? expectedAuction)
        {
            bool shouldSettle = false;
            byte[]? breakFinishedN2067 = null;
            bool resumeBidPresentation = false;
            BakalMemberRecord[] members = [];
            BakalRaidInstance? dueRaid = null;
            BakalAuctionState? dueAuction = null;
            BakalAuctionLot? dueLot = null;

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    || raid.Auction is not { Closed: false } auction
                    || expectedRaid is not null && !ReferenceEquals(raid, expectedRaid)
                    || expectedAuction is not null && !ReferenceEquals(auction, expectedAuction))
                {
                    return false;
                }

                long nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
                if (nowMs < auction.LotDueUtcMs)
                    return false;

                if (auction.InBreak)
                {
                    auction.InBreak = false;
                    breakFinishedN2067 = AdvanceAuctionLotLocked(auction, nowMs);
                    dueAuction = auction;
                    resumeBidPresentation = auction.UsesEndingPresentation && !auction.Closed;
                    members = raid.Members.ToArray();
                }
                else if (auction.CurrentLot is { Settled: false, Settling: false })
                {
                    shouldSettle = true;
                    dueRaid = raid;
                    dueAuction = auction;
                    dueLot = auction.CurrentLot;
                }
            }

            if (shouldSettle)
            {
                bool immediate = _options.AuctionBreakSeconds == 0;
                return await SettleCurrentAuctionLotInternalAsync(context, sequence, advanceImmediately: immediate, token,
                    dueRaid, dueAuction, dueLot);
            }

            if (breakFinishedN2067 is not null)
            {
                var recipients = CaptureAuctionRecipients(context, dueAuction!, members);
                if (resumeBidPresentation)
                    await PublishAuctionFrameAsync(context, recipients, Client110BakalRaidPackets.StateNoticeOpcode,
                        sequence, Client110BakalRaidPackets.State(RaidStateAuctionBid, 0), acknowledgement: false, token);
                await PublishAuctionFrameAsync(context, recipients, Client110BakalRaidPackets.BiddingStartNoticeOpcode,
                    sequence, breakFinishedN2067, acknowledgement: false, token);
                return true;
            }
            return false;
        }

        private const byte RaidStateAuctionFinished = 11;

        private async ValueTask<bool> SettleCurrentAuctionLotInternalAsync(
            RouteContext context,
            ushort sequence,
            bool advanceImmediately,
            CancellationToken token,
            BakalRaidInstance? expectedRaid = null, BakalAuctionState? expectedAuction = null, BakalAuctionLot? expectedLot = null,
            bool reservedByBid = false, BakalPendingAuctionDebit? recoverOnReady = null)
        {
            BakalAuctionState auction;
            BakalAuctionLot lot;
            BakalAuctionPayout payout;
            Guid buyerSessionId;
            bool needsReceipt;

            lock (_gate)
            {
                BakalRaidInstance? liveRaid;
                if (recoverOnReady is not null)
                {
                    // An expired raid may already be gone. The receipt record owns the original lot.
                    auction = recoverOnReady.Auction;
                    lot = recoverOnReady.Lot;
                    if (!ReferenceEquals(lot.PendingDebit, recoverOnReady) || !recoverOnReady.AwaitingReceipt)
                        return false;
                    liveRaid = null;
                }
                else
                {
                    if (reservedByBid && expectedRaid is not null)
                        liveRaid = _raidsByWireId.GetValueOrDefault(expectedRaid.WireRaidId);
                    else if (!TryFindSessionRaidLocked(context.Session.Id, out liveRaid))
                        return false;

                    if (liveRaid is null
                        || liveRaid.Auction is not { Closed: false, InBreak: false, CurrentLot: { } currentLot } liveAuction
                        || expectedRaid is not null && !ReferenceEquals(liveRaid, expectedRaid)
                        || expectedAuction is not null && !ReferenceEquals(liveAuction, expectedAuction)
                        || expectedLot is not null && !ReferenceEquals(currentLot, expectedLot))
                        return false;

                    auction = liveAuction;
                    lot = currentLot;
                }

                if (lot.Settled || lot.Settling != reservedByBid)
                    return false;

                var pending = lot.PendingDebit;
                if (pending is not null)
                {
                    payout = pending.Payout;
                }
                else
                {
                    FreezeAuctionDividendsLocked(liveRaid!, lot, _clock.GetUtcNow().ToUnixTimeSeconds());
                    payout = new(liveRaid!.WireRaidId, liveRaid.StartedAtUnixSec, auction.CurrentLotIndex,
                        lot.TemplateId, lot.Count, lot.HighestPrice, lot.HighestBidderUid, lot.HighestBidderSessionId,
                        lot.HighestBidderAccount, lot.HighestBidderNameBytes, lot.DividendRecipients!);
                }
                needsReceipt = pending is not null;
                buyerSessionId = recoverOnReady is not null
                    ? context.Session.Id
                    : liveRaid!.Members.Find(m => (m.Account, m.CharacterId) == payout.Buyer
                        && (needsReceipt ? m.SessionId != payout.WinnerSessionId : m.SessionId == payout.WinnerSessionId))
                        ?.SessionId ?? Guid.Empty;
                lot.Settling = true;
                lot.AdvanceImmediately |= advanceImmediately;
            }

            bool won = false;
            RouteContext? debitContext = null;
            LocalCommerceOwnerScope? debitOwner = null;
            LocalAssetsSnapshot? debitedAssets = null;
            RouteContext? rejectedBuyer = null;
            byte[]? nextStart = null;
            bool closePresentation = false;
            bool breakPresentation = false;
            BakalMemberRecord[] members = [];
            try
            {
                var winnerCtx = buyerSessionId == Guid.Empty ? null : ResolveOnlineMemberContext(context, buyerSessionId);
                var buyerSnapshot = winnerCtx?.Session.Snapshot;
                if (winnerCtx is not null && buyerSnapshot is { Active: true }
                    && buyerSnapshot.Get<LocalAccountSnapshot>() is { Selected: { } selected } buyer
                    && (buyer.Account, selected.Id) == payout.Buyer
                    && buyerSnapshot.Get<LocalAssetsSnapshot>() is not null && payout.Price > 0)
                {
                    var scope = new LocalCommerceOwnerScope(buyer.Account, buyer.OwnerGuid, buyer.Epoch, selected.Id,
                        buyerSnapshot.Get<LocalChannelState>()?.SelectionGeneration ?? 0);
                    if (needsReceipt)
                    {
                        if (winnerCtx.Session.Id == payout.WinnerSessionId)
                            return false;
                        bool? receiptFound = await TryReadAuctionDebitReceiptAsync(winnerCtx, payout.DeliveryKey, scope, token);
                        if (receiptFound is null)
                            return false;
                        won = receiptFound.Value;
                    }
                    else
                    {
                        lock (_gate)
                        {
                            if (!TryReserveAuctionDebitLocked(auction, lot, payout))
                                return false;
                        }
                        var command = new LocalGoldDebitCommand(payout.DeliveryKey, payout.Price, "BakalRaidAuction") { ExpectedScope = scope };
                        try
                        {
                            (won, debitedAssets) = await TryDebitBuyerGoldAsync(winnerCtx, command);
                        }
                        catch (Exception) when (ReferenceEquals(winnerCtx.Session.UncertainCommit?.Command, command))
                        {
                            lock (_gate)
                                lot.PendingDebit!.AwaitingReceipt = true;
                            throw;
                        }
                        catch (IOException error)
                        {
                            await RecordAuctionDiagnosticAsync(winnerCtx, "Client110BakalAuctionSettlementFailed", error.ToString());
                            return false;
                        }
                        debitContext = winnerCtx;
                        debitOwner = scope;
                        if (!won)
                            rejectedBuyer = winnerCtx;
                    }
                }
                else if (needsReceipt)
                    return false;

                lock (_gate)
                {
                    if (won)
                        EnqueueAuctionPayoutLocked(payout);

                    lot.Settled = true;
                    RemovePendingAuctionDebitLocked(lot);
                    if (_raidsByWireId.TryGetValue(payout.WireRaidId, out var raidAfter)
                        && raidAfter.Auction is { Closed: false } auctionAfter && ReferenceEquals(auctionAfter, auction)
                        && ReferenceEquals(auctionAfter.CurrentLot, lot))
                    {
                        members = raidAfter.Members.ToArray();
                        long nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
                        bool lastLot = payout.LotIndex + 1 >= auctionAfter.Lots.Count;
                        if (lot.AdvanceImmediately || lastLot || _options.AuctionBreakSeconds == 0)
                        {
                            nextStart = AdvanceAuctionLotLocked(auctionAfter, nowMs);
                            closePresentation = auctionAfter.Closed && auctionAfter.UsesEndingPresentation;
                        }
                        else
                        {
                            auctionAfter.InBreak = true;
                            auctionAfter.SetDueAfterSeconds(nowMs, _options.AuctionBreakSeconds);
                            breakPresentation = auctionAfter.UsesEndingPresentation;
                        }
                    }
                }
            }
            finally
            {
                lock (_gate)
                {
                    if (lot.PendingDebit is { AwaitingReceipt: false })
                        RemovePendingAuctionDebitLocked(lot);
                    lot.Settling = false;
                }
            }

            var recipients = CaptureAuctionRecipients(context, auction, members);
            bool BuyerStillSelected() => debitContext?.Session.Snapshot is { Active: true } current
                && debitOwner is not null && debitOwner.Matches(current.Get<LocalAccountSnapshot>(), current.Get<LocalChannelState>());
            if (rejectedBuyer is not null)
            {
                await TryPublishAuctionFrameAsync(rejectedBuyer, LocalServerNoticePackets.Opcode,
                    rejectedBuyer.Session == context.Session ? sequence : (ushort)0,
                    LocalServerNoticePackets.Announcement("持有金币不足，本件拍品自动流拍。"),
                    acknowledgement: false, CancellationToken.None, BuyerStillSelected);
            }

            // 扣款和奖品登记均完成后才组装、发送背包投影。末件会取消定时器，
            // 此时该定时器令牌不能再取消已提交结标的通知或奖励投递。
            if (debitedAssets is not null && debitContext is not null)
            {
                try
                {
                    await TryPublishAuctionFrameAsync(debitContext, 13,
                        debitContext.Session == context.Session ? sequence : (ushort)0,
                        Client110DungeonModule.BuildBagN13(debitedAssets), acknowledgement: false, CancellationToken.None, BuyerStillSelected);
                }
                catch (Exception error)
                {
                    await RecordAuctionDiagnosticAsync(debitContext, "Client110BakalAuctionNotificationFailed", $"opcode=13; {error.Message}");
                }
            }

            byte[] settleAck = Client110BakalRaidPackets.Ack1901BidAccepted(new LocalRaidBiddingBidView(
                won ? payout.WinnerUid : (ushort)0,
                won ? TruncateBiddingName(payout.WinnerNameBytes) : [],
                checked((byte)payout.LotIndex),
                RawA: 0,
                RawB: 0,
                Price: won ? payout.Price : 0u,
                Outcome: won ? (byte)1 : (byte)2));

            await PublishAuctionFrameAsync(context, recipients, Client110BakalRaidPackets.BiddingBidOpcode,
                sequence, settleAck, acknowledgement: true, CancellationToken.None);
            if (breakPresentation)
                await PublishAuctionFrameAsync(context, recipients, Client110BakalRaidPackets.StateNoticeOpcode,
                    sequence, Client110BakalRaidPackets.State(RaidStateAuctionBreak, 0), acknowledgement: false, CancellationToken.None);

            if (closePresentation)
            {
                // 此时扣款和奖励权益已经登记，末件收尾无需等待邮件投递。
                await PublishAuctionFrameAsync(context, recipients, Client110BakalRaidPackets.BiddingStartNoticeOpcode,
                    sequence, nextStart!, acknowledgement: false, CancellationToken.None);
                await PublishAuctionFrameAsync(context, recipients, Client110BakalRaidPackets.StateNoticeOpcode,
                    sequence, Client110BakalRaidPackets.State(RaidStateAuctionFinished, 0), acknowledgement: false, CancellationToken.None);
                await PublishAuctionFrameAsync(context, recipients, Client110BakalRaidPackets.StateNoticeOpcode,
                    sequence, Client110BakalRaidPackets.State(RaidStateCleared, 0), acknowledgement: false, CancellationToken.None);
            }

            if (nextStart is not null && !closePresentation)
            {
                if (auction.UsesEndingPresentation)
                    await PublishAuctionFrameAsync(context, recipients, Client110BakalRaidPackets.StateNoticeOpcode,
                        sequence, Client110BakalRaidPackets.State(RaidStateAuctionBid, 0), acknowledgement: false, CancellationToken.None);
                await PublishAuctionFrameAsync(context, recipients, Client110BakalRaidPackets.BiddingStartNoticeOpcode,
                    sequence, nextStart, acknowledgement: false, CancellationToken.None);
            }

            if (won)
            {
                var mailTasks = new List<Task>(members.Length);
                foreach (var member in members)
                {
                    var peer = ResolveOnlineMemberContext(context, member.SessionId);
                    if (peer is not null && peer.Session.Snapshot.Active)
                    {
                        ushort peerSeq = peer.Session == context.Session ? sequence : (ushort)0;
                        mailTasks.Add(FlushQueuedRewardsIfReadyAsync(peer, peerSeq, CancellationToken.None).AsTask());
                    }
                }
                if (mailTasks.Count == 1)
                    await mailTasks[0];
                else if (mailTasks.Count > 1)
                    await Task.WhenAll(mailTasks);
            }
            return true;
        }

        private void EnqueueAuctionPayoutLocked(BakalAuctionPayout payout)
        {
            EnqueueRewardLocked(payout.WinnerAccount, payout.WinnerUid, new Client110LegionRewardGrant(
                DeliveryKey: payout.DeliveryKey,
                ContentCode: "bakal_raid_auction",
                MailSender: "巴卡尔攻坚战竞拍",
                MailTitle: "巴卡尔攻坚战竞拍得标物品",
                MailBody: $"恭喜竞拍得标第 {payout.LotIndex + 1} 件拍品（成交价 {payout.Price} 金币），请查收拍品。",
                Items: [(payout.TemplateId, payout.Count)]));

            if (payout.DividendRecipients.Length == 0)
                return;

            // 成交金币平分给除中标者外的已冻结权益成员。
            uint share = payout.Price / (uint)payout.DividendRecipients.Length;
            if (share == 0)
                return;

            foreach (var recipient in payout.DividendRecipients)
            {
                EnqueueRewardLocked(recipient.Account, recipient.CharacterId, new Client110LegionRewardGrant(
                    DeliveryKey: $"bakal-raid:{payout.WireRaidId}:{payout.RaidStartedAt}:auction-div:{payout.LotIndex}:{recipient.CharacterId}",
                    ContentCode: "bakal_raid_auction_dividend",
                    MailSender: "巴卡尔攻坚战竞拍",
                    MailTitle: "巴卡尔攻坚战竞拍分红",
                    MailBody: $"第 {payout.LotIndex + 1} 件拍品以 {payout.Price} 金币成交，请查收您的竞拍分红。",
                    Items: [],
                    Gold: share));
            }
        }

        private bool TryReserveAuctionDebitLocked(BakalAuctionState auction, BakalAuctionLot lot, BakalAuctionPayout payout)
        {
            if (lot.PendingDebit is not null || _pendingAuctionDebitCount >= MaxPendingAuctionDebits)
                return false;

            var pending = new BakalPendingAuctionDebit(auction, lot, payout);
            if (!_pendingAuctionDebits.TryGetValue(payout.Buyer, out var entries))
                _pendingAuctionDebits.Add(payout.Buyer, entries = []);
            entries.Add(pending);
            lot.PendingDebit = pending;
            _pendingAuctionDebitCount++;
            return true;
        }

        private void RemovePendingAuctionDebitLocked(BakalAuctionLot lot)
        {
            if (lot.PendingDebit is not { } pending)
                return;

            lot.PendingDebit = null;
            var entries = _pendingAuctionDebits[pending.Payout.Buyer];
            entries.Remove(pending);
            _pendingAuctionDebitCount--;
            if (entries.Count == 0)
                _pendingAuctionDebits.Remove(pending.Payout.Buyer);
        }

        private void FreezeAuctionDividendsLocked(BakalRaidInstance raid, BakalAuctionLot lot, long nowSec)
        {
            lot.DividendRecipients ??= lot.HighestBidderUid == 0 ? [] : raid.GetRewardParticipants(nowSec)
                .Where(m => (m.Account, m.CharacterId) != (lot.HighestBidderAccount, lot.HighestBidderUid) && IsRewardEligible(m))
                .Select(m => (m.Account, m.CharacterId))
                .ToArray();
        }

        private static async ValueTask<bool?> TryReadAuctionDebitReceiptAsync(
            RouteContext buyerContext, string deliveryKey, LocalCommerceOwnerScope scope, CancellationToken token)
        {
            try
            {
                var result = await buyerContext.Session.SubmitAsync(new LocalGoldDebitReceiptQuery(deliveryKey, scope),
                    token);
                return (result.Outcome as LocalGoldDebitReceiptOutcome)?.Found;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception error)
            {
                await RecordAuctionDiagnosticAsync(buyerContext, "Client110BakalAuctionDebitReceiptReadFailed",
                    $"{deliveryKey}; {error.Message}");
                return null;
            }
        }

        private static async ValueTask<(bool Debited, LocalAssetsSnapshot? Assets)> TryDebitBuyerGoldAsync(
            RouteContext buyerContext, LocalGoldDebitCommand command)
        {
            try
            {
                var res = await buyerContext.Session.SubmitAsync(command, CancellationToken.None);
                if (res.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.GoldDebited, Assets: { } updatedAssets })
                {
                    return (true, updatedAssets);
                }
                if (res.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.PersistenceFailure } failure)
                    throw new IOException($"Bakal auction debit storage failure: {failure.Reason}");
                return (false, null);
            }
            catch (NotSupportedException) when (buyerContext.Session.UncertainCommit is null)
            {
                return (false, null);
            }
            catch (OperationCanceledException) when (!buyerContext.Session.Snapshot.Active && buyerContext.Session.UncertainCommit is null)
            {
                // 已知未提交且会话关闭：正常流拍。未知 COMMIT 必须继续传播原异常。
                return (false, null);
            }
        }

        private static LocalCommerceOwnerScope? AuctionOwner(RouteContext peer, BakalMemberRecord member)
        {
            var snapshot = peer.Session.Snapshot;
            if (!snapshot.Active || peer.Session.Id != member.SessionId
                || snapshot.Get<LocalAccountSnapshot>() is not { Selected: { } selected, Phase: not LocalEntryPhase.Exited } account
                || account.OwnerGuid != member.SessionId || account.Account != member.Account || selected.Id != member.CharacterId)
                return null;
            return new(account.Account, account.OwnerGuid, account.Epoch, selected.Id,
                snapshot.Get<LocalChannelState>()?.SelectionGeneration ?? 0);
        }

        // Resolve all peers before the first send can wait. A reused connection or raid ID
        // must not inherit the previous selection's bid, result or next-lot notices.
        private List<(RouteContext Peer, Func<bool> Current)> CaptureAuctionRecipients(
            RouteContext context, BakalAuctionState auction, BakalMemberRecord[] members)
        {
            var recipients = new List<(RouteContext, Func<bool>)>(members.Length);
            foreach (var member in members)
            {
                var peer = member.SessionId == context.Session.Id ? context : context.OnlinePeer(member.SessionId);
                if (peer is null || AuctionOwner(peer, member) is not { } owner)
                    continue;

                bool Current()
                {
                    var snapshot = peer.Session.Snapshot;
                    if (!snapshot.Active || !owner.Matches(snapshot.Get<LocalAccountSnapshot>(), snapshot.Get<LocalChannelState>()))
                        return false;
                    lock (_gate)
                        return TryFindSessionRaidLocked(member.SessionId, out var raid)
                            && ReferenceEquals(raid.Auction, auction)
                            && ReferenceEquals(raid.FindMember(member.SessionId), member)
                            && !raid.PendingEndingAuctionSessions.Contains(member.SessionId);
                }
                if (Current())
                    recipients.Add((peer, Current));
            }
            return recipients;
        }

        private static async ValueTask PublishAuctionFrameAsync(
            RouteContext context, List<(RouteContext Peer, Func<bool> Current)> recipients, ushort opcode,
            ushort sequence, byte[] body, bool acknowledgement, CancellationToken token)
        {
            foreach (var (peer, current) in recipients)
                await TryPublishAuctionFrameAsync(peer, opcode, peer.Session.Id == context.Session.Id ? sequence : (ushort)0,
                    body, acknowledgement, token, current);
        }

        private static async ValueTask TryPublishAuctionFrameAsync(
            RouteContext recipient, ushort opcode, ushort sequence, byte[] body, bool acknowledgement, CancellationToken token,
            Func<bool> current)
        {
            if (!current())
                return;
            byte[] frame = acknowledgement ? EncodeAck(opcode, sequence, body) : EncodeNotice(opcode, sequence, body);
            try
            {
                // The request sequence is already encoded. The bidder's own ACK and
                // settlement frames need the same pre-write guard as peer broadcasts.
                if (recipient.TrySendBatch is { } enqueue)
                {
                    if (!enqueue([frame], current))
                        await RecordAuctionDiagnosticAsync(recipient, "Client110BakalAuctionNotificationFailed", $"opcode={opcode}; queue-rejected");
                }
                else
                {
                    await recipient.SendAsync(frame, token);
                }
            }
            catch (Exception error)
            {
                // 每位成员独立投递，已改变的竞拍状态不能依赖某个连接存活。
                await RecordAuctionDiagnosticAsync(recipient, "Client110BakalAuctionNotificationFailed", $"opcode={opcode}; {error.Message}");
            }
        }

        private static async ValueTask RecordAuctionDiagnosticAsync(RouteContext context, string kind, string detail)
        {
            try { await context.RecordResultAsync(kind, detail); }
            catch { /* 诊断失败不能改写已提交的扣款或奖励状态。 */ }
        }

        private void StartAuctionTimerLoop(uint wireRaidId, RouteContext initiatorContext)
        {
            if (!_options.EnableAuctionTimer)
                return;

            CancellationTokenSource cts;
            CancellationToken ct;
            lock (_gate)
            {
                if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid)
                    || raid.Members.Count == 0
                    || raid.Auction is not { Closed: false, TimerCts: null } auction)
                {
                    return;
                }
                cts = new CancellationTokenSource();
                ct = cts.Token;
                auction.TimerCts = cts;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(200), _clock, ct).ConfigureAwait(false);

                        RouteContext? activeAnchor = null;
                        BakalRaidInstance? timerRaid = null;
                        BakalAuctionState? timerAuction = null;
                        bool keepRunning = false;
                        lock (_gate)
                        {
                            if (_raidsByWireId.TryGetValue(wireRaidId, out var raid)
                                && raid.Auction is { Closed: false } auction
                                && ReferenceEquals(auction.TimerCts, cts))
                            {
                                keepRunning = true;
                                timerRaid = raid;
                                timerAuction = auction;
                                foreach (var m in raid.Members)
                                {
                                    var peer = m.SessionId == initiatorContext.Session.Id
                                        ? initiatorContext
                                        : initiatorContext.OnlinePeer(m.SessionId);
                                    if (peer is not null && peer.Session.Snapshot.Active)
                                    {
                                        activeAnchor = peer;
                                        break;
                                    }
                                }
                            }
                        }

                        if (!keepRunning || activeAnchor is null)
                            break;

                        try
                        {
                            await AdvanceAuctionTimerCoreAsync(activeAnchor, sequence: 0, ct, timerRaid, timerAuction).ConfigureAwait(false);
                        }
                        catch (Exception error) when (!ct.IsCancellationRequested)
                        {
                            await RecordAuctionDiagnosticAsync(activeAnchor, "Client110BakalAuctionSettlementFailed", error.ToString());
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // 竞拍正常结束或团解散时取消
                }
                catch
                {
                    // 后台竞拍定时器绝不拖垮主服进程
                }
                finally
                {
                    lock (_gate)
                    {
                        if (_raidsByWireId.TryGetValue(wireRaidId, out var raid)
                            && raid.Auction is { } auction
                            && ReferenceEquals(auction.TimerCts, cts))
                        {
                            auction.StopTimer();
                        }
                    }
                }
            }, CancellationToken.None);
        }

        // ---------------------------------------------------------------------
        // 内部联动回调
        // ---------------------------------------------------------------------


        private List<(ushort Opcode, byte[] Body)> BuildPrepareStartNoticesLocked(BakalRaidInstance raid, uint countdownSeconds)
        {
            // 原生 DNF.exe 0x11fc2be / 0x11ff7a0 / 0x39a5c80 实证：
            // 1) 倒计时期间先下发 N2309(flag=1) 置 [raidMgr+0x3f0]=1，抑制 BakalRaidManager::UpdateUI 提前弹出 0xc5 攻坚详情面板；
            // 2) 不在倒计时第 0 秒发 N574(1)/N578(1)（N574=1 会直接触发 0x11ffde2 打开 0xc5）；
            // 3) 先下发 N584(key=1, countdown) 写入倒计时时长，再下发 N581 启动 3 秒倒计时横幅。
            return
            [
                (Client110BakalRaidPackets.RaidFlag3F0NoticeOpcode, Client110BakalRaidPackets.RaidFlag3F0N2309(1)),
                (Client110BakalRaidPackets.RemainingNoticeOpcode, Client110BakalRaidPackets.Remaining(1, countdownSeconds)),
                (Client110BakalRaidPackets.PrepareNoticeOpcode, Client110BakalRaidPackets.Prepare())
            ];
        }

        private List<(ushort Opcode, byte[] Body)> BuildCombatActivatedNoticesLocked(BakalRaidInstance raid, RouteContext? reference = null)
        {
            uint remaining = ComputeRemainingSeconds(raid);
            var list = new List<(ushort Opcode, byte[] Body)>
            {
                // 倒计时结束：先下发 N2309(flag=0) 置 [raidMgr+0x3f0]=2 开放巴卡尔战况 UI，再切 State=2 下发大地图全量快照。
                (Client110BakalRaidPackets.RaidFlag3F0NoticeOpcode, Client110BakalRaidPackets.RaidFlag3F0N2309(0)),
                (Client110BakalRaidPackets.RaidChangedNoticeOpcode, Client110BakalRaidPackets.RaidChanged110Metadata(BuildMetadata110(raid))),
                (Client110BakalRaidPackets.StateNoticeOpcode, Client110BakalRaidPackets.State(RaidStateRunning, 0)),
                (Client110BakalRaidPackets.RemainingNoticeOpcode, Client110BakalRaidPackets.Remaining(0, remaining)),
                (Client110BakalRaidPackets.DungeonStatesNoticeOpcode, BuildDungeonStatesN572(raid)),
                (Client110BakalRaidPackets.SymbolsNoticeOpcode, BuildFullSymbolsN570Locked(raid)),
                (Client110BakalRaidPackets.PartyInfoNoticeOpcode, BuildPartyInfoN2293(raid)),
                (Client110BakalRaidPackets.MonsterInfoNoticeOpcode, BuildAllMonstersN2294(raid)),
                (Client110BakalRaidPackets.ConsumableAndBuffSyncNoticeOpcode, BuildConsumableSyncN2296(raid, Client110BakalRaidPackets.BuffIdNone, 1)),
                (Client110BakalRaidPackets.PotionLimitNoticeOpcode, Client110BakalRaidPackets.BakalRemainingPotionCountN2299(_options.MaxPotionCount)),
                (Client110BakalRaidPackets.CostInfoNoticeOpcode, BuildCostNoticeBodyLocked(raid, reference))
            };
            AppendInitialTimersN583Locked(raid, list);
            return list;
        }

        private List<(ushort Opcode, byte[] Body)> BuildStartNoticesLocked(BakalRaidInstance raid, RouteContext? reference = null)
        {
            uint remaining = ComputeRemainingSeconds(raid);
            var list = new List<(ushort Opcode, byte[] Body)>
            {
                (Client110BakalRaidPackets.RaidFlag3F0NoticeOpcode, Client110BakalRaidPackets.RaidFlag3F0N2309(0)),
                (Client110BakalRaidPackets.RaidChangedNoticeOpcode, Client110BakalRaidPackets.RaidChanged110Metadata(BuildMetadata110(raid))),
                (Client110BakalRaidPackets.StateNoticeOpcode, Client110BakalRaidPackets.State(RaidStateRunning, 0)),
                (Client110BakalRaidPackets.PrepareNoticeOpcode, Client110BakalRaidPackets.Prepare()),
                (Client110BakalRaidPackets.RemainingNoticeOpcode, Client110BakalRaidPackets.Remaining(0, remaining)),
                (Client110BakalRaidPackets.DungeonStatesNoticeOpcode, BuildDungeonStatesN572(raid)),
                (Client110BakalRaidPackets.SymbolsNoticeOpcode, BuildFullSymbolsN570Locked(raid)),
                (Client110BakalRaidPackets.PartyInfoNoticeOpcode, BuildPartyInfoN2293(raid)),
                (Client110BakalRaidPackets.MonsterInfoNoticeOpcode, BuildAllMonstersN2294(raid)),
                (Client110BakalRaidPackets.ConsumableAndBuffSyncNoticeOpcode, BuildConsumableSyncN2296(raid, Client110BakalRaidPackets.BuffIdNone, 1)),
                (Client110BakalRaidPackets.PotionLimitNoticeOpcode, Client110BakalRaidPackets.BakalRemainingPotionCountN2299(_options.MaxPotionCount)),
                (Client110BakalRaidPackets.CostInfoNoticeOpcode, BuildCostNoticeBodyLocked(raid, reference))
            };
            AppendInitialTimersN583Locked(raid, list);
            return list;
        }

        private List<(ushort Opcode, byte[] Body)> BuildActiveSnapshotNoticesLocked(
            BakalRaidInstance raid,
            Guid? viewerSessionId = null,
            RouteContext? reference = null)
        {
            var list = new List<(ushort Opcode, byte[] Body)>
            {
                (Client110BakalRaidPackets.RaidChangedNoticeOpcode, Client110BakalRaidPackets.RaidChanged110Created(BuildMetadata110(raid), BuildMembers110(raid)))
            };
            if (raid.StateRaw == RaidStateRunning)
                list.Add((Client110BakalRaidPackets.RaidFlag3F0NoticeOpcode, Client110BakalRaidPackets.RaidFlag3F0N2309(0)));
            // N574 closes the native movie. Do not replay it while the team film is active.
            if (raid.CardCompletion is not { MovieEnded: false })
                list.Add((Client110BakalRaidPackets.StateNoticeOpcode, Client110BakalRaidPackets.State(raid.StateRaw, 0)));
            if (raid.StateRaw == RaidStateRunning)
            {
                uint remainingPotions = viewerSessionId is Guid vid && raid.FindMember(vid) is { } viewer
                    ? viewer.RemainingPotionCount
                    : _options.MaxPotionCount;
                list.Add((Client110BakalRaidPackets.RemainingNoticeOpcode, Client110BakalRaidPackets.Remaining(0, ComputeRemainingSeconds(raid))));
                list.Add((Client110BakalRaidPackets.DungeonStatesNoticeOpcode, BuildDungeonStatesN572(raid)));
                list.Add((Client110BakalRaidPackets.ParticipationNoticeOpcode, BuildParticipationN571(raid)));
                if (raid.Symbols.Count > 0)
                    list.Add((Client110BakalRaidPackets.SymbolsNoticeOpcode, BuildSymbolsN570(raid)));
                list.Add((Client110BakalRaidPackets.PartyInfoNoticeOpcode, BuildPartyInfoN2293(raid)));
                list.Add((Client110BakalRaidPackets.MonsterInfoNoticeOpcode, BuildAllMonstersN2294(raid)));
                list.Add((Client110BakalRaidPackets.ConsumableAndBuffSyncNoticeOpcode,
                    BuildConsumableSyncN2296(raid, Client110BakalRaidPackets.BuffIdNone, 0u)));
                list.Add((Client110BakalRaidPackets.PotionLimitNoticeOpcode, Client110BakalRaidPackets.BakalRemainingPotionCountN2299(remainingPotions)));
                AppendInitialTimersN583Locked(raid, list);
            }
            list.Add((Client110BakalRaidPackets.CostInfoNoticeOpcode, BuildCostNoticeBodyLocked(raid, reference)));
            return list;
        }

        private void CompleteRaidAndOpenAuctionLocked(
            BakalRaidInstance raid,
            List<(ushort Opcode, byte[] Body)> outbound,
            bool waitForEndingMovie = false)
        {
            raid.StopWaveLoop();
            raid.ChargedTicketMembers.Clear();
            ClearAllRetreatPenaltiesLocked(raid);
            raid.StateRaw = RaidStateCleared;
            long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
            uint clearSeconds = (uint)Math.Clamp(nowSec - raid.StartedAtUnixSec, 1, _options.RaidDurationSeconds);
            var completion = waitForEndingMovie && _options.EventDrivenEndingEnabled
                ? new BakalCardCompletion { ClearSeconds = clearSeconds }
                : null;
            raid.CardCompletion = completion;

            if (raid.Members.Count > 0)
            {
                outbound.Add((Client110BakalRaidPackets.RaidChangedNoticeOpcode,
                    Client110BakalRaidPackets.RaidChanged110Metadata(BuildMetadata110(raid))));
            }
            if (completion is null)
                outbound.Add((Client110BakalRaidPackets.StateNoticeOpcode,
                    Client110BakalRaidPackets.State(RaidStateCleared, 0)));

            // N2308: 1296B 巴卡尔战报结算汇总（刷新 0xc5 战报 UI）
            byte[] combatReportN2308 = BuildCombatReportN2308(raid);
            outbound.Add((Client110BakalRaidPackets.CombatReportResultNoticeOpcode, combatReportN2308));

            // N588: 严格 10B 攻坚通关结果；DNF.exe 0x1439aadcc 实证：巴卡尔 RaidType==8 在 resultKind=0 时
            // 必须传 phaseIndexRaw=0 才会同时播放 m_win_text.ani 横幅与 Video/movie/MachineRevolution/MachineRevolution_01.avi 结尾动画
            // （phaseIndexRaw=1 仅播 m2_win_text.ani 而跳过通关影片）。
            byte[] resultN588 = Client110BakalRaidPackets.Result110(
                LocalRaidStagePackets.ResultSuccess,
                phaseIndexRaw: 0,
                clearSeconds: clearSeconds);
            outbound.Add((Client110BakalRaidPackets.ResultNoticeOpcode, resultN588));

            // N587: 110CN 每张奖励卡 37B (16B + 21B)，使用真实巴卡尔奖励池
            var rewardParticipants = raid.GetRewardParticipants(nowSec);
            var (deliveryPlayers, partyPlayers, squadPlayers, rules) = BuildRewardPlayers(raid, rewardParticipants);
            byte[] partyCardsN587 = Client110BakalRaidPackets.RewardCards110(LocalRaidStagePackets.PartyCardRewardKind, partyPlayers);
            byte[] squadCardsN587 = Client110BakalRaidPackets.RewardCards110(BakalSquadCardRewardKind, squadPlayers);
            if (completion is not null)
            {
                // State 3 starts the registered success banner once. The client's
                // AVI state machine waits for the banner to finish before starting.
                completion.MovieNotices =
                [
                    .. outbound,
                    (Client110BakalRaidPackets.StateNoticeOpcode, Client110BakalRaidPackets.State(RaidStateMoviePresentation, 0))
                ];
                completion.CardNotices = [partyCardsN587, squadCardsN587];
                if (rewardParticipants.Any(IsRewardEligible))
                    completion.PreparedAuction = BuildBakalAuction(raid);
            }
            else
            {
                outbound.Add((Client110BakalRaidPackets.RewardCardsNoticeOpcode, partyCardsN587));
                outbound.Add((Client110BakalRaidPackets.RewardCardsNoticeOpcode, squadCardsN587));
                raid.CachedClearResultReplayNotices =
                [
                    (Client110BakalRaidPackets.CombatReportResultNoticeOpcode, combatReportN2308),
                    (Client110BakalRaidPackets.ResultNoticeOpcode, resultN588),
                    (Client110BakalRaidPackets.RewardCardsNoticeOpcode, partyCardsN587),
                    (Client110BakalRaidPackets.RewardCardsNoticeOpcode, squadCardsN587)
                ];
            }

            // Compute the rewards with the cards so the eventual grant uses the same items and delivery key.
            for (int i = 0; i < rewardParticipants.Length; i++)
            {
                var member = rewardParticipants[i];
                completion?.PendingSessions.Add(member.SessionId);
                if (!IsRewardEligible(member) || deliveryPlayers[i].Cards.Count == 0)
                    continue;
                if (!TryConsumeBakalWeeklyRewardLocked(member.Account, member.CharacterId))
                    continue;
                var items = deliveryPlayers[i].Cards
                    .Where(c => c.ItemId != 0 && c.Count != 0)
                    .Select(c => (c.ItemId, (uint)c.Count))
                    .ToImmutableArray();
                if (items.IsDefaultOrEmpty)
                    continue;
                string deliveryKey = $"bakal-raid:{raid.WireRaidId}:{raid.StartedAtUnixSec}:flip:{member.CharacterId}";
                if (completion is not null && !_enqueuedDeliveryKeys.Contains(deliveryKey))
                    _pendingFlipRewardPresentations.Add(deliveryKey,
                        new(raid, completion, (member.Account, member.CharacterId)));
                EnqueueRewardLocked(member.Account, member.CharacterId, new Client110LegionRewardGrant(
                    DeliveryKey: deliveryKey,
                    ContentCode: "bakal_raid_flip",
                    MailSender: "机械崛起：巴卡尔攻坚战",
                    MailTitle: raid.IsHard ? "巴卡尔攻坚战（困难）通关翻牌奖励" : "巴卡尔攻坚战通关翻牌奖励",
                    MailBody: "已成功讨伐暴龙王巴卡尔，请查收通关翻牌奖励。",
                    Items: items) { FlipRules = rules[i] });
            }

            if (completion is null)
                AppendAuctionOpeningNoticesLocked(raid, outbound, waitForEndingMovie, _options.AuctionInitialGraceSeconds);
        }

        private void AppendAuctionOpeningNoticesLocked(
            BakalRaidInstance raid, List<(ushort Opcode, byte[] Body)> outbound, bool waitForEndingMovie, uint graceSeconds)
        {
            var completion = raid.CardCompletion;
            var auction = completion?.PreparedAuction ?? BuildBakalAuction(raid);
            auction.UsesEndingPresentation = completion is not null;

            const uint endingMovieSeconds = 41; // Legacy path includes the native film in the initial grace.
            auction.SetDueAfterSeconds(
                _clock.GetUtcNow().ToUnixTimeMilliseconds(),
                checked((waitForEndingMovie ? endingMovieSeconds : Math.Max(1u, _options.AuctionBidSeconds)) + graceSeconds));
            auction.CurrentLotIndex = waitForEndingMovie ? -1 : 0;
            auction.InBreak = waitForEndingMovie;
            raid.Auction = auction;
            if (completion is null)
                outbound.Add((Client110BakalRaidPackets.BiddingItemsNoticeOpcode,
                    Client110BakalRaidPackets.BiddingItems110(auction.WireItems)));
            outbound.Add((Client110BakalRaidPackets.BiddingJoinStateNoticeOpcode,
                Client110BakalRaidPackets.BiddingJoinState(
                    raid.Members.Select(m => new LocalRaidBiddingJoinView(m.CharacterId, Eligible: IsRewardEligible(m))).ToArray())));

            if (auction.UsesEndingPresentation)
                outbound.Add((Client110BakalRaidPackets.StateNoticeOpcode, Client110BakalRaidPackets.State(RaidStateAuctionPresentation, 0)));

            if (auction.CurrentLot is { } first)
            {
                if (auction.UsesEndingPresentation)
                    outbound.Add((Client110BakalRaidPackets.StateNoticeOpcode, Client110BakalRaidPackets.State(RaidStateAuctionBid, 0)));
                outbound.Add((Client110BakalRaidPackets.BiddingStartNoticeOpcode,
                    Client110BakalRaidPackets.BiddingStart(new LocalRaidBiddingStartView(first.TemplateId, 0, first.StartPrice))));
            }
        }

        private void AppendAbortedByVoteNoticesLocked(BakalRaidInstance raid, List<(ushort Opcode, byte[] Body)> outbound)
        {
            raid.StopWaveLoop();
            raid.StateRaw = RaidStateRecruiting;
            raid.DisconnectedSlots.Clear();
            raid.PalaceEnteredOnce = false;
            if (raid.ChargedTicketMembers.Count > 0)
            {
                foreach (var (account, charId, ticketId) in raid.ChargedTicketMembers)
                {
                    if (ticketId == 0)
                        continue;
                    EnqueueRewardLocked(account, charId, new Client110LegionRewardGrant(
                        DeliveryKey: $"bakal:retry-ticket:{raid.WireRaidId}:{raid.AdmissionId:N}:{charId}",
                        ContentCode: "bakal-retry-ticket",
                        MailSender: "联合军司令伊列娜",
                        MailTitle: "巴卡尔攻坚战重试入场券返还",
                        MailBody: "本次巴卡尔攻坚战未能通关，现已返还您的入场道具「不灭之火花意志」。",
                        Gold: 0,
                        Items: [(ticketId, 1u)]));
                }
                raid.ChargedTicketMembers.Clear();
            }
            foreach (var m in raid.Members)
            {
                m.ClearedDungeonCount = 0;
                m.PalaceRetryAvailableUnixSec = 0;
            }
            foreach (var p in raid.Parties)
            {
                p.ActiveDungeonId = 0;
                p.CurrentLocation = Client110BakalRaidPackets.MainBaseLocationId;
                p.PalaceEnteredUnixSec = 0;
            }
            if (raid.Members.Count == 0)
                return;

            long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
            uint elapsed = (uint)Math.Clamp(nowSec - raid.StartedAtUnixSec, 1, _options.RaidDurationSeconds);
            outbound.Add((Client110BakalRaidPackets.ResultNoticeOpcode,
                Client110BakalRaidPackets.Result110(LocalRaidStagePackets.ResultFailure, phaseIndexRaw: 1, clearSeconds: elapsed)));
            outbound.Add((Client110BakalRaidPackets.StateNoticeOpcode,
                Client110BakalRaidPackets.State(RaidStateRecruiting, 0)));
            outbound.Add((Client110BakalRaidPackets.RaidChangedNoticeOpcode,
                Client110BakalRaidPackets.RaidChanged110Metadata(BuildMetadata110(raid))));
            outbound.Add((Client110BakalRaidPackets.RaidChangedNoticeOpcode,
                Client110BakalRaidPackets.RaidChanged110Members(raid.WireRaidId, BuildMembers110(raid))));
        }

        private const uint ItemBakalSeal = 10336284u;              // 爆龙王印章
        private const uint ItemBurningBakalSeal = 10336285u;       // 燃烧的爆龙王印章
        private const uint ItemBakalValorTrace = 10336319u;        // 勇者光迹 - 机械崛起
        private const uint ItemBeryl = 10327283u;                  // 金绿柱石
        private const uint ItemMistCore = 10345004u;               // 雾核
        private const uint ItemConcentratedMistCore = 10345005u;   // 浓缩雾核
        private const uint ItemEpicSoul = 10158124u;               // 史诗灵魂
        private const uint ItemDragonFlame = 10337789u;            // 龙之业火
        private const uint ItemWarpedCube = 10336286u;             // 扭曲的次元晶体
        private const uint ItemDragonFlameCube = 10340761u;        // 扭曲的次元晶体 - 龙焰

        /// <summary>
        /// 按真实 PVF bakal.etc 权重抽取巴卡尔攻坚战翻牌装备（稀有贴膜与紫金牌概率 ×3）：
        /// - 个人牌必出 4~8 件 105 史诗（4件 30.75% / 5件 25% / 6件 20% / 7件 16% / 8件 8.25%）；
        /// - 攻坚牌 15%（原版 5%×3）追加 1 件巴卡尔融合防具贴膜；
        /// - 攻坚牌 1.5%（原版 0.5%×3）追加 1 件紫金/惊喜自定义史诗。
        /// </summary>
        internal static (ImmutableArray<uint> PersonalEpics, uint FusionEquipId, uint SurpriseCustomEpicId) RollBakalRaidEquipments(
            Client110LegionEquipmentRewardPool pool,
            bool isHard,
            string seedKey)
        {
            int step = 0;
            uint countRoll = Client110LegionPreBakalModule.DeterministicDraw(seedKey, step++, 10_000u);
            int epicCount = countRoll switch
            {
                < 3_075u => 4,
                < 5_575u => 5,
                < 7_575u => 6,
                < 9_175u => 7,
                _ => 8
            };

            uint customShare = isHard ? 4_500u : 3_500u;
            var epics = ImmutableArray.CreateBuilder<uint>(epicCount);
            for (int i = 0; i < epicCount; i++)
            {
                bool useCustom = !pool.CustomEpics.IsDefaultOrEmpty
                    && (pool.FixedEpics.IsDefaultOrEmpty || Client110LegionPreBakalModule.DeterministicDraw(seedKey, step++, 10_000u) < customShare);
                var source = useCustom ? pool.CustomEpics : pool.FixedEpics;
                if (!source.IsDefaultOrEmpty)
                    epics.Add(source[(int)Client110LegionPreBakalModule.DeterministicDraw(seedKey, step++, (uint)source.Length)]);
            }

            uint fusionId = 0u;
            if (!pool.BakalFusions.IsDefaultOrEmpty
                && Client110LegionPreBakalModule.DeterministicDraw(seedKey, step++, 10_000u) < 1_500u)
            {
                fusionId = pool.BakalFusions[(int)Client110LegionPreBakalModule.DeterministicDraw(seedKey, step++, (uint)pool.BakalFusions.Length)];
            }

            uint surpriseId = 0u;
            var surpriseSource = !pool.CustomEpics.IsDefaultOrEmpty ? pool.CustomEpics : pool.FixedEpics;
            if (!surpriseSource.IsDefaultOrEmpty
                && Client110LegionPreBakalModule.DeterministicDraw(seedKey, step++, 10_000u) < 150u)
            {
                surpriseId = surpriseSource[(int)Client110LegionPreBakalModule.DeterministicDraw(seedKey, step++, (uint)surpriseSource.Length)];
            }

            return (epics.ToImmutable(), fusionId, surpriseId);
        }

        private const byte BakalSquadCardRewardKind = 3;

        private (Client110RaidRewardPlayerView[] Delivery, Client110RaidRewardPlayerView[] Party,
            Client110RaidRewardPlayerView[] Squad, ImmutableArray<LocalClient110OptionLevelRule?>[] Rules) BuildRewardPlayers(BakalRaidInstance raid, BakalMemberRecord[] participants)
        {
            uint primaryMat = _rewardPool[0];
            uint burningMat = _rewardPool[Math.Min(1, _rewardPool.Length - 1)];
            uint dragonFlameMat = _rewardPool[^1];

            var rules = new ImmutableArray<LocalClient110OptionLevelRule?>[participants.Length];
            var delivery = new Client110RaidRewardPlayerView[participants.Length];
            var party = new Client110RaidRewardPlayerView[participants.Length];
            var squad = new Client110RaidRewardPlayerView[participants.Length];
            for (int i = 0; i < participants.Length; i++)
            {
                var member = participants[i];
                bool eligible = IsRewardEligible(member);
                var row = new Client110RaidRewardPlayerView(member.CharacterId, checked((byte)i),
                    member.NameBytes, eligible ? (byte)1 : (byte)0, []);
                delivery[i] = party[i] = squad[i] = row;
                if (!eligible)
                    continue;

                string seedKey = $"bakal-raid:{raid.WireRaidId}:{raid.StartedAtUnixSec}:flip:{member.CharacterId}";
                if (_options.FlipCatalog is { } catalog)
                {
                    int step = 0;
                    uint Draw(uint bound) => Client110LegionPreBakalModule.DeterministicDraw(seedKey, step++, bound);
                    var personal = catalog.Draw(raid.IsHard, false, unchecked((byte)member.Job), member.GrowType, Draw);
                    var team = catalog.Draw(raid.IsHard, true, unchecked((byte)member.Job), member.GrowType, Draw);
                    static Client110RaidRewardCardView Card(Client110FlipItem item)
                        => new(item.Gold == 1 ? (byte)2 : (byte)0, item.Id, item.Count, item.Gold);
                    party[i] = row with { Cards = personal.Select(Card).ToArray() };
                    squad[i] = row with { Cards = team.Select(Card).ToArray() };
                    delivery[i] = row with { Cards = party[i].Cards.Concat(squad[i].Cards).ToArray() };
                    rules[i] = personal.Concat(team).Select(item => item.Rule).ToImmutableArray();
                    continue;
                }

                // 未接入原生 110 PVF 翻牌目录的独立路由沿用旧奖励逻辑。
                var (personalEpics, fusionEquipId, surpriseEquipId) = RollBakalRaidEquipments(_equipmentRewards, raid.IsHard, seedKey);
                ushort bonusWarpedCube = Client110LegionPreBakalModule.DeterministicDraw($"{seedKey}:cube", 0, 10_000u) < 4_500u
                    ? (ushort)3
                    : (ushort)0;
                ushort personalWarpedCube = raid.IsHard ? (ushort)3 : (ushort)0;
                ushort totalWarpedCube = (ushort)(personalWarpedCube + bonusWarpedCube);

                // PVF party_card and squad_item share some stackable templates. Keep the
                // combined delivery rows in their original order for stable mail item seeds.
                var cards = new List<(Client110RaidRewardCardView Card, ushort PartyCount)>(16)
                {
                    (new(CardTypeRaw: 0, ItemId: primaryMat, Count: 197, IsGoldRaw: 0), 62),
                    (new(CardTypeRaw: 0, ItemId: burningMat, Count: 31, IsGoldRaw: 0), 10),
                    (new(CardTypeRaw: 0, ItemId: dragonFlameMat, Count: 66, IsGoldRaw: 0), 66),
                    (new(CardTypeRaw: 0, ItemId: ItemBeryl, Count: 200, IsGoldRaw: 0), 200),
                    (new(CardTypeRaw: 0, ItemId: ItemBakalValorTrace, Count: 5, IsGoldRaw: 0), 5),
                    (new(CardTypeRaw: 0, ItemId: ItemEpicSoul, Count: 2, IsGoldRaw: 0), 2),
                    (new(CardTypeRaw: 0, ItemId: ItemMistCore, Count: raid.IsHard ? (ushort)350 : (ushort)500, IsGoldRaw: 0),
                        raid.IsHard ? (ushort)350 : (ushort)500)
                };

                if (raid.IsHard)
                {
                    cards.Add((new(CardTypeRaw: 1, ItemId: ItemConcentratedMistCore, Count: 150, IsGoldRaw: 0), 150));
                    cards.Add((new(CardTypeRaw: 1, ItemId: ItemDragonFlameCube, Count: 2, IsGoldRaw: 1), 2));
                }

                if (totalWarpedCube > 0)
                    cards.Add((new(CardTypeRaw: 1, ItemId: ItemWarpedCube, Count: totalWarpedCube, IsGoldRaw: 0), personalWarpedCube));

                foreach (uint epicId in personalEpics)
                    cards.Add((new(CardTypeRaw: 0, ItemId: epicId, Count: 1, IsGoldRaw: 0), 1));

                if (fusionEquipId != 0)
                    cards.Add((new(CardTypeRaw: 2, ItemId: fusionEquipId, Count: 1, IsGoldRaw: 1), 0));

                if (surpriseEquipId != 0)
                    cards.Add((new(CardTypeRaw: 2, ItemId: surpriseEquipId, Count: 1, IsGoldRaw: 1), 0));

                delivery[i] = row with { Cards = cards.Select(entry => entry.Card).ToArray() };
                party[i] = row with
                {
                    Cards = cards.Where(entry => entry.PartyCount != 0)
                        .Select(entry => entry.Card with { Count = entry.PartyCount }).ToArray()
                };
                squad[i] = row with
                {
                    Cards = cards.Where(entry => entry.PartyCount < entry.Card.Count)
                        .Select(entry => entry.Card with { Count = (ushort)(entry.Card.Count - entry.PartyCount) }).ToArray()
                };
            }
            return (delivery, party, squad, rules);
        }

        private BakalAuctionState BuildBakalAuction(BakalRaidInstance raid)
        {
            uint startPrice = raid.IsHard ? checked(_options.BiddingStartPrice * 2) : _options.BiddingStartPrice;
            List<BakalAuctionLot> lots = _options.AuctionCatalog is { } catalog
                ? catalog.Draw(raid.IsHard, startPrice).Select(prize => new BakalAuctionLot(
                    prize.TemplateId, prize.Count, prize.StartPrice, prize.IsEnchantItem, prize.IsEnchantItem ? (byte)1 : (byte)0)).ToList()
                :
                [
                    new(_rewardPool[Math.Min(2, _rewardPool.Length - 1)], raid.IsHard ? 10u : 5u, startPrice, false, 0),
                    new(_rewardPool[Math.Min(8, _rewardPool.Length - 1)], 1u, checked(startPrice * 2), true, 1),
                    new(_rewardPool[^1], raid.IsHard ? 20u : 10u, startPrice, false, 0)
                ];

            var wireItems = lots.Select(lot => lot.HasItemCore188
                ? new Client110BiddingItemView(
                    lot.TemplateId,
                    lot.Count,
                    Raw8BaseFlag: 0,
                    Flag34SpecialType: lot.SpecialTier,
                    Flag30TierOrSpecial: lot.SpecialTier,
                    HasItemCore188: 1,
                    ItemCore188: Client110BakalRaidPackets.BuildDefaultBiddingItemCore188(lot.TemplateId, lot.Count))
                : new Client110BiddingItemView(
                    lot.TemplateId,
                    lot.Count,
                    Raw8BaseFlag: 0,
                    Flag34SpecialType: lot.SpecialTier,
                    Flag30TierOrSpecial: lot.SpecialTier,
                    HasItemCore188: 0,
                    ItemCore188: null))
                .ToArray();

            return new BakalAuctionState(lots, wireItems);
        }

        private byte[] AdvanceAuctionLotLocked(BakalAuctionState auction, long nowUtcMs)
        {
            auction.CurrentLotIndex++;
            if (auction.CurrentLotIndex < auction.Lots.Count)
            {
                var next = auction.Lots[auction.CurrentLotIndex];
                auction.InBreak = false;
                auction.SetDueAfterSeconds(nowUtcMs, Math.Max(1u, _options.AuctionBidSeconds));
                return Client110BakalRaidPackets.BiddingStart(new LocalRaidBiddingStartView(next.TemplateId, 0, next.StartPrice));
            }
            auction.Closed = true;
            auction.InBreak = false;
            // 定时循环在发完最后一次成交/流拍与关窗通知之后清理；这里取消会打断发送。
            // 发送空起拍 N2067(0, 0, 0) 触发客户端竞拍窗口优雅关闭
            return Client110BakalRaidPackets.BiddingStart(new LocalRaidBiddingStartView(0, 0, 0));
        }


        public bool HasPendingRewards(RouteContext context)
        {
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is not { } character)
                return false;
            var owner = (account.Account, character.Id);
            lock (_gate)
                return _pendingRewards.TryGetValue(owner, out var queue) && queue.Count > 0
                    || _pendingAuctionDebits.TryGetValue(owner, out var debits) && debits.Any(pending => pending.AwaitingReceipt);
        }

        public async ValueTask FlushPendingRewardsIfReadyAsync(RouteContext context, ushort sequence, CancellationToken token)
        {
            await ReconcileAuctionDebitsIfReadyAsync(context, sequence, token);
            await FlushQueuedRewardsIfReadyAsync(context, sequence, token);
        }

        private async ValueTask ReconcileAuctionDebitsIfReadyAsync(RouteContext context, ushort sequence, CancellationToken token)
        {
            var snapshot = context.Session.Snapshot;
            if (!snapshot.Active || snapshot.Get<LocalAccountSnapshot>() is not { Selected: { } character } account
                || !IsTownReadyForMail(context))
                return;

            var owner = (account.Account, character.Id);
            BakalPendingAuctionDebit[] pendingDebits;
            lock (_gate)
            {
                if (!_pendingAuctionDebits.TryGetValue(owner, out var entries)
                    || !_reconcilingAuctionDebitOwners.Add(owner))
                    return;
                pendingDebits = entries.Where(pending => pending.AwaitingReceipt).ToArray();
            }

            try
            {
                foreach (var pending in pendingDebits)
                    await SettleCurrentAuctionLotInternalAsync(context, sequence, advanceImmediately: false, token, recoverOnReady: pending);
            }
            finally
            {
                lock (_gate)
                    _reconcilingAuctionDebitOwners.Remove(owner);
            }
        }

        private async ValueTask FlushQueuedRewardsIfReadyAsync(RouteContext context, ushort sequence, CancellationToken token)
        {
            var snapshot = context.Session.Snapshot;
            var account = snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is not { } character)
                return;

            var key = (account.Account, character.Id);
            var recipientScope = new LocalCommerceOwnerScope(account.Account, account.OwnerGuid, account.Epoch, character.Id,
                snapshot.Get<LocalChannelState>()?.SelectionGeneration ?? 0);
            List<Client110LegionRewardGrant>? batch = null;
            lock (_gate)
            {
                if (!_pendingRewards.TryGetValue(key, out var queue) || queue.Count == 0)
                    return;

                bool canDeliver = _rewardGranter is not null || IsTownReadyForMail(context);
                if (!canDeliver)
                    return;

                batch = new List<Client110LegionRewardGrant>(queue.Count);
                int queued = queue.Count;
                for (int i = 0; i < queued; i++)
                {
                    Client110LegionRewardGrant grant = queue.Dequeue();
                    if (_pendingFlipRewardPresentations.TryGetValue(grant.DeliveryKey, out var presentation))
                    {
                        if (_raidsByWireId.TryGetValue(presentation.Raid.WireRaidId, out var raid)
                            && ReferenceEquals(raid, presentation.Raid)
                            && raid.StateRaw == RaidStateCleared
                            && (raid.CardCompletion is null || ReferenceEquals(raid.CardCompletion, presentation.Completion)))
                        {
                            queue.Enqueue(grant);
                            continue;
                        }

                        // A removed raid has no presentation to finish. Keep the earned grant deliverable to its owner.
                        _pendingFlipRewardPresentations.Remove(grant.DeliveryKey);
                    }
                    batch.Add(grant);
                }
            }

            for (int i = 0; i < batch.Count; i++)
            {
                var grant = batch[i];
                bool delivered = false;

                try
                {
                    var current = context.Session.Snapshot;
                    if (!recipientScope.Matches(current.Get<LocalAccountSnapshot>(), current.Get<LocalChannelState>()))
                        delivered = false;
                    else if (_rewardGranter is { } granter)
                        delivered = await granter(context, grant, token);
                    else if (_itemTemplates is { } templates)
                        delivered = await TryDeliverSystemMailAsync(context, sequence, grant, templates, recipientScope, token);
                    else
                        delivered = true; // 保持现有未配置发放器的内存模式。
                }
                catch (Exception error)
                {
                    // 队列已摘出整个批次；当前项及未处理项必须保留原 DeliveryKey 重试。
                    lock (_gate)
                    {
                        if (!_pendingRewards.TryGetValue(key, out var retryQueue))
                            _pendingRewards[key] = retryQueue = new Queue<Client110LegionRewardGrant>();
                        for (int remaining = i; remaining < batch.Count; remaining++)
                            retryQueue.Enqueue(batch[remaining]);
                    }
                    await RecordAuctionDiagnosticAsync(context, "Client110BakalRewardDeliveryFailed",
                        $"{grant.DeliveryKey}; {error.Message}");
                    return;
                }

                if (!delivered)
                {
                    lock (_gate)
                    {
                        if (!_pendingRewards.TryGetValue(key, out var retryQueue))
                        {
                            retryQueue = new Queue<Client110LegionRewardGrant>();
                            _pendingRewards[key] = retryQueue;
                        }
                        retryQueue.Enqueue(grant);
                    }
                }

                await RecordAuctionDiagnosticAsync(context, "Client110BakalRewardDelivery", JsonSerializer.Serialize(new
                {
                    grant.DeliveryKey,
                    grant.ContentCode,
                    Delivered = delivered,
                    ItemCount = grant.Items.Length
                }));
            }
        }

        private void EnqueueRewardLocked(string account, ushort characterId, Client110LegionRewardGrant grant)
        {
            if (!_enqueuedDeliveryKeys.Add(grant.DeliveryKey))
                return;
            var key = (account, characterId);
            if (!_pendingRewards.TryGetValue(key, out var queue))
            {
                queue = new Queue<Client110LegionRewardGrant>();
                _pendingRewards[key] = queue;
            }
            queue.Enqueue(grant);
        }

        private static bool IsTownReadyForMail(RouteContext context)
        {
            var snap = context.Session.Snapshot;
            var account = snap.Get<LocalAccountSnapshot>();
            if (account is not { Selected.Gameplay.Initialized: true }
                || !LocalEntryRules.Owns(account, context.Session.Id))
                return false;

            bool readyTown = account.Phase == LocalEntryPhase.TownReady;
            var channel = snap.Get<LocalChannelState>();
            bool readySpecialLobby = LocalSpecialChannelRules.CanProjectAssets(account, channel)
                && channel is { PendingPlacement: false };
            if (!readyTown && !readySpecialLobby)
                return false;

            if (snap.Get<LocalTownRecovery>()?.Current(account) == true)
                return false;

            var dungeon = snap.Get<LocalDungeonState>();
            return dungeon is null || dungeon.Phase == LocalDungeonPhase.Idle;
        }

        private async ValueTask<bool> TryDeliverSystemMailAsync(
            RouteContext context,
            ushort sequence,
            Client110LegionRewardGrant grant,
            ILocalItemTemplates templates,
            LocalCommerceOwnerScope recipientScope,
            CancellationToken token)
        {
            var requestedIds = new List<uint>(grant.Items.Length);
            for (int i = 0; i < grant.Items.Length; i++)
            {
                var (itemId, count) = grant.Items[i];
                if (itemId != 0 && count != 0)
                    requestedIds.Add(itemId);
            }

            if (requestedIds.Count == 0 && grant.Gold == 0)
                return true;

            if (requestedIds.Count > 0 && _prepareItems is not null)
            {
                try
                {
                    lock (_prepareLock)
                        _prepareItems(requestedIds.Distinct().ToArray());
                }
                catch (Exception ex)
                {
                    await context.RecordResultAsync("Client110BakalRewardPrepareFailed", JsonSerializer.Serialize(new
                    {
                        grant.DeliveryKey,
                        grant.ContentCode,
                        ItemIds = requestedIds,
                        Reason = ex.Message
                    }));
                    return false;
                }
            }

            var attachments = ImmutableArray.CreateBuilder<LocalAssetGrant>();
            var missingIds = new List<uint>();
            for (int i = 0; i < grant.Items.Length; i++)
            {
                var (itemId, count) = grant.Items[i];
                if (itemId == 0 || count == 0)
                    continue;
                if (templates.Get(itemId) is not { } template)
                {
                    missingIds.Add(itemId);
                    continue;
                }
                uint equipmentQualitySeed = Client110LegionPreBakalModule.DeterministicQualitySeed(grant.DeliveryKey, i);
                int itemIndex = i;
                ulong DeterministicOptionRoll(ulong bound)
                    => bound <= 1 ? 0 : Client110LegionPreBakalModule.DeterministicDraw($"{grant.DeliveryKey}:opt:{itemIndex}", 0, (uint)Math.Min(bound, uint.MaxValue)) % bound;
                attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(
                    template, count, _clock.GetUtcNow(),
                    qualitySeed: equipmentQualitySeed,
                    optionLevelRule: !grant.FlipRules.IsDefault ? grant.FlipRules[i] : Client110LegionPreBakalModule.ResolveContentOptionLevelRule(grant.ContentCode, grant.MailTitle),
                    random: DeterministicOptionRoll));
            }

            if ((!grant.FlipRules.IsDefault && missingIds.Count != 0) || (attachments.Count == 0 && grant.Gold == 0))
            {
                await context.RecordResultAsync("Client110BakalRewardTemplateMissing", JsonSerializer.Serialize(new
                {
                    grant.DeliveryKey,
                    grant.ContentCode,
                    MissingItemIds = missingIds
                }));
                return false;
            }

            try
            {
                var priorAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                var draft = new LocalSystemMailDraft(
                    grant.MailSender,
                    grant.MailTitle,
                    grant.MailBody,
                    Gold: grant.Gold,
                    attachments.ToImmutable());
                uint createdUnix = checked((uint)Math.Clamp(_clock.GetUtcNow().ToUnixTimeSeconds(), 1, uint.MaxValue));
                bool preferDirectBag = grant.Gold == 0 && !string.Equals(grant.MailSender, "巴卡尔攻坚战竞拍", StringComparison.Ordinal);
                var result = await context.Session.SubmitAsync(
                    new LocalSystemMailCommand(grant.DeliveryKey, draft, createdUnix, PreferDirectBag: preferDirectBag)
                    { ExpectedScope = recipientScope },
                    token);
                if (result.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered } deliveredOutcome)
                {
                    await Client110LegionPreBakalModule.ProjectDirectRewardDeliveryAsync(context, sequence, priorAssets, deliveredOutcome, token);
                    return true;
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ---------------------------------------------------------------------
        // 内部状态实体
        // ---------------------------------------------------------------------

    }
}
