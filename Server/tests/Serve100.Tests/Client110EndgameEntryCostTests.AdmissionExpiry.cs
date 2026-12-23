using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110EndgameEntryCostTests
{
    private static async Task WithAdmissionExpiryPolicy(Func<Task> test)
    {
        bool fixedBefore = LocalFixedExpirationPolicy.DisableFixedExpirations;
        bool allBefore = LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = false;
            LocalFixedExpirationPolicy.DisableAllItemExpirations = false;
            await test();
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = fixedBefore;
            LocalFixedExpirationPolicy.DisableAllItemExpirations = allBefore;
        }
    }

    private static Task MaterialAdmissionExpiry()
    {
        var now = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.FromHours(8));
        long past = now.AddDays(-1).ToUnixTimeSeconds();
        var (account, empty) = CreateAccountAndAssets(Guid.NewGuid(), 2104, "MistExpiry", 0, []);
        var pass = MakeTimedStackable(10350579u, 100, past) with { RelativeLifetimeSeconds = 0 };
        var mist = MakeStackable(10345004u, 100);
        var assets = SeedBagItems(empty, (pass, 1u, past), (mist, 36u, null));
        var cost = new LocalMaterialEntryCost(10345004u, 36, "雾核", "均衡仲裁者", [10350579u])
        {
            FreeFatiguePassItemIds = [10350579u]
        };
        var definition = new LocalDungeonDefinition(LocalDungeonCombatRules.ArbitratorDungeonId, 1, 1, 1, 1, new(0, 0, 1, []))
        {
            MaterialEntryCost = cost
        };
        Check.True(!cost.TryPlanAdmission(assets, now, false, out _, out _, out _));
        var templateExpired = SeedBagItems(empty, (pass, 1u, null));
        Check.True(!cost.TryPlanDebits(templateExpired, now, out _));
        Check.True(cost.TryPlanDebits(assets, now, out var fallback));
        Check.Equal(36u, fallback.Single().Count);

        LocalFixedExpirationPolicy.DisableFixedExpirations = true;
        Check.True(cost.TryPlanDebits(assets, now, out var selected));
        Check.Equal(10350579u, selected.Single().Expected!.Template.TemplateId);
        Check.True(cost.TryPlanAdmission(assets, now, false, out var debits, out bool free, out bool reusable));
        Check.True(free && !reusable);
        Check.Equal(LocalDungeonRechallengeStatus.Allowed,
            LocalDungeonSettlementRules.Rechallenge(account.Selected!, assets, definition, now));
        var after = LocalAssetMutations.PlanChange(account, assets, debits, [], new(), debitTime: now);
        Check.Equal(0u, CountItem(after, 10350579u));
        Check.Equal(36u, CountItem(after, 10345004u));

        var unlimited = cost with { ReusableFreePassItemIds = [10350579u] };
        Check.True(unlimited.TryPlanAdmission(assets, now, false, out var none, out free, out reusable));
        Check.True(free && reusable && none.IsEmpty);
        var row = assets.Items[0];
        var locked = assets with { Items = [row with { Attributes = row.Attributes with { Locked = true } }] };
        Check.True(!unlimited.TryPlanDebits(locked, now, out _));

        long soon = now.AddHours(1).ToUnixTimeSeconds();
        var active = MakeTimedStackable(10343901u, 100, soon) with { ResourceExpiration = null };
        var mixed = SeedBagItems(empty, (pass, 1u, past), (active, 1u, soon));
        var both = cost with { FreePassItemIds = [10350579u, 10343901u] };
        Check.True(both.TryPlanDebits(mixed, now, out var prioritized));
        Check.Equal(10343901u, prioritized.Single().Expected!.Template.TemplateId);
        return Task.CompletedTask;
    }

    private static Task WisdomAdmissionExpiry()
    {
        var cutoff = new DateTimeOffset(2020, 1, 1, 12, 0, 0, TimeSpan.Zero);
        long expiry = cutoff.ToUnixTimeSeconds();
        var (account, empty) = CreateAccountAndAssets(Guid.NewGuid(), 2105, "WisdomExpiry", 156, []);
        var pass = MakeTimedStackable(490014522u, 100, expiry) with { ResourceExpiration = null };
        var assets = SeedBagItems(empty, (pass, 1u, expiry));
        var definition = new LocalDungeonDefinition(LocalWisdomRules.Dungeon, 1, 1, 1, 1, new(0, 0, 1, []))
        {
            EntryTicketCount = 18,
            WisdomPasses = [new(490014522u, 1)]
        };
        LocalDungeonRechallengeStatus? Retry(DateTimeOffset when) =>
            LocalDungeonSettlementRules.Rechallenge(account.Selected!, assets, definition, when);
        Check.Equal(LocalDungeonRechallengeStatus.Allowed, Retry(cutoff.AddSeconds(-1)));
        Check.Equal(LocalDungeonRechallengeStatus.EntryCostUnavailable, Retry(cutoff));
        LocalFixedExpirationPolicy.DisableFixedExpirations = true;
        Check.Equal(LocalDungeonRechallengeStatus.EntryCostUnavailable, Retry(cutoff));
        LocalFixedExpirationPolicy.DisableAllItemExpirations = true;
        Check.Equal(LocalDungeonRechallengeStatus.Allowed, Retry(cutoff));
        Check.True(LocalWisdomRules.TryEntryDebits(assets, 18, definition.WisdomPasses, out var chosen));
        Check.Equal(490014522u, chosen.Single().Expected!.Template.TemplateId);
        var stone = MakeTimedStackable(LocalWisdomRules.Ticket, 100, expiry);
        var stones = SeedBagItems(empty, (stone, 18u, expiry));
        Check.True(LocalWisdomRules.TryEntryDebits(stones, 18, [], out var materials));
        Check.Equal(18u, materials.Single().Count);
        return Task.CompletedTask;
    }

    private static async Task AdvancedAdmissionExpiry()
    {
        var now = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.FromHours(8));
        long expiry = now.ToUnixTimeSeconds();
        const uint ticketId = 10343972u;
        var ticket = MakeTimedStackable(ticketId, 100, expiry) with { ResourceExpiration = null };
        var templates = new SimpleItemTemplates();
        templates.Add(ticket);
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates());
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new Client110BakalRaidTests.DummyCommerceCatalog(), templates, chain, clock: () => now);
        await using var session = new GameSession(64, new SeededExecutor(chain));
        var (account, empty) = CreateAccountAndAssets(session.Id, 2106, "FreeExpiry", 0, []);
        var assets = SeedBagItems(empty, (ticket, 1u, expiry));
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedSnapshotCommand(account, assets, null), default);
        var context = new RouteContext(session, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = Client110BakalRaidPackets.ChannelId,
            Client110Bridge = true
        };
        var member = new Client110EndgameEntryCostHelper.MemberTarget(context, LocalAccountSnapshot.LocalAccount, 2106, "FreeExpiry", 1);
        ValueTask<Client110EndgameEntryCostHelper.ChargeResult> Enter() =>
            Client110EndgameEntryCostHelper.TryChargeMembersAsync([member], "test:b47:entry", "白云溪谷", 30,
                default, [ticketId], [ticketId], null, now, default);

        LocalFixedExpirationPolicy.DisableFixedExpirations = true;
        Check.Equal(0UL, Client110EndgameEntryCostHelper.CountTicketInSnapshot(context, ticketId, now)!.Value);
        Check.True(!Client110EndgameEntryCostHelper.HasAnyTicketInSnapshot(context, [ticketId], now, out _));
        Check.True(!(await Enter()).Success);
        Check.Equal(1u, CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, ticketId));
        LocalFixedExpirationPolicy.DisableAllItemExpirations = true;
        Check.Equal(1UL, Client110EndgameEntryCostHelper.CountTicketInSnapshot(context, ticketId, now)!.Value);
        Check.True(Client110EndgameEntryCostHelper.HasAnyTicketInSnapshot(context, [ticketId], now, out _));
        var admitted = await Enter();
        Check.True(admitted.Success, admitted.FailureAnnouncement ?? "Expected free-fatigue pass admission");
        Check.Equal(ticketId, admitted.ChargedTickets.Single().ConsumedTicketId);
        Check.Equal(0u, CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, ticketId));
    }
}
