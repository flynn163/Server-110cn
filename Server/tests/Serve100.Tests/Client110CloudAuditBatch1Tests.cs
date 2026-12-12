using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110CloudAuditBatch1Tests
{
    private static string Hash => new('A', 64);

    public static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("A1 C1758 return persistence failures preserve inner MySQL diagnostics in outcome reason",
            ReturnPersistenceFailurePreservesInnerDiagnosticsAsync);
        yield return ("A3 C120 special lobby ready allows friend list projection while keeping write gates intact",
            FriendListAllowedDuringSpecialLobbyReadyAsync);
        yield return ("A7 C18 settlement material consume is silenced without debit while real rejections stay logged",
            SettlementMaterialConsumeSilencedWithoutDebitAsync);
        yield return ("A7 C943 and C585 unknown subtypes observe quietly on 110CN without altering 100CN behavior",
            Client110ReportNoiseReductionPreserves100BehaviorAsync);
        yield return ("Cloud log audit C2055 routine acknowledgements retain the native response while failures remain visible",
            ReturnMissionSuccessfulDiagnostics);
        yield return ("Cloud log audit C18 discard records an error only for failed operations",
            DiscardOutcomeDiagnostics);
        yield return ("Cloud log audit channel69 C15 acknowledges the Weiyang return handshake without admitting a dungeon",
            WeiyangC15AfterReturn);
    }

    public static IEnumerable<(string Name, Func<Task> Run)> MySqlCases()
    {
        yield return ("A1 MySQL C1758 guild coin award succeeds with populated local_guild_progress BLOB and respects guardian level cap",
            ReturnGuildCoinAwardWithPopulatedGuildProgressMySqlAsync);
    }

    private static async Task ReturnPersistenceFailurePreservesInnerDiagnosticsAsync()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero));
        var assetsStore = new Client110BakalRaidTests.InMemoryBakalMailStore();
        var failingReturnStore = new FailingReturnStore();
        var executor = new Client110ReturnExecutor(assetsStore, failingReturnStore, BuildReturnCatalog(), new SeedExecutor(), clock);
        await using var session = new GameSession(16, executor);

        var character = ReadyCharacter(62, "ReturnTester");
        var account = new LocalAccountSnapshot("cloud:37", session.Id, 1, LocalEntryPhase.TownReady, [character], character);
        var assets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []);
        assetsStore.Seed(account, assets);
        await session.SubmitAsync(new Seed(account, assets));

        var inner = new InvalidOperationException("Cannot create a JSON value from a string with CHARACTER SET 'binary'.");
        var wrapped = new LocalEntryPersistenceException("ReturnPrepare", inner);
        wrapped.Data["MySqlErrorNumber"] = 3144;
        failingReturnStore.NextFailure = wrapped;

        var effect = await session.SubmitAsync(new Client110ReturnCommand(1, Client110ReturnOperation.OpenPanel, 0));
        var outcome = (Client110ReturnOutcome)effect.Outcome!;
        Check.True(!outcome.Accepted);
        Check.True(outcome.Reason is not null
            && outcome.Reason.Contains("ReturnPrepare", StringComparison.Ordinal)
            && outcome.Reason.Contains("MySql#3144", StringComparison.Ordinal)
            && outcome.Reason.Contains("CHARACTER SET 'binary'", StringComparison.Ordinal));

        failingReturnStore.NextFailure = new LocalEntryPersistenceException("ReturnPrepare", new IOException("disk full"));
        var generic = (Client110ReturnOutcome)(await session.SubmitAsync(
            new Client110ReturnCommand(2, Client110ReturnOperation.OpenPanel, 0))).Outcome!;
        Check.True(!generic.Accepted);
        Check.True(generic.Reason is not null
            && generic.Reason.Contains("ReturnPrepare", StringComparison.Ordinal)
            && generic.Reason.Contains("IOException", StringComparison.Ordinal)
            && generic.Reason.Contains("disk full", StringComparison.Ordinal));
    }

    private static async Task ReturnGuildCoinAwardWithPopulatedGuildProgressMySqlAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        await MySqlCounterTests.ExecuteAsync(fixture.Factory, CloudAccountSchema.CreateSql, token);

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero));
        var store = new MySqlStateStore(lease, clock);
        var guildState = new Client110GuildStateStore(persistence: store);
        var guildDefinition = new LocalGuildDefinition(1, Hash);
        store.BindGuildDefinition(guildDefinition);

        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var register = db.CreateCommand();
            register.CommandText = """
                INSERT INTO accounts(account,password_salt,password_hash,iterations,created_utc)
                VALUES('before_return',RANDOM_BYTES(32),RANDOM_BYTES(32),600000,UTC_TIMESTAMP(6))
                """;
            Check.Equal(1, await register.ExecuteNonQueryAsync(token));
        }

        var catalog = BuildReturnCatalog();
        await store.InitializeClient110ReturnAsync(catalog, cloudEnabled: true, token);

        var executor = new Client110ReturnExecutor(store, store, catalog, new SeedExecutor(), clock);
        await using var session = new GameSession(32, executor);
        var account = MySqlLocalEntryTests.Commit(await store.PrepareLoginAsync(session.Id, "cloud:1", token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.CharacterList }, false, token));
        var template = new LocalCharacterTemplate(0, new(ImmutableDictionary<string, long>.Empty.Add("Hp", 250)), Hash);
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "公会归来者", template, 100, token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single() }, false, token));
        var character = account.Selected! with
        {
            Level = 110,
            Gameplay = account.Selected.Gameplay with
            {
                Initialized = true,
                Progression = account.Selected.Gameplay.Progression with { Hp = 250 }
            }
        };
        var assets = await store.ReadAssetsAsync(account, token);
        var withGold = LocalAssetsRules.PlanChange(account, assets, [], [], new(Gold: 1 - assets.Gold));
        using (var initial = await store.PrepareGameplayChangeAsync(account, assets, character, withGold, token))
        {
            initial.Commit();
            account = initial.ProposedAccount;
            assets = initial.ProposedAssets;
        }
        using (var founding = await store.PrepareGuildCreateAsync(account, assets, "LiveProgressGuild", guildDefinition, token))
        {
            founding.Commit();
            account = founding.ProposedAccount;
            assets = founding.ProposedAssets;
        }

        uint guildId = account.Selected!.Gameplay.Guild!.Id;
        ushort memberId = account.Selected.Id;
        var progress = LocalGuildProgressState.Empty(guildId) with
        {
            Revision = 1,
            Guardian = new LocalGuildGuardianProgress(Level: 2, UpgradeEndsAt: 0)
        };
        await using (var db = await fixture.Factory.OpenAsync(token))
        {
            using var insertProgress = db.CreateCommand();
            insertProgress.CommandText = "INSERT INTO local_guild_progress(guild_id,revision,state_json) VALUES(@guild,@rev,@state)";
            insertProgress.Parameters.AddWithValue("@guild", (long)guildId);
            insertProgress.Parameters.AddWithValue("@rev", progress.Revision);
            insertProgress.Parameters.AddWithValue("@state", JsonSerializer.SerializeToUtf8Bytes(progress));
            Check.Equal(1, await insertProgress.ExecuteNonQueryAsync(token));
        }

        // Seed coins right at Level-1 cap: only when CONVERT(p.state_json USING utf8mb4) extracts Guardian.Level==2
        // does the Level-2 cap permit awarding +500 guild coins without throwing MySQL 3144 or falsely capping at Level 1.
        uint level1Cap = Client110GuildRules.GetGuildCoinCap(1);
        Check.True(Client110GuildRules.GetGuildCoinCap(2) >= level1Cap + 500u);
        guildState.Mutate(guildId, clock.Now, guild =>
            Client110GuildStateStore.EnsureMember(guild, memberId, account.Selected.Name, clock.Now).GuildCoin = level1Cap);

        await session.SubmitAsync(new Seed(account, assets), token);
        var projected = (Client110ReturnOutcome)(await session.SubmitAsync(
            new Client110ReturnCommand(1, Client110ReturnOperation.Project, 0), token)).Outcome!;
        Check.True(projected.Accepted);

        var claimed = (Client110ReturnOutcome)(await session.SubmitAsync(
            new Client110ReturnCommand(2, Client110ReturnOperation.ClaimMission, 203), token)).Outcome!;
        Check.True(claimed.Accepted, claimed.Reason ?? "Expected C1758 guild coin claim to succeed");
        Check.Equal(500u, claimed.GuildCoins);

        var cold = new MySqlStateStore(lease, clock);
        await cold.InitializeClient110ReturnAsync(catalog, cloudEnabled: true, token);
        uint persistedCoins = new Client110GuildStateStore(persistence: cold).Read(guildId, clock.Now,
            guild => guild.Members[memberId].GuildCoin);
        Check.Equal(level1Cap + 500u, persistedCoins);
        Check.True((await cold.ReadClient110ReturnAsync(session.Snapshot.Get<LocalAccountSnapshot>()!, token))
            .State!.ClaimedMissions.Contains(203));
    }

    private static async Task FriendListAllowedDuringSpecialLobbyReadyAsync()
    {
        var store = new MemoryFriendStore();
        var module = new Client110FriendModule();
        await using var session = new GameSession(16, new LocalClient110FriendExecutor(store, store, store, new SeedExecutor()));

        var target = ReadyCharacter(10, "LobbyFriend");
        store.SetTarget(target);
        var friendIdentity = LocalClient110FriendIdentity.From(1, store.Targets[target.Id].Account, target);
        var self = ReadyCharacter(58, "SpecialHero");
        self = self with { Gameplay = self.Gameplay with { Client110Friends = [friendIdentity] } };
        var account = new LocalAccountSnapshot("cloud:33", session.Id, 13, LocalEntryPhase.Selected, [self], self);
        var assets = new LocalAssetsSnapshot(session.Id, 13, self.Id, self.Revision, []);
        var specialChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, new(78, 0, 536, 368, 0))
        {
            SpecialChannelId = 69,
            SelectionGeneration = 1,
            PendingPlacement = true
        };
        store.Seed(account, assets);
        await session.SubmitAsync(new Seed(account, assets, [specialChannel]));

        var frames = new List<WirePacket>();
        var recorded = new List<(string Outcome, string? Detail)>();
        var context = new RouteContext(session,
            (raw, _) =>
            {
                frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (outcome, detail) =>
            {
                recorded.Add((outcome, detail));
                return ValueTask.CompletedTask;
            })
        { Client110Bridge = true };

        var entry = module.WrapEntry(new StaticHandler(new RouteResult("LocalEntrySpecialLobbyReady")));
        var entryResult = await entry.HandleAsync(GamePacket(120, []), context, CancellationToken.None);
        Check.Equal("LocalEntrySpecialLobbyReady", entryResult.Outcome);
        Check.True(recorded.All(item => item.Outcome != "Client110FriendEntryRejected"),
            "SpecialLobbyReady friend list projection must not be rejected");
        Check.Equal(1, frames.Count);
        Check.Equal(Client110FriendPackets.ListNoticeOpcode, frames[0].Opcode);

        // Mutations (Add/Remove) still enforce town/lobby placement readiness when PendingPlacement is true.
        var addEffect = await session.SubmitAsync(new LocalClient110FriendCommand(LocalClient110FriendAction.Add, 1, "LobbyFriend"));
        var addOutcome = (LocalClient110FriendOutcome)addEffect.Outcome!;
        Check.Equal(LocalClient110FriendStatus.Rejected, addOutcome.Status);

        // Unready channel (Ready == false) still rejects List.
        await session.SubmitAsync(new Seed(account, assets, [specialChannel with { Ready = false }]));
        var unreadyList = (LocalClient110FriendOutcome)(await session.SubmitAsync(
            new LocalClient110FriendCommand(LocalClient110FriendAction.List, 1))).Outcome!;
        Check.Equal(LocalClient110FriendStatus.Rejected, unreadyList.Status);
    }

    private static async Task SettlementMaterialConsumeSilencedWithoutDebitAsync()
    {
        var probeStore = new RejectOnAccessAssetsStore();
        var items = new ClearCubeItemTemplates();
        var catalog = new Client110EquipmentCatalogStub();
        var commerceExecutor = new LocalCommerceExecutor(probeStore, catalog, items, new SeedExecutor());
        var routerExecutor = new SeedAndDelegateExecutor(commerceExecutor);
        await using var session = new GameSession(16, routerExecutor);

        var character = ReadyCharacter(22, "SettleHero");
        var account = new LocalAccountSnapshot("cloud:16", session.Id, 1, LocalEntryPhase.TownReady, [character], character);
        var assets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []);
        var room = new LocalDungeonRoom(1, 0, 100008763, []);
        var definition = new LocalDungeonDefinition(100003305, 110, 0, 1, 0, room) { ResourceHash = Hash };
        var run = new LocalDungeonState(session.Id, 1, character.Id, LocalDungeonPhase.Ready, 350, [100003305], definition)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            InitializedRooms = ImmutableHashSet.Create(((byte)1, (byte)0))
        };
        var settlement = new LocalDungeonSettlementState(session.Id, 1, character.Id, run.RunId, 402);
        await session.SubmitAsync(new Seed(account, assets, [run, settlement]));

        var handler = Client110AssetsSkillsModule.Routes([]).Single(r => r.Key.Opcode == 18).Value;
        var frames = new List<WirePacket>();
        var recorded = new List<(string Outcome, string? Detail)>();
        var context = new RouteContext(session,
            (raw, _) =>
            {
                frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (outcome, detail) =>
            {
                recorded.Add((outcome, detail));
                return ValueTask.CompletedTask;
            })
        { Client110Bridge = true };

        // 1. Equipment material consume (Action=3, 3037 x5, State=0) during settlement -> silenced without debit.
        byte[] equipBody = Convert.FromHexString("1000000010001A0A080310EF0218DD172005200000");
        var equipResult = await handler.HandleAsync(GamePacket(18, equipBody), context, CancellationToken.None);
        Check.Equal("Client110DiscardSettlementIgnored", equipResult.Outcome);
        Check.Equal(LocalEquipmentMaterialConsumeRules.RecoveryOrSettlement, equipResult.Detail);
        Check.Equal(1, frames.Count);
        Check.Equal((ushort)18, frames[0].Opcode);
        Check.Bytes(LocalInventoryDiscardPackets.Rejected(), frames[0].Body);
        Check.True(recorded.Last().Outcome == "Client110DiscardSettlementIgnored");
        Check.Equal(0, probeStore.ReadCount);

        // 2. Skill material consume (Action=2, 3037 x2, State=1) during settlement -> silenced without debit.
        frames.Clear();
        recorded.Clear();
        byte[] skillBody = Convert.FromHexString("1000000010001A0A080210EF0218DD172002200001");
        var skillResult = await handler.HandleAsync(GamePacket(18, skillBody), context, CancellationToken.None);
        Check.Equal("Client110DiscardSettlementIgnored", skillResult.Outcome);
        Check.Equal(LocalSkillMaterialConsumeRules.DungeonSettling, skillResult.Detail);
        Check.Equal(1, frames.Count);
        Check.Bytes(LocalInventoryDiscardPackets.Rejected(), frames[0].Body);
        Check.True(recorded.Last().Outcome == "Client110DiscardSettlementIgnored");
        Check.Equal(0, probeStore.ReadCount);

        // 3. TcpServer quiet filter silences Client110DiscardSettlementIgnored and its DispatchCompleted,
        //    while preserving Client110DiscardRejected.
        Check.True(InvokeIsQuiet(18, "Client110DiscardSettlementIgnored", "{}"));
        Check.True(InvokeIsQuiet(18, "DispatchCompleted",
            "{\"Result\":\"Client110DiscardSettlementIgnored\",\"Reason\":\"Equipment materials are unavailable during recovery or settlement\",\"QueuedPackets\":1}"));
        Check.True(!InvokeIsQuiet(18, "Client110DiscardRejected", "{}"));
    }

    private static async Task Client110ReportNoiseReductionPreserves100BehaviorAsync()
    {
        await using var session = new GameSession(8, new FoundationExecutor());
        var routes = new RouteRegistry(LocalClientReportModule.Routes());
        Check.True(routes.TryGet(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 943), out var handler943));
        Check.True(routes.TryGet(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 585), out var handler585));

        var sent110 = new List<WirePacket>();
        var ctx110 = new RouteContext(session,
            (raw, _) =>
            {
                sent110.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        { Client110Bridge = true };

        var res943_110 = await handler943.HandleAsync(GamePacket(943, new byte[15]), ctx110, CancellationToken.None);
        Check.Equal("LocalClientReportObserved", res943_110.Outcome);
        Check.Equal("IgaVersion", res943_110.Detail);
        Check.Equal(1, sent110.Count);
        Check.Bytes(LocalClientReportPackets.Unavailable(), sent110[0].Body);

        sent110.Clear();
        var res585_110 = await handler585.HandleAsync(GamePacket(585, [255, 255, 0, 0, 1, 2, 3, 4]), ctx110, CancellationToken.None);
        Check.Equal("LocalClientReportObserved", res585_110.Outcome);
        Check.Equal("SecurityStatus", res585_110.Detail);
        Check.Equal(0, sent110.Count);

        // 100CN (Client110Bridge == false) preserves original unavailable outcomes.
        var sent100 = new List<WirePacket>();
        var ctx100 = new RouteContext(session,
            (raw, _) =>
            {
                sent100.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask);

        var res943_100 = await handler943.HandleAsync(GamePacket(943, new byte[15]), ctx100, CancellationToken.None);
        Check.Equal("LocalClientFeatureUnavailable", res943_100.Outcome);
        Check.Bytes(LocalClientReportPackets.Unavailable(), sent100.Single().Body);

        var res585_100 = await handler585.HandleAsync(GamePacket(585, [255, 255, 0, 0]), ctx100, CancellationToken.None);
        Check.Equal("LocalClientReportUnavailable", res585_100.Outcome);

        // TcpServer quiet filter silences clean DispatchCompleted for 585/943, while keeping Unavailable visible.
        Check.True(InvokeIsQuiet(943, "DispatchCompleted", "{\"Result\":\"LocalClientReportObserved\",\"Reason\":\"IgaVersion\",\"QueuedPackets\":1}"));
        Check.True(InvokeIsQuiet(585, "DispatchCompleted", "{\"Result\":\"LocalClientReportObserved\",\"Reason\":\"SecurityStatus\",\"QueuedPackets\":0}"));
        Check.True(!InvokeIsQuiet(943, "DispatchCompleted", "{\"Result\":\"LocalClientFeatureUnavailable\",\"Reason\":\"IgaVersion business is not implemented\",\"QueuedPackets\":1}"));
        Check.True(!InvokeIsQuiet(585, "DispatchCompleted", "{\"Result\":\"LocalClientReportUnavailable\",\"Reason\":\"SecurityStatus subtype is not implemented\",\"QueuedPackets\":0}"));
    }

    private static Task ReturnMissionSuccessfulDiagnostics()
    {
        const string acknowledged = "Client110ReturnChnMissionAcknowledged";
        const string rejected = "Client110ReturnChnMissionRejected";
        Check.True(InvokeIsQuiet(2055, acknowledged, "op=1; mission=5; count=1"));
        Check.True(InvokeIsQuiet(2055, "DispatchCompleted", acknowledged));
        Check.True(!InvokeIsQuiet(2055, rejected, "len=24"));
        Check.True(!InvokeIsQuiet(2055, "DispatchCompleted", rejected));
        return Task.CompletedTask;
    }

    private static async Task DiscardOutcomeDiagnostics()
    {
        var executor = new DiscardOutcomeProbe();
        await using var session = new GameSession(8, new SeedAndDelegateExecutor(executor));
        var character = ReadyCharacter(50, "DiscardAudit");
        var account = new LocalAccountSnapshot("cloud:50", session.Id, 1, LocalEntryPhase.TownReady, [character], character);
        var assets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []);
        await session.SubmitAsync(new Seed(account, assets));

        var handler = Client110AssetsSkillsModule.Routes([]).Single(r => r.Key.Opcode == 18).Value;
        var sent = new List<WirePacket>();
        var diagnostics = new List<string>();
        var context = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, detail) =>
        {
            diagnostics.Add(detail!);
            return ValueTask.CompletedTask;
        }) { Client110Bridge = true };
        byte[] request = Convert.FromHexString("1200000010001A0C0801102B18CFD5E9BE012001200000");
        Check.Equal("Client110DiscardInventoryDiscarded",
            (await handler.HandleAsync(GamePacket(18, request), context, default)).Outcome);
        using (var success = JsonDocument.Parse(diagnostics.Single()))
            Check.Equal(JsonValueKind.Null, success.RootElement.GetProperty("Error").ValueKind);
        Check.Equal((byte)1, sent.Single(frame => frame is { Class: 1, Opcode: 18 }).Body[0]);

        executor.Status = LocalCommerceStatus.Rejected;
        sent.Clear();
        diagnostics.Clear();
        Check.Equal("Client110DiscardRejected",
            (await handler.HandleAsync(GamePacket(18, request), context, default)).Outcome);
        using (var failure = JsonDocument.Parse(diagnostics.Single()))
            Check.Equal(4, failure.RootElement.GetProperty("Error").GetInt32());
        Check.Bytes(LocalInventoryDiscardPackets.Rejected(), sent.Single(frame => frame is { Class: 1, Opcode: 18 }).Body);
    }

    private sealed class DiscardOutcomeProbe : ICommandExecutor
    {
        public LocalCommerceStatus Status { get; set; } = LocalCommerceStatus.InventoryDiscarded;

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            Check.True(command is LocalInventoryDiscardCommand);
            var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
            return ValueTask.FromResult(new CommandEffect("LocalCommerce",
                new LocalCommerceOutcome(Status, account, assets,
                    Reason: Status == LocalCommerceStatus.Rejected ? "Inventory discard source is absent" : null)));
        }
    }

    private static async Task WeiyangC15AfterReturn()
    {
        var store = new LocalPartyDungeonCoordinatorTests.MemoryStore();
        var executor = new LocalDungeonExecutor(store, new LocalPartyDungeonCoordinatorTests.Towns(),
            new LocalPartyDungeonCoordinatorTests.DungeonCatalog(), new FoundationExecutor());
        await using var session = new GameSession(8, new SeedAndDelegateExecutor(executor));
        var character = ReadyCharacter(51, "WeiyangAudit") with { Stats = new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats };
        var account = new LocalAccountSnapshot("cloud:51", session.Id, 1, LocalEntryPhase.Selected, [character], character);
        var assets = new LocalAssetsSnapshot(session.Id, 1, character.Id, character.Revision, []);
        store.Accounts[account.Account] = new(account, assets);
        var channel = new LocalChannelState(LocalChannelKind.SpecialLobby, true, new(126, 2, 400, 260, 5))
            { SpecialChannelId = 69, PendingPlacement = true };
        var recovery = new LocalTownRecovery(session.Id, account.Epoch, character.Id, Guid.NewGuid())
            { CommittedDungeonReturn = true, WeiyangChannel = true };
        await session.SubmitAsync(new Seed(account, assets, [channel, recovery, LocalDungeonState.Empty]));

        var routes = Client110DungeonModule.Routes([]).ToDictionary(r => r.Key.Opcode, r => r.Value);
        var sent = new List<WirePacket>();
        var context = new RouteContext(session, (raw, _) =>
        {
            sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true, ChannelId = 69 };
        async Task Select(byte[] request, RouteContext routeContext, byte[] expected, LocalDungeonState? expectedRun = null)
        {
            sent.Clear();
            var answer = await routes[15].HandleAsync(GamePacket(15, request), routeContext, default);
            Check.Equal(expected[0] == 1 ? "LocalDungeonSelectorAcknowledged" : "LocalDungeonRejected", answer.Outcome);
            var ack = sent.Single();
            Check.Equal((byte)1, ack.Class);
            Check.Equal((ushort)15, ack.Opcode);
            Check.Bytes(expected, ack.Body);
            Check.Equal(expectedRun ?? LocalDungeonState.Empty, session.Snapshot.Get<LocalDungeonState>());
        }

        await Select(new byte[4], context, [1]);
        await Select(new byte[4], context, [1]);
        await Select([42, 0, 0, 0], context, [0, 4, 0]);
        await Select([255, 255, 255, 255], context, [0, 4, 0]);
        await Select(new byte[4], context with { Client110Bridge = false }, [0, 4, 0]);
        Check.Equal(recovery, session.Snapshot.Get<LocalTownRecovery>());
        Check.Equal(channel, session.Snapshot.Get<LocalChannelState>());

        await session.SubmitAsync(new Seed(account, assets, [channel, LocalTownRecovery.Empty]));
        await Select(new byte[4], context, [0, 4, 0]);
        await session.SubmitAsync(new Seed(account, assets, [channel with { PendingPlacement = false }]));
        await Select(new byte[4], context, [1]);
        await Select(new byte[4], context with { ChannelId = 82 }, [0, 4, 0]);

        var ordinary = account with { Phase = LocalEntryPhase.TownReady };
        store.Accounts[ordinary.Account] = new(ordinary, assets);
        var definition = new LocalPartyDungeonCoordinatorTests.DungeonCatalog().Definition;
        var loading = new LocalDungeonState(session.Id, ordinary.Epoch, character.Id,
            LocalDungeonPhase.Loading, 1, [definition.Id], definition)
        {
            RunId = Guid.NewGuid(),
            RequestedDungeon = definition.Id,
            Room = definition.Start
        };
        var town = new LocalChannelState(LocalChannelKind.Town, true);
        var ordinaryContext = context with { ChannelId = 11 };
        await session.SubmitAsync(new Seed(ordinary, assets, [town, loading]));
        await Select([42, 0, 0, 0], ordinaryContext, [1], loading);
        await Select([43, 0, 0, 0], ordinaryContext, [0, 4, 0], loading);
        await Select([42, 0, 0, 0], ordinaryContext with { Client110Bridge = false }, [0, 4, 0], loading);
        var ready = loading with { Phase = LocalDungeonPhase.Ready };
        await session.SubmitAsync(new Seed(ordinary, assets, [ready]));
        await Select([42, 0, 0, 0], ordinaryContext, [0, 4, 0], ready);
        Check.Equal(0, store.Prepares);
        Check.Equal(0, store.Commits);
    }

    private static bool InvokeIsQuiet(ushort? op, string outcome, string? detail)
    {
        var connType = typeof(TcpServer).GetNestedType("Connection", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("TcpServer.Connection type missing");
        var quietMethod = connType.GetMethod("IsQuietRoutineSuccessEvent", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("IsQuietRoutineSuccessEvent method missing");
        return (bool)quietMethod.Invoke(null, [op, outcome, detail])!;
    }

    private static WirePacket GamePacket(ushort opcode, byte[] body)
        => new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, 1, false, body, []);

    private static LocalCharacter ReadyCharacter(ushort id, string name)
        => new(id, 0, name, 1, 110, 1700000000, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 78, 0, 20, 20, 0, 0, Hash)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 1000 }
            }
        };

    private static Client110ReturnCatalog BuildReturnCatalog()
    {
        var gift = new LocalItemTemplate(490017645, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 999, 0, 1, ushort.MaxValue, Hash);
        var reward = new LocalAssetGrant(gift, 1, new(0, 0));
        var missions = ImmutableDictionary<int, Client110ReturnMission>.Empty
            .Add(1, new(1, "proper dungeon clear - daily", 110, 3, [100003348], [reward], true))
            .Add(203, new Client110ReturnMission(203, "join guild", 20, 1, [], [], false) { GuildCoins = 500 });
        return new(2419200, missions, [reward], ImmutableDictionary<int, ImmutableArray<LocalAssetGrant>>.Empty);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record Seed(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets,
        ImmutableArray<IModuleState> Extra = default) : SessionCommand;

    private sealed record SeedOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class SeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is not Seed seed)
                throw new NotSupportedException();
            var builder = ImmutableArray.CreateBuilder<IModuleState>();
            builder.Add(seed.Account);
            builder.Add(seed.Assets);
            if (!seed.Extra.IsDefaultOrEmpty)
                builder.AddRange(seed.Extra);
            return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(builder.ToImmutable())));
        }
    }

    private sealed class SeedAndDelegateExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        private readonly SeedExecutor _seed = new();
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is Seed ? _seed.ExecuteAsync(command, context, token) : inner.ExecuteAsync(command, context, token);
    }

    private sealed class StaticHandler(RouteResult result) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(result);
    }

    private sealed class FailingReturnStore : IClient110ReturnStore
    {
        public Exception? NextFailure { get; set; }

        public Task<(bool Eligible, Client110ReturnState? State)> ReadClient110ReturnAsync(
            LocalAccountSnapshot account, CancellationToken token)
            => Task.FromResult<(bool, Client110ReturnState?)>((true, null));

        public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110ReturnAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, Client110ReturnPlan plan, CancellationToken token)
            => throw (NextFailure ?? new InvalidOperationException("No failure configured"));
    }

    private sealed class MemoryFriendStore : ILocalAssetsStore, ILocalClient110FriendDirectory, ILocalSocialTransferStore
    {
        private readonly Client110BakalRaidTests.InMemoryBakalMailStore _assets = new();
        public Dictionary<ushort, LocalSocialCharacter> Targets { get; } = [];

        public void Seed(LocalAccountSnapshot account, LocalAssetsSnapshot assets) => _assets.Seed(account, assets);

        public void SetTarget(LocalCharacter character)
        {
            var account = new LocalAccountSnapshot($"cloud:{character.Id}", Guid.Empty, 0,
                LocalEntryPhase.Authenticated, [character], null);
            Targets[character.Id] = new(account, character);
        }

        public Task<IReadOnlyList<LocalSocialCharacter>> ReadClient110FriendTargetsAsync(
            IReadOnlyList<ushort> characters, CancellationToken token)
            => Task.FromResult<IReadOnlyList<LocalSocialCharacter>>(characters.Where(Targets.ContainsKey).Select(id => Targets[id]).ToArray());

        public Task<LocalSocialCharacter?> FindSocialCharacterAsync(string name, CancellationToken token)
            => Task.FromResult(Targets.Values.SingleOrDefault(row => LocalEntryRules.NameKey(row.Character.Name) == LocalEntryRules.NameKey(name)));

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => _assets.ReadAssetsAsync(expected, token);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => _assets.PrepareAssetsAsync(expected, before, next, token);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
            => _assets.PrepareGameplayChangeAsync(expected, before, nextCharacter, next, token);

        public Task<LocalSocialParticipant> ReadSocialParticipantAsync(LocalAccountSnapshot expected, CancellationToken token)
            => throw new NotSupportedException();

        public ValueTask<IPreparedLocalSocialTransferWrite> PrepareSocialTransferAsync(LocalSocialTransferPlan plan, CancellationToken token)
            => throw new NotSupportedException();
    }

    private sealed class RejectOnAccessAssetsStore : ILocalAssetsStore
    {
        public int ReadCount { get; private set; }

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            ReadCount++;
            throw new InvalidOperationException("Settlement material consume must not hit asset storage");
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => throw new InvalidOperationException("Settlement material consume must not prepare writes");
    }

    private sealed class ClearCubeItemTemplates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id) => id == 3037
            ? new(3037, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999999, 0, 1, ushort.MaxValue, Hash)
            : null;
    }

    private sealed class Client110EquipmentCatalogStub : ILocalCommerceCatalog
    {
        public bool IsClient110EquipmentMaterials => true;
        public void RequireNpc(LocalCharacter character, uint npc) { }
        public uint SalePrice(uint template) => 0;
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new NotImplementedException();
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotImplementedException();
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => throw new NotImplementedException();
    }
}
