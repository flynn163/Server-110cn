using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110DumplingHouseProtocolTests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN 4163 C681 native action lengths, encrypted padding and malformed requests", Requests);
        yield return ("110CN 4163 native packed guest batch retains table zero and rejects duplicate or unknown kinds", Guests);
        yield return ("110CN 4163 ACK and N1899 obey exact native reader byte counts", Replies);
        yield return ("110CN 4163 lookup levels in the first restaurant snapshot always resolve to a PVF row", SceneLevels);
    }

    private static Task SceneLevels()
    {
        foreach (var (saved, expected) in new[] { (0, 1), (1, 1), (3, 3), (5, 5), (6, 1) })
        {
            var state = new Client110DumplingHouseState
            {
                PubLevel = saved, FoodLevels = [0, 7, 10, -1], CookwareLevels = [0, 10, 11]
            };
            var info = Client110DumplingHouseModule.BuildNativeInfo(state, 1800000000);
            Check.Equal(expected, BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(0x14)));
            Check.True(Enumerable.Range(0, 4).Select(i => BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(0x20 + 8 * i)))
                .SequenceEqual(new[] { 1, 7, 10, 1 }));
            Check.True(info.AsSpan(0x40, 3).SequenceEqual(new byte[] { 1, 10, 1 }));
            Check.Equal(saved, state.PubLevel);
        }
        return Task.CompletedTask;
    }

    private static byte[] Body(int action, params int[] arguments)
    {
        var body = new byte[8 + arguments.Length * 4];
        BinaryPrimitives.WriteInt32LittleEndian(body, 4163);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), action);
        for (int i = 0; i < arguments.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8 + i * 4), arguments[i]);
        return body;
    }

    private static void Invalid(Action action)
    {
        try { action(); }
        catch (ProtocolException) { return; }
        throw new InvalidOperationException("Malformed native request was accepted");
    }

    private static Task Requests()
    {
        Check.Equal(new Client110DumplingHousePackets.Request(0, 1800000000, -1),
            Client110DumplingHousePackets.ReadRequest(Body(0, 1800000000)));
        Check.Equal(new Client110DumplingHousePackets.Request(1, -1, -1),
            Client110DumplingHousePackets.ReadRequest(Body(1, 0, 0)));
        Check.Equal(11, Client110DumplingHousePackets.ReadRequest(Body(3, 11)).Argument0);
        Check.Equal(4, Client110DumplingHousePackets.ReadRequest(Body(4, 0, 0)).Action);
        Invalid(() => Client110DumplingHousePackets.ReadRequest(Body(1, 1, 0)));
        Invalid(() => Client110DumplingHousePackets.ReadRequest(Body(4)));
        Invalid(() => Client110DumplingHousePackets.ReadRequest(Body(12)));
        var other = Body(1);
        BinaryPrimitives.WriteInt32LittleEndian(other, 4162);
        Check.Equal(false, Client110DumplingHousePackets.IsRestaurant(other));
        Invalid(() => Client110DumplingHousePackets.ReadRequest(other));
        Check.Equal(0, Client110DumplingHousePackets.ReadReward(Body(0)));
        Check.Equal(1, Client110DumplingHousePackets.ReadReward(Body(1, 26)));
        Invalid(() => Client110DumplingHousePackets.ReadReward(Body(1)));
        Invalid(() => Client110DumplingHousePackets.ReadReward(Body(0, 1)));
        return Task.CompletedTask;
    }

    private static Task Guests()
    {
        // Sender 0x1b788b7/0x1b788c7 serializes four pairs as two I32s.
        // A zero table is real; only a zero guest kind marks a missing pair.
        var guests = Client110DumplingHousePackets.ReadGuests(new(2, 0x070e0100, 0));
        Check.Equal(2, guests.Length);
        Check.Equal(new Client110DumplingHousePackets.Guest(0, 1), guests[0]);
        Check.Equal(new Client110DumplingHousePackets.Guest(14, 7), guests[1]);
        Invalid(() => Client110DumplingHousePackets.ReadGuests(new(2, 0x02000100, 0)));
        Invalid(() => Client110DumplingHousePackets.ReadGuests(new(2, 0x0800, 0)));
        Invalid(() => Client110DumplingHousePackets.ReadGuests(new(2, 0x010f, 0)));
        Invalid(() => Client110DumplingHousePackets.ReadGuests(new(2, 0, 0)));
        return Task.CompletedTask;
    }

    private static Task Replies()
    {
        byte[] ack = Client110DumplingHousePackets.Accepted();
        Check.Equal(45, ack.Length);
        Check.Equal((byte)1, ack[0]);
        Check.Equal(4163, BinaryPrimitives.ReadInt32LittleEndian(ack.AsSpan(1)));
        Check.Equal(true, ack.AsSpan(5).IndexOfAnyExcept((byte)0) < 0);
        byte[] rejected = Client110DumplingHousePackets.Rejected(19);
        Check.Equal(47, rejected.Length);
        Check.Equal((byte)0, rejected[0]);
        Check.True(rejected.AsSpan(7).IndexOfAnyExcept((byte)0) < 0);
        Check.Equal((ushort)19, BinaryPrimitives.ReadUInt16LittleEndian(rejected.AsSpan(1)));
        Check.Equal(4163, BinaryPrimitives.ReadInt32LittleEndian(rejected.AsSpan(3)));
        byte[] snapshot = new byte[389];
        for (int i = 0; i < 4; i++)
            BinaryPrimitives.WriteInt32LittleEndian(snapshot.AsSpan(0x20 + i * 8), 1);
        snapshot.AsSpan(0x40, 3).Fill(1);
        snapshot[388] = 123;
        byte[] encoded = Client110DumplingHousePackets.Info(snapshot);
        Check.Equal((byte)123, encoded[388]);
        snapshot[388] = 0;
        Check.Equal((byte)123, encoded[388]);
        snapshot[0x38] = 0;
        Invalid(() => Client110DumplingHousePackets.Info(snapshot));
        snapshot[0x38] = 10;
        snapshot[0x42] = 11;
        Invalid(() => Client110DumplingHousePackets.Info(snapshot));
        Invalid(() => Client110DumplingHousePackets.Info(new byte[388]));
        Invalid(() => Client110DumplingHousePackets.Info(new byte[390]));
        return Task.CompletedTask;
    }
}
