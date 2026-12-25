using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalHarlemHellTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Harlem Super Celestial Rift parses boss_selection_probability and applies cosmo entry", () => { SuperCelestialRift_ParsesBossSelectionProbability_AndAppliesCosmoEntry(); return Task.CompletedTask; });
        yield return ("Harlem normal dungeon applies ordinary hell, celestial rift, and normal run", () => { HarlemNormalDungeon_AppliesOrdinaryHell_CelestialRift_AndNormalRun(); return Task.CompletedTask; });
        yield return ("Harlem hell elevates compressed basis-level monsters to Lv95 in hell room only", () => { HarlemHell_ElevatesCompressedBasisLevelMonstersTo95_InHellRoomOnly(); return Task.CompletedTask; });
        yield return ("Harlem hell minimap N28 emits purple bull head and N29 allows hell phases", () => { Client110Packets_EmitHarlemHellMinimapAndAllowHellPhase(); return Task.CompletedTask; });
        yield return ("Harlem hell drop catalog parses area 54 and drops Super Rift boss loot", () => { HarlemHellDropCatalog_ParsesArea54AndDropsSuperRiftBossLoot(); return Task.CompletedTask; });
        yield return ("Harlem hell drop catalog rolls Lv50-95 boss leveling invitation drop without throwing", () => { HarlemHellDropCatalog_RollsLevelingInvitationDrop_WithValidStableDrawHash(); return Task.CompletedTask; });
        yield return ("Harlem hell dual-material entry cost validates shortage and debits", () => { MaterialEntryCost_ValidatesDualMaterialShortageAndDebit(); return Task.CompletedTask; });
        yield return ("Harlem hell MatchesPreparedVariant accepts ordinary, celestial, and super rift entries", () => { HarlemHell_MatchesPreparedVariant_AcceptsAppliedEntries(); return Task.CompletedTask; });
        yield return ("Harlem hell N29 writes specialFlag=1 when HellPartyFlag is enabled", () => { Client110Packets_N29EmitsHellPartySpecialFlag(); return Task.CompletedTask; });
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private const string SuperRiftDgn = """
[name]
`超·星空裂缝`
[minimum required level]
95
[basis level]
97
[difficulty]
4
[designate dungeon difficulty]
4
[hell dungeon]
1
[cosmo dungeon]
[hell party required item count]
40
[hell party required item count add]
-1 4
[use fatigue only start dungeon]
8
[/use fatigue only start dungeon]
[maze info]
[size]
3 2
[greed]
`AA` `AA` `DD` `BB` `CC` `II`
[start map]
0 1
[/start map]
[boss map]
2 0
[/boss map]
[map specification]
`map` 0 1 92686
`map` 1 1 92687
`map` 2 1 92688
`boss_selection_probability` 2 0 92689 45 92690 45 92697 10
[/map specification]
[/maze info]
""";

    private const string District9Dgn = """
[name]
`第九隔离区`
[minimum required level]
95
[basis level]
95
[difficulty level]
1 1 1 1 1
[hell dungeon]
1
[hell party required item count]
30
[hell legend party required item count]
2
[maze info]
[size]
3 2
[greed]
`AA` `AA` `DD` `BB` `CC` `II`
[start map]
0 1
[/start map]
[boss map]
2 0
[/boss map]
[seal door pos]
2 1
[seal door map index]
313164
[seal door legend map index]
313170
[map specification]
`map` 0 1 313101
`map` 1 1 313102
`map` 2 1 313103
`boss` 2 0 313104
[/map specification]
[/maze info]
""";

    private static string SimpleMap(uint monsterCode, string rank = "[normal]") => $"""
[monster]
{monsterCode} 1 0 500 300 0 1 1 `[fixed]` `{rank}`
[/monster]
""";

    private static string HellMapText() => """
[NPC]
1246 `[left]` 400 300 0
[/NPC]
""";

    private static void SuperCelestialRift_ParsesBossSelectionProbability_AndAppliesCosmoEntry()
    {
        var maps = new Dictionary<uint, string>
        {
            [92686] = SimpleMap(1006),
            [92687] = SimpleMap(1006),
            [92688] = SimpleMap(1006),
            [92689] = SimpleMap(LocalHarlemHellRules.SuperRiftBossCode1, "[boss]"),
            [92690] = SimpleMap(LocalHarlemHellRules.SuperRiftBossCode2, "[boss]"),
            [92697] = SimpleMap(LocalHarlemHellRules.SuperRiftSpecialBossCode, "[boss]")
        };

        var def = LocalDungeonCatalog.ParseDefinition(
            LocalHarlemHellRules.SuperCelestialRiftDungeonId,
            SuperRiftDgn,
            id => maps[id],
            _ => true,
            mazeIndex: 0,
            mainline: true,
            optionalRank: true,
            isClient110: true);

        Require(def is not null, "7191 definition should parse");
        Require(def!.BossX == 2 && def.BossY == 0, $"Expected boss at (2,0), got ({def.BossX},{def.BossY})");
        Require(def.Rooms.Any(r => r.X == 2 && r.Y == 0), "7191 must materialize (2,0) boss room");
        Require(def.HarlemHell is { IsCosmoDungeon: true }, "7191 must expose cosmo HarlemHell config");
        Require(def.HarlemHell!.BossPool.Length == 3, "7191 must load all 3 boss_selection_probability candidates");
        Require(def.HarlemHell.BossPoolWeights.SequenceEqual([45u, 45u, 10u]), "7191 boss weights mismatch");

        // seed=95 -> 95 % 100 = 95 -> 命中隐藏 Boss 92697 (109007097)
        var applied = LocalHarlemHellRules.ApplyEntry(def, requestedHellMode: 1, seed: 95u);
        Require(applied.ActiveHarlemHellMode == LocalHarlemHellRules.ModeSuperCelestialRift, "Mode should be SuperCelestialRift");
        Require(applied.HellRoomX == 2 && applied.HellRoomY == 1 && applied.HellRoomType == 2, "Hell minimap coords mismatch");
        Require(applied.MaterialEntryCost is { MaterialItemId: LocalHarlemHellRules.InvitationItemId, MaterialCount: 40u, SecondaryMaterialItemId: LocalHarlemHellRules.CelestialStoneItemId, SecondaryMaterialCount: 4u }, "7191 dual material cost mismatch");
        Require(def.MatchesPreparedVariant(applied), "Prepared 7191 definition must match ApplyEntry variant (seed=95 / 92697)");
        Require(def.MatchesPreparedVariant(LocalHarlemHellRules.ApplyEntry(def, requestedHellMode: 1, seed: 0u)), "Prepared 7191 definition must match ApplyEntry variant (seed=0 / 92689)");
        Require(def.MatchesPreparedVariant(LocalHarlemHellRules.ApplyEntry(def, requestedHellMode: 1, seed: 50u)), "Prepared 7191 definition must match ApplyEntry variant (seed=50 / 92690)");
        Require(!def.MatchesPreparedVariant(applied with { MaterialEntryCost = null }), "Tampered 7191 cost must fail MatchesPreparedVariant");

        var bossRoom = applied.Rooms.Single(r => r.X == 2 && r.Y == 0);
        Require(bossRoom.MapId == 92697u, $"Expected 92697 boss room for seed=95, got {bossRoom.MapId}");
        Require(bossRoom.Monsters.Any(m => m.Code == LocalHarlemHellRules.SuperRiftSpecialBossCode && m.Type == 3), "Special boss missing");
    }

    private static void HarlemNormalDungeon_AppliesOrdinaryHell_CelestialRift_AndNormalRun()
    {
        var maps = new Dictionary<uint, string>
        {
            [313101] = SimpleMap(1006),
            [313102] = SimpleMap(1006),
            [313103] = SimpleMap(1006),
            [313104] = SimpleMap(2001, "[boss]"),
            [313164] = HellMapText(),
            [313170] = HellMapText()
        };

        var def = LocalDungeonCatalog.ParseDefinition(
            LocalHarlemHellRules.District9DungeonId,
            District9Dgn,
            id => maps[id],
            _ => true,
            mazeIndex: 0,
            mainline: true,
            optionalRank: true,
            isClient110: true)!;

        var normal = LocalHarlemHellRules.ApplyEntry(def, requestedHellMode: 0, seed: 7u);
        Require(normal.ActiveHarlemHellMode == LocalHarlemHellRules.ModeNone && normal.HellRoomX is null && normal.MaterialEntryCost is null, "Normal run should not enable hell");
        Require(normal.Rooms.Single(r => r.X == 2 && r.Y == 1).MapId == 313103u, "Normal run should retain original room");

        var ordinary = LocalHarlemHellRules.ApplyEntry(def, requestedHellMode: 1, seed: 7u);
        Require(ordinary.ActiveHarlemHellMode == LocalHarlemHellRules.ModeOrdinaryHell, "Ordinary hell mode mismatch");
        Require(ordinary.HellRoomX == 2 && ordinary.HellRoomY == 1 && ordinary.HellRoomType == 0, "Ordinary hell coords mismatch");
        Require(ordinary.MaterialEntryCost is { MaterialCount: 30u, SecondaryMaterialCount: 0u }, "Ordinary hell ticket cost mismatch");
        var ordRoom = ordinary.Rooms.Single(r => r.X == 2 && r.Y == 1);
        Require(ordRoom.MapId == 313164u && ordRoom.Monsters.Any(m => m.HellPhase == 1) && ordRoom.Monsters.Any(m => m.HellPhase == 2), "Ordinary hell room monsters missing");

        var rift = LocalHarlemHellRules.ApplyEntry(def, requestedHellMode: 2, seed: 7u);
        Require(rift.ActiveHarlemHellMode == LocalHarlemHellRules.ModeCelestialRift, "Celestial rift mode mismatch");
        Require(rift.HellRoomX == 2 && rift.HellRoomY == 1 && rift.HellRoomType == 2, "Celestial rift coords mismatch");
        Require(rift.MaterialEntryCost is { MaterialCount: 30u, SecondaryMaterialCount: 2u }, "Celestial rift dual cost mismatch");
        var riftRoom = rift.Rooms.Single(r => r.X == 2 && r.Y == 1);
        Require(riftRoom.MapId == 313170u && riftRoom.Monsters.Any(m => m.HellPhase == 2 && m.Code is 107000276u or 107000277u), "Celestial rift Tayberrs rare monster missing");
    }

    private static void HarlemHell_ElevatesCompressedBasisLevelMonstersTo95_InHellRoomOnly()
    {
        string compressedDgn = District9Dgn
            .Replace("[minimum required level]\r\n95", "[minimum required level]\r\n84")
            .Replace("[minimum required level]\n95", "[minimum required level]\n84")
            .Replace("[basis level]\r\n95", "[basis level]\r\n84")
            .Replace("[basis level]\n95", "[basis level]\n84");
        var maps = new Dictionary<uint, string>
        {
            [313101] = SimpleMap(1006),
            [313102] = SimpleMap(1006),
            [313103] = SimpleMap(1006),
            [313104] = SimpleMap(2001, "[boss]"),
            [313164] = SimpleMap(107009930) + "\n" + HellMapText(),
            [313170] = SimpleMap(107009930) + "\n" + HellMapText()
        };

        var def = LocalDungeonCatalog.ParseDefinition(
            LocalHarlemHellRules.District9DungeonId,
            compressedDgn,
            id => maps[id],
            _ => true,
            mazeIndex: 0,
            mainline: true,
            optionalRank: true,
            isClient110: true)!;

        var ordinary = LocalHarlemHellRules.ApplyEntry(def, requestedHellMode: 1, seed: 7u);
        Require(def.MatchesPreparedVariant(ordinary), "Compressed basis-level Harlem ordinary hell must pass MatchesPreparedVariant");
        var nonHellRoom = ordinary.Rooms.Single(r => r.X == 0 && r.Y == 1);
        Require(nonHellRoom.Monsters.All(m => m.Level == 84), "Non-hell room monsters must remain at compressed basis level 84");
        var hellRoom = ordinary.Rooms.Single(r => r.X == 2 && r.Y == 1);
        Require(hellRoom.Monsters.Length >= 5 && hellRoom.Monsters.All(m => m.Level == 95), "All hell room monsters (base + Phase 1 + Phase 2) must be elevated to Lv95");

        var rift = LocalHarlemHellRules.ApplyEntry(def, requestedHellMode: 2, seed: 7u);
        Require(def.MatchesPreparedVariant(rift), "Compressed basis-level Harlem celestial rift must pass MatchesPreparedVariant");
        var riftHellRoom = rift.Rooms.Single(r => r.X == 2 && r.Y == 1);
        Require(riftHellRoom.Monsters.All(m => m.Level == 95), "All celestial rift hell room monsters must be elevated to Lv95");
    }

    private static void Client110Packets_EmitHarlemHellMinimapAndAllowHellPhase()
    {
        var run = new LocalDungeonWireRun(
            LocalHarlemHellRules.District9DungeonId,
            Maze: 0,
            BossX: 2,
            BossY: 0,
            X: 2,
            Y: 1,
            Map: 313164,
            Seed: 12345u,
            Monsters:
            [
                new LocalDungeonWireMonster(1050, 95, 0) { HellPhase = 1 },
                new LocalDungeonWireMonster(107010514, 95, 2) { HellPhase = 2 }
            ])
        {
            HellX = 2,
            HellY = 1,
            HellType = 1
        };

        byte[] n28 = Client110DungeonPackets.DungeonStateN28(run);
        Require(n28[8] == 2 && n28[9] == 0 && n28[10] == 2 && n28[11] == 1 && n28[12] == 0, "N28 boss/hell coordinates mismatch (byte 12 must not be 1/PracticeMode)");

        byte[] n29 = Client110DungeonPackets.RoomStateN29(run);
        Require(n29.Length > 41, "N29 room packet should include hell phase monsters");
    }

    private static void HarlemHellDropCatalog_ParsesArea54AndDropsSuperRiftBossLoot()
    {
        const string hellTable = """
[drop area]
54
[drop epic item list]
1 100060598 19297 100260565 19297
[/drop epic item list]
""";
        string validHash = new string('A', 64);
        LocalItemTemplate MakeEquip(uint id, LocalItemKind kind)
            => new(id, kind, 9, 40, kind == LocalItemKind.Weapon ? (ushort)12 : (ushort)14, 1, 35, 95, 0xFFFF, validHash);
        LocalItemTemplate MakeMat(uint id)
            => new(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 9999, 0, 1, 0xFFFF, validHash);

        var mats = new Dictionary<uint, LocalItemTemplate>
        {
            [100060598u] = MakeEquip(100060598u, LocalItemKind.Weapon),
            [100260565u] = MakeEquip(100260565u, LocalItemKind.Equipment),
            [LocalHarlemHellRules.AberrantFragmentItemId] = MakeMat(LocalHarlemHellRules.AberrantFragmentItemId),
            [LocalHarlemHellRules.SkyWishItemId] = MakeMat(LocalHarlemHellRules.SkyWishItemId),
            [LocalHarlemHellRules.SkyFragmentItemId] = MakeMat(LocalHarlemHellRules.SkyFragmentItemId),
            [LocalHarlemHellRules.EpicSoulItemId] = MakeMat(LocalHarlemHellRules.EpicSoulItemId)
        };

        var catalog = LocalHarlemHellDropCatalog.Parse(hellTable, id => mats.GetValueOrDefault(id));
        Require(catalog is { EpicCount: 2 }, "Harlem drop catalog should parse 2 epics");

        var boss = new LocalDungeonMonster(LocalHarlemHellRules.SuperRiftSpecialBossCode, 97, Type: 3, BlocksRoom: true);
        var room = new LocalDungeonRoom(2, 0, 92697, [boss], 0);
        var def = new LocalDungeonDefinition(LocalHarlemHellRules.SuperCelestialRiftDungeonId, 95, 0, 2, 0, room)
        {
            Rooms = [room],
            ActiveHarlemHellMode = LocalHarlemHellRules.ModeSuperCelestialRift
        };
        var state = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 100, [LocalHarlemHellRules.SuperCelestialRiftDungeonId])
        {
            Definition = def,
            Room = room,
            RunId = Guid.NewGuid(),
            Seed = 42u
        };

        var drops = catalog!.Roll(state, actor: 402, boss);
        Require(drops.Any(d => d.Template?.TemplateId == LocalHarlemHellRules.SkyWishItemId && d.StackCount >= 12), "Missing SkyWish drop");
        Require(drops.Any(d => d.Template?.TemplateId == LocalHarlemHellRules.SkyFragmentItemId && d.StackCount >= 8), "Missing SkyFragment drop");
        Require(drops.Any(d => d.Template?.TemplateId == LocalHarlemHellRules.AberrantFragmentItemId && d.StackCount >= 6), "Missing AberrantFragment drop");
        Require(drops.Any(d => d.Template?.TemplateId is 100060598u or 100260565u), "Special boss must drop Lv95 epic");
    }

    private static void HarlemHellDropCatalog_RollsLevelingInvitationDrop_WithValidStableDrawHash()
    {
        string hellTable = """
[drop area] 54
[drop epic item list]
1 100060598 100
[/drop epic item list]
""";
        string validHash = new string('C', 64);
        var mats = new Dictionary<uint, LocalItemTemplate>
        {
            [100060598u] = new(100060598u, LocalItemKind.Weapon, 9, 40, 12, 1, 35, 95, 0xFFFF, validHash),
            [LocalHarlemHellRules.InvitationItemId] = new(LocalHarlemHellRules.InvitationItemId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 9999, 0, 1, 0xFFFF, validHash)
        };

        var catalog = LocalHarlemHellDropCatalog.Parse(hellTable, id => mats.GetValueOrDefault(id));
        Require(catalog is not null, "Catalog should parse");

        var boss = new LocalDungeonMonster(68001, 68, Type: 3, BlocksRoom: true);
        var room = new LocalDungeonRoom(0, 0, 1001, [boss], 0);
        var def = new LocalDungeonDefinition(101, 68, 0, 0, 0, room)
        {
            Rooms = [room],
            BasisLevel = 68,
            ActiveHarlemHellMode = LocalHarlemHellRules.ModeNone
        };
        var state = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 100, [101])
        {
            Definition = def,
            Room = room,
            RunId = Guid.NewGuid(),
            Seed = 12345u
        };

        var reward = catalog!.RollLevelingInvitationDrop(state, actor: 101, boss);
        Require(reward is not null, "Lv68 boss should roll leveling invitation drop");
        Require(reward!.Template?.TemplateId == LocalHarlemHellRules.InvitationItemId, "Expected invitation item id 3330");
        Require(reward.StackCount is >= 1 and <= 3, $"Expected 1..3 invitations, got {reward.StackCount}");
    }

    private static void MaterialEntryCost_ValidatesDualMaterialShortageAndDebit()
    {
        var cost = new LocalMaterialEntryCost(
            LocalHarlemHellRules.InvitationItemId,
            40u,
            "深渊派对邀请函",
            "超·星空裂缝",
            FreePassItemIds: default)
        {
            SecondaryMaterialItemId = LocalHarlemHellRules.CelestialStoneItemId,
            SecondaryMaterialCount = 4u,
            SecondaryMaterialName = "星空深渊灵石"
        };

        Require(cost.ShortageMessage().Contains("40个深渊派对邀请函") && cost.ShortageMessage().Contains("4个星空深渊灵石"), "Shortage message mismatch");

        string validHash = new string('B', 64);
        var invTemplate = new LocalItemTemplate(LocalHarlemHellRules.InvitationItemId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 9999, 0, 1, 0xFFFF, validHash);
        var stoneTemplate = new LocalItemTemplate(LocalHarlemHellRules.CelestialStoneItemId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 9999, 0, 1, 0xFFFF, validHash);

        var owner = Guid.NewGuid();
        var character = CashOwlPurchaseTests.Character with
        {
            Gameplay = CashOwlPurchaseTests.Character.Gameplay with { Initialized = true }
        };
        var account = new LocalAccountSnapshot("local", owner, 1, LocalEntryPhase.TownReady, [character], character);
        var emptyAssets = new LocalAssetsSnapshot(owner, 1, character.Id, 0, []);

        LocalAssetsSnapshot BuildAssets(uint invCount, uint stoneCount)
        {
            var grants = new List<LocalAssetGrant>();
            if (invCount > 0) grants.Add(new(invTemplate, invCount, new(0, 0)));
            if (stoneCount > 0) grants.Add(new(stoneTemplate, stoneCount, new(0, 0)));
            return LocalAssetMutations.PlanChange(account, emptyAssets, [], [.. grants], new());
        }

        var now = DateTimeOffset.UtcNow;
        Require(!cost.TryPlanAdmission(BuildAssets(50, 0), now, fatigueAvailable: true, out _, out _, out _), "Must reject when stones are missing");
        Require(!cost.TryPlanAdmission(BuildAssets(50, 3), now, fatigueAvailable: true, out _, out _, out _), "Must reject when stones < 4");
        Require(cost.TryPlanAdmission(BuildAssets(50, 10), now, fatigueAvailable: true, out var debits, out _, out _), "Must accept when both materials sufficient");
        Require(debits.Length == 2 && debits[0].Count == 40u && debits[1].Count == 4u, "Debits must deduct 40 invitations and 4 stones");
    }

    private static void HarlemHell_MatchesPreparedVariant_AcceptsAppliedEntries()
    {
        var normalStart = new LocalDungeonRoom(0, 0, 1001, [new(5001, 95, 0, true)], 2);
        var sealRoom = new LocalDungeonRoom(1, 0, 1002, [new(5002, 95, 0, true)], 3);
        var ordinaryTemplate = new LocalDungeonRoom(1, 0, 2001, [new(5002, 95, 0, true)], 0);
        var legendTemplate = new LocalDungeonRoom(1, 0, 2002, [new(5002, 95, 0, true)], 0);

        var preparedNormal = new LocalDungeonDefinition(LocalHarlemHellRules.BorderTownDungeonId, 95, 0, 1, 0, normalStart)
        {
            BasisLevel = 95,
            SelectableDifficulties = [0, 1, 2, 3],
            Rooms = [normalStart, sealRoom],
            HarlemHell = new LocalHarlemHellConfig
            {
                SealDoorX = 1,
                SealDoorY = 0,
                OrdinaryMapId = 2001,
                LegendMapId = 2002,
                RequiredInvitationCount = 30,
                RequiredStoneCount = 2,
                OrdinaryHellRoom = ordinaryTemplate,
                LegendHellRoom = legendTemplate
            }
        };

        var kingOrdinary = LocalHarlemHellRules.ApplyEntry(preparedNormal with { Difficulty = 3 }, requestedHellMode: 1, seed: 17u);
        var kingCelestial = LocalHarlemHellRules.ApplyEntry(preparedNormal with { Difficulty = 3 }, requestedHellMode: 2, seed: 29u);
        var kingPlain = LocalHarlemHellRules.ApplyEntry(preparedNormal with { Difficulty = 3 }, requestedHellMode: 0, seed: 17u);

        Require(preparedNormal.MatchesPreparedVariant(kingOrdinary), "Ordinary Harlem Hell (King difficulty) must match prepared variant");
        Require(preparedNormal.MatchesPreparedVariant(kingCelestial), "Celestial Rift (King difficulty) must match prepared variant");
        Require(preparedNormal.MatchesPreparedVariant(kingPlain), "Plain Harlem run (King difficulty) must match prepared variant");

        // Tampering with a monster code in the hell room must be rejected
        var tamperedRooms = kingOrdinary.Rooms.Select(r => r.X == 1 && r.Y == 0
            ? r with { Monsters = r.Monsters.Add(new(999999, 95, 0, true) { HellPhase = 2 }) }
            : r).ToImmutableArray();
        Require(!preparedNormal.MatchesPreparedVariant(kingOrdinary with { Rooms = tamperedRooms }), "Tampered Harlem Hell monsters must be rejected");

        // Super Celestial Rift (7191)
        var riftStart = new LocalDungeonRoom(2, 1, 92688, [new(6001, 97, 0, true)], 4);
        var bossA = new LocalDungeonRoom(2, 0, 92689, [new(LocalHarlemHellRules.SuperRiftBossCode1, 97, 3, true)], 0);
        var bossB = new LocalDungeonRoom(2, 0, 92697, [new(LocalHarlemHellRules.SuperRiftSpecialBossCode, 97, 3, true)], 0);
        var preparedRift = new LocalDungeonDefinition(LocalHarlemHellRules.SuperCelestialRiftDungeonId, 95, 0, 2, 0, riftStart)
        {
            BasisLevel = 97,
            Rooms = [riftStart, bossA with { Gates = 8 }],
            HarlemHell = new LocalHarlemHellConfig
            {
                SealDoorX = 2,
                SealDoorY = 1,
                IsCosmoDungeon = true,
                RequiredInvitationCount = 40,
                RequiredStoneCount = 4,
                BossPool = [bossA, bossB],
                BossPoolWeights = [90u, 10u]
            }
        };
        var appliedRift = LocalHarlemHellRules.ApplyEntry(preparedRift, requestedHellMode: 2, seed: 95u);
        Require(preparedRift.MatchesPreparedVariant(appliedRift), "Super Celestial Rift (7191) must match prepared variant");
    }

    private static void Client110Packets_N29EmitsHellPartySpecialFlag()
    {
        var baseRun = new LocalDungeonWireRun(
            LocalHarlemHellRules.BorderTownDungeonId,
            0, 4, 0, 1, 0, 313161, 12345u,
            [new LocalDungeonWireMonster(1050, 95, 0) { HellPhase = 1 }],
            402,
            CreateRoom: true);

        byte[] normalN29 = Client110DungeonPackets.RoomStateN29(baseRun with { HellPartyFlag = false });
        byte[] hellN29 = Client110DungeonPackets.RoomStateN29(baseRun with { HellPartyFlag = true });
        Require(normalN29[^3] == 0, "Normal N29 specialFlag must be 0");
        Require(hellN29[^3] == 1, "Harlem Hell N29 specialFlag must be 1");
    }
}
