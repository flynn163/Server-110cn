using System.Collections.Immutable;
using System.Data;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalAradGabrielStore
{
    private LocalAradGabrielCatalog? _aradGabrielCatalog;
    private Func<uint, LocalItemTemplate?>? _aradGabrielItems;

    internal void InitializeAradGabriel(
        LocalAradGabrielCatalog catalog,
        Func<uint, LocalItemTemplate?>? items = null)
    {
        _aradGabrielCatalog = catalog;
        _aradGabrielItems = items;
    }

    private static string AradGabrielKey(string account) => "client110-arad-gabriel:v1:account:" + account;

    public async Task<(LocalAradGabrielState State, DateTimeOffset Now)> ReadAradGabrielAsync(
        LocalAccountSnapshot expected, CancellationToken token)
    {
        var now = _clock.GetUtcNow();
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var current = await ReadLocalSnapshot(db, tx, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();
            var raw = await ReadReturnValueAsync<LocalAradGabrielState>(db, tx, AradGabrielKey(expected.Account), token)
                ?? LocalAradGabrielState.Empty;
            await tx.CommitAsync(token);
            return (raw.Normalize(now), now);
        }
        catch (MySqlException error) { throw new LocalEntryPersistenceException("AradGabrielRead", error); }
    }

    public async ValueTask<IPreparedCommandEffect> PrepareAradGabrielTriggerAsync(
        LocalAccountSnapshot expected, bool forceOpen, CancellationToken token)
    {
        var catalog = _aradGabrielCatalog ?? LocalAradGabrielCatalog.Empty;
        var now = _clock.GetUtcNow();
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();

            var previous = (await ReadReturnValueAsync<LocalAradGabrielState>(write.Connection, write.Transaction, AradGabrielKey(current.Account), token)
                ?? LocalAradGabrielState.Empty).Normalize(now);

            if (!catalog.Enabled || previous.IsOpen || (!forceOpen && previous.DailyOpens >= catalog.DailyOpenCount))
            {
                return new PreparedAradGabrielWrite(write, null, new LocalAradGabrielOutcome(0, previous, now, Triggered: false));
            }

            if (!forceOpen && Random.Shared.Next(100) >= catalog.OpenRate)
            {
                return new PreparedAradGabrielWrite(write, null, new LocalAradGabrielOutcome(0, previous, now, Triggered: false));
            }

            var rolled = catalog.RollOffers(Random.Shared);
            if (rolled.IsEmpty)
            {
                return new PreparedAradGabrielWrite(write, null, new LocalAradGabrielOutcome(0, previous, now, Triggered: false));
            }

            var next = new LocalAradGabrielState(
                checked((int)LocalProgressionRules.DayKey(now)),
                previous.DailyOpens + 1,
                IsOpen: true,
                ExpiresAtUnix: 0,
                rolled);

            await SaveReturnValueAsync(write, AradGabrielKey(current.Account), next, token);
            return new PreparedAradGabrielWrite(write, null, new LocalAradGabrielOutcome(0, next, now, Triggered: true));
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("AradGabrielTrigger", error);
            throw;
        }
    }

    public async ValueTask<IPreparedCommandEffect> PrepareAradGabrielCloseAsync(
        LocalAccountSnapshot expected, CancellationToken token)
    {
        var now = _clock.GetUtcNow();
        MySqlWriteTransaction? write = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();

            var previous = (await ReadReturnValueAsync<LocalAradGabrielState>(write.Connection, write.Transaction, AradGabrielKey(current.Account), token)
                ?? LocalAradGabrielState.Empty).Normalize(now);

            var closed = previous with { IsOpen = false, ExpiresAtUnix = 0, Items = [] };
            if (previous.IsOpen)
                await SaveReturnValueAsync(write, AradGabrielKey(current.Account), closed, token);

            return new PreparedAradGabrielWrite(write, null, new LocalAradGabrielOutcome(0, closed, now));
        }
        catch (Exception error)
        {
            DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("AradGabrielClose", error);
            throw;
        }
    }

    public async ValueTask<IPreparedCommandEffect> PrepareAradGabrielBuyAsync(
        LocalAccountSnapshot expected, uint itemId, CancellationToken token)
    {
        var now = _clock.GetUtcNow();
        MySqlWriteTransaction? write = null;
        IPreparedLocalAssetsWrite? assetsWrite = null;
        try
        {
            write = await _lease.BeginWriteAsync(token, IsolationLevel.RepeatableRead);
            await LockLocalAccountAsync(write, expected.Account, token);
            await LockAssetCharactersAsync(write, expected.Selected?.Id ?? throw new LocalEntryLeaseException(), null, token);
            var current = await ReadLocalSnapshot(write.Connection, write.Transaction, token, expected.Account, validateGlobalAssets: false);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch
                || current.Phase != expected.Phase
                || current.Phase is not (LocalEntryPhase.TownReady or LocalEntryPhase.Selected)
                || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();

            var previous = (await ReadReturnValueAsync<LocalAradGabrielState>(write.Connection, write.Transaction, AradGabrielKey(current.Account), token)
                ?? LocalAradGabrielState.Empty).Normalize(now);

            if (!previous.IsOpen)
                throw new LocalAradRefusal(19);

            var items = previous.SafeItems;
            int idx = -1;
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i].ItemId == itemId && items[i].Stock > 0)
                {
                    idx = i;
                    break;
                }
            }
            if (idx < 0)
                throw new LocalAradRefusal(19);

            var offer = items[idx];
            var adventure = current.AdventureEconomy?.ForMonth(current.Adventure, now) ?? current.Adventure;
            if (adventure.Points3 < offer.Price)
                throw new LocalAradRefusal(275);

            var template = _aradGabrielItems?.Invoke(offer.ItemId)
                ?? throw new LocalAradRefusal(3);

            var before = await ReadAssets(write.Connection, write.Transaction, current, token);
            var grant = LocalGiftBoxRules.Grant(template, 1, now);
            var proposed = LocalAssetMutations.PlanChange(current, before, [], [grant], new());
            var nextAdventure = adventure with { Points3 = checked(adventure.Points3 - offer.Price) };

            var mutation = new LocalAradMutation(
                nextAdventure,
                current.Selected!,
                proposed,
                static (actual, _) =>
                {
                    if (actual.Adventure.Name is null)
                        throw new LocalAradRefusal(19);
                });

            assetsWrite = await PrepareGameplayChangeCore(
                current,
                before,
                current.Selected!,
                proposed,
                null,
                token,
                arad: mutation,
                sharedWrite: write);

            var updatedSlot = offer with { Stock = offer.Stock - 1 };
            var remaining = items.SetItem(idx, updatedSlot).Where(s => s.Stock > 0).ToImmutableArray();
            bool stillOpen = !remaining.IsEmpty;
            var nextState = previous with
            {
                IsOpen = stillOpen,
                ExpiresAtUnix = stillOpen ? previous.ExpiresAtUnix : 0,
                Items = remaining
            };
            await SaveReturnValueAsync(write, AradGabrielKey(current.Account), nextState, token);

            return new PreparedAradGabrielWrite(
                write,
                assetsWrite,
                new LocalAradGabrielOutcome(
                    0,
                    nextState,
                    now,
                    Account: assetsWrite.ProposedAccount,
                    BeforeAssets: before,
                    Assets: assetsWrite.ProposedAssets));
        }
        catch (Exception error)
        {
            if (assetsWrite is not null) assetsWrite.Dispose();
            else DisposeFailedLocalWrite(write, error);
            if (error is MySqlException)
                throw new LocalEntryPersistenceException("AradGabrielBuy", error);
            throw;
        }
    }

    private sealed class PreparedAradGabrielWrite(
        MySqlWriteTransaction write,
        IPreparedLocalAssetsWrite? assets,
        LocalAradGabrielOutcome outcome) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; } = new("LocalAradGabriel", outcome);

        public CommandEffect? Commit()
        {
            try
            {
                if (assets is not null) assets.Commit();
                else write.Commit();
                return null;
            }
            catch (MySqlException error) { throw new LocalEntryPersistenceException("AradGabrielCommit", error); }
        }

        public void Dispose()
        {
            if (assets is not null) assets.Dispose();
            else write.Dispose();
        }
    }
}
