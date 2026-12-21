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
        var state = Client110AccountFriendRules.PruneExpired(await store.ReadAsync(account.Account, token), nowUnix);
        await SendGroupsAsync(context, sequence, state, token);
        await SendFriendsAsync(context, sequence, state, nowUnix, token);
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
            var nextFriendState = await friendStore.MutateSingleAsync(
                entry.TargetAccount,
                s => Client110AccountFriendRules.TouchFriendLastSeen(s, prior.Account, nowUnix),
                token);
            foreach (var peer in onlinePeers)
            {
                if (peer.Session.Id == previousSession || !peer.Client110Bridge
                    || peer.Session.Snapshot is not { Active: true } snap)
                    continue;
                if (snap.Get<LocalAccountSnapshot>() is not { Phase: not LocalEntryPhase.Exited, Selected: not null } acc
                    || !string.Equals(acc.Account, entry.TargetAccount, StringComparison.Ordinal)
                    || !LocalEntryRules.Owns(acc, peer.Session.Id))
                    continue;
                var frame = BuildFriendsNoticeFrame(peer, 0, nextFriendState, nowUnix, excludedSessionId: previousSession);
                if (peer.TrySendProjection is { } enqueue)
                    enqueue([frame], () => peer.Session.Snapshot.Active, static () => { });
                else
                    await peer.SendAsync(frame, token);
            }
        }
    }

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
                    GroupIndex: entry.GroupIndex));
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

    private static ValueTask SendRequestsAsync(
        RouteContext context, ushort sequence, Client110AccountFriendState state, long nowUnix, CancellationToken token)
    {
        var pruned = Client110AccountFriendRules.PruneExpired(state, nowUnix);
        var rows = new List<Client110AccountFriendRequestWireRow>(
            pruned.IncomingRequests.Length + pruned.OutgoingRequests.Length);
        foreach (var r in pruned.IncomingRequests)
            rows.Add(new(0, r.AdventureName, r.Message, (uint)Math.Clamp(r.ExpireAtUnix, 0, uint.MaxValue)));
        foreach (var r in pruned.OutgoingRequests)
            rows.Add(new(1, r.AdventureName, r.Message, (uint)Math.Clamp(r.ExpireAtUnix, 0, uint.MaxValue)));
        return SendNoticeAsync(context, Client110AccountFriendPackets.RequestInfoNoticeOpcode, sequence,
            Client110AccountFriendPackets.RequestInfoNotice(rows), token);
    }

    private async ValueTask NotifyPeerIfOnlineAsync(
        RouteContext context, string targetAccount, ushort noticeOpcode, byte[] body, CancellationToken token)
    {
        if (context.OnlinePeers is not { } peers)
            return;
        var frame = PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, noticeOpcode, 0, body);
        foreach (var peer in peers())
        {
            if (!peer.Client110Bridge || peer.Session.Snapshot is not { Active: true } snap)
                continue;
            if (snap.Get<LocalAccountSnapshot>() is not { } acc
                || !string.Equals(acc.Account, targetAccount, StringComparison.Ordinal)
                || !LocalEntryRules.Owns(acc, peer.Session.Id))
                continue;
            if (peer.TrySendProjection is { } enqueue)
                enqueue([frame], () => peer.Session.Snapshot.Active, static () => { });
            else
                await peer.SendAsync(frame, token);
        }
    }

    private static ValueTask SendAckAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);

    private static ValueTask SendNoticeAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, sequence, body), token);

    private static KeyValuePair<RouteKey, IFrameHandler> Route(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), handler);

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

            long now = module.NowUnix();
            ushort err = 0;
            var (nextSender, nextTarget) = await module.store.MutatePairAsync(
                account.Account, target.Account,
                (s, t) =>
                {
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

            await SendAckAsync(context, packet.Opcode, packet.Sequence,
                Client110AccountFriendPackets.AddOrAcceptAcceptedAck(target.AdventureName, req.GroupIndex, req.Memo), token);
            await SendRequestsAsync(context, packet.Sequence, nextSender, now, token);
            var targetRows = nextTarget.IncomingRequests
                .Select(r => new Client110AccountFriendRequestWireRow(0, r.AdventureName, r.Message, (uint)Math.Clamp(r.ExpireAtUnix, 0, uint.MaxValue)))
                .Concat(nextTarget.OutgoingRequests.Select(r => new Client110AccountFriendRequestWireRow(1, r.AdventureName, r.Message, (uint)Math.Clamp(r.ExpireAtUnix, 0, uint.MaxValue))))
                .ToArray();
            await module.NotifyPeerIfOnlineAsync(context, target.Account,
                Client110AccountFriendPackets.RequestInfoNoticeOpcode,
                Client110AccountFriendPackets.RequestInfoNotice(targetRows), token);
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

            string selfAdv = string.IsNullOrWhiteSpace(account.Adventure.Name)
                ? account.Selected?.Name ?? account.Account
                : account.Adventure.Name!;

            long now = module.NowUnix();
            var selfBefore = await module.store.ReadAsync(account.Account, token);
            var matchedReq = selfBefore.IncomingRequests.FirstOrDefault(r =>
                string.Equals(r.AdventureName, req.TargetAdventureName, StringComparison.OrdinalIgnoreCase));
            string? requesterAccount = matchedReq?.PeerAccount;
            string requesterAdv = matchedReq?.AdventureName ?? req.TargetAdventureName;
            if (string.IsNullOrEmpty(requesterAccount))
            {
                var resolved = await module.ResolveTargetAsync(context, req.TargetAdventureName, token);
                requesterAccount = resolved?.Account;
                requesterAdv = resolved?.AdventureName ?? req.TargetAdventureName;
            }
            if (string.IsNullOrEmpty(requesterAccount))
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(21), token);
                return new("Client110AccountFriendAcceptRejected", $"missing={req.TargetAdventureName}");
            }

            ushort err = 0;
            var (nextSelf, nextRequester) = await module.store.MutatePairAsync(
                account.Account, requesterAccount,
                (a, b) =>
                {
                    var (na, nb, e) = Client110AccountFriendRules.Accept(
                        a, b, account.Account, selfAdv, requesterAccount, requesterAdv,
                        req.GroupIndex, req.Memo, now);
                    err = e;
                    return (na, nb);
                }, token);

            if (err != 0)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(err), token);
                return new("Client110AccountFriendAcceptRejected", $"err={err}");
            }

            await SendAckAsync(context, packet.Opcode, packet.Sequence,
                Client110AccountFriendPackets.AddOrAcceptAcceptedAck(requesterAdv, req.GroupIndex, req.Memo), token);
            await SendFriendsAsync(context, packet.Sequence, nextSelf, now, token);
            await SendRequestsAsync(context, packet.Sequence, nextSelf, now, token);

            // Push updated friend & request lists to requester if online.
            if (context.OnlinePeers is { } peers)
            {
                foreach (var peer in peers())
                {
                    if (!peer.Client110Bridge || peer.Session.Snapshot is not { Active: true } snap)
                        continue;
                    if (snap.Get<LocalAccountSnapshot>() is not { } acc
                        || !string.Equals(acc.Account, requesterAccount, StringComparison.Ordinal)
                        || !LocalEntryRules.Owns(acc, peer.Session.Id))
                        continue;
                    await SendFriendsAsync(peer, 0, nextRequester, now, token);
                    await SendRequestsAsync(peer, 0, nextRequester, now, token);
                }
            }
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
                account.Account, entry.TargetAccount,
                (a, b) =>
                {
                    var (na, nb, e) = Client110AccountFriendRules.Delete(a, b, account.Account, entry.TargetAccount);
                    err = e;
                    return (na, nb);
                }, token);

            if (err != 0)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(err), token);
                return new("Client110AccountFriendDeleteRejected", $"err={err}");
            }

            await SendAckAsync(context, packet.Opcode, packet.Sequence,
                Client110AccountFriendPackets.DeleteAcceptedAck(entry.AdventureName), token);
            await SendNoticeAsync(context, Client110AccountFriendPackets.DeleteNoticeOpcode, packet.Sequence,
                Client110AccountFriendPackets.DeleteNotice(entry.AdventureName), token);
            await module.NotifyPeerIfOnlineAsync(context, entry.TargetAccount,
                Client110AccountFriendPackets.DeleteNoticeOpcode,
                Client110AccountFriendPackets.DeleteNotice(selfAdv), token);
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

            long now = module.NowUnix();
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
                account.Account, matched.PeerAccount,
                (a, b) =>
                {
                    var (na, nb, e) = Client110AccountFriendRules.RefuseOrCancel(a, b, account.Account, matched.PeerAccount, req.ActionType, now);
                    err = e;
                    return (na, nb);
                }, token);

            if (err != 0)
            {
                await SendAckAsync(context, packet.Opcode, packet.Sequence, Client110AccountFriendPackets.RejectedAck(err), token);
                return new("Client110AccountFriendRefuseCancelRejected", $"err={err}");
            }

            await SendAckAsync(context, packet.Opcode, packet.Sequence,
                Client110AccountFriendPackets.RefuseCancelAcceptedAck(req.ActionType, matched.AdventureName), token);
            await SendRequestsAsync(context, packet.Sequence, nextSelf, now, token);
            var peerRows = nextPeer.IncomingRequests
                .Select(r => new Client110AccountFriendRequestWireRow(0, r.AdventureName, r.Message, (uint)Math.Clamp(r.ExpireAtUnix, 0, uint.MaxValue)))
                .Concat(nextPeer.OutgoingRequests.Select(r => new Client110AccountFriendRequestWireRow(1, r.AdventureName, r.Message, (uint)Math.Clamp(r.ExpireAtUnix, 0, uint.MaxValue))))
                .ToArray();
            await module.NotifyPeerIfOnlineAsync(context, matched.PeerAccount,
                Client110AccountFriendPackets.RequestInfoNoticeOpcode,
                Client110AccountFriendPackets.RequestInfoNotice(peerRows), token);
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

            ushort err = 0;
            await module.store.MutateSingleAsync(account.Account, state =>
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

            await SendAckAsync(context, packet.Opcode, packet.Sequence,
                Client110AccountFriendPackets.UpdateInfoAcceptedAck(req.TargetAdventureName, req.Memo, req.GroupIndex), token);
            await context.RecordResultAsync("Client110AccountFriendUpdated", $"target={req.TargetAdventureName}; group={req.GroupIndex}");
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

            var groups = rows.Select(r => new Client110AccountFriendGroup(r.IconIndex, r.Name)).ToArray();
            var next = await module.store.MutateSingleAsync(account.Account,
                state => Client110AccountFriendRules.UpdateGroups(state, groups), token);
            await SendAckAsync(context, packet.Opcode, packet.Sequence,
                Client110AccountFriendPackets.UpdateGroupsAcceptedAck(), token);
            await SendGroupsAsync(context, packet.Sequence, next, token);
            await context.RecordResultAsync("Client110AccountFriendGroupsUpdated", "count=4");
            return new("Client110AccountFriendGroupsUpdated", "count=4");
        }
    }
}
