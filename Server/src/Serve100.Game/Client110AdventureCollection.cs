using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record Client110AdventureCollectionReward(uint ItemId, uint Count);

public sealed record Client110AdventureCollectionGroup(
    uint Index,
    int NeedCount,
    ImmutableHashSet<uint> NeedItemIds,
    ImmutableArray<Client110AdventureCollectionReward> ItemRewards);

public sealed record Client110AdventureCollectionSection(
    int CollectionType,
    ImmutableDictionary<uint, uint> ForcedConvertTable,
    ImmutableDictionary<uint, Client110AdventureCollectionGroup> Groups,
    ImmutableDictionary<uint, ImmutableArray<uint>> ItemToGroups)
{
    public static Client110AdventureCollectionSection Empty(int type) => new(
        type,
        ImmutableDictionary<uint, uint>.Empty,
        ImmutableDictionary<uint, Client110AdventureCollectionGroup>.Empty,
        ImmutableDictionary<uint, ImmutableArray<uint>>.Empty);

    public uint CanonicalItemId(uint itemId)
        => ForcedConvertTable.TryGetValue(itemId, out uint mapped) ? mapped : itemId;

    public bool Accepts(uint itemId) => ItemToGroups.ContainsKey(CanonicalItemId(itemId));
}

public sealed record Client110AdventureCollectionCatalog(
    bool DeleteMaterialItem,
    Client110AdventureCollectionSection Cards,
    Client110AdventureCollectionSection Equips)
{
    public static Client110AdventureCollectionCatalog Empty { get; } = new(
        true,
        Client110AdventureCollectionSection.Empty(0),
        Client110AdventureCollectionSection.Empty(1));

    public Client110AdventureCollectionSection? Section(int collectionType) => collectionType switch
    {
        0 => Cards,
        1 => Equips,
        _ => null
    };
}

public sealed record Client110AdventureCollectionState
{
    public static Client110AdventureCollectionState Empty { get; } = new();
    public ImmutableSortedSet<uint> CardItems { get; init; } = ImmutableSortedSet<uint>.Empty;
    public ImmutableSortedSet<uint> CardGroups { get; init; } = ImmutableSortedSet<uint>.Empty;
    public ImmutableSortedSet<uint> EquipItems { get; init; } = ImmutableSortedSet<uint>.Empty;
    public ImmutableSortedSet<uint> EquipGroups { get; init; } = ImmutableSortedSet<uint>.Empty;

    public (ImmutableSortedSet<uint> Items, ImmutableSortedSet<uint> Groups) ForType(int collectionType) => collectionType switch
    {
        0 => (CardItems, CardGroups),
        1 => (EquipItems, EquipGroups),
        _ => (ImmutableSortedSet<uint>.Empty, ImmutableSortedSet<uint>.Empty)
    };

    public Client110AdventureCollectionState WithType(int collectionType, ImmutableSortedSet<uint> items, ImmutableSortedSet<uint> groups) => collectionType switch
    {
        0 => this with { CardItems = items, CardGroups = groups },
        1 => this with { EquipItems = items, EquipGroups = groups },
        _ => this
    };
}

public static class Client110AdventureCollectionQuestRules
{
    public const string EquipObjectiveType = "register adventure collection equip item";

    public static bool RegistersEquipItem(LocalQuestDefinition quest, ImmutableHashSet<uint> registeredEquipItems)
    {
        if (!quest.Client110Verified || quest.Kind != LocalQuestKind.ClientAction
            || quest.ObjectiveType != EquipObjectiveType
            || quest.UnsupportedReason is not null || quest.HasUnsupportedEligibility
            || quest.Data.IsEmpty)
            return false;
        foreach (int itemId in quest.Data)
        {
            if (itemId <= 0 || !registeredEquipItems.Contains((uint)itemId))
                return false;
        }
        return true;
    }
}

public sealed record Client110AdventureCollectionSyncCommand() : SessionCommand;
public sealed record Client110AdventureCollectionRegisterCommand(int CollectionType, byte InventoryLocation, int Slot) : SessionCommand;

public sealed record Client110AdventureCollectionOutcome(
    ushort Error,
    Client110AdventureCollectionState State,
    int CollectionType = 0,
    uint RegisteredItemId = 0,
    LocalAccountSnapshot? Account = null,
    LocalAssetsSnapshot? BeforeAssets = null,
    LocalAssetsSnapshot? Assets = null,
    bool TouchedOrdinaryBag = false,
    bool TouchedAccountCargo = false,
    bool SentRewardsByMail = false,
    string? Reason = null) : IModuleOutcome
{
    public string Status => Error == 0 ? "Applied" : "Rejected";
    public ImmutableArray<IModuleState> StateChanges => Account is not null && Assets is not null ? [Account, Assets] : [];
}

public interface IClient110AdventureCollectionStore
{
    Task<Client110AdventureCollectionState> ReadAdventureCollectionAsync(LocalAccountSnapshot expected, CancellationToken token);
    ValueTask<IPreparedCommandEffect> PrepareAdventureCollectionRegisterAsync(
        LocalAccountSnapshot expected,
        Client110AdventureCollectionRegisterCommand request,
        CancellationToken token);
}

public sealed class Client110AdventureCollectionExecutor(
    IClient110AdventureCollectionStore store,
    ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is Client110AdventureCollectionSyncCommand)
        {
            var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
            if (!LocalEntryRules.Owns(account, context.SessionId))
                throw new LocalEntryLeaseException();
            if (account.Selected is null)
                return new("Client110AdventureCollection", new Client110AdventureCollectionOutcome(3, Client110AdventureCollectionState.Empty, Reason: "No character selected"));
            var state = await store.ReadAdventureCollectionAsync(account, token);
            return new("Client110AdventureCollection", new Client110AdventureCollectionOutcome(0, state));
        }

        if (command is not Client110AdventureCollectionRegisterCommand register)
            return await inner.ExecuteAsync(command, context, token);

        var current = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        if (!LocalEntryRules.Owns(current, context.SessionId))
            throw new LocalEntryLeaseException();
        if (current.Selected is null || current.Phase != LocalEntryPhase.TownReady
            || context.Snapshot.Get<LocalDungeonState>()?.Current(current) == true
            || context.Snapshot.Get<LocalTownRecovery>()?.Current(current) == true)
            return new("Client110AdventureCollection", new Client110AdventureCollectionOutcome(19, Client110AdventureCollectionState.Empty, register.CollectionType, Reason: "Town ready required"));

        try
        {
            var prepared = await store.PrepareAdventureCollectionRegisterAsync(current, register, token);
            return new("Client110AdventureCollection", Prepared: prepared);
        }
        catch (LocalAdventureCollectionRefusal refusal)
        {
            return new("Client110AdventureCollection", new Client110AdventureCollectionOutcome(refusal.Error, Client110AdventureCollectionState.Empty, register.CollectionType, Reason: refusal.Message));
        }
        catch (LocalEntryPersistenceException error)
        {
            return new("Client110AdventureCollection", new Client110AdventureCollectionOutcome(3, Client110AdventureCollectionState.Empty, register.CollectionType, Reason: error.Message));
        }
    }
}

public sealed class LocalAdventureCollectionRefusal(ushort error, string reason) : Exception(reason)
{
    public ushort Error { get; } = error;
}
