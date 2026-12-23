using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class Client110ActiveEventsFixTests
{
    private static async Task AccountFriendGroupReply(ushort opcode, byte requested)
    {
        const long now = 1764800000;
        const string peer = "cloud:905";
        var store = new InMemoryClient110AccountFriendStore();
        store.RegisterAdventureName(peer, "BetaAdv");
        await using var session = new GameSession(16, new SeedStateExecutor());
        var (self, assets) = MakeTownAccountAndAssets(session.Id, "cloud:904", 201, "AlphaChar", "AlphaAdv", []);
        await session.SubmitAsync(new SeedStateCommand(self, assets));
        if (opcode != 1431)
            await store.MutatePairAsync(new(self, static () => true), peer, (a, b) =>
            {
                var invite = Client110AccountFriendRules.AddRequest(b, a, peer, "BetaAdv", self.Account, "AlphaAdv",
                    "hi", 2, "theirs", now);
                if (opcode == 1432) return (invite.Target, invite.Sender);
                var pair = Client110AccountFriendRules.Accept(invite.Target, invite.Sender,
                    self.Account, "AlphaAdv", peer, "BetaAdv", 1, "old", now);
                return (pair.Accepter, pair.Requester);
            }, default);
        var module = new Client110AccountFriendModule(store, () => DateTimeOffset.FromUnixTimeSeconds(now));
        var packets = new List<WirePacket>();
        var ctx = new RouteContext(session, (frame, _) =>
        {
            packets.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var input = new PacketWriter(48).Block("betaadv"u8.ToArray());
        if (opcode == 1431) input.Block("hi"u8.ToArray());
        if (opcode == 1435) input.Block("mine"u8.ToArray()).U8(requested);
        else input.U8(requested).Block("mine"u8.ToArray());
        var handler = module.Routes().Single(r => r.Key.Opcode == opcode).Value;
        await handler.HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 82, false,
            input.Bytes(), []), ctx, default);

        var current = await store.ReadAsync(self.Account, default);
        byte expected = requested <= 4 ? requested : (byte)0;
        var reply = packets.Single(p => p.Opcode == opcode);
        Check.Equal((ushort)82, reply.Sequence);
        if (opcode == 1431)
        {
            var outgoing = current.OutgoingRequests.Single();
            Check.Equal(expected, outgoing.GroupIndex);
            Check.Equal("mine", outgoing.Memo);
            Check.Equal("", (await store.ReadAsync(peer, default)).IncomingRequests.Single().Memo);
        }
        else
        {
            var saved = current.Friends.Single();
            Check.Equal(expected, saved.GroupIndex);
            Check.Equal("mine", saved.Memo);
            Check.Equal("BetaAdv", saved.AdventureName);
            Check.Equal("theirs", (await store.ReadAsync(peer, default)).Friends.Single().Memo);
            packets.Clear();
            await module.ProjectAllAsync(ctx, 83, default);
            Check.Equal(expected, packets.Single(p => p.Opcode == 1364).Body[^6]);
        }
        var expectedBody = opcode == 1435
            ? Client110AccountFriendPackets.UpdateInfoAcceptedAck("BetaAdv", "mine", expected)
            : Client110AccountFriendPackets.AddOrAcceptAcceptedAck("BetaAdv", expected, "mine");
        Check.True(reply.Body.SequenceEqual(expectedBody), "Friend reply must agree with the committed group and name");
    }

    // Interleave the other user's transaction immediately after the handler's unlocked read.
    internal sealed class AfterRequestRead(IClient110AccountFriendStore inner, Func<Task> afterRead, Func<Task>? beforeWrite = null)
        : IClient110AccountFriendStore
    {
        public async Task<Client110AccountFriendState> ReadAsync(string account, CancellationToken token)
        {
            var observed = await inner.ReadAsync(account, token);
            await afterRead();
            return observed;
        }

        public Task<(string Account, string AdventureName)?> FindByAdventureNameAsync(string name, CancellationToken token)
            => inner.FindByAdventureNameAsync(name, token);

        public Task<Client110AccountFriendState> TouchLastSeenAsync(
            string account, string departed, Guid friendshipId, long nowUnix, CancellationToken token)
            => inner.TouchLastSeenAsync(account, departed, friendshipId, nowUnix, token);

        public async Task<Client110AccountFriendState> MutateSingleAsync(Client110AccountFriendWriter account,
            Func<Client110AccountFriendState, Client110AccountFriendState> mutate, CancellationToken token)
        {
            if (beforeWrite is not null) await beforeWrite();
            return await inner.MutateSingleAsync(account, mutate, token);
        }

        public async Task<(Client110AccountFriendState First, Client110AccountFriendState Second)> MutatePairAsync(
            Client110AccountFriendWriter a, string b, Func<Client110AccountFriendState, Client110AccountFriendState,
                (Client110AccountFriendState, Client110AccountFriendState)> mutate, CancellationToken token)
        {
            if (beforeWrite is not null) await beforeWrite();
            return await inner.MutatePairAsync(a, b, mutate, token);
        }
    }

    private static async Task FriendWriteLogin(ushort opcode, bool revision = false)
    {
        const long now = 1764800000;
        var store = new InMemoryClient110AccountFriendStore();
        await using var session = new GameSession(16, new SeedStateExecutor());
        await using var peer = new GameSession(16, new SeedStateExecutor());
        var (self, assets) = MakeTownAccountAndAssets(session.Id, "cloud:904", 201, "AlphaChar", "AlphaAdv", []);
        var (other, theirs) = MakeTownAccountAndAssets(peer.Id, "cloud:905", 202, "BetaChar", "BetaAdv", []);
        await session.SubmitAsync(new SeedStateCommand(self, assets));
        await peer.SubmitAsync(new SeedStateCommand(other, theirs));
        store.RegisterAdventureName(other.Account, "BetaAdv");
        if (opcode is >= 1432 and <= 1435)
            await store.MutatePairAsync(new(self, static () => true), other.Account, (a, b) =>
            {
                var invite = Client110AccountFriendRules.AddRequest(b, a, other.Account, "BetaAdv",
                    self.Account, "AlphaAdv", "hi", 2, "theirs", now);
                if (opcode is 1432 or 1434) return (invite.Target, invite.Sender);
                var pair = Client110AccountFriendRules.Accept(invite.Target, invite.Sender,
                    self.Account, "AlphaAdv", other.Account, "BetaAdv", 1, "old", now);
                return (pair.Accepter, pair.Requester);
            }, default);
        var before = await store.ReadAsync(self.Account, default);
        var remote = await store.ReadAsync(other.Account, default);
        bool changed = false;
        async Task Change()
        {
            changed = true;
            var next = revision ? self with { AssetRevision = self.AssetRevision + 1 } : opcode switch
            {
                1432 => self with { Phase = LocalEntryPhase.Exited },
                1433 => self with { Account = "cloud:912" },
                _ => self with { Epoch = self.Epoch + 1 }
            };
            await session.SubmitAsync(new SeedStateCommand(next, assets));
        }
        var delayed = opcode is 1432 or 1433 or 1434
            ? new AfterRequestRead(store, Change)
            : new AfterRequestRead(store, () => Task.CompletedTask, Change);
        int replies = 0, notices = 0;
        var recipient = new RouteContext(peer, (_, _) => { notices++; return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var sender = new RouteContext(session, (_, _) => { replies++; return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true, OnlinePeers = () => [recipient] };
        var input = new PacketWriter(64);
        if (opcode == 1434) input.U8(4);
        input.Block("BetaAdv"u8);
        if (opcode == 1431) input.Block("hi"u8);
        if (opcode is 1431 or 1432) input.U8(1).Block("mine"u8);
        if (opcode == 1435) input.Block("edited"u8).U8(3);
        var body = opcode == 1675 ? new byte[61] : input.Bytes();
        if (opcode == 1675) body[17] = (byte)'G';
        var handler = new Client110AccountFriendModule(delayed, () => DateTimeOffset.FromUnixTimeSeconds(now))
            .Routes().Single(r => r.Key.Opcode == opcode).Value;
        await handler.HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 82, false,
            body, []), sender, default);
        Check.True(changed);
        var mine = await store.ReadAsync(self.Account, default);
        var theirsNow = await store.ReadAsync(other.Account, default);
        if (revision)
        {
            Check.Equal("mine", mine.Friends.Single().Memo);
            Check.Equal("theirs", theirsNow.Friends.Single().Memo);
            Check.Equal(3, replies);
            Check.Equal(2, notices);
            return;
        }
        Check.Equal(before, mine);
        Check.Equal(remote, theirsNow);
        Check.Equal(0, replies);
        Check.Equal(0, notices);
    }

    private enum ReplyChange { Exit, Queued, Relog, Account, Revision }

    private static async Task FriendReplyLogin(ushort opcode, ReplyChange change)
    {
        const long now = 1764800000;
        var store = new InMemoryClient110AccountFriendStore();
        await using var session = new GameSession(16, new SeedStateExecutor());
        await using var peer = new GameSession(16, new SeedStateExecutor());
        var (self, assets) = MakeTownAccountAndAssets(session.Id, "cloud:904", 201, "AlphaChar", "AlphaAdv", []);
        var (other, theirs) = MakeTownAccountAndAssets(peer.Id, "cloud:905", 202, "BetaChar", "BetaAdv", []);
        await session.SubmitAsync(new SeedStateCommand(self, assets));
        await peer.SubmitAsync(new SeedStateCommand(other, theirs));
        store.RegisterAdventureName(other.Account, "BetaAdv");
        if (opcode == 1432)
            await store.MutatePairAsync(new(self, static () => true), other.Account, (a, b) =>
            {
                var invite = Client110AccountFriendRules.AddRequest(b, a, other.Account, "BetaAdv", self.Account,
                    "AlphaAdv", "hi", 2, "theirs", now);
                return (invite.Target, invite.Sender);
            }, default);

        var notices = new List<ushort>();
        var recipient = new RouteContext(peer, async (frame, _) =>
        {
            notices.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient).Opcode);
            if (change == ReplyChange.Exit && notices.Count == 1)
                await session.SubmitAsync(new SeedStateCommand(self with { Phase = LocalEntryPhase.Exited }, assets));
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var replies = new List<ushort>();
        var sender = new RouteContext(session, async (frame, _) =>
        {
            var packet = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient);
            Check.Equal((ushort)82, packet.Sequence);
            replies.Add(packet.Opcode);
            if (packet.Opcode == opcode && change == ReplyChange.Relog)
                await session.SubmitAsync(new SeedStateCommand(self with { Epoch = self.Epoch + 1 }, assets));
            if (packet.Opcode == 1364 && change == ReplyChange.Account)
                await session.SubmitAsync(new SeedStateCommand(self with { Account = "cloud:912" }, assets));
            if (packet.Opcode == opcode && change == ReplyChange.Revision)
                await session.SubmitAsync(new SeedStateCommand(self with { AssetRevision = self.AssetRevision + 1 }, assets));
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true, OnlinePeers = () => [recipient] };
        int queued = 0;
        if (change == ReplyChange.Queued)
            sender = sender with
            {
                SendCompletedAsync = async (frame, guard, _) =>
                {
                    queued++;
                    Check.Equal(opcode, PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient).Opcode);
                    Check.True(guard?.Invoke() == true);
                    await session.SubmitAsync(new SeedStateCommand(self with { Account = "cloud:912" }, assets));
                    Check.True(guard?.Invoke() == false);
                    throw new LocalPlayerProjectionStaleException();
                }
            };
        var input = new PacketWriter(48).Block("betaadv"u8.ToArray());
        if (opcode == 1431) input.Block("hi"u8.ToArray());
        input.U8(1).Block("mine"u8.ToArray());
        var module = new Client110AccountFriendModule(store, () => DateTimeOffset.FromUnixTimeSeconds(now));
        var handler = module.Routes().Single(r => r.Key.Opcode == opcode).Value;
        await handler.HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 82, false,
            input.Bytes(), []), sender, default);

        var saved = await store.ReadAsync(self.Account, default);
        var remote = await store.ReadAsync(other.Account, default);
        if (opcode == 1431)
        {
            Check.Equal("mine", saved.OutgoingRequests.Single().Memo);
            Check.Equal("", remote.IncomingRequests.Single().Memo);
            Check.True(notices.SequenceEqual(new ushort[] { 1365 }));
        }
        else
        {
            Check.Equal("mine", saved.Friends.Single().Memo);
            Check.Equal("theirs", remote.Friends.Single().Memo);
            Check.True(notices.SequenceEqual(new ushort[] { 1364, 1365 }));
        }
        Check.Equal(change == ReplyChange.Queued ? 1 : 0, queued);
        int count = change switch { ReplyChange.Exit or ReplyChange.Queued => 0, ReplyChange.Relog => 1, ReplyChange.Account => 2, _ => 3 };
        Check.True(replies.SequenceEqual(new ushort[] { opcode, 1364, 1365 }.Take(count)));
    }

    private enum RefreshStep { Read, Groups, Friends, Deadline, Revision }

    private static async Task FriendRefresh(RefreshStep step)
    {
        const long deadline = 1764800000;
        long now = deadline - 1;
        var store = new InMemoryClient110AccountFriendStore();
        await using var session = new GameSession(16, new SeedStateExecutor());
        var (self, assets) = MakeTownAccountAndAssets(session.Id, "cloud:904", 201, "AlphaChar", "AlphaAdv", []);
        await session.SubmitAsync(new SeedStateCommand(self, assets));
        var saved = await store.MutateSingleAsync(new(self, static () => true), s => s with
        {
            Friends = [new("cloud:905", "Beta", 1, "private", now - 90)],
            IncomingRequests = [new("cloud:906", "Incoming", "hi", 0, "", deadline)],
            OutgoingRequests = [new("cloud:907", "Outgoing", "bye", 0, "", deadline),
                new("cloud:908", "Later", "ok", 0, "", deadline + 1)]
        }, default);
        var observed = new AfterRequestRead(store, async () =>
        {
            if (step == RefreshStep.Read)
                await session.SubmitAsync(new SeedStateCommand(self with { Epoch = self.Epoch + 1 }, assets));
        });
        var frames = new List<WirePacket>();
        var context = new RouteContext(session, async (frame, _) =>
        {
            var packet = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient);
            frames.Add(packet);
            if (packet.Opcode == 1690 && step == RefreshStep.Groups)
                await session.SubmitAsync(new SeedStateCommand(self with { Phase = LocalEntryPhase.Exited }, assets));
            if (packet.Opcode == 1690 && step == RefreshStep.Revision)
                await session.SubmitAsync(new SeedStateCommand(self with { AssetRevision = self.AssetRevision + 1 }, assets));
            if (packet.Opcode == 1364 && step == RefreshStep.Friends)
                await session.SubmitAsync(new SeedStateCommand(self with { Account = "cloud:912" }, assets));
            if (packet.Opcode == 1364 && step == RefreshStep.Deadline) now = deadline;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var module = new Client110AccountFriendModule(observed, () => DateTimeOffset.FromUnixTimeSeconds(now));
        await module.ProjectAllAsync(context, 88, default);
        int count = step switch { RefreshStep.Read => 0, RefreshStep.Groups => 1, RefreshStep.Friends => 2, _ => 3 };
        Check.True(frames.Select(p => p.Opcode).SequenceEqual(new ushort[] { 1690, 1364, 1365 }.Take(count)));
        Check.True(frames.All(p => p.Sequence == 88));
        if (step == RefreshStep.Deadline)
            Check.Bytes(Client110AccountFriendPackets.RequestInfoNotice([new(1, "Later", "ok", (uint)deadline + 1)]), frames[^1].Body);
        if (step == RefreshStep.Revision) Check.Equal((byte)3, frames[^1].Body[0]);
        Check.True(ReferenceEquals(saved, await store.ReadAsync(self.Account, default)));
    }

    private static async Task FriendRequestDelayedAck()
    {
        long now = 1764800000;
        var store = new InMemoryClient110AccountFriendStore();
        store.RegisterAdventureName("cloud:905", "Beta");
        await using var session = new GameSession(16, new SeedStateExecutor());
        var (self, assets) = MakeTownAccountAndAssets(session.Id, "cloud:904", 201, "AlphaChar", "AlphaAdv", []);
        await session.SubmitAsync(new SeedStateCommand(self, assets));
        await store.MutateSingleAsync(new(self, static () => true), s => s with
        {
            IncomingRequests = [new("cloud:906", "Expiring", "hi", 0, "", now + 1)]
        }, default);
        var frames = new List<WirePacket>();
        var context = new RouteContext(session, (frame, _) =>
        {
            var packet = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient);
            frames.Add(packet);
            if (packet.Opcode == 1431) now++;
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var module = new Client110AccountFriendModule(store, () => DateTimeOffset.FromUnixTimeSeconds(now));
        var body = new PacketWriter().Block("Beta"u8.ToArray()).Block("hi"u8.ToArray()).U8(1).Block("note"u8.ToArray());
        var handler = module.Routes().Single(r => r.Key.Opcode == 1431).Value;
        var result = await handler.HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1431, 89, false,
            body.Bytes(), []), context, default);
        Check.Equal("Client110AccountFriendAddAccepted", result.Outcome);
        var sent = (await store.ReadAsync(self.Account, default)).OutgoingRequests.Single();
        Check.Equal(now - 1 + Client110AccountFriendRules.RequestTtlSeconds, sent.ExpireAtUnix);
        Check.Bytes(Client110AccountFriendPackets.RequestInfoNotice([new(1, "Beta", "hi", (uint)sent.ExpireAtUnix)]),
            frames.Single(p => p.Opcode == 1365).Body);
    }

    private static async Task RequestRace(ushort opcode, bool cancel, bool expire = false, bool missing = false)
    {
        long now = 1764800000;
        var store = new InMemoryClient110AccountFriendStore();
        await using var actor = new GameSession(16, new SeedStateExecutor());
        var (self, assets) = MakeTownAccountAndAssets(actor.Id, "cloud:904", 201, "AlphaChar", "AlphaAdv", []);
        await actor.SubmitAsync(new SeedStateCommand(self, assets));
        const string peer = "cloud:905";
        store.RegisterAdventureName(peer, "BetaAdv");
        var (sender, receiver) = cancel ? (self.Account, peer) : (peer, self.Account);

        async Task Issue(bool replace)
        {
            await store.MutatePairAsync(new(self with { Account = sender }, static () => true), receiver, (s, t) =>
            {
                if (replace)
                {
                    var removed = Client110AccountFriendRules.RefuseOrCancel(s, t, sender, receiver, 5, now);
                    Check.Equal((ushort)0, removed.ErrorCode);
                    (s, t) = (removed.Actor, removed.Peer);
                }
                var created = Client110AccountFriendRules.AddRequest(s, t, sender, cancel ? "AlphaAdv" : "BetaAdv",
                    receiver, cancel ? "BetaAdv" : "AlphaAdv", "same", 3, "original", now);
                Check.Equal((ushort)0, created.ErrorCode);
                return (created.Sender, created.Target);
            }, default);
        }

        if (!missing) await Issue(false);
        var interleaved = new AfterRequestRead(store, async () =>
        {
            if (expire) now += Client110AccountFriendRules.RequestTtlSeconds;
            else await Issue(!missing);
        });
        var module = new Client110AccountFriendModule(interleaved, () => DateTimeOffset.FromUnixTimeSeconds(now));
        var handler = module.Routes().Single(r => r.Key.Opcode == opcode).Value;
        var replies = new List<WirePacket>();
        var ctx = new RouteContext(actor, (bytes, _) =>
        {
            replies.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var body = new PacketWriter(48);
        if (opcode == 1434) body.U8(cancel ? (byte)5 : (byte)4);
        body.Block("BetaAdv"u8.ToArray());
        if (opcode == 1432) body.U8(1).Block("memo"u8.ToArray());
        var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 73, false, body.Bytes(), []);
        await handler.HandleAsync(packet, ctx, default);
        var reply = replies.Single();
        Check.Equal(opcode, reply.Opcode);
        Check.True(reply.Body.SequenceEqual(Client110AccountFriendPackets.RejectedAck(21)));
        var left = await store.ReadAsync(sender, default);
        var right = await store.ReadAsync(receiver, default);
        Check.True(left.Friends.IsEmpty && right.Friends.IsEmpty);
        Check.Equal(expire ? 0 : 1, left.OutgoingRequests.Length);
        Check.Equal(expire ? 0 : 1, right.IncomingRequests.Length);
        if (expire) return;
        var retry = new Client110AccountFriendModule(store, () => DateTimeOffset.FromUnixTimeSeconds(now));
        replies.Clear();
        await retry.Routes().Single(r => r.Key.Opcode == opcode).Value.HandleAsync(packet, ctx, default);
        Check.Equal((byte)1, replies[0].Body[0]);
        Check.True((await store.ReadAsync(sender, default)).OutgoingRequests.IsEmpty);
        Check.True((await store.ReadAsync(receiver, default)).IncomingRequests.IsEmpty);
    }

    private static Task LegacyRequestPair()
    {
        var receiver = System.Text.Json.JsonSerializer.Deserialize<Client110AccountFriendState>(
            """{"IncomingRequests":[{"PeerAccount":"b","AdventureName":"Beta","Message":"hi","GroupIndex":0,"Memo":"","ExpireAtUnix":2000}]}""")!;
        var sender = System.Text.Json.JsonSerializer.Deserialize<Client110AccountFriendState>(
            """{"OutgoingRequests":[{"PeerAccount":"a","AdventureName":"Alpha","Message":"hi","GroupIndex":3,"Memo":"saved","ExpireAtUnix":2000}]}""")!;
        var accepted = Client110AccountFriendRules.Accept(receiver, sender, "a", "Alpha", "b", "Beta", 1, "mine", 1000);
        Check.Equal((ushort)0, accepted.ErrorCode);
        Check.Equal((byte)1, accepted.Accepter.Friends.Single().GroupIndex);
        Check.Equal((byte)3, accepted.Requester.Friends.Single().GroupIndex);
        Check.Equal("saved", accepted.Requester.Friends.Single().Memo);
        var different = sender with { OutgoingRequests = [sender.OutgoingRequests.Single() with { Message = "other" }] };
        foreach (var other in new[] { different, Client110AccountFriendState.Empty })
        {
            var denied = Client110AccountFriendRules.Accept(receiver, other, "a", "Alpha", "b", "Beta", 1, "", 1000);
            Check.Equal((ushort)21, denied.ErrorCode);
            Check.True(denied.Accepter.Friends.IsEmpty && denied.Requester.Friends.IsEmpty);
        }
        Check.Equal((ushort)21, Client110AccountFriendRules.RefuseOrCancel(receiver, different, "a", "b", 4, 1000).ErrorCode);
        Check.Equal((ushort)0, Client110AccountFriendRules.RefuseOrCancel(receiver, Client110AccountFriendState.Empty, "a", "b", 4, 1000).ErrorCode);
        return Task.CompletedTask;
    }
}
