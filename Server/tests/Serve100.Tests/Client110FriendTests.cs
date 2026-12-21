using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class Client110FriendTests
{
    public static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("110CN C290 and C119 commit friends, preserve names across reconnect, and retire deleted identities", FriendLifecycleAsync);
        yield return ("110CN friend writes reject a full list and stale owner without success projection", CapacityAndLeaseAsync);
        yield return ("110CN committed character departure publishes after the canceled reply and preserves the route exception", DepartureAfterCanceledReplyAsync);
        yield return ("110CN B10 social offline notice expires when the friend returns on the same connection", () => QueuedDepartureAsync(0));
        yield return ("110CN B10 social offline notice stays with the viewer's original selection", () => QueuedDepartureAsync(1));
        yield return ("110CN B10 social offline notice does not follow another character with the same friend", () => QueuedDepartureAsync(2));
        yield return ("110CN account friend departure records last seen timestamp monotonically and notifies online friends", AccountFriendDepartureUpdatesLastSeenAsync);
    }

    private static async Task QueuedDepartureAsync(int change)
    {
        await using var subject = new GameSession(16, new SeedExecutor());
        await using var viewer = new GameSession(16, new SeedExecutor());
        var friend = Character(10, "Friend");
        var prior = new LocalAccountSnapshot("cloud:201", subject.Id, 1, LocalEntryPhase.TownReady, [friend], friend);
        var identity = LocalClient110FriendIdentity.From(1, prior, friend);
        var follower = Character(53, "Follower");
        follower = follower with { Gameplay = follower.Gameplay with { Client110Friends = [identity] } };
        var other = Character(54, "Other") with { Gameplay = follower.Gameplay };
        var account = new LocalAccountSnapshot("cloud:202", viewer.Id, 1, LocalEntryPhase.TownReady, [follower, other], follower);
        var channel = new LocalChannelState(LocalChannelKind.Town, Ready: true) { SelectionGeneration = 1 };
        var friendAssets = new LocalAssetsSnapshot(subject.Id, 1, friend.Id, friend.Revision, []);
        await subject.SubmitAsync(new Seed(prior with { Phase = LocalEntryPhase.CharacterList, Selected = null }, friendAssets, channel));
        async Task View(LocalCharacter current, long generation)
        {
            await viewer.SubmitAsync(new Seed(account with { Selected = current },
                new LocalAssetsSnapshot(viewer.Id, 1, current.Id, current.Revision, []),
                channel with { SelectionGeneration = generation }));
        }
        await View(follower, 1);
        var queued = new List<Func<bool>>();
        var recipient = Context(viewer, out _) with
        {
            TrySendProjection = (_, guard, _) => { queued.Add(guard); return true; }
        };
        var source = Context(subject, out _);
        await Client110FriendModule.PublishDepartureAsync(prior, subject.Id, () => [source, recipient], default);
        var guard = queued.Single();
        await View(follower with { X = 400 }, 1);
        Check.True(guard(), "Walking must not cancel a valid offline notice");
        if (change == 0)
            await subject.SubmitAsync(new Seed(prior, friendAssets, channel with { SelectionGeneration = 2 }));
        else
            await View(change == 1 ? follower : other, 2);
        Check.True(!guard(), "A stale offline notice would overwrite the new online state");
    }

    private static async Task DepartureAfterCanceledReplyAsync()
    {
        var store = new FriendStore();
        await using var departing = new GameSession(16, new SeedExecutor());
        await SeedAsync(departing, store, Character(10, "Friend"));
        var prior = departing.Snapshot.Get<LocalAccountSnapshot>()!;
        var identity = LocalClient110FriendIdentity.From(1, prior, prior.Selected!);

        await using var follower = new GameSession(16, new SeedExecutor());
        var viewer = Character(53, "Follower");
        viewer = viewer with { Gameplay = viewer.Gameplay with { Client110Friends = [identity] } };
        await SeedAsync(follower, store, viewer);
        var followerContext = Context(follower, out var frames);
        var send = followerContext.SendAsync;
        followerContext = followerContext with
        {
            SendAsync = (frame, token) =>
            {
                token.ThrowIfCancellationRequested();
                return send(frame, token);
            }
        };
        var context = Context(departing, out _) with { OnlinePeers = () => [followerContext] };
        using var request = new CancellationTokenSource();
        var failure = new OperationCanceledException(request.Token);
        var route = new Client110FriendModule().WrapDeparture(new CancelReplyAfterDeparture(prior, request, failure));
        try
        {
            await route.HandleAsync(Packet(3, []), context, request.Token);
            throw new InvalidOperationException("Expected the original canceled reply");
        }
        catch (OperationCanceledException observed)
        {
            Check.True(ReferenceEquals(failure, observed));
        }
        Check.True(departing.Snapshot.Get<LocalAccountSnapshot>()!.Selected is null);
        Check.Equal((ushort)1742, frames.Single().Opcode);
        Check.Equal((byte)0, frames.Single().Body[31]);
    }

    private sealed class CancelReplyAfterDeparture(LocalAccountSnapshot prior, CancellationTokenSource request,
        OperationCanceledException failure) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
            await context.Session.SubmitAsync(new Seed(prior with
            {
                Phase = LocalEntryPhase.CharacterList, Selected = null
            }, assets), token);
            request.Cancel();
            throw failure;
        }
    }

    private static async Task FriendLifecycleAsync()
    {
        var store = new FriendStore();
        var module = new Client110FriendModule();
        await using var session = new GameSession(16, new LocalClient110FriendExecutor(store, store, store, new SeedExecutor()));
        await SeedAsync(session, store, Character(53, "Sender"));
        var target = Character(10, "\u83e0\u841d\u6c14\u529f");
        store.SetTarget(target);
        var context = Context(session, out var frames);
        var routes = module.Routes().ToDictionary(route => route.Key.Opcode, route => route.Value);
        var add = Convert.FromHexString("0A000108000000B2A4C2DCC6F8B9A6");
        async Task<RouteResult> Send(ushort opcode, byte[] body)
        {
            frames.Clear();
            return await routes[opcode].HandleAsync(Packet(opcode, body), context, CancellationToken.None);
        }

        store.FailNextCommit = true;
        var failed = await Send(290, add);
        Check.Equal("Client110FriendPersistenceFailure", failed.Outcome);
        Check.Equal(1, frames.Count);
        Check.Equal((byte)0, frames[0].Body[0]);
        Check.True(store.Account.Selected!.Gameplay.Client110Friends is null);
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Client110Friends is null);

        Check.Equal("Client110FriendAdded", (await Send(290, add)).Outcome);
        Check.Bytes([1], frames[0].Body);
        Check.Equal((ushort)273, frames[1].Opcode);
        Check.Equal((1, 1, (ushort)0, target.Name, (byte)0), ReadFriendList(frames[1].Body));
        long revision = store.Account.Selected!.Revision;
        Check.Equal("Client110FriendAlreadyAdded", (await Send(290, add)).Outcome);
        Check.Equal(revision, store.Account.Selected!.Revision);
        Check.Equal((0, 1, (ushort)0, target.Name, (byte)0), ReadFriendList(frames[1].Body));

        var saved = store.Account.Selected!;
        var renamed = target with { Name = "Renamed" };
        store.SetTarget(renamed);
        await using var reconnect = new GameSession(16, new LocalClient110FriendExecutor(store, store, store, new SeedExecutor()));
        await SeedAsync(reconnect, store, saved, epoch: 2);
        await using var onlineFriend = new GameSession(16, new SeedExecutor());
        await using var players = new LocalPlayerConnections(4);
        var friendAccount = store.Targets[renamed.Id].Account with
        {
            OwnerGuid = onlineFriend.Id, Epoch = 1, Phase = LocalEntryPhase.TownReady, Selected = renamed
        };
        var channel = new LocalChannelState(LocalChannelKind.Town, Ready: true) { SelectionGeneration = 1 };
        var friendAssets = new LocalAssetsSnapshot(onlineFriend.Id, 1, renamed.Id, renamed.Revision, []);
        await onlineFriend.SubmitAsync(new Seed(friendAccount, friendAssets, channel,
            new LocalCommunityStatus(onlineFriend.Id, 1, renamed.Id, 1, 5, 1)));
        players.Register(onlineFriend);
        var binding = players.BindAuthenticated(onlineFriend, TransportKind.Game, friendAccount.Account, 19,
            (_, _, _) => ValueTask.CompletedTask, onlineFriend.Cancel);
        players.Admit(binding);
        var reconnectContext = Context(reconnect, out var reconnectFrames) with { Players = players };
        var entry = module.WrapEntry(new ReadyEntry());
        await entry.HandleAsync(Packet(120, []), reconnectContext, CancellationToken.None);
        Check.Equal((0, 1, renamed.Id, renamed.Name, (byte)5), ReadFriendList(reconnectFrames.Single().Body));
        await entry.HandleAsync(Packet(120, []), reconnectContext, CancellationToken.None);
        Check.Equal(1, reconnectFrames.Count);
        await Client110FriendModule.PublishDepartureAsync(friendAccount, onlineFriend.Id, () => [reconnectContext], CancellationToken.None);
        var presence = reconnectFrames.Last();
        Check.Equal((ushort)1742, presence.Opcode);
        Check.Equal((byte)0, presence.Body[31]);

        Func<bool>? departureGuard = null;
        var queuedFollower = reconnectContext with
        {
            TrySendProjection = (_, guard, _) =>
            {
                departureGuard = guard;
                return true;
            }
        };
        var currentPeers = new List<RouteContext> { queuedFollower };
        await Client110FriendModule.PublishDepartureAsync(friendAccount, onlineFriend.Id, () => currentPeers, CancellationToken.None);
        Check.True(departureGuard is not null && departureGuard());
        await using var takeover = new GameSession(16, new SeedExecutor());
        await takeover.SubmitAsync(new Seed(friendAccount with { OwnerGuid = takeover.Id, Epoch = 2 },
            friendAssets, channel));
        currentPeers.Add(Context(takeover, out _));
        Check.True(!departureGuard!());

        reconnectFrames.Clear();
        var delete = new PacketWriter().Block([]).U8(0).Block(Encoding.ASCII.GetBytes(renamed.Name)).Bytes();
        var removed = await routes[119].HandleAsync(Packet(119, delete), reconnectContext, CancellationToken.None);
        Check.Equal("Client110FriendRemoved", removed.Outcome);
        Check.Equal(2, reconnectFrames.Count);
        Check.Equal((byte)1, reconnectFrames[0].Body[0]);
        Check.Equal((byte)2, reconnectFrames[1].Body[0]);
        Check.Equal(0, store.Account.Selected!.Gameplay.Client110Friends!.Value.Length);
        reconnectFrames.Clear();
        var retryRemove = await routes[119].HandleAsync(Packet(119, delete), reconnectContext, CancellationToken.None);
        Check.Equal("Client110FriendRemovalMissing", retryRemove.Outcome);
        Check.Equal((byte)0, reconnectFrames[0].Body[0]);
        Check.Equal((0, 0, (ushort)0, string.Empty, (byte)0), ReadFriendList(reconnectFrames[1].Body));

        store.Targets.Remove(target.Id);
        await using var deletedLogin = new GameSession(16, new LocalClient110FriendExecutor(store, store, store, new SeedExecutor()));
        await SeedAsync(deletedLogin, store, saved, epoch: 3);
        var deletedContext = Context(deletedLogin, out var deletedFrames);
        await entry.HandleAsync(Packet(120, []), deletedContext, CancellationToken.None);
        Check.Equal((0, 0, (ushort)0, string.Empty, (byte)0), ReadFriendList(deletedFrames.Single().Body));

        var recreated = target with { Created = target.Created + 1 };
        store.SetTarget(recreated);
        await using var anotherLogin = new GameSession(16, new LocalClient110FriendExecutor(store, store, store, new SeedExecutor()));
        await SeedAsync(anotherLogin, store, saved, epoch: 4);
        var anotherContext = Context(anotherLogin, out var otherFrames);
        await entry.HandleAsync(Packet(120, []), anotherContext, CancellationToken.None);
        Check.Equal((0, 0, (ushort)0, string.Empty, (byte)0), ReadFriendList(otherFrames.Single().Body));
    }

    private static async Task CapacityAndLeaseAsync()
    {
        var store = new FriendStore();
        var module = new Client110FriendModule();
        var routes = module.Routes().ToDictionary(route => route.Key.Opcode, route => route.Value);
        var targetRows = Enumerable.Range(1, 64).Select(index => Character(checked((ushort)index), $"Friend{index}")).ToArray();
        foreach (var target in targetRows)
            store.SetTarget(target);
        store.SetTarget(Character(90, "Another"));
        var source = Character(80, "Self");
        source = source with { Gameplay = source.Gameplay with { Client110Friends = targetRows
            .Select(target => LocalClient110FriendIdentity.From(1, store.Targets[target.Id].Account, target)).ToImmutableArray() } };
        store.SetTarget(source);
        await using var session = new GameSession(16, new LocalClient110FriendExecutor(store, store, store, new SeedExecutor()));
        await SeedAsync(session, store, source);
        var context = Context(session, out var frames);
        foreach (var name in new[] { "Another", "Self", "Missing" })
        {
            frames.Clear();
            var request = new PacketWriter().U16(ushort.MaxValue).U8(1).Block(Encoding.ASCII.GetBytes(name)).Bytes();
            var rejected = await routes[290].HandleAsync(Packet(290, request), context, CancellationToken.None);
            Check.Equal("Client110FriendRejected", rejected.Outcome);
            Check.Equal((byte)0, frames.Single().Body[0]);
            Check.Equal(64, store.Account.Selected!.Gameplay.Client110Friends!.Value.Length);
        }
        frames.Clear();
        store.LeaseLost = true;
        var stale = await routes[290].HandleAsync(Packet(290,
            new PacketWriter().U16(1).U8(1).Block("Friend1"u8).Bytes()), context, CancellationToken.None);
        Check.Equal("Client110FriendLeaseLost", stale.Outcome);
        Check.Equal(0, frames.Count);
        Check.Throws<ProtocolException>(() => Client110FriendPackets.ReadAdd(
            new PacketWriter().U16(1).U8(1).Block(new byte[20]).Bytes()));
    }

    private static (int Kind, int Count, ushort Uid, string Name, byte Status) ReadFriendList(byte[] body)
    {
        var reader = new PacketReader(body);
        int kind = reader.I32();
        int count = reader.I32();
        if (count == 0) return (kind, count, 0, string.Empty, 0);
        Check.Equal((byte)1, reader.U8());
        ushort uid = reader.U16();
        string name = Encoding.GetEncoding(936).GetString(reader.Block(19));
        reader.Raw(12);
        byte status = reader.U8();
        reader.U32();
        reader.End();
        return (kind, count, uid, name, status);
    }

    private static async Task SeedAsync(GameSession session, FriendStore store, LocalCharacter character, long epoch = 1)
    {
        var account = new LocalAccountSnapshot("cloud:200", session.Id, epoch, LocalEntryPhase.TownReady, [character], character);
        var assets = new LocalAssetsSnapshot(session.Id, epoch, character.Id, character.Revision, []);
        store.Seed(account, assets);
        await session.SubmitAsync(new Seed(account, assets));
    }

    private static RouteContext Context(GameSession session, out List<WirePacket> frames)
    {
        var capture = new List<WirePacket>();
        frames = capture;
        return new(session, (raw, _) =>
        {
            capture.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
    }

    private static WirePacket Packet(ushort opcode, byte[] body)
        => new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 1, false, body, []);

    private static LocalCharacter Character(ushort id, string name)
        => new(id, 0, name, 1, 110, 1700000000, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 78, 0, 20, 20, 0, 0, new string('1', 64));

    private sealed record Seed(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets,
        LocalChannelState? Channel = null, LocalCommunityStatus? Status = null) : SessionCommand;
    private sealed record SeedOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class SeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is not Seed seed)
                throw new NotSupportedException();
            var changes = ImmutableArray.CreateBuilder<IModuleState>();
            changes.Add(seed.Account);
            changes.Add(seed.Assets);
            if (seed.Channel is not null)
                changes.Add(seed.Channel);
            if (seed.Status is not null)
                changes.Add(seed.Status);
            return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(changes.ToImmutable())));
        }
    }

    private sealed class ReadyEntry : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult("LocalEntryTownReady"));
    }

    private sealed class FriendStore : ILocalAssetsStore, ILocalClient110FriendDirectory, ILocalSocialTransferStore
    {
        private readonly Client110BakalRaidTests.InMemoryBakalMailStore _assets = new();
        public LocalAccountSnapshot Account => _assets.Account;
        public Dictionary<ushort, LocalSocialCharacter> Targets { get; } = [];
        public bool FailNextCommit { get; set; }
        public bool LeaseLost { get; set; }

        public void Seed(LocalAccountSnapshot account, LocalAssetsSnapshot assets) => _assets.Seed(account, assets);
        public void SetTarget(LocalCharacter character)
        {
            var account = new LocalAccountSnapshot($"cloud:{character.Id}", Guid.Empty, 0,
                LocalEntryPhase.Authenticated, [character], null);
            Targets[character.Id] = new(account, character);
        }
        public Task<IReadOnlyList<LocalSocialCharacter>> ReadClient110FriendTargetsAsync(
            IReadOnlyList<ushort> characters, CancellationToken token)
            => Task.FromResult<IReadOnlyList<LocalSocialCharacter>>(characters.Where(Targets.ContainsKey).Select(id => Targets[id]).ToArray());

        public Task<LocalSocialCharacter?> FindSocialCharacterAsync(string name, CancellationToken token)
            => Task.FromResult(Targets.Values.SingleOrDefault(row => LocalEntryRules.NameKey(row.Character.Name) == LocalEntryRules.NameKey(name)));

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => LeaseLost ? throw new LocalEntryLeaseException() : _assets.ReadAssetsAsync(expected, token);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => _assets.PrepareAssetsAsync(expected, before, next, token);

        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
        {
            var write = await _assets.PrepareGameplayChangeAsync(expected, before, nextCharacter, next, token);
            bool fail = FailNextCommit;
            FailNextCommit = false;
            return fail ? new FailedCommit(write) : write;
        }

        public Task<LocalSocialParticipant> ReadSocialParticipantAsync(LocalAccountSnapshot expected, CancellationToken token)
            => throw new NotSupportedException();

        public ValueTask<IPreparedLocalSocialTransferWrite> PrepareSocialTransferAsync(LocalSocialTransferPlan plan, CancellationToken token)
            => throw new NotSupportedException();
    }

    private sealed class FailedCommit(IPreparedLocalAssetsWrite inner) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount => inner.ProposedAccount;
        public LocalAssetsSnapshot ProposedAssets => inner.ProposedAssets;
        public void Commit() => throw new LocalEntryPersistenceException("test commit", new IOException("Injected storage failure"));
        public void Dispose() => inner.Dispose();
    }

    private static async Task AccountFriendDepartureUpdatesLastSeenAsync()
    {
        var initial = Client110AccountFriendState.Empty with { Friends = [new Client110AccountFriendEntry("cloud:301", "AdvA", 0, "", 1000)] };
        var updated = Client110AccountFriendRules.TouchFriendLastSeen(initial, "cloud:301", 2000);
        Check.Equal(2000L, updated.Friends[0].LastSeenUnix);
        // Never regresses timestamp
        var older = Client110AccountFriendRules.TouchFriendLastSeen(updated, "cloud:301", 1500);
        Check.Equal(2000L, older.Friends[0].LastSeenUnix);
        // Non-matching account unchanged
        var other = Client110AccountFriendRules.TouchFriendLastSeen(updated, "cloud:399", 3000);
        Check.Equal(2000L, other.Friends[0].LastSeenUnix);

        var store = new InMemoryAccountFriendStore();
        store.States["cloud:301"] = Client110AccountFriendState.Empty with { Friends = [new Client110AccountFriendEntry("cloud:302", "AdvB", 0, "", 1000)] };
        store.States["cloud:302"] = Client110AccountFriendState.Empty with { Friends = [new Client110AccountFriendEntry("cloud:301", "AdvA", 0, "", 1000)] };

        await using var sessionA = new GameSession(1, new SeedExecutor());
        await using var sessionB = new GameSession(2, new SeedExecutor());
        var charA = Character(1, "Alpha");
        var charB = Character(2, "Beta");
        var accA = new LocalAccountSnapshot("cloud:301", sessionA.Id, 1, LocalEntryPhase.TownReady, [charA], charA);
        var accB = new LocalAccountSnapshot("cloud:302", sessionB.Id, 1, LocalEntryPhase.TownReady, [charB], charB);
        await sessionA.SubmitAsync(new Seed(accA, new LocalAssetsSnapshot(sessionA.Id, 1, charA.Id, charA.Revision, [])));
        await sessionB.SubmitAsync(new Seed(accB, new LocalAssetsSnapshot(sessionB.Id, 1, charB.Id, charB.Revision, [])));
        var ctxB = Context(sessionB, out var framesB);

        await Client110AccountFriendModule.RecordDepartureAsync(
            store, accA, sessionA.Id, () => [ctxB], CancellationToken.None, nowUnixOverride: 5000);

        var savedB = await store.ReadAsync("cloud:302", CancellationToken.None);
        Check.Equal(5000L, savedB.Friends[0].LastSeenUnix);
        Check.True(framesB.Any(f => f.Class == 0 && f.Opcode == Client110AccountFriendPackets.FriendInfoNoticeOpcode));
    }

    private sealed class InMemoryAccountFriendStore : IClient110AccountFriendStore
    {
        public Dictionary<string, Client110AccountFriendState> States { get; } = new(StringComparer.Ordinal);
        public Task<Client110AccountFriendState> ReadAsync(string account, CancellationToken token)
            => Task.FromResult(States.TryGetValue(account, out var s) ? s : Client110AccountFriendState.Empty);
        public Task<(string Account, string AdventureName)?> FindByAdventureNameAsync(string adventureName, CancellationToken token)
            => Task.FromResult<(string, string)?>(null);
        public Task<Client110AccountFriendState> MutateSingleAsync(
            string account, Func<Client110AccountFriendState, Client110AccountFriendState> mutate, CancellationToken token)
        {
            var cur = States.TryGetValue(account, out var s) ? s : Client110AccountFriendState.Empty;
            var next = mutate(cur);
            States[account] = next;
            return Task.FromResult(next);
        }
        public Task<(Client110AccountFriendState First, Client110AccountFriendState Second)> MutatePairAsync(
            string accountA, string accountB,
            Func<Client110AccountFriendState, Client110AccountFriendState, (Client110AccountFriendState, Client110AccountFriendState)> mutate,
            CancellationToken token)
        {
            var a = States.TryGetValue(accountA, out var sa) ? sa : Client110AccountFriendState.Empty;
            var b = States.TryGetValue(accountB, out var sb) ? sb : Client110AccountFriendState.Empty;
            var res = mutate(a, b);
            States[accountA] = res.Item1;
            States[accountB] = res.Item2;
            return Task.FromResult(res);
        }
    }
}