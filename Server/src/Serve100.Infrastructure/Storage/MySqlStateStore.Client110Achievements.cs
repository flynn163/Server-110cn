using System.Collections.Immutable;
using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : IClient110AchievementStore
{
    private Client110AchievementCatalog? _client110Achievements;
    private Func<uint, LocalItemTemplate?>? _client110AchievementItems;

    internal void InitializeClient110Achievements(Client110AchievementCatalog catalog, Func<uint, LocalItemTemplate?>? items = null)
    {
        _client110AchievementItems = items;
        _client110Achievements = catalog;
    }

    private static string AchievementAccountKey(string account) => "client110-achievement:v1:account:" + account;

    public async Task<Client110AchievementProjection> ReadClient110AchievementsAsync(
        LocalAccountSnapshot expected, CancellationToken token)
    {
        if (_client110Achievements is not { } catalog)
            return new(0, [], []);
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var current = await ReadLocalSnapshot(db, tx, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();
            var state = await ReadAchievementStateAsync(db, tx, expected.Account, token);
            await tx.CommitAsync(token);
            return catalog.Project(state, current);
        }
        catch (MySqlException error) { throw new LocalEntryPersistenceException("Client110AchievementRead", error); }
    }

    private async Task<Client110AchievementState> ReadAchievementStateAsync(
        MySqlConnection db, MySqlTransaction tx, string account, CancellationToken token)
    {
        string hash = (_client110Achievements ?? throw new InvalidDataException("110CN achievements are unavailable")).ResourceHash;
        var state = await ReadReturnValueAsync<Client110AchievementState>(db, tx, AchievementAccountKey(account), token);
        if (state is null)
            return new() { CatalogHash = hash };
        if (!StringComparer.Ordinal.Equals(state.CatalogHash, hash))
            throw new Client110AchievementCatalogChangedException();
        return state;
    }

    public async ValueTask<IPreparedCommandEffect> PrepareClient110AchievementProjectionAsync(
        LocalAccountSnapshot expected, Client110AchievementProjectCommand request, CancellationToken token)
    {
        var catalog = _client110Achievements ?? throw new InvalidDataException("110CN achievements are unavailable");
        if (expected.Phase != LocalEntryPhase.TownReady || expected.Selected is null)
            throw new LocalEntryLeaseException();

        // 进城/切频道只读刷新快速路径：先读取单行成就状态，无新增进度时跳过独占写锁与全量快照加载。
        if (request.Kind == 0)
        {
            try
            {
                await using var roDb = await _factory.OpenAsync(token);
                await using var roTx = await roDb.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
                var previousRead = await ReadAchievementStateAsync(roDb, roTx, expected.Account, token);
                await roTx.CommitAsync(token);
                var observedRead = catalog.Observe(previousRead, expected);
                if (ReferenceEquals(observedRead, previousRead))
                    return new ReadOnlyAchievementProjection(catalog.Project(observedRead, expected));
            }
            catch (MySqlException error)
            {
                throw new LocalEntryPersistenceException("Client110AchievementPrepare", error);
            }
        }

        MySqlWriteTransaction? write = null;
        IPreparedLocalAssetsWrite? assetsWrite = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            await LockAssetCharactersAsync(write, expected.Selected?.Id ?? throw new LocalEntryLeaseException(), null, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token,
                expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch
                || current.Phase != LocalEntryPhase.TownReady || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();
            var previous = await ReadAchievementStateAsync(write.Connection, write.Transaction, current.Account, token);
            var progress = catalog.Observe(previous, current);
            if (request.Kind != 0)
            {
                var claim = catalog.Claim(progress, current, request.Kind, request.Selector);
                progress = claim.State;
                if (!claim.Rewards.IsDefaultOrEmpty)
                {
                    var now = _clock.GetUtcNow();
                    var grants = claim.Rewards.Select(reward =>
                    {
                        if (reward.Kind != 9 || _client110AchievementItems?.Invoke(reward.ItemId) is not { } item)
                            throw new InvalidDataException($"Achievement reward {reward.Kind}/{reward.ItemId} is unsupported");
                        return LocalGiftBoxRules.Grant(item, reward.Count, now);
                    }).ToImmutableArray();
                    var before = await ReadAssets(write.Connection, write.Transaction, current, token);
                    var proposed = LocalAssetMutations.PlanChange(current, before, [], grants, new());
                    assetsWrite = await PrepareGameplayChangeCore(current, before, current.Selected!, proposed, null, token,
                        sharedWrite: write);
                }
            }
            var projection = catalog.Project(progress, current);
            if (!ReferenceEquals(progress, previous))
                await SaveReturnValueAsync(write, AchievementAccountKey(current.Account), progress, token);
            if (request.Kind != 0 && _returnCatalog is { } returns
                && returns.Missions.Values.SingleOrDefault(mission => mission.Type == "achievements point") is { } mission
                && current.Selected!.Level >= mission.Level && projection.Points >= mission.Condition)
                await ApplyClient110ReturnProgressAsync(write, current.Account, [(mission, mission.Count)], token);
            return new PreparedAchievementProjection(write, assetsWrite, projection);
        }
        catch (Exception error)
        {
            if (assetsWrite is not null) assetsWrite.Dispose();
            else DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("Client110AchievementPrepare", error);
            throw;
        }
    }

    private sealed class ReadOnlyAchievementProjection(Client110AchievementProjection projection) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; } = new("Client110Achievement",
            new Client110AchievementOutcome(projection));
        public CommandEffect? Commit() => null;
        public void Dispose() { }
    }

    private sealed class PreparedAchievementProjection(MySqlWriteTransaction write, IPreparedLocalAssetsWrite? assets,
        Client110AchievementProjection projection) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; } = new("Client110Achievement",
            new Client110AchievementOutcome(projection, Account: assets?.ProposedAccount, Assets: assets?.ProposedAssets));

        public CommandEffect? Commit()
        {
            try
            {
                if (assets is not null) assets.Commit();
                else write.Commit();
                return null;
            }
            catch (LocalEntryPersistenceException error)
            {
                return new("Client110Achievement", new Client110AchievementOutcome(null, error.Phase));
            }
        }

        public void Dispose()
        {
            if (assets is not null) assets.Dispose();
            else write.Dispose();
        }
    }

    private async Task<int> ReadAchievementPointsLockedAsync(MySqlWriteTransaction write,
        LocalAccountSnapshot expected, CancellationToken token)
    {
        if (_client110Achievements is not { } catalog)
            return 0;
        var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
        if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch || current.Selected?.Id != expected.Selected?.Id)
            throw new LocalEntryLeaseException();
        try
        {
            return catalog.Project(await ReadAchievementStateAsync(write.Connection, write.Transaction, expected.Account, token), current).Points;
        }
        catch (Client110AchievementCatalogChangedException) { return 0; }
    }

    private async Task PreserveClient110AchievementLevelsAsync(MySqlWriteTransaction write, LocalAccountSnapshot current,
        CancellationToken token)
    {
        if (_client110Achievements is not { } catalog)
            return;
        Client110AchievementState state;
        try { state = await ReadAchievementStateAsync(write.Connection, write.Transaction, current.Account, token); }
        catch (Client110AchievementCatalogChangedException) { return; }
        var updated = catalog.Observe(state, current);
        if (!ReferenceEquals(state, updated))
            await SaveReturnValueAsync(write, AchievementAccountKey(current.Account), updated, token);
    }

    private async Task ObserveClient110AchievementsAsync(MySqlWriteTransaction write, LocalAccountSnapshot current,
        LocalCharacter next, LocalAssetsSnapshot before, LocalAssetsSnapshot after, CancellationToken token)
    {
        if (_client110Achievements is not { } catalog)
            return;
        var settled = Client110AchievementCatalog.NewSettlements(current, before, after);
        var cleared = Client110AchievementCatalog.NewQuests(current.Selected!, next, before, after);
        if (next.Level == current.Selected?.Level && settled.Count == 0 && cleared.Count == 0)
            return;
        Client110AchievementState state;
        try { state = await ReadAchievementStateAsync(write.Connection, write.Transaction, current.Account, token); }
        catch (Client110AchievementCatalogChangedException) { return; }
        var updated = catalog.Observe(state, current, next, settled, cleared);
        if (ReferenceEquals(state, updated))
            return;
        await SaveReturnValueAsync(write, AchievementAccountKey(current.Account), updated, token);
    }
}
