using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Native 110CN Account Friend (冒险团好友) persistent module:
/// C1431 (add request), C1432 (accept), C1433 (delete), C1434 (refuse/cancel),
/// C1435 (update memo/group), C1675 (update 4 groups), plus N1364/N1365/N1366/N1690 projections.
/// </summary>
public sealed class Client110AccountFriendModule(
    IClient110AccountFriendStore friendStore,
    Func<DateTimeOffset>? clock = null)
{
    private readonly IClient110AccountFriendStore store = friendStore;
    private const byte DefaultServerGroup = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup;

    public IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes()
    {
        yield return Route(Client110AccountFriendPackets.AddRequestOpcode, new AddRequestHandler(this));
        yield return Route(Client110AccountFriendPackets.AcceptOpcode, new AcceptHandler(this));
        yield return Route(Client110AccountFriendPackets.DeleteOpcode, new DeleteHandler(this));
        yield return Route(Client110AccountFriendPackets.RefuseCancelOpcode, new RefuseCancelHandler(this));
        yield return Route(Client110AccountFriendPackets.UpdateInfoOpcode, new UpdateInfoHandler(this));
        yield return Route(Client110AccountFriendPackets.UpdateGroupOpcode, new UpdateGroupHandler(this));
    }

    public async ValueTask ProjectAllAsync(RouteContext context, ushort sequence, CancellationToken token)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account is null || string.IsNullOrEmpty(account.Account) || !LocalEntryRules.Owns(account, context.Session.Id))
            return;

        if (store is InMemoryClient110AccountFriendStore mem && !string.IsNullOrWhiteSpace(account.Adventure.Name))
            mem.RegisterAdventureName(account.Account, account.Adventure.Name);

        long nowUnix = NowUnix();
        var state = await store.ReadAsync(account.Account, token);
        if (!CurrentLogin(context, account)) return;
        context = BindReplies(context, account);
        await SendGroupsAsync(context, sequence, state, token);
        if (!CurrentLogin(context, account)) return;
        nowUnix = Math.Max(nowUnix, NowUnix());
        await SendFriendsAsync(context, sequence, state, nowUnix, token);
        if (!CurrentLogin(context, account)) return;
        await SendRequestsAsync(context, sequence, state, nowUnix, token);
    }

    public ValueTask RecordDepartureAsync(
        LocalAccountSnapshot prior, Guid previousSession, Func<IReadOnlyList<RouteContext>> peers, CancellationToken token)
        => RecordDepartureAsync(store, prior, previousSession, peers, token, NowUnix());

    public static async ValueTask RecordDepartureAsync(
        IClient110AccountFriendStore friendStore,
        LocalAccountSnapshot prior,
        Guid previousSession,
        Func<IReadOnlyList<RouteContext>> peers,
        CancellationToken token,
        long? nowUnixOverride = null)
    {
        if (prior is not { Phase: not LocalEntryPhase.Exited } || string.IsNullOrEmpty(prior.Account))
            return;

        bool StillOnline() => peers().Any(peer => peer.Session.Id != previousSession
            && peer.Session.Snapshot is { Active: true } snap
            && snap.Get<LocalAccountSnapshot>() is { Phase: not LocalEntryPhase.Exited, Selected: not null } acc
            && LocalEntryRules.Owns(acc, peer.Session.Id)
            && string.Equals(acc.Account, prior.Account, StringComparison.Ordinal));
        if (StillOnline())
            return;

        long nowUnix = nowUnixOverride ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var selfState = await friendStore.ReadAsync(prior.Account, token);
        if (selfState.Friends.IsDefaultOrEmpty)
            return;

        var onlinePeers = peers();
        foreach (var entry in selfState.Friends)
        {
            if (StillOnline()) return;
            var nextFriendState = await friendStore.TouchLastSeenAsync(
                entry.TargetAccount, prior.Account, entry.FriendshipId, nowUnix, token);
            if (!nextFriendState.Friends.Any(f => f.TargetAccount == prior.Account && f.FriendshipId == entry.FriendshipId))
                continue;
            foreach (var peer in onlinePeers)
            {
                if (peer.Session.Id == previousSession || !peer.Client110Bridge
                    || peer.Session.Snapshot is not { Active: true } snap)
                    continue;
                if (snap.Get<LocalAccountSnapshot>() is not { Phase: not LocalEntryPhase.Exited, Selected: not null } acc
                    || !string.Equals(acc.Account, entry.TargetAccount, StringComparison.Ordinal)
                    || !LocalEntryRules.Owns(acc, peer.Session.Id))
                    continue;
                bool Current() => CurrentLogin(peer, acc) && peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not null;
                var frame = BuildFriendsNoticeFrame(peer, 0, nextFriendState, nowUnix, excludedSessionId: previousSession);
                if (peer.TrySendProjection is { } enqueue)
                    enqueue([frame], Current, static () => { });
                else if (Current())
                    await peer.SendAsync(frame, token);
            }
        }
    }

    private static bool CurrentLogin(RouteContext context, LocalAccountSnapshot account)
        => context.Session.Snapshot is { Active: true } live
            && live.Get<LocalAccountSnapshot>() is { } owner && owner.Account == account.Account
            && owner.Epoch == account.Epoch && LocalEntryRules.Owns(owner, context.Session.Id);

    // An ACK can contain a private memo. Recheck the sender before each frame,
    // independently of notifications to the other account after a successful commit.
    private static RouteContext BindReplies(RouteContext context, LocalAccountSnapshot account)
    {
        bool Current() => CurrentLogin(context, account);
        async ValueTask Send(byte[] frame, CancellationToken token)
        {
            if (!Current()) return;
            if (context.SendCompletedAsync is not { } send)
            {
                await context.SendAsync(frame, token);
                return;
            }
            // The connection checks the guard again after waiting in the outbound queue.
            try { await send(frame, Current, token); }
            catch (LocalPlayerProjectionStaleException) { }
        }
        return context with { SendAsync = Send };
    }

    private static Client110AccountFriendWriter Writer(RouteContext context, LocalAccountSnapshot login)
        => new(login, () => CurrentLogin(context, login));

    private long NowUnix() => (clock ?? (() => DateTimeOffset.UtcNow))().ToUnixTimeSeconds();

    private async Task<(string Account, string AdventureName)?> ResolveTargetAsync(
        RouteContext context, string adventureName, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(adventureName))
            return null;
        string trimmed = adventureName.Trim();
        var online = context.Players?.CurrentPlayers() ?? [];
        var live = online.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.Account.Adventure.Name)
            && string.Equals(p.Account.Adventure.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (live is not null)
            return (live.Account.Account, live.Account.Adventure.Name!);
        return await store.FindByAdventureNameAsync(trimmed, token);
    }

    private static ValueTask SendGroupsAsync(
        RouteContext context, ushort sequence, Client110AccountFriendState state, CancellationToken token)
    {
        var groups = (state.Groups.IsDefaultOrEmpty ? Client110AccountFriendState.DefaultGroups : state.Groups)
            .Select(g => new Client110AccountFriendGroupWireRow(g.IconIndex, g.Name))
            .ToArray();
        return SendNoticeAsync(context, Client110AccountFriendPackets.GroupInfoNoticeOpcode, sequence,
            Client110AccountFriendPackets.GroupInfoNotice(groups), token);
    }

    private static ValueTask SendFriendsAsync(
        RouteContext context, ushort sequence, Client110AccountFriendState state, long nowUnix, CancellationToken token)
        => context.SendAsync(BuildFriendsNoticeFrame(context, sequence, state, nowUnix), token);

    private static byte[] BuildFriendsNoticeFrame(
        RouteContext context, ushort sequence, Client110AccountFriendState state, long nowUnix, Guid? excludedSessionId = null)
    {
        var online = context.Players?.CurrentPlayers() ?? [];
        var rows = new List<Client110AccountFriendInfoWireRow>(state.Friends.Length);
        foreach (var entry in state.Friends)
        {
            var peer = online.FirstOrDefault(p =>
                (excludedSessionId is null || p.Identity.Session.Id != excludedSessionId)
                && string.Equals(p.Account.Account, entry.TargetAccount, StringComparison.Ordinal)
                && p.Account.Selected is not null);
            if (peer?.Account.Selected is { } sel)
            {
                ushort chNo = peer.Identity.ChannelId is >= 1 and <= ushort.MaxValue
                    ? (ushort)peer.Identity.ChannelId
                    : (ushort)1;
                byte communityStatus = LocalCommunityStatus.Current(peer.Snapshot)?.Value ?? LocalCommunityStatus.Online;
                bool hiddenOffline = communityStatus == 0;
                rows.Add(new Client110AccountFriendInfoWireRow(
                    AreaId: 0,
                    ServerId: DefaultServerGroup,
                    CharName: sel.Name,
                    Level: sel.Level,
                    Job: (byte)sel.Job,
                    GrowTypeByte: sel.Gameplay.Progression.GrowType,
                    ChannelNo: chNo,
                    AdventureName: string.IsNullOrWhiteSpace(peer.Account.Adventure.Name) ? entry.AdventureName : peer.Account.Adventure.Name!,
                    Memo: entry.Memo,
                    OfflineSeconds: 0,
                    IsOfflineMode: hiddenOffline,
                    GroupIndex: entry.GroupIndex,
                    StatusFlags: communityStatus));
            }
            else
            {
                uint offlineSec = entry.LastSeenUnix > 0 && nowUnix >= entry.LastSeenUnix
                    ? (uint)Math.Min(nowUnix - entry.LastSeenUnix, uint.MaxValue)
                    : 60u;
                rows.Add(new Client110AccountFriendInfoWireRow(
                    AreaId: 0,
                    ServerId: DefaultServerGroup,
                    CharName: "",
                    Level: 0,
                    Job: 0,
                    GrowTypeByte: 0,
                    ChannelNo: 0, // 0 = offline
                    AdventureName: entry.AdventureName,
                    Memo: entry.Memo,
                    OfflineSeconds: offlineSec,
                    IsOfflineMode: false,
                    GroupIndex: entry.GroupIndex));
            }
        }
        return PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
            Client110AccountFriendPackets.FriendInfoNoticeOpcode, sequence,
            Client110AccountFriendPackets.FriendInfoNotice(rows));
    }

    private ValueTask SendRequestsAsync(
        RouteContext context, ushort sequence, Client110AccountFriendState state, long nowUnix, CancellationToken token)
        => SendNoticeAsync(context, Client110AccountFriendPackets.RequestInfoNoticeOpcode, sequence,
            RequestsBody(state, nowUnix), token);

    private byte[] RequestsBody(Client110AccountFriendState state, long nowUnix)
    {
        // The preceding lookup, group list or ACK may have taken us past expiry.
        var pruned = Client110AccountFriendRules.PruneExpired(state, Math.Max(nowUnix, NowUnix()));
        var rows = new List<Client110AccountFriendRequestWireRow>(
            pruned.IncomingRequests.Length + pruned.OutgoingRequests.Length);
        foreach (var r in pruned.IncomingRequests)
            rows.Add(new(0, r.AdventureName, r.Message, (uint)Math.Clamp(r.ExpireAtUnix, 0, uint.MaxValue)));
        foreach (var r in pruned.OutgoingRequests)
            rows.Add(new(1, r.AdventureName, r.Message, (uint)Math.Clamp(r.ExpireAtUnix, 0, uint.MaxValue)));
        return Client110AccountFriendPackets.RequestInfoNotice(rows);
    }

    private static byte[] PeerNotice(ushort opcode, byte[] body)
        => PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, 0, body);

    // Both accounts have committed. Queue the peer's own projection before awaiting
    // the sender's ACK so a closed sender cannot suppress a committed change.
    private static async ValueTask NotifyPeerIfOnlineAsync(
        RouteContext context, string targetAccount, Func<RouteContext, byte[][]> build)
    {
        if (context.OnlinePeers is not { } peers)
            return;
        foreach (var peer in peers())
        {
            if (!peer.Client110Bridge || peer.Session.Snapshot is not { Active: true } snap
                || snap.Get<LocalAccountSnapshot>() is not { } acc
                || !string.Equals(acc.Account, targetAccount, StringComparison.Ordinal)
                || !LocalEntryRules.Owns(acc, peer.Session.Id))
                continue;
            bool Current() => CurrentLogin(peer, acc);
            var frames = build(peer);
            try
            {
                if (peer.TrySendProjection is { } enqueue)
                    enqueue(frames, Current, static () => { });
                else
                    foreach (var frame in frames)
                    {
                        if (!Current()) break;
                        await peer.SendAsync(frame, CancellationToken.None);
                    }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException
                or System.Net.Sockets.SocketException or System.Threading.Channels.ChannelClosedException)
            {
                // A disconnected peer receives the full committed state on its next refresh.
            }
        }
    }

    private static ValueTask SendAckAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);

    private static ValueTask SendNoticeAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body), token);

    private static KeyValuePair<RouteKey, IFrameHandler> Route(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), new LoginBoundHandler(handler));

    private sealed class LoginBoundHandler(IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            try { return await inner.HandleAsync(packet, context, token); }
            catch (Client110AccountFriendLeaseException)
            {
                return new("Client110AccountFriendLeaseLost", "The initiating login has expired");
            }
        }
    }

    private sealed class AddRequestHandler(Client110AccountFriendModule module) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110AccountFriendPackets.ReadAddRequest(packet.Body);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account is null || string.IsNullOrEmpty(account.Account) || !LocalEntryRules.Owns(account, context.Session.Id))
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(3), token);
                return new("Client110AccountFriendAddRejected", "unauthenticated");
            }
            context = BindReplies(context, account);
            string senderAdv = string.IsNullOrWhiteSpace(account.Adventure.Name)
                ? account.Selected?.Name ?? account.Account
                : account.Adventure.Name!;

            var resolved = await module.ResolveTargetAsync(context, req.TargetAdventureName, token);
            if (resolved is not { } target)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(21), token);
                await context.RecordResultAsync("Client110AccountFriendAddRejected", $"missing={req.TargetAdventureName}");
                return new("Client110AccountFriendAddRejected", $"missing={req.TargetAdventureName}");
            }

            long now = 0;
            ushort err = 0;
            var (nextSender, nextTarget) = await module.store.MutatePairAsync(
                Writer(context, account), target.Account,
                (s, t) =>
                {
                    now = module.NowUnix();
                    var (ns, nt, e) = Client110AccountFriendRules.AddRequest(
                        s, t, account.Account, senderAdv, target.Account, target.AdventureName,
                        req.Message, req.GroupIndex, req.Memo, now);
                    err = e;
                    return (ns, nt);
                }, token);

            if (err != 0)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(err), token);
                await context.RecordResultAsync("Client110AccountFriendAddRejected", $"err={err}; target={target.AdventureName}");
                return new("Client110AccountFriendAddRejected", $"err={err}");
            }

            await NotifyPeerIfOnlineAsync(context, target.Account, _ =>
                [PeerNotice(Client110AccountFriendPackets.RequestInfoNoticeOpcode, module.RequestsBody(nextTarget, now))]);
            var saved = nextSender.OutgoingRequests.Single(r => r.PeerAccount == target.Account);
            await SendAckAsync(context, packet.Opcode, packet.Sequence,
                Client110AccountFriendPackets.AddOrAcceptAcceptedAck(saved.AdventureName, saved.GroupIndex, saved.Memo), token);
            await module.SendRequestsAsync(context, packet.Sequence, nextSender, now, token);
            await context.RecordResultAsync("Client110AccountFriendAddAccepted", $"target={target.AdventureName}");
            return new("Client110AccountFriendAddAccepted", $"target={target.AdventureName}");
        }
    }

    private sealed class AcceptHandler(Client110AccountFriendModule module) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110AccountFriendPackets.ReadAccept(packet.Body);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account is null || string.IsNullOrEmpty(account.Account) || !LocalEntryRules.Owns(account, context.Session.Id))
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(3), token);
                return new("Client110AccountFriendAcceptRejected", "unauthenticated");
            }
            context = BindReplies(context, account);

            string selfAdv = string.IsNullOrWhiteSpace(account.Adventure.Name)
                ? account.Selected?.Name ?? account.Account
                : account.Adventure.Name!;

            long now = 0;
            var selfBefore = await module.store.ReadAsync(account.Account, token);
            var matchedReq = selfBefore.IncomingRequests.FirstOrDefault(r =>
                string.Equals(r.AdventureName, req.TargetAdventureName, StringComparison.OrdinalIgnoreCase));
            string? requesterAccount = matchedReq?.PeerAccount;
            string requesterAdv = matchedReq?.AdventureName ?? req.TargetAdventureName;
            if (string.IsNullOrEmpty(requesterAccount))
            {
                var resolved = await module.ResolveTargetAsync(context, req.TargetAdventureName, token);
                requesterAccount = resolved?.Account;
                matchedReq = selfBefore.IncomingRequests.FirstOrDefault(r =>
                    string.Equals(r.PeerAccount, requesterAccount, StringComparison.Ordinal));
                requesterAdv = resolved?.AdventureName ?? req.TargetAdventureName;
            }
            if (matchedReq is null || string.IsNullOrEmpty(requesterAccount))
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(21), token);
                return new("Client110AccountFriendAcceptRejected", $"missing={req.TargetAdventureName}");
            }

            ushort err = 0;
            var (nextSelf, nextRequester) = await module.store.MutatePairAsync(
                Writer(context, account), requesterAccount,
                (a, b) =>
                {
                    now = module.NowUnix();
                    var (na, nb, e) = Client110AccountFriendRules.Accept(
                        a, b, account.Account, selfAdv, requesterAccount, requesterAdv,
                        req.GroupIndex, req.Memo, now, matchedReq);
                    err = e;
                    return (na, nb);
                }, token);

            if (err != 0)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(err), token);
                return new("Client110AccountFriendAcceptRejected", $"err={err}");
            }

            await NotifyPeerIfOnlineAsync(context, requesterAccount, peer =>
                [BuildFriendsNoticeFrame(peer, 0, nextRequester, now),
                 PeerNotice(Client110AccountFriendPackets.RequestInfoNoticeOpcode, module.RequestsBody(nextRequester, now))]);
            var saved = nextSelf.Friends.First(f => f.TargetAccount == requesterAccount);
            await SendAckAsync(context, packet.Opcode, packet.Sequence,
                Client110AccountFriendPackets.AddOrAcceptAcceptedAck(saved.AdventureName, saved.GroupIndex, saved.Memo), token);
            await SendFriendsAsync(context, packet.Sequence, nextSelf, now, token);
            await module.SendRequestsAsync(context, packet.Sequence, nextSelf, now, token);
            await context.RecordResultAsync("Client110AccountFriendAccepted", $"peer={requesterAdv}");
            return new("Client110AccountFriendAccepted", $"peer={requesterAdv}");
        }
    }

    private sealed class DeleteHandler(Client110AccountFriendModule module) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            string targetAdv = Client110AccountFriendPackets.ReadDelete(packet.Body);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account is null || string.IsNullOrEmpty(account.Account) || !LocalEntryRules.Owns(account, context.Session.Id))
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(3), token);
                return new("Client110AccountFriendDeleteRejected", "unauthenticated");
            }
            context = BindReplies(context, account);

            var selfBefore = await module.store.ReadAsync(account.Account, token);
            var entry = selfBefore.Friends.FirstOrDefault(f =>
                string.Equals(f.AdventureName, targetAdv, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(21), token);
                return new("Client110AccountFriendDeleteRejected", $"missing={targetAdv}");
            }

            string selfAdv = string.IsNullOrWhiteSpace(account.Adventure.Name)
                ? account.Selected?.Name ?? account.Account
                : account.Adventure.Name!;
            ushort err = 0;
            await module.store.MutatePairAsync(
                Writer(context, account), entry.TargetAccount,
                (a, b) =>
                {
                    var (na, nb, e) = Client110AccountFriendRules.Delete(a, b, account.Account, entry);
                    err = e;
                    return (na, nb);
                }, token);

            if (err != 0)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(err), token);
                return new("Client110AccountFriendDeleteRejected", $"err={err}");
            }

            await NotifyPeerIfOnlineAsync(context, entry.TargetAccount, _ =>
                [PeerNotice(Client110AccountFriendPackets.DeleteNoticeOpcode, Client110AccountFriendPackets.DeleteNotice(selfAdv))]);
            await SendAckAsync(context, packet.Opcode, packet.Sequence,
                Client110AccountFriendPackets.DeleteAcceptedAck(entry.AdventureName), token);
            await SendNoticeAsync(context, Client110AccountFriendPackets.DeleteNoticeOpcode, packet.Sequence,
                Client110AccountFriendPackets.DeleteNotice(entry.AdventureName), token);
            await context.RecordResultAsync("Client110AccountFriendDeleted", $"target={entry.AdventureName}");
            return new("Client110AccountFriendDeleted", $"target={entry.AdventureName}");
        }
    }

    private sealed class RefuseCancelHandler(Client110AccountFriendModule module) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110AccountFriendPackets.ReadRefuseCancel(packet.Body);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account is null || string.IsNullOrEmpty(account.Account) || !LocalEntryRules.Owns(account, context.Session.Id))
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(3), token);
                return new("Client110AccountFriendRefuseCancelRejected", "unauthenticated");
            }
            context = BindReplies(context, account);

            long now = 0;
            var selfBefore = await module.store.ReadAsync(account.Account, token);
            var matched = req.ActionType == 4
                ? selfBefore.IncomingRequests.FirstOrDefault(r => string.Equals(r.AdventureName, req.TargetAdventureName, StringComparison.OrdinalIgnoreCase))
                : selfBefore.OutgoingRequests.FirstOrDefault(r => string.Equals(r.AdventureName, req.TargetAdventureName, StringComparison.OrdinalIgnoreCase));
            if (matched is null)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(21), token);
                return new("Client110AccountFriendRefuseCancelRejected", $"missing={req.TargetAdventureName}");
            }

            ushort err = 0;
            var (nextSelf, nextPeer) = await module.store.MutatePairAsync(
                Writer(context, account), matched.PeerAccount,
                (a, b) =>
                {
                    now = module.NowUnix();
                    var (na, nb, e) = Client110AccountFriendRules.RefuseOrCancel(a, b, account.Account, matched.PeerAccount, req.ActionType, now, matched);
                    err = e;
                    return (na, nb);
                }, token);

            if (err != 0)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(err), token);
                return new("Client110AccountFriendRefuseCancelRejected", $"err={err}");
            }

            await NotifyPeerIfOnlineAsync(context, matched.PeerAccount, _ =>
                [PeerNotice(Client110AccountFriendPackets.RequestInfoNoticeOpcode, module.RequestsBody(nextPeer, now))]);
            await SendAckAsync(context, packet.Opcode, packet.Sequence,
                Client110AccountFriendPackets.RefuseCancelAcceptedAck(req.ActionType, matched.AdventureName), token);
            await module.SendRequestsAsync(context, packet.Sequence, nextSelf, now, token);
            await context.RecordResultAsync("Client110AccountFriendRefuseCancelAccepted", $"action={req.ActionType}; target={matched.AdventureName}");
            return new("Client110AccountFriendRefuseCancelAccepted", $"action={req.ActionType}");
        }
    }

    private sealed class UpdateInfoHandler(Client110AccountFriendModule module) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110AccountFriendPackets.ReadUpdateInfo(packet.Body);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account is null || string.IsNullOrEmpty(account.Account) || !LocalEntryRules.Owns(account, context.Session.Id))
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(3), token);
                return new("Client110AccountFriendUpdateRejected", "unauthenticated");
            }
            context = BindReplies(context, account);

            ushort err = 0;
            var committed = await module.store.MutateSingleAsync(Writer(context, account), state =>
            {
                var (next, e) = Client110AccountFriendRules.UpdateFriendInfo(state, req.TargetAdventureName, req.Memo, req.GroupIndex);
                err = e;
                return next;
            }, token);

            if (err != 0)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(err), token);
                return new("Client110AccountFriendUpdateRejected", $"err={err}");
            }

            var saved = committed.Friends.First(f =>
                string.Equals(f.AdventureName, req.TargetAdventureName, StringComparison.OrdinalIgnoreCase));
            await SendAckAsync(context, packet.Opcode, packet.Sequence,
                Client110AccountFriendPackets.UpdateInfoAcceptedAck(saved.AdventureName, saved.Memo, saved.GroupIndex), token);
            await context.RecordResultAsync("Client110AccountFriendUpdated", $"target={saved.AdventureName}; group={saved.GroupIndex}");
            return new("Client110AccountFriendUpdated", $"target={req.TargetAdventureName}");
        }
    }

    private sealed class UpdateGroupHandler(Client110AccountFriendModule module) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var rows = Client110AccountFriendPackets.ReadUpdateGroups(packet.Body);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account is null || string.IsNullOrEmpty(account.Account) || !LocalEntryRules.Owns(account, context.Session.Id))
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(159), token);
                return new("Client110AccountFriendGroupRejected", "unauthenticated");
            }
            context = BindReplies(context, account);

            var groups = rows.Select(r => new Client110AccountFriendGroup(r.IconIndex, r.Name)).ToArray();
            var next = await module.store.MutateSingleAsync(Writer(context, account),
                state => Client110AccountFriendRules.UpdateGroups(state, groups), token);
            await SendAckAsync(context, packet.Opcode, packet.Sequence,
                Client110AccountFriendPackets.UpdateGroupsAcceptedAck(), token);
            await SendGroupsAsync(context, packet.Sequence, next, token);
            await context.RecordResultAsync("Client110AccountFriendGroupsUpdated", "count=4");
            return new("Client110AccountFriendGroupsUpdated", "count=4");
        }
    }
}
