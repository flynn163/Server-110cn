using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class TradedBeadTests
{
    private static readonly string Hash = new('A', 64);

    private sealed class Policy(LocalItemTemplate template) : ILocalPlayerMailPolicy
    {
        public long GoldCarryLimit(byte level) => 10000000;
        public long ItemWeight(uint id) => 1;
        public LocalItemTemplate? TradeTemplate(uint id) => id == template.TemplateId ? template : null;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id) => id == template.TemplateId
            ? new(id, Hash, LocalMailAttachmentRule.TradeLimit, true) { TradeEnchantLevels = [0, 1, 2] } : null;
    }

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Traded bead equipment enchant preserves received identity level deadline and exhausted trade count", Equipment);
        yield return ("Traded bead pet enchant preserves received identity level deadline and exhausted trade count", Pet);
        yield return ("Traded bead use rejects corrupt trade policy state locked expired and mismatched core", Invalid);
        yield return ("110CN B78 craft equipment rejects a traded bead in an unopened slot", () => ClosedSlot(pet: false));
        yield return ("110CN B78 craft pet rejects a traded bead in an unopened slot", () => ClosedSlot(pet: true));
        yield return ("110CN B78 craft equipment and pet consume traded beads in open bag and quick slots", OpenSlots);
    }

    public static IEnumerable<(string, Func<Task>)> MySqlCases()
    {
        yield return ("Traded bead persisted MySQL enchant rollback consumption and cold reconnect retain finite trade state", Stored);
    }

    private static async Task Stored()
    {
        await using var f = await QuestCinematicTests.Fixture.CreateMySql();
        var templates = new EquipmentCraftTests.Templates();
        var template = templates.Get(EquipmentCraftTests.Bead)! with
        {
            PvfGiftItem = true, RelativeLifetimeSeconds = 3600, AccountAfterFirstTrade = true,
            TradePolicy = new(1, true, Hash)
        };
        var seeded = LocalAssetMutations.PlanChange(f.Account, f.Assets, [],
            [new(templates.Get(EquipmentCraftTests.Weapon)!, 1, new(123456, 45)),
                LocalGiftBoxRules.Grant(template, 3, DateTimeOffset.UtcNow)], new());
        using (var write = await f.AssetsStore.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, seeded, default))
        { write.Commit(); f.Account = write.ProposedAccount; f.Assets = write.ProposedAssets; }
        // Seed an already received instance only in this fixture's fresh, isolated database.
        // The rule tests above obtain the same state from the bilateral trade planner.
        await f.ExecuteMySqlAsync("UPDATE local_item_assets SET attributes_json=JSON_SET(CONVERT(attributes_json USING utf8mb4),'$.TradeState.Completed',1)");
        await f.Reconnect(Guid.NewGuid());
        var bead = f.Assets.Items.Single();
        Check.Equal(1, bead.Attributes.TradeState!.Completed);
        var catalog = new EquipmentCraftTests.Catalog();
        var before = f.Assets;
        var command = Command(bead);
        var plan = LocalEquipmentCraftRules.Plan(f.Account, before, command, catalog, templates, 0);
        using (await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account, before, plan.Assets, catalog, templates, default)) { }
        Check.True(LocalItemRules.SameAssets(before, await f.AssetsStore.ReadAssetsAsync(f.Account, default)));
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_traded_bead BEFORE UPDATE ON local_weapon_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='bead rollback'");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async () =>
            {
                using var write = await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account, before, plan.Assets, catalog, templates, default);
                write.Commit();
            });
        }
        finally { await f.ExecuteMySqlAsync("DROP TRIGGER reject_traded_bead"); }
        Check.True(LocalItemRules.SameAssets(before, await f.AssetsStore.ReadAssetsAsync(f.Account, default)));
        using (var write = await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account, before, plan.Assets, catalog, templates, default))
        { write.Commit(); f.Account = write.ProposedAccount; f.Assets = write.ProposedAssets; }
        Check.True(LocalItemRules.Same(bead with { Count = 2 }, f.Assets.Items.Single()));
        await f.Reconnect(Guid.NewGuid());
        var cold = await f.ColdMySqlStoreAsync();
        var restored = await cold.ReadAssetsAsync(f.Account, default);
        Check.True(LocalItemRules.Same(bead with { Count = 2 }, restored.Items.Single()));
        Check.Equal(EquipmentCraftTests.Card, LocalItemRules.All(restored).Single(x => x.Template.Kind == LocalItemKind.Weapon).Attributes.Enchantment);
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalItemAsset Bead, Policy Policy) Receive()
    {
        var time = DateTimeOffset.UtcNow;
        var templates = new EquipmentCraftTests.Templates();
        var template = templates.Get(EquipmentCraftTests.Bead)! with
        {
            PvfGiftItem = true, RelativeLifetimeSeconds = 3600, AccountAfterFirstTrade = true,
            TradePolicy = new(1, true, Hash)
        };
        var grant = LocalGiftBoxRules.Grant(template, 3, time);
        var source = new LocalItemAsset(Guid.NewGuid(), template, 3, 0, 65,
            grant.Attributes with { EnchantUpgradeCount = 2 }, grant.Raw119.SetItem(18, 2), []);
        var targetTemplate = templates.Get(EquipmentCraftTests.Weapon)!;
        var targetRaw = new byte[119];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(targetRaw.AsSpan(11), 45);
        var target = new LocalItemAsset(Guid.NewGuid(), targetTemplate, 1, 0, 9,
            new(123456, 45), targetRaw.ToImmutableArray(), []);
        var sender = LocalPlayerTradeTests.Participant(1, "cloud:1", 0, source);
        var receiver = LocalPlayerTradeTests.Participant(2, "cloud:2", 10000, target);
        var character = receiver.Account.Selected! with { Level = 110, Gameplay = LocalGameplayProfile.Empty with
        {
            Initialized = true, Progression = LocalProgressionState.Empty with { Hp = 1000 }
        } };
        receiver = receiver with { Account = receiver.Account with { Selected = character, Characters = [character] } };
        var policy = new Policy(template);
        var proof = new LocalPlayerTradeProof(Guid.NewGuid(), [new(3, source, 3)], [], 0, 0, time.ToUnixTimeSeconds());
        var transfer = LocalPlayerTradeRules.Plan(sender, receiver, proof, policy);
        proof.Validate(transfer, policy);
        character = transfer.RecipientNext.Character;
        var account = receiver.Account with { Selected = character, Characters = [character] };
        var assets = transfer.RecipientNext.Assets!;
        var received = assets.Items.Single(x => x.Template.TemplateId == EquipmentCraftTests.Bead);
        Check.Equal(source.InstanceId, received.InstanceId);
        Check.Equal(1, received.Attributes.TradeState!.Completed);
        Check.Equal(source.Attributes.ExpiresAt, received.Attributes.ExpiresAt);
        Check.Throws<InvalidDataException>(() => LocalPlayerTradeRules.RequireOffer(received, 1, policy, time.ToUnixTimeSeconds()));
        return (account, assets, received, policy);
    }

    private static LocalEquipmentCraftCommand Command(LocalItemAsset bead) => new(1, LocalEquipmentCraftMethod.Enchant,
        0, 9, EquipmentCraftTests.Weapon, Npc: 1, SourceSlot: bead.Slot);

    private static Task Equipment()
    {
        var (account, before, bead, policy) = Receive();
        var templates = new EquipmentCraftTests.Templates();
        var catalog = new EquipmentCraftTests.Catalog(38);
        var plan = LocalEquipmentCraftRules.Plan(account, before, Command(bead), catalog, templates, 0);
        var remaining = plan.Assets.Items.Single(x => x.InstanceId == bead.InstanceId);
        Check.True(LocalItemRules.Same(bead with { Count = 2 }, remaining));
        var target = LocalItemRules.All(plan.Assets).Single(x => x.Template.TemplateId == EquipmentCraftTests.Weapon);
        Check.Equal(EquipmentCraftTests.Card, target.Attributes.Enchantment);
        Check.Equal((byte)2, target.Attributes.EnchantUpgradeCount);
        Check.Equal(before.Gold, plan.Assets.Gold);
        LocalEquipmentCraftRules.ValidateTransition(account, before, account.Selected!, plan.Assets, catalog, templates);
        Check.Throws<InvalidDataException>(() => LocalPlayerTradeRules.RequireOffer(remaining, 1, policy, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        return Task.CompletedTask;
    }

    private static (LocalAccountSnapshot Account, LocalPetEnchantCommand Request, EquipmentCraftTests.Catalog Catalog) WithPet(
        LocalAccountSnapshot account, LocalItemAsset bead, bool worn)
    {
        var character = account.Selected!;
        var gameplay = LocalSpecialAssetsRules.PlanGrant(character.Gameplay,
            [LocalGiftSpecialRewards.Pet(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet, id: 200), DateTimeOffset.UtcNow, "PET")])
            .MaterializeSpecialAssets(Guid.NewGuid, () => 1);
        var pet = gameplay.SpecialAssets.Items.Single();
        if (worn)
        {
            pet = pet with { Location = 3, Slot = 26 };
            gameplay = gameplay with { SpecialAssets = gameplay.SpecialAssets with { Items = [pet] } };
        }
        character = character with { Gameplay = gameplay };
        var catalog = new EquipmentCraftTests.Catalog(38)
        { Enchant = new(EquipmentCraftTests.Bead, EquipmentCraftTests.Card, [0, 1, 2], ["[creature]"], [], [200], Hash, new('B', 64)) };
        return (account with { Selected = character, Characters = [character] },
            new(2, pet.Location, pet.Slot, 0, bead.Slot), catalog);
    }

    private static Task Pet()
    {
        foreach (bool worn in new[] { false, true })
        {
            var (account, before, bead, policy) = Receive();
            var setup = WithPet(account, bead, worn);
            var plan = LocalPetEnchantRules.Plan(setup.Account, before, setup.Request, setup.Catalog, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var remaining = plan.Assets.Items.Single(x => x.InstanceId == bead.InstanceId);
            Check.True(LocalItemRules.Same(bead with { Count = 2 }, remaining));
            var pet = plan.Character.Gameplay.SpecialAssets.Items.Single();
            Check.Equal(EquipmentCraftTests.Card, pet.Attributes.Enchantment);
            Check.Equal((byte)2, pet.Attributes.EnchantUpgradeCount);
            Check.Equal((byte)2, pet.Core153[18]);
            LocalPetEnchantRules.ValidatePlan(setup.Account, before, plan);
            Check.Throws<InvalidDataException>(() => LocalPlayerTradeRules.RequireOffer(remaining, 1, policy, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        return Task.CompletedTask;
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalItemAsset Bead) InSlot(ushort slot, ushort expansion)
    {
        var (account, assets, received, _) = Receive();
        var bead = received with { Slot = slot };
        var before = assets with { BagExpansion = expansion, Items = assets.Items.Replace(received, bead) };
        // A saved row can be in the correct category without its expansion being open.
        LocalAssetsRules.Validate(before, account);
        return (account, before, bead);
    }

    private static Task ClosedSlot(bool pet)
    {
        var (account, before, bead) = InSlot(97, 0);
        var open = before with { BagExpansion = 8 };
        if (pet)
        {
            var setup = WithPet(account, bead, true);
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            LocalPetEnchantPlan Apply(LocalAssetsSnapshot assets) =>
                LocalPetEnchantRules.Plan(setup.Account, assets, setup.Request, setup.Catalog, now);
            var plan = Apply(open);
            Check.Throws<InvalidDataException>(() => Apply(before));
            Check.Throws<InvalidDataException>(() => LocalPetEnchantRules.ValidatePlan(setup.Account, before,
                plan with { Assets = plan.Assets with { BagExpansion = 0 } }));
        }
        else
        {
            var catalog = new EquipmentCraftTests.Catalog(38);
            var templates = new EquipmentCraftTests.Templates();
            LocalEquipmentCraftPlan Apply(LocalAssetsSnapshot assets) =>
                LocalEquipmentCraftRules.Plan(account, assets, Command(bead), catalog, templates, 0);
            var plan = Apply(open);
            Check.Throws<InvalidDataException>(() => Apply(before));
            Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.ValidateTransition(account, before,
                account.Selected!, plan.Assets with { BagExpansion = 0 }, catalog, templates));
        }
        return Task.CompletedTask;
    }

    private static Task OpenSlots()
    {
        foreach (var (slot, expansion) in new (ushort, ushort)[] { (3, 0), (96, 0), (97, 8) })
        {
            var (account, before, bead) = InSlot(slot, expansion);
            var equipment = LocalEquipmentCraftRules.Plan(account, before, Command(bead),
                new EquipmentCraftTests.Catalog(38), new EquipmentCraftTests.Templates(), 0);
            var setup = WithPet(account, bead, false);
            var pet = LocalPetEnchantRules.Plan(setup.Account, before, setup.Request, setup.Catalog,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            foreach (var result in new[] { equipment.Assets, pet.Assets })
                Check.True(LocalItemRules.Same(bead with { Count = 2 }, result.Items.Single(x => x.InstanceId == bead.InstanceId)));
            Check.Equal(EquipmentCraftTests.Card, LocalItemRules.All(equipment.Assets).Single(x => x.Slot == 9).Attributes.Enchantment);
            Check.Equal(EquipmentCraftTests.Card, pet.Character.Gameplay.SpecialAssets.Items.Single().Attributes.Enchantment);
        }
        return Task.CompletedTask;
    }

    private static Task Invalid()
    {
        var (account, before, bead, _) = Receive();
        var state = bead.Attributes.TradeState!;
        var setup = WithPet(account, bead, false);
        var badStates = new[] { state with { Completed = -1 }, state with { Completed = 2 }, state with { Limit = 2 },
            state with { AccountAfterTrade = false }, state with { ResourceHash = new('B', 64) } };
        var invalid = badStates.Select(s => bead with { Attributes = bead.Attributes with { TradeState = s } }).Concat(new[]
        {
            bead with { Template = bead.Template with { TradePolicy = null } },
            bead with { Attributes = bead.Attributes with { Locked = true } },
            bead with { Attributes = bead.Attributes with { ExpiresAt = 1 } },
            bead with { Raw119 = bead.Raw119.SetItem(18, 0) },
            bead with { Raw119 = bead.Raw119.SetItem(89, 1) }
        });
        foreach (var bad in invalid)
        {
            var assets = LocalItemRules.WithItems(before, before.Items.Select(x => x.InstanceId == bead.InstanceId ? bad : x));
            Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.Plan(account, assets, Command(bead),
                new EquipmentCraftTests.Catalog(38), new EquipmentCraftTests.Templates(), 0));
            Check.Throws<InvalidDataException>(() => LocalPetEnchantRules.Plan(setup.Account, assets, setup.Request,
                setup.Catalog, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        }
        Check.True(LocalItemRules.Same(bead, before.Items.Single(x => x.InstanceId == bead.InstanceId)));
        return Task.CompletedTask;
    }
}
