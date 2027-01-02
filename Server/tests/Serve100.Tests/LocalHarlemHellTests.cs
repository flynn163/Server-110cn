using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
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
        yield return ("Harlem hell drop catalog rolls Phase 2 leader once and prevents ticket/stone self-sustain loop", () => { HarlemHellDropCatalog_Phase2LeaderOnly_AndNoTicketSelfSustainLoop(); return Task.CompletedTask; });
        yield return ("Harlem hell drop catalog rolls Lv50-95 boss leveling invitation drop without throwing", () => { HarlemHellDropCatalog_RollsLevelingInvitationDrop_WithValidStableDrawHash(); return Task.CompletedTask; });
        yield return ("Harlem hell dual-material entry cost validates shortage and debits", () => { MaterialEntryCost_ValidatesDualMaterialShortageAndDebit(); return Task.CompletedTask; });
        yield return ("Harlem hell MatchesPreparedVariant accepts ordinary, celestial, and super rift entries", () => { HarlemHell_MatchesPreparedVariant_AcceptsAppliedEntries(); return Task.CompletedTask; });
        yield return ("Harlem hell N29 writes specialFlag=1 when HellPartyFlag is enabled", () => { Client110Packets_N29EmitsHellPartySpecialFlag(); return Task.CompletedTask; });
        yield return ("Harlem hell party C16 wire forwards Field7 HellMode for ordinary hell, celestial rift, and normal run", PartyWireAndCoordinator_ForwardsHarlemHellMode);
        yield return ("Harlem Super Celestial Rift prefers pass 490013630 over dual materials and fixes material IDs", () => { SuperCelestialRift_PrefersFreePass_AndMaterialIdsMatchPvf(); return Task.CompletedTask; });
        yield return ("Daybreak (530) boss drops Aberrant Crystal, Aberrant Fragment, and Lv95 epic without leveling invitations", () => { Daybreak530_DropsAberrantCrystalAndFragment_WithoutInvitations(); return Task.CompletedTask; });
        yield return ("Tayberrs (291100320/291100322/5349) entry costs and boss drops match PVF without leveling invitations", () => { Tayberrs_EntryCost_AndBossDrops_MatchPvf(); return Task.CompletedTask; });
        yield return ("Harlem Assault N1524/C1539/ACK1539 wire format, weekday rotation, and daily persistence", AssaultMode_ProtocolAndDailyRotation_MatchesDNF);
        yield return ("Harlem Assault boss drops Dark Passage Proof and Useful Junk without invitations and catalog includes Tayberrs+Assault", () => { AssaultMode_BossDrops_AndCatalogInclusion(); return Task.CompletedTask; });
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

    private sealed class SingleDungeonCatalog(int gate, LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int requestedGate, byte level)
            => requestedGate == gate ? [definition.Id] : [];
        public LocalDungeonDefinition? Get(int requestedGate, uint dungeonId, byte level)
            => requestedGate == gate && dungeonId == definition.Id ? definition : null;
    }

    private static byte[] BuildC16Body(uint dungeonId, byte difficulty, byte hellMode)
    {
        byte[] body = new byte[21];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), dungeonId);
        body[4] = difficulty;
        body[7] = hellMode;
        return body;
    }

    private static async Task PartyWireAndCoordinator_ForwardsHarlemHellMode()
    {
        const int gate = 49;
        const uint id = LocalHarlemHellRules.District9DungeonId;
        const uint invId = LocalHarlemHellRules.InvitationItemId;
        const uint stoneId = LocalHarlemHellRules.CelestialStoneItemId;

        var wireOrdinary = (LocalDungeonEnterCommand)PartyDungeonWire.Client110.Enter(BuildC16Body(id, difficulty: 0, hellMode: 1));
        Require(wireOrdinary.Dungeon == id && wireOrdinary.NormalOptions && wireOrdinary.HellMode == 1,
            $"PartyDungeonWire.Client110.Enter must forward Field7=1 to HellMode, got {wireOrdinary.HellMode}");
        var wireRift = (LocalDungeonEnterCommand)PartyDungeonWire.Client110.Enter(BuildC16Body(id, difficulty: 0, hellMode: 2));
        Require(wireRift.NormalOptions && wireRift.HellMode == 2,
            $"PartyDungeonWire.Client110.Enter must forward Field7=2 to HellMode, got {wireRift.HellMode}");
        var wireNormal = (LocalDungeonEnterCommand)PartyDungeonWire.Client110.Enter(BuildC16Body(id, difficulty: 0, hellMode: 0));
        Require(wireNormal.NormalOptions && wireNormal.HellMode == 0,
            $"PartyDungeonWire.Client110.Enter must forward Field7=0 to HellMode, got {wireNormal.HellMode}");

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
            id, District9Dgn, mid => maps[mid], _ => true,
            mazeIndex: 0, mainline: true, optionalRank: true, isClient110: true)!;
        var catalog = new SingleDungeonCatalog(gate, def);
        var towns = new LocalPartyDungeonCoordinatorTests.Towns(gate);

        string validHash = new string('a', 64);
        LocalItemTemplate StackTemplate(uint templateId) => new(templateId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 9999, 0, 1, 0xFFFF, validHash);

        async Task Give(LocalPartyDungeonCoordinatorTests.Fixture f, LocalPartyDungeonCoordinatorTests.Player p, uint invCount, uint stoneCount)
        {
            var seed = f.Store.Accounts[p.Account.Account];
            var items = ImmutableArray.CreateBuilder<LocalItemAsset>();
            if (invCount > 0) items.Add(new(Guid.NewGuid(), StackTemplate(invId), invCount, 0, 121, new(0, 0), new byte[119].ToImmutableArray(), []));
            if (stoneCount > 0) items.Add(new(Guid.NewGuid(), StackTemplate(stoneId), stoneCount, 0, 122, new(0, 0), new byte[119].ToImmutableArray(), []));
            var assets = seed.Assets with { Items = items.ToImmutable() };
            f.Store.Accounts[p.Account.Account] = seed with { Assets = assets };
            await p.Publish(assets);
        }

        // 1) 组队开启普通深渊 (Field7=1)
        await using (var f = await LocalPartyDungeonCoordinatorTests.Fixture.Create(2))
        {
            foreach (var p in f.Players)
                await p.Change(c => c with { Level = 100 }, f.Store);
            await Give(f, f.Players[0], 40, 5);
            await Give(f, f.Players[1], 10, 5); // 邀请函不足 (需要30)

            var coordinator = new LocalPartyDungeonCoordinator(f.World, f.Store, f.Store, f.Store, towns, catalog,
                peerReady: _ => true);
            var sel = await coordinator.ExecuteAsync(f.Leader, new LocalDungeonSelectCommand(0));
            Require(sel.Accepted, sel.Reason ?? "Harlem party select failed");

            var shortage = await coordinator.ExecuteAsync(f.Leader, wireOrdinary);
            Require(!shortage.Accepted && shortage.Members.Single().Outcome is LocalDungeonOutcome { Rejection: LocalDungeonRejection.WisdomTicketUnavailable },
                shortage.Reason ?? "Harlem party ordinary hell must reject when a member lacks invitations");

            await Give(f, f.Players[1], 40, 5);
            var admitted = await coordinator.ExecuteAsync(f.Leader, wireOrdinary);
            Require(admitted.Accepted, admitted.Reason ?? "Harlem party ordinary hell admission failed");
            var runs = admitted.Members.Select(m => ((LocalDungeonOutcome)m.Outcome!).Run).ToArray();
            Require(runs.All(r => r.Definition!.ActiveHarlemHellMode == LocalHarlemHellRules.ModeOrdinaryHell
                && r.Definition.HellRoomX == 2 && r.Definition.HellRoomY == 1 && r.Definition.HellRoomType == 0
                && r.Definition.Rooms.Single(rm => rm.X == 2 && rm.Y == 1).MapId == 313164u),
                "All party members must enter Harlem ordinary hell room 313164");
            foreach (var p in f.Players)
                Require(f.Store.Accounts[p.Account.Account].Assets.Items.Single(i => i.Template.TemplateId == invId).Count == 10u,
                    "Each party member must spend 30 invitations");

            var conflictingReplay = await coordinator.ExecuteAsync(f.Leader, wireNormal);
            Require(!conflictingReplay.Accepted, "Conflicting HellMode replay during loading must be rejected");
            var matchingReplay = await coordinator.ExecuteAsync(f.Leader, wireOrdinary);
            Require(matchingReplay.Accepted && matchingReplay.Status == "EntryReplay", "Matching HellMode replay must succeed");
        }

        // 2) 组队开启星空裂缝 (Field7=2)
        await using (var f = await LocalPartyDungeonCoordinatorTests.Fixture.Create(2))
        {
            foreach (var p in f.Players)
                await p.Change(c => c with { Level = 100 }, f.Store);
            await Give(f, f.Players[0], 40, 5);
            await Give(f, f.Players[1], 40, 5);

            var coordinator = new LocalPartyDungeonCoordinator(f.World, f.Store, f.Store, f.Store, towns, catalog,
                peerReady: _ => true);
            Require((await coordinator.ExecuteAsync(f.Leader, new LocalDungeonSelectCommand(0))).Accepted, "Select failed");

            var admitted = await coordinator.ExecuteAsync(f.Leader, wireRift);
            Require(admitted.Accepted, admitted.Reason ?? "Harlem party celestial rift admission failed");
            var runs = admitted.Members.Select(m => ((LocalDungeonOutcome)m.Outcome!).Run).ToArray();
            Require(runs.All(r => r.Definition!.ActiveHarlemHellMode == LocalHarlemHellRules.ModeCelestialRift
                && r.Definition.HellRoomX == 2 && r.Definition.HellRoomY == 1 && r.Definition.HellRoomType == 2
                && r.Definition.Rooms.Single(rm => rm.X == 2 && rm.Y == 1).MapId == 313170u),
                "All party members must enter Harlem celestial rift room 313170");
            foreach (var p in f.Players)
            {
                var items = f.Store.Accounts[p.Account.Account].Assets.Items;
                Require(items.Single(i => i.Template.TemplateId == invId).Count == 10u, "Each member must spend 30 invitations");
                Require(items.Single(i => i.Template.TemplateId == stoneId).Count == 3u, "Each member must spend 2 celestial stones");
            }
        }

        // 3) 组队普通刷图 (Field7=0)
        await using (var f = await LocalPartyDungeonCoordinatorTests.Fixture.Create(2))
        {
            foreach (var p in f.Players)
                await p.Change(c => c with { Level = 100 }, f.Store);
            await Give(f, f.Players[0], 40, 5);
            await Give(f, f.Players[1], 40, 5);

            var coordinator = new LocalPartyDungeonCoordinator(f.World, f.Store, f.Store, f.Store, towns, catalog,
                peerReady: _ => true);
            Require((await coordinator.ExecuteAsync(f.Leader, new LocalDungeonSelectCommand(0))).Accepted, "Select failed");

            var admitted = await coordinator.ExecuteAsync(f.Leader, wireNormal);
            Require(admitted.Accepted, admitted.Reason ?? "Harlem party normal admission failed");
            var runs = admitted.Members.Select(m => ((LocalDungeonOutcome)m.Outcome!).Run).ToArray();
            Require(runs.All(r => r.Definition!.ActiveHarlemHellMode == LocalHarlemHellRules.ModeNone
                && r.Definition.HellRoomX is null
                && r.Definition.Rooms.Single(rm => rm.X == 2 && rm.Y == 1).MapId == 313103u),
                "Normal party run must remain ordinary room 313103");
            foreach (var p in f.Players)
                Require(f.Store.Accounts[p.Account.Account].Assets.Items.Single(i => i.Template.TemplateId == invId).Count == 40u,
                    "Normal party run must not debit invitations");
        }
    }

    private static void HarlemHellDropCatalog_Phase2LeaderOnly_AndNoTicketSelfSustainLoop()
    {
        const string hellTable = """
[drop area]
54
[drop epic item list]
1 100060598 19297 100260565 19297
[/drop epic item list]
""";
        string validHash = new string('B', 64);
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
            [LocalHarlemHellRules.EpicSoulItemId] = MakeMat(LocalHarlemHellRules.EpicSoulItemId),
            [LocalHarlemHellRules.SkyCardAlbumItemId] = MakeMat(LocalHarlemHellRules.SkyCardAlbumItemId),
            [LocalHarlemHellRules.HarlemHellCrystalItemId] = MakeMat(LocalHarlemHellRules.HarlemHellCrystalItemId),
            [LocalHarlemHellRules.CelestialStoneBoxItemId] = MakeMat(LocalHarlemHellRules.CelestialStoneBoxItemId),
            [LocalHarlemHellRules.CelestialStoneItemId] = MakeMat(LocalHarlemHellRules.CelestialStoneItemId)
        };

        var catalog = LocalHarlemHellDropCatalog.Parse(hellTable, id => mats.GetValueOrDefault(id))!;

        var phase2Add1 = new LocalDungeonMonster(107010514u, 95, Type: 0, BlocksRoom: true) { HellPhase = 2 };
        var phase2Add2 = new LocalDungeonMonster(107010515u, 95, Type: 0, BlocksRoom: true) { HellPhase = 2 };
        var phase2Leader = new LocalDungeonMonster(107010516u, 95, Type: 2, BlocksRoom: true) { HellPhase = 2 };
        var riftLeader = new LocalDungeonMonster(107000276u, 95, Type: 2, BlocksRoom: true) { HellPhase = 2 };
        var superBoss = new LocalDungeonMonster(LocalHarlemHellRules.SuperRiftBossCode1, 97, Type: 3, BlocksRoom: true);

        var ordRoom = new LocalDungeonRoom(2, 1, 313164, [phase2Add1, phase2Add2, phase2Leader], 0);
        var ordDef = new LocalDungeonDefinition(LocalHarlemHellRules.District9DungeonId, 95, 0, 2, 0, ordRoom)
        {
            Rooms = [ordRoom],
            ActiveHarlemHellMode = LocalHarlemHellRules.ModeOrdinaryHell
        };
        var riftRoom = new LocalDungeonRoom(2, 1, 313170, [phase2Add1, phase2Add2, riftLeader], 0);
        var riftDef = new LocalDungeonDefinition(LocalHarlemHellRules.District9DungeonId, 95, 0, 2, 0, riftRoom)
        {
            Rooms = [riftRoom],
            ActiveHarlemHellMode = LocalHarlemHellRules.ModeCelestialRift
        };
        var superRoom = new LocalDungeonRoom(2, 0, 92689, [superBoss], 0);
        var superDef = new LocalDungeonDefinition(LocalHarlemHellRules.SuperCelestialRiftDungeonId, 95, 0, 2, 0, superRoom)
        {
            Rooms = [superRoom],
            ActiveHarlemHellMode = LocalHarlemHellRules.ModeSuperCelestialRift
        };

        const int runs = 2000;
        int ordCrystals = 0, riftStoneBoxes = 0, superStoneBoxes = 0;
        for (int i = 0; i < runs; i++)
        {
            var runId = new Guid(i + 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1);
            var ordState = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 100, [LocalHarlemHellRules.District9DungeonId])
            {
                Definition = ordDef,
                Room = ordRoom,
                RunId = runId,
                Seed = (uint)(1000 + i)
            };
            // 非主怪 (Type == 0) 不得重复触发深渊奖励
            Require(catalog.Roll(ordState, 401, phase2Add1).IsEmpty, "Ordinary hell Phase 2 non-leader must not roll hell drops");
            Require(catalog.Roll(ordState, 402, phase2Add2).IsEmpty, "Ordinary hell Phase 2 non-leader must not roll hell drops");
            var ordDrops = catalog.Roll(ordState, 403, phase2Leader);
            Require(ordDrops.Any(d => d.Template?.TemplateId == LocalHarlemHellRules.AberrantFragmentItemId && d.StackCount is >= 4 and <= 8),
                "Ordinary hell Phase 2 leader must drop 4..8 Aberrant Fragments");
            if (ordDrops.Any(d => d.Template?.TemplateId == LocalHarlemHellRules.HarlemHellCrystalItemId))
                ordCrystals++;

            var riftState = ordState with { Definition = riftDef, Room = riftRoom };
            Require(catalog.Roll(riftState, 401, phase2Add1).IsEmpty, "Celestial rift Phase 2 non-leader must not roll hell drops");
            var riftDrops = catalog.Roll(riftState, 404, riftLeader);
            if (riftDrops.Any(d => d.Template?.TemplateId == LocalHarlemHellRules.CelestialStoneBoxItemId))
                riftStoneBoxes++;

            var superState = ordState with { Definition = superDef, Room = superRoom };
            var superDrops = catalog.Roll(superState, 405, superBoss);
            if (superDrops.Any(d => d.Template?.TemplateId == LocalHarlemHellRules.CelestialStoneBoxItemId))
                superStoneBoxes++;
        }

        // 哈林深渊晶石(500票)在普通深渊期望返还必须远低于单局15票消耗（0.4% => 2000把约8个，远低于30个即1.5%）
        double ordExpectedTickets = (double)ordCrystals * 500.0 / runs;
        Require(ordExpectedTickets < 7.5, $"Ordinary hell crystal expected tickets/run too high: {ordExpectedTickets:F2} ({ordCrystals}/{runs})");

        // 星空深渊灵石礼袋(20灵石)在星空裂缝期望返还必须严格低于单局1灵石消耗（1.2% => 期望0.24）
        double riftExpectedStones = (double)riftStoneBoxes * 20.0 / runs;
        Require(riftExpectedStones < 0.6, $"Celestial rift stone box expected stones/run too high: {riftExpectedStones:F2} ({riftStoneBoxes}/{runs})");

        // 超·星空裂缝(消耗2灵石)期望返还必须严格低于单局2灵石消耗（2.4% => 期望0.48）
        double superExpectedStones = (double)superStoneBoxes * 20.0 / runs;
        Require(superExpectedStones < 1.0, $"Super rift stone box expected stones/run too high: {superExpectedStones:F2} ({superStoneBoxes}/{runs})");
    }

    private static void SuperCelestialRift_PrefersFreePass_AndMaterialIdsMatchPvf()
    {
        // PVF 实证材料 ID：10305892=异形结晶, 10305893=异形碎片, 10305616=苍穹碎片
        Require(LocalHarlemHellRules.AberrantCrystalItemId == 10305892u, "AberrantCrystalItemId must be 10305892");
        Require(LocalHarlemHellRules.AberrantFragmentItemId == 10305893u, "AberrantFragmentItemId must be 10305893");
        Require(LocalHarlemHellRules.SkyFragmentItemId == 10305616u, "SkyFragmentItemId must be 10305616");

        var maps = new Dictionary<uint, string>
        {
            [92686] = SimpleMap(1001),
            [92687] = SimpleMap(1002),
            [92688] = SimpleMap(1003),
            [92689] = SimpleMap(LocalHarlemHellRules.SuperRiftBossCode1, "[boss]"),
            [92690] = SimpleMap(LocalHarlemHellRules.SuperRiftBossCode2, "[boss]"),
            [92697] = SimpleMap(LocalHarlemHellRules.SuperRiftSpecialBossCode, "[boss]")
        };
        var def = LocalDungeonCatalog.ParseDefinition(
            LocalHarlemHellRules.SuperCelestialRiftDungeonId, SuperRiftDgn, id => maps[id], _ => true,
            mazeIndex: 0, mainline: true, optionalRank: true, isClient110: true)!;
        var applied = LocalHarlemHellRules.ApplyEntry(def, requestedHellMode: 2, seed: 7u);
        var cost = applied.MaterialEntryCost!;
        Require(cost.FreePassItemIds.Contains(LocalHarlemHellRules.SuperCelestialRiftPassItemId),
            "Super Celestial Rift must allow 490013630 free pass");

        string validHash = new string('D', 64);
        var passTpl = new LocalItemTemplate(LocalHarlemHellRules.SuperCelestialRiftPassItemId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 9999, 0, 1, 0xFFFF, validHash);
        var invTpl = new LocalItemTemplate(LocalHarlemHellRules.InvitationItemId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 9999, 0, 1, 0xFFFF, validHash);
        var stoneTpl = new LocalItemTemplate(LocalHarlemHellRules.CelestialStoneItemId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 9999, 0, 1, 0xFFFF, validHash);

        var owner = Guid.NewGuid();
        var character = CashOwlPurchaseTests.Character with { Gameplay = CashOwlPurchaseTests.Character.Gameplay with { Initialized = true } };
        var account = new LocalAccountSnapshot("local", owner, 1, LocalEntryPhase.TownReady, [character], character);
        var empty = new LocalAssetsSnapshot(owner, 1, character.Id, 0, []);

        // 仅持有 1 张超·星空裂缝通行证（无邀请函、无灵石）必须放行且只扣 1 张通行证
        var passOnly = LocalAssetMutations.PlanChange(account, empty, [], [new(passTpl, 2, new(0, 0))], new());
        Require(cost.TryPlanAdmission(passOnly, DateTimeOffset.UtcNow, fatigueAvailable: true, out var passOnlyDebits, out _, out _),
            "490013630 pass alone must admit into Super Celestial Rift");
        Require(passOnlyDebits.Length == 1 && passOnlyDebits[0].Count == 1 && passOnlyDebits[0].InstanceId == passOnly.Items.Single().InstanceId,
            "Pass admission must debit exactly 1 pass");

        // 同时持有通行证与双材料时，必须优先扣通行证，不扣邀请函与星空灵石
        var passAndMats = LocalAssetMutations.PlanChange(account, empty, [],
            [new(passTpl, 1, new(0, 0)), new(invTpl, 100, new(0, 0)), new(stoneTpl, 20, new(0, 0))], new());
        var passAssetId = passAndMats.Items.Single(i => i.Template.TemplateId == LocalHarlemHellRules.SuperCelestialRiftPassItemId).InstanceId;
        Require(cost.TryPlanAdmission(passAndMats, DateTimeOffset.UtcNow, fatigueAvailable: true, out var mixedDebits, out _, out _),
            "Mixed inventory must admit using pass");
        Require(mixedDebits.Length == 1 && mixedDebits[0].InstanceId == passAssetId,
            "Must prefer free pass over invitations and celestial stones");
    }

    private static void Daybreak530_DropsAberrantCrystalAndFragment_WithoutInvitations()
    {
        const string hellTable = """
[drop area]
54
[drop epic item list]
1 100060598 19297 100260565 19297
[/drop epic item list]
""";
        string validHash = new string('E', 64);
        LocalItemTemplate MakeEquip(uint id, LocalItemKind kind)
            => new(id, kind, 9, 40, kind == LocalItemKind.Weapon ? (ushort)12 : (ushort)14, 1, 35, 95, 0xFFFF, validHash);
        LocalItemTemplate MakeMat(uint id)
            => new(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 9999, 0, 1, 0xFFFF, validHash);

        var mats = new Dictionary<uint, LocalItemTemplate>
        {
            [100060598u] = MakeEquip(100060598u, LocalItemKind.Weapon),
            [100260565u] = MakeEquip(100260565u, LocalItemKind.Equipment),
            [LocalHarlemHellRules.AberrantCrystalItemId] = MakeMat(LocalHarlemHellRules.AberrantCrystalItemId),
            [LocalHarlemHellRules.AberrantFragmentItemId] = MakeMat(LocalHarlemHellRules.AberrantFragmentItemId),
            [LocalHarlemHellRules.InvitationItemId] = MakeMat(LocalHarlemHellRules.InvitationItemId)
        };

        var catalog = LocalHarlemHellDropCatalog.Parse(hellTable, id => mats.GetValueOrDefault(id))!;
        var boss = new LocalDungeonMonster(LocalHarlemHellRules.DaybreakBossCode, 95, Type: 3, BlocksRoom: true);
        var trash = new LocalDungeonMonster(107001269u, 95, Type: 0, BlocksRoom: true);
        var room = new LocalDungeonRoom(3, 2, 41207, [boss], 0);
        var def = new LocalDungeonDefinition(LocalHarlemHellRules.DaybreakDungeonId, 95, 0, 3, 2, room)
        {
            BasisLevel = 95,
            Difficulty = 3,
            Rooms = [room],
            ActiveHarlemHellMode = LocalHarlemHellRules.ModeNone
        };

        uint[] validCrystalCounts = [50u, 55u, 60u, 65u, 70u, 75u, 100u];
        int epicDrops = 0;
        for (int i = 0; i < 300; i++)
        {
            var state = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 49, [LocalHarlemHellRules.DaybreakDungeonId])
            {
                Definition = def,
                Room = room,
                RunId = new Guid(i + 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2),
                Seed = (uint)(2000 + i)
            };

            Require(catalog.RollLevelingInvitationDrop(state, 402, boss) is null,
                "Daybreak (530) boss must NOT roll leveling invitation drops (3330)");
            Require(catalog.Roll(state, 403, trash).IsEmpty,
                "Daybreak (530) non-boss must not trigger boss crystal loot");

            var drops = catalog.Roll(state, 402, boss);
            var crystal = drops.SingleOrDefault(d => d.Template?.TemplateId == LocalHarlemHellRules.AberrantCrystalItemId);
            var fragment = drops.SingleOrDefault(d => d.Template?.TemplateId == LocalHarlemHellRules.AberrantFragmentItemId);
            Require(crystal is not null && validCrystalCounts.Contains(crystal.StackCount),
                $"Daybreak boss must drop valid PVF Aberrant Crystal tier, got {crystal?.StackCount}");
            Require(fragment is not null && fragment.StackCount is >= 10 and <= 20,
                $"Daybreak boss must drop 10..20 Aberrant Fragments, got {fragment?.StackCount}");
            Require(!drops.Any(d => d.Template?.TemplateId == LocalHarlemHellRules.InvitationItemId),
                "Daybreak boss must not drop invitations");
            if (drops.Any(d => d.Template?.TemplateId is 100060598u or 100260565u))
                epicDrops++;
        }

        Require(epicDrops is >= 10 and <= 60, $"Daybreak Lv95 epic rate should be ~10% over 300 runs, got {epicDrops}/300");
    }

    private static void Tayberrs_EntryCost_AndBossDrops_MatchPvf()
    {
        var normalCost = LocalHarlemHellRules.TayberrsMaterialEntryCost(LocalHarlemHellRules.TayberrsNormalDungeonId)!;
        Require(normalCost.MaterialItemId == LocalHarlemHellRules.RefinedTerraniumItemId && normalCost.MaterialCount == 1u,
            "Tayberrs normal must require 1 Refined Terranium (10158964)");
        var singleCost = LocalHarlemHellRules.TayberrsMaterialEntryCost(LocalHarlemHellRules.TayberrsSingleDungeonId)!;
        Require(singleCost.MaterialItemId == LocalHarlemHellRules.RefinedTerraniumItemId && singleCost.MaterialCount == 1u,
            "Tayberrs single must require 1 Refined Terranium (10158964)");
        var guideCost = LocalHarlemHellRules.TayberrsMaterialEntryCost(LocalHarlemHellRules.TayberrsGuideDungeonId)!;
        Require(guideCost.MaterialItemId == LocalHarlemHellRules.TerraniumItemId && guideCost.MaterialCount == 6u,
            "Tayberrs guide must require 6 Terranium (10158700)");
        Require(LocalHarlemHellRules.TayberrsMaterialEntryCost(530u) is null, "Non-Tayberrs must return null cost");

        const string hellTable = """
[drop area]
54
[drop epic item list]
1 100060598 19297 100260565 19297
[/drop epic item list]
""";
        string validHash = new string('F', 64);
        LocalItemTemplate MakeEquip(uint id, LocalItemKind kind)
            => new(id, kind, 9, 40, kind == LocalItemKind.Weapon ? (ushort)12 : (ushort)14, 1, 35, 95, 0xFFFF, validHash);
        LocalItemTemplate MakeMat(uint id)
            => new(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 9999, 0, 1, 0xFFFF, validHash);

        var mats = new Dictionary<uint, LocalItemTemplate>
        {
            [100060598u] = MakeEquip(100060598u, LocalItemKind.Weapon),
            [100260565u] = MakeEquip(100260565u, LocalItemKind.Equipment),
            [LocalHarlemHellRules.SkyFragmentItemId] = MakeMat(LocalHarlemHellRules.SkyFragmentItemId),
            [LocalHarlemHellRules.SkyWishItemId] = MakeMat(LocalHarlemHellRules.SkyWishItemId),
            [LocalHarlemHellRules.CelestialStoneItemId] = MakeMat(LocalHarlemHellRules.CelestialStoneItemId),
            [LocalHarlemHellRules.CelestialRiftRawStoneItemId] = MakeMat(LocalHarlemHellRules.CelestialRiftRawStoneItemId),
            [LocalHarlemHellRules.SkyCardAlbumItemId] = MakeMat(LocalHarlemHellRules.SkyCardAlbumItemId),
            [LocalHarlemHellRules.InvitationItemId] = MakeMat(LocalHarlemHellRules.InvitationItemId)
        };
        var catalog = LocalHarlemHellDropCatalog.Parse(hellTable, id => mats.GetValueOrDefault(id))!;

        var boss = new LocalDungeonMonster(59101u, 130, Type: 3, BlocksRoom: true);
        var room = new LocalDungeonRoom(5, 0, 292104948u, [boss], 0);
        foreach (var (dgnId, expFrag, expWish, expStone) in new (uint, uint, uint, uint)[]
        {
            (LocalHarlemHellRules.TayberrsNormalDungeonId, 30u, 10u, 2u),
            (LocalHarlemHellRules.TayberrsSingleDungeonId, 24u, 8u, 2u),
            (LocalHarlemHellRules.TayberrsGuideDungeonId, 18u, 6u, 1u)
        })
        {
            var def = new LocalDungeonDefinition(dgnId, 95, 0, 5, 0, room) { BasisLevel = 130, Difficulty = 2, Rooms = [room] };
            var state = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 45, [dgnId])
            {
                Definition = def, Room = room, RunId = Guid.NewGuid(), Seed = 777u
            };
            Require(catalog.RollLevelingInvitationDrop(state, 402, boss) is null, $"Tayberrs {dgnId} must not drop leveling invitations");
            var drops = catalog.Roll(state, 402, boss);
            Require(drops.Single(d => d.Template?.TemplateId == LocalHarlemHellRules.SkyFragmentItemId).StackCount == expFrag,
                $"Tayberrs {dgnId} Sky Fragment mismatch");
            Require(drops.Single(d => d.Template?.TemplateId == LocalHarlemHellRules.SkyWishItemId).StackCount == expWish,
                $"Tayberrs {dgnId} Sky Wish mismatch");
            Require(drops.Single(d => d.Template?.TemplateId == LocalHarlemHellRules.CelestialStoneItemId).StackCount == expStone,
                $"Tayberrs {dgnId} Celestial Stone mismatch");
        }
    }

    private static async Task AssaultMode_ProtocolAndDailyRotation_MatchesDNF()
    {
        // N1524: 5B [normalClears, hiddenClears, weekday, 0, 0]
        byte[] n1524 = Client110DungeonPackets.AssaultModeDailyInfoN1524(2, 0, 6);
        Require(n1524.SequenceEqual(new byte[] { 2, 0, 6, 0, 0 }), "N1524 must encode 5B layout");

        // C1539: 4B U32(baseDungeonId)
        byte[] c1539 = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(c1539, LocalHarlemHellRules.AssaultNormalBaseDungeonId);
        Require(Client110DungeonPackets.ReadAssaultModeSelect(c1539) == 7300u, "C1539 must decode 7300");

        // ACK1539: 9B accepted / 3B rejected
        byte[] ackOk = Client110DungeonPackets.AssaultModeSelectAccepted(7328u);
        Require(ackOk.Length == 9 && ackOk[0] == 1 && BinaryPrimitives.ReadUInt32LittleEndian(ackOk.AsSpan(1, 4)) == 7328u
            && BinaryPrimitives.ReadUInt32LittleEndian(ackOk.AsSpan(5, 4)) == 0u, "ACK1539 accepted must be 9B");
        byte[] ackFail = Client110DungeonPackets.AssaultModeSelectRejected(0xEC);
        Require(ackFail.Length == 3 && ackFail[0] == 0 && BinaryPrimitives.ReadUInt16LittleEndian(ackFail.AsSpan(1, 2)) == 0xEC,
            "ACK1539 rejected must be 3B");

        // Target rotation checks (normal 5 maps, hidden 6 maps by weekday 0..6)
        for (uint seed = 0; seed < 10; seed++)
        {
            uint target = LocalHarlemHellRules.SelectAssaultTargetDungeon(7300u, 3, seed)!.Value;
            Require(LocalHarlemHellRules.IsAssaultNormalDungeon(target), $"7300 must map to normal assault map, got {target}");
        }
        Require(LocalHarlemHellRules.SelectAssaultTargetDungeon(7327u, 0, 0) == 7326u, "Sunday hidden assault must be 7326");
        Require(LocalHarlemHellRules.SelectAssaultTargetDungeon(7327u, 1, 0) == 7320u, "Monday hidden assault must be 7320");
        Require(LocalHarlemHellRules.SelectAssaultTargetDungeon(7327u, 2, 0) == 7321u, "Tuesday hidden assault must be 7321");
        Require(LocalHarlemHellRules.SelectAssaultTargetDungeon(7327u, 3, 0) == 7323u, "Wednesday hidden assault must be 7323");
        Require(LocalHarlemHellRules.SelectAssaultTargetDungeon(7327u, 4, 0) == 7324u, "Thursday hidden assault must be 7324");
        Require(LocalHarlemHellRules.SelectAssaultTargetDungeon(7327u, 5, 0) == 7325u, "Friday hidden assault must be 7325");
        Require(LocalHarlemHellRules.SelectAssaultTargetDungeon(7327u, 6, 0) == 7326u, "Saturday hidden assault must be 7326");
        Require(LocalHarlemHellRules.SelectAssaultTargetDungeon(9999u, 1, 0) is null, "Unknown base dungeon must return null");

        // Daily persistence + 06:00 Beijing reset check
        var store = new InMemoryClient110AdvancedDungeonStore();
        var day1 = new DateTimeOffset(2027, 1, 2, 10, 0, 0, TimeSpan.FromHours(8)); // Saturday 10:00 BJT
        var (_, wd1) = LocalHarlemHellRules.CurrentAssaultDayAndWeekday(day1);
        Require(wd1 == 6, $"Expected Saturday(6), got {wd1}");

        var s0 = await LocalHarlemHellRules.ReadAssaultStateAsync(store, "acc_assault", 11, day1);
        Require(s0.NormalClears == 0 && s0.HiddenClears == 0, "Initial assault state must be 0/0");
        var s1 = await LocalHarlemHellRules.RecordAssaultClearAsync(store, "acc_assault", 11, 7328u, day1);
        var s2 = await LocalHarlemHellRules.RecordAssaultClearAsync(store, "acc_assault", 11, 7330u, day1);
        var s3 = await LocalHarlemHellRules.RecordAssaultClearAsync(store, "acc_assault", 11, 7332u, day1);
        var s4 = await LocalHarlemHellRules.RecordAssaultClearAsync(store, "acc_assault", 11, 7326u, day1);
        Require(s1.NormalClears == 1 && s2.NormalClears == 2 && s3.NormalClears == 3 && s4.HiddenClears == 1,
            "Assault clears must accumulate across normal and hidden dungeons");

        // Next day after 06:00 BJT resets counts to 0
        var day2 = new DateTimeOffset(2027, 1, 3, 6, 1, 0, TimeSpan.FromHours(8)); // Sunday 06:01 BJT
        var (_, wd2) = LocalHarlemHellRules.CurrentAssaultDayAndWeekday(day2);
        Require(wd2 == 0, $"Expected Sunday(0), got {wd2}");
        var sNext = await LocalHarlemHellRules.ReadAssaultStateAsync(store, "acc_assault", 11, day2);
        Require(sNext.NormalClears == 0 && sNext.HiddenClears == 0, "Assault counts must reset after 06:00 BJT");
    }

    private static void AssaultMode_BossDrops_AndCatalogInclusion()
    {
        const string hellTable = """
[drop area]
54
[drop epic item list]
1 100060598 19297
[/drop epic item list]
""";
        string validHash = new string('A', 64);
        LocalItemTemplate MakeMat(uint id)
            => new(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 9999, 0, 1, 0xFFFF, validHash);
        var mats = new Dictionary<uint, LocalItemTemplate>
        {
            [LocalHarlemHellRules.DarkPassageProofItemId] = MakeMat(LocalHarlemHellRules.DarkPassageProofItemId),
            [LocalHarlemHellRules.UsefulJunkItemId] = MakeMat(LocalHarlemHellRules.UsefulJunkItemId),
            [LocalHarlemHellRules.InvitationItemId] = MakeMat(LocalHarlemHellRules.InvitationItemId)
        };
        var catalog = LocalHarlemHellDropCatalog.Parse(hellTable, id => mats.GetValueOrDefault(id))!;

        var boss = new LocalDungeonMonster(70001u, 98, Type: 3, BlocksRoom: true);
        var room = new LocalDungeonRoom(4, 2, 73280u, [boss], 0);
        foreach (var (dgnId, minProof, maxProof) in new (uint, uint, uint)[] { (7328u, 18u, 24u), (7326u, 40u, 50u) })
        {
            var def = new LocalDungeonDefinition(dgnId, 95, 0, 4, 2, room) { BasisLevel = 98, Difficulty = 0, Rooms = [room] };
            var state = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 49, [dgnId])
            {
                Definition = def, Room = room, RunId = Guid.NewGuid(), Seed = 1234u
            };
            Require(catalog.RollLevelingInvitationDrop(state, 402, boss) is null, $"Assault {dgnId} must not drop invitations");
            var drops = catalog.Roll(state, 402, boss);
            var proof = drops.Single(d => d.Template?.TemplateId == LocalHarlemHellRules.DarkPassageProofItemId);
            var junk = drops.Single(d => d.Template?.TemplateId == LocalHarlemHellRules.UsefulJunkItemId);
            Require(proof.StackCount >= minProof && proof.StackCount <= maxProof,
                $"Assault {dgnId} DarkPassageProof out of range: {proof.StackCount}");
            Require(junk.StackCount >= 12 && junk.StackCount <= 30,
                $"Assault {dgnId} UsefulJunk out of range: {junk.StackCount}");
        }

        // Verify IncludeClient110TayberrsAndAssault includes all 3 Tayberrs + 11 Assault dungeons
        const string legendWdm = """
[dungeon]
291100320 [is clear quest] 6116
291100322 [is clear quest] 6116
5349 [is clear quest] 6116
[/dungeon]
""";
        var worlds = new Dictionary<int, string> { [45] = legendWdm, [49] = "[dungeon]\n[/dungeon]" };
        var dgnIndex = new Dictionary<long, string>
        {
            [291100320] = "t1", [291100322] = "t2", [5349] = "t3"
        };
        foreach (uint aid in LocalHarlemHellRules.AllAssaultDungeonIds) dgnIndex[aid] = "a";
        var dest = new HashSet<uint>();
        LocalMainlineDungeonCatalog.IncludeClient110TayberrsAndAssault(worlds, dgnIndex, dest);
        Require(dest.Contains(291100320u) && dest.Contains(291100322u) && dest.Contains(5349u),
            "Catalog must include all 3 Tayberrs dungeons");
        foreach (uint aid in LocalHarlemHellRules.AllAssaultDungeonIds)
            Require(dest.Contains(aid), $"Catalog must include assault dungeon {aid}");
    }
}
