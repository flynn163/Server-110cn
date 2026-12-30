using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // This state is private to one maintenance attempt. No player data is kept
    // between idle periods. A changed seal discards the whole remaining plan.
    internal sealed class ReceiptSweep(Func<bool>? busy)
    {
        private const int MaxKeys = 600_000;
        private const int Page = 128;
        private readonly HashSet<Guid> references = [];
        private readonly HashSet<Guid> storyRooms = [];
        private int[] sizes = [];
        private int cursor;
        private int rowsLeft;
        public bool Paused => busy?.Invoke()==true;
        public bool Started => sizes.Length != 0;
        public bool More => cursor > 0;
        public bool RemovedPickup { get; private set; }

        // A fingerprint collision can only abort the scan (duplicate) or protect
        // an extra row. Deletion always operates on the full original key.
        private static Guid Id(string text) =>
            new(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0,16));

        private void Protect(string key) => references.Add(Id(key));
        private void ProtectRoom(string key) => storyRooms.Add(Id(key));
        private void Inspect(LocalRewardReceipt row, HashSet<Guid> seen)
        {
            if (!seen.Add(Id(row.Key)))
                throw new InvalidDataException("Duplicate key across receipt blocks.");
            if (HasRunKey(row.Key,"dungeon-death:"))
                ProtectStoryPrerequisites(row.Key,row,ProtectRoom,Protect);

            // Include even references from other potential candidates. Each
            // committed batch must be independently valid if a login interrupts.
            void Visit(string text)
            {
                foreach (Match match in RetiredReceiptReference.Matches(text))
                    if (match.Value != row.Key) Protect(match.Value);
            }
            Visit(row.Input);
            Visit(row.Result);
        }

        private bool Removable(LocalRewardReceipt row) =>
            !references.Contains(Id(row.Key)) &&
            !(row.Key.StartsWith("dungeon-death:",StringComparison.Ordinal) &&
              storyRooms.Contains(Id(row.Key[..(row.Key.LastIndexOf(':')+1)]))) &&
            IsRetirableCombat(row.Key,row);

        private static async Task<bool> CurrentAsync(MySqlConnection db,long id,ImmutableArray<byte> seal,CancellationToken token)
        {
            using var cmd=db.CreateCommand();
            cmd.CommandText=ReceiptDigestProjectionSql;
            cmd.Parameters.AddWithValue("@id",id);
            return await cmd.ExecuteScalarAsync(token) is byte[] bytes && seal.AsSpan().SequenceEqual(bytes);
        }

        public async Task<(bool,PreparedReceiptCompaction?)> StartAsync(
            MySqlConnection db,long id,ImmutableArray<byte> seal,int rows,long bytes,
            IEnumerable<string> activeQuestKeys,CancellationToken token)
        {
            if (rows > MaxKeys) return await PrepareReceiptWindowAsync(db,id,seal,rows,token);
            var lengths=new int[rows+1];
            var seen=new HashSet<Guid>();
            foreach (string key in activeQuestKeys) Protect(key);
            using var cmd=db.CreateCommand();
            cmd.Parameters.AddWithValue("@id",id);
            cmd.CommandText="SELECT receipts_json FROM local_character_receipts WHERE character_id=@id AND receipts_length<=@limit";
            cmd.Parameters.AddWithValue("@limit",ReceiptWindowBytes);
            if (await cmd.ExecuteScalarAsync(token) is not byte[] raw)
                return await PrepareReceiptWindowAsync(db,id,seal,rows,token);
            foreach (var row in ReadReceiptValues(raw,token).Values) Inspect(row,seen);
            long total=raw.Length;
            cmd.CommandText="""
                SELECT append_no,IF(receipts_length<=@limit,receipts_json,NULL)
                FROM local_character_receipt_appends
                WHERE character_id=@id AND append_no BETWEEN @first AND @last ORDER BY append_no
                """;
            var first=cmd.Parameters.Add("@first",MySqlDbType.Int32);
            var last=cmd.Parameters.Add("@last",MySqlDbType.Int32);
            int current=0;
            while (current<rows)
            {
                if (Paused) return (false,null);
                first.Value=current+1;
                int end=Math.Min(current+Page,rows);
                last.Value=end;
                await using var reader=await cmd.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token))
                {
                    if (reader.GetInt32(0)!=++current) return (false,null);
                    // Unsupported sizes are not a reason to keep retrying the same
                    // scan or to block expiry of already archived records.
                    if (reader.IsDBNull(1)) return (true,null);
                    var block=reader.GetFieldValue<byte[]>(1);
                    total+=lengths[current]=block.Length;
                    foreach (var row in ReadAppendReceiptValues(block,token).Values)
                    {
                        Inspect(row,seen);
                        if (seen.Count>MaxKeys || references.Count+storyRooms.Count>MaxKeys) return (true,null);
                    }
                }
                if (current!=end) return (false,null);
            }
            if (total!=bytes || !await CurrentAsync(db,id,seal,token)) return (false,null);
            sizes=lengths;
            rowsLeft=cursor=rows;
            seen.Clear();
            return await NextAsync(db,id,seal,token);
        }

        public async Task<(bool,PreparedReceiptCompaction?)> NextAsync(
            MySqlConnection db,long id,ImmutableArray<byte> seal,CancellationToken token)
        {
            // Work backwards so replacing a retired block with an already
            // examined tail block cannot change an unexamined position.
            bool firstPage=cursor==sizes.Length-1;
            while (cursor>0)
            {
                if (Paused) return (false,null);
                int end=cursor, bytes=0;
                while (cursor>0 && end-cursor<Page && bytes+sizes[cursor]<=ReceiptWindowBytes)
                    bytes+=sizes[cursor--];
                var blocks=new List<(int AppendNo,byte[] Raw)>();
                var values=ImmutableDictionary.CreateBuilder<string,LocalRewardReceipt>(StringComparer.Ordinal);
                var removable=new HashSet<string>(StringComparer.Ordinal);
                using var cmd=db.CreateCommand();
                cmd.CommandText="""
                    SELECT append_no,receipts_json FROM local_character_receipt_appends
                    WHERE character_id=@id AND append_no BETWEEN @first AND @last AND receipts_length<=@limit
                    ORDER BY append_no
                    """;
                cmd.Parameters.AddWithValue("@id",id);
                cmd.Parameters.AddWithValue("@first",cursor+1);
                cmd.Parameters.AddWithValue("@last",end);
                cmd.Parameters.AddWithValue("@limit",ReceiptWindowBytes);
                await using (var reader=await cmd.ExecuteReaderAsync(token))
                {
                    while (await reader.ReadAsync(token))
                    {
                        int no=reader.GetInt32(0);
                        var raw=reader.GetFieldValue<byte[]>(1);
                        if (no!=cursor+blocks.Count+1 || raw.Length!=sizes[no]) return (false,null);
                        blocks.Add((no,raw));
                        foreach (var row in ReadAppendReceiptValues(raw,token).Values)
                        {
                            values.Add(row.Key,row);
                            if (Removable(row)) removable.Add(row.Key);
                        }
                    }
                }
                if (blocks.Count!=end-cursor || !await CurrentAsync(db,id,seal,token)) return (false,null);
                if (removable.Count==0) continue;
                var plan=await BuildPreparedCompactionAsync(id,seal,values.ToImmutable(),blocks,removable,false,token)
                    ?? throw new InvalidDataException("Missing receipt archive.");
                if (plan.RemovedKeyCount!=removable.Count || plan.ArchiveChunks.Count==0)
                    throw new InvalidDataException("Incomplete receipt archive.");
                // Check all retained keys in each rewritten mixed block before taking locks.
                foreach (var change in plan.Changes)
                {
                    var before=ReadAppendReceiptValues(blocks[change.AppendNo-cursor-1].Raw,token);
                    var after=change.RetainedDocument is { } doc ? ReadAppendReceiptValues(doc,token)
                        : ImmutableDictionary<string,LocalRewardReceipt>.Empty;
                    if (after.Count!=before.Keys.Count(k=>!removable.Contains(k)) ||
                        after.Any(p=>removable.Contains(p.Key) || !before.TryGetValue(p.Key,out var old)
                            || !LocalItemRules.SameReceipt(old,p.Value)))
                        throw new InvalidDataException("Receipt archive changed a retained record.");
                }
                RemovedPickup |= removable.Any(IsRetiredPickup);
                var batch=plan with { WindowOnly=true, SourceRowCount=rowsLeft,
                    ExpectedRetained=ImmutableDictionary<string,LocalRewardReceipt>.Empty };
                rowsLeft-=plan.Changes.Count(c=>c.RetainedDocument is null);
                return (true,batch);
            }
            // Preserve the original fragmentation-only optimisation if nothing was retired.
            if (firstPage) return await PrepareReceiptWindowAsync(db,id,seal,rowsLeft,token);
            return (true,null);
        }
    }

    private static async Task ApplySweepChangesAsync(MySqlConnection db,MySqlTransaction tx,
        PreparedReceiptCompaction plan,CancellationToken token)
    {
        // append_no identifies a physical block, not gameplay order (Revision).
        // Fill holes from the tail to avoid shifting the entire ledger under a
        // write lock. Every UPDATE/DELETE invalidates the prefix seal.
        using var batch=new LocalWriteBatch(db,tx);
        int last=plan.SourceRowCount;
        foreach (var change in plan.Changes.Reverse())
        {
            if (change.AppendNo<1 || change.AppendNo>last) throw new InvalidDataException("Invalid sweep block.");
            using var cmd=db.CreateCommand();
            cmd.Transaction=tx;
            cmd.Parameters.AddWithValue("@id",plan.CharacterId);
            cmd.Parameters.AddWithValue("@no",change.AppendNo);
            if (change.RetainedDocument is { } raw)
            {
                cmd.CommandText="UPDATE local_character_receipt_appends SET receipts_json=@raw WHERE character_id=@id AND append_no=@no";
                cmd.Parameters.Add("@raw",MySqlDbType.LongBlob).Value=raw;
                await batch.AddAsync(cmd,token);
                continue;
            }
            cmd.CommandText="DELETE FROM local_character_receipt_appends WHERE character_id=@id AND append_no=@no";
            await batch.AddAsync(cmd,token);
            if (last!=change.AppendNo)
            {
                cmd.CommandText="UPDATE local_character_receipt_appends SET append_no=@no WHERE character_id=@id AND append_no=@last";
                cmd.Parameters.AddWithValue("@last",last);
                await batch.AddAsync(cmd,token);
            }
            last--;
        }
        await batch.FlushAsync(token);
    }
}
