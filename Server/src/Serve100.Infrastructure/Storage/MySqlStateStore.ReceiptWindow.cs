using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // Serialized bytes are a lower bound: a full pass also builds the dictionary,
    // its dependency graph, the archive and replacement blocks at the same time.
    internal static bool RequiresReceiptWindow(int rows, long bytes) =>
        rows > 16384 || bytes > 16 * 1024 * 1024;

    internal const int ReceiptWindowRows = 512;
    internal const int ReceiptWindowBytes = 4 * 1024 * 1024;

    internal static int ReceiptWindowSize(IReadOnlyList<long> newestFirst)
    {
        long left = ReceiptWindowBytes;
        int count = 0;
        foreach (long length in newestFirst)
        {
            if (count == ReceiptWindowRows || length <= 0 || length > left) break;
            left -= length;
            count++;
        }
        return count;
    }

    private static async Task<(bool, PreparedReceiptCompaction?)> PrepareReceiptWindowAsync(
        MySqlConnection db, long id, ImmutableArray<byte> generation, int sourceRows, CancellationToken token)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT append_no,receipts_length FROM local_character_receipt_appends
            WHERE character_id=@id ORDER BY append_no DESC LIMIT @limit
            """;
        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@limit", ReceiptWindowRows);
        var lengths = new List<long>(ReceiptWindowRows);
        await using (var rows = await cmd.ExecuteReaderAsync(token))
        {
            while (await rows.ReadAsync(token))
            {
                if (rows.GetInt32(0) != sourceRows - lengths.Count) return (false, null);
                lengths.Add(rows.GetInt64(1));
            }
        }

        int size = ReceiptWindowSize(lengths);
        if (size <= FragmentMergeMinSavingsRows || lengths.Take(size).All(n => n >= FragmentMergeReuseThresholdBytes))
            return (true, null);
        int prefix = sourceRows - size;
        cmd.CommandText = """
            SELECT append_no,receipts_json FROM local_character_receipt_appends
            WHERE character_id=@id AND append_no>@prefix AND append_no<=@last
              AND receipts_length<=@budget ORDER BY append_no;
            """ + ReceiptDigestProjectionSql;
        cmd.Parameters.AddWithValue("@prefix", prefix);
        cmd.Parameters.AddWithValue("@last", sourceRows);
        cmd.Parameters.AddWithValue("@budget", ReceiptWindowBytes);
        var blocks = new List<(int AppendNo, byte[] Raw)>(size);
        await using (var rows = await cmd.ExecuteReaderAsync(token))
        {
            while (await rows.ReadAsync(token))
            {
                int no = rows.GetInt32(0);
                if (no != prefix + blocks.Count + 1) return (false, null);
                var raw = rows.GetFieldValue<byte[]>(1);
                if (raw.Length != lengths[sourceRows - no]) return (false, null);
                blocks.Add((no, raw));
            }
            if (blocks.Count != size || !await rows.NextResultAsync(token) || !await rows.ReadAsync(token)
                || !generation.AsSpan().SequenceEqual(ReadReceiptToken(rows, 0).AsSpan())) return (false, null);
        }
        return (true, await MergeReceiptWindowAsync(id, generation, sourceRows, blocks, token));
    }

    internal static async Task<PreparedReceiptCompaction?> MergeReceiptWindowAsync(long id, ImmutableArray<byte> generation,
        int sourceRows, List<(int AppendNo, byte[] Raw)> blocks, CancellationToken token)
    {
        int prefix = sourceRows - blocks.Count;
        if (prefix < 0 || blocks.Count > ReceiptWindowRows || blocks.Sum(b => (long)b.Raw.Length) > ReceiptWindowBytes)
            throw new InvalidDataException("Invalid receipt window.");
        var values = ImmutableDictionary.CreateBuilder<string, LocalRewardReceipt>(StringComparer.Ordinal);
        int expectedNo = prefix;
        foreach (var (no, raw) in blocks)
        {
            token.ThrowIfCancellationRequested();
            if (no != ++expectedNo) throw new InvalidDataException("Receipt window gap.");
            var entries = ReadAppendReceiptValues(raw, token);
            if (entries.Count == 0) throw new InvalidDataException("Empty receipt append.");
            foreach (var entry in entries)
                if (!values.TryAdd(entry.Key, entry.Value)) throw new InvalidDataException("Duplicate receipt in window.");
        }
        var plan = await BuildPreparedCompactionAsync(id, generation, values.ToImmutable(), blocks, [], true, token);
        if (plan?.RebuiltTailBlocks is not { } tail) return null;

        // The omitted prefix is immutable. Check the exact key/value set of the
        // rewritten suffix before entering the generation-checked transaction.
        foreach (var (_, raw) in blocks.Take(plan.UnchangedPrefixCount))
            foreach (var key in ReadAppendReceiptValues(raw, token).Keys) values.Remove(key);
        foreach (var raw in tail)
        {
            foreach (var pair in ReadAppendReceiptValues(raw, token))
                if (!values.TryGetValue(pair.Key, out var before) || !LocalItemRules.SameReceipt(before, pair.Value)
                    || !values.Remove(pair.Key)) throw new InvalidDataException("Receipt merge changed history.");
        }
        if (values.Count != 0) throw new InvalidDataException("Receipt merge lost history.");
        return plan with { SourceRowCount = sourceRows, UnchangedPrefixCount = prefix + plan.UnchangedPrefixCount,
            WindowOnly = true, ExpectedRetained = ImmutableDictionary<string, LocalRewardReceipt>.Empty };
    }
}
