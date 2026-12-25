using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class Client110ActiveEventsFixTests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN N108 embeds BattlePass 2520 and expiry EventParam alongside 2413", BattlePassN108Encoding);
        yield return ("110CN Return op=5 target=201 and non-reward activity reports outside town", ReturnWindow201AndNonTownReport);
        yield return ("110CN Rune random box accepts 9999 three-way split and prepares 490026329", RuneBox9999AndActual490026329);
        yield return ("110CN CollectBox unlocks #12/#13 and festival catalog disables unimplemented 2023 shells", CollectBox12And13AndFestivalCatalog);
        yield return ("110CN C680/ACK680 asymmetric 7B reject and 45B accept wire contract", EventReward680WireAndHandler);
        yield return ("110CN C1873/ACK1873/N2035 epic theory query sync returns 361B N2035 and 5B ACK", EpicTheory1873WireAndHandler);
        yield return ("110CN Event 2699 CardLottery (瑞兔送福) C2144/ACK2144/N2447 full gameplay, mail delivery, and PVF boxes", CardLottery2699EndToEndAndPvfBoxes);
        yield return ("110CN cloud audit fixes: common-inventory mail claim (490713643), warrior roar potion (2600655), 7123 difficulty 1", CloudAuditFixes20261203);
        yield return ("110CN cloud audit 2026-12-04 P0/P1: C19 occupied cargo relocate, C33 HuntMonster 0x10, C34 ClearMap layer & 110CN damage fonts", CloudAuditP0P1Fixes20261204);
        yield return ("110CN cloud audit 2026-12-04 batch 9 opcodes: C65/C209/C316/C404/C500/C798/C1526/C1676/C1921 wire & handlers", CloudAuditBatch9Opcodes20261204);
        yield return ("110CN TrainingRoom persistent E2E: C1528 chunk merge + C1529 stopwatch -> C1526/C1527 exact wire & storage", TrainingRoomPersistentEndToEnd);
        yield return ("110CN DungeonAndLife persistent E2E: C1921 build/upgrade/move/deco + C1908 tree -> N2089/N2086/N2096", DungeonAndLifePersistentEndToEnd);
        yield return ("110CN TitleBook persistent E2E: C560 animation + C404 put + N344 5-cat + C405 get/direct-equip swap N14 + 11B unlock fail", TitleBookPersistentEndToEnd);
        yield return ("110CN B71 social add after relog leaves both request lists empty", () => FriendWriteLogin(1431));
        yield return ("110CN B71 social accept after logout keeps the invitation", () => FriendWriteLogin(1432));
        yield return ("110CN B71 social delete cannot follow a different account at the same epoch", () => FriendWriteLogin(1433));
        yield return ("110CN B71 social refuse after relog keeps both request records", () => FriendWriteLogin(1434));
        yield return ("110CN B71 social stale memo edit is discarded after waiting for the writer", () => FriendWriteLogin(1435));
        yield return ("110CN B71 social stale group edit is discarded after waiting for the writer", () => FriendWriteLogin(1675));
        yield return ("110CN B71 social asset revision still permits accepting a request", () => FriendWriteLogin(1432, true));
        yield return ("110CN B69 social add drops the request list on relog during the ACK", () => FriendReplyLogin(1431, ReplyChange.Relog));
        yield return ("110CN B69 social accept drops a private ACK after logout during peer delivery", () => FriendReplyLogin(1432, ReplyChange.Exit));
        yield return ("110CN B69 social accept rechecks the queued ACK before the socket write", () => FriendReplyLogin(1432, ReplyChange.Queued));
        yield return ("110CN B69 social accept stops both lists on relog during the ACK", () => FriendReplyLogin(1432, ReplyChange.Relog));
        yield return ("110CN B69 social accept drops the final list on account change at the same epoch", () => FriendReplyLogin(1432, ReplyChange.Account));
        yield return ("110CN B69 social accept keeps the full reply across an asset revision", () => FriendReplyLogin(1432, ReplyChange.Revision));
        yield return ("110CN B54 social refresh stops if the login changes during the store read", () => FriendRefresh(RefreshStep.Read));
        yield return ("110CN B54 social refresh drops private friend data after logout during groups", () => FriendRefresh(RefreshStep.Groups));
        yield return ("110CN B54 social refresh binds requests to the original account even at the same epoch", () => FriendRefresh(RefreshStep.Friends));
        yield return ("110CN B54 social refresh prunes both directions at the deadline while retaining later requests", () => FriendRefresh(RefreshStep.Deadline));
        yield return ("110CN B54 social refresh keeps the full list after a normal account revision", () => FriendRefresh(RefreshStep.Revision));
        yield return ("110CN B54 social new outgoing request survives expiry of another during the ACK", FriendRequestDelayedAck);
        yield return ("110CN B44 social request add replies with the persisted default group", () => AccountFriendGroupReply(1431, 255));
        yield return ("110CN B44 social request accept replies with the group used on refresh", () => AccountFriendGroupReply(1432, 5));
        yield return ("110CN B44 social request edit uses the saved group and canonical adventure name", () => AccountFriendGroupReply(1435, 255));
        yield return ("110CN B44 social request valid fourth group and private memo survive all three operations", async () =>
        {
            foreach (ushort opcode in new ushort[] { 1431, 1432, 1435 }) await AccountFriendGroupReply(opcode, 4);
        });
        yield return ("110CN B39 social request stale acceptance preserves a same-second reissue", () => RequestRace(1432, false));
        yield return ("110CN B39 social request stale refusal preserves a same-second reissue", () => RequestRace(1434, false));
        yield return ("110CN B39 social request stale cancellation preserves a same-second reissue", () => RequestRace(1434, true));
        yield return ("110CN B39 social request expiry is evaluated under both locks", () => RequestRace(1432, false, expire: true));
        yield return ("110CN B39 social request lookup cannot accept an unseen incoming row", () => RequestRace(1432, false, missing: true));
        yield return ("110CN B39 social request legacy pairs retain both groups and reject unmatched rows", LegacyRequestPair);
        yield return ("110CN B34 social friend request reaches the peer despite a lost sender ACK", () => AccountFriendNotification(1431));
        yield return ("110CN B34 social accepted friend and request lists stay together after a failed reply", () => AccountFriendNotification(1432));
        yield return ("110CN B34 social deletion reaches the peer despite a lost sender ACK", () => AccountFriendNotification(1433));
        yield return ("110CN B34 social refusal clears the sender list despite a failed reply", () => AccountFriendNotification(1434));
        yield return ("110CN B34 social cancellation clears the receiver list despite a failed reply", () => AccountFriendNotification(1434, cancel: true));
        yield return ("110CN B34 social stopped recipient cannot suppress the sender ACK or change a retry", AccountFriendPeerFailure);
        yield return ("110CN AccountFriends persistent E2E: C1431~1435 + C1675/C1676 + N1364/N1365/N1366/N1690 full lifecycle", AccountFriendsPersistentEndToEnd);
        yield return ("110CN Tournament Shonan (100003298/100003299 mainline & 120/121 daily): multi-difficulty entry, N372/N373, C449/C450 & claim proof", TournamentMainlineAndDaily110CnEndToEnd);
        yield return ("110CN cloud audit 2026-12-05 fixes: Exile/Raid C39 trailer & C72, op18 110CN equipment/fusion materials, op19 cargo DestTemplate=0, op33 Boss clear, C332 reset, C863 silent, 100000194 awakening alias", CloudAuditFixes20261205EndToEnd);
    }

    private static Task BattlePassN108Encoding()
    {
        byte[] withoutPass = Client110FestivalItemsPackets.EventVisibility108([2599, 2554]);
        Check.Equal(3 + 2 * 15 + 50, withoutPass.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(withoutPass.AsSpan(0, 2)));
        Check.Equal((byte)1, withoutPass[2 + 2 * 15]);
        Check.Equal((ushort)2413, BinaryPrimitives.ReadUInt16LittleEndian(withoutPass.AsSpan(3 + 2 * 15, 2)));

        const uint endsAt = 1893456000u;
        byte[] withPass = Client110FestivalItemsPackets.EventVisibility108([2599, 2554], battlePassEndsAt: endsAt);
        Check.Equal(3 + 3 * 15 + 2 * 50, withPass.Length);
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(withPass.AsSpan(0, 2)));
        Check.Equal((ushort)2520, BinaryPrimitives.ReadUInt16LittleEndian(withPass.AsSpan(2 + 2 * 15, 2)));
        int paramOffset = 2 + 3 * 15;
        Check.Equal((byte)2, withPass[paramOffset]);
        Check.Equal((ushort)2413, BinaryPrimitives.ReadUInt16LittleEndian(withPass.AsSpan(paramOffset + 1, 2)));
        Check.Equal((ushort)2520, BinaryPrimitives.ReadUInt16LittleEndian(withPass.AsSpan(paramOffset + 51, 2)));
        Check.Equal(endsAt, BinaryPrimitives.ReadUInt32LittleEndian(withPass.AsSpan(paramOffset + 53, 4)));

        // Already containing 2520 must not duplicate eventId
        byte[] dedup = Client110FestivalItemsPackets.EventVisibility108([2599, 2520], battlePassEndsAt: endsAt);
        Check.Equal(3 + 2 * 15 + 2 * 50, dedup.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(dedup.AsSpan(0, 2)));
        return Task.CompletedTask;
    }

    private static Task ReturnWindow201AndNonTownReport()
    {
        string hash = new('A', 64);
        var rewardTemplate = new LocalItemTemplate(2660671, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 9999, 0, 1, ushort.MaxValue, hash);
        var catalog = new Client110ReturnCatalog(
            BenefitSeconds: 30 * 86400,
            Missions: ImmutableDictionary<int, Client110ReturnMission>.Empty
                .Add(1, new(1, "dungeon clear", 110, 1, [100], [new(rewardTemplate, 1, new(1, 0))], Daily: true))
                .Add(201, new(201, "popup window", 1, 1, [0], [new(rewardTemplate, 5, new(1, 0))], Daily: false))
                .Add(222, new(222, "popup window", 1, 1, [0], [new(rewardTemplate, 5, new(1, 0))], Daily: false)),
            Welcome: [new(rewardTemplate, 1, new(1, 0))],
            Accumulated: ImmutableDictionary<int, ImmutableArray<LocalAssetGrant>>.Empty
                .Add(10, [new(rewardTemplate, 1, new(1, 0))]));

        Guid owner = Guid.NewGuid();
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(
            Experience: 0, Sp: 50, Tp: 0, GrowType: 1,
            Fatigue: 156, FatigueLimit: 156, FatigueDay: 20261201, Hp: 10000, Mp: 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(1, 1, 0)],
            Progression: progression,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var character = new LocalCharacter(
            Id: 1, StorageSlot: 0, Name: "Tester", Job: 0, Level: 110,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: 38, Area: 1, X: 561, Y: 234, Direction: 0, State: 0,
            StoredResourceHash: hash)
        { Gameplay = profile };
        var account = new LocalAccountSnapshot("cloud:1", owner, 1, LocalEntryPhase.TownReady, [character], character);
        var assets = new LocalAssetsSnapshot(owner, 1, character.Id, character.Revision, []) { Gold = 1000 };
        var activeDungeon = new LocalDungeonState(owner, 1, 1, LocalDungeonPhase.Ready, 1, []) { RunId = Guid.NewGuid() };
        var modules = ImmutableDictionary<Type, IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot), account)
            .Add(typeof(LocalAssetsSnapshot), assets)
            .Add(typeof(LocalDungeonState), activeDungeon);
        var snapshot = new SessionSnapshot(true, 1, "Test", modules);

        long now = 1764500000L;
        var previous = new Client110ReturnState(now - 60, now + 86400) { Day = Client110ReturnState.DayAt(now) };

        // op=5 target=201 inside active dungeon must succeed without reward mutation
        var plan201 = Client110ReturnRules.Plan(
            account, assets, previous,
            new Client110ReturnCommand(1, Client110ReturnOperation.ReportWindowOpened, 201),
            snapshot, catalog, now, 12345u);
        Check.Equal(1, plan201.Next.Progress.GetValueOrDefault(201));
        Check.True(LocalItemRules.SameAssets(assets, plan201.Assets));

        // ClaimMission outside town must still be rejected
        Check.Throws<InvalidDataException>(() => Client110ReturnRules.Plan(
            account, assets, plan201.Next,
            new Client110ReturnCommand(2, Client110ReturnOperation.ClaimMission, 201),
            snapshot, catalog, now, 12345u));
        return Task.CompletedTask;
    }

    private static Task RuneBox9999AndActual490026329()
    {
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var runes = new LocalRuneGiftCatalog(pvf);
            runes.Prepare([490026329u]);
            runes.Unavailable.TryGetValue(490026329u, out var unavail);
            Check.True(runes.GetRandomBox(490026329u) is not null,
                "490026329 should prepare cleanly on 110CN PVF: " + unavail);
        }
        return Task.CompletedTask;
    }

    private static Task CollectBox12And13AndFestivalCatalog()
    {
        const string sample = """
            [collect box info]
            [index] 12
            [UI Back Image] `interface2/CollectBox/220120_NewYear_PKG_chn.img` 0
            [item position info] 1 1 490710450 0
            [/collect box info]
            [collect box info]
            [index] 13
            [UI Back Image] `interface2/CollectBox/220714_Summer_PKG_chn.img` 0
            [item position info] 1 1 490711430 0
            [/collect box info]
            """;
        var boxes100 = LocalCollectBoxCatalog.Parse(sample, isClient110: false);
        Check.True(boxes100.All(b => !b.Enabled));
        var boxes110 = LocalCollectBoxCatalog.Parse(sample, isClient110: true);
        Check.Equal(2, boxes110.Length);
        Check.True(boxes110.All(b => b.Enabled));

        string dataDir = Path.Combine(Program.Root, "Data", "110CN");
        var catalog = Client110FestivalCatalog.LoadFromDirectory(dataDir);
        Check.True(catalog.CollectBoxIds.Contains((byte)12));
        Check.True(catalog.CollectBoxIds.Contains((byte)13));
        var active = catalog.GetActiveEventIds();
        Check.True(active.Contains((ushort)2599));
        Check.True(active.Contains((ushort)2554));
        Check.True(active.Contains((ushort)2699), "2023 Autumn CardLottery (瑞兔送福) event 2699 must be enabled");
        foreach (uint lotteryBox in new uint[] { 490713543u, 490713544u, 490713545u, 490713546u, 490713782u, 490713783u, 490713784u, 490713785u })
            Check.True(catalog.IsSpringPackageAllowed(lotteryBox), $"CardLottery reward box {lotteryBox} must be C510 whitelisted");
        foreach (ushort disabled2023 in new ushort[] { 2677, 2682, 428, 4123, 349, 389, 2696, 2693, 426, 10006 })
            Check.True(!active.Contains(disabled2023), $"Unimplemented 2023 event {disabled2023} should be disabled");
        return Task.CompletedTask;
    }

    private static async Task EventReward680WireAndHandler()
    {
        var req389 = Client110FestivalItemsPackets.ReadEventReward110(Convert.FromHexString("8501000012000000"));
        Check.Equal(389, req389.EventId);
        Check.Equal(18, req389.Parameter0);

        byte[] accepted = Client110FestivalItemsPackets.EventRewardAccepted45(389, [1, 2]);
        Check.Equal(45, accepted.Length);
        Check.Equal((byte)1, accepted[0]);
        Check.Equal(389, BinaryPrimitives.ReadInt32LittleEndian(accepted.AsSpan(1, 4)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(accepted.AsSpan(5, 4)));
        Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(accepted.AsSpan(9, 4)));

        byte[] rejected = Client110FestivalItemsPackets.EventRewardRejected7(389, 0x12);
        Check.Equal(7, rejected.Length);
        Check.Equal((byte)0, rejected[0]);
        Check.Equal((ushort)0x12, BinaryPrimitives.ReadUInt16LittleEndian(rejected.AsSpan(1, 2)));
        Check.Equal(389, BinaryPrimitives.ReadInt32LittleEndian(rejected.AsSpan(3, 4)));

        var handlers = Client110FestivalItemsModule.BuildCommandHandlers(
            Client110FestivalCatalog.Empty, null, () => new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        Check.True(handlers.TryGetValue(Client110FestivalItemsPackets.EventRewardOpcode, out var handler));

        var sent = new List<WirePacket>();
        await using var session = new GameSession(16, new StubExecutor());
        var ctx = new RouteContext(
            session,
            (frame, _) =>
            {
                sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };
        var wire = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 680, 7, false, Convert.FromHexString("8501000012000000"), []);
        var res = await handler!.HandleAsync(wire, ctx, CancellationToken.None);
        Check.Equal("Client110EventRewardRejected", res.Outcome);
        Check.Equal(1, sent.Count);
        var ack = sent[0];
        Check.Equal((byte)1, ack.Class);
        Check.Equal((ushort)680, ack.Opcode);
        Check.Equal(7, ack.Body.Length);
        Check.Equal(389, BinaryPrimitives.ReadInt32LittleEndian(ack.Body.AsSpan(3, 4)));
    }

    private static async Task EpicTheory1873WireAndHandler()
    {
        byte[] liveSample = Convert.FromHexString("0000000000000000010000000105000000000000000000000000000000000000");
        var req = Client110FestivalItemsPackets.ReadEpicTheory110(liveSample);
        Check.Equal(5, req.Action);
        Check.Equal(0, req.Parameter1);
        Check.Equal(0, req.Parameter2);

        byte[] noti = Client110FestivalItemsPackets.EpicTheoryInfoNotice361(1764500000u);
        Check.Equal(361, noti.Length);
        Check.Equal(1764500000u, BinaryPrimitives.ReadUInt32LittleEndian(noti.AsSpan(105, 4)));
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(noti.AsSpan(353, 4)));

        var handlers = Client110FestivalItemsModule.BuildCommandHandlers(
            Client110FestivalCatalog.Empty, null, () => new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        Check.True(handlers.TryGetValue(Client110FestivalItemsPackets.EpicTheoryOpcode, out var handler));

        var sent = new List<WirePacket>();
        await using var session = new GameSession(16, new StubExecutor());
        var ctx = new RouteContext(
            session,
            (frame, _) =>
            {
                sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };
        var wire = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1873, 9, false, liveSample, []);
        var res = await handler!.HandleAsync(wire, ctx, CancellationToken.None);
        Check.Equal("Client110EpicTheorySynced", res.Outcome);
        Check.Equal(2, sent.Count);
        var n2035 = sent[0];
        Check.Equal((byte)0, n2035.Class);
        Check.Equal((ushort)2035, n2035.Opcode);
        Check.Equal(361, n2035.Body.Length);
        var ack1873 = sent[1];
        Check.Equal((byte)1, ack1873.Class);
        Check.Equal((ushort)1873, ack1873.Opcode);
        Check.Equal(5, ack1873.Body.Length);
        Check.Equal((byte)1, ack1873.Body[0]);
        Check.Equal(5, BinaryPrimitives.ReadInt32LittleEndian(ack1873.Body.AsSpan(1, 4)));
    }

    private static Task CardLottery2699EndToEndAndPvfBoxes()
    {
        // 1. Wire codec checks: C2144 (21B/32B), ACK2144 (13B accept / 3B reject), N2447 (79B)
        byte[] rawReq = new byte[32];
        BinaryPrimitives.WriteInt32LittleEndian(rawReq.AsSpan(13, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(rawReq.AsSpan(17, 4), 3);
        var decodedReq = Client110FestivalItemsPackets.ReadCardLottery110(rawReq);
        Check.Equal(1, decodedReq.Action);
        Check.Equal(3, decodedReq.Param);

        byte[] ackOk = Client110FestivalItemsPackets.CardLotteryAccepted13(1, 0, 3);
        Check.Equal(13, ackOk.Length);
        Check.Equal((byte)1, ackOk[0]);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(ackOk.AsSpan(1, 4)));
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(ackOk.AsSpan(5, 4)));
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(ackOk.AsSpan(9, 4)));

        byte[] ackFail = Client110FestivalItemsPackets.CardLotteryRejected3(4);
        Check.Equal(3, ackFail.Length);
        Check.Equal((byte)0, ackFail[0]);

        byte[] initialN2447 = Client110FestivalItemsPackets.CardLotteryNotice79(Client110CardLotteryModule.ToProjection(Client110CardLotteryState.Empty));
        Check.Equal(79, initialN2447.Length);

        // 2. Real 110CN PVF verification (cos parsing + dirty [need material] 490711733 box opening without extra debit)
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        Client110CardLotteryCatalog catalog;
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            bool prevDisable = LocalFixedExpirationPolicy.DisableFixedExpirations;
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            try
            {
                using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
                var itemTemplates = new LocalPvfItemTemplates(pvf);
                catalog = Client110CardLotteryResourceCatalog.Load(pvf, itemTemplates);
                Check.Equal(490713534u, catalog.NormalTicket.TemplateId);
                Check.Equal(490713536u, catalog.HiddenTicket.TemplateId);
                Check.Equal(99, catalog.SpecialCardSetIndex);
                Check.Equal(14, catalog.CardSets.Length);
                Check.Equal(2, catalog.Missions.Length);
                Check.Equal(490713643u, catalog.Missions[0].Reward.Template.TemplateId);
                Check.Equal(10u, catalog.Missions[0].Reward.Count);
                Check.Equal(490713646u, catalog.Missions[1].Reward.Template.TemplateId);

                // Verify all sub-boxes prepare cleanly and 490713544..546 have empty Materials (do NOT charge 490711733!)
                var giftBoxes = new LocalPvfGiftBoxCatalog(new CommerceResourceTexts(pvf));
                giftBoxes.Prepare([490713543u, 490713544u, 490713545u, 490713546u, 490713782u, 490713783u, 490713784u, 490713785u, 490713646u, 490713702u]);
                foreach (uint boxId in new uint[] { 490713543u, 490713544u, 490713545u, 490713546u, 490713782u, 490713783u, 490713784u, 490713785u, 490713702u })
                {
                    giftBoxes.UnavailableReasons.TryGetValue(boxId, out var unavailReason);
                    var boxDef = giftBoxes.Get(boxId);
                    Check.True(boxDef is not null, $"CardLottery sub-box {boxId} must prepare cleanly: {unavailReason}");
                    Check.True(boxDef!.Materials.IsEmpty, $"CardLottery sub-box {boxId} must not charge [need material] shop metadata");
                }

                // Verify 490713651 (神器克隆装扮升级券) prepares cleanly in LocalAvatarConversionCatalog
                string convPath = new CommerceResourceTexts(pvf).Resolve("stackable", 490713651u);
                var convDef = LocalAvatarConversionCatalog.ParseSource(
                    490713651u,
                    pvf.ReadText(convPath, pvf.BudgetPolicy.MaxScriptBytes),
                    pvf.Probe(convPath).Sha256,
                    g => LocalAvatarConversionCatalog.ParseReferenceTable(pvf.ReadText("etc/changeavatarreference.etc", pvf.BudgetPolicy.MaxScriptBytes)).GetValueOrDefault(g));
                Check.True(convDef.AllowsGradeUpgrade && convDef.Replacements.Count > 0,
                    "490713651 artifact clone upgrade ticket must parse group 2 replacements");

                RunCardLotteryGameplayScenario(catalog);
            }
            finally
            {
                LocalFixedExpirationPolicy.DisableFixedExpirations = prevDisable;
            }
        }
        return Task.CompletedTask;
    }

    private static void RunCardLotteryGameplayScenario(Client110CardLotteryCatalog catalog)
    {
        Guid owner = Guid.NewGuid();
        string hash = new('B', 64);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261203, 10000, 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(1, 1, 0)],
            Progression: progression,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var character = new LocalCharacter(1, 0, "RabbitTester", 0, 110, 1700000000, 1, stats, 38, 1, 561, 234, 0, 0, hash)
        {
            Gameplay = profile
        };
        var character2 = character with { Id = 2, StorageSlot = 1, Name = "RabbitAlt" };
        var account = new LocalAccountSnapshot("cloud:18", owner, 1, LocalEntryPhase.TownReady, [character, character2], character);

        static LocalAssetsSnapshot MaterializeIds(LocalAssetsSnapshot snap) => snap with
        {
            Items = snap.Items.Select(x => x.InstanceId == Guid.Empty ? x with { InstanceId = Guid.NewGuid() } : x).ToImmutableArray()
        };

        long nowSec = 1764750000L;
        var now = DateTimeOffset.FromUnixTimeSeconds(nowSec);
        var normalTicketGrant = LocalGiftBoxRules.Grant(catalog.NormalTicket, 10, now);
        var hiddenTicketGrant = LocalGiftBoxRules.Grant(catalog.HiddenTicket, 3, now);
        var baseAssets = new LocalAssetsSnapshot(owner, 1, character.Id, character.Revision, []);
        var assets = MaterializeIds(LocalAssetMutations.PlanChange(account, baseAssets, [], [normalTicketGrant, hiddenTicketGrant], new()));
        account = account with
        {
            Characters = [character with { Revision = assets.Revision }, character2],
            Selected = character with { Revision = assets.Revision }
        };

        Client110CardLotteryState? state = null;
        SessionSnapshot Snap(LocalAccountSnapshot acc, LocalAssetsSnapshot ast)
            => new(true, 1, "Test", ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), acc)
                .Add(typeof(LocalAssetsSnapshot), ast));
        void ApplyPlan(Client110CardLotteryPlan p)
        {
            Client110CardLotteryRules.ValidatePlan(account, assets, state, p, catalog);
            bool unchanged = LocalItemRules.SameAssets(assets, p.Assets)
                && LocalAssetsRules.SameAccountFacts(
                    account,
                    account with
                    {
                        Selected = p.Character,
                        Characters = account.Characters.Select(c => c.Id == p.Character.Id ? p.Character : c).ToImmutableArray()
                    });
            if (unchanged)
            {
                var roWrite = new StubPreparedAssetsWrite(account, assets);
                LocalPreparedGameplayProof.Validate(roWrite, account, assets, p.Character, p.Assets);
                state = p.Next;
                return;
            }
            long nextRev = checked(assets.Revision + 1);
            bool shared = !LocalItemRules.SameSharedAssets(assets, p.Assets);
            var materializedAssets = MaterializeIds(p.Assets) with
            {
                Revision = nextRev,
                AccountRevision = shared ? checked(assets.AccountRevision + 1) : assets.AccountRevision,
                Receipts = p.Assets.Receipts.ToImmutableDictionary(
                    kv => kv.Key,
                    kv => kv.Value.Revision == 0 ? kv.Value with { Revision = nextRev } : kv.Value)
            };
            var materializedChar = p.Character with
            {
                Revision = nextRev,
                Gameplay = p.Character.Gameplay.MaterializePendingAssets(Guid.NewGuid)
            };
            var proposedAccount = LocalAssetsRules.ProposedGameplayAccount(account, assets, materializedChar, materializedAssets);
            LocalCommerceExecutor.ValidatePrepared(account, assets, p.Character, p.Assets, proposedAccount, materializedAssets);
            state = p.Next;
            assets = materializedAssets;
            account = proposedAccount;
        }

        // Round 1 (Normal): hit cardSet 0 (roll=0), trigger hidden golden box (roll=0 < 5000), no swap (roll=0)
        var startRolls = new Queue<uint>([0u, 0u, 0u]);
        var pStart = Client110CardLotteryRules.Plan(account, assets, state, new(1, 0, 0), Snap(account, assets), catalog, nowSec, _ => startRolls.Dequeue());
        ApplyPlan(pStart);
        Check.Equal(1, state!.GameState);
        Check.Equal(0, state.CurrentCardSetIndex);
        Check.True(state.HiddenRewardTriggered);
        Check.Equal(9u, assets.Items.Single(r => r.Template.TemplateId == 490713534u).Count);

        // Unopened cards must hide DeckCardTypes as 0 in N2447 projection
        var proj1 = Client110CardLotteryModule.ToProjection(state);
        Check.True(proj1.Slots.All(s => s.CardType == 0 && s.IsOpened == 0));

        // Flip slot 0 -> force Joker (roll=0 < 60000) -> delivers 490713702 mail, stays in GameState=1
        var pJoker = Client110CardLotteryRules.Plan(account, assets, state, new(2, 1, 0), Snap(account, assets), catalog, nowSec, _ => 0u);
        ApplyPlan(pJoker);
        Check.True(pJoker.MailDelivered);
        Check.Equal(1, state!.GameState);
        Check.Equal((int)Client110CardLotteryCardType.Joker, Client110CardLotteryModule.ToProjection(state).Slots[0].CardType);
        Check.Equal(490713702u, account.Selected!.Gameplay.Mailbox.Mails[^1].Attachments[0].Asset.Template.TemplateId);

        // Flip slot 2 -> non-joker (roll=99999 >= 60000) -> first target card (Gold3 = 6), stays in GameState=1
        var pFlip1 = Client110CardLotteryRules.Plan(account, assets, state, new(3, 1, 2), Snap(account, assets), catalog, nowSec, _ => 99999u);
        ApplyPlan(pFlip1);
        Check.Equal(1, state!.GameState);
        Check.Equal((int)Client110CardLotteryCardType.Gold3, Client110CardLotteryModule.ToProjection(state).Slots[2].CardType);

        // Flip slot 4 -> non-joker -> second target card (Gold1 = 4) -> settles GameState=2, delivers 490713782 (1st golden box)!
        var pFlip2 = Client110CardLotteryRules.Plan(account, assets, state, new(4, 1, 4), Snap(account, assets), catalog, nowSec, _ => 99999u);
        ApplyPlan(pFlip2);
        Check.Equal(2, state!.GameState);
        Check.Equal((byte)1, state.CardSetUsedCounts[0]);
        Check.Equal((byte)1, state.Mission0Points);
        Check.Equal(490713782u, account.Selected!.Gameplay.Mailbox.Mails[^1].Attachments[0].Asset.Template.TemplateId);

        // Confirm result (action=4) -> back to GameState=0
        var pConfirm = Client110CardLotteryRules.Plan(account, assets, state, new(5, 4, 0), Snap(account, assets), catalog, nowSec);
        ApplyPlan(pConfirm);
        Check.Equal(0, state!.GameState);

        // Hidden game miss (roll=90000 >= 5000): CurrentCardSetIndex must be 0 (never -1!) so client miss popup closes cleanly
        var missRolls = new Queue<uint>([90000u, 0u]);
        var pHiddenMiss = Client110CardLotteryRules.Plan(account, assets, state, new(6, 0, 1), Snap(account, assets), catalog, nowSec, _ => missRolls.Dequeue());
        ApplyPlan(pHiddenMiss);
        Check.Equal(1, state!.GameType);
        Check.Equal(0, state.CurrentCardSetIndex);
        ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new(7, 1, 0), Snap(account, assets), catalog, nowSec, _ => 99999u));
        ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new(8, 1, 1), Snap(account, assets), catalog, nowSec, _ => 99999u));
        Check.Equal(2, state.GameState);
        Check.Equal((byte)2, state.Mission0Points);
        Check.Equal((byte)0, state.Mission1Points);
        ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new(9, 4, 0), Snap(account, assets), catalog, nowSec));

        // Hidden game hit 99 (roll=100 < 5000): unlocks Mission 1 (490713646 Rare Clone Set) and blocks further hidden starts
        var hitRolls = new Queue<uint>([100u, 0u]);
        ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new(10, 0, 1), Snap(account, assets), catalog, nowSec, _ => hitRolls.Dequeue()));
        Check.Equal(99, state!.CurrentCardSetIndex);
        ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new(11, 1, 0), Snap(account, assets), catalog, nowSec, _ => 99999u));
        ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new(12, 1, 1), Snap(account, assets), catalog, nowSec, _ => 99999u));
        Check.Equal((byte)1, state.Mission1Points);
        Check.Equal((byte)3, state.Mission0Points);
        ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new(13, 4, 0), Snap(account, assets), catalog, nowSec));

        // Claim Mission 1 -> receives 490713646 x 1 in mailbox, and further hidden game start is rejected
        ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new(14, 2, 1), Snap(account, assets), catalog, nowSec));
        Check.True(state.Mission1Claimed);
        Check.Equal(490713646u, account.Selected!.Gameplay.Mailbox.Mails[^1].Attachments[0].Asset.Template.TemplateId);
        Check.Throws<InvalidDataException>(() =>
            Client110CardLotteryRules.Plan(account, assets, state, new(15, 0, 1), Snap(account, assets), catalog, nowSec, _ => 0u));

        // Play 2 more normal rounds to reach Mission 0 target=5, then claim 490713643 x 10!
        for (int round = 0; round < 2; round++)
        {
            ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new((ushort)(20 + round * 4), 0, 0), Snap(account, assets), catalog, nowSec, _ => 0u));
            ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new((ushort)(21 + round * 4), 1, 0), Snap(account, assets), catalog, nowSec, _ => 99999u));
            ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new((ushort)(22 + round * 4), 1, 1), Snap(account, assets), catalog, nowSec, _ => 99999u));
            ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new((ushort)(23 + round * 4), 4, 0), Snap(account, assets), catalog, nowSec));
        }
        Check.Equal((byte)5, state.Mission0Points);
        ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new(40, 2, 0), Snap(account, assets), catalog, nowSec));
        Check.True(state.Mission0Claimed);
        var m0Mail = account.Selected!.Gameplay.Mailbox.Mails[^1].Attachments[0].Asset;
        Check.Equal(490713643u, m0Mail.Template.TemplateId);
        Check.Equal(10u, m0Mail.Count);

        // Exhaust all 14 sets and verify Action=3 reset (unchanged assets/character read-only proof)
        state = state with { CardSetUsedCounts = catalog.CardSets.Select(s => s.MaxCount).ToImmutableArray() };
        ApplyPlan(Client110CardLotteryRules.Plan(account, assets, state, new(41, 3, 0), Snap(account, assets), catalog, nowSec));
        Check.True(state.CardSetUsedCounts.All(c => c == 0));

        // Verify claiming the delivered 490713643 (AccountCommonInventory) mail attachment transfers cleanly into Location=45!
        var m0MailRow = account.Selected!.Gameplay.Mailbox.Mails[^1];
        long claimId = m0MailRow.Attachments[0].ClaimId;
        var (claimPlan, claimedAssets) = LocalMailboxRules.ClaimIntoInventory(account, assets, [claimId]);
        var claimedRow = claimedAssets.Items.Single(r => r.Template.TemplateId == 490713643u);
        Check.Equal(LocalItemRules.CommonInventoryLocation, claimedRow.Location);
        Check.Equal(10u, claimedRow.Count);
        var claimedChar = account.Selected with { Gameplay = account.Selected.Gameplay with { Mailbox = claimPlan.Mailbox } };
        var claimedAfter = claimedAssets with
        {
            Revision = checked(assets.Revision + 1),
            AccountRevision = checked(assets.AccountRevision + 1)
        };
        var claimedAccount = LocalAssetsRules.ProposedGameplayAccount(account, assets, claimedChar, claimedAfter);
        LocalAssetsRules.ValidateGameplayPlan(account, assets, claimedChar, claimedAssets);
        LocalCommerceExecutor.ValidatePrepared(account, assets, claimedChar, claimedAssets, claimedAccount, claimedAfter);
    }

    private static Task CloudAuditFixes20261203()
    {
        // 1. 7123 FirstAwakening SelectEnterDifficulty allows difficulty=1 when PVF declares SelectableDifficulties=[0,1]
        var room = new LocalDungeonRoom(0, 0, 100008696u, []);
        var d7123 = new LocalDungeonDefinition(7123u, 49, 0, 0, 0, room)
        {
            Rooms = [room],
            ResourceHash = new('C', 64),
            QuestConnections = ImmutableHashSet.Create((ushort)7102),
            SelectableDifficulties = [0, 1]
        };
        var enteredDiff1 = d7123.SelectEnterDifficulty(0, 1);
        Check.True(enteredDiff1 is not null && enteredDiff1.Difficulty == 1);
        Check.True(d7123.SelectEnterDifficulty(0, 2) is null);

        // 2. Real 110CN PVF verification for 2600655 (勇士之吼秘药)
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var itemTemplates = new LocalPvfItemTemplates(pvf);
            var warriorRoar = itemTemplates.GetPotion(2600655u);
            Check.True(warriorRoar is not null, "2600655 (勇士之吼秘药) must parse cleanly from 110CN PVF");
            Check.Equal(LocalAlchemistPotionKind.AttackBonusPercent, warriorRoar!.AlchemistEffect!.Kind);
            Check.Equal(10, warriorRoar.AlchemistEffect.RawAmount);
            Check.Equal(20000u, warriorRoar.CooldownMilliseconds);
            Check.Equal((uint?)14u, warriorRoar.CooldownGroup);
        }
        return Task.CompletedTask;
    }

    private static async Task CloudAuditP0P1Fixes20261204()
    {
        string hash = new('E', 64);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261204, 10000, 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(1, 1, 0)],
            Progression: progression,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var owner = Guid.NewGuid();
        var character = new LocalCharacter(59, 0, "AuditTester", 0, 110, 1700000000, 10, stats, 38, 1, 561, 234, 0, 0, hash)
        {
            Gameplay = profile
        };
        var account = new LocalAccountSnapshot("cloud:59", owner, 1, LocalEntryPhase.TownReady, [character], character);
        var potion490711272 = new LocalItemTemplate(490711272u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 9999, 0, 1, ushort.MaxValue, hash);
        var otherCargoItem = new LocalItemTemplate(490700001u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 9999, 0, 1, ushort.MaxValue, hash);
        var raw119 = ImmutableArray.Create(new byte[119]);
        var bagAsset = new LocalItemAsset(Guid.NewGuid(), potion490711272, 28, 0, 85, new LocalItemAttributes(0, 0), raw119, []);
        var occupiedCargo = new LocalItemAsset(Guid.NewGuid(), otherCargoItem, 5, 2, 84, new LocalItemAttributes(0, 0), raw119, []);
        var beforeAssets = new LocalAssetsSnapshot(owner, 1, 59, 10, [])
        {
            Items = [bagAsset, occupiedCargo],
            PersonalCargoCapacity = 104,
            AccountCargoCapacity = 40
        };

        // 1. P0-3: C19 cross-container move where DestinationSlot=84 is occupied by another item & DestinationTemplate==SourceTemplate, DestinationStack==0
        var moveReq = new LocalAssetMove(0, 0, 85, 490711272u, 28, 2, 84, 490711272u, 0, uint.MaxValue, 0, 0);
        var (afterMove, moveResult) = LocalAssetsRules.PlanContainerMove(account, beforeAssets, moveReq);
        Check.Equal(2, moveResult.DestinationList);
        Check.Equal((ushort)0, moveResult.DestinationSlot); // auto-relocated to first free personal cargo slot
        Check.True(afterMove.Items.Any(i => i.Location == 2 && i.Slot == 84 && i.Template.TemplateId == 490700001u && i.Count == 5));
        Check.True(afterMove.Items.Any(i => i.Location == 2 && i.Slot == 0 && i.Template.TemplateId == 490711272u && i.Count == 28));

        // 2. P1-7a: 110CN HuntMonster quest (like Q3571) accepts in-dungeon trigger=0x10 confirmation without mutating progress
        var q3571 = new LocalQuestDefinition(3571, LocalQuestKind.HuntMonster, -1, [86, -1, 65472, 1], "epic", 62, 110, 65, 1274, 0, hash, 0,
            [], [], [], [], [], [], [], [], null, null)
        {
            Client110Verified = true,
            DestinationDungeons = [86]
        };
        var room86 = new LocalDungeonRoom(0, 0, 57850u, [new LocalDungeonMonster(65472u, 62, 3, true)]);
        var dgn86 = new LocalDungeonDefinition(86u, 61, 0, 0, 0, room86) { Rooms = [room86], ResourceHash = hash, Client110RelaxedStory = true };
        var run86 = new LocalDungeonState(owner, 1, 59, LocalDungeonPhase.Ready, 15, [86u])
        {
            RunId = Guid.NewGuid(),
            Definition = dgn86,
            Room = room86,
            InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)0))
        };
        var charWithQ3571 = character with
        {
            Gameplay = character.Gameplay with
            {
                Quests = new LocalQuestState(
                    ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(3571, new LocalActiveQuest(hash, [1], [])),
                    ImmutableDictionary<ushort, byte>.Empty)
            }
        };
        var questCatalog = new StubQuestCatalog([q3571]);
        var afterTrigger = LocalQuestsRules.Trigger(charWithQ3571, beforeAssets, q3571, 0x10, 0, questCatalog, run86, account, hasExplicitTrigger: true);
        Check.Equal(1u, afterTrigger.Gameplay.Quests.Active[3571].Remaining[0]);

        // 3. P1-7b: ClearMap objective targeting room.CinematicLayer.MapId (like Q3581 -> 70078 on boss room 70077) matches RequireDungeonObjective
        var q3581 = new LocalQuestDefinition(3581, LocalQuestKind.ClearMap, -1, [70078], "epic", 64, 110, 65, -1, 0, hash, 0,
            [], [], [], [], [], [], [], [], null, null)
        {
            Client110Verified = true,
            DestinationDungeons = [91]
        };
        var layer70078 = new LocalDungeonRoom(4, 0, 70078u, []);
        var boss70077 = new LocalDungeonRoom(4, 0, 70077u, []) { CinematicLayer = layer70078 };
        var dgn91 = new LocalDungeonDefinition(91u, 63, 0, 4, 0, boss70077)
        {
            Rooms = [boss70077],
            ResourceHash = hash,
            Client110RelaxedStory = true
        };
        var run91 = new LocalDungeonState(owner, 1, 59, LocalDungeonPhase.Ready, 15, [91u])
        {
            RunId = Guid.NewGuid(),
            Definition = dgn91,
            Room = boss70077,
            ClearedRooms = ImmutableHashSet.Create(((byte)4, (byte)0)),
            InitializedRooms = ImmutableHashSet.Create(((byte)4, (byte)0))
        };
        LocalQuestsRules.RequireDungeonObjective(q3581, run91);

        // 4. P1-8: Real 110CN PVF damage font vouchers (including icon marks, [date]/[period], [account], omitted places) parse cleanly
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var itemTemplates = new LocalPvfItemTemplates(pvf);
            var fontCatalog = new LocalDamageFontCatalog(pvf, itemTemplates);
            fontCatalog.Prepare();
            foreach (uint voucherId in new uint[] { 490010628u, 490011345u, 490016059u })
            {
                var def = fontCatalog.Get(voucherId);
                Check.True(def is not null && def.VerifiedClient110DamageFont, $"110CN damage font voucher {voucherId} must parse cleanly");
                Check.True(!def!.Places.IsDefaultOrEmpty, $"110CN damage font voucher {voucherId} must have valid usable places");
            }
        }
        await Task.CompletedTask;
    }

    private static async Task CloudAuditBatch9Opcodes20261204()
    {
        // 1. Verify full encrypted + padded C2S decoding & padding stripping for all 9 newly implemented opcodes
        using var crypto = new Client110PacketCrypto(Enumerable.Range(1, Client110PacketCrypto.CodecMaterialLength).Select(i => (byte)i).ToArray());
        void AssertDecodedLength(ushort op, byte[] plainBody, int expectedLogicalLength)
        {
            byte[] encrypted = plainBody.Length == 0
                ? crypto.Encrypt(op, new byte[Client110PacketCrypto.BlockSize(op)])
                : crypto.Encrypt(op, plainBody);
            int bs = Client110PacketCrypto.BlockSize(op);
            int paddedLen = plainBody.Length == 0 ? bs : ((plainBody.Length + bs - 1) / bs) * bs;
            byte[] paddedPlain = new byte[paddedLen];
            plainBody.CopyTo(paddedPlain, 0);
            byte[] crcInput = new byte[2 + paddedPlain.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(crcInput, 7);
            paddedPlain.CopyTo(crcInput.AsSpan(2));
            uint crc = PacketCodec.Checksum(crcInput);

            byte[] raw = new byte[Client110PacketCodec.C2SHeaderSize + encrypted.Length];
            raw[0] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(1), op);
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(3), raw.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(7), crc);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), 7);
            encrypted.CopyTo(raw.AsSpan(Client110PacketCodec.C2SHeaderSize));

            var decoded = Client110PacketCodec.DecodeGameC2S(raw, crypto);
            Check.Equal(expectedLogicalLength, decoded.Body.Length);
        }
        AssertDecodedLength(Client110PreferencePackets.GenCeraTicketOpcode, [], 0);
        AssertDecodedLength(Client110PreferencePackets.UdpCharacteristicOpcode, [1, 0, 0, 3, 0, 0, 0], 7);
        AssertDecodedLength(Client110PreferencePackets.OperateRidableObjectOpcode, [3, 1, 2, 3, 4, 0xFF, 0xFF], 7);
        AssertDecodedLength(Client110PreferencePackets.TitleBookPutOpcode, new byte[20], 20);
        AssertDecodedLength(Client110TitleBookPackets.CloneOpcode, [1, 2, 3, 4], 4);
        AssertDecodedLength(Client110TitleBookPackets.GetOpcode, new byte[20], 20);
        AssertDecodedLength(Client110TitleBookPackets.OtherUserListOpcode, [10, 0], 2);
        AssertDecodedLength(LocalComboPackets.UploadOpcode, [0, 1, 0x76, 0x00, 2, 0x2E, 0x00, 0x08, 0x00, 0], 10);
        byte[] c798Body = new PacketWriter(12).U8(1).Block("Hero"u8.ToArray()).Bytes();
        AssertDecodedLength(Client110PreferencePackets.RequestUserChannelOpcode, c798Body, c798Body.Length);
        AssertDecodedLength(Client110PreferencePackets.TrainingRoomBaseInfoOpcode, [], 0);
        AssertDecodedLength(Client110TrainingRoomPackets.DetailInfoOpcode, new PacketWriter(5).U32(99001).U8(2).Bytes(), 5);
        AssertDecodedLength(Client110TrainingRoomPackets.StopwatchOpcode, new PacketWriter(9).U32(99001).U32(12345).U8(0).Bytes(), 9);
        AssertDecodedLength(Client110PreferencePackets.AccountFriendRefreshOpcode, [], 0);
        AssertDecodedLength(Client110DungeonAndLifePackets.RemoveTreeOpcode, [7], 1);
        byte[] c1921Body = new PacketWriter(37).U32(2).U8(2).U32(0).U32(0).U32(0).U32(1001).U32(5).U32(6).U32(0).U32(0).Bytes();
        AssertDecodedLength(Client110PreferencePackets.DungeonAndLifeBuildOpcode, c1921Body, 37);
        AssertDecodedLength(Client110AccountFriendPackets.UpdateGroupOpcode, new byte[61], 61);

        // 2. Verify wire formats & Host handlers in Client110BridgeModule and dedicated modules
        var routes = Client110BridgeModule.Routes().ToDictionary(kv => kv.Key, kv => kv.Value);
        await using var session = new GameSession(16, new SeedStateExecutor());
        var (seedAcc, seedAssets) = MakeTownAccountAndAssets(session.Id, "cloud:900", 99, "AuditHero", "AuditAdv", []);
        await session.SubmitAsync(new SeedStateCommand(seedAcc, seedAssets));
        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(session,
            (frame, _) => { sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        // C65 -> 3B ACK65 [0, 210, 0]
        sent.Clear();
        var r65 = await routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 65)]
            .HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 65, 1, false, [], []), MakeCtx(), CancellationToken.None);
        Check.Equal("Client110GenCeraTicketUnavailable", r65.Outcome);
        Check.Equal(1, sent.Count);
        Check.Equal((ushort)65, sent[0].Opcode);
        Check.True(sent[0].Body.SequenceEqual(new byte[] { 0, 210, 0 }));

        // Existing clients wait for failure ACKs even when these optional features are unavailable or payload is blank.
        foreach (var (opcode, size) in new (ushort Opcode, int Size)[] { (2147, 52), (1984, 0), (375, 8) })
        {
            sent.Clear();
            byte[] request = new byte[size];
            AssertDecodedLength(opcode, request, size);
            var handler = routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode)];
            await handler.HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 39, false, request, []),
                MakeCtx(), CancellationToken.None);
            var ack = sent.Single();
            Check.Equal((byte)1, ack.Class);
            Check.Equal(opcode, ack.Opcode);
            Check.Equal((ushort)39, ack.Sequence);
            Check.Bytes([0, 0, 0], ack.Body);
        }

        // C2147 missing player returns [0, 1, 0]; online lookup by character or adventure name returns Mode0[3..]+Mode3[3..].
        byte[] BuildC2147(int lookupMode, string targetName)
        {
            byte[] buf = new byte[Client110PartyPackets.ExpandingPartyUserInfoRequestBytes];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(17, 4), lookupMode);
            buf[21] = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup;
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            System.Text.Encoding.GetEncoding(54936).GetBytes(targetName).CopyTo(buf, 22);
            return buf;
        }
        var c2147Handler = routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 2147)];
        sent.Clear();
        var missingRes = await c2147Handler.HandleAsync(
            new(TransportKind.Game, PacketDirection.ClientToServer, 1, 2147, 40, false, BuildC2147(0, "MissingHero"), []),
            MakeCtx(), CancellationToken.None);
        Check.Equal("Client110ExpandingPartyUserInfoNotFound", missingRes.Outcome);
        Check.Bytes([0, 1, 0], sent.Single().Body);

        foreach (var (lookupMode, queryName) in new[] { (0, "AuditHero"), (1, "AuditAdv") })
        {
            sent.Clear();
            var foundRes = await c2147Handler.HandleAsync(
                new(TransportKind.Game, PacketDirection.ClientToServer, 1, 2147, 41, false, BuildC2147(lookupMode, queryName), []),
                MakeCtx(), CancellationToken.None);
            Check.Equal("Client110ExpandingPartyUserInfoProjected", foundRes.Outcome);
            var ack = sent.Single();
            Check.Equal((byte)1, ack.Body[0]);
            Check.Equal(0u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(1, 4)));
            Check.Equal(99u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(ack.Body.AsSpan(5, 4)));
            Check.True(ack.Body.Length > 9 + 196 + 67);
        }

        // C209 & C316 -> Observed, 0 reply frames
        sent.Clear();
        var r209 = await routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 209)]
            .HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 209, 2, false, [1, 0, 0, 3, 0, 0, 0], []), MakeCtx(), CancellationToken.None);
        var r316 = await routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 316)]
            .HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 316, 3, false, [3, 1, 2, 3, 4, 0xFF, 0xFF], []), MakeCtx(), CancellationToken.None);
        Check.Equal("Client110AuxiliaryObserved", r209.Outcome);
        Check.Equal("Client110AuxiliaryObserved", r316.Outcome);
        Check.Equal(0, sent.Count);

        // C404 on Client110TitleBookModule (without executor) -> strict 11B unlock-failure ACK404
        sent.Clear();
        var tbRoutes = new Client110TitleBookModule().Routes().ToDictionary(kv => kv.Key, kv => kv.Value);
        byte[] c404Body = new PacketWriter(20).U32(0).U32(12).U32(490001).U32(3).U32(7).Bytes();
        var r404 = await tbRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 404)]
            .HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 404, 4, false, c404Body, []), MakeCtx(), CancellationToken.None);
        Check.Equal("Client110TitleBookPutRejected", r404.Outcome);
        Check.Equal(1, sent.Count);
        Check.Equal(11, sent[0].Body.Length);
        Check.Equal((byte)0, sent[0].Body[0]);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(sent[0].Body.AsSpan(1)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(3)));
        Check.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(7)));

        // C798 -> offline returns 3B [0, 1, 0]; encoder builds valid found packet
        sent.Clear();
        var r798 = await routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 798)]
            .HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 798, 5, false, c798Body, []), MakeCtx(), CancellationToken.None);
        Check.Equal("Client110UserChannelNotFound", r798.Outcome);
        Check.Equal(1, sent.Count);
        Check.True(sent[0].Body.SequenceEqual(new byte[] { 0, 1, 0 }));
        byte[] found798 = Client110PreferencePackets.RequestUserChannelFound(1, "剑魂", 1, 19);
        Check.Equal((byte)1, found798[0]);
        Check.Equal((byte)1, found798[1]);
        Check.Equal((byte)1, found798[^2]);
        Check.Equal((byte)19, found798[^1]);

        // C1526 on Client110TrainingRoomModule -> 3B minimal empty success [1, 0, 0]
        sent.Clear();
        var trRoutes = new Client110TrainingRoomModule().Routes().ToDictionary(kv => kv.Key, kv => kv.Value);
        var r1526 = await trRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1526)]
            .HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1526, 6, false, [], []), MakeCtx(), CancellationToken.None);
        Check.Equal("Client110TrainingRoomBaseInfoProjected", r1526.Outcome);
        Check.Equal(1, sent.Count);
        Check.True(sent[0].Body.SequenceEqual(new byte[] { 1, 0, 0 }));

        // C1921 on Client110DungeonAndLifeModule -> 39B echoed success with isUpgradeFlag=1 for cat=2 action=2 oldPos=(0,0)
        sent.Clear();
        var dnlRoutes = new Client110DungeonAndLifeModule(new InMemoryClient110DungeonAndLifeStore()).Routes().ToDictionary(kv => kv.Key, kv => kv.Value);
        var r1921 = await dnlRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1921)]
            .HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1921, 7, false, c1921Body, []), MakeCtx(), CancellationToken.None);
        Check.Equal("Client110DungeonAndLifeBuildAccepted", r1921.Outcome);
        Check.Equal(2, sent.Count);
        Check.Equal(39, sent[0].Body.Length);
        Check.Equal((byte)1, sent[0].Body[0]);
        Check.True(sent[0].Body.AsSpan(1, 37).SequenceEqual(c1921Body));
        Check.Equal((byte)1, sent[0].Body[38]);
        Check.Equal((ushort)2096, sent[1].Opcode);
    }

    private static async Task TrainingRoomPersistentEndToEnd()
    {
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        var skillCatalog = new StubSkillCatalog();
        var progCatalog = new StubProgressionCatalog();
        var executor = new LocalSkillsExecutor(store, skillCatalog, progCatalog, new SeedStateExecutor());
        await using var session = new GameSession(32, executor);
        var (account, assets) = MakeTownAccountAndAssets(session.Id, "cloud:901", 101, "TrainHero", "TrainAdv", []);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedStateCommand(account, assets));

        var sent = new List<WirePacket>();
        RouteContext Ctx() => new(session,
            (frame, _) => { sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        var routes = new Client110TrainingRoomModule().Routes().ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        // Upload C1528 split into 2 chunks: part 1/2 (skill 101 + 102) and part 2/2 (skill 103)
        byte[] chunk1 = new PacketWriter(40)
            .U32(99001).U8(2).U8(2).U8(1).U8(2)
            .U16(101).U16(5).U64(150_000_000UL)
            .U16(102).U16(8).U64(250_000_000UL)
            .U8(0).Bytes();
        byte[] chunk2 = new PacketWriter(28)
            .U32(99001).U8(2).U8(2).U8(2).U8(1)
            .U16(103).U16(12).U64(600_000_000UL)
            .U8(0).Bytes();

        var r1 = await routes[1528].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1528, 1, false, chunk1, []), Ctx(), CancellationToken.None);
        Check.Equal("Client110TrainingRoomDamageBuffered", r1.Outcome);
        var r2 = await routes[1528].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1528, 2, false, chunk2, []), Ctx(), CancellationToken.None);
        Check.Equal("Client110TrainingRoomDamageClientPreferenceSaved", r2.Outcome);

        // Save C1529 stopwatch 18500 ms for monster 99001
        byte[] c1529 = new PacketWriter(9).U32(99001).U32(18500).U8(0).Bytes();
        var rSw = await routes[1529].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1529, 3, false, c1529, []), Ctx(), CancellationToken.None);
        Check.Equal("Client110TrainingRoomStopwatchClientPreferenceSaved", rSw.Outcome);

        // Observe C1531 combat log (no reply)
        byte[] c1531 = new PacketWriter(332).U16(1).Raw(new byte[330]).Bytes();
        var rLog = await routes[1531].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1531, 4, false, c1531, []), Ctx(), CancellationToken.None);
        Check.Equal("Client110TrainingRoomDamageLogObserved", rLog.Outcome);
        Check.Equal(0, sent.Count);

        // Verify persisted in store
        var persistedTr = store.Account.Selected!.Gameplay.TrainingRoom;
        Check.True(persistedTr is not null);
        Check.Equal(1, persistedTr!.Monsters.Length);
        Check.Equal(99001u, persistedTr.Monsters[0].MonsterId);
        Check.Equal(18500u, persistedTr.Monsters[0].StopwatchMs);
        Check.Equal(1_000_000_000UL, persistedTr.Monsters[0].Modes[2].TotalDamage);
        Check.Equal(3, persistedTr.Monsters[0].Modes[2].Skills.Length);

        // Query C1526 -> 3 + 72*1 = 75B ACK1526 with unitFlag=1
        sent.Clear();
        var rBase = await routes[1526].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1526, 5, false, [], []), Ctx(), CancellationToken.None);
        Check.Equal("Client110TrainingRoomBaseInfoProjected", rBase.Outcome);
        Check.Equal(1, sent.Count);
        Check.Equal((ushort)1526, sent[0].Opcode);
        Check.Equal(75, sent[0].Body.Length);
        Check.Equal((byte)1, sent[0].Body[0]);
        Check.Equal((byte)1, sent[0].Body[1]); // count = 1
        Check.Equal(99001u, BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(2)));
        Check.Equal(18500u, BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(6)));
        // mode 2 is slot index 2 (modes 0..4); each mode is 12B starting at offset 2 + 12 = 14
        Check.Equal(1_000_000_000UL, BinaryPrimitives.ReadUInt64LittleEndian(sent[0].Body.AsSpan(14 + 2 * 12)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(14 + 2 * 12 + 8)));

        // Query C1527 for monster 99001 mode 2 -> 11 + 12*3 = 47B ACK1527 with unitFlag=1
        sent.Clear();
        byte[] c1527 = new PacketWriter(5).U32(99001).U8(2).Bytes();
        var rDetail = await routes[1527].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1527, 6, false, c1527, []), Ctx(), CancellationToken.None);
        Check.Equal("Client110TrainingRoomDetailProjected", rDetail.Outcome);
        Check.Equal(1, sent.Count);
        Check.Equal((ushort)1527, sent[0].Opcode);
        Check.Equal(47, sent[0].Body.Length);
        Check.Equal((byte)1, sent[0].Body[0]);
        Check.Equal(99001u, BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(1)));
        Check.Equal((byte)2, sent[0].Body[5]);
        Check.Equal((byte)3, sent[0].Body[6]); // count = 3
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(7 + 3 * 12))); // unitFlag = 1
    }

    private static async Task DungeonAndLifePersistentEndToEnd()
    {
        var store = new InMemoryClient110DungeonAndLifeStore();
        await using var session = new GameSession(32, new SeedStateExecutor());
        var (account, assets) = MakeTownAccountAndAssets(session.Id, "cloud:902", 102, "FarmHero", "FarmAdv", []);
        await session.SubmitAsync(new SeedStateCommand(account, assets));

        var sent = new List<WirePacket>();
        RouteContext Ctx() => new(session,
            (frame, _) => { sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        var module = new Client110DungeonAndLifeModule(store);
        var routes = module.Routes().ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        // 1. Appearance slot switch (cat=1): slot0=0xFFFF(unchanged), slot1=88, slot2=0xFFFF(unchanged)
        byte[] pApp = new PacketWriter(37).U32(2).U8(1).U32(0xFFFFu).U32(88).U32(0xFFFFu).U32(0).U32(0).U32(0).U32(0).U32(0).Bytes();
        await routes[1921].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1921, 1, false, pApp, []), Ctx(), CancellationToken.None);

        // 2. Place building 1001 at (5,6) (action=1, cat=2)
        byte[] pPlace = new PacketWriter(37).U32(1).U8(2).U32(0).U32(0).U32(0).U32(1001).U32(5).U32(6).U32(0).U32(0).Bytes();
        await routes[1921].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1921, 2, false, pPlace, []), Ctx(), CancellationToken.None);

        // 3. Upgrade building 1001 -> level 2 (action=2, cat=2, oldPos=(0,0) => isUpgradeFlag=1)
        sent.Clear();
        byte[] pUpgrade = new PacketWriter(37).U32(2).U8(2).U32(0).U32(0).U32(0).U32(1001).U32(5).U32(6).U32(0).U32(0).Bytes();
        await routes[1921].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1921, 3, false, pUpgrade, []), Ctx(), CancellationToken.None);
        Check.Equal(39, sent[0].Body.Length);
        Check.Equal((byte)1, sent[0].Body[38]);

        // 4. Move building 1001 from (5,6) -> (10,12) (action=2, cat=2, oldPos!=(0,0) => isUpgradeFlag=0)
        sent.Clear();
        byte[] pMove = new PacketWriter(37).U32(2).U8(2).U32(0).U32(0).U32(0).U32(1001).U32(10).U32(12).U32(5).U32(6).Bytes();
        await routes[1921].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1921, 4, false, pMove, []), Ctx(), CancellationToken.None);
        Check.Equal((byte)0, sent[0].Body[38]);

        // 5. Place deco 2001 at (3,4) (action=1, cat=3)
        byte[] pDeco = new PacketWriter(37).U32(1).U8(3).U32(0).U32(0).U32(0).U32(2001).U32(3).U32(4).U32(0).U32(0).Bytes();
        await routes[1921].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1921, 5, false, pDeco, []), Ctx(), CancellationToken.None);

        // 6. C1908 remove tree 7 -> 2B ACK1908 [1, 7]
        sent.Clear();
        var rTree = await routes[1908].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1908, 6, false, [7], []), Ctx(), CancellationToken.None);
        Check.Equal("Client110DungeonAndLifeRemoveTreeAccepted", rTree.Outcome);
        Check.True(sent[0].Body.SequenceEqual(new byte[] { 1, 7 }));

        // Verify persisted state & ProjectEntryAsync emits N2089 + N2086 + N2096
        var saved = await store.ReadAsync("cloud:902", CancellationToken.None);
        Check.Equal(88u, saved.AppearanceSlot1);
        Check.Equal(1, saved.Buildings.Length);
        Check.Equal(1001u, saved.Buildings[0].BuildingId);
        Check.Equal(2u, saved.Buildings[0].Level);
        Check.Equal(10u, saved.Buildings[0].PosX);
        Check.Equal(12u, saved.Buildings[0].PosY);
        Check.Equal(1, saved.Decorations.Length);
        Check.True(saved.RemovedTrees.Contains((byte)7));

        sent.Clear();
        await Client110DungeonAndLifeModule.ProjectEntryAsync(Ctx(), 9, store, CancellationToken.None);
        Check.Equal(9, sent.Count);
        Check.Equal((ushort)2089, sent[0].Opcode);
        Check.True(sent[0].Body.Length > 35);
        // Verify N2089 nextGatheringSpawnTime > now (fixes -499451h countdown bug)
        uint nextSpawn = BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(4));
        Check.True(nextSpawn > (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Check.Equal((ushort)2086, sent[1].Opcode);
        Check.Equal(4, sent[1].Body.Length);
        Check.Equal((ushort)2096, sent[2].Opcode);
        Check.Equal(4, sent[2].Body.Length);
        Check.Equal((ushort)2094, sent[3].Opcode);
        Check.Equal((ushort)2084, sent[4].Opcode);
        Check.Equal(7, sent[4].Body.Length);
        Check.Equal((ushort)2085, sent[5].Opcode);
        Check.Equal(3, sent[5].Body.Length);
        Check.Equal((ushort)2087, sent[6].Opcode);
        Check.Equal(3, sent[6].Body.Length);
        Check.Equal((ushort)2090, sent[7].Opcode);
        Check.Equal((ushort)2092, sent[8].Opcode);
        Check.Equal(8, sent[8].Body.Length);

        // 7. C1914 collect plant at pos 1 (objId=2 -> 10332526) -> ACK1914 + N2095 + N2086 + N2096 + N2084
        sent.Clear();
        var rPlant = await routes[1914].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1914, 10, false, [1, 2], []), Ctx(), CancellationToken.None);
        Check.Equal("Client110DungeonAndLifeCollectPlantAccepted", rPlant.Outcome);
        Check.Equal((ushort)1914, sent[0].Opcode);
        Check.True(sent[0].Body.SequenceEqual(new byte[] { 1, 1, 2, 3 }));
        Check.True(sent.Any(p => p.Opcode == 2095));
        Check.True(sent.Any(p => p.Opcode == 2084));

        // 8. C1915 claim daily mission 0 reward -> ACK1915 + N2084 + N2095
        sent.Clear();
        var rMission = await routes[1915].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1915, 11, false, [0], []), Ctx(), CancellationToken.None);
        Check.Equal("Client110DungeonAndLifeMissionRewardAccepted", rMission.Outcome);
        Check.True(sent[0].Body.SequenceEqual(new byte[] { 1 }));

        // 9. C1911 expand storage -> ACK1911 [1, 2, 32]
        sent.Clear();
        var rExpand = await routes[1911].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1911, 12, false, [], []), Ctx(), CancellationToken.None);
        Check.Equal("Client110DungeonAndLifeExpandInvenAccepted", rExpand.Outcome);
        Check.True(sent[0].Body.SequenceEqual(new byte[] { 1, 2, 32 }));

        // 10. C1917 use fountain -> ACK1917 + N2085 (dailyLike=1, totalLike=1)
        sent.Clear();
        byte[] pFountain = new PacketWriter(4).U8(1).U16(390).U8(0).Bytes();
        var rFountain = await routes[1917].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1917, 13, false, pFountain, []), Ctx(), CancellationToken.None);
        Check.Equal("Client110DungeonAndLifeUseFountainAccepted", rFountain.Outcome);
        Check.Equal(5, sent[0].Body.Length);
        var n2085 = sent.Single(p => p.Opcode == 2085);
        Check.True(n2085.Body.SequenceEqual(new byte[] { 0, 1, 1 }));

        // 11. C1924 plant & harvest crop -> ACK1924 + N2090 + N2095
        sent.Clear();
        byte[] pPlantCrop = new PacketWriter(9).U8(1).U32(0).U32(10332584).Bytes();
        await routes[1924].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1924, 14, false, pPlantCrop, []), Ctx(), CancellationToken.None);
        byte[] pHarvestCrop = new PacketWriter(9).U8(3).U32(0).U32(10332584).Bytes();
        var rCrop = await routes[1924].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1924, 15, false, pHarvestCrop, []), Ctx(), CancellationToken.None);
        Check.Equal("Client110DungeonAndLifeCropsAccepted", rCrop.Outcome);
        var finalState = await store.ReadAsync("cloud:902", CancellationToken.None);
        Check.True(finalState.StorageItems.Any(x => x.ItemId == 10332526u && x.Count >= 3));
        Check.True(finalState.StorageItems.Any(x => x.ItemId == 10332584u && x.Count >= 5));
        Check.True(finalState.StorageItems.Any(x => x.ItemId == Client110DungeonAndLifeRules.SealItemId && x.Count > 500));
    }

    private static async Task TitleBookPersistentEndToEnd()
    {
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        var executor = new LocalTitleBookExecutor(store, new SeedStateExecutor());
        await using var session = new GameSession(32, executor);

        string hash = new('A', 64);
        var titleTpl1 = new LocalItemTemplate(490001, LocalItemKind.Equipment, 9, 64, 13, 1, 35, 1, ushort.MaxValue, hash) { WornSlotIsNative = true };
        var titleTpl2 = new LocalItemTemplate(490002, LocalItemKind.Equipment, 9, 64, 13, 1, 35, 1, ushort.MaxValue, hash) { WornSlotIsNative = true };
        var attr1 = new LocalItemAttributes(12345, 35);
        var attr2 = new LocalItemAttributes(54321, 35);
        var bagTitle = LocalTitleEnchantCore.WithState(
            new LocalItemAsset(Guid.NewGuid(), titleTpl1, 1, 0, 9, attr1, new byte[119].ToImmutableArray(), ImmutableArray<byte>.Empty),
            new LocalTitleEnchantState(7, 19, hash));
        var wornTitle = new LocalItemAsset(Guid.NewGuid(), titleTpl2, 1, 3, 13, attr2, new byte[119].ToImmutableArray(), ImmutableArray<byte>.Empty);

        var (account, assets) = MakeTownAccountAndAssets(session.Id, "cloud:903", 103, "TitleHero", "TitleAdv", [bagTitle, wornTitle]);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedStateCommand(account, assets));

        var sent = new List<WirePacket>();
        RouteContext Ctx() => new(session,
            (frame, _) => { sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        var routes = new Client110TitleBookModule().Routes().ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        // 1. C404 put bagTitle (loc=0, slot=9) into title book (cat=2, slot=5) -> 17B ACK404
        byte[] c404 = new PacketWriter(20).U32(0).U32(9).U32(490001).U32(2).U32(5).Bytes();
        var rPut = await routes[404].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 404, 1, false, c404, []), Ctx(), CancellationToken.None);
        Check.True(rPut.Outcome == "Client110TitleBookPutApplied", $"Unexpected C404 outcome={rPut.Outcome} detail={rPut.Detail}");
        Check.Equal(1, sent.Count);
        Check.Equal(17, sent[0].Body.Length);
        Check.Equal((byte)1, sent[0].Body[0]);
        Check.Equal(1, store.Account.Selected!.Gameplay.TitleBook!.Entries.Length);
        var afterPutAssets = await store.ReadAssetsAsync(store.Account, CancellationToken.None);
        Check.Equal(1, afterPutAssets.Items.Length); // only wornTitle remains in active items

        // The clone is only a display choice. It cannot mint, equip or consume a title.
        foreach (uint requested in new uint[] { 490002, 490001, 490001, 0, 490001 })
        {
            sent.Clear();
            byte[] request = new PacketWriter(4).U32(requested).Bytes();
            var clone = await routes[560].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 560, 2, false, request, []), Ctx(), CancellationToken.None);
            if (requested == 490002)
            {
                Check.Equal("Client110CloneTitleRejected", clone.Outcome);
                Check.Equal((byte)0, sent.Single().Body[0]);
                continue;
            }
            Check.Equal("Client110CloneTitleChanged", clone.Outcome);
            Check.Equal(requested, store.Account.Selected!.Gameplay.CloneTitleId);
            Check.Equal(requested, LocalTitleBookRules.Display(store.Account.Selected!, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            var emptyView = LocalEntryModule.View(store.Account.Selected!) with
                { Worn = [], Weapon = null, Pet = null, PetSkin = null };
            const int actorOffset = 5 + 2 + 8 + 4 + LocalEntryPackets.StatsBytes + 2;
            Check.Equal(requested, BinaryPrimitives.ReadUInt32LittleEndian(Client110EntryPackets.Mode1(emptyView).AsSpan(61 + actorOffset)));
            Check.Equal(requested, BinaryPrimitives.ReadUInt32LittleEndian(Client110EntryPackets.Mode3(emptyView).AsSpan(67 + actorOffset)));
            var self = sent.Single(p => p.Opcode == 2).Body;
            int nameOffset = 5 + Client110EntryPackets.Mode0ProfileBytes + 2;
            int countOffset = nameOffset + 4 + BitConverter.ToInt32(self, nameOffset) + 5;
            Check.Equal(requested, BinaryPrimitives.ReadUInt32LittleEndian(self.AsSpan(countOffset + 1 + 35 * self[countOffset])));
            Check.True(sent.Single(p => p.Opcode == 560).Body.SequenceEqual(new PacketWriter(5).U8(1).U32(requested).Bytes()));
            Check.Equal(490002u, (await store.ReadAssetsAsync(store.Account, CancellationToken.None)).Items.Single().Template.TemplateId);
        }

        // 2. ProjectEntryAsync emits 5 N344 frames; cat=2 carries 11B header + 35B compact item (extLen=4 for TitleEnchant)
        sent.Clear();
        await Client110TitleBookModule.ProjectEntryAsync(Ctx(), 2, store.Account.Selected!, CancellationToken.None);
        Check.Equal(5, sent.Count);
        Check.True(sent.All(f => f.Opcode == 344));
        Check.Equal(11 + 35, sent[2].Body.Length);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(sent[2].Body.AsSpan(3)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(sent[2].Body.AsSpan(7)));

        // 3. C405 direct-equip from title book (cat=2, slot=5) to wear slot (dstContainer=3, dstSlot=13)
        // Must relocate previously worn titleTpl2 to free equipment bag slot 9 and emit 188B N14!
        sent.Clear();
        byte[] c405Equip = new PacketWriter(20).U32(3).U32(13).U32(490001).U32(2).U32(5).Bytes();
        var rEquip = await routes[405].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 405, 3, false, c405Equip, []), Ctx(), CancellationToken.None);
        Check.Equal("Client110TitleBookGetApplied", rEquip.Outcome);
        Check.Equal(3, sent.Count);
        Check.Equal((ushort)2, sent[2].Opcode);
        Check.Equal(0u, store.Account.Selected!.Gameplay.CloneTitleId);
        Check.Equal((ushort)405, sent[0].Opcode);
        Check.Equal(17, sent[0].Body.Length);
        Check.Equal((byte)1, sent[0].Body[0]);
        Check.Equal((ushort)14, sent[1].Opcode); // 188B N14 bag sync for displaced worn title
        Check.True(store.Account.Selected!.Gameplay.TitleBook is null);
        var afterEquipAssets = await store.ReadAssetsAsync(store.Account, CancellationToken.None);
        Check.Equal(490001u, afterEquipAssets.Items.Single(i => i.Location == 3 && i.Slot == 13).Template.TemplateId);
        Check.Equal(490002u, afterEquipAssets.Items.Single(i => i.Location == 0 && i.Slot == 9).Template.TemplateId);

        // 4. Invalid C405 on now-empty slot returns strict 11B unlock-failure ACK405
        sent.Clear();
        var rFail = await routes[405].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 405, 4, false, c405Equip, []), Ctx(), CancellationToken.None);
        Check.Equal("Client110TitleBookGetRejected", rFail.Outcome);
        Check.Equal(1, sent.Count);
        Check.Equal(11, sent[0].Body.Length);
        Check.Equal((byte)0, sent[0].Body[0]);
        Check.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(3)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(sent[0].Body.AsSpan(7)));
    }

    private static async Task AccountFriendNotification(ushort opcode, bool cancel = false)
    {
        const long now = 1764800000;
        var store = new InMemoryClient110AccountFriendStore();
        var module = new Client110AccountFriendModule(store, () => DateTimeOffset.FromUnixTimeSeconds(now));
        var handler = module.Routes().Single(r => r.Key.Opcode == opcode).Value;
        await using var actor = new GameSession(16, new SeedStateExecutor());
        await using var peer = new GameSession(16, new SeedStateExecutor());
        var (self, assets) = MakeTownAccountAndAssets(actor.Id, "cloud:904", 201, "AlphaChar", "AlphaAdv", []);
        var (other, inventory) = MakeTownAccountAndAssets(peer.Id, "cloud:905", 202, "BetaChar", "BetaAdv", []);
        await actor.SubmitAsync(new SeedStateCommand(self, assets));
        await peer.SubmitAsync(new SeedStateCommand(other, inventory));
        store.RegisterAdventureName(other.Account, "BetaAdv");
        if (opcode != 1431)
            await store.MutatePairAsync(new(self, static () => true), other.Account, (a, b) =>
            {
                if (cancel)
                {
                    var sent = Client110AccountFriendRules.AddRequest(a, b, self.Account, "AlphaAdv", other.Account, "BetaAdv", "hi", 0, "", now);
                    return (sent.Sender, sent.Target);
                }
                var request = Client110AccountFriendRules.AddRequest(b, a, other.Account, "BetaAdv", self.Account, "AlphaAdv", "hi", 0, "", now);
                if (opcode != 1433) return (request.Target, request.Sender);
                var pair = Client110AccountFriendRules.Accept(request.Target, request.Sender,
                    self.Account, "AlphaAdv", other.Account, "BetaAdv", 0, "", now);
                return (pair.Accepter, pair.Requester);
            }, default);

        var queued = new List<(WirePacket[] Frames, Func<bool> Current)>();
        var recipient = new RouteContext(peer, (_, _) => throw new IOException("Direct send unexpected"), (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            TrySendProjection = (frames, valid, _) =>
            {
                queued.Add((frames.Select(f => PacketCodec.Decode(f, TransportKind.Game, PacketDirection.ServerToClient)).ToArray(), valid));
                return true;
            }
        };
        var sender = new RouteContext(actor, (_, _) => throw new IOException("Sender closed"), (_, _) => ValueTask.CompletedTask)
            { Client110Bridge = true, OnlinePeers = () => [recipient] };
        var body = new PacketWriter(48);
        if (opcode == 1434) body.U8(cancel ? (byte)5 : (byte)4);
        body.Block("BetaAdv"u8.ToArray());
        if (opcode == 1431) body.Block("hi"u8.ToArray());
        if (opcode is 1431 or 1432) body.U8(1).Block("memo"u8.ToArray());
        var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 73, false, body.Bytes(), []);
        await Check.ThrowsAsync<IOException>(async () => await handler.HandleAsync(packet, sender, default));

        var saved = await store.ReadAsync(other.Account, default);
        Check.Equal(opcode == 1431 ? 1 : 0, saved.IncomingRequests.Length);
        Check.Equal(0, saved.OutgoingRequests.Length);
        Check.Equal(opcode == 1432 ? 1 : 0, saved.Friends.Length);
        Check.Equal(1, queued.Count);
        var (frames, current) = queued.Single();
        ushort[] expected = opcode switch { 1432 => [1364, 1365], 1433 => [1366], _ => [1365] };
        Check.True(frames.Select(f => f.Opcode).SequenceEqual(expected) && frames.All(f => f.Sequence == 0));
        if (opcode != 1433) Check.Equal((byte)saved.IncomingRequests.Length, frames[^1].Body[0]);
        if (opcode == 1432) Check.Equal((byte)1, frames[0].Body[0]);
        Check.True(current());
        await peer.SubmitAsync(new SeedStateCommand(other with { Epoch = other.Epoch + 1 }, inventory));
        Check.True(!current(), "An expired account lease must not receive a queued social update");
    }

    private static async Task AccountFriendPeerFailure()
    {
        var store = new InMemoryClient110AccountFriendStore();
        var handler = new Client110AccountFriendModule(store).Routes().Single(r => r.Key.Opcode == 1431).Value;
        await using var actor = new GameSession(16, new SeedStateExecutor());
        await using var peer = new GameSession(16, new SeedStateExecutor());
        var (self, assets) = MakeTownAccountAndAssets(actor.Id, "cloud:904", 201, "AlphaChar", "AlphaAdv", []);
        var (other, inventory) = MakeTownAccountAndAssets(peer.Id, "cloud:905", 202, "BetaChar", "BetaAdv", []);
        await actor.SubmitAsync(new SeedStateCommand(self, assets));
        await peer.SubmitAsync(new SeedStateCommand(other, inventory));
        store.RegisterAdventureName(other.Account, "BetaAdv");
        int attempts = 0;
        var recipient = new RouteContext(peer, (_, _) => { attempts++; throw new IOException("Peer closed"); },
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var replies = new List<ushort>();
        var sender = new RouteContext(actor, (frame, _) =>
        {
            replies.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient).Opcode);
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true, OnlinePeers = () => [recipient] };
        byte[] body = new PacketWriter(48).Block("BetaAdv"u8.ToArray()).Block("hi"u8.ToArray()).U8(1).Block("memo"u8.ToArray()).Bytes();
        var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1431, 73, false, body, []);
        Check.Equal("Client110AccountFriendAddAccepted", (await handler.HandleAsync(packet, sender, default)).Outcome);
        Check.Equal("Client110AccountFriendAddRejected", (await handler.HandleAsync(packet, sender, default)).Outcome);
        Check.True(replies.SequenceEqual(new ushort[] { 1431, 1365, 1431 }));
        Check.Equal(1, attempts);
        Check.Equal(1, (await store.ReadAsync(other.Account, default)).IncomingRequests.Length);
    }

    private static async Task AccountFriendsPersistentEndToEnd()
    {
        var store = new InMemoryClient110AccountFriendStore();
        long now = 1764800000L;
        var module = new Client110AccountFriendModule(store, () => DateTimeOffset.FromUnixTimeSeconds(now));
        var routes = module.Routes().ToDictionary(kv => kv.Key.Opcode, kv => kv.Value);

        await using var sA = new GameSession(32, new SeedStateExecutor());
        await using var sB = new GameSession(32, new SeedStateExecutor());
        var (accA, assetsA) = MakeTownAccountAndAssets(sA.Id, "cloud:904", 201, "AlphaChar", "AlphaAdv", []);
        var (accB, assetsB) = MakeTownAccountAndAssets(sB.Id, "cloud:905", 202, "BetaChar", "BetaAdv", []);
        await sA.SubmitAsync(new SeedStateCommand(accA, assetsA));
        await sB.SubmitAsync(new SeedStateCommand(accB, assetsB));
        store.RegisterAdventureName("cloud:904", "AlphaAdv");
        store.RegisterAdventureName("cloud:905", "BetaAdv");

        var sentA = new List<WirePacket>();
        var sentB = new List<WirePacket>();
        RouteContext ctxA = null!;
        RouteContext ctxB = null!;
        ctxA = new(sA,
            (frame, _) => { sentA.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true, OnlinePeers = () => [ctxA, ctxB] };
        ctxB = new(sB,
            (frame, _) => { sentB.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true, OnlinePeers = () => [ctxA, ctxB] };

        // 1. A sends C1431 friend request to BetaAdv (wire order: advName + message + U8(group) + memo)
        byte[] c1431 = new PacketWriter(48)
            .Block("BetaAdv"u8.ToArray())
            .Block("HelloBeta"u8.ToArray())
            .U8(1)
            .Block("MemoBeta"u8.ToArray())
            .Bytes();
        var rReq = await routes[1431].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1431, 1, false, c1431, []), ctxA, CancellationToken.None);
        Check.Equal("Client110AccountFriendAddAccepted", rReq.Outcome);
        Check.Equal((ushort)1431, sentA[0].Opcode);
        Check.Equal((byte)1, sentA[0].Body[0]);
        Check.True(sentB.Any(f => f.Opcode == 1365)); // Beta receives N1365 incoming request live
        var stateB = await store.ReadAsync("cloud:905", CancellationToken.None);
        Check.Equal(1, stateB.IncomingRequests.Length);
        Check.True(stateB.IncomingRequests[0].ExpireAtUnix > now);

        // 2. B accepts via C1432 -> ACK1432 order: advName + group + memo; both get N1364
        sentA.Clear(); sentB.Clear();
        byte[] c1432 = new PacketWriter(40)
            .Block("AlphaAdv"u8.ToArray())
            .U8(2)
            .Block("MyPal"u8.ToArray())
            .Bytes();
        var rAcc = await routes[1432].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1432, 2, false, c1432, []), ctxB, CancellationToken.None);
        Check.Equal("Client110AccountFriendAccepted", rAcc.Outcome);
        Check.Equal((ushort)1432, sentB[0].Opcode);
        Check.Equal((byte)1, sentB[0].Body[0]);
        Check.True(sentB.Any(f => f.Opcode == 1364));
        Check.True(sentA.Any(f => f.Opcode == 1364));

        // 3. B updates memo & group via C1435 -> ACK1435 order: advName + memo + group
        sentB.Clear();
        byte[] c1435 = new PacketWriter(40)
            .Block("AlphaAdv"u8.ToArray())
            .Block("BestPal"u8.ToArray())
            .U8(3)
            .Bytes();
        var rUpd = await routes[1435].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1435, 3, false, c1435, []), ctxB, CancellationToken.None);
        Check.Equal("Client110AccountFriendUpdated", rUpd.Outcome);
        Check.Equal((ushort)1435, sentB[0].Opcode);
        Check.Equal((byte)1, sentB[0].Body[0]);
        Check.Equal((byte)3, sentB[0].Body[^1]); // trailing U8 group in ACK1435

        // 4. B updates 4 fixed groups via 61B C1675 -> ACK1675 + N1690 (no count prefix)
        sentB.Clear();
        byte[] c1675 = new byte[61];
        c1675[13] = 1; c1675[14] = 2; c1675[15] = 3; c1675[16] = 4;
        "Raid"u8.CopyTo(c1675.AsSpan(17));
        "Guild"u8.CopyTo(c1675.AsSpan(28));
        var rGrp = await routes[1675].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1675, 4, false, c1675, []), ctxB, CancellationToken.None);
        Check.Equal("Client110AccountFriendGroupsUpdated", rGrp.Outcome);
        Check.True(sentB.Any(f => f.Opcode == 1675 && f.Body[0] == 1));
        Check.True(sentB.Any(f => f.Opcode == 1690 && f.Body[0] == 1));

        // 5. ProjectAllAsync pushes N1690 + N1364 + N1365
        sentB.Clear();
        await module.ProjectAllAsync(ctxB, 5, CancellationToken.None);
        Check.True(sentB.Any(f => f.Opcode == 1690));
        Check.True(sentB.Any(f => f.Opcode == 1364));
        Check.True(sentB.Any(f => f.Opcode == 1365));

        // 6. A deletes B via C1433 -> both receive N1366
        sentA.Clear(); sentB.Clear();
        byte[] c1433 = new PacketWriter(24).Block("BetaAdv"u8.ToArray()).Bytes();
        var rDel = await routes[1433].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1433, 6, false, c1433, []), ctxA, CancellationToken.None);
        Check.Equal("Client110AccountFriendDeleted", rDel.Outcome);
        Check.True(sentA.Any(f => f.Opcode == 1366));
        Check.True(sentB.Any(f => f.Opcode == 1366));

        // 7. A re-requests, then B refuses via C1434 (wire order: U8(action) + advName; action=4 refuse, action=5 cancel)
        await routes[1431].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1431, 7, false, c1431, []), ctxA, CancellationToken.None);
        sentB.Clear();
        byte[] c1434Refuse = new PacketWriter(24).U8(4).Block("AlphaAdv"u8.ToArray()).Bytes();
        var rRef = await routes[1434].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1434, 8, false, c1434Refuse, []), ctxB, CancellationToken.None);
        Check.Equal("Client110AccountFriendRefuseCancelAccepted", rRef.Outcome);
        Check.Equal((byte)1, sentB[0].Body[0]);

        await routes[1431].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1431, 9, false, c1431, []), ctxA, CancellationToken.None);
        sentA.Clear();
        byte[] c1434Cancel = new PacketWriter(24).U8(5).Block("BetaAdv"u8.ToArray()).Bytes();
        var rCan = await routes[1434].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1434, 10, false, c1434Cancel, []), ctxA, CancellationToken.None);
        Check.Equal("Client110AccountFriendRefuseCancelAccepted", rCan.Outcome);
        Check.Equal((byte)1, sentA[0].Body[0]);
    }

    private static Task TournamentMainlineAndDaily110CnEndToEnd()
    {
        // 1. C449 (0B) & C450 (2B) encrypted zero-padding trim verification
        using var crypto = new Client110PacketCrypto(Enumerable.Range(1, Client110PacketCrypto.CodecMaterialLength).Select(i => (byte)i).ToArray());
        void AssertTrim(ushort op, byte[] plain, int expectedLen)
        {
            byte[] encrypted = plain.Length == 0
                ? crypto.Encrypt(op, new byte[Client110PacketCrypto.BlockSize(op)])
                : crypto.Encrypt(op, plain);
            int bs = Client110PacketCrypto.BlockSize(op);
            int paddedLen = plain.Length == 0 ? bs : ((plain.Length + bs - 1) / bs) * bs;
            byte[] padded = new byte[paddedLen];
            plain.CopyTo(padded, 0);
            byte[] crcIn = new byte[2 + padded.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(crcIn, 9);
            padded.CopyTo(crcIn.AsSpan(2));
            uint crc = PacketCodec.Checksum(crcIn);
            byte[] raw = new byte[Client110PacketCodec.C2SHeaderSize + encrypted.Length];
            raw[0] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(1), op);
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(3), raw.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(7), crc);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), 9);
            encrypted.CopyTo(raw.AsSpan(Client110PacketCodec.C2SHeaderSize));
            var decoded = Client110PacketCodec.DecodeGameC2S(raw, crypto);
            Check.Equal(expectedLen, decoded.Body.Length);
        }
        AssertTrim(449, [], 0);
        AssertTrim(450, [0, 1], 2);

        // 2. LocalTournamentRules.TrySpec & Freeze + N372/N373 wire verification for 100003298/100003299/120/121
        string hash = new('A', 64);
        var enemies = Enumerable.Range(1, 15)
            .Select(i => new LocalTournamentEnemy((uint)(56000 + i), 300, "Fighter" + i))
            .ToImmutableArray();

        LocalDungeonDefinition MakeTournamentDef(uint id, uint mapId, byte minLv, byte basisLv, byte diff, ImmutableArray<byte> selectable, uint reward, bool disableExp, ushort quest = 0)
        {
            var room = new LocalDungeonRoom(0, 0, mapId, [], 1);
            return new LocalDungeonDefinition(id, minLv, 0, 0, 0, room)
            {
                Rooms = [room],
                ResourceHash = hash,
                Difficulty = diff,
                SelectableDifficulties = selectable,
                BasisLevel = basisLv,
                QuestConnections = quest == 0 ? ImmutableHashSet<ushort>.Empty : ImmutableHashSet.Create(quest),
                DisableDrops = true,
                DisableExperience = disableExp,
                DisableClearReward = quest != 0 && id >= 100003298,
                UsesOrdinaryRewards = false,
                Tournament = new LocalTournamentDefinition(mapId, basisLv, enemies, reward)
            };
        }

        // Mainline Yellow (100003298) & Blue (100003299) accept difficulties 0..3 even with quest connection
        foreach (var (id, mapId, quest, reward) in new (uint, uint, ushort, uint)[] { (100003298u, 100008699u, 13784, 3329u), (100003299u, 100008700u, 13785, 3323u) })
        {
            var baseDef = MakeTournamentDef(id, mapId, 66, 67, 0, [0, 1, 2, 3], reward, disableExp: false, quest: quest);
            foreach (byte reqDiff in new byte[] { 0, 1, 2, 3 })
            {
                var selected = baseDef.SelectEnterDifficulty(quest, reqDiff);
                Check.True(selected is not null, $"Tournament {id} must accept difficulty {reqDiff}");
                Check.Equal(reqDiff, selected!.Difficulty);
                var frozen = LocalTournamentRules.Freeze(selected, 12345u);
                Check.Equal(4, frozen.Start.Monsters.Length);
                Check.True(frozen.Start.Monsters.All(m => m.Level == 67));
                var run = new LocalDungeonState(Guid.NewGuid(), 1, 95, LocalDungeonPhase.Loading, 16, [id])
                {
                    Definition = frozen,
                    RunId = Guid.NewGuid(),
                    ActorFirst = 402,
                    Room = frozen.Start,
                    Seed = 12345u
                };
                byte[] n372 = LocalTournamentModule.Information(run);
                Check.Equal(id, BinaryPrimitives.ReadUInt32LittleEndian(n372));
                Check.Equal(reqDiff, n372[4]);
                byte[] n373 = LocalTournamentPackets.Map(mapId, 12345u);
                Check.Equal(mapId, BinaryPrimitives.ReadUInt32LittleEndian(n373.AsSpan(8)));
            }
            Check.True(baseDef.SelectEnterDifficulty(quest, 4) is null);
        }

        // Legacy 123/124 still strictly reject DisableExperience=false or wrong difficulty
        var legacy123 = MakeTournamentDef(123u, 95265u, 75, 75, 2, [], 3329u, disableExp: false, quest: 5144);
        Check.Throws<InvalidDataException>(() => LocalTournamentRules.Freeze(legacy123, 1u));

        // 3. Real 110CN PVF verification when local Script.pvf is available
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var questCatalog = new LocalQuestCatalog(pvf);
            questCatalog.Prepare();
            var dungeonCatalog = new LocalDungeonCatalog(pvf, questCatalog);

            var q13784Def = questCatalog.Get(13784)!;
            var (accBase, _) = MakeTownAccountAndAssets(Guid.NewGuid(), "cloud:910", 95, "TourHero", "TourAdv", []);
            var q13784 = accBase.Selected! with
            {
                Level = 90,
                Gameplay = accBase.Selected!.Gameplay with
                {
                    Quests = new LocalQuestState(
                        ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(13784, new LocalActiveQuest(q13784Def.Hash, [1], ImmutableHashSet<string>.Empty)),
                        ImmutableDictionary<ushort, byte>.Empty.Add(3617, 1).Add(5760, 1).Add(5759, 1))
                }
            };
            var avail = dungeonCatalog.AvailableForCharacter(16, q13784);
            Check.True(avail.Contains(100003298u), "110CN PVF Gate 16 must expose mainline Yellow Dragon 100003298 for Q13784");
            Check.True(avail.Contains(120u), "110CN PVF Gate 16 must expose daily Yellow Dragon 120 after Q5760");
            Check.True(avail.Contains(121u), "110CN PVF Gate 16 must expose daily Blue Dragon 121 after Q5759");

            var def100003298 = dungeonCatalog.GetForCharacter(16, 100003298u, q13784, 13784u, [13784], 3);
            Check.True(def100003298 is not null);
            var enter100003298 = def100003298!.SelectEnterDifficulty(13784u, 3);
            Check.True(enter100003298 is not null);
            var frozen100003298 = LocalTournamentRules.Freeze(enter100003298!, 777u);
            Check.Equal(100008699u, frozen100003298.Tournament!.ArenaMapId);
            Check.Equal((byte)67, frozen100003298.Tournament.BasisLevel);

            var def120 = dungeonCatalog.GetForCharacter(16, 120u, q13784, 0u, [13784], 2);
            Check.True(def120 is not null);
            var frozen120 = LocalTournamentRules.Freeze(def120!.SelectEnterDifficulty(0, 2)!, 777u);
            Check.Equal(17100u, frozen120.Tournament!.ArenaMapId);

            var def121 = dungeonCatalog.GetForCharacter(16, 121u, q13784, 0u, [13784], 3);
            Check.True(def121 is not null);
            var frozen121 = LocalTournamentRules.Freeze(def121!.SelectEnterDifficulty(0, 3)!, 777u);
            Check.Equal(17101u, frozen121.Tournament!.ArenaMapId);
        }
        return Task.CompletedTask;
    }

    private static async Task CloudAuditFixes20261205EndToEnd()
    {
        // 1) 110CN C39 OpaqueTrailer normalization: live 74+14*n frame must NOT be double-extended (+4) in Exile/Raid modules.
        byte[] liveC39 = new byte[88]; // 70 + 14*1 + 4B trailer (live hook 0x4371d50)
        BinaryPrimitives.WriteUInt32LittleEndian(liveC39.AsSpan(0, 4), 405u);
        BinaryPrimitives.WriteUInt16LittleEndian(liveC39.AsSpan(4, 2), 139);
        liveC39[30] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(liveC39.AsSpan(84, 4), 0x11223344u);
        var liveParsed = Client110DungeonPackets.ReadMonsterDeath(liveC39);
        Check.Equal(4, liveParsed.OpaqueTrailer.Length);
        Check.True(LocalDungeonCombatRules.BodyMatches(new LocalDungeonDeathCommand(liveParsed.ActorKey, liveParsed.ReportedOwnerKey, liveParsed.CompleteBody)),
            "Live 110CN C39 with 4B OpaqueTrailer must satisfy BodyMatches directly without adding another 4 bytes");

        byte[] compactC39 = liveC39[..84]; // 70 + 14*1 without trailer
        var compactParsed = Client110DungeonPackets.ReadMonsterDeath(compactC39);
        Check.True(compactParsed.OpaqueTrailer.IsEmpty);
        byte[] extendedCompact = new byte[compactParsed.CompleteBody.Length + 4];
        compactParsed.CompleteBody.CopyTo(extendedCompact);
        Check.True(LocalDungeonCombatRules.BodyMatches(new LocalDungeonDeathCommand(compactParsed.ActorKey, compactParsed.ReportedOwnerKey, extendedCompact.ToImmutableArray())),
            "Compact 110CN C39 without trailer must satisfy BodyMatches after +4 zero extension");

        // 2) C332 (SKILL_COMMAND_ALL_DEFAULT) & C863 (SEQUENTIAL_DUNGEON_INFO) codec + handlers
        Check.Equal(0, Client110PacketCodec.TrimKnownC2SPadding(1, Client110SkillsMailPackets.ManualCommandAllDefaultOpcode, new byte[4]).Length);
        Check.Equal(4, Client110PacketCodec.TrimKnownC2SPadding(1, Client110SkillsMailPackets.ManualCommandAllDefaultOpcode, [1, 0, 0, 0]).Length);
        Check.Throws<ProtocolException>(() => Client110SkillsMailPackets.ReadManualCommandAllDefault([1]));
        Check.Equal(4, Client110PacketCodec.TrimKnownC2SPadding(1, 863, new byte[16]).Length);
        Check.True(Client110BridgeModule.ObservedNoReplyOpcodes.Contains((ushort)863), "C863 must be registered in ObservedNoReplyOpcodes");

        // Verify C332 clears custom SkillCommands via LocalSkillCommandSaveCommand([]) and emits 1B [1] ACK332
        Guid s332 = Guid.NewGuid();
        var (acc332, assets332) = MakeTownAccountAndAssets(s332, "cloud:c332", 45, "CmdTester", "Adv", []);
        var customCmds = ImmutableDictionary<ushort, ImmutableArray<byte>>.Empty.Add(1, [1, 2, 10]);
        var accWithCmds = acc332 with
        {
            Selected = acc332.Selected! with
            {
                Gameplay = acc332.Selected.Gameplay with { SkillCommands = customCmds }
            }
        };
        LocalSkillCommandSaveCommand? capturedReset = null;
        await using var session332 = new GameSession(8, new InlineExecutor(cmd =>
        {
            if (cmd is LocalSkillCommandSaveCommand save)
            {
                capturedReset = save;
                var nextProfile = LocalSkillCommands.Save(accWithCmds.Selected!.Gameplay, save.Entries);
                var nextAcc = accWithCmds with { Selected = accWithCmds.Selected with { Gameplay = nextProfile } };
                return new CommandEffect("LocalSkills", new LocalGameplayOutcome(LocalGameplayStatus.SkillCommandsSaved, nextAcc, assets332));
            }
            return new CommandEffect("Stub");
        }));
        var replies332 = new List<WirePacket>();
        var ctx332 = new RouteContext(session332, (raw, _) =>
        {
            replies332.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var c332Handler = Client110AssetsSkillsModule.CommandRoutes()
            .Single(r => r.Key.Opcode == Client110SkillsMailPackets.ManualCommandAllDefaultOpcode).Value;
        var c332Res = await c332Handler.HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110SkillsMailPackets.ManualCommandAllDefaultOpcode, 7, false, [], []),
            ctx332, CancellationToken.None);
        Check.Equal("Client110SkillCommandResetSkillCommandsSaved", c332Res.Outcome);
        Check.True(capturedReset is not null && capturedReset.Entries.IsEmpty, "C332 must submit empty LocalSkillCommandSaveCommand");
        var ack332 = replies332.Single();
        Check.Equal((byte)1, ack332.Class);
        Check.Equal(Client110SkillsMailPackets.ManualCommandAllDefaultOpcode, ack332.Opcode);
        Check.Equal("01", Convert.ToHexString(ack332.Body));

        // 3) op=19 110CN cargo move with DestinationTemplate=0 when source same-slot is occupied AND cargo target slot is occupied
        Guid s19 = Guid.NewGuid();
        string hash19 = new('F', 64);
        var equipTplA = new LocalItemTemplate(100353838u, LocalItemKind.Equipment, 9, 64, 14, 1, 1, 100, ushort.MaxValue, hash19);
        var matTplB = new LocalItemTemplate(490711291u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 9999, 0, 1, ushort.MaxValue, hash19);
        var matTplC = new LocalItemTemplate(490711292u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 9999, 0, 1, ushort.MaxValue, hash19);
        var bagItemA = new LocalItemAsset(Guid.NewGuid(), equipTplA, 1, 0, 12, new(1, 0), new byte[119].ToImmutableArray(), []);
        var bagItemC = new LocalItemAsset(Guid.NewGuid(), matTplC, 5, 0, 127, new(1, 0), new byte[119].ToImmutableArray(), []);
        var cargoItemB = new LocalItemAsset(Guid.NewGuid(), matTplB, 42, 2, 127, new(1, 0), new byte[119].ToImmutableArray(), []);
        var (acc19, assets19Base) = MakeTownAccountAndAssets(s19, "cloud:c19", 81, "CargoTester", "Adv", [bagItemA, bagItemC, cargoItemB]);
        var assets19 = assets19Base with { PersonalCargoCapacity = 160 };
        var moveReq = new LocalAssetMove(1, 0, 12, equipTplA.TemplateId, 1, 2, 127, 0, 0, uint.MaxValue, 0, 0);
        var planned19 = LocalAssetsRules.PlanContainerMove(acc19, assets19, moveReq);
        Check.True(LocalAssetsRules.ConservesMoveQuantities(acc19, assets19, planned19.Next), "Cargo move must conserve quantities");
        Check.True(planned19.Next.Items.Any(i => i.InstanceId == cargoItemB.InstanceId && i.Location == 2 && i.Slot == 127 && i.Count == 42),
            "Existing cargo slot 127 item must remain untouched");
        Check.True(planned19.Next.Items.Any(i => i.InstanceId == bagItemA.InstanceId && i.Location == 2 && i.Slot != 127),
            "Moved item must land in a real free cargo slot");

        // 4) op=33 CommittedBossClearRoom allows boss-cleared room where remaining normal mobs were cleared without individual death receipts
        Guid s33 = Guid.NewGuid();
        Guid runId33 = Guid.NewGuid();
        string hash33 = new('C', 64);
        var bossMob = new LocalDungeonMonster(107002763u, 90, 3, true);
        var trashMob = new LocalDungeonMonster(107002764u, 90, 0, true);
        var bossRoom = new LocalDungeonRoom(4, 1, 59648u, [bossMob, trashMob], 0);
        var dgnDef33 = new LocalDungeonDefinition(291100308u, 90, 6, 4, 1, bossRoom) { ResourceHash = hash33 };
        var (acc33, assets33Base) = MakeTownAccountAndAssets(s33, "cloud:c33", 95, "BossClearTester", "Adv", []);
        var run33 = new LocalDungeonState(s33, 1, 95, LocalDungeonPhase.Ready, 49, [291100308u], dgnDef33, 1)
        {
            RunId = runId33,
            ActorFirst = 1059,
            Room = bossRoom,
            DungeonCleared = true,
            DeadActors = ImmutableHashSet.Create((ushort)1059),
            ClearedRooms = ImmutableHashSet.Create((bossRoom.X, bossRoom.Y)),
            InitializedRooms = ImmutableHashSet.Create((bossRoom.X, bossRoom.Y)),
            RewardLevel = 90,
            MonsterExperienceTotals = [0, 0, 0, 0]
        };
        byte[] scriptedBody = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(scriptedBody.AsSpan(0, 4), 1059u);
        BinaryPrimitives.WriteUInt16LittleEndian(scriptedBody.AsSpan(4, 2), ushort.MaxValue);
        scriptedBody[68] = 7;
        var bossReport = new LocalDungeonDeathCommand(1059, ushort.MaxValue, scriptedBody.ToImmutableArray());
        string deathKey33 = LocalDungeonCombatRules.DeathKey(run33, bossRoom, 1059);
        string expHash33 = new('D', 64);
        string input33 = LocalDungeonCombatRules.Input(acc33, run33, bossRoom, 1059, bossMob, bossReport, expHash33, 0, unattributedDeath: true);
        string result33 = System.Text.Json.JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(1059, 0, true, true, [59648u], 1000, [0, 0, 0, 0]));
        var assets33 = assets33Base with
        {
            Revision = 2,
            Receipts = ImmutableDictionary<string, LocalRewardReceipt>.Empty
                .Add(deathKey33, new LocalRewardReceipt(deathKey33, input33, result33, 2))
        };
        Check.True(LocalQuestsRules.RequireCommittedRoomClear(acc33, acc33.Selected!, assets33, run33, bossRoom),
            "Boss room with committed Boss RoomCleared+DungeonCleared receipt must satisfy RequireCommittedRoomClear even when trash mobs lack receipts");
        // Without DungeonCleared, missing trash mob receipt must still throw.
        Check.Throws<InvalidDataException>(() =>
            LocalQuestsRules.RequireCommittedRoomClear(acc33, acc33.Selected!, assets33, run33 with { DungeonCleared = false }, bossRoom));

        // 5) Real 110CN PVF verification: op=18 multi-cost equipment (109000471 / 24179) & 100000194 awakening SharedAwakeningLayer
        const string pvf110 = @"C:\Games\110CN\110CN\Script.pvf";
        const string profile110 = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvf110) && File.Exists(profile110))
        {
            using var provider110 = new PvfResourceProvider(pvf110, profile110, budgetPolicy: ResourceBudgetPolicy.Client110);
            var commerce110 = new LocalCommerceCatalog(provider110);
            Check.True(commerce110.AllowsClient110EquipmentMaterial(109000471u, 3037u, 2u), "月影霜岚 (109000471) 3037x2 must be allowed");
            Check.True(commerce110.AllowsClient110EquipmentMaterial(24179u, 3037u, 1u), "黑色双子戒指 (24179) multi-block 3037x1 must be allowed");
            Check.True(!commerce110.AllowsClient110EquipmentMaterial(109000471u, 3037u, 3u), "Undeclared count 3037x3 must be rejected");

            var qcat110 = new LocalQuestCatalog(provider110);
            qcat110.Prepare();
            var dcat110 = new LocalDungeonCatalog(provider110, qcat110);
            var dgn194 = dcat110.PreparedDefinitions().First(d => d.Id == 100000194u);
            var room194 = dgn194.Rooms.Single(r => r.MapId == 100000355u);
            Check.True(LocalDungeonScriptTerminal.SharedAwakeningLayer(dgn194, room194),
                "100000194 room 100000355 must retain SharedAwakeningLayer=true");
            Check.True(room194.ExtraCinematicLayers.IsEmpty,
                "100000194 room 100000355 must not duplicate 100000442 into ExtraCinematicLayers");
            Check.True(LocalDungeonCombatRules.RoomMaps(room194).SequenceEqual([100000355u, 100000442u]),
                "100000194 room 100000355 RoomMaps must stay [100000355, 100000442]");
        }
    }

    private sealed class InlineExecutor(Func<SessionCommand, CommandEffect> fn) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => ValueTask.FromResult(fn(command));
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) MakeTownAccountAndAssets(
        Guid sessionId, string accountName, ushort charId, string charName, string adventureName, IReadOnlyList<LocalItemAsset> items)
    {
        string hash = new('E', 64);
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261204, 10000, 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(1, 1, 0)],
            Progression: progression,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var character = new LocalCharacter(
            Id: charId, StorageSlot: 0, Name: charName, Job: 0, Level: 110,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: 38, Area: 1, X: 561, Y: 234, Direction: 0, State: 0,
            StoredResourceHash: hash)
        {
            Gameplay = profile,
            Worn = items.Where(i => i.Location == 3).OrderBy(i => i.Slot).ToImmutableArray()
        };
        var account = new LocalAccountSnapshot(accountName, sessionId, 1, LocalEntryPhase.TownReady, [character], character)
        {
            Adventure = new LocalAdventureState { Name = adventureName }
        };
        var assets = new LocalAssetsSnapshot(sessionId, 1, character.Id, character.Revision, []) { Items = items.ToImmutableArray(), Gold = 10000 };
        return (account, assets);
    }

    private sealed record SeedStateCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : SessionCommand;
    private sealed record SeedStateOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }
    private sealed class SeedStateExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedStateCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedStateOutcome([seed.Account, seed.Assets])));
            return ValueTask.FromResult(new CommandEffect("Stub"));
        }
    }
    private sealed class StubSkillCatalog : ILocalSkillCatalog
    {
        public ImmutableArray<LocalLearnedSkill> Initial(byte job) => [new LocalLearnedSkill(1, 1, 0)];
        public bool SupportsBranch(byte job, byte growType) => true;
        public LocalSkillDefinition? Get(byte job, ushort skillId) => null;
        public ImmutableArray<LocalSkillDefinition> All(byte job) => [];
        public ImmutableArray<LocalComboGroup> ComboPreset(byte job) => [];
    }
    private sealed class StubProgressionCatalog : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => 110;
        public long ThresholdForNext(byte level) => 1000;
        public ushort SkillPointsAtLevel(byte level) => 50;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }

    private sealed class StubQuestCatalog(IReadOnlyList<LocalQuestDefinition> list) : ILocalQuestCatalog
    {
        private readonly Dictionary<ushort, LocalQuestDefinition> _map = list.ToDictionary(q => q.Id);
        public LocalQuestDefinition? Get(ushort id) => _map.GetValueOrDefault(id);
        public ImmutableArray<LocalQuestDefinition> All { get; } = list.ToImmutableArray();
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }

    private sealed class StubPreparedAssetsWrite(LocalAccountSnapshot account, LocalAssetsSnapshot assets) : IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount { get; } = account;
        public LocalAssetsSnapshot ProposedAssets { get; } = assets;
        public void Commit() { }
        public void Dispose() { }
    }

    private sealed class StubExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => ValueTask.FromResult(new CommandEffect("Stub"));
    }
}
