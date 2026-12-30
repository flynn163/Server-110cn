using System.Security.Cryptography;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // 进程内有界已提交快照缓存（仅在 _fastRuntimePath 开启时启用）：
    // 绝不盲信内存，每次复用前均通过一条索引覆盖 SQL 校验数据库当前版本号、租约与回执/邮箱代际。
    private const int FastSnapshotEntryLimit = 32;

    private sealed record CommittedSnapshotMemo(
        string Account,
        ushort CharacterId,
        LocalAccountSnapshot AccountSnapshot,
        LocalAssetsSnapshot AssetsSnapshot,
        ReceiptJson? Receipts,
        string? MailVersion)
    {
        // Mutated only under _fastSnapshotGate. No persisted data is changed.
        internal long LastUsed { get; set; } = Environment.TickCount64;
    }

    private readonly object _fastSnapshotGate = new();
    private readonly Dictionary<(string Account, ushort CharacterId), LinkedListNode<CommittedSnapshotMemo>> _fastSnapshots = new();
    private readonly LinkedList<CommittedSnapshotMemo> _fastSnapshotLru = new();

    private const string FastSnapshotVersionSql = """
        SELECT a.owner,a.epoch,a.phase,a.selected_id,a.asset_revision,a.cera,
            c.revision,c.gold,c.coin,c.level,c.state,
            r.receipt_generation,mh.payload
        FROM local_entry_accounts a
        JOIN local_entry_characters c ON c.account=a.account AND c.id=@id
        JOIN local_character_receipt_generations r ON r.character_id=c.id
        LEFT JOIN local_character_mail_rows mh ON mh.character_id=c.id AND mh.kind=0 AND mh.entry_key=X''
        WHERE a.account=@account
        """;

    private const string FastSnapshotVersionLockReceiptSql = """
        SELECT a.owner,a.epoch,a.phase,a.selected_id,a.asset_revision,a.cera,
            c.revision,c.gold,c.coin,c.level,c.state,
            mh.payload
        FROM local_entry_accounts a
        JOIN local_entry_characters c ON c.account=a.account AND c.id=@id
        LEFT JOIN local_character_mail_rows mh ON mh.character_id=c.id AND mh.kind=0 AND mh.entry_key=X''
        WHERE a.account=@account;
        SELECT receipt_generation FROM local_character_receipt_generations WHERE character_id=@id FOR UPDATE
        """;

    private CommittedSnapshotMemo? GetCommittedSnapshot(string account, ushort characterId)
    {
        lock (_fastSnapshotGate)
        {
            if (!_fastSnapshots.TryGetValue((account, characterId), out var node))
                return null;
            node.Value.LastUsed = Environment.TickCount64;
            _fastSnapshotLru.Remove(node);
            _fastSnapshotLru.AddLast(node);
            return node.Value;
        }
    }

    internal void RememberCommittedSnapshot(LocalAccountSnapshot account, LocalAssetsSnapshot assets)
    {
        if (!_fastRuntimePath || account.Selected is not { } selected || !assets.Current(account))
            return;
        if (assets.ReceiptStoreSnapshot is not ReceiptJson receiptMemo
            || receiptMemo.CharacterId != selected.Id
            || !ReferenceEquals(receiptMemo.Values, assets.Receipts)
            || receiptMemo.Generation.Length != SHA256.HashSizeInBytes)
            return;

        string? mailVersion = _mailVersions.TryGetValue(selected.Gameplay.Mailbox, out var known)
            && known.Character == selected.Id
            ? known.Value
            : _characterMailVersions.TryGetValue(selected.Id, out var fallbackVersion)
                ? fallbackVersion
                : null;
        // LastMove 是会话内存重放标记，从未持久化到 MySQL；缓存等价于数据库已提交态，必须归一化为 null，
        // 否则 ReadAssetsAsync 快路径返回的 before.LastMove 会与事务内冷读 actual.LastMove(null) 分叉，
        // 触发 LocalCollectBoxRules.ValidatePlan 等严格校验误报 "Collection plan differs from its source or slot"。
        var persistedAssets = assets.LastMove is null ? assets : assets with { LastMove = null };
        var memo = new CommittedSnapshotMemo(account.Account, selected.Id, account, persistedAssets, receiptMemo, mailVersion);
        var key = (account.Account, selected.Id);
        lock (_fastSnapshotGate)
        {
            if (_fastSnapshots.Remove(key, out var existing))
                _fastSnapshotLru.Remove(existing);
            while (_fastSnapshotLru.Count >= FastSnapshotEntryLimit && _fastSnapshotLru.First is { } oldest)
            {
                _fastSnapshots.Remove((oldest.Value.Account, oldest.Value.CharacterId));
                _fastSnapshotLru.RemoveFirst();
            }
            _fastSnapshots[key] = _fastSnapshotLru.AddLast(memo);
        }
    }

    // These are optional, version-checked accelerators. Dropping them does not
    // invalidate the current session or discard any uncommitted operation.
    internal (int Snapshots, int ReceiptBytes) TrimIdleCaches(bool pressure)
    {
        var idle = TimeSpan.FromMinutes(pressure ? 2 : 10);
        int removed = 0;
        lock (_fastSnapshotGate)
        {
            long now = Environment.TickCount64;
            while (_fastSnapshotLru.First is { } oldest && now - oldest.Value.LastUsed >= idle.TotalMilliseconds)
            {
                _fastSnapshots.Remove((oldest.Value.Account, oldest.Value.CharacterId));
                _fastSnapshotLru.RemoveFirst();
                removed++;
            }
        }
        int released = _receiptJson.Trim(idle, pressure ? ReceiptJsonCacheLimit / 4 : ReceiptJsonCacheLimit);
        return (removed, released);
    }

    internal bool HasCommittedSnapshot(string account, ushort characterId)
        => GetCommittedSnapshot(account, characterId) is not null;

    internal LocalAssetsSnapshot? PeekCommittedSnapshotAssets(string account, ushort characterId)
        => GetCommittedSnapshot(account, characterId)?.AssetsSnapshot;

    internal void InvalidateCommittedSnapshot(string account, ushort characterId)
    {
        lock (_fastSnapshotGate)
        {
            if (_fastSnapshots.Remove((account, characterId), out var existing))
                _fastSnapshotLru.Remove(existing);
        }
    }

    private static async Task<bool> MatchesFastSnapshotVersionAsync(
        MySqlConnection db,
        MySqlTransaction? transaction,
        LocalAccountSnapshot expected,
        CommittedSnapshotMemo memo,
        CancellationToken token,
        bool lockReceiptGeneration = false)
    {
        if (expected.Selected is not { } selected || memo.Receipts is not { } receiptMemo)
            return false;
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = lockReceiptGeneration ? FastSnapshotVersionLockReceiptSql : FastSnapshotVersionSql;
        command.Parameters.AddWithValue("@account", expected.Account);
        command.Parameters.AddWithValue("@id", (long)selected.Id);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            return false;
        if (reader.IsDBNull(0) || reader.IsDBNull(3))
            return false;
        if (Guid.ParseExact(ReadLocalUtf8(reader, 0), "N") != expected.OwnerGuid
            || reader.GetInt64(1) != expected.Epoch
            || reader.GetInt32(2) != (int)expected.Phase
            || reader.GetInt64(3) != selected.Id
            || reader.GetInt64(4) != expected.AssetRevision
            || reader.GetInt64(5) != expected.Cera
            || reader.GetInt64(6) != selected.Revision
            || reader.GetInt64(7) != memo.AssetsSnapshot.Gold
            || reader.GetInt64(8) != memo.AssetsSnapshot.Coin
            || reader.GetInt64(9) != selected.Level
            || reader.GetInt64(10) != selected.State)
            return false;
        int mailOrdinal = lockReceiptGeneration ? 11 : 12;
        bool dbHasRowMail = !reader.IsDBNull(mailOrdinal);
        if (memo.MailVersion is null)
        {
            if (dbHasRowMail)
                return false;
        }
        else if (!dbHasRowMail || !string.Equals(ReadLocalUtf8(reader, mailOrdinal), memo.MailVersion, StringComparison.Ordinal))
        {
            return false;
        }
        byte[] dbReceiptGen;
        if (lockReceiptGeneration)
        {
            if (await reader.ReadAsync(token))
                return false;
            if (!await reader.NextResultAsync(token) || !await reader.ReadAsync(token))
                return false;
            dbReceiptGen = reader.GetFieldValue<byte[]>(0);
            if (await reader.ReadAsync(token))
                return false;
        }
        else
        {
            dbReceiptGen = reader.GetFieldValue<byte[]>(11);
            if (await reader.ReadAsync(token))
                return false;
        }
        return dbReceiptGen.Length == SHA256.HashSizeInBytes
            && dbReceiptGen.AsSpan().SequenceEqual(receiptMemo.Generation.AsSpan());
    }

    private async Task<LocalAssetsSnapshot?> TryReadFastAssetsAsync(
        MySqlConnection db,
        LocalAccountSnapshot expected,
        CancellationToken token)
    {
        if (!_fastRuntimePath || expected.Selected is not { } selected)
            return null;
        var memo = GetCommittedSnapshot(expected.Account, selected.Id);
        if (memo is null
            || !memo.AssetsSnapshot.Current(expected)
            || memo.AssetsSnapshot.AccountRevision != expected.AssetRevision
            || memo.AccountSnapshot.Selected is not { } cachedSelected
            || cachedSelected.Revision != selected.Revision
            || cachedSelected.Weapon != selected.Weapon)
            return null;
        if (!await MatchesFastSnapshotVersionAsync(db, null, expected, memo, token))
        {
            InvalidateCommittedSnapshot(expected.Account, selected.Id);
            return null;
        }
        return memo.AssetsSnapshot;
    }

    private async Task<(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, ReceiptJson? Receipts)?> TryReuseLockedSnapshotAsync(
        MySqlConnection db,
        MySqlTransaction transaction,
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,
        CancellationToken token)
    {
        if (!_fastRuntimePath || expected.Selected is not { } selected)
            return null;
        var memo = GetCommittedSnapshot(expected.Account, selected.Id);
        if (memo is null
            || !memo.AssetsSnapshot.Current(expected)
            || memo.AssetsSnapshot.AccountRevision != expected.AssetRevision
            || memo.AccountSnapshot.Selected is not { } cachedSelected
            || cachedSelected.Revision != selected.Revision
            || cachedSelected.Weapon != selected.Weapon
            || LocalTownRules.Point(cachedSelected) != LocalTownRules.Point(selected)
            || before.Revision != memo.AssetsSnapshot.Revision
            || before.AccountRevision != memo.AssetsSnapshot.AccountRevision)
            return null;
        if (!ReferenceEquals(before, memo.AssetsSnapshot) && !LocalItemRules.SameAssets(memo.AssetsSnapshot, before))
            return null;
        if (!ReferenceEquals(selected, cachedSelected)
            && !SameGameplayAccountFacts(
                memo.AccountSnapshot with { EmptyRosterProbe = expected.EmptyRosterProbe, LastSceneTransition = expected.LastSceneTransition },
                expected,
                selectedCharacterOnly: true))
            return null;
        if (!await MatchesFastSnapshotVersionAsync(db, transaction, expected, memo, token, lockReceiptGeneration: true))
        {
            InvalidateCommittedSnapshot(expected.Account, selected.Id);
            return null;
        }
        return (expected, before, memo.Receipts);
    }

    private async Task<LocalAccountSnapshot?> TryReuseLockedMotionSnapshotAsync(
        MySqlConnection db,
        MySqlTransaction transaction,
        LocalAccountSnapshot expected,
        CancellationToken token)
    {
        if (!_fastRuntimePath || expected.Selected is not { } selected)
            return null;
        var memo = GetCommittedSnapshot(expected.Account, selected.Id);
        if (memo is null
            || !memo.AssetsSnapshot.Current(expected)
            || memo.AssetsSnapshot.AccountRevision != expected.AssetRevision
            || memo.AccountSnapshot.Selected is not { } cachedSelected
            || cachedSelected.Revision != selected.Revision
            || cachedSelected.Weapon != selected.Weapon
            || LocalTownRules.Point(cachedSelected) != LocalTownRules.Point(selected))
            return null;
        if (!ReferenceEquals(selected, cachedSelected)
            && !SameGameplayAccountFacts(
                memo.AccountSnapshot with { EmptyRosterProbe = expected.EmptyRosterProbe, LastSceneTransition = expected.LastSceneTransition },
                expected,
                selectedCharacterOnly: true))
            return null;
        if (!await MatchesFastSnapshotVersionAsync(db, transaction, expected, memo, token))
        {
            InvalidateCommittedSnapshot(expected.Account, selected.Id);
            return null;
        }
        return expected;
    }

    internal void RememberCommittedMotion(LocalAccountSnapshot nextAccount)
    {
        if (!_fastRuntimePath || nextAccount.Selected is not { } selected)
            return;
        var key = (nextAccount.Account, selected.Id);
        lock (_fastSnapshotGate)
        {
            if (!_fastSnapshots.TryGetValue(key, out var node))
                return;
            var prev = node.Value;
            if (prev.AssetsSnapshot.Owner != nextAccount.OwnerGuid
                || prev.AssetsSnapshot.Epoch != nextAccount.Epoch
                || prev.AssetsSnapshot.AccountRevision != nextAccount.AssetRevision
                || prev.AccountSnapshot.Selected?.Revision + 1 != selected.Revision)
            {
                _fastSnapshots.Remove(key);
                _fastSnapshotLru.Remove(node);
                return;
            }
            var updatedAssets = prev.AssetsSnapshot with { Revision = selected.Revision };
            var updated = prev with { AccountSnapshot = nextAccount, AssetsSnapshot = updatedAssets };
            node.Value = updated;
            node.Value.LastUsed = Environment.TickCount64;
            _fastSnapshotLru.Remove(node);
            _fastSnapshotLru.AddLast(node);
        }
    }

    internal void RememberCommittedEntrySave(LocalAccountSnapshot nextAccount)
    {
        if (!_fastRuntimePath)
            return;
        if (nextAccount.Selected is not { } selected)
        {
            lock (_fastSnapshotGate)
            {
                var toRemove = _fastSnapshots.Keys.Where(k => k.Account == nextAccount.Account).ToArray();
                foreach (var k in toRemove)
                {
                    if (_fastSnapshots.Remove(k, out var existing))
                        _fastSnapshotLru.Remove(existing);
                }
            }
            return;
        }
        var key = (nextAccount.Account, selected.Id);
        lock (_fastSnapshotGate)
        {
            if (!_fastSnapshots.TryGetValue(key, out var node))
                return;
            var prev = node.Value;
            if (prev.AssetsSnapshot.Owner != nextAccount.OwnerGuid
                || prev.AssetsSnapshot.Epoch != nextAccount.Epoch
                || prev.AssetsSnapshot.AccountRevision != nextAccount.AssetRevision
                || prev.AccountSnapshot.Selected is not { } prevSelected
                || (prevSelected.Revision != selected.Revision && prevSelected.Revision + 1 != selected.Revision)
                || prevSelected.Weapon != selected.Weapon)
            {
                _fastSnapshots.Remove(key);
                _fastSnapshotLru.Remove(node);
                return;
            }
            var updatedAssets = prev.AssetsSnapshot.Revision == selected.Revision
                ? prev.AssetsSnapshot
                : prev.AssetsSnapshot with { Revision = selected.Revision };
            var updated = prev with { AccountSnapshot = nextAccount, AssetsSnapshot = updatedAssets };
            node.Value = updated;
            node.Value.LastUsed = Environment.TickCount64;
            _fastSnapshotLru.Remove(node);
            _fastSnapshotLru.AddLast(node);
        }
    }
}
