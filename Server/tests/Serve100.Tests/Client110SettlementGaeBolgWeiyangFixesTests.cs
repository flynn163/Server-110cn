using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110SettlementGaeBolgWeiyangFixesTests
{
    private static readonly string HashA = new('A', 64);
    private static readonly string HashE = new('E', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN B99 dungeon Lost Land card layout and skip keep retry open at zero fatigue",
            LostLandRetryMenu);
        yield return ("110CN B99 dungeon Lost Land confirms a free retry at zero fatigue",
            () => LostLandRetryExit(0));
        yield return ("110CN B99 dungeon Lost Land retry leaves remaining fatigue intact",
            () => LostLandRetryExit(5));
        yield return ("110CN B99 dungeon a charged map still requires fatigue and allows returning to town",
            ChargedRetryAtZero);
        yield return ("110CN B99 dungeon free retry still requires the committed clear",
            LostLandRetryMissingProof);
        yield return ("110CN B89 dungeon Wisdom keeps an opaque pass and spends ordinary stones once",
            () => WisdomAdmission(121, WisdomPass(opaque: true), EntryItem(LocalWisdomRules.Ticket, 121, 19)));
        yield return ("110CN B89 dungeon Wisdom excludes opaque stones from selector, retry and admission",
            () => WisdomAdmission(null, EntryItem(LocalWisdomRules.Ticket, 121, 1, opaque: true), EntryItem(LocalWisdomRules.Ticket, 122, 17)));
        yield return ("110CN B89 dungeon Wisdom skips an opaque stack before debiting an eligible one",
            () => WisdomAdmission(122, EntryItem(LocalWisdomRules.Ticket, 121, 18, opaque: true), EntryItem(LocalWisdomRules.Ticket, 122, 18)));
        yield return ("110CN B89 dungeon Wisdom valid traded pass still takes priority over stones",
            () => WisdomAdmission(65, WisdomPass(traded: true), EntryItem(LocalWisdomRules.Ticket, 121, 18)));
        yield return ("110CN B89 dungeon Wisdom ordinary stones alone still pay for admission",
            () => WisdomAdmission(121, EntryItem(LocalWisdomRules.Ticket, 121, 18)));
        yield return ("110CN B84 dungeon Storm Wrath guide enters the hero map and debits only once",
            () => StormGuideEntry(100003295, 100003297, 2));
        yield return ("110CN B84 dungeon Storm Castle adventure retry accepts the original guide request",
            () => StormGuideEntry(400002192, 400002193, 1, retry: 400002193));
        yield return ("110CN B84 dungeon weekly Storm Wrath guide enters adventure with weekly binding",
            () => StormGuideEntry(100003221, 100003220, 1));
        yield return ("110CN B84 dungeon matching direct child retry still enters",
            () => StormGuideEntry(100003296, 100003296, 1, retry: 100003296));
        yield return ("110CN B84 dungeon guide cannot switch retry target or bypass child permission and fame",
            StormGuideRejections);
        yield return ("110CN settlement unlocks ResultUI with ACK72 errorCode 0x85 and emits N261 after FreeCard/CardSkip/CardTimeout for ordinary dungeons",
            SettlementUnlockErrorCodeAndN261RechallengeFlow);
        yield return ("110CN settlement allows 0-fatigue retry C72(1,0) when holding a free-fatigue entry pass and rejects without one",
            ZeroFatigueFreePassRechallengeExitFlow);
        yield return ("110CN B52 dungeon Arbitrator retry rejects 35 mist cores and leaves 36 untouched until admission",
            MaterialRetryRequiresFullCost);
        yield return ("110CN B52 dungeon Storm Wrath rechecks the pass at confirmation and keeps other exits available",
            MaterialRetryRechecksPass);
        yield return ("110CN B79 dungeon Storm Wrath refuses a reusable pass outside the open bag",
            () => UnusableRetryPass(reusable: true));
        yield return ("110CN B79 dungeon Arbitrator refuses an opaque free-fatigue pass in a quick slot",
            () => UnusableRetryPass(reusable: false));
        yield return ("110CN B79 dungeon material debits skip closed and opaque stacks before fallback",
            MaterialDebitSources);
        yield return ("110CN B79 dungeon opened and quick slots still support zero-fatigue retries without prepayment",
            UsableRetryPasses);
        yield return ("110CN B67 dungeon Operation Hope retry checks minimum fatigue and both reset boundaries",
            HopeRetryEligibility);
        yield return ("110CN B67 dungeon Operation Hope keeps the cleared room when a retry is unavailable",
            HopeRetryRefused);
        yield return ("110CN B67 dungeon Operation Hope valid retry and town exit do not spend a second visit",
            HopeRetryAllowed);
        yield return ("110CN GaeBolg F4 vehicle-attributed kill on 109015730 commits clear, passes receipt replay, and suppresses N31",
            GaeBolgPhase4VehicleKillClearsAndSuppressesN31);
        yield return ("110CN GaeBolg F4 C1645 handles CloseReplay and disbanded shared fallback without getting stuck",
            GaeBolgSharedMovieSkipReplayAndDisbandFallback);
        yield return ("110CN Weiyang RequireClear tolerates post-boss non-blocking chest breaks and ExitWisdomAsync replays C72(1,1,1) idempotently",
            WeiyangPostBossChestBreakAndExitReplayFlow);
    }

    private static async Task SettlementUnlockErrorCodeAndN261RechallengeFlow()
    {
        // 1. ACK72 110CN 拒绝包必须是 errorCode=0x85 (133) 解锁 ResultUI 选择锁
        Check.Bytes([0, 0x85, 0, 2], Client110DungeonPackets.ExitRejected110(2));
        Check.Bytes([0, 0x85, 0, 0], Client110DungeonPackets.ExitRejected110(0));

        var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        Guid ownerId = Guid.NewGuid();
        var character = MakeCharacter(110, 5001, "SettlementFix", fatigue: 156) with { Revision = 2 };
        var account = new LocalAccountSnapshot("cloud:5001", ownerId, 1, LocalEntryPhase.TownReady, [character], character);
        var room = new LocalDungeonRoom(0, 0, 100009001, [new(109019001, 110, 3, BlocksRoom: true)]);
        var ordinaryDef = new LocalDungeonDefinition(100003152u, 110, 0, 0, 0, room)
        {
            Rooms = [room],
            ResourceHash = HashA,
            UsesOrdinaryRewards = true
        };
        var run = new LocalDungeonState(ownerId, 1, character.Id, LocalDungeonPhase.Ready, 340, [ordinaryDef.Id], ordinaryDef)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            DungeonCleared = true,
            ClearElapsedMilliseconds = 12345,
            InitializedRooms = ImmutableHashSet.Create((room.X, room.Y)),
            ClearedRooms = ImmutableHashSet.Create((room.X, room.Y)),
            MonsterExperienceTotals = [0, 0, 0, 0]
        };
        ushort bossActor = LocalDungeonNavigation.ActorBase(run);
        run = run with { DeadActors = ImmutableHashSet.Create(bossActor) };

        // 2. Rechallenge：100 级基线对普通白图保持 null，110CN 桥接按疲劳准确返回 Allowed / FatigueUnavailable
        var baseAssets = new LocalAssetsSnapshot(ownerId, 1, character.Id, character.Revision, []);
        Check.True(LocalDungeonSettlementRules.Rechallenge(character, baseAssets, ordinaryDef, now, client110Bridge: false) is null);
        Check.Equal(LocalDungeonRechallengeStatus.Allowed,
            LocalDungeonSettlementRules.Rechallenge(character, baseAssets, ordinaryDef, now, client110Bridge: true));
        var zeroFatigueChar = character with
        {
            Gameplay = LocalSkillBuilds.ApplyProgression(character.Gameplay, character.Gameplay.Progression with { Fatigue = 0 })
        };
        Check.Equal(LocalDungeonRechallengeStatus.FatigueUnavailable,
            LocalDungeonSettlementRules.Rechallenge(zeroFatigueChar, baseAssets, ordinaryDef, now, client110Bridge: true));

        // 3. 通过 LocalDungeonSettlementExecutor 验证 FreeCard / CardSkip / CardTimeout 在 Client110Bridge=true 下均补算 Rechallenge
        var entryInput = new LocalDungeonSettlementReceiptInput(
            LocalDungeonSettlementRules.Version, run.FactOwner, run.FactEpoch, run.CharacterId, run.RunId,
            ordinaryDef.Id, ordinaryDef.MazeIndex, room.MapId, bossActor, ordinaryDef.ResourceHash,
            run.ClearElapsedMilliseconds, run.MonsterExperienceTotals, Convert.ToBase64String(new byte[39]));
        var playBody = new byte[42];
        playBody[10] = 90;
        var resultInput = entryInput with { Body = Convert.ToBase64String(playBody) };
        var entryPayload = new LocalDungeonSettlementReceiptResult(run.ClearElapsedMilliseconds, 0, run.MonsterExperienceTotals);
        var resultPayload = new LocalDungeonSettlementReceiptResult(run.ClearElapsedMilliseconds, 90, run.MonsterExperienceTotals);
        var entryReceipt = new LocalRewardReceipt(LocalDungeonSettlementRules.EntryKey(run),
            JsonSerializer.Serialize(entryInput), JsonSerializer.Serialize(entryPayload)) { Revision = 1 };
        var resultReceipt = new LocalRewardReceipt(LocalDungeonSettlementRules.ResultKey(run),
            JsonSerializer.Serialize(resultInput), JsonSerializer.Serialize(resultPayload)) { Revision = 2 };
        var assets = baseAssets with
        {
            Revision = 2,
            Receipts = ImmutableDictionary<string, LocalRewardReceipt>.Empty
                .Add(entryReceipt.Key, entryReceipt)
                .Add(resultReceipt.Key, resultReceipt)
        };
        store.Seed(account, assets);

        var fixedTime = new FixedTimeProvider(now);
        var settlement = new LocalDungeonSettlementState(ownerId, 1, character.Id, run.RunId, bossActor, ResultSent: true, LayoutSent: true)
        {
            FreeCardOpenedAt = fixedTime.GetTimestamp() - TimeSpan.FromSeconds(10).Ticks
        };
        var executor = new LocalDungeonSettlementExecutor(store, store, new FoundationExecutor(), timeProvider: fixedTime);
        CommandContext Ctx(LocalDungeonSettlementState s) => new(ownerId, new(true, 0, null,
            ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), account)
                .Add(typeof(LocalAssetsSnapshot), assets)
                .Add(typeof(LocalDungeonState), run)
                .Add(typeof(LocalDungeonSettlementState), s)));

        var free110 = (LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(
            new LocalDungeonFreeCardCommand(0, false, [0, 0]) { Client110Bridge = true }, Ctx(settlement), default)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.FreeCard, free110.Result);
        Check.Equal(LocalDungeonRechallengeStatus.Allowed, free110.Rechallenge);

        var free100 = (LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(
            new LocalDungeonFreeCardCommand(0, false, [0, 0]) { Client110Bridge = false }, Ctx(settlement), default)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.FreeCard, free100.Result);
        Check.True(free100.Rechallenge is null);

        var timeout110 = (LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(
            new LocalDungeonCardTimeoutCommand(run.RunId, settlement.FreeCardOpenedAt!.Value) { Client110Bridge = true }, Ctx(settlement), default)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.FreeCard, timeout110.Result);
        Check.Equal(LocalDungeonRechallengeStatus.Allowed, timeout110.Rechallenge);

        var skip110 = (LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(
            new LocalDungeonCardSkipCommand { Client110Bridge = true }, Ctx(settlement), default)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.CardSkipObserved, skip110.Result);
        Check.Equal(LocalDungeonRechallengeStatus.Allowed, skip110.Rechallenge);

        // 4. 路由级验证：110CN 结算拒绝 C72 时必须发 [0, 0x85, 0, option] 解锁按钮
        await using var session = new GameSession(8, new SeedWrapExecutor(executor));
        var routeAccount = account with { OwnerGuid = session.Id };
        var routeAssets = assets with { Owner = session.Id };
        var routeRun = run with { Owner = session.Id };
        store.Seed(routeAccount, routeAssets);
        await session.SubmitAsync(new SeedCommand(routeAccount, routeAssets, routeRun, LocalDungeonSettlementState.Empty));
        var sent = new List<WirePacket>();
        var routeCtx = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var routes = Client110DungeonModule.Routes([]).ToDictionary();
        var badExit = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 72, 11, false, [1, 0], []);
        await routes[badExit.Key].HandleAsync(badExit, routeCtx, default);
        var ack72 = sent.Single(p => p is { Class: 1, Opcode: 72 });
        Check.Bytes([0, 0x85, 0, 0], ack72.Body);
    }

    private static async Task StormGuideRejections()
    {
        await StormGuideEntry(100003295, 100003297, 2, retry: 100003295);
        await StormGuideEntry(100003295, 100003297, 2, missingChild: true);
        await StormGuideEntry(100003295, 100003297, 2, fame: 30997);
    }

    // Synthetic guide mapping is independent of the production resolver. Both
    // input forms return the same child, as in the prepared resource catalog.
    private sealed class StormGuideCatalog(uint request, LocalDungeonDefinition child) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate, byte level) => gate != 340 ? []
            : request == child.Id ? [request] : [request, child.Id];
        public LocalDungeonDefinition? Get(int gate, uint id, byte level)
            => Available(gate, level).Contains(id) ? child : null;
    }

    private static async Task StormGuideEntry(uint request, uint actual, byte difficulty,
        uint retry = 0, bool missingChild = false, uint fame = 60000)
    {
        bool material = actual is 100003296 or 100003297;
        bool weekly = actual == 100003220;
        var room = new LocalDungeonRoom(0, 0, 100009002, [new(109019002, 110, 3, BlocksRoom: true)]);
        var child = new LocalDungeonDefinition(actual, 110, 0, 0, 0, room)
        {
            Rooms = [room], Difficulty = difficulty, SelectableDifficulties = [difficulty], ResourceHash = HashA,
            Client110FameByDifficulty = actual == 400002193 ? [42821, 60000] : [0, 25407, 30998],
            EntryFatigueCost = (ushort)(material ? 6 : weekly ? 30 : 1),
            MaterialEntryCost = material ? new(10327283, 30, "金绿柱石", "风暴逆鳞", []) : null
        };
        var catalog = new StormGuideCatalog(request, child);
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        var dungeon = new LocalDungeonExecutor(store, new GaeBolgTown(), catalog, new FoundationExecutor(), store,
            client110Fame: (_, _, _) => fame, disableOrdinaryCheckpoints: true);
        await using var session = new GameSession(8, new SeedWrapExecutor(new LocalDungeonSettlementExecutor(store, store, dungeon)));
        var character = MakeCharacter(110, 5002, "StormGuide", 156) with { Revision = 1, Town = 162, Area = 1 };
        var account = new LocalAccountSnapshot("cloud:5002", session.Id, 1, LocalEntryPhase.TownReady, [character], character);
        var assets = new LocalAssetsSnapshot(session.Id, 1, character.Id, 1, []) { Items = [EntryItem(10327283, 121, 31)] };
        var selector = new LocalDungeonState(session.Id, 1, character.Id, LocalDungeonPhase.Selecting, 340,
            missingChild ? [request] : catalog.Available(340, 110));
        var previous = retry == 0 ? LocalDungeonSettlementState.Empty
            : new LocalDungeonSettlementState(session.Id, 1, character.Id, Guid.NewGuid(), 402) { ExitOption = 0, ExitDungeon = retry };
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets, selector, previous));
        var command = new LocalDungeonEnterCommand(request, true, 0) { Difficulty = difficulty };
        var entered = (LocalDungeonOutcome)(await session.SubmitAsync(command)).Outcome!;
        if (missingChild || retry != 0 && retry != actual || fame < 30998)
        {
            Check.Equal(LocalDungeonStatus.Rejected, entered.Result);
            if (fame < 30998) Check.Equal(LocalDungeonRejection.Client110FameUnavailable, entered.Rejection);
            Check.Equal(selector, session.Snapshot.Get<LocalDungeonState>()!);
            Check.Equal(assets, store.CurrentAssets);
            return;
        }
        Check.True(entered.Result == LocalDungeonStatus.EntryStarted, entered.Reason ?? "Expected admission");
        Check.Equal(actual, entered.Run.Definition!.Id);
        Check.Equal(request, entered.Run.RequestedDungeon);
        Check.Equal(difficulty, entered.Run.Definition.Difficulty);
        Check.Equal(LocalDungeonStatus.EntryReplay, ((LocalDungeonOutcome)(await session.SubmitAsync(command)).Outcome!).Result);
        Check.Equal(2L, store.CurrentAssets.Revision);
        Check.Equal(material ? 1u : 31u, store.CurrentAssets.Items.Single().Count);
        Check.Equal((ushort)(material ? 150 : weekly ? 126 : 155), store.Account.Selected!.Gameplay.Progression.Fatigue);
        if (weekly) Check.True(store.Account.Adventure.StormWrathWeek!.Bound.SequenceEqual(new[] { character.Id }));
    }

    private static async Task ZeroFatigueFreePassRechallengeExitFlow()
    {
        var passTpl = new LocalItemTemplate(10347350u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashA);
        var matCost = new LocalMaterialEntryCost(10339423u, 36, "雾核", "均衡仲裁者",
            FreePassItemIds: [10347350u])
        {
            FreeFatiguePassItemIds = [10347350u]
        };
        var window = CreateRetryWindow(LocalDungeonCombatRules.ArbitratorDungeonId, matCost, fatigue: 0);
        var pass = new LocalItemAsset(Guid.NewGuid(), passTpl, 1, 0, 121, new(0, 0), ImmutableArray.Create(new byte[119]), []);
        Check.Equal(LocalDungeonSettlementStatus.Rejected, (await window.Exit([])).Result);
        Check.Equal(LocalDungeonSettlementStatus.Exited, (await window.Exit([pass])).Result);
    }

    private static async Task MaterialRetryRequiresFullCost()
    {
        var cost = new LocalMaterialEntryCost(10345004u, 36, "雾核", "均衡仲裁者", [10350579u]);
        var window = CreateRetryWindow(LocalDungeonCombatRules.ArbitratorDungeonId, cost, fatigue: 20);
        var template = new LocalItemTemplate(cost.MaterialItemId, LocalItemKind.Stackable, 121, 176,
            ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashA);
        var material = new LocalItemAsset(Guid.NewGuid(), template, 35, 0, 121, new(0, 0), ImmutableArray.Create(new byte[119]), []);
        var rejected = await window.Exit([material]);
        Check.Equal(LocalDungeonSettlementStatus.Rejected, rejected.Result);
        Check.True(!rejected.Apply && rejected.Return is null && rejected.StateChanges.IsEmpty);
        Check.Equal(window.Run.RunId, rejected.Run.RunId);
        Check.True(rejected.Settlement is { ResultSent: true, ExitOption: null });

        var enough = material with { Count = 36 };
        var allowed = await window.Exit([enough]);
        Check.Equal(LocalDungeonSettlementStatus.Exited, allowed.Result);
        Check.Equal(enough, allowed.Assets!.Items.Single());
        Check.Equal(window.Assets.Revision, allowed.Assets.Revision);
        Check.Equal((ushort)20, allowed.Account.Selected!.Gameplay.Progression.Fatigue);
    }

    private static async Task MaterialRetryRechecksPass()
    {
        var cost = new LocalMaterialEntryCost(10327283u, 30, "金绿柱石", "风暴逆鳞（普通）", [10338766u]);
        var window = CreateRetryWindow(100003295u, cost, fatigue: 20);
        var template = new LocalItemTemplate(10338766u, LocalItemKind.Stackable, 121, 176,
            ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashA) { PvfGiftItem = true, RelativeLifetimeSeconds = 60 };
        long expires = RetryTime.ToUnixTimeSeconds();
        byte[] raw = new byte[119];
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56), checked((int)expires));
        var pass = new LocalItemAsset(Guid.NewGuid(), template, 1, 0, 121, new(0, 0, ExpiresAt: expires), raw.ToImmutableArray(), []);
        bool saved = LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableAllItemExpirations = false;
            var before = RetryTime.AddSeconds(-1);
            Check.Equal(LocalDungeonRechallengeStatus.Allowed, LocalDungeonSettlementRules.Rechallenge(
                window.Account.Selected!, window.Assets with { Items = [pass] }, window.Run.Definition, before));
            Check.Equal(LocalDungeonSettlementStatus.Exited, (await window.Exit([pass], when: before)).Result);
            Check.Equal(LocalDungeonSettlementStatus.ChoicePreview, (await window.Exit([pass], action: 2)).Result);
            var rejected = await window.Exit([pass]);
            Check.Equal(LocalDungeonSettlementStatus.Rejected, rejected.Result);
            Check.True(rejected.Return is null && rejected.StateChanges.IsEmpty);
            foreach (byte option in new byte[] { 1, 2, 3 })
                Check.Equal(LocalDungeonSettlementStatus.Exited, (await window.Exit([pass], option: option)).Result);
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableAllItemExpirations = saved;
        }
    }

    private static readonly DateTimeOffset RetryTime = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static LocalItemAsset EntryItem(uint id, ushort slot, uint count = 1, bool opaque = false)
    {
        var template = new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176,
            ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashA);
        var raw = new byte[119];
        if (opaque) raw[41] = 1;
        return new(Guid.NewGuid(), template, count, 0, slot, new(0, 0), raw.ToImmutableArray(), []);
    }

    private static LocalItemAsset WisdomPass(bool opaque = false, bool traded = false)
    {
        var pass = EntryItem(490014522, 65, opaque: opaque);
        return pass with
        {
            Template = pass.Template with { FirstBagSlot = 65, LastBagSlot = 120, TradePolicy = traded ? new(1, false, HashA) : null },
            Attributes = pass.Attributes with { TradeState = traded ? new(1, 1, false, HashA) : null }
        };
    }

    private sealed class WisdomTicketCatalog(LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate, byte level) => gate == LocalWisdomRules.Client110Gate ? [definition.Id] : [];
        public LocalDungeonDefinition? Get(int gate, uint id, byte level) => Available(gate, level).Contains(id) ? definition : null;
    }

    private static async Task WisdomAdmission(ushort? chargedSlot, params LocalItemAsset[] items)
    {
        var room = new LocalDungeonRoom(0, 0, 100000222, [new(109010632, 100, 3) { HellPhase = 3 }]);
        var definition = new LocalDungeonDefinition(LocalWisdomRules.Dungeon, 96, 0, 0, 0, room)
        {
            Rooms = [room], ResourceHash = HashA, EntryTicketCount = 18, EntryFatigueCost = 8, RoomFatigueCost = 0,
            DisableClearReward = true, WisdomPasses = [new(490014522, 1)],
            WisdomReward = new(LocalWisdomRules.BoostedPolicy, HashE, 999999, 0, null)
        };
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        var dungeon = new LocalDungeonExecutor(store, new GaeBolgTown(), new WisdomTicketCatalog(definition),
            new FoundationExecutor(), store, disableOrdinaryCheckpoints: true);
        await using var session = new GameSession(8, new SeedWrapExecutor(dungeon));
        var character = MakeCharacter(110, 5002, "WisdomTicket", 156) with { Revision = 1, Town = 174, Area = 1 };
        var account = new LocalAccountSnapshot("cloud:5002", session.Id, 1, LocalEntryPhase.TownReady, [character], character);
        var assets = new LocalAssetsSnapshot(session.Id, 1, character.Id, 1, []) { Items = items.ToImmutableArray() };
        LocalAssetsRules.Validate(assets, account);
        store.Seed(account, assets);
        await session.SubmitAsync(new SeedCommand(account, assets, LocalDungeonState.Empty));
        var selected = (LocalDungeonOutcome)(await session.SubmitAsync(new LocalDungeonSelectCommand(definition.Id))).Outcome!;
        Check.Equal(LocalDungeonStatus.SelectorOpened, selected.Result);
        Check.Equal(chargedSlot is null ? 18u : 0u, selected.RequiredEntryTickets);
        Check.Equal(chargedSlot is null ? LocalDungeonRechallengeStatus.EntryCostUnavailable : LocalDungeonRechallengeStatus.Allowed,
            LocalDungeonSettlementRules.Rechallenge(character, assets, definition, RetryTime));
        Check.Equal(assets, store.CurrentAssets);
        var enter = new LocalDungeonEnterCommand(definition.Id, true, 0);
        var result = (LocalDungeonOutcome)(await session.SubmitAsync(enter)).Outcome!;
        if (chargedSlot is null)
        {
            Check.Equal(LocalDungeonStatus.Rejected, result.Result);
            Check.Equal(LocalDungeonRejection.WisdomTicketUnavailable, result.Rejection);
            Check.Equal(selected.Run, session.Snapshot.Get<LocalDungeonState>()!);
            Check.Equal(assets, store.CurrentAssets);
            Check.Equal(account, store.Account);
            return;
        }
        Check.True(result.Result == LocalDungeonStatus.EntryStarted, result.Reason ?? "Expected Wisdom admission");
        Check.Equal(LocalDungeonStatus.EntryReplay, ((LocalDungeonOutcome)(await session.SubmitAsync(enter)).Outcome!).Result);
        Check.Equal(2L, store.CurrentAssets.Revision);
        Check.Equal((ushort)148, store.Account.Selected!.Gameplay.Progression.Fatigue);
        foreach (var item in items)
        {
            uint debit = item.Slot != chargedSlot ? 0u : item.Template.TemplateId == LocalWisdomRules.Ticket ? 18u : 1u;
            var saved = store.CurrentAssets.Items.SingleOrDefault(row => row.InstanceId == item.InstanceId);
            Check.True(item.Count == debit ? saved is null : saved is not null && LocalItemRules.Same(item with { Count = item.Count - debit }, saved));
        }
    }

    private static async Task UnusableRetryPass(bool reusable)
    {
        var cost = reusable
            ? new LocalMaterialEntryCost(10327283, 30, "金绿柱石", "风暴逆鳞（普通）", [])
                { ReusableFreePassItemIds = [10338768], FreeFatiguePassItemIds = [10338768] }
            : new LocalMaterialEntryCost(10345004, 36, "雾核", "均衡仲裁者", [10350579])
                { FreeFatiguePassItemIds = [10350579] };
        var window = CreateRetryWindow(reusable ? 100003295u : LocalDungeonCombatRules.ArbitratorDungeonId, cost, 0);
        var pass = reusable ? EntryItem(10338768, 153) : EntryItem(10350579, 3, opaque: true);
        var assets = window.Assets with { BagExpansion = 0, Items = [pass] };
        LocalAssetsRules.Validate(assets, window.Account);
        window = window with { Assets = assets };
        var rejected = await window.Exit([pass]);
        Check.Equal(LocalDungeonSettlementStatus.Rejected, rejected.Result);
        Check.True(!rejected.Apply && rejected.Return is null && rejected.StateChanges.IsEmpty);
        Check.Equal(LocalDungeonRechallengeStatus.FatigueUnavailable,
            LocalDungeonSettlementRules.Rechallenge(window.Account.Selected!, assets, window.Run.Definition, RetryTime));
        Check.Equal(LocalDungeonSettlementStatus.Exited, (await window.Exit([pass], option: 3)).Result);
    }

    private static Task MaterialDebitSources()
    {
        var cost = new LocalMaterialEntryCost(10345004, 36, "雾核", "均衡仲裁者", [], [490033194])
            { FallbackMaterialItemIds = [10345005] };
        var window = CreateRetryWindow(LocalDungeonCombatRules.ArbitratorDungeonId, cost, 20);
        var closed = EntryItem(490033194, 153, 10);
        var opaque = EntryItem(10345004, 121, 10, opaque: true);
        var ordinary = EntryItem(10345004, 152, 35);
        var assets = window.Assets with { BagExpansion = 0, Items = [closed, opaque, ordinary] };
        LocalAssetsRules.Validate(assets, window.Account);
        Check.True(!cost.TryPlanDebits(assets, RetryTime, out var missing) && missing.IsEmpty);
        var fallback = EntryItem(10345005, 122, 2);
        assets = assets with { Items = assets.Items.Add(fallback) };
        Check.True(cost.TryPlanDebits(assets, RetryTime, out var debits));
        var after = LocalAssetMutations.PlanChange(window.Account, assets, debits, [], new(), debitTime: RetryTime);
        Check.True(after.Items.Contains(closed) && after.Items.Contains(opaque));
        Check.True(after.Items.Any(row => LocalItemRules.Same(row, fallback with { Count = 1 })));
        Check.True(after.Items.All(row => row.InstanceId != ordinary.InstanceId));
        return Task.CompletedTask;
    }

    private static async Task UsableRetryPasses()
    {
        var cost = new LocalMaterialEntryCost(10327283, 30, "金绿柱石", "风暴逆鳞（普通）", [10338766])
            { ReusableFreePassItemIds = [10338768], FreeFatiguePassItemIds = [10338768, 10338766] };
        var window = CreateRetryWindow(100003295, cost, 0);
        window = window with { Assets = window.Assets with { BagExpansion = 8 } };
        foreach (var pass in new[] { EntryItem(10338768, 153), EntryItem(10338766, 3) })
        {
            var assets = window.Assets with { Items = [pass] };
            Check.True(cost.TryPlanAdmission(assets, RetryTime, false, out var debits, out var free, out var reusable));
            Check.True(free && reusable == (pass.Slot == 153));
            Check.True(reusable ? debits.IsEmpty : debits.Single().InstanceId == pass.InstanceId);
            var accepted = await window.Exit([pass]);
            Check.Equal(LocalDungeonSettlementStatus.Exited, accepted.Result);
            Check.True(LocalItemRules.Same(pass, accepted.Assets!.Items.Single()));
        }
    }

    private sealed record RetryWindow(LocalAccountSnapshot Account, LocalDungeonState Run,
        LocalAssetsSnapshot Assets, LocalDungeonSettlementState Settlement)
    {
        public async Task<LocalDungeonSettlementOutcome> Exit(ImmutableArray<LocalItemAsset> items,
            byte action = 1, byte option = 0, DateTimeOffset? when = null)
        {
            var assets = Assets with { Items = items };
            var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
            store.Seed(Account, assets);
            var executor = new LocalDungeonSettlementExecutor(store, store, new StubReturnExecutor(),
                timeProvider: new FixedTimeProvider(when ?? RetryTime));
            var command = new LocalDungeonSettlementExitCommand(action, option, action == 2 ? [action, option, 1] : [action, option]);
            var effect = await executor.ExecuteAsync(command,
                new(Account.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                    .Add(typeof(LocalAccountSnapshot), Account)
                    .Add(typeof(LocalAssetsSnapshot), assets)
                    .Add(typeof(LocalDungeonState), Run)
                    .Add(typeof(LocalDungeonSettlementState), Settlement))), default);
            return (LocalDungeonSettlementOutcome)effect.Outcome!;
        }
    }

    private static RetryWindow CreateRetryWindow(uint dungeon, LocalMaterialEntryCost? matCost, ushort fatigue)
    {
        Guid ownerId = Guid.NewGuid();
        var character = MakeCharacter(110, 5002, "FreePassRetry", fatigue) with { Revision = 2 };
        var account = new LocalAccountSnapshot("cloud:5002", ownerId, 1, LocalEntryPhase.TownReady, [character], character);
        var room = new LocalDungeonRoom(0, 0, 100009002, [new(109019002, 110, 3, BlocksRoom: true)]);
        var def = new LocalDungeonDefinition(dungeon, 110, 0, 0, 0, room)
        {
            Rooms = [room],
            ResourceHash = HashA,
            UsesOrdinaryRewards = true,
            MaterialEntryCost = matCost
        };
        var run = new LocalDungeonState(ownerId, 1, character.Id, LocalDungeonPhase.Ready, 350, [def.Id], def)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            DungeonCleared = true,
            ClearElapsedMilliseconds = 8000,
            InitializedRooms = ImmutableHashSet.Create((room.X, room.Y)),
            ClearedRooms = ImmutableHashSet.Create((room.X, room.Y)),
            MonsterExperienceTotals = [0, 0, 0, 0]
        };
        ushort bossActor = LocalDungeonNavigation.ActorBase(run);
        run = run with { DeadActors = ImmutableHashSet.Create(bossActor) };

        var entryInput = new LocalDungeonSettlementReceiptInput(
            LocalDungeonSettlementRules.Version, run.FactOwner, run.FactEpoch, run.CharacterId, run.RunId,
            def.Id, def.MazeIndex, room.MapId, bossActor, def.ResourceHash,
            run.ClearElapsedMilliseconds, run.MonsterExperienceTotals, Convert.ToBase64String(new byte[39]));
        var playBody = new byte[42];
        playBody[10] = 88;
        var resultInput = entryInput with { Body = Convert.ToBase64String(playBody) };
        var entryPayload = new LocalDungeonSettlementReceiptResult(run.ClearElapsedMilliseconds, 0, run.MonsterExperienceTotals);
        var resultPayload = new LocalDungeonSettlementReceiptResult(run.ClearElapsedMilliseconds, 88, run.MonsterExperienceTotals);
        var receipts = ImmutableDictionary<string, LocalRewardReceipt>.Empty
            .Add(LocalDungeonSettlementRules.EntryKey(run), new(LocalDungeonSettlementRules.EntryKey(run),
                JsonSerializer.Serialize(entryInput), JsonSerializer.Serialize(entryPayload)) { Revision = 1 })
            .Add(LocalDungeonSettlementRules.ResultKey(run), new(LocalDungeonSettlementRules.ResultKey(run),
                JsonSerializer.Serialize(resultInput), JsonSerializer.Serialize(resultPayload)) { Revision = 2 });

        var assets = new LocalAssetsSnapshot(ownerId, 1, character.Id, character.Revision, []) { Revision = 2, Receipts = receipts };
        var settlement = new LocalDungeonSettlementState(ownerId, 1, character.Id, run.RunId, bossActor, ResultSent: true, LayoutSent: true);
        return new(account, run, assets, settlement);
    }

    private static RetryWindow LostLandWindow(ushort fatigue, ushort cost = 0)
    {
        var window = CreateRetryWindow(4000, null, fatigue);
        var definition = window.Run.Definition! with { EntryFatigueCost = cost, RoomFatigueCost = 0 };
        var run = window.Run with { Gate = 101, Definition = definition, RewardLevel = 110 };
        var death = RetryBossDeath(window.Account, run, window.Settlement.BossActor);
        return window with { Run = run, Assets = window.Assets with { Receipts = window.Assets.Receipts.Add(death.Key, death) } };
    }

    private static async Task LostLandRetryMenu()
    {
        var window = LostLandWindow(0);
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        store.Seed(window.Account, window.Assets);
        var executor = new LocalDungeonSettlementExecutor(store, store, new StubReturnExecutor(),
            timeProvider: new FixedTimeProvider(RetryTime));
        var context = new CommandContext(window.Account.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot), window.Account)
            .Add(typeof(LocalAssetsSnapshot), window.Assets)
            .Add(typeof(LocalDungeonState), window.Run)
            .Add(typeof(LocalDungeonSettlementState), window.Settlement)));
        var layout = (LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(
            new LocalDungeonCardLayoutCommand { Client110Bridge = true }, context, default)).Outcome!;
        Check.True(layout.Result == LocalDungeonSettlementStatus.Layout, layout.Reason ?? "Expected a valid result window");
        Check.Equal((ushort)0, layout.MenuFatigue!.Value);
        Check.Equal(LocalDungeonRechallengeStatus.Allowed, layout.Rechallenge);
        var skip = (LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(
            new LocalDungeonCardSkipCommand { Client110Bridge = true }, context, default)).Outcome!;
        Check.Equal(LocalDungeonRechallengeStatus.Allowed, skip.Rechallenge);
        Check.Equal(window.Assets, store.CurrentAssets);
    }

    private static async Task LostLandRetryExit(ushort fatigue)
    {
        var window = LostLandWindow(fatigue);
        Check.Equal(LocalDungeonSettlementStatus.ChoicePreview, (await window.Exit([], action: 2)).Result);
        var confirmed = await window.Exit([]);
        Check.True(confirmed.Result == LocalDungeonSettlementStatus.Exited, confirmed.Reason ?? "Expected Lost Land retry");
        Check.Equal(4000u, confirmed.Settlement!.ExitDungeon);
        Check.Equal((byte)0, confirmed.Settlement.ExitOption!.Value);
        Check.Equal(fatigue, confirmed.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(window.Assets.Revision, confirmed.Assets!.Revision);
    }

    private static async Task ChargedRetryAtZero()
    {
        var window = LostLandWindow(0, cost: 1);
        Check.Equal(LocalDungeonRechallengeStatus.FatigueUnavailable, LocalDungeonSettlementRules.Rechallenge(
            window.Account.Selected!, window.Assets, window.Run.Definition, RetryTime, client110Bridge: true));
        Check.Equal(LocalDungeonSettlementStatus.Rejected, (await window.Exit([])).Result);
        Check.Equal(LocalDungeonSettlementStatus.Exited, (await window.Exit([], option: 3)).Result);
    }

    private static async Task LostLandRetryMissingProof()
    {
        var window = LostLandWindow(0);
        var key = LocalDungeonSettlementRules.ResultKey(window.Run);
        window = window with { Assets = window.Assets with { Receipts = window.Assets.Receipts.Remove(key) } };
        var denied = await window.Exit([]);
        Check.Equal(LocalDungeonSettlementStatus.Rejected, denied.Result);
        Check.True(!denied.Apply && denied.Return is null && denied.StateChanges.IsEmpty);
    }

    private static LocalRewardReceipt RetryBossDeath(LocalAccountSnapshot account, LocalDungeonState run, ushort actor)
    {
        var room = run.Room!;
        var body = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), run.CharacterId);
        string key = LocalDungeonCombatRules.DeathKey(run, room, actor);
        string input = LocalDungeonCombatRules.Input(account, run, room, actor, room.Monsters[0],
            new(actor, run.CharacterId, body.ToImmutableArray()), HashA, 0);
        var death = new LocalDungeonDeathReceiptResult(actor, 0, true, true, [room.MapId],
            run.ClearElapsedMilliseconds, run.MonsterExperienceTotals);
        return new(key, input, JsonSerializer.Serialize(death), 1);
    }

    private static RetryWindow HopeWindow(ushort fatigue, byte daily, byte weekly)
    {
        var window = CreateRetryWindow(LocalOperationHopeAdmission.Dungeon, null, fatigue);
        var room = window.Run.Room!;
        var quota = new LocalOperationHopeQuota(6, 30, DayOfWeek.Thursday);
        var definition = window.Run.Definition! with
        {
            EntryFatigueCost = 4, UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false,
            OperationHopeQuota = quota,
            OperationHope = new([6171], [new(6171, 107001276, 10307438, 60, HashA)],
                ImmutableDictionary<uint, LocalOperationHopeMap>.Empty, [room.MapId], 4, 4, 26, 100)
        };
        var run = window.Run with { Gate = LocalOperationHopeAdmission.Gate, Definition = definition, RewardLevel = 110 };
        var character = window.Account.Selected!;
        var entered = LocalOperationHopeAdmission.Enter(character.Gameplay, quota, run.RunId, RetryTime);
        var usage = entered.OperationHopeEntries! with { DailyUsed = daily, WeeklyUsed = weekly };
        character = character with { Gameplay = entered with { OperationHopeEntries = usage } };
        var account = window.Account with { Selected = character, Characters = [character] };

        // This dungeon revalidates both the boss death and its dedicated card before returning.
        var death = RetryBossDeath(account, run, window.Settlement.BossActor);
        var receipts = window.Assets.Receipts.Add(death.Key, death);
        var equipment = new LocalItemTemplate(811, LocalItemKind.Equipment, 9, 64, 14, 1, 45, 1, ushort.MaxValue, HashE)
            { WornSlotIsNative = true };
        var material = new LocalItemTemplate(10307917, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999, 0, 1, ushort.MaxValue, HashA);
        var raw = new byte[119].ToImmutableArray();
        var card = new LocalDungeonCardRewardPlan(LocalOperationHopeMission.CardPolicy, HashA, 0,
            [new(equipment, new(123456, 45), raw, []), new(material, new(0, 0), raw, []) { StackCount = 130 }]);
        var result = receipts[LocalDungeonSettlementRules.ResultKey(run)];
        var payload = JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(result.Result)! with { FreeCardReward = card };
        receipts = receipts.SetItem(result.Key, result with { Result = JsonSerializer.Serialize(payload) });
        return window with { Account = account, Run = run, Assets = window.Assets with { Receipts = receipts } };
    }

    private static Task HopeRetryEligibility()
    {
        static LocalDungeonRechallengeStatus? Retry(RetryWindow window, DateTimeOffset when) =>
            LocalDungeonSettlementRules.Rechallenge(window.Account.Selected!, window.Assets, window.Run.Definition, when, client110Bridge: true);
        var daily = HopeWindow(4, 6, 12);
        var weekly = HopeWindow(4, 1, 30);
        var tomorrow = new DateTimeOffset(2026, 12, 9, 6, 0, 0, TimeSpan.FromHours(8));
        var thursday = tomorrow.AddDays(1);
        Check.Equal(LocalDungeonRechallengeStatus.FatigueUnavailable, Retry(HopeWindow(3, 1, 1), RetryTime));
        Check.Equal(LocalDungeonRechallengeStatus.EntryCostUnavailable, Retry(daily, tomorrow.AddSeconds(-1)));
        Check.Equal(LocalDungeonRechallengeStatus.Allowed, Retry(daily, tomorrow));
        Check.Equal(LocalDungeonRechallengeStatus.EntryCostUnavailable, Retry(weekly, thursday.AddSeconds(-1)));
        Check.Equal(LocalDungeonRechallengeStatus.Allowed, Retry(weekly, thursday));
        return Task.CompletedTask;
    }

    private static async Task HopeRetryRefused()
    {
        foreach (var window in new[] { HopeWindow(4, 6, 12), HopeWindow(4, 1, 30), HopeWindow(3, 1, 1) })
        {
            var result = await window.Exit([]);
            Check.Equal(LocalDungeonSettlementStatus.Rejected, result.Result);
            Check.True(!result.Apply && result.Return is null && result.StateChanges.IsEmpty);
            Check.Equal(window.Run.RunId, result.Run.RunId);
            Check.Equal(window.Settlement, result.Settlement);
        }
    }

    private static async Task HopeRetryAllowed()
    {
        var remaining = HopeWindow(4, 5, 29);
        var allowed = await remaining.Exit([]);
        Check.True(allowed.Result == LocalDungeonSettlementStatus.Exited, allowed.Reason ?? "Expected Operation Hope retry");
        Check.Equal(remaining.Account.Selected!.Gameplay.OperationHopeEntries, allowed.Account.Selected!.Gameplay.OperationHopeEntries);
        Check.Equal((ushort)4, allowed.Account.Selected.Gameplay.Progression.Fatigue);
        Check.Equal(remaining.Assets.Revision, allowed.Assets!.Revision);
        var exhausted = HopeWindow(4, 6, 30);
        Check.Equal(LocalDungeonSettlementStatus.ChoicePreview, (await exhausted.Exit([], action: 2)).Result);
        Check.Equal(LocalDungeonSettlementStatus.Exited, (await exhausted.Exit([], option: 3)).Result);
    }

    private static async Task GaeBolgPhase4VehicleKillClearsAndSuppressesN31()
    {
        // 1. 抑制盖波加 F4 的默认 N31 防止冻结副本时钟
        Check.True(Client110DungeonModule.SuppressDungeonClearNoticeN31(LocalDungeonCombatRules.GaeBolgF4DungeonId));

        // 2. 通过真实 LocalDungeonCombatExecutor 验证战车载具归属（owner=0x001A 非玩家 ID）击杀 109015730
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        Guid ownerId = Guid.NewGuid();
        var character = MakeCharacter(110, 5003, "GaeBolgTank", fatigue: 156);
        var account = new LocalAccountSnapshot("cloud:5003", ownerId, 1, LocalEntryPhase.Selected, [character], character);
        var assets = new LocalAssetsSnapshot(ownerId, 1, character.Id, character.Revision, []);
        store.Seed(account, assets);

        var bossRoom = new LocalDungeonRoom(0, 0, LocalDungeonCombatRules.GaeBolgPhase4BossMapId,
        [
            new(109015730u, 110, 3, BlocksRoom: true),
            new(LocalDungeonCombatRules.GaeBolgHerzMonsterCode, 110, 3, BlocksRoom: true),
            new(109015736u, 110, 3, BlocksRoom: false)
        ]);
        var def = new LocalDungeonDefinition(LocalDungeonCombatRules.GaeBolgF4DungeonId, 110, 1, 0, 0, bossRoom)
        {
            Rooms = [bossRoom],
            ResourceHash = HashA,
            UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false
        };
        var run = new LocalDungeonState(ownerId, 1, character.Id, LocalDungeonPhase.Ready, 355, [def.Id], def)
        {
            RunId = Guid.NewGuid(),
            Room = bossRoom,
            RewardLevel = 110,
            Client110SpecialLobbyEntry = true,
            InitializedRooms = ImmutableHashSet.Create((bossRoom.X, bossRoom.Y))
        };
        ushort bossActor = LocalDungeonNavigation.SceneActorBase(run);
        const ushort vehicleOwnerKey = 0x001A;
        var raw = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(raw, bossActor);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4), vehicleOwnerKey);
        var cmd = new LocalDungeonDeathCommand(bossActor, vehicleOwnerKey, raw.ToImmutableArray());

        var combat = new LocalDungeonCombatExecutor(store, new LocalGameplayRulesTests.QuestCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(), new ZeroExpCatalog(), new FoundationExecutor(), enabled: true);
        var effect = await combat.ExecuteAsync(cmd, new(ownerId, new(true, 0, null,
            ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), account)
                .Add(typeof(LocalAssetsSnapshot), assets)
                .Add(typeof(LocalDungeonState), run))), default);
        Check.True(effect.Prepared is not null, ((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason ?? "Expected vehicle kill to prepare");
        using (var prepared = effect.Prepared!)
        {
            Check.True(prepared.Commit() is null);
            var outcome = (LocalDungeonCombatOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted, outcome.Result);
            Check.Equal(LocalDungeonCombatRules.UnattributedVersion, outcome.ProvenanceVersion);
            Check.True(outcome.Run.DungeonCleared);

            // 验证持久化收据回放（ReadCommittedDeath 与 RequireActorRewardShape）均通过
            var proof = LocalDungeonCombatRules.ReadCommittedDeath(outcome.Account, outcome.Assets!, outcome.Run, bossRoom, bossActor);
            Check.True(proof.UnattributedDeath);
            Check.True(proof.DungeonCleared);
        }
    }

    private static async Task GaeBolgSharedMovieSkipReplayAndDisbandFallback()
    {
        const uint finalFloor = LocalDungeonCombatRules.GaeBolgF4DungeonId;
        await using var world = new LocalPartyWorld();
        await using var leader = new GameSession(32, new LocalPartyDungeonGuardExecutor(new SeedExecutor()));
        await using var follower = new GameSession(32, new LocalPartyDungeonGuardExecutor(new SeedExecutor()));
        GameSession[] sessions = [leader, follower];
        var store = new LocalPartyDungeonCoordinatorTests.MemoryStore();
        var coordinator = new LocalPartyDungeonCoordinator(world, store, store, store, new GaeBolgTown(),
            new GaeBolgCatalog(), peerReady: _ => true, seedSource: () => 901);
        await using var partyHost = new LocalPartyDungeonHost(world, coordinator);
        var parties = new LocalPartyModule(world, partyHost);
        var channel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new(170, 2, 600, 200, 0))
        {
            SpecialChannelId = 88
        };
        for (int i = 0; i < sessions.Length; i++)
        {
            ushort id = (ushort)(8400 + i);
            var ch = MakeCharacter(110, id, $"GbReplay{id}", fatigue: 156);
            var acc = new LocalAccountSnapshot($"cloud:{id}", sessions[i].Id, 1, LocalEntryPhase.Selected, [ch], ch);
            var ast = new LocalAssetsSnapshot(sessions[i].Id, 1, id, ch.Revision, []);
            store.Accounts[acc.Account] = new(acc, ast);
            await sessions[i].SubmitAsync(new SeedCommand(acc, ast, LocalDungeonState.Empty, LocalDungeonSettlementState.Empty, channel));
        }

        var leaderId = LocalPartyIdentity.Capture(leader, 88)!;
        var followerId = LocalPartyIdentity.Capture(follower, 88)!;
        Check.True((await world.SetAsync(leaderId, LocalPartyPreferences.Default)).Accepted);
        Check.True((await world.InviteAsync(leaderId, followerId, 0)).Accepted);
        Check.True((await world.AnswerAsync(followerId, leaderId.Character, true)).Accepted);
        Check.True((await coordinator.ExecuteAsync(leaderId, new LocalDungeonSelectCommand(finalFloor))).Accepted);
        Check.True((await coordinator.ExecuteAsync(leaderId, new LocalDungeonEnterCommand(finalFloor, true, 0))).Accepted);

        var active = coordinator.For(leaderId)!;
        var cleared = active with
        {
            Run = active.Run with { Phase = LocalDungeonPhase.Ready, DungeonCleared = true },
            Loaded = sessions.Select(s => s.Id).ToImmutableHashSet()
        };
        var reservations = new List<SessionReservation>();
        try
        {
            foreach (var owner in sessions.Append(world.Owner).OrderBy(s => s.Id))
                reservations.Add(await owner.ReserveAsync());
            var effects = reservations.Select(r =>
            {
                IModuleState state = r.Session == world.Owner
                    ? r.Snapshot.Get<LocalPartyDungeonWorldState>()! with
                    {
                        Cohorts = r.Snapshot.Get<LocalPartyDungeonWorldState>()!.Cohorts.SetItem(active.Roster.Generation, cleared)
                    }
                    : r.Snapshot.Get<LocalDungeonState>()! with { Phase = LocalDungeonPhase.Ready, DungeonCleared = true };
                return new CommandEffect("SeedCleared", new LocalPartyDungeonPublication([state]));
            }).ToArray();
            SessionCoordination.Commit(reservations, effects, () => { });
        }
        finally
        {
            foreach (var r in reservations) await r.DisposeAsync();
        }

        List<WirePacket>[] output = [[], []];
        RouteContext[] peers = [];
        peers = sessions.Select((s, idx) => new RouteContext(s, (raw, _) =>
        {
            output[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 88,
            Client110Bridge = true,
            OnlinePeers = () => peers,
            FindOnlinePeer = id => peers.FirstOrDefault(p => p.Session.Id == id),
            TrySendBatch = (frames, guard) =>
            {
                if (!guard()) return false;
                output[idx].AddRange(frames.Select(f => PacketCodec.Decode(f, TransportKind.Game, PacketDirection.ServerToClient)));
                return true;
            }
        }).ToArray();

        var pass = new PassHandler();
        var routes = Client110AdvancedDungeonModule.Routes(
            new ushort[] { 39, 42, 1645 }.Select(op => new KeyValuePair<RouteKey, IFrameHandler>(
                new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), pass)),
            () => new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero),
            parties: world, partyDungeons: coordinator).ToDictionary();

        ValueTask<RouteResult> Dispatch(int sender, ushort op, byte[] body)
        {
            var pkt = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, op, op, false, body, []);
            return parties.HandleAsync(pkt, routes[pkt.Key], peers[sender], CancellationToken.None);
        }

        await Dispatch(0, 39, []);
        foreach (var o in output) o.Clear();

        // 队员 0 先发 C1645(1) 退图，紧接着队员 1 并发补发 C1645(1)（幂等重放）
        await Dispatch(0, 1645, [1]);
        Check.True(sessions[0].Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Idle });
        Check.True(sessions[1].Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Idle });
        output[1].Clear();
        var replayResult = await Dispatch(1, 1645, [1]);
        Check.Equal("Client110GaeBolgMovieSkipped", replayResult.Outcome);
        Check.True(output[1].Any(f => f is { Class: 0, Opcode: 2361 } && BinaryPrimitives.ReadInt32LittleEndian(f.Body.AsSpan(4)) == 5));
    }

    private static async Task WeiyangPostBossChestBreakAndExitReplayFlow()
    {
        var store = new Client110BakalRaidTests.InMemoryBakalMailStore();
        Guid ownerId = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var baseWyChar = MakeCharacter(100, 5004, "WeiyangTicketSwap", fatigue: 156);
        var character = baseWyChar with
        {
            Town = 125,
            Area = 0,
            Gameplay = baseWyChar.Gameplay with
            {
                Quests = LocalQuestState.Empty with { Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(8718, 1) }
            }
        };
        var account = new LocalAccountSnapshot("cloud:5004", ownerId, 1, LocalEntryPhase.TownReady, [character], character);

        var wyDungeons = new SyntheticWeiyangDungeon();
        var wyOdd = new SyntheticWeiyangOdd();
        var wyTemplates = new SyntheticWeiyangTemplates();
        var wyRuntime = new SyntheticWeiyangRuntime();
        var generated = LocalWeiyangCompassPlanner.Generate(wyDungeons, 501, _ => 0);
        var compass = new LocalItemAsset(Guid.NewGuid(), wyTemplates.Get(501)!, 1, 48, 0,
            new(0, 0) { WeiyangCompass = generated.State }, ImmutableArray.Create(new byte[119]), []);
        var beforeAssets = new LocalAssetsSnapshot(ownerId, 1, character.Id, character.Revision, []) { Items = [compass] };
        var body1782 = new byte[18];
        body1782[13] = 2;
        var plan = LocalWeiyangEntryRules.Plan(account, beforeAssets, 0, ImmutableArray.Create(body1782),
            wyDungeons, wyRuntime, wyOdd, wyTemplates, Guid.NewGuid(), 1, now, _ => 0);

        var committedAssets = plan.Assets with
        {
            Revision = character.Revision + 1,
            AccountRevision = 1,
            Receipts = plan.Assets.Receipts.SetItem(plan.Receipt.Key, plan.Receipt with { Revision = character.Revision + 1 })
        };
        var committedAccount = LocalAssetsRules.ProposedGameplayAccount(account, beforeAssets, plan.Character, committedAssets);
        var def = plan.Entry.RunPlan.Definition;
        var bossRoom = LocalWeiyangCompletion.BossRoom(new LocalDungeonState(ownerId, 1, character.Id, LocalDungeonPhase.Ready, 246, [def.Id], def, 1)
        {
            RunId = plan.Entry.RunPlan.RunId,
            WeiyangEntry = plan.Entry
        });
        var run = new LocalDungeonState(ownerId, 1, character.Id, LocalDungeonPhase.Ready, 246, [def.Id], def, 1)
        {
            RunId = plan.Entry.RunPlan.RunId,
            WeiyangEntry = plan.Entry,
            Room = bossRoom,
            RewardLevel = 110,
            InitializedRooms = ImmutableHashSet.Create((bossRoom.X, bossRoom.Y)),
            MonsterExperienceTotals = [0, 0, 0, 0]
        };
        store.Seed(committedAccount, committedAssets);

        // 通过真实 LocalDungeonCombatExecutor 先击杀 Boss，再打破同房间非阻塞宝箱（Revision 更晚）
        var combat = new LocalDungeonCombatExecutor(store, new LocalGameplayRulesTests.QuestCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(), new ZeroExpCatalog(), new FoundationExecutor(), enabled: true);

        ushort first = LocalDungeonNavigation.ActorBase(run);
        ushort bossActor = first;
        ushort chestActor = checked((ushort)(first + 1));

        async Task<(LocalAccountSnapshot, LocalAssetsSnapshot, LocalDungeonState)> KillActor(
            ushort actor, LocalAccountSnapshot acc, LocalAssetsSnapshot ast, LocalDungeonState r)
        {
            var raw = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(raw, actor);
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4), acc.Selected!.Id);
            var effect = await combat.ExecuteAsync(new LocalDungeonDeathCommand(actor, acc.Selected.Id, raw.ToImmutableArray()),
                new(ownerId, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                    .Add(typeof(LocalAccountSnapshot), acc)
                    .Add(typeof(LocalAssetsSnapshot), ast)
                    .Add(typeof(LocalDungeonState), r))), default);
            Check.True(effect.Prepared is not null, ((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason ?? $"Expected kill for actor {actor}");
            using (var prepared = effect.Prepared!)
            {
                Check.True(prepared.Commit() is null);
                var outcome = (LocalDungeonCombatOutcome)prepared.Success.Outcome!;
                Check.Equal(LocalDungeonCombatStatus.Accepted, outcome.Result);
                return (outcome.Account, outcome.Assets!, outcome.Run);
            }
        }

        // 1) 同帧到达的非阻塞对象 Boss-cleanup 上报（owner=FFFF, body[68]=1）会进入 PendingBossCleanup，
        // 2) 随后击杀 Boss 提交通关收据 (bossRev)，
        // 3) 随后 DrainCleanup 提交该非阻塞对象死亡收据 (chestRev > bossRev)。
        var chestRaw = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(chestRaw, chestActor);
        BinaryPrimitives.WriteUInt16LittleEndian(chestRaw.AsSpan(4), ushort.MaxValue);
        chestRaw[68] = 1;
        var deferredChest = (LocalDungeonCombatOutcome)(await combat.ExecuteAsync(
            new LocalDungeonDeathCommand(chestActor, ushort.MaxValue, chestRaw.ToImmutableArray()),
            new(ownerId, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), committedAccount)
                .Add(typeof(LocalAssetsSnapshot), committedAssets)
                .Add(typeof(LocalDungeonState), run))), default)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Deferred, deferredChest.Result);
        run = deferredChest.Run;

        (committedAccount, committedAssets, run) = await KillActor(bossActor, committedAccount, committedAssets, run);
        Check.True(run.DungeonCleared);
        long bossRev = committedAssets.Receipts[LocalDungeonCombatRules.DeathKey(run, bossRoom, bossActor)].Revision;

        var drainEffect = await combat.ExecuteAsync(new LocalDungeonDrainCleanupCommand(run.RunId, chestActor),
            new(ownerId, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), committedAccount)
                .Add(typeof(LocalAssetsSnapshot), committedAssets)
                .Add(typeof(LocalDungeonState), run))), default);
        Check.True(drainEffect.Prepared is not null, ((LocalDungeonCombatOutcome?)drainEffect.Outcome)?.Reason ?? "Expected pending cleanup to drain");
        using (var drainPrepared = drainEffect.Prepared!)
        {
            Check.True(drainPrepared.Commit() is null);
            var drainOutcome = (LocalDungeonCombatOutcome)drainPrepared.Success.Outcome!;
            Check.Equal(LocalDungeonCombatStatus.Accepted, drainOutcome.Result);
            committedAccount = drainOutcome.Account;
            committedAssets = drainOutcome.Assets!;
            run = drainOutcome.Run;
        }
        long chestRev = committedAssets.Receipts[LocalDungeonCombatRules.DeathKey(run, bossRoom, chestActor)].Revision;
        Check.True(chestRev > bossRev, "Post-boss non-blocking cleanup death must have a later receipt revision than the boss");

        // 1. LocalWeiyangCompletion.RequireClear 必须通过（不因宝箱 Revision 更晚误拒）
        Check.Equal(bossActor, LocalWeiyangCompletion.RequireClear(committedAccount, committedAssets, run));

        // 2. ExitWisdomAsync 正常处理图内预约换票 C72(1, 1, 1)，且幂等支持重放与 [1,3,1] 外层确认
        var executor = new LocalDungeonSettlementExecutor(store, store, new StubReturnExecutor(), timeProvider: new FixedTimeProvider(now));
        var firstExit = (LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(
            new LocalDungeonSettlementExitCommand(1, 1, [1, 1, 1]) { WeiyangReservedReturn = true },
            new(ownerId, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), committedAccount)
                .Add(typeof(LocalAssetsSnapshot), committedAssets)
                .Add(typeof(LocalDungeonState), run))),
            default)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.Exited, firstExit.Result);
        Check.True(firstExit.Settlement!.WeiyangExit);
        Check.True(firstExit.Settlement.WeiyangReservedReturn);
        Check.Equal((byte)1,firstExit.Settlement.ExitOption!.Value);

        // 重发同 body [1,1,1] 返回 ExitReplay
        var replay = (LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(
            new LocalDungeonSettlementExitCommand(1, 1, [1, 1, 1]),
            new(ownerId, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), firstExit.Account)
                .Add(typeof(LocalAssetsSnapshot), firstExit.Assets!)
                .Add(typeof(LocalDungeonState), firstExit.Run)
                .Add(typeof(LocalDungeonSettlementState), firstExit.Settlement!))),
            default)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.ExitReplay, replay.Result);
        Check.True(replay.Settlement!.WeiyangReservedReturn);

        // 外层确认 [1,3,1] 静默返回 ExitConfirmed
        var confirmed = (LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(
            new LocalDungeonSettlementExitCommand(1, 3, [1, 3, 1]),
            new(ownerId, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), firstExit.Account)
                .Add(typeof(LocalAssetsSnapshot), firstExit.Assets!)
                .Add(typeof(LocalDungeonState), firstExit.Run)
                .Add(typeof(LocalDungeonSettlementState), firstExit.Settlement!))),
            default)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.ExitConfirmed, confirmed.Result);

        // 冲突选项 [1,2,1] 拒绝
        var conflict = (LocalDungeonSettlementOutcome)(await executor.ExecuteAsync(
            new LocalDungeonSettlementExitCommand(1, 2, [1, 2, 1]),
            new(ownerId, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), firstExit.Account)
                .Add(typeof(LocalAssetsSnapshot), firstExit.Assets!)
                .Add(typeof(LocalDungeonState), firstExit.Run)
                .Add(typeof(LocalDungeonSettlementState), firstExit.Settlement!))),
            default)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.Rejected, conflict.Result);
        // Cancelling the reserved selector in channel 69 returns the player through the existing C35 barrier.
        var lobbyAccount = firstExit.Account with { Phase = LocalEntryPhase.Selected };
        store.Seed(lobbyAccount, firstExit.Assets!);
        var cancelStates = ImmutableDictionary<Type, IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot), lobbyAccount).Add(typeof(LocalAssetsSnapshot), firstExit.Assets!)
            .Add(typeof(LocalDungeonState), LocalDungeonState.Empty)
            .Add(typeof(LocalDungeonSettlementState), firstExit.Settlement with { WeiyangSelectorPrepared = true })
            .Add(typeof(LocalChannelState), new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,2,600,300,5)){SpecialChannelId=69});
        var cancellation = await new LocalRevivalExecutor(store, new FoundationExecutor()).ExecuteAsync(
            new LocalDungeonSelectionReturnCommand(), new(ownerId, new(true, 0, null, cancelStates)), default);
        using var cancelWrite = cancellation.Prepared!;
        Check.True(cancelWrite is not null && cancelWrite.Commit() is null);
        var cancelled = (LocalRevivalOutcome)cancelWrite!.Success.Outcome!;
        Check.True(cancelled.CancelledSelector && cancelled.Recovery is { SelectorOnly:true,WeiyangChannel:true });
        Check.True(cancelled.Recovery!.Current(cancelled.Account));
        Check.True(cancelled.StateChanges.Contains(LocalDungeonSettlementState.Empty));
    }

    private static LocalCharacter MakeCharacter(byte level, ushort id, string name, ushort fatigue)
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
        var baseChar = new LocalCharacter(id, 0, name, 0, level, 1, 0,
            stats, 126, 2, 200, 200, 0, 1, HashA);
        var progression = LocalProgressionState.Empty with
        {
            Hp = 10000,
            Mp = 8000,
            Fatigue = fatigue,
            FatigueDay = 20261208
        };
        return baseChar with
        {
            Gameplay = LocalSkillBuilds.ApplyProgression(
                baseChar.Gameplay with { Initialized = true },
                progression)
        };
    }

    private sealed record SeedCommand(params IModuleState[] States) : SessionCommand;

    private sealed class SeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.States.ToImmutableArray())))
                : ValueTask.FromResult(new CommandEffect("Noop", new SeedOutcome([])));
    }

    private sealed class SeedWrapExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.States.ToImmutableArray())))
                : inner.ExecuteAsync(command, context, token);
    }

    private sealed record SeedOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class PassHandler : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult("Pass", null));
    }

    private sealed class StubReturnExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is LocalDungeonReturnCommand)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var ast = context.Snapshot.Get<LocalAssetsSnapshot>()!;
                return ValueTask.FromResult(new CommandEffect("LocalRevival",
                    new LocalRevivalOutcome(LocalRevivalStatus.Returned, acc, ast, LocalDungeonState.Empty, Apply: true)));
            }
            return ValueTask.FromResult(new CommandEffect("Ignored"));
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
        public override long GetTimestamp() => utcNow.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private sealed class ZeroExpCatalog : ILocalDungeonExperienceCatalog
    {
        public string Hash => HashE;
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 0;
    }

    private sealed class GaeBolgTown : ILocalTownRoutes
    {
        public int? DungeonGate(ushort town, ushort area) => town == 170 && area == 2 ? 355 : null;
        public bool IsRoom(ushort town, ushort area) => false;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => false;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => false;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
    }

    private sealed class GaeBolgCatalog : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate, byte level) => gate == 355 ? [100003325] : [];
        public LocalDungeonDefinition? Get(int gate, uint id, byte level)
        {
            if (gate != 355 || id != 100003325) return null;
            var room = new LocalDungeonRoom(0, 0, 100008824, []);
            return new(id, 110, 1, 0, 0, room) { Rooms = [room], MaximumPartyMembers = 4 };
        }
    }

    private sealed class SyntheticWeiyangDungeon : ILocalWeiyangDungeonCatalog
    {
        private static LocalWeiyangDungeonSource Source => new("fixture", HashA);
        public string Hash => HashA;
        public ImmutableArray<LocalWeiyangCompassTemplate> Compasses => [new(501, 201, 1, 0, 1, [], Source)];
        public ImmutableArray<LocalWeiyangFloorResource> Floors => [new(1, 1, 0, 0, [], Compasses, [new(1, [new(0, 1)])], Source, Source)];
        public ImmutableArray<LocalWeiyangDungeonResource> Dungeons =>
        [
            new(201, "weiyang-post-boss-chest", 100, 100, 1, 1, 1, 1, 0, 1, true,
                [new(0, 100, 3, 1, "BBFFEE",
                    [new("map", 0, 0, [new(11, [new(100, 200, 0)], "", Source)]),
                     new("map", 1, 0, [new(12, [new(100, 200, 0)], "", Source)]),
                     new("boss", 2, 0, [new(13, [new(100, 200, 0)], "9 1 0 100 200 0 1 1 `[fixed]` `[boss]`", Source)])],
                    [new(0, 0)], [new(2, 0)])],
                ImmutableDictionary<string, int>.Empty,
                ImmutableDictionary<string, ImmutableArray<uint>>.Empty,
                [], Source, new('B', 64))
        ];
        public ImmutableArray<LocalWeiyangBuffResource> Buffs => [new(0, "None", [], Source)];
        public LocalWeiyangFloorResource? GetFloor(byte floor) => Floors.FirstOrDefault(f => f.Number == floor);
        public LocalWeiyangCompassTemplate? GetCompassTemplate(uint item) => Compasses.FirstOrDefault(c => c.ItemId == item);
        public LocalWeiyangDungeonResource? GetDungeonResource(uint dungeon) => Dungeons.FirstOrDefault(d => d.Id == dungeon);
        public LocalWeiyangDropResources? GetDropResources(byte floor) => null;
        public LocalWeiyangBuffResource? GetBuff(int id) => Buffs.FirstOrDefault(b => b.Id == id);
    }

    private sealed class SyntheticWeiyangOdd : ILocalWeiyangOddCatalog
    {
        private static LocalWeiyangOddSource Source => new("fixture", HashA);
        public LocalWeiyangOddTemplate? GetTemplate(uint item) => null;
        public LocalWeiyangOddOptionDefinition? GetOption(string key, string slot) => null;
        public LocalWeiyangOddOptionResources GetOptionResources() => new(10, 1500, ImmutableDictionary<(string, string), LocalWeiyangOddOptionDefinition>.Empty, Source);
        public LocalWeiyangOddFloorPool? GetFloorPool(int floor) => null;
        public LocalWeiyangOddCompoundResources GetCompoundResources() => new([], [], [], [], [], [], [], [], [], [], Source);
        public LocalWeiyangOddSealResources GetSealResources() => throw new InvalidOperationException();
        public LocalWeiyangOddDisjointResources GetDisjointResources() => throw new InvalidOperationException();
    }

    private sealed class SyntheticWeiyangTemplates : ILocalWeiyangAssetCatalog
    {
        public LocalItemTemplate? Get(uint id) => id == 501
            ? new(id, LocalItemKind.WeiyangCompass, 0, 99, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, HashA)
            {
                WeaponQualification = LocalWeaponQualification.None,
                Weiyang = new(0, 2, "", 1, 201)
            }
            : null;
    }

    private sealed class SyntheticWeiyangRuntime : ILocalWeiyangRuntimeCatalog
    {
        public LocalWeiyangStaticProjection GetStaticProjection(uint id, byte maze)
        {
            var start = new LocalDungeonRoom(0, 0, 11, [], 1);
            var middle = new LocalDungeonRoom(1, 0, 12, [], 5);
            // Boss 房同时含唯一阻塞 Boss (Type=3, BlocksRoom=true) 与非阻塞静态宝箱 (Type=0, BlocksRoom=false)
            var boss = new LocalDungeonRoom(2, 0, 13, [new(9, 100, 3, BlocksRoom: true), new(12, 100, 0, BlocksRoom: false)], 4);
            return new(new('B', 64), new LocalDungeonDefinition(id, 100, 0, 2, 0, start)
            {
                BasisLevel = 100,
                Difficulty = 1,
                EntryFatigueCost = 1,
                RoomFatigueCost = 0,
                DisableClearReward = true,
                MazeIndex = maze,
                ResourceHash = new('D', 64),
                Rooms = [start, middle, boss]
            });
        }
        public bool IsKnownMonster(uint code) => code is 9 or 12;
        public int Prepare() => 1;
    }
}
