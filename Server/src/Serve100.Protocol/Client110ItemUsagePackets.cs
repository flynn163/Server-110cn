namespace Serve100.Protocol;

public static class Client110ItemUsagePackets
{
    public const ushort NoticeOpcode = 528;

    // 110CN N528 (0x3fea2b0). Nonempty sections upsert absolute used counts.
    // Empty sections clear their entire map, including any shared group entries.
    public static IEnumerable<byte[]> Snapshot(IReadOnlyDictionary<uint, uint> daily,
        IReadOnlyDictionary<uint, uint> weekly, IReadOnlyDictionary<uint, uint> accumulated,
        bool reset)
    {
        int largest = Math.Max(daily.Count, Math.Max(weekly.Count, accumulated.Count));
        if (reset || largest == 0) yield return [0, 0, 0];
        if (largest == 0) yield break;

        using var days = daily.GetEnumerator();
        using var weeks = weekly.GetEnumerator();
        using var totals = accumulated.GetEnumerator();
        for (int offset = 0; offset < largest; offset += byte.MaxValue)
        {
            var body = new PacketWriter(3 + 3 * byte.MaxValue * 5);
            WriteGroup(body, days, daily.Count, offset);
            WriteGroup(body, weeks, weekly.Count, offset);
            WriteGroup(body, totals, accumulated.Count, offset);
            yield return body.Bytes();
        }
    }

    private static void WriteGroup(PacketWriter body, IEnumerator<KeyValuePair<uint, uint>> rows, int count, int offset)
    {
        // A shorter group must repeat a real row on later pages. Zero would erase its earlier pages.
        int size = count == 0 ? 0 : Math.Clamp(count - offset, 1, byte.MaxValue);
        body.U8((byte)size);
        for (int i = 0; i < size; i++)
        {
            if (offset < count && !rows.MoveNext())
                throw new ProtocolException("Item usage rows changed during serialization");
            var row = rows.Current;
            body.U32(row.Key).U8((byte)Math.Min(row.Value, byte.MaxValue));
        }
    }
}
