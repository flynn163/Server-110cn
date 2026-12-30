using System.Security.Cryptography;
using System.Text;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore(MySqlWriteLease lease,TimeProvider? clock=null,bool fastRuntimePath=false,
    bool client110ExtendedCargo=false,bool allowRepeatRaidEntry=false) : IStateStore
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly MySqlConnectionFactory _factory = lease.Factory;
    private readonly MySqlWriteLease _lease = lease;
    private readonly TimeProvider _clock=clock??TimeProvider.System;
    private readonly bool _fastRuntimePath = fastRuntimePath;
    private readonly bool _client110ExtendedCargo = client110ExtendedCargo;
    private readonly bool _allowRepeatRaidEntry = allowRepeatRaidEntry;

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        // Acquisition already validated the selected schema. Recheck its active writer
        // generation without creating tables or advancing any persistent state.
        using var verification = await _lease.BeginWriteAsync(cancellationToken);
    }

    internal Task RequireWriterOwnershipAsync(CancellationToken token) => _lease.RequireOwnershipAsync(token);

    internal void AttachSlowDiagnostic(Action<MySqlSlowEvent>? handler, long thresholdMilliseconds = 500)
        => _factory.AttachSlowDiagnostic(handler, thresholdMilliseconds);

    public async Task WriteBatchAsync(IReadOnlyList<StateValue> values, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(values);
        cancellationToken.ThrowIfCancellationRequested();
        if (values.Count == 0)
            return;

        var batch = new List<FoundationValue>(values.Count);
        foreach (var value in values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(value.Key))
                throw new ArgumentException("A foundation state key cannot be empty.", nameof(values));
            if(value.Key.StartsWith("epic-book:v1:",StringComparison.Ordinal)
                || value.Key.StartsWith(Client110ReturnStorePrefix, StringComparison.Ordinal)
                || value.Key.StartsWith(Client110DungeonAndLifePrefix, StringComparison.Ordinal)
                || value.Key.StartsWith(Client110AccountFriendsPrefix, StringComparison.Ordinal))
                throw new InvalidDataException("Dedicated gameplay state requires its owner transaction.");
            byte[] key = StrictUtf8.GetBytes(value.Key);
            batch.Add(new(Convert.ToHexString(SHA256.HashData(key)), key, StrictUtf8.GetBytes(value.Value)));
        }

        using var write = await _lease.BeginWriteAsync(cancellationToken);
        // GroupBy preserves input order within each digest, including repeated writes to
        // the same key. Digest order makes overlapping batches take locks consistently.
        foreach (var bucket in batch.GroupBy(value => value.Hash).OrderBy(group => group.Key, StringComparer.Ordinal))
            await WriteFoundationBucketAsync(write, bucket.Key, bucket, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        write.Commit();
    }

    public async Task<string?> ReadAsync(string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        cancellationToken.ThrowIfCancellationRequested();
        if (key.Length == 0)
            return null;
        byte[] bytes = StrictUtf8.GetBytes(key);

        await using var db = await _factory.OpenAsync(cancellationToken);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT `value` FROM foundation_state WHERE key_hash=@hash AND `key`=@key LIMIT 2";
        command.Parameters.Add("@hash", MySqlDbType.Binary).Value = SHA256.HashData(bytes);
        command.Parameters.Add("@key", MySqlDbType.LongBlob).Value = bytes;
        await using var rows = await command.ExecuteReaderAsync(cancellationToken);
        if (!await rows.ReadAsync(cancellationToken))
            return null;
        byte[] value = rows.GetFieldValue<byte[]>(0);
        if (await rows.ReadAsync(cancellationToken))
            throw new InvalidDataException("Foundation state contains duplicate entries for one key.");
        return StrictUtf8.GetString(value);
    }

    private static async Task WriteFoundationBucketAsync(
        MySqlWriteTransaction write, string hash, IEnumerable<FoundationValue> bucket, CancellationToken token)
    {
        using var command = write.Connection.CreateCommand();
        command.Transaction = write.Transaction;
        command.Parameters.Add("@hash", MySqlDbType.Binary).Value = Convert.FromHexString(hash);
        // The only unique key is the digest. The duplicate path takes its exclusive row lock.
        command.CommandText = """
            INSERT INTO foundation_key_buckets(key_hash) VALUES (@hash)
            ON DUPLICATE KEY UPDATE key_hash=key_hash
            """;
        await command.ExecuteNonQueryAsync(token);

        var key = command.Parameters.Add("@key", MySqlDbType.LongBlob);
        var ordinal = command.Parameters.Add("@ordinal", MySqlDbType.Int64);
        var value = command.Parameters.Add("@value", MySqlDbType.LongBlob);
        foreach (var entry in bucket)
        {
            key.Value = entry.Key;
            value.Value = entry.Value;
            command.CommandText = """
                SELECT COALESCE(MAX(ordinal),0), MAX(CASE WHEN `key`=@key THEN ordinal END),
                    COUNT(CASE WHEN `key`=@key THEN 1 END)
                FROM foundation_state WHERE key_hash=@hash
                """;
            bool exists;
            await using (var rows = await command.ExecuteReaderAsync(token))
            {
                if (!await rows.ReadAsync(token) || rows.GetInt64(2) > 1)
                    throw new InvalidDataException("Foundation state contains duplicate entries for one key.");
                exists = !rows.IsDBNull(1);
                ordinal.Value = exists ? rows.GetInt64(1) : checked(rows.GetInt64(0) + 1);
            }

            command.CommandText = exists
                ? "UPDATE foundation_state SET `value`=@value WHERE key_hash=@hash AND ordinal=@ordinal"
                : "INSERT INTO foundation_state(key_hash,ordinal,`key`,`value`) VALUES (@hash,@ordinal,@key,@value)";
            if (await command.ExecuteNonQueryAsync(token) != 1)
                throw new InvalidDataException("Foundation state write did not affect its selected entry.");
        }
    }

    private sealed record FoundationValue(string Hash, byte[] Key, byte[] Value);
}
