using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110AdvancedAndNoblesseTests
{
    private static async Task MeisterNativeVehicleSkipSequence()
    {
        var h = await CreateHarnessAsync(1, 140, 2, mountM1: true, mountM2: false);
        await using var session = h.Session;
        await h.SendAsync(2062, []);
        Check.Equal(0, h.Outbound.Count);
        await h.SendAsync(1986, []);
        Check.True(h.Session.Snapshot.Get<LocalDungeonState>()?.Definition is null);
        h.Outbound.Clear();

        await h.SendAsync(2062, []);
        AssertNativeFinishThenNextPhase();

        // A lost notification can be retried even though the server already advanced.
        h.Outbound.Clear();
        await h.SendAsync(2062, []);
        AssertNativeFinishThenNextPhase();

        var room = new LocalDungeonRoom(0, 0, 400004387u, []);
        var definition = new LocalDungeonDefinition(Client110AdvancedDungeonModule.MeisterPhase2DungeonId, 1, 0, 0, 0, room);
        var run = new LocalDungeonState(session.Id, 1, 1001, LocalDungeonPhase.Ready, 323, [definition.Id])
        { Definition = definition, Room = room };
        await session.SubmitAsync(new SeedStateCommand(run));
        h.Outbound.Clear();
        await h.SendAsync(2062, []);
        Check.Equal(0, h.Outbound.Count);
        Check.True(ReferenceEquals(run, session.Snapshot.Get<LocalDungeonState>()));

        await AssertMeisterSkipPeerDeliveryGuardsAsync();

        void AssertNativeFinishThenNextPhase()
        {
            Check.Equal(2, h.Outbound.Count);
            Check.True(h.Outbound.All(p => p.Class == 0 && p.Opcode == 2181 && p.Body.Length == 162));
            Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(h.Outbound[0].Body));
            Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(h.Outbound[0].Body.AsSpan(4)));
            Check.Equal((byte)1, h.Outbound[0].Body[24]);
            Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(h.Outbound[1].Body));
            Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(h.Outbound[1].Body.AsSpan(4)));
            Check.Equal((byte)2, h.Outbound[1].Body[24]);
        }
    }

    private static async Task AssertMeisterSkipPeerDeliveryGuardsAsync()
    {
        await using var parties = new LocalPartyWorld();
        await using var leader = new GameSession(64, new SeedExecutor());
        await using var teammate = new GameSession(64, new SeedExecutor());
        var pending = new List<(byte[][] Frames, Func<bool> Guard)>();
        RouteContext[] peers = [];

        // Deliberately keep both rounds in the same Unix second.
        var clock = new DateTimeOffset(2026, 11, 24, 15, 0, 0, TimeSpan.Zero);
        var routes = Client110AdvancedDungeonModule.Routes([], () => clock, parties: parties)
            .ToDictionary(pair => pair.Key, pair => pair.Value);

        async Task<Harness> CreateMember(GameSession session, ushort characterId, bool deferPartyFrames)
        {
            var character = MakeTestCharacter(110, 140, 2, characterId);
            var account = new LocalAccountSnapshot($"cloud:{characterId}", session.Id, 1,
                LocalEntryPhase.TownReady, [character], character);
            var channel = new LocalChannelState(LocalChannelKind.Town, Ready: true,
                Position: new LocalTownPoint(140, 2, 565, 234, 0)) { SelectionGeneration = 1 };
            await session.SubmitAsync(new SeedStateCommand(account, channel));
            var outbound = new List<WirePacket>();
            var context = new RouteContext(session, (raw, _) =>
            {
                outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 1,
                Client110Bridge = true,
                OnlinePeers = () => peers,
                FindOnlinePeer = id => peers.FirstOrDefault(peer => peer.Session.Id == id),
                TrySendBatch = (frames, guard) =>
                {
                    if (deferPartyFrames)
                        pending.Add((frames.ToArray(), guard));
                    return true;
                }
            };
            peers = [.. peers, context];
            return new Harness(session, context, routes, outbound);
        }

        var lead = await CreateMember(leader, 1001, deferPartyFrames: false);
        await CreateMember(teammate, 1002, deferPartyFrames: true);
        var leadIdentity = LocalPartyModule.CaptureScope(leader, 1, ready: true)!;
        var mateIdentity = LocalPartyModule.CaptureScope(teammate, 1, ready: true)!;
        Check.True((await parties.SetAsync(leadIdentity, LocalPartyPreferences.Default)).Accepted);
        Check.True((await parties.InviteAsync(leadIdentity, mateIdentity, 2u)).Accepted);
        Check.True((await parties.AnswerAsync(mateIdentity, 1001, accepted: true)).Accepted);

        await lead.SendAsync(1986, []);
        pending.Clear();
        await lead.SendAsync(2062, []);
        var firstRound = pending.Single();
        Check.Equal(2, firstRound.Frames.Length);
        var firstNotice = PacketCodec.Decode(firstRound.Frames[0], TransportKind.Game, PacketDirection.ServerToClient);
        Check.Equal((ushort)2181, firstNotice.Opcode);
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(firstNotice.Body.AsSpan(4)));
        Check.True(firstRound.Guard(), "The initial phase-1 finish is publishable before the teammate enters P2.");

        var room = new LocalDungeonRoom(0, 0, 400004387u, []);
        var definition = new LocalDungeonDefinition(Client110AdvancedDungeonModule.MeisterPhase2DungeonId, 1, 0, 0, 0, room);
        await teammate.SubmitAsync(new SeedStateCommand(new LocalDungeonState(teammate.Id, 1, 1002,
            LocalDungeonPhase.Ready, 323, [definition.Id]) { Definition = definition, Room = room }));
        Check.True(!firstRound.Guard(), "A teammate that enters P2 after queueing must not receive phase-1 finish.");

        await teammate.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
        await lead.SendAsync(1986, []);
        Check.True(!firstRound.Guard(), "Reopening the challenge must invalidate the queued phase-1 finish.");
        pending.Clear();
        await lead.SendAsync(2062, []);
        var nextRound = pending.Single();
        Check.True(nextRound.Guard(), "The new round's phase-1 finish should be publishable.");
        Check.True(!firstRound.Guard(), "A later skip in the same second must not revive the old round's notification.");

        pending.Clear();
        await lead.SendAsync(2062, []);
        Check.Equal(0, pending.Count);

        await AssertSharedPartyMeisterPhase1SkipAndMovieReturnAsync(followerDown: false);
        await AssertSharedPartyMeisterPhase1SkipAndMovieReturnAsync(followerDown: true);
    }

    /// <summary>
    /// 2026-12-10 线上双人机械七战神跳过一阶段回归测试：
    /// 验证双人进入一阶段共享副本 (400001561) 后，队长发 C2062 跳过绝不提前调 CloseAsync 拆队或清掉共享上下文，
    /// 随后队友先于队长发 C1645(1) 过场跳过时，全队不拆队收到 N1660 + Area/Town 回城包 + N2181(phase=1,state=2)，
    /// 队长迟到的 C1645(1) 幂等安全。
    /// </summary>
    private static async Task AssertSharedPartyMeisterPhase1SkipAndMovieReturnAsync(bool followerDown)
    {
        var store = new LocalPartyDungeonCoordinatorTests.MemoryStore();
        await using var world = new LocalPartyWorld();
        await using var leader = new GameSession(32, new LocalAssetsExecutor(store, new LocalPartyDungeonGuardExecutor(new SeedExecutor())));
        await using var follower = new GameSession(32, new LocalAssetsExecutor(store, new LocalPartyDungeonGuardExecutor(new SeedExecutor())));
        GameSession[] sessions = [leader, follower];

        var catalog = new MeisterPhase1PartyCatalog();
        var coordinator = new LocalPartyDungeonCoordinator(
            world, store, store, store,
            new MeisterPhase1Town(), catalog,
            new LocalGuildPartyDungeonTests.Quests(),
            peerReady: _ => true);
        await using var partyHost = new LocalPartyDungeonHost(world, coordinator);
        var partyModule = new LocalPartyModule(world, partyHost);

        var townChannel = new LocalChannelState(LocalChannelKind.Town, Ready: true,
            Position: new(140, 2, 565, 234, 0)) { SelectionGeneration = 1 };
        for (int i = 0; i < sessions.Length; i++)
        {
            ushort id = (ushort)(8400 + i);
            var character = WithFame(MakeTestCharacter(110, 140, 2, id, $"Meister{id}"), 40000);
            var account = new LocalAccountSnapshot($"cloud:{id}", sessions[i].Id, 1,
                LocalEntryPhase.TownReady, [character], character);
            var assets = new LocalAssetsSnapshot(sessions[i].Id, account.Epoch, id, character.Revision, []);
            store.Accounts[account.Account] = new(account, assets);
            await sessions[i].SubmitAsync(new SeedStateCommand(account, townChannel, assets));
        }

        var leaderId = LocalPartyIdentity.Capture(leader, 19)!;
        var followerId = LocalPartyIdentity.Capture(follower, 19)!;
        Check.True((await world.SetAsync(leaderId, LocalPartyPreferences.Default)).Accepted);
        Check.True((await world.InviteAsync(leaderId, followerId, 0)).Accepted);
        Check.True((await world.AnswerAsync(followerId, leaderId.Character, true)).Accepted);

        var fallback = new DelegateHandler((_, _) => throw new InvalidOperationException("Shared ordinary-channel Meister request must not fall through to solo handler"));
        var clock = new DateTimeOffset(2026, 12, 10, 1, 6, 43, TimeSpan.Zero);
        var advRoutes = Client110AdvancedDungeonModule.Routes(
                new ushort[] { 15, 16, 37, 42 }.Select(op => new KeyValuePair<RouteKey, IFrameHandler>(
                    new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), fallback)),
                () => clock, parties: world, partyDungeons: coordinator, startCountdownMs: 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value);

        var sent = new[] { new List<WirePacket>(), new List<WirePacket>() };
        var contexts = new List<RouteContext>(2);
        for (int i = 0; i < 2; i++)
        {
            int idx = i;
            contexts.Add(new RouteContext(
                sessions[idx],
                (raw, _) =>
                {
                    sent[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 19,
                Client110Bridge = true,
                NativeChannelInformation = true,
                NativePartyNotices = true,
                NativePeerKey = checked((uint)(5001 + idx)),
                OnlinePeers = () => contexts,
                FindOnlinePeer = id => contexts.FirstOrDefault(p => p.Session.Id == id),
                TrySendBatch = (frames, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in frames)
                        sent[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            });
        }

        ushort seq = 100;
        async Task<RouteResult> SendViaPartyAsync(int playerIdx, ushort opcode, byte[] body)
        {
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, ++seq, false, body, []);
            advRoutes.TryGetValue(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), out var inner);
            return await partyModule.HandleAsync(pkt, inner, contexts[playerIdx], CancellationToken.None);
        }

        // 1) 队长开启机械七战神 (C1986) 并双人进入一阶段共享副本 400001561 + C37 Loaded
        Check.Equal("Client110MeisterStarted", (await SendViaPartyAsync(0, 1986, [])).Outcome);
        Check.Equal("LocalPartyDungeonSelectorOpened", (await SendViaPartyAsync(0, 15,
            new PacketWriter(4).U32(Client110AdvancedDungeonModule.MeisterPhase1DungeonId).Bytes())).Outcome);
        byte[] enterP1 = new PacketWriter(21)
            .U32(Client110AdvancedDungeonModule.MeisterPhase1DungeonId).U8(0).U16(0).U8(0).U8(0).U16(ushort.MaxValue)
            .U32(0).U8(0).U32(0).U8(0).Bytes();
        Check.Equal("LocalPartyDungeonEntryStarted", (await SendViaPartyAsync(0, 16, enterP1)).Outcome);
        await SendViaPartyAsync(1, 37, new byte[8]);
        await SendViaPartyAsync(0, 37, new byte[8]);
        Check.True(sessions.All(s =>
            s.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Ready, Definition.Id: Client110AdvancedDungeonModule.MeisterPhase1DungeonId }));

        if (followerDown)
        {
            var run = follower.Snapshot.Get<LocalDungeonState>()!;
            await using (var reservation = await follower.ReserveAsync())
            {
                var down = run with { Death = new(0, 0, 0, 1, "test") };
                SessionCoordination.Commit([reservation], [new CommandEffect("TestDown", new LocalPartyDungeonPublication([down]))], () => { });
            }
            var personal = await coordinator.ExecuteAsync(followerId, new LocalDungeonReturnCommand());
            Check.True(!personal.Accepted && personal.Status == "AwaitingPartyRevival");
            Check.Equal(run.RunId, coordinator.For(followerId)!.Run.RunId);
        }

        // 2) 队长点「跳过一阶段」(C2062)：严禁拆队或提前关闭共享副本，双方必须均收到 N2181(0,3) + N2181(1,2)
        sent[0].Clear();
        sent[1].Clear();
        Check.Equal("Client110MeisterPhase1Skipped", (await SendViaPartyAsync(0, 2062, [])).Outcome);
        Check.Equal(2, world.For(leaderId)?.Members.Length ?? 0);
        Check.True(coordinator.ForSession(leader.Id)?.Run.Definition?.Id == Client110AdvancedDungeonModule.MeisterPhase1DungeonId,
            "C2062 must keep leader in shared P1 cohort until C1645 movie return");
        Check.True(coordinator.ForSession(follower.Id)?.Run.Definition?.Id == Client110AdvancedDungeonModule.MeisterPhase1DungeonId,
            "C2062 must keep teammate in shared P1 cohort until C1645 movie return");
        for (int i = 0; i < 2; i++)
        {
            var n2181 = sent[i].Where(p => p.Class == 0 && p.Opcode == 2181).ToList();
            Check.Equal(2, n2181.Count);
            Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(n2181[0].Body));
            Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(n2181[0].Body.AsSpan(4)));
            Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n2181[1].Body));
            Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(n2181[1].Body.AsSpan(4)));
        }

        var phase1 = coordinator.For(followerId)!.Run;
        var stale = await coordinator.ExecuteAsync(followerId,
            new LocalPartyMovieReturnCommand(Guid.NewGuid(), Client110AdvancedDungeonModule.MeisterPhase1DungeonId));
        Check.True(!stale.Accepted && stale.Status == "MovieReturnDenied");
        var wrongStage = await coordinator.ExecuteAsync(followerId,
            new LocalPartyMovieReturnCommand(phase1.RunId, Client110AdvancedDungeonModule.MeisterPhase2DungeonId));
        Check.True(!wrongStage.Accepted && wrongStage.Status == "MovieReturnDenied");
        Check.Equal(phase1.RunId, coordinator.For(leaderId)!.Run.RunId);

        // 3) 模拟真实云服时序：队友先发 C1645(1) 结束过场动画 -> 全队广播 N1660 + 全队不拆队回城 + 补推 N2181(1,2)
        sent[0].Clear();
        sent[1].Clear();
        Check.Equal("Client110MeisterPhase1MovieSkipped", (await SendViaPartyAsync(1, 1645, [1])).Outcome);
        Check.Equal(2, world.For(leaderId)?.Members.Length ?? 0);
        Check.True(coordinator.ForSession(leader.Id) is null);
        Check.True(coordinator.ForSession(follower.Id) is null);
        Check.True(sessions.All(s => s.Snapshot.Get<LocalDungeonState>()?.Phase == LocalDungeonState.Empty.Phase));
        for (int i = 0; i < 2; i++)
        {
            Check.True(sent[i].Any(p => p.Class == 0 && p.Opcode == Client110LegionPreBakalPackets.PartyMovieSkipNoticeOpcode),
                $"Player {i} must receive N1660 to close the phase-1 movie window");
            Check.True(sent[i].Any(p => p.Class == 0 && p.Opcode == 24),
                $"Player {i} must receive N24 town-return notice");
            var p2Notice = sent[i].Last(p => p.Class == 0 && p.Opcode == 2181);
            Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(p2Notice.Body));
            Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(p2Notice.Body.AsSpan(4)));
        }

        // 4) 队长随后补发 C1645(1)：幂等安全，不报错、不拆队
        sent[0].Clear();
        sent[1].Clear();
        var lateLeaderSkip = await SendViaPartyAsync(0, 1645, [1]);
        Check.True(lateLeaderSkip.Outcome is "Client110PartyMovieSkipped" or "Client110PartyMovieSkipIgnored" or "Client110MeisterPhase1MovieSkipped",
            $"Unexpected late leader C1645 outcome: {lateLeaderSkip.Outcome}");
        Check.Equal(2, world.For(leaderId)?.Members.Length ?? 0);
    }

    private sealed class MeisterPhase1Town : ILocalTownRoutes
    {
        public int? DungeonGate(ushort town, ushort area) => town == 140 && area == 2 ? 323 : null;
        public bool IsRoom(ushort town, ushort area) => false;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => false;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => false;
    }

    private sealed class MeisterPhase1PartyCatalog : ILocalDungeonCatalog
    {
        public System.Collections.Immutable.ImmutableArray<uint> Available(int gate, byte level)
            => gate == 323 ? [Client110AdvancedDungeonModule.MeisterPhase1DungeonId] : [];

        public LocalDungeonDefinition? Get(int gate, uint id, byte level)
        {
            if (gate != 323 || id != Client110AdvancedDungeonModule.MeisterPhase1DungeonId)
                return null;
            var room = new LocalDungeonRoom(0, 0, 400004387u, []);
            return new(id, 110, 0, 0, 0, room)
            {
                Rooms = [room],
                UsesOrdinaryRewards = true,
                DisableClearReward = true,
                MaximumPartyMembers = 4,
                SelectableDifficulties = [0, 1, 2]
            };
        }

        public LocalDungeonDefinition? GetForCharacter(int gate, uint id, LocalCharacter character, uint questHint,
            System.Collections.Immutable.ImmutableArray<ushort> eligibleQuests, byte difficulty)
            => difficulty <= 2 && Get(gate, id, character.Level) is { } def ? def with { Difficulty = difficulty } : null;
    }
}
