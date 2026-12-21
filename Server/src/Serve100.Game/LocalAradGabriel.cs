using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAradGabrielOffer(uint ItemId, uint Price, int Weight);

public sealed record LocalAradGabrielCatalog(
    int OpenRate,
    int DailyOpenCount,
    int RewardCount,
    int DurationSeconds,
    ImmutableArray<LocalAradGabrielOffer> Offers)
{
    public const int DefaultDurationSeconds = 1800;

    public static LocalAradGabrielCatalog Empty { get; } = new(0, 0, 0, DefaultDurationSeconds, []);

    public bool Enabled => OpenRate > 0 && DailyOpenCount > 0 && RewardCount > 0 && !Offers.IsDefaultOrEmpty;

    public ImmutableArray<LocalAradGabrielSlot> RollOffers(Random rng)
    {
        if (!Enabled) return [];
        var pool = Offers.Where(o => o.ItemId > 0 && o.Weight > 0).ToList();
        var picked = ImmutableArray.CreateBuilder<LocalAradGabrielSlot>();
        int target = Math.Min(RewardCount, pool.Count);
        for (int i = 0; i < target; i++)
        {
            long totalWeight = pool.Sum(o => (long)o.Weight);
            if (totalWeight <= 0) break;
            long roll = rng.NextInt64(totalWeight);
            int chosen = 0;
            long acc = 0;
            for (int j = 0; j < pool.Count; j++)
            {
                acc += pool[j].Weight;
                if (roll < acc)
                {
                    chosen = j;
                    break;
                }
            }
            var offer = pool[chosen];
            picked.Add(new(offer.ItemId, 1, offer.Price));
            pool.RemoveAt(chosen);
        }
        return picked.ToImmutable();
    }
}

public sealed record LocalAradGabrielSlot(uint ItemId, uint Stock, uint Price);

public sealed record LocalAradGabrielState(
    int DayKey = 0,
    int DailyOpens = 0,
    bool IsOpen = false,
    long ExpiresAtUnix = 0,
    ImmutableArray<LocalAradGabrielSlot> Items = default)
{
    public static LocalAradGabrielState Empty { get; } = new(0, 0, false, 0, []);

    public ImmutableArray<LocalAradGabrielSlot> SafeItems => Items.IsDefault ? [] : Items;

    public LocalAradGabrielState Normalize(DateTimeOffset now)
    {
        int today = checked((int)LocalProgressionRules.DayKey(now));
        bool sameDay = DayKey == today;
        int dailyOpens = sameDay ? DailyOpens : 0;
        var activeItems = SafeItems.Where(s => s.Stock > 0).ToImmutableArray();
        // Native 110CN Arad Gabriel shop has no intra-day countdown timer; it stays open until bought,
        // closed (C1804), or reset on the next day.
        bool open = sameDay && IsOpen && !activeItems.IsEmpty;
        return new(today, dailyOpens, open, 0, open ? activeItems : []);
    }

    public uint RemainingSeconds(DateTimeOffset now)
    {
        if (!IsOpen || ExpiresAtUnix <= 0) return 0;
        long diff = ExpiresAtUnix - now.ToUnixTimeSeconds();
        return diff > 0 ? checked((uint)Math.Min(diff, uint.MaxValue)) : 0;
    }
}

public sealed record LocalAradGabrielSyncCommand() : SessionCommand;
public sealed record LocalAradGabrielTriggerCommand(bool ForceOpen = false) : SessionCommand;
public sealed record LocalAradGabrielBuyCommand(uint ItemId) : SessionCommand;
public sealed record LocalAradGabrielCloseCommand() : SessionCommand;

public sealed record LocalAradGabrielOutcome(
    ushort Error,
    LocalAradGabrielState State,
    DateTimeOffset Now,
    bool Triggered = false,
    LocalAccountSnapshot? Account = null,
    LocalAssetsSnapshot? BeforeAssets = null,
    LocalAssetsSnapshot? Assets = null,
    string? Reason = null) : IModuleOutcome
{
    public string Status => Error == 0 ? "Applied" : "Rejected";
    public ImmutableArray<IModuleState> StateChanges => Account is not null && Assets is not null ? [Account, Assets] : [];
}

public interface ILocalAradGabrielStore
{
    Task<(LocalAradGabrielState State, DateTimeOffset Now)> ReadAradGabrielAsync(LocalAccountSnapshot expected, CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareAradGabrielTriggerAsync(LocalAccountSnapshot expected, bool forceOpen, CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareAradGabrielBuyAsync(LocalAccountSnapshot expected, uint itemId, CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareAradGabrielCloseAsync(LocalAccountSnapshot expected, CancellationToken token);
}

public sealed class LocalAradGabrielExecutor(
    ILocalAradGabrielStore store,
    ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not (LocalAradGabrielSyncCommand or LocalAradGabrielTriggerCommand or LocalAradGabrielBuyCommand or LocalAradGabrielCloseCommand))
            return await inner.ExecuteAsync(command, context, token);

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        if (!LocalEntryRules.Owns(account, context.SessionId))
            throw new LocalEntryLeaseException();
        if (account.Selected is null)
            return new("LocalAradGabriel", new LocalAradGabrielOutcome(3, LocalAradGabrielState.Empty, DateTimeOffset.UtcNow, Reason: "No character selected"));

        try
        {
            if (command is LocalAradGabrielSyncCommand)
            {
                var (state, now) = await store.ReadAradGabrielAsync(account, token);
                return new("LocalAradGabriel", new LocalAradGabrielOutcome(0, state, now));
            }

            if (command is LocalAradGabrielTriggerCommand trigger)
            {
                var prepared = await store.PrepareAradGabrielTriggerAsync(account, trigger.ForceOpen, token);
                return new("LocalAradGabriel", Prepared: prepared);
            }

            if (command is LocalAradGabrielCloseCommand)
            {
                var prepared = await store.PrepareAradGabrielCloseAsync(account, token);
                return new("LocalAradGabriel", Prepared: prepared);
            }

            var buy = (LocalAradGabrielBuyCommand)command;
            if ((account.Phase != LocalEntryPhase.TownReady && !LocalAradDailyRules.IsSpecialLobbyReady(account, context.Snapshot))
                || context.Snapshot.Get<LocalDungeonState>()?.Current(account) == true
                || context.Snapshot.Get<LocalTownRecovery>()?.Current(account) == true)
                return new("LocalAradGabriel", new LocalAradGabrielOutcome(19, LocalAradGabrielState.Empty, DateTimeOffset.UtcNow, Reason: "Town ready required"));

            var buyPrepared = await store.PrepareAradGabrielBuyAsync(account, buy.ItemId, token);
            return new("LocalAradGabriel", Prepared: buyPrepared);
        }
        catch (LocalAradRefusal refusal)
        {
            return new("LocalAradGabriel", new LocalAradGabrielOutcome(refusal.Code, LocalAradGabrielState.Empty, DateTimeOffset.UtcNow, Reason: refusal.Message));
        }
        catch (LocalEntryPersistenceException error)
        {
            return new("LocalAradGabriel", new LocalAradGabrielOutcome(3, LocalAradGabrielState.Empty, DateTimeOffset.UtcNow, Reason: error.Message));
        }
    }
}
