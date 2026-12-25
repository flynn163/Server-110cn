using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110ReturnSystemTests
{
    private const string GrowthWindowReport = "0056FC4F00000000220600000005000000DE000000";
    private const string DungeonChatReport = "20E67C7201000000D0E514000006000000CC000000";

    private static string Hash => new('A', 64);

    internal static IEnumerable<(string, Func<Task>)> Cases(bool mySql)
    {
        yield return ("110CN C1758 validates native report and encodes return projection", WireProjection);
        yield return ("110CN Return projection emits all non-daily missions with -1 empty sentinels and N1807 +0x06 welcome state", FullMissionAndWelcomeProjection);
        if (mySql) yield return ("MySQL C1758 cloud membership, transaction rollback, rewards and cold duplicate", MySqlFlow);
    }

    private static Task WireProjection()
    {
        Check.Equal(new Client110ReturnRequest(5, 222), Client110ReturnPackets.Read(Convert.FromHexString(GrowthWindowReport)));
        Check.Equal(new Client110ReturnRequest(6, 204), Client110ReturnPackets.Read(Convert.FromHexString(DungeonChatReport)));
        byte[] report = Request(10, 243);
        Check.Equal(new Client110ReturnRequest(10, 243), Client110ReturnPackets.Read(report));
        report[0] = 0xA5;
        report[12] = 0xC8;
        Check.Equal(new Client110ReturnRequest(10, 243), Client110ReturnPackets.Read(report[..21]));
        report[23] = 1;
        Check.Throws<ProtocolException>(() => Client110ReturnPackets.Read(report));
        Check.Throws<ProtocolException>(() => Client110ReturnPackets.Read(report[..20]));
        byte[] mission = Client110ReturnPackets.Missions([new(218, 1, 2)]);
        Check.Equal(1200, mission.Length);
        Check.Bytes(Convert.FromHexString("DA0000000100000002000000"), mission[..12]);
        for (int slot = 1; slot < 100; slot++)
        {
            Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(mission.AsSpan(slot * 12, 4)));
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(mission.AsSpan(slot * 12 + 4, 4)));
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(mission.AsSpan(slot * 12 + 8, 4)));
        }
        byte[] statusInactive = Client110ReturnPackets.Status(false, 0, false, false);
        Check.Equal(18, statusInactive.Length);
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(statusInactive.AsSpan(6, 2)));
        byte[] statusClaimable = Client110ReturnPackets.Status(true, 1800000000, false, false);
        Check.Equal(18, statusClaimable.Length);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(statusClaimable.AsSpan(6, 2)));
        byte[] statusClaimed = Client110ReturnPackets.Status(true, 1800000000, true, true);
        Check.Equal(18, statusClaimed.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(statusClaimed.AsSpan(6, 2)));
        Check.Bytes(Convert.FromHexString("01000000030001000000"), Client110ReturnPackets.Daily(new(1, 3, 1)));
        Check.Bytes(Convert.FromHexString("0A00010000000000000000000000"), Client110ReturnPackets.Accumulated(10, 1, 0, 0));
        Check.Equal(13, Client110ReturnPackets.Ack(true).Length);
        Check.Equal(15, Client110ReturnPackets.Ack(false).Length);
        return Task.CompletedTask;
    }

    private static async Task FullMissionAndWelcomeProjection()
    {
        var catalog = Catalog();
        var clock = new ReturnClock(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
        var store = new MemoryReturnStore(catalog);
        var executor = new Client110ReturnExecutor(store, store, catalog, new SeedExecutor(), clock);
        await using var session = new GameSession(32, executor);

        var character = new LocalCharacter(1, 0, "ReturnHero", 0, 100, 0, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty),
            100, 100, 100, 100, 0, 0, Hash, 0)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 250 }
            }
        };
        var account = new LocalAccountSnapshot("cloud:101", session.Id, 1, LocalEntryPhase.TownReady, [character], character);
        var assets = new LocalAssetsSnapshot(session.Id, 1, 1, 1, []);
        store.Account = account;
        store.Assets = assets;
        await session.SubmitAsync(new Seed(account, assets));

        var packets = new List<WirePacket>();
        var context = new RouteContext(session,
            (bytes, _) => { packets.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };

        // 1) 进城投影：N1808 必须包含全部 16 条非每日任务（含未开始 progress=0, state=0 的行），后 84 槽为 -1 哨兵；N1807 +0x06 == 1（欢迎礼可领）
        await Client110ReturnModule.ProjectAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 35, 1, false, [], []),
            context, catalog, CancellationToken.None, dedupe: false);

        var n1808Before = packets.Single(p => p.Class == 0 && p.Opcode == Client110ReturnPackets.MissionsOpcode).Body;
        int expectedNonDaily = catalog.Missions.Values.Count(m => !m.Daily);
        Check.Equal(16, expectedNonDaily);
        var projectedIds = Enumerable.Range(0, expectedNonDaily)
            .Select(i => BinaryPrimitives.ReadInt32LittleEndian(n1808Before.AsSpan(i * 12, 4)))
            .ToArray();
        Check.True(projectedIds.Contains(201), "Unstarted mission 201 must still be projected so client builds all level ticks");
        Check.True(projectedIds.Contains(222), "Unstarted mission 222 must still be projected so client builds all level ticks");
        Check.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(n1808Before.AsSpan(expectedNonDaily * 12, 4)));

        var n1807Before = packets.Single(p => p.Class == 0 && p.Opcode == Client110ReturnPackets.StatusOpcode).Body;
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n1807Before.AsSpan(0, 4)));
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(n1807Before.AsSpan(6, 2)));

        // 2) 点击赛丽亚欢迎礼物 C1758(op=1, param=0) -> 领取成功，N1807 +0x06 翻为 2（已领印章）
        packets.Clear();
        var handler = Client110ReturnModule.CommandHandler(catalog);
        var claimRes = await handler.HandleAsync(
            new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1758, 2, false, Request(1, 0), []),
            context, CancellationToken.None);
        Check.Equal("Client110ReturnApplied", claimRes.Outcome);
        var n1807After = packets.Single(p => p.Class == 0 && p.Opcode == Client110ReturnPackets.StatusOpcode).Body;
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n1807After.AsSpan(6, 2)));
        Check.Equal(1u, store.Assets.Items.Single(row => row.Template.TemplateId == 490017645).Count);
    }

    private static byte[] Request(int operation, int param)
    {
        byte[] bytes = new byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(13), operation);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(17), param);
        return bytes;
    }

    private static async Task MySqlFlow()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        await MySqlCounterTests.ExecuteAsync(fixture.Factory, CloudAccountSchema.CreateSql, token);
        var clock = new ReturnClock(new DateTimeOffset(2026, 11, 29, 21, 59, 0, TimeSpan.Zero));
        var store = new MySqlStateStore(lease, clock);
        var guildState = new Client110GuildStateStore(persistence: store);
        var guildDefinition = new LocalGuildDefinition(1, Hash);
        store.BindGuildDefinition(guildDefinition);
        await RegisterAsync("before_campaign");
        await store.InitializeClient110ReturnAsync(Catalog(), cloudEnabled: true, token);
        await RegisterAsync("after_campaign");
        Check.True((await store.ReadClient110ReturnAsync(LocalAccountSnapshot.Empty(Guid.NewGuid(), "cloud:1"), token)).Eligible);
        Check.True((await store.ReadClient110ReturnAsync(LocalAccountSnapshot.Empty(Guid.NewGuid(), "cloud:2"), token)).Eligible);
        Check.True(!(await store.ReadClient110ReturnAsync(LocalAccountSnapshot.Empty(Guid.NewGuid(), "cloud:9999"), token)).Eligible);

        var executor = new Client110ReturnExecutor(store, store, Catalog(), new SeedExecutor(), clock);
        await using var session = new GameSession(64, executor);
        var account = MySqlLocalEntryTests.Commit(await store.PrepareLoginAsync(session.Id, "cloud:1", token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.CharacterList }, false, token));
        var characterTemplate = new LocalCharacterTemplate(0, new(ImmutableDictionary<string, long>.Empty.Add("Hp", 250)), Hash);
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "归来冒险家", characterTemplate, 100, token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single() }, false, token));
        var character = account.Selected!;
        character = character with { Level = 100, Gameplay = character.Gameplay with
        {
            Initialized = true, Progression = character.Gameplay.Progression with { Hp = 250 }
        }};
        var original = await store.ReadAssetsAsync(account, token);
        var withGold = LocalAssetsRules.PlanChange(account, original, [], [], new(Gold: 1 - original.Gold));
        using (var initial = await store.PrepareGameplayChangeAsync(account, original, character, withGold, token))
        {
            initial.Commit();
            account = initial.ProposedAccount;
            original = initial.ProposedAssets;
        }
        using (var founding = await store.PrepareGuildCreateAsync(account, original, "ReturnGuild", guildDefinition, token))
        {
            founding.Commit();
            account = founding.ProposedAccount;
            original = founding.ProposedAssets;
        }
        uint guildId = account.Selected!.Gameplay.Guild!.Id;
        ushort memberId = account.Selected.Id;
        await session.SubmitAsync(new Seed(account, original), token);
        long now = clock.Now.ToUnixTimeSeconds();
        var plan = Client110ReturnRules.Plan(account, original, null, new(0, Client110ReturnOperation.Project, 0),
            session.Snapshot, Catalog(), now, 1);
        var forgedClaim = plan with { Next = plan.Next with { WelcomeClaimed = true } };
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var rejected = await store.PrepareClient110ReturnAsync(account, original, forgedClaim, token);
        });
        var forgedReward = plan with { Assets = LocalAssetsRules.PlanGrant(account, original, Catalog().Welcome.Single()) };
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var rejected = await store.PrepareClient110ReturnAsync(account, original, forgedReward, token);
        });
        using (var abandoned = await store.PrepareClient110ReturnAsync(account, original, plan, token))
            Check.Equal(original.Revision, abandoned.ProposedAssets.Revision);
        Check.True((await store.ReadClient110ReturnAsync(account, token)).State is null);

        var effect = (Client110ReturnOutcome)(await session.SubmitAsync(new Client110ReturnCommand(1, Client110ReturnOperation.Project, 0), token)).Outcome!;
        Check.True(effect.Accepted);
        Check.True(effect.ReturnState is { } state && state.EndsAt - state.StartedAt == Catalog().BenefitSeconds);
        var forged = (Client110ReturnOutcome)(await session.SubmitAsync(
            new Client110ReturnCommand(2, Client110ReturnOperation.ReportMission, 218), token)).Outcome!;
        Check.True(!forged.Accepted, "A client rune completion report is not a worn rune proof");
        var packets = new List<WirePacket>();
        var context = new RouteContext(session,
            (bytes, _) => { packets.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
            (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var handler = Client110ReturnModule.CommandHandler(Catalog());
        var claim = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1758, 3, false, Request(1, 0), []);
        var accepted = await handler.HandleAsync(claim, context, token);
        Check.Equal("Client110ReturnApplied", accepted.Outcome);
        Check.True(packets.Select(packet => packet.Opcode).SequenceEqual(new ushort[] { 13, 1808, 1807, 1977, 1978, 1758 }));
        Check.Equal((byte)1, packets[^1].Body[0]);
        var savedAccount = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var cold = new MySqlStateStore(lease, clock);
        await cold.InitializeClient110ReturnAsync(Catalog(), cloudEnabled: true, token);
        Check.True((await cold.ReadClient110ReturnAsync(LocalAccountSnapshot.Empty(Guid.NewGuid(), "cloud:2"), token)).Eligible);
        Check.True(!(await cold.ReadClient110ReturnAsync(LocalAccountSnapshot.Empty(Guid.NewGuid(), "cloud:9999"), token)).Eligible);
        Check.True((await cold.ReadClient110ReturnAsync(savedAccount, token)).State is { WelcomeClaimed: true });
        var saved = await cold.ReadAssetsAsync(savedAccount, token);
        Check.Equal(1u, saved.Items.Single(row => row.Template.TemplateId == 490017645).Count);
        var repeated = await handler.HandleAsync(claim, context, token);
        Check.Equal("Client110ReturnRejected", repeated.Outcome);
        Check.Equal(saved.Revision, (await cold.ReadAssetsAsync(savedAccount, token)).Revision);

        // All ten server-proven level objectives count toward the cumulative milestone
        // even before their individual rewards have been collected.
        var accumulated = claim with { Sequence = 4, Body = Request(12, 0) };
        Check.Equal("Client110ReturnApplied", (await handler.HandleAsync(accumulated, context, token)).Outcome);
        Check.Equal("Client110ReturnRejected", (await handler.HandleAsync(accumulated, context, token)).Outcome);
        var missionReward = claim with { Sequence = 5, Body = Request(4, 230) };
        Check.Equal("Client110ReturnApplied", (await handler.HandleAsync(missionReward, context, token)).Outcome);
        Check.Equal("Client110ReturnRejected", (await handler.HandleAsync(missionReward, context, token)).Outcome);
        var popup = claim with { Sequence = 6, Body = Request(7, 201) };
        Check.Equal("Client110ReturnApplied", (await handler.HandleAsync(popup, context, token)).Outcome);
        Check.Equal("Client110ReturnRejected", (await handler.HandleAsync(popup with { Body = Request(7, 218) }, context, token)).Outcome);
        // Opening the same popup via the window report is also supported. It
        // may refresh the panel, but must never pay another reward.
        var beforeWindow = await cold.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!, token);
        Check.Equal("Client110ReturnApplied", (await handler.HandleAsync(popup with { Body = Request(5, 201) }, context, token)).Outcome);
        Check.Equal("Client110ReturnRejected", (await handler.HandleAsync(popup with { Body = Request(5, 218) }, context, token)).Outcome);
        var afterWindow = await cold.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!, token);
        Check.True(LocalItemRules.SameAssets(beforeWindow, afterWindow));
        var growth = popup with { Body = Convert.FromHexString(GrowthWindowReport) };
        Check.Equal("Client110ReturnApplied", (await handler.HandleAsync(growth, context, token)).Outcome);
        var dungeonAccount = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var dungeonAssets = await store.ReadAssetsAsync(dungeonAccount, token);
        var run = new LocalDungeonState(dungeonAccount.OwnerGuid, dungeonAccount.Epoch, dungeonAccount.Selected!.Id,
            LocalDungeonPhase.Loading, 78, []) { RunId = Guid.NewGuid() };
        var announcement = claim with { Sequence = 7, Body = Convert.FromHexString(DungeonChatReport) };
        await session.SubmitAsync(new Seed(dungeonAccount, dungeonAssets, run), token);
        Check.Equal("Client110ReturnRejected", (await handler.HandleAsync(announcement, context, token)).Outcome);
        await session.SubmitAsync(new Seed(dungeonAccount, dungeonAssets, run with { Phase = LocalDungeonPhase.Ready }), token);
        Check.Equal("Client110ReturnRejected", (await handler.HandleAsync(announcement with { Body = Request(6, 201) }, context, token)).Outcome);
        Check.Equal("Client110ReturnApplied", (await handler.HandleAsync(announcement, context, token)).Outcome);
        Check.Equal("Client110ReturnRejected", (await handler.HandleAsync(announcement with { Body = Request(4, 204) }, context, token)).Outcome);
        var afterReport = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var afterReportAssets = await store.ReadAssetsAsync(afterReport, token);
        Check.True(LocalItemRules.SameAssets(dungeonAssets, afterReportAssets));
        await session.SubmitAsync(new Seed(afterReport, afterReportAssets, LocalDungeonState.Empty), token);
        var current = session.Snapshot.Get<LocalAccountSnapshot>()!;
        var guildClaim = new Client110ReturnCommand(8, Client110ReturnOperation.ClaimMission, 203);
        var currentAssets = await store.ReadAssetsAsync(current, token);
        var returnBeforeGuild = (await store.ReadClient110ReturnAsync(current, token)).State!;
        var guildPlan = Client110ReturnRules.Plan(current, currentAssets, returnBeforeGuild, guildClaim,
            session.Snapshot, Catalog(), clock.Now.ToUnixTimeSeconds(), 1);
        Check.Equal(500u, guildPlan.GuildCoins);
        using (var abandoned = await store.PrepareClient110ReturnAsync(current, currentAssets, guildPlan, token))
            Check.Equal(currentAssets.Revision, abandoned.ProposedAssets.Revision);
        Check.Equal(0u, Coins(guildState));
        Check.True(!(await store.ReadClient110ReturnAsync(current, token)).State!.ClaimedMissions.Contains(203));

        uint cap = Client110GuildRules.GetGuildCoinCap(1);
        foreach (uint balance in new[] { cap, cap - guildPlan.GuildCoins + 1 })
        {
            SetCoins(balance);
            var denied = (Client110ReturnOutcome)(await session.SubmitAsync(guildClaim, token)).Outcome!;
            Check.True(!denied.Accepted);
            Check.Equal(balance, Coins(new Client110GuildStateStore(persistence: cold)));
            Check.True(!(await cold.ReadClient110ReturnAsync(current, token)).State!.ClaimedMissions.Contains(203));
            Check.True(LocalItemRules.SameAssets(currentAssets, await cold.ReadAssetsAsync(current, token)));
        }
        SetCoins(0);
        var guildPaid = (Client110ReturnOutcome)(await session.SubmitAsync(guildClaim, token)).Outcome!;
        Check.True(guildPaid.Accepted);
        Check.Equal(500u, Coins(new Client110GuildStateStore(persistence: cold)));
        Check.True(!((Client110ReturnOutcome)(await session.SubmitAsync(guildClaim, token)).Outcome!).Accepted);
        Check.Equal(500u, Coins(guildState));
        current = session.Snapshot.Get<LocalAccountSnapshot>()!;

        uint Coins(Client110GuildStateStore storage) => storage.Read(guildId, clock.Now,
            guild => guild.Members.TryGetValue(memberId, out var member) ? member.GuildCoin : 0u);
        void SetCoins(uint value)
        {
            var at = clock.Now;
            guildState.Mutate(guildId, at, guild =>
                Client110GuildStateStore.EnsureMember(guild, memberId, account.Selected!.Name, at).GuildCoin = value);
        }
        Check.Equal(3u, (await cold.ReadAssetsAsync(current, token)).Items.Single(row => row.Template.TemplateId == 490017645).Count);
        Check.True((await cold.ReadClient110ReturnAsync(current, token)).State is { } persisted
            && persisted.Progress.GetValueOrDefault(201) == 1 && persisted.Progress.GetValueOrDefault(204) == 1
            && persisted.Progress.GetValueOrDefault(222) == 1
            && persisted.ClaimedAccumulated.SetEquals([10]) && persisted.ClaimedMissions.SetEquals([203, 230]));

        // Exercise the same prepared storage entry as LocalDungeonSettlementExecutor,
        // starting with its canonical new :result receipt after combat validation.
        var dailyBefore = await store.ReadAssetsAsync(current, token);
        using (var levelUp = await store.PrepareGameplayChangeAsync(current, dailyBefore,
            current.Selected! with { Level = 110 }, dailyBefore, token))
        {
            levelUp.Commit();
            current = levelUp.ProposedAccount;
            dailyBefore = levelUp.ProposedAssets;
        }
        await session.SubmitAsync(new Seed(current, dailyBefore), token);
        var newReceipt = Settlement(current);
        using (var abandoned = await PrepareSettlement(newReceipt))
            Check.True(abandoned.ProposedAssets.Receipts.ContainsKey(newReceipt.Key));
        Check.Equal(0, (await store.ReadClient110ReturnAsync(current, token)).State!.DailyProgress);
        await CommitSettlement(newReceipt);
        Check.Equal(1, (await cold.ReadClient110ReturnAsync(current, token)).State!.DailyProgress);
        // The game's replay path supplies the materialized receipt unchanged.
        using (var replay = await store.PrepareGameplayChangeAsync(current, dailyBefore, current.Selected!, dailyBefore, token))
        {
            replay.Commit();
            current = replay.ProposedAccount;
            dailyBefore = replay.ProposedAssets;
        }
        Check.Equal(1, (await cold.ReadClient110ReturnAsync(current, token)).State!.DailyProgress);
        await CommitSettlement(Settlement(current));
        await CommitSettlement(Settlement(current));
        await session.SubmitAsync(new Seed(current, dailyBefore), token);
        var dailyClaim = new Client110ReturnCommand(9, Client110ReturnOperation.ClaimDaily, 0);
        Check.True(((Client110ReturnOutcome)(await session.SubmitAsync(dailyClaim, token)).Outcome!).Accepted);
        current = session.Snapshot.Get<LocalAccountSnapshot>()!;
        dailyBefore = await store.ReadAssetsAsync(current, token);
        Check.True((await cold.ReadClient110ReturnAsync(current, token)).State is { DailyProgress: 3, DailyClaimed: true });
        var endsYesterday = (await cold.ReadClient110ReturnAsync(current, token)).State!;
        clock.Now = clock.Now.AddMinutes(1);
        packets.Clear();
        var nextDayClaim = claim with { Sequence = 10, Body = Request(11, 0) };
        Check.Equal("Client110ReturnRejected", (await handler.HandleAsync(nextDayClaim, context, token)).Outcome);
        var dailyNotice = packets.Single(packet => packet.Opcode == Client110ReturnPackets.DailyOpcode);
        Check.Bytes(Client110ReturnPackets.Daily(new(1, 0, 0)), dailyNotice.Body);
        Check.Equal((byte)0, packets.Single(packet => packet.Opcode == 1758).Body[0]);
        Check.Equal("Client110ReturnRejected", (await handler.HandleAsync(nextDayClaim, context, token)).Outcome);
        Check.True((await cold.ReadClient110ReturnAsync(current, token)).State is { DailyProgress: 0, DailyClaimed: false } reset
            && reset.Day == endsYesterday.Day + 1);
        current = session.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(dailyBefore.Revision, (await cold.ReadAssetsAsync(current, token)).Revision);
        await CommitSettlement(Settlement(current));
        Check.True((await cold.ReadClient110ReturnAsync(current, token)).State is { DailyProgress: 1, DailyClaimed: false });

        static LocalRewardReceipt Settlement(LocalAccountSnapshot owner)
        {
            Guid run = Guid.NewGuid();
            ushort id = owner.Selected!.Id;
            var input = new LocalDungeonSettlementReceiptInput("v1", owner.OwnerGuid, owner.Epoch, id, run,
                100003348, 0, 1, 1, Hash, 1000, [], "");
            var result = new LocalDungeonSettlementReceiptResult(1000, 0, []);
            return new($"dungeon-settlement:v1:{owner.OwnerGuid:N}:{owner.Epoch}:{id}:{run:N}:result",
                JsonSerializer.Serialize(input), JsonSerializer.Serialize(result));
        }

        ValueTask<IPreparedLocalAssetsWrite> PrepareSettlement(LocalRewardReceipt receipt)
            => store.PrepareGameplayChangeAsync(current, dailyBefore, current.Selected!,
                LocalAssetMutations.PlanChange(current, dailyBefore, [], [], new(), receipt, current.Selected!), token);

        async Task CommitSettlement(LocalRewardReceipt receipt)
        {
            using var write = await PrepareSettlement(receipt);
            write.Commit();
            current = write.ProposedAccount;
            dailyBefore = write.ProposedAssets;
        }

        async Task RegisterAsync(string name)
        {
            await using var db = await fixture.Factory.OpenAsync(token);
            using var insert = db.CreateCommand();
            insert.CommandText = """
                INSERT INTO accounts(account,password_salt,password_hash,iterations,created_utc)
                VALUES(@name,RANDOM_BYTES(32),RANDOM_BYTES(32),600000,UTC_TIMESTAMP(6))
                """;
            insert.Parameters.AddWithValue("@name", name);
            Check.Equal(1, await insert.ExecuteNonQueryAsync(token));
        }
    }

    private static Client110ReturnCatalog Catalog()
    {
        var gift = new LocalItemTemplate(490017645, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 999, 0, 1, ushort.MaxValue, Hash);
        var reward = new LocalAssetGrant(gift, 1, new(0, 0));
        var missions = Enumerable.Range(230, 10).ToImmutableDictionary(id => id,
            id => new Client110ReturnMission(id, "level up", 1, 1, [1], [reward], false));
        return new(2419200, missions
            .Add(1, new(1, "proper dungeon clear - daily", 110, 3, [100003348], [reward], true))
            .Add(201, new(201, "popup window", 15, 1, [], [reward], false))
            .Add(203, new Client110ReturnMission(203, "join guild", 20, 1, [], [], false) { GuildCoins = 500 })
            .Add(204, new(204, "chat command", 40, 1, [], [reward], false))
            .Add(205, new(205, "chat command", 40, 1, [], [reward], false))
            .Add(222, new(222, "popup window", 100, 1, [], [reward], false))
            .Add(218, new(218, "rune wear", 100, 1, [], [reward], false)),
            [reward], ImmutableDictionary<int, ImmutableArray<LocalAssetGrant>>.Empty.Add(10, [reward]));
    }

    private sealed class ReturnClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record Seed(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalDungeonState? Dungeon = null) : SessionCommand, IModuleOutcome
    {
        public string Status => "Seed";
        public ImmutableArray<IModuleState> StateChanges => Dungeon is { } dungeon ? [Account, Assets, dungeon] : [Account, Assets];
    }

    private sealed class SeedExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is Seed seed ? ValueTask.FromResult(new CommandEffect("Seed", seed))
                : throw new InvalidOperationException("Unexpected return fixture command");
    }

    private sealed class MemoryReturnStore(Client110ReturnCatalog catalog) : ILocalAssetsStore, IClient110ReturnStore
    {
        public LocalAccountSnapshot Account = null!;
        public LocalAssetsSnapshot Assets = null!;
        public Client110ReturnState? State;

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(Assets);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => throw new NotSupportedException();

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next, CancellationToken token)
            => throw new NotSupportedException();

        public Task<(bool Eligible, Client110ReturnState? State)> ReadClient110ReturnAsync(LocalAccountSnapshot account, CancellationToken token)
            => Task.FromResult((true, State));

        public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110ReturnAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, Client110ReturnPlan plan, CancellationToken token)
        {
            Client110ReturnRules.ValidatePlan(expected, before, State, plan, catalog);
            if (LocalItemRules.SameAssets(before, plan.Assets))
                return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this, expected, before, plan.Next));
            var materializedItems = plan.Assets.Items
                .Select(item => item.InstanceId == Guid.Empty ? item with { InstanceId = Guid.NewGuid() } : item)
                .ToImmutableArray();
            var actual = plan.Assets with { Revision = before.Revision + 1, Items = materializedItems };
            var proposed = LocalAssetsRules.ProposedGameplayAccount(expected, before, expected.Selected!, actual);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this, proposed, actual, plan.Next));
        }

        private sealed class Write(MemoryReturnStore owner, LocalAccountSnapshot account, LocalAssetsSnapshot assets, Client110ReturnState state) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => account;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit() { owner.Account = account; owner.Assets = assets; owner.State = state; }
            public void Dispose() { }
        }
    }
}
