using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// 110CN Phase 1 + Phase 2 道具、礼盒、通用消耗品、188B 词条持久化与 5 大核心养成系统端到端回归测试。
/// </summary>
public static class Client110ItemsAndGrowthTests
{
    private static readonly string HashA = new('A', 64);
    private static readonly string HashB = new('B', 64);
    private static readonly string HashC = new('C', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN C2053 material option change prices, locks, cargo and limit", MaterialOptionChange);
        yield return ("110CN C1561 MistGear keeps armor films on their original slot", MistGearFilm);
        yield return ("110CN C1561 MistGear ticket targets are exact and missing mappings fail closed", MistGearTicket);
        yield return ("110CN C2053 C507 shared crystal limit and transferred options follow the selected item", CrystalRules);
        string? path = Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        string? profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if (File.Exists(path) && File.Exists(profile))
        {
            yield return ("110CN native MistGear ticket targets and dimensional crystal restrictions", () =>
            {
                using var pvf = new PvfResourceProvider(path, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
                var catalog = new Client110GrowthCatalog(pvf, new LocalPvfItemTemplates(pvf));
                var tickets = Enumerable.Range(490033220, 55).Select(id => catalog.InspectStackable((uint)id)).ToArray();
                Check.True(tickets.All(meta => meta is { Kind: Client110GrowthItemKind.MistGearTicket, MistGearTargetTemplateId: > 0 }));
                Check.Equal(55, tickets.Select(meta => meta!.MistGearTargetTemplateId).Distinct().Count());
                Check.Equal(100081074u, tickets[0]!.MistGearTargetTemplateId);
                Check.True(catalog.InspectStackable(10336286) is { RejectTransferredOptions: true, OptionChangeLimit: 0 });
                Check.True(catalog.InspectStackable(490029426) is { RejectTransferredOptions: true, OptionChangeLimit: 20 });
                Check.True(catalog.InspectStackable(10345590) is { RejectTransferredOptions: true, OptionChangeLimit: 20 });
                foreach (uint id in new uint[] { 10342929, 10342930, 10342931 })
                    Check.True(catalog.InspectStackable(id) is { RejectTransferredOptions: false, OptionChangeLimit: 20 });
                Check.True(catalog.InspectStackable(10341663) is { RejectTransferredOptions: false, OptionChangeLimit: 0 });
                return Task.CompletedTask;
            });
            yield return ("110CN C2053 material option change native tables and ring", async () =>
            {
                using var pvf = new PvfResourceProvider(path, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
                var catalog = new Client110GrowthCatalog(pvf);
                foreach (uint id in new uint[] { 109010663, 100080940, 100323087, 100390670 })
                    Check.True(catalog.FindMaterialOptionChange(id) is { Limit: 5, OptionPool.Length: 96 });
                Check.True(catalog.FindMaterialOptionChange(100051121) is null);
                await ExerciseMaterialChange(catalog);
            });
        }
        yield return ("110CN C2152 Bakal weapon effect registration", WeaponEffectRegistrationFlow);
        yield return ("110CN B126 collection extraction preserves attached armor film", () => ExtractEquipment(6, 8));
        yield return ("110CN B126 collection extraction preserves attached MistGear part", () => ExtractEquipment(19, 8));
        yield return ("110CN B126 collection extraction cannot consume an unopened slot", () => ExtractEquipment(0, 0));
        yield return ("110CN B126 collection extraction converts an accessible unfused custom epic", () => ExtractEquipment(0, 8));
        yield return ("110CN B127 MistGear exchange rejects resonance material as a target", () => MistExchange(100051162, false));
        yield return ("110CN B127 MistGear exchange rejects fully specified options without a pool", () => MistExchange(100051112, true));
        yield return ("110CN B127 MistGear exchange keeps the original UID and spends four options", () => MistExchange(100051112, false));
        yield return ("110CN B106 one-click change refuses to strip locked worn equipment", () => EquipChangeGuard(locked: true));
        yield return ("110CN B106 one-click change requires an open source slot", () => EquipChangeGuard(expansion: 0));
        yield return ("110CN B106 one-click change cannot truncate a ticket or equipment slot", () => EquipChangeGuard(wide: true));
        yield return ("110CN B106 one-click change swaps both upgrades and spends one ticket", () => EquipChangeGuard());
        yield return ("110CN B107 transmit rejects a donor-only option on a same-part target", () => TransmitMaterial(foreign: true));
        yield return ("110CN B107 transmit cannot destroy an attached film", () => TransmitMaterial(fused: true));
        yield return ("110CN B107 transmit rejects an unopened material slot", () => TransmitMaterial(closed: true));
        yield return ("110CN B107 transmit installs an eligible option and consumes only the donor", () => TransmitMaterial());
        yield return ("110CN B108 single crystal never rerolls all options for a zero ID", () => SingleCrystal(2, 0));
        yield return ("110CN B108 single crystal cannot truncate the option index", () => SingleCrystal(258, 1008));
        yield return ("110CN B108 single crystal only replaces the selected option", () => SingleCrystal(2, 1008));
        yield return ("110CN B108 crystal planner rejects incomplete selections and four locked options", CrystalSelection);
        yield return ("110CN B109 growth cannot spend tickets from unopened slots", () => GrowthTicket(97, 0));
        yield return ("110CN B109 growth rejects an unsupported ticket core", () => GrowthTicket(65, 0, true));
        yield return ("110CN B109 expanded slots support growth tickets", () => GrowthTicket(97, 8));
        yield return ("110CN B109 quick slots support growth tickets", () => GrowthTicket(3, 0));
        yield return ("110CN B109 crystal selection skips unusable stacks and never substitutes an explicit slot", CrystalStack);
        yield return ("110CN B110 flame roll cannot be applied to an identical second weapon", () => ConfirmFlame(FlameCase.Other));
        yield return ("110CN B110 flame roll keep cannot cancel another weapon's candidate", () => ConfirmFlame(FlameCase.OtherKeep));
        yield return ("110CN B110 flame roll chooses the worn UID over an identical bag slot", () => ConfirmFlame(FlameCase.Worn));
        yield return ("110CN B110 flame roll rejects a changed original option", () => ConfirmFlame(FlameCase.Changed));
        yield return ("110CN B110 flame roll is retired by a fresh selection of the same character", () => ConfirmFlame(FlameCase.Reselected));
        yield return ("110CN B110 flame roll applies once to its original weapon", () => ConfirmFlame(FlameCase.Apply));
        yield return ("110CN B110 flame roll keep clears only its own candidate", () => ConfirmFlame(FlameCase.Keep));
        yield return ("110CN Phase1 weapon clone avatar box, 110 gift tags, worn quality box, 105/110 inheritance/texture & packets",
            Phase1GiftBoxesQualityAndCraftFlow);
        yield return ("110CN Phase1 22 new Codec padding rules, C507 shifted actions (72/203/242/245/quest tickets) & consumables module",
            Phase1CodecPaddingC507ShiftsAndConsumablesFlow);
        yield return ("110CN Phase2 188B ItemRow tail 35B & Row[119]|=0x40 MistGear serialization with 100-cap 153B zero regression",
            Phase2Epic110OptionsPersistenceAnd188ByteSerialization);
        yield return ("110CN Phase2 Client110GrowthCatalog parses randomoptionleveldesign, collection pools & transformweaponavatar tables",
            Phase2GrowthCatalogEtcParsing);
        yield return ("110CN Phase2 Systems 1&2: C2012 option growth/ticket/perfect/transfer, C2013 transmit & C2082 one-click equip change (1B/11B)",
            Phase2OptionGrowthTransmitAndOneClickEquipChangeFlow);
        yield return ("110CN Phase2 Systems 3&4&5: C2053/C507 crystal lottery (+N2429), C1561 MistGear (13B/15B) & C1978 weapon clone transform (7B/3B)",
            Phase2CrystalLotteryMistGearAndWeaponCloneTransformFlow);
        yield return ("110CN Phase2 default growth option resolution, 188B ItemView fallback & unseeded C2012 growth guard",
            Phase2DefaultGrowthOptionsParsingProjectionAndGrowthFlow);
        yield return ("110CN Phase2 N2 Mode1 worn 110CN extension serialization, cross-slot flag reset & worn C2012 packet order",
            Phase2Mode1WornExtensionAndGrowthPacketOrder);
        yield return ("110CN cloud-log fixes: C507 Action 324 packed slot/list avoids overflow & C2012 works in ready SpecialLobby",
            CloudLogFixesC507Action324AndSpecialLobbyGrowthFlow);
        yield return ("110CN cloud-log fixes: C12 Party12 trailing U32 non-sentinel trim & C1722 inheritance common inventory (list=45) debit/sync",
            CloudLogFixesParty12AndInheritanceCommonInventory);
        yield return ("110CN legion/raid rewards deliver directly to bag/common-inventory first, overflow to mail on full bag, and allow SpecialLobby avatar disassembly",
            LegionDirectRewardBagFirstOverflowToMailAndAvatarDisassemblyFixes);
        yield return ("110CN dungeon drops: SecondaryDropSource isClient110, party independent drop x3 with common inventory & 110 epic drops balanced 1.5x",
            Client110DungeonEpicDropsSecondaryAndPartyIndependentFixes);
        yield return ("110CN legion & pre-bakal card flips include 105 epics & exclusive fusion equipment delivered directly to equipment bag",
            Client110LegionAndPreBakalEquipmentFlipRewardsFlow);
        yield return ("110CN C705/C706 persists ordinary bag sorting locks and respects them in C20", Client110BagSortLockAsync);
        yield return ("110CN C705/C706 personal cargo sort lock survives reload and does not stop C19", Client110PersonalCargoSortLockAsync);
        yield return ("110CN C20 permutation sort applies forward positions[oldSlot]=newSlot with zero middle gaps across bag, cargo and special bags",
            Client110PermutationSortForwardDirectionZeroGaps);
        yield return ("110CN dungeon drops, legion/raid flips & lottery pots seed native PVF option levels instead of Lv.30 fallback",
            Client110DungeonDropLegionFlipAndLotteryOptionLevelSeeding);
        yield return ("110CN cloud-log round2 fixes: pet clock lease-change non-fatal, C19 cargo empty-slot template hint & C12 advanced dungeon party",
            Client110CloudLogRound2PetClockCargoEmptyHintAndAdvancedPartyFixes);
        yield return ("110CN custom option collection: N2431 codec/entry sync, auto-collect on C26/C2012/C2013, C2135 extract, C2136 5-for-1, C2013 dict & C1561 MistGear",
            CustomOptionCollectionFullLifecycleFlow);
        yield return ("110CN mutated dimensional crystal C507 Action=343 transforms custom epic preserving exp/quality, resets upgrades on cross-slot/10343547, rejects MistGear",
            MutatedDimensionalCrystalC507Action343Flow);
        yield return ("110CN C2012 GrowType=2 option level transfer preserves material at Lv.1, swaps amplification/upgrades/sockets/fusion & skips collection",
            OptionLevelTransferPreservesMaterialAndSwapsUpgradesFlow);
        yield return ("110CN C1722 inheritance: single-choice gold/material quote, cross-weapon, Bakal 3-option raw119, unrepaired gear, unsealed [sealing], no-NPC & worn N2265",
            Client110InheritanceFullRulesAndWornSyncFlow);
        yield return ("110CN C1561 MistGear basic material (10342938) parses from epicitemexchange.etc, consumes 4 collection options (+N2431) & grants Lv.75 MistGear",
            MistGearBasicMaterial10342938Flow);
        yield return ("110CN custom option collection: unseeded/null custom epics collect via C26/C2135/C2012, personal C235 & player disassembly stall with N2431",
            CustomOptionCollectionUnseededAndExpertDisassemblyFlow);
        yield return ("110CN fame excludes cosmetic skin slots (11 aura skin, 33 pet skin), offhand weapon (24) & untagged PVF weapon/aura skins",
            CosmeticSkinSlotsAndOffhandWeaponExcludedFromFame);
        yield return ("110CN C2012 GrowType=2 & C2082 sync Seon 110 <-> 105 templates, reset downgraded material to 105 Lv.1 & clear-before-write N14",
            OptionLevelTransferAndEquipChangeSeonTemplateSyncFlow);
        yield return ("110CN C202/C256 emit lightweight N14 delta (no 26KB N13 flood), Archer multi-job gift box & C1499 stale guild filter",
            AvatarDisassemblyDeltaSyncEmblemDeltaArcherGiftAndGuildRankingFixes);
    }

    private static Task ExtractEquipment(byte group, ushort expansion)
    {
        var source = MakeEquipment(0, 41, 100051112, 14, 105,
            new LocalEpic110OptionState(123_456, 40001, 40002, 40003, 40004, IsMistGear: group == 19));
        if (group != 0)
        {
            uint film = group == 19 ? LocalMistGearRules.MistGearPartTemplateId : 100230903u;
            source = source with { Attributes = source.Attributes with { Amalgamation = new LocalAmalgamationState(film) { Group = group } } };
        }
        var (account, assets) = BuildTownSessionState(Guid.NewGuid(), [source]);
        var before = assets with { BagExpansion = expansion };
        LocalAssetsRules.Validate(before, account);
        LocalClient110GrowthPlan Plan() => LocalClient110GrowthRules.Plan(account, before,
            new LocalClient110CollectionExtractCommand(1, 100051112, 41), new CustomCollectionTestCatalog(), 1_750_000_000, 7);
        if (group != 0 || expansion == 0)
            Check.Throws<InvalidDataException>(() => Plan());
        else
        {
            var plan = Plan();
            var result = LocalItemRules.All(plan.Assets).Single();
            Check.Equal(100051162u, result.Template.TemplateId);
            Check.Equal(123_456UL, result.Attributes.Epic110Options!.OptionExp);
            foreach (ushort id in new ushort[] { 40001, 40002, 40003, 40004 })
                Check.Equal(1u, plan.Character.Gameplay.CustomOptionCollection[$"14:{id}"]);
        }
        return Task.CompletedTask;
    }

    private static Task MistExchange(uint targetId, bool missingPool)
    {
        var source = MakeEquipment(0, 9, 100051112, 14, 105, new(755_039, 40005, 40006, 40007, 40008, IsMistGear: true));
        var (account, before) = BuildTownSessionState(Guid.NewGuid(), [source]);
        var hero = account.Selected!;
        var gameplay = LocalCustomOptionCollectionRules.AddOptions(hero.Gameplay, 14, [40001, 40002, 40003, 40004]);
        hero = hero with { Gameplay = gameplay };
        account = account with { Selected = hero, Characters = [hero] };
        var catalog = new CustomCollectionTestCatalog { MissingOptions = missingPool };
        var cmd = new LocalClient110MistGearExchangeCommand(1, 9, 100051112, 0, targetId, 10, 40001, 40002, 40003, 40004, 1);
        LocalClient110GrowthPlan Plan() => LocalClient110GrowthRules.Plan(account, before, cmd, catalog, 1_750_000_000, 7);
        if (targetId != 100051112 || missingPool)
            Check.Throws<InvalidDataException>(() => Plan());
        else
        {
            var plan = Plan();
            var item = LocalItemRules.All(plan.Assets).Single();
            Check.Equal(source.InstanceId, item.InstanceId);
            Check.True(item.Attributes.Epic110Options is { IsMistGear: true, Option0: 40001, Option1: 40002, Option2: 40003, Option3: 40004 });
            Check.True(plan.Character.Gameplay.CustomOptionCollection.Values.All(n => n == 0));
        }
        return Task.CompletedTask;
    }

    private static Task MistGearFilm()
    {
        var catalog = new MutatedCrystalTestCatalog();
        var coat = MakeEquipment(0, 9, 100051112, 14, 105, new(755_039, 40005, 40006, 40007, 40008, IsMistGear: true));
        var film = new LocalAmalgamationState(100051173) { Group = 6 };
        var fused = coat with { Attributes = coat.Attributes with { Amalgamation = film } };
        var (account, before) = BuildTownSessionState(Guid.NewGuid(), [fused]);
        var hero = account.Selected!;
        var gameplay = LocalCustomOptionCollectionRules.AddOptions(hero.Gameplay, 14, [41001, 41002, 41003, 41004]);
        gameplay = LocalCustomOptionCollectionRules.AddOptions(gameplay, 15, [42001, 42002, 42003, 42004]);
        hero = hero with { Gameplay = gameplay };
        account = account with { Selected = hero, Characters = [hero] };
        var same = new LocalClient110MistGearExchangeCommand(1, 9, 100051112, 0, 100051113, 10, 41001, 41002, 41003, 41004, 1);
        var other = same with { TargetItemId = 100051114, Option0 = 42001, Option1 = 42002, Option2 = 42003, Option3 = 42004 };
        LocalClient110GrowthPlan Plan(LocalAssetsSnapshot assets, LocalClient110MistGearExchangeCommand request)
        {
            var plan = LocalClient110GrowthRules.Plan(account, assets, request, catalog, 1_750_000_000, 7);
            LocalClient110GrowthRules.ValidatePlan(account, assets, plan);
            return plan;
        }
        Check.Throws<InvalidDataException>(() => Plan(before, other));
        Check.True(gameplay.CustomOptionCollection.Values.All(n => n == 1));
        var changed = Plan(before, same);
        var row = changed.Assets.Items.Single();
        Check.Equal(film, row.Attributes.Amalgamation);
        Check.Equal(fused.InstanceId, row.InstanceId);
        Check.Equal(same.TargetItemId, row.Template.TemplateId);
        var detached = Plan(before with { Items = [coat] }, other);
        Check.Equal(other.TargetItemId, detached.Assets.Items.Single().Template.TemplateId);
        return Task.CompletedTask;
    }

    private static Task MistGearTicket()
    {
        var pairs = Client110GrowthCatalog.ParseMistGearTicketTargets("[ticket exchange]\n3600004 10510001\n3600008 10510002\n[/ticket exchange]");
        Check.Equal(10510001u, pairs[3600004]);
        Check.Equal(10510002u, pairs[3600008]);
        foreach (string bad in new[] { "1", "1 2 3", "1 x 3 4", "1 2 1 3", "1 0" })
            Check.True(Client110GrowthCatalog.ParseMistGearTicketTargets($"[ticket exchange]\n{bad}\n[/ticket exchange]").IsEmpty);

        var ticket = MakeStackable(65, 3600004, 1);
        var (account, before) = BuildTownSessionState(Guid.NewGuid(), [ticket]);
        var cmd = new LocalClient110MistGearExchangeCommand(1, 65, 3600004, 0, 10510001, 11, 1001, 1002, 1003, 1004, 0);
        LocalClient110GrowthPlan Plan(uint mappedTarget) => LocalClient110GrowthRules.Plan(account, before, cmd,
            new StubGrowthCatalog { TicketTarget = mappedTarget }, 1_750_000_000, 1);
        Check.Throws<InvalidDataException>(() => Plan(0));
        Check.Throws<InvalidDataException>(() => Plan(pairs[3600008]));
        Check.True(LocalItemRules.Same(ticket, before.Items.Single()));
        var plan = Plan(pairs[3600004]);
        LocalClient110GrowthRules.ValidatePlan(account, before, plan);
        Check.Equal(cmd.TargetItemId, plan.Assets.Items.Single().Template.TemplateId);
        return Task.CompletedTask;
    }

    private static Task CrystalRules()
    {
        var catalog = new StubGrowthCatalog();
        var options = new LocalEpic110OptionState(100_000, 1001, 1002, 1003, 1004);
        var coat = MakeEquipment(0, 9, 10510001, 14, 105, options);
        var normal = MakeStackable(65, 10336286, 2);
        var special = MakeStackable(66, 10345590, 22);
        var locking = MakeStackable(67, 10342929, 3);
        var (account, initial) = BuildTownSessionState(Guid.NewGuid(), [coat, normal, special, locking]);
        LocalClient110GrowthPlan Roll(LocalAssetsSnapshot before, ushort slot, byte mask = 0)
        {
            var cmd = new LocalClient110OptionLotteryCommand(1, 0, 9, 10510001, mask, slot);
            var plan = LocalClient110GrowthRules.Plan(account, before, cmd, catalog, 1_750_000_000, 7);
            LocalClient110GrowthRules.ValidatePlan(account, before, plan);
            return plan;
        }
        LocalEpic110OptionState State(LocalAssetsSnapshot assets) =>
            assets.Items.Single(item => item.InstanceId == coat.InstanceId).Attributes.Epic110Options!;
        var transferred = coat with { Attributes = coat.Attributes with { Epic110Options = options with { TransferredMask = 4 } } };
        var marked = initial with { Items = [transferred, normal, special, locking] };
        foreach (ushort slot in new ushort[] { 65, 66, ushort.MaxValue })
            Check.Throws<InvalidDataException>(() => Roll(marked, slot));
        Check.Equal((byte)4, State(marked).TransferredMask);
        Check.Equal((byte)4, State(Roll(marked, 67, 4).Assets).TransferredMask);
        var current = Roll(marked, 67, 1).Assets;
        Check.Equal((byte)0, State(current).TransferredMask);
        Check.Equal((byte)1, State(current).UsedCount);
        for (byte i = 2; i <= 20; i++)
        {
            current = Roll(current, 66).Assets;
            Check.Equal(i, State(current).UsedCount);
        }
        Check.Throws<InvalidDataException>(() => Roll(current, 66));
        Check.Throws<InvalidDataException>(() => Roll(current, 67, 1));
        Check.Equal(3u, current.Items.Single(row => row.InstanceId == special.InstanceId).Count);
        Check.Equal(2u, current.Items.Single(row => row.InstanceId == locking.InstanceId).Count);
        Check.Equal((byte)20, State(Roll(current, 65).Assets).UsedCount);
        Check.Equal((byte)20, JsonSerializer.Deserialize<LocalEpic110OptionState>(JsonSerializer.Serialize(State(current)))!.UsedCount);
        Check.Equal((byte)0, JsonSerializer.Deserialize<LocalEpic110OptionState>("{}")!.UsedCount);
        return Task.CompletedTask;
    }

    private static Task EquipChangeGuard(bool locked = false, ushort expansion = 8, bool wide = false)
    {
        var worn = MakeEquipment(3, 14, 10510001, 14, 105, reinforcement: 12);
        worn = worn with { Attributes = worn.Attributes with { Locked = locked } };
        var fresh = MakeEquipment(0, 41, 10510003, 14, 105, reinforcement: 3);
        var ticket = MakeStackable(65, 3600002, 2);
        var (account, assets) = BuildTownSessionState(Guid.NewGuid(), [worn, fresh, ticket]);
        var before = assets with { BagExpansion = expansion };
        LocalAssetsRules.Validate(before, account);
        var slots = Enumerable.Repeat(-1, 14).ToImmutableArray().SetItem(2, 41);
        var ids = Enumerable.Repeat(0, 14).ToImmutableArray().SetItem(2, 10510003);
        var cmd = new LocalClient110EquipChangeCommand(1, slots, ids, 0, 65);
        LocalClient110GrowthPlan Plan(LocalClient110EquipChangeCommand request) =>
            LocalClient110GrowthRules.Plan(account, before, request, new StubGrowthCatalog(), 1_750_000_000, 1);
        if (wide)
        {
            Check.Throws<InvalidDataException>(() => Plan(cmd with { TicketSlot = 65536 + 65 }));
            Check.Throws<InvalidDataException>(() => Plan(cmd with { NewEquipSlots = slots.SetItem(2, 65536 + 41) }));
        }
        else if (locked || expansion == 0)
            Check.Throws<InvalidDataException>(() => Plan(cmd));
        else
        {
            var rows = LocalItemRules.All(Plan(cmd).Assets);
            Check.True(rows.Single(x => x.InstanceId == fresh.InstanceId) is { Location: 3, Slot: 14, Attributes.Reinforcement: 12 });
            Check.True(rows.Single(x => x.InstanceId == worn.InstanceId) is { Location: 0, Slot: 41, Attributes.Reinforcement: 3 });
            Check.Equal(1u, rows.Single(x => x.InstanceId == ticket.InstanceId).Count);
        }
        return Task.CompletedTask;
    }

    private static Task TransmitMaterial(bool foreign = false, bool fused = false, bool closed = false)
    {
        var target = MakeEquipment(0, 9, 100051112, 14, 105, new(100, 40001, 40002, 40003, 40004));
        var donor = MakeEquipment(0, 41, foreign ? 100051113u : 100051112u, 14, 105,
            foreign ? new LocalEpic110OptionState(100, 41005, 41006, 41007, 41008) : new(100, 40005, 40006, 40007, 40008));
        if (fused)
            donor = donor with { Attributes = donor.Attributes with { Amalgamation = new LocalAmalgamationState(100230903) { Group = 6 } } };
        var (account, assets) = BuildTownSessionState(Guid.NewGuid(), [target, donor]);
        var before = assets with { BagExpansion = closed ? (ushort)0 : (ushort)8 };
        LocalAssetsRules.Validate(before, account);
        var command = new LocalClient110OptionTransmitCommand(1, 0, 9, target.Template.TemplateId, 1,
            41, donor.Template.TemplateId, 0, 0, 0);
        LocalClient110GrowthPlan Plan() => LocalClient110GrowthRules.Plan(account, before, command, new MutatedCrystalTestCatalog(), 1_750_000_000, 1);
        if (foreign || fused || closed)
            Check.Throws<InvalidDataException>(() => Plan());
        else
        {
            var next = Plan().Assets;
            var row = LocalItemRules.All(next).Single();
            Check.Equal(target.InstanceId, row.InstanceId);
            Check.True(row.Attributes.Epic110Options is { Option1: 40005, TransferredMask: 2 });
            Check.Equal(50_000L, next.Gold);
        }
        return Task.CompletedTask;
    }

    private static async Task SingleCrystal(uint index, ushort option)
    {
        var store = new InMemoryGrowthStore();
        var executor = new LocalClient110GrowthExecutor(store, new StubGrowthCatalog(), new SeedOnlyExecutor(),
            clock: () => 1_750_000_000, seedGenerator: () => 1);
        await using var session = new GameSession(8, executor);
        var target = MakeEquipment(0, 9, 10510001, 14, 105, new(123, 1001, 1002, 1003, 1004));
        var crystal = MakeStackable(65, 3600003, 2);
        var (account, assets) = BuildTownSessionState(session.Id, [target, crystal]);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets));
        var context = new RouteContext(session, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
            { Client110Bridge = true };
        var result = await Client110GrowthModule.HandleCrystalAction507Async(
            new(65, 0, 0, 344, 9, (index << 16) | option), 1, context, default);
        if (index > 3 || option == 0)
        {
            Check.Equal("Client110OptionCrystalRejected", result.Outcome);
            Check.True(LocalItemRules.SameAssets(assets, store.CurrentAssets));
        }
        else
        {
            Check.Equal("Client110OptionCrystalUsed", result.Outcome);
            var rows = LocalItemRules.All(store.CurrentAssets);
            Check.Equal(1u, rows.Single(r => r.InstanceId == crystal.InstanceId).Count);
            Check.True(rows.Single(r => r.InstanceId == target.InstanceId).Attributes.Epic110Options
                is { Option0: 1001, Option1: 1002, Option2: 1008, Option3: 1004, OptionExp: 123 });
            var settled = store.CurrentAssets;
            var retry = await Client110GrowthModule.HandleCrystalAction507Async(
                new(65, 0, 0, 344, 9, (index << 16) | option), 1,
                context with { NativeRequestPosition = 1, NativeRequestIsNew = false }, default);
            Check.Equal("Client110OptionCrystalRejected", retry.Outcome);
            Check.True(LocalItemRules.SameAssets(settled, store.CurrentAssets));
        }
    }

    private static Task CrystalSelection()
    {
        var target = MakeEquipment(0, 9, 10510001, 14, 105, new(123, 1001, 1002, 1003, 1004));
        var (account, assets) = BuildTownSessionState(Guid.NewGuid(), [target, MakeStackable(65, 3600003, 2)]);
        var cmd = new LocalClient110OptionLotteryCommand(1, 0, 9, 10510001, 0, 65);
        foreach (var invalid in new[] { cmd with { LockedOptionMask = 15 }, cmd with { SingleChangeSlot = 2 },
                     cmd with { SingleChangeOptionId = 1008 } })
            Check.Throws<InvalidDataException>(() =>
                LocalClient110GrowthRules.Plan(account, assets, invalid, new StubGrowthCatalog(), 1_750_000_000, 1));
        return Task.CompletedTask;
    }

    private static Task GrowthTicket(ushort slot, ushort expansion, bool invalidCore = false)
    {
        var target = MakeEquipment(0, 9, 10510001, 14, 105, new(100, 1001, 1002, 1003, 1004));
        var material = MakeEquipment(0, 10, 10510002, 14, 105, new(400, 201, 202, 203, 204));
        var ticket = MakeStackable(slot, 3600001, 2);
        if (invalidCore) ticket = ticket with { Raw119 = ticket.Raw119.SetItem(90, 1) };
        var (account, assets) = BuildTownSessionState(Guid.NewGuid(), [target, material, ticket], gold: 0);
        var before = assets with { BagExpansion = expansion };
        LocalAssetsRules.Validate(before, account);
        var cmd = new LocalClient110OptionGrowthCommand(1, 0, 9, 10510001, 10, 10510002, 0, slot, 0);
        LocalClient110GrowthPlan Plan() => LocalClient110GrowthRules.Plan(account, before, cmd, new StubGrowthCatalog(), 1_750_000_000, 1);
        if (invalidCore || slot == 97 && expansion == 0)
            Check.Throws<InvalidDataException>(() => Plan());
        else
        {
            var plan = Plan();
            LocalClient110GrowthRules.ValidatePlan(account, before, plan);
            var rows = LocalItemRules.All(plan.Assets);
            Check.Equal(2, rows.Length);
            Check.Equal(1u, rows.Single(x => x.InstanceId == ticket.InstanceId).Count);
            Check.Equal(500UL, rows.Single(x => x.InstanceId == target.InstanceId).Attributes.Epic110Options!.OptionExp);
        }
        return Task.CompletedTask;
    }

    private static Task CrystalStack()
    {
        var target = MakeEquipment(0, 9, 10510001, 14, 105, new(123, 1001, 1002, 1003, 1004));
        var broken = MakeStackable(65, 3600003, 2) with { Detail = [1] };
        var valid = MakeStackable(66, 3600003, 2);
        var closed = MakeStackable(97, 3600003, 2);
        var (account, assets) = BuildTownSessionState(Guid.NewGuid(), [target, broken, valid, closed]);
        var before = assets with { BagExpansion = 0 };
        LocalAssetsRules.Validate(before, account);
        LocalClient110GrowthPlan Plan(ushort slot) => LocalClient110GrowthRules.Plan(account, before,
            new LocalClient110OptionLotteryCommand(1, 0, 9, 10510001, 1, slot), new StubGrowthCatalog(), 1_750_000_000, 1);
        var after = LocalItemRules.All(Plan(ushort.MaxValue).Assets);
        Check.Equal(1u, after.Single(r => r.InstanceId == valid.InstanceId).Count);
        Check.Equal(2u, after.Single(r => r.InstanceId == broken.InstanceId).Count);
        Check.Equal(2u, after.Single(r => r.InstanceId == closed.InstanceId).Count);
        Check.Throws<InvalidDataException>(() => Plan(65));
        Check.Throws<InvalidDataException>(() => Plan(97));
        return Task.CompletedTask;
    }

    private enum FlameCase { Other, OtherKeep, Worn, Changed, Reselected, Apply, Keep }

    private static async Task ConfirmFlame(FlameCase scenario)
    {
        const uint template = 101001067;
        var store = new InMemoryGrowthStore();
        var catalog = new StubGrowthCatalog
        {
            BakalRules = new([], [], [], ImmutableDictionary<int, uint>.Empty, [template], [], [],
                [1, 2], [120, 181], ImmutableDictionary<byte, byte>.Empty, [], [10340761])
        };
        var executor = new LocalClient110GrowthExecutor(store, catalog, new SeedOnlyExecutor(),
            clock: () => 1_750_000_000, seedGenerator: () => 1);
        await using var session = new GameSession(8, executor);
        bool worn = scenario == FlameCase.Worn;
        var weapon = MakeEquipment(0, 9, template, 12, 105);
        weapon = weapon with
        {
            Template = weapon.Template with { Kind = LocalItemKind.Weapon, WornSlotIsNative = false },
            Location = worn ? (byte)3 : (byte)0, Slot = worn ? (ushort)12 : (ushort)9,
            Raw119 = weapon.Raw119.SetItem(0x72, 1).SetItem(0x73, 2).SetItem(0x74, 120)
        };
        var other = weapon with { InstanceId = Guid.NewGuid(), Location = 0, Slot = worn ? (ushort)12 : (ushort)10 };
        var cube = MakeStackable(65, 10340761, 2);
        var (account, assets) = BuildTownSessionState(session.Id, []);
        if (worn)
        {
            var hero = account.Selected! with { Worn = [weapon], Weapon = LocalItemRules.ToWeapon(weapon).Weapon };
            account = account with { Selected = hero, Characters = [hero] };
        }
        assets = LocalItemRules.WithItems(assets, [weapon, other, cube]);
        var town = new LocalChannelState(LocalChannelKind.Town, true);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets, town));
        var roll = await session.SubmitAsync(new LocalClient110BakalWeaponFlameRollCommand(1, weapon.Location, weapon.Slot, 65));
        Check.True(roll.Outcome is LocalClient110GrowthOutcome { StatusKind: LocalClient110GrowthStatus.Succeeded });
        var pending = session.Snapshot.Get<LocalBakalPendingRoll>()!;
        Check.Equal(weapon.InstanceId, pending.WeaponInstanceId);
        Check.Equal((byte)181, pending.CandidateOption2);
        if (scenario == FlameCase.Reselected)
            await session.SubmitAsync(new SeedCommand(store.Account, store.CurrentAssets, town with { SelectionGeneration = 1 }));
        if (scenario == FlameCase.Changed)
        {
            var changed = LocalItemRules.All(store.CurrentAssets).Select(x => x.InstanceId == weapon.InstanceId
                ? x with { Raw119 = x.Raw119.SetItem(0x72, 2).SetItem(0x73, 1) } : x);
            store.Seed(store.Account, LocalItemRules.WithItems(store.CurrentAssets, changed));
        }
        var before = store.CurrentAssets;
        ushort slot = scenario is FlameCase.Other or FlameCase.OtherKeep ? other.Slot : weapon.Slot;
        byte keep = scenario is FlameCase.Keep or FlameCase.OtherKeep ? (byte)1 : (byte)0;
        var request = new LocalClient110BakalWeaponFlameApplyCommand(2, slot, template, keep);
        var result = (LocalClient110GrowthOutcome)(await session.SubmitAsync(request)).Outcome!;
        if (scenario is FlameCase.Other or FlameCase.OtherKeep or FlameCase.Changed or FlameCase.Reselected)
        {
            Check.Equal(LocalClient110GrowthStatus.Rejected, result.StatusKind);
            Check.True(LocalItemRules.SameAssets(before, store.CurrentAssets));
            Check.Equal(pending.WeaponInstanceId, session.Snapshot.Get<LocalBakalPendingRoll>()!.WeaponInstanceId);
            return;
        }
        Check.Equal(LocalClient110GrowthStatus.Succeeded, result.StatusKind);
        var rows = LocalItemRules.All(store.CurrentAssets);
        Check.Equal(1u, rows.Single(x => x.InstanceId == cube.InstanceId).Count);
        Check.Equal((byte)120, rows.Single(x => x.InstanceId == other.InstanceId).Raw119[0x74]);
        Check.Equal(keep == 1 ? (byte)120 : (byte)181, rows.Single(x => x.InstanceId == weapon.InstanceId).Raw119[0x74]);
        var repeated = await session.SubmitAsync(request with { Sequence = 3, ApplyNewOption = 0 });
        Check.True(repeated.Outcome is LocalClient110GrowthOutcome { StatusKind: LocalClient110GrowthStatus.Rejected });
    }

    private static async Task WeaponEffectRegistrationFlow()
    {
        const uint ticketId = LocalClient110GrowthRules.BakalWeaponEffectTicketTemplate;
        const uint weaponId = 101001067;
        byte[] captured = Convert.FromHexString("00FFFFFF000000000016430401030C0041000000");
        Check.Equal(new Client110BakalWeaponEffectRequest(3, 12, 65), Client110GrowthPackets.ReadBakalWeaponEffect(captured));
        Check.Equal(new Client110BakalWeaponEffectRequest(3, 12, 65), Client110GrowthPackets.ReadBakalWeaponEffect(captured[..18]));
        byte[] invalidPadding = (byte[])captured.Clone();
        invalidPadding[^1] = 1;
        Check.Throws<ProtocolException>(() => Client110GrowthPackets.ReadBakalWeaponEffect(invalidPadding));
        Check.Throws<ProtocolException>(() => Client110GrowthPackets.ReadBakalWeaponEffect(captured[..17]));

        var store = new InMemoryGrowthStore();
        var catalog = new StubGrowthCatalog();
        var executor = new LocalClient110GrowthExecutor(store, catalog, new SeedOnlyExecutor(),
            clock: () => 1_750_000_000L, seedGenerator: () => 1);
        await using var session = new GameSession(66, executor);
        var (account, assets) = BuildTownSessionState(session.Id, []);
        var weapon = MakeEquipment(3, 12, weaponId, 12, 105, options: new LocalEpic110OptionState(123, 1, 2, 3, 4, ExtraFlags: 1));
        var raw = weapon.Raw119.ToArray();
        raw[0x72] = 1;
        raw[0x73] = 2;
        raw[0x74] = 120;
        weapon = weapon with
        {
            Template = weapon.Template with { Kind = LocalItemKind.Weapon, WornSlotIsNative = false },
            Raw119 = raw.ToImmutableArray()
        };
        var second = weapon with { InstanceId = Guid.NewGuid(), Location = 0, Slot = 9 };
        var unfinished = second with { InstanceId = Guid.NewGuid(), Slot = 10, Raw119 = second.Raw119.SetItem(0x74, 0) };
        var ticket = MakeStackable(65, ticketId, 1);
        var mold = MakeStackable(66, 490704427, 1);
        var character = account.Selected! with
        {
            Area = 1,
            Weapon = LocalItemRules.ToWeapon(weapon).Weapon,
            Worn = [weapon]
        };
        account = account with { Selected = character, Characters = [character] };
        assets = LocalItemRules.WithItems(assets, [weapon, second, unfinished, ticket, mold]);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets));

        var handlers = Client110GrowthModule.BuildCommandHandlers();
        Check.True(handlers.ContainsKey(2152), "Missing C2152 growth route");
        var handler = handlers[2152];
        var frames = new List<WirePacket>();
        var context = new RouteContext(session,
            (bytes, _) => { frames.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var request = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2152, 1, false, captured, []);

        async Task Reject(byte[] body, long expectedRevision)
        {
            frames.Clear();
            var result = await handler.HandleAsync(request with { Body = body }, context, default);
            Check.Equal("Client110BakalWeaponEffectRejected", result.Outcome);
            Check.Equal((ushort)2152, frames.Single().Opcode);
            Check.Bytes([0, 3, 0], frames[0].Body);
            Check.Equal(expectedRevision, store.CurrentAssets.Revision);
        }

        await Reject(invalidPadding, assets.Revision);
        var moldRequest = (byte[])captured.Clone();
        moldRequest[16] = 66;
        await Reject(moldRequest, assets.Revision);
        var unfinishedRequest = (byte[])captured.Clone();
        unfinishedRequest[13] = 0;
        unfinishedRequest[14] = 10;
        await Reject(unfinishedRequest, assets.Revision);

        frames.Clear();
        var applied = await handler.HandleAsync(request, context, default);
        Check.Equal("Client110BakalWeaponEffectSucceeded", applied.Outcome);
        Check.True(frames.Select(frame => frame.Opcode).SequenceEqual(new ushort[] { 14, 2152 }));
        Check.Equal((byte)3, frames[0].Body[0]);
        Check.Equal((byte)5, frames[0].Body[3 + 187]);
        Check.Bytes([1], frames[1].Body);

        var expected = weapon with { Attributes = weapon.Attributes with { BakalWeaponEffectRegistered = true } };
        var stored = LocalItemRules.All(store.CurrentAssets).Single(row => row.InstanceId == weapon.InstanceId);
        Check.True(LocalItemRules.Same(expected, stored));
        Check.True(LocalItemRules.Same(ticket, store.CurrentAssets.Items.Single(row => row.InstanceId == ticket.InstanceId)));
        Check.True(LocalItemRules.Same(mold, store.CurrentAssets.Items.Single(row => row.InstanceId == mold.InstanceId)));
        var coldAttributes = JsonSerializer.Deserialize<LocalItemAttributes>(JsonSerializer.Serialize(stored.Attributes));
        Check.Equal(stored.Attributes, coldAttributes);
        var restored = stored with { Attributes = coldAttributes! };
        Check.Equal((byte)5, Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(restored))[187]);
        var separated = restored with { Raw119 = restored.Raw119.SetItem(0x74, 0) };
        Check.Equal((byte)1, Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(separated))[187]);
        var mode1 = new PacketWriter();
        Client110EntryPackets.WriteMode1WornItem(mode1, LocalAssetsModule.EquipmentView(restored));
        Check.Bytes([1, 0, 0, 0, 5], mode1.Bytes()[^5..]);
        await Reject(captured, store.CurrentAssets.Revision);

        var bagRequest = (byte[])captured.Clone();
        bagRequest[13] = 0;
        bagRequest[14] = 9;
        frames.Clear();
        var bagApplied = await handler.HandleAsync(request with { Body = bagRequest }, context, default);
        Check.Equal("Client110BakalWeaponEffectSucceeded", bagApplied.Outcome);
        Check.Equal((byte)0, frames[0].Body[0]);
        Check.True(LocalItemRules.All(store.CurrentAssets).Single(row => row.InstanceId == second.InstanceId).Attributes.BakalWeaponEffectRegistered);
        Check.True(LocalItemRules.Same(ticket, store.CurrentAssets.Items.Single(row => row.InstanceId == ticket.InstanceId)));
    }

    private static Task MaterialOptionChange()
        => ExerciseMaterialChange(MaterialChangeCatalog());

    private static StubGrowthCatalog MaterialChangeCatalog()
    {
        const string prices = """
            [option random change limit]
            0 5
            1 -1
            [/option random change limit]
            [option random change required materials]
            0 0 3 0 4000000 10327283 500 10309021 8
            0 1 3 0 6000000 10327283 700 10309021 14
            0 2 3 0 8000000 10327283 900 10309021 20
            0 3 3 0 10000000 10327283 1100 10309021 26
            [/option random change required materials]
            [item group]
            100323087 0 0
            100323085 1 0
            [/item group]
            """;
        const string groups = "[random option type group] 53 40001 1000 40002 1000 40003 1000 40004 1000 40005 1000 [/random option type group]";
        var rules = Client110GrowthCatalog.ParseMaterialChanges(prices, groups,
            _ => string.Join("\n", Enumerable.Range(1, 4).Select(i => $"[create random option] {i} 53 -1")));
        Check.Equal(1, rules.Count);
        return new StubGrowthCatalog { MaterialChanges = rules };
    }

    private static async Task ExerciseMaterialChange(ILocalClient110GrowthCatalog catalog)
    {
        var store = new InMemoryGrowthStore();
        await using var session = new GameSession(70, new LocalClient110GrowthExecutor(store, catalog, new SeedOnlyExecutor(),
            clock: () => 1_750_000_000L, seedGenerator: () => 876));
        var ring = MakeEquipment(0, 64, 100323087, 21, 105, new(8073, 46003, 40016, 40007, 55015));
        var stone = MakeStackable(65, 10327283, 5555);
        stone = stone with { Slot = 169, Template = stone.Template with { FirstBagSlot = 121, LastBagSlot = 176, StackLimit = 99999 } };
        var soul = MakeStackable(66, 10309021, 77) with { Location = 12, Slot = 3 };
        var crystal = MakeStackable(67, 10345590, 1);
        var (account, assets) = BuildTownSessionState(session.Id, [ring, stone, soul, crystal], gold: 2_000_000);
        assets = assets with { AccountCargoCapacity = 56, AccountCargoGold = 50_000_000 };
        account = account with { AccountCargoGold = assets.AccountCargoGold };
        var cmd = new LocalClient110OptionLotteryCommand(1, 0, 64, 100323087, 0);
        void Refuse(LocalAssetsSnapshot input, byte mask = 0)
            => Check.Throws<InvalidDataException>(() => LocalClient110GrowthRules.Plan(
                account with { AccountCargoGold = input.AccountCargoGold }, input,
                cmd with { LockedOptionMask = mask }, catalog, 1_750_000_000, 876));
        Refuse(assets, 15);
        Refuse(assets with { AccountCargoGold = 1_999_999 });
        Refuse(assets with { Items = [ring, stone, crystal] });
        Refuse(assets with { Items = [ring, stone, soul with { Attributes = soul.Attributes with { Locked = true } }] });
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets), default);
        var sent = new List<WirePacket>();
        var ctx = new RouteContext(session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var handler = Client110GrowthModule.BuildCommandHandlers()[2053];
        var refused = await Client110GrowthModule.HandleCrystalAction507Async(
            new(67, 0, 0, 342, 64u << 16, 0), 0, ctx, default);
        Check.Equal("Client110OptionCrystalRejected", refused.Outcome);
        Check.Equal((ushort)507, sent.Single().Opcode);
        Check.True(LocalItemRules.SameAssets(assets, store.CurrentAssets));
        async Task<string> Send(ushort seq, byte mask, bool isNew = true, long? position = null)
        {
            sent.Clear();
            var body = new PacketWriter(21).Raw(new byte[13]).U8(0).U16(64).U32(100323087).U8(mask).Bytes();
            return (await handler.HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer,
                1, 2053, seq, false, body, body), ctx with
                { NativeRequestPosition = position ?? seq, NativeRequestIsNew = isNew }, default)).Outcome;
        }
        long total = 52_000_000;
        uint stones = 5555, souls = 77;
        byte[] masks = [0, 8, 5, 7, 0];
        for (int i = 0; i < masks.Length; i++)
        {
            int locks = i % 4;
            var prev = store.CurrentAssets.Items.Single(x => x.InstanceId == ring.InstanceId).Attributes.Epic110Options!;
            ushort sequence = (ushort)(i + 1);
            Check.Equal("Client110OptionLotterySucceeded", await Send(sequence, masks[i], position: 65536L + sequence));
            total -= 4_000_000 + locks * 2_000_000;
            stones -= (uint)(500 + locks * 200);
            souls -= (uint)(8 + locks * 6);
            var after = store.CurrentAssets;
            Check.Equal(0L, after.Gold);
            Check.Equal(total, after.AccountCargoGold);
            Check.Equal(stones, after.Items.Single(x => x.InstanceId == stone.InstanceId).Count);
            Check.Equal(souls, after.Items.Single(x => x.InstanceId == soul.InstanceId).Count);
            Check.True(LocalItemRules.Same(crystal, after.Items.Single(x => x.InstanceId == crystal.InstanceId)));
            var opt = after.Items.Single(x => x.InstanceId == ring.InstanceId).Attributes.Epic110Options!;
            Check.Equal(8073UL, opt.OptionExp);
            Check.Equal((byte)(i + 1), opt.UsedCount);
            var wireRow = Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(after.Items.Single(x => x.InstanceId == ring.InstanceId)));
            Check.Equal((byte)(i + 1), wireRow[93]);
            Check.Equal((byte)0, wireRow[153]);
            Check.Equal(4, Enumerable.Range(0, 4).Select(opt.GetOption).Distinct().Count());
            for (int j = 0; j < 4; j++)
                if ((masks[i] & (1 << j)) != 0) Check.Equal(prev.GetOption(j), opt.GetOption(j));
            Check.True(sent.Any(p => p.Opcode == 13 && p.Body[0] == 12));
            Check.True(sent.Any(p => p.Opcode == 14 && p.Body[0] == 0));
            Check.True(!sent.Any(p => p.Opcode == 2429));
            Check.Bytes([1], sent.Single(p => p.Opcode == 2053).Body);
            Check.Equal("Client110OptionLotteryRejected", await Send(sequence, masks[i], isNew: false, position: 65536L + sequence));
            Check.Bytes(Client110GrowthPackets.Rejected3B(19), sent.Single().Body);
            Check.Equal("Client110OptionLotteryRejected", await Send(sequence, masks[i], position: -1));
            Check.Equal("Client110OptionLotteryRejected", await Send(sequence, masks[i], position: sequence + 1));
            Check.True(LocalItemRules.SameAssets(after, store.CurrentAssets));
        }
        var snapshot = store.CurrentAssets;
        Refuse(assets with { Items = [snapshot.Items.Single(x => x.InstanceId == ring.InstanceId), stone, soul, crystal] });
        Check.Equal("Client110OptionLotteryRejected", await Send(6, 0));
        Check.True(LocalItemRules.SameAssets(snapshot, store.CurrentAssets));
        Check.Equal(2, sent.Count);
        Check.Equal((ushort)2053, sent[0].Opcode);
        Check.Equal((byte)0, sent[0].Body[0]);
        Check.Equal(LocalServerNoticePackets.Opcode, sent[1].Opcode);
        Check.Bytes(LocalServerNoticePackets.Announcement("这件装备的属性变更次数已用完。未扣除金币和材料。"), sent[1].Body);
    }

    internal static async Task MaterialChangeMySql()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        var store = new MySqlStateStore(lease);
        var (account, character) = await CreateGrowthCharacter(store, token);
        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var sql = db.CreateCommand();
            sql.CommandText = "UPDATE local_entry_accounts SET cargo_capacity=56,cargo_gold=5000000 WHERE account='local'";
            Check.Equal(1, await sql.ExecuteNonQueryAsync(token));
        }
        account = await store.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, token);
        var before = await store.ReadAssetsAsync(account, token);
        var ring = MakeEquipment(0, 9, 100323087, 21, 105, new(8073, 46003, 40016, 40007, 55015));
        var stone = MakeStackable(65, 10327283, 555);
        var soul = MakeStackable(66, 10309021, 77);
        var seed = LocalAssetsRules.PlanChange(account, before, [],
            [new(ring.Template, 1, ring.Attributes), new(stone.Template, 555, stone.Attributes), new(soul.Template, 77, soul.Attributes)],
            new(Gold: -before.Gold), preferQuickSlots: false);
        using (var grant = await store.PrepareGameplayChangeAsync(account, before, character, seed, token))
        {
            grant.Commit();
            account = grant.ProposedAccount;
            before = grant.ProposedAssets;
        }
        var moved = LocalAssetsRules.PlanContainerMove(account, before, new(1, 0, 66, 10309021, 0, 12, 3, 0, 0, uint.MaxValue, 0, 0)).Next;
        using (var move = await store.PrepareAssetsAsync(account, before, moved, token))
        {
            move.Commit();
            account = move.ProposedAccount;
            before = move.ProposedAssets;
        }
        var command = new LocalClient110OptionLotteryCommand(2, 0, 9, 100323087, 0);
        var plan = LocalClient110GrowthRules.Plan(account, before, command, MaterialChangeCatalog(), 1_750_000_000, 98);
        using (var rollback = await store.PrepareClient110GrowthAsync(account, before, plan, token))
            Check.Equal(1_000_000L, rollback.ProposedAccount.AccountCargoGold);
        var cold = new MySqlStateStore(lease);
        var original = await cold.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, token);
        Check.True(LocalItemRules.SameAssets(before, await cold.ReadAssetsAsync(original, token)));
        using (var write = await store.PrepareClient110GrowthAsync(account, before, plan, token))
            write.Commit();
        cold = new MySqlStateStore(lease);
        var saved = await cold.ReadLocalEntryAsync(account.OwnerGuid, account.Epoch, token);
        var after = await cold.ReadAssetsAsync(saved, token);
        Check.Equal(before.AccountRevision + 1, saved.AssetRevision);
        Check.Equal(1_000_000L, after.AccountCargoGold);
        Check.Equal(55u, after.Items.Single(x => x.Template.TemplateId == 10327283).Count);
        Check.Equal(69u, after.Items.Single(x => x.Location == 12 && x.Slot == 3).Count);
        var result = after.Items.Single(x => x.Template.TemplateId == 100323087);
        Check.Equal((byte)1, result.Attributes.Epic110Options!.UsedCount);
        Check.True(LocalItemRules.Same(plan.Assets.Items.Single(x => x.InstanceId == result.InstanceId), result));
    }

    private static async Task<(LocalAccountSnapshot, LocalCharacter)> CreateGrowthCharacter(MySqlStateStore store, CancellationToken token)
    {
        var account = await MySqlLocalEntryTests.Roster(store, Guid.NewGuid());
        var template = new LocalCharacterTemplate(0, new(ImmutableDictionary<string, long>.Empty.Add("Hp", 250)), HashA);
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "纹章事务", template, 100, token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single() }, false, token));
        var character = account.Selected!;
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account, account with
        {
            Selected = character with { Town = 38, Area = 1, Revision = character.Revision + 1 }
        }, false, token));
        character = account.Selected!;
        character = character with
        {
            Gameplay = character.Gameplay with
            {
                Initialized = true,
                Progression = character.Gameplay.Progression with { Hp = 250 }
            }
        };

        return (account, character);
    }

    internal static async Task WeaponEffectRegistrationMySql()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        var store = new MySqlStateStore(lease);
        var (account, character) = await CreateGrowthCharacter(store, token);
        var before = await store.ReadAssetsAsync(account, token);
        const uint weaponId = 101001067;
        const uint ticketId = LocalClient110GrowthRules.BakalWeaponEffectTicketTemplate;
        var weapon = MakeEquipment(0, 9, weaponId, 12, 105);
        weapon = weapon with { Template = weapon.Template with { Kind = LocalItemKind.Weapon, WornSlotIsNative = false } };
        var ticket = MakeStackable(65, ticketId, 1);
        var seed = LocalAssetsRules.PlanChange(account, before, [],
            [new(weapon.Template, 1, weapon.Attributes), new(ticket.Template, 1, ticket.Attributes)], new(), preferQuickSlots: false);
        using (var grant = await store.PrepareGameplayChangeAsync(account, before, character, seed, token))
        {
            grant.Commit();
            account = grant.ProposedAccount;
            before = grant.ProposedAssets;
        }

        // Earlier C2091 is outside this test. Seed its completed fusion lanes in this isolated schema.
        var granted = LocalItemRules.All(before).Single(row => row.Template.TemplateId == weaponId);
        await using (var connection = await fixture.Factory.OpenAsync(token))
        {
            using var sql = connection.CreateCommand();
            sql.CommandText = "UPDATE local_weapon_assets SET raw119=@core WHERE template_id=@template";
            sql.Parameters.AddWithValue("@core", granted.Raw119.SetItem(0x72, 1).SetItem(0x73, 2).SetItem(0x74, 120).ToArray());
            sql.Parameters.AddWithValue("@template", weaponId);
            Check.Equal(1, await sql.ExecuteNonQueryAsync(token));
        }
        store = new MySqlStateStore(lease);
        before = await store.ReadAssetsAsync(account, token);
        var originalWeapon = LocalItemRules.All(before).Single(row => row.Template.TemplateId == weaponId);
        var originalTicket = before.Items.Single(row => row.Template.TemplateId == ticketId);
        var command = new LocalClient110BakalWeaponEffectCommand(1, 0, originalWeapon.Slot, originalTicket.Slot);
        var catalog = new StubGrowthCatalog();
        var plan = LocalClient110GrowthRules.Plan(account, before, command, catalog, 1_750_000_000L, 1);
        using (var abandoned = await store.PrepareClient110GrowthAsync(account, before, plan, token))
        {
            var proposed = LocalItemRules.All(abandoned.ProposedAssets).Single(row => row.InstanceId == originalWeapon.InstanceId);
            Check.True(proposed.Attributes.BakalWeaponEffectRegistered);
        }

        var coldStore = new MySqlStateStore(lease);
        Check.True(LocalItemRules.SameAssets(before, await coldStore.ReadAssetsAsync(account, token)));
        using (var committed = await store.PrepareClient110GrowthAsync(account, before, plan, token))
        {
            committed.Commit();
            account = committed.ProposedAccount;
        }

        var cold = await new MySqlStateStore(lease).ReadAssetsAsync(account, token);
        var changed = LocalItemRules.All(cold).Single(row => row.InstanceId == originalWeapon.InstanceId);
        var expected = originalWeapon with { Attributes = originalWeapon.Attributes with { BakalWeaponEffectRegistered = true } };
        Check.True(LocalItemRules.Same(expected, changed));
        Check.True(LocalItemRules.Same(originalTicket, cold.Items.Single(row => row.InstanceId == originalTicket.InstanceId)));
        Check.Equal((byte)4, Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(changed))[187]);
        Check.Throws<InvalidDataException>(() => LocalClient110GrowthRules.Plan(account, cold, command, catalog, 1_750_000_000L, 1));
    }

    // ======================== Case 1: Phase 1 礼盒 / 装扮 / 品级箱 / 继承与材质 ========================

    private static Task Phase1GiftBoxesQualityAndCraftFlow()
    {
        // 1) 110CN 稀有克隆武器装扮选择礼盒（无 [avatar type select] 段，且带 [force insert avatar option] + 双 M socket）
        const string weaponCloneBoxScript = """
            [name]
            `稀有克隆武器装扮礼盒`
            [grade]
            4
            [rarity]
            4
            [usable job]
            `[all]`
            [/usable job]
            [minimum level]
            1
            [stackable type]
            `[booster selection]` 0
            [booster selection num]
            1
            [booster category num]
            1 1
            [booster select category]
            0 0
            [avatar]
            10000001 1 3 0
            [/avatar]
            [/booster select category]
            [force insert avatar option]
            1
            [/force insert avatar option]
            """;
        const string swordmanCloneWeaponEqu = """
            [name]
            `稀有克隆武器装扮(鬼剑士)`
            [grade]
            1
            [rarity]
            4
            [usable job]
            `[swordman]`
            [/usable job]
            [minimum level]
            1
            [equipment type]
            `[weapon avatar]` 0
            [durability]
            100
            [avatar emblem socket num]
            2
            [emblem socket default]
            `[M socket]` `[M socket]`
            [/emblem socket default]
            [avatar select ability]
            0 `[SKILL_LEVEL]` `[swordman]` 1 1
            [/avatar select ability]
            """;
        const string archerCloneWeaponEqu = """
            [name]
            `稀有克隆武器装扮(弓箭手)`
            [grade]
            1
            [rarity]
            4
            [usable job]
            `[archer]`
            [/usable job]
            [minimum level]
            1
            [equipment type]
            `[weapon avatar]` 0
            [durability]
            100
            """;

        var parsedBox110 = LocalCashAvatarCatalog.ParseAvatarBox(
            490710500u,
            weaponCloneBoxScript,
            HashA,
            id => id == 10000001u ? (swordmanCloneWeaponEqu, HashB) : (archerCloneWeaponEqu, HashC),
            ImmutableDictionary<uint, ImmutableDictionary<byte, ushort>>.Empty,
            isClient110: true);
        Check.Equal(490710500u, parsedBox110.Source.TemplateId);
        Check.True(parsedBox110.Categories.Length >= 1 && parsedBox110.Categories.Sum(c => c.Products.Length) >= 1,
            "110CN weapon clone avatar box without [avatar type select] must parse categories and products");
        Check.Throws<InvalidDataException>(() => LocalCashAvatarCatalog.ParseAvatarBox(
            490710500u,
            weaponCloneBoxScript,
            HashA,
            id => id == 10000001u ? (swordmanCloneWeaponEqu, HashB) : (archerCloneWeaponEqu, HashC),
            ImmutableDictionary<uint, ImmutableDictionary<byte, ushort>>.Empty,
            isClient110: false));

        // 2) 穿戴栏 (TargetList = 3) 使用品级调整箱 (含最高品级箱)
        var (account, assets, wornArmor, kaleidoBox) = BuildWornQualityBoxFixture();
        var qualityCatalog = new StubQualityBoxCatalog(kaleidoBox.Template, wornArmor.Template, isHighest: true);
        var qbCmd = new LocalQualityBoxCommand(Sequence: 1, TargetSlot: 14, TargetTemplate: wornArmor.Template.TemplateId,
            SourceSlot: 65, Mode: 0, Opcode: 81) { TargetList = 3 };
        var qbPlan = LocalQualityBoxRules.Plan(account, assets, qbCmd, qualityCatalog, now: 1_750_000_000L, seed: 123456u);
        var updatedWorn = qbPlan.Assets.Worn.Single(r => r.Slot == 14);
        Check.Equal(LocalQualityBoxRules.TopSeed, updatedWorn.Attributes.QualitySeed);
        Check.True(LocalItemRules.All(qbPlan.Assets).All(r => !(r.Location == 0 && r.Slot == 65)),
            "Quality box must be consumed after adjusting worn armor");

        // 3) 110CN 协议编解码：C1722(23B) / ACK1722(15B) / C1538(20B) / ACK595(8B)
        byte[] c1722 = new PacketWriter(23)
            .U16(9).U32(100001u)     // donor bag coat
            .U16(14).U32(105001u)    // target worn coat
            .I32(-1).I32(0)
            .U8(0).U8(3).U8(0)
            .Bytes();
        var inhReq = Client110FestivalItemsPackets.ReadInheritance110(c1722);
        Check.Equal((ushort)14, inhReq.TargetSlot);
        Check.Equal(105001u, inhReq.TargetTemplateId);
        Check.Equal((byte)3, inhReq.TargetList);
        Check.Equal((ushort)9, inhReq.SourceSlot);
        Check.Equal(100001u, inhReq.SourceTemplateId);
        Check.Equal((byte)0, inhReq.SourceList);

        byte[] ack1722 = Client110FestivalItemsPackets.InheritanceAccepted15(9, 100001u, 0, 14, 105001u, 3);
        Check.Equal(15, ack1722.Length);
        Check.Equal((byte)1, ack1722[0]);
        Check.Equal((ushort)9, BinaryPrimitives.ReadUInt16LittleEndian(ack1722.AsSpan(1, 2)));
        Check.Equal(100001u, BinaryPrimitives.ReadUInt32LittleEndian(ack1722.AsSpan(3, 4)));
        Check.Equal((byte)0, ack1722[7]);
        Check.Equal((ushort)14, BinaryPrimitives.ReadUInt16LittleEndian(ack1722.AsSpan(8, 2)));
        Check.Equal(105001u, BinaryPrimitives.ReadUInt32LittleEndian(ack1722.AsSpan(10, 4)));
        Check.Equal((byte)3, ack1722[14]);

        byte[] c1538 = new PacketWriter(20).U16(14).U8(3).U8(2).I32(-1).U32(0u).U32(0u).U32(0u).Bytes();
        var texReq = Client110FestivalItemsPackets.ReadTexture110(c1538);
        Check.Equal((ushort)14, texReq.Slot);
        Check.Equal((byte)3, texReq.List);
        Check.Equal((byte)2, texReq.Texture);

        byte[] ack595 = Client110FestivalItemsPackets.CardUpgradeAccepted8(upgraded: true, templateId: 490714347u, level: 2, extra: 0);
        Check.Equal(8, ack595.Length);
        Check.Equal((byte)1, ack595[0]);
        Check.Equal((byte)1, ack595[1]);
        Check.Equal(490714347u, BinaryPrimitives.ReadUInt32LittleEndian(ack595.AsSpan(2, 4)));
        Check.Equal((byte)2, ack595[6]);
        Check.Equal((byte)0, ack595[7]);

        return Task.CompletedTask;
    }

    // ======================== Case 2: Codec 22 条裁剪 + C507 漂移 + 通用消耗品路由 ========================

    private static async Task Phase1CodecPaddingC507ShiftsAndConsumablesFlow()
    {
        // 1) 验证全部新增 Phase 1 + Phase 2 C2S 零填充裁剪
        (ushort Opcode, int ExactLength)[] cases =
        [
            // Phase 1 定长
            (102, 3), (202, 6), (206, 8), (462, 18), (501, 2), (781, 1),
            (1302, 24), (1538, 20), (1650, 39), (1722, 23), (1788, 29), (1800, 1), (1818, 21),
            // Phase 2 定长
            (1561, 34), (1978, 36), (2012, 37), (2013, 38), (2053, 21), (2054, 20), (2082, 130), (2135, 8), (2136, 12), (2158, 36)
        ];
        foreach (var (opcode, exact) in cases)
        {
            int bs = Client110PacketCrypto.BlockSize(opcode);
            int rem = exact % bs;
            int pad = rem == 0 ? 0 : bs - rem;
            if (pad == 0) continue; // 恰好对齐 block 的请求本身无 padding
            byte[] raw = new byte[exact + pad];
            raw[0] = 0x01;
            raw[exact - 1] = 0x2A;
            var trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, opcode, raw);
            Check.Equal(exact, trimmed.Length);
            Check.Equal((byte)0x2A, trimmed[exact - 1]);

            // 尾随非零字节不得误截断
            byte[] dirty = (byte[])raw.Clone();
            dirty[exact] = 0x7F;
            var kept = Client110PacketCodec.TrimKnownC2SPadding(1, opcode, dirty);
            Check.Equal(raw.Length, kept.Length);
        }

        // Phase 1 变长裁剪验证：C256 (1+6n, n=2 -> 13B padded to 16B) & C595 (4+3n, n=1 -> 7B padded to 8B)
        byte[] raw256 = new byte[16];
        raw256[0] = 2;
        raw256[12] = 0x33;
        Check.Equal(13, Client110PacketCodec.TrimKnownC2SPadding(1, 256, raw256).Length);
        byte[] raw595 = new byte[8];
        raw595[3] = 1;
        raw595[6] = 0x44;
        Check.Equal(7, Client110PacketCodec.TrimKnownC2SPadding(1, 595, raw595).Length);

        // 2) 验证 C507 全部 110CN 漂移 Action ID 与 Client110ConsumablesModule 路由
        var executor = new Phase1StubExecutor();
        await using var session = new GameSession(64, executor);
        var (account, assets) = BuildTownSessionState(session.Id, [
            MakeStackable(65, 2600050u, 2), // mileage
            MakeStackable(66, 490708638u, 1), // damage font
            MakeStackable(67, 2600040u, 1), // background
            MakeStackable(68, 490709900u, 1), // battle pass exp
            MakeStackable(69, 2600070u, 1)  // quest ticket
        ]);
        await session.SubmitAsync(new SeedCommand(account, assets));

        var festivalHandlers = Client110FestivalItemsModule.BuildCommandHandlers(
            Client110FestivalCatalog.Empty,
            collectBoxes: null,
            clock: () => DateTimeOffset.UtcNow,
            battlePass: null,
            commerce: null,
            quests: null,
            unlockSpecialChannelQuests: false,
            battlePassExpCatalog: new StubBattlePassExpCatalog(490709900u),
            backgroundCatalog: new StubBackgroundCatalog(2600040u));

        var consumablesHandlers = Client110ConsumablesModule.BuildCommandHandlers(new EmptyServiceProvider());
        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        async Task<RouteResult> Send507(ushort slot, uint action, ushort seq)
        {
            sent.Clear();
            byte[] body = new PacketWriter(19).U16(slot).U8(0).U32(0).U32(action).U32(0).U32(0).Bytes();
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 507, seq, false, body, body);
            return await festivalHandlers[507].HandleAsync(pkt, MakeCtx(), CancellationToken.None);
        }

        // Action 73 (110CN 漂移后的里程道具) & Action 72 (兼容)
        var r73 = await Send507(65, 73, 1);
        Check.Equal("Client110MileageItemUsed", r73.Outcome);
        Check.True(executor.LastCommand is LocalMileageItemCommand { Slot: 65, Action: 72 });

        // Action 200 (110CN 漂移后的伤害字体)
        var r200 = await Send507(66, 200, 2);
        Check.Equal("Client110DamageFontUsed", r200.Outcome);
        Check.True(executor.LastCommand is LocalDamageFontUseCommand { Slot: 66, Action: 203 });

        // Action 239 (110CN 背景解锁) + Action 242 对背景解锁/战令经验无冲突智能分流 + Action 245
        var r239Bg = await Send507(67, 239, 3);
        Check.Equal("Client110BackgroundUnlocked", r239Bg.Outcome);
        Check.True(executor.LastCommand is LocalBackgroundUnlockCommand { Slot: 67, Action: 242 });

        var r242Bg = await Send507(67, 242, 4);
        Check.Equal("Client110BackgroundUnlocked", r242Bg.Outcome);
        Check.True(executor.LastCommand is LocalBackgroundUnlockCommand { Slot: 67, Action: 242 });

        var r242Bp = await Send507(68, 242, 5);
        Check.Equal("Client110BattlePassExperienceItemUsed", r242Bp.Outcome);
        Check.True(executor.LastCommand is LocalBattlePassExperienceItemCommand { Slot: 68, Action: 245 });

        var r245Bp = await Send507(68, 245, 6);
        Check.Equal("Client110BattlePassExperienceItemUsed", r245Bp.Outcome);
        Check.True(executor.LastCommand is LocalBattlePassExperienceItemCommand { Slot: 68, Action: 245 });

        // Action 77 / 99 / 101 / 171 / 181 / 183 / 241 全部任务完成券漂移表
        foreach (uint qtAction in new uint[] { 77, 99, 101, 171, 181, 183, 241 })
        {
            var rQt = await Send507(69, qtAction, (ushort)(10 + qtAction));
            Check.Equal("Client110QuestTicketUsed", rQt.Outcome);
            Check.True(executor.LastCommand is LocalQuestTicketCommand { Slot: 69 });
            var ack507 = sent.Single(p => p.Class == 1 && p.Opcode == 507);
            Check.Equal(8, ack507.Body.Length);
            Check.Equal(qtAction, BinaryPrimitives.ReadUInt32LittleEndian(ack507.Body.AsSpan(4, 4)));
            Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 37), "Quest ticket must emit N37 refresh");
        }

        // C595 卡片升级返回 8B ACK595 + 188B N14；C1302 静默吸收
        sent.Clear();
        byte[] c595Body = new PacketWriter(7).U8(0).U16(65).U8(1).U8(0).U16(66).Bytes();
        var pkt595 = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 595, 300, false, c595Body, c595Body);
        var r595 = await consumablesHandlers[595].HandleAsync(pkt595, MakeCtx(), CancellationToken.None);
        Check.Equal("Client110CardUpgradeUpgraded", r595.Outcome);
        var ack595Pkt = sent.Single(p => p.Class == 1 && p.Opcode == 595);
        Check.Equal(8, ack595Pkt.Body.Length);
        Check.Equal((byte)1, ack595Pkt.Body[0]);
        Check.Equal((byte)1, ack595Pkt.Body[1]);
        Check.Equal(490714347u, BinaryPrimitives.ReadUInt32LittleEndian(ack595Pkt.Body.AsSpan(2, 4)));

        sent.Clear();
        byte[] c1302Body = [0, 0, 0, 0];
        var pkt1302 = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1302, 301, false, c1302Body, c1302Body);
        var r1302 = await consumablesHandlers[1302].HandleAsync(pkt1302, MakeCtx(), CancellationToken.None);
        Check.Equal("Client110StatDistributionObserved", r1302.Outcome);
        Check.Equal(0, sent.Count);
    }

    // ======================== Case 3: 188B 尾 35B 词条与星辰百变序列化（100 级零回归） ========================

    private static Task Phase2Epic110OptionsPersistenceAnd188ByteSerialization()
    {
        var opt = new LocalEpic110OptionState(
            OptionExp: 755_039UL,
            Option0: 101,
            Option1: 202,
            Option2: 303,
            Option3: 404,
            TransferredMask: 0b0100,
            IsMistGear: true,
            ExtraFlags: 0x01)
        {
            Option4 = 0,
            Option5 = 0,
            UsedCount = 2,
            SpecialEquipMode = 1,
            TransformationFlag = 3
        };

        var attr110 = new LocalItemAttributes(500_000u, 35) { Epic110Options = opt };
        string json110 = JsonSerializer.Serialize(attr110);
        var restored = JsonSerializer.Deserialize<LocalItemAttributes>(json110)!;
        Check.Equal(opt, restored.Epic110Options);

        // 100 级装备 JSON 零变更：Epic110Options 为 null 时不输出该字段
        var attr100 = new LocalItemAttributes(500_000u, 35);
        string json100 = JsonSerializer.Serialize(attr100);
        Check.True(!json100.Contains("Epic110Options", StringComparison.Ordinal),
            "100-cap attributes JSON must omit Epic110Options when null");

        var item110 = MakeEquipment(location: 0, slot: 9, templateId: 10510001u, wornSlot: 14, minLevel: 105, options: opt);
        var view110 = LocalAssetsModule.ItemView(item110);
        Check.True(view110.Client110Extension is not null, "ItemView must project Client110Extension");

        // 100 级 153B ItemRow 完全不受影响
        byte[] row153 = LocalAssetsPackets.ItemRow(view110);
        Check.Equal(153, row153.Length);
        Check.Equal((byte)0, (byte)(row153[119] & 0x40));

        // 110CN 188B ItemRow 逐字节验证
        byte[] row188 = Client110AssetsPackets.ItemRow(view110);
        Check.Equal(188, row188.Length);
        Check.Equal((byte)0x40, (byte)(row188[119] & 0x40));
        Check.Equal((byte)0, row153[93]);
        Check.Equal((byte)2, row188[93]);
        Check.Equal((byte)0, row188[153]);
        Check.Equal((ushort)101, BinaryPrimitives.ReadUInt16LittleEndian(row188.AsSpan(154, 2)));
        Check.Equal((ushort)202, BinaryPrimitives.ReadUInt16LittleEndian(row188.AsSpan(156, 2)));
        Check.Equal((ushort)303, BinaryPrimitives.ReadUInt16LittleEndian(row188.AsSpan(158, 2)));
        Check.Equal((ushort)404, BinaryPrimitives.ReadUInt16LittleEndian(row188.AsSpan(160, 2)));
        Check.Equal((byte)0b0100, row188[166]);
        Check.Equal(755_039UL, BinaryPrimitives.ReadUInt64LittleEndian(row188.AsSpan(167, 8)));
        Check.Equal((byte)1, row188[185]);
        Check.Equal((byte)3, row188[186]);
        Check.Equal((byte)0x01, row188[187]);

        return Task.CompletedTask;
    }

    // ======================== Case 4: Client110GrowthCatalog .etc 解析验证 ========================

    private static Task Phase2GrowthCatalogEtcParsing()
    {
        // 1) 内置实证经验曲线核验
        var def = Client110GrowthCatalog.Default;
        Check.Equal(3UL, def.ExpForLevel(1, isSeon110: false));
        Check.Equal(755_039UL, def.Lv75Exp);
        Check.Equal(2_808_799UL, def.ExpForLevel(80, isSeon110: false));
        Check.Equal(2_808_799UL, def.ExpForLevel(1, isSeon110: true));
        Check.Equal(46_064_304UL, def.ExpForLevel(40, isSeon110: true));
        Check.Equal(75, def.LevelForExp(755_039UL, isSeon110: false));
        Check.Equal(40, def.LevelForExp(46_064_304UL, isSeon110: true));

        // 2) 解析 randomoptionleveldesign.etc 原厂格式样本（使用自定义可区分值验证真实解析非回退）
        const string levelEtc = """
            [random option limit exp]
            0 2808799
            110 46064304
            [/random option limit exp]
            [random option level design info]
            0
            1 3
            75 755039
            80 2808799
            [/random option level design info]
            [random option level design info]
            110
            1 2808799
            40 46064304
            [/random option level design info]
            """;
        var parsedLevels = Client110GrowthCatalog.ParseLevelTables(levelEtc);
        Check.Equal(755_039UL, parsedLevels.Level105Exp[75]);
        Check.Equal(2_808_799UL, parsedLevels.Max105Exp);
        Check.Equal(46_064_304UL, parsedLevels.MaxSeon110Exp);

        // 3) 解析 newrandomoptionmodifycollection.etc 原厂格式样本
        const string collectionEtc = """
            [type]
            `coat`
            [option]
            1001 -1 -1 -1 -1 `common`
            1002 -1 -1 -1 -1 `common`
            2001 10510001 -1 -1 -1 `unique`
            [/option]
            [/type]
            """;
        var parsedCol = Client110GrowthCatalog.ParseCollections(collectionEtc);
        Check.True(parsedCol.CommonBySlot[14].SequenceEqual(new ushort[] { 1001, 1002 }));
        Check.True(parsedCol.UniqueByTemplate[10510001u].SequenceEqual(new ushort[] { 2001 }));

        // 4) 解析 transformweaponavatar.etc 样本（含弓箭手）
        const string weaponCloneEtc = """
            [Material Weapon]
            50000001 50000002
            [/Material Weapon]
            [Weapon Random]
            [job]
            `swordman`
            [list]
            50000101 50000102 50000103
            [/list]
            [/Weapon Random]
            [Weapon Random]
            [job]
            `archer`
            [list]
            50000201 50000202
            [/list]
            [/Weapon Random]
            """;
        var parsedWc = Client110GrowthCatalog.ParseWeaponClones(weaponCloneEtc);
        Check.True(parsedWc.MaterialWeapons.Contains(50000001u));
        Check.True(parsedWc.TargetsByJob[0].SequenceEqual([50000101u, 50000102u, 50000103u]));
        Check.True(parsedWc.TargetsByJob[16].SequenceEqual([50000201u, 50000202u]));

        return Task.CompletedTask;
    }

    // ======================== Case 7: 105/110 装备默认词条解析、188B 兜底投影与未初始化成长事务 ========================

    private static async Task Phase2DefaultGrowthOptionsParsingProjectionAndGrowthFlow()
    {
        // 1) ParseEquipmentMeta: 105 固定史诗 / 共鸣灵力材料 / [import ability script] 跟随 / 100 级普通装备
        const string fixedEqu = """
            [minimum level]
            105
            [create random option]
            1 -1 7
            [create random option]
            2 -1 8
            [create random option]
            3 -1 44036
            [create random option]
            4 -1 40003
            """;
        var fixedMeta = Client110GrowthCatalog.ParseEquipmentMeta(fixedEqu);
        Check.True(fixedMeta.HasGrowthOptions && !fixedMeta.OnlyGrowthMaterial && fixedMeta.HasFixedOptions);
        Check.Equal((ushort)7, fixedMeta.FixedOption0);
        Check.Equal((ushort)8, fixedMeta.FixedOption1);
        Check.Equal((ushort)44036, fixedMeta.FixedOption2);
        Check.Equal((ushort)40003, fixedMeta.FixedOption3);

        const string resonanceEqu = """
            [create random option] 1 -1 39997
            [create random option] 2 -1 39998
            [create random option] 3 -1 39999
            [create random option] 4 -1 40000
            [new random option only growth]
            """;
        var resonanceMeta = Client110GrowthCatalog.ParseEquipmentMeta(resonanceEqu);
        Check.True(resonanceMeta.HasGrowthOptions && resonanceMeta.OnlyGrowthMaterial);
        Check.Equal((ushort)39997, resonanceMeta.FixedOption0);
        Check.Equal((ushort)40000, resonanceMeta.FixedOption3);

        const string customChildEqu = """
            [minimum level] 105
            [import ability script] 100080937 `character/common/jacket/harmor/100080937.equ`
            """;
        const string customBaseEqu = """
            [create random option] 1 2001 0
            [create random option] 2 2002 0
            [create random option] 3 2003 0
            [create random option] 4 2004 0
            """;
        var customMeta = Client110GrowthCatalog.ParseEquipmentMeta(customChildEqu,
            (id, _) => id == 100080937u ? customBaseEqu : null);
        Check.True(customMeta.HasGrowthOptions && !customMeta.HasFixedOptions && !customMeta.OnlyGrowthMaterial);
        Check.Equal(100080937u, customMeta.ImportedTemplateId);

        var legacyMeta = Client110GrowthCatalog.ParseEquipmentMeta("[minimum level] 100\n[rarity] 4");
        Check.True(!legacyMeta.HasGrowthOptions && !legacyMeta.OnlyGrowthMaterial);

        // 2) LocalAssetsModule.ItemView + 188B 编码兜底：历史存档 Epic110Options == null 的 105/110 装备自动带真实词条与保底经验
        var catalog = new StubGrowthCatalog();
        var fixedCoat = MakeEquipment(3, 14, 100090737u, 14, 105, options: null);
        var resonanceCoat = MakeEquipment(0, 16, 100051162u, 14, 105, options: null);
        var resonanceCoat2 = MakeEquipment(0, 19, 100051162u, 14, 105, options: null);
        var seonWeapon = MakeEquipment(3, 12, 101031118u, 12, 110, options: null);
        var customCoat = MakeEquipment(0, 17, 100051112u, 14, 105, options: null);
        var legacyEquip = MakeEquipment(0, 18, 100000001u, 14, 100, options: null);

        LocalAssetsModule.ConfigureClient110GrowthCatalog(catalog);
        try
        {
            byte[] fixedRow = Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(fixedCoat));
            Check.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(fixedRow.AsSpan(154, 2)));
            Check.Equal((ushort)8, BinaryPrimitives.ReadUInt16LittleEndian(fixedRow.AsSpan(156, 2)));
            Check.Equal((ushort)44036, BinaryPrimitives.ReadUInt16LittleEndian(fixedRow.AsSpan(158, 2)));
            Check.Equal((ushort)40003, BinaryPrimitives.ReadUInt16LittleEndian(fixedRow.AsSpan(160, 2)));
            Check.Equal(catalog.ExpForLevel(30, isSeon110: false), BinaryPrimitives.ReadUInt64LittleEndian(fixedRow.AsSpan(167, 8)));

            byte[] seonRow = Client110AssetsPackets.ItemRow(LocalAssetsModule.ItemView(seonWeapon));
            Check.Equal((ushort)505, BinaryPrimitives.ReadUInt16LittleEndian(seonRow.AsSpan(154, 2)));
            Check.Equal((ushort)40022, BinaryPrimitives.ReadUInt16LittleEndian(seonRow.AsSpan(160, 2)));
            Check.Equal(catalog.ExpForLevel(1, isSeon110: true), BinaryPrimitives.ReadUInt64LittleEndian(seonRow.AsSpan(167, 8)));

            // 自定义史诗两次投影确定性一致且 4 词条互不重复
            var customView1 = LocalAssetsModule.ItemView(customCoat).Client110Extension!;
            var customView2 = LocalAssetsModule.ItemView(customCoat).Client110Extension!;
            Check.Equal(customView1.Option0, customView2.Option0);
            Check.Equal(customView1.Option1, customView2.Option1);
            Check.Equal(customView1.Option2, customView2.Option2);
            Check.Equal(customView1.Option3, customView2.Option3);
            var distinctCustom = new HashSet<ushort> { customView1.Option0, customView1.Option1, customView1.Option2, customView1.Option3 };
            Check.Equal(4, distinctCustom.Count);
            Check.True(!distinctCustom.Contains(0));

            // 100 级普通装备零污染
            Check.True(LocalAssetsModule.ItemView(legacyEquip).Client110Extension is null);
        }
        finally
        {
            LocalAssetsModule.ConfigureClient110GrowthCatalog(null);
        }

        // 3) C2012 成长事务：未初始化的 105 固定史诗吃共鸣灵力上衣后，保留 4 固定词条且经验增长；共鸣材料作主槽被拒绝
        var store = new InMemoryGrowthStore();
        var executor = new LocalClient110GrowthExecutor(store, catalog, new SeedOnlyExecutor(), clock: () => 1_750_000_000L, seedGenerator: () => 999);
        await using var session = new GameSession(66, executor);

        var (account, assets) = BuildTownSessionState(
            session.Id,
            [fixedCoat, resonanceCoat, resonanceCoat2],
            gold: 5_000_000L);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets), CancellationToken.None);

        // 3a) 共鸣灵力上衣 (slot=16) 不能作为主槽目标吃另一件共鸣灵力上衣 (slot=19)
        var badTargetEffect = await session.SubmitAsync(
            new LocalClient110OptionGrowthCommand(1, TargetList: 0, TargetSlot: 16, TargetItemId: 100051162u,
                MaterialSlot: 19, MaterialItemId: 100051162u, GrowType: 0, TicketSlot: 0, IsPerfectOrTransfer: 0),
            CancellationToken.None);
        var badTargetOutcome = (LocalClient110GrowthOutcome)badTargetEffect.Outcome!;
        Check.Equal(LocalClient110GrowthStatus.Rejected, badTargetOutcome.StatusKind);
        Check.True(badTargetOutcome.Reason is not null && badTargetOutcome.Reason.Contains("Only-growth", StringComparison.OrdinalIgnoreCase),
            $"Expected Only-growth rejection reason, got: {badTargetOutcome.Reason}");

        // 3b) 穿戴的未初始化双面星云皮大衣吃背包共鸣灵力上衣（普通模式 IsPerfectOrTransfer=0）-> 共鸣灵力按 100% 继承 (+116 -> 232, Lv.30 -> Lv.35) 且保留 4 词条
        var growEffect = await session.SubmitAsync(
            new LocalClient110OptionGrowthCommand(2, TargetList: 3, TargetSlot: 14, TargetItemId: 100090737u,
                MaterialSlot: 16, MaterialItemId: 100051162u, GrowType: 0, TicketSlot: 0, IsPerfectOrTransfer: 0),
            CancellationToken.None);
        var growOutcome = (LocalClient110GrowthOutcome)growEffect.Outcome!;
        Check.Equal(LocalClient110GrowthStatus.Succeeded, growOutcome.StatusKind);
        Check.Equal(5_000_000L - 12_500L, store.CurrentAssets.Gold);
        var grownItem = store.CurrentAssets.Worn.Single(r => r.Slot == 14);
        var grownOpt = grownItem.Attributes.Epic110Options!;
        Check.Equal((ushort)7, grownOpt.Option0);
        Check.Equal((ushort)8, grownOpt.Option1);
        Check.Equal((ushort)44036, grownOpt.Option2);
        Check.Equal((ushort)40003, grownOpt.Option3);
        Check.Equal(catalog.ExpForLevel(30) * 2, grownOpt.OptionExp);
        Check.Equal(35, catalog.LevelForExp(grownOpt.OptionExp));

        // 3c) 110CN 合并属性成长 C2012 恒定携带 IsPerfectOrTransfer=1：99,205 金币喂养 Lv.30 105 史诗应按 PVF 精确扣 32,500 而非误扣 200,000
        Check.Equal(12_500L, LocalClient110GrowthRules.ComputeOptionGrowthGoldCost(30, materialIsSeon110: false, materialIsOnlyGrowth: true));
        Check.Equal(22_500L, LocalClient110GrowthRules.ComputeOptionGrowthGoldCost(10, materialIsSeon110: false, materialIsOnlyGrowth: false));
        Check.Equal(32_500L, LocalClient110GrowthRules.ComputeOptionGrowthGoldCost(30, materialIsSeon110: false, materialIsOnlyGrowth: false));
        Check.Equal(132_500L, LocalClient110GrowthRules.ComputeOptionGrowthGoldCost(80, materialIsSeon110: false, materialIsOnlyGrowth: false));
        Check.Equal(142_500L, LocalClient110GrowthRules.ComputeOptionGrowthGoldCost(1, materialIsSeon110: true, materialIsOnlyGrowth: false));
        Check.Equal(212_500L, LocalClient110GrowthRules.ComputeOptionGrowthGoldCost(40, materialIsSeon110: true, materialIsOnlyGrowth: false));

        var lowGoldStore = new InMemoryGrowthStore();
        var lowGoldExecutor = new LocalClient110GrowthExecutor(lowGoldStore, catalog, new SeedOnlyExecutor(), clock: () => 1_750_000_000L, seedGenerator: () => 1001);
        await using var lowGoldSession = new GameSession(68, lowGoldExecutor);
        var lowGoldTarget = MakeEquipment(3, 14, 100090737u, 14, 105, new LocalEpic110OptionState(catalog.ExpForLevel(16), 7, 8, 44036, 40003));
        var lowGoldMat = MakeEquipment(0, 17, 100090737u, 14, 105, new LocalEpic110OptionState(catalog.ExpForLevel(30), 7, 8, 44036, 40003));
        var (lowAccount, lowAssets) = BuildTownSessionState(lowGoldSession.Id, [lowGoldTarget, lowGoldMat], gold: 99_205L);
        lowGoldStore.Seed(lowAccount, lowAssets);
        await lowGoldSession.SubmitAsync(new SeedCommand(lowAccount, lowAssets), CancellationToken.None);

        var lowGrowEffect = await lowGoldSession.SubmitAsync(
            new LocalClient110OptionGrowthCommand(3, TargetList: 3, TargetSlot: 14, TargetItemId: 100090737u,
                MaterialSlot: 17, MaterialItemId: 100090737u, GrowType: 0, TicketSlot: 0, IsPerfectOrTransfer: 1),
            CancellationToken.None);
        var lowGrowOutcome = (LocalClient110GrowthOutcome)lowGrowEffect.Outcome!;
        Check.Equal(LocalClient110GrowthStatus.Succeeded, lowGrowOutcome.StatusKind);
        Check.Equal(99_205L - 32_500L, lowGoldStore.CurrentAssets.Gold);

        // 4) [random option fame value] 词条名望计算：成长前 Lv.30 (+861) -> 成长后 Lv.35 (+956)，角色名望精确增长 +95
        const string sampleFameEtc = """
            [random option fame value]
            0
            1 0
            30 861
            31 880
            35 956
            [/random option fame value]
            """;
        var fameCatalog = Client110FameCatalog.FromScriptText(sampleFameEtc, catalog);
        Check.Equal(861, fameCatalog.LookupRandomOptionFame(0, 30));
        Check.Equal(956, fameCatalog.LookupRandomOptionFame(0, 35));
        uint fameBefore = fameCatalog.ComputeFame(account, account.Selected!, assets);
        uint fameAfter = fameCatalog.ComputeFame(store.Account, store.Account.Selected!, store.CurrentAssets);
        Check.Equal(95u, fameAfter - fameBefore);
    }

    // ======================== Case 8: N2 Mode 1 穿戴装备 110CN 扩展段序列化与喂养包序 ========================

    private static async Task Phase2Mode1WornExtensionAndGrowthPacketOrder()
    {
        var catalog = new StubGrowthCatalog();
        var mistCoat = MakeEquipment(3, 14, 100090737u, 14, 105,
            new LocalEpic110OptionState(755_190UL, 7, 8, 44036, 40003, TransferredMask: 0b0101, IsMistGear: true, ExtraFlags: 0x05)
            { UsedCount = 2, SpecialEquipMode = 1 });
        var plainPants = MakeEquipment(3, 16, 10510002u, 16, 105, options: null);
        var unseededWorn = MakeEquipment(3, 15, 100090737u, 15, 105, options: null);
        var resonanceMat = MakeEquipment(0, 17, 100051162u, 14, 105,
            new LocalEpic110OptionState(755_039UL, 39997, 39998, 39999, 40000));

        // 1) LocalAssetsModule.EquipmentView 必须与 ItemView 一致携带 Client110Extension（含默认词条兜底）
        LocalAssetsModule.ConfigureClient110GrowthCatalog(catalog);
        try
        {
            var mistView = LocalAssetsModule.EquipmentView(mistCoat);
            Check.True(mistView.Client110Extension is not null, "EquipmentView must populate Client110Extension for worn 105/110 epic");
            Check.Equal(755_190UL, mistView.Client110Extension!.OptionExp);
            Check.True(mistView.Client110Extension.IsMistGear, "EquipmentView must preserve IsMistGear");
            Check.Equal((byte)0x05, mistView.Client110Extension.ExtraFlags);

            var fallbackView = LocalAssetsModule.EquipmentView(unseededWorn);
            Check.True(fallbackView.Client110Extension is not null, "EquipmentView must resolve default 110CN options for unseeded worn epic");
            Check.Equal((ushort)7, fallbackView.Client110Extension!.Option0);
            Check.Equal(catalog.ExpForLevel(30), fallbackView.Client110Extension.OptionExp);

            // 2) Client110EntryPackets.Mode1 必须写出 21B 词条+经验块，并对紧随 MistGear/ExtraFlags 后的普通槽显式清零 [rsp+0x71]/[rsp+0x73]
            var (previewAccount, previewAssets) = BuildTownSessionState(Guid.NewGuid(), [mistCoat, plainPants]);
            var baseChar = LocalEntryModule.View(previewAccount.Selected! with { Worn = previewAssets.Worn });
            byte[] mode1 = Client110EntryPackets.Mode1(baseChar);
            var noUses = mistCoat with { Attributes = mistCoat.Attributes with
                { Epic110Options = mistCoat.Attributes.Epic110Options! with { UsedCount = 0 } } };
            var unrolled = Client110EntryPackets.Mode1(LocalEntryModule.View(previewAccount.Selected! with
                { Worn = previewAssets.Worn.Select(x => x.InstanceId == mistCoat.InstanceId ? noUses : x).ToImmutableArray() }));
            int countAt = Enumerable.Range(0, mode1.Length).Single(i => mode1[i] != unrolled[i]);
            Check.Equal((byte)2, mode1[countAt]);

            byte[] expected21 = new PacketWriter(25)
                .U32(21)
                .U16(7).U16(8).U16(44036).U16(40003).U16(0).U16(0)
                .U8(0b0101)
                .U64(755_190UL)
                .Bytes();
            Check.True(mode1.AsSpan().IndexOf(expected21) >= 0,
                "Mode1 must serialize the 21B 110CN options + OptionExp block for worn equipment");
            Check.True(countAt < mode1.AsSpan().IndexOf(expected21) - 1);

            // 紧跟在 MistGear(slot=14, IsMistGear=true, ExtraFlags=0x05) 后面的 plainPants(slot=16) 必须带 2 处显式 1B 清零块 [01 00 00 00 00]
            byte[] clearBlock1 = [1, 0, 0, 0, 0];
            int firstClear = mode1.AsSpan().IndexOf(clearBlock1);
            Check.True(firstClear >= 0, "Mode1 must emit explicit 1B zero block to clear reused MistGear stack slot");
            int secondClear = mode1.AsSpan(firstClear + clearBlock1.Length).IndexOf(clearBlock1);
            Check.True(secondClear >= 0, "Mode1 must emit explicit 1B zero block to clear reused ExtraFlags stack slot");

            // 3) 端到端 C2012 喂养穿戴装备：N2 Mode 1 必须携带最新 755_155 经验，且先于 N14 list=3 发送
            var store = new InMemoryGrowthStore();
            var executor = new LocalClient110GrowthExecutor(store, catalog, new SeedOnlyExecutor(), clock: () => 1_750_000_000L, seedGenerator: () => 555);
            await using var session = new GameSession(67, executor);
            var (account, assets) = BuildTownSessionState(session.Id, [unseededWorn, resonanceMat], gold: 5_000_000L);
            account = account with { Selected = account.Selected! with { Worn = assets.Worn } };
            store.Seed(account, assets);
            await session.SubmitAsync(new SeedCommand(account, assets), CancellationToken.None);

            var handlers = Client110GrowthModule.BuildCommandHandlers();
            var sent = new List<WirePacket>();
            var ctx = new RouteContext(
                session,
                (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            { Client110Bridge = true };

            byte[] c2012 = new PacketWriter(37)
                .Raw(new byte[13])
                .U8(3).U16(15).U32(100090737u)
                .U16(17).U32(100051162u)
                .U8(0).U16(0).U32(0).U32(0)
                .Bytes();
            var res = await handlers[2012].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2012, 10, false, c2012, c2012),
                ctx, CancellationToken.None);
            Check.Equal("Client110OptionGrowthSucceeded", res.Outcome);

            int mode1Idx = sent.FindIndex(p => p.Class == 0 && p.Opcode == 2 && p.Body.Length > 0 && p.Body[0] == 1);
            int wornN14Idx = sent.FindIndex(p => p.Class == 0 && p.Opcode == 14 && p.Body.Length > 0 && p.Body[0] == 3);
            int fameIdx = sent.FindIndex(p => p.Class == 0 && p.Opcode == Client110EntryPackets.FameUpdateNoticeOpcode);
            int ackIdx = sent.FindIndex(p => p.Class == 1 && p.Opcode == 2012);
            Check.True(mode1Idx >= 0 && wornN14Idx > mode1Idx && fameIdx > wornN14Idx && ackIdx > fameIdx,
                $"Expected packet order Mode1({mode1Idx}) < N14_list3({wornN14Idx}) < N2265({fameIdx}) < ACK2012({ackIdx})");

            ulong expectedNewExp = catalog.ExpForLevel(30) + 755_039UL;
            byte[] expectedGrown21 = new PacketWriter(25)
                .U32(21)
                .U16(7).U16(8).U16(44036).U16(40003).U16(0).U16(0)
                .U8(0)
                .U64(expectedNewExp)
                .Bytes();
            Check.True(sent[mode1Idx].Body.AsSpan().IndexOf(expectedGrown21) >= 0,
                "Mode1 sent after worn C2012 must carry the updated 21B options and OptionExp instead of zeroing worn items");
        }
        finally
        {
            LocalAssetsModule.ConfigureClient110GrowthCatalog(null);
        }
    }

    // ======================== Case 5: 系统 ①② C2012 成长/券/转移 + C2013 传送 + C2082 一键转移券 ========================

    private static async Task Phase2OptionGrowthTransmitAndOneClickEquipChangeFlow()
    {
        var store = new InMemoryGrowthStore();
        var catalog = new StubGrowthCatalog();
        var executor = new LocalClient110GrowthExecutor(store, catalog, new SeedOnlyExecutor(), clock: () => 1_750_000_000L, seedGenerator: () => 777);
        await using var session = new GameSession(64, executor);

        // 准备：身上穿一件 Lv.105 史诗上衣（slot=14，+12强化，词条 exp=5000，词条=[101,102,103,104]）
        // 背包里：
        // - slot 9:  材料史诗 A (exp=10000, 同模板 -> 100% 经验)
        // - slot 10: 材料史诗 B (exp=100000, 不同模板 -> 普通 30%, 完美成长券 100%)
        // - slot 11: 材料史诗 C (exp=2_000_000, 用于属性等级转移)
        // - slot 12: 材料史诗 D (词条=[201,202,203,204], 用于 C2013 属性传送)
        // - slot 13: 新史诗上衣 E (用于 C2082 一键转移券替换身上 slot=14)
        // - slot 65: 完美成长券 (SubMode=3)
        // - slot 66: 一键转移券 (EquipChangeTicket)
        var wornCoat = MakeEquipment(3, 14, 10510001u, 14, 105,
            new LocalEpic110OptionState(5_000UL, 101, 102, 103, 104));
        var matA = MakeEquipment(0, 9, 10510001u, 14, 105, new LocalEpic110OptionState(10_000UL, 101, 102, 103, 104));
        var matB = MakeEquipment(0, 10, 10510002u, 14, 105, new LocalEpic110OptionState(100_000UL, 101, 102, 103, 104));
        var matC = MakeEquipment(0, 11, 10510002u, 14, 105, new LocalEpic110OptionState(2_000_000UL, 101, 102, 103, 104),
            reinforcement: 12, forge: 8, enchantment: 490714347u);
        var matD = MakeEquipment(0, 12, 10510002u, 14, 105, new LocalEpic110OptionState(1_000UL, 201, 202, 203, 204));
        var newCoat = MakeEquipment(0, 13, 10510003u, 14, 105, new LocalEpic110OptionState(100UL, 301, 302, 303, 304));
        var perfectTicket = MakeStackable(65, 3600001u, 1);
        var equipChangeTicket = MakeStackable(66, 3600002u, 1);

        var (account, assets) = BuildTownSessionState(session.Id, [wornCoat, matA, matB, matC, matD, newCoat, perfectTicket, equipChangeTicket], gold: 1_000_000);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets));

        var handlers = Client110GrowthModule.BuildCommandHandlers();
        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        async Task<RouteResult> SendAsync(ushort op, byte[] body, ushort seq)
        {
            sent.Clear();
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, body);
            return await handlers[op].HandleAsync(pkt, MakeCtx(), CancellationToken.None);
        }

        // 1) C2012 普通喂养同模板 (5000 + 10000 = 15000，材料经验 10000 = Lv.56，按 PVF 分段扣 12,500+80,000=92,500 金币，2B ACK2012 + 188B N14)
        byte[] c2012Normal = new PacketWriter(37)
            .Raw(new byte[13]).U8(3).U16(14).U32(10510001u)
            .U16(9).U32(10510001u).U8(0).U16(0).U32(0).U32(0).Bytes();
        var r1 = await SendAsync(2012, c2012Normal, 1);
        Check.Equal("Client110OptionGrowthSucceeded", r1.Outcome);
        Check.Equal(2, sent.Single(p => p.Class == 1 && p.Opcode == 2012).Body.Length);
        Check.Equal(15_000UL, store.CurrentAssets.Worn.Single(r => r.Slot == 14).Attributes.Epic110Options!.OptionExp);
        Check.Equal(907_500L, store.CurrentAssets.Gold);

        // 2) C2012 使用完美成长券喂养不同模板 (15000 + 100000 = 115000，免金币且扣券)
        byte[] c2012Ticket = new PacketWriter(37)
            .Raw(new byte[13]).U8(3).U16(14).U32(10510001u)
            .U16(10).U32(10510002u).U8(0).U16(65).U32(0).U32(0).Bytes();
        var r2 = await SendAsync(2012, c2012Ticket, 2);
        Check.True(r2.Outcome == "Client110OptionGrowthSucceeded", $"Expected Client110OptionGrowthSucceeded, got {r2.Outcome}: {r2.Detail}");
        Check.Equal(115_000UL, store.CurrentAssets.Worn.Single(r => r.Slot == 14).Attributes.Epic110Options!.OptionExp);
        Check.Equal(907_500L, store.CurrentAssets.Gold);
        Check.True(LocalItemRules.All(store.CurrentAssets).All(r => !(r.Location == 0 && r.Slot == 65)), "Perfect growth ticket must be consumed");

        // 3) C2012 属性等级转移 (growType=2 -> 保留材料并归 1 级，目标继承材料 2_000_000 经验 + +12/锻8/附魔)
        byte[] c2012Transfer = new PacketWriter(37)
            .Raw(new byte[13]).U8(3).U16(14).U32(10510001u)
            .U16(11).U32(10510002u).U8(2).U16(0).U32(0).U32(1).Bytes();
        var r3 = await SendAsync(2012, c2012Transfer, 3);
        Check.Equal("Client110OptionGrowthSucceeded", r3.Outcome);
        var afterTransferWorn = store.CurrentAssets.Worn.Single(r => r.Slot == 14);
        Check.Equal(2_000_000UL, afterTransferWorn.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)12, afterTransferWorn.Attributes.Reinforcement);
        Check.Equal((byte)8, afterTransferWorn.Attributes.Forge);
        Check.Equal(490714347u, afterTransferWorn.Attributes.Enchantment);
        var preservedMatC = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 11);
        Check.Equal(catalog.ExpForLevel(1), preservedMatC.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)0, preservedMatC.Attributes.Reinforcement);

        // 4) C2013 属性传送：把材料 D 的第 2 词条 (203) 传送到身上上衣的第 1 槽位 (index=1)，TransferredMask |= 0b0010
        byte[] c2013 = new PacketWriter(38)
            .Raw(new byte[13]).U8(3).U16(14).U32(10510001u).U8(1)
            .U16(12).U32(10510002u).U8(2).U16(0).U32(0).U32(0).Bytes();
        var r4 = await SendAsync(2013, c2013, 4);
        Check.Equal("Client110OptionTransmitSucceeded", r4.Outcome);
        Check.Bytes([1], sent.Single(p => p.Class == 1 && p.Opcode == 2013).Body);
        var afterTransmitOpt = store.CurrentAssets.Worn.Single(r => r.Slot == 14).Attributes.Epic110Options!;
        Check.Equal((ushort)203, afterTransmitOpt.Option1);
        Check.Equal((byte)0b0010, afterTransmitOpt.TransferredMask);

        // 5) C2082 一键转移券：先测非法券槽位，断言失败包精确 11B！
        byte[] BuildC2082(int coatBagSlot, int coatItemId, int ticketSlot)
        {
            var w = new PacketWriter(130).Raw(new byte[13]);
            for (int i = 0; i < 14; i++) w.I32(i == 2 ? coatBagSlot : -1); // index 2 => wornSlot 14 (coat)
            for (int i = 0; i < 14; i++) w.I32(i == 2 ? coatItemId : 0);
            w.U8(0).I32(ticketSlot);
            return w.Bytes();
        }

        var rBad2082 = await SendAsync(2082, BuildC2082(13, 10510003, 99), 5);
        Check.Equal("Client110EquipChangeRejected", rBad2082.Outcome);
        var ack2082Fail = sent.Single(p => p.Class == 1 && p.Opcode == 2082);
        Check.Equal(11, ack2082Fail.Body.Length);
        Check.Equal((byte)0, ack2082Fail.Body[0]);

        // 6) C2082 一键转移券成功：slot 13 新上衣替换身上 slot 14，完整继承 +12/锻8/附魔/2_000_000 经验 + 1B ACK2082
        var rOk2082 = await SendAsync(2082, BuildC2082(13, 10510003, 66), 6);
        Check.Equal("Client110EquipChangeSucceeded", rOk2082.Outcome);
        Check.Bytes([1], sent.Single(p => p.Class == 1 && p.Opcode == 2082).Body);
        var swappedWorn = store.CurrentAssets.Worn.Single(r => r.Slot == 14);
        Check.Equal(10510003u, swappedWorn.Template.TemplateId);
        Check.Equal((byte)12, swappedWorn.Attributes.Reinforcement);
        Check.Equal((byte)8, swappedWorn.Attributes.Forge);
        Check.Equal(490714347u, swappedWorn.Attributes.Enchantment);
        Check.Equal(2_000_000UL, swappedWorn.Attributes.Epic110Options!.OptionExp);
        var demotedOld = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 13);
        Check.Equal(10510001u, demotedOld.Template.TemplateId);
        Check.Equal((byte)0, demotedOld.Attributes.Reinforcement);
        Check.Equal(100UL, demotedOld.Attributes.Epic110Options!.OptionExp);
    }

    // ======================== Case 6: 系统 ③④⑤ 次元晶体 + 星辰百变 + 稀有克隆武器装扮变换器 ========================

    private static async Task Phase2CrystalLotteryMistGearAndWeaponCloneTransformFlow()
    {
        var store = new InMemoryGrowthStore();
        var catalog = new StubGrowthCatalog();
        var executor = new LocalClient110GrowthExecutor(store, catalog, new SeedOnlyExecutor(), clock: () => 1_750_000_000L, seedGenerator: () => 42);
        await using var session = new GameSession(64, executor);

        var customCoat = MakeEquipment(0, 9, 10510001u, 14, 105,
            new LocalEpic110OptionState(100_000UL, 1001, 1002, 1003, 1004, TransferredMask: 0b0011));
        var crystal = MakeStackable(65, 3600003u, 5);
        var mistTicket = MakeStackable(66, 3600004u, 1);
        var refinedTransformer = MakeStackable(67, 3600005u, 1); // mode 1
        var perfectTransformer = MakeStackable(68, 3600006u, 1); // mode 2

        // 装扮栏 slot=0 放一件带双彩色徽章 (Sockets=[1,2,3,4])、克隆复制外观 (Option=50009999) 和染色的稀有克隆武器装扮
        byte[] avatarCore = new byte[153];
        BinaryPrimitives.WriteUInt32LittleEndian(avatarCore.AsSpan(2, 4), 50000001u);
        BinaryPrimitives.WriteUInt16LittleEndian(avatarCore.AsSpan(11, 2), 0);
        var avatarTemplate = new LocalSpecialTemplate(50000001u, LocalSpecialItemKind.Avatar, WornSlot: 8, MaximumDurability: 100, MinimumLevel: 1, UsableJobs: ushort.MaxValue, HashA);
        var weaponCloneAvatar = new LocalSpecialAsset(
            Guid.NewGuid(), avatarTemplate, Location: 1, Slot: 0,
            new LocalItemAttributes(100u, 0),
            avatarCore.ToImmutableArray(),
            Avatar: new LocalAvatarDetail(Guid.NewGuid(), [0xEF, 0xFF, 0x01, 0x02], [0x11, 0x22], Option: 50009999u));

        var (account, assets) = BuildTownSessionState(session.Id, [customCoat, crystal, mistTicket, refinedTransformer, perfectTransformer],
            specials: [weaponCloneAvatar], gold: 500_000);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets));

        var growthHandlers = Client110GrowthModule.BuildCommandHandlers();
        var festivalHandlers = Client110FestivalItemsModule.BuildCommandHandlers(
            Client110FestivalCatalog.Empty, null, () => DateTimeOffset.UtcNow,
            epicOptionCrystalHandler: Client110GrowthModule.HandleCrystalAction507Async);
        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        async Task<RouteResult> SendGrowthAsync(ushort op, byte[] body, ushort seq)
        {
            sent.Clear();
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, body);
            return await growthHandlers[op].HandleAsync(pkt, MakeCtx(), CancellationToken.None);
        }

        // 1) C2053 次元晶体洗词条（锁定 slot 0 = 1001），返回 1B ACK2053 + 4B N2429 + 188B N14
        byte[] c2053 = new PacketWriter(21).Raw(new byte[13]).U8(0).U16(9).U32(10510001u).U8(0b0001).Bytes();
        var r2053 = await SendGrowthAsync(2053, c2053, 1);
        Check.Equal("Client110OptionLotterySucceeded", r2053.Outcome);
        Check.Bytes([1], sent.Single(p => p.Class == 1 && p.Opcode == 2053).Body);
        Check.Equal(4, sent.Single(p => p.Class == 0 && p.Opcode == 2429).Body.Length);
        var optAfter2053 = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 9).Attributes.Epic110Options!;
        Check.Equal((ushort)1001, optAfter2053.Option0); // 锁定槽保持不变
        Check.Equal((byte)0b0001, optAfter2053.TransferredMask); // 仅保留已锁槽传送标记

        // 2) C507 Action=344 指定魔方修改第 3 词条 (index=2) 为 1008
        sent.Clear();
        uint arg0_344 = (0u << 16) | 9u;
        uint arg1_344 = (2u << 16) | 1008u;
        byte[] c507_344 = new PacketWriter(19).U16(65).U8(0).U32(0).U32(344).U32(arg0_344).U32(arg1_344).Bytes();
        var r344 = await festivalHandlers[507].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 507, 2, false, c507_344, c507_344),
            MakeCtx(), CancellationToken.None);
        Check.True(r344.Outcome == "Client110OptionCrystalUsed", $"Expected Client110OptionCrystalUsed, got {r344.Outcome}: {r344.Detail}");
        Check.Equal((ushort)1008, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 9).Attributes.Epic110Options!.Option2);

        // 3) C1561 星辰百变装备兑换券：先测失败返回精确 15B！
        byte[] c1561Fail = new PacketWriter(34)
            .U32(99).U32(3600004u).U8(0).U32(10510001u).U32(10)
            .U32(1001).U32(1002).U32(1003).U32(1004).U8(0).Bytes();
        var r1561Fail = await SendGrowthAsync(1561, c1561Fail, 3);
        Check.Equal("Client110MistGearExchangeRejected", r1561Fail.Outcome);
        var ack1561Fail = sent.Single(p => p.Class == 1 && p.Opcode == 1561);
        Check.Equal(15, ack1561Fail.Body.Length);
        Check.Equal((byte)0, ack1561Fail.Body[0]);
        Check.Equal(10u, BinaryPrimitives.ReadUInt32LittleEndian(ack1561Fail.Body.AsSpan(3, 4)));

        // 4) C1561 星辰百变装备兑换券成功：生成 Lv.75 (755,039) + IsMistGear=true + 4自选词条 + 精确 13B ACK1561！
        byte[] c1561Ok = new PacketWriter(34)
            .U32(66).U32(3600004u).U8(0).U32(10510001u).U32(10)
            .U32(1005).U32(1006).U32(1007).U32(1008).U8(0).Bytes();
        var r1561Ok = await SendGrowthAsync(1561, c1561Ok, 4);
        Check.Equal("Client110MistGearExchangeSucceeded", r1561Ok.Outcome);
        var ack1561Ok = sent.Single(p => p.Class == 1 && p.Opcode == 1561);
        Check.Equal(13, ack1561Ok.Body.Length);
        Check.Equal((byte)1, ack1561Ok.Body[0]);
        Check.Equal(10u, BinaryPrimitives.ReadUInt32LittleEndian(ack1561Ok.Body.AsSpan(1, 4)));
        Check.Equal(10510001u, BinaryPrimitives.ReadUInt32LittleEndian(ack1561Ok.Body.AsSpan(5, 4)));
        uint mistSlot = BinaryPrimitives.ReadUInt32LittleEndian(ack1561Ok.Body.AsSpan(9, 4));
        var mistItem = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == mistSlot);
        Check.True(mistItem.Attributes.Epic110Options is { IsMistGear: true, OptionExp: 755_039UL, Option0: 1005, Option1: 1006, Option2: 1007, Option3: 1008 },
            "MistGear ticket must grant Lv.75 (755039) MistGear equipment with exact selected options");
        // 验证线缆 188B N14 中该物品 Row[119] bit6 确实为 1
        var n14Mist = sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        int deltaCount = BinaryPrimitives.ReadUInt16LittleEndian(n14Mist.Body.AsSpan(1, 2));
        bool foundMistWireRow = false;
        for (int i = 0; i < deltaCount; i++)
        {
            var slice = n14Mist.Body.AsSpan(3 + i * 188, 188);
            if (BinaryPrimitives.ReadUInt16LittleEndian(slice[..2]) == mistSlot)
            {
                Check.Equal((byte)0x40, (byte)(slice[119] & 0x40));
                Check.Equal(755_039UL, BinaryPrimitives.ReadUInt64LittleEndian(slice.Slice(167, 8)));
                foundMistWireRow = true;
            }
        }
        Check.True(foundMistWireRow, "N14 delta must carry 188B MistGear wire row");

        // 5) C1978 稀有克隆武器装扮变换器（mode=2 完美指定 Lv.75 模板 50000102 + 智力属性 index=1）
        // 验证保留双彩色徽章 Sockets、原克隆外观 Option=50009999、染色 Colors，返回 7B ACK1978 + N13 时装栏 + N14 扣券
        byte[] c1978Perfect = new PacketWriter(36)
            .Raw(new byte[13])
            .U32(2)         // transformMode = 2 (完美)
            .U8(0).U16(68).U32(3600006u) // ticket
            .U8(1)          // selectedAbilityIndex = 1 (智力)
            .U32(50000102u) // target template
            .U8(1).U16(0).U32(50000001u) // source weapon clone avatar in avatar bag slot 0
            .Bytes();
        var r1978 = await SendGrowthAsync(1978, c1978Perfect, 5);
        Check.Equal("Client110WeaponCloneTransformSucceeded", r1978.Outcome);
        var ack1978 = sent.Single(p => p.Class == 1 && p.Opcode == 1978);
        Check.Equal(7, ack1978.Body.Length);
        Check.Equal((byte)1, ack1978.Body[0]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(ack1978.Body.AsSpan(1, 2)));
        Check.Equal(50000102u, BinaryPrimitives.ReadUInt32LittleEndian(ack1978.Body.AsSpan(3, 4)));
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 1), "C1978 must push avatar bag N13");

        var updatedAvatar = store.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x => x.Location == 1 && x.Slot == 0);
        Check.Equal(50000102u, updatedAvatar.Template.TemplateId);
        Check.Equal((ushort)1, updatedAvatar.Attributes.Durability);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(updatedAvatar.Core153.AsSpan(11, 2)));
        Check.Equal(50009999u, updatedAvatar.Avatar!.Option);
        Check.Bytes([0xEF, 0xFF, 0x01, 0x02], updatedAvatar.Avatar.Sockets.ToArray());
        Check.Bytes([0x11, 0x22], updatedAvatar.Avatar.Colors.ToArray());

        // 6) C1978 mode=1 精致随机变换器
        byte[] c1978Refined = new PacketWriter(36)
            .Raw(new byte[13])
            .U32(1)         // transformMode = 1 (精致随机)
            .U8(0).U16(67).U32(3600005u)
            .U8(2)          // selectedAbilityIndex = 2 (体力)
            .U32(0u)
            .U8(1).U16(0).U32(50000102u)
            .Bytes();
        var r1978Refined = await SendGrowthAsync(1978, c1978Refined, 6);
        Check.Equal("Client110WeaponCloneTransformSucceeded", r1978Refined.Outcome);
        var ack1978Refined = sent.Single(p => p.Class == 1 && p.Opcode == 1978);
        Check.Equal(7, ack1978Refined.Body.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(ack1978Refined.Body.AsSpan(1, 2)));

        // 7) C1978 非法 mode=9 返回精确 3B 失败包
        byte[] c1978Bad = new PacketWriter(36)
            .Raw(new byte[13]).U32(9).U8(0).U16(67).U32(3600005u).U8(0).U32(0).U8(1).U16(0).U32(50000102u).Bytes();
        var r1978Bad = await SendGrowthAsync(1978, c1978Bad, 7);
        Check.Equal("Client110WeaponCloneTransformRejected", r1978Bad.Outcome);
        var ack1978Fail = sent.Single(p => p.Class == 1 && p.Opcode == 1978);
        Check.Equal(3, ack1978Fail.Body.Length);
        Check.Equal((byte)0, ack1978Fail.Body[0]);
    }

    // ======================== 构造辅助与最小测试桩 ========================

    internal static LocalItemAsset[] OptionFees() =>
        [MakeStackable(90, 10327283, 1000), MakeStackable(91, 10309021, 10)];

    internal static LocalItemAsset MakeStackable(ushort slot, uint templateId, uint count)
    {
        var template = new LocalItemTemplate(templateId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA);
        var raw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2, 4), templateId);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6, 4), count);
        return new LocalItemAsset(Guid.NewGuid(), template, count, 0, slot, new LocalItemAttributes(0, 0), raw.ToImmutableArray(), []);
    }

    internal static LocalItemAsset MakeEquipment(
        byte location, ushort slot, uint templateId, ushort wornSlot, byte minLevel,
        LocalEpic110OptionState? options = null,
        byte reinforcement = 0, byte forge = 0, uint enchantment = 0)
    {
        var template = new LocalItemTemplate(templateId, LocalItemKind.Equipment, 9, 64, wornSlot, 1, 35, minLevel, ushort.MaxValue, HashB)
        { WornSlotIsNative = true };
        var raw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2, 4), templateId);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6, 4), 123_456u);
        raw[10] = reinforcement;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11, 2), 35);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(15, 4), enchantment);
        raw[0x57] = forge;
        var attrs = new LocalItemAttributes(123_456u, 35, reinforcement, forge, Enchantment: enchantment)
        { Epic110Options = options };
        return new LocalItemAsset(Guid.NewGuid(), template, 1, location, slot, attrs, raw.ToImmutableArray(), []);
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalItemAsset WornArmor, LocalItemAsset Kaleido) BuildWornQualityBoxFixture()
    {
        var owner = Guid.NewGuid();
        var armor = MakeEquipment(3, 14, 10510001u, 14, 105);
        var kaleido = MakeStackable(65, 490710514u, 1);
        var (acc, assets) = BuildTownSessionState(owner, [armor, kaleido]);
        return (acc, assets, armor, kaleido);
    }

    internal static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) BuildTownSessionState(
        Guid owner,
        IReadOnlyList<LocalItemAsset> items,
        IReadOnlyList<LocalSpecialAsset>? specials = null,
        long gold = 100_000)
    {
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 1000, ["mp_max"] = 800, ["strength"] = 50, ["vitality"] = 40, ["intelligence"] = 35, ["spirit"] = 30,
            ["fire_resistance"] = 0, ["water_resistance"] = 0, ["dark_resistance"] = 0, ["light_resistance"] = 0,
            ["inventory_limit"] = 50000, ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10,
            ["move_speed"] = 1000, ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500, ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var prog = new LocalProgressionState(0, 50, 0, 0, 100, 156, 20261125, 1000, 800);
        var profile = new LocalGameplayProfile(
            [new LocalLearnedSkill(1, 1, 0)], prog,
            new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true)
        {
            SpecialAssets = new LocalSpecialAssetsState(specials is null ? [] : specials.ToImmutableArray())
        };
        var hero = new LocalCharacter(101, 0, "Hero110", 0, 110, 1_700_000_000, 1, stats, 38, 0, 300, 200, 0, 0, HashA)
        { Gameplay = profile };
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, owner, 1, LocalEntryPhase.TownReady, [hero], hero, Cera: 50000);
        var assets = new LocalAssetsSnapshot(owner, 1, hero.Id, 1, [])
        {
            Items = items.ToImmutableArray(),
            Gold = gold,
            Coin = 10,
            Cera = 50000,
            BagExpansion = 24
        };
        return (account, assets);
    }

    // ======================== Case 9: 云服实机修复 (C507 Action 324 打包防溢出 & 特殊频道大厅 C2012) ========================

    private static async Task CloudLogFixesC507Action324AndSpecialLobbyGrowthFlow()
    {
        var store = new InMemoryGrowthStore();
        var catalog = new StubGrowthCatalog();
        var executor = new LocalClient110GrowthExecutor(store, catalog, new SeedOnlyExecutor(), clock: () => 1_750_000_000L, seedGenerator: () => 77);
        await using var session = new GameSession(64, executor);

        // 1) C507 Action 324 实机打包报文: slot=50, list=0 -> arg0=0x00320000, arg1=0 (原代码 checked((ushort)arg0) 会溢出踢掉线)
        var targetAt50 = MakeEquipment(0, 50, 10510001u, 14, 105,
            new LocalEpic110OptionState(100_000UL, 1001, 1002, 1003, 1004));
        var fodderAt51 = MakeEquipment(0, 51, 10510001u, 14, 105,
            new LocalEpic110OptionState(200_000UL, 1001, 1002, 1003, 1004));
        var crystalAt3 = MakeStackable(3, 3600003u, 5);

        var (townAcc, townAssets) = BuildTownSessionState(session.Id, [targetAt50, fodderAt51, crystalAt3], gold: 500_000);
        store.Seed(townAcc, townAssets);
        await session.SubmitAsync(new SeedCommand(townAcc, townAssets));

        var festivalHandlers = Client110FestivalItemsModule.BuildCommandHandlers(
            Client110FestivalCatalog.Empty, null, () => DateTimeOffset.UtcNow,
            epicOptionCrystalHandler: Client110GrowthModule.HandleCrystalAction507Async);
        var growthHandlers = Client110GrowthModule.BuildCommandHandlers();
        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        static ushort[] ReadN14BagSlots(WirePacket packet)
        {
            if (packet.Class != 0 || packet.Opcode != 14 || packet.Body.Length < 3 || packet.Body[0] != 0)
                return [];
            int count = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(1, 2));
            var slots = new List<ushort>(count);
            for (int i = 0; i < count; i++)
            {
                int off = 3 + i * Client110AssetsPackets.ItemRowBytes;
                if (off + 2 <= packet.Body.Length)
                    slots.Add(BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(off, 2)));
            }
            return [.. slots];
        }

        // 1a) 实机 19B C507 Action 324: crystal slot=3, arg0=0x00320000 (slot=50, list=0), arg1=0
        byte[] c507_324Packed = new PacketWriter(19).U16(3).U8(0).U32(0).U32(324).U32((50u << 16) | 0u).U32(0u).Bytes();
        var res324 = await festivalHandlers[507].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 507, 1, false, c507_324Packed, c507_324Packed),
            MakeCtx(), CancellationToken.None);
        Check.True(res324.Outcome == "Client110OptionCrystalUsed", $"Expected Client110OptionCrystalUsed, got {res324.Outcome}: {res324.Detail}");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 2429), "Action 324 must emit N2429 pity count");
        int ack507Idx = sent.FindIndex(p => p.Class == 1 && p.Opcode == 507);
        Check.True(ack507Idx > 0, "Action 324 must emit equipment N14/N2429 before ACK507");
        Check.True(sent.Take(ack507Idx).SelectMany(ReadN14BagSlots).Contains((ushort)50),
            "Target equipment slot 50 N14 must arrive before ACK507 so the reroll UI reads updated options");
        Check.True(!sent.Take(ack507Idx).SelectMany(ReadN14BagSlots).Contains((ushort)3),
            "Crystal slot 3 must NOT be pushed in N14 before ACK507 or client 0x1445736b0 double-debits stacked crystals");
        Check.True(sent.Skip(ack507Idx + 1).SelectMany(ReadN14BagSlots).Contains((ushort)3),
            "Crystal slot 3 authoritative N14 must follow ACK507 to reconcile the stack count");
        Check.Equal(4u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 3).Count);

        // 1a-lock) 清澈的迷雾晶体 (3锁定) 实机同样发送 C507 Action 324: arg0=(slot<<16)|list, arg1=0b0111 (锁前3条)
        var beforeLockOpt = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 50).Attributes.Epic110Options!;
        sent.Clear();
        byte[] c507_324Lock3 = new PacketWriter(19).U16(3).U8(0).U32(0).U32(324).U32((50u << 16) | 0u).U32(0b0111u).Bytes();
        var res324Lock3 = await festivalHandlers[507].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 507, 10, false, c507_324Lock3, c507_324Lock3),
            MakeCtx(), CancellationToken.None);
        Check.True(res324Lock3.Outcome == "Client110OptionCrystalUsed", $"Expected 3-lock crystal success, got {res324Lock3.Outcome}: {res324Lock3.Detail}");
        var afterLockOpt = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 50).Attributes.Epic110Options!;
        Check.Equal(beforeLockOpt.Option0, afterLockOpt.Option0);
        Check.Equal(beforeLockOpt.Option1, afterLockOpt.Option1);
        Check.Equal(beforeLockOpt.Option2, afterLockOpt.Option2);
        Check.True(afterLockOpt.Option3 != 0
            && afterLockOpt.Option3 != afterLockOpt.Option0
            && afterLockOpt.Option3 != afterLockOpt.Option1
            && afterLockOpt.Option3 != afterLockOpt.Option2,
            "Unlocked 4th option must remain valid and distinct from the 3 locked options");
        Check.Equal(3u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 3).Count);

        // 1b) 异常超界 arg1=300 应优雅拒绝而不抛 OverflowException 断线
        sent.Clear();
        byte[] c507_324OverflowArg1 = new PacketWriter(19).U16(3).U8(0).U32(0).U32(324).U32(50u).U32(300u).Bytes();
        var res324Bad = await festivalHandlers[507].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 507, 2, false, c507_324OverflowArg1, c507_324OverflowArg1),
            MakeCtx(), CancellationToken.None);
        Check.Equal("Client110OptionCrystalRejected", res324Bad.Outcome);

        // 2) 特殊频道大厅 (Phase=Selected + SpecialLobby Ready=true, ch=80 贵族机要 Town=141 Area=1) 允许 C2012 成长且通过 ValidatePlan
        var specialAcc = store.Account with { Phase = LocalEntryPhase.Selected };
        var specialChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(141, 1, 565, 234, 0))
        {
            SpecialChannelId = 80,
            RelaxedClient110Admission = true
        };
        store.Seed(specialAcc, store.CurrentAssets);
        await session.SubmitAsync(new SeedCommand(specialAcc, store.CurrentAssets, specialChannel));

        sent.Clear();
        byte[] c2012 = new PacketWriter(37)
            .Raw(new byte[13]).U8(0).U16(50).U32(10510001u)
            .U16(51).U32(10510001u).U8(0).U16(0).U32(0).U32(0)
            .Bytes();
        var resSpecial = await growthHandlers[2012].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2012, 3, false, c2012, c2012),
            MakeCtx(), CancellationToken.None);
        Check.True(resSpecial.Outcome == "Client110OptionGrowthSucceeded", $"Expected SpecialLobby C2012 success, got {resSpecial.Outcome}: {resSpecial.Detail}");
        Check.True(LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 50).Attributes.Epic110Options!.OptionExp > 100_000UL);

        // 3) 非就绪大厅的普通 Selected 选角态仍必须拒绝 C2012
        var notReadyChannel = new LocalChannelState(LocalChannelKind.Town, Ready: false);
        var selectedAcc = store.Account with { Phase = LocalEntryPhase.Selected };
        store.Seed(selectedAcc, store.CurrentAssets);
        await session.SubmitAsync(new SeedCommand(selectedAcc, store.CurrentAssets, notReadyChannel));
        sent.Clear();
        var resNotReady = await growthHandlers[2012].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2012, 4, false, c2012, c2012),
            MakeCtx(), CancellationToken.None);
        Check.Equal("Client110OptionGrowthRejected", resNotReady.Outcome);
    }

    // ======================== Case 10: 云服实机修复 (C12 Party12 非 -1 尾字段 & C1722 继承共同库存扣料同步) ========================

    private static async Task CloudLogFixesParty12AndInheritanceCommonInventory()
    {
        // 1. Live cloud-captured 32B C12 payloads (style=2, 14B header + 8B slot roles + U32(17) + 6B zero padding).
        string[] liveC12Hexes =
        [
            "00020443EBF505010000000A0000010102040707070711000000000000000000",
            "000204198AD71700000000090000010102040707070711000000000000000000"
        ];
        uint[] expectedDungeons = [100002627u, 400001561u];
        byte[] expectedDifficulties = [1, 0];
        byte[] expectedSemiTypes = [10, 9];
        for (int i = 0; i < liveC12Hexes.Length; i++)
        {
            byte[] padded = Convert.FromHexString(liveC12Hexes[i]);
            byte[] trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, 12, padded);
            Check.Equal(26, trimmed.Length);
            var parsed = Client110PartyPackets.ReadCreate110(trimmed);
            Check.Equal((byte)2, parsed.TitleStyle);
            Check.Equal((byte)4, parsed.Capacity);
            Check.Equal(expectedDungeons[i], parsed.Dungeon);
            Check.Equal(expectedDifficulties[i], parsed.Difficulty);
            Check.Equal(expectedSemiTypes[i], parsed.SemiRaidType);
        }

        // 2. C1722 inheritance consumes material stored only in account common inventory (Location == 45)
        //    and Inheritance1722Handler projects N13(list=45) sync packet after debit.
        string hashSrc = new('A', 64);
        string hashDst = new('B', 64);
        string hashMat = new('C', 64);
        string hashQuote = new('D', 64);
        var srcTemplate = new LocalItemTemplate(10510011u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, ushort.MaxValue, hashSrc)
        {
            WornSlotIsNative = true
        };
        var dstTemplate = new LocalItemTemplate(10510012u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, ushort.MaxValue, hashDst)
        {
            WornSlotIsNative = true
        };
        var matTemplate = new LocalItemTemplate(10327283u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, hashMat)
        {
            AccountCommonInventory = true
        };

        var srcGrant = LocalGiftBoxRules.Grant(srcTemplate, 1, DateTimeOffset.UtcNow);
        var dstGrant = LocalGiftBoxRules.Grant(dstTemplate, 1, DateTimeOffset.UtcNow);
        var matGrant = LocalGiftBoxRules.Grant(matTemplate, 50, DateTimeOffset.UtcNow);

        var donorRaw = srcGrant.Raw119.ToArray();
        donorRaw[10] = 10;
        var donor = new LocalItemAsset(Guid.NewGuid(), srcGrant.Template, 1, 0, 9,
            srcGrant.Attributes with { Reinforcement = 10 }, donorRaw.ToImmutableArray(), []);
        var target = new LocalItemAsset(Guid.NewGuid(), dstGrant.Template, 1, 0, 10,
            dstGrant.Attributes, dstGrant.Raw119, []);
        var commonMat = new LocalItemAsset(Guid.NewGuid(), matGrant.Template, 50, LocalItemRules.CommonInventoryLocation, 0,
            matGrant.Attributes, matGrant.Raw119, []);

        var (acc, before) = BuildTownSessionState(Guid.NewGuid(), [donor, target, commonMat], gold: 100_000);
        var craftCatalog = new StubInheritanceCraftCatalog(
            new LocalEquipmentCraftEquipmentDefinition(srcTemplate.TemplateId, hashSrc, "coat", 14, 105, 4, 4),
            new LocalEquipmentCraftEquipmentDefinition(dstTemplate.TemplateId, hashDst, "coat", 14, 105, 4, 4),
            new LocalEquipmentCraftQuote(25_000, matTemplate.TemplateId, 50, 0, 0, 0, ImmutableDictionary<uint, uint>.Empty) { ResourceHash = hashQuote });
        var templates = new StubItemTemplates(srcTemplate, dstTemplate, matTemplate);

        var cmd = new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Inheritance, 0, 10, dstTemplate.TemplateId,
            SourceList: 0, SourceSlot: 9)
        {
            MaterialTemplateId = srcTemplate.TemplateId,
            PortableTemplateId = -1
        };
        var plan = LocalEquipmentCraftRules.Plan(acc, before, cmd, craftCatalog, templates, draw: 0);
        Check.Equal(75_000L, plan.Assets.Gold);
        Check.True(LocalItemRules.All(plan.Assets).All(r => r.Location != LocalItemRules.CommonInventoryLocation),
            "Common inventory inheritance material must be fully debited");
        Check.Equal((byte)0, LocalItemRules.All(plan.Assets).Single(r => r.Slot == 9).Attributes.Reinforcement);
        Check.Equal((byte)10, LocalItemRules.All(plan.Assets).Single(r => r.Slot == 10).Attributes.Reinforcement);

        var afterAssets = plan.Assets with { Revision = before.Revision + 1 };
        var afterAcc = LocalAssetsRules.ProposedAccount(acc, before, afterAssets);
        await using var session = new GameSession(16, new DelegateInheritanceExecutor((command, _, _) =>
        {
            if (command is LocalEquipmentCraftCommand)
            {
                return ValueTask.FromResult(new CommandEffect("Inherit",
                    new LocalEquipmentCraftOutcome(afterAcc, afterAssets, plan.Result) { BeforeAssets = before }));
            }
            throw new InvalidOperationException("Unexpected command: " + command.GetType().Name);
        }));
        var sent = new List<WirePacket>();
        var ctx = new RouteContext(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };
        var handlers = Client110FestivalItemsModule.BuildCommandHandlers(Client110FestivalCatalog.Empty, null, () => DateTimeOffset.UtcNow);
        byte[] c1722 = new PacketWriter(23)
            .U16(9).U32(srcTemplate.TemplateId)
            .U16(10).U32(dstTemplate.TemplateId)
            .I32(-1).I32(0)
            .U8(0).U8(0).U8(0)
            .Bytes();
        var route = await handlers[Client110FestivalItemsPackets.InheritanceOpcode].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110FestivalItemsPackets.InheritanceOpcode, 5, false, c1722, c1722),
            ctx, CancellationToken.None);
        Check.Equal("Client110InheritanceCompleted", route.Outcome);
        Check.True(sent.Any(p => p.Class == 1 && p.Opcode == Client110FestivalItemsPackets.InheritanceOpcode), "Must emit ACK1722");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110EntryPackets.CargoNoticeOpcode && p.Body.Length >= 1 && p.Body[0] == LocalItemRules.CommonInventoryLocation),
            "Inheritance1722Handler must emit N13(list=45) sync packet when common inventory material is debited");
    }

    private sealed class DelegateInheritanceExecutor(Func<SessionCommand, CommandContext, CancellationToken, ValueTask<CommandEffect>> run) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => run(command, context, token);
    }

    private sealed class StubItemTemplates(params LocalItemTemplate[] list) : ILocalItemTemplates
    {
        private readonly Dictionary<uint, LocalItemTemplate> _map = list.ToDictionary(t => t.TemplateId);
        public LocalItemTemplate? Get(uint templateId) => _map.GetValueOrDefault(templateId);
    }

    private sealed class StubInheritanceCraftCatalog(
        LocalEquipmentCraftEquipmentDefinition src,
        LocalEquipmentCraftEquipmentDefinition dst,
        LocalEquipmentCraftQuote quote) : ILocalEquipmentCraftCatalog
    {
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint template)
            => template == src.TemplateId ? src : template == dst.TemplateId ? dst : null;
        public LocalEquipmentCraftQuote QuoteInheritance(LocalEquipmentCraftEquipmentDefinition source, LocalEquipmentCraftEquipmentDefinition target)
            => quote;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint template) => null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment, byte currentLevel, LocalEquipmentCraftMethod method)
            => throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment, byte currentLevel)
            => throw new NotSupportedException();
        public void RequireAccess(LocalCharacter character, LocalEquipmentCraftCommand command) { }
    }

    // ======================== Case 11: 军团/团本优先直发背包+满包转邮件 & 特殊大厅装扮分解 ========================

    private static async Task LegionDirectRewardBagFirstOverflowToMailAndAvatarDisassemblyFixes()
    {
        var boxTpl = new LocalItemTemplate(10334901u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA)
        {
            PvfGiftItem = true
        };
        var commonMatTpl = new LocalItemTemplate(10327283u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashB)
        {
            AccountCommonInventory = true,
            PvfGiftItem = true
        };

        var store = new InMemoryGrowthStore();
        var templates = new StubItemTemplates(boxTpl, commonMatTpl);
        var commerce = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, new LocalMailboxPresentationExecutor(new SeedOnlyExecutor()));
        await using var session = new GameSession(64, commerce);

        // 1) 正常空背包：在特殊频道大厅（如伊斯大陆 ch81）优先直发普通背包 + 共同库存，不发系统邮件
        var (townAcc, townAssets) = BuildTownSessionState(session.Id, [], gold: 100_000);
        var specialAcc = townAcc with { Phase = LocalEntryPhase.Selected };
        var specialChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(146, 1, 562, 234, 0))
        {
            SpecialChannelId = 81,
            RelaxedClient110Admission = true
        };
        store.Seed(specialAcc, townAssets);
        await session.SubmitAsync(new SeedCommand(specialAcc, townAssets, specialChannel));

        var now = DateTimeOffset.FromUnixTimeSeconds(1_750_000_000L);
        var draft1 = new LocalSystemMailDraft("失落之地：伊斯大陆", "伊斯大陆通关奖励", "请查收", 0,
            [
                Client110LegionPreBakalModule.BuildDirectRewardGrant(boxTpl, 2, now),
                Client110LegionPreBakalModule.BuildDirectRewardGrant(commonMatTpl, 30, now)
            ]);
        var prior1 = session.Snapshot.Get<LocalAssetsSnapshot>();
        var eff1 = await session.SubmitAsync(new LocalSystemMailCommand("ispins:w1:0:1", draft1, 1_750_000_000u, PreferDirectBag: true));
        var out1 = eff1.Outcome as LocalCommerceOutcome;
        Check.True(out1 is { Result: LocalCommerceStatus.MailDelivered }, "Direct reward must succeed in SpecialLobby");
        Check.Equal(0L, out1!.MailId);
        Check.Equal(0, store.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.Equal(2u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == boxTpl.TemplateId).Count);
        Check.Equal(30u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == LocalItemRules.CommonInventoryLocation && r.Template.TemplateId == commonMatTpl.TemplateId).Count);

        var sent = new List<WirePacket>();
        var ctx = new RouteContext(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };
        await Client110LegionPreBakalModule.ProjectDirectRewardDeliveryAsync(ctx, 1, prior1, out1, CancellationToken.None);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 14), "Must emit N14 ordinary bag delta");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110EntryPackets.CargoNoticeOpcode && p.Body.Length >= 1 && p.Body[0] == LocalItemRules.CommonInventoryLocation),
            "Must emit N13(list=45) common inventory update");
        Check.True(!sent.Any(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.MailListNoticeOpcode), "No mail notification when everything fits in bag");

        // 1b) 幂等防重：同 DeliveryKey 再次提交不重复发奖
        var eff1Dup = await session.SubmitAsync(new LocalSystemMailCommand("ispins:w1:0:1", draft1, 1_750_000_000u, PreferDirectBag: true));
        Check.Equal(LocalCommerceStatus.MailDelivered, (eff1Dup.Outcome as LocalCommerceOutcome)!.Result);
        Check.Equal(2u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == boxTpl.TemplateId).Count);
        Check.Equal(30u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == LocalItemRules.CommonInventoryLocation && r.Template.TemplateId == commonMatTpl.TemplateId).Count);

        // 2) 消耗品栏全满时：共同库存材料继续直接入包，塞不进的普通礼盒自动降级为系统邮件
        var blockerTpl = new LocalItemTemplate(10334902u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, HashC)
        {
            PvfGiftItem = true
        };
        var fullItems = new List<LocalItemAsset>();
        var blockerGrant = LocalGiftBoxRules.Grant(blockerTpl, 1, now);
        for (ushort slot = 65; slot <= 120; slot++)
            fullItems.Add(new LocalItemAsset(Guid.NewGuid(), blockerGrant.Template, 1, 0, slot, blockerGrant.Attributes, blockerGrant.Raw119, []));
        // 快捷栏也占满，防止消耗品自动落入快捷栏 3..8
        for (ushort slot = 3; slot <= 8; slot++)
            fullItems.Add(new LocalItemAsset(Guid.NewGuid(), blockerGrant.Template, 1, 0, slot, blockerGrant.Attributes, blockerGrant.Raw119, []));

        var (fullTownAcc, fullTownAssets) = BuildTownSessionState(session.Id, fullItems, gold: 100_000);
        store.Seed(fullTownAcc, fullTownAssets);
        await session.SubmitAsync(new SeedCommand(fullTownAcc, fullTownAssets, new LocalChannelState(LocalChannelKind.Town, Ready: true)));

        var prior2 = session.Snapshot.Get<LocalAssetsSnapshot>();
        var eff2 = await session.SubmitAsync(new LocalSystemMailCommand("ispins:w1:1:2", draft1, 1_750_000_001u, PreferDirectBag: true));
        var out2 = eff2.Outcome as LocalCommerceOutcome;
        Check.True(out2 is { Result: LocalCommerceStatus.MailDelivered }, $"Overflow delivery must succeed, got {out2?.Result}: {out2?.Reason}");
        Check.True(out2!.MailId != 0, "Overflowed bag item must generate a system mail");
        Check.Equal(30u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == LocalItemRules.CommonInventoryLocation && r.Template.TemplateId == commonMatTpl.TemplateId).Count);
        var mail = store.Account.Selected!.Gameplay.Mailbox.Mails.Single();
        Check.Equal(1, mail.Attachments.Length);
        Check.Equal(boxTpl.TemplateId, mail.Attachments[0].Asset.Template.TemplateId);
        Check.Equal(2u, mail.Attachments[0].Asset.Count);

        sent.Clear();
        await Client110LegionPreBakalModule.ProjectDirectRewardDeliveryAsync(ctx, 2, prior2, out2, CancellationToken.None);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110EntryPackets.CargoNoticeOpcode && p.Body.Length >= 1 && p.Body[0] == LocalItemRules.CommonInventoryLocation),
            "Overflow delivery must still sync common inventory");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110SkillsMailPackets.MailListNoticeOpcode), "Overflow delivery must emit mailbox notice N97");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 99), "Overflow delivery must emit unread mail alarm N99");

        // 3) 装扮分解在 SpecialLobby 下放行（普通未就绪 Selected 仍拒绝）
        var emblemLeaf = new LocalItemTemplate(201, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashB) { PvfGiftItem = true };
        var avatarTpl = SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar, 1, 100);
        var avatarProduct = new LocalAvatarBoxProduct(avatarTpl, ImmutableDictionary<byte, ushort>.Empty.Add(0, ushort.MaxValue));
        var avatarGrant = LocalGiftSpecialRewards.Avatar(avatarProduct, 0, now, 1234567);
        var (avTownAcc, avTownAssets) = BuildTownSessionState(session.Id, []);
        var avProfile = LocalSpecialAssetsRules.PlanGrant(avTownAcc.Selected!.Gameplay, [avatarGrant]);
        var pendingAvatar = avProfile.SpecialAssets.Items.Single();
        var materializedAvatar = pendingAvatar with { InstanceId = Guid.NewGuid(), Avatar = pendingAvatar.Avatar! with { DetailId = Guid.NewGuid() } };
        var avHero = avTownAcc.Selected! with
        {
            Gameplay = avProfile with { SpecialAssets = avProfile.SpecialAssets with { Items = [materializedAvatar] } }
        };
        var disassemblyCatalog = new StubAvatarDisassemblyCatalog(new LocalAvatarDisassemblyDefinition(
            avatarTpl, 120, ImmutableDictionary<uint, int>.Empty, [new(10, 180, [1000])],
            ImmutableDictionary<uint, LocalAvatarDisassemblyNode>.Empty
                .Add(201, new(emblemLeaf, []))
                .Add(1000, new(null, [new(2, [new(1, new(201, 1, emblemLeaf))])]))));
        var avSpecialAcc = avTownAcc with { Phase = LocalEntryPhase.Selected, Selected = avHero, Characters = [avHero] };
        var disCmd = new LocalAvatarDisassemblyCommand(202, 0, 100);
        Check.Throws<InvalidDataException>(() => LocalAvatarDisassemblyRules.Plan(avSpecialAcc, avTownAssets, disCmd, disassemblyCatalog, 1_750_000_000L, 42, allowSpecialLobby: false));
        var disPlan = LocalAvatarDisassemblyRules.Plan(avSpecialAcc, avTownAssets, disCmd, disassemblyCatalog, 1_750_000_000L, 42, allowSpecialLobby: true);
        LocalAvatarDisassemblyRules.ValidatePlan(avSpecialAcc, avTownAssets, disPlan);
        Check.Equal(0, disPlan.Character.Gameplay.SpecialAssets.Items.Length);
        Check.Equal(2u, LocalItemRules.All(disPlan.Assets).Single(r => r.Template.TemplateId == 201).Count);
    }

    private static Task Client110DungeonEpicDropsSecondaryAndPartyIndependentFixes()
    {
        // 1) SecondaryDropSource 透传 isClient110 能解析带 [dungeon type] 块的 togclearreward.etc
        const string tog110 = """
            [drop prob count] 1
            [drop prob] `default` 1 110 5000 0
            [drop kind prob] 50 50
            [drop item type prob] 100 0 0 0
            [dungeon difficulty drop bonusrate] 1 1.1 1.2 1.3 1.4
            [basis of rarity dicision] 100000 200000 300000 400000 500000 600000 700000 1000000
            [party member drop bonusrate]
            [dungeon type]
            -1 1 1 1 1
            [/dungeon type]
            [/party member drop bonusrate]
            [dungeon difficulty gold drop bonusrate]
            [dungeon type]
            -1 1.02 1.38 1.6 1.9 2
            [/dungeon type]
            [dungeon type]
            110 1.02 1.3 1.4 1.6 1.7
            [/dungeon type]
            [/dungeon difficulty gold drop bonusrate]
            [reward item rate per map max count] 10 100
            """;
        Check.Throws<InvalidDataException>(() => LocalDungeonSecondaryDropSource.Parse("etc/itemdropinfo_togclearreward.etc", tog110, HashA));
        var parsedTog = LocalDungeonSecondaryDropSource.Parse("etc/itemdropinfo_togclearreward.etc", tog110, HashA, isClient110: true);
        Check.True(parsedTog.TowerClearReward is not null, "Client110 SecondaryDropSource must parse [dungeon type] clear reward gold rates");

        // 2) IndependentDrop 在 110CN 下允许组队、允许共同库存材料，并按原版概率 ×3
        var commonMat = new LocalItemTemplate(10327283u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, HashB)
        {
            AccountCommonInventory = true
        };
        const string indScript = """
            [independent drop]
            0 109014001 0 350000 350000 350000 350000 350000 1 2 3 4 2 100 150 -1 1
            [list]
            10327283 1000
            [/list]
            [/independent drop]
            """;
        var indCatalog = LocalIndependentDropCatalog.Parse(indScript, [commonMat], isClient110: true);
        var mob = new LocalDungeonMonster(109014001u, 110, 3, BlocksRoom: true);
        var room = new LocalDungeonRoom(0, 0, 100001u, [mob], Gates: 0);
        var dgn110 = new LocalDungeonDefinition(100002676u, 110, 0, 0, 0, room)
        {
            Rooms = [room],
            ResourceHash = HashA,
            BasisLevel = 140,
            Difficulty = 4,
            HasClient110DropGroups = true
        };
        var partyRun = LocalDungeonState.Empty with
        {
            Phase = LocalDungeonPhase.Ready,
            RunId = Guid.NewGuid(),
            Seed = 12345u,
            Definition = dgn110,
            Room = room,
            PartyMemberCount = 2
        };
        ushort actor = LocalDungeonNavigation.ActorBase(partyRun);
        var partyRewards = indCatalog.Roll(partyRun, actor, mob);
        Check.True(partyRewards.Length == 1 && partyRewards[0].Template?.TemplateId == commonMat.TemplateId,
            "110CN party independent drop (35% * 3 = 100%) must yield common inventory material");
        Check.Equal(2u, partyRewards[0].ItemCount);
        LocalDungeonDropRules.ValidateReward(partyRewards[0]);

        // 3) 110 地图史诗掉落目录（方案 B 轻度养老约 1.5× 原版体感）：
        //    - 110 白图/风暴幽城：英豪领主 45%，普通领主 15%（不再把把保底多件）
        //    - 均衡仲裁者深渊柱子：75% 出 1 件 + 10% 双黄（期望 ~0.85 件/把，不误走周常高级本）
        //    - 风暴逆鳞(普通)：领主 75% 出 1 件（不误走周常高级本）
        //    - 周常高级本(白云溪谷等)：领主保底 1 件 + 35% 第 2 件
        var fixedEpic = new LocalItemTemplate(100090737u, LocalItemKind.Equipment, 3, 58, 12, 1, 35, 105, ushort.MaxValue, HashA);
        var customEpic = new LocalItemTemplate(100120885u, LocalItemKind.Equipment, 3, 58, 13, 1, 35, 105, ushort.MaxValue, HashB);
        var epicCatalog = LocalClient110EpicDropCatalog.Parse([fixedEpic], [customEpic]);
        Check.Equal(1, epicCatalog.FixedEpicCount);
        Check.Equal(1, epicCatalog.CustomEpicCount);

        int nightmareHits = 0;
        for (uint seed = 1; seed <= 400; seed++)
        {
            var r = partyRun with { Seed = seed };
            var d = epicCatalog.Roll(r, actor, mob, isNamed: false);
            Check.True(d.Length <= 1, $"White/StormCastle boss should drop 0..1 epic, got {d.Length}");
            if (d.Length > 0)
            {
                nightmareHits++;
                foreach (var reward in d)
                {
                    LocalDungeonDropRules.ValidateReward(reward);
                    Check.True(reward.Template?.TemplateId is 100090737u or 100120885u);
                    Check.True(reward.QualitySeed is > 0 and < 999_999_999);
                    Check.Equal((ushort)35, reward.Durability);
                }
            }
        }
        Check.True(nightmareHits is >= 140 and <= 220, $"Nightmare/Heroic boss 45% (expected ~180/400) produced {nightmareHits}/400");

        // 普通难度 (15%) 抽样 400 次确认概率在合理区间（35..90）且确定性可重放
        var normalDgn = dgn110 with { Difficulty = 0 };
        int hits = 0;
        for (uint seed = 1; seed <= 400; seed++)
        {
            var r = partyRun with { Seed = seed, Definition = normalDgn };
            var d = epicCatalog.Roll(r, actor, mob, isNamed: false);
            if (d.Length > 0) hits++;
        }
        Check.True(hits is >= 35 and <= 90, $"Normal boss 15% (expected ~60/400) produced {hits}/400");

        // 110 级剧情本（如 100003217 龙之庭院）：仅领主保留 5%~10% 惊喜掉率，关闭小怪与精英史诗掉落
        var storyDgn0 = dgn110 with
        {
            Id = 100003217u,
            Difficulty = 0,
            QuestConnections = [13761],
            Client110RelaxedStory = true
        };
        var storyDgn3 = storyDgn0 with { Difficulty = 3 };
        var storyNormalMob = new LocalDungeonMonster(109014951u, 110, 0, true);
        var storyEliteMob = new LocalDungeonMonster(109015203u, 110, 1, true);
        int storyBoss0Hits = 0, storyBoss3Hits = 0;
        for (uint seed = 1; seed <= 400; seed++)
        {
            Check.Equal(0, epicCatalog.Roll(partyRun with { Seed = seed, Definition = storyDgn3 }, actor, storyNormalMob, isNamed: false).Length);
            Check.Equal(0, epicCatalog.Roll(partyRun with { Seed = seed, Definition = storyDgn3 }, actor, storyEliteMob, isNamed: true).Length);
            var b0 = epicCatalog.Roll(partyRun with { Seed = seed, Definition = storyDgn0 }, actor, mob, isNamed: false);
            var b3 = epicCatalog.Roll(partyRun with { Seed = seed, Definition = storyDgn3 }, actor, mob, isNamed: false);
            Check.True(b0.Length <= 1 && b3.Length <= 1);
            storyBoss0Hits += b0.Length;
            storyBoss3Hits += b3.Length;
        }
        Check.True(storyBoss0Hits is >= 8 and <= 36, $"Story boss diff0 5% (expected ~20/400) produced {storyBoss0Hits}/400");
        Check.True(storyBoss3Hits is >= 22 and <= 62, $"Story boss diff3 10% (expected ~40/400) produced {storyBoss3Hits}/400");

        // 风暴逆鳞(普通)领主 75%（0..1 件），不再误判为周常高级本保底 2 件
        var stormWrathNormalDgn = dgn110 with
        {
            Id = 100003295u,
            MinimumLevel = 1,
            Difficulty = 0,
            DisableDrops = false,
            DisableClearReward = true,
            UsesOrdinaryRewards = true,
            UsesOrdinaryMonsterDrops = true,
            HasClient110DropGroups = true
        };
        Check.True(stormWrathNormalDgn.AllowsOrdinaryMonsterDrops,
            "Storm Wrath / 110 advanced dungeons must allow ordinary monster drops");
        int stormHits = 0;
        for (uint seed = 1; seed <= 400; seed++)
        {
            var d = epicCatalog.Roll(partyRun with { Seed = seed, Definition = stormWrathNormalDgn }, actor, mob, isNamed: false);
            Check.True(d.Length <= 1, $"Storm Wrath normal boss must drop 0..1 epic, got {d.Length}");
            stormHits += d.Length;
        }
        Check.True(stormHits is >= 260 and <= 340, $"Storm Wrath normal boss 75% (expected ~300/400) produced {stormHits}/400");

        // 均衡仲裁者(100003305)深渊柱子：75% 出 1 件 + 10% 双黄（期望 ~0.85 件/把，不保底 2~3 件）
        var arbitratorDgn = stormWrathNormalDgn with { Id = LocalDungeonCombatRules.ArbitratorDungeonId };
        var arbitratorPillar = new LocalDungeonMonster(LocalDungeonCombatRules.ArbitratorDropDummyCode, 110, 3, true) { HellPhase = 2 };
        int arbTotal = 0, arbDouble = 0, arbZero = 0;
        for (uint seed = 1; seed <= 400; seed++)
        {
            var d = epicCatalog.Roll(partyRun with { Seed = seed, Definition = arbitratorDgn }, actor, arbitratorPillar, isNamed: false);
            Check.True(d.Length <= 2, $"Arbitrator pillar without pity must drop 0..2 epics, got {d.Length}");
            arbTotal += d.Length;
            if (d.Length == 2) arbDouble++;
            if (d.Length == 0) arbZero++;
        }
        Check.True(arbTotal is >= 290 and <= 390, $"Arbitrator pillar expected ~340/400 epics, got {arbTotal}/400");
        Check.True(arbDouble is >= 18 and <= 65, $"Arbitrator double epic 10% expected ~40/400, got {arbDouble}/400");
        Check.True(arbZero is >= 70 and <= 135, $"Arbitrator zero-epic 25% expected ~100/400, got {arbZero}/400");

        // 周常高级本(白云溪谷 100003312)：领主保底 1 件 + 35% 第 2 件
        var weeklyAdvDgn = stormWrathNormalDgn with { Id = 100003312u };
        int advTotal = 0, advDouble = 0;
        for (uint seed = 1; seed <= 400; seed++)
        {
            var d = epicCatalog.Roll(partyRun with { Seed = seed, Definition = weeklyAdvDgn }, actor, mob, isNamed: false);
            Check.True(d.Length is 1 or 2, $"Weekly advanced boss must drop 1..2 epics, got {d.Length}");
            advTotal += d.Length;
            if (d.Length == 2) advDouble++;
        }
        Check.True(advDouble is >= 105 and <= 175, $"Weekly advanced boss 35% bonus expected ~140/400, got {advDouble}/400");
        Check.True(advTotal == 400 + advDouble);

        // 校验 105 史诗分类器放行正规 105 史诗/自定义/本源与胜负之役武器，排除占位/测试/期限/融合/新手过渡/先驱者/巴卡尔三龙武器
        Check.True(LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`双面星云皮大衣`\n[minimum level]\n105\n[rarity]\n4\n", out bool c1) && !c1);
        Check.True(LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`吞噬本源短剑`\n[minimum level]\n105\n[rarity]\n4\n", out bool c1b) && !c1b);
        Check.True(LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`蓝灵绿玉石护腿`\n[minimum level]\n105\n[rarity]\n4\n", out bool c2) && c2);
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`火龙 : 沸腾的龙之息`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`焚烬龙焰 : 短剑`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`神 : 蓝灵绿玉石护腿`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`name_106040794`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`正规名`\n[buff basic explain]\n`buff_basic_explain_106040794`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`测试用dummy上衣`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`吞噬本源短剑 (期限)`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`吞噬本源短剑`\n[expiration date]\n`2024-03-07 06:00:00`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`成长的冒险家轻甲下装`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`先驱者的匕首`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`寂灭之信匕首`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`冰封之御匕首`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`怒战之意匕首`\n[minimum level]\n105\n[rarity]\n4\n", out _));
        Check.True(!LocalClient110EpicDropCatalog.TryClassify105Epic("[name]\n`测试史诗`\n[minimum level]\n105\n[rarity]\n4\n[disable random drop]\n", out _));
        return Task.CompletedTask;
    }

    private static async Task Client110LegionAndPreBakalEquipmentFlipRewardsFlow()
    {
        var pool = Client110LegionEquipmentRewardPool.Default;

        // 1) 伊斯大陆（原版结构 + 稀有概率×3）：1/2阶 0史诗 + 3.75%贴膜；3阶 60%定制 + 3.75%贴膜；全通无保底贴膜
        int ispinsTier1Epics = 0, ispinsTier1Fusions = 0;
        int ispinsTier3Customs = 0, ispinsTier3Fusions = 0;
        for (int i = 0; i < 400; i++)
        {
            var (t1Basic, t1Extra) = Client110LegionPreBakalModule.RollLegionStageEquipments(
                pool, pool.IspinsFusions, $"ispins:t1:{i}",
                guaranteedEpics: 0, bonusCustomChancePer10000: 0, fusionChancePer10000: 375, includeGuaranteedFusion: false);
            Check.Equal(0, t1Extra.Length);
            foreach (uint id in t1Basic)
            {
                if (pool.IspinsFusions.Contains(id)) ispinsTier1Fusions++;
                else ispinsTier1Epics++;
            }

            var (t3Basic, t3Extra) = Client110LegionPreBakalModule.RollLegionStageEquipments(
                pool, pool.IspinsFusions, $"ispins:t3:{i}",
                guaranteedEpics: 0, bonusCustomChancePer10000: 6_000, fusionChancePer10000: 375, includeGuaranteedFusion: false);
            Check.Equal(0, t3Extra.Length);
            foreach (uint id in t3Basic)
            {
                if (pool.IspinsFusions.Contains(id)) ispinsTier3Fusions++;
                else { Check.True(pool.CustomEpics.Contains(id), "Ispins tier 3 bonus must be custom epic"); ispinsTier3Customs++; }
            }
        }
        Check.Equal(0, ispinsTier1Epics);
        Check.True(ispinsTier1Fusions is > 0 and < 40, $"Ispins tier 1 fusion rate (~3.75%) out of band: {ispinsTier1Fusions}/400");
        Check.True(ispinsTier3Customs is > 180 and < 300, $"Ispins tier 3 custom rate (~60%) out of band: {ispinsTier3Customs}/400");
        Check.True(ispinsTier3Fusions is > 0 and < 40, $"Ispins tier 3 fusion rate (~3.75%) out of band: {ispinsTier3Fusions}/400");

        // 2) 次元回廊（原版结构 + 稀有概率×3）：1/2阶 0史诗 + 5%贴膜；超越阶 60%定制 + 5%贴膜；全通无保底贴膜
        var (cloisterBasic, cloisterExtra) = Client110LegionPreBakalModule.RollLegionStageEquipments(
            pool, pool.CloisterFusions, "cloister:test:t1",
            guaranteedEpics: 0, bonusCustomChancePer10000: 0, fusionChancePer10000: 500, includeGuaranteedFusion: false);
        Check.Equal(0, cloisterExtra.Length);
        Check.True(cloisterBasic.All(id => pool.CloisterFusions.Contains(id)), "Cloister tier 1/2 flip only rolls optional fusion");

        // 3) 幽暗岛：1阶必1史诗/0贴膜；因果毁灭必2史诗(含定制) + 必1幽暗岛贴膜
        var (duskyT1Basic, duskyT1Extra) = Client110LegionPreBakalModule.RollLegionStageEquipments(
            pool, pool.DuskyFusions, "dusky:test:t1",
            guaranteedEpics: 1, bonusCustomChancePer10000: 0, fusionChancePer10000: 0, includeGuaranteedFusion: false);
        Check.Equal(1, duskyT1Basic.Length);
        Check.Equal(0, duskyT1Extra.Length);

        var (duskyLibBasic, duskyLibExtra) = Client110LegionPreBakalModule.RollLegionStageEquipments(
            pool, pool.DuskyFusions, "dusky:test:lib",
            guaranteedEpics: 2, bonusCustomChancePer10000: 0, fusionChancePer10000: 0,
            customSharePer10000: 6_000, forceFirstCustomEpic: true, includeGuaranteedFusion: true);
        Check.Equal(2, duskyLibBasic.Length);
        Check.True(pool.CustomEpics.Contains(duskyLibBasic[0]), "Dusky liberation must guarantee a custom epic");
        Check.True(duskyLibExtra.Length == 1 && pool.DuskyFusions.Contains(duskyLibExtra[0]), "Dusky liberation must guarantee a Dusky fusion");

        // 4) 机械崛起：开战通关：必1史诗 + 50%追加第2件 + 10%巴卡尔防具贴膜（不再硬保底3史诗+1贴膜）
        int preBakalMin = int.MaxValue, preBakalMax = 0, preBakalFusions = 0;
        for (int i = 0; i < 200; i++)
        {
            var eq = Client110LegionPreBakalModule.RollPreBakalEquipments(pool, $"prebakal:test:{i}");
            preBakalMin = Math.Min(preBakalMin, eq.Length);
            preBakalMax = Math.Max(preBakalMax, eq.Length);
            if (eq.Any(id => pool.BakalFusions.Contains(id))) preBakalFusions++;
        }
        Check.Equal(1, preBakalMin);
        Check.True(preBakalMax <= 3, "PreBakal max flip equipment count must be <= 3");
        Check.True(preBakalFusions is > 5 and < 50, $"PreBakal fusion rate (~10%) out of band: {preBakalFusions}/200");

        // 5) 巴卡尔攻坚战（普通/困难）：必出 4~8 件 105 史诗 + 15% 巴卡尔融合贴膜 + 1.5% 紫金定制
        int bakalMin = int.MaxValue, bakalMax = 0, bakalFusions = 0, bakalSurprises = 0;
        for (int i = 0; i < 400; i++)
        {
            var (personal, fusionId, surpriseId) = Client110BakalRaidModule.Client110BakalRaidCoordinator.RollBakalRaidEquipments(
                pool, isHard: i % 2 == 1, $"bakal:test:{i}");
            bakalMin = Math.Min(bakalMin, personal.Length);
            bakalMax = Math.Max(bakalMax, personal.Length);
            if (fusionId != 0) { Check.True(pool.BakalFusions.Contains(fusionId)); bakalFusions++; }
            if (surpriseId != 0) { Check.True(pool.CustomEpics.Contains(surpriseId)); bakalSurprises++; }
        }
        Check.Equal(4, bakalMin);
        Check.Equal(8, bakalMax);
        Check.True(bakalFusions is > 30 and < 95, $"Bakal raid fusion rate (~15%) out of band: {bakalFusions}/400");
        Check.True(bakalSurprises is > 0 and < 20, $"Bakal raid surprise rate (~1.5%) out of band: {bakalSurprises}/400");

        // 6) 端到端直发背包验证：材料 + 105 史诗 + 贴膜全部直接进背包（0 封邮件）
        var matTpl = new LocalItemTemplate(10334653u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, HashA);
        var epicTpl = new LocalItemTemplate(duskyLibBasic[0], LocalItemKind.Equipment, 3, 58, 12, 1, 35, 105, ushort.MaxValue, HashB);
        var fusionTpl = new LocalItemTemplate(duskyLibExtra[0], LocalItemKind.Equipment, 3, 58, 17, 1, 35, 105, ushort.MaxValue, HashC);

        var store = new InMemoryGrowthStore();
        var templates = new StubItemTemplates(matTpl, epicTpl, fusionTpl);
        var commerce = new LocalCommerceExecutor(store, new DummyCommerceCatalog(), templates, new LocalMailboxPresentationExecutor(new SeedOnlyExecutor()));
        await using var session = new GameSession(65, commerce);
        var (townAcc, townAssets) = BuildTownSessionState(session.Id, [], gold: 50_000);
        var specialAcc = townAcc with { Phase = LocalEntryPhase.Selected };
        var specialChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(146, 1, 562, 234, 0))
        {
            SpecialChannelId = 81,
            RelaxedClient110Admission = true
        };
        store.Seed(specialAcc, townAssets);
        await session.SubmitAsync(new SeedCommand(specialAcc, townAssets, specialChannel));

        var now = DateTimeOffset.FromUnixTimeSeconds(1_750_000_100L);
        var draft = new LocalSystemMailDraft("失落之地：伊斯大陆", "伊斯大陆作战通关奖励", "请查收", 0,
            [
                Client110LegionPreBakalModule.BuildDirectRewardGrant(matTpl, 40, now),
                Client110LegionPreBakalModule.BuildDirectRewardGrant(epicTpl, 1, now, 123_456_789u),
                Client110LegionPreBakalModule.BuildDirectRewardGrant(fusionTpl, 1, now, 234_567_891u)
            ]);
        var eff = await session.SubmitAsync(new LocalSystemMailCommand("ispins:w2:3:1", draft, 1_750_000_100u, PreferDirectBag: true));
        var outcome = eff.Outcome as LocalCommerceOutcome;
        Check.True(outcome is { Result: LocalCommerceStatus.MailDelivered, MailId: 0L }, "Legion material + epic + fusion must go directly into bag");
        Check.Equal(40u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == matTpl.TemplateId).Count);
        var bagEpic = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == epicTpl.TemplateId);
        var bagFusion = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Template.TemplateId == fusionTpl.TemplateId);
        Check.True(bagEpic.Slot is >= 3 and <= 58 && bagEpic.Attributes.QualitySeed == 123_456_789u);
        Check.True(bagFusion.Slot is >= 3 and <= 58 && bagFusion.Attributes.QualitySeed == 234_567_891u);
    }

    private static async Task Client110BagSortLockAsync()
    {
        var template = new LocalItemTemplate(10334910u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA);
        var item = new LocalItemAsset(Guid.NewGuid(), template, 2, 0, 113, new(0, 0), new byte[119].ToImmutableArray(), []);
        var other = item with { InstanceId = Guid.NewGuid(), Count = 1, Slot = 115 };
        var store = new InMemoryGrowthStore();
        await using var session = new GameSession(65, new LocalAssetsExecutor(store, new SeedOnlyExecutor()));
        var (account, assets) = BuildTownSessionState(session.Id, [item, other]);
        assets = assets with { BagExpansion = 24 };
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets));

        var replies = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            replies.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var routes = Client110AssetsSkillsModule.Routes([]).ToDictionary(route => route.Key.Opcode, route => route.Value);
        async Task<RouteResult> SendAsync(ushort opcode, byte[] payload)
        {
            replies.Clear();
            return await routes[opcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 10, false, payload, []),
                context, CancellationToken.None);
        }

        LocalItemAsset CurrentItem(LocalAssetsSnapshot snapshot)
            => LocalItemRules.All(snapshot).Single(row => row.InstanceId == item.InstanceId);
        var initialRevision = store.CurrentAssets.Revision;
        store.FailNextCommit = true;
        var failed = await SendAsync(705, [0, 0x71, 0]);
        Check.Equal("Client110BagSortLockRejected", failed.Outcome);
        Check.Bytes([0, 1, 0, 0], replies.Single(reply => reply.Class == 1 && reply.Opcode == 705).Body);
        Check.Equal(initialRevision, store.CurrentAssets.Revision);
        Check.Equal((byte)0, CurrentItem(store.CurrentAssets).Raw119[0x60]);
        Check.Equal((byte)0, CurrentItem(session.Snapshot.Get<LocalAssetsSnapshot>()!).Raw119[0x60]);

        await SendAsync(705, [0, 0x71, 0]);
        Check.Bytes([1, 0, 0x71, 0], replies.Single(reply => reply.Class == 1 && reply.Opcode == 705).Body);
        var locked = CurrentItem(store.CurrentAssets);
        var reloaded = await store.ReadAssetsAsync(store.Account, CancellationToken.None);
        var projected = Client110AssetsPackets.ItemRow(
            Client110AssetsSkillsModule.BuildBagViews(reloaded, 0).Single(row => row.Slot == item.Slot));
        Check.Equal((byte)1, projected[0x60]);
        Check.Equal((byte)1, locked.Raw119[0x60]);
        Check.True(!locked.Attributes.Locked);
        long revision = store.CurrentAssets.Revision;
        await SendAsync(705, [0, 0x71, 0]);
        Check.Equal(revision, store.CurrentAssets.Revision);
        await SendAsync(705, [0, 0x74, 0]);
        Check.Equal((byte)0, replies.Single(reply => reply.Class == 1 && reply.Opcode == 705).Body[0]);
        Check.Equal(revision, store.CurrentAssets.Revision);

        var positions = Enumerable.Range(0, 375).Select(i => (ushort)i).ToArray();
        (positions[113], positions[114]) = (positions[114], positions[113]);
        var sort = new LocalClient110PermutationSortCommand(0, 2, [.. positions]);
        Check.Equal((ushort)113, CurrentItem(LocalInventorySortRules.PlanClient110Permutation(
            store.Account, store.CurrentAssets, sort)).Slot);
        var corrupt = LocalItemRules.WithItems(store.CurrentAssets, [locked with { Raw119 = default }, other]);
        Check.Throws<InvalidDataException>(() => LocalInventorySortRules.PlanClient110Permutation(store.Account, corrupt, sort));

        var moved = await session.SubmitAsync(new LocalAssetsMoveCommand(
            new LocalAssetMove(11, 0, 113, template.TemplateId, 0, 0, 114, 0, 0, uint.MaxValue, 0, 0)));
        Check.True(moved.Outcome is LocalAssetsOutcome { Result: LocalAssetsStatus.Moved });
        Check.Equal((ushort)114, CurrentItem(store.CurrentAssets).Slot);
        Check.Equal((byte)1, CurrentItem(store.CurrentAssets).Raw119[0x60]);

        var merge = new LocalAssetMove(12, 0, 114, template.TemplateId, 1, 0, 115, template.TemplateId, 0, uint.MaxValue, 0, 0);
        var blockedMerge = await session.SubmitAsync(new LocalAssetsMoveCommand(merge));
        Check.True(blockedMerge.Outcome is LocalAssetsOutcome { Result: LocalAssetsStatus.Rejected });
        Check.Equal(2u, CurrentItem(store.CurrentAssets).Count);
        Check.Equal(1u, LocalItemRules.All(store.CurrentAssets).Single(row => row.InstanceId == other.InstanceId).Count);

        await SendAsync(706, [0, 0x72, 0]);
        Check.Bytes([1, 0, 0x72, 0], replies.Single(reply => reply.Class == 1 && reply.Opcode == 706).Body);
        Check.Equal((byte)0, CurrentItem(store.CurrentAssets).Raw119[0x60]);
        Check.Equal((ushort)113, CurrentItem(LocalInventorySortRules.PlanClient110Permutation(
            store.Account, store.CurrentAssets, sort)).Slot);
        var merged = await session.SubmitAsync(new LocalAssetsMoveCommand(merge with { Sequence = 13 }));
        Check.True(merged.Outcome is LocalAssetsOutcome { Result: LocalAssetsStatus.Moved });
        Check.Equal(1u, CurrentItem(store.CurrentAssets).Count);
        Check.Equal(2u, LocalItemRules.All(store.CurrentAssets).Single(row => row.InstanceId == other.InstanceId).Count);
    }

    private static async Task Client110PersonalCargoSortLockAsync()
    {
        var template = new LocalItemTemplate(10334910u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA);
        var item = new LocalItemAsset(Guid.NewGuid(), template, 2, 2, 88, new(0, 0), new byte[119].ToImmutableArray(), []);
        var other = item with { InstanceId = Guid.NewGuid(), Count = 1, Slot = 90 };
        var store = new InMemoryGrowthStore();
        await using var session = new GameSession(65, new LocalAssetsExecutor(store, new SeedOnlyExecutor()));
        var (account, assets) = BuildTownSessionState(session.Id, [item, other]);
        assets = assets with { PersonalCargoCapacity = 96 };
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets));

        var replies = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            replies.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var routes = Client110AssetsSkillsModule.Routes([]).ToDictionary(route => route.Key.Opcode, route => route.Value);
        async Task<RouteResult> SendAsync(ushort opcode, byte[] payload, ushort sequence)
        {
            replies.Clear();
            return await routes[opcode].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, sequence, false, payload, []),
                context, CancellationToken.None);
        }

        LocalItemAsset Item(LocalAssetsSnapshot snapshot) => LocalItemRules.All(snapshot).Single(row => row.InstanceId == item.InstanceId);
        long initialRevision = store.CurrentAssets.Revision;
        store.FailNextCommit = true;
        byte[] lockRequest = Convert.FromHexString("025800");
        Check.Equal("Client110BagSortLockRejected", (await SendAsync(705, lockRequest, 40)).Outcome);
        Check.True(!store.FailNextCommit);
        Check.Bytes([0, 1, 0, 2], replies.Single().Body);
        Check.Equal(initialRevision, store.CurrentAssets.Revision);
        Check.Equal((byte)0, Item(store.CurrentAssets).Raw119[0x60]);
        Check.Equal((byte)0, Item(session.Snapshot.Get<LocalAssetsSnapshot>()!).Raw119[0x60]);

        Check.Equal("Client110BagSortLockAccepted", (await SendAsync(705, lockRequest, 40)).Outcome);
        Check.Bytes([1, 2, 88, 0], replies.Single().Body);
        long lockedRevision = store.CurrentAssets.Revision;
        Check.Equal("Client110BagSortLockAccepted", (await SendAsync(705, lockRequest, 41)).Outcome);
        Check.Equal(lockedRevision, store.CurrentAssets.Revision);
        foreach (byte[] invalid in new byte[][] { [2, 89, 0], [2, 96, 0], [12, 88, 0], [49, 88, 0] })
        {
            Check.Equal("Client110BagSortLockRejected", (await SendAsync(705, invalid, 42)).Outcome);
            Check.Equal(lockedRevision, store.CurrentAssets.Revision);
        }

        // The same ordinary cargo N13 projection used on entry reads only committed state.
        var reloaded = await store.ReadAssetsAsync(store.Account, CancellationToken.None);
        replies.Clear();
        await Client110AssetsSkillsModule.ProjectBagAsync(context, 43, reloaded, CancellationToken.None);
        var cargo = replies.Single(reply => reply.Class == 0 && reply.Opcode == 13 && reply.Body[0] == 2);
        Check.Equal((ushort)96, BinaryPrimitives.ReadUInt16LittleEndian(cargo.Body.AsSpan(1)));
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(cargo.Body.AsSpan(3)));
        Check.Equal((ushort)88, BinaryPrimitives.ReadUInt16LittleEndian(cargo.Body.AsSpan(5)));
        Check.Equal((byte)1, cargo.Body[5 + 0x60]);
        Check.True(!Item(reloaded).Attributes.Locked);

        var positions = Enumerable.Range(0, 96).Select(slot => (ushort)slot).ToArray();
        (positions[88], positions[89]) = (positions[89], positions[88]);
        (positions[90], positions[91]) = (positions[91], positions[90]);
        byte[] SortBody()
        {
            var writer = new PacketWriter(4 + positions.Length * 2).U8(2).U8(20).U16((ushort)positions.Length);
            foreach (ushort position in positions) writer.U16(position);
            return writer.Bytes();
        }
        await SendAsync(20, SortBody(), 44);
        Check.Equal((ushort)88, Item(store.CurrentAssets).Slot);
        Check.Equal((ushort)91, LocalItemRules.All(store.CurrentAssets).Single(row => row.InstanceId == other.InstanceId).Slot);

        byte[] move = new PacketWriter(28).U8(2).U16(88).U32(template.TemplateId).U32(0)
            .U8(2).U16(89).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
        await SendAsync(19, move, 45);
        Check.Equal((byte)1, replies.Single(reply => reply.Class == 1 && reply.Opcode == 19).Body[0]);
        Check.Equal((ushort)89, Item(store.CurrentAssets).Slot);
        Check.Equal((byte)1, Item(store.CurrentAssets).Raw119[0x60]);

        Check.Equal("Client110BagSortLockAccepted", (await SendAsync(706, [2, 89, 0], 46)).Outcome);
        Check.Bytes([1, 2, 89, 0], replies.Single().Body);
        positions[90] = 90;
        positions[91] = 91;
        await SendAsync(20, SortBody(), 47);
        Check.Equal((ushort)88, Item(store.CurrentAssets).Slot);
        Check.Equal((byte)0, Item(store.CurrentAssets).Raw119[0x60]);
    }

    private static Task Client110PermutationSortForwardDirectionZeroGaps()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_750_000_200L);
        var consumableTpl = new LocalItemTemplate(10334910u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA);

        // 1) 普通背包消耗品栏（复现 frames.jsonl line 16055：槽位 65..67，其中 66 空、67..70 有物，
        //    客户端发正向置换 positions[67]=66, [68]=67, [69]=68, [70]=69, [66]=70，整理后应连续占用 65..69 无空格）
        var bagItems = new List<LocalItemAsset>();
        foreach (ushort slot in new ushort[] { 65, 67, 68, 69, 70 })
            bagItems.Add(new LocalItemAsset(Guid.NewGuid(), consumableTpl, slot, 0, slot, new(0, 0), new byte[119].ToImmutableArray(), []));

        var (acc, assets) = BuildTownSessionState(Guid.NewGuid(), bagItems, gold: 10_000);
        assets = assets with { BagExpansion = 24, PersonalCargoCapacity = 48 };
        var pos = Enumerable.Range(0, 375).Select(i => (ushort)i).ToArray();
        pos[66] = 70;
        pos[67] = 66;
        pos[68] = 67;
        pos[69] = 68;
        pos[70] = 69;

        var sortedBag = LocalInventorySortRules.PlanClient110Permutation(
            acc, assets, new LocalClient110PermutationSortCommand(0, 2, [.. pos]));
        var bagSlots = LocalItemRules.All(sortedBag).Where(r => r.Location == 0).OrderBy(r => r.Slot).ToArray();
        Check.Equal(5, bagSlots.Length);
        Check.True(bagSlots.Select(r => r.Slot).SequenceEqual([(ushort)65, (ushort)66, (ushort)67, (ushort)68, (ushort)69]),
            "Bag permutation sort must compact slots 65..69 with zero middle gaps");
        Check.Equal(67u, bagSlots[1].Count); // 原 67 号槽物品左移到 66 号槽
        Check.Equal(70u, bagSlots[4].Count); // 原 70 号槽物品左移到 69 号槽

        // 2) 个人仓库（复现 frames.jsonl line 19116 多环压缩：0,1,4,5,8 有物，2,3,6,7 空 -> 压紧到 0..4 无空格）
        var cargoItems = new List<LocalItemAsset>();
        foreach (ushort slot in new ushort[] { 0, 1, 4, 5, 8 })
            cargoItems.Add(new LocalItemAsset(Guid.NewGuid(), consumableTpl, (uint)(slot + 1), 2, slot, new(0, 0), new byte[119].ToImmutableArray(), []));
        var (cargoAcc, cargoAssets) = BuildTownSessionState(Guid.NewGuid(), cargoItems, gold: 10_000);
        cargoAssets = cargoAssets with { PersonalCargoCapacity = 48 };
        var cargoPos = Enumerable.Range(0, 64).Select(i => (ushort)i).ToArray();
        // 正向映射：4->2, 5->3, 8->4, 2->5, 3->8（5-cycle，逆向求逆会留空格，正向 0 空格）
        cargoPos[4] = 2;
        cargoPos[5] = 3;
        cargoPos[8] = 4;
        cargoPos[2] = 5;
        cargoPos[3] = 8;

        var sortedCargo = LocalInventorySortRules.PlanClient110Permutation(
            cargoAcc, cargoAssets, new LocalClient110PermutationSortCommand(2, 22, [.. cargoPos]));
        var cargoSlots = LocalItemRules.All(sortedCargo).Where(r => r.Location == 2).OrderBy(r => r.Slot).ToArray();
        Check.True(cargoSlots.Select(r => r.Slot).SequenceEqual([(ushort)0, (ushort)1, (ushort)2, (ushort)3, (ushort)4]),
            "Cargo permutation sort must compact slots 0..4 with zero middle gaps");
        Check.Equal(5u, cargoSlots[2].Count); // 原 slot 4 (count=5) -> slot 2
        Check.Equal(9u, cargoSlots[4].Count); // 原 slot 8 (count=9) -> slot 4

        // 3) 特殊背包（时装 list=1）：slot 0 空，slot 1,2 有时装 -> 正向 1->0, 2->1, 0->2 压紧到 0,1 无空格
        var avTpl = SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar, 1, 100);
        var avProduct = new LocalAvatarBoxProduct(avTpl, ImmutableDictionary<byte, ushort>.Empty.Add(0, ushort.MaxValue));
        var g1 = LocalGiftSpecialRewards.Avatar(avProduct, 0, now, 111111);
        var g2 = LocalGiftSpecialRewards.Avatar(avProduct, 0, now, 222222);
        var avProfile = LocalSpecialAssetsRules.PlanGrant(acc.Selected!.Gameplay, [g1, g2]);
        var seededAvs = avProfile.SpecialAssets.Items.Select((item, idx) => item with
        {
            InstanceId = Guid.NewGuid(),
            Slot = (ushort)(idx + 1), // 放在 slot 1 和 slot 2，留出 slot 0 空格
            Avatar = item.Avatar! with { DetailId = Guid.NewGuid() }
        }).ToImmutableArray();
        var avHero = acc.Selected! with
        {
            Gameplay = avProfile with { SpecialAssets = avProfile.SpecialAssets with { Items = seededAvs } }
        };
        var avAcc = acc with { Selected = avHero, Characters = [avHero] };
        var avPos = Enumerable.Range(0, 280).Select(i => (ushort)i).ToArray();
        avPos[1] = 0;
        avPos[2] = 1;
        avPos[0] = 2;
        var sortedChar = LocalInventorySortRules.PlanClient110SpecialPermutation(
            avAcc, assets, new LocalClient110PermutationSortCommand(1, 8, [.. avPos]));
        var avSlots = sortedChar.Gameplay.SpecialAssets.Items.Where(r => r.Location == 1).OrderBy(r => r.Slot).Select(r => r.Slot).ToArray();
        Check.True(avSlots.SequenceEqual([(ushort)0, (ushort)1]), "Avatar special permutation sort must compact slots 0..1 with zero gaps");
        return Task.CompletedTask;
    }

    private sealed class DummyCommerceCatalog : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new InvalidDataException("Unused");
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new InvalidDataException("Unused");
        public uint SalePrice(uint template) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
        public void RequireNpc(LocalCharacter character, uint npc) => throw new InvalidDataException("Unused");
    }

    private sealed class StubAvatarDisassemblyCatalog(LocalAvatarDisassemblyDefinition def) : ILocalAvatarDisassemblyCatalog
    {
        public LocalAvatarDisassemblyDefinition? Get(uint template) => template == def.Template.TemplateId ? def : null;
    }

    private sealed record SeedCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalChannelState? Channel = null) : SessionCommand;
    private sealed record SeedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalChannelState? Channel = null) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => Channel is null ? [Account, Assets] : [Account, Assets, Channel];
    }

    private static Task Client110DungeonDropLegionFlipAndLotteryOptionLevelSeeding()
    {
        // 1) 验证 Client110GrowthCatalog.ParseOptionDropTables 同时解析 [dungeon drop index] / [monster drop index] 与设计表
        const string sampleDropTable = """
            [dungeon drop index]
            100002950 24 100003312 20
            [/dungeon drop index]
            [monster drop index]
            407004848 105 0
            [/monster drop index]
            [random option level design]
            24 `epic` 0 5
            50 100 0 0 0 0
            60 0 100 0 0 0
            65 0 0 100 0 0
            70 0 0 0 100 0
            75 0 0 0 0 100
            [/random option level design]
            [random option level design]
            20 `epic` 0 3
            68 100 0 0
            72 0 100 0
            76 0 0 100
            [/random option level design]
            [random option level design]
            105 `epic` 0 1
            62 100
            [/random option level design]
            """;
        var parsedTables = Client110GrowthCatalog.ParseOptionDropTables(sampleDropTable);
        Check.Equal(24, parsedTables.DungeonGroups[100002950]);
        Check.Equal(20, parsedTables.DungeonGroups[100003312]);
        Check.Equal((105, 0), parsedTables.MonsterGroups[407004848]);
        Check.Equal(5, parsedTables.Designs[(24, 4, 0)].Length);

        // 2) 验证 LocalDungeonDropRules.Freeze 对 105 史诗自动按副本难度冻结原版词条等级（而非 30 级），且 100 级装备零污染
        var growth = new OptionSeedingTestGrowthCatalog();
        var epic105 = new LocalItemTemplate(100090737u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, ushort.MaxValue, HashB)
        { WornSlotIsNative = true };
        var epic100 = new LocalItemTemplate(100010001u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 100, ushort.MaxValue, HashC)
        { WornSlotIsNative = true };

        var room = new LocalDungeonRoom(0, 0, 1001u, [], Gates: 0);
        var dungeonDef = new LocalDungeonDefinition(100002950u, 110, 0, 0, 0, room)
        {
            Rooms = [room],
            ResourceHash = HashA,
            Difficulty = 4
        };
        var run = LocalDungeonState.Empty with
        {
            Phase = LocalDungeonPhase.Ready,
            RunId = Guid.NewGuid(),
            Definition = dungeonDef,
            Room = room,
            NextGroundSlot = 1
        };

        var frozen = LocalDungeonDropRules.Freeze(
            run, room, 402, 1,
            [new LocalDungeonDropReward(0, epic105, 123_456u, 35), new LocalDungeonDropReward(0, epic100, 654_321u, 35)],
            DateTimeOffset.UtcNow,
            growth110: growth,
            monsterId: 1001);
        Check.Equal(2, frozen.Length);
        var frozen105Opt = frozen[0].Reward.Epic110Options;
        Check.True(frozen105Opt is not null, "105 epic ground drop must freeze Epic110Options");
        Check.Equal(growth.ExpForLevel(75), frozen105Opt!.OptionExp);
        Check.Equal((ushort)7, frozen105Opt.Option0);
        Check.True(frozen[1].Reward.Epic110Options is null, "100-cap equipment ground drop must stay null");

        // 确定性复现检查
        var frozenAgain = LocalDungeonDropRules.Freeze(
            run, room, 402, 1,
            [new LocalDungeonDropReward(0, epic105, 123_456u, 35)],
            DateTimeOffset.UtcNow,
            growth110: growth,
            monsterId: 1001);
        Check.Equal(frozen105Opt, frozenAgain[0].Reward.Epic110Options);

        // 3) 验证军团本 / 开战 / 巴卡尔 / 盖波加 / 贵族机要翻牌直发写入原版词条等级
        Check.Equal(new LocalClient110OptionLevelRule(10, 4, 0), Client110LegionPreBakalModule.ResolveContentOptionLevelRule("ispins"));
        Check.Equal(new LocalClient110OptionLevelRule(10, 4, 1), Client110LegionPreBakalModule.ResolveContentOptionLevelRule("ispins", isCustomEpic: true));
        Check.Equal(new LocalClient110OptionLevelRule(17, 4, 0), Client110LegionPreBakalModule.ResolveContentOptionLevelRule("dimension_cloister"));
        Check.Equal(new LocalClient110OptionLevelRule(17, 4, 1), Client110LegionPreBakalModule.ResolveContentOptionLevelRule("dimension_cloister", isCustomEpic: true));
        Check.Equal(new LocalClient110OptionLevelRule(29, 4, 0), Client110LegionPreBakalModule.ResolveContentOptionLevelRule("dusky_island", "幽暗岛作战通关奖励"));
        Check.Equal(new LocalClient110OptionLevelRule(31, 4, 0), Client110LegionPreBakalModule.ResolveContentOptionLevelRule("dusky_island", "幽暗岛因果毁灭通关奖励"));
        Check.Equal(new LocalClient110OptionLevelRule(10, 4, 0), Client110LegionPreBakalModule.ResolveContentOptionLevelRule("pre_bakal"));
        Check.Equal(new LocalClient110OptionLevelRule(14, 4, 9), Client110LegionPreBakalModule.ResolveContentOptionLevelRule("bakal_raid_flip", "巴卡尔攻坚战奖励"));
        Check.Equal(new LocalClient110OptionLevelRule(14, 4, 9), Client110LegionPreBakalModule.ResolveContentOptionLevelRule("bakal_raid_flip", "巴卡尔攻坚战(困难)奖励"));
        Check.Equal(new LocalClient110OptionLevelRule(26, 4, 1), Client110LegionPreBakalModule.ResolveContentOptionLevelRule("gaebolg"));
        Check.Equal(new LocalClient110OptionLevelRule(28, 4, 1), Client110LegionPreBakalModule.ResolveContentOptionLevelRule("noblesse_code"));

        var duskyGrant = Client110LegionPreBakalModule.BuildDirectRewardGrant(
            epic105, 1, DateTimeOffset.UtcNow, qualitySeed: 222_222u,
            optionLevelRule: Client110LegionPreBakalModule.ResolveContentOptionLevelRule("dusky_island", "幽暗岛因果毁灭通关奖励"),
            growth110: growth);
        Check.True(duskyGrant.Attributes.Epic110Options is not null, "Dusky flip epic grant must seed Epic110Options");
        Check.Equal(growth.ExpForLevel(77), duskyGrant.Attributes.Epic110Options!.OptionExp);

        // 4) 验证袖珍罐 ([upgradable legacy] 1) 解析 [action type] 并经 LocalLotteryRules.Plan 透传 growth110 写入原版词条等级
        const string lotteryScriptText = """
            [name]
            `定制史诗装备袖珍罐 (伊斯大陆)`
            [stackable type]
            `[upgradable legacy]` 1
            [action type]
            `[create random option level]` 10 4 0
            [/action type]
            """;
        var explicitRule = LocalPvfLotteryCatalog.ParseClient110LotteryOptionRule(new GiftResourceScript(lotteryScriptText), 490029438u);
        Check.Equal(new LocalClient110OptionLevelRule(10, 4, 0), explicitRule);

        const string cn98LotteryText = """
            [stackable type]
            `[upgradable legacy]` 1
            [action type]
            `[create random option level]` 98 4 14
            [/action type]
            """;
        Check.Equal(new LocalClient110OptionLevelRule(98, 4, 15),
            LocalPvfLotteryCatalog.ParseClient110LotteryOptionRule(new GiftResourceScript(cn98LotteryText), 490713519u));

        // 少数无 [action type] 途径罐兜底（如伊斯火龙途径罐 10332487 -> gid=32）
        Check.Equal(new LocalClient110OptionLevelRule(32, 4, 0),
            LocalPvfLotteryCatalog.ParseClient110LotteryOptionRule(new GiftResourceScript("[stackable type]\n`[upgradable legacy]` 1"), 10332487u));

        // 端到端 LocalLotteryRules.Plan 透传 growth110
        var potTemplate = new LocalItemTemplate(490029438u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA)
        { PvfGiftItem = true };
        var potRaw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(potRaw.AsSpan(2, 4), potTemplate.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(potRaw.AsSpan(6, 4), 1u);
        var potAsset = new LocalItemAsset(Guid.NewGuid(), potTemplate, 1, 0, 65, new LocalItemAttributes(0, 0), potRaw.ToImmutableArray(), []);
        var (acc, assets) = BuildTownSessionState(Guid.NewGuid(), [potAsset]);
        var lotteryDef = new LocalLotteryDefinition(new LocalGiftBoxDefinition(potTemplate, -1, [])
        {
            RandomUse = true,
            RandomPools = [new LocalGiftBoxRandomPool(1, [new LocalGiftBoxRandomEntry(100, new LocalGiftBoxReward(epic105.TemplateId, 1, epic105))])],
            OptionLevelRule = explicitRule
        });
        var lotteryPlan = LocalLotteryRules.Plan(
            acc, assets, new LocalLotteryOpenCommand(1, 65),
            new SingleLotteryCatalog(potTemplate.TemplateId, lotteryDef),
            DateTimeOffset.UtcNow, random: _ => 0, growth110: growth);
        var grantedEquip = LocalItemRules.All(lotteryPlan.Assets).Single(r => r.Location == 0 && r.Template.TemplateId == epic105.TemplateId);
        Check.True(grantedEquip.Attributes.Epic110Options is not null, "Lottery pot 105 epic must seed Epic110Options");
        Check.Equal(growth.ExpForLevel(68), grantedEquip.Attributes.Epic110Options!.OptionExp);

        // 无 OptionLevelRule 的 105 史诗礼盒（如 490034095 推荐流派史诗装备套装礼盒）应显式初始化为 Lv.1，而非留空落入 Lv.30 保底
        var unruledBoxDef = new LocalGiftBoxDefinition(potTemplate, 0, [new LocalGiftBoxCategory([new LocalGiftBoxReward(epic105.TemplateId, 1, epic105)], [])])
        {
            Client110Verified = true,
            OptionLevelRule = null
        };
        var unruledPlan = LocalGiftBoxRules.Plan(
            acc, assets, 65, [new LocalGiftBoxSelection(epic105.TemplateId, 0)], unruledBoxDef, DateTimeOffset.UtcNow, random: _ => 0, growth110: growth);
        var unruledEquip = LocalItemRules.All(unruledPlan.Assets).Single(r => r.Location == 0 && r.Template.TemplateId == epic105.TemplateId);
        Check.True(unruledEquip.Attributes.Epic110Options is not null, "Unruled 105 epic gift box must seed Lv.1 Epic110Options");
        Check.Equal(growth.ExpForLevel(1), unruledEquip.Attributes.Epic110Options!.OptionExp);
        var effectiveUnruled = LocalClient110GrowthRules.ResolveEffectiveOptions(unruledEquip, growth);
        Check.True(effectiveUnruled is not null, "Unruled 105 epic must resolve effective options");
        Check.Equal(1, growth.LevelForExp(effectiveUnruled!.OptionExp, isSeon110: false));

        return Task.CompletedTask;
    }

    private static async Task Client110CloudLogRound2PetClockCargoEmptyHintAndAdvancedPartyFixes()
    {
        // 1) 110CN 宠物时钟同步在租约变更 (LocalEntryLeaseException) 时返回 Failed=true 而不再抛未捕获异常踢断连接
        var petTpl = new LocalSpecialTemplate(100330838u, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, HashA);
        const long now = 1_750_000_000_000L;
        var petCatalog110 = new StubClient110PetCareCatalog(petTpl.TemplateId, HashA);
        var petRule = petCatalog110.GetPet(petTpl.TemplateId)!;
        var leaseThrowingStore = new LeaseLostAssetsStore();
        var petExecutor = new LocalPetCareExecutor(leaseThrowingStore, petCatalog110, new SeedOnlyExecutor(), clock: () => now);
        await using var petSession = new GameSession(16, petExecutor);
        var (acc0, assets0) = BuildTownSessionState(petSession.Id, []);
        const byte satiety = 50;
        // Advance by one whole point so the 110CN clock attempts persistence.
        var savedClock = new LocalPetSatietyClock(acc0.OwnerGuid, acc0.Epoch, now - petRule.RecoverSeconds * 1000L,
            satiety, LocalPetClockMode.Recovering, petRule.SpendSeconds, petRule.RecoverSeconds,
            petRule.MaximumSatiety, petRule.CommonHash);
        var petAsset = new LocalSpecialAsset(Guid.NewGuid(), petTpl, 3, 26, new LocalItemAttributes(1u, 0),
            new byte[153].ToImmutableArray(),
            Pet: new LocalPetDetail(Guid.NewGuid(), 1001u, "Pet", 1, 0, satiety, 0, 0, 0, 0, 0) { SatietyClock = savedClock });
        var charWithPet = acc0.Selected! with
        {
            Gameplay = acc0.Selected.Gameplay with
            {
                SpecialAssets = new LocalSpecialAssetsState([petAsset])
            }
        };
        var accWithPet = acc0 with { Selected = charWithPet, Characters = [charWithPet] };
        await petSession.SubmitAsync(new SeedCommand(accWithPet, assets0), CancellationToken.None);
        var clockEffect = await petExecutor.ExecuteAsync(
            new LocalPetClockCommand(false),
            new CommandContext(accWithPet.OwnerGuid, petSession.Snapshot),
            CancellationToken.None);
        Check.True(clockEffect.Outcome is LocalPetCareOutcome { Failed: true },
            "110CN pet clock lease change must return Failed=true outcome instead of throwing");
        Check.Equal(1, leaseThrowingStore.ReadAttempts);

        // LocalPetCareModule 在 Client110Bridge=true 下遇到 Failed=true 安全跳过，不抛 ProtocolException
        var baseInner = new ConstantRouteHandler(new RouteResult("InnerOk"));
        var wrappedRoutes = LocalPetCareModule.Routes(
            [new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 4), baseInner)],
            petCatalog110).ToDictionary(k => k.Key.Opcode, v => v.Value);
        var sentFrames = new List<WirePacket>();
        var routeCtx = new RouteContext(
            petSession,
            (bytes, _) => { sentFrames.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };
        var c4Result = await wrappedRoutes[4].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 4, 1, false, [0, 0, 0, 0], [0, 0, 0, 0]),
            routeCtx, CancellationToken.None);
        Check.Equal("InnerOk", c4Result.Outcome);
        Check.Equal(2, leaseThrowingStore.ReadAttempts);

        // 2) C19 背包往个人仓库空格存放物品时，110CN 客户端填 DestinationTemplate == SourceTemplate 且 DestinationStack == 0 必须放行
        var contractTpl = new LocalItemTemplate(2660703u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA);
        var contractRaw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(contractRaw.AsSpan(2, 4), contractTpl.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(contractRaw.AsSpan(6, 4), 233u);
        var contractAsset = new LocalItemAsset(Guid.NewGuid(), contractTpl, 233u, 0, 101, new LocalItemAttributes(0, 0), contractRaw.ToImmutableArray(), []);
        var (accMove, assetsMove) = BuildTownSessionState(Guid.NewGuid(), [contractAsset]);
        assetsMove = assetsMove with { PersonalCargoCapacity = 48 };
        var moveReq = new LocalAssetMove(
            Sequence: 1, SourceList: 0, SourceSlot: 101, SourceTemplate: 2660703u, Count: 233u,
            DestinationList: 2, DestinationSlot: 11, DestinationTemplate: 2660703u, DestinationStack: 0u, ActorIndex: uint.MaxValue, State0: 0, State1: 0);
        var (afterMove, moveResult) = LocalAssetsRules.PlanContainerMove(accMove, assetsMove, moveReq);
        Check.Equal((byte)2, moveResult.DestinationList);
        Check.Equal((ushort)11, moveResult.DestinationSlot);
        var movedRow = LocalItemRules.All(afterMove).Single(r => r.Location == 2 && r.Slot == 11);
        Check.Equal(2660703u, movedRow.Template.TemplateId);
        Check.Equal(233u, movedRow.Count);
        Check.True(LocalAssetsRules.ConservesMoveQuantities(accMove, assetsMove, afterMove), "Move must conserve quantities");

        // 3) C12 110CN 高级地下城建队（实机抓包：机械七战神实验室 dungeon=400001561, semiRaidType=9）放行 Supported=true
        byte[] liveC12 = Convert.FromHexString("000404198AD71700000000090000010102040707070711000000");
        var parsedC12 = Client110PartyPackets.ReadCreate110(liveC12);
        Check.Equal(400001561u, parsedC12.Dungeon);
        Check.Equal((byte)9, parsedC12.SemiRaidType);
        var partyCapture = new CapturingPartyExecutor();
        await using var partySession = new GameSession(16, partyCapture);
        var (partyAcc, partyAssets) = BuildTownSessionState(partySession.Id, []);
        await partySession.SubmitAsync(new SeedCommand(partyAcc, partyAssets), CancellationToken.None);
        var oculusHandlers = LocalOculusModule.Routes([], new EmptyOculusCatalog()).ToDictionary(k => k.Key.Opcode, v => v.Value);
        var partySent = new List<WirePacket>();
        var partyCtx = new RouteContext(
            partySession,
            (bytes, _) => { partySent.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };
        var partyOutcome = await oculusHandlers[12].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 12, 1, false, liveC12, liveC12),
            partyCtx, CancellationToken.None);
        Check.Equal("LocalOrdinaryPartyCreated", partyOutcome.Outcome);
        Check.True(partyCapture.LastCreate is { Supported: true, Dungeon: 400001561u },
            "110CN advanced dungeon C12 must pass Supported=true to LocalOrdinaryPartyCreateCommand");
    }

    private sealed class StubClient110PetCareCatalog(uint petId, string eqHash) : ILocalPetCareCatalog
    {
        public bool IsClient110 => true;
        public LocalPetCareDefinition? GetPet(uint template) => template == petId
            ? new LocalPetCareDefinition(petId, eqHash, 258, HashB, 1, 50, 0, 0, 60, 60, 100, 30, HashC)
            : null;
        public LocalPetFeedDefinition? GetFeed(uint template) => null;
    }

    private sealed class LeaseLostAssetsStore : ILocalAssetsStore
    {
        public int ReadAttempts { get; private set; }

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account, CancellationToken token)
        {
            ReadAttempts++;
            throw new LocalEntryLeaseException();
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => throw new LocalEntryLeaseException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
            => throw new LocalEntryLeaseException();
    }

    private sealed class ConstantRouteHandler(RouteResult result) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(result);
    }

    private sealed class CapturingPartyExecutor : ICommandExecutor
    {
        public LocalOrdinaryPartyCreateCommand? LastCreate { get; private set; }
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedCommand s)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(s.Account, s.Assets, s.Channel)));
            if (command is LocalOrdinaryPartyCreateCommand c)
            {
                LastCreate = c;
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var state = new LocalOrdinaryPartyState(acc.OwnerGuid, acc.Epoch, acc.Selected!.Id, 0,
                    c.KindRaw, c.TitleStyle, c.TitleBytes, c.Capacity, c.Difficulty, c.DetailRaw8, c.OptionsRaw)
                { Dungeon = c.Dungeon, DetailRaw6 = c.DetailRaw6 };
                return ValueTask.FromResult(new CommandEffect("LocalOrdinaryParty",
                    new LocalOrdinaryPartyOutcome(c.Supported, acc, c.Supported ? state : null, c.Supported ? null : "Unsupported ordinary party creation settings")));
            }
            throw new InvalidOperationException("Unexpected command: " + command.GetType().Name);
        }
    }

    private sealed class EmptyOculusCatalog : ILocalOculusCatalog
    {
        public ImmutableArray<LocalOculusModeDefinition> Modes => [];
        public LocalOculusModeDefinition? Get(ushort mode) => null;
    }

    private sealed class SingleLotteryCatalog(uint id, LocalLotteryDefinition def) : ILocalLotteryCatalog
    {
        public LocalLotteryDefinition? FindLottery(uint template) => template == id ? def : null;
    }

    private sealed class OptionSeedingTestGrowthCatalog : ILocalClient110GrowthCatalog
    {
        private readonly Client110GrowthCatalog _inner = Client110GrowthCatalog.Default;
        public ulong Lv75Exp => _inner.Lv75Exp;
        public ulong ExpForLevel(int level, bool isSeon110 = false) => _inner.ExpForLevel(level, isSeon110);
        public int LevelForExp(ulong exp, bool isSeon110 = false) => _inner.LevelForExp(exp, isSeon110);
        public ulong MaxExp(bool isSeon110 = false) => _inner.MaxExp(isSeon110);
        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot) => [1001, 1002, 1003, 1004];
        public Client110GrowthItemMeta? InspectStackable(uint templateId) => null;
        public Client110GrowthEquipmentMeta? InspectEquipment(uint templateId) => templateId == 100090737u
            ? new(true, false, 7, 8, 44036, 40003)
            : null;
        public int? RollOptionLevel(LocalClient110OptionLevelRule rule, bool isSeon110 = false, Func<ulong, ulong>? random = null) => rule.GroupId switch
        {
            31 => 77, // 幽暗岛
            10 => 68, // 机械崛起开战 / 伊斯袖珍罐
            32 => 72, // 伊斯大陆
            _ => 65
        };
        public int? RollDungeonOptionLevel(int dungeonId, byte difficulty, bool isSeon110 = false, int monsterId = 0, Func<ulong, ulong>? random = null)
            => dungeonId == 100002950 ? (difficulty >= 4 ? 75 : 55) : null;
        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId) => null;
        public bool IsWeaponCloneMaterial(uint templateId) => false;
        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint sourceTemplateId, uint mode, uint requestedTargetTemplateId, int seed) => null;
    }

    private sealed class SeedOnlyExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedCommand s)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(s.Account, s.Assets, s.Channel)));
            throw new InvalidOperationException("Unexpected command: " + command.GetType().Name);
        }
    }

    private sealed class Phase1StubExecutor : ICommandExecutor
    {
        public SessionCommand? LastCommand { get; private set; }
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedCommand s)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(s.Account, s.Assets)));
            LastCommand = command;
            var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
            var hero = acc.Selected!;
            long nextRev = hero.Revision + 1;
            var nextHero = hero with { Revision = nextRev };
            var nextAcc = acc with { Characters = [nextHero], Selected = nextHero };
            var nextAssets = assets with { Revision = nextRev };

            return command switch
            {
                LocalMileageItemCommand m => ValueTask.FromResult(new CommandEffect("Mileage",
                    new LocalMileageItemOutcome(LocalMileageItemStatus.Used, nextAcc, nextAssets, Apply: true,
                        Replay: new LocalMileageItemReplay("town", m, nextRev, nextAssets.AccountRevision)))),
                LocalDamageFontUseCommand => ValueTask.FromResult(new CommandEffect("Font",
                    new LocalDamageFontOutcome(LocalDamageFontStatus.Used, nextAcc, nextAssets) { GrantedSkin = 400000035u })),
                LocalBackgroundUnlockCommand => ValueTask.FromResult(new CommandEffect("Bg",
                    new LocalBackgroundOutcome(LocalBackgroundStatus.Unlocked, nextAcc, nextAssets, Apply: true))),
                LocalBattlePassExperienceItemCommand => ValueTask.FromResult(new CommandEffect("Bp",
                    new LocalBattlePassExperienceItemOutcome(LocalBattlePassExperienceItemStatus.Used, nextAcc, nextAssets, Apply: true))),
                LocalQuestTicketCommand => ValueTask.FromResult(new CommandEffect("Qt",
                    new LocalQuestTicketOutcome(LocalQuestTicketStatus.Used, nextAcc, nextAssets, Apply: true))),
                LocalCardUpgradeCommand cu => ValueTask.FromResult(new CommandEffect("CardUpgrade",
                    new LocalCardUpgradeOutcome(nextAcc, nextAssets, assets,
                        new LocalCardUpgradePlan(cu, nextAssets, nextAssets, null!, 1_750_000_000L, 0, Upgraded: true, TemplateId: 490714347u, Level: 1, ResultSlot: cu.TargetSlot)))),
                _ => throw new InvalidOperationException("Unexpected command: " + command.GetType().Name)
            };
        }
    }

    internal sealed class InMemoryGrowthStore : ILocalAssetsStore
    {
        public LocalAccountSnapshot Account { get; private set; } = null!;
        public LocalAssetsSnapshot CurrentAssets { get; private set; } = null!;
        public bool FailNextCommit { get; set; }

        public void Seed(LocalAccountSnapshot account, LocalAssetsSnapshot assets)
        {
            Account = account;
            CurrentAssets = assets;
        }

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            var selected = expected.Selected ?? throw new LocalEntryLeaseException();
            return Task.FromResult(CurrentAssets with
            {
                Owner = expected.OwnerGuid,
                Epoch = expected.Epoch,
                CharacterId = selected.Id,
                Revision = selected.Revision,
                AccountRevision = expected.AssetRevision
            });
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareGameplayChangeAsync(expected, before, expected.Selected!, next, token);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110GrowthAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalClient110GrowthPlan plan, CancellationToken token)
        {
            LocalClient110GrowthRules.ValidatePlan(expected, before, plan);
            return PrepareGameplayChangeAsync(expected, before, plan.Character, plan.Assets, token);
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
        {
            var all = LocalItemRules.All(next);
            var materialized = all.Any(r => r.InstanceId == Guid.Empty)
                ? LocalItemRules.WithItems(next, all.Select(r => r.InstanceId == Guid.Empty ? r with { InstanceId = Guid.NewGuid() } : r)) with { LastMove = next.LastMove }
                : next;
            long nextRev = checked(before.Revision + 1);
            bool sharedChanged = before.AccountCargoGold != next.AccountCargoGold || before.Cera != next.Cera
                || before.AccountCargoCapacity != next.AccountCargoCapacity || !LocalItemRules.SameSharedAssets(before, next);
            materialized = materialized with
            {
                Revision = nextRev,
                AccountRevision = before.AccountRevision + (sharedChanged ? 1 : 0)
            };
            var grants = LocalAssetMutations.Granted(before, materialized);
            materialized = LocalReceiptChanges.MapNewReceipts(before, materialized, receipt =>
                receipt with
                {
                    Revision = materialized.Revision,
                    Grants = LocalReceiptChanges.MaterializedGrants(receipt, materialized, grants)
                });
            var mails = nextCharacter.Gameplay.Mailbox.Mails;
            if (mails.Any(m => m.Attachments.Any(a => a.Asset.InstanceId == Guid.Empty)))
            {
                var updatedMails = mails.Select(m => m with
                {
                    Attachments = m.Attachments.Select(a => a.Asset.InstanceId == Guid.Empty
                        ? a with { Asset = a.Asset with { InstanceId = Guid.NewGuid() } }
                        : a).ToImmutableArray()
                }).ToImmutableArray();
                nextCharacter = nextCharacter with { Gameplay = nextCharacter.Gameplay with { Mailbox = nextCharacter.Gameplay.Mailbox with { Mails = updatedMails } } };
            }
            var actualAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, nextCharacter, materialized);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new PreparedWrite(this, actualAccount, materialized));
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareTownSceneGameplayChangeAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, LocalChannelTownScene scene, CancellationToken token)
            => PrepareGameplayChangeAsync(expected, before, nextCharacter, next, token);

        private sealed class PreparedWrite(InMemoryGrowthStore store, LocalAccountSnapshot account, LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => account;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit()
            {
                if (store.FailNextCommit)
                {
                    store.FailNextCommit = false;
                    throw new LocalEntryPersistenceException("test commit", new IOException("Injected storage failure"));
                }
                store.Account = account;
                store.CurrentAssets = assets;
            }
            public void Dispose() { }
        }
    }

    // ======================== Case 17: 定制属性图鉴完整闭环（N2431 / C2135 / C2136 / 自动录入 / 图鉴传送 / 百变扣库存） ========================

    private static async Task CustomOptionCollectionFullLifecycleFlow()
    {
        // 1) N2431 协议编码：空包 4B 零；非空按 groupId/optionId 升序编码
        byte[] emptyN2431 = Client110GrowthPackets.CustomOptionCollectionNotice([]);
        Check.Bytes([0, 0, 0, 0], emptyN2431);

        var sampleGameplay = LocalGameplayProfile.Empty;
        sampleGameplay = LocalCustomOptionCollectionRules.AddOptions(sampleGameplay, 14, [40002, 40001, 40001]);
        sampleGameplay = LocalCustomOptionCollectionRules.AddOptions(sampleGameplay, 25, [55001]);
        byte[] encodedN2431 = Client110GrowthPackets.CustomOptionCollectionNotice(
            LocalCustomOptionCollectionRules.ToNoticeGroups(sampleGameplay));
        // groupCount=2; group14(optCount=2: 40001->2, 40002->1); group25(optCount=1: 55001->1)
        Check.Equal(4 + (8 + 16) + (8 + 8), encodedN2431.Length);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(encodedN2431.AsSpan(0, 4)));
        Check.Equal(14u, BinaryPrimitives.ReadUInt32LittleEndian(encodedN2431.AsSpan(4, 4)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(encodedN2431.AsSpan(8, 4)));
        Check.Equal(40001u, BinaryPrimitives.ReadUInt32LittleEndian(encodedN2431.AsSpan(12, 4)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(encodedN2431.AsSpan(16, 4)));
        Check.Equal(40002u, BinaryPrimitives.ReadUInt32LittleEndian(encodedN2431.AsSpan(20, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(encodedN2431.AsSpan(24, 4)));
        Check.Equal(25u, BinaryPrimitives.ReadUInt32LittleEndian(encodedN2431.AsSpan(28, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(encodedN2431.AsSpan(32, 4)));
        Check.Equal(55001u, BinaryPrimitives.ReadUInt32LittleEndian(encodedN2431.AsSpan(36, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(encodedN2431.AsSpan(40, 4)));

        // 2) 搭建完整执行链：LocalCommerceExecutor(growth110) + LocalClient110GrowthExecutor + Host 路由
        var store = new InMemoryGrowthStore();
        var catalog = new CustomCollectionTestCatalog();
        var clearCube = new LocalItemTemplate(3037u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, HashA);
        var templates = new StubItemTemplates(clearCube);
        var commerceCatalog = new CustomCollectionDisassemblyCatalog();
        ICommandExecutor chain = new LocalCommerceExecutor(store, commerceCatalog, templates, new CollectionFlowBaseExecutor(), growth110: catalog);
        chain = new LocalClient110GrowthExecutor(store, catalog, chain, clock: () => 1_750_000_000L, seedGenerator: () => 999);
        await using var session = new GameSession(77, chain);

        var targetWorn = MakeEquipment(3, 14, 100051112u, 14, 105,
            new LocalEpic110OptionState(50_000UL, 40009, 40010, 40009, 40010));
        // slot 9: 定制史诗（用于 C2135 提取，经验 120_000）
        var customExtract = MakeEquipment(0, 9, 100051112u, 14, 105,
            new LocalEpic110OptionState(120_000UL, 40001, 40002, 40003, 40004));
        // slot 10: 固定史诗（3/4 词条借用通用词条 44036/40003，但 1/2 为固定 7/8，不可录入也不可提取）
        var fixedEpic = MakeEquipment(0, 10, 100090737u, 14, 105,
            new LocalEpic110OptionState(20_000UL, 7, 8, 44036, 40003));
        // slot 11: 定制史诗（用于 C26 分解自动录入）
        var customDisassemble = MakeEquipment(0, 11, 100051112u, 14, 105,
            new LocalEpic110OptionState(10_000UL, 40001, 40002, 40005, 40006));
        // slot 12: 定制史诗（用于 C2012 成长自动录入）
        var customGrowthMat = MakeEquipment(0, 12, 100051112u, 14, 105,
            new LocalEpic110OptionState(10_000UL, 40001, 40001, 40007, 40008));
        // slot 13: 定制史诗（用于 C2013 材料传送：第 0 条 40005 传送出去，仅录其余 3 条 40001/40001/40002）
        var customTransmitMat = MakeEquipment(0, 13, 100051112u, 14, 105,
            new LocalEpic110OptionState(10_000UL, 40005, 40001, 40001, 40002));
        // slot 14: 已有星辰百变上衣（用于 C1561 变换消耗 4 条图鉴库存）
        var existingMistGear = MakeEquipment(0, 14, 100051112u, 14, 105,
            new LocalEpic110OptionState(755_039UL, 40009, 40010, 40009, 40010, IsMistGear: true));

        var (account, assets) = BuildTownSessionState(session.Id,
            [targetWorn, customExtract, fixedEpic, customDisassemble, customGrowthMat, customTransmitMat, existingMistGear],
            gold: 2_000_000);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets));

        var growthHandlers = Client110GrowthModule.BuildCommandHandlers();
        var festivalHandlers = Client110FestivalItemsModule.BuildCommandHandlers(Client110FestivalCatalog.Empty, null, () => DateTimeOffset.UtcNow);
        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        async Task<RouteResult> SendGrowthAsync(ushort op, byte[] body, ushort seq)
        {
            sent.Clear();
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, body);
            return await growthHandlers[op].HandleAsync(pkt, MakeCtx(), CancellationToken.None);
        }

        uint CountOf(ushort optId)
            => store.Account.Selected!.Gameplay.CustomOptionCollection.TryGetValue($"14:{optId}", out uint c) ? c : 0u;

        // 3) C2135 对固定史诗提取 -> 拒绝（3B 失败 ACK）且不误录
        var rBadExtract = await SendGrowthAsync(2135, new PacketWriter(8).U32(100090737u).U32(10u).Bytes(), 1);
        Check.Equal("Client110CollectionExtractRejected", rBadExtract.Outcome);
        Check.Equal(3, sent.Single(p => p.Class == 1 && p.Opcode == 2135).Body.Length);
        Check.Equal(0, store.Account.Selected!.Gameplay.CustomOptionCollection.Count);

        // 4) C2135 提取定制史诗 slot=9 -> 1B ACK2135 [1] + N14（获得共鸣灵力上衣 100051162 保留 120_000 经验）+ N2431
        var rExtract = await SendGrowthAsync(2135, new PacketWriter(8).U32(100051112u).U32(9u).Bytes(), 2);
        Check.Equal("Client110CollectionExtractSucceeded", rExtract.Outcome);
        Check.Bytes([1], sent.Single(p => p.Class == 1 && p.Opcode == 2135).Body);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode),
            "C2135 extract must push N2431");
        var grantedResonance = LocalItemRules.All(store.CurrentAssets).Single(r => r.Template.TemplateId == 100051162u);
        Check.Equal(120_000UL, grantedResonance.Attributes.Epic110Options!.OptionExp);
        Check.Equal(1u, CountOf(40001));
        Check.Equal(1u, CountOf(40002));
        Check.Equal(1u, CountOf(40003));
        Check.Equal(1u, CountOf(40004));

        // 5) C26 分解：固定史诗（slot=10）不误录，定制史诗（slot=11）录 4 条并推 N2431
        sent.Clear();
        byte[] c26Fixed = new PacketWriter(10).U8(0).U16(ushort.MaxValue).U32(1u).U8(1).U16(10).Bytes();
        var rDisFixed = await festivalHandlers[26].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 26, 3, false, c26Fixed, c26Fixed),
            MakeCtx(), CancellationToken.None);
        Check.Equal("Client110DisassembleDisassembled", rDisFixed.Outcome);
        Check.Equal(1u, CountOf(40003)); // 固定史诗 40003 绝不被误录
        Check.Equal(0u, CountOf(44036));
        Check.True(sent.All(p => !(p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode)),
            "Fixed epic disassembly must not push N2431");

        sent.Clear();
        byte[] c26Custom = new PacketWriter(10).U8(0).U16(ushort.MaxValue).U32(1u).U8(1).U16(11).Bytes();
        var rDisCustom = await festivalHandlers[26].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 26, 4, false, c26Custom, c26Custom),
            MakeCtx(), CancellationToken.None);
        Check.Equal("Client110DisassembleDisassembled", rDisCustom.Outcome);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode),
            "Custom epic disassembly must push N2431");
        Check.Equal(2u, CountOf(40001));
        Check.Equal(2u, CountOf(40002));
        Check.Equal(1u, CountOf(40005));
        Check.Equal(1u, CountOf(40006));

        // 6) C2012 属性成长消耗定制史诗 slot=12 -> 自动录 4 条（40001 x2, 40007, 40008）并推 N2431
        byte[] c2012 = new PacketWriter(37)
            .Raw(new byte[13]).U8(3).U16(14).U32(100051112u)
            .U16(12).U32(100051112u).U8(0).U16(0).U32(0).U32(0).Bytes();
        var rGrow = await SendGrowthAsync(2012, c2012, 5);
        Check.Equal("Client110OptionGrowthSucceeded", rGrow.Outcome);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode),
            "C2012 consuming custom epic must push N2431");
        Check.Equal(4u, CountOf(40001));
        Check.Equal(1u, CountOf(40007));
        Check.Equal(1u, CountOf(40008));

        // 7) C2013 材料属性传送：把 slot=13 第 0 条(40005)传给身上上衣第 0 槽 -> 仅录其余 3 条 (40001 x2, 40002)，40005 不增加！
        byte[] c2013Mat = new PacketWriter(38)
            .Raw(new byte[13]).U8(3).U16(14).U32(100051112u).U8(0)
            .U16(13).U32(100051112u).U8(0).U16(0).U32(0).U32(0).Bytes();
        var rTxMat = await SendGrowthAsync(2013, c2013Mat, 6);
        Check.Equal("Client110OptionTransmitSucceeded", rTxMat.Outcome);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode),
            "C2013 consuming custom epic must push N2431");
        Check.Equal(1u, CountOf(40005)); // 被传送的第 0 条不入图鉴
        Check.Equal(6u, CountOf(40001)); // 4 + 2 = 6
        Check.Equal(3u, CountOf(40002)); // 2 + 1 = 3

        // 8) C2013 图鉴属性传送（dictionaryOptionId=40003）-> 目标第 0 槽变 40003，图鉴 40003 从 1 减为 0 并推 N2431；再传库存为 0 拒绝
        byte[] c2013Dict = new PacketWriter(38)
            .Raw(new byte[13]).U8(3).U16(14).U32(100051112u).U8(0)
            .U16(0).U32(0).U8(0).U16(0).U32(0).U32(40003u).Bytes();
        var rTxDict = await SendGrowthAsync(2013, c2013Dict, 7);
        Check.Equal("Client110OptionTransmitSucceeded", rTxDict.Outcome);
        Check.Equal((ushort)40003, store.CurrentAssets.Worn.Single(r => r.Slot == 14).Attributes.Epic110Options!.Option0);
        Check.Equal(0u, CountOf(40003));
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode));

        var rTxDictEmpty = await SendGrowthAsync(2013, c2013Dict, 8);
        Check.Equal("Client110OptionTransmitRejected", rTxDictEmpty.Outcome);

        // 9) C2136 5 换 1 兑换礼袋（10348215）：当前 40001 有 6 个 -> 兑 1 次剩 1 个，9B ACK2136 + N14 + N2431；再兑拒绝
        byte[] c2136Ok = new PacketWriter(12).U32(14u).U32(40001u).U32(1u).Bytes();
        var rEx = await SendGrowthAsync(2136, c2136Ok, 9);
        Check.Equal("Client110CollectionCollectSucceeded", rEx.Outcome);
        var ack2136 = sent.Single(p => p.Class == 1 && p.Opcode == 2136).Body;
        Check.Equal(9, ack2136.Length);
        Check.Equal((byte)1, ack2136[0]);
        Check.Equal(10348215u, BinaryPrimitives.ReadUInt32LittleEndian(ack2136.AsSpan(1, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(ack2136.AsSpan(5, 4)));
        Check.Equal(1u, CountOf(40001));
        Check.Equal(1u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Template.TemplateId == 10348215u).Count);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode));

        var rExInsufficient = await SendGrowthAsync(2136, c2136Ok, 10);
        Check.Equal("Client110CollectionCollectRejected", rExInsufficient.Outcome);
        Check.Equal(3, sent.Single(p => p.Class == 1 && p.Opcode == 2136).Body.Length);

        // 10) C1561 已有星辰百变装备变换：消耗图鉴中 4 条（40001, 40002, 40004, 40005）各 1 条并推 N2431；再次变换（40001 为 0）拒绝
        byte[] c1561Transform = new PacketWriter(34)
            .U32(14u).U32(100051112u).U8(0).U32(100051112u).U32(0u)
            .U32(40001u).U32(40002u).U32(40004u).U32(40005u).U8(1).Bytes();
        var rMist = await SendGrowthAsync(1561, c1561Transform, 11);
        Check.Equal("Client110MistGearExchangeSucceeded", rMist.Outcome);
        Check.Equal(0u, CountOf(40001));
        Check.Equal(2u, CountOf(40002));
        Check.Equal(0u, CountOf(40004));
        Check.Equal(0u, CountOf(40005));
        var transformedMist = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 14);
        Check.True(transformedMist.Attributes.Epic110Options is { IsMistGear: true, Option0: 40001, Option1: 40002, Option2: 40004, Option3: 40005 },
            "MistGear transform must apply all 4 selected collection options");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode));

        var rMistInsufficient = await SendGrowthAsync(1561, c1561Transform, 12);
        Check.Equal("Client110MistGearExchangeRejected", rMistInsufficient.Outcome);

        // 11) 进城同步管线（Client110EntrySyncPipeline）：C120 自动推送最新 N2431
        var entryBuilder = new RouteTableBuilder();
        entryBuilder.AddUnique(RouteTableBuilder.GameKey(LocalEntryPackets.SyncOpcode),
            new DelegateFrameHandler((_, _, _) => ValueTask.FromResult(new RouteResult("LocalEntryTownReady"))), "Test");
        entryBuilder.AddUnique(RouteTableBuilder.GameKey(LocalEntryPackets.BootstrapOpcode),
            new DelegateFrameHandler((_, _, _) => ValueTask.FromResult(new RouteResult("LocalEntryTownReady"))), "Test");
        Client110EntrySyncPipeline.Apply(
            entryBuilder,
            quests: null,
            commerce: null,
            mallGiftProjector: (_, _, _, _) => ValueTask.CompletedTask,
            festivalProjector: (_, _, _, _) => ValueTask.CompletedTask,
            bakalCoordinator: new Client110BakalRaidModule.Client110BakalRaidCoordinator(new Client110BakalRaidOptions()));
        var entryRegistry = new RouteRegistry(entryBuilder.Build());
        sent.Clear();
        Check.True(entryRegistry.TryGet(RouteTableBuilder.GameKey(LocalEntryPackets.SyncOpcode), out var entryHandler));
        await entryHandler!.HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, LocalEntryPackets.SyncOpcode, 13, false, [], []),
            MakeCtx(), CancellationToken.None);
        var entryN2431 = sent.Single(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode).Body;
        Check.Bytes(
            Client110GrowthPackets.CustomOptionCollectionNotice(LocalCustomOptionCollectionRules.ToNoticeGroups(store.Account.Selected!.Gameplay)),
            entryN2431);
    }

    // ======================== Case 18: 变异的次元晶体 (C507 Action=343) 定制史诗装备变换 ========================

    private static async Task MutatedDimensionalCrystalC507Action343Flow()
    {
        var store = new InMemoryGrowthStore();
        var catalog = new MutatedCrystalTestCatalog();
        int nextSeed = 0;
        var executor = new LocalClient110GrowthExecutor(store, catalog, new SeedOnlyExecutor(), clock: () => 1_750_000_000L, seedGenerator: () => nextSeed);
        await using var session = new GameSession(64, executor);

        // 105 定制上衣（含强化 +10、锻造 +5、附魔 90001、词条等级 200_000、品级种子 777_888）
        var coatCustom = MakeEquipment(0, 9, 100051112u, 14, 105,
            new LocalEpic110OptionState(200_000UL, 40001, 40002, 40003, 40004, TransferredMask: 0b0010),
            reinforcement: 10, forge: 5, enchantment: 90001u);
        var coatRaw = coatCustom.Raw119.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(coatRaw.AsSpan(6, 4), 777_888u);
        coatCustom = coatCustom with
        {
            Attributes = coatCustom.Attributes with { QualitySeed = 777_888u },
            Raw119 = coatRaw.ToImmutableArray()
        };

        var wornCoat = MakeEquipment(3, 14, 100051112u, 14, 105,
            new LocalEpic110OptionState(200_000UL, 40001, 40002, 40003, 40004));
        var retexturedCoat = MakeEquipment(0, 12, 100051199u, 14, 105,
            new LocalEpic110OptionState(200_000UL, 40001, 40002, 40003, 40004)); // 转材质子模板 -> ImportedTemplateId=100051112
        var mistGearCoat = MakeEquipment(0, 10, 100051112u, 14, 105,
            new LocalEpic110OptionState(755_039UL, 40001, 40002, 40003, 40004, IsMistGear: true));
        var fixedEpicCoat = MakeEquipment(0, 11, 100090737u, 14, 105,
            new LocalEpic110OptionState(150_000UL, 7, 8, 44036, 40003));
        var crystalNormal = MakeStackable(65, 490714340u, 5);
        var crystalReset = MakeStackable(66, 10343547u, 3);

        var fusedCoat = coatCustom with { Slot = 13, InstanceId = Guid.NewGuid(), Attributes = coatCustom.Attributes with
            { Amalgamation = new LocalAmalgamationState(100051173) { Group = 6 } } };
        var (acc, assets) = BuildTownSessionState(session.Id, [coatCustom, wornCoat, retexturedCoat, mistGearCoat, fixedEpicCoat, fusedCoat, crystalNormal, crystalReset], gold: 500_000);
        store.Seed(acc, assets);
        await session.SubmitAsync(new SeedCommand(acc, assets));

        var festivalHandlers = Client110FestivalItemsModule.BuildCommandHandlers(
            Client110FestivalCatalog.Empty, null, () => DateTimeOffset.UtcNow,
            epicOptionCrystalHandler: Client110GrowthModule.HandleCrystalAction507Async);
        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        async Task<RouteResult> SendC507Async(ushort crystalSlot, uint targetSlot, uint targetList, ushort seq)
        {
            sent.Clear();
            byte[] body = new PacketWriter(19).U16(crystalSlot).U8(0).U32(0).U32(343u).U32(targetSlot).U32(targetList).Bytes();
            return await festivalHandlers[507].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 507, seq, false, body, body),
                MakeCtx(), CancellationToken.None);
        }

        async Task<RouteResult> SendC507Action342Async(ushort crystalSlot, ushort targetSlot, byte targetList, uint arg1, ushort seq)
        {
            sent.Clear();
            byte[] body = new PacketWriter(19).U16(crystalSlot).U8(0).U32(0).U32(342u).U32(((uint)targetSlot << 16) | targetList).U32(arg1).Bytes();
            return await festivalHandlers[507].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 507, seq, false, body, body),
                MakeCtx(), CancellationToken.None);
        }

        static ushort[] ReadMutatedN14Slots(WirePacket packet)
        {
            if (packet.Class != 0 || packet.Opcode != 14 || packet.Body.Length < 3 || packet.Body[0] != 0)
                return [];
            int count = BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(1, 2));
            var slots = new List<ushort>(count);
            for (int i = 0; i < count; i++)
            {
                int off = 3 + i * Client110AssetsPackets.ItemRowBytes;
                if (off + 2 <= packet.Body.Length)
                    slots.Add(BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(off, 2)));
            }
            return [.. slots];
        }

        // 1) 同部位变换：490714340 将 slot=9 105定制上衣(100051112) 变为另一件同部位定制上衣(100051113)
        //    验证保留属性等级(200_000)、品级(777_888)、强化/附魔/锻造；4条词条互异且来自新装备池；TransferredMask归0；不发 N2429
        nextSeed = 0; // Random(0).Next(2) == 1 -> 选 100051113 (同部位14) 或 100051114 (跨部位15)，显式测出同/跨两条路径
        // 寻找分别命中同部位(100051113)与跨部位(100051114)的 seed
        int sameSlotSeed = Enumerable.Range(0, 64).First(s => new Random(s).Next(2) == 0);
        int crossSlotSeed = Enumerable.Range(0, 64).First(s => new Random(s).Next(2) == 1);

        foreach (int seed in new[] { sameSlotSeed, crossSlotSeed })
        {
            nextSeed = seed;
            foreach (ushort crystalSlot in new ushort[] { 65, 66 })
            {
                var refused = await SendC507Async(crystalSlot, 13, 0, seq: 0);
                Check.Equal("Client110OptionCrystalRejected", refused.Outcome);
                Check.Equal((ushort)507, sent.Single().Opcode);
                Check.True(LocalItemRules.SameAssets(assets, store.CurrentAssets));
            }
        }
        nextSeed = sameSlotSeed;
        var rSame = await SendC507Async(65, 9, 0, seq: 1);
        Check.True(rSame.Outcome == "Client110OptionCrystalUsed", $"Expected success, got {rSame.Outcome}: {rSame.Detail}");
        Check.True(sent.Any(p => p.Class == 1 && p.Opcode == 507), "Action 343 must emit ACK507");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0), "Action 343 must emit N14 inventory delta");
        Check.True(!sent.Any(p => p.Class == 0 && p.Opcode == 2429), "Action 343 must NOT emit N2429 lottery pity counter");

        var afterSame = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 9);
        Check.Equal(100051113u, afterSame.Template.TemplateId);
        Check.Equal(100051113u, BinaryPrimitives.ReadUInt32LittleEndian(afterSame.Raw119.AsSpan(2, 4)));
        Check.Equal(777_888u, afterSame.Attributes.QualitySeed);
        Check.Equal((byte)10, afterSame.Attributes.Reinforcement);
        Check.Equal((byte)5, afterSame.Attributes.Forge);
        Check.Equal(90001u, afterSame.Attributes.Enchantment);
        var optSame = afterSame.Attributes.Epic110Options!;
        Check.Equal(200_000UL, optSame.OptionExp);
        Check.Equal((byte)0, optSame.TransferredMask);
        Check.True(!optSame.IsMistGear);
        ushort[] rolledSame = [optSame.Option0, optSame.Option1, optSame.Option2, optSame.Option3];
        Check.Equal(4, rolledSame.Distinct().Count());
        Check.True(rolledSame.All(id => id is >= 41001 and <= 41008), "Rolled options must come from target equipment valid pool");
        Check.Equal(4u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 65).Count);

        // 2) 账号绑定重置款 (10343547) 同部位变换：即使同部位也必须重置强化/锻造/附魔，但保留属性等级与品级
        nextSeed = sameSlotSeed; // otherIds=[100051112, 100051114], index 0 -> 100051112 (同部位14)
        var rReset = await SendC507Async(66, 9, 0, seq: 2);
        Check.True(rReset.Outcome == "Client110OptionCrystalUsed", $"Expected 10343547 success, got {rReset.Outcome}: {rReset.Detail}");
        var afterReset = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 9);
        Check.Equal(100051112u, afterReset.Template.TemplateId);
        Check.Equal(777_888u, afterReset.Attributes.QualitySeed);
        Check.Equal(200_000UL, afterReset.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)0, afterReset.Attributes.Reinforcement);
        Check.Equal((byte)0, afterReset.Attributes.Forge);
        Check.Equal(0u, afterReset.Attributes.Enchantment);
        Check.Equal(2u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 66).Count);

        // 3) 跨部位变换：490714340 从上衣(14)变下装(15) 时重置打造并保留属性等级/品级
        nextSeed = crossSlotSeed; // otherIds=[100051113, 100051114], index 1 -> 100051114 (部位15)
        var rCross = await SendC507Async(65, 9, 0, seq: 3);
        Check.True(rCross.Outcome == "Client110OptionCrystalUsed", $"Expected cross-slot success, got {rCross.Outcome}: {rCross.Detail}");
        var afterCross = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 9);
        Check.Equal(100051114u, afterCross.Template.TemplateId);
        Check.Equal((ushort)15, afterCross.Template.WornSlot);
        Check.Equal(777_888u, afterCross.Attributes.QualitySeed);
        Check.Equal(200_000UL, afterCross.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)0, afterCross.Attributes.Reinforcement);

        // 3b) 防具转材质子模板（ImportedTemplateId=100051112）也必须允许变换，且不能变回原主模板 100051112
        nextSeed = sameSlotSeed;
        var rRetextured = await SendC507Async(65, 12, 0, seq: 7);
        Check.True(rRetextured.Outcome == "Client110OptionCrystalUsed", $"Expected retextured custom epic success, got {rRetextured.Outcome}: {rRetextured.Detail}");
        var afterRetextured = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 12);
        Check.True(afterRetextured.Template.TemplateId is not (100051199u or 100051112u),
            "Retextured custom epic must transform into a different custom epic, not itself or its canonical parent");

        // 3c) 实机主界面 C507 Action=342 (0x156, DNF.exe 0x140df7366): arg0=(targetSlot<<16)|targetList, arg1=0
        //     验证变异晶体成功变换、不发 N2429，且晶体槽位 65 严格在 ACK507 之后推送 N14 防双扣
        nextSeed = sameSlotSeed;
        uint before342Template = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 9).Template.TemplateId;
        uint before342Count = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 65).Count;
        var r342 = await SendC507Action342Async(65, 9, 0, 0u, seq: 8);
        Check.True(r342.Outcome == "Client110OptionCrystalUsed", $"Expected Action 342 mutated crystal success, got {r342.Outcome}: {r342.Detail}");
        Check.True(!sent.Any(p => p.Class == 0 && p.Opcode == 2429), "Action 342 mutated crystal must NOT emit N2429");
        int ack342Idx = sent.FindIndex(p => p.Class == 1 && p.Opcode == 507);
        Check.True(ack342Idx > 0, "Action 342 must emit target equipment N14 before ACK507");
        Check.True(!sent.Take(ack342Idx).SelectMany(ReadMutatedN14Slots).Contains((ushort)65),
            "Action 342 crystal slot 65 must NOT be pushed in N14 before ACK507");
        Check.True(sent.Skip(ack342Idx + 1).SelectMany(ReadMutatedN14Slots).Contains((ushort)65),
            "Action 342 crystal slot 65 authoritative N14 must follow ACK507");
        Check.True(LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 9).Template.TemplateId != before342Template,
            "Action 342 mutated crystal must transform target equipment to a different custom epic");
        Check.Equal(before342Count - 1u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 65).Count);
        Check.Equal("Client110OptionCrystalRejected", (await SendC507Action342Async(65, 9, 0, 1u, seq: 9)).Outcome);

        // 4) 拒绝星辰百变装、非定制史诗、穿戴栏装备
        Check.Equal("Client110OptionCrystalRejected", (await SendC507Async(65, 10, 0, seq: 4)).Outcome);
        Check.Equal("Client110OptionCrystalRejected", (await SendC507Async(65, 11, 0, seq: 5)).Outcome);
        Check.Equal("Client110OptionCrystalRejected", (await SendC507Async(65, 14, 3, seq: 6)).Outcome);

        // 5) 若本机存在真实 110CN PVF，同步验证 4 款变异晶体识别与 55+55 定制史诗候选池精确无误
        const string realPvf = @"C:\Games\110CN\110CN\Script.pvf";
        const string realProfile = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(realPvf) && File.Exists(realProfile))
        {
            using var provider = new PvfResourceProvider(realPvf, realProfile, budgetPolicy: ResourceBudgetPolicy.Client110);
            var realCatalog = new Client110GrowthCatalog(provider);
            foreach (uint crystalId in new[] { 490714340u, 10342932u, 10343547u, 490034019u })
            {
                var meta = realCatalog.InspectStackable(crystalId);
                Check.True(meta is { Kind: Client110GrowthItemKind.EquipmentLotteryCrystal },
                    $"Real 110CN PVF crystal {crystalId} must resolve as EquipmentLotteryCrystal");
            }
            var pool105 = realCatalog.CustomEquipmentLotteryCandidates(isSeon110: false);
            var pool110 = realCatalog.CustomEquipmentLotteryCandidates(isSeon110: true);
            Check.Equal(55, pool105.Length);
            Check.Equal(55, pool110.Length);
            Check.Equal(0, pool105.Intersect(pool110).Count());
        }
    }

    private sealed class MutatedCrystalTestCatalog : ILocalClient110GrowthCatalog
    {
        private readonly Client110GrowthCatalog _inner = Client110GrowthCatalog.Default;

        public ulong Lv75Exp => _inner.Lv75Exp;
        public ulong ExpForLevel(int level, bool isSeon110 = false) => _inner.ExpForLevel(level, isSeon110);
        public int LevelForExp(ulong exp, bool isSeon110 = false) => _inner.LevelForExp(exp, isSeon110);
        public ulong MaxExp(bool isSeon110 = false) => _inner.MaxExp(isSeon110);

        public ImmutableArray<uint> CustomEquipmentLotteryCandidates(bool isSeon110 = false)
            => isSeon110 ? ImmutableArray<uint>.Empty : [100051112u, 100051113u, 100051114u];

        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot) => templateId switch
        {
            100051112u => [40001, 40002, 40003, 40004, 40005, 40006, 40007, 40008],
            100051113u => [41001, 41002, 41003, 41004, 41005, 41006, 41007, 41008],
            100051114u => [42001, 42002, 42003, 42004, 42005, 42006, 42007, 42008],
            _ => ImmutableArray<ushort>.Empty
        };

        public Client110GrowthItemMeta? InspectStackable(uint templateId) => templateId switch
        {
            490714340u => new(templateId, Client110GrowthItemKind.EquipmentLotteryCrystal),
            10343547u => new(templateId, Client110GrowthItemKind.EquipmentLotteryCrystal),
            _ => null
        };

        public Client110GrowthEquipmentMeta? InspectEquipment(uint templateId) => templateId switch
        {
            100051112u or 100051113u or 100051114u => new(true, false),
            100051199u => new(true, false, ImportedTemplateId: 100051112u),
            100090737u => new(true, false, 7, 8, 44036, 40003),
            _ => null
        };

        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId) => templateId switch
        {
            100051112u => new LocalItemTemplate(100051112u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, ushort.MaxValue, HashB) { WornSlotIsNative = true },
            100051113u => new LocalItemTemplate(100051113u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, ushort.MaxValue, HashB) { WornSlotIsNative = true },
            100051114u => new LocalItemTemplate(100051114u, LocalItemKind.Equipment, 9, 64, 15, 1, 35, 105, ushort.MaxValue, HashC) { WornSlotIsNative = true },
            _ => null
        };

        public bool IsWeaponCloneMaterial(uint templateId) => false;
        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint sourceTemplateId, uint mode, uint requestedTargetTemplateId, int seed) => null;
    }

    // ======================== Case 19: 属性等级转移 (C2012 GrowType=2) 保留材料归1级 + 互换增幅/打造/徽章/贴膜 ========================

    private static async Task OptionLevelTransferPreservesMaterialAndSwapsUpgradesFlow()
    {
        var store = new InMemoryGrowthStore();
        var catalog = new CustomCollectionTestCatalog();
        var executor = new LocalClient110GrowthExecutor(store, catalog, new SeedOnlyExecutor(), clock: () => 1_750_000_000L, seedGenerator: () => 88);
        await using var session = new GameSession(64, executor);

        // 1) 背包新定制上衣（白板，Lv.10）作为目标 + 背包老定制上衣（红字增幅+10/45、锻6、附魔、徽章、贴膜、Lv.78/2_000_000）作为材料
        var newCustom = MakeEquipment(0, 9, 100051112u, 14, 105,
            new LocalEpic110OptionState(catalog.ExpForLevel(10), 40001, 40002, 40003, 40004));
        var oldCustomBase = MakeEquipment(0, 10, 100051112u, 14, 105,
            new LocalEpic110OptionState(2_000_000UL, 40005, 40006, 40007, 40008, ExtraFlags: 0x01));
        var oldCustom = LocalEquipmentCraftRules.WithAttributes(oldCustomBase, oldCustomBase.Attributes with
        {
            Reinforcement = 10,
            Forge = 6,
            AmplificationType = 1,
            AmplificationValue = 45,
            Enchantment = 490714347u,
            EnchantUpgradeCount = 2,
            Amalgamation = new LocalAmalgamationState(100081500u) { Group = 8 }
        });
        var oldRaw = oldCustom.Raw119.ToArray();
        byte[] oldSockets = Enumerable.Range(1, LocalEquipmentSocketRules.BlockSize).Select(i => (byte)i).ToArray();
        oldSockets.CopyTo(oldRaw.AsSpan(LocalEquipmentSocketRules.BlockOffset, LocalEquipmentSocketRules.BlockSize));
        byte[] oldFusionAbilities = [11, 22, 33, 0, 0];
        oldFusionAbilities.CopyTo(oldRaw.AsSpan(0x72, 5));
        oldCustom = oldCustom with { Raw119 = oldRaw.ToImmutableArray() };

        // 2) 身上穿戴带 +7 强化的上衣 + 背包带 +12 红字增幅的上衣
        var wornCoat = MakeEquipment(3, 14, 100090737u, 14, 105,
            new LocalEpic110OptionState(catalog.ExpForLevel(20), 7, 8, 44036, 40003), reinforcement: 7);
        var ampDonorBase = MakeEquipment(0, 11, 100090737u, 14, 105,
            new LocalEpic110OptionState(2_808_799UL, 7, 8, 44036, 40003, ExtraFlags: 0x01));
        var ampDonor = LocalEquipmentCraftRules.WithAttributes(ampDonorBase, ampDonorBase.Attributes with
        {
            Reinforcement = 12,
            AmplificationType = 3,
            AmplificationValue = 88
        });

        // 3) 未净化异界气息材料（AmplificationType=0x80）只转词条等级，不互换未净化气息与打造
        var cleanTarget = MakeEquipment(0, 12, 100090737u, 14, 105,
            new LocalEpic110OptionState(catalog.ExpForLevel(10), 7, 8, 44036, 40003), reinforcement: 8);
        var cursedMatBase = MakeEquipment(0, 13, 100090737u, 14, 105,
            new LocalEpic110OptionState(catalog.ExpForLevel(60), 7, 8, 44036, 40003));
        var cursedMat = LocalEquipmentCraftRules.WithAttributes(cursedMatBase, cursedMatBase.Attributes with
        {
            AmplificationType = 0x80,
            AmplificationValue = 0
        });

        var (acc, assets) = BuildTownSessionState(session.Id, [newCustom, oldCustom, wornCoat, ampDonor, cleanTarget, cursedMat], gold: 1_000_000L);
        acc = acc with { Selected = acc.Selected! with { Worn = assets.Worn } };
        store.Seed(acc, assets);
        await session.SubmitAsync(new SeedCommand(acc, assets));

        var handlers = Client110GrowthModule.BuildCommandHandlers();
        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        async Task<RouteResult> SendTransferAsync(byte targetList, ushort targetSlot, uint targetId, ushort matSlot, uint matId, ushort seq, bool isNew = true)
        {
            sent.Clear();
            byte[] body = new PacketWriter(37)
                .Raw(new byte[13])
                .U8(targetList).U16(targetSlot).U32(targetId)
                .U16(matSlot).U32(matId)
                .U8(2).U16(0).U32(0).U32(1)
                .Bytes();
            return await handlers[2012].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2012, seq, false, body, body),
                MakeCtx() with { NativeRequestPosition = seq, NativeRequestIsNew = isNew }, CancellationToken.None);
        }

        // 场景 A：背包新定制上衣 <- 背包老定制红字增幅上衣
        var rA = await SendTransferAsync(0, 9, 100051112u, 10, 100051112u, seq: 1);
        Check.True(rA.Outcome == "Client110OptionGrowthSucceeded", $"Expected transfer success, got {rA.Outcome}: {rA.Detail}");

        var afterNew = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 9);
        var afterOld = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 10);

        // 新装备获得完整等级 + 红字增幅 + 锻造 + 附魔 + 徽章 + 融合贴膜
        Check.Equal(2_000_000UL, afterNew.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)10, afterNew.Attributes.Reinforcement);
        Check.Equal((byte)6, afterNew.Attributes.Forge);
        Check.Equal((byte)1, afterNew.Attributes.AmplificationType);
        Check.Equal((ushort)45, afterNew.Attributes.AmplificationValue);
        Check.Equal(490714347u, afterNew.Attributes.Enchantment);
        Check.Equal((byte)2, afterNew.Attributes.EnchantUpgradeCount);
        Check.True(afterNew.Attributes.Amalgamation is { SourceTemplateId: 100081500u });
        Check.Bytes(oldSockets, afterNew.Raw119.AsSpan(LocalEquipmentSocketRules.BlockOffset, LocalEquipmentSocketRules.BlockSize).ToArray());
        Check.Bytes(oldFusionAbilities, afterNew.Raw119.AsSpan(0x72, 5).ToArray());

        // 老装备保留在原槽位（未消失！），词条等级归 Lv.1、80 级流光清除，打造互换为白板
        Check.Equal(catalog.ExpForLevel(1), afterOld.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)0, (byte)(afterOld.Attributes.Epic110Options.ExtraFlags & 0x01));
        Check.Equal((byte)0, afterOld.Attributes.Reinforcement);
        Check.Equal((byte)0, afterOld.Attributes.Forge);
        Check.Equal((byte)0, afterOld.Attributes.AmplificationType);
        Check.Equal((ushort)0, afterOld.Attributes.AmplificationValue);
        Check.Equal(0u, afterOld.Attributes.Enchantment);
        Check.True(afterOld.Attributes.Amalgamation is null);
        Check.Bytes(new byte[LocalEquipmentSocketRules.BlockSize],
            afterOld.Raw119.AsSpan(LocalEquipmentSocketRules.BlockOffset, LocalEquipmentSocketRules.BlockSize).ToArray());
        Check.Bytes(new byte[5], afterOld.Raw119.AsSpan(0x72, 5).ToArray());

        // 材料未销毁，不得白嫖收录进自定义词条图鉴，且 N14 必须更新两个槽位而不删除材料槽
        Check.Equal(0, store.Account.Selected!.Gameplay.CustomOptionCollection.Count);
        Check.True(!sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode));
        var n14 = sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0);
        ushort deltaCount = BinaryPrimitives.ReadUInt16LittleEndian(n14.Body.AsSpan(1, 2));
        Check.Equal((ushort)3, deltaCount); // gold(slot=0) + target(slot=9) + preserved material(slot=10)
        var deltaRows = Enumerable.Range(0, deltaCount)
            .Select(i =>
            {
                var row = n14.Body.AsSpan(3 + i * 188, 188);
                return (Slot: BinaryPrimitives.ReadUInt16LittleEndian(row[..2]),
                    TemplateId: BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(2, 4)));
            })
            .ToArray();
        Check.Equal(100051112u, deltaRows.Single(r => r.Slot == 9).TemplateId);
        Check.Equal(100051112u, deltaRows.Single(r => r.Slot == 10).TemplateId);

        // 场景 B：穿戴装 +7 强化 <-> 背包 +12 红字增幅双向互换 + N2 Mode1 & FameUpdate
        var rB = await SendTransferAsync(3, 14, 100090737u, 11, 100090737u, seq: 2);
        Check.Equal("Client110OptionGrowthSucceeded", rB.Outcome);
        var wornAfter = store.CurrentAssets.Worn.Single(r => r.Slot == 14);
        var donorAfter = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 11);
        Check.Equal(2_808_799UL, wornAfter.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)12, wornAfter.Attributes.Reinforcement);
        Check.Equal((byte)3, wornAfter.Attributes.AmplificationType);
        Check.Equal((ushort)88, wornAfter.Attributes.AmplificationValue);
        Check.Equal(catalog.ExpForLevel(1), donorAfter.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)7, donorAfter.Attributes.Reinforcement);
        Check.Equal((byte)0, donorAfter.Attributes.AmplificationType);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 2), "Worn transfer must emit N2 Mode1");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110EntryPackets.FameUpdateNoticeOpcode), "Worn transfer must emit FameUpdate");

        var paid = store.CurrentAssets;
        var retry = await SendTransferAsync(3, 14, 100090737u, 11, 100090737u, seq: 2, isNew: false);
        Check.Equal("Client110OptionGrowthRejected", retry.Outcome);
        Check.Bytes(Client110GrowthPackets.Rejected3B(19), sent.Single().Body);
        Check.True(LocalItemRules.SameAssets(paid, store.CurrentAssets));

        // 场景 C：未净化异界气息材料仅转词条等级，不互换未净化气息与打造
        var rC = await SendTransferAsync(0, 12, 100090737u, 13, 100090737u, seq: 3);
        Check.Equal("Client110OptionGrowthSucceeded", rC.Outcome);
        var cleanAfter = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 12);
        var cursedAfter = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 13);
        Check.Equal(catalog.ExpForLevel(60), cleanAfter.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)8, cleanAfter.Attributes.Reinforcement);
        Check.Equal((byte)0, cleanAfter.Attributes.AmplificationType);
        Check.Equal(catalog.ExpForLevel(1), cursedAfter.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)0x80, cursedAfter.Attributes.AmplificationType);
    }

    private sealed class CollectionFlowBaseExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token) => command switch
        {
            SeedCommand seed => ValueTask.FromResult(new CommandEffect("Seeded", new SeedOutcome(seed.Account, seed.Assets, seed.Channel))),
            LocalDungeonSpecialRewardCountCommand => ValueTask.FromResult(new CommandEffect("Ignored", new IgnoredOutcome())),
            _ => throw new InvalidOperationException($"Unexpected command: {command.GetType().Name}")
        };
        private sealed record IgnoredOutcome : IModuleOutcome
        {
            public string Status => "Ignored";
            public ImmutableArray<IModuleState> StateChanges => [];
        }
    }

    private sealed class DelegateFrameHandler(Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> run) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token) => run(packet, context, token);
    }

    private sealed class CustomCollectionDisassemblyCatalog : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new InvalidDataException("Unused");
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new InvalidDataException("Unused");
        public uint SalePrice(uint template) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null)
            => ImmutableDictionary<uint, uint>.Empty.Add(3037u, 10u);
        public void RequireNpc(LocalCharacter character, uint npc) { }
    }

    private sealed class CustomCollectionTestCatalog : ILocalClient110GrowthCatalog
    {
        private readonly Client110GrowthCatalog _inner = Client110GrowthCatalog.Default;

        public ulong Lv75Exp => _inner.Lv75Exp;
        public ulong ExpForLevel(int level, bool isSeon110 = false) => _inner.ExpForLevel(level, isSeon110);
        public int LevelForExp(ulong exp, bool isSeon110 = false) => _inner.LevelForExp(exp, isSeon110);
        public ulong MaxExp(bool isSeon110 = false) => _inner.MaxExp(isSeon110);
        public bool HasCollectionCatalog => true;
        public bool IsCustomEpic(uint templateId) => templateId == 100051112u;
        public bool IsValidCollectionOption(ushort groupId, ushort optionId) => groupId == 14 && optionId is >= 40001 and <= 40010;
        public bool MissingOptions { get; init; }
        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot)
            => MissingOptions ? [] : [40001, 40002, 40003, 40004, 40005, 40006, 40007, 40008, 40009, 40010];
        public Client110GrowthItemMeta? InspectStackable(uint templateId) => null;
        public Client110GrowthEquipmentMeta? InspectEquipment(uint templateId) => templateId switch
        {
            100051112u => new(true, false, ImportedTemplateId: 100080937u), // 蓝灵绿玉石胸甲（定制史诗）
            100090737u => new(true, false, 7, 8, 44036, 40003),             // 双面星云皮大衣（固定史诗）
            100051162u => new(true, true, 39997, 39998, 39999, 40000),      // 共鸣灵力上衣
            _ => null
        };
        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId) => templateId switch
        {
            100051162u => new LocalItemTemplate(100051162u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, ushort.MaxValue, HashB) { WornSlotIsNative = true },
            100051112u => new LocalItemTemplate(100051112u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, ushort.MaxValue, HashB) { WornSlotIsNative = true },
            _ => null
        };
        public LocalItemTemplate? PrepareStackableTemplate(uint templateId)
            => templateId == 10348215u
                ? new LocalItemTemplate(10348215u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashC)
                : null;
        public bool IsWeaponCloneMaterial(uint templateId) => false;
        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint sourceTemplateId, uint mode, uint requestedTargetTemplateId, int seed) => null;
    }

    internal sealed class StubGrowthCatalog : ILocalClient110GrowthCatalog
    {
        public uint TicketTarget { get; init; } = 10510001;
        public ImmutableDictionary<uint, Client110OptionChangeRule> MaterialChanges { get; init; }
            = ImmutableDictionary<uint, Client110OptionChangeRule>.Empty;
        public Client110OptionChangeRule? FindMaterialOptionChange(uint templateId) => MaterialChanges.GetValueOrDefault(templateId);
        private readonly Client110GrowthCatalog _inner = Client110GrowthCatalog.Default;

        public ulong Lv75Exp => _inner.Lv75Exp;
        public ulong ExpForLevel(int level, bool isSeon110 = false) => _inner.ExpForLevel(level, isSeon110);
        public int LevelForExp(ulong exp, bool isSeon110 = false) => _inner.LevelForExp(exp, isSeon110);
        public ulong MaxExp(bool isSeon110 = false) => _inner.MaxExp(isSeon110);

        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot)
            => [1001, 1002, 1003, 1004, 1005, 1006, 1007, 1008, 201, 202, 203, 204];

        public Client110GrowthItemMeta? InspectStackable(uint templateId) => templateId switch
        {
            3600001u => new(templateId, Client110GrowthItemKind.GrowthTicket, SubMode: 3), // 完美成长券
            3600002u => new(templateId, Client110GrowthItemKind.EquipChangeTicket),
            3600003u => new(templateId, Client110GrowthItemKind.OptionLotteryCrystal),
            3600004u => new(templateId, Client110GrowthItemKind.MistGearTicket) { MistGearTargetTemplateId = TicketTarget },
            10336286u => Client110GrowthCatalog.ParseCrystalMeta(templateId, "new random option lottery", [1], ""),
            10342929u => Client110GrowthCatalog.ParseCrystalMeta(templateId, "new random option lottery", [1, 1], ""),
            10345590u => Client110GrowthCatalog.ParseCrystalMeta(templateId, "new random option lottery include special option", [1, 100], ""),
            3600005u => new(templateId, Client110GrowthItemKind.WeaponCloneTransform, SubMode: 1),
            3600006u => new(templateId, Client110GrowthItemKind.WeaponCloneTransform, SubMode: 2),
            LocalClient110GrowthRules.BakalWeaponEffectTicketTemplate => new(templateId, Client110GrowthItemKind.BakalWeaponEffectRegistration),
            _ => null
        };

        public Client110BakalWeaponRules? BakalRules { get; init; }
        public Client110BakalWeaponRules? GetBakalWeaponRules()
            => BakalRules ?? new([], [], [], ImmutableDictionary<int, uint>.Empty, [101001067u], [], [],
                [1, 2], [120], ImmutableDictionary<byte, byte>.Empty, [], []);

        public LocalItemTemplate? PrepareStackableTemplate(uint templateId)
            => templateId == LocalClient110GrowthRules.BakalWeaponEffectTicketTemplate
                ? MakeStackable(65, templateId, 1).Template : null;

        public Client110GrowthEquipmentMeta? InspectEquipment(uint templateId) => templateId switch
        {
            100090737u => new(true, false, 7, 8, 44036, 40003),          // 双面星云皮大衣 (105 固定史诗)
            100051162u => new(true, true, 39997, 39998, 39999, 40000),   // 共鸣灵力上衣 (105 仅材料)
            101031118u => new(true, false, 505, 506, 40012, 40022),      // 神:吞噬本源巨剑 (110 仙界史诗)
            100051112u => new(true, false, ImportedTemplateId: 100080937u), // 蓝灵绿玉石胸甲 (105 自定义史诗)
            _ => null
        };

        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId)
            => templateId == 10510001u
                ? new LocalItemTemplate(10510001u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, ushort.MaxValue, HashB) { WornSlotIsNative = true }
                : null;

        public bool IsWeaponCloneMaterial(uint templateId) => templateId is 50000001u or 50000101u or 50000102u;

        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint sourceTemplateId, uint mode, uint requestedTargetTemplateId, int seed)
        {
            if (mode == 2) return requestedTargetTemplateId == 50000102u ? new(50000102u, HashC) : null;
            return new(50000101u, HashB);
        }
    }

    private sealed class StubQualityBoxCatalog(LocalItemTemplate source, LocalItemTemplate target, bool isHighest) : ILocalQualityBoxCatalog
    {
        public LocalItemTemplate? Source(uint id) => id == source.TemplateId ? source : null;
        public LocalItemTemplate? Target(uint id) => id == target.TemplateId ? target : null;
        public bool IsHighestQualitySource(uint id) => isHighest && id == source.TemplateId;
        public LocalQualityBoxTargetFacts? TargetFacts(uint id) => id == target.TemplateId ? new(target.ResourceHash, 4, 0, 0) : null;
    }

    private sealed class StubBattlePassExpCatalog(uint id) : ILocalBattlePassExperienceItemCatalog
    {
        public LocalBattlePassExperienceItemDefinition? GetBattlePassExperienceItem(uint template)
            => template == id ? new(new LocalItemTemplate(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA), 1000, ["village", "seria room"]) : null;
    }

    private sealed class StubBackgroundCatalog(uint id) : ILocalBackgroundCatalog
    {
        public bool Contains(byte group, ushort bgId) => group == 1 && bgId == 5;
        public LocalBackgroundSource? GetSource(uint template)
            => template == id ? new(new LocalItemTemplate(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA), 1, 5, ["village", "seria room"]) : null;
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    // ======================== Case 20: 110CN C1722 装备继承全规则与穿戴栏名望刷新 ========================

    private static async Task Client110InheritanceFullRulesAndWornSyncFlow()
    {
        const string upgradeEtc110 = """
            [equip inherit]

            [material]
            0 25000 10312876 5
            [/material]

            [check condition info]

            [level range]
            96 100 96 100 105 110 105 110
            [/level range]

            [material rarity list]
            3 4 6 7
            [/material rarity list]

            [result rarity list]
            3 4 6 7
            [/result rarity list]

            [/check condition info]

            [/equip inherit]
            """;

        const string katanaEqu = """
            [name]
            `吞噬本源太刀`
            [grade]
            111
            [rarity]
            4
            [usable job]
            `[swordman]` `[demonic swordman]` `[at swordman]` `[knight]`
            [/usable job]
            [attach type]
            `[trade]`
            [minimum level]
            105
            [equipment type]
            `[weapon]` 25
            [sub type]
            1
            """;

        const string bakalBeamEqu = """
            [name]
            `焚烬龙焰 : 光剑`
            [grade]
            111
            [rarity]
            4
            [usable job]
            `[swordman]` `[demonic swordman]` `[at swordman]`
            [/usable job]
            [attach type]
            `[trade]`
            [minimum level]
            105
            [equipment type]
            `[weapon]` 25
            [sub type]
            5
            """;

        const string domainCoatEqu = """
            [name]
            `领域之主 - 布甲上衣`
            [grade]
            111
            [rarity]
            6
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[sealing]`
            [minimum level]
            105
            [equipment type]
            `[coat]` 14
            [sub type]
            0
            """;

        const string targetCoatEqu = """
            [name]
            `蓝灵绿玉石胸甲`
            [grade]
            111
            [rarity]
            4
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[trade]`
            [minimum level]
            105
            [equipment type]
            `[coat]` 14
            [sub type]
            3
            """;

        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["etc/equipmentupgradesystem.etc"] = upgradeEtc110,
            ["equipment/katana.equ"] = katanaEqu,
            ["equipment/bakal_beam.equ"] = bakalBeamEqu,
            ["equipment/domain_coat.equ"] = domainCoatEqu,
            ["equipment/target_coat.equ"] = targetCoatEqu,
            ["etc/upgrade.etc"] = EquipmentCraftResourceTests.UpgradeText(),
            ["etc/amplifyupgrade.etc"] = EquipmentCraftResourceTests.UpgradeText().Replace("`normal`", "`amplify`", StringComparison.Ordinal)
                + "[amplification const]\n" + string.Join(' ', Enumerable.Repeat("0", 128)) + "\n",
            ["etc/upgrade_separate.etc"] = EquipmentCraftResourceTests.ForgeText(),
            ["etc/upgrade_remodel.etc"] = "[table for remodel]\n1 35000 3037 5 0\n[/table for remodel]\n[notice]\n5\n[type]\n1 1 1 1 1 1 1 1 1 1 1 1 1\n"
                + "[cost weights by rarity]\n1 1 1 1 1 1 1 1\n[cost weights by rarity 100lv]\n1 1 1 1 1 1 1 1\n[cost]\n0 1 1\n[cost 100lv]\n1 1 1 1 1\n[cost weight by upgrade level]\n0 1 1\n",
            ["etc/disjoint.etc"] = "[cube index]\n`[no element]` 3037 3037 3037 3037 3037 3037 3037 3037 3037 3037\n[cube creation const]\n100 1 1 1 1 1 1 1 1\n"
                + "[additional result]\n0 0 0 0 0 0 0 0\n[additional result const]\n0 0 0 0 0 0 0 0\n[additional result expand]\n0 0 0 0 0 0 0 0\n[additional result expand const]\n0 0 0 0 0 0 0 0\n[exclude additional result expand]\n[event result]\n",
            ["equipment/pricetable.tbl"] = "[rate]\n500 300 200\n"
        };
        var indices = new Dictionary<string, IReadOnlyDictionary<long, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["equipment"] = new Dictionary<long, string>
            {
                [101011203L] = "equipment/katana.equ",
                [101040766L] = "equipment/bakal_beam.equ",
                [100051115L] = "equipment/domain_coat.equ",
                [100051112L] = "equipment/target_coat.equ"
            }
        };

        var catalog110 = LocalEquipmentCraftCatalog.Parse(texts, indices, ResourceBudgetPolicy.Client110);
        catalog110.Prepare([101011203u, 101040766u, 100051115u, 100051112u]);

        var katanaDef = catalog110.FindEquipment(101011203u)!;
        var bakalDef = catalog110.FindEquipment(101040766u)!;
        var domainDef = catalog110.FindEquipment(100051115u)!;
        var coatDef = catalog110.FindEquipment(100051112u)!;

        // 1) 跨武器类型 (太刀 sub=1 -> 巴卡尔光剑 sub=5) 与 [sealing] 领域之主均具备合法继承类别，且单选金币/材料互不双扣
        var goldQuote = catalog110.QuoteInheritance(katanaDef, bakalDef, costOptionId: 0);
        Check.Equal(25_000L, goldQuote.Gold);
        Check.Equal(0u, goldQuote.MaterialId);
        Check.Equal(0u, goldQuote.MaterialCount);

        var matQuoteById = catalog110.QuoteInheritance(domainDef, coatDef, costOptionId: 10312876);
        Check.Equal(0L, matQuoteById.Gold);
        Check.Equal(10312876u, matQuoteById.MaterialId);
        Check.Equal(5u, matQuoteById.MaterialCount);

        var matQuoteByIndex = catalog110.QuoteInheritance(domainDef, coatDef, costOptionId: 1);
        Check.Equal(0L, matQuoteByIndex.Gold);
        Check.Equal(10312876u, matQuoteByIndex.MaterialId);
        Check.Equal(5u, matQuoteByIndex.MaterialCount);

        Check.Throws<InvalidDataException>(() => catalog110.QuoteInheritance(katanaDef, bakalDef, costOptionId: 999999));

        // 2) 穿戴栏未满耐久 105 太刀 -> 背包巴卡尔融合光剑(raw119[114..116]=[1,2,15])：仅花 25,000 金币（背包零材料），无 NPC 强绑
        var katanaTpl = new LocalItemTemplate(101011203u, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 105, ushort.MaxValue, katanaDef.ResourceHash);
        var bakalTpl = new LocalItemTemplate(101040766u, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 105, ushort.MaxValue, bakalDef.ResourceHash);
        var domainTpl = new LocalItemTemplate(100051115u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, ushort.MaxValue, domainDef.ResourceHash)
        {
            WornSlotIsNative = true,
            PvfGiftItem = true,
            InitialSealed = true
        };
        var coatTpl = new LocalItemTemplate(100051112u, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, ushort.MaxValue, coatDef.ResourceHash)
        {
            WornSlotIsNative = true
        };
        var aioliteTpl = new LocalItemTemplate(10312876u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashC)
        {
            AccountCommonInventory = true
        };
        var templates = new StubItemTemplates(katanaTpl, bakalTpl, domainTpl, coatTpl, aioliteTpl);

        var katanaGrant = LocalGiftBoxRules.Grant(katanaTpl, 1, DateTimeOffset.UtcNow);
        byte[] katanaRaw = katanaGrant.Raw119.ToArray();
        katanaRaw[10] = 12; // +12 强化
        katanaRaw[0x57] = 8; // 锻造 8
        BinaryPrimitives.WriteUInt16LittleEndian(katanaRaw.AsSpan(11), 20); // 未满耐久 20/35
        var wornKatana = new LocalItemAsset(Guid.NewGuid(), katanaTpl, 1, 3, 12,
            katanaGrant.Attributes with
            {
                Durability = 20,
                Reinforcement = 12,
                Forge = 8,
                Epic110Options = new LocalEpic110OptionState(OptionExp: 10_000, Option0: 101, Option1: 102, Option2: 103, Option3: 104)
            },
            katanaRaw.ToImmutableArray(), []);

        var bakalGrant = LocalGiftBoxRules.Grant(bakalTpl, 1, DateTimeOffset.UtcNow);
        byte[] bakalRaw = bakalGrant.Raw119.ToArray();
        bakalRaw[114] = 1; bakalRaw[115] = 2; bakalRaw[116] = 15; // 巴卡尔融合武器 3 词条
        var bagBakal = new LocalItemAsset(Guid.NewGuid(), bakalTpl, 1, 0, 9,
            bakalGrant.Attributes with
            {
                Epic110Options = new LocalEpic110OptionState(OptionExp: 50_000, Option0: 201, Option1: 202, Option2: 203, Option3: 204)
            },
            bakalRaw.ToImmutableArray(), []);

        var (accGold, beforeGold) = BuildTownSessionState(Guid.NewGuid(), [wornKatana, bagBakal], gold: 50_000);
        var goldCmd = new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Inheritance, 0, 9, bakalTpl.TemplateId,
            SourceList: 3, SourceSlot: 12)
        {
            MaterialTemplateId = katanaTpl.TemplateId,
            PortableTemplateId = -1,
            CostOptionId = 0
        };
        var goldPlan = LocalEquipmentCraftRules.Plan(accGold, beforeGold, goldCmd, catalog110, templates, draw: 0);
        Check.Equal(25_000L, goldPlan.Assets.Gold);
        var inheritedBakal = LocalItemRules.All(goldPlan.Assets).Single(r => r.Location == 0 && r.Slot == 9);
        Check.Equal((byte)12, inheritedBakal.Attributes.Reinforcement);
        Check.Equal((byte)8, inheritedBakal.Attributes.Forge);
        Check.Equal((byte)1, inheritedBakal.Raw119[114]);
        Check.Equal((byte)2, inheritedBakal.Raw119[115]);
        Check.Equal((byte)15, inheritedBakal.Raw119[116]);
        Check.Equal(50_000ul, inheritedBakal.Attributes.Epic110Options!.OptionExp);
        LocalEquipmentCraftRules.ValidateTransition(accGold, beforeGold, accGold.Selected!, goldPlan.Assets, catalog110, templates);

        // 3) 仅消耗 5 个 10312876 堇青石（金币=0），把已解封 [sealing] 领域之主继承到蓝灵上衣；未解封状态必须被拒
        byte[] unsealedDomainRaw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(unsealedDomainRaw.AsSpan(2), domainTpl.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(unsealedDomainRaw.AsSpan(6), 123456u);
        unsealedDomainRaw[10] = 10;
        BinaryPrimitives.WriteUInt16LittleEndian(unsealedDomainRaw.AsSpan(11), domainTpl.MaximumDurability);
        unsealedDomainRaw[13] = 0; // 已解封
        var unsealedDomain = new LocalItemAsset(Guid.NewGuid(), domainTpl, 1, 0, 10,
            new LocalItemAttributes(123456u, domainTpl.MaximumDurability, Reinforcement: 10, Binding: 0),
            unsealedDomainRaw.ToImmutableArray(), []);
        var sealedDomain = unsealedDomain with
        {
            Attributes = unsealedDomain.Attributes with { Binding = 1 },
            Raw119 = unsealedDomain.Raw119.SetItem(13, 1)
        };
        var coatGrant = LocalGiftBoxRules.Grant(coatTpl, 1, DateTimeOffset.UtcNow);
        var bagCoat = new LocalItemAsset(Guid.NewGuid(), coatTpl, 1, 0, 11, coatGrant.Attributes, coatGrant.Raw119, []);
        var aioliteGrant = LocalGiftBoxRules.Grant(aioliteTpl, 10, DateTimeOffset.UtcNow);
        var commonAiolite = new LocalItemAsset(Guid.NewGuid(), aioliteTpl, 10, LocalItemRules.CommonInventoryLocation, 0,
            aioliteGrant.Attributes, aioliteGrant.Raw119, []);

        var (accMat, beforeMat) = BuildTownSessionState(Guid.NewGuid(), [unsealedDomain, bagCoat, commonAiolite], gold: 0);
        var matCmd = new LocalEquipmentCraftCommand(2, LocalEquipmentCraftMethod.Inheritance, 0, 11, coatTpl.TemplateId,
            SourceList: 0, SourceSlot: 10)
        {
            MaterialTemplateId = domainTpl.TemplateId,
            PortableTemplateId = -1,
            CostOptionId = 10312876
        };
        var matPlan = LocalEquipmentCraftRules.Plan(accMat, beforeMat, matCmd, catalog110, templates, draw: 0);
        Check.Equal(0L, matPlan.Assets.Gold);
        Check.Equal(5u, LocalItemRules.All(matPlan.Assets).Single(r => r.Location == LocalItemRules.CommonInventoryLocation).Count);
        Check.Equal((byte)10, LocalItemRules.All(matPlan.Assets).Single(r => r.Location == 0 && r.Slot == 11).Attributes.Reinforcement);
        LocalEquipmentCraftRules.ValidateTransition(accMat, beforeMat, accMat.Selected!, matPlan.Assets, catalog110, templates);

        var (accSealed, beforeSealed) = BuildTownSessionState(Guid.NewGuid(), [sealedDomain, bagCoat, commonAiolite], gold: 100_000);
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.Plan(accSealed, beforeSealed, matCmd, catalog110, templates, draw: 0));

        // 4) Host Inheritance1722Handler: 透传 CostOptionId，并在涉及穿戴栏 (List=3) 时下发 Mode1(assets) 与 N2265 名望刷新
        var afterGoldAssets = goldPlan.Assets with { Revision = beforeGold.Revision + 1 };
        var updatedGoldHero = accGold.Selected! with { Weapon = afterGoldAssets.Equipped, Worn = afterGoldAssets.Worn, Revision = afterGoldAssets.Revision };
        var afterGoldAcc = accGold with { Selected = updatedGoldHero, Characters = [updatedGoldHero] };
        int? observedCostOption = null;
        await using var session = new GameSession(16, new DelegateInheritanceExecutor((command, _, _) =>
        {
            if (command is LocalEquipmentCraftCommand craft)
            {
                observedCostOption = craft.CostOptionId;
                return ValueTask.FromResult(new CommandEffect("Inherit",
                    new LocalEquipmentCraftOutcome(afterGoldAcc, afterGoldAssets, goldPlan.Result) { BeforeAssets = beforeGold }));
            }
            throw new InvalidOperationException("Unexpected command: " + command.GetType().Name);
        }));
        var sent = new List<WirePacket>();
        var ctx = new RouteContext(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };
        var handlers = Client110FestivalItemsModule.BuildCommandHandlers(Client110FestivalCatalog.Empty, null, () => DateTimeOffset.UtcNow);
        byte[] c1722 = new PacketWriter(23)
            .U16(12).U32(katanaTpl.TemplateId)
            .U16(9).U32(bakalTpl.TemplateId)
            .I32(-1).I32(0)
            .U8(3).U8(0).U8(0)
            .Bytes();
        var route = await handlers[Client110FestivalItemsPackets.InheritanceOpcode].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110FestivalItemsPackets.InheritanceOpcode, 7, false, c1722, c1722),
            ctx, CancellationToken.None);
        Check.Equal("Client110InheritanceCompleted", route.Outcome);
        Check.Equal(0, observedCostOption);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 2), "Worn inheritance must emit N2 Mode1/Mode0");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110EntryPackets.FameUpdateNoticeOpcode),
            "Worn inheritance must emit N2265 FameUpdate notice");
        Check.True(sent.Any(p => p.Class == 1 && p.Opcode == Client110FestivalItemsPackets.InheritanceOpcode), "Must emit ACK1722");
    }

    // ======================== Case 21: 未洗自定义史诗与副职业/摆摊分解机录入图鉴回归 ========================

    private static async Task CustomOptionCollectionUnseededAndExpertDisassemblyFlow()
    {
        var store = new InMemoryGrowthStore();
        var catalog = new CustomCollectionTestCatalog();
        var clearCube = new LocalItemTemplate(3037u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, HashA);
        var templates = new StubItemTemplates(clearCube);
        var commerceCatalog = new CustomCollectionDisassemblyCatalog();
        ICommandExecutor chain = new LocalCommerceExecutor(store, commerceCatalog, templates, new CollectionFlowBaseExecutor(), growth110: catalog);
        chain = new LocalClient110GrowthExecutor(store, catalog, chain, clock: () => 1_750_000_000L, seedGenerator: () => 101);
        await using var session = new GameSession(78, chain);

        var customTpl = catalog.PrepareEquipmentTemplate(100051112u)!;
        // BuildSeededOptions 产出的未洗自定义史诗：Option0..3 均为 0，仅带 OptionExp
        var seededState = LocalClient110GrowthRules.BuildSeededOptions(customTpl, catalog, level: 45);
        Check.True(seededState is { Option0: 0, Option1: 0, Option2: 0, Option3: 0, OptionExp: > 0 },
            "BuildSeededOptions must seed OptionExp with zeroed custom options");

        var targetWorn = MakeEquipment(3, 14, 100051112u, 14, 105,
            new LocalEpic110OptionState(50_000UL, 40009, 40010, 40009, 40010));
        var seededDisassemble = MakeEquipment(0, 9, 100051112u, 14, 105, seededState);
        var nullOptDisassemble = MakeEquipment(0, 10, 100051112u, 14, 105, options: null);
        var seededExtract = MakeEquipment(0, 11, 100051112u, 14, 105, seededState);
        var seededGrowthMat = MakeEquipment(0, 12, 100051112u, 14, 105, seededState);
        var fixedUnseeded = MakeEquipment(0, 13, 100090737u, 14, 105, options: null);
        var resonanceUnseeded = MakeEquipment(0, 14, 100051162u, 14, 105, options: null);

        var expectedMap = new Dictionary<ushort, uint>();
        void ExpectOptionsOf(LocalItemAsset item)
        {
            var eff = LocalClient110GrowthRules.ResolveEffectiveOptions(item, catalog);
            Check.True(eff is { HasCustomOptions: true }, "Custom epic must resolve 4 deterministic options");
            for (int i = 0; i < 4; i++)
            {
                ushort id = eff!.GetOption(i);
                Check.True(id is >= 40001 and <= 40010, $"Resolved option {id} out of test pool");
                expectedMap[id] = expectedMap.GetValueOrDefault(id) + 1;
            }
        }

        void AssertCollectionMatches(LocalGameplayProfile gameplay, string contextName)
        {
            var actual = LocalCustomOptionCollectionRules.SafeMap(gameplay);
            Check.Equal(expectedMap.Count, actual.Count);
            foreach (var (optId, count) in expectedMap)
            {
                Check.Equal(count, LocalCustomOptionCollectionRules.GetCount(gameplay, 14, optId));
            }
            Check.True(actual.Count > 0, $"{contextName}: collection should not be empty");
        }

        var (account, assets) = BuildTownSessionState(session.Id,
            [targetWorn, seededDisassemble, nullOptDisassemble, seededExtract, seededGrowthMat, fixedUnseeded, resonanceUnseeded],
            gold: 2_000_000);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets));

        var growthHandlers = Client110GrowthModule.BuildCommandHandlers();
        var festivalHandlers = Client110FestivalItemsModule.BuildCommandHandlers(Client110FestivalCatalog.Empty, null, () => DateTimeOffset.UtcNow);
        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        // 1) C26 NPC 分解：未洗自定义史诗（Option0..3 == 0）与历史 null 自定义史诗均按 ResolveEffectiveOptions 录入图鉴并推 N2431
        sent.Clear();
        byte[] c26Seeded = new PacketWriter(12).U8(0).U16(ushort.MaxValue).U32(1u).U8(2).U16(9).U16(10).Bytes();
        var rDis = await festivalHandlers[26].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 26, 1, false, c26Seeded, c26Seeded),
            MakeCtx(), CancellationToken.None);
        Check.Equal("Client110DisassembleDisassembled", rDis.Outcome);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode),
            "C26 disassembling unseeded/null custom epics must push N2431");
        ExpectOptionsOf(seededDisassemble);
        ExpectOptionsOf(nullOptDisassemble);
        AssertCollectionMatches(store.Account.Selected!.Gameplay, "C26 unseeded+null");

        // 2) C26 NPC 分解固定史诗 & 共鸣灵力（未初始化选项）绝不误入图鉴且不发 N2431
        sent.Clear();
        byte[] c26NonCustom = new PacketWriter(12).U8(0).U16(ushort.MaxValue).U32(1u).U8(2).U16(13).U16(14).Bytes();
        var rDisNon = await festivalHandlers[26].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 26, 2, false, c26NonCustom, c26NonCustom),
            MakeCtx(), CancellationToken.None);
        Check.Equal("Client110DisassembleDisassembled", rDisNon.Outcome);
        Check.True(sent.All(p => !(p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode)),
            "Fixed/resonance unseeded epics must not enter collection");
        AssertCollectionMatches(store.Account.Selected!.Gameplay, "C26 fixed/resonance guard");

        // 3) C2135 词条提取未洗自定义史诗 -> 成功提取并推 N2431
        sent.Clear();
        byte[] c2135 = new PacketWriter(8).U32(100051112u).U32(11u).Bytes();
        var rExtract = await growthHandlers[2135].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2135, 3, false, c2135, c2135),
            MakeCtx(), CancellationToken.None);
        Check.Equal("Client110CollectionExtractSucceeded", rExtract.Outcome);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode),
            "C2135 extracting unseeded custom epic must push N2431");
        ExpectOptionsOf(seededExtract);
        AssertCollectionMatches(store.Account.Selected!.Gameplay, "C2135 unseeded");

        // 4) C2012 属性成长消耗未洗自定义史诗 -> 自动入图鉴并推 N2431
        sent.Clear();
        byte[] c2012 = new PacketWriter(37)
            .Raw(new byte[13]).U8(3).U16(14).U32(100051112u)
            .U16(12).U32(100051112u).U8(0).U16(0).U32(0).U32(0).Bytes();
        var rGrow = await growthHandlers[2012].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2012, 4, false, c2012, c2012),
            MakeCtx(), CancellationToken.None);
        Check.Equal("Client110OptionGrowthSucceeded", rGrow.Outcome);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode),
            "C2012 consuming unseeded custom epic must push N2431");
        ExpectOptionsOf(seededGrowthMat);
        AssertCollectionMatches(store.Account.Selected!.Gameplay, "C2012 unseeded");

        // 5) 副职业分解师个人分解（LocalExpertJobOperations.Plan + ValidatePlan + LocalExpertJobModule C235 N2431）
        var expertCatalog = new CustomCollectionExpertJobCatalog();
        var expertState = new LocalExpertJobState(Job: 3, Level: 11, Experience: 0, Durability: 500, Recipes: ImmutableHashSet<uint>.Empty)
        {
            MachineLevel = 11
        };
        var personalCustom = MakeEquipment(0, 9, 100051112u, 14, 105, seededState);
        var (rawPersonalAcc, personalAssets) = BuildTownSessionState(Guid.NewGuid(), [personalCustom], gold: 100_000);
        var personalHero = rawPersonalAcc.Selected! with { Gameplay = rawPersonalAcc.Selected!.Gameplay with { ExpertJob = expertState } };
        var personalAcc = rawPersonalAcc with { Selected = personalHero, Characters = [personalHero] };
        var personalCmd = new LocalExpertJobCommand(10, LocalExpertJobOperation.Disassemble, Owner: personalHero.Id) { SourceSlots = [9] };
        var personalPlan = LocalExpertJobOperations.Plan(personalAcc, personalAssets, personalCmd,
            expertCatalog, templates, equipment: null!, commerceCatalog, seed: 42, now: 1_750_000_000L, growth110: catalog);
        LocalExpertJobOperations.ValidatePlan(personalAcc, personalAssets, personalPlan);

        var personalExpected = new Dictionary<ushort, uint>();
        var personalEff = LocalClient110GrowthRules.ResolveEffectiveOptions(personalCustom, catalog)!;
        for (int i = 0; i < 4; i++)
            personalExpected[personalEff.GetOption(i)] = personalExpected.GetValueOrDefault(personalEff.GetOption(i)) + 1;
        foreach (var (optId, count) in personalExpected)
            Check.Equal(count, LocalCustomOptionCollectionRules.GetCount(personalPlan.Character.Gameplay, 14, optId));

        var seededPersonalAcc = personalAcc;
        var seededPersonalAssets = personalAssets;
        await using var expertSession = new GameSession(79, new DelegateInheritanceExecutor((cmd, _, _) =>
        {
            if (cmd is SeedCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.Account, seed.Assets)));
            if (cmd is LocalExpertJobCommand)
            {
                var materializedItems = LocalItemRules.All(personalPlan.Assets)
                    .Select(row => row.InstanceId == Guid.Empty ? row with { InstanceId = Guid.NewGuid() } : row);
                var afterAssets = LocalItemRules.WithItems(personalPlan.Assets, materializedItems) with
                {
                    Owner = seededPersonalAssets.Owner,
                    Revision = seededPersonalAssets.Revision + 1
                };
                var afterChar = personalPlan.Character with { Revision = afterAssets.Revision };
                var afterAcc = seededPersonalAcc with { Selected = afterChar, Characters = [afterChar] };
                return ValueTask.FromResult(new CommandEffect("LocalExpertJob",
                    new LocalExpertJobOutcome(afterAcc, afterAssets, personalPlan.Result, Apply: true)
                    {
                        Grants = LocalAssetMutations.Granted(seededPersonalAssets, afterAssets)
                    }));
            }
            throw new InvalidOperationException("Unexpected command: " + cmd.GetType().Name);
        }));
        seededPersonalAcc = personalAcc with { OwnerGuid = expertSession.Id };
        seededPersonalAssets = personalAssets with { Owner = expertSession.Id };
        await expertSession.SubmitAsync(new SeedCommand(seededPersonalAcc, seededPersonalAssets));
        var expertSent = new List<WirePacket>();
        var expertCtx = new RouteContext(
            expertSession,
            (raw, _) => { expertSent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };
        var expertRoute = LocalExpertJobModule.Routes([], expertCatalog)
            .Single(pair => pair.Key == RouteTableBuilder.GameKey(235)).Value;
        byte[] c235Body = new PacketWriter(6).U16(personalHero.Id).U8(0).U8(1).U16(9).Bytes();
        var expertRes = await expertRoute.HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 235, 10, false, c235Body, c235Body),
            expertCtx, CancellationToken.None);
        Check.Equal("LocalExpertJobCompleted", expertRes.Outcome);
        Check.True(expertSent.Any(p => p.Class == 1 && p.Opcode == 235), "Personal C235 must emit ACK235");
        Check.True(expertSent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode),
            "Personal C235 disassembling custom epic must push N2431");

        // 6) 玩家摆摊分解机（LocalExpertJobShopRules.Plan + LocalExpertJobShopProof.Validate）
        var stallCustom = MakeEquipment(0, 9, 100051112u, 14, 105, seededState);
        var (customerAcc, customerAssets) = BuildTownSessionState(Guid.NewGuid(), [stallCustom], gold: 100_000);
        var keeperGuid = Guid.NewGuid();
        var (rawKeeperAcc, rawKeeperAssets) = BuildTownSessionState(keeperGuid, [], gold: 50_000);
        var keeperChar = rawKeeperAcc.Selected! with
        {
            Id = 2002,
            Name = "StallKeeper",
            Gameplay = rawKeeperAcc.Selected!.Gameplay with { ExpertJob = expertState }
        };
        var keeperAcc = rawKeeperAcc with { Account = "cloud:2002", Selected = keeperChar, Characters = [keeperChar] };
        var keeperAssets = rawKeeperAssets with { CharacterId = keeperChar.Id };
        var shop = LocalExpertJobShopRules.Open(keeperAcc, job: 3, fee: 500, x: keeperChar.X, y: keeperChar.Y, shopId: Guid.NewGuid(), expertCatalog);
        var shopCmd = new LocalExpertJobCommand(11, LocalExpertJobOperation.Disassemble, Owner: keeperChar.Id) { SourceSlots = [9] };
        var shopPlan = LocalExpertJobShopRules.Plan(
            new LocalSocialParticipant(customerAcc, customerAssets),
            new LocalSocialParticipant(keeperAcc, keeperAssets),
            shopCmd, shop, expertCatalog, templates, equipment: null!, commerceCatalog,
            seed: 77, now: 1_750_000_000L, nativeRequestPosition: null, growth110: catalog);
        shopPlan.Transfer.Proof.Validate(shopPlan.Transfer, new CustomCollectionStubMailPolicy());

        var stallExpected = new Dictionary<ushort, uint>();
        var stallEff = LocalClient110GrowthRules.ResolveEffectiveOptions(stallCustom, catalog)!;
        for (int i = 0; i < 4; i++)
            stallExpected[stallEff.GetOption(i)] = stallExpected.GetValueOrDefault(stallEff.GetOption(i)) + 1;
        foreach (var (optId, count) in stallExpected)
            Check.Equal(count, LocalCustomOptionCollectionRules.GetCount(shopPlan.Transfer.SenderNext.Character.Gameplay, 14, optId));
        Check.Equal(0, LocalCustomOptionCollectionRules.SafeMap(shopPlan.Transfer.RecipientNext.Character.Gameplay).Count);
    }

    private sealed class CustomCollectionExpertJobCatalog : ILocalExpertJobCatalog
    {
        private static readonly LocalExpertJobDefinition Disassembler = new(
            Job: 3,
            SkillId: 1,
            Levels: [new LocalExpertJobLevel(11, 1000, 20)],
            AutoRecipes: [],
            CompoundRates: [],
            InitialDurability: 500,
            Repairs: [new LocalExpertJobRepair(11, 1000, 500)],
            Upgrades: [],
            ProductExperience: [])
        {
            MaximumShopFee = 10_000
        };

        public LocalExpertJobDefinition? FindJob(byte job) => job == 3 ? Disassembler : null;
        public LocalExpertJobRecipe? FindRecipe(uint recipeId) => null;
        public LocalExpertJobRecipe? FindRecipe(byte job, uint recipeIndex) => null;
        public LocalExpertJobCard? FindCard(uint cardId) => null;
        public LocalExpertJobDisassemblyQuote? QuoteDisassembly(uint template, byte machineLevel, uint saleGold, byte equipmentState, Random random, bool selfService = true)
            => new(DurabilityLoss: 1, Experience: 0, Materials: [new LocalExpertJobMaterial(3037u, 10u)]);
    }

    private sealed class CustomCollectionStubMailPolicy : ILocalPlayerMailPolicy
    {
        public long GoldCarryLimit(byte level) => 400_000_000L;
        public long ItemWeight(uint templateId) => 1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint templateId) => null;
    }

    private static Task CosmeticSkinSlotsAndOffhandWeaponExcludedFromFame()
    {
        const string sampleFameEtc = """
            [random option fame value]
            0 1 0 30 861 80 1977
            [/random option fame value]
            [random option fame value]
            110 1 2097 40 2542
            [/random option fame value]
            [info]
            [type]
            `weapon avatar`
            [table]
            1 72 2 94 3 166 100 94
            [/table]
            [/info]
            [info]
            [type]
            `aurora avatar`
            [table]
            101 670
            [/table]
            [/info]
            [info]
            [type]
            `creature`
            [table]
            117 1615
            [/table]
            [/info]
            """;

        var fameCatalog = Client110FameCatalog.FromScriptText(sampleFameEtc, Client110GrowthCatalog.Default);
        var owner = Guid.NewGuid();

        // 主武器 (slot 12) + 副手光剑 (slot 24，带高强化/词条/贴膜，不应计入名望)
        var mainWeaponTemplate = new LocalItemTemplate(100010001u, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 105, ushort.MaxValue, HashB);
        var offhandWeaponTemplate = new LocalItemTemplate(100010002u, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 105, ushort.MaxValue, HashB);
        byte[] weaponRaw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(weaponRaw.AsSpan(2, 4), 100010001u);
        BinaryPrimitives.WriteUInt32LittleEndian(weaponRaw.AsSpan(6, 4), 123_456u);
        var mainWeapon = new LocalItemAsset(Guid.NewGuid(), mainWeaponTemplate, 1, 3, 12,
            new LocalItemAttributes(123_456u, 35, Reinforcement: 10)
            {
                Epic110Options = new LocalEpic110OptionState(Client110GrowthCatalog.Default.ExpForLevel(30))
            }, weaponRaw.ToImmutableArray(), []);
        var offhandWeapon = new LocalItemAsset(Guid.NewGuid(), offhandWeaponTemplate, 1, 3, LocalOffhandWeaponRules.Slot,
            new LocalItemAttributes(123_456u, 35, Reinforcement: 12, AmplificationType: 1, AmplificationValue: 90)
            {
                Epic110Options = new LocalEpic110OptionState(Client110GrowthCatalog.Default.ExpForLevel(40, isSeon110: true)),
                Amalgamation = new LocalAmalgamationState(100081500u) { Group = 7 }
            }, weaponRaw.ToImmutableArray(), []);

        // 构造特殊装扮与宠物（主光环 slot 9、光环幻化 slot 11 含双徽章、主宠物 slot 26、宠物幻化 slot 33）
        LocalSpecialAsset MakeSpecialAvatar(ushort wornSlot, ushort actualSlot, uint templateId, uint emblemId = 0)
        {
            var tpl = new LocalSpecialTemplate(templateId, LocalSpecialItemKind.Avatar, wornSlot, 45, 1, ushort.MaxValue, HashA);
            var sockets = new byte[12];
            if (emblemId != 0)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(sockets.AsSpan(0, 2), 1);
                BinaryPrimitives.WriteUInt32LittleEndian(sockets.AsSpan(2, 4), emblemId);
                BinaryPrimitives.WriteUInt16LittleEndian(sockets.AsSpan(6, 2), 1);
                BinaryPrimitives.WriteUInt32LittleEndian(sockets.AsSpan(8, 4), emblemId);
            }
            var core = new byte[153];
            return new LocalSpecialAsset(Guid.NewGuid(), tpl, 3, actualSlot, new LocalItemAttributes(123_456u, 45), core.ToImmutableArray(),
                Avatar: new LocalAvatarDetail(Guid.NewGuid(), sockets.ToImmutableArray(), [], 0));
        }

        LocalSpecialAsset MakeSpecialPet(ushort actualSlot, uint templateId, uint serial)
        {
            var tpl = new LocalSpecialTemplate(templateId, LocalSpecialItemKind.Pet, 26, 0, 1, ushort.MaxValue, HashA);
            var core = new byte[153];
            return new LocalSpecialAsset(Guid.NewGuid(), tpl, 3, actualSlot, new LocalItemAttributes(0, 0), core.ToImmutableArray(),
                Pet: new LocalPetDetail(Guid.NewGuid(), serial, "PetSkin", 1, 0, 100, 0, 0, 0, 0, 0));
        }

        var mainAura = MakeSpecialAvatar(9, 9, 412590201u, emblemId: 10001u);
        var auraSkin = MakeSpecialAvatar(9, 11, 412590201u, emblemId: 10001u);
        var mainPet = MakeSpecialPet(26, 100980005u, 101u);
        var petSkin = MakeSpecialPet(33, 100980005u, 102u);

        var (accBase, assetsBase) = BuildTownSessionState(owner, [mainWeapon], [mainAura, mainPet]);
        var (accWithCosmetics, assetsWithCosmetics) = BuildTownSessionState(
            owner,
            [mainWeapon, offhandWeapon],
            [mainAura, auraSkin, mainPet, petSkin]);

        uint baseFame = fameCatalog.ComputeFame(accBase, accBase.Selected!, assetsBase);
        uint withCosmeticsFame = fameCatalog.ComputeFame(accWithCosmetics, accWithCosmetics.Selected!, assetsWithCosmetics);

        Check.True(baseFame > 0, "Baseline worn main weapon + aura + pet must grant positive fame");
        Check.Equal(baseFame, withCosmeticsFame);

        // 单独验证：仅放幻化光环(11) + 幻化宠物(33) + 副手光剑(24) 时，增量名望严格为 0（仅含 110 级默认冒险团勋章基础名望）
        var (accEmpty, assetsEmpty) = BuildTownSessionState(owner, [], []);
        uint emptyFame = fameCatalog.ComputeFame(accEmpty, accEmpty.Selected!, assetsEmpty);
        var (accOnlyCosmetics, assetsOnlyCosmetics) = BuildTownSessionState(owner, [offhandWeapon], [auraSkin, petSkin]);
        Check.Equal(emptyFame, fameCatalog.ComputeFame(accOnlyCosmetics, accOnlyCosmetics.Selected!, assetsOnlyCosmetics));

        // 若本机存在真实 110CN PVF，核验武器装扮按 PVF 原生表计算 (普通 72 / 稀有克隆 166)，且幻化栏仍为 0
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var realFame = new Client110FameCatalog(pvf, Client110GrowthCatalog.Default);
            uint realEmptyFame = realFame.ComputeFame(accEmpty, accEmpty.Selected!, assetsEmpty);
            var normalWeaponAvatar = MakeSpecialAvatar(10, 10, 412600201u); // [fame table] `weapon avatar` 1 => 72
            var rareCloneWeaponAvatar = MakeSpecialAvatar(10, 10, 412600251u); // [fame table] `weapon avatar` 3 => 166
            var untaggedWeaponAvatar = MakeSpecialAvatar(10, 10, 999999991u); // 不在 PVF 中的纯外观武器装扮 => 0（不走 fallback）

            var (accWa1, assetsWa1) = BuildTownSessionState(owner, [], [normalWeaponAvatar, auraSkin, petSkin]);
            var (accWa3, assetsWa3) = BuildTownSessionState(owner, [], [rareCloneWeaponAvatar, auraSkin, petSkin]);
            var (accWaNone, assetsWaNone) = BuildTownSessionState(owner, [], [untaggedWeaponAvatar, auraSkin, petSkin]);

            Check.Equal(realEmptyFame + 72u, realFame.ComputeFame(accWa1, accWa1.Selected!, assetsWa1));
            Check.Equal(realEmptyFame + 166u, realFame.ComputeFame(accWa3, accWa3.Selected!, assetsWa3));
            Check.Equal(realEmptyFame, realFame.ComputeFame(accWaNone, accWaNone.Selected!, assetsWaNone));
        }

        return Task.CompletedTask;
    }

    private static async Task OptionLevelTransferAndEquipChangeSeonTemplateSyncFlow()
    {
        const uint coat105Id = 100051112u;
        const uint coat110Id = 110051112u;
        const uint shoulder105Id = 100051212u;
        const uint shoulder110Id = 110051212u;
        const uint changeTicketId = 3600003u;

        var store = new InMemoryGrowthStore();
        var catalog = new SeonTransferTestCatalog(coat105Id, coat110Id, shoulder105Id, shoulder110Id, changeTicketId);
        var executor = new LocalClient110GrowthExecutor(store, catalog, new SeedOnlyExecutor(),
            clock: () => 1_750_000_000L, seedGenerator: () => 99);
        await using var session = new GameSession(64, executor);

        ulong expSeon40 = catalog.ExpForLevel(40, isSeon110: true);
        ulong expSeon25 = catalog.ExpForLevel(25, isSeon110: true);
        ulong expSeon1 = catalog.ExpForLevel(1, isSeon110: true);
        ulong exp105Lv30 = catalog.ExpForLevel(30, isSeon110: false);
        ulong exp105Lv1 = catalog.ExpForLevel(1, isSeon110: false);

        // 场景 1 初始：身上穿 105 上衣 (Lv.30, +7)，背包有神界 110 上衣 (神·Lv.40, 红字增幅+11/60)
        var wornCoat105 = MakeEquipment(3, 14, coat105Id, 14, 105,
            new LocalEpic110OptionState(exp105Lv30, 40001, 40002, 40003, 40004), reinforcement: 7);
        var matSeonCoatBase = MakeEquipment(0, 10, coat110Id, 14, 110,
            new LocalEpic110OptionState(expSeon40, 40005, 40006, 40007, 40008, ExtraFlags: 0x01));
        var matSeonCoat = LocalEquipmentCraftRules.WithAttributes(matSeonCoatBase, matSeonCoatBase.Attributes with
        {
            Reinforcement = 11,
            AmplificationType = 1,
            AmplificationValue = 60
        });

        // 场景 2 初始：背包 105 上衣 (slot 11, +5) <- 背包神界 110 护肩 (slot 12, 神·Lv.25, +10，跨部位不互换强化但仍双向升降神)
        var bagCoat105 = MakeEquipment(0, 11, coat105Id, 14, 105,
            new LocalEpic110OptionState(exp105Lv30, 40001, 40002, 40003, 40004), reinforcement: 5);
        var matSeonShoulder = MakeEquipment(0, 12, shoulder110Id, 15, 110,
            new LocalEpic110OptionState(expSeon25, 40005, 40006, 40007, 40008, ExtraFlags: 0x01), reinforcement: 10);

        // 场景 3 初始：背包两个神界 110 上衣 (slot 13 神·Lv.1 <- slot 14 神·Lv.25) -> 双方均保持神界模板
        var seonTargetLow = MakeEquipment(0, 13, coat110Id, 14, 110,
            new LocalEpic110OptionState(expSeon1, 40001, 40002, 40003, 40004, ExtraFlags: 0x01));
        var seonMatHigh = MakeEquipment(0, 14, coat110Id, 14, 110,
            new LocalEpic110OptionState(expSeon25, 40005, 40006, 40007, 40008, ExtraFlags: 0x01));

        // 场景 4 初始：背包 105 上衣 (slot 15, Lv.30) + 装备一键转移券 (slot 65)
        var bagNewCoat105 = MakeEquipment(0, 15, coat105Id, 14, 105,
            new LocalEpic110OptionState(exp105Lv30, 40001, 40002, 40003, 40004));
        var equipChangeTicket = MakeStackable(65, changeTicketId, 1);

        var (acc, assets) = BuildTownSessionState(
            session.Id,
            [wornCoat105, matSeonCoat, bagCoat105, matSeonShoulder, seonTargetLow, seonMatHigh, bagNewCoat105, equipChangeTicket],
            gold: 2_000_000L);
        acc = acc with { Selected = acc.Selected! with { Worn = assets.Worn } };
        store.Seed(acc, assets);
        await session.SubmitAsync(new SeedCommand(acc, assets));

        var handlers = Client110GrowthModule.BuildCommandHandlers();
        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        async Task<RouteResult> SendTransferAsync(byte targetList, ushort targetSlot, uint targetId, ushort matSlot, uint matId, ushort seq)
        {
            sent.Clear();
            byte[] body = new PacketWriter(37)
                .Raw(new byte[13])
                .U8(targetList).U16(targetSlot).U32(targetId)
                .U16(matSlot).U32(matId)
                .U8(2).U16(0).U32(0).U32(1)
                .Bytes();
            return await handlers[2012].HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2012, seq, false, body, body),
                MakeCtx(), CancellationToken.None);
        }

        // ---- 场景 1：穿戴 105 上衣 <- 背包神界 110 上衣（同部位）----
        var r1 = await SendTransferAsync(3, 14, coat105Id, 10, coat110Id, seq: 1);
        Check.Equal("Client110OptionGrowthSucceeded", r1.Outcome);

        var wornAfter1 = store.CurrentAssets.Worn.Single(r => r.Slot == 14);
        var matAfter1 = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 10);
        // 目标自动升神为 110 模板并继承神·Lv.40 + 打造
        Check.Equal(coat110Id, wornAfter1.Template.TemplateId);
        Check.Equal((byte)110, wornAfter1.Template.MinimumLevel);
        Check.Equal(coat110Id, BinaryPrimitives.ReadUInt32LittleEndian(wornAfter1.Raw119.AsSpan(2, 4)));
        Check.Equal(expSeon40, wornAfter1.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)11, wornAfter1.Attributes.Reinforcement);
        Check.Equal((byte)1, wornAfter1.Attributes.AmplificationType);
        Check.Equal((ushort)60, wornAfter1.Attributes.AmplificationValue);
        // 材料自动降回 105 模板，经验归 105 Lv.1 (3)，流光位清除，打造互换为 +7
        Check.Equal(coat105Id, matAfter1.Template.TemplateId);
        Check.Equal((byte)105, matAfter1.Template.MinimumLevel);
        Check.Equal(coat105Id, BinaryPrimitives.ReadUInt32LittleEndian(matAfter1.Raw119.AsSpan(2, 4)));
        Check.Equal(exp105Lv1, matAfter1.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)0, (byte)(matAfter1.Attributes.Epic110Options.ExtraFlags & 0x01));
        Check.Equal((byte)7, matAfter1.Attributes.Reinforcement);
        Check.Equal((byte)0, matAfter1.Attributes.AmplificationType);

        // 背包同槽换模板防线：N14(list=0) 必须先发清空 slot 10 (0xFFFFFFFF)，再发新 105 模板 (coat105Id)
        var bagN14s = sent.Where(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0).ToArray();
        Check.Equal(2, bagN14s.Length);
        static (ushort Slot, uint TemplateId)[] ParseN14Rows(byte[] body)
        {
            ushort count = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1, 2));
            return Enumerable.Range(0, count).Select(i =>
            {
                var row = body.AsSpan(3 + i * 188, 188);
                return (BinaryPrimitives.ReadUInt16LittleEndian(row[..2]),
                    BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(2, 4)));
            }).ToArray();
        }
        var clearRows1 = ParseN14Rows(bagN14s[0].Body);
        var writeRows1 = ParseN14Rows(bagN14s[1].Body);
        Check.Equal(uint.MaxValue, clearRows1.Single(r => r.Slot == 10).TemplateId);
        Check.Equal(coat105Id, writeRows1.Single(r => r.Slot == 10).TemplateId);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 2), "Worn Seon transfer must emit N2 Mode1");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110EntryPackets.FameUpdateNoticeOpcode), "Worn Seon transfer must emit N2265");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.EquipmentSpecificityNoticeOpcode), "Worn Seon transfer must emit N2432");

        // ---- 场景 2：背包 105 上衣 <- 背包神界 110 护肩（跨部位）----
        var r2 = await SendTransferAsync(0, 11, coat105Id, 12, shoulder110Id, seq: 2);
        Check.Equal("Client110OptionGrowthSucceeded", r2.Outcome);
        var bagCoatAfter2 = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 11);
        var bagShoulderAfter2 = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 12);
        Check.Equal(coat110Id, bagCoatAfter2.Template.TemplateId);
        Check.Equal(expSeon25, bagCoatAfter2.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)5, bagCoatAfter2.Attributes.Reinforcement); // 跨部位不互换强化
        Check.Equal(shoulder105Id, bagShoulderAfter2.Template.TemplateId);
        Check.Equal(exp105Lv1, bagShoulderAfter2.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)10, bagShoulderAfter2.Attributes.Reinforcement); // 跨部位不互换强化
        var bagN14s2 = sent.Where(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0).ToArray();
        Check.Equal(2, bagN14s2.Length);
        var clearRows2 = ParseN14Rows(bagN14s2[0].Body);
        Check.Equal(uint.MaxValue, clearRows2.Single(r => r.Slot == 11).TemplateId);
        Check.Equal(uint.MaxValue, clearRows2.Single(r => r.Slot == 12).TemplateId);

        // ---- 场景 3：双方均为神界 110 上衣 -> 保持双方神级模板不变，材料归神·Lv.1 ----
        var r3 = await SendTransferAsync(0, 13, coat110Id, 14, coat110Id, seq: 3);
        Check.Equal("Client110OptionGrowthSucceeded", r3.Outcome);
        var seonLowAfter3 = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 13);
        var seonHighAfter3 = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 14);
        Check.Equal(coat110Id, seonLowAfter3.Template.TemplateId);
        Check.Equal(expSeon25, seonLowAfter3.Attributes.Epic110Options!.OptionExp);
        Check.Equal(coat110Id, seonHighAfter3.Template.TemplateId);
        Check.Equal(expSeon1, seonHighAfter3.Attributes.Epic110Options!.OptionExp);
        // 模板未变时不发多余清空帧
        Check.Equal(1, sent.Count(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0));

        // ---- 场景 4：C2082 装备一键转移券（身上神界 110 上衣 slot 14 <-> 背包 105 上衣 slot 15）----
        sent.Clear();
        var w2082 = new PacketWriter(130).Raw(new byte[13]);
        for (int i = 0; i < 14; i++)
            w2082.I32(i == 2 ? 15 : -1); // wornSlot = 12 + 2 = 14
        for (int i = 0; i < 14; i++)
            w2082.I32(i == 2 ? (int)coat105Id : -1);
        w2082.U8(0).I32(65);
        byte[] c2082Body = w2082.Bytes();
        var r4 = await handlers[2082].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 2082, 4, false, c2082Body, c2082Body),
            MakeCtx(), CancellationToken.None);
        Check.Equal("Client110EquipChangeSucceeded", r4.Outcome);

        var wornAfter4 = store.CurrentAssets.Worn.Single(r => r.Slot == 14);
        var returnedOldAfter4 = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == 15);
        // 新穿戴件升为神界 110 并承接神·Lv.40 + 红字增幅 +11/60
        Check.Equal(coat110Id, wornAfter4.Template.TemplateId);
        Check.Equal((byte)110, wornAfter4.Template.MinimumLevel);
        Check.Equal(expSeon40, wornAfter4.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)0x01, (byte)(wornAfter4.Attributes.Epic110Options.ExtraFlags & 0x01));
        Check.Equal((byte)11, wornAfter4.Attributes.Reinforcement);
        // 退回背包的旧装备降回 105 模板并承接原 105 Lv.30 经验 + 清除高词条流光
        Check.Equal(coat105Id, returnedOldAfter4.Template.TemplateId);
        Check.Equal((byte)105, returnedOldAfter4.Template.MinimumLevel);
        Check.Equal(exp105Lv30, returnedOldAfter4.Attributes.Epic110Options!.OptionExp);
        Check.Equal((byte)0, (byte)(returnedOldAfter4.Attributes.Epic110Options.ExtraFlags & 0x01));
        Check.Equal((byte)0, returnedOldAfter4.Attributes.Reinforcement);

        // 真实 110CN PVF 双向映射校验（本机存在 Script.pvf 时执行）
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var realGrowth = new Client110GrowthCatalog(pvf);
            string upgText = pvf.ReadText("etc/newrandomoption/equipmentupgrade.etc", ResourceBudgetPolicy.Client110.MaxScriptBytes);
            var parsed = Client110GrowthCatalog.ParseSeonUpgradeRules(upgText);
            Check.Equal(1620, parsed.Count);
            foreach (var pair in parsed.Take(20))
            {
                var fwd = realGrowth.FindSeonUpgrade(pair.Key);
                var rev = realGrowth.FindSeonDowngrade(pair.Value.TargetTemplateId);
                Check.True(fwd is not null && fwd.TargetTemplateId == pair.Value.TargetTemplateId);
                Check.True(rev is not null && rev.SourceTemplateId == pair.Key);
            }
        }
    }

    private sealed class SeonTransferTestCatalog(
        uint coat105, uint coat110, uint shoulder105, uint shoulder110, uint changeTicketId) : ILocalClient110GrowthCatalog
    {
        private readonly Client110GrowthCatalog _inner = Client110GrowthCatalog.Default;

        public ulong Lv75Exp => _inner.Lv75Exp;
        public ulong ExpForLevel(int level, bool isSeon110 = false) => _inner.ExpForLevel(level, isSeon110);
        public int LevelForExp(ulong exp, bool isSeon110 = false) => _inner.LevelForExp(exp, isSeon110);
        public ulong MaxExp(bool isSeon110 = false) => _inner.MaxExp(isSeon110);
        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot) => [40001, 40002, 40003, 40004, 40005, 40006, 40007, 40008];
        public Client110GrowthItemMeta? InspectStackable(uint templateId)
            => templateId == changeTicketId ? new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.EquipChangeTicket) : null;
        public Client110GrowthEquipmentMeta? InspectEquipment(uint templateId)
            => templateId == coat105 || templateId == coat110 || templateId == shoulder105 || templateId == shoulder110
                ? new Client110GrowthEquipmentMeta(true, MinimumLevel: templateId == coat110 || templateId == shoulder110 ? 110 : 105)
                : null;
        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId) => templateId switch
        {
            _ when templateId == coat105 => new LocalItemTemplate(coat105, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 105, ushort.MaxValue, HashB) { WornSlotIsNative = true },
            _ when templateId == coat110 => new LocalItemTemplate(coat110, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 110, ushort.MaxValue, HashB) { WornSlotIsNative = true },
            _ when templateId == shoulder105 => new LocalItemTemplate(shoulder105, LocalItemKind.Equipment, 9, 64, 15, 1, 35, 105, ushort.MaxValue, HashB) { WornSlotIsNative = true },
            _ when templateId == shoulder110 => new LocalItemTemplate(shoulder110, LocalItemKind.Equipment, 9, 64, 15, 1, 35, 110, ushort.MaxValue, HashB) { WornSlotIsNative = true },
            _ => null
        };
        public Client110SeonUpgradeRule? FindSeonUpgrade(uint sourceTemplateId) => sourceTemplateId switch
        {
            _ when sourceTemplateId == coat105 => new Client110SeonUpgradeRule(coat105, coat110, 2_808_798UL, 0, []),
            _ when sourceTemplateId == shoulder105 => new Client110SeonUpgradeRule(shoulder105, shoulder110, 2_808_798UL, 0, []),
            _ => null
        };
        public Client110SeonUpgradeRule? FindSeonDowngrade(uint seonTemplateId) => seonTemplateId switch
        {
            _ when seonTemplateId == coat110 => new Client110SeonUpgradeRule(coat105, coat110, 2_808_798UL, 0, []),
            _ when seonTemplateId == shoulder110 => new Client110SeonUpgradeRule(shoulder105, shoulder110, 2_808_798UL, 0, []),
            _ => null
        };
        public bool IsWeaponCloneMaterial(uint templateId) => false;
        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint sourceTemplateId, uint mode, uint requestedTargetTemplateId, int seed) => null;
    }

    private static async Task AvatarDisassemblyDeltaSyncEmblemDeltaArcherGiftAndGuildRankingFixes()
    {
        var now = new DateTimeOffset(2026, 12, 6, 4, 0, 0, TimeSpan.Zero);

        // 1) 多职业含 [archer] 的礼盒模板（如 490714331 晴空之岚礼盒）：新解析自动置 ArcherPermitted=true，
        //    且旧存档中 ArcherPermitted=false 的存量道具同样可被弓箭手(job=16)正常开启。
        const string multiJobArcherStk = """
            [minimum level]
            1
            [usable job]
            `[swordman]` `[demonic swordman]` `[at swordman]` `[demonic lancer]` `[archer]`
            [/usable job]
            [stackable type]
            `[waste]` 0
            [stack limit]
            10
            """;
        var parsedArcherBox = LocalPvfItemTemplates.Parse(490714331u, false, multiJobArcherStk, HashA) with { PvfGiftItem = true };
        Check.Equal((ushort)10753, parsedArcherBox.UsableJobs);
        Check.True(parsedArcherBox.ArcherPermitted, "Multi-job [archer] item must set ArcherPermitted=true");
        Check.True(LocalItemRules.PermitsJob(parsedArcherBox, 16), "Archer(16) must be permitted");
        Check.True(LocalItemRules.PermitsJob(parsedArcherBox, 0), "Swordman(0) must be permitted");
        Check.True(!LocalItemRules.PermitsJob(parsedArcherBox, 1), "Fighter(1) must still be rejected");

        var legacySavedArcherBox = parsedArcherBox with { ArcherPermitted = false };
        Check.True(LocalItemRules.SameBoxSourceTemplate(legacySavedArcherBox, parsedArcherBox),
            "Saved legacy template without ArcherPermitted must match updated PVF definition");

        var archerAvatarTpl = SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar, 0, 417550104u);
        var archerAvatarProd = new LocalAvatarBoxProduct(archerAvatarTpl, ImmutableDictionary<byte, ushort>.Empty.Add(0, ushort.MaxValue));
        var boxDef = new LocalAvatarBoxDefinition(parsedArcherBox, [new LocalAvatarBoxCategory(3, 0, [archerAvatarProd])]);
        var legacySourceRow = new LocalItemAsset(Guid.NewGuid(), legacySavedArcherBox, 1, 0, 75, new(0, 0), new byte[119].ToImmutableArray(), []);
        var (rawAcc, archerAssets) = BuildTownSessionState(Guid.NewGuid(), [legacySourceRow]);
        var archerChar = rawAcc.Selected! with { Job = 16, Level = 110 };
        var archerAcc = rawAcc with { Selected = archerChar, Characters = [archerChar] };
        var openedArcher = LocalAvatarBoxRules.Plan(
            archerAcc,
            archerAssets,
            new LocalAvatarBoxCommand(81, 75, 3, 0, [new LocalAvatarBoxChoice(417550104u, 0)]),
            boxDef,
            now,
            out var afterBoxAssets);
        Check.Equal(1, openedArcher.Gameplay.SpecialAssets.Items.Length);
        Check.Equal(0, LocalItemRules.All(afterBoxAssets).Count(r => r.Location == 0 && r.Slot == 75));

        // 2) C202 装扮分解成功仅发 ACK202 + 轻量 N14(list=0) 增量，不发全量 N13(list=0) 与 N13(list=1)
        var emblemLeaf = new LocalItemTemplate(2500030u, LocalItemKind.Stackable, 289, 360, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashB) { PvfGiftItem = true };
        var avTpl = SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar, 1, 100u);
        var avProd = new LocalAvatarBoxProduct(avTpl, ImmutableDictionary<byte, ushort>.Empty.Add(0, ushort.MaxValue));
        var avGrant = LocalGiftSpecialRewards.Avatar(avProd, 0, now, 1234567);
        LocalAccountSnapshot disNextAcc = null!;
        LocalAssetsSnapshot disNextAssets = null!;
        await using var disSession = new GameSession(64, new LambdaExecutor(cmd =>
        {
            if (cmd is SeedCommand s)
                return new CommandEffect("Seed", new SeedOutcome(s.Account, s.Assets, s.Channel));
            if (cmd is LocalAvatarDisassemblyCommand)
                return new CommandEffect("LocalAvatarDisassembly",
                    new LocalAvatarDisassemblyOutcome(LocalAvatarCompoundStatus.Used, disNextAcc, disNextAssets));
            throw new InvalidOperationException("Unexpected command: " + cmd);
        }));
        var (disAccBase, disAssetsBefore) = BuildTownSessionState(disSession.Id, []);
        var avProfile = LocalSpecialAssetsRules.PlanGrant(disAccBase.Selected!.Gameplay, [avGrant]);
        var matAv = avProfile.SpecialAssets.Items.Single() with
        {
            InstanceId = Guid.NewGuid(),
            Avatar = avProfile.SpecialAssets.Items.Single().Avatar! with { DetailId = Guid.NewGuid() }
        };
        var disHero = disAccBase.Selected! with { Gameplay = avProfile with { SpecialAssets = avProfile.SpecialAssets with { Items = [matAv] } } };
        var disAcc = disAccBase with { Selected = disHero, Characters = [disHero] };
        var disCatalog = new StubAvatarDisassemblyCatalog(new LocalAvatarDisassemblyDefinition(
            avTpl, 120, ImmutableDictionary<uint, int>.Empty, [new(10, 180, [1000u])],
            ImmutableDictionary<uint, LocalAvatarDisassemblyNode>.Empty
                .Add(2500030u, new(emblemLeaf, []))
                .Add(1000u, new(null, [new(2, [new(1, new(2500030u, 1, emblemLeaf))])]))));
        var disPlan = LocalAvatarDisassemblyRules.Plan(disAcc, disAssetsBefore, new LocalAvatarDisassemblyCommand(11, 0, 100u), disCatalog, now.ToUnixTimeSeconds(), 7);
        disNextAcc = disAcc with { Selected = disPlan.Character, Characters = [disPlan.Character] };
        disNextAssets = disPlan.Assets;
        await disSession.SubmitAsync(new SeedCommand(disAcc, disAssetsBefore), CancellationToken.None);
        var sent202 = new List<WirePacket>();
        var ctx202 = new RouteContext(
            disSession,
            (raw, _) => { sent202.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };
        var handlers = Client110ConsumablesModule.BuildCommandHandlers();
        byte[] body202 = new PacketWriter(6).U16(0).U32(100u).Bytes();
        var r202 = await handlers[202].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 202, 11, false, body202, []), ctx202, CancellationToken.None);
        Check.Equal("Client110AvatarDisassemblyUsed", r202.Outcome);
        Check.True(sent202.Any(p => p.Class == 1 && p.Opcode == 202), "C202 must reply ACK202");
        Check.True(sent202.Any(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0), "C202 must emit lightweight N14(list=0) delta");
        Check.True(!sent202.Any(p => p.Class == 0 && p.Opcode == 13), "C202 Used must NOT emit full N13 bag snapshots");

        // 3) C256 徽章合成成功仅发 ACK256 + 轻量 N14(list=0) 增量（扣空源槽 + 新增产出槽），不发全量 N13
        var embA = new LocalItemAsset(Guid.NewGuid(), emblemLeaf, 2, 0, 295, new(0, 0), new byte[119].ToImmutableArray(), []);
        var embOutLeaf = new LocalItemTemplate(2550097u, LocalItemKind.Stackable, 289, 360, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA) { PvfGiftItem = true };
        LocalAccountSnapshot embAccRef = null!;
        LocalAssetsSnapshot embAfterRef = null!;
        await using var embSession = new GameSession(64, new LambdaExecutor(cmd =>
        {
            if (cmd is SeedCommand s)
                return new CommandEffect("Seed", new SeedOutcome(s.Account, s.Assets, s.Channel));
            if (cmd is LocalEmblemCompoundCommand)
                return new CommandEffect("LocalEmblemCompound",
                    new LocalEmblemCompoundOutcome(LocalAvatarCompoundStatus.Used, embAccRef, embAfterRef,
                        Rewards: [new LocalEmblemCompoundReward(2550097u, 1)]));
            throw new InvalidOperationException("Unexpected command: " + cmd);
        }));
        var (embAcc, embBefore) = BuildTownSessionState(embSession.Id, [embA]);
        var embAfter = LocalAssetMutations.PlanChange(embAcc, embBefore, [new(embA.InstanceId, 2, embA)], [LocalGiftBoxRules.Grant(embOutLeaf, 1, now)], new());
        embAccRef = embAcc;
        embAfterRef = embAfter;
        await embSession.SubmitAsync(new SeedCommand(embAcc, embBefore), CancellationToken.None);
        var sent256 = new List<WirePacket>();
        var ctx256 = new RouteContext(
            embSession,
            (raw, _) => { sent256.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };
        byte[] body256 = new PacketWriter(13).U8(2).U32(2500030u).U16(295).U32(2500030u).U16(295).Bytes();
        var r256 = await handlers[256].HandleAsync(new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 256, 12, false, body256, []), ctx256, CancellationToken.None);
        Check.Equal("Client110EmblemCompoundUsed", r256.Outcome);
        Check.True(sent256.Any(p => p.Class == 1 && p.Opcode == 256), "C256 must reply ACK256");
        Check.True(sent256.Any(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0), "C256 must emit lightweight N14(list=0) delta");
        Check.True(!sent256.Any(p => p.Class == 0 && p.Opcode == 13), "C256 Used must NOT emit full N13 bag snapshot");
    }

    private static async Task MistGearBasicMaterial10342938Flow()
    {
        // 1) 静态解析 etc/epicitemexchange.etc 中星辰百变组 10 的 [available basic item] 10342938
        const string sampleExchange = """
            [regular exchange]
            [ability group]
            6
            [available basic item]
            99999999
            [/ability group]
            [ability group]
            10
            [available basic item]
            10342938
            [/ability group]
            [/regular exchange]
            """;
        var parsedBasics = Client110GrowthCatalog.ParseMistGearBasicMaterials(sampleExchange);
        Check.True(parsedBasics.Contains(10342938u), "Group 10 [available basic item] 10342938 must be parsed");
        Check.True(!parsedBasics.Contains(99999999u), "Non-MistGear group [available basic item] must be excluded");

        // 2) 若本机存在真实 110CN PVF 及 Client110Profile.json，验证 InspectStackable(10342938) 直接返回 MistGearMaterial
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"E:\PC\DNF100\DNF100\CloudLauncher100\worktrees\bridge-110cn-20261123\artifacts\CloudRelease110\20261125-cloud110\CloudServer110\game\Data\Client110Profile.json";
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            using var provider = new PvfResourceProvider(pvfPath, clientProfilePath: profilePath, budgetPolicy: ResourceBudgetPolicy.ForVersion("110"));
            var realCatalog = new Client110GrowthCatalog(provider);
            var realMeta = realCatalog.InspectStackable(10342938u);
            Check.True(realMeta is { Kind: Client110GrowthItemKind.MistGearMaterial },
                $"Real PVF 10342938 must inspect as MistGearMaterial, got {realMeta}");
        }

        // 3) 端到端 C1561：放入大百变原料 10342938，图鉴不足拒单 (15B)，图鉴充足时消耗 1 个 10342938 + 扣减 4 条图鉴并推 N2431 + 发放 Lv.75 纯净星辰百变史诗 (13B ACK1561)
        var store = new InMemoryGrowthStore();
        var catalog = new MistGearBasicMaterialTestCatalog();
        var executor = new LocalClient110GrowthExecutor(store, catalog, new SeedOnlyExecutor(), clock: () => 1_750_000_000L, seedGenerator: () => 12345);
        await using var session = new GameSession(88, executor);

        var materialItem = new LocalItemAsset(
            Guid.NewGuid(),
            new LocalItemTemplate(10342938u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, HashA),
            1u, 0, 121, new LocalItemAttributes(0, 0), new byte[119].ToImmutableArray(), ImmutableArray<byte>.Empty);

        var (baseAccount, baseAssets) = BuildTownSessionState(session.Id, [materialItem], gold: 0);
        store.Seed(baseAccount, baseAssets);
        await session.SubmitAsync(new SeedCommand(baseAccount, baseAssets), CancellationToken.None);

        var growthHandlers = Client110GrowthModule.BuildCommandHandlers();
        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(
            session,
            (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        byte[] c1561Body = new PacketWriter(34)
            .U32(121u).U32(10342938u).U8(0).U32(100390676u).U32(10u)
            .U32(40001u).U32(40002u).U32(40003u).U32(40004u).U8(0).Bytes();

        // 3a) 图鉴为空时应拒绝并返回精确 15B 失败包，且不消耗 10342938
        sent.Clear();
        var rReject = await growthHandlers[1561].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1561, 1, false, c1561Body, c1561Body),
            MakeCtx(), CancellationToken.None);
        Check.Equal("Client110MistGearExchangeRejected", rReject.Outcome);
        var ackReject = sent.Single(p => p.Class == 1 && p.Opcode == 1561).Body;
        Check.Equal(15, ackReject.Length);
        Check.Equal((byte)0, ackReject[0]);
        Check.Equal(1u, LocalItemRules.All(store.CurrentAssets).Single(r => r.Slot == 121).Count);

        // 3b) 写入 4 条自定义图鉴库存（耳环部位 group=25）后再次执行 C1561 -> 成功！
        var seededGameplay = LocalCustomOptionCollectionRules.AddOptions(baseAccount.Selected!.Gameplay, 25, [40001, 40002, 40003, 40004]);
        var seededChar = baseAccount.Selected! with { Gameplay = seededGameplay };
        var seededAcc = baseAccount with
        {
            Characters = [seededChar],
            Selected = seededChar
        };
        store.Seed(seededAcc, baseAssets);
        await session.SubmitAsync(new SeedCommand(seededAcc, baseAssets), CancellationToken.None);

        sent.Clear();
        var rOk = await growthHandlers[1561].HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1561, 2, false, c1561Body, c1561Body),
            MakeCtx(), CancellationToken.None);
        Check.True(rOk.Outcome == "Client110MistGearExchangeSucceeded", $"Expected MistGearExchangeSucceeded, got {rOk.Outcome}: {rOk.Detail}");
        var ackOk = sent.Single(p => p.Class == 1 && p.Opcode == 1561).Body;
        Check.Equal(13, ackOk.Length);
        Check.Equal((byte)1, ackOk[0]);
        Check.Equal(10u, BinaryPrimitives.ReadUInt32LittleEndian(ackOk.AsSpan(1, 4)));
        Check.Equal(100390676u, BinaryPrimitives.ReadUInt32LittleEndian(ackOk.AsSpan(5, 4)));
        ushort grantedSlot = checked((ushort)BinaryPrimitives.ReadUInt32LittleEndian(ackOk.AsSpan(9, 4)));

        Check.True(!LocalItemRules.All(store.CurrentAssets).Any(r => r.Template.TemplateId == 10342938u),
            "Basic MistGear material 10342938 must be consumed");
        var granted = LocalItemRules.All(store.CurrentAssets).Single(r => r.Location == 0 && r.Slot == grantedSlot);
        Check.True(granted.Attributes.Epic110Options is { IsMistGear: true, ExtraFlags: 0x01, OptionExp: 755_039UL, Option0: 40001, Option1: 40002, Option2: 40003, Option3: 40004 },
            "Granted MistGear must be Lv.75 pure MistGear with all 4 selected custom options");
        Check.True(LocalMistGearRules.IsPureMistGear(granted), "Granted MistGear must be recognized as pure MistGear for unlimited future transforms");
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == Client110GrowthPackets.CustomOptionCollectionNoticeOpcode),
            "Consuming 4 collection options during basic MistGear exchange must push N2431");
        foreach (ushort opt in new ushort[] { 40001, 40002, 40003, 40004 })
        {
            uint remaining = store.Account.Selected!.Gameplay.CustomOptionCollection.TryGetValue($"25:{opt}", out uint c) ? c : 0u;
            Check.Equal(0u, remaining);
        }
    }

    private sealed class MistGearBasicMaterialTestCatalog : ILocalClient110GrowthCatalog
    {
        public ulong Lv75Exp => 755_039UL;
        public ulong ExpForLevel(int level, bool isSeon110 = false) => level >= 75 ? Lv75Exp : (ulong)level * 10_000UL;
        public int LevelForExp(ulong exp, bool isSeon110 = false) => exp >= Lv75Exp ? 75 : (int)(exp / 10_000UL);
        public ulong MaxExp(bool isSeon110 = false) => 1_000_000UL;
        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot) => [40001, 40002, 40003, 40004, 40005];
        public Client110GrowthItemMeta? InspectStackable(uint templateId) => templateId == 10342938u
            ? new Client110GrowthItemMeta(templateId, Client110GrowthItemKind.MistGearMaterial)
            : null;
        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId) => templateId == 100390676u
            ? new LocalItemTemplate(100390676u, LocalItemKind.Equipment, 9, 64, 25, 1, 0, 105, ushort.MaxValue, HashB) { WornSlotIsNative = true }
            : null;
        public bool IsWeaponCloneMaterial(uint templateId) => false;
        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint sourceAvatarTemplateId, uint transformMode, uint selectedTargetTemplateId, int seed) => null;
    }

    private sealed class LambdaExecutor(Func<SessionCommand, CommandEffect> run) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => ValueTask.FromResult(run(command));
    }
}
