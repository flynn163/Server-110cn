using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110Feedback20261209Tests
{
    private const string ValidHash = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN R10 Solidaris BlueNote 100003401 3-layer Boss sequence clears only in 100009841 and advances Q21234", SolidarisBirdieThreeLayerBoss);
        yield return ("110CN R6 activity 2514 and R14 TownNpcPlacements EOF [NPC] stay isolated from 100-cap", Activity2514AndEofNpcPlacementIsolation);
        yield return ("110CN R13 Extended Personal Cargo 2 (0x31) 15-stage cash upgrade, slot validation and FormatVersion 14 schema", ExtendedCargoTwoUpgradeAndSchema);
        string? pvf = Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        string? profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if (!string.IsNullOrWhiteSpace(pvf) && !string.IsNullOrWhiteSpace(profile))
            yield return ("110CN Bastet native C36 returns from Interdimensional Ruins", () => BastetNativeReturn(pvf, profile));
        yield return ("110CN real Script.pvf probe for all 2026-12-09 feedback fixes (R6/R7/R10/R12/R13/R14)", RealPvfAllFeedbackFixesProbe);
    }


    private static Task BastetNativeReturn(string pvf, string profile)
    {
        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var routes = new LocalTownRoutes(provider) { RelaxedClient110QuestGates = true };
        routes.Prepare();
        var gate = routes.RoomEntryPoint;
        var entry = new LocalTownPoint(38, 1, 560, 260, 5);
        var ruins = new LocalTownPoint(107, 0, 916, 224, 5);
        const uint bastet = 400001081;
        var home = new LocalCharacter(1, 0, "Hero", 0, 110, 0, 1,
            new(ImmutableDictionary<string, long>.Empty), 38, 1, entry.X, entry.Y, 5, 0, "");
        var actor = home with { Town = ruins.Town, Area = ruins.Area, X = ruins.X, Y = ruins.Y };
        var previous = new LocalSceneTransition(home.Id, entry, ruins, false) { TargetNpcId = bastet };

        Check.True(routes.AllowsNpcWarp(home, entry, ruins, bastet), "Existing entry must continue to work.");
        // The normal 110CN C36 carries no destination NPC for the return.
        Check.Equal(gate, routes.ResolveTransition(actor, ruins, gate));
        Check.Equal(entry, routes.ResolveTransition(actor, ruins, entry, previous));
        Check.True(routes.ResolveTransition(actor, ruins, entry, previous with { CharacterId = 2 }) is null);
        Check.True(routes.ResolveTransition(actor, ruins, entry, previous with { TargetNpcId = 400001082 }) is null);
        Check.True(routes.ResolveTransition(actor, ruins, entry) is null);
        Check.True(routes.ResolveTransition(actor, ruins, gate with { X = ushort.MaxValue }) is null);
        Check.True(routes.ResolveTransition(actor, ruins, gate with { Direction = 8 }) is null);
        return Task.CompletedTask;
    }

    private static Task SolidarisBirdieThreeLayerBoss()
    {
        var baseRoom = new LocalDungeonRoom(0, 0, 100009837u, [new(109016112u, 110, 0, true)], 0)
        {
            CinematicInterlude = new LocalDungeonRoom(0, 0, 100009843u,
            [
                new(109016098u, 110, 0, true),
                new(109015804u, 110, 3, false) { Dummy = true }
            ], 0),
            CinematicLayer = new LocalDungeonRoom(0, 0, 100009841u,
            [
                new(109016098u, 110, 3, true),
                new(109016098u, 110, 0, false)
            ], 0)
        };
        var startRoom = new LocalDungeonRoom(0, 1, 100009836u, [], 0);
        var def = new LocalDungeonDefinition(
            100003401u, 110, 0, 0, 0, startRoom)
        {
            Rooms = [startRoom, baseRoom],
            ResourceHash = ValidHash,
            Client110RelaxedStory = true,
            QuestConnections = [21234]
        };

        Check.True(LocalWisdomStory.SolidarisBirdieSequence(def, baseRoom), "SolidarisBirdieSequence should match");
        Check.True(LocalWisdomStory.Layer(def, baseRoom), "Layer should match SolidarisBirdieSequence");
        var layout = LocalDungeonNavigation.LayoutFor(def);
        Check.Equal(5, layout.ActorCount);
        var combatRooms = LocalWisdomStory.CombatRooms(def).ToArray();
        Check.True(combatRooms.Any(r => r.MapId == 100009843u), "CombatRooms must include interlude 100009843");
        Check.True(combatRooms.Any(r => r.MapId == 100009841u), "CombatRooms must include final boss layer 100009841");

        var runBase = new LocalDungeonState(
            Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 1, [], def, 0)
        {
            RunId = Guid.NewGuid(),
            ActorFirst = 402,
            Room = baseRoom,
            Visited = [(0, 0)]
        };
        ushort baseOff = LocalDungeonNavigation.ActorBase(runBase);
        ushort interludeOff = LocalDungeonNavigation.ActorBase(runBase with { Room = baseRoom.CinematicInterlude });
        ushort finalOff = LocalDungeonNavigation.ActorBase(runBase with { Room = baseRoom.CinematicLayer });
        Check.Equal((ushort)(baseOff + 1), interludeOff);
        Check.Equal((ushort)(interludeOff + 2), finalOff);

        // Phase 1 in interlude 100009843 must resolve Room -> interlude and NEVER trigger premature clear
        var runInterlude = runBase with
        {
            InCinematicLayer = true,
            InCinematicInterlude = true,
            DeadActors = [interludeOff]
        };
        Check.Equal(100009843u, LocalWisdomStory.Room(runInterlude).MapId);
        Check.True(!LocalDungeonCombatRules.DungeonClearEvidence(runInterlude, baseRoom.CinematicInterlude!, false),
            "Interlude Phase 1 kill must not prematurely clear dungeon");

        // Phase 2 in final layer 100009841 must resolve Room -> 100009841 and trigger DungeonClearEvidence on Boss kill
        var runFinal = runBase with
        {
            InCinematicLayer = true,
            InCinematicInterlude = false,
            InitializedLayers = [(0, 0)],
            DeadActors = [finalOff]
        };
        Check.Equal(100009841u, LocalWisdomStory.Room(runFinal).MapId);
        Check.True(LocalDungeonCombatRules.DungeonClearEvidence(runFinal, baseRoom.CinematicLayer!, false),
            "Final layer 100009841 Boss kill must trigger dungeon clear");
        return LocalDungeonSettlementTests.BlueNoteCombat(def, baseRoom);
    }

    private static Task Activity2514AndEofNpcPlacementIsolation()
    {
        Check.True(Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds.Contains((ushort)2514));
        Check.True(LocalServerActivities.IsActive(2514, isClient110: true));
        Check.True(!LocalServerActivities.IsActive(2514, isClient110: false));

        // 110CN WestCoastAllianceCamp/WestCoast.map omits [/NPC] at EOF
        const string eofUnclosedNpcMap = "[type]\n`[normal]`\n[NPC]\n144 `[left]` 1720 140 0 146 `[left]` 803 145 0\n";
        Check.Equal(0, TownNpcPlacements.Read(eofUnclosedNpcMap, isClient110: false).Length);
        var parsed110 = TownNpcPlacements.Read(eofUnclosedNpcMap, isClient110: true);
        Check.Equal(2, parsed110.Length);
        Check.Equal(144u, parsed110[0].Id);
        Check.Equal((ushort)1720, parsed110[0].X);

        // Trailing tag after unclosed [NPC] must stay rejected even on 110CN
        const string malformedWithTrailingTag = "[NPC]\n144 `[left]` 1720 140 0\n[sound]\n`BGM`\n[/sound]\n";
        Check.Equal(0, TownNpcPlacements.Read(malformedWithTrailingTag, isClient110: true).Length);
        return Task.CompletedTask;
    }

    private static Task ExtendedCargoTwoUpgradeAndSchema()
    {
        const string templateText = """
            [name]
            `金库 2 升级工具`
            [explain]
            `可以使金库 2 的空间增加到40格， 最大上限为264格。`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[trade]`
            [minimum level]
            1
            [icon]
            `Item/stackable/cash.img` 2
            [stackable type]
            `[etc]` 0
            [move wav]
            `SCRAP_TOUCH`
            [impossible contents]
            `gift`
            [/impossible contents]
            """;
        var rows = string.Join(" ", LocalCashCargoRules.ExtendedStages.Select((s, i) =>
            $"{s.Commodity} {s.TemplateId} 1 0 0 {(i == 0 ? 9000 : 18000)} `金库空间增加16格` 0 0"));
        string script = $"[item etc]\n{rows}\n[/item etc]\n";
        var defs = LocalCashCargoRules.ExtendedStages.ToDictionary(s => s.TemplateId, _ => templateText);

        // 100-cap parser must NOT emit extended cargo 2 offers
        Check.Equal(0, LocalCashCargoCatalog.Parse(script, defs, includeExtendedStages: false).Length);
        var offers110 = LocalCashCargoCatalog.Parse(script, defs, includeExtendedStages: true);
        Check.Equal(15, offers110.Length);

        var ch = new LocalCharacter(1, 0, "Hero", 0, 110, 0, 1, new(ImmutableDictionary<string, long>.Empty), 38, 1, 560, 260, 5, 0, "");
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [ch], ch) { Cera = 400000 };
        var assets = new LocalAssetsSnapshot(account.OwnerGuid, 1, ch.Id, 1, [])
        {
            Cera = 400000,
            PersonalCargoCapacity = 152,
            ExtendedPersonalCargoCapacity = 8
        };

        // Skipping stage 1 (buying 106379 while at capacity 8) must be rejected
        bool skippedRejected = false;
        try { _ = LocalCashCargoRules.PlanExtendedPurchase(account, assets, offers110[1]); }
        catch (InvalidDataException) { skippedRejected = true; }
        Check.True(skippedRejected, "Skipping extended cargo stage must fail");

        // All 15 sequential upgrades: 8 -> 40 -> 56 -> ... -> 264
        foreach (var offer in offers110)
        {
            var next = LocalCashCargoRules.PlanExtendedPurchase(account, assets, offer);
            Check.Equal(offer.TargetExtendedPersonalCargoCapacity, next.ExtendedPersonalCargoCapacity);
            Check.Equal(assets.Cera - offer.Cera, next.Cera);
            LocalCashCargoRules.ValidateTransition(account, assets, ch, next);
            account = account with { Cera = next.Cera };
            assets = next;
        }
        Check.Equal((ushort)264, assets.ExtendedPersonalCargoCapacity);

        // Schema FormatVersion 14 must include extended_cargo_capacity and slot 0..263 for location 49
        Check.True(MySqlSchemaMigrations.FormatVersion >= 14);
        var tables = MySqlSchemaDefinition.ForModule("local-entry");
        var charTable = tables.Single(t => t.Name == "local_entry_characters");
        Check.True(charTable.CreateSql.Contains("`extended_cargo_capacity` bigint NOT NULL DEFAULT '8'", StringComparison.Ordinal));
        Check.True(charTable.CreateSql.Contains("`local_entry_characters_chk_28` CHECK ((`extended_cargo_capacity` between 8 and 264))", StringComparison.Ordinal));
        var itemTable = tables.Single(t => t.Name == "local_item_assets");
        Check.True(itemTable.CreateSql.Contains("((`location` = 49) and (`slot` between 0 and 263))", StringComparison.Ordinal));
        var weaponTable = tables.Single(t => t.Name == "local_weapon_assets");
        Check.True(weaponTable.CreateSql.Contains("((`location` = 49) and (`slot` between 0 and 263))", StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    private static Task RealPvfAllFeedbackFixesProbe()
    {
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);

        // R6: Town 107/0 <-> Home dynamic NPC warp for 400001081
        var townRoutes = new LocalTownRoutes(provider) { RelaxedClient110QuestGates = true };
        townRoutes.Prepare();
        var chHome = new LocalCharacter(1, 0, "Hero", 0, 110, 0, 1, new(ImmutableDictionary<string, long>.Empty), 38, 1, 560, 260, 5, 0, "");
        Check.True(townRoutes.AllowsNpcWarp(chHome, new(38, 1, 560, 260, 5), new(107, 0, 916, 224, 5), 400001081));
        Check.True(townRoutes.AllowsNpcWarp(chHome with { Town = 107, Area = 0, X = 916, Y = 224 }, new(107, 0, 916, 224, 5), new(38, 1, 560, 260, 5), 400001081));

        // Dr Lee's secret room NPC offers a move back to the hall and a separate enter-town action.
        var secret = chHome with { Town = 122, Area = 0, X = 510, Y = 263 };
        var from = LocalTownRules.Point(secret);
        var hall = new LocalTownPoint(121, 0, 358, 270, 5);
        Check.True(townRoutes.AllowsNpcWarp(secret, from, hall, 400001092), "Dr Lee must return from the secret room to the hall");
        Check.True(townRoutes.AllowsNpcWarp(secret with { Town = 121, X = 358, Y = 270 }, hall, from, 400001093));
        Check.True(!townRoutes.AllowsNpcWarp(secret, from, hall with { Y = 269 }, 400001092));
        Check.True(!townRoutes.AllowsNpcWarp(secret, from, hall, 400001114));
        Check.True(!townRoutes.AllowsNpcWarp(secret with { Level = 16 }, from, hall, 400001092));
        Check.True(!townRoutes.AllowsNpcWarp(chHome, new(38, 1, 560, 260, 5), hall, 400001092));

        // R7: Q8662 Board NPC 15 resolves to HendonMyre 39/0 (838, 156)
        var quests = new LocalQuestCatalog(provider);
        quests.Prepare();
        var q8662 = quests.Get(8662)!;
        Check.True(q8662.NpcRangeTarget is { NpcId: 15, Town: 39, Area: 0, X: 838, Y: 156 });
        var ch39 = chHome with { Town = 39, Area = 0, X = 838, Y = 156 };
        Check.True(townRoutes.HasNpc(ch39, q8662.NpcRangeTarget!));
        Check.True(LocalQuestTownRange.InRange(ch39, q8662));

        // R12: Fiendwar Mask Knight 618 <-> 619 (Town 38/0 <-> 55/0)
        var ch38NoQ = chHome with { Town = 38, Area = 0, X = 2092, Y = 220 };
        Check.True(!townRoutes.AllowsNpcWarp(ch38NoQ, new(38, 0, 2092, 220, 5), new(55, 0, 862, 345, 5), 619));
        var q8665 = quests.Get(8665)!;
        var ch38WithQ = ch38NoQ with { Gameplay = ch38NoQ.Gameplay with { Quests = ch38NoQ.Gameplay.Quests with { Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(8665, new(q8665.Hash, [1], ImmutableHashSet<string>.Empty)) } } };
        Check.True(townRoutes.AllowsNpcWarp(ch38WithQ, new(38, 0, 2092, 220, 5), new(55, 0, 862, 345, 5), 619));
        Check.True(townRoutes.AllowsNpcWarp(ch38WithQ with { Town = 55, Area = 0, X = 862, Y = 345 }, new(55, 0, 862, 345, 5), new(38, 0, 2092, 220, 5), 618));
        Check.True(townRoutes.AllowsNpcWarp(ch38NoQ with { Town = 55, Area = 0, X = 862, Y = 345 }, new(55, 0, 862, 345, 5), new(38, 0, 2092, 220, 5), 618));

        // R14: Abelro NPC 144 in Town 40/0 (both base and Q12151 Alliance Camp)
        var commerce = new LocalCommerceCatalog(provider);
        commerce.Prepare();
        var ch40 = chHome with { Town = 40, Area = 0, X = 1720, Y = 140 };
        commerce.RequireNpc(ch40, 144);
        commerce.RequireNpc(ch40 with { Gameplay = ch40.Gameplay with { Quests = ch40.Gameplay.Quests with { Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(12151, 1) } } }, 144);

        // R13: All 15 extended cargo 2 SKUs present in 110CN cash catalog
        foreach (var stage in LocalCashCargoRules.ExtendedStages)
        {
            var offer = commerce.ResolveCash(chHome, stage.Commodity);
            Check.Equal(stage.TemplateId, offer.TemplateId);
            Check.Equal(stage.Capacity, offer.TargetExtendedPersonalCargoCapacity);
        }

        // R10: Solidaris BlueNote 100003401 (Q21234) real PVF 3-layer Boss room
        var dungeons = new LocalDungeonCatalog(provider, quests);
        var def3401 = dungeons.PreparedDefinitions().Single(d => d.Id == 100003401u && d.QuestConnections.Contains((ushort)21234));
        var bossRoom = def3401.Rooms.Single(r => r.X == 0 && r.Y == 0);
        Check.True(LocalWisdomStory.SolidarisBirdieSequence(def3401, bossRoom));
        Check.Equal(100009837u, bossRoom.MapId);
        Check.Equal(100009843u, bossRoom.CinematicInterlude!.MapId);
        Check.Equal(100009841u, bossRoom.CinematicLayer!.MapId);
        Check.True(bossRoom.CinematicLayer.Monsters.Any(m => m.Code == 109016098u && m.Type == 3 && m.BlocksRoom && !m.Dummy));
        return Task.CompletedTask;
    }
}

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task BlueNoteCombat(LocalDungeonDefinition definition, LocalDungeonRoom room)
    {
        var quest = LocalQuestCatalog.Parse(21234, "[grade]\n`[epic]`\n[job]\n`[all]`\n[level]\n110 10000\n[type]\n`[clear map]`\n[sub type]\n-1\n[int data]\n100009841\n[/int data]\n[dungeon info]\n100003401 -1\n[/dungeon info]");
        var quests = new LocalGameplayRulesTests.QuestCatalog(quest);
        var store = new SqliteStateStore(Path.Combine(Program.Work, "blue-note-" + Guid.NewGuid().ToString("N") + ".db"));
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using (var write = await store.PrepareLoginAsync(Guid.NewGuid(), default)) { write.Commit(); account = write.Proposed; }
        using (var write = await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.CharacterList }, false, default))
        { write.Commit(); account = write.Proposed; }
        var template = new LocalEntryTests.SyntheticTemplates().Get(0)! with
        {
            Gameplay = new([], new(0, 110, 0, 0x21, 156, 156, 0, 10000, 8000), LocalQuestState.Empty with { Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(quest.Id, new(quest.Hash, [1], [])) }, true)
        };
        using (var write = await store.PrepareCreateAsync(account, "BlueNote", template, 1, default)) { write.Commit(); account = write.Proposed; }
        using (var write = await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.Selected, Selected = account.Characters.Single() }, false, default))
        { write.Commit(); account = write.Proposed; }
        using (var write = await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.TownReady }, false, default))
        { write.Commit(); account = write.Proposed; }
        var assets = await store.ReadAssetsAsync(account, default);
        var run = new LocalDungeonState(account.OwnerGuid, account.Epoch, account.Selected!.Id, LocalDungeonPhase.Ready, 358, [definition.Id], definition, 123)
        {
            RunId = Guid.NewGuid(), Room = room, ActorFirst = 402, InitializedRooms = [(0, 0)], Visited = [(0, 0)], RewardLevel = 1
        };
        CommandContext Context() => new(account.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot), account).Add(typeof(LocalAssetsSnapshot), assets).Add(typeof(LocalDungeonState), run)));
        var navigation = new LocalDungeonExecutor(store, new ExitTowns(), new ExitCatalog(definition), new FoundationExecutor(), store, quests, true);
        var combat = new LocalDungeonCombatExecutor(store, quests, new LocalGameplayRulesTests.ProgressionCatalog(), new Exp(), new FoundationExecutor(), true);
        foreach (ushort sequence in new ushort[] { 1, 2 })
        {
            foreach (var command in new SessionCommand[] { new LocalDungeonMoveCommand(0, 0) { Layer = true, Sequence = sequence }, new LocalDungeonLoadedCommand() })
            {
                var moved = (LocalDungeonOutcome)(await navigation.ExecuteAsync(command, Context(), default)).Outcome!;
                Check.True(moved.Apply, moved.Reason ?? moved.Status);
                run = moved.Run;
                Check.Equal(command is LocalDungeonLoadedCommand, LocalWisdomStory.Loaded(run));
            }
            Check.Equal(sequence == 1 ? 100009843u : 100009841u, run.Scene!.MapId);
            var actor = LocalDungeonNavigation.SceneActorBase(run);
            var report = Death(actor, account.Selected!.Id, rows: 1);
            var effect = await combat.ExecuteAsync(report, Context(), default);
            var outcome = (LocalDungeonCombatOutcome)(effect.Prepared?.Success.Outcome ?? effect.Outcome)!;
            Check.True(effect.Prepared is not null, outcome.Reason ?? outcome.Status);
            using (effect.Prepared!) effect.Prepared!.Commit();
            (account, assets, run) = (outcome.Account, outcome.Assets!, outcome.Run);
            Check.True(run.DeadActors.Contains(actor));
            Check.Equal(sequence == 2, run.DungeonCleared);
            Check.Equal(sequence == 2 ? 0u : 1u, account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining[0]);
            Check.True((await combat.ExecuteAsync(report, Context(), default)).Prepared is null);
        }
        LocalQuestsRules.RequireCompletedDungeonObjective(account.Selected!, assets, quest, quests, run, account);
        var boss = LocalDungeonSettlementRules.ConfirmationTarget(account, assets, run,
            Confirmation(LocalDungeonNavigation.SceneActorBase(run), account.Selected!.Id));
        Check.True(boss is { Code: 109016098, Type: 3, Dummy: false });
    }
}
