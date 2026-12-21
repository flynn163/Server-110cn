using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record Client110AccountFriendGroup(byte IconIndex, string Name);

public sealed record Client110AccountFriendEntry(
    string TargetAccount,
    string AdventureName,
    byte GroupIndex,
    string Memo,
    long LastSeenUnix);

public sealed record Client110AccountFriendRequestEntry(
    string PeerAccount,
    string AdventureName,
    string Message,
    byte GroupIndex,
    string Memo,
    long ExpireAtUnix);

public sealed record Client110AccountFriendState
{
    public static readonly ImmutableArray<Client110AccountFriendGroup> DefaultGroups =
    [
        new(0, ""),
        new(1, ""),
        new(2, ""),
        new(3, "")
    ];

    public static readonly Client110AccountFriendState Empty = new();

    public ImmutableArray<Client110AccountFriendGroup> Groups { get; init; } = DefaultGroups;
    public ImmutableArray<Client110AccountFriendEntry> Friends { get; init; } = [];
    public ImmutableArray<Client110AccountFriendRequestEntry> IncomingRequests { get; init; } = [];
    public ImmutableArray<Client110AccountFriendRequestEntry> OutgoingRequests { get; init; } = [];
}

public interface IClient110AccountFriendStore
{
    Task<Client110AccountFriendState> ReadAsync(string account, CancellationToken token);
    Task<(string Account, string AdventureName)?> FindByAdventureNameAsync(string adventureName, CancellationToken token);
    Task<Client110AccountFriendState> MutateSingleAsync(
        string account,
        Func<Client110AccountFriendState, Client110AccountFriendState> mutate,
        CancellationToken token);
    Task<(Client110AccountFriendState First, Client110AccountFriendState Second)> MutatePairAsync(
        string accountA,
        string accountB,
        Func<Client110AccountFriendState, Client110AccountFriendState, (Client110AccountFriendState, Client110AccountFriendState)> mutate,
        CancellationToken token);
}

public sealed class InMemoryClient110AccountFriendStore : IClient110AccountFriendStore
{
    private readonly ConcurrentDictionary<string, Client110AccountFriendState> _states = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string Account, string AdventureName)> _adventureIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public void RegisterAdventureName(string account, string adventureName)
    {
        if (!string.IsNullOrWhiteSpace(account) && !string.IsNullOrWhiteSpace(adventureName))
            _adventureIndex[adventureName.Trim()] = (account, adventureName.Trim());
    }

    public Task<Client110AccountFriendState> ReadAsync(string account, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(_states.GetValueOrDefault(account, Client110AccountFriendState.Empty));
    }

    public Task<(string Account, string AdventureName)?> FindByAdventureNameAsync(string adventureName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(adventureName))
            return Task.FromResult<(string Account, string AdventureName)?>(null);
        return Task.FromResult(_adventureIndex.TryGetValue(adventureName.Trim(), out var found)
            ? ((string Account, string AdventureName)?)found
            : null);
    }

    public Task<Client110AccountFriendState> MutateSingleAsync(
        string account,
        Func<Client110AccountFriendState, Client110AccountFriendState> mutate,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var current = _states.GetValueOrDefault(account, Client110AccountFriendState.Empty);
            var next = mutate(current);
            _states[account] = next;
            return Task.FromResult(next);
        }
    }

    public Task<(Client110AccountFriendState First, Client110AccountFriendState Second)> MutatePairAsync(
        string accountA,
        string accountB,
        Func<Client110AccountFriendState, Client110AccountFriendState, (Client110AccountFriendState, Client110AccountFriendState)> mutate,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var curA = _states.GetValueOrDefault(accountA, Client110AccountFriendState.Empty);
            var curB = _states.GetValueOrDefault(accountB, Client110AccountFriendState.Empty);
            var (nextA, nextB) = mutate(curA, curB);
            _states[accountA] = nextA;
            _states[accountB] = nextB;
            return Task.FromResult((nextA, nextB));
        }
    }
}

public static class Client110AccountFriendRules
{
    public const int MaxFriends = 100;
    public const int MaxRequests = 50;
    public const long RequestTtlSeconds = 7L * 24 * 3600;

    public static Client110AccountFriendState PruneExpired(Client110AccountFriendState state, long nowUnix)
    {
        var inc = state.IncomingRequests.IsDefault ? ImmutableArray<Client110AccountFriendRequestEntry>.Empty : state.IncomingRequests;
        var outg = state.OutgoingRequests.IsDefault ? ImmutableArray<Client110AccountFriendRequestEntry>.Empty : state.OutgoingRequests;
        var nextInc = inc.Where(r => r.ExpireAtUnix > nowUnix).ToImmutableArray();
        var nextOut = outg.Where(r => r.ExpireAtUnix > nowUnix).ToImmutableArray();
        if (nextInc.Length == inc.Length && nextOut.Length == outg.Length)
            return state;
        return state with { IncomingRequests = nextInc, OutgoingRequests = nextOut };
    }

    public static (Client110AccountFriendState Sender, Client110AccountFriendState Target, ushort ErrorCode) AddRequest(
        Client110AccountFriendState senderState,
        Client110AccountFriendState targetState,
        string senderAccount,
        string senderAdventureName,
        string targetAccount,
        string targetAdventureName,
        string message,
        byte groupIndex,
        string memo,
        long nowUnix)
    {
        if (string.Equals(senderAccount, targetAccount, StringComparison.Ordinal))
            return (senderState, targetState, 3);
        senderState = PruneExpired(senderState, nowUnix);
        targetState = PruneExpired(targetState, nowUnix);
        if (senderState.Friends.Any(f => string.Equals(f.TargetAccount, targetAccount, StringComparison.Ordinal)))
            return (senderState, targetState, 18);
        if (senderState.Friends.Length >= MaxFriends)
            return (senderState, targetState, 4);
        if (senderState.OutgoingRequests.Any(r => string.Equals(r.PeerAccount, targetAccount, StringComparison.Ordinal)))
            return (senderState, targetState, 20);
        if (senderState.OutgoingRequests.Length >= MaxRequests || targetState.IncomingRequests.Length >= MaxRequests)
            return (senderState, targetState, 95);

        byte normalizedGroup = groupIndex <= 4 ? groupIndex : (byte)0;
        long expireAt = nowUnix + RequestTtlSeconds;
        var nextSender = senderState with
        {
            OutgoingRequests = senderState.OutgoingRequests.Add(
                new Client110AccountFriendRequestEntry(targetAccount, targetAdventureName, message, normalizedGroup, memo, expireAt))
        };
        var nextTarget = targetState with
        {
            IncomingRequests = targetState.IncomingRequests
                .Where(r => !string.Equals(r.PeerAccount, senderAccount, StringComparison.Ordinal))
                .Append(new Client110AccountFriendRequestEntry(senderAccount, senderAdventureName, message, 0, "", expireAt))
                .ToImmutableArray()
        };
        return (nextSender, nextTarget, 0);
    }

    public static (Client110AccountFriendState Accepter, Client110AccountFriendState Requester, ushort ErrorCode) Accept(
        Client110AccountFriendState accepterState,
        Client110AccountFriendState requesterState,
        string accepterAccount,
        string accepterAdventureName,
        string requesterAccount,
        string requesterAdventureName,
        byte groupIndex,
        string memo,
        long nowUnix)
    {
        accepterState = PruneExpired(accepterState, nowUnix);
        requesterState = PruneExpired(requesterState, nowUnix);
        var incoming = accepterState.IncomingRequests.FirstOrDefault(r =>
            string.Equals(r.PeerAccount, requesterAccount, StringComparison.Ordinal));
        if (incoming is null)
            return (accepterState, requesterState, 21);
        if (accepterState.Friends.Length >= MaxFriends || requesterState.Friends.Length >= MaxFriends)
            return (accepterState, requesterState, 4);

        var outgoing = requesterState.OutgoingRequests.FirstOrDefault(r =>
            string.Equals(r.PeerAccount, accepterAccount, StringComparison.Ordinal));
        byte accepterGroup = groupIndex <= 4 ? groupIndex : (byte)0;
        byte requesterGroup = outgoing is not null && outgoing.GroupIndex <= 4 ? outgoing.GroupIndex : (byte)0;
        string requesterMemo = outgoing?.Memo ?? "";

        var nextAccepter = accepterState with
        {
            IncomingRequests = accepterState.IncomingRequests
                .Where(r => !string.Equals(r.PeerAccount, requesterAccount, StringComparison.Ordinal)).ToImmutableArray(),
            OutgoingRequests = accepterState.OutgoingRequests
                .Where(r => !string.Equals(r.PeerAccount, requesterAccount, StringComparison.Ordinal)).ToImmutableArray(),
            Friends = accepterState.Friends.Any(f => string.Equals(f.TargetAccount, requesterAccount, StringComparison.Ordinal))
                ? accepterState.Friends
                : accepterState.Friends.Add(new Client110AccountFriendEntry(requesterAccount, requesterAdventureName, accepterGroup, memo, nowUnix))
        };
        var nextRequester = requesterState with
        {
            OutgoingRequests = requesterState.OutgoingRequests
                .Where(r => !string.Equals(r.PeerAccount, accepterAccount, StringComparison.Ordinal)).ToImmutableArray(),
            IncomingRequests = requesterState.IncomingRequests
                .Where(r => !string.Equals(r.PeerAccount, accepterAccount, StringComparison.Ordinal)).ToImmutableArray(),
            Friends = requesterState.Friends.Any(f => string.Equals(f.TargetAccount, accepterAccount, StringComparison.Ordinal))
                ? requesterState.Friends
                : requesterState.Friends.Add(new Client110AccountFriendEntry(accepterAccount, accepterAdventureName, requesterGroup, requesterMemo, nowUnix))
        };
        return (nextAccepter, nextRequester, 0);
    }

    public static (Client110AccountFriendState Actor, Client110AccountFriendState Peer, ushort ErrorCode) Delete(
        Client110AccountFriendState actorState,
        Client110AccountFriendState peerState,
        string actorAccount,
        string peerAccount)
    {
        if (!actorState.Friends.Any(f => string.Equals(f.TargetAccount, peerAccount, StringComparison.Ordinal)))
            return (actorState, peerState, 21);
        var nextActor = actorState with
        {
            Friends = actorState.Friends.Where(f => !string.Equals(f.TargetAccount, peerAccount, StringComparison.Ordinal)).ToImmutableArray()
        };
        var nextPeer = peerState with
        {
            Friends = peerState.Friends.Where(f => !string.Equals(f.TargetAccount, actorAccount, StringComparison.Ordinal)).ToImmutableArray()
        };
        return (nextActor, nextPeer, 0);
    }

    public static (Client110AccountFriendState Actor, Client110AccountFriendState Peer, ushort ErrorCode) RefuseOrCancel(
        Client110AccountFriendState actorState,
        Client110AccountFriendState peerState,
        string actorAccount,
        string peerAccount,
        byte actionType,
        long nowUnix)
    {
        actorState = PruneExpired(actorState, nowUnix);
        peerState = PruneExpired(peerState, nowUnix);
        if (actionType == 4)
        {
            // Refuse incoming request from peerAccount
            if (!actorState.IncomingRequests.Any(r => string.Equals(r.PeerAccount, peerAccount, StringComparison.Ordinal)))
                return (actorState, peerState, 21);
            var nextActor = actorState with
            {
                IncomingRequests = actorState.IncomingRequests
                    .Where(r => !string.Equals(r.PeerAccount, peerAccount, StringComparison.Ordinal)).ToImmutableArray()
            };
            var nextPeer = peerState with
            {
                OutgoingRequests = peerState.OutgoingRequests
                    .Where(r => !string.Equals(r.PeerAccount, actorAccount, StringComparison.Ordinal)).ToImmutableArray()
            };
            return (nextActor, nextPeer, 0);
        }
        if (actionType == 5)
        {
            // Cancel outgoing request to peerAccount
            if (!actorState.OutgoingRequests.Any(r => string.Equals(r.PeerAccount, peerAccount, StringComparison.Ordinal)))
                return (actorState, peerState, 21);
            var nextActor = actorState with
            {
                OutgoingRequests = actorState.OutgoingRequests
                    .Where(r => !string.Equals(r.PeerAccount, peerAccount, StringComparison.Ordinal)).ToImmutableArray()
            };
            var nextPeer = peerState with
            {
                IncomingRequests = peerState.IncomingRequests
                    .Where(r => !string.Equals(r.PeerAccount, actorAccount, StringComparison.Ordinal)).ToImmutableArray()
            };
            return (nextActor, nextPeer, 0);
        }
        return (actorState, peerState, 159);
    }

    public static (Client110AccountFriendState Next, ushort ErrorCode) UpdateFriendInfo(
        Client110AccountFriendState state,
        string targetAdventureName,
        string memo,
        byte groupIndex)
    {
        int idx = -1;
        for (int i = 0; i < state.Friends.Length; i++)
        {
            if (string.Equals(state.Friends[i].AdventureName, targetAdventureName, StringComparison.OrdinalIgnoreCase))
            {
                idx = i;
                break;
            }
        }
        if (idx < 0)
            return (state, 21);
        byte normalizedGroup = groupIndex <= 4 ? groupIndex : (byte)0;
        var updated = state.Friends[idx] with { Memo = memo, GroupIndex = normalizedGroup };
        return (state with { Friends = state.Friends.SetItem(idx, updated) }, 0);
    }

    public static Client110AccountFriendState UpdateGroups(
        Client110AccountFriendState state,
        IReadOnlyList<Client110AccountFriendGroup> groups)
    {
        var arr = new Client110AccountFriendGroup[4];
        for (int i = 0; i < 4; i++)
        {
            arr[i] = i < groups.Count
                ? new Client110AccountFriendGroup(groups[i].IconIndex, groups[i].Name ?? "")
                : new Client110AccountFriendGroup((byte)i, "");
        }
        return state with { Groups = [.. arr] };
    }

    public static Client110AccountFriendState TouchFriendLastSeen(
        Client110AccountFriendState state,
        string targetAccount,
        long lastSeenUnix)
    {
        for (int i = 0; i < state.Friends.Length; i++)
        {
            var entry = state.Friends[i];
            if (!string.Equals(entry.TargetAccount, targetAccount, StringComparison.Ordinal))
                continue;
            if (entry.LastSeenUnix >= lastSeenUnix)
                return state;
            return state with { Friends = state.Friends.SetItem(i, entry with { LastSeenUnix = lastSeenUnix }) };
        }
        return state;
    }
}
