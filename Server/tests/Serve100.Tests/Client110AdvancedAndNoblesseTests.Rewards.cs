using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110AdvancedAndNoblesseTests
{
    private static Client110NoblessePersistedState CompletedBoard(ushort actor, ushort second) => new()
    {
        ActiveCharacterId = actor, RoomState = 4, RunCounter = 1, LastRunSucceeded = true, RewardRunId = Guid.NewGuid(),
        RewardSlots = [new(actor, 1), new(second, 1)],
        LootItems = [new(100051162, 1, new byte[188]), new(100051162, 1, new byte[188])]
    };

    private static async Task NoblesseRewardReconnect()
    {
        var now = new DateTimeOffset(2026, 12, 5, 11, 0, 0, TimeSpan.Zero);
        var store = new InMemoryClient110AdvancedDungeonStore();
        var actor = MakeTestCharacter(110, 141, 2, 1301, "Main");
        var sub = MakeTestCharacter(110, 141, 2, 1302, "Secondary") with { StorageSlot = 1 };
        const string accountName = "cloud:1301";
        var board = CompletedBoard(actor.Id, sub.Id);
        await store.MutateNoblesseAsync(accountName, _ => board, default);
        byte[] assignments = new PacketWriter(61).Raw(new byte[13])
            .I32(0).I32(-1).I32(-1).I32(1).I32(-1).I32(-1)
            .I32(-1).I32(-1).I32(-1).I32(-1).I32(-1).I32(-1).Bytes();
        Harness Routes(GameSession session)
        {
            var context = new RouteContext(session, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
                { Client110Bridge = true, ChannelId = 80 };
            var routes = Client110NoblesseCodeModule.Routes([], () => now, new FakeNoblesseItemTemplates(),
                advancedStore: store).ToDictionary(route => route.Key, route => route.Value);
            return new(session, context, routes, []);
        }
        async Task Seed(GameSession session, LocalCharacter second, long epoch)
        {
            var account = new LocalAccountSnapshot(accountName, session.Id, epoch, LocalEntryPhase.Selected, [actor, second], actor);
            await session.SubmitAsync(new SeedStateCommand(account,
                new LocalAssetsSnapshot(session.Id, epoch, actor.Id, actor.Revision, []),
                new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(141, 2, 25, 218, 0))
                    { SpecialChannelId = 80, SelectionGeneration = epoch }));
        }
        var full = LocalMailboxState.Empty;
        for (int i = 0; i < 100; i++)
            full = LocalMailboxRules.Deliver(sub.Id, full, $"test:{i}", new("Test", "Full", "Inbox", 1, []),
                (uint)now.ToUnixTimeSeconds()).Next;
        await using (var first = new GameSession(32, new Audit20261205Executor([])))
        {
            await Seed(first, sub with { Gameplay = sub.Gameplay with { Mailbox = full } }, 1);
            var failed = Routes(first);
            Check.Equal("Client110NoblesseRewardDeliveryFailed", (await failed.SendAsync(2004, assignments)).Outcome);
            Check.Equal(0, first.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
            Check.Equal(0, store.ReadDeliveredMails(accountName, actor.Id).Count);
            Check.Equal(0, store.ReadDeliveredMails(accountName, sub.Id).Count);
            Check.True(ReferenceEquals(board, await store.ReadNoblesseAsync(accountName, default)));
            Check.Equal("Client110NoblesseRejected", (await failed.SendAsync(1996, [])).Outcome);
        }

        now = now.AddSeconds(2);
        await using var second = new GameSession(32, new Audit20261205Executor([]));
        await Seed(second, sub, 2);
        var retry = Routes(second);
        Check.Equal("Client110NoblesseRewardDivided", (await retry.SendAsync(2004, assignments)).Outcome);
        now = now.AddMinutes(2);
        Check.Equal("Client110NoblesseRewardDivided", (await Routes(second).SendAsync(2004, assignments)).Outcome);
        var consumed = await store.ReadNoblesseAsync(accountName, default);
        Check.Equal(1, consumed.RewardDeliverySequence);
        Check.True(consumed.LootItems.IsEmpty && !consumed.LastRunSucceeded);
        var account = second.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(actor.Id, account.Selected!.Id);
        Check.Equal(account.Selected.Revision, second.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        var uids = new HashSet<Guid>();
        foreach (var recipient in account.Characters)
        {
            var mail = recipient.Gameplay.Mailbox.Mails.Single();
            Check.Equal(1, store.ReadDeliveredMails(accountName, recipient.Id).Count);
            Check.False(mail.DeliveryKey.Contains(":ts:", StringComparison.Ordinal));
            Check.Equal(1, mail.Attachments.Count(a => a.Asset.Template.TemplateId == 100051162u));
            foreach (var attachment in mail.Attachments)
                Check.True(attachment.Asset.InstanceId != Guid.Empty && uids.Add(attachment.Asset.InstanceId));
        }
        var weekly = await store.ReadWeeklyAsync(accountName, default);
        Check.Equal((byte)1, Client110AdvancedDungeonWeeklyRules.ReadUsage(weekly,
            Client110AdvancedDungeonWeeklyRules.CurrentWeek(now), actor.Id,
            Client110AdvancedDungeonWeeklyRules.NoblesseBoardFinalDungeonId).RewardUsed);

        // A new, separately completed board must not reuse the previous delivery keys.
        await store.MutateNoblesseAsync(accountName, _ => CompletedBoard(actor.Id, sub.Id) with
            { RunCounter = 2, RewardDeliverySequence = 1 }, default);
        Check.Equal("Client110NoblesseRewardDivided", (await Routes(second).SendAsync(2004, assignments)).Outcome);
        foreach (var recipient in second.Snapshot.Get<LocalAccountSnapshot>()!.Characters)
            Check.Equal(2, recipient.Gameplay.Mailbox.DeliveryReceipts.Count);
    }

    private static async Task NoblesseLegacyPartial()
    {
        const uint now = 1796500800;
        var actor = MakeTestCharacter(110, 141, 2, 1401, "Main");
        var sub = MakeTestCharacter(110, 141, 2, 1402, "Secondary") with { StorageSlot = 1 };
        var board = CompletedBoard(actor.Id, sub.Id) with { RewardRunId = Guid.Empty };
        var template = new FakeNoblesseItemTemplates().Get(100051162)!;
        var draft = new LocalSystemMailDraft("Test", "Reward", "Loot", 0, [new(template, 1, new(51000, 35))]);
        string oldKey = $"noblesse110:char:{actor.Id}:ts:{now}:seq:1";
        var mailbox = LocalMailboxRules.Deliver(actor.Id, actor.Gameplay.Mailbox, oldKey, draft, now).Next;
        actor = actor with { Gameplay = (actor.Gameplay with { Mailbox = mailbox }).MaterializePendingAssets(Guid.NewGuid) };
        await using var session = new GameSession(32, new Audit20261205Executor([]));
        var account = new LocalAccountSnapshot("cloud:1401", session.Id, 1, LocalEntryPhase.Selected, [actor, sub], actor);
        var assets = new LocalAssetsSnapshot(session.Id, 1, actor.Id, actor.Revision, []);
        await session.SubmitAsync(new SeedStateCommand(account, assets));
        var owner = new LocalCommerceOwnerScope(account.Account, session.Id, account.Epoch, actor.Id, 0);
        var store = new InMemoryClient110AdvancedDungeonStore();
        await store.MutateNoblesseAsync(account.Account, _ => board, default);
        var request = new Client110NoblesseDistribution(board, [new(actor.Id, 0, draft), new(sub.Id, 0, draft)], now + 2);
        var reassigned = request with { Mails = [new(sub.Id, 0, draft)] };
        Check.False(await reassigned.CommitAsync(session, store, owner, default));
        Check.False(await request.CommitAsync(session, store, owner with { SelectionGeneration = 1 }, default));
        using (await store.PrepareNoblesseRewardsAsync(account, assets, request, default)) { }
        Check.True(ReferenceEquals(board, await store.ReadNoblesseAsync(account.Account, default)));
        Check.True(await request.CommitAsync(session, store, owner, default));
        Check.False(await request.CommitAsync(session, store, owner, default));
        var after = session.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(oldKey, after.Selected!.Gameplay.Mailbox.Mails.Single().DeliveryKey);
        Check.Equal(actor.Revision, after.Selected.Revision);
        Check.Equal(1, after.Characters.Single(c => c.Id == sub.Id).Gameplay.Mailbox.Mails.Length);
        Check.Equal(1, (await store.ReadNoblesseAsync(account.Account, default)).RewardDeliverySequence);
    }
}
