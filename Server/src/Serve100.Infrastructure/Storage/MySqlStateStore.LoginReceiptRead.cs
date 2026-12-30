using System.Collections.Immutable;
using System.Data;
using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private int _loginPrefetchActive;
    private const int LoginRangeRows = 32;
    private readonly record struct LoginBlock(int Number, byte[] Document, ImmutableArray<byte> Token);

    // Only one cold, read-only selection per store can borrow three non-pooled readers.
    // Each connection pins its own consistent snapshot before any documents are accepted.
    private async Task ReadLoginPrefixAsync(MySqlConnection db, MySqlTransaction tx, long id,
        ImmutableArray<byte> generation, Action<int,byte[],ImmutableArray<byte>> append, CancellationToken token)
    {
        if (Interlocked.CompareExchange(ref _loginPrefetchActive,1,0)!=0) return;
        try
        {
            await using var second = await _factory.OpenAsync(token, dedicated:true);
            await using var third = await _factory.OpenAsync(token, dedicated:true);
            await using var fourth = await _factory.OpenAsync(token, dedicated:true);
            await using var tx2 = await second.BeginTransactionAsync(IsolationLevel.RepeatableRead,true,token);
            await using var tx3 = await third.BeginTransactionAsync(IsolationLevel.RepeatableRead,true,token);
            await using var tx4 = await fourth.BeginTransactionAsync(IsolationLevel.RepeatableRead,true,token);
            foreach (var worker in new[] { tx2, tx3, tx4 })
            {
                var other = await ReadReceiptSealAsync(worker.Connection!,worker,id,token);
                if (!other.Generation.AsSpan().SequenceEqual(generation.AsSpan())) return;
            }

            // Up to 4 x 32 x 128 KiB in flight. Only publish complete consecutive
            // ranges, in order, through the same validation and digest path as a serial read.
            for (long next=1; next+4*LoginRangeRows-1<=int.MaxValue; next+=4*LoginRangeRows)
            {
                var ranges = await Task.WhenAll(
                    ReadLoginRangeAsync(db,tx,id,next,token),
                    ReadLoginRangeAsync(second,tx2,id,next+LoginRangeRows,token),
                    ReadLoginRangeAsync(third,tx3,id,next+2*LoginRangeRows,token),
                    ReadLoginRangeAsync(fourth,tx4,id,next+3*LoginRangeRows,token));
                foreach (var range in ranges)
                {
                    if (range.Count!=LoginRangeRows) return;
                    foreach (var row in range) append(row.Number,row.Document,row.Token);
                }
            }
        }
        catch (MySqlException) when (!token.IsCancellationRequested && db.State==ConnectionState.Open)
        {
            // No worker is required for correctness. Resume on the original snapshot.
        }
        finally { Volatile.Write(ref _loginPrefetchActive,0); }
    }

    private static async Task<List<LoginBlock>> ReadLoginRangeAsync(MySqlConnection db, MySqlTransaction tx,
        long id, long first, CancellationToken token)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT append_no,receipts_json,insert_generation FROM local_character_receipt_appends
            WHERE character_id=@id AND append_no BETWEEN @lo AND @hi AND receipts_length<=131072
            ORDER BY append_no
            """;
        cmd.Parameters.AddWithValue("@id",id);
        cmd.Parameters.AddWithValue("@lo",first);
        cmd.Parameters.AddWithValue("@hi",first+LoginRangeRows-1);
        var blocks = new List<LoginBlock>(LoginRangeRows);
        await using var rows = await cmd.ExecuteReaderAsync(token);
        while (await rows.ReadAsync(token))
            blocks.Add(new(rows.GetInt32(0),rows.GetFieldValue<byte[]>(1),ReadReceiptToken(rows,2)));
        return blocks;
    }
}
