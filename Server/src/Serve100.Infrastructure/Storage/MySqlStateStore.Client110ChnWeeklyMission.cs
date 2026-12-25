using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110ChnWeeklyMissionStore
{
    private const string Client110ChnWeeklyMissionPrefix = "client110-chn-weekly-mission:v1:account:";

    private Client110ChnWeeklyMissionCatalogData? _client110WeeklyMissions;
    internal void BindClient110WeeklyMissions(Client110ChnWeeklyMissionCatalogData catalog)
        => _client110WeeklyMissions = catalog;

    // The caller holds the participant's account and character locks. Commit the
    // counter together with the first durable clear, never from notice delivery.
    private async Task<Client110ChnWeeklyMissionState?> RecordWeeklyClearAsync(MySqlWriteTransaction write,
        string account, ushort characterId, string? name, Client110ChnWeeklyMissionCommand clear,
        DateTimeOffset completedAt, CancellationToken token)
    {
        if (_client110WeeklyMissions is not { IsEnabled: true } catalog)
            return null;
        string key = ChnWeeklyMissionAccountKey(account);
        var previous = await ReadChnWeeklyMissionValueAsync(write.Connection, write.Transaction, key, token);
        if (previous is null || previous.FindCharacter(characterId) is not { IsRewarded: false })
            return null;
        var next = Client110ChnWeeklyMissionRules.RecordClear(previous, characterId, name, clear, catalog, completedAt);
        if (Client110ChnWeeklyMissionRules.SameState(previous, next))
            return null;
        await SaveChnWeeklyMissionValueAsync(write, key, next, token);
        return next;
    }

    public async Task<Client110ChnWeeklyMissionState?> ReadClient110ChnWeeklyMissionAsync(
        LocalAccountSnapshot account,
        CancellationToken token)
    {
        await using var db = await _factory.OpenAsync(token);
        return await ReadChnWeeklyMissionValueAsync(db, null, ChnWeeklyMissionAccountKey(account.Account), token);
    }

    public async ValueTask<IPreparedLocalAssetsWrite> PrepareClient110ChnWeeklyMissionAsync(
        LocalAccountSnapshot expected,
        LocalAssetsSnapshot? before,
        Client110ChnWeeklyMissionPlan plan,
        CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        IPreparedLocalAssetsWrite? prepared = null;
        bool coreStarted = false;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);

            if (expected.Selected is null)
                throw new LocalEntryLeaseException();

            ushort charId = expected.Selected.Id;
            await LockAssetCharactersAsync(write, charId, null, token);

            string key = ChnWeeklyMissionAccountKey(expected.Account);
            var actual = (await ReadChnWeeklyMissionValueAsync(write.Connection, write.Transaction, key, token)
                ?? Client110ChnWeeklyMissionState.Empty).Normalize();
            if (!Client110ChnWeeklyMissionRules.SameState(actual, plan.Previous))
                throw new LocalEntryLeaseException();

            var activeBefore = before ?? throw new LocalEntryLeaseException();
            var activeChar = plan.Character ?? throw new LocalEntryLeaseException();
            var activeAssets = plan.Assets ?? throw new LocalEntryLeaseException();

            coreStarted = true;
            prepared = await PrepareGameplayChangeCore(
                expected,
                activeBefore,
                activeChar,
                activeAssets,
                null,
                token,
                sharedWrite: write,
                deathScope: DeathReadScope.Full);
            await SaveChnWeeklyMissionValueAsync(write, key, plan.Next, token);
            return prepared;
        }
        catch (Exception ex)
        {
            if (prepared is not null) prepared.Dispose();
            else if (write is not null && !coreStarted) DisposeFailedLocalWrite(write, ex);
            if (ex is MySqlException sql)
            {
                var wrapped = new LocalEntryPersistenceException("ChnWeeklyMissionPrepare", sql);
                wrapped.Data["MySqlErrorNumber"] = sql.Number;
                throw wrapped;
            }
            throw;
        }
    }

    private static string ChnWeeklyMissionAccountKey(string account) => Client110ChnWeeklyMissionPrefix + account;

    private static async Task<Client110ChnWeeklyMissionState?> ReadChnWeeklyMissionValueAsync(
        MySqlConnection db,
        MySqlTransaction? tx,
        string key,
        CancellationToken token)
    {
        byte[] bytes = StrictUtf8.GetBytes(key);
        using var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = "SELECT `value` FROM foundation_state WHERE key_hash=@hash AND `key`=@key LIMIT 2";
        query.Parameters.Add("@hash", MySqlDbType.Binary).Value = SHA256.HashData(bytes);
        query.Parameters.Add("@key", MySqlDbType.LongBlob).Value = bytes;
        await using var reader = await query.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            return null;
        var value = JsonSerializer.Deserialize<Client110ChnWeeklyMissionState>(reader.GetFieldValue<byte[]>(0))
            ?? throw new InvalidDataException("Chn weekly mission storage contains a null state");
        if (await reader.ReadAsync(token))
            throw new InvalidDataException("Duplicate chn weekly mission storage rows detected");
        return value.Normalize();
    }

    private static Task SaveChnWeeklyMissionValueAsync(
        MySqlWriteTransaction write,
        string key,
        Client110ChnWeeklyMissionState value,
        CancellationToken token)
    {
        byte[] bytes = StrictUtf8.GetBytes(key);
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        return WriteFoundationBucketAsync(
            write,
            hash,
            [new(hash, bytes, JsonSerializer.SerializeToUtf8Bytes(value.Normalize()))],
            token);
    }
}
