using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Coord = Serve100.Host.Client110BakalRaidModule.Client110BakalRaidCoordinator;

namespace Serve100.Tests;

public static class Client110BakalRound2AuctionTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN B15 raid old Bakal slot cannot bid as another selected character", StaleBidder);
        yield return ("110CN B15 raid Bakal bid fanout skips a peer leaving during bidder ACK", () => BidAudienceChanged(false));
        yield return ("110CN B15 raid Bakal bid fanout skips same-character reselection during ACK", () => BidAudienceChanged(true));
        yield return ("110CN B15 raid queued Bakal bid expires after a selection change", () => DeferredBid(true));
        yield return ("110CN B15 raid queued Bakal bid expires when a member leaves", () => DeferredBid(false));
        yield return ("110CN B15 raid nonzero buyout ACK and settlement keep their sequence and expire on reselection", DeferredBuyout);
        yield return ("110CN B15 raid rejected nonzero bid ACK queue never retries without its guard", RejectedBidAck);
        yield return ("110CN B15 raid new selection may bid when the current member still matches", CurrentBidder);
        yield return ("Bakal auction rejects bids at the exact deadline before the timer steps", BidAtDeadline);
        yield return ("Bakal sold final lot sends the native auction end phase and clears raid presentation", () => FinalLotEndsPresentation(sold: true));
        yield return ("Bakal unsold final lot sends the native auction end phase and clears raid presentation", () => FinalLotEndsPresentation(sold: false));
        yield return ("Bakal buyout freezes the winner and lot before sending ACK", BuyoutFreezesWinner);
        yield return ("Bakal auction can retry a known precommit write failure and debit once", KnownDebitFailure);
        yield return ("Bakal uncertain committed debit is reconciled by receipt on the new owner", () => UnknownDebit(true));
        yield return ("Bakal uncertain uncommitted debit flows unsold only after a fresh receipt read", () => UnknownDebit(false));
        yield return ("Bakal expired raid yields its recorded auction prize on ordinary town ready", () => RecoverAfterHoldExpired(true));
        yield return ("Bakal expired raid clears a missing debit receipt without charging again", () => RecoverAfterHoldExpired(false));
        yield return ("Bakal auction backpressures debit when receipt slots fill and releases definitively resolved slots", DebitReservationCapacity);
        yield return ("Bakal clear and auction dividends include eligible held members once", HeldMemberRewards);
        yield return ("Bakal last strike stages one banner and writes the movie with the camp return in one batch", LastStrikeCampReturnProjection);
        yield return ("Bakal last strike rejected camp batch leaves movie delivery uncommitted", RejectedLastStrikeCampReturnProjection);
        yield return ("Bakal last strike late camp receipt survives movie skip and reconnect clears old in-flight state", LateLastStrikeCampReturnProjection);
        yield return ("Bakal auction break expires with millisecond precision without whole-second drift", MillisecondBreakPrecision);
        yield return ("Bakal auction publishes next lot before flushing winner and dividend mail concurrently", NextLotPublishedBeforeConcurrentMailFlush);
    }

    private static async Task LastStrikeCampReturnProjection()
    {
        await using var fixture = await Fixture.CreateAsync(nativeEnding: true);
        var player = fixture.Anchor;
        fixture.Clock.AdvanceSeconds(659);
        var completion = fixture.ClearForMovie();
        var bannerWaiting = new TaskCompletionSource<WirePacket>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBanner = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var batchQueued = new TaskCompletionSource<(WirePacket[] Frames, Action Written)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var individualFrames = new System.Collections.Concurrent.ConcurrentQueue<WirePacket>();
        static WirePacket Decode(byte[] frame) => PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient);

        player.OnSend = frame => { individualFrames.Enqueue(frame); return ValueTask.CompletedTask; };
        var route = player.Context with
        {
            SendCompletedAsync = async (frame, isCurrent, token) =>
            {
                Check.True(isCurrent?.Invoke() != false);
                var packet = Decode(frame);
                individualFrames.Enqueue(packet);
                if (packet.Opcode == 574 && packet.Body.SequenceEqual(new byte[] { 2, 2 }))
                {
                    bannerWaiting.TrySetResult(packet);
                    await releaseBanner.Task.WaitAsync(token);
                }
            },
            TrySendProjection = (frames, isCurrent, written) =>
            {
                Check.True(isCurrent());
                return batchQueued.TrySetResult((frames.Select(Decode).ToArray(), written));
            }
        };

        Task returning = fixture.TeleportLastStrike(route, completion);
        bool batchAcknowledged = false;
        try
        {
            var first = await Task.WhenAny(bannerWaiting.Task, returning).WaitAsync(TimeSpan.FromSeconds(5));
            Check.True(first == bannerWaiting.Task, "The in-room banner must be written before returning to camp.");
            Check.True(individualFrames.Select(frame => frame.Opcode).SequenceEqual(new ushort[]
                { Client110BakalRaidPackets.RaidChangedNoticeOpcode, 2308, 588, 574 }));
            await Task.WhenAny(batchQueued.Task, Task.Delay(TimeSpan.FromMilliseconds(450)));
            Check.True(!batchQueued.Task.IsCompleted, "The camp return cannot overtake the banner write receipt.");

            long writtenAt = Stopwatch.GetTimestamp();
            releaseBanner.TrySetResult();
            var batch = await batchQueued.Task.WaitAsync(TimeSpan.FromSeconds(6));
            Check.True(Stopwatch.GetElapsedTime(writtenAt) >= TimeSpan.FromSeconds(2.2),
                "The delay between the banner and camp return starts at the write receipt.");
            Check.True(batch.Frames.Select(frame => frame.Opcode).SequenceEqual(new ushort[] { 574, 23, 24 }));
            Check.True(batch.Frames[0].Body.SequenceEqual(new byte[] { 3, 0 }));
            Check.True(!completion.MovieRecipients.Contains(player.Context.Session.Id),
                "A queued batch does not prove that native movie startup was written.");
            batch.Written();
            batchAcknowledged = true;
            await returning.WaitAsync(TimeSpan.FromSeconds(5));
            Check.True(completion.MovieRecipients.Contains(player.Context.Session.Id));
            Check.True(completion.MovieDueUnixSec.HasValue);
            Check.Equal(1, individualFrames.Count(frame => frame.Opcode == 588));

            // The native N574(2,2) banner clears the preceding N588 result. The movie wait
            // must not contribute to the 10:59 shown when state 4 opens the reward window.
            var camp = new LocalChannelState(LocalChannelKind.SpecialLobby, true, new LocalTownPoint(152, 2, 480, 240, 0))
                { SpecialChannelId = Client110BakalRaidPackets.ChannelId };
            await player.Context.Session.SubmitAsync(new Seed(camp));
            completion.CampReady.Add(player.Context.Session.Id);
            completion.CampReturned.Add(fixture.Peer.Context.Session.Id);
            fixture.Clock.AdvanceSeconds(60);
            await fixture.Step(player);
            await fixture.Step(player);
            var notices = individualFrames.Where(f => f.Class == 0).ToList();
            int close = notices.FindIndex(f => f.Opcode == 574 && f.Body[0] == 5);
            int restore = notices.FindLastIndex(f => f.Opcode == 588);
            int cards = notices.FindIndex(f => f.Opcode == 587);
            int open = notices.FindIndex(f => f.Opcode == 574 && f.Body[0] == 4);
            Check.True(close >= 0 && restore > close && cards > restore && open > cards,
                $"Expected close < result < cards < window, got {close}, {restore}, {cards}, {open}");
            Check.Bytes([0, 0, 0x93, 2, 0, 0, 0, 0, 0, 0], notices.First(f => f.Opcode == 588).Body);
            Check.Bytes([0, 2, 0x93, 2, 0, 0, 0, 0, 0, 0], notices[restore].Body);
            Check.Equal(2, notices.Count(f => f.Opcode == 588));
            Check.Equal(2, notices.Count(f => f.Opcode == 587));
            Check.Equal(1, notices.Count(f => f.Opcode == 574 && f.Body[0] == 4));

            // A member arriving after the movie has no cached result. Retry a failed
            // result send before opening the panel, without replaying the movie.
            var late = new List<WirePacket>();
            bool rejectOnce = true;
            fixture.Peer.OnSend = frame =>
            {
                if (frame.Opcode == 588 && rejectOnce)
                {
                    rejectOnce = false;
                    throw new IOException("Result send failed");
                }
                late.Add(frame);
                return ValueTask.CompletedTask;
            };
            await fixture.Peer.Context.Session.SubmitAsync(new Seed(camp));
            completion.CampReady.Add(fixture.Peer.Context.Session.Id);
            await fixture.Step(player);
            Check.True(!rejectOnce && !late.Any(f => f.Opcode is 587 or 574));
            await fixture.Step(player);
            Check.Bytes(notices[restore].Body, late.Single(f => f.Opcode == 588).Body);
            Check.Equal(2, late.Count(f => f.Opcode == 587));
            Check.Equal((byte)4, late.Single(f => f.Opcode == 574).Body[0]);
            Check.Equal(2, individualFrames.Count(f => f.Opcode == 588));
        }
        finally
        {
            releaseBanner.TrySetResult();
            if (!batchAcknowledged && batchQueued.Task.IsCompletedSuccessfully)
                batchQueued.Task.Result.Written();
            await returning.WaitAsync(TimeSpan.FromSeconds(7));
        }
    }

    private static async Task RejectedLastStrikeCampReturnProjection()
    {
        await using var fixture = await Fixture.CreateAsync();
        var player = fixture.Anchor;
        var completion = fixture.SetLastStrikeCompletion();
        var individualFrames = new List<ushort>();
        player.OnSend = frame => { individualFrames.Add(frame.Opcode); return ValueTask.CompletedTask; };
        bool batchAttempted = false;
        var route = player.Context with
        {
            SendCompletedAsync = (frame, _, _) =>
            {
                individualFrames.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient).Opcode);
                return ValueTask.CompletedTask;
            },
            TrySendProjection = (frames, isCurrent, _) =>
            {
                Check.True(isCurrent());
                Check.Equal(3, frames.Count);
                batchAttempted = true;
                return false;
            }
        };

        await Check.ThrowsAsync<IOException>(() => fixture.TeleportLastStrike(route, completion));
        Check.True(batchAttempted);
        Check.True(individualFrames.SequenceEqual(new ushort[] { 588, 574 }),
            "A rejected batch must not send N23 or N24 individually during the same attempt.");
        Check.True(!completion.MovieRecipients.Contains(player.Context.Session.Id));
        Check.True(!completion.CampReturned.Contains(player.Context.Session.Id));
        Check.True(!completion.MovieCampInFlight.Contains(player.Context.Session.Id));
        Check.True(!completion.MovieDueUnixSec.HasValue);
    }

    private static async Task LateLastStrikeCampReturnProjection()
    {
        await using var fixture = await Fixture.CreateAsync();
        var completion = fixture.SetLastStrikeCompletion();
        var sessionId = fixture.Anchor.Context.Session.Id;
        var batchQueued = new TaskCompletionSource<(Func<bool> IsCurrent, Action Written)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var route = fixture.Anchor.Context with
        {
            SendCompletedAsync = (_, _, _) => ValueTask.CompletedTask,
            TrySendProjection = (_, isCurrent, written) => batchQueued.TrySetResult((isCurrent, written))
        };

        Task returning = fixture.TeleportLastStrike(route, completion);
        var batch = await batchQueued.Task.WaitAsync(TimeSpan.FromSeconds(6));
        await Check.ThrowsAsync<TimeoutException>(() => returning.WaitAsync(TimeSpan.FromSeconds(5)));
        Check.True(returning.IsFaulted, "The return path must time out before the test deadline.");
        Check.True(completion.MovieCampInFlight.Contains(sessionId));
        Check.True(!completion.MovieRecipients.Contains(sessionId));
        Check.True(!completion.CampReturned.Contains(sessionId));

        completion.MovieEnded = true;
        Check.True(batch.IsCurrent(), "A teammate skipping the movie must not discard the queued return to camp.");
        batch.Written();
        Check.True(!completion.MovieCampInFlight.Contains(sessionId));
        Check.True(completion.MovieRecipients.Contains(sessionId));
        Check.True(completion.CampReturned.Contains(sessionId));

        Guid previous = fixture.Peer.Context.Session.Id;
        Guid current = Guid.NewGuid();
        completion.MovieCampInFlight.Add(previous);
        completion.InRoomEndingRecipients.Add(previous);
        completion.CampReturnStarted.Add(previous);
        completion.RestoreSession(previous, current);
        Check.True(!completion.MovieCampInFlight.Contains(previous) && !completion.MovieCampInFlight.Contains(current));
        Check.True(!completion.InRoomEndingRecipients.Contains(previous) && !completion.InRoomEndingRecipients.Contains(current));
        Check.True(!completion.CampReturnStarted.Contains(previous) && !completion.CampReturnStarted.Contains(current));
    }

    private static async Task FinalLotEndsPresentation(bool sold)
    {
        await using var fixture = await Fixture.CreateAsync();
        var auction = fixture.Clear();
        auction.UsesEndingPresentation = true;
        auction.CurrentLotIndex = auction.Lots.Count - 1;

        uint price = auction.CurrentLot!.StartPrice;
        if (sold)
            Check.Equal("Client110BakalBidAccepted", (await fixture.Bid(fixture.Anchor, 0, price)).Outcome);

        var frames = new List<WirePacket>();
        fixture.Anchor.OnSend = frame => { frames.Add(frame); return ValueTask.CompletedTask; };
        fixture.Clock.AdvanceSeconds(10);
        var releaseReward = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rewardStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (sold)
        {
            fixture.BeforeRewardDelivery = () =>
            {
                rewardStarted.TrySetResult();
                return releaseReward.Task;
            };
        }

        Task<bool> settlement = fixture.Step(fixture.Anchor).AsTask();
        try
        {
            if (sold)
                await rewardStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            else
                Check.True(await settlement);

            var ending = frames.Where(frame => frame.Opcode is 1901 or 2067 or 574).ToArray();
            Check.True(ending.Select(frame => frame.Opcode).SequenceEqual(new ushort[] { 1901, 2067, 574, 574 }));
            Check.Equal((byte)1, ending[0].Class);
            Check.Equal(sold ? (byte)1 : (byte)2, ending[0].Body[^1]);
            Check.True(ending[1].Body.SequenceEqual(new byte[12]));
            Check.True(ending[2].Body.SequenceEqual(new byte[] { 11, 0 }));
            Check.True(ending[3].Body.SequenceEqual(new byte[] { 5, 0 }));
        }
        finally
        {
            releaseReward.TrySetResult();
            Check.True(await settlement);
        }
        Check.True(auction.Closed);
        Check.True(!auction.InBreak);
        Check.True(!await fixture.Step(fixture.Anchor));

        Check.Equal(100_000_000u - (sold ? price : 0), fixture.Anchor.Store.Data.CurrentAssets.Gold);
    }

    private static async Task Reselect(Player player)
    {
        var channel = new LocalChannelState(LocalChannelKind.Town, Ready: true) { SelectionGeneration = 2 };
        await player.Context.Session.SubmitAsync(new Seed(channel));
    }

    private static async Task StaleBidder()
    {
        await using var fixture = await Fixture.CreateAsync();
        var auction = fixture.Clear();
        var lot = auction.CurrentLot!;
        var session = fixture.Anchor.Context.Session;
        var account = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var other = account.Selected! with { Id = 2001 };
        await session.SubmitAsync(new Seed(account with { Selected = other, Characters = [other] }));
        Check.Equal("Client110BakalBidRejected", (await fixture.Bid(fixture.Anchor, 1, lot.StartPrice * 3)).Outcome);
        Check.Equal((ushort)0, lot.HighestBidderUid);
        Check.True(!lot.Settling && !lot.Settled && auction.CurrentLotIndex == 0);
        Check.Equal(0, fixture.Anchor.Store.PrepareAttempts);
    }

    private static async Task CurrentBidder()
    {
        await using var fixture = await Fixture.CreateAsync();
        var lot = fixture.Clear().CurrentLot!;
        await Reselect(fixture.Anchor);
        Check.Equal("Client110BakalBidAccepted", (await fixture.Bid(fixture.Anchor, 0, lot.StartPrice)).Outcome);
        Check.Equal((ushort)1001, lot.HighestBidderUid);
    }

    private static async Task BidAudienceChanged(bool reselect)
    {
        await using var fixture = await Fixture.CreateAsync();
        var lot = fixture.Clear().CurrentLot!;
        int sent = 0;
        bool changed = false;
        fixture.Anchor.OnSend = async frame =>
        {
            if (frame.Opcode != Client110BakalRaidPackets.BiddingBidOpcode || changed)
                return;
            changed = true;
            if (reselect)
                await Reselect(fixture.Peer);
            else
                await fixture.Coordinator.ClosedAsync(fixture.Peer.Context.Session, [fixture.Anchor.Context], default);
        };
        fixture.Peer.OnSend = frame =>
        {
            if (frame.Opcode == Client110BakalRaidPackets.BiddingBidOpcode)
                sent++;
            return ValueTask.CompletedTask;
        };
        Check.Equal("Client110BakalBidAccepted", (await fixture.Bid(fixture.Anchor, 0, lot.StartPrice)).Outcome);
        Check.True(changed);
        Check.Equal(0, sent);
        Check.Equal((ushort)1001, lot.HighestBidderUid);
    }

    private static async Task DeferredBid(bool reselect)
    {
        await using var fixture = await Fixture.CreateAsync();
        var lot = fixture.Clear().CurrentLot!;
        var pending = new List<Func<bool>>();
        var peer = fixture.Peer.Context with { TrySendBatch = (_, guard) => { pending.Add(guard); return true; } };
        fixture.Anchor.Context = fixture.Anchor.Context with { FindOnlinePeer = id => id == peer.Session.Id ? peer : null };
        Check.Equal("Client110BakalBidAccepted", (await fixture.Bid(fixture.Anchor, 0, lot.StartPrice)).Outcome);
        var valid = pending.Single();
        Check.True(valid());
        if (reselect)
            await Reselect(fixture.Peer);
        else
            await fixture.Coordinator.ClosedAsync(peer.Session, [fixture.Anchor.Context], default);
        Check.True(!valid(), "The old auction projection cannot follow a new selection or a former member");
    }

    private static async Task DeferredBuyout()
    {
        await using var fixture = await Fixture.CreateAsync();
        var auction = fixture.Clear();
        auction.UsesEndingPresentation = true;
        auction.CurrentLotIndex = auction.Lots.Count - 1;
        uint price = auction.CurrentLot!.StartPrice * 3;
        var pending = new List<(WirePacket Packet, Func<bool> Current)>();
        fixture.Anchor.Context = fixture.Anchor.Context with
        {
            TrySendBatch = (frames, guard) =>
            {
                foreach (var raw in frames)
                    pending.Add((PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient), guard));
                return true;
            }
        };
        Check.Equal("Client110BakalBidAccepted", (await fixture.Bid(fixture.Anchor, 1, price)).Outcome);
        Check.True(auction.Closed);
        Check.Equal(100_000_000u - price, fixture.Anchor.Store.Data.CurrentAssets.Gold);
        var sent = pending.Where(item => item.Packet.Opcode is 1901 or 13 or 2067 or 574).ToArray();
        Check.True(sent.Select(item => item.Packet.Opcode).SequenceEqual(new ushort[] { 1901, 13, 1901, 2067, 574, 574 }));
        Check.True(sent.All(item => item.Packet.Sequence == 7 && item.Current()));
        Check.True(sent.Where(item => item.Packet.Opcode == 1901).All(item => item.Packet.Class == 1));
        await Reselect(fixture.Anchor);
        Check.True(sent.All(item => !item.Current()));
    }

    private static async Task RejectedBidAck()
    {
        await using var fixture = await Fixture.CreateAsync();
        var lot = fixture.Clear().CurrentLot!;
        int attempts = 0, direct = 0, peerUpdates = 0;
        fixture.Anchor.Context = fixture.Anchor.Context with
        {
            TrySendBatch = (_, _) => { attempts++; return false; }
        };
        fixture.Anchor.OnSend = _ => { direct++; return ValueTask.CompletedTask; };
        fixture.Peer.OnSend = packet =>
        {
            if (packet.Opcode == Client110BakalRaidPackets.BiddingBidOpcode && packet.Sequence == 0)
                peerUpdates++;
            return ValueTask.CompletedTask;
        };
        Check.Equal("Client110BakalBidAccepted", (await fixture.Bid(fixture.Anchor, 0, lot.StartPrice)).Outcome);
        Check.Equal(1, attempts);
        Check.Equal(0, direct);
        Check.Equal(1, peerUpdates);
        Check.Equal((ushort)1001, lot.HighestBidderUid);
    }

    private static async Task BidAtDeadline()
    {
        await using var fixture = await Fixture.CreateAsync();
        var auction = fixture.Clear();
        fixture.Clock.AdvanceSeconds(9);
        uint price = auction.CurrentLot!.StartPrice;
        Check.Equal("Client110BakalBidAccepted", (await fixture.Bid(fixture.Anchor, 0, price)).Outcome);
        fixture.Clock.AdvanceSeconds(10);
        long due = auction.LotDueUnixSec;
        Check.Equal("Client110BakalBidRejected", (await fixture.Bid(fixture.Peer, 0, price * 2)).Outcome);
        Check.Equal(due, auction.LotDueUnixSec);
        Check.True(await fixture.Step(fixture.Anchor));
        Check.Equal(100_000_000u - price, fixture.Anchor.Store.Data.CurrentAssets.Gold);
    }

    private static async Task BuyoutFreezesWinner()
    {
        await using var fixture = await Fixture.CreateAsync();
        var auction = fixture.Clear();
        var firstLot = auction.CurrentLot!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Anchor.OnSend = async frame =>
        {
            if (frame.Opcode == Client110BakalRaidPackets.BiddingBidOpcode && entered.TrySetResult())
                await resume.Task;
        };
        uint price = firstLot.StartPrice * 3;
        var first = fixture.Bid(fixture.Anchor, 1, price).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        string? secondOutcome = null;
        bool timerAdvanced = false;
        try
        {
            secondOutcome = (await fixture.Bid(fixture.Peer, 0, price + firstLot.StartPrice)).Outcome;
            fixture.Clock.AdvanceSeconds(10);
            timerAdvanced = await fixture.Step(fixture.Peer);
        }
        finally { resume.TrySetResult(); }
        Check.Equal("Client110BakalBidAccepted", (await first.WaitAsync(TimeSpan.FromSeconds(5))).Outcome);
        Check.Equal("Client110BakalBidRejected", secondOutcome);
        Check.True(!timerAdvanced);
        Check.Equal((ushort)1001, firstLot.HighestBidderUid);
        Check.Equal(1, auction.CurrentLotIndex);
        Check.Equal(100_000_000u - price, fixture.Anchor.Store.Data.CurrentAssets.Gold);
        Check.Equal(100_000_000u, fixture.Peer.Store.Data.CurrentAssets.Gold);
    }

    private static async Task KnownDebitFailure()
    {
        await using var fixture = await Fixture.CreateAsync(enableTimer: true);
        var auction = fixture.Clear();
        var firstLot = auction.CurrentLot!;
        uint price = firstLot.StartPrice * 3;
        fixture.Anchor.Store.PrepareError = new IOException("Injected failure before debit commit");
        Check.Equal("Client110BakalBidAccepted", (await fixture.Bid(fixture.Anchor, 1, price)).Outcome);
        Check.Equal(1, fixture.Anchor.Store.PrepareAttempts);
        Check.True(!firstLot.Settled, "A failed write has not settled the lot");
        Check.Equal(0, auction.CurrentLotIndex);
        Check.Equal(100_000_000u, fixture.Anchor.Store.Data.CurrentAssets.Gold);
        Check.True(fixture.Anchor.Context.Session.Snapshot.Active);

        var timerObservedFailure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var openedNextLot = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Anchor.OnResult = kind =>
        {
            if (kind == "Client110BakalAuctionSettlementFailed")
                timerObservedFailure.TrySetResult();
        };
        fixture.Anchor.OnSend = frame =>
        {
            if (frame.Opcode == Client110BakalRaidPackets.BiddingStartNoticeOpcode)
                openedNextLot.TrySetResult();
            return ValueTask.CompletedTask;
        };
        fixture.Clock.AdvanceSeconds(10);
        fixture.StartTimer();
        await timerObservedFailure.Task.WaitAsync(TimeSpan.FromSeconds(10));
        fixture.Anchor.Store.PrepareError = null;
        await openedNextLot.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Check.Equal(1, auction.CurrentLotIndex);
        Check.Equal(100_000_000u - price, fixture.Anchor.Store.Data.CurrentAssets.Gold);
        Check.Equal(1, fixture.Anchor.Store.Commits);
    }

    private static async Task UnknownDebit(bool committed)
    {
        await using var fixture = await Fixture.CreateAsync();
        var auction = fixture.Clear();
        uint price = auction.CurrentLot!.StartPrice;
        await fixture.Bid(fixture.Anchor, 0, price);
        fixture.Clock.AdvanceSeconds(10);
        var error = new IOException("Injected uncertainty at commit");
        fixture.Anchor.Store.CommitError = error;
        fixture.Anchor.Store.CommitBeforeError = committed;
        Exception? caught = null;
        try { await fixture.Step(fixture.Peer); }
        catch (IOException failure) { caught = failure; }
        Check.True(ReferenceEquals(error, caught), "The original commit exception must propagate");
        Check.True(!fixture.Anchor.Context.Session.Snapshot.Active);
        Check.True(fixture.Anchor.Context.Session.UncertainCommit is not null);
        Check.True(!auction.CurrentLot!.Settled);
        Check.True(!await fixture.Step(fixture.Peer), "A different character cannot reconcile the winner's receipt");
        Check.Equal(0, auction.CurrentLotIndex);
        Check.True(!fixture.Delivered.Any(grant => grant.ContentCode == "bakal_raid_auction"));
        await fixture.Coordinator.ClosedAsync(fixture.Anchor.Context.Session, [fixture.Peer.Context], default);
        var restored = await fixture.NewPlayerAsync(1001, fixture.Anchor.Store);
        Check.Equal("Client110BakalRejoined", (await fixture.Rejoin(restored)).Outcome);
        Check.Equal(fixture.Raid.WireRaidId, fixture.Coordinator.TryGetRaidId(restored.Context.Session.Id));
        restored.Store.CommitError = null;
        restored.Store.ReadError = new IOException("Injected read-only receipt lookup failure");
        Check.True(!await fixture.Step(fixture.Peer));
        Check.Equal(0, auction.CurrentLotIndex);
        restored.Store.ReadError = null;
        restored.OnSend = frame => frame.Opcode == Client110BakalRaidPackets.BiddingBidOpcode
            ? ValueTask.FromException(new IOException("Injected result notification failure after receipt recovery"))
            : ValueTask.CompletedTask;
        Check.True(await fixture.Step(fixture.Peer));
        Check.Equal(1, auction.CurrentLotIndex);
        Check.Equal(committed ? 100_000_000u - price : 100_000_000u, restored.Store.Data.CurrentAssets.Gold);
        Check.Equal(committed ? 1 : 0, restored.Store.Commits);
        Check.Equal(committed ? 1 : 0, fixture.Delivered.Count(grant => grant.ContentCode == "bakal_raid_auction"));
        Check.Equal(committed ? 1 : 0, fixture.Delivered.Count(grant => grant.ContentCode == "bakal_raid_auction_dividend"));
    }

    private static async Task RecoverAfterHoldExpired(bool committed)
    {
        await using var fixture = await Fixture.CreateAsync();
        var auction = fixture.Clear();
        uint price = auction.CurrentLot!.StartPrice;
        Check.Equal("Client110BakalBidAccepted", (await fixture.Bid(fixture.Anchor, 0, price)).Outcome);
        fixture.Clock.AdvanceSeconds(10);
        var store = fixture.Anchor.Store;
        var error = new IOException("Injected uncertainty at commit before raid expiry");
        store.CommitError = error;
        store.CommitBeforeError = committed;
        Exception? caught = null;
        try { await fixture.Step(fixture.Peer); }
        catch (IOException failure) { caught = failure; }
        Check.True(ReferenceEquals(error, caught));
        Check.True(!fixture.Anchor.Context.Session.Snapshot.Active);

        await fixture.Coordinator.ClosedAsync(fixture.Anchor.Context.Session, [fixture.Peer.Context], default);
        await fixture.Coordinator.ClosedAsync(fixture.Peer.Context.Session, [], default);
        Check.Equal(0, fixture.Raid.Members.Count);
        Check.Equal(2, fixture.Raid.DisconnectedSlots.Count);
        fixture.Clock.AdvanceSeconds(Fixture.HoldSeconds);
        var probe = await fixture.NewPlayerAsync(1003);
        Check.Equal("Client110BakalRejoinRejected", (await fixture.Rejoin(probe)).Outcome);
        Check.True(!fixture.RaidExists);

        var returned = await fixture.NewPlayerAsync(1001, store, channel: 19);
        Check.True(!fixture.Coordinator.IsBakalContext(returned.Context, requestedRaidType: null));
        var wrongPlayer = await fixture.NewPlayerAsync(1004, channel: 19);
        int priorReads = store.ReadAttempts;
        await fixture.TownReady(wrongPlayer);
        Check.Equal(priorReads, store.ReadAttempts);
        store.CommitError = null;
        store.ReadError = new IOException("Injected receipt lookup failure after expiry");
        await fixture.TownReady(returned);
        Check.Equal(priorReads + 1, store.ReadAttempts);
        Check.True(!fixture.Delivered.Any(grant => grant.ContentCode == "bakal_raid_auction"));
        Check.True(fixture.Coordinator.HasPendingRewards(returned.Context));

        store.ReadError = null;
        var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BeforeRead = async () =>
        {
            readEntered.TrySetResult();
            await allowRead.Task;
        };
        var firstReady = fixture.TownReady(returned).AsTask();
        try
        {
            await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await fixture.TownReady(returned).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { allowRead.TrySetResult(); }
        await firstReady.WaitAsync(TimeSpan.FromSeconds(5));
        store.BeforeRead = null;
        await fixture.TownReady(returned);
        Check.Equal(priorReads + 2, store.ReadAttempts);
        Check.True(!fixture.Coordinator.HasPendingRewards(returned.Context));
        Check.True(!fixture.RaidExists);
        Check.Equal((uint?)null, fixture.Coordinator.TryGetRaidId(returned.Context.Session.Id));
        Check.Equal(0, auction.CurrentLotIndex);
        Check.Equal(committed ? 1 : 0, store.Commits);
        Check.Equal(committed ? 100_000_000u - price : 100_000_000u, store.Data.CurrentAssets.Gold);
        Check.Equal(committed ? 1 : 0, fixture.Delivered.Count(grant => grant.ContentCode == "bakal_raid_auction"));
        var peer = await fixture.NewPlayerAsync(1002, fixture.Peer.Store, channel: 19);
        await fixture.TownReady(peer);
        await fixture.TownReady(peer);
        var dividends = fixture.Delivered.Where(grant => grant.ContentCode == "bakal_raid_auction_dividend").ToArray();
        Check.Equal(committed ? 1 : 0, dividends.Length);
        if (committed)
            Check.Equal(price, dividends[0].Gold);
    }

    private static async Task DebitReservationCapacity()
    {
        await using var fixture = await Fixture.CreateAsync();
        var auction = fixture.Clear();
        var lot = auction.CurrentLot!;
        uint price = lot.StartPrice * 3;
        var reserved = fixture.FillDebitReservations();
        Check.True(!fixture.TryReserveDebit(reserved), "An existing lot may reserve only one slot");

        Check.Equal("Client110BakalBidAccepted", (await fixture.Bid(fixture.Anchor, 1, price)).Outcome);
        Check.Equal(0, fixture.Anchor.Store.PrepareAttempts);
        Check.True(!lot.Settled);
        fixture.Clock.AdvanceSeconds(10);
        Check.True(!await fixture.Step(fixture.Peer), "Full receipt capacity must defer debit");
        Check.Equal(0, fixture.Anchor.Store.PrepareAttempts);
        Check.Equal(100_000_000u, fixture.Anchor.Store.Data.CurrentAssets.Gold);

        fixture.RemoveDebitReservation(reserved);
        fixture.Anchor.Store.PrepareError = new IOException("Injected known failure after reserving a debit slot");
        Check.True(!await fixture.Step(fixture.Peer));
        Check.Equal(1, fixture.Anchor.Store.PrepareAttempts);
        Check.True(fixture.TryReserveDebit(reserved), "Known rollback released its reserved slot");

        fixture.RemoveDebitReservation(reserved);
        fixture.Anchor.Store.PrepareError = null;
        Check.True(await fixture.Step(fixture.Peer));
        Check.Equal(1, auction.CurrentLotIndex);
        Check.Equal(1, fixture.Anchor.Store.Commits);
        Check.Equal(100_000_000u - price, fixture.Anchor.Store.Data.CurrentAssets.Gold);
        Check.True(fixture.TryReserveDebit(reserved), "Confirmed settlement released its reserved slot");
    }

    private static async Task HeldMemberRewards()
    {
        await using var fixture = await Fixture.CreateAsync();
        long now = fixture.Clock.GetUtcNow().ToUnixTimeSeconds();
        var peer = fixture.Raid.Members[1];
        fixture.Raid.Members.RemoveAt(1);
        fixture.Raid.DisconnectedSlots[(peer.Account, peer.CharacterId)] = new(peer, now + 120);
        fixture.HoldMember(1003, 2, now);
        fixture.HoldMember(1004, 1, now + 120);
        var auction = fixture.Clear();
        Check.True(fixture.Coordinator.HasPendingRewards(fixture.Peer.Context), "Eligible held character must receive flip rewards");
        foreach (ushort id in new ushort[] { 1003, 1004 })
            Check.True(!fixture.Coordinator.HasPendingRewards((await fixture.NewPlayerAsync(id)).Context));
        uint price = auction.CurrentLot!.StartPrice;
        await fixture.Bid(fixture.Anchor, 0, price);
        await fixture.Coordinator.FlushPendingRewardsIfReadyAsync(fixture.Peer.Context, 0, default);
        await fixture.Coordinator.FlushPendingRewardsIfReadyAsync(fixture.Peer.Context, 0, default);
        var flip = fixture.Delivered.Single(grant => grant.ContentCode == "bakal_raid_flip" && grant.DeliveryKey.EndsWith(":1002"));
        Check.Equal((10336284u, 197u), flip.Items[0]);
        Check.Equal((10336285u, 31u), flip.Items[1]);
        Check.Equal((10337789u, 66u), flip.Items[2]);
        Check.Equal(1, flip.Items.Count(item => item.ItemId == 10336284u));
        Check.Equal(1, flip.Items.Count(item => item.ItemId == 10336285u));
        Check.Equal(price, fixture.Delivered.Single(grant => grant.ContentCode == "bakal_raid_auction_dividend").Gold);
    }

    private static async Task MillisecondBreakPrecision()
    {
        await using var fixture = await Fixture.CreateAsync(breakSeconds: 1);
        fixture.Clock.AdvanceMilliseconds(650);
        var auction = fixture.Clear();
        auction.SetDueAfterSeconds(fixture.Clock.GetUtcNow().ToUnixTimeMilliseconds(), 10);
        uint price = auction.CurrentLot!.StartPrice;
        Check.Equal("Client110BakalBidAccepted", (await fixture.Bid(fixture.Anchor, 0, price)).Outcome);

        // 出价重置 10s 倒计时：9999ms 未到，10000ms 精确结标进入 1s 件间休息
        fixture.Clock.AdvanceMilliseconds(9_999);
        Check.True(!await fixture.Step(fixture.Peer), "Lot must not settle 1ms before its millisecond deadline");
        fixture.Clock.AdvanceMilliseconds(1);
        Check.True(await fixture.Step(fixture.Peer), "Lot must settle right at its 10000ms deadline");
        Check.True(auction.InBreak, "Lot settlement with breakSeconds=1 must enter break");
        Check.Equal(0, auction.CurrentLotIndex);

        // 1s 休息同样精确到毫秒，不会因整秒截断拖尾到 1.6~2.0s
        fixture.Clock.AdvanceMilliseconds(999);
        Check.True(!await fixture.Step(fixture.Peer), "Break must not finish 1ms early");
        fixture.Clock.AdvanceMilliseconds(1);
        Check.True(await fixture.Step(fixture.Peer), "Break must finish at exact 1000ms");
        Check.True(!auction.InBreak);
        Check.Equal(1, auction.CurrentLotIndex);
    }

    private static async Task NextLotPublishedBeforeConcurrentMailFlush()
    {
        await using var fixture = await Fixture.CreateAsync(breakSeconds: 0);
        var auction = fixture.Clear();
        uint price = auction.CurrentLot!.StartPrice;
        Check.Equal("Client110BakalBidAccepted", (await fixture.Bid(fixture.Anchor, 0, price)).Outcome);

        var nextLotSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bothMailsInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseMails = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int mailEntered = 0;

        fixture.Peer.OnSend = frame =>
        {
            if (frame.Opcode == Client110BakalRaidPackets.BiddingStartNoticeOpcode)
                nextLotSent.TrySetResult();
            return ValueTask.CompletedTask;
        };
        fixture.BeforeRewardDelivery = async () =>
        {
            // 进入发邮回调前，下一件 N2067 必须已经推送给团员，不被发邮写库阻塞
            Check.True(nextLotSent.Task.IsCompleted, "Next lot N2067 must be published before mail delivery begins");
            if (Interlocked.Increment(ref mailEntered) >= 2)
                bothMailsInFlight.TrySetResult();
            await releaseMails.Task;
        };

        fixture.Clock.AdvanceSeconds(10);
        Task<bool> settleTask = fixture.Step(fixture.Peer).AsTask();
        try
        {
            await nextLotSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await bothMailsInFlight.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            releaseMails.TrySetResult();
        }
        Check.True(await settleTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Check.Equal(1, auction.CurrentLotIndex);
        Check.Equal(1, fixture.Delivered.Count(grant => grant.ContentCode == "bakal_raid_auction"));
        Check.Equal(1, fixture.Delivered.Count(grant => grant.ContentCode == "bakal_raid_auction_dividend"));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private const uint RaidId = 321;
        public const uint HoldSeconds = 30;
        private static readonly LocalCharacterStats TestStats = new(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        private readonly List<GameSession> _sessions = [];
        private readonly Dictionary<Guid, RouteContext> _contexts = [];
        public Client110BakalRaidTests.ManualTimeProvider Clock { get; } = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        public Coord Coordinator { get; private set; } = null!;
        public Coord.BakalRaidInstance Raid { get; private set; } = null!;
        public Player Anchor { get; private set; } = null!;
        public Player Peer { get; private set; } = null!;
        public List<Client110LegionRewardGrant> Delivered { get; } = [];
        public Func<Task>? BeforeRewardDelivery { get; set; }

        public static async Task<Fixture> CreateAsync(bool enableTimer = false, uint breakSeconds = 0, bool nativeEnding = false)
        {
            var fixture = new Fixture();
            fixture.Coordinator = new(new(Clock: fixture.Clock, EnableInvaderWaveTimer: false, EventDrivenEndingEnabled: nativeEnding,
                    EnableAuctionTimer: enableTimer, AuctionBidSeconds: 10, AuctionBreakSeconds: breakSeconds, ReconnectHoldSeconds: HoldSeconds),
                rewardGranter: async (_, grant, _) =>
                {
                    if (fixture.BeforeRewardDelivery is { } beforeDelivery)
                        await beforeDelivery();
                    lock (fixture.Delivered)
                        fixture.Delivered.Add(grant);
                    return true;
                });
            fixture.Anchor = await fixture.NewPlayerAsync(1001);
            fixture.Peer = await fixture.NewPlayerAsync(1002);
            var dungeons = fixture.Field<ImmutableArray<Client110BakalDungeonSpec>>("_dungeons");
            long now = fixture.Clock.GetUtcNow().ToUnixTimeSeconds();
            fixture.Raid = new(RaidId, "Test"u8.ToArray(), false, 0, 0, fixture.Member(fixture.Anchor), dungeons, now);
            fixture.Raid.Members.Add(fixture.Member(fixture.Peer));
            fixture.Raid.StartRaid(now, 3600);
            foreach (var member in fixture.Raid.Members)
                member.ClearedDungeonCount = 2;
            fixture.Field<Dictionary<uint, Coord.BakalRaidInstance>>("_raidsByWireId").Add(RaidId, fixture.Raid);
            var map = fixture.Field<Dictionary<Guid, uint>>("_sessionToRaidId");
            map.Add(fixture.Anchor.Context.Session.Id, RaidId);
            map.Add(fixture.Peer.Context.Session.Id, RaidId);
            return fixture;
        }

        public void HoldMember(ushort id, byte clearCount, long expires)
        {
            var member = new Coord.BakalMemberRecord(Guid.NewGuid(), AccountName(id), id, "Test", "Test"u8.ToArray(),
                0, 0, 110, 1, (byte)(id - 1001)) { ClearedDungeonCount = clearCount };
            Raid.DisconnectedSlots[(member.Account, member.CharacterId)] = new(member, expires);
        }

        public async Task<Player> NewPlayerAsync(ushort id, FaultStore? store = null, int channel = Client110BakalRaidPackets.ChannelId)
        {
            var assetsStore = store ?? new();
            var session = new GameSession(32, new LocalCommerceExecutor(assetsStore, new Client110BakalRaidTests.DummyCommerceCatalog(), new Templates(), new SeedExecutor()));
            _sessions.Add(session);
            var character = store is null
                ? new LocalCharacter(id, 0, "Test", 0, 110, 1700000000, 1, TestStats,
                    152, 1, 500, 220, 0, 0, new string('0', 64)) { Gameplay = LocalGameplayProfile.Empty with { Initialized = true } }
                : store.Data.Account.Selected!;
            if (channel != Client110BakalRaidPackets.ChannelId)
                character = character with { Town = 1, Area = 1 };
            long epoch = store is null ? 1 : store.Data.Account.Epoch + 1;
            var account = new LocalAccountSnapshot(AccountName(id), session.Id, epoch, LocalEntryPhase.TownReady, [character], character);
            var assets = store is null
                ? new LocalAssetsSnapshot(session.Id, epoch, id, character.Revision, []) { Gold = 100_000_000 }
                : store.Data.CurrentAssets with { Owner = session.Id, Epoch = epoch };
            assetsStore.Data.Seed(account, assets);
            await session.SubmitAsync(new Seed(account, assets));
            var player = new Player(assetsStore);
            player.Context = new RouteContext(session, (raw, _) => player.OnSend?.Invoke(
                PacketCodec.Decode(raw.ToArray(), TransportKind.Game, PacketDirection.ServerToClient)) ?? ValueTask.CompletedTask,
                (kind, _) => { player.OnResult?.Invoke(kind); return ValueTask.CompletedTask; })
            {
                AuthenticatedAccount = account.Account,
                ChannelId = channel,
                Client110Bridge = true,
                FindOnlinePeer = sid => _contexts.GetValueOrDefault(sid)
            };
            _contexts.Add(session.Id, player.Context);
            return player;
        }

        public Coord.BakalAuctionState Clear()
        {
            typeof(Coord).GetMethod("CompleteRaidAndOpenAuctionLocked", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(Coordinator, [Raid, new List<(ushort, byte[])>(), false]);
            Raid.Auction!.LotDueUnixSec = Clock.GetUtcNow().ToUnixTimeSeconds() + 10;
            return Raid.Auction;
        }

        public Coord.BakalCardCompletion ClearForMovie()
        {
            typeof(Coord).GetMethod("CompleteRaidAndOpenAuctionLocked", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(Coordinator, [Raid, new List<(ushort, byte[])>(), true]);
            return Raid.CardCompletion!;
        }

        public Coord.BakalCardCompletion SetLastStrikeCompletion()
        {
            var completion = new Coord.BakalCardCompletion
            {
                MovieNotices = [(588, new byte[10]), (574, new byte[] { 3, 0 })]
            };
            Raid.CardCompletion = completion;
            return completion;
        }

        public Task TeleportLastStrike(RouteContext route, Coord.BakalCardCompletion completion)
        {
            var teleport = typeof(Coord).GetMethod("TeleportToCampAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            return ((ValueTask)teleport.Invoke(Coordinator,
                [route, (ushort)2, (ushort)0, CancellationToken.None, null, null, completion])!).AsTask();
        }

        public ValueTask<RouteResult> Bid(Player player, byte kind, uint price) => Coordinator.HandleBidAsync(
            new(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110BakalRaidPackets.BiddingBidOpcode, 7, false,
                new PacketWriter().U8(kind).U32(price).Bytes(), []), player.Context, default);

        public ValueTask<bool> Step(Player player) => Coordinator.AdvanceAuctionTimerAsync(player.Context, 0, default);
        public bool RaidExists => Field<Dictionary<uint, Coord.BakalRaidInstance>>("_raidsByWireId").ContainsKey(RaidId);
        public ValueTask<RouteResult> Rejoin(Player player)
        {
            var route = Client110BakalRaidModule.Routes([], new(), Coordinator)
                .Single(r => r.Key.Opcode == Client110BakalRaidPackets.RejoinOpcode);
            return route.Value.HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1,
                Client110BakalRaidPackets.RejoinOpcode, 8, false, new PacketWriter(4).U32(RaidId).Bytes(), []),
                player.Context, default);
        }
        public ValueTask<RouteResult> TownReady(Player player) => Client110BakalRaidModule.WrapGameplayBridge(Coordinator, new ReadyTown())
            .HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 120, 9, false, [], []), player.Context, default);

        public Coord.BakalAuctionLot FillDebitReservations()
        {
            int capacity = (int)typeof(Coord).GetField("MaxPendingAuctionDebits", BindingFlags.Static | BindingFlags.NonPublic)!
                .GetRawConstantValue()!;
            var first = new Coord.BakalAuctionLot(1, 1, 1, false, 0);
            Check.True(TryReserveDebit(first));
            for (int i = 1; i < capacity; i++)
            {
                if (!TryReserveDebit(new(1, 1, 1, false, 0)))
                    throw new InvalidOperationException($"Unable to prime debit reservation {i} of {capacity}");
            }
            Check.True(!TryReserveDebit(new(1, 1, 1, false, 0)), "The receipt queue must be bounded");
            return first;
        }

        public bool TryReserveDebit(Coord.BakalAuctionLot lot)
        {
            var auction = new Coord.BakalAuctionState([lot], [], 0);
            var payout = new Coord.BakalAuctionPayout(1, 1, 0, 1, 1, 1, 1400, Guid.Empty, AccountName(1400), [], []);
            lock (Field<object>("_gate"))
                return (bool)typeof(Coord).GetMethod("TryReserveAuctionDebitLocked", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(Coordinator, [auction, lot, payout])!;
        }

        public void RemoveDebitReservation(Coord.BakalAuctionLot lot)
        {
            lock (Field<object>("_gate"))
                typeof(Coord).GetMethod("RemovePendingAuctionDebitLocked", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(Coordinator, [lot]);
        }

        public void StartTimer() => typeof(Coord).GetMethod("StartAuctionTimerLoop", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(Coordinator, [RaidId, Anchor.Context]);
        private T Field<T>(string name) => (T)typeof(Coord).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Coordinator)!;
        private static string AccountName(ushort id) => $"cloud:{id}";
        private Coord.BakalMemberRecord Member(Player player)
        {
            ushort id = player.Store.Data.Account.Selected!.Id;
            return new(player.Context.Session.Id, AccountName(id), id, "Test", "Test"u8.ToArray(), 0, 0, 110, 1, (byte)(id - 1001));
        }

        public async ValueTask DisposeAsync()
        {
            lock (Field<object>("_gate"))
            {
                Raid.Auction?.StopTimer();
                Raid.StopEmptyHoldTimer();
            }
            foreach (var session in _sessions)
                await session.DisposeAsync();
        }
    }

    private sealed class ReadyTown : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult("TownReadyFixture"));
    }

    private sealed class Player(FaultStore store)
    {
        public FaultStore Store { get; } = store;
        public RouteContext Context { get; set; } = null!;
        public Func<WirePacket, ValueTask>? OnSend { get; set; }
        public Action<string>? OnResult { get; set; }
    }

    private sealed class Templates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template) => null;
    }

    private sealed record Seed(params IModuleState[] States) : SessionCommand;
    private sealed record SeedOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class SeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is Seed seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.States.ToImmutableArray())))
                : throw new NotSupportedException(command.GetType().Name);
    }

    private sealed class FaultStore : ILocalAssetsStore
    {
        public Client110BakalRaidTests.InMemoryBakalMailStore Data { get; } = new();
        public IOException? PrepareError { get; set; }
        public IOException? CommitError { get; set; }
        public IOException? ReadError { get; set; }
        public Func<Task>? BeforeRead { get; set; }
        public bool CommitBeforeError { get; set; }
        public int PrepareAttempts { get; private set; }
        public int ReadAttempts { get; private set; }
        public int Commits { get; private set; }

        public async Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            ReadAttempts++;
            if (BeforeRead is { } wait)
                await wait();
            if (ReadError is { } error)
                throw error;
            return await Data.ReadAssetsAsync(expected, token);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
            LocalAssetsSnapshot next, CancellationToken token) => Data.PrepareAssetsAsync(expected, before, next, token);

        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
        {
            PrepareAttempts++;
            if (PrepareError is { } error)
                throw error;
            var write = await Data.PrepareGameplayChangeAsync(expected, before, nextCharacter, next, token);
            return new FaultWrite(this, write);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareTownSceneGameplayChangeAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, LocalChannelTownScene scene, CancellationToken token)
            => PrepareGameplayChangeAsync(expected, before, nextCharacter, next, token);

        private sealed class FaultWrite(FaultStore store, IPreparedLocalAssetsWrite inner) : IPreparedLocalAssetsWrite
        {
            public LocalAssetsSnapshot ProposedAssets => inner.ProposedAssets;
            public LocalAccountSnapshot ProposedAccount => inner.ProposedAccount;

            public void Commit()
            {
                if (store.CommitError is null || store.CommitBeforeError)
                {
                    inner.Commit();
                    store.Commits++;
                }
                if (store.CommitError is { } error)
                    throw error;
            }
            public void Dispose() => inner.Dispose();
        }
    }
}
