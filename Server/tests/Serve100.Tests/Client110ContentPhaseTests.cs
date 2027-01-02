using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110ContentPhaseTests
{
    public static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("ContentPhase parse, max levels and options validation", ParseAndOptionsValidation);
        yield return ("ContentPhase filters 110CN channels per phase and includes EvildomWar ch54 within 32 limit", ChannelsFilteredPerPhase);
        yield return ("ContentPhase enforces dungeon and quest gates across all 5 phases", DungeonAndQuestGates);
        yield return ("ContentPhase converges festival events and disables Seria 521", FestivalEventsAndSeriaDisabled);
        yield return ("ContentPhase phase_checkin_110 drives Cap95 and Cap100 auto daily mail and milestones", PhaseCheckinAutoMail);
        yield return ("ContentPhase Cap95 progression cap and EvildomWar 110CN N1661 wire/PVF compatibility", ProgressionCap95AndEvildom110);
    }

    private static Task ParseAndOptionsValidation()
    {
        Assert(LocalContentPhaseRules.Parse(null) == LocalContentPhase.Cap110Full, "Default phase must be Cap110Full");
        Assert(LocalContentPhaseRules.Parse("Cap95") == LocalContentPhase.Cap95, "Cap95 parse");
        Assert(LocalContentPhaseRules.Parse("cap100") == LocalContentPhase.Cap100, "Cap100 parse");
        Assert(LocalContentPhaseRules.Parse("Cap110Basic") == LocalContentPhase.Cap110Basic, "Cap110Basic parse");
        Assert(LocalContentPhaseRules.Parse("Cap110Legion") == LocalContentPhase.Cap110Legion, "Cap110Legion parse");
        Assert(LocalContentPhaseRules.Parse("Cap110Full") == LocalContentPhase.Cap110Full, "Cap110Full parse");

        Assert(LocalContentPhaseRules.MaxLevel(LocalContentPhase.Cap95) == 95, "Cap95 max level");
        Assert(LocalContentPhaseRules.MaxLevel(LocalContentPhase.Cap100) == 100, "Cap100 max level");
        Assert(LocalContentPhaseRules.MaxLevel(LocalContentPhase.Cap110Basic) == 110, "Cap110Basic max level");
        Assert(LocalContentPhaseRules.MaxLevel(LocalContentPhase.Cap110Legion) == 110, "Cap110Legion max level");
        Assert(LocalContentPhaseRules.MaxLevel(LocalContentPhase.Cap110Full) == 110, "Cap110Full max level");

        bool threw = false;
        try { _ = LocalContentPhaseRules.Parse("InvalidPhase"); }
        catch (InvalidOperationException) { threw = true; }
        Assert(threw, "Invalid phase must throw InvalidOperationException");

        var options = new LocalEntryOptions { ContentPhase = "Cap95" };
        Assert(options.ResolvedMaxLevelCap(client110Bridge: true) == 95, "Cap95 bridge max cap must be 95");
        Assert(options.ResolvedMaxLevelCap(client110Bridge: false) is null, "100-cap legacy mode stays unchanged when MaxLevelCap=0");

        var policy = new LocalExperiencePresentationPolicy(10_000_000, [1_000_000UL], 95);
        var projected = policy.Project(95, 11_500_000);
        Assert(projected.Experience == 10_000_000 && projected.MasteryLevel == 1 && projected.MasteryExperience == 500_000,
            "ExperiencePresentation must support level 95 cap");
        return Task.CompletedTask;
    }

    private static Task ChannelsFilteredPerPhase()
    {
        string scriptPath = Path.Combine(ResolveServerRoot(), "Data", "channel_info.etc");
        Assert(File.Exists(scriptPath), "Data/channel_info.etc must exist");

        var cap95 = LocalChannelCatalog.Read(scriptPath, includeOculus: true, includeSpecialLobbies: true, includeRaids: true, includeClient110: true, contentPhase: LocalContentPhase.Cap95);
        var ids95 = cap95.Entries.Select(e => e.Id).ToHashSet();
        Assert(ids95.Contains(32) && ids95.Contains(45) && ids95.Contains(50) && ids95.Contains(52) && ids95.Contains(54),
            "Cap95 must publish Luke(32), Fiendwar(45), Prey(50), Wuling(52), EvildomWar(54)");
        Assert(!ids95.Contains(23) && !ids95.Contains(63) && !ids95.Contains(67) && !ids95.Contains(69) && !ids95.Contains(72) && !ids95.Contains(73) && !ids95.Contains(76),
            "Cap95 must hide 100-cap special/raid channels");
        Assert(!ids95.Contains(80) && !ids95.Contains(81) && !ids95.Contains(82) && !ids95.Contains(83) && !ids95.Contains(84) && !ids95.Contains(87) && !ids95.Contains(88) && !ids95.Contains(91),
            "Cap95 must hide all 110-cap channels");
        Assert(ids95.Count <= 32, $"Cap95 channel count {ids95.Count} exceeds 32");

        var cap100 = LocalChannelCatalog.Read(scriptPath, includeOculus: true, includeSpecialLobbies: true, includeRaids: true, includeClient110: true, contentPhase: LocalContentPhase.Cap100);
        var ids100 = cap100.Entries.Select(e => e.Id).ToHashSet();
        Assert(ids100.Contains(54) && ids100.Contains(23) && ids100.Contains(63) && ids100.Contains(67) && ids100.Contains(69) && ids100.Contains(72) && ids100.Contains(73) && ids100.Contains(76),
            "Cap100 must publish 100-cap channels plus EvildomWar(54)");
        Assert(!ids100.Contains(80) && !ids100.Contains(81) && !ids100.Contains(82), "Cap100 must hide 110 channels");

        var cap110Basic = LocalChannelCatalog.Read(scriptPath, includeOculus: true, includeSpecialLobbies: true, includeRaids: true, includeClient110: true, contentPhase: LocalContentPhase.Cap110Basic);
        var idsBasic = cap110Basic.Entries.Select(e => e.Id).ToHashSet();
        Assert(idsBasic.Contains(80) && !idsBasic.Contains(81) && !idsBasic.Contains(82) && !idsBasic.Contains(83) && !idsBasic.Contains(84) && !idsBasic.Contains(88) && !idsBasic.Contains(91),
            "Cap110Basic must unlock Noblesse(80) only");

        var cap110Legion = LocalChannelCatalog.Read(scriptPath, includeOculus: true, includeSpecialLobbies: true, includeRaids: true, includeClient110: true, contentPhase: LocalContentPhase.Cap110Legion);
        var idsLegion = cap110Legion.Entries.Select(e => e.Id).ToHashSet();
        Assert(idsLegion.Contains(81) && idsLegion.Contains(83) && idsLegion.Contains(84) && idsLegion.Contains(88),
            "Cap110Legion must unlock Ispins/PreBakal/Cloister/GaeBolg");
        Assert(!idsLegion.Contains(82) && !idsLegion.Contains(87) && !idsLegion.Contains(91),
            "Cap110Legion must still hide Bakal/UnknownForest/Dusky");

        var cap110Full = LocalChannelCatalog.Read(scriptPath, includeOculus: true, includeSpecialLobbies: true, includeRaids: true, includeClient110: true, contentPhase: LocalContentPhase.Cap110Full);
        var idsFull = cap110Full.Entries.Select(e => e.Id).ToHashSet();
        Assert(idsFull.Contains(54) && idsFull.Contains(82) && idsFull.Contains(87) && idsFull.Contains(91),
            "Cap110Full must retain EvildomWar(54) and unlock Bakal/UnknownForest/Dusky");
        Assert(cap110Full.Entries.Count <= 32, $"Cap110Full channel count {cap110Full.Entries.Count} must stay <= 32");

        var srvOptions = new ServerOptions { Client110BridgeEnabled = true, GamePort = 28019 };
        srvOptions.ConfigureLocalGameChannels(includeSpecialLobbies: true, includeRaids: true);
        Assert(srvOptions.AdditionalGameChannels.Count <= 31 && srvOptions.AdditionalGameChannels.ContainsKey(54),
            "ConfigureLocalGameChannels must stay <= 31 and include ch54");
        return Task.CompletedTask;
    }

    private static Task DungeonAndQuestGates()
    {
        // Cap95: 95 content allowed; 100-cap (even minLv=95 Ghent 100000002) and 110-cap blocked
        Assert(LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap95, 0, LocalHarlemHellRules.SuperCelestialRiftDungeonId, 95, out _), "Cap95 allows Harlem Super Rift 7191");
        Assert(!LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap95, 183, 100000002u, 95, out string? ghentReason) && !string.IsNullOrWhiteSpace(ghentReason), "Cap95 blocks Ghent Palace");
        Assert(!LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap95, 182, LocalWisdomRules.Dungeon, 96, out _), "Cap95 blocks Wisdom");
        Assert(!LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap95, 163, 100003126u, 17, out _), "Cap95 blocks Elvenmere");

        // Cap100: 100 content allowed; 110 white dungeons (even minLv=100) and advanced blocked
        Assert(LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap100, 183, 100000002u, 95, out _), "Cap100 allows Ghent Palace");
        Assert(LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap100, 182, LocalWisdomRules.Dungeon, 96, out _), "Cap100 allows Wisdom");
        Assert(!LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap100, 324, 100002950u, 100, out _), "Cap100 blocks 110 white dungeon even with minLv=100");
        Assert(!LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap100, 323, 400001561u, 110, out _), "Cap100 blocks Meister");

        // Cap110Basic: 110 white + Meister/DCOD/Noblesse/Storm allowed; Legion & Seon blocked
        Assert(LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap110Basic, 324, 100002950u, 100, out _), "Cap110Basic allows 110 white");
        Assert(LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap110Basic, 323, 400001561u, 110, out _), "Cap110Basic allows Meister");
        Assert(LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap110Basic, 350, 100003221u, 110, out _), "Cap110Basic allows Storm Wrath even via Gate 350");
        Assert(!LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap110Basic, 350, 100003305u, 110, out _), "Cap110Basic blocks Arbitrator on Gate 350");
        Assert(!LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap110Basic, 330, 100002985u, 110, out _), "Cap110Basic blocks Ispins");

        // Cap110Legion: Ispins/PreBakal/Cloister/GaeBolg allowed; Bakal/Seon/Dusky blocked
        Assert(LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap110Legion, 330, 100002985u, 110, out _), "Cap110Legion allows Ispins");
        Assert(LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap110Legion, 355, 100003322u, 110, out _), "Cap110Legion allows GaeBolg");
        Assert(!LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap110Legion, 356, 100003312u, 110, out _), "Cap110Legion blocks WhiteCloudValley");
        Assert(!LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap110Legion, 359, 100003431u, 110, out _), "Cap110Legion blocks DuskyIsland");

        // Cap110Full: everything allowed
        Assert(LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap110Full, 359, 100003431u, 110, out _), "Cap110Full allows DuskyIsland");
        Assert(LocalContentPhaseRules.IsDungeonAllowed(LocalContentPhase.Cap110Full, 350, 100003305u, 110, out _), "Cap110Full allows Arbitrator");

        // Quests: Cap95 blocks lv100 quest and 3rd awakening
        var q3rd = new LocalQuestDefinition(6420, LocalQuestKind.MeetNpc, 0, [], "h", 95, 110, -1, -1, 0, "[epic]", 0,
            [], [], [], [], [], [], [], [], new LocalQuestAwakening(-1, -1, 3));
        var q100 = new LocalQuestDefinition(12000, LocalQuestKind.MeetNpc, 0, [], "h", 100, 110, -1, -1, 0, "[epic]", 0,
            [], [], [], [], [], [], [], [], null);
        Assert(!LocalContentPhaseRules.IsQuestAllowed(LocalContentPhase.Cap95, q3rd, 95), "Cap95 blocks 3rd awakening quest");
        Assert(!LocalContentPhaseRules.IsQuestAllowed(LocalContentPhase.Cap95, q100, 95), "Cap95 blocks lv100 quest");
        Assert(LocalContentPhaseRules.IsQuestAllowed(LocalContentPhase.Cap100, q3rd, 100), "Cap100 allows 3rd awakening quest");
        Assert(LocalContentPhaseRules.IsQuestAllowed(LocalContentPhase.Cap100, q100, 100), "Cap100 allows lv100 quest");
        return Task.CompletedTask;
    }

    private static Task FestivalEventsAndSeriaDisabled()
    {
        string dir = Path.Combine(ResolveServerRoot(), "Data", "110CN");
        var baseCatalog = Client110FestivalCatalog.LoadFromDirectory(dir);
        Assert(baseCatalog.SeriaProducts.IsEmpty, "Seria special shop (521) must be disabled in festival_catalog_110.json");
        Assert(!baseCatalog.GetActiveEventIds().Contains(Client110SeriaStore.EventId), "521 must not be active");

        var c95 = baseCatalog.ForContentPhase(LocalContentPhase.Cap95);
        var e95 = c95.GetActiveEventIds().ToHashSet();
        Assert(!e95.Contains(4171) && !e95.Contains(368) && !e95.Contains(851) && !e95.Contains(518)
            && !e95.Contains(2208) && !e95.Contains(313) && !e95.Contains(2370) && !e95.Contains(2666)
            && !e95.Contains(2699) && !e95.Contains(4163) && !c95.DaphneEnabled,
            "Cap95 must hide 100/110/Seon events and 110 native attendance");
        Assert(e95.Contains(2156) && e95.Contains(2554) && e95.Contains(266), "Cap95 keeps generic/2020s festival events");

        var e100 = baseCatalog.ForContentPhase(LocalContentPhase.Cap100).GetActiveEventIds().ToHashSet();
        Assert(e100.Contains(4171) && !e100.Contains(2208) && !e100.Contains(368), "Cap100 unlocks Fate 4171 only");

        var cBasic = baseCatalog.ForContentPhase(LocalContentPhase.Cap110Basic);
        var eBasic = cBasic.GetActiveEventIds().ToHashSet();
        Assert(eBasic.Contains(2208) && eBasic.Contains(368) && cBasic.DaphneEnabled && !eBasic.Contains(313) && !eBasic.Contains(2370),
            "Cap110Basic unlocks Weekly 2208 and Growth Support, keeps 313/2370 locked");

        var eLegion = baseCatalog.ForContentPhase(LocalContentPhase.Cap110Legion).GetActiveEventIds().ToHashSet();
        Assert(eLegion.Contains(313) && !eLegion.Contains(2370) && !eLegion.Contains(2666),
            "Cap110Legion unlocks HoneyTime 313, keeps 2370/2666 locked");

        var eFull = baseCatalog.ForContentPhase(LocalContentPhase.Cap110Full).GetActiveEventIds().ToHashSet();
        Assert(eFull.Contains(2370) && eFull.Contains(2666) && !eFull.Contains(521),
            "Cap110Full unlocks 2370/2666 while keeping 521 disabled");
        return Task.CompletedTask;
    }

    private static Task PhaseCheckinAutoMail()
    {
        string dir = Path.Combine(ResolveServerRoot(), "Data", "110CN");
        var checkins = Client110AttendanceEventCatalog.LoadPhaseCheckins(dir);
        Assert(checkins.ContainsKey(LocalContentPhase.Cap95) && checkins.ContainsKey(LocalContentPhase.Cap100),
            "phase_checkin_110.json must define Cap95 and Cap100");

        string validHash = new('a', 64);
        LocalItemTemplate MakeTemplate(uint tid) => new(
            TemplateId: tid,
            Kind: LocalItemKind.Stackable,
            FirstBagSlot: 65,
            LastBagSlot: 120,
            WornSlot: ushort.MaxValue,
            NativeStackLimit: 1000,
            MaximumDurability: 0,
            MinimumLevel: 1,
            UsableJobs: ushort.MaxValue,
            ResourceHash: validHash);

        var templates = ImmutableDictionary.CreateBuilder<uint, LocalItemTemplate>();
        foreach (var cfg in checkins.Values)
        {
            foreach (var r in cfg.DailyRewards)
                templates[r.TemplateId] = MakeTemplate(r.TemplateId);
            foreach (var ms in cfg.Milestones)
                templates[ms.Reward.TemplateId] = MakeTemplate(ms.Reward.TemplateId);
        }
        var catalog = new Client110AttendanceEventCatalogData(null, null, null, templates.ToImmutable())
        {
            PhaseCheckins = checkins
        };

        var (seedAccount, assets, _) = LocalDamageFontTests.Seed();
        var character = seedAccount.Selected! with { Level = 95 };
        var account = seedAccount with
        {
            Phase = LocalEntryPhase.TownReady,
            Characters = [character],
            Selected = character
        };

        var day1 = new DateTimeOffset(2027, 1, 2, 10, 0, 0, TimeSpan.FromHours(8));
        var plan1 = Client110AttendanceEventsRules.Plan(account, assets, null,
            new Client110AttendanceEventsCommand(1, Client110AttendanceOperation.Sync, Arg0: 0, Arg1: (int)LocalContentPhase.Cap95),
            catalog, null, null, day1);
        Assert(plan1.MailDelivered && !string.IsNullOrWhiteSpace(plan1.PhaseCheckinNotice), "Cap95 Day 1 must deliver mail and notice");
        Assert(plan1.Character.Gameplay.Mailbox.Mails.Length == 1, "Cap95 Day 1 sends 1 daily mail");

        // Same day login is idempotent
        var plan1Dup = Client110AttendanceEventsRules.Plan(account with { Selected = plan1.Character }, plan1.Assets, plan1.Next,
            new Client110AttendanceEventsCommand(2, Client110AttendanceOperation.Sync, Arg0: 0, Arg1: (int)LocalContentPhase.Cap95),
            catalog, null, null, day1.AddHours(2));
        Assert(!plan1Dup.MailDelivered && plan1Dup.PhaseCheckinNotice is null, "Same-day repeat login must not re-deliver");

        // Day 2 & Day 3 (Day 3 hits 3-day milestone -> 2 mails!)
        var plan2 = Client110AttendanceEventsRules.Plan(account with { Selected = plan1.Character }, plan1.Assets, plan1.Next,
            new Client110AttendanceEventsCommand(3, Client110AttendanceOperation.Sync, Arg0: 0, Arg1: (int)LocalContentPhase.Cap95),
            catalog, null, null, day1.AddDays(1));
        Assert(plan2.MailDelivered && plan2.Character.Gameplay.Mailbox.Mails.Length == 2, "Cap95 Day 2 delivers 2nd mail");

        var plan3 = Client110AttendanceEventsRules.Plan(account with { Selected = plan2.Character }, plan2.Assets, plan2.Next,
            new Client110AttendanceEventsCommand(4, Client110AttendanceOperation.Sync, Arg0: 0, Arg1: (int)LocalContentPhase.Cap95),
            catalog, null, null, day1.AddDays(2));
        Assert(plan3.MailDelivered && plan3.Character.Gameplay.Mailbox.Mails.Length == 4,
            "Cap95 Day 3 must deliver daily mail + 3-day milestone mail");

        // Switching to Cap100 starts fresh Cap100 checkin independently
        var plan100 = Client110AttendanceEventsRules.Plan(account with { Selected = plan3.Character }, plan3.Assets, plan3.Next,
            new Client110AttendanceEventsCommand(5, Client110AttendanceOperation.Sync, Arg0: 0, Arg1: (int)LocalContentPhase.Cap100),
            catalog, null, null, day1.AddDays(2));
        Assert(plan100.MailDelivered && plan100.Character.Gameplay.Mailbox.Mails.Length == 5,
            "Cap100 tracks its own phase checkin progress independently");
        return Task.CompletedTask;
    }

    private static Task ProgressionCap95AndEvildom110()
    {
        // Verify N1661 110CN dual-U32 wire format
        var members = new[]
        {
            new LocalEvildomWarMemberRewardView(0, [new LocalEvildomWarItemRewardView(0, 10310786u, 5u, 0u)])
        };
        byte[] legacy = LocalEvildomWarPackets.Rewards(12345u, members);
        byte[] wire110 = LocalEvildomWarPackets.Rewards110(12345u, members, extra110: 0u);
        Assert(wire110.Length == legacy.Length + 4, "110CN N1661 must be exactly 4 bytes longer than legacy");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(wire110.AsSpan(0, 4)) == 12345u, "N1661 elapsedMs");
        Assert(BinaryPrimitives.ReadUInt32LittleEndian(wire110.AsSpan(4, 4)) == 0u, "N1661 extra110");
        Assert(wire110[8] == 1, "N1661 memberCount");

        // If real 110CN Script.pvf is present locally, verify both Cap95 progression load and EvildomWar 4-mode load end-to-end
        string realPvf = @"C:\Games\110CN\110CN\Script.pvf";
        string profile = Path.Combine(ResolveServerRoot(), "Data", "Client110Profile.json");
        if (File.Exists(realPvf) && File.Exists(profile))
        {
            var pvf = new PvfResourceProvider(realPvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
            var prog95 = new LocalProgressionCatalog(pvf, maxLevelCap: 95);
            prog95.Prepare([0]);
            Assert(prog95.EffectiveMaxLevel == 95, "Real 110CN PVF progression with Cap95 must have EffectiveMaxLevel=95");
            Assert(prog95.ThresholdForNext(94) < long.MaxValue, "Lv94->95 threshold must remain valid");
            Assert(prog95.ThresholdForNext(95) == long.MaxValue, "Lv95->96 threshold must be clamped to MaxValue");
            Assert(prog95.ExperiencePresentation is { MaximumLevel: 95 }, "ExperiencePresentation must cap at 95");

            var ewCatalog = new LocalEvildomWarCatalog(pvf, unlimitedChallenges: false);
            int modeCount = ewCatalog.Prepare();
            Assert(modeCount == 4, $"Real 110CN EvildomWar must load 4 intact modes (0/1/2/6), got {modeCount}");
            Assert(ewCatalog.Modes.Select(m => m.Mode).Order().SequenceEqual([(ushort)0, (ushort)1, (ushort)2, (ushort)6]),
                "EvildomWar 110CN modes must be 0,1,2,6");
            var commerce = new LocalCommerceCatalog(pvf);
            var ewRewards = new LocalEvildomWarRewardCatalog(ewCatalog, commerce);
            Assert(ewRewards.Prepare() == 4, "EvildomWarRewardCatalog must prepare all 4 modes on 110CN PVF");
        }
        return Task.CompletedTask;
    }

    private static string ResolveServerRoot()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            if (File.Exists(Path.Combine(dir, "Data", "channel_info.etc")))
                return dir;
            dir = Path.GetDirectoryName(dir) ?? "";
        }
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException("Assertion failed: " + message);
    }
}
