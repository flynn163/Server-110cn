using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110AdvancedAndNoblesseTests
{
    internal static async Task MeisterClearRetryAfterFailedNotice()
    {
        await using var session = new GameSession(64, new SeedExecutor());
        var hero = MakeTestCharacter(110, 140, 2);
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1,
            LocalEntryPhase.TownReady, [hero], hero);
        var room = new LocalDungeonRoom(0, 0, 400004388, [new(407003879, 110, 3)]);
        var definition = new LocalDungeonDefinition(Client110AdvancedDungeonModule.MeisterPhase2DungeonId, 110, 0, 0, 0, room)
        { Rooms = [room], ResourceHash = SampleHash };
        // This test starts at the already committed clear and exercises its projection failure/retry boundary.
        var run = new LocalDungeonState(session.Id, 1, hero.Id, LocalDungeonPhase.Ready, 323, [definition.Id], definition)
        {
            RunId = Guid.NewGuid(), Room = room, ActorFirst = 402, DungeonCleared = true,
            DeadActors = ImmutableHashSet.Create<ushort>(402)
        };
        await session.SubmitAsync(new SeedStateCommand(account,
            new LocalAssetsSnapshot(session.Id, 1, hero.Id, hero.Revision, []), run));

        bool failGridNotice = true;
        var context = new RouteContext(session, (raw, _) =>
        {
            var packet = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
            if (failGridNotice && packet is { Class: 0, Opcode: Client110AdvancedDungeonPackets.MeisterClearedGridsNoticeOpcode })
            {
                failGridNotice = false;
                throw new IOException("Injected grid notification send failure");
            }
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { ChannelId = 1, Client110Bridge = true };
        var inner = new DelegateHandler((_, _) => ValueTask.FromResult(new RouteResult("LocalDungeonCombatReplay")));
        var now = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
        var weeklyStore = new InMemoryClient110AdvancedDungeonStore();
        long week = Client110AdvancedDungeonWeeklyRules.CurrentWeek(now);
        async Task<byte> ReadRewardUsageAsync() => Client110AdvancedDungeonWeeklyRules.ReadUsage(
            await weeklyStore.ReadWeeklyAsync(account.Account, default),
            week, hero.Id, definition.Id).RewardUsed;
        var routes = Client110AdvancedDungeonModule.Routes(
            [new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 39), inner)],
            clock: () => now,
            itemTemplates: new FakeMeisterItemTemplates(),
            advancedStore: weeklyStore).ToDictionary(row => row.Key, row => row.Value);
        var handler = routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 39)];
        var request = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 39, 1, false, [], []);
        bool failed = false;
        try { await handler.HandleAsync(request, context, default); }
        catch (IOException error) when (error.Message == "Injected grid notification send failure") { failed = true; }
        Check.True(failed, "Fixture must reach the injected notification failure");
        Check.Equal((byte)0, await ReadRewardUsageAsync());

        await handler.HandleAsync(request with { Sequence = 2 }, context, default);
        Check.Equal((byte)1, await ReadRewardUsageAsync());
        await handler.HandleAsync(request with { Sequence = 3 }, context, default);
        Check.Equal((byte)1, await ReadRewardUsageAsync());
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.IsEmpty,
            "The native reward card owns item delivery");
    }

    internal static async Task AdvancedClearCardSkipAndAutoFreeCardEmitN261()
    {
        var now = new DateTimeOffset(2026, 12, 5, 13, 0, 0, TimeSpan.Zero);
        var clock = new TestSettlementClock(now);
        // 1. 机械七战神 2 阶段 (400001392) / 毁坏的寂静城 (100002627) / 贵族机要：暮色 (100003315)
        //    PVF 声明 [result board] 0 + [set enable eplp button] (0=0,1=0,2=1)：
        //    C1426 必须返回 Allowed -> N261([9]) 以解锁 ResultUI+0x1488 并点亮 F12 返回城镇！
        foreach (uint dungeonId in new[]
        {
            Client110AdvancedClearCards.MeisterPhase2DungeonId,
            Client110AdvancedClearCards.DcodDungeonId,
            Client110AdvancedClearCards.NoblesseSemiDungeonId
        })
        {
            var (status, rechallenge, n261Bytes) = await RunCardSkipAsync(dungeonId, clock);
            Check.Equal(LocalDungeonSettlementStatus.CardSkipObserved, status);
            Check.Equal(LocalDungeonRechallengeStatus.Allowed, rechallenge);
            Check.Equal(1, n261Bytes.Length);
            Check.Equal((byte)9, n261Bytes[0]);
        }

        // 2. 白云溪谷 (100003312) / 索利达里斯 (100003318) 仅允许返回城镇：
        //    C1426 必须返回 EntryCostUnavailable -> N261([5])！
        foreach (uint dungeonId in new[]
        {
            Client110AdvancedClearCards.WhiteCloudValleyDungeonId,
            Client110AdvancedClearCards.SolidarisDungeonId
        })
        {
            var (status, rechallenge, n261Bytes) = await RunCardSkipAsync(dungeonId, clock);
            Check.Equal(LocalDungeonSettlementStatus.CardSkipObserved, status);
            Check.Equal(LocalDungeonRechallengeStatus.EntryCostUnavailable, rechallenge);
            Check.Equal(1, n261Bytes.Length);
            Check.Equal((byte)5, n261Bytes[0]);
        }

        // 3. 普通白图（如 100003306）C1426 保持 Rechallenge=null（100 级与普通本零回归）
        var (plainStatus, plainRechallenge, plainN261) = await RunCardSkipAsync(100003306u, clock);
        Check.Equal(LocalDungeonSettlementStatus.CardSkipObserved, plainStatus);
        Check.Equal((LocalDungeonRechallengeStatus?)null, plainRechallenge);
        Check.Equal(0, plainN261.Length);

        // 4. 超时自动翻牌 (AutoFreeCard) 110CN 投影必须补发 N261([9])（修复寂静城/机械七战神超时翻牌卡死）
        {
            var room = new LocalDungeonRoom(0, 0, 100003670u, [new(407003879, 110, 3)]);
            var definition = new LocalDungeonDefinition(Client110AdvancedClearCards.DcodDungeonId, 110, 0, 0, 0, room)
            { Rooms = [room], ResourceHash = SampleHash, DisableClearReward = false, UsesOrdinaryRewards = true };
            var hero = MakeTestCharacter(110, 140, 2);
            var runId = Guid.NewGuid();
            var run = new LocalDungeonState(Guid.NewGuid(), 1, hero.Id, LocalDungeonPhase.Ready, 328, [definition.Id], definition)
            {
                RunId = runId, Room = room, ActorFirst = 402, DungeonCleared = true,
                DeadActors = ImmutableHashSet.Create<ushort>(402)
            };
            var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, run.Owner, 1, LocalEntryPhase.TownReady, [hero], hero);
            var assets = new LocalAssetsSnapshot(run.Owner, 1, hero.Id, hero.Revision, []);
            var settlement = new LocalDungeonSettlementState(run.Owner, 1, hero.Id, runId, 402, ResultSent: true, LayoutSent: true, EmptyCardRevealed: true);
            var outcome = new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.FreeCard, account, run, settlement, assets, null, true)
            {
                Rechallenge = LocalDungeonSettlementRules.Rechallenge(hero, assets, definition, now)
            };
            Check.Equal(LocalDungeonRechallengeStatus.Allowed, outcome.Rechallenge);

            await using var session = new GameSession(64, new SeedExecutor());
            var frames = new List<WirePacket>();
            var records = new List<string>();
            var ctx = new RouteContext(session, (raw, _) =>
            {
                frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (name, detail) =>
            {
                records.Add($"{name}:{detail}");
                return ValueTask.CompletedTask;
            }) { Client110Bridge = true };
            await Client110DungeonModule.ProjectFreeCardAsync(outcome, ctx, 0, default);
            await Client110DungeonModule.SendRechallengeIfPresentAsync(outcome, ctx, 0, default);
            var n261 = frames.Single(p => p.Class == 0 && p.Opcode == LocalDungeonSettlementPackets.RechallengeNotification);
            Check.Equal(1, n261.Body.Length);
            Check.Equal((byte)9, n261.Body[0]);
            Check.True(records.Any(r => r.StartsWith("Client110DungeonSettlementRechallenge:", StringComparison.Ordinal) && r.Contains("state=9")),
                "N261 emission should record structured diagnostic event");
        }
    }

    private static async Task<(LocalDungeonSettlementStatus Status, LocalDungeonRechallengeStatus? Rechallenge, byte[] N261Bytes)>
        RunCardSkipAsync(uint dungeonId, TimeProvider clock)
    {
        var hero = MakeTestCharacter(110, 140, 2);
        var store = new LocalPartyDungeonCoordinatorTests.MemoryStore();
        var executor = new LocalDungeonSettlementExecutor(store, store, new SeedExecutor(), timeProvider: clock);
        await using var session = new GameSession(64, executor);
        var room = new LocalDungeonRoom(0, 0, 400004388u, [new(407003879, 110, 3)]);
        var definition = new LocalDungeonDefinition(dungeonId, 110, 0, 0, 0, room)
        { Rooms = [room], ResourceHash = SampleHash, DisableClearReward = false, UsesOrdinaryRewards = true };
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1, LocalEntryPhase.TownReady, [hero], hero);
        var assets = new LocalAssetsSnapshot(session.Id, 1, hero.Id, hero.Revision, []);
        store.Accounts[account.Account] = new(account, assets);
        var runId = Guid.NewGuid();
        var run = new LocalDungeonState(session.Id, 1, hero.Id, LocalDungeonPhase.Ready, 323, [dungeonId], definition)
        {
            RunId = runId, Room = room, ActorFirst = 402, DungeonCleared = true,
            DeadActors = ImmutableHashSet.Create<ushort>(402)
        };
        var settlement = new LocalDungeonSettlementState(session.Id, 1, hero.Id, runId, 402, ResultSent: true, LayoutSent: true, EmptyCardRevealed: true);
        await session.SubmitAsync(new SeedStateCommand(account, assets, run, settlement));

        var response = await session.SubmitAsync(new LocalDungeonCardSkipCommand());
        var outcome = (LocalDungeonSettlementOutcome)response.Outcome!;
        var frames = new List<WirePacket>();
        var ctx = new RouteContext(session, (raw, _) =>
        {
            frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var req = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1426, 7, false, [], []);
        await Client110DungeonModule.ProjectSettlementAsync(req, new LocalDungeonCardSkipCommand(), outcome, ctx, null, default);
        var n261 = frames.FirstOrDefault(p => p.Class == 0 && p.Opcode == LocalDungeonSettlementPackets.RechallengeNotification);
        return (outcome.Result, outcome.Rechallenge, n261?.Body ?? []);
    }

    private sealed class TestSettlementClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
