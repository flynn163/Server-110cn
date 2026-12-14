using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>
/// Read-only reconstruction of DNF.exe SHA256 e33229fd15b3e331ac95d8add33f40bd8aaefa9392c4bfb5173e51de164de22b.
/// N1899: RVA 0x1b77c00 reads exactly 0x185 bytes into the 4163 event object.
/// C681: RVA 0x1b78980; native action 2 packed guest pairs: 0x1b78520..0x1b788cf.
/// ACK681 reads the event ID and ten I32s on success (0x3f5b790) and failure (0x3f5b9c5).
/// No synthetic client request or executable modification is needed.
/// </summary>
public static class Client110DumplingHousePackets
{
    public const int EventId = 4163;
    public const ushort RequestOpcode = 681, RewardOpcode = 680, InfoOpcode = 1899;
    public const int InfoLength = 0x185, MaxTables = 15, MaxGuestsPerTable = 3;

    public readonly record struct Request(int Action, int Argument0, int Argument1);
    public readonly record struct Guest(byte Table, byte Kind);

    public static bool IsRestaurant(ReadOnlyMemory<byte> body)
        => body.Length >= 4 && BinaryPrimitives.ReadInt32LittleEndian(body.Span) == EventId;

    public static Request ReadRequest(ReadOnlyMemory<byte> body)
    {
        var span = body.Span;
        if (!IsRestaurant(body) || span.Length is not (8 or 12 or 16))
            throw new ProtocolException("4163 C681 body must be 8, 12 or 16 bytes");
        int action = BinaryPrimitives.ReadInt32LittleEndian(span[4..]);
        int length = action switch { 0 or 4 or 7 or 8 => 12, 2 or 3 => 16, 1 or 5 or 6 or 9 or 10 or 11 => 8, _ => 0 };
        // C3 without the optional clock argument is 12B (e.g. picking a food/ingredient).
        if (action == 3 && span.Length == 12) length = 12;
        if (length == 0 || span.Length < length || span[length..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("4163 C681 action or padding is invalid");
        return new(action, length >= 12 ? BinaryPrimitives.ReadInt32LittleEndian(span[8..]) : -1,
            length >= 16 ? BinaryPrimitives.ReadInt32LittleEndian(span[12..]) : -1);
    }

    public static Guest[] ReadGuests(Request request)
    {
        if (request.Action != 2) throw new ProtocolException("4163 guest batch requires action 2");
        Span<byte> pairs = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(pairs, request.Argument0);
        BinaryPrimitives.WriteInt32LittleEndian(pairs[4..], request.Argument1);
        var result = new List<Guest>();
        var seen = new HashSet<byte>();
        bool ended = false;
        for (int i = 0; i < 8; i += 2)
        {
            byte table = pairs[i], kind = pairs[i + 1];
            if (kind == 0)
            {
                if (table != 0) throw new ProtocolException("4163 guest batch has an invalid empty pair");
                ended = true;
                continue;
            }
            if (ended || table >= MaxTables || kind is < 1 or > 7 || !seen.Add(table))
                throw new ProtocolException("4163 guest batch has an invalid or duplicated table/kind");
            result.Add(new(table, kind));
        }
        if (result.Count == 0) throw new ProtocolException("4163 guest batch is empty");
        return result.ToArray();
    }

    public static int ReadReward(ReadOnlyMemory<byte> body)
    {
        if (!IsRestaurant(body) || body.Length is not (8 or 12 or 16))
            throw new ProtocolException("4163 C680 body shape is invalid");
        var span = body.Span;
        int kind = BinaryPrimitives.ReadInt32LittleEndian(span[4..]);
        int length = kind == 0 ? 8 : kind == 1 ? 12 : 0;
        if (length == 0 || span.Length < length || span[length..].IndexOfAnyExcept((byte)0) >= 0)
            throw new ProtocolException("4163 C680 reward kind or padding is invalid");
        return kind;
    }

    public static byte[] Accepted()
        => Client110AttendanceEventPackets.EventSpecialReward681Accepted45(EventId);

    public static byte[] Rejected(ushort error = 19)
        => Client110AttendanceEventPackets.EventSpecialReward681Rejected47(EventId, error);

    /// <summary>
    /// Native packed PubInfo only. Raw includes fields whose game meaning is not yet verified;
    /// callers must provide a fully validated snapshot rather than guessing extra values.
    /// </summary>
    public static byte[] Info(ReadOnlySpan<byte> nativeSnapshot)
    {
        if (nativeSnapshot.Length != InfoLength)
            throw new ProtocolException("4163 N1899 must be exactly 389 bytes");
        // The client resolves every station's catalog row, including hidden stations.
        for (int i = 0; i < 4; i++)
            if (BinaryPrimitives.ReadInt32LittleEndian(nativeSnapshot[(0x20 + i * 8)..]) is < 1 or > 10)
                throw new ProtocolException("4163 N1899 steamer level is outside the PVF catalog");
        for (int i = 0; i < 3; i++)
            if (nativeSnapshot[0x40 + i] is < 1 or > 10)
                throw new ProtocolException("4163 N1899 cookware level is outside the PVF catalog");
        return nativeSnapshot.ToArray();
    }
}
