using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class Client110FriendTests
{
    public static IEnumerable<(string Name, Func<Task> Run)> MySqlCases()
    {
        yield return ("110CN B76 social MySQL stale delete preserves a same-second friendship across reads", DeleteReissuedMySqlAsync);
        yield return ("110CN B71 social MySQL rejects stale group edits after same-session relog", () => AccountTakeoverAsync(false));
        yield return ("110CN B71 social MySQL rejects a stale bilateral acceptance after takeover", () => AccountTakeoverAsync(true));
        yield return ("110CN account friends MySQL rolls back both rows if the writer retires before commit", RetiredWriterRollbackAsync);
        yield return ("110CN B39 social MySQL preserves the request across cold reads and distinguishes same-second reissues", RequestColdReadAsync);
        yield return ("110CN friends persist in MySQL across cold read and roll back an uncommitted removal", MySqlPersistenceAsync);
    }

    private static async Task DeleteReissuedMySqlAsync()
    {
        await using var database = await MySqlTestDatabase.CreateAsync();
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease);
        await store.InitializeLocalEntryAsync(default);
        await DeleteRaceAsync(DeleteChange.Replaced, store);
        await database.Factory.ClearPoolAsync();
        IClient110AccountFriendStore cold = new MySqlStateStore(lease);
        Check.Equal("mine", (await cold.ReadAsync("cloud:913", default)).Friends.Single().Memo);
        Check.Equal("peer", (await cold.ReadAsync("cloud:914", default)).Friends.Single().Memo);
    }

    private static async Task AccountTakeoverAsync(bool pair)
    {
        const string sender = "cloud:908", target = "cloud:907";
        const long now = 1764800000;
        await using var database = await MySqlTestDatabase.CreateAsync();
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease);
        await store.InitializeLocalEntryAsync(default);
        await using var session = new GameSession(16, new SeedExecutor());
        async Task<LocalAccountSnapshot> Login(Guid owner, string name)
        {
            using var login = await store.PrepareLoginAsync(owner, name, default);
            login.Commit();
            return login.Proposed;
        }
        var old = await Login(session.Id, target);
        var other = await Login(Guid.NewGuid(), sender);
        IClient110AccountFriendStore requests = store;
        if (pair)
            await requests.MutatePairAsync(new(other, static () => true), target, (a, b) =>
            {
                var added = Client110AccountFriendRules.AddRequest(a, b, sender, "Alpha", target, "Beta", "hi", 2, "kept", now);
                return (added.Sender, added.Target);
            }, default);
        var current = await Login(pair ? Guid.NewGuid() : session.Id, target);
        Check.True(current.Epoch > old.Epoch);
        var context = Context(session, out var frames);
        ushort opcode = pair ? (ushort)1432 : (ushort)1675;
        var body = pair ? new PacketWriter().Block("Alpha"u8).U8(1).Block("mine"u8).Bytes() : new byte[61];
        if (!pair) body[17] = (byte)'G';
        var handler = new Client110AccountFriendModule(requests, () => DateTimeOffset.FromUnixTimeSeconds(now))
            .Routes().Single(r => r.Key.Opcode == opcode).Value;
        async Task Edit(LocalAccountSnapshot account)
        {
            await session.SubmitAsync(new Seed(account, new LocalAssetsSnapshot(session.Id, account.Epoch, 0, 0, [])));
            await handler.HandleAsync(Packet(opcode, body), context, default);
        }
        await Edit(old);
        await database.Factory.ClearPoolAsync();
        IClient110AccountFriendStore cold = new MySqlStateStore(lease);
        var saved = await cold.ReadAsync(target, default);
        if (pair)
        {
            var from = await cold.ReadAsync(sender, default);
            Check.True(saved.Friends.IsEmpty && from.Friends.IsEmpty);
            Check.Equal(saved.IncomingRequests.Single().RequestId, from.OutgoingRequests.Single().RequestId);
        }
        else Check.Equal("", saved.Groups[0].Name);
        Check.Equal(0, frames.Count);

        // The current login can still commit the exact same request.
        if (pair) current = await Login(session.Id, target);
        await Edit(current);
        Check.Equal(opcode, frames.First().Opcode);
        saved = await cold.ReadAsync(target, default);
        if (pair)
        {
            Check.Equal("mine", saved.Friends.Single().Memo);
            Check.Equal("kept", (await cold.ReadAsync(sender, default)).Friends.Single().Memo);
        }
        else Check.Equal("G", saved.Groups[0].Name);
    }

    private static async Task RetiredWriterRollbackAsync()
    {
        const string sender = "cloud:910", target = "cloud:909";
        await using var database = await MySqlTestDatabase.CreateAsync();
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot actor;
        using (var login = await store.PrepareLoginAsync(Guid.NewGuid(), sender, default))
        {
            login.Commit();
            actor = login.Proposed;
        }
        using (var login = await store.PrepareLoginAsync(Guid.NewGuid(), target, default))
            login.Commit();
        bool current = true;
        IClient110AccountFriendStore requests = store;
        await Check.ThrowsAsync<Client110AccountFriendLeaseException>(async () =>
            await requests.MutatePairAsync(new(actor, () => current), target, (a, b) =>
            {
                var added = Client110AccountFriendRules.AddRequest(a, b, sender, "Alpha", target, "Beta", "hi", 2, "kept", 1764800000);
                Check.Equal((ushort)0, added.ErrorCode);
                current = false;
                return (added.Sender, added.Target);
            }, default));
        Check.True(!current);
        await database.Factory.ClearPoolAsync();
        IClient110AccountFriendStore cold = new MySqlStateStore(lease);
        Check.True((await cold.ReadAsync(sender, default)).OutgoingRequests.IsEmpty);
        Check.True((await cold.ReadAsync(target, default)).IncomingRequests.IsEmpty);
    }

    private static async Task RequestColdReadAsync()
    {
        const string sender = "cloud:906", target = "cloud:907";
        const long now = 1764800000;
        await using var database = await MySqlTestDatabase.CreateAsync();
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease);
        await store.InitializeLocalEntryAsync(default);
        var writers = new Dictionary<string, Client110AccountFriendWriter>();
        foreach (string name in new[] { sender, target })
        {
            using var login = await store.PrepareLoginAsync(Guid.NewGuid(), name, default);
            login.Commit();
            writers.Add(name, new(login.Proposed, static () => true));
        }
        IClient110AccountFriendStore requests = store;
        (Client110AccountFriendState, Client110AccountFriendState) Add(Client110AccountFriendState a, Client110AccountFriendState b)
        {
            var added = Client110AccountFriendRules.AddRequest(a, b, sender, "Alpha", target, "Beta", "hi", 2, "kept", now);
            Check.Equal((ushort)0, added.ErrorCode);
            return (added.Sender, added.Target);
        }
        var first = await requests.MutatePairAsync(writers[sender], target, Add, default);
        await database.Factory.ClearPoolAsync();
        requests = new MySqlStateStore(lease);
        var observed = (await requests.ReadAsync(target, default)).IncomingRequests.Single();
        Check.Equal(first.Second.IncomingRequests.Single(), observed);
        var second = await requests.MutatePairAsync(writers[sender], target, (s, t) =>
        {
            var removed = Client110AccountFriendRules.RefuseOrCancel(s, t, sender, target, 5, now);
            Check.Equal((ushort)0, removed.ErrorCode);
            return Add(removed.Actor, removed.Peer);
        }, default);
        await database.Factory.ClearPoolAsync();
        requests = new MySqlStateStore(lease);
        var current = (await requests.ReadAsync(target, default)).IncomingRequests.Single();
        Check.Equal(second.Second.IncomingRequests.Single(), current);
        Check.True(observed != current, "same visible fields must not turn a new request into the old one");
        var saved = await requests.MutatePairAsync(writers[target], sender, (t, s) =>
        {
            var accepted = Client110AccountFriendRules.Accept(t, s, target, "Beta", sender, "Alpha", 1, "mine", now);
            Check.Equal((ushort)0, accepted.ErrorCode);
            return (accepted.Accepter, accepted.Requester);
        }, default);
        Check.True(saved.First.IncomingRequests.IsEmpty && saved.Second.OutgoingRequests.IsEmpty);
        await database.Factory.ClearPoolAsync();
        requests = new MySqlStateStore(lease);
        Check.Equal("kept", (await requests.ReadAsync(sender, default)).Friends.Single().Memo);
        Check.Equal("mine", (await requests.ReadAsync(target, default)).Friends.Single().Memo);

        // A delayed departure cannot modify the timestamp of a replacement friendship.
        var friend = saved.First.Friends.Single();
        Check.True(friend.FriendshipId != Guid.Empty);
        await requests.TouchLastSeenAsync(target, sender, Guid.Empty, now + 100, default);
        await requests.TouchLastSeenAsync(target, sender, friend.FriendshipId, now + 5, default);
        await database.Factory.ClearPoolAsync();
        requests = new MySqlStateStore(lease);
        Check.Equal(friend with { LastSeenUnix = now + 5 }, (await requests.ReadAsync(target, default)).Friends.Single());
    }

    private static async Task MySqlPersistenceAsync()
    {
        await using var database = await MySqlTestDatabase.CreateAsync();
        await using var lease = await MySqlLocalEntryTests.Activate(database);
        var store = new MySqlStateStore(lease);
        await store.InitializeLocalEntryAsync(default);
        await using var session = new GameSession(16, new LocalClient110FriendExecutor(store, store, store, new SeedExecutor()));
        var owner = await CreateAsync("cloud:200", "Sender", session.Id);
        var target = await CreateAsync("cloud:201", "Friend", Guid.NewGuid());
        var identity = LocalClient110FriendIdentity.From(1, target, target.Selected!);
        await session.SubmitAsync(new Seed(owner, await store.ReadAssetsAsync(owner, default)));
        var added = await session.SubmitAsync(new LocalClient110FriendCommand(LocalClient110FriendAction.Add, 1, "Friend"));
        var result = (LocalClient110FriendOutcome)added.Outcome!;
        Check.Equal(LocalClient110FriendStatus.Added, result.Status);

        await database.Factory.ClearPoolAsync();
        var cold = new MySqlStateStore(lease);
        var saved = await cold.ReadLocalEntryAsync(owner.OwnerGuid, owner.Epoch, default);
        Check.Equal(identity, saved.Selected!.Gameplay.Client110Friends!.Value.Single());
        var targets = await cold.ReadClient110FriendTargetsAsync([identity.Character], default);
        Check.True(identity.Matches(targets.Single().Account, targets.Single().Character, 1));

        var before = await cold.ReadAssetsAsync(saved, default);
        var selected = saved.Selected!;
        var removed = selected with { Gameplay = selected.Gameplay with { Client110Friends = [] } };
        using (var rollback = await cold.PrepareGameplayChangeAsync(saved, before, removed, before, default))
            Check.Equal(0, rollback.ProposedAccount.Selected!.Gameplay.Client110Friends!.Value.Length);

        await database.Factory.ClearPoolAsync();
        cold = new MySqlStateStore(lease);
        var after = await cold.ReadLocalEntryAsync(saved.OwnerGuid, saved.Epoch, default);
        Check.Equal(saved.Selected!.Revision, after.Selected!.Revision);
        Check.Equal(identity, after.Selected.Gameplay.Client110Friends!.Value.Single());

        async Task<LocalAccountSnapshot> CreateAsync(string accountName, string name, Guid sessionId)
        {
            LocalAccountSnapshot account;
            using (var login = await store.PrepareLoginAsync(sessionId, accountName, default))
            {
                login.Commit();
                account = login.Proposed;
            }
            using (var list = await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.CharacterList }, false, default))
            {
                list.Commit();
                account = list.Proposed;
            }
            var template = new LocalEntryTests.SyntheticTemplates().Get(0)! with { SourceHash = new string('A', 64) };
            using (var create = await store.PrepareCreateAsync(account, name, template, 1, default))
            {
                create.Commit();
                account = create.Proposed;
            }
            using var select = await store.PrepareSaveAsync(account,
                account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single() }, false, default);
            select.Commit();
            return select.Proposed;
        }
    }
}
