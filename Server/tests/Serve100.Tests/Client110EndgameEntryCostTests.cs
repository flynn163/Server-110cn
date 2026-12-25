using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// 110CN 方案 A 终局副本门票/疲劳实装与赛丽亚商店 1 金币无限 156 疲劳药全链路回归测试：
/// 1. 巴卡尔攻坚战：缺「不灭之火花意志(10337790)」拦截开团、有票开团扣 1 个并推 188B N13、炸团/放弃自动返还、通关不返还；
/// 2. 均衡仲裁者(100003305)与风暴逆鳞普通(100003295)：36 雾核 / 30 金绿柱石扣除、入场券优先消耗、不足报错文案、再挑战校验；
/// 3. 军团本(30 PL)与七大高级地下城(30/60 PL、可交易白海票 10347350 免疲劳、旧高阶强化券优先、0 PL 拦截、DeliveryKey 幂等)；
/// 4. 110CN 候选 Script.pvf 赛丽亚商店(NPC 2 Shop 15) 1 金币售卖无限 156 疲劳药(490000031)与巴卡尔商店(100000692)实测校验。
/// </summary>
public static partial class Client110EndgameEntryCostTests
{
    private static readonly string SampleHash = new('E', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN advanced countdown duplicate start preserves one debit in five dungeons", DuplicateAdvancedStart);
        yield return ("110CN advanced party start rolls back all members, retries and blocks concurrent starts", SharedAdvancedStart);
        yield return ("110CN advanced party canceled admission publishes no debits and releases the attempt", CanceledAdvancedStart);
        yield return ("110CN Solidaris party uses the shared weekly bucket with one free-fatigue ticket", () => CheckAdvancedParty(false, 2131));
        yield return ("110CN GaeBolg party rolls back all fatigue charges on failed admission",
            () => CheckAdvancedParty(false, Client110AdvancedDungeonPackets.GaeBolgStartOpcode));
        yield return ("110CN Legion party rolls back all fatigue charges on failed admission", () => CheckAdvancedParty(false, 2042));
        yield return ("110CN B94 dungeon White Ocean closed slot cannot waive fatigue",
            () => TicketSourceAdmission(TicketSourceCase.Closed));
        yield return ("110CN B94 dungeon White Ocean preserves an opaque ticket and spends a valid one",
            () => TicketSourceAdmission(TicketSourceCase.Fallback));
        yield return ("110CN B94 dungeon unusable mandatory entry ticket preserves inventory and fatigue",
            () => TicketSourceAdmission(TicketSourceCase.Mandatory));
        yield return ("110CN B94 dungeon White Ocean traded quick slot ticket still waives fatigue once",
            () => TicketSourceAdmission(TicketSourceCase.Traded));
        yield return ("110CN B94 dungeon White Ocean optional ticket remains optional with fatigue",
            () => TicketSourceAdmission(TicketSourceCase.NoTicket));
        yield return ("110CN B74 dungeon queued admission notices retire on same-character reselection",
            () => AdmissionNotices(NoticeCase.Queued));
        yield return ("110CN B74 dungeon admission notices skip a later login before the first write",
            () => AdmissionNotices(NoticeCase.Relogin));
        yield return ("110CN B74 dungeon guarded admission write retires while waiting on the queue",
            () => AdmissionNotices(NoticeCase.Waiting));
        yield return ("110CN B74 dungeon direct admission notices stop between bag and fatigue after switching",
            () => AdmissionNotices(NoticeCase.Switched));
        yield return ("110CN B74 dungeon admission notices keep bag then fatigue for the charged selection",
            () => AdmissionNotices(NoticeCase.Current));
        yield return ("110CN B47 dungeon material entry and zero-fatigue retry share effective pass deadlines",
            () => WithAdmissionExpiryPolicy(MaterialAdmissionExpiry));
        yield return ("110CN B47 dungeon Wisdom retries respect the supplied time and relative expiry policy",
            () => WithAdmissionExpiryPolicy(WisdomAdmissionExpiry));
        yield return ("110CN B47 dungeon advanced admission checks and consumes the same free-fatigue ticket",
            () => WithAdmissionExpiryPolicy(AdvancedAdmissionExpiry));
        yield return ("110CN Bakal raid enforces 10337790 entry ticket, deducts on start, refunds on vote abort, and does not refund on clear",
            BakalTicketDeductAndRefundFlow);
        yield return ("110CN Arbitrator (36 mist core) and StormWrath Normal (30 beryl core) enforce materials, free pass priority, and rechallenge rules",
            ArbitratorAndStormWrathMaterialEntryCostFlow);
        yield return ("110CN special guide uses the PVF difficulty routes, fame and entry costs",
            SpecialGuidePvfDifficultyRoutes);
        if (Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is { Length: > 0 } shopPvf &&
            Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") is { Length: > 0 } shopProfile)
            yield return ("110CN Lindsay weapon exchange consumes exactly 400 tokens with zero gold",
                () => LindsayExchange(shopPvf, shopProfile));
        yield return ("110CN special guide publishes configured Storm Castle Adventure fame in the native N2407 row",
            StormCastleAdventureFamePacket);
        yield return ("110CN special guide publishes Storm Wrath weekly bindings and reward status in N2267",
            StormWrathWeeklyGuidePacket);
        yield return ("110CN Legion (30 PL) and Advanced Dungeons (30/60 PL, free-fatigue White Ocean ticket 10347350, optional ticket priority) debit atomically",
            LegionAndAdvancedDungeonAdmissionFlow);
        yield return ("110CN Seria unlimited 156 fatigue potion (490000031) refills any non-full fatigue to 156 while rejecting full fatigue and preserving 100-cap",
            Seria156FatigueRefillsAnyNonFullFatigueInClient110);
        yield return ("110CN Arbitrator and StormWrath Normal prioritize free/expiry/reusable passes, free-fatigue 0 PL rechallenge, and correct mist/beryl material tiers",
            AbyssFreePassPriorityFreeFatigueAndMaterialTiers);
        yield return ("110CN Higher Dungeons match tickets by difficulty, honor free-fatigue tickets at 0 PL fallback, and prioritize expiry/enhanced tickets",
            HigherDungeonDifficultyMatchedTicketsAndZeroFatigueFallback);
        yield return ("110CN Wisdom and Watcher prioritize soonest-expiring passes and event/limited time guide stones over permanent stones",
            WisdomAndWatcherEventStoneAndExpiryPassPriority);
    }

    private enum TicketSourceCase { Closed, Fallback, Mandatory, Traded, NoTicket }

    private static async Task TicketSourceAdmission(TicketSourceCase scenario)
    {
        bool mandatory = scenario == TicketSourceCase.Mandatory;
        bool traded = scenario == TicketSourceCase.Traded;
        uint firstId = mandatory ? 10337790u : 10347350u;
        var ticket = MakeStackable(firstId, 100) with { TradePolicy = traded ? new(1, false, SampleHash) : null };
        var alternative = MakeStackable(10350759, 100);
        var raw = new byte[119];
        if (scenario is TicketSourceCase.Mandatory or TicketSourceCase.Fallback) raw[41] = 1;
        var first = new LocalItemAsset(Guid.NewGuid(), ticket, 1, 0, scenario == TicketSourceCase.Closed ? (ushort)153 : (ushort)3,
            new(0, 0) { TradeState = traded ? new(1, 1, false, SampleHash) : null }, raw.ToImmutableArray(), []);
        var fallback = new LocalItemAsset(Guid.NewGuid(), alternative, 2, 0, 152, new(0, 0), new byte[119].ToImmutableArray(), []);
        var templates = new SimpleItemTemplates();
        templates.Add(ticket);
        templates.Add(alternative);
        var now = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.FromHours(8));
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        var commerce = new LocalCommerceExecutor(store, new Client110BakalRaidTests.DummyCommerceCatalog(),
            templates, new FoundationExecutor(), clock: () => now);
        await using var session = new GameSession(8, new SeededExecutor(commerce));
        ushort fatigue = scenario == TicketSourceCase.Closed || traded ? (ushort)0 : (ushort)156;
        var (account, inventory) = CreateAccountAndAssets(session.Id, 3030, "SoloEntry", fatigue,
            scenario == TicketSourceCase.NoTicket ? [] : scenario == TicketSourceCase.Fallback ? [first, fallback] : [first]);
        var assets = inventory with { BagExpansion = 0 };
        LocalAssetsRules.Validate(assets, account);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedSnapshotCommand(account, assets, null));
        var context = new RouteContext(session, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask);
        var command = new LocalEndgameAdmissionCommand("test:b94:solo", mandatory ? "巴卡尔" : "白云溪谷", 30,
            mandatory ? [firstId] : [], mandatory ? [] : [firstId, alternative.TemplateId], mandatory ? [] : [firstId]);
        ulong? count = Client110EndgameEntryCostHelper.CountTicketInSnapshot(context, firstId, now);
        bool found = Client110EndgameEntryCostHelper.HasAnyTicketInSnapshot(context,
            mandatory ? command.RequiredTicketIds : command.OptionalTicketIds, now, out uint matched);
        bool hasFatigue = Client110EndgameEntryCostHelper.HasFatigueInSnapshot(context, 30,
            command.OptionalTicketIds, command.FreeFatigueTicketIds, now, command.RequiredTicketIds);
        Check.Equal(assets, store.CurrentAssets);

        // Exercise the authoritative write independently of the host's precheck.
        var entered = (LocalCommerceOutcome)(await session.SubmitAsync(command)).Outcome!;
        uint expected = traded ? firstId : scenario == TicketSourceCase.Fallback ? alternative.TemplateId : 0u;
        if (scenario is TicketSourceCase.Closed or TicketSourceCase.Mandatory)
        {
            Check.Equal(LocalCommerceStatus.Rejected, entered.Result);
            Check.Equal((ushort)(mandatory ? 18 : 19), entered.Error);
            Check.Equal(assets, store.CurrentAssets);
            Check.Equal(account, store.Account);
        }
        else
        {
            Check.Equal(LocalCommerceStatus.EndgameAdmitted, entered.Result);
            Check.Equal(expected, entered.ConsumedTicketId);
            Check.Equal((ushort)(traded ? 0 : 30), entered.ChargedFatigue);
            var replay = (LocalCommerceOutcome)(await session.SubmitAsync(command)).Outcome!;
            Check.Equal(LocalCommerceStatus.EndgameAdmitted, replay.Result);
            Check.Equal(2L, store.CurrentAssets.Revision);
            Check.Equal((ushort)(traded ? 0 : 126), store.Account.Selected!.Gameplay.Progression.Fatigue);
            if (scenario == TicketSourceCase.Fallback)
            {
                Check.True(store.CurrentAssets.Items.Contains(first));
                Check.True(store.CurrentAssets.Items.Contains(fallback with { Count = 1 }));
            }
            else Check.True(store.CurrentAssets.Items.IsEmpty);
        }
        Check.Equal(traded ? 1UL : 0UL, count!.Value);
        Check.Equal(expected != 0, found);
        Check.Equal(expected, matched);
        Check.Equal(scenario != TicketSourceCase.Closed, hasFatigue);
    }

    private enum NoticeCase { Queued, Relogin, Waiting, Switched, Current }

    private static async Task AdmissionNotices(NoticeCase scenario)
    {
        await using var session = new GameSession(8, new SeededExecutor(new FoundationExecutor()));
        var (account, assets) = CreateAccountAndAssets(session.Id, 3010, "Charged", 126, []);
        var channel = new LocalChannelState(LocalChannelKind.Town, Ready: true) { SelectionGeneration = 7 };
        await session.SubmitAsync(new SeedSnapshotCommand(account, assets, channel));
        var outcome = new LocalCommerceOutcome(LocalCommerceStatus.EndgameAdmitted, account, assets)
            { ConsumedTicketId = 10350759, ChargedFatigue = 30 };
        var sent = new List<ushort>();
        static ushort Opcode(byte[] raw) => PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient).Opcode;
        async ValueTask Send(byte[] frame, CancellationToken token)
        {
            sent.Add(Opcode(frame));
            if (scenario == NoticeCase.Switched && sent.Count == 1)
            {
                var (other, inventory) = CreateAccountAndAssets(session.Id, 3011, "Other", 156, []);
                await session.SubmitAsync(new SeedSnapshotCommand(other, inventory, channel with { SelectionGeneration = 8 }), token);
            }
        }
        var context = new RouteContext(session, Send, (_, _) => ValueTask.CompletedTask);
        Func<bool>? queued = null;
        if (scenario == NoticeCase.Queued)
            context = context with { TrySendBatch = (frames, guard) =>
            {
                Check.True(frames.Select(Opcode).SequenceEqual(new ushort[] { 13, 36 }));
                queued = guard;
                return true;
            }};
        if (scenario == NoticeCase.Waiting)
            context = context with { SendCompletedAsync = async (frame, guard, token) =>
            {
                Check.True(guard?.Invoke() == true);
                await session.SubmitAsync(new SeedSnapshotCommand(account, assets, channel with { SelectionGeneration = 8 }), token);
                if (!guard!()) throw new LocalPlayerProjectionStaleException();
                await Send(frame, token);
            }};
        var member = new Client110EndgameEntryCostHelper.MemberTarget(context, account.Account, 3010, "Charged",
            scenario == NoticeCase.Queued ? (ushort)0 : (ushort)3);
        if (scenario == NoticeCase.Relogin)
            await session.SubmitAsync(new SeedSnapshotCommand(account with { Epoch = 2 }, assets with { Epoch = 2 }, channel));
        await Client110EndgameEntryCostHelper.SyncAfterAdmissionAsync(member, outcome, default);
        if (scenario == NoticeCase.Queued)
        {
            Check.True(queued?.Invoke() == true);
            await session.SubmitAsync(new SeedSnapshotCommand(account, assets, channel with { SelectionGeneration = 8 }));
            Check.True(!queued!(), "An old admission batch must not reach a later selection of the same character");
        }
        ushort[] expected = scenario switch { NoticeCase.Current => [13, 36], NoticeCase.Switched => [13], _ => [] };
        Check.True(sent.SequenceEqual(expected), "Unexpected admission notice for the current selection");
    }

    private static Task LindsayExchange(string path, string profile)
    {
        using var pvf = new PvfResourceProvider(path, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new LocalCommerceCatalog(pvf);
        catalog.Prepare();
        const uint shop = 100000302, pole = 106010627;
        var (account, empty) = CreateAccountAndAssets(Guid.NewGuid(), 2010, "Lindsay", 156, []);
        var buyer = account.Selected! with { Town = 6, Area = 3, Job = 8 };
        account = account with { Selected = buyer, Characters = [buyer] };
        var offer = catalog.ResolveNpc(buyer, shop, shop, pole);
        Check.Equal(0u, offer.UnitPrice);
        var cost = offer.Purchase!.Payments.Single();
        Check.Equal(10313056u, cost.Template.TemplateId);
        Check.Equal(400u, cost.Count);
        var now = NpcPurchaseTests.Now;
        LocalAssetsSnapshot WithIdentity(LocalAssetsSnapshot snapshot) =>
            LocalItemRules.WithItems(snapshot, [LocalItemRules.All(snapshot).Single() with { InstanceId = Guid.NewGuid() }]);
        LocalAssetsSnapshot Wallet(uint count) => WithIdentity(LocalAssetMutations.PlanChange(account, empty with { Gold = 0 },
            [], [LocalGiftBoxRules.Grant(cost.Template, count, now)], new()));
        var proof = new LocalNpcPurchaseProof(new(1, pole, 0, shop, shop), now, 12345);
        var shortWallet = Wallet(399);
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(account, shortWallet, proof, catalog));
        var result = LocalNpcPurchaseRules.Plan(account, Wallet(400), proof, catalog).Assets;
        Check.Equal(0L, result.Gold);
        Check.Equal(pole, LocalItemRules.All(result).Single().Template.TemplateId);
        var spent = WithIdentity(result);
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Plan(account, spent, proof, catalog));
        return Task.CompletedTask;
    }

    private static Task SpecialGuidePvfDifficultyRoutes()
    {
        string pvfPath = Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
        string profilePath = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") ?? @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
            return Task.CompletedTask;

        using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new LocalDungeonCatalog(pvf, client110StormCastleAdventureFame: 60000);
        var (account, _) = CreateAccountAndAssets(Guid.NewGuid(), 2000, "SpecialGuideTester", fatigue: 156, items: []);
        var character = account.Selected! with { Level = 110 };
        LocalDungeonDefinition? Get(int gate, uint id, byte difficulty) => catalog.GetForCharacter(gate, id, character, 0, [], difficulty);

        (uint Id, uint Fame)[] normal = [(100003295u, 0), (100003296u, 25407), (100003297u, 30998)];
        for (byte difficulty = 0; difficulty < normal.Length; difficulty++)
        {
            var (id, fame) = normal[difficulty];
            var dungeon = Get(340, 100003295u, difficulty) ?? throw new InvalidOperationException($"Missing Storm Wrath Normal difficulty {difficulty}");
            Check.Equal(id, dungeon.Id);
            Check.Equal((byte)110, dungeon.MinimumLevel);
            Check.Equal((uint?)fame, dungeon.Client110FameByDifficulty[difficulty]);
            Check.Equal((ushort)6, dungeon.EntryFatigueCost);
            Check.Equal((ushort)0, dungeon.RoomFatigueCost);
            Check.Equal(10327283u, dungeon.MaterialEntryCost!.MaterialItemId);
            Check.Equal(30u, dungeon.MaterialEntryCost.MaterialCount);
            Check.True(dungeon.UsesOrdinaryMonsterDrops && !dungeon.DisableDrops);
            Check.Equal(dungeon.Id, Get(350, id, difficulty)!.Id);
            if (difficulty != 0)
                Check.True(Get(340, id, 0) is null);
        }
        Check.True(Get(340, 100003295u, 3) is null);
        Check.True(catalog.GetForCharacter(340, 100003295u, character with { Level = 109 }, 0, [], 0) is null);

        (uint Id, uint Fame)[] weekly = [(100003221u, 11914), (100003220u, 25407), (100003294u, 30998)];
        for (byte difficulty = 0; difficulty < weekly.Length; difficulty++)
        {
            var (id, fame) = weekly[difficulty];
            var dungeon = Get(340, 100003221u, difficulty) ?? throw new InvalidOperationException($"Missing Storm Wrath Weekly difficulty {difficulty}");
            Check.Equal(id, dungeon.Id);
            Check.Equal((uint?)fame, dungeon.Client110FameByDifficulty[difficulty]);
            Check.Equal((ushort)30, dungeon.EntryFatigueCost);
            Check.Equal((ushort)0, dungeon.RoomFatigueCost);
            Check.True(dungeon.MaterialEntryCost is null);
        }
        Check.True(Get(340, 100003221u, 3) is null);

        var castle = Get(340, 400002192u, 0) ?? throw new InvalidOperationException("Missing Stormy Castle Normal");
        Check.Equal((uint?)42821, castle.Client110FameByDifficulty[0]);
        Check.Equal((ushort)1, castle.EntryFatigueCost);
        Check.Equal((ushort)1, castle.RoomFatigueCost);
        var castleExpert = Get(340, 400002192u, 1) ?? throw new InvalidOperationException("Missing Stormy Castle Expert");
        Check.Equal(400002193u, castleExpert.Id);
        Check.Equal((ushort)1, castleExpert.RoomFatigueCost);
        Check.Equal((uint?)60000, castleExpert.Client110FameByDifficulty[1]);
        Check.True(Get(340, 400002192u, 2) is null);

        var arbitrator = Get(350, 100003305u, 0) ?? throw new InvalidOperationException("Missing Mediator of Balance");
        Check.Equal((uint?)40047, arbitrator.Client110FameByDifficulty[0]);
        Check.Equal((uint?)40047, Get(350, 100003305u, 1)!.Client110FameByDifficulty[1]);
        Check.Equal((ushort)6, arbitrator.EntryFatigueCost);
        Check.Equal(36u, arbitrator.MaterialEntryCost!.MaterialCount);
        Check.True(Get(350, 100003305u, 2) is null);
        return Task.CompletedTask;
    }

    private static Task StormCastleAdventureFamePacket()
    {
        const uint fame = 60000;
        byte[] body = Client110DungeonPackets.StormCastleAdventureFame(fame);
        Check.Equal(32, body.Length);
        uint[] expected = [1, 400002193u, uint.MaxValue, fame, uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue];
        for (int i = 0; i < expected.Length; i++)
            Check.Equal(expected[i], System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(i * 4)));
        return Task.CompletedTask;
    }

    private static Task StormWrathWeeklyGuidePacket()
    {
        byte[] body = Client110DungeonPackets.StormWrathWeeklyInfo(
            [(123, "AB"u8.ToArray(), false), (124, "CD"u8.ToArray(), true)]);
        Check.True(body.SequenceEqual(Convert.FromHexString(
            "0200" + "017B0000000200000041420100" + "017C0000000200000043440101")));
        Check.True(Client110DungeonPackets.StormWrathWeeklyInfo([]).SequenceEqual(new byte[2]));
        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 1: 巴卡尔攻坚战门票扣除与炸团/放弃返还
    // -------------------------------------------------------------------------
    private static async Task BakalTicketDeductAndRefundFlow()
    {
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        var templates = new SimpleItemTemplates();
        var bakalTicketTpl = MakeStackable(10337790u, 100);
        templates.Add(bakalTicketTpl);

        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates());
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new Client110BakalRaidTests.DummyCommerceCatalog(), templates, chain,
            clock: () => new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        chain = new LocalMailboxPresentationExecutor(chain);
        chain = new SeededExecutor(chain);

        await using var session = new GameSession(64, chain);
        var (account, assets) = CreateAccountAndAssets(session.Id, 1001, "BakalTester", fatigue: 156, items: []);
        store.Seed(account, assets);

        var channel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true,
            Position: new LocalTownPoint(Client110BakalRaidPackets.TownId, Client110BakalRaidPackets.WaitingAreaId, 562, 234, 0))
        {
            SpecialChannelId = Client110BakalRaidPackets.ChannelId,
            RelaxedClient110Admission = true
        };
        await session.SubmitAsync(new SeedSnapshotCommand(account, assets, channel), default);

        var options = new Client110BakalRaidOptions(
            StrictGates: false,
            ItemTemplates: templates,
            EnableInvaderWaveTimer: false,
            EnableAuctionTimer: false,
            StartCountdownSeconds: 0,
            EntryTicketItemId: 10337790u,
            EnforceEntryTicket: true);
        var coordinator = new Client110BakalRaidModule.Client110BakalRaidCoordinator(options);

        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(session,
            (frame, _) =>
            {
                sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask) { ChannelId = Client110BakalRaidPackets.ChannelId, Client110Bridge = true };

        // 1. 建团并分入红队 1
        var createRes = await coordinator.HandleCreateAsync(
            Packet(Client110BakalRaidPackets.CreateOpcode, 1, BuildBakalCreateBody("TicketTest")),
            MakeCtx(), default);
        Check.Equal("Client110BakalRaidCreated", createRes.Outcome);
        var assignRes = await coordinator.HandleManagerAsync(
            Packet(Client110BakalRaidPackets.ManagerOpcode, 2, BuildBakalAssignBody(1001, 1)),
            MakeCtx(), default);
        Check.Equal("Client110BakalManagerUpdated", assignRes.Outcome);

        // 2. 无门票开团 -> 必须被拒绝，并提示「不灭之火花意志」
        sent.Clear();
        var rejectRes = await coordinator.HandleStartAsync(
            Packet(Client110BakalRaidPackets.StartOpcode, 3, []),
            MakeCtx(), default);
        Check.Equal("Client110BakalStartRejected", rejectRes.Outcome);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == LocalServerNoticePackets.Opcode
            && System.Text.Encoding.GetEncoding(936).GetString(p.Body).Contains("不灭之火花意志", StringComparison.Ordinal)),
            "Missing ticket announcement must mention 不灭之火花意志");

        // 3. 发 2 个不灭之火花意志到背包，再开团 -> 必须成功并扣掉 1 个剩 1 个，推送 188B N13
        var seededWithTickets = LocalAssetMutations.PlanChange(
            session.Snapshot.Get<LocalAccountSnapshot>()!,
            session.Snapshot.Get<LocalAssetsSnapshot>()!,
            [], [new LocalAssetGrant(bakalTicketTpl, 2, new(0, 0))], new());
        seededWithTickets = MaterializeSeedItems(seededWithTickets);
        store.Seed(session.Snapshot.Get<LocalAccountSnapshot>()!, seededWithTickets);
        await session.SubmitAsync(new SeedSnapshotCommand(session.Snapshot.Get<LocalAccountSnapshot>()!, seededWithTickets, channel), default);

        sent.Clear();
        var startRes = await coordinator.HandleStartAsync(
            Packet(Client110BakalRaidPackets.StartOpcode, 4, []),
            MakeCtx(), default);
        Check.Equal("Client110BakalRaidStarted", startRes.Outcome);
        uint countAfterStart = CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, 10337790u);
        Check.Equal(1u, countAfterStart);
        Check.True(sent.Any(p => p.Class == 0 && p.Opcode == 13), "Bag N13 must be pushed after Bakal ticket debit");

        // 4. 发起放弃投票（单人直接通过 -> 炸团），自动返还 1 个不灭之火花意志，背包恢复到 2 个
        sent.Clear();
        byte[] voteBody = new byte[13 + 5];
        voteBody[13] = 0; // open vote
        var voteRes = await coordinator.HandleVoteAsync(
            Packet(Client110BakalRaidPackets.VoteRequestOrCastOpcode, 5, voteBody),
            MakeCtx(), default);
        Check.Equal("Client110BakalVoteProcessed", voteRes.Outcome);
        uint countAfterAbort = CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, 10337790u);
        Check.Equal(2u, countAfterAbort);
    }

    // -------------------------------------------------------------------------
    // Case 2: 均衡仲裁者（36 雾核/票）与风暴逆鳞普通（30 金绿柱石/票）
    // -------------------------------------------------------------------------
    private static Task ArbitratorAndStormWrathMaterialEntryCostFlow()
    {
        var now = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        var mistCore = MakeStackable(10345004u, 1000);
        var arbPass = MakeStackable(10348515u, 100);
        var berylCore = MakeStackable(10327283u, 1000);
        var stormPass = MakeStackable(10348513u, 100);

        var arbCost = new LocalMaterialEntryCost(10345004u, 36u, "雾核", "均衡仲裁者", [10348515u, 10349313u]);
        var stormCost = new LocalMaterialEntryCost(10327283u, 30u, "金绿柱石", "风暴逆鳞（普通）", [10348513u, 10348584u]);

        var (account, emptyAssets) = CreateAccountAndAssets(Guid.NewGuid(), 2001, "AbyssTester", fatigue: 156, items: []);

        // 均衡仲裁者：35 雾核不足 -> false，文案包含「雾核」
        var assets35Mist = LocalAssetMutations.PlanChange(account, emptyAssets, [], [new(mistCore, 35, new(0, 0))], new());
        Check.True(!arbCost.TryPlanDebits(assets35Mist, now, out _));
        Check.True(arbCost.ShortageMessage().Contains("36个雾核", StringComparison.Ordinal));

        // 36 雾核 -> 精准扣 36
        var assets36Mist = LocalAssetMutations.PlanChange(account, emptyAssets, [], [new(mistCore, 36, new(0, 0))], new());
        Check.True(arbCost.TryPlanDebits(assets36Mist, now, out var mistDebits));
        Check.Equal(36u, (uint)mistDebits.Sum(d => (long)d.Count));

        // 同时拥有入场券 10348515 与 36 雾核 -> 优先扣 1 张入场券、不动雾核
        var assetsPassAndMist = LocalAssetMutations.PlanChange(account, assets36Mist, [], [new(arbPass, 2, new(0, 0))], new());
        Check.True(arbCost.TryPlanDebits(assetsPassAndMist, now, out var passDebits));
        Check.Equal(1, passDebits.Length);
        Check.Equal(10348515u, passDebits[0].Expected!.Template.TemplateId);
        Check.Equal(1u, passDebits[0].Count);

        // 再挑战校验：35 雾核返回 EntryCostUnavailable，36 雾核返回 Allowed，0 疲劳返回 FatigueUnavailable
        var dummyRoom = new LocalDungeonRoom(0, 0, 1, []);
        var arbDef = new LocalDungeonDefinition(LocalDungeonCombatRules.ArbitratorDungeonId, 1, 1, 1, 1, dummyRoom) { MaterialEntryCost = arbCost };
        Check.Equal(LocalDungeonRechallengeStatus.EntryCostUnavailable,
            LocalDungeonSettlementRules.Rechallenge(account.Selected!, assets35Mist, arbDef, now));
        Check.Equal(LocalDungeonRechallengeStatus.Allowed,
            LocalDungeonSettlementRules.Rechallenge(account.Selected!, assets36Mist, arbDef, now));
        var zeroPlChar = account.Selected! with
        {
            Gameplay = account.Selected.Gameplay with { Progression = account.Selected.Gameplay.Progression with { Fatigue = 0 } }
        };
        Check.Equal(LocalDungeonRechallengeStatus.FatigueUnavailable,
            LocalDungeonSettlementRules.Rechallenge(zeroPlChar, assets36Mist, arbDef, now));

        // 风暴逆鳞普通：29 金绿柱石不足，30 金绿柱石通过，有入场券 10348513 优先扣券
        var assets29Beryl = LocalAssetMutations.PlanChange(account, emptyAssets, [], [new(berylCore, 29, new(0, 0))], new());
        var assets30Beryl = LocalAssetMutations.PlanChange(account, emptyAssets, [], [new(berylCore, 30, new(0, 0))], new());
        var assetsStormPass = LocalAssetMutations.PlanChange(account, assets30Beryl, [], [new(stormPass, 1, new(0, 0))], new());
        Check.True(!stormCost.TryPlanDebits(assets29Beryl, now, out _));
        Check.True(stormCost.ShortageMessage().Contains("30个金绿柱石", StringComparison.Ordinal));
        Check.True(stormCost.TryPlanDebits(assets30Beryl, now, out var berylDebits));
        Check.Equal(30u, (uint)berylDebits.Sum(d => (long)d.Count));
        Check.True(stormCost.TryPlanDebits(assetsStormPass, now, out var stormPassDebits));
        Check.Equal(10348513u, stormPassDebits[0].Expected!.Template.TemplateId);

        var stormDef = new LocalDungeonDefinition(100003295u, 1, 1, 1, 1, dummyRoom) { MaterialEntryCost = stormCost };
        Check.Equal(LocalDungeonRechallengeStatus.EntryCostUnavailable,
            LocalDungeonSettlementRules.Rechallenge(account.Selected!, assets29Beryl, stormDef, now));
        Check.Equal(LocalDungeonRechallengeStatus.Allowed,
            LocalDungeonSettlementRules.Rechallenge(account.Selected!, assets30Beryl, stormDef, now));

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 3: 军团本(30 PL) & 七大高级地下城(30/60 PL, 白海免疲劳票, 强票优先, 幂等)
    // -------------------------------------------------------------------------
    private static async Task LegionAndAdvancedDungeonAdmissionFlow()
    {
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        var templates = new SimpleItemTemplates();
        var whiteFreeTicket = MakeStackable(10347350u, 100);
        var whiteBoundTicket = MakeStackable(10350759u, 100);
        var dcodUpgradeTicket = MakeStackable(10345569u, 100);
        var dcodNormalTicket = MakeStackable(10325893u, 100);
        templates.Add(whiteFreeTicket);
        templates.Add(whiteBoundTicket);
        templates.Add(dcodUpgradeTicket);
        templates.Add(dcodNormalTicket);

        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates());
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new Client110BakalRaidTests.DummyCommerceCatalog(), templates, chain,
            clock: () => new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        chain = new SeededExecutor(chain);

        await using var session = new GameSession(64, chain);
        var (account, baseAssets) = CreateAccountAndAssets(session.Id, 3001, "EndgameTester", fatigue: 156, items: []);
        var seededAssets = LocalAssetMutations.PlanChange(account, baseAssets, [],
        [
            new(whiteFreeTicket, 1, new(0, 0)),
            new(whiteBoundTicket, 1, new(0, 0)),
            new(dcodUpgradeTicket, 1, new(0, 0)),
            new(dcodNormalTicket, 1, new(0, 0))
        ], new());
        seededAssets = MaterializeSeedItems(seededAssets);
        store.Seed(account, seededAssets);
        await session.SubmitAsync(new SeedSnapshotCommand(account, seededAssets, null), default);

        var sent = new List<WirePacket>();
        RouteContext MakeCtx() => new(session,
            (frame, _) =>
            {
                sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask) { ChannelId = Client110BakalRaidPackets.ChannelId, Client110Bridge = true };

        var now = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

        // 1. 白云溪谷持有可交易白海票 10347350 -> 扣 1 张 10347350，且免疲劳（疲劳保持 156）
        var wcv1 = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
            [new(MakeCtx(), account.Account, 3001, "EndgameTester", 1)],
            "adv:wcv:run1", "白云溪谷", 30, default,
            Client110EndgameEntryCostHelper.WhiteOceanOptionalTickets,
            Client110EndgameEntryCostHelper.WhiteOceanFreeFatigueTickets,
            null, now, default);
        Check.True(wcv1.Success);
        Check.Equal(156, (int)session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(0u, CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, 10347350u));
        Check.Equal(1u, CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, 10350759u));

        // 2. 再进一次索利达里斯 -> 扣账绑白海票 10350759 + 扣 30 PL (156 -> 126)
        var sol2 = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
            [new(MakeCtx(), account.Account, 3001, "EndgameTester", 2)],
            "adv:solidaris:run2", "索利达里斯", 30, default,
            Client110EndgameEntryCostHelper.WhiteOceanOptionalTickets,
            Client110EndgameEntryCostHelper.WhiteOceanFreeFatigueTickets,
            null, now, default);
        Check.True(sol2.Success);
        Check.Equal(126, (int)session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(0u, CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, 10350759u));

        // 3. 毁坏的寂静城同时有强化券 10345569 与普通券 10325893 -> 优先扣强化券 + 扣 30 PL (126 -> 96)
        var dcod3 = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
            [new(MakeCtx(), account.Account, 3001, "EndgameTester", 3)],
            "adv:dcod:run3", "毁坏的寂静城", 30, default,
            Client110EndgameEntryCostHelper.DcodOptionalTickets, default, null, now, default);
        Check.True(dcod3.Success);
        Check.Equal(96, (int)session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(0u, CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, 10345569u));
        Check.Equal(1u, CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, 10325893u));

        // 4. 幂等校验：复用 adv:dcod:run3 绝不再扣疲劳和普通券
        var dcod3Replay = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
            [new(MakeCtx(), account.Account, 3001, "EndgameTester", 4)],
            "adv:dcod:run3", "毁坏的寂静城", 30, default,
            Client110EndgameEntryCostHelper.DcodOptionalTickets, default, null, now, default);
        Check.True(dcod3Replay.Success);
        Check.Equal(96, (int)session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(1u, CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, 10325893u));

        // 5. 贵族机要（无票，扣 60 PL: 96 -> 36）+ 军团本（扣 30 PL: 36 -> 6）+ 盖波加（剩 6 PL 扣到 0）
        var nob4 = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
            [new(MakeCtx(), account.Account, 3001, "EndgameTester", 5)],
            "adv:noblesse:run4", "贵族机要", 60, default,
            Client110EndgameEntryCostHelper.NoblesseOptionalTickets, default, null, now, default);
        Check.True(nob4.Success);
        Check.Equal(36, (int)session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);

        var legion5 = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
            [new(MakeCtx(), account.Account, 3001, "EndgameTester", 6)],
            "legion:ispins:run5", "失落之地：伊斯大陆", 30, default, default, default, null, now, default);
        Check.True(legion5.Success);
        Check.Equal(6, (int)session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);

        var gb6 = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
            [new(MakeCtx(), account.Account, 3001, "EndgameTester", 7)],
            "adv:gaebolg:run6", "代号：盖波加", 30, default, default, default, null, now, default);
        Check.True(gb6.Success);
        Check.Equal(0, (int)session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);

        // 6. 疲劳归 0 后再进军团本 -> 必须拒绝并提示可在赛丽亚商店购买抗疲劳秘药
        var legion7 = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
            [new(MakeCtx(), account.Account, 3001, "EndgameTester", 8)],
            "legion:ispins:run7", "失落之地：伊斯大陆", 30, default, default, default, null, now, default);
        Check.True(!legion7.Success);
        Check.True(legion7.FailureAnnouncement is not null && legion7.FailureAnnouncement.Contains("赛丽亚商店", StringComparison.Ordinal));
    }

    public static IEnumerable<(string, Func<Task>)> CandidateCases()
    {
        if (Environment.GetEnvironmentVariable("DNF110_SERIA_FATIGUE_CANDIDATE") is { Length: > 0 } candidate)
            yield return ("110CN candidate Seria 156 potion buys for one gold and restores fatigue twice", () => SeriaFatiguePurchaseAndUse(candidate));
    }

    private static Task Seria156FatigueRefillsAnyNonFullFatigueInClient110()
    {
        var now = new DateTimeOffset(2026, 12, 5, 15, 30, 0, TimeSpan.Zero);
        long nowMs = now.ToUnixTimeMilliseconds();
        var towns = new SeriaFatigueTestTowns();
        var seriaTpl = new LocalItemTemplate(490000031u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash);
        var seriaDef = new LocalFatigueItemDefinition(seriaTpl, 156, 110, 0, null, ["village", "seria room"]) { DailyLimit = 0 };
        var smallTpl = new LocalItemTemplate(490000099u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash);
        var smallDef = new LocalFatigueItemDefinition(smallTpl, 30, 110, 0, null, ["village", "seria room"]) { DailyLimit = 0 };

        (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) MakeState(ushort fatigue, LocalItemTemplate tpl)
        {
            var item = new LocalItemAsset(Guid.NewGuid(), tpl, 5, 0, 65, new(0, 0), ImmutableArray.Create(new byte[119]), []);
            var (acc, assets) = CreateAccountAndAssets(Guid.NewGuid(), 2026, "SeriaFatigueHero", fatigue: fatigue, items: [item]);
            var ch = acc.Selected! with
            {
                Town = 1,
                Area = 0,
                X = 100,
                Y = 200,
                Gameplay = acc.Selected.Gameplay with
                {
                    Progression = acc.Selected.Gameplay.Progression with
                    {
                        Fatigue = fatigue,
                        FatigueDay = LocalProgressionRules.DayKey(now)
                    }
                }
            };
            return (acc with { Selected = ch, Characters = [ch] }, assets);
        }

        bool savedFlag = LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            // 1) 110CN 运行时：0 / 80 / 155 疲劳均可吃 490000031 直接补满至 156；156 满疲劳仍拒绝
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            foreach (ushort startFatigue in new ushort[] { 0, 80, 155 })
            {
                var (acc, assets) = MakeState(startFatigue, seriaTpl);
                var plan = LocalFatigueItemRules.Plan(acc, assets, new LocalFatigueItemCommand(1, 65, 0), seriaDef, towns, nowMs);
                Check.Equal((ushort)156, plan.Character.Gameplay.Progression.Fatigue);
                Check.Equal(4u, CountItem(plan.Assets, 490000031u));
            }
            {
                var (fullAcc, fullAssets) = MakeState(156, seriaTpl);
                Check.Throws<InvalidDataException>(() =>
                    LocalFatigueItemRules.Plan(fullAcc, fullAssets, new LocalFatigueItemCommand(2, 65, 0), seriaDef, towns, nowMs));
            }
            // 普通 30 点药在 140 疲劳时仍保持溢出拒绝
            {
                var (acc140, assets140) = MakeState(140, smallTpl);
                Check.Throws<InvalidDataException>(() =>
                    LocalFatigueItemRules.Plan(acc140, assets140, new LocalFatigueItemCommand(3, 65, 0), smallDef, towns, nowMs));
            }

            // 2) 100 级运行时零回归：非 0 疲劳吃 156 药仍严格拒绝溢出
            LocalFixedExpirationPolicy.DisableFixedExpirations = false;
            {
                var (acc80, assets80) = MakeState(80, seriaTpl);
                Check.Throws<InvalidDataException>(() =>
                    LocalFatigueItemRules.Plan(acc80, assets80, new LocalFatigueItemCommand(4, 65, 0), seriaDef, towns, nowMs));
            }
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = savedFlag;
        }

        // 3) 若存在离线生成的 110CN 候选 Script.pvf，使用真实服务端 PVF 解析器验穿赛丽亚商店 1 金币上架与 490000031 属性
        const string candidatePvf = @"C:\Games\110CN\candidates\seria-fatigue-20261205\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(candidatePvf) && File.Exists(profilePath))
        {
            using var pvf = new PvfResourceProvider(candidatePvf, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            string shopText = pvf.ReadText("itemshop/(r)equipmentshop7.shp", 262144);
            for (byte job = 0; job <= 16; job++)
                Check.True(LocalPvfNpcShopCatalog.ParseProducts(shopText, job, null, isClient110: true).Contains(490000031u),
                    $"Candidate Seria shop missing 490000031 for job {job}");
            var commerce = new LocalCommerceCatalog(pvf);
            commerce.Prepare();
            var templates = new LocalPvfItemTemplates(pvf);
            var parsed = templates.GetFatigueItem(490000031u)
                ?? throw new InvalidDataException("Candidate 490000031 fatigue definition failed to parse");
            Check.Equal((ushort)156, parsed.Amount);
            Check.Equal((byte)0, parsed.DailyLimit);
            Check.Equal(0u, parsed.CooldownMilliseconds);
            Check.True(parsed.ConsumeSource && parsed.UsablePlaces.Contains("seria room") && parsed.UsablePlaces.Contains("village"));
            var (heroAcc, _) = MakeState(0, parsed.Template);
            Check.Equal(1u, commerce.ResolveNpc(heroAcc.Selected!, 2, 15, 490000031u).UnitPrice);
        }
        return Task.CompletedTask;
    }

    private sealed class SeriaFatigueTestTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 1 && area == 0;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => town == 1 && area == 0;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => true;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
    }

    private static async Task SeriaFatiguePurchaseAndUse(string candidate)
    {
        const uint product = 490000031;
        string profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
            ?? throw new InvalidOperationException("DNF110_PROFILE_PATH is required to verify the 110CN candidate.");
        using var pvf = new PvfResourceProvider(candidate, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        string shopText = pvf.ReadText("itemshop/(r)equipmentshop7.shp", 262144);
        for (byte job = 0; job <= 16; job++)
            Check.True(LocalPvfNpcShopCatalog.ParseProducts(shopText, job, null, isClient110: true).Contains(product),
                $"Seria shop is missing {product} for job {job}.");

        var commerce = new LocalCommerceCatalog(pvf);
        commerce.Prepare();
        var templates = new LocalPvfItemTemplates(pvf);
        var potion = templates.GetFatigueItem(product) ?? throw new InvalidDataException("Candidate fatigue definition is unavailable.");
        Check.Equal((ushort)156, potion.Amount);
        Check.Equal((byte)0, potion.DailyLimit);
        Check.Equal(0u, potion.CooldownMilliseconds);
        Check.True(potion.ConsumeSource && potion.UsablePlaces.Contains("seria room"));
        Check.True(potion.Template.ResourceExpiration is null && potion.Template.RelativeLifetimeSeconds == 0);

        var towns = new LocalTownRoutes(pvf);
        towns.Prepare();
        await using var fixture = await QuestCinematicTests.Fixture.CreateMySql();
        var executor = new LocalFatigueItemExecutor(fixture.AssetsStore, templates, towns,
            new LocalCommerceExecutor(fixture.AssetsStore, commerce, templates, new FoundationExecutor()));
        await using var owner = new GameSession(8, new SeededExecutor(executor));
        await fixture.Reconnect(owner.Id);
        var room = towns.RoomEntryPoint;
        Check.True(towns.IsRoom(room.Town, room.Area));
        await fixture.Position(room.Town, room.Area, room.X, room.Y);
        Check.Equal(1u, commerce.ResolveNpc(fixture.Account.Selected!, 2, 15, product).UnitPrice);
        // Preserve the earlier Bakal shop check through the actual catalog. It
        // interprets shop-only disposition tags before reading the purchase rows.
        const uint bakalShop = 100000692;
        uint bakalNpc = commerce.ResolveShopOwnerNpc(bakalShop);
        Check.True(bakalNpc != 0);
        Check.Equal(10337791u, commerce.ResolveNpc(fixture.Account.Selected!, bakalNpc, bakalShop, 10337791).TemplateId);

        async Task ResetFatigue(ushort value, long goldDelta = 0)
        {
            var character = fixture.Account.Selected!;
            var progression = character.Gameplay.Progression with
            {
                Fatigue = value,
                FatigueDay = LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)
            };
            var next = character with { Gameplay = character.Gameplay with { Progression = progression } };
            var assets = LocalAssetsRules.PlanChange(fixture.Account, fixture.Assets, [], [], new(Gold: goldDelta), nextCharacter: next);
            using var write = await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account, fixture.Assets, next, assets, default);
            write.Commit();
            fixture.Account = write.ProposedAccount;
            fixture.Assets = write.ProposedAssets;
            await owner.SubmitAsync(new SeedSnapshotCommand(fixture.Account, fixture.Assets, null));
        }

        await ResetFatigue(0, 2 - fixture.Assets.Gold);
        var buy = Client110QuestsCommerceModule.BuildCommandHandlers(fixture.Catalog)[21];
        var use = Client110FestivalItemsModule.BuildCommandHandlers(Client110FestivalCatalog.Empty,
            null, () => DateTimeOffset.UtcNow)[507];
        var frames = new List<WirePacket>();
        var routeContext = new RouteContext(owner, (bytes, _) =>
        {
            frames.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        async Task<RouteResult> Dispatch(IFrameHandler handler, ushort opcode, ushort sequence, byte[] body)
        {
            frames.Clear();
            var result = await handler.HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer,
                1, opcode, sequence, false, body, body), routeContext, default);
            fixture.Sync(owner);
            return result;
        }

        byte[] buyTwo = new PacketWriter().U32(product).U32(2).U32(15).U32(2).U8(0).Bytes();
        var purchase = await Dispatch(buy, 21, 1, buyTwo);
        Check.True(purchase.Outcome == "Client110CommerceBought", purchase.Detail ?? purchase.Outcome);
        Check.Equal(0L, fixture.Assets.Gold);
        Check.Equal((byte)1, frames[0].Body[0]);
        var bottles = LocalItemRules.All(fixture.Assets).Single(row => row.Template.TemplateId == product);
        Check.Equal(2u, bottles.Count);
        Check.True(LocalFatigueItemRules.SameSource(bottles.Template, potion.Template, potion));

        var exhaustedWallet = await Dispatch(buy, 21, 2, buyTwo);
        Check.Equal("Client110CommerceRejected", exhaustedWallet.Outcome);
        Check.Equal(0L, fixture.Assets.Gold);
        Check.Equal(2u, CountItem(fixture.Assets, product));

        byte[] useBottle = new PacketWriter().U16(bottles.Slot).U8(0).U32(0).U32(58).U32(0).U32(0).Bytes();
        var firstUse = await Dispatch(use, 507, 3, useBottle);
        Check.True(firstUse.Outcome == "Client110FatigueItemUsed", firstUse.Detail ?? firstUse.Outcome);
        Check.Equal((ushort)156, fixture.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(1u, CountItem(fixture.Assets, product));
        Check.True(frames.Select(frame => (frame.Class, frame.Opcode))
            .SequenceEqual(new (byte, ushort)[] { (1, 507), (0, 36), (0, 14) }));

        var full = await Dispatch(use, 507, 4, useBottle);
        Check.Equal("Client110FatigueItemRejected", full.Outcome);
        Check.True(full.Detail!.Contains("exceed", StringComparison.Ordinal));
        Check.Equal(1u, CountItem(fixture.Assets, product));

        await ResetFatigue(0);
        var secondUse = await Dispatch(use, 507, 5, useBottle);
        Check.True(secondUse.Outcome == "Client110FatigueItemUsed", secondUse.Detail ?? secondUse.Outcome);
        Check.Equal((ushort)156, fixture.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(0u, CountItem(fixture.Assets, product));
        var cold = await fixture.ColdMySqlStoreAsync();
        var saved = await cold.ReadLocalEntryAsync(owner.Id, fixture.Account.Epoch, default);
        Check.Equal((ushort)156, saved.Characters.Single().Gameplay.Progression.Fatigue);
        Check.True(LocalItemRules.SameAssets(fixture.Assets, await cold.ReadAssetsAsync(fixture.Account, default)));
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------
    private static LocalItemTemplate MakeStackable(uint id, uint stackLimit)
        => new(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, stackLimit, 0, 1, ushort.MaxValue, SampleHash);

    private static uint CountItem(LocalAssetsSnapshot assets, uint templateId)
        => (uint)LocalItemRules.All(assets).Where(r => r.Location == 0 && r.Template.TemplateId == templateId).Sum(r => (long)r.Count);

    private static LocalAssetsSnapshot MaterializeSeedItems(LocalAssetsSnapshot assets)
        => LocalItemRules.WithItems(assets, LocalItemRules.All(assets).Select(row =>
            row.InstanceId == Guid.Empty ? row with { InstanceId = Guid.NewGuid() } : row));

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) CreateAccountAndAssets(
        Guid sessionId, ushort charId, string name, ushort fatigue, ImmutableArray<LocalItemAsset> items)
    {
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
            Fatigue: fatigue, FatigueLimit: 156, FatigueDay: 20261128, Hp: 10000, Mp: 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(1, 1, 0)],
            Progression: progression,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var character = new LocalCharacter(
            Id: charId, StorageSlot: 0, Name: name, Job: 0, Level: 110,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: Client110BakalRaidPackets.TownId, Area: Client110BakalRaidPackets.WaitingAreaId, X: 562, Y: 234, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        { Gameplay = profile };
        var assets = new LocalAssetsSnapshot(sessionId, 1, character.Id, character.Revision, []) { Items = items, Gold = 500_000, Coin = 10 };
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, sessionId, 1, LocalEntryPhase.TownReady, [character], character);
        return (account, assets);
    }

    private static WirePacket Packet(ushort opcode, ushort sequence, byte[] body)
        => new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, sequence, false, body, []);

    private static byte[] BuildBakalCreateBody(string title)
        => new PacketWriter().U8(8).Block(System.Text.Encoding.UTF8.GetBytes(title))
            .U8(0).U8(0).U8(0).U8(0).U8(0).Bytes();

    private static byte[] BuildBakalAssignBody(uint charId, byte partyIndex)
        => new PacketWriter().U32(0).U32(charId).U32(partyIndex).Bytes();

    private sealed record SeedSnapshotCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalChannelState? Channel) : SessionCommand;

    private sealed class SeededExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedSnapshotCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seeded", new SeedOutcome(seed.Account, seed.Assets, seed.Channel)));
            return inner.ExecuteAsync(command, context, token);
        }

        private sealed record SeedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalChannelState? Channel) : IModuleOutcome
        {
            public string Status => "Seeded";
            public ImmutableArray<IModuleState> StateChanges => Channel is null ? [Account, Assets] : [Account, Assets, Channel];
        }
    }

    // -------------------------------------------------------------------------
    // Case 5: 均衡仲裁者 & 风暴逆鳞普通 全量通行证/免疲劳/无限制/四档材料优先级
    // -------------------------------------------------------------------------
    private static Task AbyssFreePassPriorityFreeFatigueAndMaterialTiers()
    {
        var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        long soonExp = now.AddHours(2).ToUnixTimeSeconds();
        long laterExp = now.AddDays(3).ToUnixTimeSeconds();

        var arbCost = new LocalMaterialEntryCost(
            MaterialItemId: 10345004u,
            MaterialCount: 36u,
            MaterialName: "雾核",
            DungeonName: "均衡仲裁者",
            FreePassItemIds: [10345205u, 10350579u, 10343901u],
            AlternateMaterialItemIds: [490033194u])
        {
            FreeFatiguePassItemIds = [10350579u],
            FallbackMaterialItemIds = [10345005u, 10345006u]
        };

        var (account, emptyAssets) = CreateAccountAndAssets(Guid.NewGuid(), 2101, "AbyssPriorityTester", fatigue: 156, items: []);

        // 1. 均衡仲裁者：同时有永久不可交易票 10345205、永久账绑票 10343901、限时票 10343901(soonExp) -> 优先扣最早过期限时票
        var passPermUntrade = MakeStackable(10345205u, 100);
        var passAcctLater = MakeTimedStackable(10343901u, 100, laterExp);
        var passAcctSoon = MakeTimedStackable(10343901u, 100, soonExp);
        var passFreeFatigue = MakeStackable(10350579u, 100);
        var assetsWithPasses = SeedBagItems(emptyAssets,
            (passPermUntrade, 1u, null),
            (passAcctLater, 1u, laterExp),
            (passAcctSoon, 1u, soonExp));
        Check.True(arbCost.TryPlanAdmission(assetsWithPasses, now, fatigueAvailable: true, out var d1, out bool ff1, out bool reusable1));
        Check.Equal(1, d1.Length);
        Check.Equal(10343901u, d1[0].Expected!.Template.TemplateId);
        Check.Equal(soonExp, d1[0].Expected!.Attributes.ExpiresAt);
        Check.True(!ff1 && !reusable1);

        // 2. 均衡仲裁者 0 疲劳：同时有非免疲劳票 10345205 与免疲劳票 10350579 -> 0 疲劳自动选免疲劳票放行且再挑战 Allowed
        var assetsZeroPl = SeedBagItems(emptyAssets, (passPermUntrade, 1u, null), (passFreeFatigue, 1u, null));
        Check.True(arbCost.TryPlanAdmission(assetsZeroPl, now, fatigueAvailable: false, out var d2, out bool ff2, out _));
        Check.Equal(10350579u, d2[0].Expected!.Template.TemplateId);
        Check.True(ff2);
        var zeroChar = account.Selected! with
        {
            Gameplay = account.Selected.Gameplay with
            {
                Progression = account.Selected.Gameplay.Progression with { Fatigue = 0, FatigueDay = 20261208 }
            }
        };
        var arbDef = new LocalDungeonDefinition(LocalDungeonCombatRules.ArbitratorDungeonId, 1, 1, 1, 1, new(0, 0, 1, []))
        {
            MaterialEntryCost = arbCost
        };
        Check.Equal(LocalDungeonRechallengeStatus.Allowed,
            LocalDungeonSettlementRules.Rechallenge(zeroChar, assetsZeroPl, arbDef, now));

        // 3. 均衡仲裁者材料优先级：[活动]雾核 490033194 (10) -> 角色绑定雾核 10345004 (20) -> 账绑浓缩雾核 10345005 (6)，不动可交易无瑕雾核 10345006
        var evMist = MakeTimedStackable(490033194u, 1000, soonExp);
        var baseMist = MakeStackable(10345004u, 1000);
        var concMist = MakeStackable(10345005u, 1000);
        var flawMist = MakeStackable(10345006u, 1000);
        var assetsMistTiers = SeedBagItems(emptyAssets,
            (flawMist, 50u, null),
            (concMist, 50u, null),
            (baseMist, 20u, null),
            (evMist, 10u, soonExp));
        Check.True(arbCost.TryPlanAdmission(assetsMistTiers, now, fatigueAvailable: true, out var dm, out _, out _));
        Check.Equal(3, dm.Length);
        Check.Equal(490033194u, dm[0].Expected!.Template.TemplateId);
        Check.Equal(10u, dm[0].Count);
        Check.Equal(10345004u, dm[1].Expected!.Template.TemplateId);
        Check.Equal(20u, dm[1].Count);
        Check.Equal(10345005u, dm[2].Expected!.Template.TemplateId);
        Check.Equal(6u, dm[2].Count);
        Check.True(dm.All(x => x.Expected!.Template.TemplateId != 10345006u));

        // 4. 风暴逆鳞（普通）：无限制尊享通行证 10338768 在 0 疲劳下免扣道具且免疲劳；无票时优先扣 [活动]金绿 -> [无法交易]金绿 -> 账绑金绿
        var stormCost = new LocalMaterialEntryCost(
            MaterialItemId: 10327283u,
            MaterialCount: 30u,
            MaterialName: "金绿柱石",
            DungeonName: "风暴逆鳞（普通）",
            FreePassItemIds: [10338766u, 10338765u],
            AlternateMaterialItemIds: [10334796u, 10334795u])
        {
            ReusableFreePassItemIds = [10338768u, 10338767u],
            FreeFatiguePassItemIds = [10338768u, 10338766u]
        };
        var unlimitedVip = MakeStackable(10338768u, 10);
        var assetsVip = SeedBagItems(emptyAssets, (unlimitedVip, 1u, null));
        Check.True(stormCost.TryPlanAdmission(assetsVip, now, fatigueAvailable: false, out var dvip, out bool vipFf, out bool vipReuse));
        Check.True(dvip.IsEmpty && vipFf && vipReuse);

        var evBeryl = MakeTimedStackable(10334796u, 1000, soonExp);
        var untradeBeryl = MakeStackable(10334795u, 1000);
        var acctBeryl = MakeStackable(10327283u, 1000);
        var assetsBeryl = SeedBagItems(emptyAssets,
            (acctBeryl, 50u, null),
            (untradeBeryl, 12u, null),
            (evBeryl, 8u, soonExp));
        Check.True(stormCost.TryPlanAdmission(assetsBeryl, now, fatigueAvailable: true, out var db, out _, out _));
        Check.Equal(3, db.Length);
        Check.Equal(10334796u, db[0].Expected!.Template.TemplateId);
        Check.Equal(8u, db[0].Count);
        Check.Equal(10334795u, db[1].Expected!.Template.TemplateId);
        Check.Equal(12u, db[1].Count);
        Check.Equal(10327283u, db[2].Expected!.Template.TemplateId);
        Check.Equal(10u, db[2].Count);
        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 6: 六大高级本按难度精准匹配门票 + 0 疲劳免疲劳兜底 + 限时优先 + 强化优先
    // -------------------------------------------------------------------------
    private static async Task HigherDungeonDifficultyMatchedTicketsAndZeroFatigueFallback()
    {
        var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        long soonExp = now.AddHours(1).ToUnixTimeSeconds();
        var sessionId = Guid.NewGuid();
        const ushort charId = 2102;

        // 1. 白海 9 张票全覆盖：含主展示票 10343974、免疲劳票 10343972、限时账绑票 490033759
        var wcvPolicy = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(Client110HigherDungeonKind.WhiteCloudValley, 0);
        Check.True(wcvPolicy.OptionalTickets.Contains(10343974u));
        Check.True(wcvPolicy.OptionalTickets.Contains(10343972u));
        Check.True(wcvPolicy.OptionalTickets.Contains(490033759u));
        Check.True(wcvPolicy.FreeFatigueTickets.Contains(10343972u));
        Check.True(wcvPolicy.FreeFatigueTickets.Contains(10347350u));

        // 2. 四大老高级本按难度精准匹配：普通(0) 不包含勇士券，且免疲劳券齐全
        var dcodNormal = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(Client110HigherDungeonKind.DestroyedCastleOfDead, 0);
        Check.True(dcodNormal.OptionalTickets.Contains(10325893u)); // 普通券
        Check.True(!dcodNormal.OptionalTickets.Contains(10325897u)); // 勇士券绝不混入普通难度
        Check.True(dcodNormal.FreeFatigueTickets.Contains(10337713u));
        Check.True(dcodNormal.FreeFatigueTickets.Contains(10347751u)); // 名望35,000以下通用免疲劳券

        var meisterHero = Client110EndgameEntryCostHelper.ResolveHigherDungeonTickets(Client110HigherDungeonKind.MeisterLaboratory, 2);
        Check.True(meisterHero.EnhancedTickets.Contains(490032137u));
        Check.True(meisterHero.FreeFatigueTickets.Contains(490032137u));
        Check.True(Client110EndgameEntryCostHelper.IsEnhancedTicket(Client110HigherDungeonKind.MeisterLaboratory, 490032137u));

        // 3. 端到端 0 疲劳兜底测试：角色 0 PL，背包同时持有非免疲劳限时白海票 490033759 与免疲劳票 10343972 -> 自动扣免疲劳票 10343972 放行
        var whiteTimed = MakeTimedStackable(490033759u, 100, soonExp);
        var whiteFree2 = MakeStackable(10343972u, 100);
        var dcodHeroTicket = MakeStackable(10325897u, 100);
        var dcodNormalFree = MakeStackable(10337713u, 100);
        var templates = new SimpleItemTemplates();
        templates.Add(whiteTimed);
        templates.Add(whiteFree2);
        templates.Add(dcodHeroTicket);
        templates.Add(dcodNormalFree);

        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        ICommandExecutor chain = new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates());
        chain = new LocalAssetsExecutor(store, chain, templates);
        chain = new LocalCommerceExecutor(store, new Client110BakalRaidTests.DummyCommerceCatalog(), templates, chain, clock: () => now);
        chain = new SeededExecutor(chain);

        await using var session = new GameSession(64, chain);
        var (account0, baseAssets0) = CreateAccountAndAssets(session.Id, charId, "ZeroPlAdvTester", fatigue: 0, items: []);
        account0 = account0 with
        {
            Selected = account0.Selected! with
            {
                Gameplay = account0.Selected.Gameplay with
                {
                    Progression = account0.Selected.Gameplay.Progression with { Fatigue = 0, FatigueDay = 20261208 }
                }
            }
        };
        var assets0 = SeedBagItems(baseAssets0,
            (whiteTimed, 1u, soonExp),
            (whiteFree2, 1u, null),
            (dcodHeroTicket, 1u, null),
            (dcodNormalFree, 1u, null));
        store.Seed(account0, assets0);
        await session.SubmitAsync(new SeedSnapshotCommand(account0, assets0, null), default);
        var ctx = new RouteContext(session, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = Client110BakalRaidPackets.ChannelId,
            Client110Bridge = true
        };
        var target = new Client110EndgameEntryCostHelper.MemberTarget(ctx, LocalAccountSnapshot.LocalAccount, charId, "ZeroPlAdvTester", 1);

        var wcvRes = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
            [target], "test:wcv:zeropl", "白云溪谷", 30, default,
            wcvPolicy.OptionalTickets, wcvPolicy.FreeFatigueTickets, null, now, default);
        Check.True(wcvRes.Success, wcvRes.FailureAnnouncement ?? "Expected 0 PL fallback to free-fatigue ticket 10343972");
        Check.Equal(10343972u, wcvRes.ChargedTickets[0].ConsumedTicketId);
        Check.Equal(0u, CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, 10343972u));
        Check.Equal(1u, CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, 490033759u));

        // 4. 毁坏的寂静城普通难度 0 疲劳：自动消耗普通免疲劳券 10337713，绝不误扣勇士券 10325897
        var dcodRes = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
            [target], "test:dcod:normal:zeropl", "毁坏的寂静城", 30, default,
            dcodNormal.OptionalTickets, dcodNormal.FreeFatigueTickets, null, now, default,
            priorityTickets: dcodNormal.EnhancedTickets);
        Check.True(dcodRes.Success, dcodRes.FailureAnnouncement ?? "Expected 0 PL dcod normal free-fatigue ticket 10337713");
        Check.Equal(10337713u, dcodRes.ChargedTickets[0].ConsumedTicketId);
        Check.Equal(0u, CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, 10337713u));
        Check.Equal(1u, CountItem(session.Snapshot.Get<LocalAssetsSnapshot>()!, 10325897u));
    }

    // -------------------------------------------------------------------------
    // Case 7: 100 级深渊（智慧的引导 & 裂缝注视者）限时通行证优先 + 活动引导石优先混用
    // -------------------------------------------------------------------------
    private static Task WisdomAndWatcherEventStoneAndExpiryPassPriority()
    {
        var now = DateTimeOffset.UtcNow;
        long soonExp = now.AddHours(2).ToUnixTimeSeconds();
        var (account, emptyAssets) = CreateAccountAndAssets(Guid.NewGuid(), 2103, "ClassicAbyssTester", fatigue: 156, items: []);

        // 1. 智慧的引导：限时通行证优先于排在更前面的永久通行证
        var permPass = MakeStackable(10314853u, 100);
        var expPass = MakeTimedStackable(490014522u, 100, soonExp);
        ImmutableArray<LocalWisdomPass> wisdomPasses = [new(10314853u, 1), new(490014522u, 1)];
        var assetsWisdomPasses = SeedBagItems(emptyAssets, (permPass, 1u, null), (expPass, 1u, soonExp));
        Check.True(LocalWisdomRules.TryEntryDebits(assetsWisdomPasses, 18, wisdomPasses, out var wpDebits));
        Check.Equal(1, wpDebits.Length);
        Check.Equal(490014522u, wpDebits[0].Expected!.Template.TemplateId);

        // 2. 智慧的引导：无通行证时，优先扣 [活动]时间引导石 10319281 (10) 再由永久 10312874 (8) 补齐 18 个
        var permStone = MakeStackable(10312874u, 1000);
        var eventStone = MakeTimedStackable(10319281u, 1000, soonExp);
        var assetsWisdomStones = SeedBagItems(emptyAssets, (permStone, 50u, null), (eventStone, 10u, soonExp));
        Check.True(LocalWisdomRules.TryEntryDebits(assetsWisdomStones, 18, wisdomPasses, out var wsDebits,
            extraMaterials: [10319281u]));
        Check.Equal(2, wsDebits.Length);
        Check.Equal(10319281u, wsDebits[0].Expected!.Template.TemplateId);
        Check.Equal(10u, wsDebits[0].Count);
        Check.Equal(10312874u, wsDebits[1].Expected!.Template.TemplateId);
        Check.Equal(8u, wsDebits[1].Count);

        // 3. 裂缝注视者：限时通行证优先；无通行证时优先扣 ExtraStones 活动引导石 (12) + 永久引导石 (15) = 27
        var wPermPass = MakeStackable(10323926u, 100);
        var wExpPass = MakeTimedStackable(10323336u, 100, soonExp);
        var watcherTickets = new LocalWatcherTickets(
            27,
            new LocalWatcherPass(10312874u, SampleHash, false),
            [new LocalWatcherPass(10323926u, SampleHash, false), new LocalWatcherPass(10323336u, SampleHash, false)],
            SampleHash)
        {
            ExtraStones = [new LocalWatcherPass(10319281u, SampleHash, false)]
        };
        var assetsWatcherPasses = SeedBagItems(emptyAssets, (wPermPass, 1u, null), (wExpPass, 1u, soonExp));
        Check.True(LocalWatcherTicketRules.TrySelect(assetsWatcherPasses, watcherTickets, now, out var wPassSel));
        Check.Equal(1, wPassSel.Debits.Length);
        Check.Equal(10323336u, wPassSel.Debits[0].Expected!.Template.TemplateId);

        var assetsWatcherStones = SeedBagItems(emptyAssets, (permStone, 50u, null), (eventStone, 12u, soonExp));
        Check.True(LocalWatcherTicketRules.TrySelect(assetsWatcherStones, watcherTickets, now, out var wStoneSel));
        Check.Equal(2, wStoneSel.Debits.Length);
        Check.Equal(10319281u, wStoneSel.Debits[0].Expected!.Template.TemplateId);
        Check.Equal(12u, wStoneSel.Debits[0].Count);
        Check.Equal(10312874u, wStoneSel.Debits[1].Expected!.Template.TemplateId);
        Check.Equal(15u, wStoneSel.Debits[1].Count);
        return Task.CompletedTask;
    }

    private static LocalItemTemplate MakeTimedStackable(uint templateId, uint stackLimit, long expiresAt)
        => MakeStackable(templateId, stackLimit) with { PvfGiftItem = true, RelativeLifetimeSeconds = 86400u, ResourceExpiration = expiresAt };

    private static LocalAssetsSnapshot SeedBagItems(LocalAssetsSnapshot baseAssets, params (LocalItemTemplate Template, uint Count, long? ExpiresAt)[] specs)
    {
        var list = baseAssets.Items.ToBuilder();
        ushort slot = 121;
        foreach (var (tpl, cnt, exp) in specs)
        {
            byte[] raw = new byte[119];
            if (exp is { } expVal)
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56, 4), checked((int)expVal));
            list.Add(new LocalItemAsset(Guid.NewGuid(), tpl, cnt, 0, slot++, new(0, 0, ExpiresAt: exp), raw.ToImmutableArray(), []));
        }
        return baseAssets with { Items = list.ToImmutable() };
    }

    private sealed class SimpleItemTemplates : ILocalItemTemplates
    {
        private readonly Dictionary<uint, LocalItemTemplate> _map = [];
        public void Add(LocalItemTemplate tpl) => _map[tpl.TemplateId] = tpl;
        public LocalItemTemplate? Get(uint id) => _map.GetValueOrDefault(id);
    }
}
