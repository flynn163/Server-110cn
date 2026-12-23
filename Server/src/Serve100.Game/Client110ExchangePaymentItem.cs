using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record Client110ExchangePaymentItemSlot(ushort Slot, uint Count);

public sealed record Client110ExchangePaymentItemCatalog(
    LocalItemTemplate RewardItem,
    uint ShopId,
    ImmutableDictionary<uint, uint> Rates,
    string ResourceHash);

public sealed record Client110ExchangePaymentItemCommand(
    ushort Sequence,
    ImmutableArray<Client110ExchangePaymentItemSlot> Slots) : SessionCommand
{
    public long? NativeRequestPosition { get; init; }
    public bool? NativeRequestIsNew { get; init; }
}

public sealed record Client110ExchangePaymentItemPlan(
    Client110ExchangePaymentItemCommand Request,
    LocalCharacter Character,
    LocalAssetsSnapshot Assets,
    uint TotalRewardCount,
    long AtSeconds);

// Only the most recent committed exchange in this session is eligible for replay.
internal sealed record Client110ExchangePaymentReplay(
    string Account, Guid Owner, long Epoch, ushort Character, long Selection,
    LocalChannelKind Channel, ushort SpecialChannel, ushort Town, ushort Area,
    long Revision, long AccountRevision, Client110ExchangePaymentItemCommand Request, uint Reward) : IModuleState
{
    public bool SamePosition(LocalAccountSnapshot account, LocalAssetsSnapshot assets, LocalChannelState? channel,
        Client110ExchangePaymentItemCommand request)
        => Account == account.Account && Owner == account.OwnerGuid && Epoch == account.Epoch
            && account.Selected is { } current && Character == current.Id
            && Selection == (channel?.SelectionGeneration ?? 0) && Channel == (channel?.Kind ?? LocalChannelKind.Town)
            && SpecialChannel == (channel?.SpecialChannelId ?? 0) && Town == current.Town && Area == current.Area
            && Request.Sequence == request.Sequence && Request.NativeRequestPosition == request.NativeRequestPosition
            // The connection tracks full sequence wraps. A quest save can advance the character
            // revision without creating a new transport request. Keep the version fence for direct callers.
            && (request.NativeRequestPosition.HasValue
                ? request.NativeRequestIsNew != true
                : Revision == assets.Revision && AccountRevision == assets.AccountRevision);
}

public sealed record Client110ExchangePaymentItemOutcome(
    bool Accepted,
    uint TotalRewardCount,
    ushort ErrorCode = 0,
    string? Reason = null,
    LocalAccountSnapshot? Account = null,
    LocalAssetsSnapshot? Before = null,
    LocalAssetsSnapshot? Assets = null) : IModuleOutcome
{
    public string Status => Accepted ? "Applied" : "Rejected";
    internal Client110ExchangePaymentReplay? Replay { get; init; }
    public ImmutableArray<IModuleState> StateChanges => Account is null || Assets is null ? []
        : Replay is null ? [Account, Assets] : [Account, Assets, Replay];
}

public static class Client110ExchangePaymentItemRules
{
    public const int MaxSlots = 5;
    public const ushort DefaultErrorCode = 1;
    public const ushort BagFullErrorCode = 105; // 0x69 -> DNF.exe 0x21d48b (0x112eb)

    public static bool CanInteract(LocalAccountSnapshot account, SessionSnapshot snapshot)
        => Client110ReturnRules.CanInteract(account, snapshot);

    public static Client110ExchangePaymentItemPlan Plan(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        Client110ExchangePaymentItemCommand request,
        Client110ExchangePaymentItemCatalog catalog,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(catalog);

        var character = account.Selected
            ?? throw new InvalidDataException("Exchange payment item requires a selected character");
        if (!before.Current(account))
            throw new InvalidDataException("Exchange payment item requires current character assets");
        if (request.Slots.IsDefaultOrEmpty || request.Slots.Length > MaxSlots)
            throw new InvalidDataException("Exchange payment item requires 1..5 valid slots");

        long nowSeconds = now.ToUnixTimeSeconds();
        uint atSeconds = checked((uint)Math.Max(0L, nowSeconds));
        var seenSlots = new HashSet<ushort>();
        var debits = ImmutableArray.CreateBuilder<LocalAssetDebit>(request.Slots.Length);
        ulong totalReward = 0;

        foreach (var entry in request.Slots)
        {
            if (entry is null || entry.Count == 0 || !seenSlots.Add(entry.Slot))
                throw new InvalidDataException("Exchange payment item slots must be unique with positive count");

            var source = LocalItemRules.All(before)
                .SingleOrDefault(row => row.Location == 0 && row.Slot == entry.Slot);
            if (source is null)
                throw new InvalidDataException($"Exchange payment item slot {entry.Slot} is empty");
            if (!LocalItemQuickSlots.OpenInventory(source, before))
                throw new InvalidDataException("Exchange payment item slot is not open");
            if (source.Attributes.Locked)
                throw new InvalidDataException("Locked item cannot be exchanged");
            if (LocalFixedExpirationPolicy.IsExpired(source, atSeconds))
                throw new InvalidDataException("Expired item cannot be exchanged");
            if (!catalog.Rates.TryGetValue(source.Template.TemplateId, out uint rate) || rate == 0)
                throw new InvalidDataException($"Item {source.Template.TemplateId} is not in the exchange payment table");
            if (source.Count < entry.Count)
                throw new InvalidDataException($"Insufficient item quantity at slot {entry.Slot}");

            debits.Add(new LocalAssetDebit(source.InstanceId, entry.Count, source));
            totalReward = checked(totalReward + (ulong)entry.Count * rate);
            if (totalReward == 0 || totalReward > uint.MaxValue)
                throw new InvalidDataException("Exchange payment item reward count overflows native range");
        }

        uint totalRewardCount = checked((uint)totalReward);
        var grants = ImmutableArray.CreateBuilder<LocalAssetGrant>();
        uint stackCap = Math.Max(1u, LocalItemRules.StackCapacity(catalog.RewardItem));
        if (catalog.RewardItem.AccountCommonInventory
            && totalReward > (ulong)stackCap * LocalItemRules.CommonInventorySlotCount)
            throw new InvalidDataException("Exchange payment item exceeds common inventory capacity");
        uint remaining = totalRewardCount;
        while (remaining > 0)
        {
            uint chunk = Math.Min(remaining, stackCap);
            grants.Add(LocalGiftBoxRules.Grant(catalog.RewardItem, chunk, now));
            remaining -= chunk;
        }

        var nextAssets = LocalAssetMutations.PlanPurchase(
            account,
            before,
            debits.ToImmutable(),
            grants.ToImmutable(),
            new(),
            character);

        return new Client110ExchangePaymentItemPlan(
            request,
            character,
            nextAssets,
            totalRewardCount,
            nowSeconds);
    }

    public static void ValidatePlan(
        LocalAccountSnapshot account,
        LocalAssetsSnapshot before,
        Client110ExchangePaymentItemPlan plan,
        Client110ExchangePaymentItemCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var expected = Plan(
            account,
            before,
            plan.Request,
            catalog,
            DateTimeOffset.FromUnixTimeSeconds(plan.AtSeconds));
        if (expected.TotalRewardCount != plan.TotalRewardCount
            // A locked MySQL reread materializes new collections even for an unchanged character.
            || !LocalAssetsRules.SameAccountFacts(account, account with { Selected = plan.Character })
            || expected.Assets.Owner != plan.Assets.Owner || expected.Assets.Epoch != plan.Assets.Epoch
            || expected.Assets.CharacterId != plan.Assets.CharacterId || expected.Assets.Revision != plan.Assets.Revision
            || !LocalItemRules.SameAssets(expected.Assets, plan.Assets))
        {
            throw new InvalidDataException("Exchange payment item plan differs from authoritative state");
        }
    }

}

public sealed class Client110ExchangePaymentItemExecutor(
    ILocalAssetsStore assetsStore,
    Client110ExchangePaymentItemCatalog catalog,
    ICommandExecutor inner,
    Func<DateTimeOffset>? clock = null) : ICommandExecutor
{
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
    {
        if (command is not Client110ExchangePaymentItemCommand request)
            return await inner.ExecuteAsync(command, context, token);

        var account = context.Snapshot.Get<LocalAccountSnapshot>();
        if (account is null
            || !LocalEntryRules.Owns(account, context.SessionId)
            || !Client110ExchangePaymentItemRules.CanInteract(account, context.Snapshot))
        {
            return new("Client110ExchangePaymentItem", new Client110ExchangePaymentItemOutcome(
                false, 0, Client110ExchangePaymentItemRules.DefaultErrorCode, "Exchange payment item requires an active town or lobby character"));
        }

        LocalAssetsSnapshot before;
        try
        {
            var cached = context.Snapshot.Get<LocalAssetsSnapshot>();
            before = cached is not null && cached.Current(account) && cached.AccountRevision == account.AssetRevision
                ? cached
                : await assetsStore.ReadAssetsAsync(account, token);
        }
        catch (LocalEntryLeaseException)
        {
            return new("Client110ExchangePaymentItem", new Client110ExchangePaymentItemOutcome(
                false, 0, Client110ExchangePaymentItemRules.DefaultErrorCode, "Account lease lost"));
        }

        // Check before looking up the source slots: a full-stack exchange already removed them.
        var channel = context.Snapshot.Get<LocalChannelState>();
        if (request.NativeRequestPosition is { } position && (position < 0 || unchecked((ushort)position) != request.Sequence))
            return new("Client110ExchangePaymentItem", new Client110ExchangePaymentItemOutcome(
                false, 0, Client110ExchangePaymentItemRules.DefaultErrorCode, "Invalid exchange request position"));
        if (context.Snapshot.Get<Client110ExchangePaymentReplay>() is { } last
            && last.SamePosition(account, before, channel, request)
            && !request.Slots.IsDefaultOrEmpty && last.Request.Slots.SequenceEqual(request.Slots))
            return new("Client110ExchangePaymentItem", new Client110ExchangePaymentItemOutcome(
                true, last.Reward, Account: account, Before: before, Assets: before) { Replay = last });
        // A reused native position cannot replace the committed request with a different payment.
        // Direct callers without connection metadata still validate changed inputs as new plans.
        if (request.NativeRequestIsNew == false)
            return new("Client110ExchangePaymentItem", new Client110ExchangePaymentItemOutcome(
                false, 0, Client110ExchangePaymentItemRules.DefaultErrorCode, "Stale exchange request"));

        Client110ExchangePaymentItemPlan plan;
        try
        {
            plan = Client110ExchangePaymentItemRules.Plan(account, before, request, catalog, _clock());
        }
        catch (InvalidDataException ex)
        {
            ushort errorCode = ex.Message.Contains("full", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("capacity", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("space", StringComparison.OrdinalIgnoreCase)
                ? Client110ExchangePaymentItemRules.BagFullErrorCode
                : Client110ExchangePaymentItemRules.DefaultErrorCode;
            return new("Client110ExchangePaymentItem", new Client110ExchangePaymentItemOutcome(
                false, 0, errorCode, ex.Message));
        }

        try
        {
            using var prepared = await assetsStore.PrepareClient110ExchangePaymentItemAsync(account, before, plan, token);
            var committed = prepared.ProposedAssets;
            var character = account.Selected!;
            var replay = new Client110ExchangePaymentReplay(account.Account, account.OwnerGuid, account.Epoch,
                character.Id, channel?.SelectionGeneration ?? 0, channel?.Kind ?? LocalChannelKind.Town,
                channel?.SpecialChannelId ?? 0, character.Town, character.Area, committed.Revision,
                committed.AccountRevision, request, plan.TotalRewardCount);
            prepared.Commit();
            return new("Client110ExchangePaymentItem", new Client110ExchangePaymentItemOutcome(
                true,
                plan.TotalRewardCount,
                0,
                null,
                prepared.ProposedAccount,
                before,
                committed) { Replay = replay });
        }
        catch (Exception ex) when (ex is InvalidDataException or LocalEntryLeaseException or LocalEntryPersistenceException)
        {
            return new("Client110ExchangePaymentItem", new Client110ExchangePaymentItemOutcome(
                false, 0, Client110ExchangePaymentItemRules.DefaultErrorCode, ex.Message));
        }
    }
}
