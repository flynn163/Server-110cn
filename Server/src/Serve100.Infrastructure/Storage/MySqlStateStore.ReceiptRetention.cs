using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private const int ReceiptRetentionMinimumAppends = 64;
    private const int FragmentMergeTargetBytes = 64 * 1024;
    private const int FragmentMergeReuseThresholdBytes = 48 * 1024;
    private const int FragmentMergeMinSavingsRows = 32;
    private static long ReceiptArchiveCutoff() => DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeSeconds();

    private sealed record ArchivedReceiptBlock(int AppendNo,byte[] Document);
    internal sealed record ReceiptBlockChange(int AppendNo,byte[]? RetainedDocument);
    internal sealed record PreparedReceiptArchiveChunk(int BlockCount,byte[] PayloadGzip,byte[] PayloadSha256);
    internal sealed record PreparedReceiptCompaction(
        long CharacterId,
        ImmutableArray<byte> ReceiptGeneration,
        int SourceRowCount,
        int RemovedKeyCount,
        ImmutableDictionary<string,LocalRewardReceipt> ExpectedRetained,
        IReadOnlyList<PreparedReceiptArchiveChunk> ArchiveChunks,
        IReadOnlyList<ReceiptBlockChange> Changes,
        int UnchangedPrefixCount,
        IReadOnlyList<byte[]>? RebuiltTailBlocks)
    {
        internal bool WindowOnly { get; init; }
    }

    private static readonly Regex RetiredReceiptReference=new(
        @"dungeon-(?:death|passive-death|pickup):[0-9a-fA-F]{32}:[0-9]+:[0-9]+:[0-9]+:[0-9]+",
        RegexOptions.CultureInvariant|RegexOptions.Compiled,TimeSpan.FromSeconds(2));

    // 无锁只读预规划：在进入写事务前完成全量读取、可回收筛选、碎片合并与 GZip 压缩，
    // 彻底避免在持有账号/角色行锁期间做耗时反序列化、压缩或无效空扫。
    // GenerationMatched=false 表示并发已改写该角色回执代际，调用方必须返回 null 放弃本次过气候选。
    internal async Task<(bool GenerationMatched,PreparedReceiptCompaction? Plan)> PrepareCompactRetiredReceiptHistoryAsync(
        MySqlConnection db,long characterId,ImmutableArray<byte> expectedGeneration,
        IEnumerable<string> activeQuestKeys,CancellationToken token,
        int minimumAppends=ReceiptRetentionMinimumAppends,bool mergeFragments=false,ReceiptSweep? sweep=null)
    {
        if(minimumAppends<0)throw new ArgumentOutOfRangeException(nameof(minimumAppends));
        if(sweep is { Started:true })
            return await sweep.NextAsync(db,characterId,expectedGeneration,token);
        int sourceRows;
        long sourceBytes;
        using(var precheck=db.CreateCommand())
        {
            precheck.CommandText=ReceiptDigestProjectionSql+";"+
                """
                SELECT COUNT(*), COALESCE(SUM(receipts_length),0) +
                    COALESCE((SELECT receipts_length FROM local_character_receipts WHERE character_id=@id),0)
                FROM local_character_receipt_appends WHERE character_id=@id
                """;
            precheck.Parameters.AddWithValue("@id",characterId);
            await using var preRows=await precheck.ExecuteReaderAsync(token);
            if(!await preRows.ReadAsync(token))return (false,null);
            var preGen=ReadReceiptToken(preRows,0);
            if(!expectedGeneration.IsDefaultOrEmpty&&!preGen.AsSpan().SequenceEqual(expectedGeneration.AsSpan()))
                return (false,null);
            if(!await preRows.NextResultAsync(token)||!await preRows.ReadAsync(token))
                return (false,null);
            sourceRows=preRows.GetInt32(0);
            if(sourceRows<minimumAppends)return (true,null);
            sourceBytes=preRows.GetInt64(1);
        }
        if(RequiresReceiptWindow(sourceRows,sourceBytes))
        {
            if(!mergeFragments || expectedGeneration.IsDefaultOrEmpty)return (true,null);
            if(sweep is not null)
                return await sweep.StartAsync(db,characterId,expectedGeneration,sourceRows,sourceBytes,activeQuestKeys,token);
            // A partial scan alone never proves the absence of cross-run references.
            return await PrepareReceiptWindowAsync(db,characterId,expectedGeneration,sourceRows,token);
        }

        // 单次网络往返拉取 base + appends + 前后 generation 校验（一致性快照读，不加任何行锁）
        using var query=db.CreateCommand();
        query.CommandText=ReceiptDigestProjectionSql+";"+
            "SELECT receipts_json FROM local_character_receipts WHERE character_id=@id;"+
            "SELECT append_no,receipts_json FROM local_character_receipt_appends WHERE character_id=@id ORDER BY append_no;"+
            ReceiptDigestProjectionSql;
        query.Parameters.AddWithValue("@id",characterId);
        await using var rows=await query.ExecuteReaderAsync(token);

        if(!await rows.ReadAsync(token))return (false,null);
        var generation=ReadReceiptToken(rows,0);
        if(!expectedGeneration.IsDefaultOrEmpty&&!generation.AsSpan().SequenceEqual(expectedGeneration.AsSpan()))
            return (false,null);

        if(!await rows.NextResultAsync(token)||!await rows.ReadAsync(token))return (false,null);
        byte[] baseDocument=rows.GetFieldValue<byte[]>(0);
        long bytesRead=baseDocument.Length;
        if(bytesRead>sourceBytes)return (false,null);
        var baseValues=ReadReceiptValues(baseDocument,token);
        var builder=baseValues.ToBuilder();

        if(!await rows.NextResultAsync(token))return (false,null);
        var rawBlocks=new List<(int AppendNo,byte[] Raw)>();
        int countRows=0;
        while(await rows.ReadAsync(token))
        {
            token.ThrowIfCancellationRequested();
            int appendNo=rows.GetInt32(0);
            if(appendNo!=checked(++countRows))throw new InvalidDataException("Receipt append sequence is incomplete.");
            byte[] raw=rows.GetFieldValue<byte[]>(1);
            if(countRows>sourceRows||(bytesRead+=raw.Length)>sourceBytes)return (false,null);
            var added=ReadAppendReceiptValues(raw,token);
            if(added.Count==0)throw new InvalidDataException("Receipt append is empty.");
            foreach(var pair in added)
                if(!builder.TryAdd(pair.Key,pair.Value))throw new InvalidDataException("Receipt append overwrites permanent history.");
            rawBlocks.Add((appendNo,raw));
        }

        if(!await rows.NextResultAsync(token)||!await rows.ReadAsync(token)
            ||!generation.AsSpan().SequenceEqual(rows.GetFieldValue<byte[]>(0)))
            return (false,null);

        if(countRows!=sourceRows||bytesRead!=sourceBytes)return (false,null);
        var values=builder.ToImmutable();
        var removable=SelectRetiredReceiptKeys(values,activeQuestKeys.Concat(baseValues.Keys),token);
        var plan=await BuildPreparedCompactionAsync(characterId,generation,values,rawBlocks,removable,mergeFragments,token);
        return (true,plan);
    }

    internal static async Task<PreparedReceiptCompaction?> BuildPreparedCompactionAsync(
        long characterId,
        ImmutableArray<byte> generation,
        ImmutableDictionary<string,LocalRewardReceipt> values,
        List<(int AppendNo,byte[] Raw)> rawBlocks,
        HashSet<string> removable,
        bool mergeFragments,
        CancellationToken token)
    {
        int countRows=rawBlocks.Count;
        var archived=new List<ArchivedReceiptBlock>();
        var removed=new HashSet<string>(StringComparer.Ordinal);
        var changes=new List<ReceiptBlockChange>();

        // 第一遍扫描所有块，记录哪些块包含待删键；在非合并模式下同步产出精确的块级更改。
        int unchangedPrefix=0;
        bool prefixOpen=mergeFragments;
        var tailBlocksForMerge=mergeFragments?new List<(int AppendNo,byte[] Raw,bool HasDiscarded)>():null;

        for(int i=0;i<countRows;i++)
        {
            token.ThrowIfCancellationRequested();
            var (appendNo,raw)=rawBlocks[i];
            int retained=0,discarded=0;
            bool needParse=removable.Count>0||!prefixOpen;
            if(prefixOpen&&removable.Count==0)
            {
                if(raw.Length>=FragmentMergeReuseThresholdBytes)
                {
                    unchangedPrefix++;
                    continue;
                }
                prefixOpen=false;
                tailBlocksForMerge!.Add((appendNo,raw,false));
                continue;
            }

            if(removable.Count>0)
            {
                using var parsed=JsonDocument.Parse(raw);
                foreach(var entry in parsed.RootElement.EnumerateObject())
                {
                    if(removable.Contains(entry.Name)){removed.Add(entry.Name);discarded++;}
                    else retained++;
                }
                if(discarded>0)
                {
                    archived.Add(new(appendNo,raw));
                    prefixOpen=false;
                    if(!mergeFragments)
                    {
                        byte[]? retainedDocument=null;
                        if(retained>0)
                        {
                            using var output=new MemoryStream();
                            using(var writer=new Utf8JsonWriter(output))
                            {
                                writer.WriteStartObject();
                                foreach(var entry in parsed.RootElement.EnumerateObject())
                                    if(!removable.Contains(entry.Name))entry.WriteTo(writer);
                                writer.WriteEndObject();
                            }
                            retainedDocument=output.ToArray();
                        }
                        changes.Add(new(appendNo,retainedDocument));
                    }
                    else
                    {
                        if(retained>0)tailBlocksForMerge!.Add((appendNo,raw,true));
                    }
                }
                else if(mergeFragments)
                {
                    if(prefixOpen&&raw.Length>=FragmentMergeReuseThresholdBytes)
                    {
                        unchangedPrefix++;
                    }
                    else
                    {
                        prefixOpen=false;
                        tailBlocksForMerge!.Add((appendNo,raw,false));
                    }
                }
            }
            else if(mergeFragments)
            {
                tailBlocksForMerge!.Add((appendNo,raw,false));
            }
        }

        List<byte[]>? rebuiltTail=null;
        if(mergeFragments)
        {
            rebuiltTail=BuildMergedTailBlocks(tailBlocksForMerge!,removable,token);
            int finalCount=unchangedPrefix+rebuiltTail.Count;
            int savedRows=countRows-finalCount;
            if(removed.Count==0&&savedRows<FragmentMergeMinSavingsRows)
                return null;
        }
        else if(removed.Count==0)
        {
            return null;
        }

        var archiveChunks=await CompressArchivedBlocksAsync(archived,mergeFragments?CompressionLevel.Fastest:CompressionLevel.Optimal,token);
        var expected=removed.Count==0?values:values.RemoveRange(removed);
        return new(characterId,generation,countRows,removed.Count,expected,archiveChunks,changes,unchangedPrefix,rebuiltTail);
    }

    private static List<byte[]> BuildMergedTailBlocks(
        List<(int AppendNo,byte[] Raw,bool HasDiscarded)> tailBlocks,
        HashSet<string> removable,
        CancellationToken token)
    {
        var result=new List<byte[]>();
        var buffer=new MemoryStream(FragmentMergeTargetBytes+4096);
        Utf8JsonWriter? writer=null;
        int entriesInChunk=0;

        void FlushChunk()
        {
            if(writer is null)return;
            writer.WriteEndObject();
            writer.Dispose();
            writer=null;
            if(entriesInChunk>0)
                result.Add(buffer.ToArray());
            buffer.SetLength(0);
            entriesInChunk=0;
        }

        try
        {
            foreach(var (_,raw,hasDiscarded) in tailBlocks)
            {
                token.ThrowIfCancellationRequested();
                // 单块已达目标大小且不含待删项时直接复用原字节，避免重复解析与拷贝
                if(!hasDiscarded&&raw.Length>=FragmentMergeTargetBytes)
                {
                    FlushChunk();
                    result.Add(raw);
                    continue;
                }
                using var parsed=JsonDocument.Parse(raw);
                foreach(var entry in parsed.RootElement.EnumerateObject())
                {
                    if(hasDiscarded&&removable.Contains(entry.Name))
                        continue;
                    if(writer is null)
                    {
                        writer=new Utf8JsonWriter(buffer);
                        writer.WriteStartObject();
                    }
                    entry.WriteTo(writer);
                    entriesInChunk++;
                    writer.Flush();
                    if(buffer.Length>=FragmentMergeTargetBytes)
                        FlushChunk();
                }
            }
            FlushChunk();
        }
        finally
        {
            writer?.Dispose();
            buffer.Dispose();
        }
        return result;
    }

    private static async Task<List<PreparedReceiptArchiveChunk>> CompressArchivedBlocksAsync(
        List<ArchivedReceiptBlock> archived,CompressionLevel level,CancellationToken token)
    {
        var chunks=new List<PreparedReceiptArchiveChunk>();
        int at=0;
        while(at<archived.Count)
        {
            var batch=new List<ArchivedReceiptBlock>();
            int bytes=0;
            do
            {
                var block=archived[at++];
                batch.Add(block);
                bytes=checked(bytes+block.Document.Length);
            }while(at<archived.Count&&bytes<1024*1024);
            using var body=new MemoryStream();
            using(var gzip=new GZipStream(body,level,leaveOpen:true))
                await JsonSerializer.SerializeAsync(gzip,batch,cancellationToken:token);
            byte[] payload=body.ToArray();
            chunks.Add(new(batch.Count,payload,SHA256.HashData(payload)));
        }
        return chunks;
    }

    internal async Task<int> ApplyPreparedReceiptCompactionAsync(
        MySqlConnection db,MySqlTransaction tx,PreparedReceiptCompaction plan,
        CancellationToken token,bool verifyArchiveReadback=true,bool verifyFullRoundTrip=true)
    {
        if(plan.WindowOnly && verifyFullRoundTrip)
            throw new InvalidOperationException("Cannot compare a partial receipt window to the entire ledger.");
        if(plan.ArchiveChunks.Count>0)
        {
            long nextArchive=0;
            using(var high=db.CreateCommand())
            {
                high.Transaction=tx;
                high.CommandText="SELECT COALESCE(MAX(archive_no),0) FROM local_character_receipt_archives WHERE character_id=@id";
                high.Parameters.AddWithValue("@id",plan.CharacterId);
                nextArchive=Convert.ToInt64(await high.ExecuteScalarAsync(token));
            }
            long nowSec=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach(var chunk in plan.ArchiveChunks)
            {
                long archiveNo=checked(++nextArchive);
                using var insert=db.CreateCommand();
                insert.Transaction=tx;
                insert.CommandText="INSERT INTO local_character_receipt_archives(character_id,archive_no,created_at,block_count,payload_sha256,payload_gzip) VALUES(@id,@no,@created,@count,@digest,@payload)";
                insert.Parameters.AddWithValue("@id",plan.CharacterId);
                insert.Parameters.AddWithValue("@no",archiveNo);
                insert.Parameters.AddWithValue("@created",nowSec);
                insert.Parameters.AddWithValue("@count",chunk.BlockCount);
                insert.Parameters.Add("@digest",MySqlDbType.Binary).Value=chunk.PayloadSha256;
                insert.Parameters.Add("@payload",MySqlDbType.LongBlob).Value=chunk.PayloadGzip;
                if(await insert.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();

                if(verifyArchiveReadback)
                {
                    using var verify=db.CreateCommand();
                    verify.Transaction=tx;
                    verify.CommandText="SELECT payload_gzip,payload_sha256,block_count FROM local_character_receipt_archives WHERE character_id=@id AND archive_no=@no FOR UPDATE";
                    verify.Parameters.AddWithValue("@id",plan.CharacterId);
                    verify.Parameters.AddWithValue("@no",archiveNo);
                    await using var stored=await verify.ExecuteReaderAsync(token);
                    if(!await stored.ReadAsync(token)||!chunk.PayloadGzip.AsSpan().SequenceEqual(stored.GetFieldValue<byte[]>(0))
                        ||!chunk.PayloadSha256.AsSpan().SequenceEqual(stored.GetFieldValue<byte[]>(1))||stored.GetInt32(2)!=chunk.BlockCount)
                        throw new InvalidDataException("Receipt archive differs from its original source blocks.");
                }
            }
        }

        if(plan.WindowOnly && plan.Changes.Count>0)
            await ApplySweepChangesAsync(db,tx,plan,token);
        else if(plan.RebuiltTailBlocks is { } rebuiltTail)
        {
            await ApplyRebuiltReceiptTailAsync(db,tx,plan.CharacterId,plan.UnchangedPrefixCount,rebuiltTail,plan.SourceRowCount,token);
        }
        else if(plan.Changes.Count>0)
        {
            await ApplyReceiptBlockChangesAsync(db,tx,plan.CharacterId,plan.Changes,plan.SourceRowCount,token);
        }

        if(verifyFullRoundTrip)
        {
            var (actual,_)=await ReadReceiptJsonAsync(db,tx,plan.CharacterId,token,fingerprintCache:false);
            if(actual.Count!=plan.ExpectedRetained.Count||plan.ExpectedRetained.Any(pair=>!actual.TryGetValue(pair.Key,out var got)
                ||!LocalItemRules.SameReceipt(pair.Value,got)))
                throw new InvalidDataException("Retained receipt history did not round-trip.");
        }
        return plan.RemovedKeyCount;
    }

    private static async Task ApplyRebuiltReceiptTailAsync(
        MySqlConnection db,MySqlTransaction tx,long characterId,
        int unchangedPrefixCount,IReadOnlyList<byte[]> rebuiltTailBlocks,int sourceRowCount,CancellationToken token)
    {
        using var batch=new LocalWriteBatch(db,tx);
        int finalCount=checked(unchangedPrefixCount+rebuiltTailBlocks.Count);
        for(int i=0;i<rebuiltTailBlocks.Count;i++)
        {
            int appendNo=checked(unchangedPrefixCount+i+1);
            using var cmd=new MySqlCommand(
                "UPDATE local_character_receipt_appends SET receipts_json=@json WHERE character_id=@id AND append_no=@no",
                db,tx);
            cmd.Parameters.AddWithValue("@id",characterId);
            cmd.Parameters.AddWithValue("@no",appendNo);
            cmd.Parameters.Add("@json",MySqlDbType.LongBlob).Value=rebuiltTailBlocks[i];
            await batch.AddAsync(cmd,token);
        }
        if(finalCount<sourceRowCount)
        {
            using var del=new MySqlCommand(
                "DELETE FROM local_character_receipt_appends WHERE character_id=@id AND append_no>@finalCount",
                db,tx);
            del.Parameters.AddWithValue("@id",characterId);
            del.Parameters.AddWithValue("@finalCount",finalCount);
            await batch.AddAsync(del,token,sourceRowCount-finalCount);
        }
        await batch.FlushAsync(token);
    }

    private static async Task ExpireReceiptArchivesAsync(MySqlConnection db,MySqlTransaction tx,long characterId,CancellationToken token)
    {
        using var expiry=db.CreateCommand();
        expiry.Transaction=tx;
        // Any remaining expired chunks put this character back on the next scheduled pass.
        expiry.CommandText="DELETE FROM local_character_receipt_archives WHERE character_id=@id AND created_at<@cutoff ORDER BY archive_no LIMIT 16";
        expiry.Parameters.AddWithValue("@id",characterId);
        expiry.Parameters.AddWithValue("@cutoff",ReceiptArchiveCutoff());
        await expiry.ExecuteNonQueryAsync(token);
    }

    // The run itself is not restored after login. Only receipts still used by
    // cross-run rules remain on the character's hot read path.
    internal async Task<int> CompactRetiredReceiptHistoryAsync(MySqlConnection db,MySqlTransaction tx,long characterId,
        IEnumerable<string> activeQuestKeys,CancellationToken token,int minimumAppends=ReceiptRetentionMinimumAppends)
    {
        if(minimumAppends<0)throw new ArgumentOutOfRangeException(nameof(minimumAppends));
        await ExpireReceiptArchivesAsync(db,tx,characterId,token);
        using(var count=db.CreateCommand())
        {
            count.Transaction=tx;
            count.CommandText="SELECT COUNT(*) FROM local_character_receipt_appends WHERE character_id=@id";
            count.Parameters.AddWithValue("@id",characterId);
            if(Convert.ToInt64(await count.ExecuteScalarAsync(token))<minimumAppends)return 0;
        }
        var generation=await ReadReceiptGenerationAsync(db,tx,characterId,true,token);
        var (values,_)=await ReadReceiptJsonAsync(db,tx,characterId,token);
        var removable=SelectRetiredReceiptKeys(values,activeQuestKeys,token);
        if(removable.Count==0)return 0;

        var rawBlocks=new List<(int AppendNo,byte[] Raw)>();
        int countRows=0;
        using(var source=db.CreateCommand())
        {
            source.Transaction=tx;
            source.CommandText="SELECT append_no,receipts_json FROM local_character_receipt_appends WHERE character_id=@id ORDER BY append_no FOR UPDATE";
            source.Parameters.AddWithValue("@id",characterId);
            await using var rows=await source.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
            {
                token.ThrowIfCancellationRequested();
                int appendNo=rows.GetInt32(0);
                if(appendNo!=checked(++countRows))throw new InvalidDataException("Receipt append sequence changed before retention.");
                rawBlocks.Add((appendNo,rows.GetFieldValue<byte[]>(1)));
            }
        }
        var plan=await BuildPreparedCompactionAsync(characterId,generation,values,rawBlocks,removable,mergeFragments:false,token);
        if(plan is null)return 0;
        return await ApplyPreparedReceiptCompactionAsync(db,tx,plan,token,
            verifyArchiveReadback:!_fastRuntimePath,verifyFullRoundTrip:!_fastRuntimePath);
    }

    private static async Task ApplyReceiptBlockChangesAsync(MySqlConnection db,MySqlTransaction tx,long characterId,
        IReadOnlyList<ReceiptBlockChange> changes,int countRows,CancellationToken token)
    {
        using var batch=new LocalWriteBatch(db,tx);
        int deleted=0,previous=0;
        async Task WriteRangeAsync(string sql,int first,int last)
        {
            using var command=new MySqlCommand(sql,db,tx);
            command.Parameters.AddWithValue("@id",characterId);
            command.Parameters.AddWithValue("@first",first);
            command.Parameters.AddWithValue("@last",last);
            command.Parameters.AddWithValue("@deleted",deleted);
            await batch.AddAsync(command,token,last-first+1);
        }
        // Lower primary keys are free after the preceding deletes/moves. Ascending
        // update order also avoids collisions within an overlapping moved range.
        Task MoveThroughAsync(int last)=>deleted==0||last<=previous?Task.CompletedTask:WriteRangeAsync(
            "UPDATE local_character_receipt_appends SET append_no=append_no-@deleted WHERE character_id=@id AND append_no BETWEEN @first AND @last ORDER BY append_no ASC",
            previous+1,last);
        for(int i=0;i<changes.Count;i++)
        {
            var change=changes[i];
            int first=change.AppendNo;
            await MoveThroughAsync(first-1);
            previous=first;
            if(change.RetainedDocument is { } document)
            {
                using var command=new MySqlCommand(
                    "UPDATE local_character_receipt_appends SET receipts_json=@json,append_no=@target WHERE character_id=@id AND append_no=@source",db,tx);
                command.Parameters.AddWithValue("@id",characterId);
                command.Parameters.AddWithValue("@source",first);
                command.Parameters.AddWithValue("@target",first-deleted);
                command.Parameters.Add("@json",MySqlDbType.LongBlob).Value=document;
                await batch.AddAsync(command,token);
            }
            else
            {
                while(i+1<changes.Count&&changes[i+1].RetainedDocument is null&&changes[i+1].AppendNo-1==previous)
                    previous=changes[++i].AppendNo;
                await WriteRangeAsync("DELETE FROM local_character_receipt_appends WHERE character_id=@id AND append_no BETWEEN @first AND @last",
                    first,previous);
                deleted+=previous-first+1;
            }
        }
        await MoveThroughAsync(countRows);
        await batch.FlushAsync(token);
    }

    internal static HashSet<string> SelectRetiredReceiptKeys(ImmutableDictionary<string,LocalRewardReceipt> values,
        IEnumerable<string> activeQuestKeys,CancellationToken token)
    {
        var candidates=new HashSet<string>(StringComparer.Ordinal);
        foreach(var pair in values)
        {
            token.ThrowIfCancellationRequested();
            if(IsRetirableCombat(pair.Key,pair.Value))candidates.Add(pair.Key);
        }
        var protectedKeys=new HashSet<string>(activeQuestKeys,StringComparer.Ordinal);
        // Town story validation reconstructs prerequisite keys from actor IDs.
        // CleanupBossActor only references its single boss actor; do not pin every unrelated trash monster in the room.
        var protectedRooms=new HashSet<string>(StringComparer.Ordinal);
        foreach(var pair in values)
        {
            token.ThrowIfCancellationRequested();
            if(candidates.Contains(pair.Key)||!HasRunKey(pair.Key,"dungeon-death:"))continue;
            ProtectStoryPrerequisites(pair.Key,pair.Value,room=>protectedRooms.Add(room),key=>protectedKeys.Add(key));
        }
        foreach(string key in candidates)
            if(key.StartsWith("dungeon-death:",StringComparison.Ordinal)
                &&protectedRooms.Contains(key[..(key.LastIndexOf(':')+1)]))protectedKeys.Add(key);
        var pending=new Queue<string>(values.Keys.Where(key=>!candidates.Contains(key)).Concat(protectedKeys));
        var visited=new HashSet<string>(StringComparer.Ordinal);
        while(pending.TryDequeue(out var key))
        {
            token.ThrowIfCancellationRequested();
            if(!visited.Add(key)||!values.TryGetValue(key,out var receipt))continue;
            foreach(Match match in RetiredReceiptReference.Matches(receipt.Input))
                if(protectedKeys.Add(match.Value))pending.Enqueue(match.Value);
            foreach(Match match in RetiredReceiptReference.Matches(receipt.Result))
                if(protectedKeys.Add(match.Value))pending.Enqueue(match.Value);
        }
        candidates.ExceptWith(protectedKeys);
        return candidates;
    }

    private static void ProtectStoryPrerequisites(string key,LocalRewardReceipt receipt,
        Action<string> protectRoomKey,Action<string> protectKey)
    {
        bool protectRoom=false;
        int? cleanupBossActor=null;
        try
        {
            using var document=JsonDocument.Parse(receipt.Input);
            var source=document.RootElement;
            if(source.ValueKind!=JsonValueKind.Object
                ||source.TryGetProperty("ScriptTerminal",out var terminal)&&terminal.ValueKind!=JsonValueKind.Null)
            {
                protectRoom=true;
            }
            else if(source.TryGetProperty("CleanupBossActor",out var boss)&&boss.ValueKind!=JsonValueKind.Null)
            {
                if(boss.ValueKind!=JsonValueKind.Number||!boss.TryGetInt32(out var actor)||actor<0)
                    protectRoom=true;
                else if(actor!=0)
                    cleanupBossActor=actor;
            }
        }
        catch(JsonException){protectRoom=true;}
        string roomPrefix=key[..(key.LastIndexOf(':')+1)];
        if(protectRoom)protectRoomKey(roomPrefix);
        else if(cleanupBossActor is int bossActor)protectKey(roomPrefix+bossActor);
    }

    private static bool HasRunKey(string key,string prefix)
    {
        if(!key.StartsWith(prefix,StringComparison.Ordinal))return false;
        int begin=prefix.Length;
        return key.Length>begin+32&&key[begin+32]==':'
            &&Guid.TryParseExact(key.Substring(begin,32),"N",out var run)&&run!=Guid.Empty;
    }
    private static bool IsRetiredPickup(string key)=>HasRunKey(key,"dungeon-pickup:");

    private static bool IsRetirableCombat(string key,LocalRewardReceipt receipt)
    {
        var match=RetiredReceiptReference.Match(key);
        if(!match.Success || match.Index!=0 || match.Length!=key.Length)return false;
        if(!IsRetiredPickup(key))return IsOrdinaryRetiredDeath(key,receipt) || IsRetiredStone(key,receipt);
        if(!receipt.SpecialGrants.IsDefaultOrEmpty)return false;
        // Preserve the legacy opaque pickup format. Structured inputs must use
        // a known version and must belong to the run named by the key.
        if(!receipt.Input.AsSpan().TrimStart().StartsWith("{"))return true;
        try
        {
            using var doc=JsonDocument.Parse(receipt.Input);
            var input=doc.RootElement;
            return input.TryGetProperty("Version",out var version) && version.ValueKind==JsonValueKind.String &&
                version.GetString() is LocalDungeonDropRules.PickupVersion or LocalDungeonDropRules.LegacyPickupVersion &&
                input.TryGetProperty("RunId",out var run) && run.ValueKind==JsonValueKind.String &&
                run.TryGetGuid(out var id) && key.StartsWith($"dungeon-pickup:{id:N}:",StringComparison.Ordinal);
        }
        catch(JsonException){return false;}
    }

    // Only the ordinary Grandine ground drops are qualified. In particular a
    // quest cage, a scripted terminal or a repeated object is never a stone.
    private static bool IsRetiredStone(string key,LocalRewardReceipt receipt)
    {
        if(!HasRunKey(key,"dungeon-passive-death:") || !receipt.Grants.IsEmpty ||
            !receipt.SpecialGrants.IsDefaultOrEmpty)return false;
        try
        {
            var input=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptInput>(receipt.Input);
            var result=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(receipt.Result);
            return input is { Source:LocalDungeonCombatRules.Source, Version:LocalDungeonCombatRules.GrandineGroundVersion,
                    Dungeon:104 or 7136 or 7137, Class:1, Opcode:39 } &&
                LocalDungeonCombatRules.IsGrandineStoneCode(input.Code) &&
                key==$"dungeon-passive-death:{input.RunId:N}:{input.MazeIndex}:{input.RoomX}:{input.RoomY}:{input.Code}" &&
                result is { ExperienceAward:0, QuestChanged:false, QuestDrop:null, ClearElapsedMilliseconds:null } &&
                result.Actor==input.Code && !result.Drops.IsDefault &&
                result.Drops.All(drop=>drop is not null && drop.DeathKey==key) &&
                JsonSerializer.Serialize(input)==receipt.Input && JsonSerializer.Serialize(result)==receipt.Result;
        }
        catch(JsonException){return false;}
    }

    private static readonly HashSet<string> DeathReceiptInputProperties=new(
        typeof(LocalDungeonDeathReceiptInput).GetProperties().Select(property=>property.Name),StringComparer.Ordinal);
    private static readonly HashSet<string> DeathReceiptResultProperties=new(
        typeof(LocalDungeonDeathReceiptResult).GetProperties().Select(property=>property.Name),StringComparer.Ordinal);

    private static bool IsOrdinaryRetiredDeath(string key,LocalRewardReceipt receipt)
    {
        if(!HasRunKey(key,"dungeon-death:")||!receipt.Grants.IsEmpty||!receipt.SpecialGrants.IsDefaultOrEmpty)
            return false;
        try
        {
            using var input=JsonDocument.Parse(receipt.Input);
            using var result=JsonDocument.Parse(receipt.Result);
            var source=input.RootElement;var outcome=result.RootElement;
            if(source.ValueKind!=JsonValueKind.Object||outcome.ValueKind!=JsonValueKind.Object
                ||!source.TryGetProperty("Source",out var eventSource)||eventSource.ValueKind!=JsonValueKind.String
                ||eventSource.GetString()!=LocalDungeonCombatRules.Source
                ||!source.TryGetProperty("Version",out var version)||version.ValueKind!=JsonValueKind.String
                ||version.GetString()!=LocalDungeonCombatRules.Version
                ||source.EnumerateObject().Any(field=>!DeathReceiptInputProperties.Contains(field.Name))
                ||outcome.EnumerateObject().Any(field=>!DeathReceiptResultProperties.Contains(field.Name))
                ||!outcome.TryGetProperty("RoomCleared",out var room)||room.ValueKind!=JsonValueKind.False
                ||!outcome.TryGetProperty("DungeonCleared",out var dungeon)||dungeon.ValueKind!=JsonValueKind.False)
                return false;
            if(outcome.TryGetProperty("FirstHunt",out var first)&&first.ValueKind!=JsonValueKind.Null)
            {
                if(first.ValueKind!=JsonValueKind.Object
                    ||!first.TryGetProperty("Kind",out var kind)||kind.ValueKind!=JsonValueKind.Number||kind.GetInt32()!=0)
                    return false;
            }
            foreach(string field in new[]{"OculusBossPolicy","QuestDrop","WatcherGauge","WeiyangStaticChest","ApcIndependentPolicy"})
                if(outcome.TryGetProperty(field,out var value)&&value.ValueKind!=JsonValueKind.Null)return false;
            foreach(string field in new[]{"ScriptTerminal","SummonedActor","EvildomParty","StormCleanup","WeiyangAltar"})
                if(source.TryGetProperty(field,out var value)&&value.ValueKind!=JsonValueKind.Null)return false;
            foreach(string field in new[]{"CleanupBossActor","CompanionActor","AiScriptIndex"})
                if(source.TryGetProperty(field,out var value)&&value.ValueKind!=JsonValueKind.Null&&(value.ValueKind!=JsonValueKind.Number||value.GetInt32()!=0))return false;
            if(source.TryGetProperty("Dummy",out var dummy)&&dummy.ValueKind!=JsonValueKind.False)return false;
            return true;
        }
        catch(Exception error) when(error is JsonException or FormatException or OverflowException){return false;}
    }
}
