using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110AdvancedAndNoblesseTests
{
    private static async Task AdvancedSemiRaidPartyStartAndRetreat()
    {
        (ushort Start, ushort Notice, uint Dungeon, ushort Town, ushort Area)[] cases =
        [
            (2007, 2192, Client110AdvancedDungeonModule.DcodDungeonId, 137, 0),
            (2083, 2325, Client110AdvancedDungeonModule.NoblesseSemiDungeonId, 137, 1),
            (2129, 2422, Client110AdvancedDungeonModule.WhiteCloudValleyDungeonId, 168, 5),
            (2131, 2424, Client110AdvancedDungeonModule.SolidarisDungeonId, 168, 7)
        ];
        foreach (var (start, notice, dungeon, town, area) in cases)
        {
            await using var world = new LocalPartyWorld();
            await using var leader = new GameSession(64, new SeedExecutor());
            await using var member = new GameSession(64, new SeedExecutor());
            var leaderIdentity = await SeedPartyMemberAsync(leader, 1001, town, area);
            var memberIdentity = await SeedPartyMemberAsync(member, 1002, town, area);
            Check.True((await world.SetAsync(leaderIdentity, LocalPartyPreferences.Default)).Accepted);
            Check.True((await world.InviteAsync(leaderIdentity, memberIdentity, 2u)).Accepted);
            Check.True((await world.AnswerAsync(memberIdentity, 1001, accepted: true)).Accepted);
            Check.Equal(2, world.For(leaderIdentity)?.Members.Length ?? 0);

            RouteContext[] peers = [];
            List<WirePacket> leaderFrames = [], memberFrames = [];
            var leaderContext = MakeContext(leader, leaderFrames);
            var memberContext = MakeContext(member, memberFrames);
            peers = [leaderContext, memberContext];
            var fallback = new DelegateHandler(async (_, ctx) =>
            {
                await ctx.Session.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
                return new RouteResult("LocalRevivalReturned", "test dungeon returned");
            });
            var routes = Client110AdvancedDungeonModule.Routes(
                [new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 42), fallback)],
                clock: () => new DateTimeOffset(2026, 11, 24, 15, 0, 0, TimeSpan.Zero),
                parties: world).ToDictionary(row => row.Key, row => row.Value);
            var lead = new Harness(leader, leaderContext, routes, leaderFrames);
            var mate = new Harness(member, memberContext, routes, memberFrames);

            await lead.SendAsync(start, []);
            CheckStartFrames();

            // Exercise the advanced wrapper with a committed battle scene and a core retreat response.
            var room = new LocalDungeonRoom(0, 0, 100008832u, []);
            var definition = new LocalDungeonDefinition(dungeon, 1, 0, 0, 0, room) { Rooms = [room] };
            await member.SubmitAsync(new SeedStateCommand(new LocalDungeonState(
                member.Id, 1, 1002, LocalDungeonPhase.Ready, 0, [dungeon])
            {
                Definition = definition,
                Room = room
            }));
            leaderFrames.Clear();
            memberFrames.Clear();
            await mate.SendAsync(42, []);
            Check.True(NoticeStates(leaderFrames).SequenceEqual([5]) && NoticeStates(memberFrames).SequenceEqual([5]),
                $"Member retreat must end the same C{start} operation for the whole party with state=5");

            leaderFrames.Clear();
            memberFrames.Clear();
            await lead.SendAsync(start, []);
            CheckStartFrames();

            void CheckStartFrames()
            {
                int ack = leaderFrames.FindIndex(frame => frame.Class == 1 && frame.Opcode == start && frame.Body[0] == 1);
                int firstNotice = leaderFrames.FindIndex(frame => frame.Class == 0 && frame.Opcode == notice);
                Check.True(ack >= 0 && firstNotice > ack, $"C{start} must ACK the requester before its notices");
                Check.True(!memberFrames.Any(frame => frame.Class == 1 && frame.Opcode == start),
                    $"C{start} must not ACK the member that did not request a start");
                Check.True(NoticeStates(leaderFrames).SequenceEqual([1, 2]) && NoticeStates(memberFrames).SequenceEqual([1, 2]),
                    $"Both party members must receive ordered N{notice} state 1,2");
            }

            IEnumerable<int> NoticeStates(IEnumerable<WirePacket> frames)
                => frames.Where(frame => frame.Class == 0 && frame.Opcode == notice)
                    .Select(frame => BinaryPrimitives.ReadInt32LittleEndian(frame.Body));

            RouteContext MakeContext(GameSession session, List<WirePacket> frames)
                => new(session, (raw, _) =>
                {
                    frames.Add(DecodeFrame(raw));
                    return ValueTask.CompletedTask;
                }, (_, _) => ValueTask.CompletedTask)
                {
                    ChannelId = 1,
                    Client110Bridge = true,
                    OnlinePeers = () => peers,
                    FindOnlinePeer = id => peers.FirstOrDefault(peer => peer.Session.Id == id),
                    TrySendBatch = (batch, guard) =>
                    {
                        if (!guard()) return false;
                        foreach (var raw in batch)
                            frames.Add(DecodeFrame(raw));
                        return true;
                    }
                };
        }
    }

    private static WirePacket DecodeFrame(byte[] raw)
        => PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);

    private static async Task<LocalPartyIdentity> SeedPartyMemberAsync(
        GameSession session, ushort characterId, ushort town, ushort area)
    {
        var character = MakeTestCharacter(110, town, area, characterId, $"Party{characterId}");
        var account = new LocalAccountSnapshot($"cloud:{characterId}", session.Id, 1,
            LocalEntryPhase.TownReady, [character], character);
        var channel = new LocalChannelState(LocalChannelKind.Town, Ready: true,
            Position: new LocalTownPoint(town, area, 565, 234, 0)) { SelectionGeneration = 1 };
        await session.SubmitAsync(new SeedStateCommand(account, channel));
        return LocalPartyModule.CaptureScope(session, 1)
            ?? throw new InvalidOperationException($"Cannot capture party scope for character {characterId}");
    }

    private static async Task AdvancedOrdinaryChannelSharedHostEntryClampingAndWholePartyRetreat()
    {
        const uint noblesseSemi = Client110AdvancedDungeonModule.NoblesseSemiDungeonId;
        var store = new LocalPartyDungeonCoordinatorTests.MemoryStore();
        await using var world = new LocalPartyWorld();
        await using var leader = new GameSession(32, new LocalAssetsExecutor(store, new LocalPartyDungeonGuardExecutor(new SeedExecutor())));
        await using var follower = new GameSession(32, new LocalAssetsExecutor(store, new LocalPartyDungeonGuardExecutor(new SeedExecutor())));
        GameSession[] sessions = [leader, follower];
        var catalog = new NoblesseSemiPartyCatalog();
        var coordinator = new LocalPartyDungeonCoordinator(
            world, store, store, store, new NoblesseSemiTown(), catalog,
            peerReady: _ => true, seedSource: () => 901);
        await using var dungeonHost = new LocalPartyDungeonHost(world, coordinator);
        var partyModule = new LocalPartyModule(world, dungeonHost);
        var townChannel = new LocalChannelState(LocalChannelKind.Town, Ready: true,
            Position: new(137, 1, 565, 234, 0)) { SelectionGeneration = 1 };

        for (int i = 0; i < sessions.Length; i++)
        {
            ushort id = (ushort)(8300 + i);
            var character = WithFame(MakeTestCharacter(110, 137, 1, id, $"Twilight{id}"), 40000);
            var account = new LocalAccountSnapshot($"cloud:{id}", sessions[i].Id, 1,
                LocalEntryPhase.TownReady, [character], character);
            var assets = new LocalAssetsSnapshot(sessions[i].Id, account.Epoch, id, character.Revision, []);
            store.Accounts[account.Account] = new(account, assets);
            await sessions[i].SubmitAsync(new SeedStateCommand(account, townChannel, assets));
        }

        var leaderId = LocalPartyIdentity.Capture(leader, 1)!;
        var followerId = LocalPartyIdentity.Capture(follower, 1)!;
        Check.True((await world.SetAsync(leaderId, LocalPartyPreferences.Default)).Accepted);
        Check.True((await world.InviteAsync(leaderId, followerId, 0)).Accepted);
        Check.True((await world.AnswerAsync(followerId, leaderId.Character, true)).Accepted);

        List<WirePacket>[] sent = [[], []];
        RouteContext[] peers = [];
        peers = sessions.Select((session, index) => new RouteContext(session, (raw, _) =>
        {
            sent[index].Add(DecodeFrame(raw));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 1,
            Client110Bridge = true,
            OnlinePeers = () => peers,
            FindOnlinePeer = id => peers.FirstOrDefault(peer => peer.Session.Id == id),
            TrySendBatch = (frames, guard) =>
            {
                if (!guard()) return false;
                sent[index].AddRange(frames.Select(DecodeFrame));
                return true;
            }
        }).ToArray();

        var fallback = new DelegateHandler((_, _) => throw new InvalidOperationException("Shared ordinary-channel advanced request must not fall through to solo handler"));
        var routes = Client110AdvancedDungeonModule.Routes(
            new ushort[] { 15, 16, 37, 42, 72 }.Select(op => new KeyValuePair<RouteKey, IFrameHandler>(
                new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), fallback)),
            () => new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero),
            parties: world,
            partyDungeons: coordinator).ToDictionary();

        ushort seq = 1;
        ValueTask<RouteResult> DispatchAsync(int memberIndex, ushort opcode, byte[] body)
        {
            var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq++, false, body, []);
            return partyModule.HandleAsync(packet, routes[packet.Key], peers[memberIndex], CancellationToken.None);
        }

        static byte[] EnterBody(uint dungeonId, byte difficulty)
            => new PacketWriter(21).U32(dungeonId).U8(difficulty).Raw(new byte[16]).Bytes();

        // 1) 未先点 C2083 激活前，普通频道组队 C16(100003315) 必须经由高级本包装器拦截拒绝，不再被 LocalPartyModule 提前截胡绕过
        var unactivated = await DispatchAsync(0, 16, EnterBody(noblesseSemi, 4));
        Check.Equal("Client110NoblesseSemiEntryRejected", unactivated.Outcome);
        Check.True(coordinator.For(leaderId) is null);

        // 2) 激活 C2083 后再走 C15 -> C16(diff=4)：难度必须被钳位为 2，且双方首房 N29 尾字节为 0xFF
        foreach (var frames in sent) frames.Clear();
        var started = await DispatchAsync(0, 2083, []);
        Check.Equal("Client110NoblesseSemiStarted", started.Outcome);
        foreach (var frames in sent) frames.Clear();
        var selected = await DispatchAsync(0, 15, new PacketWriter(4).U32(noblesseSemi).Bytes());
        Check.True(selected.Outcome == "LocalPartyDungeonSelectorOpened",
            $"Expected C15 LocalPartyDungeonSelectorOpened, got {selected.Outcome}: {selected.Detail}");
        var entered = await DispatchAsync(0, 16, EnterBody(noblesseSemi, 4));
        Check.True(entered.Outcome == "LocalPartyDungeonEntryStarted",
            $"Expected C16 LocalPartyDungeonEntryStarted, got {entered.Outcome}: {entered.Detail}");

        var admitted = coordinator.For(leaderId);
        Check.True(admitted is not null && admitted.Run.Definition?.Id == noblesseSemi && admitted.Run.Definition.Difficulty == 2,
            "Ordinary-channel Twilight party C16 must clamp difficulty to 2 and commit shared run");
        for (int i = 0; i < 2; i++)
        {
            var n29 = sent[i].Single(p => p.Class == 0 && p.Opcode == 29);
            Check.Equal((byte)0xFF, n29.Body[^1]);
        }

        // 3) C37 释放加载屏障时，双方都必须收到全队 2 条 N3 State
        foreach (var frames in sent) frames.Clear();
        await DispatchAsync(0, 37, new byte[8]);
        await DispatchAsync(1, 37, new byte[8]);
        for (int i = 0; i < 2; i++)
        {
            var n3Chars = sent[i].Where(p => p.Class == 0 && p.Opcode == 3 && p.Body.Length >= 3)
                .Select(p => BinaryPrimitives.ReadUInt16LittleEndian(p.Body.AsSpan(1, 2))).ToHashSet();
            Check.True(n3Chars.Contains(leaderId.Character) && n3Chars.Contains(followerId.Character),
                $"Member {i} must receive both party members' N3 State on shared C37 release");
        }

        // The same retreat request may arrive as C42 or C72. Neither can withdraw the party on a follower's behalf.
        foreach (ushort opcode in new ushort[] { 72, 42 })
        {
            foreach (var frames in sent) frames.Clear();
            var denied = await DispatchAsync(1, opcode, opcode == 72 ? [1, 2, 0] : []);
            Check.Equal("LocalPartyDungeonExitDenied", denied.Outcome);
            Check.Equal(0, sent[0].Count);
            Check.True(sent[1].Select(p => p.Opcode).SequenceEqual(opcode == 72 ? new ushort[] { 72, 488 } : new ushort[] { 488 }));
            if (opcode == 72) Check.Bytes(Client110DungeonPackets.ExitRejected110(2), sent[1][0].Body);
            foreach (var session in sessions)
            {
                var run = session.Snapshot.Get<LocalDungeonState>()!;
                Check.Equal(LocalDungeonPhase.Ready, run.Phase);
                Check.Equal(admitted!.Run.RunId, run.RunId);
            }
            Check.Equal(2, coordinator.For(followerId)!.Roster.Members.Length);
        }

        // 4) 在图内发 C42 撤退：必须保留完整 2 人队伍（绝不走普通白图拆队踢人），双方退回城镇，并向全队广播 N2325(state=5, subState=2)
        foreach (var frames in sent) frames.Clear();
        await DispatchAsync(0, 42, []);
        Check.True(coordinator.For(leaderId) is null && coordinator.For(followerId) is null,
            "Shared Twilight C42 retreat must close the shared run for all members");
        Check.Equal(2, world.For(leaderId)?.Members.Length ?? 0);
        for (int i = 0; i < 2; i++)
        {
            Check.Equal(LocalDungeonPhase.Idle, sessions[i].Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(sent[i].Any(p => p.Class == 0 && p.Opcode == 24), $"Member {i} must receive N24 town return");
            Check.True(sent[i].Any(p => p.Class == 0 && p.Opcode == 2325
                    && BinaryPrimitives.ReadInt32LittleEndian(p.Body) == 5
                    && BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(4, 4)) == 2u),
                $"Member {i} must receive N2325(state=5, subState=2) semi-raid end notice after C42 retreat");
        }
    }

    private static readonly int NoblesseSemiTestGate =
        LocalSpecialChannelRules.Client110AdvancedDungeonGateByDungeon(Client110AdvancedDungeonModule.NoblesseSemiDungeonId, null)!.Value;

    private sealed class NoblesseSemiTown : ILocalTownRoutes
    {
        public int? DungeonGate(ushort town, ushort area) => town == 137 && area == 1 ? NoblesseSemiTestGate : null;
        public bool IsRoom(ushort town, ushort area) => false;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => false;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => false;
    }

    private sealed class NoblesseSemiPartyCatalog : ILocalDungeonCatalog
    {
        public System.Collections.Immutable.ImmutableArray<uint> Available(int gate, byte level)
            => gate == NoblesseSemiTestGate ? [Client110AdvancedDungeonModule.NoblesseSemiDungeonId] : [];

        public LocalDungeonDefinition? Get(int gate, uint id, byte level)
        {
            if (gate != NoblesseSemiTestGate || id != Client110AdvancedDungeonModule.NoblesseSemiDungeonId)
                return null;
            var room = new LocalDungeonRoom(0, 0, 100008785u, []);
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
