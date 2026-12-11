using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class TownTransitionTests
{
    private static async Task Client110AirshipImportedRoom()
    {
        var origin = new LocalTownPoint(76, 0, 1454, 318, 5);
        var home = new LocalTownPoint(38, 1, 450, 210, 5);
        var routes = TownRouteCatalogTests.AirshipRoomRoutes(returnTuple: false, importedClient110Room: true);
        var executor = new BridgeRangeExecutor();
        await using var session = new GameSession(4, executor);
        await using var fixture = await RangeDirect.Create(origin, owner: session.Id);
        var character = fixture.Account.Selected! with
        {
            Level = 100, Revision = fixture.Account.Selected!.Revision + 1,
            Gameplay = LocalGameplayProfile.Empty with {Quests = LocalQuestState.Empty with
                {Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(12121, 1)}}
        };
        await using (var db = await OpenDatabase(fixture.Database))
        using (var seed = db.CreateCommand())
        {
            seed.CommandText = "UPDATE local_entry_characters SET level=100,revision=@revision,gameplay_json=@gameplay WHERE id=@id";
            seed.Parameters.AddWithValue("@revision", character.Revision);
            seed.Parameters.AddWithValue("@gameplay", JsonSerializer.SerializeToUtf8Bytes(character.Gameplay));
            seed.Parameters.AddWithValue("@id", character.Id);
            Check.Equal(1, await seed.ExecuteNonQueryAsync());
        }
        fixture.Account = await fixture.Store.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default);
        character = fixture.Account.Selected!;
        var boundary = new SaveBoundaryStore(fixture.Store);
        executor.Inner = new LocalEntryExecutor(boundary, new LocalEntryTests.SyntheticTemplates(), routes);
        await session.SubmitAsync(new BridgeRangeSeed(fixture.Account));
        using var entry = new LocalEntryModule(boundary, [], () => 0);
        var handlers = entry.Routes(client110Bridge: true).ToDictionary(row => row.Key.Opcode, row => row.Value);
        using var crypto = BridgeRangeCrypto();
        var sent = new List<WirePacket>();
        var context = BridgeRangeContext(session, sent);
        // Fixed C36 destination and previous-town fields. Framing, account and
        // resources are independent test fixtures; no client UI is observed.
        byte[] request = Convert.FromHexString("2600000001000000C201D200054C0000000000000000000000");
        Task Dispatch(ushort opcode, ushort sequence, byte[] body) =>
            DispatchBridgeRange(handlers[opcode], opcode, sequence, body, context, crypto);
        async Task Reject(byte[] body)
        {
            sent.Clear(); await Dispatch(36, 200, body);
            Check.Equal((byte)0, sent.Single().Body[0]);
            Check.Equal(origin, LocalTownRules.Point(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!));
            Check.Equal(0, boundary.SuccessfulSaveCommits);
        }
        var wrongPoint = request.ToArray(); wrongPoint[8]++;
        await Reject(wrongPoint);
        var wrongKind = request.ToArray(); wrongKind[24] = 5;
        await Reject(wrongKind);
        var wrongOrigin = request.ToArray(); wrongOrigin[13] = 77;
        await Reject(wrongOrigin);
        await session.SubmitAsync(new BridgeRangeSeed(fixture.Account with {Phase = LocalEntryPhase.Selected}));
        await Reject(request);
        await session.SubmitAsync(new BridgeRangeSeed(fixture.Account));

        boundary.CommitFault.Arm(); sent.Clear();
        await Check.ThrowsAsync<ProtocolException>(() => Dispatch(36, 201, request));
        Check.Equal(0, sent.Count);
        Check.Equal(origin, LocalTownRules.Point((await fixture.Store.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default)).Selected!));
        for (ushort sequence = 202; sequence <= 203; sequence++)
        {
            sent.Clear(); await Dispatch(36, sequence, request);
            Check.True(sent.Select(packet => (packet.Class, packet.Opcode)).SequenceEqual(new[] {((byte)0, (ushort)23), ((byte)0, (ushort)24)}));
            var current = session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            Check.Equal(home, LocalTownRules.Point(current)); Check.Equal(origin, current.RoomReturnPoint);
            Check.Equal(character.Revision + 1, current.Revision); Check.Equal(1, boundary.SuccessfulSaveCommits);
        }
        await fixture.Database.Factory.ClearPoolAsync();
        var cold = await fixture.Store.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default);
        Check.Equal(home, LocalTownRules.Point(cold.Selected!)); Check.Equal(origin, cold.Selected!.RoomReturnPoint);
        // Rebuilding session state from the durable snapshot retains the full
        // captain origin, rather than falling back to the Elvengard exit.
        await session.SubmitAsync(new BridgeRangeSeed(cold));
        for (ushort sequence = 204; sequence <= 205; sequence++)
        {
            sent.Clear(); await Dispatch(1418, sequence, []);
            var current = session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            Check.Equal(origin, LocalTownRules.Point(current));
            Check.Equal(character.Revision + 2, current.Revision); Check.Equal(2, boundary.SuccessfulSaveCommits);
        }
        var returned = await fixture.Store.ReadLocalEntryAsync(session.Id, fixture.Account.Epoch, default);
        Check.Equal(origin, LocalTownRules.Point(returned.Selected!));
    }
}
