using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalPartyDungeonStoreTests
{
    private static async Task NoblesseRewardCosts()
    {
        await using var session = new GameSession(16, new LocalPartyDungeonCoordinatorTests.Publisher());
        await using var fixture = await Fixture.Create([session.Id]);
        var store = fixture.Store;
        var token = fixture.Token;
        var account = fixture.Members.Single().Account;
        ushort actorId = account.Selected!.Id;
        using (var list = await store.PrepareSaveAsync(account, account with
            { Selected = null, Phase = LocalEntryPhase.CharacterList }, false, token))
        {
            list.Commit();
            account = list.Proposed;
        }
        var template = new LocalCharacterTemplate(0, new(ImmutableDictionary<string, long>.Empty.Add("inventory_limit", 10000)),
            new string('A', 64));
        using (var create = await store.PrepareCreateAsync(account, "NobleSecond", template, 1, token))
        {
            create.Commit();
            account = create.Proposed;
        }
        ushort secondId = account.Characters.Single(c => c.Id != actorId).Id;
        using (var select = await store.PrepareSaveAsync(account, account with
            { Selected = account.Characters.Single(c => c.Id == actorId), Phase = LocalEntryPhase.Selected }, false, token))
        {
            select.Commit();
            account = select.Proposed;
        }
        var assets = await store.ReadAssetsAsync(account, token);
        var player = new LocalPartyDungeonCoordinatorTests.Player(session);
        await player.Publish(account, assets);
        var owner = new LocalCommerceOwnerScope(account.Account, session.Id, account.Epoch, actorId, 0);
        var advanced = (IClient110AdvancedDungeonStore)store;
        var now = DateTimeOffset.UtcNow;
        var board = new Client110NoblessePersistedState
        {
            ActiveCharacterId = actorId, RoomState = 2, RunCounter = 1, LastRunSucceeded = true,
            RewardRunId = Guid.NewGuid(), RewardSlots = [new(actorId, 1), new(secondId, 1)],
            LootItems = [new(110, 1, new byte[188]), new(110, 1, new byte[188])]
        };
        await advanced.MutateNoblesseAsync(account.Account, _ => board, token);
        var mail = new LocalSystemMailDraft("Test", "Reward", "Loot", 0, [new(assets.Items.Single().Template, 1, new(0, 0))]);
        var request = new Client110NoblesseDistribution(board, [new(actorId, 0, mail), new(secondId, 0, mail)],
            checked((uint)now.ToUnixTimeSeconds()));
        async Task Verify(int count)
        {
            var cold = fixture.Cold();
            var coldAccount = await cold.ReadLocalEntryAsync(session.Id, account.Epoch, token);
            var coldAssets = await cold.ReadAssetsAsync(coldAccount, token);
            Check.Equal(actorId, coldAccount.Selected!.Id);
            Check.Equal(10u, coldAssets.Items.Single().Count);
            Check.True(LocalAssetsRules.SameAccountFacts(player.Account, coldAccount));
            Check.Equal(count, coldAccount.Selected.Gameplay.Mailbox.Mails.Length);
            Check.Equal(count, coldAccount.Characters.Single(c => c.Id == secondId).Gameplay.Mailbox.Mails.Length);
            var identifiers = coldAccount.Characters.SelectMany(c => c.Gameplay.Mailbox.Mails)
                .Select(m => m.Attachments.Single().Asset.InstanceId).ToHashSet();
            Check.False(identifiers.Contains(Guid.Empty));
            Check.Equal(count * 2, identifiers.Count);
            var persisted = await ((IClient110AdvancedDungeonStore)cold).ReadNoblesseAsync(account.Account, token);
            Check.Equal(count, persisted.RewardDeliverySequence);
            Check.Equal(count == 0, persisted.LastRunSucceeded);
            Check.Equal(2 - 2 * count, persisted.LootItems.Length);
            var weekly = await ((IClient110AdvancedDungeonStore)cold).ReadWeeklyAsync(account.Account, token);
            Check.Equal((byte)count, Client110AdvancedDungeonWeeklyRules.ReadUsage(weekly,
                Client110AdvancedDungeonWeeklyRules.CurrentWeek(now), actorId,
                Client110AdvancedDungeonWeeklyRules.NoblesseBoardFinalDungeonId).RewardUsed);
        }

        await fixture.Sql($"CREATE TRIGGER fail_noble_sub BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF OLD.id={secondId} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='secondary rollback'; END IF; END");
        try { Check.False(await request.CommitAsync(session, advanced, owner, token)); }
        finally { await fixture.Sql("DROP TRIGGER fail_noble_sub"); }
        await Verify(0);
        Check.True(await (request with { Created = request.Created + 2 }).CommitAsync(session, advanced, owner, token));
        await Verify(1);
        Check.False(await request.CommitAsync(session, advanced, owner, token));
        await Verify(1);
    }
}
