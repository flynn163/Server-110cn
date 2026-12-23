using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110QuestClaimFlowTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN B133 quest cascade preserves a completed question and its receipt",
            () => CascadeCompletion(true));
        yield return ("110CN B133 quest cascade still clears an unfinished linked objective",
            () => CascadeCompletion(false));
        yield return ("110CN B132 quest ineligible enemy cannot block lower difficulty settlement",
            () => PendingHunt(LocalQuestKind.HuntEnemy, 1, false));
        yield return ("110CN B132 quest ineligible monster cannot block lower difficulty settlement",
            () => PendingHunt(LocalQuestKind.HuntMonster, 1, false));
        yield return ("110CN B132 quest eligible passive enemy still blocks scripted settlement",
            () => PendingHunt(LocalQuestKind.HuntEnemy, 2, true));
        yield return ("110CN B132 quest eligible monster still blocks scripted settlement",
            () => PendingHunt(LocalQuestKind.HuntMonster, 3, true));
        yield return ("110CN B131 quest room cannot borrow a lower difficulty from another destination",
            () => RoomDifficulty(123, 1, false));
        yield return ("110CN B131 quest room accepts its own minimum difficulty",
            () => RoomDifficulty(123, 2, true));
        yield return ("110CN B131 quest room preserves a separate unrestricted destination",
            () => RoomDifficulty(124, 0, true));
        yield return ("110CN B115 quest hidden child preserves level based experience for its own claim",
            () => TownChild(125, q => q));
        yield return ("110CN B115 quest hidden child preserves percentage experience for its own claim",
            () => TownChild(0, q => q with { PercentExperienceAward = 5 }));
        yield return ("110CN B115 quest parent cannot bypass a child reward choice",
            () => TownChild(0, q => q with { SelectionRewardRows = [new(new(2600001, 1))] }));
        yield return ("110CN B115 quest parent cannot skip a child gold charge",
            () => TownChild(0, q => q with { GoldRequirement = 100 }));
        yield return ("110CN B115 quest parent ignores a child choice reserved for another job",
            () => TownChild(0, q => q with { SelectionRewardRows = [new(new(2600001, 1), Job: 1)] }, automatic: true));
        yield return ("110CN B115 quest parent still clears a reward free satisfied child",
            () => TownChild(0, q => q, automatic: true));
        yield return ("110CN B111 quest inaccessible material cannot finish a collection",
            () => CollectionSource(120, false, false));
        yield return ("110CN B111 quest NPC ignores an opaque material before another usable stack",
            () => CollectionSource(65, true, false));
        yield return ("110CN B111 quest traded quick slot materials remain spendable",
            () => CollectionSource(3, false, true));
        yield return ("110CN B13 quest collection excludes locked stacks from the remaining mask",
            () => UnusableMaterials(locked: true, talk: false));
        yield return ("110CN B13 quest NPC hand-in counts only unexpired items and honors the lifetime policy",
            () => UnusableMaterials(locked: false, talk: true));
        yield return ("110CN B13 quest NPC dialogue refuses locked materials before recording a meeting",
            () => UnusableMaterials(locked: true, talk: true));
        yield return ("110CN B13 quest collection skips a locked first stack and persists exactly one claim",
            () => ClaimUsableStack(false));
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
        yield return ("110CN B13 quest MySQL locked first stack preserves its identity across claim and reconnect",
            () => ClaimUsableStack(true));
        yield return ("110CN MySQL quest 2675 atomically claims its ordinary reward and pet and survives reconnect",
            () => DuelGuidePetClaim(useMySql: true));
    }

    private static LocalQuestDefinition CollectionQuest(bool talk)
        => LocalQuestCatalog.Parse(7201, LocalGameplayRulesTests.MeetNpc.Replace("meet npc", "seeking")
            .Replace("100\n[/int data]", "2600001 2\n[/int data]")) with
        {
            Client110Verified = true,
            Kind = talk ? LocalQuestKind.SeekAndMeetNpc : LocalQuestKind.Seeking
        };

    private static Task RoomDifficulty(int dungeon, int difficulty, bool eligible)
    {
        var quest = LocalQuestCatalog.Parse(7011, LocalGameplayRulesTests.MeetNpc) with
        {
            Client110Verified = true, Kind = LocalQuestKind.ClearMap, Data = [701],
            DestinationDungeons = [123, 124], DestinationRequirements = [new(123, 2), new(124, -1)]
        };
        var catalog = new LocalGameplayRulesTests.QuestCatalog(quest);
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 1, 0, []);
        var active = LocalQuestsRules.Accept(QuestCharacter(), assets, quest, catalog);
        var result = LocalQuestsRules.AdvanceDungeon(active, assets,
            new("room", dungeon, LocalQuestDungeonEventKind.RoomCleared, MapId: 701, Difficulty: difficulty), catalog);
        Check.Equal(eligible ? 0u : 1u, LocalQuestsRules.Remaining(result, assets, quest, catalog));
        Check.Equal(eligible, result.Gameplay.Quests.Active[quest.Id].Receipts.Contains("room"));
        return Task.CompletedTask;
    }

    private static Task PendingHunt(LocalQuestKind kind, byte difficulty, bool blocks)
    {
        var quest = LocalQuestCatalog.Parse(7012, LocalGameplayRulesTests.MeetNpc) with
        {
            Client110Verified = true, Kind = kind,
            Data = kind == LocalQuestKind.HuntEnemy ? [123, 2, 80454, 3, 1] : [123, 2, 101, 1]
        };
        var catalog = new LocalGameplayRulesTests.QuestCatalog(quest);
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 1, 0, []);
        var active = LocalQuestsRules.Accept(QuestCharacter(), assets, quest, catalog);
        var room = new LocalDungeonRoom(0, 0, 701, [new(101, 20, 0)]) { PassiveObjectCodes = [80454] };
        var run = LocalDungeonState.Empty with { Definition = new(123, 1, 0, 0, 0, room) { Difficulty = difficulty } };
        Check.Equal(blocks, LocalQuestsRules.HasPendingRoomObjective(active, catalog, run, room));
        return Task.CompletedTask;
    }

    private static Task CascadeCompletion(bool answered)
    {
        var main = LocalQuestCatalog.Parse(7013, LocalGameplayRulesTests.MeetNpc) with
            { Client110Verified = true, CascadeClear = [7014] };
        var linked = LocalQuestCatalog.Parse(7014, LocalGameplayRulesTests.MeetNpc) with
            { Client110Verified = true };
        var character = QuestCharacter();
        if (answered)
        {
            linked = linked with
            {
                Kind = LocalQuestKind.Question, QuestionChoices = 2,
                NpcRangeTarget = new(100, 39, 0, 2000, 240, new string('A', 64))
            };
            var state = character.Gameplay.Quests;
            character = character with { Gameplay = character.Gameplay with
                { Quests = state with { Cleared = state.Cleared.Add(linked.Id, 2) } } };
        }
        else
        {
            character = LocalQuestsRules.Accept(character, new(Guid.NewGuid(), 1, 1, 0, []), linked,
                new LocalGameplayRulesTests.QuestCatalog(main, linked));
        }
        var result = LocalQuestsRules.MarkCompleted(character, main);
        Check.Equal((byte)1, result.Gameplay.Quests.Cleared[main.Id]);
        Check.True(!result.Gameplay.Quests.Active.ContainsKey(linked.Id));
        if (answered)
            LocalQuestQuestions.ValidateCompletion(result, linked,
                new(linked.Id, linked.Hash, 0, 22, 13, 0, []) { QuestionAnswer = 1 });
        else Check.Equal((byte)1, result.Gameplay.Quests.Cleared[linked.Id]);
        return Task.CompletedTask;
    }

    private static LocalCharacter QuestCharacter()
        => new(1, 0, "Collection", 0, 22, 1, 0, new(ImmutableDictionary<string, long>.Empty),
            39, 0, 2000, 240, 0, 0, "SYNTHETIC")
        {
            Gameplay = new([], new(0, 13, 0, 0, 156, 156, 0, 100, 80), LocalQuestState.Empty, true)
        };

    private static Task TownChild(uint experience, Func<LocalQuestDefinition, LocalQuestDefinition> configure,
        bool automatic = false)
    {
        var parent = LocalQuestCatalog.Parse(7010, LocalGameplayRulesTests.MeetNpc) with
        {
            Client110Verified = true, Kind = LocalQuestKind.QuestClear, Grade = "epic", Subtype = 2,
            Data = [7011], Children = [7011]
        };
        var child = configure(LocalQuestCatalog.Parse(7011, LocalGameplayRulesTests.MeetNpc) with
        {
            Client110Verified = true, Kind = LocalQuestKind.Seeking, Grade = "sub", Data = [], Parent = parent.Id
        });
        var catalog = new LocalGameplayRulesTests.QuestCatalog(parent, child) { Award = experience };
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 1, 0, []);
        var first = LocalQuestsRules.Accept(QuestCharacter(), assets, parent, catalog);
        var ready = LocalQuestsRules.Accept(first, assets, child, catalog);
        Check.Equal(0u, LocalQuestsRules.Remaining(ready, assets, child, catalog));
        var result = LocalQuestsRules.AutoCompleteSatisfiedTownChildren(ready, assets, parent, catalog);
        Check.Equal(automatic, result.Gameplay.Quests.Cleared.ContainsKey(child.Id));
        Check.Equal(!automatic, result.Gameplay.Quests.Active.ContainsKey(child.Id));
        Check.True(result.Gameplay.Quests.Active.ContainsKey(parent.Id));
        if (!automatic) Check.True(ReferenceEquals(ready, result));
        return Task.CompletedTask;
    }

    private static Task CollectionSource(ushort slot, bool opaque, bool traded)
    {
        var quest = CollectionQuest(opaque);
        var catalog = new LocalGameplayRulesTests.QuestCatalog(quest);
        var character = QuestCharacter();
        var empty = new LocalAssetsSnapshot(Guid.NewGuid(), 1, character.Id, 0, []);
        var actor = LocalQuestsRules.Accept(character, empty, quest, catalog);
        var template = new LocalItemTemplate(2600001, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 2, 0, 1,
            ushort.MaxValue, quest.Hash) { TradePolicy = traded ? new(1, false, quest.Hash) : null };
        var raw = new byte[119];
        if (opaque) raw[41] = 1;
        var source = new LocalItemAsset(Guid.NewGuid(), template, 2, 0, slot,
            new(0, 0) { TradeState = traded ? new(1, 1, false, quest.Hash) : null }, raw.ToImmutableArray(), []);
        var assets = empty with { Items = [source], BagExpansion = 0 };
        if (traded)
        {
            Check.Equal(0u, LocalQuestsRules.Remaining(actor, assets, quest, catalog));
            Check.Equal(source.InstanceId, LocalQuestsRules.Materials(assets, quest).Single().InstanceId);
            return Task.CompletedTask;
        }
        Check.Equal(opaque ? 514u : 1u, LocalQuestsRules.Remaining(actor, assets, quest, catalog));
        Check.Throws<InvalidDataException>(() => LocalQuestsRules.Materials(assets, quest));
        if (opaque)
            Check.Throws<InvalidDataException>(() => LocalQuestsRules.Trigger(actor, assets, quest, 0, 0, catalog));
        var usable = source with { InstanceId = Guid.NewGuid(), Slot = 66, Raw119 = new byte[119].ToImmutableArray() };
        Check.Equal(usable.InstanceId, LocalQuestsRules.Materials(assets with { Items = [source, usable] }, quest).Single().InstanceId);
        return Task.CompletedTask;
    }

    private static async Task UnusableMaterials(bool locked, bool talk)
    {
        var quest = CollectionQuest(talk);
        var catalog = new LocalGameplayRulesTests.QuestCatalog(quest);
        await using var f = await QuestCinematicTests.Fixture.Create("quest-eligibility", catalog: catalog);
        var actor = LocalQuestsRules.Accept(f.Account.Selected!, f.Assets, quest, catalog);
        var template = new LocalItemTemplate(2600001, LocalItemKind.Stackable, 65, 150, ushort.MaxValue, 2, 0, 1,
            ushort.MaxValue, quest.Hash) { PvfGiftItem = true, RelativeLifetimeSeconds = 3600 };
        var now = DateTimeOffset.UtcNow;
        LocalItemAsset Row(ushort slot, DateTimeOffset acquired, bool secure)
        {
            var grant = LocalGiftBoxRules.Grant(template, 1, acquired);
            return new(Guid.NewGuid(), template, 1, 0, slot, grant.Attributes with { Locked = secure }, grant.Raw119, []);
        }
        var unavailable = Row(65, locked ? now : now.AddHours(-2), locked);
        var eligible = Row(66, now, false);
        var assets = f.Assets with { Items = [unavailable, eligible] };
        bool saved = LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableAllItemExpirations = false;
            if (talk && locked)
                Check.Throws<InvalidDataException>(() => LocalQuestsRules.Trigger(actor, assets, quest, 0, 0, catalog));
            Check.Equal(talk ? 513u : 1u, LocalQuestsRules.Remaining(actor, assets, quest, catalog));
            Check.Throws<InvalidDataException>(() => LocalQuestsRules.Materials(assets, quest));
            LocalFixedExpirationPolicy.DisableAllItemExpirations = true;
            if (locked)
                Check.Throws<InvalidDataException>(() => LocalQuestsRules.Materials(assets, quest));
            else
            {
                var met = LocalQuestsRules.Trigger(actor, assets, quest, 0, 0, catalog);
                Check.Equal(0u, LocalQuestsRules.Remaining(met, assets, quest, catalog));
                Check.Equal(2, LocalQuestsRules.Materials(assets, quest).Length);
            }
        }
        finally { LocalFixedExpirationPolicy.DisableAllItemExpirations = saved; }
    }

    private static async Task ClaimUsableStack(bool useMySql)
    {
        var quest = CollectionQuest(false);
        var catalog = new LocalGameplayRulesTests.QuestCatalog(quest) { Award = 0 };
        await using var f = useMySql
            ? await QuestCinematicTests.Fixture.CreateMySql(catalog: catalog)
            : await QuestCinematicTests.Fixture.Create("quest-locked-materials", catalog: catalog);
        await f.Apply(new LocalQuestAcceptCommand(quest.Id), LocalGameplayStatus.Accepted);
        var template = new LocalItemTemplate(2600001, LocalItemKind.Stackable, 65, 150, ushort.MaxValue, 2, 0, 1,
            ushort.MaxValue, quest.Hash);
        var granted = LocalAssetsRules.PlanChange(f.Account, f.Assets, [], [new(template, 4, new(0, 0))], new());
        using (var write = await f.AssetsStore.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, granted, default))
        {
            write.Commit();
            f.Account = write.ProposedAccount;
            f.Assets = write.ProposedAssets;
        }
        var first = f.Assets.Items.Where(x => x.Template.TemplateId == template.TemplateId).OrderBy(x => x.Slot).First();
        var locked = LocalItemLockRules.PlanOrdinary(f.Account, f.Assets,
            new(0, first.Slot, LocalItemLockOperation.Lock, DateTimeOffset.UtcNow.ToUnixTimeSeconds())).Next;
        using (var write = await f.AssetsStore.PrepareAssetsAsync(f.Account, f.Assets, locked, default))
        {
            write.Commit();
            f.Account = write.ProposedAccount;
            f.Assets = write.ProposedAssets;
        }
        var claim = new LocalQuestCompleteCommand(quest.Id);
        await f.Apply(claim, LocalGameplayStatus.Completed);
        await f.Reconnect(Guid.NewGuid());
        await f.Apply(claim, LocalGameplayStatus.Completed);
        var retained = f.Assets.Items.Single(x => x.Template.TemplateId == template.TemplateId);
        Check.True(retained.InstanceId == first.InstanceId && retained.Attributes.Locked && retained.Count == 2);
        Check.True(f.Assets.Receipts.ContainsKey($"quest:{quest.Id}"));
        Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(quest.Id));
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
