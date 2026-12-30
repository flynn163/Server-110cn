using System.Collections.Immutable;
using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110WeeklyReceiptStore
{
    // A roster refresh shares the command queue with character selection. A cold
    // history must never turn this read-only request into an unbounded archive read.
    internal const int WeeklyReceiptRowBudget = 512;
    internal const int WeeklyReceiptByteBudget = 1024 * 1024;

    internal static bool FitsWeeklyRead(int last, long bytes, int rowsLeft, int bytesLeft) =>
        last >= 0 && last < rowsLeft && bytes > 0 && bytes <= bytesLeft;

    public async Task<IReadOnlyDictionary<ushort,ImmutableDictionary<string,LocalRewardReceipt>>> ReadWeeklyReceiptsAsync(
        LocalAccountSnapshot account, IReadOnlyList<LocalCharacter> characters, CancellationToken token)
    {
        var results = new Dictionary<ushort,ImmutableDictionary<string,LocalRewardReceipt>>();
        if (characters.Count == 0) return results;
        var wanted = characters.Select(c => c.Id).ToHashSet();
        var roster = account.Characters.Where(c => c.Level >= 100 && wanted.Contains(c.Id)).ToDictionary(c => c.Id);
        if (roster.Count == 0) return results;
        await using var db = await _factory.OpenAsync(token);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly:true, cancellationToken:token);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        // Do not fetch any blobs here. Use an exact composite key probe, avoiding a filesort on large rosters.
        cmd.CommandText = """
            SELECT c.id,c.revision,r.receipt_generation,b.receipts_length,
              EXISTS(SELECT 1 FROM local_character_receipt_appends a
                WHERE a.character_id=c.id AND a.append_no=@budget)
            FROM local_entry_characters c
            JOIN local_character_receipt_generations r ON r.character_id=c.id
            JOIN local_character_receipts b ON b.character_id=c.id
            WHERE c.account=@account
            """;
        cmd.Parameters.AddWithValue("@account",account.Account);
        cmd.Parameters.AddWithValue("@budget",WeeklyReceiptRowBudget);
        var cold = new List<(ushort Id,int BaseLength)>();
        await using (var rows = await cmd.ExecuteReaderAsync(token))
        {
            while (await rows.ReadAsync(token))
            {
                ushort id = rows.GetUInt16(0);
                if (!roster.TryGetValue(id,out var c) || rows.GetInt64(1) != c.Revision) continue;
                var memo = GetCommittedSnapshot(account.Account,id)?.Receipts ?? _receiptJson.Get(id);
                if (memo is not null && memo.CharacterId == id && memo.Generation.Length == 32
                    && memo.Generation.AsSpan().SequenceEqual(rows.GetFieldValue<byte[]>(2)))
                {
                    results.Add(id,memo.Values);
                    continue;
                }
                long length = rows.GetInt64(3);
                if (!rows.GetBoolean(4) && FitsWeeklyRead(0,length,WeeklyReceiptRowBudget,WeeklyReceiptByteBudget))
                    cold.Add((id,(int)length));
            }
        }
        // Budget includes the base and is shared by every name in this request.
        // RepeatableRead pins the length proof until the corresponding read completes.
        int rowsLeft = WeeklyReceiptRowBudget, bytesLeft = WeeklyReceiptByteBudget;
        cmd.CommandText = """
            SELECT COALESCE(MAX(append_no),0),COALESCE(SUM(receipts_length),0)
            FROM (SELECT append_no,receipts_length FROM local_character_receipt_appends
                  WHERE character_id=@id LIMIT @remaining) recent
            """;
        cmd.Parameters.Clear();
        var parameter = cmd.Parameters.Add("@id",MySqlDbType.Int64);
        var remaining = cmd.Parameters.Add("@remaining",MySqlDbType.Int32);
        foreach (var (id,baseLength) in cold.OrderBy(c => c.BaseLength))
        {
            if (!FitsWeeklyRead(0,baseLength,rowsLeft,bytesLeft)) continue;
            parameter.Value = id;
            remaining.Value = rowsLeft;
            int last;
            long bytes;
            await using (var size = await cmd.ExecuteReaderAsync(token))
            {
                if (!await size.ReadAsync(token)) continue;
                last = size.GetInt32(0);
                bytes = baseLength + size.GetInt64(1);
            }
            if (!FitsWeeklyRead(last,bytes,rowsLeft,bytesLeft)) continue;
            rowsLeft -= last + 1;
            bytesLeft -= (int)bytes;
            try { results.Add(id,(await ReadReceiptJsonAsync(db,tx,id,token)).Values); }
            catch (Exception ex) when (ex is InvalidDataException or LocalEntryLeaseException)
            {
                // Unreadable history for one offline character only removes its
                // optional counters. Selecting that character still validates it.
                token.ThrowIfCancellationRequested();
            }
        }
        await tx.CommitAsync(token);
        return results;
    }
}
