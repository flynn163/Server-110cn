using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110EnchantGuideQuestTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Enchant guide quest 9173 is matched by IsClient110EnchantQuest and completes on trigger or existing beginner orb enchant", EnchantGuideQuestCompletes);
        yield return ("Guide and growth-guide ClientAction predicates match all fixed quest types", GuideActionPredicatesMatchAllFixedTypes);
        yield return ("Live Remaining checks retroactively complete buff swap, talisman, rune, contract, and medal guide quests", LiveRemainingRetroactiveChecks);
        yield return ("Exile guide quest 9167 accepts Guide(100000386), Normal(100000381), and Squad(100002668) clears", ExileGuideQuestMatchesAllModes);
    }

    private const string Quest9173 = """
[grade]
`[guide]`
[difficulty]
`M`
[npc index]
144
[complete npc index]
-1
[job]
`[all]`
[grow type]
-1
[sub type]
-1
[level]
105 10000
[type]
`[enchant]`
[int data]

[/int data]
[reward type]
`[item]`
[reward int data]
10327796 1 10327797 1
[/reward int data]
[pre required quest]
9172
[/pre required quest]
""";

    private const string NonEnchantQuest = """
[grade]
`[guide]`
[difficulty]
`M`
[npc index]
144
[complete npc index]
-1
[job]
`[all]`
[grow type]
-1
[sub type]
-1
[level]
105 10000
[type]
`[meet npc]`
[int data]
144
[/int data]
[reward type]
`[item]`
[reward int data]
0 0
[/reward int data]
""";

    private static async Task EnchantGuideQuestCompletes()
    {
        var enchantQuest = LocalQuestCatalog.Parse(9173, Quest9173, retainUnsupportedEligibility: false, isClient110: true);
        var meetQuest = LocalQuestCatalog.Parse(9172, NonEnchantQuest, retainUnsupportedEligibility: false, isClient110: true);

        Check.True(LocalQuestsRules.IsClient110EnchantQuest(enchantQuest), "Quest 9173 must match IsClient110EnchantQuest");
        Check.True(!LocalQuestsRules.IsClient110EnchantQuest(meetQuest), "Meet-NPC quest must not match IsClient110EnchantQuest");

        var catalog = new LocalGameplayRulesTests.QuestCatalog(enchantQuest, meetQuest);
        await using var f = await QuestCinematicTests.Fixture.Create("enchant-guide-9173", catalog: catalog);
        f.Progression = new LocalGameplayRulesTests.ProgressionCatalog(110);
        await f.Save(f.Account.Selected! with
        {
            Level = 105,
            Gameplay = f.Account.Selected.Gameplay with
            {
                Quests = f.Account.Selected.Gameplay.Quests with
                {
                    Cleared = f.Account.Selected.Gameplay.Quests.Cleared.SetItem(9172, 1)
                }
            }
        });
        await f.Apply(new LocalQuestAcceptCommand(9173), LocalGameplayStatus.Accepted);

        var character = f.Account.Selected!;
        var weaponTemplate = new LocalItemTemplate(101000001, LocalItemKind.Equipment, 12, 1, 105, 1000, 1, 4, 35, "hash-weapon");
        var plainWeapon = new LocalItemAsset(Guid.NewGuid(), weaponTemplate, 1, 3, 12, new(1, 35), new byte[119].ToImmutableArray(), []);

        var assetsBefore = f.Assets with { Items = [plainWeapon] };
        Check.Equal(1u, LocalQuestsRules.Remaining(character, assetsBefore, enchantQuest, catalog));

        // 已经打过新手型武器宝珠（10327793 -> 卡片 10327798）的角色投影时直接判完成
        var beginnerEnchantedWeapon = LocalEquipmentCraftRules.WithAttributes(
            plainWeapon,
            plainWeapon.Attributes with { Enchantment = LocalQuestsRules.BeginnerWeaponOrbCardId });
        var assetsWithBeginnerOrb = f.Assets with { Items = [beginnerEnchantedWeapon] };
        Check.Equal(0u, LocalQuestsRules.Remaining(character, assetsWithBeginnerOrb, enchantQuest, catalog));

        // 实时附魔回调触发后 Remaining 归零
        var triggered = LocalQuestsRules.Trigger(character, assetsBefore, enchantQuest, 0, 0, catalog);
        Check.Equal(0u, LocalQuestsRules.Remaining(triggered, assetsBefore, enchantQuest, catalog));
    }

    private static LocalQuestDefinition ParseGuide(ushort id, string grade, string type, int subtype = -1, string intData = "")
    {
        string body = $"""
            [grade]
            `[{grade}]`
            [difficulty]
            `M`
            [npc index]
            144
            [complete npc index]
            -1
            [job]
            `[all]`
            [grow type]
            -1
            [sub type]
            {subtype}
            [level]
            100 10000
            [type]
            `[{type}]`
            [int data]
            {intData}
            [/int data]
            [reward type]
            `[item]`
            [reward int data]
            0 0
            [/reward int data]
            """;
        return LocalQuestCatalog.Parse(id, body, retainUnsupportedEligibility: false, isClient110: true);
    }

    private static Task GuideActionPredicatesMatchAllFixedTypes()
    {
        Check.True(LocalQuestsRules.IsClient110MainMissionQuest(ParseGuide(21038, "guide", "clear main mission")));
        Check.True(LocalQuestsRules.IsClient110UpgradeItemQuest(ParseGuide(9175, "guide", "upgrade item")));
        Check.True(LocalQuestsRules.IsClient110UpgradeItemSeparateQuest(ParseGuide(9177, "guide", "upgrade item separate")));
        Check.True(LocalQuestsRules.IsClient110ChangeEquipmentTextureQuest(ParseGuide(21045, "guide", "change equipment texture")));
        Check.True(LocalQuestsRules.IsClient110OptionUpgradeQuest(ParseGuide(21042, "guide", "use option upgrade")));
        Check.True(LocalQuestsRules.IsClient110UseMonsterPieceQuest(ParseGuide(21040, "guide", "use monster piece")));
        Check.True(LocalQuestsRules.IsClient110EncyclopediaBookmarkQuest(ParseGuide(21261, "guide", "encyclopedia bookmark")));
        Check.True(LocalQuestsRules.IsClient110EquippedSwitchItemQuest(ParseGuide(9157, "guide", "equipped switch item index", 2)));
        Check.True(LocalQuestsRules.IsClient110EquippedItemIndexQuest(ParseGuide(9168, "guide", "equipped item index", 2)));
        Check.True(LocalQuestsRules.IsClient110EquippedItemIndexQuest(ParseGuide(21342, "110lv growth guide", "equipped item index", 2)));
        Check.True(LocalQuestsRules.IsClient110EquippedItemIndexQuest(ParseGuide(21343, "110lv growth guide", "equipped item index", 2)));
        Check.True(LocalQuestsRules.IsClient110GuideAction(ParseGuide(21333, "110lv growth guide", "contract"), "contract"));

        foreach (int sub in new[] { 5, 6, 7, 12, 13, 14, 15, 16, 19 })
        {
            var q = ParseGuide((ushort)(21300 + sub), "110lv growth guide", "equipment system", sub);
            Check.True(LocalQuestsRules.IsClient110EquipmentSystemQuest(q, sub), $"equipment system sub={sub} must match");
            Check.True(!LocalQuestsRules.IsClient110EquipmentSystemQuest(q, sub + 1), $"equipment system sub={sub} must not match sub={sub + 1}");
        }
        return Task.CompletedTask;
    }

    private static async Task LiveRemainingRetroactiveChecks()
    {
        var qBuff = ParseGuide(9157, "guide", "equipped switch item index", 2);
        var qTalisman = ParseGuide(9168, "guide", "equipped item index", 2);
        var qGrowthTalisman = ParseGuide(21342, "110lv growth guide", "equipped item index", 2);
        var qGrowthRune = ParseGuide(21343, "110lv growth guide", "equipped item index", 2);
        var qContract = ParseGuide(21333, "110lv growth guide", "contract");
        var qMedal = ParseGuide(21376, "110lv growth guide", "equipment system", 14, "10328001");

        var catalog = new LocalGameplayRulesTests.QuestCatalog(qBuff, qTalisman, qGrowthTalisman, qGrowthRune, qContract, qMedal);
        await using var f = await QuestCinematicTests.Fixture.Create("guide-retroactive-checks", catalog: catalog);
        f.Progression = new LocalGameplayRulesTests.ProgressionCatalog(110);
        await f.Save(f.Account.Selected! with { Level = 110 });
        foreach (var q in new[] { qBuff, qTalisman, qGrowthTalisman, qGrowthRune, qContract, qMedal })
            await f.Apply(new LocalQuestAcceptCommand(q.Id), LocalGameplayStatus.Accepted);

        var c = f.Account.Selected!;
        var assets = f.Assets;

        // 1. Buff swap (Q9157)
        Check.Equal(1u, LocalQuestsRules.Remaining(c, assets, qBuff, catalog));
        var cWithBuff = c with
        {
            Gameplay = c.Gameplay with
            {
                BuffRegistration = new LocalBuffRegistration(100, ImmutableDictionary<byte, Guid>.Empty.Add(12, Guid.NewGuid()))
            }
        };
        Check.Equal(0u, LocalQuestsRules.Remaining(cWithBuff, assets, qBuff, catalog));

        // 2. Worn talisman (Q9168 / Q21342) vs socketed rune (Q21343)
        Check.Equal(1u, LocalQuestsRules.Remaining(c, assets, qTalisman, catalog));
        Check.Equal(1u, LocalQuestsRules.Remaining(c, assets, qGrowthTalisman, catalog));
        Check.Equal(1u, LocalQuestsRules.Remaining(c, assets, qGrowthRune, catalog));

        var talismanItem = new LocalSpecialAsset(
            Guid.NewGuid(),
            new LocalSpecialTemplate(2900001, LocalSpecialItemKind.RuneTotem, 0, 1, 100, 0xFFFF, "hash-talisman"),
            3, 0, new(1, 1), new byte[153].ToImmutableArray());
        var runeItem = new LocalSpecialAsset(
            Guid.NewGuid(),
            new LocalSpecialTemplate(2900002, LocalSpecialItemKind.RuneStone, 0, 1, 100, 0xFFFF, "hash-rune"),
            46, 320, new(1, 1), new byte[153].ToImmutableArray());

        var cWithTalisman = c with
        {
            Gameplay = c.Gameplay with
            {
                SpecialAssets = c.Gameplay.SpecialAssets with { Items = [talismanItem] }
            }
        };
        Check.Equal(0u, LocalQuestsRules.Remaining(cWithTalisman, assets, qTalisman, catalog));
        Check.Equal(0u, LocalQuestsRules.Remaining(cWithTalisman, assets, qGrowthTalisman, catalog));
        Check.Equal(1u, LocalQuestsRules.Remaining(cWithTalisman, assets, qGrowthRune, catalog));

        var cWithRune = c with
        {
            Gameplay = c.Gameplay with
            {
                SpecialAssets = c.Gameplay.SpecialAssets with { Items = [talismanItem, runeItem] }
            }
        };
        Check.Equal(0u, LocalQuestsRules.Remaining(cWithRune, assets, qGrowthRune, catalog));

        // 3. Active contract (Q21333)
        Check.Equal(1u, LocalQuestsRules.Remaining(c, assets, qContract, catalog));
        var assetsWithContract = assets with
        {
            Premium = assets.Premium with { ConquerorExpiresAt = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds() }
        };
        Check.Equal(0u, LocalQuestsRules.Remaining(c, assetsWithContract, qContract, catalog));

        // 4. Medal item (Q21376 equipment system sub=14)
        Check.Equal(1u, LocalQuestsRules.Remaining(c, assets, qMedal, catalog));
        var medalTemplate = new LocalItemTemplate(10328001, LocalItemKind.Equipment, 20, 1, 110, 1000, 1, 4, 35, "hash-medal");
        var medalAsset = new LocalItemAsset(Guid.NewGuid(), medalTemplate, 1, 0, 3, new(1, 35), new byte[119].ToImmutableArray(), []);
        var assetsWithMedal = assets with { Items = [medalAsset] };
        Check.Equal(0u, LocalQuestsRules.Remaining(c, assetsWithMedal, qMedal, catalog));
    }

    private static Task ExileGuideQuestMatchesAllModes()
    {
        var q9167 = ParseGuide(9167, "guide", "clear dungeon index", -1, "100000386 1");
        Check.Equal(LocalQuestKind.ClearDungeonIndex, q9167.Kind);
        Check.True(LocalQuestsRules.MatchesClearDungeonIndex(q9167, 100000386), "Guide mode (100000386) must match Q9167");
        Check.True(LocalQuestsRules.MatchesClearDungeonIndex(q9167, 100000381), "Normal/Party mode (100000381) must match Q9167");
        Check.True(LocalQuestsRules.MatchesClearDungeonIndex(q9167, 100002668), "Squad mode (100002668) must match Q9167");
        Check.True(!LocalQuestsRules.MatchesClearDungeonIndex(q9167, 100000001), "Unrelated dungeon must not match Q9167");
        return Task.CompletedTask;
    }
}
