using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110DumplingHouseHostTests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN restaurant real snapshot precedes C36 scene and saved ACK4 while only C0 opens play", NativeBootstrapOrder);
        yield return ("110CN restaurant preload excludes hotels rejected transitions and stale owners and revalidates after reads", NativeBootstrapBoundaries);
        yield return ("110CN restaurant exit after C7 and repeats are lifecycle-only in owned roster and character sessions", LifecycleExit);
        yield return ("110CN restaurant exit rejects stale owners and malformed bodies while other events pass through", ExitBoundaries);
        yield return ("110CN restaurant renders valid catalog levels for new and saved stations and preserves stock", NativeStationLevels);
        yield return ("110CN restaurant phase-only transitions without actual native scene frames never preload", BootstrapScope);
        yield return ("110CN original restaurant arrival N1899, guest, pickup, serving, replay and safe reward reject", HostCycle);
        yield return ("110CN restaurant native C680/0 Hongbao is visit gated, clears N1899 and preserves C680/1 missions", FeverCycle);
    }

    private static async Task NativeBootstrapOrder()
    {
        const long utc = 1800000000;
        await using var session = new GameSession(32, new Executor());
        var character = Character();
        var account = new LocalAccountSnapshot("cloud:4163", session.Id, 1, LocalEntryPhase.TownReady,
            [character, character with { Id = 8, Town = 127, Area = 0 }], character);
        await session.SubmitAsync(new Seed(account));
        var initial = new Client110DumplingHouseState().Refill(15);
        var store = new Store(initial);
        var inner = new NativeEntry();
        var routes = EntryRoutes(inner, store, () => true, utc);
        var sent = new List<WirePacket>();
        var context = Context(session, sent) with
        {
            TrySendBatch = (_, _) => throw new InvalidOperationException("Entry batch bypassed preload interception"),
            TrySendProjection = (_, _, _) => throw new InvalidOperationException("Entry projection bypassed preload interception"),
            SendCompletedAsync = (_, _, _) => throw new InvalidOperationException("Entry completion bypassed preload interception")
        };
        async Task<RouteResult> Send(ushort opcode, params int[] args)
            => await SendEntry(routes, context, opcode, args);

        await Send(36);
        Check.True(sent.Select(f => f.Opcode).SequenceEqual(new ushort[] { 1899, 23, 24 }));
        Check.Equal(1, store.ReadCalls); Check.Equal(0, store.UpdateCalls);
        Check.True(ReferenceEquals(initial, store.Value));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(sent[0].Body.AsSpan(0x14)));
        for (int i = 0; i < 4; i++) Check.True(BinaryPrimitives.ReadInt32LittleEndian(sent[0].Body.AsSpan(0x20 + i * 8)) is >= 1 and <= 10);
        for (int i = 0; i < 3; i++) Check.True(sent[0].Body[0x40 + i] is >= 1 and <= 10);
        sent.Clear(); await Send(1715); Check.Equal(0, sent.Count); Check.Equal(0, store.UpdateCalls);
        await Send(681, 4163, 3, 8);
        Check.Equal((byte)0, sent.Single().Body[0]); Check.Equal(0, store.UpdateCalls);
        sent.Clear(); await Send(681, 4163, 0, (int)utc);
        Check.True(sent.Select(f => f.Opcode).SequenceEqual(new ushort[] { 681, 1899 }));
        Check.Equal((byte)1, sent[0].Body[0]);
        int calls = store.UpdateCalls;

        // Return, then directly select a character whose saved ACK4 really enters 127.
        sent.Clear(); await Send(7); Check.Equal(0, sent.Count);
        inner.SelectionTown = 127; inner.Premiums = true;
        await Send(4, 1);
        Check.True(sent.Select(f => f.Opcode).SequenceEqual(new ushort[] { 1899, 4 }));
        Check.Equal(2, store.ReadCalls); Check.Equal(calls, store.UpdateCalls);
        Check.Equal(LocalEntryPhase.Selected, session.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        sent.Clear(); await Send(681, 4163, 0, (int)utc);
        Check.Equal((byte)1, sent[0].Body[0]); Check.Equal(calls + 1, store.UpdateCalls);
        calls = store.UpdateCalls;
        sent.Clear(); await Send(681, 4163, 2, 0x0100, 0);
        Check.Equal((byte)0, sent.Single().Body[0]); Check.Equal(calls, store.UpdateCalls);
        sent.Clear(); await Send(120);
        Check.True(sent.Select(f => f.Opcode).SequenceEqual(new ushort[] { 23, 24 }));
        Check.Equal(2, store.ReadCalls);
        sent.Clear(); await Send(681, 4163, 2, 0x0100, 0);
        Check.Equal((byte)1, sent[0].Body[0]); Check.Equal(calls + 1, store.UpdateCalls);

        // ACK4 can still enter ordinary Seria despite a saved restaurant position.
        // Its true map is authoritative: defer the preload until C143's N23/24.
        sent.Clear(); await Send(7); inner.SelectionTown = 38; inner.Premiums = false;
        await Send(4, 1); Check.True(sent.Select(f => f.Opcode).SequenceEqual(new ushort[] { 4 }));
        Check.Equal(2, store.ReadCalls);
        sent.Clear(); await Send(681, 4163, 0, (int)utc);
        Check.Equal((byte)0, sent.Single().Body[0]);
        sent.Clear(); await Send(143);
        Check.True(sent.Select(f => f.Opcode).SequenceEqual(new ushort[] { 1899, 23, 24 }));
        Check.Equal(3, store.ReadCalls);

        // A new connection/epoch gets its own preload; old visit stamps cannot satisfy it.
        await using var reconnect = new GameSession(32, new Executor());
        var previous = session.Snapshot.Get<LocalAccountSnapshot>()!;
        await reconnect.SubmitAsync(new Seed(previous with { OwnerGuid = reconnect.Id, Epoch = 2,
            Phase = LocalEntryPhase.CharacterList, Selected = null }));
        inner.SelectionTown = 127;
        var reconnectSent = new List<WirePacket>();
        await SendEntry(routes, Context(reconnect, reconnectSent), 4);
        Check.True(reconnectSent.Select(f => f.Opcode).SequenceEqual(new ushort[] { 1899, 4 }));
        Check.Equal(4, store.ReadCalls);
    }

    private static async Task NativeBootstrapBoundaries()
    {
        foreach (var (town, area, rejected, bridge, owned, active) in new (ushort, ushort, bool, bool, bool, bool)[]
        {
            (38, 1, false, true, true, true), (127, 1, false, true, true, true),
            (127, 0, true, true, true, true), (127, 0, false, false, true, true),
            (127, 0, false, true, false, true), (127, 0, false, true, true, false)
        })
        {
            await using var session = new GameSession(32, new Executor());
            var character = Character();
            await session.SubmitAsync(new Seed(new("cloud:4163", owned ? session.Id : Guid.NewGuid(), 1,
                LocalEntryPhase.TownReady, [character], character)));
            var handler = new NativeEntry { Town = town, Area = area, Reject = rejected };
            var routes = EntryRoutes(handler, new NoActivityStore(), () => active, 1800000000);
            var sent = new List<WirePacket>();
            var originalContext = Context(session, sent) with { Client110Bridge = bridge,
                TrySendBatch = (_, _) => false, TrySendProjection = (_, _, _) => false,
                SendCompletedAsync = (_, _, _) => ValueTask.CompletedTask };
            await SendEntry(routes, originalContext, 36, town, area);
            Check.True(sent.All(f => f.Opcode != 1899));
            bool possibleEntry = town == 127 && area == 0 && bridge && owned && active;
            Check.Equal(!possibleEntry, ReferenceEquals(originalContext, handler.ObservedContext));
        }
        foreach (ushort opcode in new ushort[] { 4, 7, 36, 120, 143 })
        {
            await using var ordinary = new GameSession(32, new Executor());
            var hotelCharacter = Character();
            var phase = opcode == 4 ? LocalEntryPhase.CharacterList : opcode is 120 or 143
                ? LocalEntryPhase.Selected : LocalEntryPhase.TownReady;
            await ordinary.SubmitAsync(new Seed(new("cloud:4163", ordinary.Id, 1, phase, [hotelCharacter],
                opcode == 4 ? null : hotelCharacter)));
            var hotelHandler = new NativeEntry { Town = 38, Area = 1, SelectionTown = 38 };
            var hotelRoutes = EntryRoutes(hotelHandler, new NoActivityStore(), () => true, 1800000000);
            var hotelFrames = new List<WirePacket>();
            var originalContext = Context(ordinary, hotelFrames) with { TrySendBatch = (_, _) => false,
                TrySendProjection = (_, _, _) => false, SendCompletedAsync = (_, _, _) => ValueTask.CompletedTask };
            if (opcode == 36) await SendEntry(hotelRoutes, originalContext, opcode, 38, 1);
            else await SendEntry(hotelRoutes, originalContext, opcode);
            Check.True(ReferenceEquals(originalContext, hotelHandler.ObservedContext));
            Check.True(hotelFrames.All(f => f.Opcode != 1899));
        }
        await using var changing = new GameSession(32, new Executor());
        var actor = Character();
        await changing.SubmitAsync(new Seed(new("cloud:4163", changing.Id, 1, LocalEntryPhase.TownReady, [actor], actor)));
        var store = new Store(new())
        {
            OnRead = async () =>
            {
                var current = changing.Snapshot.Get<LocalAccountSnapshot>()!;
                await changing.SubmitAsync(new Seed(current with { OwnerGuid = Guid.NewGuid() }));
            }
        };
        var staleRoutes = EntryRoutes(new NativeEntry(), store, () => true, 1800000000);
        var frames = new List<WirePacket>(); bool leaseLost = false;
        try { await SendEntry(staleRoutes, Context(changing, frames), 36); }
        catch (LocalEntryLeaseException) { leaseLost = true; }
        Check.True(leaseLost); Check.Equal(0, frames.Count); Check.Equal(0, store.UpdateCalls);

        await using var duringSend = new GameSession(32, new Executor());
        await duringSend.SubmitAsync(new Seed(new("cloud:4163", duringSend.Id, 1, LocalEntryPhase.TownReady, [actor], actor)));
        var sendFrames = new List<WirePacket>();
        var sendStore = new Store(new());
        var sendRoutes = EntryRoutes(new NativeEntry(), sendStore, () => true, 1800000000);
        var sendContext = new RouteContext(duringSend, async (raw, _) =>
        {
            var decoded = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
            sendFrames.Add(decoded);
            if (decoded.Opcode == 1899)
            {
                var current = duringSend.Snapshot.Get<LocalAccountSnapshot>()!;
                await duringSend.SubmitAsync(new Seed(current with { Epoch = current.Epoch + 1 }));
            }
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        leaseLost = false;
        try { await SendEntry(sendRoutes, sendContext, 36); }
        catch (LocalEntryLeaseException) { leaseLost = true; }
        Check.True(leaseLost); Check.Equal((ushort)1899, sendFrames.Single().Opcode);
        Check.Equal(0, sendStore.UpdateCalls);
    }

    private static Dictionary<RouteKey, IFrameHandler> EntryRoutes(IFrameHandler handler,
        IClient110DumplingHouseStore store, Func<bool> enabled, long utc)
        => Client110DumplingHouseModule.Routes(new ushort[] { 4, 7, 36, 120, 143 }
            .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), handler))
            .Append(new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1715), new Passthrough())),
            store, enabled, Client110DumplingHouseModule.BuildNativeInfo,
            () => DateTimeOffset.FromUnixTimeSeconds(utc)).ToDictionary(x => x.Key, x => x.Value);

    private static ValueTask<RouteResult> SendEntry(Dictionary<RouteKey, IFrameHandler> routes, RouteContext context,
        ushort opcode, params int[] args)
    {
        byte[] body;
        if (opcode == 4)
            body = new PacketWriter(2).U16((ushort)(args.Length == 0 ? 0 : args[0])).Bytes();
        else if (opcode == 36)
            body = new PacketWriter(25).U32((uint)(args.Length == 0 ? 127 : args[0])).U32((uint)(args.Length < 2 ? 0 : args[1]))
                .U16(467).U16(257).U8(5).U32(38).U16(1).U32(0).U8(0).U8(0).Bytes();
        else
        {
            body = new byte[args.Length * 4];
            for (int i = 0; i < args.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(i * 4), args[i]);
        }
        return routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode)].HandleAsync(
            new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 20, false, body, []), context, default);
    }

    private sealed class NativeEntry : IFrameHandler
    {
        public ushort Town = 127, Area;
        public uint SelectionTown = 127;
        public bool Premiums, Reject;
        public RouteContext? ObservedContext;
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ObservedContext = context;
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            if (packet.Opcode == 7)
            {
                await context.Session.SubmitAsync(new Seed(account with { Phase = LocalEntryPhase.CharacterList, Selected = null }), token);
                return new("LocalEntryReturned");
            }
            if (Reject)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, packet.Opcode, packet.Sequence,
                    Client110EntryPackets.TownChangeRejected(Town, Area)), token);
                return new("LocalEntryRejected");
            }
            int index = packet.Opcode == 4 && packet.Body.Length == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(packet.Body) : 0;
            var character = (packet.Opcode == 4 ? account.Characters[Math.Min(index, account.Characters.Length - 1)]
                : account.Selected ?? account.Characters[0]) with { Town = Town, Area = Area };
            await context.Session.SubmitAsync(new Seed(account with
            {
                Selected = character, Characters = account.Characters.Select(c => c.Id == character.Id ? character : c).ToImmutableArray(),
                Phase = packet.Opcode == 4 ? LocalEntryPhase.Selected : LocalEntryPhase.TownReady
            }), token);
            var view = new LocalCharacterView(character.Id, character.Name, character.Job, character.Level, 0,
                character.Created, [], true, (byte)character.Town, (byte)character.Area, character.X, character.Y, character.Direction, character.State);
            if (packet.Opcode == 4)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, 4, packet.Sequence,
                    Client110EntryPackets.Select(view, SelectionTown, Premiums ? 1UL : 0, Premiums ? 1UL : 0,
                        Premiums ? 1UL : 0, nativeOpening: true, growthRemaining: Premiums ? 1UL : 0)), token);
            else
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 23, packet.Sequence,
                    Client110EntryPackets.Area(view)), token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 24, packet.Sequence,
                    Client110EntryPackets.Town(view)), token);
            }
            return new(packet.Opcode == 4 ? "LocalEntrySelected" : "LocalEntryTownAreaChanged");
        }
    }

    private static async Task LifecycleExit()
    {
        await using var session = new GameSession(32, new Executor());
        int activityChecks = 0;
        var routes = Client110DumplingHouseModule.Routes(
            [new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 681), new Passthrough())],
            new NoActivityStore(), () => { activityChecks++; return false; },
            (_, _) => throw new InvalidOperationException("Exit must not project restaurant state"))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        var sent = new List<WirePacket>();
        var context = Context(session, sent);
        var character = Character();
        foreach (var phase in new[] { LocalEntryPhase.CharacterList, LocalEntryPhase.Selected,
            LocalEntryPhase.TownLoading, LocalEntryPhase.TownReady })
        {
            // C7 commits CharacterList/Selected=null before the old scene sends action 1.
            // TownReady uses Seria here: leaving an old scene does not require map 127.
            var account = new LocalAccountSnapshot("cloud:4163", session.Id, 1, phase, [character],
                phase == LocalEntryPhase.CharacterList ? null : character);
            await session.SubmitAsync(new Seed(account));
            foreach (int length in new[] { 8, 12, 16 })
            for (int replay = 0; replay < 2; replay++)
            {
                sent.Clear();
                var packet = Request(681, 4163, 1, length);
                var result = await routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 681)]
                    .HandleAsync(packet, context, default);
                Check.Equal("Client110DumplingHouseExited", result.Outcome);
                var ack = sent.Single();
                Check.Equal((byte)1, ack.Class);
                Check.Equal((ushort)681, ack.Opcode);
                Check.Equal(packet.Sequence, ack.Sequence);
                Check.Equal(45, ack.Body.Length);
                Check.Equal((byte)1, ack.Body[0]);
                Check.Equal(4163, BinaryPrimitives.ReadInt32LittleEndian(ack.Body.AsSpan(1)));
                Check.Equal(true, ReferenceEquals(account, session.Snapshot.Get<LocalAccountSnapshot>()));
            }
        }
        Check.Equal(0, activityChecks);
    }

    private static async Task ExitBoundaries()
    {
        await using var session = new GameSession(32, new Executor());
        var routes = Client110DumplingHouseModule.Routes(
            [new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 681), new Passthrough())],
            new NoActivityStore(), () => false, (_, _) => throw new InvalidOperationException("Unexpected snapshot"))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        var sent = new List<WirePacket>();
        var context = Context(session, sent);
        var character = Character();
        var owned = new LocalAccountSnapshot("cloud:4163", session.Id, 1, LocalEntryPhase.CharacterList, [character], null);
        foreach (var account in new[] { owned with { OwnerGuid = Guid.NewGuid() }, owned with { Epoch = 0 },
            owned with { Phase = LocalEntryPhase.Exited }, owned with { Phase = LocalEntryPhase.Authenticated } })
        {
            await session.SubmitAsync(new Seed(account));
            await Reject(Request(681, 4163, 1, 16));
        }
        await session.SubmitAsync(new Seed(owned));
        foreach (int length in new[] { 7, 9, 20 }) await Reject(Request(681, 4163, 1, length));
        var nonzeroArgument = Request(681, 4163, 1, 12);
        var argumentBytes = nonzeroArgument.Body.ToArray(); argumentBytes[8] = 1;
        nonzeroArgument = nonzeroArgument with { Body = argumentBytes };
        await Reject(nonzeroArgument);
        var nonzeroTail = Request(681, 4163, 1, 16);
        var tailBytes = nonzeroTail.Body.ToArray(); tailBytes[15] = 1;
        nonzeroTail = nonzeroTail with { Body = tailBytes };
        await Reject(nonzeroTail);
        await Reject(Request(681, 4163, 0, 12));
        sent.Clear();
        var other = await routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 681)]
            .HandleAsync(Request(681, 368, 1, 16), context, default);
        Check.Equal("OtherEvent", other.Outcome);
        Check.Equal(0, sent.Count);

        async Task Reject(WirePacket packet)
        {
            sent.Clear();
            var result = await routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 681)]
                .HandleAsync(packet, context, default);
            Check.Equal("Client110DumplingHouseRejected", result.Outcome);
            Check.Equal((byte)0, sent.Single().Body[0]);
            Check.Equal(47, sent.Single().Body.Length);
        }
    }

    private static LocalCharacter Character() => new(7, 0, "Traveler", 0, 61, 1700000000, 1,
        new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 38, 1, 561, 234, 0, 0, new string('A', 64));

    private static WirePacket Request(ushort opcode, int eventId, int action, int length)
    {
        var body = new byte[length];
        if (length >= 4) BinaryPrimitives.WriteInt32LittleEndian(body, eventId);
        if (length >= 8) BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), action);
        return new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 29, false, body, []);
    }

    private static RouteContext Context(GameSession session, List<WirePacket> sent) => new(session,
        (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
        (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };

    internal sealed class NoActivityStore : IClient110DumplingHouseStore
    {
        public ValueTask<Client110DumplingHouseState> ReadAsync(LocalAccountSnapshot account, CancellationToken token)
            => throw new InvalidOperationException("Lifecycle exit cannot read activity state");
        public ValueTask<Client110DumplingHouseState> UpdateAsync(LocalAccountSnapshot account,
            Func<Client110DumplingHouseState, Client110DumplingHouseState> update, CancellationToken token)
            => throw new InvalidOperationException("Lifecycle exit cannot update activity state");
        public ValueTask CreditCompletionAsync(LocalAccountSnapshot account, string completion, int count, CancellationToken token)
            => throw new InvalidOperationException("Lifecycle exit cannot credit activity state");
    }

    private static Task NativeStationLevels()
    {
        var fresh = new Client110DumplingHouseState();
        var saved = fresh with { FoodLevels = [4, 0, 2, 0], FoodCounts = [18, 0, 7, 0], CookwareLevels = [3, 0, 10] };
        foreach (var state in new[] { fresh, saved })
        {
            var info = Client110DumplingHousePackets.Info(Client110DumplingHouseModule.BuildNativeInfo(state, 1800000000));
            for (int i = 0; i < state.FoodLevels.Length; i++)
            {
                int offset = 0x20 + i * 8;
                Check.Equal(Math.Max(1, state.FoodLevels[i]), BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(offset)));
                Check.Equal(state.FoodCounts[i], BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(offset + 4)));
            }
            for (int i = 0; i < state.CookwareLevels.Length; i++)
                Check.Equal(Math.Max(1, (int)state.CookwareLevels[i]), (int)info[0x40 + i]);
        }
        Check.Equal(0, saved.FoodLevels[1]);
        Check.Equal(25, saved.Dumplings);
        return Task.CompletedTask;
    }

    private static async Task BootstrapScope()
    {
        await using var session = new GameSession(32, new Executor());
        var store = new Store(new());
        ushort[] opcodes = [120, 143];
        var inner = opcodes.Select(op => new KeyValuePair<RouteKey, IFrameHandler>(
            new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), new FinishTownEntry()));
        var routes = Client110DumplingHouseModule.Routes(inner, store, () => true,
            Client110DumplingHouseModule.BuildNativeInfo).ToDictionary(pair => pair.Key, pair => pair.Value);
        var sent = new List<WirePacket>();
        var context = new RouteContext(session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };

        foreach (ushort opcode in opcodes)
        foreach (var (town, area) in new (ushort, ushort)[] { (38, 1), (127, 1), (127, 0) })
        {
            var character = new LocalCharacter(7, 0, "Traveler", 0, 61, 1700000000, 1,
                new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), town, area, 561, 234, 0, 0, new string('A', 64));
            await session.SubmitAsync(new Seed(new LocalAccountSnapshot("cloud:4163", session.Id, 1,
                LocalEntryPhase.Selected, [character], character)));
            var priorCalls = store.UpdateCalls;
            sent.Clear();
            var result = await routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode)].HandleAsync(
                new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 1, false, [], []), context, default);
            Check.Equal("LocalEntryTownEntered", result.Outcome);
            Check.Equal(priorCalls, store.UpdateCalls);
            Check.Equal(0, sent.Count);
        }
    }

    private sealed class FinishTownEntry : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            await context.Session.SubmitAsync(new Seed(account with { Phase = LocalEntryPhase.TownReady }), token);
            return new("LocalEntryTownEntered");
        }
    }

    private static async Task FeverCycle()
    {
        const long now = 1800000000;
        await using var session = new GameSession(32, new Executor());
        var character = Character() with { Town = 127, Area = 0 };
        var account = new LocalAccountSnapshot("cloud:4163", session.Id, 1, LocalEntryPhase.TownReady, [character], character);
        await session.SubmitAsync(new Seed(account));
        var store = new Store(new Client110DumplingHouseState
        {
            FeverProgress = 29, PubLevel = 2, GuestCount = 2,
            Tables = [new([1, 2, 3], now), new([4, 6], now)]
        });
        var inner = new KeyValuePair<RouteKey, IFrameHandler>(
            new(TransportKind.Game, PacketDirection.ClientToServer, 1, 680), new Passthrough());
        int missions = 0;
        var routes = Client110DumplingHouseModule.Routes([inner], store, () => true,
            Client110DumplingHouseModule.BuildNativeInfo, () => DateTimeOffset.FromUnixTimeSeconds(now),
            (_, _, _) => { missions++; return ValueTask.FromResult(new RouteResult("Mission")); })
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        var sent = new List<WirePacket>();
        var context = Context(session, sent);

        await SendEntry(routes, context, 680, 4163, 0);
        Check.Equal(7, sent.Single().Body.Length);
        Check.Equal(0, store.UpdateCalls);
        sent.Clear();
        await SendEntry(routes, context, 681, 4163, 0, (int)now);
        Check.Equal(29, BinaryPrimitives.ReadInt32LittleEndian(sent[1].Body.AsSpan(0x17d)));
        sent.Clear();
        await SendEntry(routes, context, 680, 4163, 0, 1);
        Check.Equal(7, sent.Single().Body.Length);
        Check.Equal(1, store.UpdateCalls);
        sent.Clear();
        await SendEntry(routes, context, 680, 4163, 0);
        Check.Equal(2, sent.Count);
        Check.Equal((ushort)680, sent[0].Opcode);
        Check.Equal((byte)1, sent[0].Body[0]);
        Check.Equal(45, sent[0].Body.Length);
        Check.Equal((ushort)1899, sent[1].Opcode);
        Check.Equal(389, sent[1].Body.Length);
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(sent[1].Body.AsSpan(0x17d)));
        Check.Equal(75, BinaryPrimitives.ReadInt32LittleEndian(sent[1].Body.AsSpan(0x181)));
        Check.Equal((byte)0, sent[1].Body[0x46]);
        Check.Equal((byte)0, sent[1].Body[0x4a]);
        Check.Equal(5, store.Value.ServingCount);
        sent.Clear();
        await SendEntry(routes, context, 680, 4163, 0, 0, 0);
        Check.Equal(45, sent[0].Body.Length);
        Check.Equal(5, store.Value.ServingCount);
        Check.Equal(0, missions);
        await SendEntry(routes, context, 680, 4163, 1, 0);
        Check.Equal(1, missions);
        Check.Equal(5, store.Value.ServingCount);
    }

    private static async Task HostCycle()
    {
        long utc = 1800000000;
        await using var session = new GameSession(32, new Executor());
        var character = new LocalCharacter(1, 0, "Dumpling", 0, 110, 1700000000, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 38, 1, 561, 234, 0, 0, new string('A', 64));
        var account = new LocalAccountSnapshot("cloud:9", session.Id, 1, LocalEntryPhase.TownReady, [character], character);
        await session.SubmitAsync(new Seed(account));
        var store = new Store(new Client110DumplingHouseState().Refill(15));
        var inner = new List<KeyValuePair<RouteKey, IFrameHandler>>
        {
            new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 36), new MoveToRestaurant()),
            new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 37), new Passthrough("LocalEntryTownArrivalObserved")),
            new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1715), new Passthrough()),
            new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 680), new Passthrough())
        };
        var routes = Client110DumplingHouseModule.Routes(inner, store, () => true,
            Client110DumplingHouseModule.BuildNativeInfo,
            () => DateTimeOffset.FromUnixTimeSeconds(utc)).ToDictionary(pair => pair.Key, pair => pair.Value);
        var sent = new List<WirePacket>();
        var ctx = new RouteContext(session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };

        async Task<RouteResult> Send(ushort opcode, ushort sequence, params int[] args)
        {
            var body = new byte[args.Length * 4];
            for (int i = 0; i < args.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(i * 4), args[i]);
            return await routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode)]
                .HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, sequence, false, body, []), ctx, CancellationToken.None);
        }
        await Send(36, 1);
        await Send(37, 2);
        await Send(1715, 3);
        Check.Equal(0, sent.Count);
        Check.Equal(0, store.UpdateCalls);
        Check.Equal(15, store.Value.Dumplings);
        await Send(681, 2, 4163, 0, (int)utc);
        Check.Equal((byte)1, sent[0].Body[0]);
        Check.Equal((ushort)1899, sent[1].Opcode);
        Check.Equal(389, sent[1].Body.Length);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(sent[1].Body.AsSpan(0x14)));
        sent.Clear();
        await Send(681, 60, 4163, 4, 0);
        Check.Equal((ushort)681, sent[0].Opcode);
        Check.Equal(47, sent[0].Body.Length);
        Check.Equal((byte)0, sent[0].Body[0]);
        Check.Equal(4163, BinaryPrimitives.ReadInt32LittleEndian(sent[0].Body.AsSpan(3)));
        Check.True(sent[0].Body.AsSpan(7).IndexOfAnyExcept((byte)0) < 0);
        Check.Equal(0, store.Value.ServingCount);

        byte[] orders = [3, 3, 4];
        byte[][] remainingOrders = [[3, 4, 0], [4, 0, 0], [0, 0, 0]];
        ushort sequence = 60;
        foreach (byte dish in orders)
        {
            utc += 5;
            sent.Clear();
            await Send(681, ++sequence, 4163, 2, dish << 8, 0);
        }
        Check.Equal((ushort)1899, sent[1].Opcode);
        Check.True(sent[1].Body.AsSpan(0x46, 3).SequenceEqual(orders));

        for (int i = 0; i < orders.Length; i++)
        {
            if (i == 1) utc += 15; // The third tea kettle must brew the second cup.
            sent.Clear();
            await Send(681, ++sequence, 4163, 3, orders[i]);
            Check.Equal((byte)1, sent[0].Body[0]);
            Check.Equal((ushort)1899, sent[1].Opcode);
            Check.Equal(orders[i], sent[1].Body[0x43]);

            sent.Clear();
            await Send(681, ++sequence, 4163, 4, 0);
            Check.Equal((byte)1, sent[0].Body[0]);
            Check.Equal((ushort)1899, sent[1].Opcode);
            Check.Equal((byte)0, sent[1].Body[0x43]);
            Check.True(sent[1].Body.AsSpan(0x46, 3).SequenceEqual(remainingOrders[i]));
            Check.Equal(i + 1, store.Value.ServingCount);
            Check.Equal(i + 1, store.Value.MissionDailyServing);
        }
        Check.True(store.Value.Tables[0].Orders.IsEmpty);
        Check.Equal(5, store.Value.Dumplings);
        int score = store.Value.TotalScore;
        Check.True(score > 0);
        await Send(681, sequence, 4163, 4, 0);
        Check.Equal(3, store.Value.ServingCount);
        Check.Equal(score, store.Value.TotalScore);
        await Send(681, 6, 4163, 3, 8);
        Check.Equal((byte)8, store.Value.HeldFood[0]);
        sent.Clear();
        await Send(680, 7, 4163, 0);
        Check.Equal((byte)0, sent[0].Body[0]);
        Check.Equal(7, sent[0].Body.Length);
        Check.Equal(5, store.Value.Dumplings);
        sent.Clear();
        var callsAtExit = store.UpdateCalls;
        var stateAtExit = store.Value;
        await Send(681, 8, 4163, 1);
        Check.Equal((ushort)681, sent.Single().Opcode);
        Check.Equal((byte)1, sent.Single().Body[0]);
        Check.Equal(callsAtExit, store.UpdateCalls);
        Check.Equal(true, ReferenceEquals(stateAtExit, store.Value));
        sent.Clear();
        await Send(681, 8, 4163, 1, 0, 0);
        Check.Equal((byte)1, sent.Single().Body[0]);
        Check.Equal(callsAtExit, store.UpdateCalls);
        sent.Clear();
        await Send(681, 9, 4163, 3, 8);
        Check.Equal((byte)0, sent.Single().Body[0]);
        Check.Equal(callsAtExit, store.UpdateCalls);
        sent.Clear();
        await Send(1715, 10);
        Check.Equal(callsAtExit, store.UpdateCalls);
        Check.Equal(0, sent.Count);
    }

    private sealed class Store(Client110DumplingHouseState initial) : IClient110DumplingHouseStore
    {
        public Client110DumplingHouseState Value { get; private set; } = initial;
        public int UpdateCalls { get; private set; }
        public int ReadCalls { get; private set; }
        public Func<ValueTask>? OnRead { get; init; }
        public async ValueTask<Client110DumplingHouseState> ReadAsync(LocalAccountSnapshot account, CancellationToken token)
        { ReadCalls++; if (OnRead is not null) await OnRead(); return Value; }
        public ValueTask<Client110DumplingHouseState> UpdateAsync(LocalAccountSnapshot account,
            Func<Client110DumplingHouseState, Client110DumplingHouseState> update, CancellationToken token)
        { UpdateCalls++; Value = update(Value); return ValueTask.FromResult(Value); }
        public ValueTask CreditCompletionAsync(LocalAccountSnapshot account, string completion, int count, CancellationToken token)
            => throw new NotSupportedException("Town interactions cannot award a dungeon completion");
    }
    private sealed class MoveToRestaurant : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var character = account.Selected! with { Town = 127, Area = 0 };
            await context.Session.SubmitAsync(new Seed(account with { Selected = character, Characters = [character] }), token);
            return new("LocalEntryTownAreaChanged");
        }
    }
    private sealed class Passthrough(string outcome = "OtherEvent") : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult(outcome));
    }
    private sealed record Seed(LocalAccountSnapshot Account) : SessionCommand;
    private sealed record Outcome(LocalAccountSnapshot Account) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account];
    }
    private sealed class Executor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => ValueTask.FromResult(command is Seed seed ? new CommandEffect("Seed", new Outcome(seed.Account)) : new CommandEffect("Unused"));
    }
}
