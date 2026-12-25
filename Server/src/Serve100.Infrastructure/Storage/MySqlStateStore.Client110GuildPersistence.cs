using System.Security.Cryptography;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110GuildPersistence
{
    private static readonly byte[] GuildExtensionKey = "client110:guild:extension:v1"u8.ToArray();
    private static readonly byte[] GuildExtensionDigest = SHA256.HashData(GuildExtensionKey);
    private static readonly string GuildExtensionHash = Convert.ToHexString(GuildExtensionDigest);
    private static readonly AsyncLocal<bool> GuildExtensionMutationActive = new();

    private static void RequireGuildExtensionOutsideMutation()
    {
        if (GuildExtensionMutationActive.Value)
            throw new InvalidOperationException("A guild extension mutation cannot reenter its persistence owner.");
    }

    void IClient110GuildPersistence.Initialize(Func<Client110GuildPersistenceSnapshot> import)
    {
        RequireGuildExtensionOutsideMutation();
        InitializeGuildExtensionAsync(import, CancellationToken.None).GetAwaiter().GetResult();
    }

    Client110GuildPersistenceSnapshot IClient110GuildPersistence.Read()
    {
        RequireGuildExtensionOutsideMutation();
        return ReadGuildExtensionAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    T IClient110GuildPersistence.Mutate<T>(Func<Client110GuildPersistenceSnapshot, T> mutator)
    {
        RequireGuildExtensionOutsideMutation();
        return MutateGuildExtensionAsync(mutator, CancellationToken.None).GetAwaiter().GetResult();
    }

    private async Task InitializeGuildExtensionAsync(Func<Client110GuildPersistenceSnapshot> import, CancellationToken token)
    {
        using var write = await _lease.BeginWriteAsync(token);
        await LockGuildExtensionAsync(write, token);
        byte[]? existing = await ReadGuildExtensionBytesAsync(write.Connection, write.Transaction, token);
        if (existing is null)
            await SaveGuildExtensionAsync(write, Client110GuildSnapshotDocument.Write(RunGuildExtensionCallback(import)), token);
        else
            _ = Client110GuildSnapshotDocument.Read(existing);
        write.Commit();
    }

    private async Task<Client110GuildPersistenceSnapshot> ReadGuildExtensionAsync(CancellationToken token)
    {
        await using var db = await _factory.OpenAsync(token);
        return Client110GuildSnapshotDocument.Read(RequireGuildExtension(
            await ReadGuildExtensionBytesAsync(db, null, token)));
    }

    private async Task<T> MutateGuildExtensionAsync<T>(Func<Client110GuildPersistenceSnapshot, T> mutator, CancellationToken token)
    {
        using var write = await _lease.BeginWriteAsync(token);
        T result = await MutateGuildExtensionAsync(write, mutator, token);
        write.Commit();
        return result;
    }

    private static async Task<T> MutateGuildExtensionAsync<T>(MySqlWriteTransaction write,
        Func<Client110GuildPersistenceSnapshot, T> mutator, CancellationToken token)
    {
        await LockGuildExtensionAsync(write, token);
        byte[] previous = RequireGuildExtension(await ReadGuildExtensionBytesAsync(write.Connection, write.Transaction, token));
        var snapshot = Client110GuildSnapshotDocument.Read(previous);
        var result = RunGuildExtensionCallback(() => mutator(snapshot));
        byte[] next = Client110GuildSnapshotDocument.Write(snapshot);
        if (!previous.AsSpan().SequenceEqual(next))
            await SaveGuildExtensionAsync(write, next, token);
        return result;
    }

    // Caller already holds the verified account and character write locks and
    // owns the prepared commit. Current reads matter in its RepeatableRead transaction.
    internal async Task<bool> TryAwardClient110GuildCoinAsync(MySqlWriteTransaction write,
        LocalAccountSnapshot expected, uint amount, DateTimeOffset now, CancellationToken token)
    {
        RequireGuildExtensionOutsideMutation();
        if (expected.Selected is not { } character || amount == 0)
            return false;
        await LockGuildOwnerAsync(write, token);
        using var membership = LocalCommand(write, """
            SELECT m.guild_id,CAST(JSON_UNQUOTE(JSON_EXTRACT(CONVERT(p.state_json USING utf8mb4),'$.Guardian.Level')) AS UNSIGNED)
            FROM local_guild_members m
            JOIN local_entry_characters c ON c.id=m.character_id
            LEFT JOIN local_guild_progress p ON p.guild_id=m.guild_id
            WHERE c.id=@id AND c.account=@account
            FOR SHARE
            """);
        membership.Parameters.AddWithValue("@id", character.Id);
        membership.Parameters.AddWithValue("@account", expected.Account);
        uint guildId;
        byte coreGuardian;
        await using (var row = await membership.ExecuteReaderAsync(token))
        {
            if (!await row.ReadAsync(token))
                return false;
            guildId = checked((uint)row.GetInt64(0));
            coreGuardian = row.IsDBNull(1) ? (byte)1 : checked((byte)row.GetUInt64(1));
        }
        await LockGuildExtensionAsync(write, token);
        var snapshot = Client110GuildSnapshotDocument.Read(RequireGuildExtension(
            await ReadGuildExtensionBytesAsync(write.Connection, write.Transaction, token)));
        var guild = Client110GuildStateStore.PrepareGuild(snapshot, guildId, now);
        var member = Client110GuildStateStore.EnsureMember(guild, character.Id, character.Name, now);
        uint cap = Client110GuildRules.GetGuildCoinCap(Math.Max(coreGuardian, Client110GuildStateStore.GuardianLevel(guild)));
        if (member.GuildCoin >= cap || amount > cap - member.GuildCoin)
            return false;
        member.GuildCoin += amount;
        await SaveGuildExtensionAsync(write, Client110GuildSnapshotDocument.Write(snapshot), token);
        return true;
    }

    private static T RunGuildExtensionCallback<T>(Func<T> callback)
    {
        GuildExtensionMutationActive.Value = true;
        try { return callback(); }
        finally { GuildExtensionMutationActive.Value = false; }
    }

    private static byte[] RequireGuildExtension(byte[]? value) => value
        ?? throw new InvalidDataException("The 110CN guild snapshot must be initialized before use.");

    private static async Task LockGuildExtensionAsync(MySqlWriteTransaction write, CancellationToken token)
    {
        // Establish the digest bucket first even when initializing an empty DB.
        // All writes lock it before reading the current snapshot.
        using var command = LocalCommand(write, """
            INSERT INTO foundation_key_buckets(key_hash) VALUES (@hash)
            ON DUPLICATE KEY UPDATE key_hash=key_hash
            """);
        command.Parameters.Add("@hash", MySqlDbType.Binary).Value = GuildExtensionDigest;
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task<byte[]?> ReadGuildExtensionBytesAsync(MySqlConnection db, MySqlTransaction? transaction,
        CancellationToken token)
    {
        using var command = new MySqlCommand("""
            SELECT `value` FROM foundation_state WHERE key_hash=@hash AND `key`=@key LIMIT 2
            """ + (transaction is not null ? " FOR UPDATE" : ""), db, transaction);
        command.Parameters.Add("@hash", MySqlDbType.Binary).Value = GuildExtensionDigest;
        command.Parameters.Add("@key", MySqlDbType.LongBlob).Value = GuildExtensionKey;
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            return null;
        byte[] data = reader.GetFieldValue<byte[]>(0);
        if (await reader.ReadAsync(token))
            throw new InvalidDataException("The durable 110CN guild snapshot has duplicate entries.");
        return data;
    }

    private static Task SaveGuildExtensionAsync(MySqlWriteTransaction write, byte[] value, CancellationToken token)
        => WriteFoundationBucketAsync(write, GuildExtensionHash, [new(GuildExtensionHash, GuildExtensionKey, value)], token);
}
