using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalEpicWishState(
    ImmutableArray<uint> OrdinaryItems,
    ImmutableArray<uint> SuperItems)
{
    public static readonly LocalEpicWishState Empty = new([], []);

    public bool IsEmpty => OrdinaryItems.IsDefaultOrEmpty && SuperItems.IsDefaultOrEmpty;
}

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public LocalEpicWishState? EpicWish { get; init; }
}

public sealed record LocalEpicWishUpdateCommand(byte TabType, ImmutableArray<uint> ItemIds) : SessionCommand;

public enum LocalEpicWishStatus { Applied, Rejected, LeaseLost }

public sealed record LocalEpicWishOutcome(
    LocalEpicWishStatus Result,
    LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,
    string? Reason = null) : IModuleOutcome
{
    public string Status => Result.ToString();
    public ImmutableArray<IModuleState> StateChanges => Result == LocalEpicWishStatus.Applied && Assets is not null
        ? [Account, Assets]
        : [];
}

/// <summary>
/// 95 哈林深渊 / 星空裂缝「史诗祈愿」(C1346 / ACK1346 / N1280) 持久化规则：
/// 支持 Tab 0（哈林普通深渊 / 星空裂缝）与 Tab 1（超·星空裂缝等），每组最多 5 件非零去重史诗 ID。
/// </summary>
public static class LocalEpicWishRules
{
    public const int TabCount = 2;
    public const int MaxSlotsPerTab = 5;

    public static ImmutableArray<uint> ReadTab(LocalGameplayProfile profile, byte tabType)
    {
        var state = profile.EpicWish;
        if (state is null)
            return [];
        var list = tabType switch
        {
            0 => state.OrdinaryItems,
            1 => state.SuperItems,
            _ => default
        };
        return list.IsDefault ? [] : list;
    }

    public static bool TryNormalize(byte tabType, ImmutableArray<uint> rawItems, out ImmutableArray<uint> normalized, out string? reason)
    {
        normalized = [];
        reason = null;
        if (tabType >= TabCount)
        {
            reason = "Unsupported epic wish tab";
            return false;
        }
        if (rawItems.IsDefaultOrEmpty)
            return true;
        if (rawItems.Length > MaxSlotsPerTab)
        {
            reason = "Epic wish exceeds 5 slots";
            return false;
        }

        var builder = ImmutableArray.CreateBuilder<uint>(rawItems.Length);
        foreach (uint itemId in rawItems)
        {
            if (itemId == 0)
            {
                reason = "Epic wish item id must be non-zero";
                return false;
            }
            if (!builder.Contains(itemId))
                builder.Add(itemId);
        }
        normalized = builder.ToImmutable();
        return true;
    }

    public static LocalCharacter Apply(LocalCharacter character, byte tabType, ImmutableArray<uint> normalizedItems)
    {
        var current = character.Gameplay.EpicWish ?? LocalEpicWishState.Empty;
        var ordinary = current.OrdinaryItems.IsDefault ? [] : current.OrdinaryItems;
        var super = current.SuperItems.IsDefault ? [] : current.SuperItems;
        var next = tabType == 0
            ? new LocalEpicWishState(normalizedItems, super)
            : new LocalEpicWishState(ordinary, normalizedItems);
        var stored = next.IsEmpty ? null : next;
        return character with { Gameplay = character.Gameplay with { EpicWish = stored } };
    }
}

public sealed class LocalEpicWishExecutor(
    ILocalAssetsStore store,
    ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not LocalEpicWishUpdateCommand update)
            return await inner.ExecuteAsync(command, context, token);

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var assets = context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalEpicWishStatus status, string? reason = null)
            => new("LocalEpicWish", new LocalEpicWishOutcome(status, account, assets, reason));

        if (!LocalEntryRules.Owns(account, context.SessionId))
            return Reject(LocalEpicWishStatus.LeaseLost, "Account lease lost");
        if (account.Selected is null)
            return Reject(LocalEpicWishStatus.Rejected, "No selected character");

        if (!LocalEpicWishRules.TryNormalize(update.TabType, update.ItemIds, out var normalized, out var reason))
            return Reject(LocalEpicWishStatus.Rejected, reason);

        try
        {
            var candidate = assets?.BelongsTo(account) == true ? assets : null;
            var before = await store.ReadAssetsAsync(account, candidate, token);
            token.ThrowIfCancellationRequested();

            var nextCharacter = LocalEpicWishRules.Apply(account.Selected, update.TabType, normalized);
            var write = await store.PrepareGameplayChangeAsync(account, before, nextCharacter, before, token);
            try
            {
                LocalPreparedGameplayProof.Validate(write, account, before, nextCharacter, before);
                var success = new CommandEffect("LocalEpicWish",
                    new LocalEpicWishOutcome(LocalEpicWishStatus.Applied, write.ProposedAccount, write.ProposedAssets));
                return new CommandEffect("LocalEpicWish",
                    Prepared: new PreparedEpicWishEffect(write, success, Reject(LocalEpicWishStatus.Rejected, "Commit failed")));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch (LocalEntryLeaseException)
        {
            return Reject(LocalEpicWishStatus.LeaseLost, "Account lease lost");
        }
        catch (LocalEntryPersistenceException error)
        {
            return Reject(LocalEpicWishStatus.Rejected, error.Message);
        }
        catch (InvalidDataException error)
        {
            return Reject(LocalEpicWishStatus.Rejected, error.Message);
        }
    }

    private sealed class PreparedEpicWishEffect(
        IPreparedLocalAssetsWrite write,
        CommandEffect success,
        CommandEffect failure) : IPreparedCommandEffect
    {
        private int _disposed;
        public CommandEffect Success => success;

        public CommandEffect? Commit()
        {
            try
            {
                write.Commit();
                return null;
            }
            catch (LocalEntryPersistenceException)
            {
                Dispose();
                return failure;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                write.Dispose();
        }
    }
}
