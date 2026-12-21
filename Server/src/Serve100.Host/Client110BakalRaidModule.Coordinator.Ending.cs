using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110BakalRaidModule
{
    public sealed partial class Client110BakalRaidCoordinator
    {
        private const byte RaidStateMoviePresentation = 3;
        private const byte RaidStateCardPresentation = 4;
        private const byte RaidStateAuctionPresentation = 8;
        private const byte RaidStateAuctionBid = 9;
        private const byte RaidStateAuctionBreak = 10;
        // A stuck or disconnected client must not stop the raid's ending.
        private static readonly TimeSpan EndingCampReadyGrace = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan LastStrikeBannerLead = TimeSpan.FromMilliseconds(2300);

        /// <summary>巴卡尔攻坚战全团通关时对每名在线成员触发的回调（用于成长支援 851 等全团通关任务结算）。</summary>
        internal Func<RouteContext, ushort, uint, CancellationToken, ValueTask>? OnRaidClearedMember { get; set; }

        internal IClient110DumplingHouseStore? DumplingHouse { get; set; }

        private async ValueTask NotifyRaidClearedMembersAsync(
            RouteContext reference,
            ushort sequence,
            uint wireRaidId,
            IReadOnlyList<Guid>? memberSessionsOverride,
            CancellationToken token)
        {
            var callback = OnRaidClearedMember;
            if ((callback is null && DumplingHouse is null) || wireRaidId == 0u)
                return;

            List<Guid> sessions;
            long started;
            lock (_gate)
            {
                if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid) || raid.GrowthSupportClearNotified)
                    return;
                raid.GrowthSupportClearNotified = true;
                started = raid.StartedAtUnixSec;
                sessions = memberSessionsOverride is { Count: > 0 }
                    ? [.. memberSessionsOverride]
                    : raid.Members.Select(m => m.SessionId).ToList();
            }

            foreach (Guid sid in sessions)
            {
                var peer = ResolveOnlineMemberContext(reference, sid);
                if (peer is null || !peer.Session.Snapshot.Active)
                    continue;
                try
                {
                    if (callback is not null) await callback(peer, sequence, BakalFinalStrikeDungeonId, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // 单成员活动进度同步失败绝不能影响巴卡尔团本主结算与发奖流程
                }
                if (DumplingHouse is {} store && started > 0 && peer.Session.Snapshot.Get<LocalAccountSnapshot>() is {} account)
                {
                    try { await store.CreditCompletionAsync(account, $"bakal:{wireRaidId}:{started}", 60, token); }
                    catch (Exception ex) when (ex is LocalEntryLeaseException or LocalEntryPersistenceException)
                    { await peer.RecordResultAsync("DumplingCreditDeferred", ex.GetType().Name); }
                }
            }
        }

        internal async ValueTask StartLastStrikeEndingAsync(RouteContext reference, uint wireRaidId, CancellationToken token)
        {
            lock (_gate)
            {
                if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid)
                    || !IsLastStrikeEndingDueLocked(raid, reference, token))
                    return;

                var recipients = ResolveLastStrikeTargets(raid, reference).Select(peer => peer.Session.Id).ToArray();
                // The real palace kill already established victory. Complete the presentation
                // once for its actual participants, without fabricating a dummy death report.
                raid.LastBlowUnlockedUnixSec = 0;
                raid.ClearedDungeons.Add(BakalFinalStrikeDungeonId);
                raid.DungeonStates[BakalFinalStrikeDungeonId] = DungeonStateCleared;
                foreach (var member in raid.Members)
                    if (recipients.Contains(member.SessionId))
                        member.ClearedDungeonCount++;
                foreach (var party in raid.Parties)
                    if (party.ActiveDungeonId == BakalFinalStrikeDungeonId)
                        party.ActiveDungeonId = 0;
                CompleteRaidAndOpenAuctionLocked(raid,
                    [
                        (Client110BakalRaidPackets.DungeonStatesNoticeOpcode, BuildDungeonStatesN572(raid)),
                        (Client110BakalRaidPackets.RaidChangedNoticeOpcode,
                            Client110BakalRaidPackets.RaidChanged110Members(raid.WireRaidId, BuildMembers110(raid)))
                    ], waitForEndingMovie: true);
                raid.CardCompletion!.InRoomEndingRecipients.UnionWith(recipients);
            }
            // Completing the raid cancels the preceding presentation timer's token.
            await RecordAuctionDiagnosticAsync(reference, "Client110BakalLastStrikeBannerDue", $"raid={wireRaidId}; readyDelayMs=21260");
            await NotifyRaidClearedMembersAsync(reference, 0, wireRaidId, memberSessionsOverride: null, CancellationToken.None);
            await PublishEndingPresentationAsync(wireRaidId, reference, 0);
        }

        private bool IsCurrentEndingRecipient(RouteContext peer, BakalCardCompletion completion)
        {
            lock (_gate)
                return peer.Session.Snapshot.Active && TryFindSessionRaidLocked(peer.Session.Id, out var raid)
                    && ReferenceEquals(raid.CardCompletion, completion);
        }

        private async ValueTask PublishInRoomMovieAndCampAsync(
            RouteContext peer, BakalCardCompletion completion, ushort sequence,
            byte[] area, byte[] town, CancellationToken token)
        {
            bool Current() => IsCurrentEndingRecipient(peer, completion);
            if (!Current()) throw new OperationCanceledException("Ending recipient changed");
            foreach (var (opcode, body) in completion.MovieNotices)
            {
                if (opcode == Client110BakalRaidPackets.StateNoticeOpcode) continue;
                if (!Current()) throw new OperationCanceledException("Ending recipient changed");
                await SendEndingNoticeAsync(peer, opcode, sequence, body, token);
            }
            byte[] banner = EncodeNotice(Client110BakalRaidPackets.StateNoticeOpcode, sequence,
                Client110BakalRaidPackets.State(2, 2));
            using (var writtenDeadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                writtenDeadline.CancelAfter(TimeSpan.FromSeconds(2));
                await peer.SendCompletedAsync!(banner, Current, writtenDeadline.Token);
            }
            await Task.Delay(LastStrikeBannerLead, _clock, token);
            if (!Current()) throw new OperationCanceledException("Ending recipient changed");

            // Native state 3 skips an already active banner. Queue it with the synchronous
            // scene switch; no storage/session awaits may separate these three frames.
            var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate) completion.MovieCampInFlight.Add(peer.Session.Id);
            bool queued = peer.TrySendProjection!(
                [EncodeNotice(Client110BakalRaidPackets.StateNoticeOpcode, sequence,
                    Client110BakalRaidPackets.State(RaidStateMoviePresentation, 0)), area, town], Current, () =>
                {
                    lock (_gate)
                    {
                        completion.MovieCampInFlight.Remove(peer.Session.Id);
                        if (Current())
                        {
                            completion.MovieRecipients.Add(peer.Session.Id);
                            completion.MovieDueUnixSec ??= _clock.GetUtcNow().ToUnixTimeSeconds() + Math.Max(1u, _options.EndingMovieSeconds);
                            completion.CampReturned.Add(peer.Session.Id);
                        }
                    }
                    written.TrySetResult();
                });
            if (!queued)
            {
                lock (_gate) completion.MovieCampInFlight.Remove(peer.Session.Id);
                throw new IOException("Last-strike movie/camp batch was rejected");
            }
            // A timeout is an unknown write outcome: keep the in-flight marker until the
            // writer acknowledges or this session is replaced. Never send a competing return.
            await written.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
            await RecordAuctionDiagnosticAsync(peer, "Client110BakalLastStrikeMovieCampWritten", "batch=574/3,23,24; bannerLeadMs=2300");
        }

        public async ValueTask<RouteResult> HandleEndingMovieAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte action = Client110BakalRaidPackets.ReadEndingMovie(packet.Body);
            Guid sessionId = context.Session.Id;
            uint wireRaidId = 0;
            BakalCardCompletion? completion = null;
            lock (_gate)
            {
                if (_options.EventDrivenEndingEnabled && action <= 1
                    && TryFindSessionRaidLocked(sessionId, out var raid) && raid.StateRaw == RaidStateCleared)
                {
                    wireRaidId = raid.WireRaidId;
                    completion = raid.CardCompletion;
                }
            }

            if (wireRaidId == 0)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.AckRejected(1), token);
                return new("Client110BakalEndingMovieRejected");
            }

            await SendAckAsync(context, packet, Client110BakalRaidPackets.AckAccepted(), token);
            if (completion is not null)
            {
                // The window may respond immediately after receiving N574(3), before its send returns.
                await completion.AdvanceGate.WaitAsync(token);
                try
                {
                    bool sendSkip = false;
                    lock (_gate)
                    {
                        if (TryFindSessionRaidLocked(sessionId, out var raid)
                            && ReferenceEquals(raid.CardCompletion, completion) && completion.MovieRecipients.Contains(sessionId)
                            && !completion.MovieEnded)
                        {
                            if (action == 0)
                                sendSkip = true;
                            else
                                completion.MovieFinishRequested = true;
                        }
                    }
                    if (sendSkip)
                        await SendEndingNoticeAsync(context, Client110BakalRaidPackets.SkipEndingMovieNoticeOpcode, packet.Sequence, [], token);
                }
                finally { completion.AdvanceGate.Release(); }
            }

            await TryOpenAuctionAfterCardsAsync(wireRaidId, context, token);

            return new("Client110BakalEndingMovieAccepted", $"action={action}");
        }

        private async ValueTask PublishEndingPresentationAsync(uint wireRaidId, RouteContext reference, ushort sequence)
        {
            StartEndingTimerLoop(wireRaidId, reference);
            await TryOpenAuctionAfterCardsAsync(wireRaidId, reference, CancellationToken.None);
        }

        private async ValueTask PublishEndingMovieToMemberAsync(uint wireRaidId, BakalCardCompletion completion, RouteContext peer)
        {
            try
            {
                foreach (var (opcode, body) in completion.MovieNotices)
                    await SendEndingNoticeAsync(peer, opcode, 0, body, CancellationToken.None);
                long due;
                lock (_gate)
                {
                    completion.MovieRecipients.Add(peer.Session.Id);
                    // 回营后直接播放影片的路径没有 N574(2,2)，初次 N588 仍保留在奖励窗口的数据中。
                    completion.ResultRecipients.Add(peer.Session.Id);
                    completion.MovieDueUnixSec ??= _clock.GetUtcNow().ToUnixTimeSeconds() + Math.Max(1u, _options.EndingMovieSeconds);
                    due = completion.MovieDueUnixSec.Value;
                }
                await RecordAuctionDiagnosticAsync(peer, "Client110BakalMovieNoticeQueued",
                    $"raid={wireRaidId}; result=588; start=574/3; due={due}");
            }
            catch (Exception error)
            {
                await RecordAuctionDiagnosticAsync(peer, "Client110BakalEndingMovieSendFailed", error.Message);
            }
        }

        private async ValueTask<bool> ReplayEndingPresentationAsync(RouteContext context, ushort sequence, CancellationToken token)
        {
            uint wireRaidId;
            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid) || raid.CardCompletion is null)
                    return false;
                wireRaidId = raid.WireRaidId;
            }

            StartEndingTimerLoop(wireRaidId, context);
            await TryOpenAuctionAfterCardsAsync(wireRaidId, context, token);
            return true;
        }

        private bool IsEndingCampLocation(SessionSnapshot snapshot)
            => snapshot.Get<LocalDungeonState>() is not { Phase: not LocalDungeonPhase.Idle }
                && snapshot.Get<LocalChannelState>() is
                    { Kind: LocalChannelKind.SpecialLobby, Ready: true, PendingPlacement: false, Position: { } position }
                && position.Town == _options.TownId && position.Area == Client110BakalRaidPackets.MainBaseAreaId;

        private static bool HasEndingCampRecovery(SessionSnapshot snapshot)
            => snapshot.Get<LocalAccountSnapshot>() is { } account && snapshot.Get<LocalTownRecovery>()?.Current(account) == true;

        private bool IsEndingCampReady(SessionSnapshot snapshot)
            => IsEndingCampLocation(snapshot) && !HasEndingCampRecovery(snapshot);

        private void MarkEndingCampReturnSent(RouteContext context)
        {
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid) && raid.CardCompletion is { } completion)
                {
                    completion.CampReturnStarted.Add(context.Session.Id);
                    completion.CampReturned.Add(context.Session.Id);
                }
            }
        }

        private async ValueTask HandleEndingCampReadyAsync(RouteContext context, CancellationToken token)
        {
            if (!IsEndingCampReady(context.Session.Snapshot))
                return;

            uint wireRaidId;
            bool campReady = false;
            bool lateAuction = false;
            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid))
                    return;
                if (raid.CardCompletion is { } completion)
                {
                    if (completion.CampReturnStarted.Contains(context.Session.Id))
                        campReady = completion.CampReady.Add(context.Session.Id);
                }
                else if (raid.PendingEndingAuctionSessions.Contains(context.Session.Id))
                    lateAuction = true;
                else return;
                wireRaidId = raid.WireRaidId;
            }
            if (campReady)
                await RecordAuctionDiagnosticAsync(context, "Client110BakalCampReturnReady", $"raid={wireRaidId}; source=C35");
            if (lateAuction)
            {
                await ReplayAuctionIfOpenAsync(wireRaidId, context, 0, token, endingCampConfirmed: true);
                return;
            }
            await TryOpenAuctionAfterCardsAsync(wireRaidId, context, token);
        }

        private async ValueTask AdvanceEndingPresentationAsync(uint wireRaidId, RouteContext reference)
        {
            BakalCardCompletion completion;
            RouteContext[] returns;
            lock (_gate)
            {
                if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid) || raid.CardCompletion is not { } current)
                    return;
                completion = current;
                returns = ResolveEndingMembers(raid, reference)
                    .Where(peer => !completion.CampReturned.Contains(peer.Session.Id)
                        && !completion.MovieCampInFlight.Contains(peer.Session.Id)).ToArray();
            }

            await Task.WhenAll(returns.Select(async peer =>
            {
                try
                {
                    bool alreadyAtCamp;
                    bool alreadyReady = false;
                    lock (_gate)
                    {
                        // A failed transmit may have already changed the server position. Retry the return in that case.
                        var snapshot = peer.Session.Snapshot;
                        alreadyAtCamp = completion.CampReturnAttempted.Add(peer.Session.Id) && IsEndingCampLocation(snapshot);
                        if (alreadyAtCamp)
                        {
                            completion.CampReturnStarted.Add(peer.Session.Id);
                            completion.CampReturned.Add(peer.Session.Id);
                            if (!HasEndingCampRecovery(snapshot))
                                alreadyReady = completion.CampReady.Add(peer.Session.Id);
                        }
                    }
                    if (alreadyAtCamp)
                    {
                        if (alreadyReady)
                            await RecordAuctionDiagnosticAsync(peer, "Client110BakalCampReturnReady", $"raid={wireRaidId}; source=already-in-main-base");
                        return;
                    }

                    await RecordAuctionDiagnosticAsync(peer, "Client110BakalCampReturnStarted", $"raid={wireRaidId}; area={Client110BakalRaidPackets.MainBaseAreaId}");
                    bool inRoomEnding;
                    lock (_gate)
                        inRoomEnding = completion.InRoomEndingRecipients.Remove(peer.Session.Id)
                            && peer.Session.Snapshot.Get<LocalDungeonState>() is
                                { Phase: LocalDungeonPhase.Ready, Definition.Id: BakalFinalStrikeDungeonId, Room.MapId: 100007772u }
                            && peer.SendCompletedAsync is not null && peer.TrySendProjection is not null;
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(inRoomEnding ? 10 : 2));
                    var assets = await ReturnActiveDungeonIfAnyAsync(peer, 0, deadline.Token);
                    lock (_gate)
                        completion.CampReturnStarted.Add(peer.Session.Id);
                    await TeleportToCampAsync(peer, Client110BakalRaidPackets.MainBaseAreaId, 0, deadline.Token, assets,
                        onTownNoticeSent: () => MarkEndingCampReturnSent(peer), inRoomEnding: inRoomEnding ? completion : null);
                }
                catch (Exception error)
                {
                    lock (_gate)
                    {
                        if (!completion.CampReturned.Contains(peer.Session.Id)
                            && !completion.MovieCampInFlight.Contains(peer.Session.Id))
                        {
                            completion.CampReturnStarted.Remove(peer.Session.Id);
                            completion.CampReady.Remove(peer.Session.Id);
                        }
                    }
                    await RecordAuctionDiagnosticAsync(peer, "Client110BakalEndingCampReturnFailed", error.Message);
                }
            }));

            RouteContext[] movieRecipients;
            lock (_gate)
            {
                if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid) || !ReferenceEquals(raid.CardCompletion, completion))
                    return;
                UpdateMovieCompletionLocked(completion);
                var online = ResolveEndingMembers(raid, reference);
                var ready = online.Where(peer => completion.CampReturned.Contains(peer.Session.Id)
                    && completion.CampReady.Contains(peer.Session.Id) && IsEndingCampReady(peer.Session.Snapshot)).ToArray();
                if (!completion.MovieEnded && completion.MovieDueUnixSec is null && ready.Length != 0)
                {
                    var now = _clock.GetUtcNow();
                    completion.CampReadyDeadline ??= now + EndingCampReadyGrace;
                    if (ready.Length < online.Length && now < completion.CampReadyDeadline)
                        return;
                }
                movieRecipients = completion.MovieEnded ? [] : ready
                    .Where(peer => !completion.MovieRecipients.Contains(peer.Session.Id)).ToArray();
            }

            await Task.WhenAll(movieRecipients.Select(peer => PublishEndingMovieToMemberAsync(wireRaidId, completion, peer).AsTask()));

            RouteContext[] recipients;
            lock (_gate)
            {
                if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid) || !ReferenceEquals(raid.CardCompletion, completion))
                    return;
                UpdateMovieCompletionLocked(completion);
                if (!completion.MovieEnded)
                    return;
                recipients = ResolveEndingMembers(raid, reference)
                    .Where(peer => completion.CampReturned.Contains(peer.Session.Id)
                        && completion.CampReady.Contains(peer.Session.Id) && IsEndingCampReady(peer.Session.Snapshot)
                        && !completion.CardRecipients.Contains(peer.Session.Id)
                        && completion.CardsSending.Add(peer.Session.Id)).ToArray();
            }

            await Task.WhenAll(recipients.Select(async peer =>
            {
                try
                {
                    bool closeMovie;
                    bool restoreResult;
                    lock (_gate)
                    {
                        closeMovie = completion.MovieRecipients.Contains(peer.Session.Id) && !completion.MovieCloseRecipients.Contains(peer.Session.Id);
                        restoreResult = !completion.ResultRecipients.Contains(peer.Session.Id);
                    }
                    if (closeMovie)
                    {
                        await SendEndingNoticeAsync(peer, Client110BakalRaidPackets.StateNoticeOpcode, 0,
                            Client110BakalRaidPackets.State(RaidStateCleared, 0), CancellationToken.None);
                        lock (_gate) completion.MovieCloseRecipients.Add(peer.Session.Id);
                    }
                    // 房内横幅 N574(2,2) 清空 N588 结果，影片结束后重连的成员也没有该记录。
                    // 只补发通关时冻结的秒数，不重启影片、重算奖励或重复发送成功横幅。
                    if (restoreResult)
                    {
                        await SendEndingNoticeAsync(peer, Client110BakalRaidPackets.ResultNoticeOpcode, 0,
                            Client110BakalRaidPackets.RewardWindowResult110(completion.ClearSeconds), CancellationToken.None);
                        lock (_gate) completion.ResultRecipients.Add(peer.Session.Id);
                    }
                    foreach (byte[] cardsNotice in completion.CardNotices)
                        await SendEndingNoticeAsync(peer, Client110BakalRaidPackets.RewardCardsNoticeOpcode, 0, cardsNotice, CancellationToken.None);
                    if (completion.PreparedAuction is { } auction)
                        await SendEndingNoticeAsync(peer, Client110BakalRaidPackets.BiddingItemsNoticeOpcode, 0,
                            Client110BakalRaidPackets.BiddingItems110(auction.WireItems), CancellationToken.None);
                    await SendEndingNoticeAsync(peer, Client110BakalRaidPackets.StateNoticeOpcode, 0,
                        Client110BakalRaidPackets.State(RaidStateCardPresentation, 0), CancellationToken.None);
                    lock (_gate)
                    {
                        completion.CardRecipients.Add(peer.Session.Id);
                        if (completion.PreparedAuction is not null)
                            completion.AuctionPreviewRecipients.Add(peer.Session.Id);
                        if (completion.PreparedAuction is null
                            || TryFindSessionRaidLocked(peer.Session.Id, out var raid)
                                && raid.FindMember(peer.Session.Id) is { } member && IsRewardEligible(member))
                            StartCardDeadlineLocked(completion, _clock.GetUtcNow().ToUnixTimeSeconds());
                    }
                    await RecordAuctionDiagnosticAsync(peer, "Client110BakalCardsPresented",
                        $"raid={wireRaidId}; queued=true; auctionItems={completion.PreparedAuction?.WireItems.Length ?? 0}; due={completion.CardsDueUnixSec}");
                }
                catch (Exception error)
                {
                    await RecordAuctionDiagnosticAsync(peer, "Client110BakalEndingCardsSendFailed", error.Message);
                }
                finally
                {
                    lock (_gate)
                        completion.CardsSending.Remove(peer.Session.Id);
                }
            }));

            lock (_gate)
            {
                if (_raidsByWireId.TryGetValue(wireRaidId, out var raid) && ReferenceEquals(raid.CardCompletion, completion))
                {
                    completion.PresentationSent = ResolveEndingMembers(raid, reference)
                        .All(peer => completion.CardRecipients.Contains(peer.Session.Id));
                }
            }
        }

        private void StartCardDeadlineLocked(BakalCardCompletion completion, long now)
        {
            if (completion.CardsStarted)
                return;
            completion.CardsStarted = true;
            completion.CardsDueUnixSec = now + Math.Max(1u, _options.EndingCardsSeconds);
        }

        // A full outbound queue must not hold the shared ending gate indefinitely.
        private static async ValueTask SendEndingNoticeAsync(RouteContext peer, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            await SendNoticeAsync(peer, opcode, sequence, body, deadline.Token);
        }

        private static RouteContext[] ResolveEndingMembers(BakalRaidInstance raid, RouteContext reference)
            => raid.Members.Select(member => ResolveOnlineMemberContext(reference, member.SessionId))
                .OfType<RouteContext>().Where(peer => peer.Session.Snapshot.Active).ToArray();

        private void UpdateMovieCompletionLocked(BakalCardCompletion completion)
        {
            if (completion.MovieFinishRequested || completion.MovieDueUnixSec is long due && _clock.GetUtcNow().ToUnixTimeSeconds() >= due)
                completion.MovieEnded = true;
        }

        private void StartEndingTimerLoop(uint wireRaidId, RouteContext reference)
        {
            if (!_options.EnableAuctionTimer) return;
            BakalCardCompletion completion;
            CancellationTokenSource timer;
            CancellationToken token;
            lock (_gate)
            {
                if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid)
                    || raid.CardCompletion is not { TimerCts: null } current) return;
                completion = current;
                timer = new CancellationTokenSource();
                token = timer.Token;
                completion.TimerCts = timer;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), _clock, token).ConfigureAwait(false);
                        RouteContext? anchor;
                        lock (_gate)
                        {
                            if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid)
                                || !ReferenceEquals(raid.CardCompletion, completion)) break;
                            anchor = ResolveEndingMembers(raid, reference).FirstOrDefault();
                        }
                        if (anchor is null) break;
                        try { await TryOpenAuctionAfterCardsAsync(wireRaidId, anchor, token).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                        catch (Exception error)
                        {
                            await RecordAuctionDiagnosticAsync(anchor, "Client110BakalEndingAdvanceFailed", error.Message);
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                finally
                {
                    lock (_gate)
                        if (ReferenceEquals(completion.TimerCts, timer)) completion.StopTimer();
                }
            });
        }
    }
}
