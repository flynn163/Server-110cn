using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110AdvancedAndNoblesseTests
{
    private static async Task GaeBolgSharedExitReturnsWholeParty()
    {
        await VerifyExitAsync(1645, [1]);
        await VerifyExitAsync(42, []);

        static async Task VerifyExitAsync(ushort opcode, byte[] body)
        {
            const uint finalFloor = 100003325;
            await using var world = new LocalPartyWorld();
            await using var leader = new GameSession(32, new LocalPartyDungeonGuardExecutor(new SeedExecutor()));
            await using var follower = new GameSession(32, new LocalPartyDungeonGuardExecutor(new SeedExecutor()));
            GameSession[] sessions = [leader, follower];
            var store = new LocalPartyDungeonCoordinatorTests.MemoryStore();
            var coordinator = new LocalPartyDungeonCoordinator(world, store, store, store, new GaeBolgAdmissionTown(),
                new GaeBolgExitCatalog(), peerReady: _ => true, seedSource: () => 718);
            await using var partyHost = new LocalPartyDungeonHost(world, coordinator);
            var parties = new LocalPartyModule(world, partyHost);
            var channel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
                Position: new(170, 2, 600, 200, 0)) { SpecialChannelId = 88 };
            for (int i = 0; i < sessions.Length; i++)
            {
                var session = sessions[i];
                ushort id = (ushort)(8200 + i);
                var character = MakeTestCharacter(110, 1, 0, id, $"GaeBolgExit{id}");
                var account = new LocalAccountSnapshot($"cloud:{id}", session.Id, 1,
                    LocalEntryPhase.Selected, [character], character);
                var assets = new LocalAssetsSnapshot(session.Id, account.Epoch, id, character.Revision, []);
                store.Accounts[account.Account] = new(account, assets);
                await session.SubmitAsync(new SeedStateCommand(account, channel, assets));
            }

            var leaderId = LocalPartyIdentity.Capture(leader, 88)!;
            var followerId = LocalPartyIdentity.Capture(follower, 88)!;
            Check.True((await world.SetAsync(leaderId, LocalPartyPreferences.Default)).Accepted);
            Check.True((await world.InviteAsync(leaderId, followerId, 0)).Accepted);
            Check.True((await world.AnswerAsync(followerId, leaderId.Character, true)).Accepted);
            var selected = await coordinator.ExecuteAsync(leaderId, new LocalDungeonSelectCommand(finalFloor));
            Check.True(selected.Accepted, selected.Reason ?? "Shared selector must open");
            var entered = await coordinator.ExecuteAsync(leaderId,
                new LocalDungeonEnterCommand(finalFloor, true, 0));
            Check.True(entered.Accepted, entered.Reason ?? "Shared F4 must start");
            var active = coordinator.For(leaderId)!;
            var duringLoad = await coordinator.ExecuteAsync(followerId, new LocalDungeonReturnCommand());
            Check.True(!duringLoad.Accepted && duringLoad.Status == "ExitDenied");
            var prematureMovie = await coordinator.ExecuteAsync(followerId, new LocalPartyMovieReturnCommand(active.Run.RunId, finalFloor));
            Check.True(!prematureMovie.Accepted && prematureMovie.Status == "MovieReturnDenied");
            Check.Equal(active.Run.RunId, coordinator.For(followerId)!.Run.RunId);
            var cleared = active with
            {
                Run = active.Run with { Phase = LocalDungeonPhase.Ready, DungeonCleared = true },
                Loaded = sessions.Select(session => session.Id).ToImmutableHashSet()
            };
            var reservations = new List<SessionReservation>();
            try
            {
                foreach (var owner in sessions.Append(world.Owner).OrderBy(session => session.Id))
                    reservations.Add(await owner.ReserveAsync());
                var effects = reservations.Select(reservation =>
                {
                    var snapshot = reservation.Snapshot;
                    IModuleState state = reservation.Session == world.Owner
                        ? snapshot.Get<LocalPartyDungeonWorldState>()! with
                        {
                            Cohorts = snapshot.Get<LocalPartyDungeonWorldState>()!.Cohorts.SetItem(active.Roster.Generation, cleared)
                        }
                        : snapshot.Get<LocalDungeonState>()! with
                        {
                            Phase = LocalDungeonPhase.Ready,
                            DungeonCleared = true
                        };
                    return new CommandEffect("TestClearedF4", new LocalPartyDungeonPublication([state]));
                }).ToArray();
                SessionCoordination.Commit(reservations, effects, () => { });
            }
            finally
            {
                foreach (var reservation in reservations)
                    await reservation.DisposeAsync();
            }

            List<WirePacket>[] output = [[], []];
            RouteContext[] peers = [];
            peers = sessions.Select((session, index) => new RouteContext(session, (raw, _) =>
            {
                output[index].Add(DecodeFrame(raw));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 88,
                Client110Bridge = true,
                OnlinePeers = () => peers,
                FindOnlinePeer = id => peers.FirstOrDefault(peer => peer.Session.Id == id),
                TrySendBatch = (frames, guard) =>
                {
                    if (!guard()) return false;
                    output[index].AddRange(frames.Select(DecodeFrame));
                    return true;
                }
            }).ToArray();
            var pass = new DelegateHandler((_, _) => ValueTask.FromResult(new RouteResult("TestPass", null)));
            var routes = Client110AdvancedDungeonModule.Routes(
                new ushort[] { 36, 39, 42, 1645 }.Select(op => new KeyValuePair<RouteKey, IFrameHandler>(
                    new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), pass)),
                () => new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero),
                parties: world, partyDungeons: coordinator).ToDictionary();
            await DispatchAsync(0, 39, []);
            Check.True(output.All(frames => frames.Any(frame => frame is { Class: 0, Opcode: 2362 })));
            foreach (var frames in output)
                frames.Clear();

            await DispatchAsync(1, opcode, body);
            Check.True(coordinator.For(leaderId) is null && coordinator.For(followerId) is null,
                $"C{opcode} must close the canonical shared F4 run");
            Check.Equal(2, world.For(leaderId)?.Members.Length ?? 0);
            for (int i = 0; i < sessions.Length; i++)
            {
                Check.True(sessions[i].Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Idle });
                Check.True(sessions[i].Snapshot.Get<LocalTownRecovery>() is not null);
                int town = output[i].FindIndex(frame => frame is { Class: 0, Opcode: 24 }
                    && BinaryPrimitives.ReadUInt32LittleEndian(frame.Body) == 170
                    && BinaryPrimitives.ReadUInt32LittleEndian(frame.Body.AsSpan(4)) == 2);
                int rewardState = output[i].FindIndex(frame => frame is { Class: 0, Opcode: 2361 }
                    && BinaryPrimitives.ReadInt32LittleEndian(frame.Body.AsSpan(4)) == 5);
                int reward = output[i].FindIndex(frame => frame is { Class: 0, Opcode: 2362 });
                Check.True(town >= 0 && rewardState > town && reward > rewardState,
                    $"C{opcode} must project town, reward state and rewards in order for member {i}");
                Check.True(!output[i].Any(frame => frame is { Class: 1, Opcode: 42 or 1645 }));
            }

            // 另一名队员迟到的跳过影片请求不能再退一次图或重发奖励。
            foreach (var frames in output) frames.Clear();
            await DispatchAsync(0, 1645, [1]);
            Check.True(output[0].Any(frame => frame is { Class: 0, Opcode: 2361 }
                && BinaryPrimitives.ReadInt32LittleEndian(frame.Body.AsSpan(4)) == 5));
            Check.True(!output.SelectMany(frames => frames).Any(frame => frame.Opcode is 24 or 2362));
            // 不退出队伍、不切角色，二人落地各领一次翻牌投影，下一次移动即可回到待机。
            for (int i = 0; i < sessions.Length; i++)
            {
                output[i].Clear();
                await DispatchAsync(i, 36, [2]);
                Check.Equal(1, output[i].Count(frame => frame is { Class: 0, Opcode: 2362 }));
            }
            output[0].Clear();
            await DispatchAsync(0, 36, [2]);
            Check.True(output[0].Any(frame => frame is { Class: 0, Opcode: 2361 }
                && BinaryPrimitives.ReadInt32LittleEndian(frame.Body.AsSpan(4)) == 7));
            Check.True(!output[0].Any(frame => frame.Opcode == 2362));
            Check.Equal(2, world.For(leaderId)?.Members.Length ?? 0);


            ValueTask<RouteResult> DispatchAsync(int sender, ushort op, byte[] payload)
            {
                var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, op, false, payload, []);
                return parties.HandleAsync(packet, routes[packet.Key], peers[sender], CancellationToken.None);
            }
        }
    }

    private sealed class GaeBolgExitCatalog : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate, byte level) => gate == 355 ? [100003325] : [];

        public LocalDungeonDefinition? Get(int gate, uint id, byte level)
        {
            if (gate != 355 || id != 100003325)
                return null;
            var room = new LocalDungeonRoom(0, 0, 100008839, []);
            return new(id, 110, 0, 0, 0, room) { Rooms = [room], MaximumPartyMembers = 4 };
        }
    }
}
