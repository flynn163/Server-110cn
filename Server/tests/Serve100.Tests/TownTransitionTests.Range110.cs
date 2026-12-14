using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class TownTransitionTests
{
    private static async Task DumplingRestaurantBackButton()
    {
        var executor = new BridgeRangeExecutor();
        await using var session = new GameSession(4, executor);
        await using var fixture = await RangeDirect.Create(new(127, 0, 811, 283, 5), owner: session.Id);
        executor.Inner = new LocalEntryExecutor(fixture.Boundary, new LocalEntryTests.SyntheticTemplates(),
            new Client110NightmareTownRoutes(
                new LocalFateTownRoutes(TownRouteCatalogTests.DumplingRestaurantRoutes(), new ActivityCatalog()), enabled: true));
        await session.SubmitAsync(new BridgeRangeSeed(fixture.Account));
        using var entry = new LocalEntryModule(fixture.Boundary, [], () => 0);
        var handlers = entry.Routes(client110Bridge: true).ToDictionary(route => route.Key, route => route.Value);
        var handler = handlers[RouteTableBuilder.GameKey(36)];
        using var crypto = BridgeRangeCrypto();
        var sent = new List<WirePacket>();
        var context = BridgeRangeContext(session, sent);
        var button = Convert.FromHexString("260000000100000020023701057F0000000000000000000000");
        var initial = fixture.Account.Selected!;

        foreach (ushort sequence in new ushort[] { 165, 336 })
        {
            sent.Clear();
            await DispatchBridgeRange(handler, 36, sequence, button, context, crypto);
            Check.True(sent.Select(p => p.Opcode).SequenceEqual(new ushort[] { 23, 24 }));
            var saved = (await fixture.Store.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default)).Selected!;
            Check.Equal(new LocalTownPoint(38, 1, 544, 311, 5), LocalTownRules.Point(saved));
            Check.Equal(initial.Revision + 1, saved.Revision);
            Check.Equal(initial.RoomReturnPoint, saved.RoomReturnPoint);
        }

        async Task Send(ushort opcode, ushort sequence, byte[] body)
        {
            sent.Clear();
            await DispatchBridgeRange(handlers[RouteTableBuilder.GameKey(opcode)], opcode, sequence, body, context, crypto);
        }

        // Enter from a different inn position and move around the restaurant; the return keeps the original inn XY.
        await Send(35, 340, LocalEntryTests.Position(610, 210, 5, initial.WireTail));
        await Send(36, 341, Convert.FromHexString("7F00000000000000D3010101052600000001002465CD1D0000"));
        Check.True(sent.Select(p => p.Opcode).SequenceEqual(new ushort[] { 23, 24 }));
        await Send(35, 342, LocalEntryTests.Position(500, 240, 5, initial.WireTail));
        await Send(623, 343, MotionBody(520, 245, 5, initial.WireTail));
        var inside = session.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal((ushort)520, inside.Selected!.X);
        Check.Equal((ushort)610, inside.LastSceneTransition!.From.X);
        byte[] differentOrigin = (byte[])button.Clone();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(differentOrigin.AsSpan(8), 610);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(differentOrigin.AsSpan(10), 210);
        await Send(36, 344, differentOrigin);
        Check.True(sent.Select(p => p.Opcode).SequenceEqual(new ushort[] { 23, 24 }));
        var returned = session.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(new LocalTownPoint(38, 1, 610, 210, 5), LocalTownRules.Point(returned.Selected!));
        Check.Equal(initial.RoomReturnPoint, returned.Selected!.RoomReturnPoint);
        var menu = returned with { Phase = LocalEntryPhase.CharacterList, Selected = null };
        await session.SubmitAsync(new BridgeRangeSeed(menu));
        sent.Clear();
        await DispatchBridgeRange(handler, 36, 375, button, context, crypto);
        Check.True(sent.All(p => p.Opcode != 23 && p.Opcode != 24));
        await session.SubmitAsync(new BridgeRangeSeed(inside with { OwnerGuid = Guid.NewGuid() }));
        sent.Clear();
        await Check.ThrowsAsync<ProtocolException>(() => DispatchBridgeRange(handler, 36, 376, differentOrigin, context, crypto));
        Check.Equal(0, sent.Count);
        var durable = (await fixture.Store.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default)).Selected!;
        Check.Equal(returned.Selected.Revision, durable.Revision);
        Check.Equal(LocalTownRules.Point(returned.Selected), LocalTownRules.Point(durable));
    }

    private static async Task Client110RangeSamePosition()
    {
        foreach (ushort opcode in new ushort[] {35, 623})
        {
            var executor = new BridgeRangeExecutor();
            await using var session = new GameSession(4, executor);
            await using var fixture = await RangeDirect.Create(new(40, 3, 1101, 219, 5), owner: session.Id);
            var continuation = ArrivalRange with
            {
                Id = 3168, Kind = LocalQuestKind.ClearMap, Subtype = -1, Data = [57894],
                Required = [[3160]], DestinationDungeons = [11]
            };
            var catalog = new LocalGameplayRulesTests.QuestCatalog(ArrivalRange, continuation) {Award = 0};
            executor.Inner = new LocalQuestsExecutor(fixture.Store, catalog,
                new LocalGameplayRulesTests.ProgressionCatalog(), _ => null, fixture.Entry, RangeRoutes());
            await session.SubmitAsync(new BridgeRangeSeed(fixture.Account));

            using var entry = new LocalEntryModule(fixture.Boundary, [], () => 0);
            var movement = Client110DungeonModule.WrapTownRecovery(
                entry.Routes(client110Bridge: true).Single(route => route.Key == RouteTableBuilder.GameKey(opcode)).Value,
                catalog);
            var quests = Client110QuestsCommerceModule.BuildCommandHandlers(catalog);
            using var crypto = BridgeRangeCrypto();
            var sent = new List<WirePacket>();
            var context = BridgeRangeContext(session, sent);

            var initial = fixture.Account.Selected!;
            ushort wireTail = initial.WireTail;
            byte[] body = opcode == 35
                ? LocalEntryTests.Position(1101, 219, 8, wireTail)
                : MotionBody(1101, 219, 8, wireTail);
            Task Dispatch(IFrameHandler handler, ushort op, ushort sequence, byte[] logical) =>
                DispatchBridgeRange(handler, op, sequence, logical, context, crypto);

            fixture.Boundary.CommitFault.Arm();
            await Check.ThrowsAsync<ProtocolException>(() => Dispatch(movement, opcode, 100, body));
            Check.Equal(0, sent.Count);
            Check.Equal(initial.Revision, (await fixture.Store.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default)).Selected!.Revision);

            await Dispatch(movement, opcode, 101, body);
            var saved = await fixture.Store.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default);
            Check.True(Arrival(saved.Selected!), "Identical coordinates still qualify the existing pending range");
            Check.Equal(initial.Revision + 1, saved.Selected!.Revision);
            Check.Equal(1, fixture.Boundary.ArrivalCommits);
            Check.Bytes(LocalQuestsPackets.Triggered(3160, 0), sent.Single(p => p.Class == 1 && p.Opcode == 33).Body);

            sent.Clear();
            await Dispatch(movement, opcode, 102, body);
            Check.Equal(saved.Selected.Revision, session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
            Check.True(sent.All(p => p.Class != 1 || p.Opcode != 33));

            sent.Clear();
            await Dispatch(quests[33], 33, 103, new PacketWriter(9).U16(33).U16(3160).U32(0).U8(0).Bytes());
            var reply = sent.Single();
            Check.Equal((ushort)33, reply.Opcode);
            Check.Bytes(LocalQuestsPackets.Triggered(3160, 0), reply.Body);

            await Dispatch(quests[32], 32, 104, new PacketWriter(4).U16(32).U16(3160).Bytes());
            sent.Clear();
            await Dispatch(quests[31], 31, 105, new PacketWriter(2).U16(3160).Bytes());
            int activeList = sent.FindIndex(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode);
            int arrival = sent.FindIndex(p => p.Class == 1 && p.Opcode == 33);
            Check.True(activeList >= 0 && arrival > activeList, "Acceptance in range must notify after the active list");
            Check.Bytes(LocalQuestsPackets.Triggered(3160, 0), sent[arrival].Body);

            sent.Clear();
            await Dispatch(quests[31], 31, 106, new PacketWriter(2).U16(3160).Bytes());
            Check.Equal((ushort)31, sent.Single().Opcode);
            await Dispatch(quests[34], 34, 107, RangeClaim());
            var claimed = await fixture.Store.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default);
            Check.Equal((byte)1, claimed.Selected!.Gameplay.Quests.Cleared[3160]);
            Check.True((await fixture.Store.ReadAssetsAsync(claimed, default)).Receipts.ContainsKey("quest:3160"));
            await Dispatch(quests[31], 31, 108, new PacketWriter(2).U16(3168).Bytes());
            var successor = await fixture.Store.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default);
            Check.True(successor.Selected!.Gameplay.Quests.Active.ContainsKey(3168));
        }
    }

    private static async Task Client110RangeTownSync()
    {
        var executor = new BridgeRangeExecutor();
        await using var session = new GameSession(4, executor);
        await using var fixture = await RangeDirect.Create(new(40, 3, 1101, 219, 5), SavedBridgeRange(), session.Id, LocalEntryPhase.TownLoading);
        executor.Inner = fixture.Entry;
        await session.SubmitAsync(new BridgeRangeSeed(fixture.Account));

        using var entry = new LocalEntryModule(fixture.Boundary, [], () => 0);
        var builder = new RouteTableBuilder();
        builder.AddRangeUnique(entry.Routes(client110Bridge: true), nameof(LocalEntryModule));
        Client110EntrySyncPipeline.Apply(builder, ArrivalCatalog, null,
            (_, _, _, _) => ValueTask.CompletedTask, (_, _, _, _) => ValueTask.CompletedTask,
            new Client110BakalRaidModule.Client110BakalRaidCoordinator());
        var routes = builder.Build().ToDictionary(row => row.Key.Opcode, row => row.Value);
        using var crypto = BridgeRangeCrypto();
        var sent = new List<WirePacket>();
        WirePacket? attempted = null;
        var context = BridgeRangeContext(session, sent, packet =>
        {
            if (!IsBridgeRangeAck(packet) || attempted is not null)
                return;
            Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode),
                "Town-ready recovery must follow the active quest list");
            attempted = packet;
            throw new IOException("Injected first arrival delivery failure");
        });
        await DispatchBridgeRange(routes[143], 143, 110, [0, 31, 0, 0, 0, 1], context, crypto);
        Check.True(sent.All(p => !IsBridgeRangeAck(p)));
        sent.Clear();
        await Check.ThrowsAsync<IOException>(() => DispatchBridgeRange(routes[120], 120, 111, [], context, crypto));
        Check.True(attempted is not null);
        Check.Equal(LocalEntryPhase.TownReady, session.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        Check.True(sent.All(p => !IsBridgeRangeAck(p)));
        sent.Clear();
        await DispatchBridgeRange(routes[120], 120, 112, [], context, crypto);
        Check.Bytes(LocalQuestsPackets.Triggered(3160, 0), sent.Single(IsBridgeRangeAck).Body);
        sent.Clear();
        await DispatchBridgeRange(routes[120], 120, 113, [], context, crypto);
        Check.True(sent.All(p => !IsBridgeRangeAck(p)));
        Check.Equal(0, fixture.Boundary.ArrivalCommits);
    }

    private static async Task Client110RangeReplay()
    {
        var target = new LocalTownPoint(40, 3, 1101, 219, 5);
        var origin = new LocalTownPoint(38, 1, 450, 234, 5);
        foreach (ushort opcode in new ushort[] {36, 1418})
        {
            var executor = new BridgeRangeExecutor();
            await using var session = new GameSession(4, executor);
            await using var fixture = await RangeDirect.Create(target, SavedBridgeRange(), session.Id);
            executor.Inner = fixture.Entry;
            byte[] request = opcode == 36
                ? new PacketWriter(25).U32(40).U32(3).U16(1101).U16(219).U8(5).U32(38).U16(1).U32(0).U8(0).U8(0).Bytes()
                : [];
            using var entry = new LocalEntryModule(fixture.Boundary, [], () => 0);
            var handler = Client110DungeonModule.WrapTownRecovery(
                entry.Routes(client110Bridge: true).Single(row => row.Key == RouteTableBuilder.GameKey(opcode)).Value,
                ArrivalCatalog);
            using var crypto = BridgeRangeCrypto();
            var sent = new List<WirePacket>();
            var context = BridgeRangeContext(session, sent);
            Task Dispatch(ushort sequence) => DispatchBridgeRange(handler, opcode, sequence, request, context, crypto);

            await session.SubmitAsync(new BridgeRangeSeed(fixture.Account));
            await Dispatch(120);
            Check.True(sent.All(p => !IsBridgeRangeAck(p)));
            Check.True(sent.Any(p => p.Class == 1 && p.Opcode == opcode && p.Body[0] == 0));

            var actor = fixture.Account.Selected!;
            var recovery = new LocalTownRecovery(session.Id, fixture.Account.Epoch, actor.Id, Guid.NewGuid());
            var replay = fixture.Account with {LastSceneTransition = new(actor.Id, origin, target, opcode == 1418)};
            await session.SubmitAsync(new BridgeRangeSeed(replay, recovery));
            await Dispatch(121);
            Check.True(sent.All(p => !IsBridgeRangeAck(p)));
            Check.True(session.Snapshot.Get<LocalTownRecovery>()!.Current(replay));

            await session.SubmitAsync(new BridgeRangeSeed(replay));
            sent.Clear();
            await Dispatch(122);
            Check.Bytes(LocalQuestsPackets.Triggered(3160, 0), sent.Single(IsBridgeRangeAck).Body);
            sent.Clear();
            await Dispatch(123);
            Check.True(sent.All(p => !IsBridgeRangeAck(p)));
            Check.Equal(0, fixture.Boundary.ArrivalCommits);
            var durable = await fixture.Store.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default);
            Check.Equal(actor.Revision, durable.Selected!.Revision);
        }
    }

    private static LocalActiveQuest SavedBridgeRange() => new(ArrivalRange.Hash, [0],
        ImmutableHashSet.Create($"town-range:3160:{ArrivalRange.Hash}:40:3:1101:219"));

    private static bool IsBridgeRangeAck(WirePacket packet) => packet.Class == 1 && packet.Opcode == 33;

    private static Client110PacketCrypto BridgeRangeCrypto() =>
        new(Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
            .Select(i => (byte)((i * 13 + 7) & 0xFF)).ToArray());

    private static RouteContext BridgeRangeContext(GameSession session, List<WirePacket> sent, Action<WirePacket>? beforeSend = null) =>
        new(session, (raw, _) =>
        {
            var packet = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
            beforeSend?.Invoke(packet);
            sent.Add(packet);
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) {Client110Bridge = true};

    private static async Task DispatchBridgeRange(IFrameHandler handler, ushort opcode, ushort sequence, byte[] logical,
        RouteContext context, Client110PacketCrypto crypto)
    {
        var wire = Client110PacketCodec.EncodeGameC2S(1, opcode, sequence, logical, crypto);
        await handler.HandleAsync(Client110PacketCodec.DecodeGameC2S(wire, crypto), context, default);
    }

    private sealed record BridgeRangeSeed(LocalAccountSnapshot Account, LocalTownRecovery? Recovery = null) : SessionCommand;

    private sealed record BridgeRangeSeedOutcome(LocalAccountSnapshot Account, LocalTownRecovery Recovery) : IModuleOutcome
    {
        public string Status => "BridgeRangeSeed";
        public ImmutableArray<IModuleState> StateChanges => [Account, Recovery];
    }

    private sealed class BridgeRangeExecutor : ICommandExecutor
    {
        public ICommandExecutor Inner {get; set;} = null!;

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token) =>
            command is BridgeRangeSeed seed
                ? ValueTask.FromResult(new CommandEffect("BridgeRangeSeed",
                    new BridgeRangeSeedOutcome(seed.Account, seed.Recovery ?? LocalTownRecovery.Empty)))
                : Inner.ExecuteAsync(command, context, token);
    }
}
