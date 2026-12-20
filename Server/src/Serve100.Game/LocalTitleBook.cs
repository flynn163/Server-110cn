using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalTitleBookEntry(byte Category, ushort Slot, LocalItemAsset Item);

public sealed record LocalTitleBookState(ImmutableArray<LocalTitleBookEntry> Entries)
{
    public static readonly LocalTitleBookState Empty = new([]);
}

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LocalTitleBookState? TitleBook { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint CloneTitleId { get; init; }

    internal LocalGameplayProfile MapTitleBookItems(Func<LocalItemAsset, LocalItemAsset> map)
    {
        if (TitleBook is not { } state || state.Entries.IsDefaultOrEmpty)
            return this;
        return this with
        {
            TitleBook = state with
            {
                Entries = state.Entries.Select(e => e with { Item = map(e.Item) }).ToImmutableArray()
            }
        };
    }
}

public sealed record LocalCloneTitleCommand(uint TitleId) : SessionCommand;

public sealed record LocalTitleBookPutCommand(
    uint SrcInvenType,
    uint SrcSlot,
    uint ItemId,
    uint Category,
    uint TitleBookSlot) : SessionCommand;

public sealed record LocalTitleBookGetCommand(
    uint DstContainerType,
    uint DstSlot,
    uint ItemId,
    uint Category,
    uint TitleBookSlot) : SessionCommand;

public enum LocalTitleBookStatus { Applied, Rejected, LeaseLost }

public sealed record LocalTitleBookOutcome(
    LocalTitleBookStatus Result,
    LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,
    ushort ErrorCode = 0,
    string? Reason = null,
    bool WornChanged = false,
    bool BagChanged = false,
    ushort SwappedBagSlot = ushort.MaxValue,
    uint ResolvedDstSlot = 0) : IModuleOutcome
{
    public string Status => Result.ToString();
    public ImmutableArray<IModuleState> StateChanges => Result == LocalTitleBookStatus.Applied && Assets is not null
        ? [Account, Assets]
        : [];
}

public static class LocalTitleBookRules
{
    public const byte CategoryCount = 5;
    public const ushort TitleWearSlot = 13;
    public const ushort StoredTitlePlaceholderSlot = 9;
    public const int MaxTotalEntries = 512;

    public static bool OwnsAppearance(LocalCharacter c, uint id, long now)
        => id == 0 || c.Gameplay.TitleBook is { Entries.IsDefaultOrEmpty: false } book
            && book.Entries.Any(e => e.Item.Template.TemplateId == id && e.Item.Template.WornSlot == TitleWearSlot
                && e.Item.Template.Kind == LocalItemKind.Equipment && !LocalFixedExpirationPolicy.IsExpired(e.Item, now));

    public static uint Display(LocalCharacter c, long now)
        => OwnsAppearance(c, c.Gameplay.CloneTitleId, now) ? c.Gameplay.CloneTitleId : 0;

    public static void ValidateState(LocalTitleBookState? state)
    {
        if (state is null || state.Entries.IsDefault)
            return;
        if (state.Entries.Length > MaxTotalEntries
            || state.Entries.Any(e => e.Category >= CategoryCount
                || e.Item.Count != 1
                || e.Item.Template.Kind != LocalItemKind.Equipment
                || !e.Item.Template.WornSlotIsNative
                || e.Item.Template.WornSlot != TitleWearSlot
                || e.Item.Location != 0)
            || state.Entries.DistinctBy(e => (e.Category, e.Slot)).Count() != state.Entries.Length)
            throw new InvalidDataException("Invalid saved title-book slots");
    }

    public static (LocalCharacter NextCharacter, LocalAssetsSnapshot NextAssets) PlanPut(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalTitleBookPutCommand command)
    {
        LocalAssetsRules.Validate(before, account);
        var character = account.Selected ?? throw new InvalidDataException("Title book requires a selected character");
        if (!character.Gameplay.Initialized)
            throw new InvalidDataException("Character gameplay is not initialized");
        if (command.Category >= CategoryCount || command.TitleBookSlot > ushort.MaxValue
            || command.SrcInvenType is not (0u or 3u) || command.SrcSlot > ushort.MaxValue)
            throw new InvalidDataException("Title-book put parameters are out of range");

        byte srcLocation = (byte)command.SrcInvenType;
        ushort srcSlot = (ushort)command.SrcSlot;
        byte category = (byte)command.Category;
        ushort bookSlot = (ushort)command.TitleBookSlot;

        var originalBook = character.Gameplay.TitleBook ?? LocalTitleBookState.Empty;
        ValidateState(originalBook);
        if (originalBook.Entries.Length >= MaxTotalEntries)
            throw new InvalidDataException("Title book capacity has been reached");
        if (originalBook.Entries.Any(e => e.Category == category && e.Slot == bookSlot))
            throw new InvalidDataException("Target title-book slot is already occupied");

        var rows = before.Items.ToList();
        var source = rows.SingleOrDefault(r => r.Location == srcLocation && r.Slot == srcSlot)
            ?? throw new InvalidDataException("Title-book source item is absent");
        if (command.ItemId != 0 && source.Template.TemplateId != command.ItemId)
            throw new InvalidDataException("Title-book source item template mismatch");
        if (source.Template.Kind != LocalItemKind.Equipment || !source.Template.WornSlotIsNative
            || source.Template.WornSlot != TitleWearSlot || source.Count != 1 || source.Attributes.Locked)
            throw new InvalidDataException("Only an unlocked title equipment can be stored in the title book");

        rows.Remove(source);
        // Keep Location=0 and a valid equipment-bag slot on the reserved copy so LocalItemRules.Validate succeeds.
        var storedItem = source with { Location = 0, Slot = StoredTitlePlaceholderSlot };
        var nextBook = new LocalTitleBookState(
            originalBook.Entries.Add(new LocalTitleBookEntry(category, bookSlot, storedItem)));
        var nextAssets = before with
        {
            Items = rows.ToImmutableArray(),
            Revision = checked(before.Revision + 1)
        };
        var nextCharacter = character with
        {
            Gameplay = character.Gameplay with { TitleBook = nextBook },
            Worn = nextAssets.Worn
        };
        return (nextCharacter, nextAssets);
    }

    public static (LocalCharacter NextCharacter, LocalAssetsSnapshot NextAssets, ushort SwappedBagSlot, uint ResolvedDstSlot) PlanGet(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        LocalTitleBookGetCommand command,
        long nowUnix)
    {
        LocalAssetsRules.Validate(before, account);
        var character = account.Selected ?? throw new InvalidDataException("Title book requires a selected character");
        if (!character.Gameplay.Initialized)
            throw new InvalidDataException("Character gameplay is not initialized");
        if (command.Category >= CategoryCount || command.TitleBookSlot > ushort.MaxValue
            || command.DstContainerType is not (0u or 3u or 0x11u) || command.DstSlot > ushort.MaxValue)
            throw new InvalidDataException("Title-book get parameters are out of range");

        byte category = (byte)command.Category;
        ushort bookSlot = (ushort)command.TitleBookSlot;
        var originalBook = character.Gameplay.TitleBook ?? LocalTitleBookState.Empty;
        ValidateState(originalBook);
        var entry = originalBook.Entries.SingleOrDefault(e => e.Category == category && e.Slot == bookSlot)
            ?? throw new InvalidDataException("Title-book source slot is empty");
        if (command.ItemId != 0 && entry.Item.Template.TemplateId != command.ItemId)
            throw new InvalidDataException("Title-book source template mismatch");

        var rows = before.Items.ToList();
        var nextEntries = originalBook.Entries.Remove(entry);
        ushort swappedBagSlot = ushort.MaxValue;
        uint resolvedDstSlot = command.DstSlot;

        if (command.DstContainerType == 0u)
        {
            ushort dstSlot = (ushort)command.DstSlot;
            int first = LocalItemRules.BagFirstSlot(entry.Item.Template);
            int last = LocalItemRules.BagLastSlot(entry.Item.Template, before);
            if (dstSlot < first || dstSlot > last)
            {
                var occupied = LocalItemRules.All(before).Where(r => r.Location == 0).Select(r => (int)r.Slot).ToHashSet();
                int free = Enumerable.Range(first, last - first + 1).FirstOrDefault(s => !occupied.Contains(s), -1);
                if (free < 0)
                    throw new InvalidDataException("Equipment inventory is full");
                dstSlot = checked((ushort)free);
            }
            else if (LocalItemRules.All(before).Any(r => r.Location == 0 && r.Slot == dstSlot))
            {
                throw new InvalidDataException("Target inventory slot is already occupied");
            }
            resolvedDstSlot = dstSlot;
            rows.Add(entry.Item with { Location = 0, Slot = dstSlot });
        }
        else
        {
            // Direct equip to title wear slot 13 (0x0D) per ACK405 0x3f9f3f5..0x3f9f408.
            var item = entry.Item;
            if (LocalFixedExpirationPolicy.IsExpired(item, nowUnix))
                throw new InvalidDataException("Expired title cannot be equipped");
            if (character.Level < item.Template.MinimumLevel
                || (character.Job <= 15 ? (item.Template.UsableJobs & (1 << character.Job)) == 0 : item.Template.UsableJobs == 0))
                throw new InvalidDataException("Character does not meet title wear requirements");

            var existingWorn = rows.SingleOrDefault(r => r.Location == 3 && r.Slot == TitleWearSlot);
            if (existingWorn is not null)
            {
                if (existingWorn.Attributes.Locked)
                    throw new InvalidDataException("Currently equipped title is locked");
                // Relocate currently worn title into first free equipment bag slot so no title is lost.
                int first = LocalItemRules.BagFirstSlot(existingWorn.Template);
                int last = LocalItemRules.BagLastSlot(existingWorn.Template, before);
                var occupied = LocalItemRules.All(before).Where(r => r.Location == 0).Select(r => (int)r.Slot).ToHashSet();
                int free = Enumerable.Range(first, last - first + 1).FirstOrDefault(s => !occupied.Contains(s), -1);
                if (free < 0)
                    throw new InvalidDataException("Equipment inventory is full for swapping equipped title");
                swappedBagSlot = checked((ushort)free);
                rows.Remove(existingWorn);
                rows.Add(existingWorn with { Location = 0, Slot = swappedBagSlot });
            }

            var worn = item with { Location = 3, Slot = TitleWearSlot };
            if (worn.Attributes.Binding == 1 && worn.Raw119.Length == 119)
            {
                worn = worn with
                {
                    Attributes = worn.Attributes with { Binding = 0 },
                    Raw119 = worn.Raw119.SetItem(13, 0)
                };
            }
            resolvedDstSlot = TitleWearSlot;
            rows.Add(worn);
        }

        var nextBook = nextEntries.IsEmpty ? null : new LocalTitleBookState(nextEntries);
        var nextAssets = before with
        {
            Items = rows.ToImmutableArray(),
            Revision = checked(before.Revision + 1)
        };
        var nextCharacter = character with
        {
            Gameplay = character.Gameplay with { TitleBook = nextBook },
            Worn = nextAssets.Worn
        };
        return (nextCharacter, nextAssets, swappedBagSlot, resolvedDstSlot);
    }
}

public sealed class LocalTitleBookExecutor(
    ILocalAssetsStore store,
    ICommandExecutor inner,
    Func<DateTimeOffset>? clock = null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not (LocalTitleBookPutCommand or LocalTitleBookGetCommand or LocalCloneTitleCommand))
            return await inner.ExecuteAsync(command, context, token);

        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var assets = context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalTitleBookStatus status, ushort err, string? reason = null)
            => new("LocalTitleBook", new LocalTitleBookOutcome(status, account, assets, err, reason));

        if (!LocalEntryRules.Owns(account, context.SessionId))
            return Reject(LocalTitleBookStatus.LeaseLost, 2, "Account lease lost");
        if (account.Selected is null)
            return Reject(LocalTitleBookStatus.Rejected, 2, "No selected character");

        var dungeon = context.Snapshot.Get<LocalDungeonState>();
        var recovery = context.Snapshot.Get<LocalTownRecovery>();
        var townScene = LocalChannelTownScene.CaptureTown(context, account);
        if (!LocalAssetsRules.CanMove(account, dungeon, recovery, townScene))
            return Reject(LocalTitleBookStatus.Rejected, 2, "Title book requires a ready town");

        try
        {
            var candidate = assets?.BelongsTo(account) == true ? assets : null;
            var before = await store.ReadAssetsAsync(account, candidate, token);
            token.ThrowIfCancellationRequested();

            LocalCharacter nextCharacter;
            LocalAssetsSnapshot nextAssets;
            bool wornChanged = false;
            bool bagChanged = false;
            ushort swappedBagSlot = ushort.MaxValue;
            uint resolvedDstSlot = 0;
            long nowUnix = (clock?.Invoke() ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();

            if (command is LocalCloneTitleCommand clone)
            {
                if (!LocalTitleBookRules.OwnsAppearance(account.Selected, clone.TitleId, nowUnix))
                    return Reject(LocalTitleBookStatus.Rejected, 2, "Choose a current title from the title book");
                if (account.Selected.Gameplay.CloneTitleId == clone.TitleId)
                    return new("LocalTitleBook", new LocalTitleBookOutcome(LocalTitleBookStatus.Applied, account, before));
                nextCharacter = account.Selected with { Gameplay = account.Selected.Gameplay with { CloneTitleId = clone.TitleId } };
                nextAssets = before;
            }
            else if (command is LocalTitleBookPutCommand put)
            {
                (nextCharacter, nextAssets) = LocalTitleBookRules.PlanPut(account, before, put);
                wornChanged = put.SrcInvenType == 3;
                bagChanged = put.SrcInvenType == 0;
            }
            else
            {
                var get = (LocalTitleBookGetCommand)command;
                (nextCharacter, nextAssets, swappedBagSlot, resolvedDstSlot) = LocalTitleBookRules.PlanGet(account, before, get, nowUnix);
                if (nextCharacter.Gameplay.CloneTitleId != 0 && LocalTitleBookRules.Display(nextCharacter, nowUnix) == 0)
                    nextCharacter = nextCharacter with { Gameplay = nextCharacter.Gameplay with { CloneTitleId = 0 } };
                wornChanged = get.DstContainerType is 3u or 0x11u;
                bagChanged = get.DstContainerType == 0u || swappedBagSlot != ushort.MaxValue;
            }

            var write = townScene is not null && command is LocalCloneTitleCommand
                ? await store.PrepareTownSceneGameplayChangeAsync(account, before, nextCharacter, nextAssets, townScene, token)
                : await store.PrepareGameplayChangeAsync(account, before, nextCharacter, nextAssets, token);
            try
            {
                LocalPreparedGameplayProof.Validate(write, account, before, nextCharacter, nextAssets);
                var success = new CommandEffect("LocalTitleBook",
                    new LocalTitleBookOutcome(LocalTitleBookStatus.Applied, write.ProposedAccount, write.ProposedAssets,
                        WornChanged: wornChanged, BagChanged: bagChanged, SwappedBagSlot: swappedBagSlot, ResolvedDstSlot: resolvedDstSlot));
                return new CommandEffect("LocalTitleBook",
                    Prepared: new PreparedTitleBookEffect(write, success, Reject(LocalTitleBookStatus.Rejected, 2, "Commit failed")));
            }
            catch
            {
                write.Dispose();
                throw;
            }
        }
        catch (LocalEntryLeaseException)
        {
            return Reject(LocalTitleBookStatus.LeaseLost, 2, "Account lease lost");
        }
        catch (LocalEntryPersistenceException error)
        {
            return Reject(LocalTitleBookStatus.Rejected, 2, error.Message);
        }
        catch (InvalidDataException error)
        {
            return Reject(LocalTitleBookStatus.Rejected, 2, error.Message);
        }
    }

    private sealed class PreparedTitleBookEffect(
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
