using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// 110CN 强化、增幅、锻造、安全打造、异界净化/清除、便携器、保护券与祝福券全链路回归测试。
/// </summary>
public static class Client110EquipmentCraftTests
{
    private static readonly string HashA = new('A', 64);
    private static readonly string HashB = new('B', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN C25 and C1928 prove native requests and protect all recipe and enchant assets", RecipeAndPortableEnchant);
        yield return ("110CN B63 craft C1928 worn mythic coat keeps all four options and reinforcement", () => PortableMythic(true));
        yield return ("110CN B63 craft C1928 ordinary coat remains eligible and broken mythic targets stay blocked", () => PortableMythic(false));
        yield return ("110CN 105/110 equipment destruction rules allow +11/+13 reinforce/amplify with 100-cap zero regression",
            Destruction105And110ZeroRegression);
        yield return ("110CN portable devices, protection & tickets obey DisableFixedExpirations while strictly enforcing original item level cap",
            FixedExpiryAndPortableOriginalLevelCap);
        yield return ("110CN B88 craft reinforcement rejects explicit protection in an unopened slot", () => ProtectionSource(ProtectionCase.Closed));
        yield return ("110CN B88 craft refuses a destructive attempt when the only matching protection is opaque", () => ProtectionSource(ProtectionCase.OpaqueOnly));
        yield return ("110CN B88 craft unusable sacred protection cannot replace ordinary protection", () => ProtectionSource(ProtectionCase.Fallback));
        yield return ("110CN B88 craft quick slot sacred protection retains priority and survives success", () => ProtectionSource(ProtectionCase.Quick));
        yield return ("110CN safe reinforce & safe amplify parse typo closing tag, combine substitute materials, never break/drop & route via C80",
            SafeReinforceAndAmplifyEndToEnd);
        yield return ("110CN B83 craft rejects an unopened forge material slot even with enough elsewhere", ClosedForgeSlot);
        yield return ("110CN B83 craft safe upgrade skips unopened substitute stacks", () => SafeMaterial(153));
        yield return ("110CN B83 craft safe upgrade skips opaque substitute stacks", () => SafeMaterial(122, opaque: true));
        yield return ("110CN B83 craft safe upgrade receipt identifies the selected substitute", () => SafeMaterial(122));
        yield return ("110CN B83 craft reinforcement still spends shared cubes and open materials", OpenMaterials);
        yield return ("110CN C204 purify & purify-clear packets, codec padding, purification of 0x80/0x81..0x84 & clear-scroll reset",
            PurifyAndClearScrollC204Flow);
        yield return ("110CN random blessing reinforce/forge tickets ([enchant random]/[random upgrade separate]) & slot-group restrictions",
            BlessingRandomTicketsAndC430Mode2);
        yield return ("110CN worn C205 amplify book (PrefixParam=3), worn inheritance ValidateTransition & 110CN reinforce NPC roles",
            WornBookWornInheritanceAndNpcRoles);
    }

    internal static IEnumerable<(string, Func<Task>)> WorkshopMySqlCases()
    {
        yield return ("110CN C25 craft then C1928 enchant rollback, commit and cold inventory read", WorkshopStorage);
        var pvf = Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        var profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if (File.Exists(pvf) && File.Exists(profile))
        {
            yield return ("110CN B63 craft C1928 actual PVF card 3601 matches bead 2600295 and survives MySQL rollback and cold read",
                () => PortableMythicStorage(pvf, profile));
            yield return ("110CN B19 workshop C25 changed retry count cannot charge more materials", () => WorkshopFrames(pvf, profile, Retry.Count));
            yield return ("110CN B19 workshop C1928 changed retry target cannot consume another card", () => WorkshopFrames(pvf, profile, Retry.Target));
            yield return ("110CN B19 workshop C25 old request stays spent after enchant changed inventory", () => WorkshopFrames(pvf, profile, Retry.Late));
            yield return ("110CN B19 workshop C25 complete sequence wrap is a fresh craft", () => WorkshopFrames(pvf, profile, Retry.Wrap));
        }
    }

    private enum Retry { Count, Target, Late, Wrap }

    private sealed class WorkshopOwner : ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture { get; set; } = null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is ObserveFrameCommand { Name: "WorkshopBootstrap" }
                ? ValueTask.FromResult(new CommandEffect("WorkshopBootstrap",
                    new LocalSocialOutcome("Seeded", [Fixture.Account, Fixture.Assets, Fixture.Replay])))
                : new LocalClient110RecipeEnchantExecutor(Fixture.AssetsStore, new FoundationExecutor())
                    .ExecuteAsync(command, context, token);
    }

    private static async Task WorkshopFrames(string pvf, string profile, Retry retry)
    {
        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var experts = new LocalExpertJobCatalog(provider);
        var catalog = new LocalClient110WorkshopCatalog(provider, new LocalPvfItemTemplates(provider), experts,
            new LocalEquipmentCraftCatalog(provider));
        bool enchant = retry is Retry.Target or Retry.Late;
        if (enchant) experts.Prepare();
        var recipe = catalog.ReadRecipe(10313442);
        Check.Equal(100322784u, recipe.Product.TemplateId);
        var routes = Client110RecipeEnchantModule.Routes(catalog).ToDictionary(r => r.Key.Opcode, r => r.Value);
        var bootstrap = new WorkshopOwner();
        await using var session = new GameSession(8, bootstrap);
        await using var f = await QuestCinematicTests.Fixture.CreateMySql(session.Id);
        bootstrap.Fixture = f;
        var now = DateTimeOffset.UtcNow;
        var grants = ImmutableArray.CreateBuilder<LocalAssetGrant>();
        grants.Add(LocalGiftBoxRules.Grant(MakeStack(recipe.TemplateId, 65, 5).Template, 5, now));
        foreach (var (material, units) in recipe.Materials)
            grants.Add(LocalGiftBoxRules.Grant(MakeStack(material, 121, 1, 121, 176).Template, 5 * units, now));
        if (enchant)
        {
            grants.Add(LocalGiftBoxRules.Grant(MakeStack(10332685, 66, 2).Template, 2, now));
            grants.Add(LocalGiftBoxRules.Grant(MakeStack(3616, 126, 2, 121, 176).Template with { MonsterCard = true }, 2, now));
        }
        var seed = LocalAssetMutations.PlanChange(f.Account, f.Assets, [], grants.ToImmutable(), new(), preferQuickSlots: false);
        using (var write = await f.AssetsStore.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, seed, default))
        {
            write.Commit();
            f.Account = write.ProposedAccount;
            f.Assets = write.ProposedAssets;
        }
        await session.SubmitAsync(new ObserveFrameCommand("WorkshopBootstrap"));
        var sequence = new NativeRequestSequence();
        LocalItemAsset Item(uint id) => LocalItemRules.All(f.Assets).Single(i => i.Template.TemplateId == id);
        var slot = Item(recipe.TemplateId).Slot;
        byte[] Craft(ushort count) => new PacketWriter(11).U32(slot).U8(0).U16(count).U32(0).Bytes();
        byte[] Enchant(ushort target) => new PacketWriter(24).U32(Item(3616).Slot).U32(target)
            .U32(Item(10332685).Slot).U32(0).U32(0).U32(0).Bytes();
        async Task Send(ushort op, ushort seq, byte[] body, bool accept)
        {
            var replies = new List<WirePacket>();
            var context = new RouteContext(session, (bytes, _) =>
            {
                replies.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            { NativeRequestPosition = sequence.Observe(seq), NativeRequestIsNew = sequence.IsNew, Client110Bridge = true };
            var previous = f.Assets;
            var result = await routes[op].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op, seq, false, body, []),
                context, default);
            f.Sync(session);
            Check.Equal(accept ? "Client110RecipeEnchantUsed" : "Client110RecipeEnchantRejected", result.Outcome);
            var ack = replies.Single(frame => frame.Class == 1 && frame.Opcode == op);
            Check.Equal(seq, ack.Sequence);
            if (!accept)
            {
                Check.Bytes([0, op == 25 ? (byte)4 : (byte)19, 0], ack.Body);
                Check.Equal(1, replies.Count);
                Check.True(LocalItemRules.SameAssets(previous, f.Assets));
                Check.Equal(previous.Revision, f.Assets.Revision);
                return;
            }
            Check.Equal((byte)1, ack.Body[0]);
            Check.True(replies.Select(x => x.Opcode).SequenceEqual(op == 25 ? new ushort[] {25, 13} : new ushort[] {13, 1928}));
            Check.Equal(previous.Revision + 1, f.Assets.Revision);
        }
        await Send(25, 17, Craft(2), true);
        await Send(25, 17, Craft(2), false);
        var rings = LocalItemRules.All(f.Assets).Where(r => r.Template.TemplateId == recipe.Product.TemplateId).OrderBy(r => r.Slot).ToArray();
        Check.Equal(2, rings.Length);
        if (retry == Retry.Count)
        {
            await Send(25, 17, Craft(1), false);
            await Send(25, 18, Craft(1), true);
        }
        else if (retry == Retry.Wrap)
        {
            for (int i = 1; i <= ushort.MaxValue; i++) sequence.Observe(unchecked((ushort)(17 + i)));
            await Send(25, 17, Craft(2), true);
        }
        else
        {
            await Send(1928, 18, Enchant(rings[0].Slot), true);
            if (retry == Retry.Target) await Send(1928, 18, Enchant(rings[1].Slot), false);
            else await Send(25, 17, Craft(2), false);
        }
        await f.Reconnect(Guid.NewGuid());
        uint left = retry == Retry.Wrap ? 1u : retry == Retry.Count ? 2u : 3u;
        Check.Equal(left, Item(recipe.TemplateId).Count);
        foreach (var (material, units) in recipe.Materials) Check.Equal(left * units, Item(material).Count);
        Check.Equal((int)(5 - left), LocalItemRules.All(f.Assets).Count(i => i.Template.TemplateId == recipe.Product.TemplateId));
        if (enchant)
        {
            Check.Equal(1u, Item(3616).Count);
            Check.Equal(1u, Item(10332685).Count);
            var items = LocalItemRules.All(f.Assets);
            Check.Equal(3616u, items.Single(i => i.InstanceId == rings[0].InstanceId).Attributes.Enchantment);
            Check.Equal(0u, items.Single(i => i.InstanceId == rings[1].InstanceId).Attributes.Enchantment);
        }
    }

    private static async Task WorkshopStorage()
    {
        await using var db = await MySqlTestDatabase.CreateAsync();
        await using var lease = await MySqlLocalEntryTests.Activate(db);
        var store = new MySqlStateStore(lease);
        var account = await MySqlLocalEntryTests.Roster(store, Guid.NewGuid());
        var character = new LocalEntryTests.SyntheticTemplates().Get(0)! with { Gameplay = ReadyAccount().Selected!.Gameplay };
        using (var create = await store.PrepareCreateAsync(account, "CraftTest", character, 1, default))
        { create.Commit(); account = create.Proposed; }
        using (var select = await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single() }, false, default))
        { select.Commit(); account = select.Proposed; }
        var now = DateTimeOffset.UtcNow;
        var before = await store.ReadAssetsAsync(account, default);
        var ring = MakeEquip(100322784, 0, 9, LocalItemKind.Equipment, 21, 100).Template;
        var card = MakeStack(3616, 122, 1, 121, 176).Template with { MonsterCard = true };
        var seeded = LocalAssetMutations.PlanChange(account, before, [], [
            LocalGiftBoxRules.Grant(MakeStack(10313442, 65, 1).Template, 1, now),
            LocalGiftBoxRules.Grant(MakeStack(10312876, 121, 5, 121, 176).Template, 5, now),
            LocalGiftBoxRules.Grant(MakeStack(10332685, 66, 1).Template, 1, now),
            LocalGiftBoxRules.Grant(card, 1, now)], new(), preferQuickSlots: false);
        using (var write = await store.PrepareGameplayChangeAsync(account, before, account.Selected! with { Level = 110 }, seeded, default))
        { write.Commit(); account = write.ProposedAccount; before = write.ProposedAssets; }
        LocalItemAsset Item(uint id) => LocalItemRules.All(before).Single(i => i.Template.TemplateId == id);
        var design = Item(10313442);
        var craft = new LocalClient110RecipeCommand(1, design.Slot, 1, design,
            new(10313442, 1, [(10312876u, 5u)], ring, 1));
        var crafted = LocalClient110RecipeEnchantExecutor.PlanRecipe(account, before, craft, now).Assets;
        using (var write = await store.PrepareClient110WorkshopAsync(account, before, new(craft, crafted, now, null), default))
        { write.Commit(); account = write.ProposedAccount; before = write.ProposedAssets; }
        var target = Item(100322784);
        Check.True(target.InstanceId != Guid.Empty);
        Check.True(!LocalItemRules.All(before).Any(i => i.Template.TemplateId is 10312876 or 10313442));
        var use = new LocalClient110PortableEnchantCommand(2, Item(3616), target, Item(10332685),
            new(0, 3616, [0], ["[ring]"], [], [], HashA, HashB), new(100322784, HashA, "[ring]", 21, 100, 100, 4));
        var enchanted = LocalClient110RecipeEnchantExecutor.PlanEnchant(account, before, use, now).Assets;
        var plan = new LocalClient110WorkshopPlan(use, enchanted, now, null);
        using (await store.PrepareClient110WorkshopAsync(account, before, plan, default)) { }
        Check.True(LocalItemRules.SameAssets(before, await store.ReadAssetsAsync(account, default)));
        using (var write = await store.PrepareClient110WorkshopAsync(account, before, plan, default))
        { write.Commit(); account = write.ProposedAccount; }
        await db.Factory.ClearPoolAsync();
        before = await new MySqlStateStore(lease).ReadAssetsAsync(account, default);
        Check.Equal(target.InstanceId, Item(100322784).InstanceId);
        Check.Equal(3616u, Item(100322784).Attributes.Enchantment);
        Check.True(!LocalItemRules.All(before).Any(i => i.Template.TemplateId is 10332685 or 3616));
    }

    private static async Task PortableMythicStorage(string pvf, string profile)
    {
        const uint coat = 100050897, card = 3601, device = 10332685, bead = 2600295;
        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var items = new LocalPvfItemTemplates(provider);
        items.Prepare([coat, card, device, bead]);
        var mythology = new LocalOculusBossEquipmentCatalog(provider, items);
        mythology.Prepare();
        var template = mythology.WithMythology(items.Get(coat)!);
        var state = mythology.CreateMythology(template, _ => 0)!;
        var experts = new LocalExpertJobCatalog(provider);
        experts.Prepare();
        var equipment = new LocalEquipmentCraftCatalog(provider);
        var workshop = new LocalClient110WorkshopCatalog(provider, items, experts, equipment);
        var rule = workshop.ReadPortableEnchant(device, card, coat);
        Check.Equal(bead, rule.Enchant.BeadTemplateId);
        Check.Equal(7, rule.Equipment.Rarity);
        await using var f = await QuestCinematicTests.Fixture.CreateMySql();
        await f.Save(f.Account.Selected! with { Level = 110 });
        var now = DateTimeOffset.UtcNow;
        var seeded = LocalAssetMutations.PlanChange(f.Account, f.Assets, [], [
            new(template, 1, new(8123, template.MaximumDurability) { Mythology = state }, LocalMythologyRules.Raw(state)),
            LocalGiftBoxRules.Grant(items.Get(device)!, 1, now), LocalGiftBoxRules.Grant(items.Get(card)!, 1, now),
            LocalGiftBoxRules.Grant(items.Get(bead)!, 1, now)], new(), preferQuickSlots: false);
        using (var write = await f.AssetsStore.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, seeded, default))
        { write.Commit(); f.Account = write.ProposedAccount; f.Assets = write.ProposedAssets; }
        var before = f.Assets;
        LocalItemAsset Item(uint id) => before.Items.Single(x => x.Template.TemplateId == id);
        var target = Item(coat);
        var direct = LocalEquipmentCraftRules.Plan(f.Account, before,
            new(1, LocalEquipmentCraftMethod.Enchant, 0, target.Slot, coat, SourceSlot: Item(bead).Slot), equipment, items, 0);
        var expected = direct.Assets.Items.Single(x => x.InstanceId == target.InstanceId);
        Check.Equal(card, expected.Attributes.Enchantment);
        Check.Equal(state, expected.Attributes.Mythology);
        var request = new LocalClient110PortableEnchantCommand(2, Item(card), target, Item(device), rule.Enchant, rule.Equipment);
        var enchanted = LocalClient110RecipeEnchantExecutor.PlanEnchant(f.Account, before, request, now).Assets;
        var plan = new LocalClient110WorkshopPlan(request, enchanted, now, null);
        using (await f.AssetsStore.PrepareClient110WorkshopAsync(f.Account, before, plan, default)) { }
        Check.True(LocalItemRules.SameAssets(before, await (await f.ColdMySqlStoreAsync()).ReadAssetsAsync(f.Account, default)));
        using (var write = await f.AssetsStore.PrepareClient110WorkshopAsync(f.Account, before, plan, default))
        { write.Commit(); f.Account = write.ProposedAccount; f.Assets = write.ProposedAssets; }
        await f.Reconnect(Guid.NewGuid());
        var saved = await (await f.ColdMySqlStoreAsync()).ReadAssetsAsync(f.Account, default);
        Check.True(LocalItemRules.Same(expected, saved.Items.Single(x => x.InstanceId == target.InstanceId)));
        Check.True(LocalItemRules.Same(Item(bead), saved.Items.Single(x => x.Template.TemplateId == bead)));
        Check.False(saved.Items.Any(x => x.Template.TemplateId == card || x.Template.TemplateId == device));
        Check.Equal(before.Gold, saved.Gold);
    }

    private static Task PortableMythic(bool worn)
    {
        var now = DateTimeOffset.UtcNow;
        var coat = MakeEquip(100050897, 0, 9, LocalItemKind.Equipment, 14, 105, reinforce: 9);
        var state = new LocalMythologyState(HashB, 4, 2, 3, 4, 5);
        var mythic = coat with
        {
            Template = coat.Template with { MythologyHash = HashB, MythologyOptions = 4 },
            Attributes = coat.Attributes with { Mythology = state },
            Raw119 = coat.Raw119.SetItem(114, 2).SetItem(115, 3).SetItem(116, 4).SetItem(117, 5)
        };
        var target = worn ? mythic with { Location = 3, Slot = 14 } : coat;
        var account = worn ? ReadyAccount(target) : ReadyAccount();
        var device = MakeStack(10332685, 65, 2);
        var card = MakeStack(3601, 233, 2, 233, 288);
        card = card with { Template = card.Template with { MonsterCard = true },
            Attributes = card.Attributes with { EnchantUpgradeCount = 1 }, Raw119 = card.Raw119.SetItem(18, 1) };
        var before = MakeAssets(account, 100, target, device, card);
        var enchant = new LocalEquipmentEnchantDefinition(2600295, 3601, [0, 1], ["[coat]"], [], [], HashB, HashA);
        var equipment = new LocalEquipmentCraftEquipmentDefinition(100050897, HashA, "[coat]", 14, 105, 112, worn ? 7 : 4);
        var request = new LocalClient110PortableEnchantCommand(1, card, target, device, enchant, equipment);
        var after = LocalClient110RecipeEnchantExecutor.PlanEnchant(account, before, request, now).Assets;
        var proof = new LocalClient110WorkshopPlan(request, after, now, null);
        LocalClient110RecipeEnchantExecutor.ValidatePlan(account, before, proof);
        var changed = after.Items.Single(x => x.InstanceId == target.InstanceId);
        Check.True(LocalItemRules.Same(LocalEquipmentCraftRules.WithAttributes(target, target.Attributes with
            { Enchantment = 3601, EnchantUpgradeCount = 1 }), changed));
        Check.True(LocalItemRules.Same(device with { Count = 1 }, after.Items.Single(x => x.InstanceId == device.InstanceId)));
        Check.True(LocalItemRules.Same(card with { Count = 1 }, after.Items.Single(x => x.InstanceId == card.InstanceId)));
        Check.Equal(before.Gold, after.Gold);
        if (worn)
        {
            var tampered = LocalItemRules.WithItems(after, after.Items.Select(x => x.InstanceId == target.InstanceId
                ? x with { Raw119 = x.Raw119.SetItem(115, 7) } : x));
            Check.Throws<InvalidDataException>(() => LocalClient110RecipeEnchantExecutor.ValidatePlan(account, before,
                proof with { Assets = tampered }));
            Check.Throws<InvalidDataException>(() => LocalClient110RecipeEnchantExecutor.PlanEnchant(account, before,
                request with { Enchant = enchant with { TargetRarities = [4] } }, now));
        }
        else
        {
            void Reject(LocalItemAsset bad, LocalEquipmentCraftEquipmentDefinition definition)
                => Check.Throws<InvalidDataException>(() => LocalClient110RecipeEnchantExecutor.PlanEnchant(account,
                    MakeAssets(account, 100, bad, device, card), request with { Target = bad, Equipment = definition }, now));
            var rule = equipment with { Rarity = 7 };
            Reject(mythic, equipment);
            Reject(mythic, rule with { ResourceHash = HashB });
            Reject(mythic, rule with { TargetEquipmentSlot = 15 });
            Reject(mythic with { Raw119 = mythic.Raw119.SetItem(114, 9) }, rule);
            Reject(mythic with { Attributes = mythic.Attributes with { Locked = true } }, rule);
            Reject(mythic with { Template = mythic.Template with { MythologyHash = HashA } }, rule);
        }
        return Task.CompletedTask;
    }

    private static Task RecipeAndPortableEnchant()
    {
        var recipeBody = Convert.FromHexString("4100000000020000000000");
        Check.Equal(((ushort)65, (ushort)2), Client110RecipeEnchantPackets.ReadRecipe(recipeBody));
        Check.Throws<ProtocolException>(() => Client110RecipeEnchantPackets.ReadRecipe(recipeBody[..10]));
        recipeBody[4] = 1;
        Check.Throws<ProtocolException>(() => Client110RecipeEnchantPackets.ReadRecipe(recipeBody));
        var enchantBody = Convert.FromHexString("790000000900000042000000000000000000000000000000");
        Check.Equal(((ushort)121, (ushort)9, (ushort)66, (byte)0),
            Client110RecipeEnchantPackets.ReadPortableEnchant(enchantBody));
        Check.Equal("01000000", Convert.ToHexString(Client110RecipeEnchantPackets.PortableEnchantSucceeded()));
        Check.Equal("001300", Convert.ToHexString(Client110RecipeEnchantPackets.Rejected(19)));

        var account = ReadyAccount();
        var now = DateTimeOffset.UtcNow;
        var design = MakeStack(10313442, 65, 3);
        var first = MakeStack(10312876, 121, 7, 121, 176);
        var second = MakeStack(10312876, 122, 5, 121, 176);
        var device = MakeStack(10332685, 66, 2);
        var target = MakeEquip(100322784, 0, 9, LocalItemKind.Equipment, 21, 100, reinforce: 5);
        var cardBase = MakeStack(10001000, 123, 1, 121, 176);
        var card = cardBase with
        {
            Template = cardBase.Template with { MonsterCard = true },
            Attributes = cardBase.Attributes with { EnchantUpgradeCount = 1 },
            Raw119 = cardBase.Raw119.SetItem(18, 1)
        };
        var before = MakeAssets(account, 100, design, first, second, device, target, card);
        var definition = new LocalClient110RecipeDefinition(design.Template.TemplateId, 1,
            [(first.Template.TemplateId, 5)], target.Template, 1);
        var request = new LocalClient110RecipeCommand(17, design.Slot, 2, design, definition);
        var planned = LocalClient110RecipeEnchantExecutor.PlanRecipe(account, before, request, now);
        Check.Equal(3, planned.Debits.Length);
        Check.Equal(2u, LocalItemRules.All(planned.Assets).Single(row => row.InstanceId == second.InstanceId).Count);
        Check.Equal(1u, LocalItemRules.All(planned.Assets).Single(row => row.InstanceId == design.InstanceId).Count);
        Check.Equal(2, LocalItemRules.All(planned.Assets).Count(row => row.InstanceId == Guid.Empty
            && row.Template.TemplateId == target.Template.TemplateId));
        Check.Equal(before.Gold, planned.Assets.Gold);
        LocalAssetsRules.ValidateGameplayPlan(account, before, account.Selected!, planned.Assets);
        var locked = second with { Attributes = second.Attributes with { Locked = true } };
        var missing = MakeAssets(account, 100, design, first, locked, device, target, card);
        Check.Throws<InvalidDataException>(() => LocalClient110RecipeEnchantExecutor.PlanRecipe(account, missing, request, now));
        Check.Equal(3u, LocalItemRules.All(missing).Single(row => row.InstanceId == design.InstanceId).Count);
        Check.Equal(7u, LocalItemRules.All(missing).Single(row => row.InstanceId == first.InstanceId).Count);
        var full = MakeAssets(account, 100, [design, first, second,
            ..Enumerable.Range(9, LocalItemRules.BagLastSlot(target.Template, before) - 8).Select(slot => MakeEquip(100322784, 0, (ushort)slot, LocalItemKind.Equipment, 21, 100))]);
        Check.Throws<InvalidDataException>(() => LocalClient110RecipeEnchantExecutor.PlanRecipe(account, full, request, now));
        Check.Equal(3u, LocalItemRules.All(full).Single(row => row.InstanceId == design.InstanceId).Count);

        var enchant = new LocalEquipmentEnchantDefinition(0, card.Template.TemplateId, [0, 1], ["[ring]"], [], [], HashA, HashB);
        var targetRule = new LocalEquipmentCraftEquipmentDefinition(target.Template.TemplateId, HashA, "[ring]", 21, 100, 100, 4);
        var use = new LocalClient110PortableEnchantCommand(18, card, target, device, enchant, targetRule);
        var enchanted = LocalClient110RecipeEnchantExecutor.PlanEnchant(account, before, use, now).Assets;
        var persistencePlan = new LocalClient110WorkshopPlan(use, enchanted, now, null);
        LocalClient110RecipeEnchantExecutor.ValidatePlan(account, before, persistencePlan);
        Check.Throws<InvalidDataException>(() => LocalClient110RecipeEnchantExecutor.ValidatePlan(account, before,
            persistencePlan with { Assets = enchanted with { Gold = 101 } }));
        LocalAssetsRules.ValidateGameplayPlan(account, before, account.Selected!,
            LocalClient110RecipeEnchantExecutor.RestoreEnchantTarget(before, enchanted, persistencePlan));
        var resulting = LocalItemRules.All(enchanted);
        var changed = resulting.Single(row => row.InstanceId == target.InstanceId);
        Check.Equal((byte)5, changed.Attributes.Reinforcement);
        Check.Equal(card.Template.TemplateId, changed.Attributes.Enchantment);
        Check.Equal((byte)1, changed.Attributes.EnchantUpgradeCount);
        Check.Equal(card.Template.TemplateId, BinaryPrimitives.ReadUInt32LittleEndian(changed.Raw119.AsSpan(14, 4)));
        Check.Equal(1u, resulting.Single(row => row.InstanceId == device.InstanceId).Count);
        Check.True(!resulting.Any(row => row.InstanceId == card.InstanceId));
        Check.Throws<InvalidDataException>(() => LocalClient110RecipeEnchantExecutor.PlanEnchant(account, before,
            use with { Enchant = enchant with { EquipmentTypes = ["[weapon]"] } }, now));
        Check.Throws<InvalidDataException>(() => LocalClient110RecipeEnchantExecutor.PlanEnchant(account, before,
            use with { Device = device with { Count = 99 } }, now));
        Check.Equal(2u, LocalItemRules.All(before).Single(row => row.InstanceId == device.InstanceId).Count);
        Check.Equal(1u, LocalItemRules.All(before).Single(row => row.InstanceId == card.InstanceId).Count);
        return Task.CompletedTask;
    }



    private static LocalAccountSnapshot ReadyAccount(params LocalItemAsset[] worn)
    {
        var character = new LocalCharacter(
            Id: 1, StorageSlot: 0, Name: "Craft110", Job: 0, Level: 110, Created: 1,
            Revision: 1, Stats: new LocalCharacterStats(ImmutableDictionary<string, long>.Empty),
            Town: 39, Area: 0, X: 100, Y: 100, Direction: 0, State: 0,
            StoredResourceHash: HashA)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 1000 }
            },
            Worn = worn.ToImmutableArray()
        };
        return new LocalAccountSnapshot(
            LocalAccountSnapshot.LocalAccount, Guid.NewGuid(), 1, LocalEntryPhase.TownReady,
            ImmutableArray.Create(character), character);
    }

    private static LocalAssetsSnapshot MakeAssets(LocalAccountSnapshot account, long gold, params LocalItemAsset[] items)
        => LocalItemRules.WithItems(
            new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, account.Selected.Revision, [])
            {
                Gold = gold
            },
            items);

    private static LocalItemAsset MakeEquip(
        uint templateId,
        byte location,
        ushort slot,
        LocalItemKind kind,
        ushort wornSlot,
        byte minLevel,
        byte reinforce = 0,
        byte forge = 0,
        byte ampType = 0,
        ushort ampValue = 0,
        bool initialAmp = false)
    {
        var template = new LocalItemTemplate(
            templateId, kind, 9, 64, wornSlot, 1, 50, minLevel, ushort.MaxValue, HashA)
        {
            WornSlotIsNative = kind != LocalItemKind.Weapon,
            WeaponQualification = LocalWeaponQualification.None
        };
        var attrs = new LocalItemAttributes(12345, 50)
        {
            Reinforcement = reinforce,
            Forge = forge,
            AmplificationType = ampType,
            AmplificationValue = ampValue,
            InitialAmplification = initialAmp
        };
        var raw = new byte[119];
        raw[10] = reinforce;
        raw[0x57] = forge;
        raw[19] = attrs.VisibleAmplificationType;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20), attrs.VisibleAmplificationValue);
        return new LocalItemAsset(Guid.NewGuid(), template, 1, location, slot, attrs, raw.ToImmutableArray(), ImmutableArray<byte>.Empty);
    }

    private static LocalItemAsset MakeStack(
        uint templateId,
        ushort slot,
        uint count,
        ushort firstSlot = 65,
        ushort lastSlot = 120,
        long? fixedExpiry = null)
    {
        var template = new LocalItemTemplate(
            templateId, LocalItemKind.Stackable, firstSlot, lastSlot, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, HashA)
        {
            ResourceExpiration = fixedExpiry,
            PvfGiftItem = fixedExpiry is not null
        };
        var raw = new byte[119];
        if (fixedExpiry is { } exp)
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56), checked((int)exp));
        var attrs = new LocalItemAttributes(0, 0) { ExpiresAt = fixedExpiry };
        return new LocalItemAsset(Guid.NewGuid(), template, count, 0, slot, attrs, raw.ToImmutableArray(), ImmutableArray<byte>.Empty);
    }

    private sealed class SyntheticTemplates(Dictionary<uint, LocalItemTemplate> map) : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template) => map.GetValueOrDefault(template);
    }

    private sealed class SyntheticCatalog : ILocalEquipmentCraftCatalog
    {
        public Dictionary<uint, LocalEquipmentCraftEquipmentDefinition> Equipments { get; } = [];
        public Dictionary<uint, LocalEquipmentPortableDefinition> Portables { get; } = [];
        public Dictionary<uint, LocalEquipmentProtectionDefinition> Protections { get; } = [];
        public Dictionary<uint, LocalEquipmentTicketDefinition> Tickets { get; } = [];
        public Func<LocalEquipmentCraftEquipmentDefinition, byte, LocalEquipmentCraftMethod, LocalEquipmentCraftQuote>? UpgradeQuoter { get; set; }
        public Func<LocalEquipmentCraftEquipmentDefinition, byte, LocalEquipmentCraftMethod, LocalEquipmentCraftQuote>? SafeUpgradeQuoter { get; set; }
        public Func<LocalEquipmentCraftEquipmentDefinition, byte, LocalEquipmentCraftQuote>? ForgeQuoter { get; set; }
        public ImmutableDictionary<uint, uint> DestroyRewardMap { get; set; } = ImmutableDictionary<uint, uint>.Empty;
        public ushort InitialAmpVal { get; set; } = 8;

        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint template) => Equipments.GetValueOrDefault(template);
        public LocalEquipmentEnchantDefinition? FindEnchant(uint template) => null;
        public LocalEquipmentTicketDefinition? FindEquipmentTicket(uint template) => Tickets.GetValueOrDefault(template);
        public LocalEquipmentPortableDefinition? FindPortableDevice(uint template) => Portables.GetValueOrDefault(template);
        public LocalEquipmentProtectionDefinition? FindProtectionTicket(uint template) => Protections.GetValueOrDefault(template);
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment, byte currentLevel, LocalEquipmentCraftMethod method)
            => UpgradeQuoter!(equipment, currentLevel, method);
        public LocalEquipmentCraftQuote QuoteSafeUpgrade(LocalEquipmentCraftEquipmentDefinition equipment, byte currentLevel, LocalEquipmentCraftMethod method)
            => SafeUpgradeQuoter!(equipment, currentLevel, method);
        public ushort InitialAmplificationValue(LocalEquipmentCraftEquipmentDefinition equipment) => InitialAmpVal;
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment, byte currentLevel)
            => ForgeQuoter!(equipment, currentLevel);
        public void RequireAccess(LocalCharacter character, LocalEquipmentCraftCommand command) { }
        public ImmutableDictionary<uint, uint> DestructionRewards(LocalEquipmentCraftEquipmentDefinition equipment, int seed) => DestroyRewardMap;
        public ImmutableArray<ImmutableDictionary<uint, uint>> DestructionCapacityOptions(LocalEquipmentCraftEquipmentDefinition equipment)
            => DestroyRewardMap.IsEmpty ? [] : [DestroyRewardMap];
    }

    // ======================== Case 1: 105/110 碎装备表 + 100 级零回归 ========================

    private static Task Destruction105And110ZeroRegression()
    {
        const string disjointEtc = """
            [cube index]
            `[no element]` 3037 3037 3037 3037 3037 3037 3037 3037 3037 3037
            [cube creation const]
            10 1 1 1 1 2 1 2 2
            [additional result]
            0 0 0 0 1 3038 0 0 0
            [additional result expand]
            0 0 0 0 1 3039 0 0 0
            [additional result const]
            0 0 0 0 10 20 10 90 0 0 0
            [additional result expand const]
            0 0 0 0 50 10 90 0 0 0
            [exclude additional result expand]
            [event result]
            """;
        const string priceTbl = """
            [rate]
            200 100 100
            """;
        const string epicPiecesEtc = """
            [equipment piece drop info]
            [piece list]
            9999001 9999002
            [/piece list]
            [/equipment piece drop info]
            """;
        const string eq105Script = """
            [name]
            `胜负之役太刀`
            [grade]
            111
            [rarity]
            4
            [minimum level]
            105
            [price]
            199800
            [value]
            159840
            [equipment type]
            `[weapon]` 18
            """;
        const string eq110Script = """
            [name]
            `迷雾之境太刀`
            [grade]
            116
            [rarity]
            4
            [minimum level]
            110
            [price]
            220000
            [value]
            180000
            [equipment type]
            `[weapon]` 18
            """;

        var rules100 = LocalEquipmentCraftCatalog.ParseDestructionRules(disjointEtc, priceTbl, epicPiecesEtc, isClient110: false);
        var rules110 = LocalEquipmentCraftCatalog.ParseDestructionRules(disjointEtc, priceTbl, epicPiecesEtc, isClient110: true);
        var def105 = new LocalEquipmentCraftEquipmentDefinition(101001101u, HashA, "[weapon]", 12, 105, 111, 4);
        var def110 = new LocalEquipmentCraftEquipmentDefinition(101001199u, HashA, "[weapon]", 12, 110, 116, 4);

        // 100 级零回归：>100 级装备仍被拒绝
        Check.Throws<InvalidDataException>(() => rules100.Prepare(def105, eq105Script));
        // 110CN：105/110 级装备正常产出完整碎装备配方（无色 + 附加材料 + 灵魂）
        var prep105 = rules110.Prepare(def105, eq105Script);
        var prep110 = rules110.Prepare(def110, eq110Script);
        Check.True(prep105.CubeCount > 0, "105 epic must produce positive cube return on destruction");
        Check.True(prep110.CubeCount > 0, "110 epic must produce positive cube return on destruction");
        Check.True(prep105.CapacityOptions().Length == 1);
        Check.True(prep110.CapacityOptions().Length == 1);
        return Task.CompletedTask;
    }

    // ======================== Case 2: 固定过期策略 + 原厂等级上限 + 新便携器加成 ========================

    private static Task FixedExpiryAndPortableOriginalLevelCap()
    {
        bool priorDisable = LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            long expired2022 = new DateTimeOffset(2022, 6, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            var eq100 = MakeEquip(10001u, 0, 9, LocalItemKind.Weapon, 12, minLevel: 100, reinforce: 10, ampType: 1, ampValue: 10);
            var eq105 = MakeEquip(10002u, 0, 10, LocalItemKind.Weapon, 12, minLevel: 105, reinforce: 10, ampType: 1, ampValue: 10);
            var eq85 = MakeEquip(10003u, 0, 11, LocalItemKind.Weapon, 12, minLevel: 85, reinforce: 10);
            var eq105Plain = MakeEquip(10004u, 0, 12, LocalItemKind.Weapon, 12, minLevel: 105, reinforce: 12);

            var amp100 = MakeStack(20001u, 65, 2, fixedExpiry: expired2022); // 原厂 1..100 增幅器
            var amp110 = MakeStack(20002u, 66, 2, fixedExpiry: expired2022); // 原厂 1..110 增幅器
            var newReinf85 = MakeStack(10007838u, 67, 2, fixedExpiry: expired2022); // 成功之兆强化器 1..85 (+30%)
            var forge110 = MakeStack(20003u, 68, 2, fixedExpiry: expired2022); // 原厂 1..110 锻造器 (Mode=2)
            var protect110 = MakeStack(20004u, 122, 2, firstSlot: 121, lastSlot: 176, fixedExpiry: expired2022);
            var cubeMat = MakeStack(3037u, 121, 500, firstSlot: 121, lastSlot: 176);

            var account = ReadyAccount();
            var assets = MakeAssets(account, 5_000_000, eq100, eq105, eq85, eq105Plain, amp100, amp110, newReinf85, forge110, protect110, cubeMat);

            var templates = new SyntheticTemplates(LocalItemRules.All(assets).ToDictionary(r => r.Template.TemplateId, r => r.Template));
            var catalog = new SyntheticCatalog
            {
                DestroyRewardMap = ImmutableDictionary<uint, uint>.Empty.Add(3037u, 50u),
                UpgradeQuoter = (eq, lv, method) => new LocalEquipmentCraftQuote(
                    100_000, 3037u, 10, FailureWeight: 80_000, PenaltyType: lv >= 10 ? 3 : 1, PenaltyLoss: 0, ImmutableDictionary<uint, uint>.Empty)
                { ResourceHash = HashA },
                ForgeQuoter = (eq, lv) => new LocalEquipmentCraftQuote(
                    0, 3037u, 10, FailureWeight: 50_000, PenaltyType: 1, PenaltyLoss: 0, ImmutableDictionary<uint, uint>.Empty)
                { ResourceHash = HashA }
            };
            catalog.Equipments[10001u] = new(10001u, HashA, "[weapon]", 12, 100, 106, 4);
            catalog.Equipments[10002u] = new(10002u, HashA, "[weapon]", 12, 105, 111, 4);
            catalog.Equipments[10003u] = new(10003u, HashA, "[weapon]", 12, 85, 90, 4);
            catalog.Equipments[10004u] = new(10004u, HashA, "[weapon]", 12, 105, 111, 4);
            catalog.Portables[20001u] = new(20001u, LocalEquipmentCraftMethod.Amplify, 1, 100, HashA);
            catalog.Portables[20002u] = new(20002u, LocalEquipmentCraftMethod.Amplify, 1, 110, HashA);
            catalog.Portables[10007838u] = new(10007838u, LocalEquipmentCraftMethod.Reinforce, 1, 85, HashA) { MaximumUpgradeLevel = 14, RateBonusBasisPoints = 3000 };
            catalog.Portables[20003u] = new(20003u, LocalEquipmentCraftMethod.Forge, 1, 110, HashA) { MaximumUpgradeLevel = 8 };
            catalog.Protections[20004u] = new(20004u, LocalEquipmentCraftMethod.Reinforce, 0, 31, HashA);

            // 1) 100 级模式（DisableFixedExpirations=false）：过期增幅器严格被拒
            LocalFixedExpirationPolicy.DisableFixedExpirations = false;
            Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.Plan(
                account, assets,
                new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Amplify, 0, 9, 10001u, MaterialSlot: 65),
                catalog, templates, draw: 99_999));

            // 2) 110CN 模式（DisableFixedExpirations=true）：
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;

            // 2a) 严格保持原厂等级上限：1..100 增幅器对 105 装备被拒，对 100 装备成功！
            Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.Plan(
                account, assets,
                new LocalEquipmentCraftCommand(2, LocalEquipmentCraftMethod.Amplify, 0, 10, 10002u, MaterialSlot: 65),
                catalog, templates, draw: 99_999));
            var amp100Plan = LocalEquipmentCraftRules.Plan(
                account, assets,
                new LocalEquipmentCraftCommand(3, LocalEquipmentCraftMethod.Amplify, 0, 9, 10001u, MaterialSlot: 65),
                catalog, templates, draw: 99_999);
            Check.True(amp100Plan.Result.Succeeded && amp100Plan.Result.NewLevel == 11);

            // 2b) 1..110 增幅器（即使带 2022 过期日期）对 105 装备成功！
            var amp110Plan = LocalEquipmentCraftRules.Plan(
                account, assets,
                new LocalEquipmentCraftCommand(4, LocalEquipmentCraftMethod.Amplify, 0, 10, 10002u, MaterialSlot: 66),
                catalog, templates, draw: 99_999);
            Check.True(amp110Plan.Result.Succeeded && amp110Plan.Result.NewLevel == 11);

            // 2c) [new portable upgrade] 10007838 (+30% 相对成功率：基础成功 20000 -> 26000，FailureWeight 80000 -> 74000)
            // draw=75000 普通会失败，但成功之兆强化器应成功！且严格禁止用于 105 装备
            Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.Plan(
                account, assets,
                new LocalEquipmentCraftCommand(5, LocalEquipmentCraftMethod.Reinforce, 0, 12, 10004u, MaterialSlot: 67),
                catalog, templates, draw: 75_000));
            var boostedPlan = LocalEquipmentCraftRules.Plan(
                account, assets,
                new LocalEquipmentCraftCommand(6, LocalEquipmentCraftMethod.Reinforce, 0, 11, 10003u, MaterialSlot: 67),
                catalog, templates, draw: 75_000);
            Check.True(boostedPlan.Result.Succeeded && boostedPlan.Result.NewLevel == 11);

            // 2d) 1..110 便携锻造器走 C430 Mode=2 对 105 武器成功！
            var forgeMode2Plan = LocalEquipmentCraftRules.Plan(
                account, assets,
                new LocalEquipmentCraftCommand(7, LocalEquipmentCraftMethod.Forge, 0, 12, 10004u, MaterialSlot: 68, Mode: 2),
                catalog, templates, draw: 99_999);
            Check.True(forgeMode2Plan.Result.Succeeded && forgeMode2Plan.Result.NewLevel == 1);

            // 2e) 105 武器 +12->+13 失败触发带 2022 过期日期的强化保护券：不碎且归零，保护券被扣 1！
            var protPlan = LocalEquipmentCraftRules.Plan(
                account, assets,
                new LocalEquipmentCraftCommand(8, LocalEquipmentCraftMethod.Reinforce, 0, 12, 10004u, MaterialSlot: 121, ProtectionSlot: 122),
                catalog, templates, draw: 0);
            Check.True(!protPlan.Result.Succeeded);
            Check.Equal((byte)2, protPlan.Result.ResultCode); // 保护券触发不碎
            Check.Equal((byte)0, protPlan.Result.NewLevel);
            Check.Equal((short)122, protPlan.Result.ConsumedProtectionSlot);
            Check.Equal(1u, LocalItemRules.All(protPlan.Assets).Single(r => r.Slot == 122).Count);
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = priorDisable;
        }
        return Task.CompletedTask;
    }

    private enum ProtectionCase { Closed, OpaqueOnly, Fallback, Quick }

    private static Task ProtectionSource(ProtectionCase scenario)
    {
        const uint sacredId = 10007370, ordinaryId = 490705412;
        bool reinforce = scenario == ProtectionCase.Closed;
        var method = reinforce ? LocalEquipmentCraftMethod.Reinforce : LocalEquipmentCraftMethod.Amplify;
        var account = ReadyAccount();
        var weapon = MakeEquip(101001101, 0, 9, LocalItemKind.Weapon, 12, 105, reinforce: 12,
            ampType: reinforce ? (byte)0 : (byte)1, ampValue: reinforce ? (ushort)0 : (ushort)10);
        var material = MakeStack(reinforce ? 3037u : 3242u, 121, 20, 121, 176);
        var ordinary = MakeStack(ordinaryId, 122, 2, 121, 176);
        ushort slot = scenario switch { ProtectionCase.Quick => 3, ProtectionCase.OpaqueOnly => 123, _ => 153 };
        var ticket = MakeStack(reinforce ? 20004u : sacredId, slot, 2, 121, 176);
        if (scenario == ProtectionCase.OpaqueOnly) ticket = ticket with { Raw119 = ticket.Raw119.SetItem(41, 1) };
        bool hasOrdinary = scenario is ProtectionCase.Fallback or ProtectionCase.Quick;
        LocalItemAsset[] rows = hasOrdinary ? [weapon, material, ticket, ordinary] : [weapon, material, ticket];
        var before = MakeAssets(account, 1000, rows) with { BagExpansion = 0 };
        LocalAssetsRules.Validate(before, account);
        var templates = new SyntheticTemplates(new() { [3037] = MakeStack(3037, 121, 1, 121, 176).Template });
        var catalog = new SyntheticCatalog
        {
            DestroyRewardMap = ImmutableDictionary<uint, uint>.Empty.Add(3037, 1),
            UpgradeQuoter = (_, _, _) => new(100, material.Template.TemplateId, 10, 50_000, 3, 0,
                ImmutableDictionary<uint, uint>.Empty) { ResourceHash = HashA }
        };
        catalog.Equipments[101001101] = new(101001101, HashA, "[weapon]", 12, 105, 111, 4);
        catalog.Protections[ordinaryId] = new(ordinaryId, LocalEquipmentCraftMethod.Amplify, 0, 31, HashA);
        catalog.Protections[ticket.Template.TemplateId] = new(ticket.Template.TemplateId, method, 0, 31, HashA)
            { PreserveLevelOnFailure = !reinforce };
        var command = new LocalEquipmentCraftCommand(1, method, 0, 9, 101001101, MaterialSlot: 121);
        if (!hasOrdinary)
        {
            if (reinforce) command = command with { ProtectionSlot = (short)ticket.Slot };
            foreach (int draw in new[] { 0, 99_999 })
                Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.Plan(account, before, command, catalog, templates, draw));
            return Task.CompletedTask;
        }
        bool preserve = scenario == ProtectionCase.Quick;
        var spent = preserve ? ticket : ordinary;
        var untouched = preserve ? ordinary : ticket;
        foreach (short requested in new short[] { -1, 122 })
        {
            var request = command with { ProtectionSlot = requested };
            var plan = LocalEquipmentCraftRules.Plan(account, before, request, catalog, templates, 0);
            Check.Equal((short)spent.Slot, plan.Result.ConsumedProtectionSlot);
            Check.Equal(preserve ? (byte)12 : (byte)0, plan.Assets.Weapons.Single().Attributes!.Reinforcement);
            Check.True(LocalItemRules.Same(spent with { Count = 1 }, plan.Assets.Items.Single(x => x.InstanceId == spent.InstanceId)));
            Check.True(LocalItemRules.Same(untouched, plan.Assets.Items.Single(x => x.InstanceId == untouched.InstanceId)));
            LocalEquipmentCraftRules.ValidateTransition(account, before, account.Selected!, plan.Assets, catalog, templates);
            var success = LocalEquipmentCraftRules.Plan(account, before, request, catalog, templates, 99_999);
            Check.True(success.Result is { Succeeded: true, NewLevel: 13, ConsumedProtectionSlot: null });
            foreach (var row in new[] { ordinary, ticket })
                Check.True(LocalItemRules.Same(row, success.Assets.Items.Single(x => x.InstanceId == row.InstanceId)));
        }
        return Task.CompletedTask;
    }

    // ======================== Case 3: 110CN 安全强化 & 安全增幅端到端 ========================

    private static Task SafeReinforceAndAmplifyEndToEnd()
    {
        // 1) 验证原厂 amplifyupgrade.etc 拼写瑕疵闭合标签 ("[/safe upgr\t\tde]") 解析正确
        const string ampEtcWithTypo = """
            [safe upgrade item condition]
            [level]
            100
            [usable rarity]
            `unique` `legendary` `epic` `mythology`
            [/usable rarity]
            [/safe upgrade item condition]
            [safe upgrade]
            9 1 70000 5000 1 10327282 320 5084870 9 0 70000 5000 1 10327282 277 2937440
            [/safe upgr		de]
            [safe upgrade replace item]
            10327285
            """;
        var parsedSafe = LocalEquipmentCraftCatalog.ParseSafeUpgradeRules(ampEtcWithTypo, HashA);
        Check.True(parsedSafe is not null);
        var weapon105Def = new LocalEquipmentCraftEquipmentDefinition(101001101u, HashA, "[weapon]", 12, 105, 111, 4);
        var armor105Def = new LocalEquipmentCraftEquipmentDefinition(100051109u, HashA, "[coat]", 14, 105, 111, 4);
        var qW = parsedSafe!.Quote(weapon105Def, 9);
        var qA = parsedSafe.Quote(armor105Def, 9);
        Check.Equal(5084870L, qW.Gold);
        Check.Equal(10327282u, qW.MaterialId);
        Check.Equal(320u, qW.MaterialCount);
        Check.Equal(10327285u, qW.ReplaceMaterialId);
        Check.Equal(1, qW.PenaltyType);
        Check.Equal(2937440L, qA.Gold);
        Check.Equal(277u, qA.MaterialCount);

        // 2) 验证安全强化主材料 (10327281 炉岩核) + 替代材料 (10327284 浓缩炉岩核) 组合扣除，失败保级不碎不消耗保护券
        var eq105 = MakeEquip(101001101u, 0, 9, LocalItemKind.Weapon, 12, minLevel: 105, reinforce: 10);
        var beryl = MakeStack(10327281u, 121, 300, firstSlot: 121, lastSlot: 176);       // 基础炉岩核 x300
        var concBeryl = MakeStack(10327284u, 122, 250, firstSlot: 121, lastSlot: 176);   // 替代浓缩炉岩核 x250
        var protect = MakeStack(20004u, 123, 1, firstSlot: 121, lastSlot: 176);

        var account = ReadyAccount();
        var assets = MakeAssets(account, 5_000_000, eq105, beryl, concBeryl, protect);
        var templates = new SyntheticTemplates(LocalItemRules.All(assets).ToDictionary(r => r.Template.TemplateId, r => r.Template));
        var catalog = new SyntheticCatalog
        {
            SafeUpgradeQuoter = (eq, lv, method) => new LocalEquipmentCraftQuote(
                1_485_598, 10327281u, 491, FailureWeight: 90_000, PenaltyType: 1, PenaltyLoss: 0, ImmutableDictionary<uint, uint>.Empty)
            { ResourceHash = HashA, ReplaceMaterialId = 10327284u, SafeBonusStep = 2000 }
        };
        catalog.Equipments[101001101u] = weapon105Def;
        catalog.Protections[20004u] = new(20004u, LocalEquipmentCraftMethod.Reinforce, 0, 31, HashA);

        // UseReplaceMaterial=true（extraTail=1）：优先扣完 250 个浓缩炉岩核，再补扣 241 个炉岩核，共 491 个；draw=0 失败但不掉级不碎不扣保护券！
        var safeFail = LocalEquipmentCraftRules.Plan(
            account, assets,
            new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Reinforce, 0, 9, 101001101u, MaterialSlot: 122)
            { SafeUpgrade = true, UseReplaceMaterial = true },
            catalog, templates, draw: 0);
        Check.True(!safeFail.Result.Succeeded);
        Check.Equal((byte)1, safeFail.Result.ResultCode); // 保级失败
        Check.Equal((byte)10, safeFail.Result.NewLevel);  // 不掉级
        Check.True(safeFail.Result.ConsumedProtectionSlot is null);
        Check.Equal(5_000_000 - 1_485_598, safeFail.Assets.Gold);
        Check.True(LocalItemRules.All(safeFail.Assets).All(r => r.Slot != 122), "Concentrated beryl (250) must be fully consumed first");
        Check.Equal(59u, LocalItemRules.All(safeFail.Assets).Single(r => r.Slot == 121).Count); // 300 - 241 = 59
        Check.Equal(1u, LocalItemRules.All(safeFail.Assets).Single(r => r.Slot == 123).Count);  // 保护券原封不动

        // 成功路径：draw=95000 >= 90000 -> +11！
        var safeOk = LocalEquipmentCraftRules.Plan(
            account, assets,
            new LocalEquipmentCraftCommand(2, LocalEquipmentCraftMethod.Reinforce, 0, 9, 101001101u, MaterialSlot: 121)
            { SafeUpgrade = true, UseReplaceMaterial = false },
            catalog, templates, draw: 95_000);
        Check.True(safeOk.Result.Succeeded && safeOk.Result.NewLevel == 11);
        Check.True(LocalItemRules.All(safeOk.Assets).All(r => r.Slot != 121), "Base beryl (300) consumed first");
        Check.Equal(59u, LocalItemRules.All(safeOk.Assets).Single(r => r.Slot == 122).Count); // 250 - 191 = 59
        return Task.CompletedTask;
    }

    private static Task ClosedForgeSlot()
    {
        var account = ReadyAccount();
        var weapon = MakeEquip(101001101, 0, 9, LocalItemKind.Weapon, 12, 105);
        var material = MakeStack(3326, 153, 10, 121, 176);
        var before = MakeAssets(account, 0, weapon, material, MakeStack(3326, 121, 10, 121, 176)) with { BagExpansion = 0 };
        LocalAssetsRules.Validate(before, account);
        var templates = new SyntheticTemplates(new() { [3326] = material.Template });
        var catalog = new SyntheticCatalog
        {
            ForgeQuoter = (_, _) => new(0, 3326, 5, 0, 1, 0, ImmutableDictionary<uint, uint>.Empty) { ResourceHash = HashA }
        };
        catalog.Equipments[101001101] = new(101001101, HashA, "[weapon]", 12, 105, 111, 4);
        var command = new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Forge, 0, 9, 101001101, MaterialSlot: 153);
        var opened = before with { BagExpansion = 8 };
        var plan = LocalEquipmentCraftRules.Plan(account, opened, command, catalog, templates, 0);
        Check.True(LocalItemRules.Same(material with { Count = 5 }, plan.Assets.Items.Single(x => x.Slot == 153)));
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.Plan(account, before, command, catalog, templates, 0));
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.ValidateTransition(account, before,
            account.Selected!, plan.Assets with { BagExpansion = 0 }, catalog, templates));
        return Task.CompletedTask;
    }

    private static Task SafeMaterial(ushort slot, bool opaque = false)
    {
        var account = ReadyAccount();
        var weapon = MakeEquip(101001101, 0, 9, LocalItemKind.Weapon, 12, 105, reinforce: 10);
        var basic = MakeStack(10327281, 121, 300, 121, 176);
        var substitute = MakeStack(10327284, slot, 250, 121, 176);
        if (opaque) substitute = substitute with { Raw119 = substitute.Raw119.SetItem(41, 1) };
        var before = MakeAssets(account, 5_000_000, weapon, basic, substitute) with { BagExpansion = 0 };
        LocalAssetsRules.Validate(before, account);
        var templates = new SyntheticTemplates(new() { [10327281] = basic.Template, [10327284] = substitute.Template });
        var catalog = new SyntheticCatalog
        {
            SafeUpgradeQuoter = (_, _, _) => new(1_485_598, 10327281, 491, 90_000, 1, 0, ImmutableDictionary<uint, uint>.Empty)
                { ResourceHash = HashA, ReplaceMaterialId = 10327284 }
        };
        catalog.Equipments[101001101] = new(101001101, HashA, "[weapon]", 12, 105, 111, 4);
        bool usable = slot == 122 && !opaque;
        var command = new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Reinforce, 0, 9, 101001101,
            MaterialSlot: usable ? (short)122 : (short)121) { SafeUpgrade = true, UseReplaceMaterial = usable };
        if (!usable)
        {
            // The selected base stack is valid but cannot cover the full cost by itself.
            Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.Plan(account, before, command, catalog, templates, 0));
            return Task.CompletedTask;
        }
        var plan = LocalEquipmentCraftRules.Plan(account, before, command, catalog, templates, 0);
        Check.True(plan.Result is { Succeeded: false, MaterialSlot: 122, MaterialId: 10327284, MaterialRemaining: 0 });
        Check.True(LocalItemRules.Same(basic with { Count = 59 }, plan.Assets.Items.Single()));
        var receipt = plan.Assets.Receipts.Values.Single();
        Check.Equal(10327281u, System.Text.Json.JsonSerializer.Deserialize<LocalEquipmentCraftInput>(receipt.Input)!.Quote.MaterialId);
        Check.Equal(10327284u, System.Text.Json.JsonSerializer.Deserialize<LocalEquipmentCraftResult>(receipt.Result)!.MaterialId);
        LocalEquipmentCraftRules.ValidateTransition(account, before, account.Selected!, plan.Assets, catalog, templates);
        return Task.CompletedTask;
    }

    private static Task OpenMaterials()
    {
        var account = ReadyAccount();
        var weapon = MakeEquip(101001101, 0, 9, LocalItemKind.Weapon, 12, 105);
        var catalog = new SyntheticCatalog
        {
            UpgradeQuoter = (_, _, _) => new(100, 3037, 10, 0, 1, 0, ImmutableDictionary<uint, uint>.Empty) { ResourceHash = HashA }
        };
        catalog.Equipments[101001101] = new(101001101, HashA, "[weapon]", 12, 105, 111, 4);
        foreach (ushort slot in new ushort[] { 3, 152, 367 })
        {
            var cubes = MakeStack(3037, slot, 12, 121, 176);
            var before = MakeAssets(account, 1000, weapon, cubes) with { BagExpansion = 0 };
            LocalAssetsRules.Validate(before, account);
            var templates = new SyntheticTemplates(new() { [3037] = cubes.Template });
            var command = new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Reinforce, 0, 9, 101001101);
            var plan = LocalEquipmentCraftRules.Plan(account, before, command, catalog, templates, 0);
            Check.True(plan.Result is { Succeeded: true, NewLevel: 1, MaterialId: 3037, MaterialRemaining: 2 });
            Check.Equal((short)slot, plan.Result.MaterialSlot);
            Check.Equal(900L, plan.Assets.Gold);
            Check.True(LocalItemRules.Same(cubes with { Count = 2 }, plan.Assets.Items.Single()));
            LocalEquipmentCraftRules.ValidateTransition(account, before, account.Selected!, plan.Assets, catalog, templates);
        }
        return Task.CompletedTask;
    }

    // ======================== Case 4: C204 异界气息净化书与清除卷轴 ========================

    private static Task PurifyAndClearScrollC204Flow()
    {
        // 1) 协议编解码与 Codec 12B 零填充裁剪
        byte[] c204Raw = new PacketWriter(16).U16(9).U32(101001101u).U16(65).U32(1183u).Raw(new byte[4]).Bytes();
        var req = Client110FestivalItemsPackets.ReadPurify110(c204Raw);
        Check.Equal((short)9, req.TargetSlot);
        Check.Equal(101001101u, req.TargetItemId);
        Check.Equal((short)65, req.MaterialSlot);
        Check.Equal(1183u, req.MaterialItemId);

        byte[] ack204 = Client110FestivalItemsPackets.PurifyAccepted110(65, 9, 9, 2, 12);
        Check.Equal(Client110FestivalItemsPackets.PurifyAcceptedBytes, ack204.Length);
        Check.Equal((byte)1, ack204[0]);
        Check.Equal((ushort)65, BinaryPrimitives.ReadUInt16LittleEndian(ack204.AsSpan(1)));
        Check.Equal(9u, BinaryPrimitives.ReadUInt32LittleEndian(ack204.AsSpan(3)));
        Check.Equal((ushort)9, BinaryPrimitives.ReadUInt16LittleEndian(ack204.AsSpan(7)));
        Check.Equal((byte)2, ack204[9]);
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(ack204.AsSpan(10)));

        // 2) 未净化红字装备 (0x83, hidden val=15) 经 1183 净化书 -> 净化为 3 (异次元体力), val=15, InitialAmplification=false
        var polluted = MakeEquip(101001101u, 0, 9, LocalItemKind.Weapon, 12, minLevel: 105, ampType: 0x83, ampValue: 15, initialAmp: true);
        var pollutedZero = MakeEquip(101001102u, 0, 10, LocalItemKind.Weapon, 12, minLevel: 105, ampType: 0x80, ampValue: 0, initialAmp: false);
        var purifyBook = MakeStack(1183u, 65, 2);
        var clearScroll = MakeStack(10314585u, 66, 2);

        var account = ReadyAccount();
        var assets = MakeAssets(account, 0, polluted, pollutedZero, purifyBook, clearScroll);
        var templates = new SyntheticTemplates(LocalItemRules.All(assets).ToDictionary(r => r.Template.TemplateId, r => r.Template));
        var catalog = new SyntheticCatalog { InitialAmpVal = 9 };
        catalog.Equipments[101001101u] = new(101001101u, HashA, "[weapon]", 12, 105, 111, 4);
        catalog.Equipments[101001102u] = new(101001102u, HashA, "[weapon]", 12, 105, 111, 4);
        catalog.Tickets[1183u] = new(1183u, LocalEquipmentTicketKind.Purify, 0, ImmutableArray<(int, int)>.Empty, HashA)
        {
            BookAction = -1,
            BookMinimumLevel = 55,
            BookTypeWeights = ImmutableArray.Create((1, 2500), (2, 2500), (3, 2500), (4, 2500))
        };
        catalog.Tickets[10314585u] = new(10314585u, LocalEquipmentTicketKind.PurifyClear, 0, ImmutableArray<(int, int)>.Empty, HashA)
        {
            BookAction = -1,
            BookMinimumLevel = 55
        };

        var purifyPlan = LocalEquipmentCraftRules.Plan(
            account, assets,
            new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Ticket, 0, 9, 101001101u, MaterialSlot: 65),
            catalog, templates, draw: 0, rewardSeed: 7);
        var afterPurify = LocalItemRules.All(purifyPlan.Assets).Single(r => r.Slot == 9);
        Check.Equal((byte)3, afterPurify.Attributes.AmplificationType);
        Check.Equal((ushort)15, afterPurify.Attributes.AmplificationValue);
        Check.True(!afterPurify.Attributes.InitialAmplification);
        Check.Equal((ushort)15, purifyPlan.Result.AmplificationValue);
        Check.Equal((byte)3, afterPurify.Raw119[19]);

        // 0x80 无隐藏值 -> 按权重抽取 1..4 并填入 InitialAmplificationValue (9)
        var purifyZeroPlan = LocalEquipmentCraftRules.Plan(
            account, assets,
            new LocalEquipmentCraftCommand(2, LocalEquipmentCraftMethod.Ticket, 0, 10, 101001102u, MaterialSlot: 65),
            catalog, templates, draw: 0, rewardSeed: 3000);
        var afterZero = LocalItemRules.All(purifyZeroPlan.Assets).Single(r => r.Slot == 10);
        Check.True(afterZero.Attributes.AmplificationType is >= 1 and <= 4);
        Check.Equal((ushort)9, afterZero.Attributes.AmplificationValue);

        // 3) 清除卷轴：对已净化红字装备执行清除 -> Reinforcement=0, AmplificationType=0, AmplificationValue=0
        var clearPlan = LocalEquipmentCraftRules.Plan(
            account, purifyPlan.Assets with { Revision = account.Selected!.Revision, Receipts = ImmutableDictionary<string, LocalRewardReceipt>.Empty },
            new LocalEquipmentCraftCommand(3, LocalEquipmentCraftMethod.Ticket, 0, 9, 101001101u, MaterialSlot: 66),
            catalog, templates, draw: 0);
        var afterClear = LocalItemRules.All(clearPlan.Assets).Single(r => r.Slot == 9);
        Check.Equal((byte)0, afterClear.Attributes.AmplificationType);
        Check.Equal((ushort)0, afterClear.Attributes.AmplificationValue);
        Check.Equal((byte)0, afterClear.Attributes.Reinforcement);
        Check.Equal((ushort)0, clearPlan.Result.AmplificationValue);
        return Task.CompletedTask;
    }

    // ======================== Case 5: 祝福随机强化券 & 祝福随机锻造券 ========================

    private static Task BlessingRandomTicketsAndC430Mode2()
    {
        var weapon = MakeEquip(10001u, 0, 9, LocalItemKind.Weapon, 12, minLevel: 105, reinforce: 0, forge: 0);
        var coat = MakeEquip(10002u, 0, 10, LocalItemKind.Equipment, 14, minLevel: 105, reinforce: 0);
        var blessReinf = MakeStack(2681908u, 65, 2);
        var blessForge = MakeStack(2683049u, 66, 2);

        var account = ReadyAccount();
        var assets = MakeAssets(account, 0, weapon, coat, blessReinf, blessForge);
        var templates = new SyntheticTemplates(LocalItemRules.All(assets).ToDictionary(r => r.Template.TemplateId, r => r.Template));
        var catalog = new SyntheticCatalog();
        catalog.Equipments[10001u] = new(10001u, HashA, "[weapon]", 12, 105, 111, 3);
        catalog.Equipments[10002u] = new(10002u, HashA, "[coat]", 14, 105, 111, 3);
        catalog.Tickets[2681908u] = new(2681908u, LocalEquipmentTicketKind.Reinforce, 0,
            ImmutableArray.Create((6, 50000), (10, 50000)), HashA)
        { TargetSlotGroup = 1, TargetRarities = [0, 1, 2, 3, 5, 6] };
        catalog.Tickets[2683049u] = new(2683049u, LocalEquipmentTicketKind.Forge, 0,
            ImmutableArray.Create((3, 80000), (6, 20000)), HashA)
        { TargetSlotGroup = 1, TargetRarities = [0, 1, 2, 3, 5, 6] };

        // 武器祝福强化券不能用于防具
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.Plan(
            account, assets,
            new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Ticket, 0, 10, 10002u, MaterialSlot: 65),
            catalog, templates, draw: 60_000));

        // 武器祝福强化券抽取 +10
        var reinfPlan = LocalEquipmentCraftRules.Plan(
            account, assets,
            new LocalEquipmentCraftCommand(2, LocalEquipmentCraftMethod.Ticket, 0, 9, 10001u, MaterialSlot: 65),
            catalog, templates, draw: 60_000);
        Check.True(reinfPlan.Result.Succeeded && reinfPlan.Result.NewLevel == 10);

        // 武器祝福锻造券走 Mode=2 抽取 +6
        var forgePlan = LocalEquipmentCraftRules.Plan(
            account, assets,
            new LocalEquipmentCraftCommand(3, LocalEquipmentCraftMethod.Forge, 0, 9, 10001u, MaterialSlot: 66, Mode: 2),
            catalog, templates, draw: 90_000);
        Check.True(forgePlan.Result.Succeeded && forgePlan.Result.NewLevel == 6);
        byte[] ack430 = Client110FestivalItemsPackets.ForgedRandomTicket(0, 9, 66, 1, 0, 6, true);
        Check.Equal(13, ack430.Length);
        Check.Equal((byte)6, ack430[9]);

        // 110CN 固定锻造券(+7 装备锻造券 10008749)发送 Mode=0：未开 AllowClient110ForgeModes 时保持 100CN 拒绝，开启后放行并直达 +7
        var fixedForge7 = MakeStack(10008749u, 67, 2);
        var singleRandomForge6 = MakeStack(2683788u, 68, 2);
        var portableForge = MakeStack(490011807u, 69, 2);
        var extraAssets = MakeAssets(account, 0, weapon, fixedForge7, singleRandomForge6, portableForge);
        var extraTemplates = new SyntheticTemplates(LocalItemRules.All(extraAssets).ToDictionary(r => r.Template.TemplateId, r => r.Template));
        catalog.Tickets[10008749u] = new(10008749u, LocalEquipmentTicketKind.Forge, 7, ImmutableArray<(int, int)>.Empty, HashA);
        catalog.Tickets[2683788u] = new(2683788u, LocalEquipmentTicketKind.Forge, 6, ImmutableArray<(int, int)>.Empty, HashA)
        { TargetSlotGroup = 1, TargetRarities = [0, 1, 2, 3, 5, 6] };
        catalog.Portables[490011807u] = new(490011807u, LocalEquipmentCraftMethod.Forge, 1, 110, HashA)
        { MinimumUpgradeLevel = 0, MaximumUpgradeLevel = 8 };
        catalog.ForgeQuoter = (_, _) => new(0, 10002496u, 10, 50_000, 1, 0, ImmutableDictionary<uint, uint>.Empty) { ResourceHash = HashA };

        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.Plan(
            account, extraAssets,
            new LocalEquipmentCraftCommand(4, LocalEquipmentCraftMethod.Forge, 0, 9, 10001u, MaterialSlot: 67, Mode: 0),
            catalog, extraTemplates, draw: 0));

        var fixedForge7Plan = LocalEquipmentCraftRules.Plan(
            account, extraAssets,
            new LocalEquipmentCraftCommand(5, LocalEquipmentCraftMethod.Forge, 0, 9, 10001u, MaterialSlot: 67, Mode: 0)
            { AllowClient110ForgeModes = true },
            catalog, extraTemplates, draw: 0);
        Check.True(fixedForge7Plan.Result.Succeeded && fixedForge7Plan.Result.PreviousLevel == 0 && fixedForge7Plan.Result.NewLevel == 7);
        LocalEquipmentCraftRules.ValidateTransition(account, extraAssets, account.Selected!, fixedForge7Plan.Assets, catalog, extraTemplates);
        byte[] ackFixed7 = Client110FestivalItemsPackets.ForgedRandomTicket(0, 9, 67, 1, 0, 7, true);
        Check.Equal(13, ackFixed7.Length);
        Check.Equal((byte)7, ackFixed7[9]);

        // 110CN 单条 [enchant random] 锻造券(2683788 +6锻造券)发送 Mode=2 且 RandomValues 为空
        var singleRandomPlan = LocalEquipmentCraftRules.Plan(
            account, extraAssets,
            new LocalEquipmentCraftCommand(6, LocalEquipmentCraftMethod.Forge, 0, 9, 10001u, MaterialSlot: 68, Mode: 2)
            { AllowClient110ForgeModes = true },
            catalog, extraTemplates, draw: 0);
        Check.True(singleRandomPlan.Result.Succeeded && singleRandomPlan.Result.NewLevel == 6);
        LocalEquipmentCraftRules.ValidateTransition(account, extraAssets, account.Selected!, singleRandomPlan.Assets, catalog, extraTemplates);

        // 110CN 便携式锻造炉兼容 Mode=1 与 Mode=2
        foreach (byte mode in new byte[] { 1, 2 })
        {
            var portablePlan = LocalEquipmentCraftRules.Plan(
                account, extraAssets,
                new LocalEquipmentCraftCommand(7, LocalEquipmentCraftMethod.Forge, 0, 9, 10001u, MaterialSlot: 69, Mode: mode)
                { AllowClient110ForgeModes = true },
                catalog, extraTemplates, draw: 99_999);
            Check.True(portablePlan.Result.Succeeded && portablePlan.Result.NewLevel == 1);
            LocalEquipmentCraftRules.ValidateTransition(account, extraAssets, account.Selected!, portablePlan.Assets, catalog, extraTemplates);
        }
        return Task.CompletedTask;
    }

    // ======================== Case 6: 穿戴栏增幅书 / 穿戴栏继承 / 110CN 强化 NPC 标签 ========================

    private static Task WornBookWornInheritanceAndNpcRoles()
    {
        // 1) 验证穿戴栏 (Location==3) 装备用黄金增幅书成功
        var wornCoat = MakeEquip(100051109u, 3, 14, LocalItemKind.Equipment, 14, minLevel: 105);
        var bagCoat105 = MakeEquip(100051110u, 0, 9, LocalItemKind.Equipment, 14, minLevel: 105);
        var book = MakeStack(2601001u, 65, 2);
        var inheritMat = MakeStack(3037u, 121, 100, firstSlot: 121, lastSlot: 176);

        var account = ReadyAccount(wornCoat);
        var assets = MakeAssets(account, 0, wornCoat, bagCoat105, book, inheritMat);
        var templates = new SyntheticTemplates(LocalItemRules.All(assets).ToDictionary(r => r.Template.TemplateId, r => r.Template));
        var catalog = new SyntheticCatalog();
        catalog.Equipments[100051109u] = new(100051109u, HashA, "[coat]", 14, 105, 111, 4) { InheritanceCategory = "[coat]" };
        catalog.Equipments[100051110u] = new(100051110u, HashA, "[coat]", 14, 105, 111, 4) { InheritanceCategory = "[coat]" };
        catalog.Tickets[2601001u] = new(2601001u, LocalEquipmentTicketKind.Book, 0, ImmutableArray.Create((10, 100000)), HashA)
        { BookAction = 2, BookOption = 5, BookMinimumLevel = 55 };

        var bookPlan = LocalEquipmentCraftRules.Plan(
            account, assets,
            new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Ticket, 3, 14, 100051109u, MaterialSlot: 65, Selection: 2)
            { BookAction = 2 },
            catalog, templates, draw: 0);
        var wornAfter = LocalItemRules.All(bookPlan.Assets).Single(r => r.Location == 3 && r.Slot == 14);
        Check.Equal((byte)10, wornAfter.Attributes.Reinforcement);
        Check.Equal((byte)2, wornAfter.Attributes.AmplificationType);
        Check.Equal(catalog.InitialAmpVal, wornAfter.Attributes.AmplificationValue);
        Check.Equal(catalog.InitialAmpVal, bookPlan.Result.AmplificationValue);
        byte[] ack205 = Client110FestivalItemsPackets.AmplifyBookAccepted110(
            2, 65, 1, 14, 2, 10, extraValue: 3, amplifyValue: wornAfter.Attributes.AmplificationValue);
        Check.Bytes(new byte[] { 3, 0, 0, 0, 14, 0 }, ack205.AsSpan(8, 6).ToArray());
        Check.Equal(catalog.InitialAmpVal, BinaryPrimitives.ReadUInt16LittleEndian(ack205.AsSpan(15, 2)));
        // 存量历史红字装备（AmplificationType=3 但 AmplificationValue=0）经 LocalAssetsModule 投影自动补正非零值
        var legacyZeroAmp = LocalEquipmentCraftRules.WithAttributes(wornCoat, wornCoat.Attributes with { Reinforcement = 12, AmplificationType = 3, AmplificationValue = 0 });
        Check.True(LocalAssetsModule.ItemView(legacyZeroAmp).AmplificationValue > 0, "Legacy amplified item wire projection must carry nonzero AmplificationValue");
        Check.True(LocalAssetsModule.EquipmentView(legacyZeroAmp).AmplificationValue > 0, "Legacy amplified worn equipment wire projection must carry nonzero AmplificationValue");

        // 2) 验证穿戴栏 (SourceList==3) 装备继承到背包 105 装备通过 ValidateTransition，不再硬编码 Location==0
        var inhCatalog = new InheritanceSyntheticCatalog(catalog);
        var inhSourceAssets = bookPlan.Assets with { Revision = account.Selected!.Revision, Gold = 500_000, Receipts = ImmutableDictionary<string, LocalRewardReceipt>.Empty };
        var updatedHero = account.Selected! with { Worn = [wornAfter] };
        var inhAccount = account with { Selected = updatedHero, Characters = [updatedHero] };
        var inhCmd = new LocalEquipmentCraftCommand(
            2, LocalEquipmentCraftMethod.Inheritance, List: 0, Slot: 9, TemplateId: 100051110u,
            SourceList: 3, SourceSlot: 14)
        { MaterialTemplateId = 100051109u };
        var inhPlan = LocalEquipmentCraftRules.Plan(inhAccount, inhSourceAssets, inhCmd, inhCatalog, templates, draw: 0);
        var touched = LocalEquipmentCraftRules.ValidateTransition(inhAccount, inhSourceAssets, inhAccount.Selected!, inhPlan.Assets, inhCatalog, templates);
        Check.True(touched.Contains(wornAfter.InstanceId), "ValidateTransition must locate worn source by SourceList=3");
        Check.True(touched.Contains(bagCoat105.InstanceId));
        return Task.CompletedTask;
    }

    private sealed class InheritanceSyntheticCatalog(SyntheticCatalog inner) : ILocalEquipmentCraftCatalog
    {
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint template) => inner.FindEquipment(template);
        public LocalEquipmentEnchantDefinition? FindEnchant(uint template) => null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition e, byte l, LocalEquipmentCraftMethod m) => inner.QuoteUpgrade(e, l, m);
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition e, byte l) => inner.QuoteForge(e, l);
        public void RequireAccess(LocalCharacter c, LocalEquipmentCraftCommand cmd) { }
        public LocalEquipmentCraftQuote QuoteInheritance(LocalEquipmentCraftEquipmentDefinition source, LocalEquipmentCraftEquipmentDefinition target)
            => new(25_000, 3037u, 50, 0, 1, 0, ImmutableDictionary<uint, uint>.Empty) { ResourceHash = HashB };
    }
}
