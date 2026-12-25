using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110ReturnStore
{
    private const string Client110ReturnStorePrefix = "client110-return:20261130:";
    private const string ReturnCampaignKey = Client110ReturnStorePrefix + "campaign";
    private sealed record ReturnCampaign(DateTime CutoffUtc, uint CloudWatermark, bool LocalEligible, bool CloudEnabled);
    private ReturnCampaign? _returnCampaign;
    private Client110ReturnCatalog? _returnCatalog;

    internal async Task InitializeClient110ReturnAsync(Client110ReturnCatalog catalog, bool cloudEnabled, CancellationToken token)
    {
        using var write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
        var campaign = await ReadReturnValueAsync<ReturnCampaign>(write.Connection, write.Transaction, ReturnCampaignKey, token);
        if (campaign is null)
        {
            using var query = write.Connection.CreateCommand();
            query.Transaction = write.Transaction;
            query.CommandText = "SELECT UTC_TIMESTAMP(6)";
            var cutoff = (DateTime)(await query.ExecuteScalarAsync(token))!;
            query.CommandText = "SELECT EXISTS(SELECT 1 FROM local_entry_accounts WHERE account='local')";
            bool local = Convert.ToBoolean(await query.ExecuteScalarAsync(token));
            uint watermark = 0;
            if (cloudEnabled)
            {
                query.CommandText = "SELECT COALESCE(MAX(account_mid),0) FROM accounts WHERE created_utc<=@cutoff";
                query.Parameters.AddWithValue("@cutoff", cutoff);
                watermark = Convert.ToUInt32(await query.ExecuteScalarAsync(token));
            }
            campaign = new(cutoff, watermark, local, cloudEnabled);
            await SaveReturnValueAsync(write, ReturnCampaignKey, campaign, token);
        }

        write.Commit();
        _returnCampaign = campaign;
        _returnCatalog = catalog;
    }

    public async Task<(bool Eligible, Client110ReturnState? State)> ReadClient110ReturnAsync(
        LocalAccountSnapshot account, CancellationToken token)
    {
        await using var db = await _factory.OpenAsync(token);
        bool eligible = await IsReturnMemberAsync(db, null, account.Account, token);
        return eligible
            ? (true, await ReadReturnValueAsync<Client110ReturnState>(db, null, ReturnAccountKey(account.Account), token))
            : (false, null);
    }

    public async ValueTask<IPreparedLocalAssetsWrite> PrepareClient110ReturnAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before, Client110ReturnPlan plan, CancellationToken token)
    {
        MySqlWriteTransaction? write = null;
        IPreparedLocalAssetsWrite? prepared = null;
        bool coreStarted = false;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            await LockAssetCharactersAsync(write, expected.Selected?.Id ?? throw new LocalEntryLeaseException(), null, token);
            if (!await IsReturnMemberAsync(write.Connection, write.Transaction, expected.Account, token))
                throw new InvalidDataException("The account did not qualify at the return campaign cutoff");
            string key = ReturnAccountKey(expected.Account);
            var actual = await ReadReturnValueAsync<Client110ReturnState>(write.Connection, write.Transaction, key, token);
            if (_returnCatalog is not { } catalog || !plan.Next.Active(_clock.GetUtcNow().ToUnixTimeSeconds()))
                throw new InvalidDataException("The return campaign is unavailable or expired");
            int achievementPoints = await ReadAchievementPointsLockedAsync(write, expected, token);
            Client110ReturnRules.ValidatePlan(expected, before, actual, plan, catalog, achievementPoints);

            coreStarted = true;
            prepared = await PrepareGameplayChangeCore(expected, before, expected.Selected!, plan.Assets, null, token,
                sharedWrite: write);
            if (plan.GuildCoins > 0 &&
                !await TryAwardClient110GuildCoinAsync(write, expected, plan.GuildCoins, _clock.GetUtcNow(), token))
                throw new InvalidDataException("The guild member cannot receive the full return reward");
            await SaveReturnValueAsync(write, key, plan.Next, token);
            return new ReturnAssetWrite(prepared, plan, _clock);
        }
        catch (Exception ex)
        {
            if (prepared is not null) prepared.Dispose();
            else if (write is not null && !coreStarted) DisposeFailedLocalWrite(write, ex);
            if (ex is MySqlException sql)
            {
                var wrapped = new LocalEntryPersistenceException("ReturnPrepare", sql);
                wrapped.Data["MySqlErrorNumber"] = sql.Number;
                throw wrapped;
            }
            throw;
        }
    }

    private sealed class ReturnAssetWrite(IPreparedLocalAssetsWrite assets, Client110ReturnPlan plan, TimeProvider clock) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount => assets.ProposedAccount;
        public LocalAssetsSnapshot ProposedAssets => assets.ProposedAssets;
        public LocalBattlePassGameplayProgress? BattlePassProgress => assets.BattlePassProgress;

        public void Commit()
        {
            long now = clock.GetUtcNow().ToUnixTimeSeconds();
            bool newDailyClaim = plan.Next.DailyClaimed
                && (plan.Previous?.DailyClaimed != true || plan.Previous.Day != plan.Next.Day);
            if (!plan.Next.Active(now) || newDailyClaim && Client110ReturnState.DayAt(now) != plan.Next.Day)
                throw new LocalEntryPersistenceException("ReturnExpired", new InvalidDataException("The return claim period ended"));
            assets.Commit();
        }

        public void Dispose() => assets.Dispose();
    }

    private async Task ObserveClient110ReturnAsync(MySqlWriteTransaction write, LocalAccountSnapshot account,
        LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next,
        LocalInventoryAction? inventoryAction, CancellationToken token)
    {
        if (_returnCatalog is not { } catalog
            || (inventoryAction is null && before.Receipts == next.Receipts
                && account.Selected!.Gameplay.Skills == nextCharacter.Gameplay.Skills))
            return;
        var newReceipts = ReferenceEquals(before.Receipts, next.Receipts)
            ? System.Collections.Immutable.ImmutableArray<LocalRewardReceipt>.Empty
            : LocalReceiptChanges.NewReceipts(before, next);
        var progress = catalog.Missions.Values.Select(mission => (Mission: mission,
            Count: Client110ReturnMissionProof.Observe(mission, account, before, nextCharacter, next, inventoryAction, newReceipts)))
            .Where(entry => entry.Count > 0).ToArray();
        await ApplyClient110ReturnProgressAsync(write, account.Account, progress, token);
    }

    private Task ObserveClient110ReturnAuctionAsync(MySqlWriteTransaction write, string buyerAccount,
        LocalCharacter buyer, CancellationToken token)
    {
        if (_returnCatalog is not { } catalog)
            return Task.CompletedTask;
        var progress = catalog.Missions.Values
            .Where(mission => mission.Type == "buy auction item" && buyer.Level >= mission.Level)
            .Select(mission => (Mission: mission, Count: 1)).ToArray();
        return ApplyClient110ReturnProgressAsync(write, buyerAccount, progress, token);
    }

    private async Task ApplyClient110ReturnProgressAsync(MySqlWriteTransaction write, string account,
        (Client110ReturnMission Mission, int Count)[] progress, CancellationToken token)
    {
        if (progress.Length == 0)
            return;
        string key = ReturnAccountKey(account);
        var state = await ReadReturnValueAsync<Client110ReturnState>(write.Connection, write.Transaction, key, token);
        long now = _clock.GetUtcNow().ToUnixTimeSeconds();
        if (state is null || !state.Active(now))
            return;
        int today = Client110ReturnState.DayAt(now);
        if (state.Day != today)
            state = state with { Day = today, DailyProgress = 0, DailyClaimed = false };
        foreach (var (mission, count) in progress)
        {
            if (mission.Daily)
                state = state with { DailyProgress = Math.Min(mission.Count, state.DailyProgress + count) };
            else
                state = state with { Progress = state.Progress.SetItem(mission.Id,
                    Math.Min(mission.Count, state.Progress.GetValueOrDefault(mission.Id) + count)) };
        }
        await SaveReturnValueAsync(write, key, state, token);
    }

    private async Task<bool> IsReturnMemberAsync(MySqlConnection db, MySqlTransaction? tx, string account, CancellationToken token)
    {
        if (_returnCampaign is not { } campaign)
            return false;
        if (account == LocalAccountSnapshot.LocalAccount)
            return campaign.LocalEligible;
        if (!campaign.CloudEnabled || !account.StartsWith("cloud:", StringComparison.Ordinal)
            || !uint.TryParse(account.AsSpan(6), out uint id) || id == 0)
            return false;
        using var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = "SELECT EXISTS(SELECT 1 FROM accounts WHERE account_mid=@mid)";
        query.Parameters.AddWithValue("@mid", id);
        return Convert.ToBoolean(await query.ExecuteScalarAsync(token));
    }

    private static string ReturnAccountKey(string account) => Client110ReturnStorePrefix + "account:" + account;

    private static async Task<T?> ReadReturnValueAsync<T>(MySqlConnection db, MySqlTransaction? tx, string key, CancellationToken token)
        where T : class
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
        var value = JsonSerializer.Deserialize<T>(reader.GetFieldValue<byte[]>(0))
            ?? throw new InvalidDataException("Return campaign storage contains a null value");
        if (await reader.ReadAsync(token))
            throw new InvalidDataException("Return campaign storage contains a duplicate key");
        return value;
    }

    private static Task SaveReturnValueAsync<T>(MySqlWriteTransaction write, string key, T value, CancellationToken token)
    {
        byte[] bytes = StrictUtf8.GetBytes(key);
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        return WriteFoundationBucketAsync(write, hash, [new(hash, bytes, JsonSerializer.SerializeToUtf8Bytes(value))], token);
    }
}
