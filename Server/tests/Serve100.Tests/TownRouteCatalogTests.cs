using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class TownRouteCatalogTests
{
    // Independent, asset-free PVF grammar fixtures. They do not assert collision
    // geometry or observed client UI, and do not load production/player data.
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Town catalog Seria login inherits the qualified regional street door instead of the room tuple", SeriaRegionalStreetAnchors);
        yield return ("Town catalog Seria room ordinary rows keep six-field grouping and the adjacent wedding destination", SeriaRoomSixFieldRows);
        yield return ("Town catalog Seria ordinary exit follows the remembered region without borrowing menu authority", SeriaRememberedExitRegion);
        yield return ("Town catalog unknown event room exits use only a common qualified street point", SeriaUnknownEventStreetIntersection);
        yield return ("110CN dumpling restaurant NPC round trip preserves the street and rejects unrelated destinations", DumplingRestaurant);
        foreach(var test in TownEpisodeTests.Cases())yield return test;
        yield return ("Town catalog synthetic high towns and areas preserve directed edges and legal signed exit rectangles", DirectedCatalog);
        yield return ("Town catalog area permissions preserve zero levels completed AND OR and forbidden quests", AreaQualifications);
        yield return ("Town catalog ordinary route AND OR close and unsupported conditions never grant unqualified roads", RouteQualifications);
        yield return ("110CN Chester bare level-acc condition closes only its prior road and preserves Sanctuary entry", ChesterSanctuaryRoadBoundary);
        yield return ("Town catalog login uses shared room from valid areas while ordinary room roads require their declared source", SharedRoom);
        yield return ("Town login regional exit missing ambiguous and locked anchors use the qualified resource default", LoginReturns);
        yield return ("Town catalog missing maps unknown destinations and conflicting roads remain isolated gaps", CatalogIsolation);
        yield return ("Town catalog completed phase selects last sorted quest and falls back for missing slots", CompletedPhases);
        yield return ("Town catalog event phases retain only stable roads and completed phase takes priority", EventPhases);
        yield return ("110CN relaxed event roads require the active phase or all event variants", RelaxedEventRoads);
        yield return ("110CN Seon warp gate sentinel requires the exact qualified PVF button", Client110SeonWarpGateSentinel);
        yield return ("Town catalog menu warp composes ordinary area AND OR and levels without route-kind fallback", CatalogMenuQualifications);
        yield return ("Town catalog airship room return menu requires its source resource destination and qualifications", AirshipRoomQualifications);
        yield return ("Town transport dock phases and board variants enforce destination level quest and source permissions", TransportQualifications);
        yield return ("Town transport malformed missing and unknown menu conditions close only the affected menu", TransportInvalidResources);
        yield return ("Town catalog dungeon selectors follow readable PVF areas while area levels and quest permissions remain enforced", DungeonSelectors);
        yield return ("Town catalog dungeon gate return points anchor inside gate and walk-region intersection for C132", DungeonGateReturnPoints);
        yield return ("Special lobby accepts native bare gate and CommonMap root without relaxing qualifications", SpecialLobbyResources);
        yield return ("Town routes and merchant scenes preserve rooted Live event maps and permissions", LiveEventResources);
        yield return ("110CN mixed town NPC blocks keep explicit placements and deny quest-visible actors in routes and shops", MixedNpcPlacements);
        yield return ("110CN malformed and ambiguous NPC suffixes do not authorize partial blocks or affect independent blocks", InvalidMixedNpcPlacements);
        yield return ("Town path resolver prefers literal resources falls back to regional (r) and merges scene diagnostics", RegionalMapFallbackAndMergedSceneDiagnostics);
        yield return ("Town catalog Death Valley episode 75/0 enforces active chapter quests level 95 and closing quest 6066", DeathValleyEpisodeQualifications);
        yield return ("Town catalog geometry and teleport metadata summaries preserve identical route decisions", MetadataSummaryPreservesExactRoutingBehavior);
    }

    internal static LocalTownRoutes DumplingRestaurantRoutes(bool includeHostess = true, bool client110 = true)
    {
        var f=new CatalogFixture();
        f.Towns[38]=f.Towns[38].Replace("`[gate]` 450 234", "`[gate]` 561 234");
        string home=TownNpcPlacements.SeriaRoomMap;
        string venue="map/dfo/2020/5th_viking_pubtycoon/pubtycoon.map";
        f.Towns[38]=f.Towns[38].Replace(CatalogFixture.Path("seria_room"),home);
        f.Maps[home]="[import script]\n`Common/Gate_Seria.map`\n"+f.Maps[CatalogFixture.Path("seria_room")];
        f.Maps["map/common/(r)gate_seria.map"]="[NPC]\n500000035 `[left]` 750 150 0\n[/NPC]\n[virtual movable area]\n468 109 155 250\n[/virtual movable area]";
        f.Towns[127]=$"[area]\n0 `{venue}`\n[permission]\n[need level]\n1\n[/permission]\n`[normal]`\n[/area]";
        f.Maps[venue]="[NPC]\n500000036 `[left]` 1174 310 0\n[/NPC]";
        var roles=new Dictionary<uint,string>{
            [500000035]="[role]\n`[enter town]` 500000036 `[item shop]` 400001497\n[/role]",
            [500000036]="[role]\n`[enter town]` 500000035\n[/role]"};
        if (!includeHostess) roles.Remove(500000035);
        return LocalTownRoutes.ParseCatalog(f.Towns,f.Maps,npcDefinitions:roles,isClient110:client110);
    }

    private static Task DumplingRestaurant()
    {
        var routes=DumplingRestaurantRoutes();
        var street=new LocalTownPoint(38,0,433,311,5);
        var actor=Character(55) with {Town=38,Area=1,X=750,Y=150,RoomReturnPoint=street};
        var source=LocalTownRules.Point(actor);
        var target=new LocalTownPoint(127,0,467,257,5);
        Check.True(routes.AllowsNpcWarp(actor,source,target,500000036));
        Check.True(!routes.AllowsNpcWarp(actor,source,target with {X=468},500000036));
        Check.True(!routes.AllowsNpcWarp(actor,source,target,500000035));
        var inside=actor with {Town=127,Area=0,X=467,Y=257};
        Check.True(routes.AllowsNpcWarp(inside,target,routes.RoomEntryPoint,500000035));
        Check.True(routes.AllowsNpcWarp(inside,target,new(38,1,750,180,5),500000035));
        Check.True(!routes.AllowsNpcWarp(inside,target,new(38,1,32000,30000,5),500000035));
        Check.Equal(street,routes.RoomReturnAfterTravel(inside,routes.RoomEntryPoint));
        var gate=new LocalTownPoint(38,1,561,234,5);
        Check.Equal(gate,routes.ResolveTransition(inside,target,gate));
        Check.Equal(new LocalTownPoint(38,1,544,311,5), routes.ResolveTransition(inside,target,new(38,1,544,311,5)));
        Check.True(routes.ResolveTransition(inside,target,gate with {X=32000}) is null);
        Check.True(routes.ResolveTransition(inside,target,gate with {Direction=4}) is null);
        Check.True(routes.ResolveTransition(inside,target,street) is null);
        Check.True(routes.ResolveTransition(inside with {Level=0},target,gate) is null);
        var previous=new LocalSceneTransition(inside.Id,source,target,false) { TargetNpcId=500000036 };
        var nonGate=source with {Direction=5};
        Check.Equal(nonGate,routes.ResolveTransition(inside,target,nonGate,previous));
        Check.True(routes.ResolveTransition(inside,target,nonGate,previous with {CharacterId=(ushort)(inside.Id+1)}) is null);
        Check.True(routes.ResolveTransition(inside,target,nonGate,previous with {TargetNpcId=500000035}) is null);
        Check.True(routes.ResolveTransition(inside,target,nonGate,previous with {From=street}) is null);
        var missing=DumplingRestaurantRoutes(includeHostess:false);
        Check.True(!missing.AllowsNpcWarp(actor,source,target,500000036));
        Check.True(missing.ResolveTransition(inside,target,gate) is null);
        Check.True(DumplingRestaurantRoutes(client110:false).ResolveTransition(inside,target,gate) is null);
        return Task.CompletedTask;
    }
    private static Task RegionalMapFallbackAndMergedSceneDiagnostics()
    {
        var fixture = new CatalogFixture();
        fixture.Add(119, 0, "gate_dnfaos", map: null, Permission("[need level]\n95\n"), "`[gate]` 474 234");
        fixture.Add(119, 1, "main_dnfaos", Ordinary("0 0 10 10 119 0"), Permission("[need level]\n95\n"));
        fixture.Add(121, 0, "prefer_literal", Ordinary("0 0 10 10 119 1"));
        fixture.Add(122, 0, "never_f", map: null);
        fixture.Maps["map/synthetic/(r)gate_dnfaos.map"] = Ordinary("0 0 10 10 119 1");
        fixture.Maps["map/synthetic/(r)prefer_literal.map"] = Ordinary("0 0 10 10 38 0");
        fixture.Maps["map/synthetic/(f)never_f.map"] = Ordinary("0 0 10 10 38 0");
        var routes = fixture.Parse();
        var lv95 = Character(95);
        var lv94 = Character(94);
        Check.True(routes.AllowsPosition(lv95, Point(119, 0)));
        Check.True(!routes.AllowsPosition(lv94, Point(119, 0)));
        Check.True(routes.AllowsTransition(lv95, Point(119, 0), Point(119, 1)));
        Check.True(routes.AllowsTransition(lv95, Point(119, 1), Point(119, 0)));
        Check.True(!routes.AllowsTransition(lv94, Point(119, 0), Point(119, 1)));
        // Literal map takes precedence over same-directory (r) fallback.
        Check.True(routes.AllowsTransition(lv95, Point(121, 0), Point(119, 1)));
        Check.True(!routes.AllowsTransition(lv95, Point(121, 0), Point(38, 0)));
        // Distinct (f) scene never satisfies a missing literal/(r) resource.
        Check.True(!routes.AllowsPosition(lv95, Point(122, 0)));
        Gap(routes, 122, 0, "never_f");

        // Verify map path deduplication across routing and NPC placement diagnostics.
        var routingGaps = ImmutableArray.Create(
            new TownRoutingGap(122, 0, "map/synthetic/shared_missing.map",
                "Declared map is unavailable; the corresponding area or phase remains closed"),
            new TownRoutingGap(122, 1, "map/synthetic/shared_missing.map",
                "Declared map is unavailable; the corresponding area or phase remains closed"),
            new TownRoutingGap(122, 2, "map/synthetic/roads_only.map",
                "Declared map is unavailable; the corresponding area or phase remains closed"));
        var commerceSceneGaps = ImmutableArray.Create(
            new TownRoutingGap(122, 0, "map/synthetic/SHARED_MISSING.map",
                "Map is unavailable; NPC placement stays closed"),
            new TownRoutingGap(122, 3, "map/synthetic/npc_only.map",
                "No supported unconditional NPC placement"));
        var merged = TownStartupDiagnostics.MergeSceneAndRoutingGaps(routingGaps, commerceSceneGaps);
        var sharedGap = merged.Single(gap => gap.Path.Equals("map/synthetic/shared_missing.map", StringComparison.OrdinalIgnoreCase));
        Check.Equal("122/0, 122/1", sharedGap.Areas);
        Check.Equal("roads, npc-placement", sharedGap.Affected);
        var roadsOnly = merged.Single(gap => gap.Path.Equals("map/synthetic/roads_only.map", StringComparison.OrdinalIgnoreCase));
        Check.Equal("roads", roadsOnly.Affected);
        var npcOnly = merged.Single(gap => gap.Path.Equals("map/synthetic/npc_only.map", StringComparison.OrdinalIgnoreCase));
        Check.Equal("npc-placement", npcOnly.Affected);
        return Task.CompletedTask;
    }

    private static Task DeathValleyEpisodeQualifications()
    {
        string episodePermission = Permission("[need level]\n95\n" + Quests("off quest", 6066)
            + Quests("in progress quest", 6061, 6062, 6063, 6064, 6065, 6066));
        var fixture = new CatalogFixture();
        fixture.Add(75, 0, "death_valley", Ordinary(), episodePermission, "`[dungeon gate]` 156");
        var routes = fixture.Parse();
        Check.True(!routes.CatalogGaps.Any(gap => gap.Town == 75 && gap.Area == 0));

        LocalCharacter WithActive(byte level, ushort activeQuest, params ushort[] cleared)
        {
            var actor = Character(level, cleared);
            return actor with
            {
                Gameplay = actor.Gameplay with
                {
                    Quests = actor.Gameplay.Quests with
                    {
                        Active = actor.Gameplay.Quests.Active.Add(activeQuest, new("synthetic", [1], ImmutableHashSet<string>.Empty))
                    }
                }
            };
        }

        foreach (ushort chapter in new ushort[] { 6061, 6063, 6066 })
            Check.True(routes.AllowsPosition(WithActive(95, chapter, 6061), Point(75, 0)), $"Active chapter {chapter} admits 75/0");
        Check.True(!routes.AllowsPosition(WithActive(94, 6061), Point(75, 0)), "Below minimum level 95 stays rejected");
        Check.True(!routes.AllowsPosition(Character(100, 6061, 6062), Point(75, 0)), "Cleared chapters without an active chapter stay rejected");
        Check.True(!routes.AllowsPosition(WithActive(100, 6065, 6066), Point(75, 0)), "Cleared closing quest 6066 closes 75/0");
        Check.True(!routes.AllowsPosition(75, 0, 100, 100, 200), "Level-only overload cannot satisfy active episode quests");

        // Mismatched quest list on 75/0 fails closed and surfaces an explicit gap.
        var mismatched = new CatalogFixture();
        mismatched.Add(75, 0, "death_valley_bad", Ordinary(),
            Permission("[need level]\n95\n" + Quests("off quest", 6066) + Quests("in progress quest", 6061)));
        var closedRoutes = mismatched.Parse();
        Check.True(!closedRoutes.AllowsPosition(WithActive(100, 6061), Point(75, 0)));
        Gap(closedRoutes, 75, 0, "death_valley_bad");
        return Task.CompletedTask;
    }

    private static Task MetadataSummaryPreservesExactRoutingBehavior()
    {
        CatalogFixture BuildFixture(bool includeMetadata)
        {
            string suffix = includeMetadata
                ? "[virtual movable area]\n0 0 100 100\n[/virtual movable area]\n[can teleport]\n1\n[town movable area arrival offset]\n5 5\n"
                : "";
            var f = new CatalogFixture();
            f.Add(88, 0, "hub", Ordinary("0 0 10 10 88 1", "0 0 10 10 88 2") + suffix,
                Permission("[need level]\n20\n" + Quests("need quest", 501)));
            f.Add(88, 1, "open_branch", Ordinary("0 0 10 10 88 0") + suffix);
            f.Add(88, 2, "quest_branch", Ordinary() + suffix, Permission(Quests("except quest", 502)));
            return f;
        }

        var plain = BuildFixture(includeMetadata: false).Parse();
        var annotated = BuildFixture(includeMetadata: true).Parse();
        Check.Equal(0, plain.MetadataNotes.Length);
        Check.Equal(9, annotated.MetadataNotes.Length);
        Check.Equal(3, annotated.MetadataNotes.Count(n => n.Tag == "virtual movable area"));
        Check.Equal(3, annotated.MetadataNotes.Count(n => n.Tag == "can teleport"));
        Check.Equal(3, annotated.MetadataNotes.Count(n => n.Tag == "town movable area arrival offset"));
        Check.Equal(plain.CatalogGaps.Length, annotated.CatalogGaps.Length);
        Check.True(!annotated.CatalogGaps.Any(gap =>
            gap.Reason.Contains("virtual movable area", StringComparison.OrdinalIgnoreCase)
            || gap.Reason.Contains("can teleport", StringComparison.OrdinalIgnoreCase)
            || gap.Reason.Contains("arrival offset", StringComparison.OrdinalIgnoreCase)));

        var actors = new[]
        {
            Character(19, 501),
            Character(20),
            Character(20, 501),
            Character(50, 501, 502)
        };
        var points = new[] { Point(38, 0), Point(88, 0), Point(88, 1), Point(88, 2), Point(88, 0, 32768, 0) };
        foreach (var actor in actors)
        {
            foreach (var p in points)
            {
                Check.Equal(plain.AllowsPosition(actor, p), annotated.AllowsPosition(actor, p));
                var moved = actor with { Town = p.Town, Area = p.Area };
                Check.Equal(plain.AllowsMovement(moved, p), annotated.AllowsMovement(moved, p));
                foreach (var q in points)
                    Check.Equal(plain.AllowsTransition(actor, p, q), annotated.AllowsTransition(actor, p, q));
            }
        }
        return Task.CompletedTask;
    }

    private const string QuestVisible = "`[visible on dungeon if quest clear]`";

    private static Task MixedNpcPlacements()
    {
        var fixture = new CatalogFixture();
        string script = $"[NPC]\n11 `[left]` 704 195 0 12 `[right]` 361 190 0\n" +
            $"13 {QuestVisible} `[right]` 541 175 0 14 {QuestVisible} `[left]` 704 194 0\n[/NPC]";
        fixture.Add(140, 2, "mixed", script);
        var actor = Character(110) with { Town = 140, Area = 2, X = 700, Y = 195 };
        var routes = LocalTownRoutes.ParseCatalog(fixture.Towns, fixture.Maps, isClient110: true);
        var scenes = TownRouteCatalog.CommerceScenes.Read(new CommerceResourceTexts(
            new Dictionary<string, string> { ["town/a.twn"] = fixture.Towns[140], [CatalogFixture.Path("mixed")] = script },
            new Dictionary<string, IReadOnlyDictionary<long, string>> { ["town"] = new Dictionary<long, string> { [140] = "town/a.twn" } },
            ResourceBudgetPolicy.Client110));
        foreach (var (id, x, y, allowed) in new (uint, ushort, ushort, bool)[]
            { (11, 704, 195, true), (12, 361, 190, true), (13, 541, 175, false), (14, 704, 194, false) })
        {
            Check.Equal(allowed, routes.HasNpc(actor, new(id, 140, 2, x, y, new string('A', 64))));
            Check.Equal(allowed, scenes.HasNpc(actor, id));
        }
        Check.True(!scenes.HasNpc(actor with { Area = 1 }, 11));
        Check.True(scenes.Gaps.Single().Reason.Contains("visible on dungeon if quest clear", StringComparison.Ordinal));
        Check.True(TownNpcPlacements.Read(script, isClient110: false).IsEmpty);
        return Task.CompletedTask;
    }

    private static Task InvalidMixedNpcPlacements()
    {
        const string prefix = "[NPC]\n11 `[left]` 170 182 0 ";
        const string conditional = $"12 {QuestVisible} `[right]` 80 160 0";
        const string separate = "\n[NPC]\n21 `[right]` 102 202 0\n[/NPC]";
        foreach (string invalid in new[]
        {
            $"12 {QuestVisible} `[right]` 80 160", $"12 {QuestVisible} `[right]` 32768 160 0",
            $"12 {QuestVisible} `[unknown]` 80 160 0", $"11 {QuestVisible} `[left]` 90 180 0",
            "12 `[other condition]` `[right]` 80 160 0", conditional + " 15 `[left]` 10 10 0"
        })
        {
            var only = TownNpcPlacements.Read(prefix + invalid + "\n[/NPC]" + separate, isClient110: true).Single();
            Check.Equal(21u, only.Id);
        }
        Check.True(TownNpcPlacements.Read($"[NPC]\n{conditional}\n[/NPC]", true).IsEmpty);
        Check.True(TownNpcPlacements.Read(prefix + conditional, true).IsEmpty);
        Check.True(TownNpcPlacements.Read($"[event]\n{prefix}{conditional}\n[/NPC]\n[/event]", true).IsEmpty);
        return Task.CompletedTask;
    }

    private static Task LiveEventResources()
    {
        var fixture=new CatalogFixture();
        fixture.Add(135,0,"live_gate",Ordinary("0 0 0 0 135 1"),Permission("[need level]\n100\n"),"[gate]\n474 234");
        fixture.Add(135,1,"live_lobby",Ordinary("0 0 0 0 135 0"),Permission("[need level]\n100\n"));
        fixture.Towns[135]=fixture.Towns[135].Replace("map/synthetic/","Live/Event/synthetic/",StringComparison.Ordinal);
        foreach(string name in new[]{"live_gate","live_lobby"})
            fixture.Maps["Live/Event/synthetic/"+name+".map"]=fixture.Maps[CatalogFixture.Path(name)];
        var routes=fixture.Parse();
        Check.True(routes.AllowsTransition(Character(100),Point(135,0),Point(135,1)));
        Check.True(!routes.AllowsTransition(Character(99),Point(135,0),Point(135,1)));
        LocalCommerceCatalog Commerce(bool missing=false)=>CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["town/local.twn"]=texts["town/local.twn"].Replace("`local.map`","`Live/Event/synthetic/local.map`",StringComparison.Ordinal);
            if(!missing)texts["Live/Event/synthetic/local.map"]=texts["map/local.map"];
            texts.Remove("map/local.map");
        });
        var buyer=Character(100) with {Town=38,Area=0};
        Check.Equal(10u,Commerce().ResolveNpc(buyer,1,2,10).TemplateId);
        Check.Throws<InvalidDataException>(()=>Commerce(missing:true).ResolveNpc(buyer,1,2,10));
        fixture.Towns[135]=fixture.Towns[135].Replace("Live/Event/synthetic/","Live/Event/../synthetic/",StringComparison.Ordinal);
        Check.Throws<InvalidDataException>(()=>fixture.Parse());
        return Task.CompletedTask;
    }
    private static Task SpecialLobbyResources()
    {
        var fixture=new CatalogFixture();
        fixture.Add(98,0,"special_gate",Ordinary("0 0 0 0 98 1"),Permission("[need level]\n100\n"),"[gate]\n474 234");
        fixture.Add(98,1,"special_lobby",Ordinary("0 0 0 0 98 0"),Permission("[need level]\n100\n"));
        fixture.Towns[98]=fixture.Towns[98].Replace("map/synthetic/","CommonMap/synthetic/",StringComparison.Ordinal);
        fixture.Maps["CommonMap/synthetic/special_gate.map"]=fixture.Maps[CatalogFixture.Path("special_gate")];
        fixture.Maps["CommonMap/synthetic/special_lobby.map"]=fixture.Maps[CatalogFixture.Path("special_lobby")];
        var routes=fixture.Parse();ILocalTownRoutes production=routes;
        Check.Equal(Point(98,0,474,234),production.ChannelEntry(98,Character(100))!);
        Check.True(production.ChannelEntry(98,Character(99)) is null);
        Check.True(production.AllowsTransition(Character(100),Point(98,0),Point(98,1)));
        Check.True(!production.AllowsTransition(Character(99),Point(98,0),Point(98,1)));
        Check.True(!production.AllowsTransition(Character(100),Point(98,0),Point(98,2)));
        fixture.Maps.Remove("CommonMap/synthetic/special_gate.map");
        Check.True(fixture.Parse().ChannelEntry(98,Character(100)) is null);
        return Task.CompletedTask;
    }

    private static LocalTownPoint Point(ushort town, ushort area, ushort x = 100, ushort y = 200, byte direction = 5) =>
        new(town, area, x, y, direction);

    internal static LocalCharacter Character(byte level, params ushort[] cleared)
    {
        var template = new LocalEntryTests.SyntheticTemplates().Get(0)!;
        return new(1, 0, "CATALOG", 0, level, 1, 0, template.Stats, 38, 0, 100, 200, 5, 0, template.SourceHash)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Quests = LocalQuestState.Empty with { Cleared = cleared.ToImmutableDictionary(id => id, _ => (byte)2) }
            }
        };
    }

    private static string Ordinary(params string[] rows) =>
        "[town movable area]\n" + string.Join('\n', rows) + "\n[/town movable area]\n";
    private static string Animated(ushort town, ushort area) =>
        $"[town movable area with animation]\n[movable area]\n[area]\n-10 20 0 0\n[move town]\n{town} {area}\n[basic animation]\n`synthetic/gate.ani`\n[/movable area]\n[/town movable area with animation]\n";
    private static string AnimatedRoomDoor(ushort x,ushort y) =>
        $"[town movable area with animation]\n[movable area]\n[area]\n{x-50} {y-15} 100 30\n[move town]\n38 1\n[/movable area]\n[/town movable area with animation]\n";
    // Formal map grammar is rectangle x/y/width/height followed by town/area,
    // including the terminator row. Legacy FocusedTownRoutes.Parse stays separate.
    private static string NativeRoomRows(params string[] rows) =>
        Ordinary(["858 103 30 300 38 0",..rows,"433 311 0 0 -1 -1"]);

    private static Task SeriaRegionalStreetAnchors()
    {
        var f=new CatalogFixture();
        f.Maps[CatalogFixture.Path("seria_room")]=NativeRoomRows("433 311 0 0 11 0","433 311 0 0 88 0","433 311 0 0 88 2");
        f.Add(11,0,"regional_shonan",Ordinary()+AnimatedRoomDoor(2032,185));
        f.Add(11,2,"regional_shonan_side",Ordinary());
        f.Add(88,0,"regional_street",Ordinary("100 200 100 60 38 1","711 421 0 0 38 1"),
            Permission(Quests("need quest",701)),"`[normal]`","regional_street_phase","regional_street_closed");
        f.Maps[CatalogFixture.Path("regional_street_phase")]=Ordinary("810 420 0 0 38 1");
        f.Maps[CatalogFixture.Path("regional_street_closed")]=Ordinary();
        f.Rules(88,Phase("completed quest",703,0)+Phase("completed quest",704,1));
        f.Add(88,2,"regional_locked_street",Ordinary("612 412 0 0 38 1"),Permission(Quests("need quest",702)));
        f.Add(88,7,"regional_saved_side",Ordinary());
        var routes=f.Parse();
        var actor=Character(100,701) with{Town=11,Area=2,X=734,Y=251,Direction=7};
        Check.Equal(Point(11,0,2032,185),routes.LoginRoomReturnPoint(actor));
        actor=actor with{Town=88,Area=7};
        Check.True(Point(88,0,711,421)==routes.LoginRoomReturnPoint(actor),"A zero-sized arrival marker outranks the positive door center");
        Check.Equal(Point(88,0,810,420),routes.LoginRoomReturnPoint(Character(100,701,703) with{Town=88,Area=7}));
        Check.True(Point(38,0,433,311)==routes.LoginRoomReturnPoint(Character(100,701,703,704) with{Town=88,Area=7}),
            "An inactive base gate cannot replace the effective phase with no door");
        Check.Equal(Point(88,2,612,412),routes.LoginRoomReturnPoint(Character(100,701,702) with{Town=88,Area=2}));
        Check.Equal(Point(88,2,612,412),routes.LoginRoomReturnPoint(Character(100,701,702) with{Town=88,Area=7,RoomReturnPoint=Point(88,2,901,251)}));
        Check.Equal(Point(88,0,711,421),routes.LoginRoomReturnPoint(Character(100,701,702) with{Town=88,Area=0,RoomReturnPoint=Point(88,2,901,251)}));
        Check.Equal(Point(88,0,711,421),routes.LoginRoomReturnPoint(actor with{Town=38,Area=1,RoomReturnPoint=Point(88,7,900,250)}));
        return Task.CompletedTask;
    }

    private static Task SeriaRoomSixFieldRows()
    {
        var f=new CatalogFixture();
        // Native adjacent rows: 34/52 is the wedding rectangle's size, not
        // extra fields of Black Market's destination on the preceding row.
        f.Maps[CatalogFixture.Path("seria_room")]=NativeRoomRows("433 311 0 0 54 1","49 224 34 52 101 0","433 311 0 0 68 1");
        f.Add(54,1,"group_blackmarket",Ordinary()+AnimatedRoomDoor(1050,462),Permission("[need level]\n95\n"+Quests("need quest",5936)));
        f.Add(101,0,"group_wedding",Ordinary());
        f.Add(68,1,"group_next",Ordinary("700 300 0 0 38 1"));
        var routes=f.Parse();var room=Point(38,1,60,240);
        var actor=Character(100,5936) with{Town=38,Area=1,RoomReturnPoint=Point(54,1,1050,462)};
        Check.True(routes.AllowsTransition(actor,room,Point(54,1,1050,462)));
        Check.True(routes.AllowsTransition(actor,room,Point(101,0)),"The genuine wedding door stays independent from the remembered street");
        Check.True(!routes.IsRoom(101,0));
        Check.True(!routes.CatalogGaps.Any(gap=>gap.Path==CatalogFixture.Path("seria_room")&&
            (gap.Reason.Contains("unknown extra",StringComparison.OrdinalIgnoreCase)||gap.Reason.Contains("34/52",StringComparison.Ordinal))));
        Check.Equal(Point(54,1,1050,462),routes.LoginRoomReturnPoint(actor));
        // The shared room's mandatory ordinary door cannot be supplied by a separate animated route alone.
        f.Maps[CatalogFixture.Path("seria_room")]=Ordinary("49 224 34 52 101 0")+Animated(38,0);
        Check.Throws<InvalidDataException>(()=>f.Parse());
        return Task.CompletedTask;
    }

    private static Task SeriaRememberedExitRegion()
    {
        var f=new CatalogFixture();
        f.Maps[CatalogFixture.Path("seria_room")]=NativeRoomRows("433 311 0 0 39 0","433 311 0 0 11 0","49 224 34 52 101 0");
        f.Add(39,0,"remembered_hendon",Ordinary()+AnimatedRoomDoor(596,144),Permission(Quests("need quest",3156)));
        f.Add(11,0,"remembered_shonan",Ordinary()+AnimatedRoomDoor(2032,185));
        f.Add(101,0,"remembered_wedding",Ordinary());
        var routes=f.Parse();var room=Point(38,1,873,253);
        var actor=Character(100,3156) with{Town=38,Area=1,RoomReturnPoint=Point(39,0,800,333,7)};
        Check.True(routes.AllowsTransition(actor,room,Point(39,0,596,144)));
        Check.True(!routes.AllowsTransition(actor,room,Point(11,0,2032,185)),"The room table cannot select a different player's regional exit");
        Check.True(!routes.AllowsTransition(actor,room,Point(38,0,433,311)));
        Check.True(routes.AllowsTransition(actor with{RoomReturnPoint=null},room,Point(38,0,433,311)));
        Check.True(!routes.AllowsTransition(actor with{RoomReturnPoint=null},room,Point(39,0,596,144)));
        Check.True(!routes.AllowsTransition(room,Point(39,0,596,144),100),"A level-only query has no remembered regional authority");
        Check.True(routes.AllowsTransition(actor,Point(38,1,60,240),Point(101,0)));
        var menu=CatalogWarpRoutes();
        var menuActor=Character(23,3156,10100,8101) with{Town=38,Area=1,RoomReturnPoint=Point(11,0,2032,185)};
        Check.True(menu.AllowsSeriaWarp(menuActor,room,Point(39,0,1769,269),5),"An explicit qualified menu remains independent from ordinary exits");
        return Task.CompletedTask;
    }

    private static Task SeriaUnknownEventStreetIntersection()
    {
        LocalTownRoutes Routes(string baseMap,string eventMap)
        {
            var f=new CatalogFixture();
            f.Maps[CatalogFixture.Path("seria_room")]=NativeRoomRows("433 311 0 0 120 0");
            f.Add(120,0,"event_street",baseMap,phases:["event_street_variant"]);
            f.Maps[CatalogFixture.Path("event_street_variant")]=eventMap;
            f.Rules(120,Phase("by event",1,0));
            return f.Parse();
        }
        var origin=Character(100) with{Town=120,Area=0,X=110,Y=110};
        var room=Point(38,1,450,234);
        var returning=origin with{Town=38,Area=1,RoomReturnPoint=Point(120,0,110,110)};
        LocalTownPoint Common(LocalTownRoutes routes,ushort minX,ushort maxX,ushort minY,ushort maxY)
        {
            var landing=routes.LoginRoomReturnPoint(origin);
            Check.True(landing is{Town:120,Area:0,Direction:5}&&landing.X>=minX&&landing.X<=maxX
                &&landing.Y>=minY&&landing.Y<=maxY,"Unknown event maps need a point inside every qualified street door");
            Check.True(landing==routes.ResolveTransition(returning,room,Point(120,0,999,999)),
                "Login and ordinary room exit normalize to the same shared street point");
            Check.Equal(room,routes.ResolveTransition(origin,Point(120,0,110,110),room));
            return landing!;
        }

        Common(Routes(Ordinary("100 100 100 100 38 1"),Ordinary("125 125 100 100 38 1")),125,200,125,200);
        // Neither rectangle's centre is in the other. Their closed boundaries
        // share x=300, so centre-only candidate selection would miss a safe exit.
        Common(Routes(Ordinary("100 100 200 20 38 1"),Ordinary("300 90 200 20 38 1")),300,300,100,110);

        var disjoint=Routes(Ordinary("100 100 100 100 38 1"),Ordinary("300 300 100 100 38 1"));
        var fallback=Point(38,0,433,311);
        Check.Equal(fallback,disjoint.LoginRoomReturnPoint(origin));
        Check.Equal<LocalTownPoint?>(null,disjoint.ResolveTransition(returning,room,Point(120,0,999,999)));
        Check.Equal(fallback,disjoint.ResolveTransition(returning,room,Point(38,0,999,999)));
        Check.Equal<LocalTownPoint?>(null,disjoint.ResolveTransition(origin,Point(120,0,110,110),room));

        const string walking="[virtual movable area]\n0 0 50 50\n[/virtual movable area]\n";
        string restricted=Ordinary("900 900 0 0 38 1","100 100 100 100 38 1")+walking;
        var door=Common(Routes(restricted,restricted),100,200,100,200);
        Check.True(Point(120,0,150,150)==door,
            "An excluded distant marker cannot displace a qualified door centre, even above the walking region");
        return Task.CompletedTask;
    }
    private static string Quests(string tag, params ushort[] ids) =>
        $"[{tag}]\n{string.Join(' ', ids)}\n[/{tag}]\n";
    private static string Permission(string body) => "[permission]\n" + body + "[/permission]\n";
    private static string Phase(string condition, ushort id, int slot) =>
        $"[phase shift]\n[condition]\n`[{condition}]` {id}\n[phase Index]\n{slot}\n[/phase shift]\n";

    private sealed class CatalogFixture
    {
        internal readonly Dictionary<ushort, string> Towns = [];
        internal readonly Dictionary<string, string> Maps = new(StringComparer.OrdinalIgnoreCase);
        internal CatalogFixture()
        {
            Add(38, 0, "outdoor", Ordinary("433 311 0 0 38 1"));
            Add(38, 1, "seria_room", NativeRoomRows(), marker: "`[gate]` 450 234");
        }
        internal static string Path(string name) => "map/synthetic/" + name + ".map";
        internal void Add(ushort town, ushort area, string name, string? map = null, string permission = "",
            string marker = "`[normal]`", params string[] phases)
        {
            string phase = phases.Length == 0 ? "" : "[phase]\n" + string.Join(' ', phases.Select(path => "`" + Path(path) + "`")) + "\n[/phase]\n";
            Towns[town] = Towns.GetValueOrDefault(town, "") + $"[area]\n{area} `{Path(name)}`\n{phase}{permission}{marker}\n[/area]\n";
            if (map is not null) Maps[Path(name)] = map;
        }
        internal void Rules(ushort town, string rules) => Towns[town] = rules + Towns[town];
        internal LocalTownRoutes Parse(string? xui = null,string? dock=null,string? board=null) => LocalTownRoutes.ParseCatalog(Towns, Maps, xui: xui,dock:dock,board:board);
    }

    private static void Gap(LocalTownRoutes routes, ushort town, ushort area, string name) =>
        Check.True(routes.CatalogGaps.Any(gap => gap.Town == town && gap.Area == area
            && gap.Path.Equals(CatalogFixture.Path(name), StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(gap.Reason)), $"Missing explicit catalog gap for {town}/{area} {name}");

    private static Task DirectedCatalog()
    {
        var f = new CatalogFixture();
        f.Add(88, 0, "hub", Ordinary("-90 -20 0 0 88 54", "0 0 50 50 120 0"));
        f.Add(88, 54, "high_area", Ordinary("0 0 10 10 135 0"));
        f.Add(120, 0, "cross", Ordinary("-300 0 0 20 88 0"));
        f.Add(135, 0, "last", Ordinary("0 0 10 0 88 54"));
        var routes = f.Parse(); var character = Character(0);
        Check.Equal(4, routes.TownCount); Check.Equal(6, routes.DeclaredAreaCount); Check.Equal(6, routes.Prepare());
        foreach (var (from, to) in new[] { (Point(88, 0), Point(88, 54)), (Point(88, 0), Point(120, 0)),
                     (Point(120, 0), Point(88, 0)), (Point(88, 54), Point(135, 0)), (Point(135, 0), Point(88, 54)) })
            Check.True(routes.AllowsTransition(character, from, to), $"Declared road {from.Town}/{from.Area}->{to.Town}/{to.Area}");
        Check.True(!routes.AllowsTransition(character, Point(88, 54), Point(88, 0)), "Reverse roads are not inferred");
        Check.True(!routes.AllowsTransition(character, Point(88, 0), Point(135, 0)), "Reachability is not a direct road");
        Check.True(routes.AllowsPosition(character, Point(88, 54, 32767, 32767)));
        Check.True(!routes.AllowsPosition(character, Point(88, 54, 32768, 0)));
        Check.True(!routes.AllowsTransition(character, Point(88, 0, direction: 8), Point(88, 54)));
        var probes = routes.ResourceProbes;
        f.Towns.Clear(); f.Maps.Clear();
        Check.Equal(6, routes.Prepare()); Check.Equal(probes, routes.ResourceProbes);
        Check.True(routes.AllowsTransition(character, Point(135, 0), Point(88, 54)), "Preparation owns an immutable snapshot");
        return Task.CompletedTask;
    }

    private static Task AreaQualifications()
    {
        var f = new CatalogFixture();
        f.Add(88, 0, "unrestricted", Ordinary(), Permission("[need level]\n0\n"));
        f.Add(88, 1, "all", Ordinary(), Permission("[need level]\n17\n" + Quests("need quest", 501, 502)));
        f.Add(88, 2, "any", Ordinary(), Permission(Quests("need quest or", 503, 504)));
        f.Add(88, 3, "except", Ordinary(), Permission(Quests("except quest", 505, 506)));
        f.Add(88, 4, "closed", Ordinary(), Permission(Quests("except quest", 507, 508)));
        f.Add(88, 5, "off", Ordinary(), Permission(Quests("off quest", 509)));
        f.Add(88, 6, "progress", Ordinary(), Permission(Quests("in progress quest", 510)));
        // 混沌之门(97)：[off quest] 与记忆篇章同语义——任务完成后区域关闭，未完成则开放。
        f.Add(97, 0, "chaos", Ordinary(), Permission(Quests("off quest", 12422)));
        var routes = f.Parse();
        Check.True(routes.AllowsPosition(Character(0), Point(38, 0)), "No permission means level-zero unrestricted");
        Check.True(routes.AllowsPosition(Character(0), Point(88, 0)), "Explicit need level zero is valid");
        Check.True(!routes.AllowsPosition(Character(16, 501, 502), Point(88, 1)));
        Check.True(!routes.AllowsPosition(Character(17, 501), Point(88, 1)));
        Check.True(routes.AllowsPosition(Character(17, 501, 502), Point(88, 1)));
        Check.True(!routes.AllowsPosition(88, 1, 100, 100, 200), "Level-only API cannot establish completed quests");
        Check.True(!routes.AllowsPosition(Character(0), Point(88, 2)));
        foreach (ushort quest in new ushort[] { 503, 504 }) Check.True(routes.AllowsPosition(Character(0, quest), Point(88, 2)));
        Check.True(routes.AllowsPosition(Character(0), Point(88, 3)) && routes.AllowsPosition(Character(0), Point(88, 4)));
        foreach (var (area, quest) in new (ushort, ushort)[] { (3, 505), (3, 506), (4, 507), (4, 508) })
        {
            Check.True(!routes.AllowsPosition(Character(0, quest), Point(88, area)));
            var zero = Character(0, quest); zero = zero with { Gameplay = zero.Gameplay with { Quests = zero.Gameplay.Quests with { Cleared = zero.Gameplay.Quests.Cleared.SetItem(quest, 0) } } };
            Check.True(routes.AllowsPosition(zero, Point(88, area)), "Zero cleared value does not close an area");
        }
        var active = Character(100, 501);
        active = active with { Gameplay = active.Gameplay with { Quests = active.Gameplay.Quests with
        { Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(502, new("synthetic", [0], ImmutableHashSet<string>.Empty)) } } };
        Check.True(!routes.AllowsPosition(active, Point(88, 1)), "Active with zero remaining is not cleared");
        Check.True(!routes.AllowsPosition(Character(100, 509, 510), Point(88, 5)) && !routes.AllowsPosition(active, Point(88, 6)));
        Gap(routes, 88, 5, "off"); Gap(routes, 88, 6, "progress");
        // 97 的 off quest 不再记为 unsupported gap：12422 未完成时区域可进，完成后关闭。
        Check.True(routes.AllowsPosition(Character(0), Point(97, 0)), "Town 97 off quest keeps the area open before completion");
        Check.True(routes.AllowsPosition(Character(100, 12423), Point(97, 0)), "An unrelated cleared quest does not close town 97");
        Check.True(!routes.AllowsPosition(Character(100, 12422), Point(97, 0)), "Completed off quest closes town 97");
        Check.True(!routes.CatalogGaps.Any(g => g.Town == 97), "Town 97 off quest must not be reported as unsupported");
        return Task.CompletedTask;
    }

    private static Task DungeonSelectors()
    {
        var f = new CatalogFixture();
        foreach (var (town, area, gate) in new (ushort, ushort, int)[] { (38, 2, 2), (40, 7, 185), (88, 54, 202), (120, 3, 322) })
            f.Add(town, area, $"selector_{gate}", Ordinary(), Permission("[need level]\n17\n" + Quests("need quest", 501)), $"`[dungeon gate]` {gate}");
        f.Add(120, 4, "selector_missing_map", marker: "`[dungeon gate]` 203");
        f.Add(120, 5, "selector_negative", Ordinary(), marker: "`[dungeon gate]` -1");
        var routes = f.Parse();
        foreach (var (town, area, gate) in new (ushort, ushort, int)[] { (38, 2, 2), (40, 7, 185), (88, 54, 202), (120, 3, 322) })
        {
            Check.Equal((int?)gate, routes.DungeonGate(town, area));
            Check.True(routes.AllowsPosition(Character(17, 501), Point(town, area)));
            Check.True(!routes.AllowsPosition(Character(16, 501), Point(town, area)));
            Check.True(!routes.AllowsPosition(Character(100), Point(town, area)));
        }
        foreach (var (town, area) in new (ushort, ushort)[] { (38, 0), (120, 4), (120, 5), (120, 6), (121, 0) })
            Check.True(routes.DungeonGate(town, area) is null);
        return Task.CompletedTask;
    }

    private static Task DungeonGateReturnPoints()
    {
        var f = new CatalogFixture();
        // 艾尔文泪湖 (Town 38 Area 7, Gate 163)：左门 32..122 x 183..349 + 双可行走区
        f.Add(38, 7, "elvenmere",
            "[town movable area]\n32 183 90 166 -1 -1 1023 229 90 120 38 3\n[/town movable area]\n"
            + "[virtual movable area]\n33 229 1080 120 32 183 400 60\n[/virtual movable area]\n",
            Permission("[need level]\n17\n"),
            "`[dungeon gate]` 163");
        // 时空之门 (Town 12 Area 0, Gate 17)：窄左门 7..29 x 200..363 + 可行走区 12..1012 x 206..354
        f.Add(12, 0, "timegate",
            "[town movable area]\n7 200 22 163 -1 -1 615 174 95 19 11 0\n[/town movable area]\n"
            + "[virtual movable area]\n12 206 1000 148\n[/virtual movable area]\n",
            Permission("[need level]\n67\n"),
            "`[dungeon gate]` 17");
        var routes = f.Parse();

        var elvenTop = routes.DungeonGateReturnPoint(Character(72) with { Town = 38, Area = 7, X = 601, Y = 229, Direction = 5 });
        Check.True(elvenTop is not null, "Elvenmere should resolve a dungeon gate return point");
        Check.True(elvenTop!.X is >= 32 and < 122, $"Elvenmere X={elvenTop.X} must lie inside left dungeon gate [32,122)");
        Check.Equal((ushort)229, elvenTop.Y);

        var elvenBottom = routes.DungeonGateReturnPoint(Character(72) with { Town = 38, Area = 7, X = 326, Y = 283, Direction = 5 });
        Check.True(elvenBottom is not null);
        Check.True(elvenBottom!.X is >= 33 and < 122, $"Elvenmere lower walk region X={elvenBottom.X} must lie inside [33,122)");
        Check.Equal((ushort)283, elvenBottom.Y);

        var timeGate = routes.DungeonGateReturnPoint(Character(72) with { Town = 12, Area = 0, X = 539, Y = 304, Direction = 5 });
        Check.True(timeGate is not null, "TimeGate should resolve a dungeon gate return point");
        Check.True(timeGate!.X is >= 12 and < 29, $"TimeGate X={timeGate.X} must lie inside intersection [12,29)");
        Check.Equal((ushort)304, timeGate.Y);

        // 非副本门区域（如 38/0）返回 null
        Check.True(routes.DungeonGateReturnPoint(Character(72) with { Town = 38, Area = 0, X = 500, Y = 250 }) is null);
        return Task.CompletedTask;
    }

    private static Task RouteQualifications()
    {
        var f = new CatalogFixture();
        f.Add(88, 0, "gates", Ordinary("0 0 1 1 88 1\n" + Quests("quest condition", 601, 602),
            "0 0 1 1 88 2\n" + Quests("quest condition or", 603, 604),
            "0 0 1 1 88 3\n" + Quests("close quest condition", 605, 606),
            "0 0 1 1 88 4\n[check condition]\n99\n[/check condition]", "0 0 1 1 88 5",
            "0 0 1 1 88 6\n" + Quests("quest condition", 601, 602) + Quests("quest condition or", 603, 604) + Quests("close quest condition", 605, 606),
            "0 0 1 1 88 7\n[check condition]\n1\n[/check condition]"));
        for (ushort area = 1; area <= 7; area++) f.Add(88, area, "gate_target" + area, Ordinary());
        var routes = f.Parse(); var from = Point(88, 0);
        Check.True(!routes.AllowsTransition(Character(100, 601), from, Point(88, 1)));
        Check.True(routes.AllowsTransition(Character(0, 601, 602), from, Point(88, 1)));
        foreach (ushort quest in new ushort[] { 603, 604 }) Check.True(routes.AllowsTransition(Character(0, quest), from, Point(88, 2)));
        Check.True(!routes.AllowsTransition(Character(100), from, Point(88, 2)));
        Check.True(routes.AllowsTransition(Character(0), from, Point(88, 3)));
        foreach (ushort quest in new ushort[] { 605, 606 }) Check.True(!routes.AllowsTransition(Character(100, quest), from, Point(88, 3)));
        Check.True(!routes.AllowsTransition(Character(100, 601, 602, 603, 604, 605, 606), from, Point(88, 4)));
        Check.True(routes.AllowsTransition(Character(0), from, Point(88, 5)), "Unknown predicate isolates only its road");
        Check.True(routes.AllowsTransition(Character(0, 601, 602, 603), from, Point(88, 6)));
        foreach (var character in new[] { Character(100, 601, 603), Character(100, 601, 602), Character(100, 601, 602, 604, 605) })
            Check.True(!routes.AllowsTransition(character, from, Point(88, 6)), "AND, OR and close clauses compose on one road");
        Check.True(!routes.AllowsTransition(Character(100), from, Point(88, 7)), "Known check modes still require authoritative channel/scene state");
        Gap(routes, 88, 0, "gates");
        return Task.CompletedTask;
    }

    private static Task SharedRoom()
    {
        var f = new CatalogFixture();
        f.Maps[CatalogFixture.Path("seria_room")] = NativeRoomRows("433 311 0 0 88 0","433 311 0 0 120 0");
        f.Add(88, 0, "room_source", Ordinary() + AnimatedRoomDoor(700,400), Permission(Quests("need quest", 701)));
        f.Add(88, 7, "no_return", Ordinary());
        f.Add(120, 0, "ordinary_gate", Ordinary(), marker: "`[gate]` 474 234");
        var routes = f.Parse(); var outside = Point(88, 0, 711, 421, 7); var character = Character(100, 701) with { Town = 88, Area = 0 };
        Check.True(routes.IsRoom(38, 1) && !routes.IsRoom(120, 0) && !routes.IsRoom(88, 7));
        Check.Equal(Point(38, 1, 450, 234), routes.RoomEntryPoint);
        Check.Equal(routes.RoomEntryPoint, routes.RoomEntry(character));
        Check.True(routes.RoomEntry(character with { Gameplay = LocalGameplayProfile.Empty }) is null);
        Check.Equal(routes.RoomEntryPoint,routes.RoomEntry(character with { Town = 88, Area = 7 }));
        Check.Equal(routes.RoomEntryPoint,routes.RoomEntry(character with { Town = 120, Area = 0 }));
        foreach(var invalid in new[]{character with {Town=255},character with {X=32768},character with {Direction=8}})
            Check.True(routes.RoomEntry(invalid) is null,"Invalid saved positions cannot establish login regional context");
        Check.True(routes.AllowsTransition(character, outside, Point(38, 1, 873, 253)));
        Check.True(routes.AllowsTransition(character with{RoomReturnPoint=outside}, Point(38, 1), outside));
        Check.True(!routes.AllowsTransition(character, Point(88, 7), Point(38, 1)));
        Check.Equal(Point(38, 0, 433, 311), routes.RoomExit(38, 1, 100));
        Check.True(routes.RoomExit(120, 0, 100) is null);
        return Task.CompletedTask;
    }

    private static Task CatalogIsolation()
    {
        var f = new CatalogFixture();
        f.Add(88, 0, "isolated", Ordinary("0 0 1 1 88 1", "0 0 1 1 88 2", "0 0 1 1 99 0",
            "0 0 -1 2 88 3", "0 0 1 1 256 0", "0 0 1 1 88 256", "0 0 1 1 88 4"));
        f.Add(88, 1, "readable", Ordinary()); f.Add(88, 2, "missing");
        f.Add(88, 3, "negative_extent", Ordinary()); f.Add(88, 4, "survivor", Ordinary());
        f.Add(120, 0, "conflict", Ordinary("0 0 1 1 88 1\n" + Quests("quest condition", 801),
            "10 10 1 1 88 1\n" + Quests("quest condition", 802), "0 0 1 1 88 4"));
        var routes = f.Parse(); var character = Character(100, 801, 802); var from = Point(88, 0);
        Check.Equal(8, routes.DeclaredAreaCount); Check.Equal(7, routes.Prepare());
        foreach (var target in new[] { Point(88, 2), Point(88, 3), Point(99, 0), Point(256, 0), Point(88, 256) })
            Check.True(!routes.AllowsTransition(character, from, target), "Missing or invalid declarations cannot grant roads");
        Check.True(!routes.AllowsPosition(character, Point(88, 2)) && !routes.AllowsPosition(character, Point(99, 0)));
        Check.True(routes.AllowsTransition(character, from, Point(88, 1)) && routes.AllowsTransition(character, from, Point(88, 4)));
        Check.True(!routes.AllowsTransition(character, Point(120, 0), Point(88, 1)), "Conflicting qualifications are never overwritten");
        Check.True(routes.AllowsTransition(character, Point(120, 0), Point(88, 4)));
        Gap(routes, 88, 2, "missing"); Gap(routes, 88, 0, "isolated"); Gap(routes, 120, 0, "conflict");
        return Task.CompletedTask;
    }

    private static Task CompletedPhases()
    {
        var f = new CatalogFixture();
        f.Add(120, 0, "base", Ordinary("0 0 1 1 120 1"), phases: ["phase0", "phase1", "phase2"]);
        for (ushort area = 1; area <= 6; area++) f.Add(120, area, "phase_target" + area,
            area == 5 ? Ordinary("0 0 1 1 120 6") : Ordinary());
        f.Maps[CatalogFixture.Path("phase0")] = Ordinary("0 0 1 1 120 2");
        f.Maps[CatalogFixture.Path("phase1")] = Ordinary("0 0 1 1 120 3");
        f.Maps[CatalogFixture.Path("phase2")] = Ordinary("0 0 1 1 120 4");
        f.Rules(120, Phase("completed quest", 900, 0) + Phase("completed quest", 100, 1)
            + Phase("completed quest", 500, 2) + Phase("completed quest", 950, -1));
        var routes = f.Parse(); var from = Point(120, 0);
        // native04f4c9ff compares each satisfied slot against the entry baseline
        // -1, not the previous selected slot: a later Index=-1 cannot replace0.
        foreach (var (character, allowedArea) in new[] { (Character(0), (ushort)1), (Character(0, 100), (ushort)3),
                     (Character(0, 500), (ushort)4), (Character(0, 100, 500, 900), (ushort)2),
                     (Character(0, 900, 950), (ushort)2), (Character(0, 950), (ushort)1) })
        {
            for (ushort area = 1; area <= 4; area++)
                Check.Equal(area == allowedArea, routes.AllowsTransition(character, from, Point(120, area)));
            Check.True(routes.AllowsTransition(character, Point(120, 5), Point(120, 6)), "An area without the selected slot uses its base map");
        }
        var zero = Character(0, 900); zero = zero with { Gameplay = zero.Gameplay with { Quests = zero.Gameplay.Quests with { Cleared = zero.Gameplay.Quests.Cleared.SetItem(900, 0) } } };
        Check.True(routes.AllowsTransition(zero, from, Point(120, 1)) && !routes.AllowsTransition(zero, from, Point(120, 2)));
        return Task.CompletedTask;
    }

    private static Task EventPhases()
    {
        var f = new CatalogFixture();
        f.Add(120, 0, "event_base", Ordinary("0 0 1 1 120 1", "0 0 1 1 120 2"), phases: ["event0", "event1", "confirmed"]);
        for (ushort area = 1; area <= 5; area++) f.Add(120, area, "event_target" + area, Ordinary());
        f.Maps[CatalogFixture.Path("event0")] = Ordinary("0 0 1 1 120 1", "0 0 1 1 120 3");
        f.Maps[CatalogFixture.Path("event1")] = Ordinary("0 0 1 1 120 1", "0 0 1 1 120 4");
        f.Maps[CatalogFixture.Path("confirmed")] = Ordinary("0 0 1 1 120 5");
        f.Rules(120, Phase("by event", 1, 0) + Phase("depend townarea event", 2, 1) + Phase("completed quest", 901, 2));
        var routes = f.Parse(); var from = Point(120, 0);
        Check.True(routes.AllowsTransition(Character(100), from, Point(120, 1)), "Stable road is common to base and every possible event phase");
        foreach (ushort area in new ushort[] { 2, 3, 4, 5 }) Check.True(!routes.AllowsTransition(Character(100), from, Point(120, area)));
        Check.True(routes.AllowsTransition(Character(100, 901), from, Point(120, 5)), "Confirmed completed-quest phase takes event precedence");
        Check.True(!routes.AllowsTransition(Character(100, 901), from, Point(120, 1)));
        Gap(routes, 120, 0, "event_base");
        f.Maps.Remove(CatalogFixture.Path("event1"));
        var missingPhase = f.Parse();
        Check.True(!missingPhase.AllowsTransition(Character(100), from, Point(120, 1)), "Unreadable possible phase cannot prove a stable road");
        Check.True(missingPhase.AllowsTransition(Character(100, 901), from, Point(120, 5)));
        Gap(missingPhase, 120, 0, "event1");
        return Task.CompletedTask;
    }

    private static Task RelaxedEventRoads()
    {
        var f = new CatalogFixture();
        f.Add(120, 1, "street", Ordinary("0 0 1 1 120 2", "0 0 1 1 120 3"), phases: ["event", "story"]);
        for (ushort area = 2; area <= 5; area++) f.Add(120, area, "target" + area, Ordinary());
        f.Maps[CatalogFixture.Path("event")] = Ordinary("0 0 1 1 120 2", "0 0 1 1 120 4");
        f.Maps[CatalogFixture.Path("story")] = Ordinary("0 0 1 1 120 5");
        f.Rules(120, Phase("by event", 0, 0) + Phase("completed quest", 901, 1));
        f.Add(121, 1, "story_only", Ordinary(), phases: ["story"]);
        f.Rules(121, Phase("completed quest", 901, 0));
        var routes = LocalTownRoutes.ParseCatalog(f.Towns, f.Maps, isClient110: true);
        routes.RelaxedClient110QuestGates = true;

        var from = Point(120, 1);
        var hero = Character(110) with { Town = 120, Area = 1 };
        Check.True(routes.AllowsTransition(hero, from, Point(120, 2)), "The common exit stays open");
        foreach (ushort area in new ushort[] { 3, 4, 5 })
            Check.True(!routes.AllowsTransition(hero, from, Point(120, area)), $"Unknown event cannot authorize exit {area}");
        var done = Character(110, 901) with { Town = 120, Area = 1 };
        Check.True(routes.AllowsTransition(done, from, Point(120, 5)));
        Check.True(!routes.AllowsTransition(done, from, Point(120, 2)), "A confirmed phase takes precedence over shared event roads");
        Check.True(routes.AllowsTransition(hero with { Town = 121 }, Point(121, 1), Point(120, 5)),
            "A quest-only town retains its existing relaxed unlock");
        return Task.CompletedTask;
    }

    // Reused by loopback tests; every edge and room source is explicit, including
    // a nonzero source area. Map rectangles do not constrain player coordinates.
    internal static LocalTownRoutes CatalogRoutes()
    {
        var f = new CatalogFixture();
        f.Maps[CatalogFixture.Path("outdoor")] = Ordinary("433 311 0 0 38 1", "0 0 1 1 40 3");
        f.Maps[CatalogFixture.Path("seria_room")] = NativeRoomRows("433 311 0 0 40 3","433 311 0 0 40 7","433 311 0 0 115 54","433 311 0 0 115 0");
        // TCP fixtures keep their independent arrival values, now supplied by
        // genuine destination-side Seria doors instead of the room table.
        f.Add(40, 3, "west_d", Ordinary("0 0 1 1 40 7", "0 0 1 1 38 0","501 211 0 0 38 1"), Permission("[need level]\n17\n" + Quests("need quest", 3159)));
        f.Add(40, 7, "sky_castle", Ordinary("0 0 1 1 40 3", "0 0 1 1 115 54") + AnimatedRoomDoor(770,240),
            Permission("[need level]\n17\n" + Quests("need quest", 3161)), "`[dungeon gate]` 185");
        f.Add(115, 0, "high_gate", Ordinary("0 0 1 1 40 3","600 400 0 0 38 1"), marker: "`[gate]` 474 234");
        f.Add(115, 54, "high_source", Ordinary("0 0 1 1 40 7") + AnimatedRoomDoor(812,347), Permission(Quests("need quest", 3161)));
        return f.Parse();
    }
    internal static LocalTownRoutes LoginRegionRoutes(bool lockedExit=false)
    {
        var f=new CatalogFixture();
        f.Maps[CatalogFixture.Path("seria_room")]=NativeRoomRows("433 311 0 0 11 0","433 311 0 0 39 0","433 311 0 0 40 0","433 311 0 0 115 1");
        var doors=new Dictionary<(ushort,ushort),(ushort X,ushort Y)>{{(11,0),(433,311)},{(39,0),(434,312)},{(40,0),(435,313)},{(115,1),(436,314)}};
        foreach(var (town,area) in new (ushort,ushort)[]{(11,2),(39,5),(40,4),(115,0),(11,0),(39,0),(40,0),(115,1)})
            f.Add(town,area,$"login-{town}-{area}",doors.TryGetValue((town,area),out var door)?Ordinary($"{door.X} {door.Y} 0 0 38 1"):Ordinary());
        if(lockedExit)
        {
            f.Towns[38]=f.Towns[38].Replace("0 `map/synthetic/outdoor.map`", "0 `map/synthetic/outdoor.map`\n"+Permission("[need level]\n101\n"));
            f.Towns[11]=f.Towns[11].Replace("0 `map/synthetic/login-11-0.map`", "0 `map/synthetic/login-11-0.map`\n"+Permission("[need level]\n101\n"));
        }
        return f.Parse();
    }

    private static Task LoginReturns()
    {
        foreach(string[] anchors in new string[][]{[],["500 200 0 0 88 1","600 200 0 0 88 2"],["600 200 0 0 88 2"]})
        {
            var f=new CatalogFixture();
            f.Maps[CatalogFixture.Path("seria_room")]=NativeRoomRows(anchors);
            f.Add(88,0,"origin",Ordinary());f.Add(88,1,"anchor1",Ordinary());
            f.Add(88,2,"anchor2",Ordinary(),Permission("[need level]\n100\n"));
            var actor=Character(anchors.Length>1?(byte)100:(byte)99) with {Town=88,Area=0};
            Check.Equal(new LocalTownPoint(38,0,433,311,5),f.Parse().LoginRoomReturnPoint(actor));
        }
        var routes=LoginRegionRoutes();
        Check.Equal<LocalTownPoint?>(null,routes.LoginRoomReturnPoint(Character(100) with {Town=38,Area=1}));
        Check.Equal<LocalTownPoint?>(null,routes.LoginRoomReturnPoint(Character(100) with {Town=255}));
        Check.Equal(new LocalTownPoint(11,2,32768,200,5),routes.LoginRoomReturnPoint(Character(100) with {Town=38,Area=1,RoomReturnPoint=new(11,2,32768,200,5)}));
        return Task.CompletedTask;
    }

    private const string CatalogWarpXui = """
        <ROOT><CONTROL>
        <CNButton ID="STR:TeleportBtn0" townIndex="NUM:38" areaIndex="NUM:5" requireLevel="NUM:60" clearQuest="NUM:0" townXPos="NUM:530" townYPos="NUM:237" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn1" townIndex="NUM:40" areaIndex="NUM:4" requireLevel="NUM:50" clearQuest="NUM:0" townXPos="NUM:506" townYPos="NUM:268" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn5" townIndex="NUM:76" areaIndex="NUM:0" requireLevel="NUM:95" clearQuest="NUM:12121" townXPos="NUM:1040" townYPos="NUM:320" townAreaWidth="NUM:20" townAreaHeight="NUM:20" />
        <CNButton ID="STR:TeleportBtn7" townIndex="NUM:125" areaIndex="NUM:0" requireLevel="NUM:100" clearQuest="NUM:8717" townXPos="NUM:500" townYPos="NUM:330" townAreaWidth="NUM:200" townAreaHeight="NUM:80" localizeType="STR:chn" />
        <CNButton ID="STR:TeleportBtn3" townIndex="NUM:39" areaIndex="NUM:2" requireLevel="NUM:40" clearQuest="NUM:0" townXPos="NUM:355" townYPos="NUM:204" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn2" townIndex="NUM:39" areaIndex="NUM:0" requireLevel="NUM:23" clearQuest="NUM:10100" townXPos="NUM:1737" townYPos="NUM:245" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn4" townIndex="NUM:38" areaIndex="NUM:0" requireLevel="NUM:0" clearQuest="NUM:0" townXPos="NUM:570" townYPos="NUM:172" townAreaWidth="NUM:200" townAreaHeight="NUM:80" />
        <CNButton ID="STR:TeleportBtn6" townIndex="NUM:117" areaIndex="NUM:1" requireLevel="NUM:0" clearQuest="NUM:8927" townXPos="NUM:758" townYPos="NUM:228" townAreaWidth="NUM:200" townAreaHeight="NUM:80" localizeType="STR:chn" />
        </CONTROL></ROOT>
        """;

    internal static LocalTownRoutes CatalogWarpRoutes(bool menu = true)
    {
        var f = new CatalogFixture();
        f.Maps[CatalogFixture.Path("seria_room")] = NativeRoomRows("433 311 0 0 39 0","433 311 0 0 115 54","433 311 0 0 115 0")
            + "[town movable area with animation]\n[movable area]\n[area]\n363 327 150 40\n[is seria room warp]\n1\n[/movable area]\n[/town movable area with animation]\n";
        f.Add(39, 0, "menu_hendon", Ordinary() + AnimatedRoomDoor(1769,269),
            Permission("[need level]\n17\n" + Quests("need quest", 3156) + Quests("need quest or", 8101, 8102)));
        f.Add(39, 2, "menu_moonlight", Ordinary(), Permission("[need level]\n17\n" + Quests("need quest", 3156)));
        f.Add(115, 54, "menu_origin", Ordinary() + AnimatedRoomDoor(812,347), Permission("[need level]\n17\n" + Quests("need quest", 3161)));
        f.Add(117, 0, "menu_teaching_gate", Ordinary(), marker: "`[gate]` 474 234");
        f.Add(117, 1, "menu_teaching", Ordinary("340 341 100 50 117 2", "1045 163 50 100 38 1"), Permission("[need level]\n17\n"));
        f.Add(117, 2, "menu_teaching_inner", Ordinary("0 0 1 1 117 1"), Permission("[need level]\n17\n"));
        f.Add(117, 3, "menu_teaching_dungeon", Ordinary(), Permission("[need level]\n95\n"), "`[dungeon gate]` 202");
        f.Add(38, 5, "menu_death_valley", Ordinary(), Permission("[need level]\n1\n"+Quests("need quest",3280)));
        f.Add(40, 4, "menu_harbor", Ordinary(), Permission("[need level]\n24\n"+Quests("need quest",3194)));
        f.Add(76, 0, "menu_airship", Ordinary(), Permission("[need level]\n95\n"+Quests("need quest",12121)));
        f.Add(125, 0, "menu_miang", Ordinary(), Permission("[need level]\n100\n"+Quests("need quest",8717)));
        return f.Parse(menu ? CatalogWarpXui : null);
    }

    private const string SeonAirshipButton = "[button]\n12 `name` 96 `tooltip` 1 -1 78 0 940 310 0 0 94 -1 12122\n[/button]";

    internal static LocalTownRoutes SeonWarpGateRoutes(string section = "button list", string row = SeonAirshipButton, bool client110 = true)
    {
        var fixture = new CatalogFixture();
        fixture.Add(168, 1, "seon", Ordinary(), Permission(Quests("need quest", 21191)));
        fixture.Add(78, 0, "airship", Ordinary(), Permission(Quests("need quest", 12121)));
        return LocalTownRoutes.ParseCatalog(fixture.Towns, fixture.Maps, isClient110: client110,
            warpButtons: $"[{section}]\n{row}\n[/{section}]");
    }

    private static Task Client110SeonWarpGateSentinel()
    {
        var routes = SeonWarpGateRoutes();
        var actor = Character(110, 21191, 12121, 12122);
        var source = Point(168, 1, 980, 300);
        var target = Point(78, 0, 940, 310);
        Check.True(routes.AllowsClient110SeonWarpGate(actor, source, target));
        Check.True(!routes.AllowsSeriaWarp(actor, source, target, 5));
        Check.True(!routes.AllowsClient110SeonWarpGate(actor, source with { X = 65535 }, target));
        Check.True(!routes.AllowsClient110SeonWarpGate(actor, source with { Town = 38 }, target));
        Check.True(!routes.AllowsClient110SeonWarpGate(actor, source, target with { X = 941 }));
        Check.True(!routes.AllowsClient110SeonWarpGate(actor, source, target with { Direction = 6 }));
        Check.True(!routes.AllowsClient110SeonWarpGate(Character(93, 21191, 12121, 12122), source, target));
        Check.True(!routes.AllowsClient110SeonWarpGate(Character(110, 12121, 12122), source, target));
        Check.True(!routes.AllowsClient110SeonWarpGate(Character(110, 21191, 12122), source, target));
        Check.True(!routes.AllowsClient110SeonWarpGate(Character(110, 21191, 12121), source, target));
        Check.True(!SeonWarpGateRoutes("wahrheit button list").AllowsClient110SeonWarpGate(actor, source, target));
        Check.True(!SeonWarpGateRoutes(row: SeonAirshipButton.Replace("940 310 0 0", "940 310 1 1")).AllowsClient110SeonWarpGate(actor, source, target));
        Check.True(!SeonWarpGateRoutes(client110: false).AllowsClient110SeonWarpGate(actor, source, target));
        return Task.CompletedTask;
    }

    private static Task CatalogMenuQualifications()
    {
        var routes = CatalogWarpRoutes(); var source = Point(38, 1, 866, 228); var hendon = Point(39, 0, 1769, 269);
        var actor = Character(23, 3156, 10100, 8927, 8101);
        Check.True(routes.AllowsSeriaWarp(actor, source, hendon, 5));
        Check.True(routes.AllowsSeriaWarp(Character(23, 3156, 10100, 8927, 8102), source, hendon, 5));
        foreach (var denied in new[] { Character(23, 10100, 8927, 8101), Character(23, 3156, 10100, 8927), Character(22, 3156, 10100, 8927, 8101) })
            Check.True(!routes.AllowsSeriaWarp(denied, source, hendon, 5), "Catalog target AND/OR and menu level all remain required");
        Check.True(routes.AllowsTransition(Character(22, 3156, 8101) with{RoomReturnPoint=hendon}, source, hendon), "Ordinary remembered room return does not require menu level or menu quest");
        Check.True(!CatalogWarpRoutes(menu: false).AllowsSeriaWarp(actor, source, hendon, 5), "An ordinary room return cannot supply missing XUI menu authority");
        var wuling = Point(117, 1, 898, 255);
        Check.True(routes.AllowsSeriaWarp(actor, source, wuling, 5));
        Check.True(!routes.AllowsTransition(actor, source, wuling) && !routes.AllowsSeriaWarp(actor, source, wuling, 0));
        Check.True(!routes.AllowsSeriaWarp(actor, source, Point(38, 0, 598, 241), 5));
        Check.True(routes.AllowsSeriaWarp(actor, source, Point(38, 0, 598, 241), 6));
        Check.True(routes.AllowsPosition(Character(17), Point(117, 2)) && routes.AllowsTransition(Character(17), wuling, Point(117, 2)), "All declared teaching areas keep their own ordinary graph");
        Check.True(routes.AllowsTransition(actor, wuling, source));
        Check.Equal(routes.RoomEntryPoint, routes.RoomEntry(actor with { Town = 117, Area = 1 }));
        Check.True(!routes.RecordsRoomReturnFrom(117, 1) && routes.RecordsRoomReturnFrom(115, 54));
        var moonlightActor = Character(40, 3156);
        var moonlight = Point(39, 2, 355, 204);
        foreach (var allowed in new[] { moonlight, Point(39, 2, 554, 283), Point(39, 2, 499, 209) })
            Check.True(routes.AllowsSeriaWarp(moonlightActor, source, allowed, 5));
        foreach (var denied in new[] { Character(39, 3156), Character(40), Character(40, 10100) })
            Check.True(!routes.AllowsSeriaWarp(denied, source, moonlight, 5), "Moonlight needs menu level40 and target quest3156");
        foreach (var outside in new[] { Point(39, 2, 354, 204), Point(39, 2, 355, 203), Point(39, 2, 555, 204), Point(39, 2, 355, 284) })
            Check.True(!routes.AllowsSeriaWarp(moonlightActor, source, outside, 5));
        Check.True(!routes.AllowsSeriaWarp(moonlightActor, source, moonlight, 6));
        Check.True(!routes.AllowsSeriaWarp(moonlightActor, Point(38, 0), moonlight, 5));
        Check.True(!routes.AllowsTransition(moonlightActor, source, moonlight), "Menu does not create an ordinary road");
        return Task.CompletedTask;
    }

    // Called by the existing full-resource case after its single owner prepares
    // the catalog; no second production PVF load is hidden inside this helper.
    internal static Task ValidateActualResources(LocalTownRoutes routes, int expectedProbeCount,
        int expectedTownCount, int expectedDeclaredAreas, int expectedPreparedAreas, int expectedMapProbes)
    {
        Check.Equal(expectedTownCount, routes.TownCount); Check.Equal(expectedDeclaredAreas, routes.DeclaredAreaCount); Check.Equal(expectedPreparedAreas, routes.Prepare());
        Check.Equal(expectedProbeCount, routes.ResourceProbes.Length);
        Check.Equal(expectedMapProbes, routes.ResourceProbes.Count(probe => probe.Path.EndsWith(".map", StringComparison.OrdinalIgnoreCase)));
        Check.Equal(expectedTownCount, routes.ResourceProbes.Count(probe => probe.Path.EndsWith(".twn", StringComparison.OrdinalIgnoreCase)));
        Check.True(routes.DeclaredRouteCount > 800, "Whole catalog retains ordinary, animated and phase declarations");
        var character = Character(100, 3156, 3159, 3161, 3223, 3248, 3280, 3616, 3194, 3332);
        foreach(var (town,area,x,y) in new (ushort,ushort,ushort,ushort)[]{(38,0,622,196),(11,2,2032,185),(39,5,596,144)})
            Check.Equal(new LocalTownPoint(town,0,x,y,5),routes.LoginRoomReturnPoint(character with {Town=town,Area=area,X=734,Y=251,Direction=7}));
        foreach(var (area,quests) in new (ushort,ushort[])[]{(0,[5936]),(1,[5936,6045])})
        {
            var blackMarket=Character(100,quests) with{Town=54,Area=area,X=1200,Y=470,Direction=7};
            Check.Equal(new LocalTownPoint(54,area,1050,462,5),routes.LoginRoomReturnPoint(blackMarket));
        }
        var west=routes.LoginRoomReturnPoint(character with{Town=40,Area=4,X=734,Y=251,Direction=7});
        Check.True(west is {Town:40,Area:0},"West Coast side areas inherit the currently qualified main street");
        int loginAreas=0;var loginTowns=new HashSet<ushort>();
        for(ushort town=0;town<256;town++)for(ushort area=0;area<256;area++)
        {
            var saved=character with {Town=town,Area=area,X=734,Y=251,Direction=7};
            if(!routes.AllowsPosition(saved,new(town,area,saved.X,saved.Y,saved.Direction)))continue;
            Check.Equal(routes.RoomEntryPoint,routes.RoomEntry(saved));loginAreas++;loginTowns.Add(town);
        }
        Check.True(loginAreas>100&&loginTowns.Count>30,"Real PVF login policy must cover the qualified town catalog beyond room-door areas");
        foreach (var (from, to) in new[] { (Point(40, 3), Point(40, 7)), (Point(40, 7), Point(40, 3)),
                     (Point(39, 0), Point(41, 3)), (Point(42, 0), Point(42, 1)), (Point(42, 1), Point(42, 0)),
                     (Point(43, 0), Point(43, 1)), (Point(43, 1), Point(43, 0)) })
            Check.True(routes.AllowsTransition(character, from, to), $"Actual declared road {from.Town}/{from.Area}->{to.Town}/{to.Area}");
        Check.True(!routes.AllowsTransition(Character(100, 3156, 3159), Point(40, 3), Point(40, 7)), "Sky Castle requires completed 3161");
        Check.True(!routes.AllowsTransition(Character(16, 3159, 3161), Point(40, 3), Point(40, 7)));
        Check.True(!routes.AllowsTransition(character, Point(42, 0), Point(43, 0)), "An absent cross-town link is not inferred");
        foreach(ushort area in new ushort[]{0,1,2})Check.True(routes.AllowsPosition(character,Point(98,area)),"Ozma CommonMap resources resolve through their native root");
        // 119/0 resolves via (r)Gate_dnfaos.map, exposes placed NPC 32 (187,195), and enforces level 95.
        Check.True(routes.AllowsPosition(character, Point(119, 0)));
        Check.Equal(Point(119, 0, 474, 234), routes.ChannelEntry(119, character)!);
        Check.True(routes.AllowsTransition(character, Point(119, 0), Point(119, 1)));
        Check.True(routes.AllowsTransition(character, Point(119, 1), Point(119, 0)));
        Check.True(routes.HasNpc(character with { Town = 119, Area = 0 }, new(32, 119, 0, 187, 195, "")));
        Check.True(!routes.HasNpc(Character(94) with { Town = 119, Area = 0 }, new(32, 119, 0, 187, 195, "")));
        Check.True(!routes.AllowsPosition(Character(94), Point(119, 0)));
        Check.True(!routes.AllowsTransition(Character(94), Point(119, 0), Point(119, 1)));
        Check.True(!routes.CatalogGaps.Any(gap => gap.Town == 119 && gap.Area == 0));
        // 75/0 (Death Valley episode) admits active 6061..6066 before 6066 clears.
        var activeEpisode = character with
        {
            Gameplay = character.Gameplay with
            {
                Quests = character.Gameplay.Quests with
                {
                    Active = character.Gameplay.Quests.Active.Add(6061, new("synthetic", [1], ImmutableHashSet<string>.Empty))
                }
            }
        };
        Check.True(routes.AllowsPosition(activeEpisode, Point(75, 0)));
        Check.True(!routes.AllowsPosition(activeEpisode with { Level = 94 }, Point(75, 0)));
        Check.True(!routes.AllowsPosition(character, Point(75, 0)));
        Check.True(!routes.CatalogGaps.Any(gap => gap.Town == 75 && gap.Area == 0));
        // Operation Hope minimap fallback and Heaven2/DarkSide empty-[area] normalization.
        Check.True(routes.ResourceProbes.Any(probe => probe.Path.Equals("region/minimap/operation_hope.mm", StringComparison.OrdinalIgnoreCase)));
        Check.True(!routes.CatalogGaps.Any(gap => gap.Path.Contains("Operation_Hope", StringComparison.OrdinalIgnoreCase)));
        Check.True(!routes.CatalogGaps.Any(gap => gap.Town == 38 && gap.Area == 0 && gap.Path.Contains("region", StringComparison.OrdinalIgnoreCase)));
        Check.True(!routes.CatalogGaps.Any(gap => gap.Reason.Contains("NPC minimap area boundary is incomplete", StringComparison.OrdinalIgnoreCase)));
        // Geometry/teleport metadata notes remain inspectable while consolidated out of warnings.
        Check.True(routes.MetadataNotes.Count(n => n.Tag == "virtual movable area") >= 526);
        Check.True(routes.MetadataNotes.Count(n => n.Tag == "town movable area arrival offset") >= 3);
        Check.True(routes.MetadataNotes.Count(n => n.Tag == "can teleport") >= 96);
        Check.True(!routes.CatalogGaps.Any(gap=>gap.Town==135 && gap.Area==0 && gap.Path.StartsWith("map/Live/",StringComparison.OrdinalIgnoreCase)));
        Check.True(!routes.AllowsPosition(character, Point(255, 0)));
        foreach (var gate in new[] { Point(4, 0), Point(42, 0), Point(115, 0) }) Check.True(!routes.IsRoom(gate.Town, gate.Area));
        File.WriteAllText(System.IO.Path.Combine(Program.Work, "actual-town-catalog.json"), JsonSerializer.Serialize(new
        {
            Mode = "ActualReadonlyTownCatalog", Program.Build, routes.TownCount, routes.DeclaredAreaCount,
            PreparedBaseAreas = routes.Prepare(), routes.DeclaredRouteCount, ReadMapCount = expectedMapProbes,LoginAreas=loginAreas,LoginTowns=loginTowns.Count,
            MetadataNoteCount = routes.MetadataNotes.Length, ProtocolNoteCount = routes.ProtocolNotes.Length,
            InactiveActivityNpcCount = routes.InactiveActivityNpcs.Length,
            routes.ResourceProbes, routes.CatalogGaps, ClientUI = "NOT_OBSERVED", Collision = "NOT_OBSERVED"
        }, new JsonSerializerOptions { WriteIndented = true }));
        return Task.CompletedTask;
    }
}
