using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed record OfflineReceiptCandidate(long CharacterId, string Account, long CharacterRevision,
    string ReceiptGeneration, bool ExpiryDue);

internal sealed partial class MySqlStateStore
{
    private const int DeselectedReceiptMinimumAppends = 256;
    internal bool SupportsDeselectedReceiptArchive => _fastRuntimePath;

    // Login claims last until the prepared transaction has the account row lock.
    // A worker may start only when there are no claims for that account.
    private readonly object _receiptPriorityGate = new();
    private readonly Dictionary<string, int> _receiptLoginClaims = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CancellationTokenSource> _receiptWorkers = new(StringComparer.Ordinal);

    private async ValueTask<IPreparedLocalEntryWrite> PreparePriorityLoginAsync(Guid owner, string account, CancellationToken token)
    {
        Task cancellation;
        lock (_receiptPriorityGate)
        {
            _receiptLoginClaims.TryGetValue(account, out int pending);
            _receiptLoginClaims[account] = pending + 1;
            cancellation = _receiptWorkers.TryGetValue(account, out var worker) ? worker.CancelAsync() : Task.CompletedTask;
        }
        try
        {
            await cancellation;
            return await PrepareLoginWriteAsync(owner, account, token);
        }
        finally
        {
            lock (_receiptPriorityGate)
            {
                if (_receiptLoginClaims[account] == 1) _receiptLoginClaims.Remove(account);
                else _receiptLoginClaims[account]--;
            }
        }
    }

    internal async Task<IReadOnlyList<OfflineReceiptCandidate>> ReadOfflineReceiptCandidatesAsync(
        long afterCharacterId, int limit, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(afterCharacterId);
        if (limit is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(limit));
        await using var db = await _factory.OpenAsync(token);
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT c.id,c.account,c.revision,HEX(g.receipt_generation),
                EXISTS(SELECT 1 FROM local_character_receipt_archives h
                    WHERE h.character_id=c.id AND h.created_at<@cutoff) AS expiry_due,
                EXISTS(SELECT 1 FROM local_character_receipt_appends b
                    WHERE b.character_id=c.id AND b.append_no>=@minimum) AS has_history
            FROM local_entry_characters c JOIN local_entry_accounts a ON a.account=c.account
            JOIN local_character_receipt_generations g ON g.character_id=c.id
            WHERE c.id>@after AND a.phase=@exited AND a.owner IS NULL AND a.selected_id IS NULL
            HAVING expiry_due OR has_history
            ORDER BY c.id LIMIT @limit
            """;
        cmd.Parameters.AddWithValue("@cutoff", ReceiptArchiveCutoff());
        cmd.Parameters.AddWithValue("@minimum", ReceiptRetentionMinimumAppends);
        cmd.Parameters.AddWithValue("@after", afterCharacterId);
        cmd.Parameters.AddWithValue("@limit", limit);
        cmd.Parameters.AddWithValue("@exited", (int)LocalEntryPhase.Exited);
        using var reader = await cmd.ExecuteReaderAsync(token);
        var candidates = new List<OfflineReceiptCandidate>(limit);
        while (await reader.ReadAsync(token))
            candidates.Add(new(reader.GetInt64(0), ReadLocalUtf8(reader, 1), reader.GetInt64(2),
                reader.GetString(3), reader.GetBoolean(4)));
        return candidates;
    }

    internal async Task<OfflineReceiptCandidate?> TryArchiveOfflineReceiptsAsync(
        OfflineReceiptCandidate candidate, CancellationToken token, Func<bool>? busy = null)
    {
        token.ThrowIfCancellationRequested();
        using var worker = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (_receiptPriorityGate)
        {
            if (_receiptLoginClaims.ContainsKey(candidate.Account) || !_receiptWorkers.TryAdd(candidate.Account, worker))
                return null;
        }
        try
        {
            return await ArchiveBatchesAsync(candidate, false, busy, worker.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && worker.IsCancellationRequested)
        {
            return null;
        }
        catch (MySqlException) when (!token.IsCancellationRequested && worker.IsCancellationRequested)
        {
            // The connector can report an interrupted statement when a login wins the race.
            return null;
        }
        finally
        {
            lock (_receiptPriorityGate) _receiptWorkers.Remove(candidate.Account);
        }
    }

    private async Task<OfflineReceiptCandidate?> ArchiveBatchesAsync(
        OfflineReceiptCandidate candidate, bool deselected, Func<bool>? busy, CancellationToken token)
    {
        // Dropping a pickup can release its source death. Rebuild the reference
        // set once after that pass, so no committed intermediate state dangles.
        for (int pass=0; pass<2; pass++)
        {
            var sweep=new ReceiptSweep(busy);
            do
            {
                token.ThrowIfCancellationRequested();
                if (busy?.Invoke()==true) return null;
                var result=deselected
                    ? await ArchiveDeselectedCharacterAsync(candidate,sweep,token)
                    : await ArchiveOfflineCharacterAsync(candidate,sweep,token);
                if (result is null) return null;
                candidate=result;
                if (sweep.More) await Task.Delay(25,token);
            } while (sweep.More);
            if (!sweep.RemovedPickup) break;
        }
        return candidate;
    }

    private async Task<OfflineReceiptCandidate?> ArchiveOfflineCharacterAsync(
        OfflineReceiptCandidate candidate, ReceiptSweep sweep, CancellationToken token)
    {
        var preflight = await PreflightOfflineCompactionAsync(candidate, deselected: false, ReceiptRetentionMinimumAppends, sweep, token);
        if (!preflight.Valid || sweep.Paused) return null;
        if (preflight.Plan is null && !candidate.ExpiryDue) return candidate;
        var precomputed = preflight.Plan;

        using var write = await _lease.BeginWriteAsync(token, operation: $"ArchiveOffline:char={candidate.CharacterId}");
        using var cmd = LocalCommand(write, """
            SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner IS NULL
              AND phase=@exited AND selected_id IS NULL FOR UPDATE SKIP LOCKED
            """);
        cmd.Parameters.AddWithValue("@account", candidate.Account);
        cmd.Parameters.AddWithValue("@exited", (int)LocalEntryPhase.Exited);
        cmd.Parameters.AddWithValue("@id", candidate.CharacterId);
        cmd.Parameters.AddWithValue("@revision", candidate.CharacterRevision);
        cmd.Parameters.AddWithValue("@generation", candidate.ReceiptGeneration);
        if (await cmd.ExecuteScalarAsync(token) is null) return null;

        cmd.CommandText = """
            SELECT 1 FROM local_entry_characters WHERE id=@id AND account=@account
              AND revision=@revision FOR SHARE SKIP LOCKED
            """;
        if (await cmd.ExecuteScalarAsync(token) is null) return null;
        cmd.CommandText = """
            SELECT 1 FROM local_character_receipt_generations WHERE character_id=@id
              AND receipt_generation=UNHEX(@generation) FOR UPDATE SKIP LOCKED
            """;
        if (await cmd.ExecuteScalarAsync(token) is null) return null;

        if (candidate.ExpiryDue)
            await ExpireReceiptArchivesAsync(write.Connection, write.Transaction, candidate.CharacterId, token);
        if (precomputed is not null)
        {
            await ApplyPreparedReceiptCompactionAsync(write.Connection, write.Transaction, precomputed, token,
                verifyArchiveReadback: true, verifyFullRoundTrip: !_fastRuntimePath);
        }
        var generation = await ReadReceiptGenerationAsync(write.Connection, write.Transaction, candidate.CharacterId, false, token);
        write.Commit();
        _receiptJson.Remove(candidate.CharacterId);
        if (candidate.CharacterId is > 0 and <= ushort.MaxValue)
            InvalidateCommittedSnapshot(candidate.Account, (ushort)candidate.CharacterId);
        return candidate with { ReceiptGeneration = Convert.ToHexString(generation.AsSpan()), ExpiryDue = false };
    }

    private async Task<(bool Valid, PreparedReceiptCompaction? Plan)> PreflightOfflineCompactionAsync(
        OfflineReceiptCandidate candidate, bool deselected, int minimumAppends, ReceiptSweep sweep, CancellationToken token)
    {
        await using var db = await _factory.OpenAsync(token);
        using var cmd = db.CreateCommand();
        cmd.CommandText = deselected
            ? """
              SELECT c.gameplay_json FROM local_entry_characters c
              JOIN local_entry_accounts a ON a.account=c.account
              WHERE c.id=@id AND c.account=@account AND c.revision=@revision
                AND a.owner IS NOT NULL AND (a.selected_id IS NULL OR a.selected_id<>@id)
              """
            : """
              SELECT c.gameplay_json FROM local_entry_characters c
              JOIN local_entry_accounts a ON a.account=c.account
              WHERE c.id=@id AND c.account=@account AND c.revision=@revision
                AND a.owner IS NULL AND a.phase=@exited AND a.selected_id IS NULL
              """;
        cmd.Parameters.AddWithValue("@id", candidate.CharacterId);
        cmd.Parameters.AddWithValue("@account", candidate.Account);
        cmd.Parameters.AddWithValue("@revision", candidate.CharacterRevision);
        if (!deselected)
            cmd.Parameters.AddWithValue("@exited", (int)LocalEntryPhase.Exited);
        if (await cmd.ExecuteScalarAsync(token) is not byte[] json)
            return (false, null);

        var expectedGen = System.Collections.Immutable.ImmutableArray.Create(Convert.FromHexString(candidate.ReceiptGeneration));
        var gameplay = ReadGameplayJson(StrictUtf8.GetString(json), restoreWeapons: false);
        var (matched, plan) = await PrepareCompactRetiredReceiptHistoryAsync(
            db,
            candidate.CharacterId,
            expectedGen,
            gameplay.Quests.Active.Values.SelectMany(quest => quest.Receipts),
            token,
            minimumAppends: minimumAppends,
            mergeFragments: _fastRuntimePath, sweep: sweep);
        return (matched, plan);
    }

    internal async Task<IReadOnlyList<OfflineReceiptCandidate>> ReadDeselectedReceiptCandidatesAsync(
        long afterCharacterId, int limit, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(afterCharacterId);
        if (limit is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(limit));
        await using var db = await _factory.OpenAsync(token);
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT c.id,c.account,c.revision,HEX(g.receipt_generation),
                EXISTS(SELECT 1 FROM local_character_receipt_archives h
                    WHERE h.character_id=c.id AND h.created_at<@cutoff) AS expiry_due,
                EXISTS(SELECT 1 FROM local_character_receipt_appends b
                    WHERE b.character_id=c.id AND b.append_no>=@minimum) AS has_history
            FROM local_entry_characters c JOIN local_entry_accounts a ON a.account=c.account
            JOIN local_character_receipt_generations g ON g.character_id=c.id
            WHERE c.id>@after AND a.owner IS NOT NULL AND (a.selected_id IS NULL OR a.selected_id<>c.id)
            HAVING expiry_due OR has_history
            ORDER BY c.id LIMIT @limit
            """;
        cmd.Parameters.AddWithValue("@cutoff", ReceiptArchiveCutoff());
        cmd.Parameters.AddWithValue("@minimum", DeselectedReceiptMinimumAppends);
        cmd.Parameters.AddWithValue("@after", afterCharacterId);
        cmd.Parameters.AddWithValue("@limit", limit);
        using var reader = await cmd.ExecuteReaderAsync(token);
        var candidates = new List<OfflineReceiptCandidate>(limit);
        while (await reader.ReadAsync(token))
            candidates.Add(new(reader.GetInt64(0), ReadLocalUtf8(reader, 1), reader.GetInt64(2),
                reader.GetString(3), reader.GetBoolean(4)));
        return candidates;
    }

    internal async Task<OfflineReceiptCandidate?> TryArchiveDeselectedReceiptsAsync(
        OfflineReceiptCandidate candidate, CancellationToken token, Func<bool>? busy = null)
    {
        token.ThrowIfCancellationRequested();
        using var worker = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (_receiptPriorityGate)
        {
            if (_receiptLoginClaims.ContainsKey(candidate.Account) || !_receiptWorkers.TryAdd(candidate.Account, worker))
                return null;
        }
        try
        {
            return await ArchiveBatchesAsync(candidate, true, busy, worker.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && worker.IsCancellationRequested)
        {
            return null;
        }
        catch (MySqlException) when (!token.IsCancellationRequested && worker.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            lock (_receiptPriorityGate) _receiptWorkers.Remove(candidate.Account);
        }
    }

    private async Task<OfflineReceiptCandidate?> ArchiveDeselectedCharacterAsync(
        OfflineReceiptCandidate candidate, ReceiptSweep sweep, CancellationToken token)
    {
        var preflight = await PreflightOfflineCompactionAsync(candidate, deselected: true, DeselectedReceiptMinimumAppends, sweep, token);
        if (!preflight.Valid || sweep.Paused) return null;
        if (preflight.Plan is null && !candidate.ExpiryDue) return candidate;
        var precomputed = preflight.Plan;

        // Use ReadCommitted and never lock local_entry_accounts so an online player
        // actively playing a sibling character on the same account is never blocked.
        using var write = await _lease.BeginWriteAsync(token, IsolationLevel.ReadCommitted, operation: $"ArchiveDeselected:char={candidate.CharacterId}");
        using var cmd = LocalCommand(write, """
            SELECT 1 FROM local_entry_accounts WHERE account=@account
              AND (selected_id IS NULL OR selected_id<>@id)
            """);
        cmd.Parameters.AddWithValue("@account", candidate.Account);
        cmd.Parameters.AddWithValue("@id", candidate.CharacterId);
        cmd.Parameters.AddWithValue("@revision", candidate.CharacterRevision);
        cmd.Parameters.AddWithValue("@generation", candidate.ReceiptGeneration);
        if (await cmd.ExecuteScalarAsync(token) is null) return null;

        cmd.CommandText = """
            SELECT 1 FROM local_entry_characters WHERE id=@id AND account=@account
              AND revision=@revision FOR SHARE SKIP LOCKED
            """;
        if (await cmd.ExecuteScalarAsync(token) is null) return null;

        cmd.CommandText = """
            SELECT 1 FROM local_character_receipt_generations WHERE character_id=@id
              AND receipt_generation=UNHEX(@generation) FOR UPDATE SKIP LOCKED
            """;
        if (await cmd.ExecuteScalarAsync(token) is null) return null;

        if (candidate.ExpiryDue)
            await ExpireReceiptArchivesAsync(write.Connection, write.Transaction, candidate.CharacterId, token);
        if (precomputed is not null)
        {
            await ApplyPreparedReceiptCompactionAsync(write.Connection, write.Transaction, precomputed, token,
                verifyArchiveReadback: true, verifyFullRoundTrip: !_fastRuntimePath);
        }

        // Re-verify under ReadCommitted right before commit that the character was not selected concurrently.
        cmd.CommandText = """
            SELECT 1 FROM local_entry_accounts WHERE account=@account
              AND (selected_id IS NULL OR selected_id<>@id)
            """;
        if (await cmd.ExecuteScalarAsync(token) is null) return null;

        var generation = await ReadReceiptGenerationAsync(write.Connection, write.Transaction, candidate.CharacterId, false, token);
        write.Commit();
        _receiptJson.Remove(candidate.CharacterId);
        if (candidate.CharacterId is > 0 and <= ushort.MaxValue)
            InvalidateCommittedSnapshot(candidate.Account, (ushort)candidate.CharacterId);
        return candidate with { ReceiptGeneration = Convert.ToHexString(generation.AsSpan()), ExpiryDue = false };
    }
}
