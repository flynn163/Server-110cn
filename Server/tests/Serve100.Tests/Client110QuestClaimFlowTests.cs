using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110QuestClaimFlowTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Weiyang letter acknowledges NPC progress in place and preserves hand-in after reconnect",
            WeiyangLetterHandIn);
        yield return ("110CN quest 2675 claims its ordinary reward and pet together and only once",
            () => DuelGuidePetClaim(useMySql: false));
        yield return ("110CN quest pet capacity returns error4 and preserves the pending hand-in",
            () => DuelGuidePetClaim(useMySql: false, fullPetBag: true));
        yield return ("110CN actual quest 2675 PVF prepares the scoped permanent pet 63493",
            ActualQuestPetResource);
    }

    private static async Task WeiyangLetterHandIn()
    {
        var letter = LocalQuestCatalog.Parse(8717, LocalGameplayRulesTests.MeetNpc) with
            { Client110Verified = true, Data = [2], MinimumLevel = 100, MaximumLevel = 255 };
        var other = letter with { Id = 8718, Data = [400001114] };
        var catalog = new LocalGameplayRulesTests.QuestCatalog(letter, other);
        await using var f = await QuestCinematicTests.Fixture.Create("weiyang-letter-dialogue", catalog: catalog);
        f.Progression = new LocalGameplayRulesTests.ProgressionCatalog(110);
        await f.Save(f.Account.Selected! with { Level = 110 });
        await f.Position(38, 1, 561, 234);
        await f.Apply(new LocalQuestAcceptCommand(letter.Id), LocalGameplayStatus.Accepted);
        var talk = new LocalQuestTriggerCommand(letter.Id, 0, 0);
        var progress = await f.Apply(talk, LocalGameplayStatus.Progressed);
        Check.Equal(0u, progress.Remaining);
        Check.Equal(LocalQuestReply.AckOnly, progress.QuestReply);
        Check.Equal(LocalQuestReply.Suppressed, (await f.Apply(talk, LocalGameplayStatus.Progressed)).QuestReply);
        await f.Reconnect(Guid.NewGuid());
        Check.True(f.Account.Selected!.Gameplay.Quests.Active[letter.Id].NpcMet);
        Check.True(!f.Account.Selected.Gameplay.Quests.Cleared.ContainsKey(letter.Id));
        Check.Equal(LocalQuestReply.FullProjection,
            (await f.Apply(new LocalQuestCompleteCommand(letter.Id), LocalGameplayStatus.Completed)).QuestReply);
        await f.Apply(new LocalQuestAcceptCommand(other.Id), LocalGameplayStatus.Accepted);
        Check.Equal(LocalQuestReply.FullProjection,
            (await f.Apply(new LocalQuestTriggerCommand(other.Id, 0, 0), LocalGameplayStatus.Progressed)).QuestReply);
    }

    public static IEnumerable<(string, Func<Task>)> MySqlCases()
    {
        yield return ("110CN MySQL quest 2675 atomically claims its ordinary reward and pet and survives reconnect",
            () => DuelGuidePetClaim(useMySql: true));
    }

    private static Task ActualQuestPetResource()
    {
        string? source = Environment.GetEnvironmentVariable("S9A1_CLIENT110_QUEST_PVF");
        if (string.IsNullOrWhiteSpace(source))
            return Task.CompletedTask;
        using var provider = new PvfResourceProvider(source,
            Environment.GetEnvironmentVariable("S9A1_CLIENT110_QUEST_PROFILE"), budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new LocalQuestCatalog(provider);
        Check.Equal(1, catalog.Prepare([2675]));
        var quest = catalog.Get(2675)!;
        Check.True(quest.Client110Verified && quest.UnsupportedReason is null && quest.MinimumLevel == 85);
        Check.True(quest.RewardRows.Any(row => row.Item is { Template: 63493, Count: 1 }));
        var product = catalog.FindPetReward(2675, 63493)!;
        Check.True(product is { Template: { TemplateId: 63493, Kind: LocalSpecialItemKind.Pet, WornSlot: 26, RelativeLifetimeSeconds: 0 } });
        Check.Equal("小小菜鸟", product.InitialPetName);
        Check.True(catalog.FindPetReward(2670, 63493) is null && catalog.FindPetReward(2675, 100331543) is null);
        return Task.CompletedTask;
    }

    private static async Task DuelGuidePetClaim(bool useMySql, bool fullPetBag = false)
    {
        const ushort id = 2675;
        const uint ordinaryId = 100331543;
        const uint petId = 63493;
        const uint materialId = 2600001;
        var quest = LocalQuestCatalog.Parse(id, LocalGameplayRulesTests.MeetNpc) with
        {
            Client110Verified = true, Grade = "side", Data = [323], MinimumLevel = 85, MaximumLevel = 255,
            Rewards = [new(ordinaryId, 1), new(petId, 1)],
            Materials = fullPetBag ? [new(materialId, 1)] : []
        };
        var product = new LocalGiftSpecialProduct(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet, id: petId),
            ImmutableDictionary<byte, ushort>.Empty, 0, 0, 1) { InitialPetName = "Quest pet" };
        var catalog = new ClaimCatalog(quest, product);
        await using var fixture = useMySql
            ? await QuestCinematicTests.Fixture.CreateMySql(catalog: catalog)
            : await QuestCinematicTests.Fixture.Create("client110-duel-guide-pet", catalog: catalog);
        await fixture.Save(fixture.Account.Selected! with { Level = 85 });
        await EnterRankedLobby();
        var ordinary = LocalPvfItemTemplates.Parse(ordinaryId, false, """
            [stackable type]
            `[material]` 0
            [usable job]
            `[all]`
            [/usable job]
            """, quest.Hash);
        var executor = new LocalQuestsExecutor(fixture.AssetsStore, catalog, new LocalGameplayRulesTests.ProgressionCatalog(),
            item => item == ordinaryId ? ordinary : null, new FoundationExecutor());
        var channel = new LocalChannelState(LocalChannelKind.RankedDuel, true, new(10, 4, 100, 100, 0));

        async Task EnterRankedLobby()
        {
            using var write = await fixture.EntryStore.PrepareSaveAsync(fixture.Account,
                fixture.Account with { Phase = LocalEntryPhase.Selected }, false, default);
            write.Commit();
            fixture.Account = write.Proposed;
            fixture.Assets = await fixture.AssetsStore.ReadAssetsAsync(fixture.Account, default);
        }

        async Task<LocalGameplayOutcome> Apply(SessionCommand command, LocalGameplayStatus expected, bool commit = true)
        {
            var context = fixture.Context();
            var snapshot = context.Snapshot with { Modules = context.Snapshot.Modules!.SetItem(typeof(LocalChannelState), channel) };
            var effect = await executor.ExecuteAsync(command, new(fixture.Account.OwnerGuid, snapshot), default);
            using var prepared = effect.Prepared;
            var outcome = (LocalGameplayOutcome)(prepared?.Success ?? effect).Outcome!;
            Check.True(outcome.Result == expected, $"Quest {id} expected {expected}, got {outcome.Result}: {outcome.Reason}");
            if (!outcome.Apply)
            {
                Check.True(prepared is null);
                return outcome;
            }
            if (!commit)
            {
                Check.True(prepared is not null);
                return outcome;
            }
            Check.True(prepared?.Commit() is null);
            fixture.Account = outcome.Account;
            fixture.Assets = outcome.Assets!;
            fixture.Replay = outcome.QuestReplay ?? fixture.Replay;
            return outcome;
        }

        await Apply(new LocalQuestAcceptCommand(id), LocalGameplayStatus.Accepted);
        await Apply(new LocalQuestTriggerCommand(id, 0, 0), LocalGameplayStatus.Progressed);
        if (fullPetBag)
        {
            var character = fixture.Account.Selected!;
            var (_, first, last) = LocalSpecialAssetsRules.Bag(LocalSpecialItemKind.Pet);
            var now = DateTimeOffset.UtcNow;
            var filler = LocalGiftSpecialRewards.Pet(product.Template with { TemplateId = 63494 }, now);
            var characterWithPets = character with
            {
                Gameplay = LocalSpecialAssetsRules.PlanGrant(character.Gameplay,
                    Enumerable.Repeat(filler, last - first + 1).ToImmutableArray())
            };
            var material = LocalGiftBoxRules.Grant(ordinary with { TemplateId = materialId }, 1, now);
            var seeded = LocalAssetsRules.PlanChange(fixture.Account, fixture.Assets, [], [material], new(),
                nextCharacter: characterWithPets);
            using (var write = await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account, fixture.Assets,
                characterWithPets, seeded, default))
            {
                write.Commit();
                fixture.Account = write.ProposedAccount;
                fixture.Assets = write.ProposedAssets;
            }

            string full = await fixture.ReadFactsAsync();
            var refusal = await Apply(new LocalQuestCompleteCommand(id), LocalGameplayStatus.Rejected);
            Check.Equal((ushort)4, refusal.Error);
            Check.Equal(full, await fixture.ReadFactsAsync());
            var assets = await fixture.AssetsStore.ReadAssetsAsync(fixture.Account, default);
            Check.Equal(1u, LocalItemRules.All(assets).Single(row => row.Template.TemplateId == materialId).Count);
            Check.True(!LocalItemRules.All(assets).Any(row => row.Template.TemplateId == ordinaryId));
            Check.True(!assets.Receipts.ContainsKey($"quest:{id}"));
            Check.True(fixture.Account.Selected!.Gameplay.Quests.Active.ContainsKey(id));
            return;
        }

        string ready = await fixture.ReadFactsAsync();
        await Apply(new LocalQuestCompleteCommand(id), LocalGameplayStatus.Completed, commit: false);
        Check.Equal(ready, await fixture.ReadFactsAsync());
        await Apply(new LocalQuestCompleteCommand(id), LocalGameplayStatus.Completed);
        Check.Equal(1, LocalItemRules.All(fixture.Assets).Count(row => row.Template.TemplateId == ordinaryId));
        var pet = fixture.Account.Selected!.Gameplay.SpecialAssets.Items.Single(row => row.Template.TemplateId == petId);
        Check.Equal(LocalSpecialItemKind.Pet, pet.Template.Kind);
        Check.True(pet.InstanceId != Guid.Empty && pet.Pet is { NativeSerial: > 0 });
        Check.Equal(pet.InstanceId, fixture.Assets.Receipts[$"quest:{id}"].SpecialGrants.Single().InstanceId);

        await fixture.Reconnect(Guid.NewGuid());
        await EnterRankedLobby();
        await Apply(new LocalQuestCompleteCommand(id), LocalGameplayStatus.Completed);
        Check.Equal(1, LocalItemRules.All(fixture.Assets).Count(row => row.Template.TemplateId == ordinaryId));
        Check.Equal(pet.InstanceId, fixture.Account.Selected!.Gameplay.SpecialAssets.Items.Single(row => row.Template.TemplateId == petId).InstanceId);
    }

    private sealed class ClaimCatalog(LocalQuestDefinition quest, LocalGiftSpecialProduct pet) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => id == quest.Id ? quest : null;
        public ImmutableArray<LocalQuestDefinition> All => [quest];
        public uint ExperienceReward(LocalQuestDefinition definition, byte level) => 250;
        public LocalGiftSpecialProduct? FindPetReward(ushort questId, uint templateId)
            => questId == quest.Id && templateId == pet.Template.TemplateId ? pet : null;
    }
}
