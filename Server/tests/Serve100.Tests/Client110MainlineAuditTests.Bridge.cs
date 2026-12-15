using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class Client110MainlineAuditTests
{
    private static async Task BridgeRangeLifecycle()
    {
        const ushort id = 3160, nextId = 3168;
        using var resources = new PvfResourceProvider(Required("DNF110_PVF_PATH"), Required("DNF110_PROFILE_PATH"),
            budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new LocalQuestCatalog(resources);
        catalog.Prepare([id, nextId]);
        var quest = catalog.Get(id) ?? throw new InvalidDataException($"Missing Q{id}");
        var successor = catalog.Get(nextId) ?? throw new InvalidDataException($"Missing Q{nextId}");
        Check.True(quest is { Kind: LocalQuestKind.ReachRange, Subtype: 1, UnsupportedReason: null });
        Check.True(successor.Required.Any(group => group.Contains(id)));
        var towns = new LocalTownRoutes(resources) { RelaxedClient110QuestGates = true };
        var items = new LocalPvfItemTemplates(resources);
        items.Prepare(quest.Rewards.Concat(quest.RewardRows.Select(row => row.Item))
            .Concat(quest.AcceptItems).Concat(successor.AcceptItems).Select(row => row.Template));
        var progression = new LocalProgressionCatalog(resources);
        progression.Prepare([0]);
        await using var fixture = await QuestCinematicTests.Fixture.Create("110-actual-bridge-3160", catalog: catalog);
        ushort[] prerequisites = [.. quest.Required.FirstOrDefault([]).Concat(successor.Required.FirstOrDefault([]))
            .Where(previous => previous != id).Distinct()];
        await fixture.Save(fixture.Account.Selected! with
        {
            Level = Math.Max(quest.MinimumLevel, successor.MinimumLevel),
            Gameplay = fixture.Account.Selected.Gameplay with
            {
                Quests = LocalQuestState.Empty with { Cleared = prerequisites.ToImmutableDictionary(previous => previous, _ => (byte)1) }
            }
        });
        await fixture.Position(40, 3, 1020, 219);
        var entry = new LocalEntryExecutor(fixture.EntryStore, new LocalEntryTests.SyntheticTemplates(), towns, catalog);
        var executor = new LocalQuestsExecutor(fixture.AssetsStore, catalog, progression, items.Get, entry, towns);
        await using var session = new GameSession(16, new QuestBridgeBootstrap(executor));
        await fixture.Reconnect(session.Id);
        await session.SubmitAsync(new QuestBridgeSeed(fixture.Account, fixture.Assets), default);
        using var entryModule = new LocalEntryModule(fixture.EntryStore, [], () => 0);
        var townHandlers = entryModule.Routes(client110Bridge: true).ToDictionary(row => row.Key, row => row.Value);
        var position = Client110DungeonModule.WrapTownRecovery(townHandlers[RouteTableBuilder.GameKey(35)], catalog);
        var motion = Client110DungeonModule.WrapTownRecovery(townHandlers[RouteTableBuilder.GameKey(623)], catalog);
        var handlers = Client110QuestsCommerceModule.BuildCommandHandlers(catalog);
        using var crypto = new Client110PacketCrypto(Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
            .Select(value => (byte)((value * 13 + 7) & 0xFF)).ToArray());
        var sent = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        ushort sequence = 0;
        byte[] accept = new PacketWriter(2).U16(id).Bytes();
        byte[] acceptNext = new PacketWriter(2).U16(nextId).Bytes();
        byte[] claim = new PacketWriter(10).U16(34).U16(id).U16(ushort.MaxValue).U16(1).U16(ushort.MaxValue).Bytes();
        byte[] trigger = new PacketWriter(9).U16(33).U16(id).U32(0).U8(0).Bytes();

        Check.True(!Client110QuestsCommerceModule.BuildAvailableQuestIds(fixture.Account.Selected!, catalog).Contains(nextId));
        string initial = await fixture.ReadFactsAsync();
        await Quest(31, acceptNext, "Rejected");
        Check.Equal(initial, await fixture.ReadFactsAsync());
        await Quest(31, accept, "Accepted");
        Check.Bytes(LocalQuestsPackets.Accepted(id, 1), Ack(31).Body);
        string accepted = await fixture.ReadFactsAsync();
        await Quest(31, accept, "Accepted");
        Check.Equal(1, sent.Count);
        await Quest(33, trigger, "Progressed");
        Check.Bytes(LocalQuestsPackets.Triggered(id, 1), Ack(33).Body);
        await Quest(34, claim, "Rejected");
        Check.Equal(accepted, await fixture.ReadFactsAsync());

        var outside = await Dispatch(motion, 623, TownTransitionTests.MotionBody(1022, 219, 8));
        Check.Equal("LocalEntryMotionSaved", outside.Outcome);
        Check.True(sent.All(packet => packet.Class != 1 || packet.Opcode != 33));
        Check.True(session.Snapshot.Get<LocalTownLivePosition>() is { X: 1022, Y: 219 });
        Check.Equal(accepted, await fixture.ReadFactsAsync());

        var arrivedResult = await Dispatch(position, 35, LocalEntryTests.Position(1101, 219, 8, fixture.Account.Selected!.WireTail));
        Check.Equal("LocalEntryPositionSaved", arrivedResult.Outcome);
        Check.Bytes(LocalQuestsPackets.Triggered(id, 0), Ack(33).Body);
        var arrived = await fixture.EntryStore.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default);
        Check.True(LocalQuestTownRange.HasArrival(arrived.Selected!.Gameplay.Quests.Active[id], quest));
        Check.True(!arrived.Selected.Gameplay.Quests.Cleared.ContainsKey(id));
        string enteredRange = await fixture.ReadFactsAsync();
        await Dispatch(motion, 623, TownTransitionTests.MotionBody(1102, 219, 8));
        Check.True(sent.All(packet => packet.Class != 1 || packet.Opcode != 33));
        Check.Equal(enteredRange, await fixture.ReadFactsAsync());
        await Quest(34, claim, "Completed");
        var firstAck = Ack(34).Body;
        var claimed = await fixture.EntryStore.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default);
        Check.True(claimed.Selected!.Gameplay.Quests.Cleared.ContainsKey(id));
        Check.True((await fixture.AssetsStore.ReadAssetsAsync(claimed, default)).Receipts.ContainsKey($"quest:{id}"));
        Check.True(Client110QuestsCommerceModule.BuildAvailableQuestIds(claimed.Selected, catalog).Contains(nextId));

        string paid = await fixture.ReadFactsAsync();
        await Quest(34, claim, "Completed");
        Check.Bytes(firstAck, Ack(34).Body);
        await Quest(31, accept, "Rejected");
        Check.Bytes(LocalQuestsPackets.Rejected(0), Ack(31).Body);
        Check.Equal(paid, await fixture.ReadFactsAsync());
        await Quest(31, acceptNext, "Accepted");
        var continued = await fixture.EntryStore.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default);
        Check.True(continued.Selected!.Gameplay.Quests.Active.ContainsKey(nextId));

        async Task Quest(ushort opcode, byte[] body, string outcome)
        {
            var result = await Dispatch(handlers[opcode], opcode, body);
            Check.True(result.Outcome == "Client110Quests" + outcome, $"C{opcode}: {result.Outcome}: {result.Detail}");
        }
        async Task<RouteResult> Dispatch(IFrameHandler handler, ushort opcode, byte[] body)
        {
            sent.Clear();
            var wire = Client110PacketCodec.EncodeGameC2S(1, opcode, ++sequence, body, crypto);
            return await handler.HandleAsync(Client110PacketCodec.DecodeGameC2S(wire, crypto), context, default);
        }
        WirePacket Ack(ushort opcode) => sent.Single(packet => packet.Class == 1 && packet.Opcode == opcode && packet.Sequence == sequence);
    }

    private sealed record QuestBridgeSeed(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : SessionCommand, IModuleOutcome
    {
        public string Status => "TestAccountLoaded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets];
    }

    private sealed class QuestBridgeBootstrap(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token) =>
            command is QuestBridgeSeed seed ? ValueTask.FromResult(new CommandEffect(seed.Status, seed))
                : inner.ExecuteAsync(command, context, token);
    }
}
