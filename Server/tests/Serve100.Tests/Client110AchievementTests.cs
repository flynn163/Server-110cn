using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110AchievementTests
{
    private static readonly int[] Thresholds = [20, 30, 40, 50, 60, 70, 80, 90, 100, 103, 106, 110];
    private static readonly int[] Scores = [1, 2, 3, 5, 10, 15, 20, 25, 30, 35, 40, 45];

    public static IEnumerable<(string, Func<Task>)> Cases(bool mySql)
    {
        yield return ("110CN C1982 and N2176 encode category and achievement progress consumed by the native panel", Wire);
        yield return ("110CN achievements project N2176 in real time on dungeon level-up, settlement clear, and safe fallback", RealtimeProjection);
        if (mySql)
            yield return ("MySQL native achievement stages advance to 1155 and authorize C1758 mission 221", MySqlFlow);
    }

    private static Task Wire()
    {
        byte[] request = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(request, 1);
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(4), 101);
        Check.Equal(new Client110AchievementRequest(1, 101), Client110AchievementPackets.Read(request));
        Check.Bytes(request, Client110PacketCodec.TrimKnownC2SPadding(1, 1982, request));
        Check.Throws<ProtocolException>(() => Client110AchievementPackets.Read(request[..^1]));
        Check.Throws<ProtocolException>(() => Client110AchievementPackets.Read(new byte[16]));
        Client110AchievementWireRow[] categories = [new(1, 5, 1155), new(101, 4, 1155)];
        Client110AchievementWireRow[] progress = [new(101003, 13, 110)];
        var ack = Client110AchievementPackets.Ack(categories, progress);
        byte[] notice = Client110AchievementPackets.Notice(categories, progress);
        Check.Equal((byte)1, ack[0]);
        Check.Bytes(ack[1..], notice[..^6]);
        Check.Bytes([0, 3, 0], Client110AchievementPackets.Reject());
        Check.Bytes(new byte[6], notice[^6..]);

        int offset = 1;
        int Read()
        {
            int result = BinaryPrimitives.ReadInt32LittleEndian(ack.AsSpan(offset));
            offset += 4;
            return result;
        }
        Check.Equal(2, Read());
        Check.Equal(1, Read());
        Check.Equal(5, Read());
        Check.Equal(1155, Read());
        Check.Equal(101, Read());
        Check.Equal(4, Read());
        Check.Equal(1155, Read());
        Check.Equal(1, Read());
        Check.Equal(101003, Read());
        Check.Equal(13, Read());
        Check.Equal(110, Read());
        Check.Equal(offset, ack.Length);
        return Task.CompletedTask;
    }

    private static Client110AchievementCatalog MakeCatalog()
    {
        // Minimal frozen rows from the level-up category, independent of the full game PVF.
        var stages = Thresholds.Zip(Scores).Select((pair, i) => new Client110AchievementTier(i + 1, pair.First, pair.Second)).ToImmutableArray();
        return new(Enumerable.Range(0, 6).Select(job => new Client110AchievementDefinition(101003 + job, 100, 101,
            Client110AchievementCondition.JobLevel, [checked((uint)job)], stages)).ToImmutableArray(),
            [new(1, 0, [new(1, 50, 0), new(2, 250, 0), new(3, 500, 0), new(4, 1000, 0) { Rewards = [new(9, 10327328, 1)] }])]);
    }

    private static async Task MySqlFlow()
    {
        string? source = Environment.GetEnvironmentVariable("S9A1_CLIENT110_ACHIEVEMENT_PVF");
        using var pvf = source is not null ? new PvfResourceProvider(source,
            Environment.GetEnvironmentVariable("S9A1_CLIENT110_ACHIEVEMENT_PROFILE"), budgetPolicy: ResourceBudgetPolicy.Client110) : null;
        var achievements = pvf is not null ? Client110AchievementResources.Load(pvf) : MakeCatalog();
        var templates = pvf is not null ? new LocalPvfItemTemplates(pvf) : null;
        if (pvf is not null)
            Check.Equal(new Client110AchievementReward(9, 10333179, 4),
                achievements.Categories.Single(row => row.Id == 201).Tiers[0].Rewards.Single());
        Check.Equal(231, achievements.Definitions.Single(row => row.Id == 101003).Tiers.Sum(row => row.Points));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        string hash = new('A', 64);
        var store = new MySqlStateStore(lease);
        store.InitializeClient110Achievements(achievements, Resolve);
        Guid owner = Guid.NewGuid();
        var account = await MySqlLocalEntryTests.Roster(store, owner);
        LocalItemTemplate Stackable(uint id)
            => new(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 999, 0, 1, ushort.MaxValue, hash);
        LocalItemTemplate? Resolve(uint id)
        {
            if (templates is null)
                return Stackable(id);
            templates.Prepare([id]);
            return templates.Get(id);
        }
        var item = Resolve(2660671) ?? throw new InvalidDataException("Mission 221 reward is missing");
        var reward = new LocalAssetGrant(item, 10, new(0, 0));
        var mission = new Client110ReturnMission(221, "achievements point", 100, 1, [1000], [reward], false);
        var returns = new Client110ReturnCatalog(2419200,
            ImmutableDictionary<int, Client110ReturnMission>.Empty.Add(mission.Id, mission),
            [], ImmutableDictionary<int, ImmutableArray<LocalAssetGrant>>.Empty);
        await store.InitializeClient110ReturnAsync(returns, cloudEnabled: false, token);
        for (byte job = 0; job < 6; job++)
            account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, $"成就角色{job}",
                new(job, new(ImmutableDictionary<string, long>.Empty.Add("Hp", 250)), hash), 100, token));

        async Task Select(int job)
        {
            if (account.Selected is not null)
                account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
                    account with { Phase = LocalEntryPhase.CharacterList, Selected = null }, false, token));
            account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
                account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single(row => row.Job == job) },
                false, token));
        }

        LocalCharacter LevelUp(byte level = 110) => account.Selected! with
        {
            Level = level,
            Gameplay = account.Selected!.Gameplay with
            {
                Initialized = true,
                Progression = account.Selected.Gameplay.Progression with { Hp = 250 }
            }
        };

        for (int job = 0; job < 4; job++)
        {
            await Select(job);
            var prior = await store.ReadAssetsAsync(account, token);
            using var write = await store.PrepareGameplayChangeAsync(account, prior, LevelUp(), prior, token);
            write.Commit();
            account = write.ProposedAccount;
        }

        Check.Equal(0, (await store.ReadClient110AchievementsAsync(account, token)).Points);
        async Task<int> EarnStage(bool commit = true)
        {
            using var prepared = await store.PrepareClient110AchievementProjectionAsync(account, new(1, 101), token);
            var outcome = (Client110AchievementOutcome)prepared.Success.Outcome!;
            if (commit)
            {
                Check.True(prepared.Commit() is null);
                account = outcome.Account ?? account;
            }
            return outcome.Projection!.Points;
        }
        Check.Equal(924, await EarnStage());
        var projection = await store.ReadClient110AchievementsAsync(account, token);
        Check.Equal(924, projection.Points);
        Check.Equal(924, projection.Categories.Single(row => row.Id == 1).Progress);
        var assets = await store.ReadAssetsAsync(account, token);
        var session = new SessionSnapshot(true, 0, null);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var open = Client110ReturnRules.Plan(account, assets, null, new(0, Client110ReturnOperation.Project, 0),
            session, returns, now, 1, projection.Points);
        using (var write = await store.PrepareClient110ReturnAsync(account, assets, open, token))
            write.Commit();
        Check.Equal(0, Client110ReturnMissionProof.Check(mission, account, assets, session, now, now, achievementPoints: 999));
        Check.Equal(1, Client110ReturnMissionProof.Check(mission, account, assets, session, now, now, achievementPoints: 1000));
        var previous = (await store.ReadClient110ReturnAsync(account, token)).State!;
        var forged = Client110ReturnRules.Plan(account, assets, previous, new(1, Client110ReturnOperation.ClaimMission, 221),
            session, returns, now, 1, achievementPoints: 1000);
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var refused = await store.PrepareClient110ReturnAsync(account, assets, forged, token);
        });
        Check.True(!(await store.ReadClient110ReturnAsync(account, token)).State!.ClaimedMissions.Contains(221));

        await Select(4);
        assets = await store.ReadAssetsAsync(account, token);
        using (var abandoned = await store.PrepareGameplayChangeAsync(account, assets, LevelUp(80), assets, token))
            Check.Equal((byte)80, abandoned.ProposedAccount.Selected!.Level);
        Check.Equal(924, (await store.ReadClient110AchievementsAsync(account, token)).Points);
        Check.Equal(0, (await store.ReadClient110ReturnAsync(account, token)).State!.Progress.GetValueOrDefault(221));

        async Task RaiseLevel(byte level)
        {
            var currentAssets = await store.ReadAssetsAsync(account, token);
            using var write = await store.PrepareGameplayChangeAsync(account, currentAssets, LevelUp(level), currentAssets, token);
            write.Commit();
            account = write.ProposedAccount;
        }

        await RaiseLevel(80);
        Check.Equal(924, (await store.ReadClient110AchievementsAsync(account, token)).Points);
        Check.Equal(980, await EarnStage());
        await RaiseLevel(90);
        Check.Equal(1005, await EarnStage(commit: false));
        Check.Equal(980, (await store.ReadClient110AchievementsAsync(account, token)).Points);
        Check.Equal(0, (await store.ReadClient110ReturnAsync(account, token)).State!.Progress.GetValueOrDefault(221));
        var prize = Resolve(10327328) ?? throw new InvalidDataException("Achievement 1000-point reward is missing");
        var inventory = await store.ReadAssetsAsync(account, token);
        ushort first = LocalItemRules.BagFirstSlot(prize);
        byte location = LocalItemRules.BagLocation(prize);
        int available = LocalItemQuickSlots.AcquisitionSlots(prize, inventory)
            .Count(slot => !LocalItemRules.All(inventory).Any(row => row.Location == location && row.Slot == slot));
        Check.True(available > 0);
        const uint fillerBase = 610000000;
        var filler = Enumerable.Range(0, available).Select(index =>
            new LocalAssetGrant(Stackable(fillerBase + checked((uint)index)) with
                { FirstBagSlot = first, LastBagSlot = prize.LastBagSlot }, 1, new(0, 0))).ToImmutableArray();
        await ChangeBag(inventory, [], filler);
        var full = await store.ReadAssetsAsync(account, token);
        try
        {
            _ = await EarnStage();
            throw new InvalidOperationException("A full bag must reject the achievement claim");
        }
        catch (InvalidDataException error) when (error.Message == LocalAssetMutations.DestinationFullReason) { }
        Check.True(LocalItemRules.SameAssets(full, await store.ReadAssetsAsync(account, token)));
        Check.Equal(980, (await store.ReadClient110AchievementsAsync(account, token)).Points);
        Check.Equal(0, (await store.ReadClient110ReturnAsync(account, token)).State!.Progress.GetValueOrDefault(221));
        var freed = full.Items.Single(row => row.Template.TemplateId == fillerBase);
        await ChangeBag(full, [new(freed.InstanceId, freed.Count)], []);
        Check.Equal(1005, await EarnStage());

        var granted = await store.ReadAssetsAsync(account, token);
        Check.Equal(1U, granted.Items.Single(row => row.Template.TemplateId == 10327328).Count);
        await ChangeBag(granted, granted.Items.Where(row => row.Template.TemplateId >= fillerBase)
            .Select(row => new LocalAssetDebit(row.InstanceId, row.Count)).ToImmutableArray(), []);

        async Task ChangeBag(LocalAssetsSnapshot current, ImmutableArray<LocalAssetDebit> removals,
            ImmutableArray<LocalAssetGrant> additions)
        {
            var planned = LocalAssetMutations.PlanChange(account, current, removals, additions, new());
            using var write = await store.PrepareGameplayChangeAsync(account, current, account.Selected!, planned, token);
            write.Commit();
            account = write.ProposedAccount;
        }
        await RaiseLevel(110);
        Check.Equal(1155, await EarnStage());
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var duplicate = await store.PrepareClient110AchievementProjectionAsync(account, new(2, 101007), token);
        });
        assets = await store.ReadAssetsAsync(account, token);
        var cold = new MySqlStateStore(lease);
        cold.InitializeClient110Achievements(achievements, Resolve);
        await cold.InitializeClient110ReturnAsync(returns, cloudEnabled: false, token);
        Check.Equal(1155, (await cold.ReadClient110AchievementsAsync(account, token)).Points);
        var saved = (await cold.ReadClient110ReturnAsync(account, token)).State!;
        Check.Equal(1, saved.Progress.GetValueOrDefault(221));
        var claim = Client110ReturnRules.Plan(account, assets, saved, new(2, Client110ReturnOperation.ClaimMission, 221),
            session, returns, now, 1, achievementPoints: 1155);
        using (var abandonedClaim = await cold.PrepareClient110ReturnAsync(account, assets, claim, token))
            Check.Equal(10U, abandonedClaim.ProposedAssets.Items.Single(row => row.Template.TemplateId == 2660671).Count);
        Check.True(!(await cold.ReadClient110ReturnAsync(account, token)).State!.ClaimedMissions.Contains(221));
        using (var award = await cold.PrepareClient110ReturnAsync(account, assets, claim, token))
        {
            award.Commit();
            account = award.ProposedAccount;
        }
        Check.Equal(10U, (await cold.ReadAssetsAsync(account, token)).Items.Single(row => row.Template.TemplateId == 2660671).Count);
        Check.True((await cold.ReadClient110ReturnAsync(account, token)).State!.ClaimedMissions.Contains(221));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
        {
            using var duplicate = await cold.PrepareClient110ReturnAsync(account, assets, claim, token);
        });
        await Select(0);
        Check.Equal(1155, (await cold.ReadClient110AchievementsAsync(account, token)).Points);
        // Existing characters may predate the achievement observer.
        await Select(5);
        var legacy = new MySqlStateStore(lease);
        var legacyAssets = await legacy.ReadAssetsAsync(account, token);
        using (var write = await legacy.PrepareGameplayChangeAsync(account, legacyAssets, LevelUp(50), legacyAssets, token))
        {
            write.Commit();
            account = write.ProposedAccount;
        }
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.CharacterList, Selected = null }, false, token));
        foreach (int job in new[] { 4, 5 })
            account = MySqlLocalEntryTests.Commit(await store.PrepareDeleteCharacterAsync(account,
                account.Characters.Single(row => row.Job == job), token));
        await Select(0);
        projection = await cold.ReadClient110AchievementsAsync(account, token);
        Check.Equal(1155, projection.Points);
        Check.Equal(50, projection.Entries.Single(row => row.Id == 101008).Progress);
        Check.Equal(1, projection.Entries.Single(row => row.Id == 101008).Stage);
        Check.Equal(13, projection.Entries.Single(row => row.Id == 101007).Stage);
        using (var historical = await cold.PrepareClient110AchievementProjectionAsync(account, new(2, 101008), token))
        {
            var result = (Client110AchievementOutcome)historical.Success.Outcome!;
            Check.Equal(1166, result.Projection!.Points);
            Check.True(historical.Commit() is null);
            account = result.Account ?? account;
        }
        await Check.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var duplicate = await cold.PrepareClient110AchievementProjectionAsync(account, new(2, 101008), token);
        });
        await Check.ThrowsAsync<LocalEntryLeaseException>(async () =>
        {
            _ = await cold.ReadClient110AchievementsAsync(account with { OwnerGuid = Guid.NewGuid() }, token);
        });
    }

    private sealed record SetAccountCommand(LocalAccountSnapshot Account) : SessionCommand;

    private sealed record SetAccountOutcome(LocalAccountSnapshot Account) : IModuleOutcome
    {
        public string Status => "Applied";
        public ImmutableArray<IModuleState> StateChanges => [Account];
    }

    private sealed class AchievementProjectionTestExecutor(bool supportAchievements) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SetAccountCommand set)
                return ValueTask.FromResult(new CommandEffect("SetAccount", new SetAccountOutcome(set.Account)));
            if (command is Client110AchievementProjectCommand)
            {
                if (!supportAchievements)
                    throw new NotSupportedException("Achievements not mounted");
                var selected = context.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
                var projection = new Client110AchievementProjection(
                    0,
                    [new(1, 1, 0), new(101, 1, 0)],
                    [new(101003, 1, selected.Level)]);
                return ValueTask.FromResult(new CommandEffect("Client110Achievement", new Client110AchievementOutcome(projection)));
            }
            throw new NotSupportedException(command.GetType().Name);
        }
    }

    private sealed class DelegateFrameHandler(Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> handle) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => handle(packet, context, token);
    }

    private static async Task RealtimeProjection()
    {
        var owner = Guid.NewGuid();
        var stats = new LocalCharacterStats(ImmutableDictionary<string, long>.Empty.Add("Hp", 250));
        var character = new LocalCharacter(1, 0, "剑魂", 0, 89, 1, 1, stats, 1, 0, 100, 100, 0, 0, new('A', 64));
        var account = new LocalAccountSnapshot("tester", owner, 1, LocalEntryPhase.TownReady, [character], character);

        await using var session = new GameSession(8, new AchievementProjectionTestExecutor(supportAchievements: true));
        await session.SubmitAsync(new SetAccountCommand(account), default);

        var frames = new List<WirePacket>();
        var context = new RouteContext(
            session,
            (raw, _) =>
            {
                frames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask);

        WirePacket Packet(ushort opcode, ushort seq)
            => PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, []),
                TransportKind.Game, PacketDirection.ClientToServer);

        // 1. C39 普通击杀（等级/任务无变化）不应触发 N2176
        var noChange = Client110AchievementModule.AfterTownProgress(
            new DelegateFrameHandler((_, _, _) => ValueTask.FromResult(new RouteResult("LocalDungeonCombatAccepted"))));
        await noChange.HandleAsync(Packet(39, 1), context, default);
        Check.Equal(0, frames.Count(f => f.Opcode == Client110AchievementPackets.NoticeOpcode));

        // 2. C39 副本内升级应实时推送 N2176
        var leveled = character with { Level = 90, Revision = 2 };
        var levelUpHandler = Client110AchievementModule.AfterTownProgress(
            new DelegateFrameHandler(async (_, ctx, ct) =>
            {
                await ctx.Session.SubmitAsync(new SetAccountCommand(account with { Characters = [leveled], Selected = leveled }), ct);
                return new RouteResult("LocalDungeonCombatAccepted");
            }));
        await levelUpHandler.HandleAsync(Packet(39, 2), context, default);
        Check.Equal(1, frames.Count(f => f.Opcode == Client110AchievementPackets.NoticeOpcode));

        // 3. C46 副本通关结算（即使等级未变，Revision 推进）应实时推送 N2176
        var cleared = leveled with { Revision = 3 };
        var clearHandler = Client110AchievementModule.AfterTownProgress(
            new DelegateFrameHandler(async (_, ctx, ct) =>
            {
                await ctx.Session.SubmitAsync(new SetAccountCommand(account with { Characters = [cleared], Selected = cleared }), ct);
                return new RouteResult("LocalDungeonSettlementCompleted");
            }));
        await clearHandler.HandleAsync(Packet(46, 3), context, default);
        Check.Equal(2, frames.Count(f => f.Opcode == Client110AchievementPackets.NoticeOpcode));

        // 4. TryProjectAsync 在未挂载成就执行器时应安全忽略
        await using var bareSession = new GameSession(8, new AchievementProjectionTestExecutor(supportAchievements: false));
        await bareSession.SubmitAsync(new SetAccountCommand(account), default);
        var bareFrames = new List<WirePacket>();
        var bareContext = new RouteContext(
            bareSession,
            (raw, _) =>
            {
                bareFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask);
        await Client110AchievementModule.TryProjectAsync(bareContext, 4, default);
        Check.Equal(0, bareFrames.Count);
    }
}
