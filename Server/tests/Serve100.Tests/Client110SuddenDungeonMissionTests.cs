using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110SuddenDungeonMissionTests
{
    public static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("Parse suddendungeonmissionsystem.etc, roll entry, bidirectional warp and N2174/N2175 wire layout",
            EtcParseEntryWarpAndPackets);
        yield return ("110CN sudden mission and ordinary runs commit monster and boss deaths then settle exactly once",
            SuddenMissionCombatAndSettlement);
        yield return ("Sudden mission clear dummy 407003631 grants bag rewards with replay idempotency and mail fallback",
            ClearDummyRewardsBagAndMailFallback);
    }

    private sealed class Rooms(LocalDungeonDefinition selected) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate, byte level) => [selected.Id];
        public LocalDungeonDefinition? Get(int gate, uint id, byte level) => id == selected.Id ? selected : null;
    }

    private sealed class Experience : ILocalDungeonExperienceCatalog
    {
        public string Hash => new('E', 64);
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 20;
    }

    private static async Task SuddenMissionCombatAndSettlement()
    {
        const uint id = 100002950;
        var room = new LocalDungeonRoom(4, 1, 100006098, [new(11, 100, 0), new(12, 100, 3)]);
        var prepared = new LocalDungeonDefinition(id, 1, 0, 4, 1, room)
        {
            Rooms = [room], ResourceHash = new('A', 64), SelectableDifficulties = [0, 1],
            SuddenMissionConfig = LocalDungeonCatalog.ParseSuddenDungeonMissionEtc(SampleEtc).BuildForDungeon(id, 7, 2)
        };
        var drops = DungeonDropResourceTests.StoryDrops(prepared);
        var materials = LocalAwakeningMaterialDropCatalog.Parse(AwakeningMaterialResourceTests.Source(),
            LocalAwakeningMaterialDropCatalog.PrepareIds.Select(DungeonDropIntegrationTests.SealTemplate), [prepared]);
        var selected = prepared.SelectDifficulty(1)!;
        foreach (var (seed, triggered) in new[] { (4u, true), (1u, false) })
        {
            var runtime = LocalSuddenDungeonMissionRules.ApplyEntry(selected, seed);
            Check.Equal(triggered, runtime.SuddenMission is not null);
            var store = new SqliteStateStore(Path.Combine(Program.Work, $"sudden-{Guid.NewGuid():N}.db"));
            await store.InitializeLocalEntryAsync(default);
            LocalAccountSnapshot account;
            using (var write = await store.PrepareLoginAsync(Guid.NewGuid(), default))
            { write.Commit(); account = write.Proposed; }
            using (var write = await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.CharacterList }, false, default))
            { write.Commit(); account = write.Proposed; }
            var template = new LocalEntryTests.SyntheticTemplates().Get(0)! with
                { Gameplay = new([], new(0, 13, 0, 0, 156, 156, 0, 100, 80), LocalQuestState.Empty, true) };
            using (var write = await store.PrepareCreateAsync(account, "SUDDEN", template, 1, default))
            { write.Commit(); account = write.Proposed; }
            using (var write = await store.PrepareSaveAsync(account, account with
                { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single() }, false, default))
            { write.Commit(); account = write.Proposed; }
            var owner = account.OwnerGuid;
            ushort player = account.Selected!.Id;
            var run = new LocalDungeonState(owner, account.Epoch, player, LocalDungeonPhase.Ready, 324, [id], runtime, seed)
            {
                RunId = Guid.NewGuid(), ActorFirst = 402, RewardLevel = account.Selected.Level,
                StartedAtTimestamp = Stopwatch.GetTimestamp(), Room = room,
                Visited = [(room.X, room.Y)], InitializedRooms = [(room.X, room.Y)]
            };
            ushort first = LocalDungeonNavigation.ActorBase(run);
            ushort boss = checked((ushort)(first + 1));
            var states = ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), account)
                .Add(typeof(LocalAssetsSnapshot), await store.ReadAssetsAsync(account, default))
                .Add(typeof(LocalDungeonState), run);
            var combat = new LocalDungeonCombatExecutor(store, new LocalGameplayRulesTests.QuestCatalog(),
                new LocalGameplayRulesTests.ProgressionCatalog(), new Experience(), new FoundationExecutor(), true,
                drops, materialDrops: materials);
            var executor = new LocalDungeonSettlementExecutor(store, store, combat);
            async Task<IModuleOutcome> Send(SessionCommand command)
            {
                var effect = await executor.ExecuteAsync(command, new(owner, new(true, 0, null, states)), default);
                using var write = effect.Prepared;
                var result = (write is null ? effect : write.Commit() ?? write.Success).Outcome!;
                foreach (var state in result.StateChanges) states = states.SetItem(state.GetType(), state);
                return result;
            }
            LocalDungeonDeathCommand Death(ushort actor)
            {
                var bytes = new byte[88];
                BinaryPrimitives.WriteUInt32LittleEndian(bytes, actor);
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), player);
                bytes[30] = 1;
                return new(actor, player, bytes.ToImmutableArray());
            }
            var mob = (LocalDungeonCombatOutcome)await Send(Death(first));
            Check.True(mob.Result == LocalDungeonCombatStatus.Accepted, mob.Reason ?? mob.Status);
            Check.True(!mob.Run.DungeonCleared);
            // Rebuild from the committed checkpoint, without carrying over any runtime template reference.
            if (triggered)
            {
                var reloaded = await store.ReadLocalEntryAsync(owner, account.Epoch, default);
                var restored = reloaded.Selected!.Gameplay.DungeonCheckpoint!.Restore(reloaded, new Rooms(selected));
                Check.True(restored.DeadActors.Contains(first) && !restored.DeadActors.Contains(boss));
                Check.Equal(runtime.SuddenMission!.MapId, restored.Definition!.SuddenMission!.MapId);
                Check.True(!ReferenceEquals(restored.Definition, runtime));
                states = states.SetItem(typeof(LocalDungeonState), restored with
                    { Phase = LocalDungeonPhase.Ready, InitializedRooms = run.InitializedRooms });
            }
            var kill = (LocalDungeonCombatOutcome)await Send(Death(boss));
            Check.True(kill.Result == LocalDungeonCombatStatus.Accepted, kill.Reason ?? kill.Status);
            Check.True(kill.Run.DungeonCleared && kill.DungeonClearCommitted);
            Check.Equal(LocalDungeonCombatStatus.Replay, ((LocalDungeonCombatOutcome)await Send(Death(boss))).Result);
            var confirm = LocalDungeonSettlementTests.Confirmation(boss, player);
            Check.Equal(LocalDungeonSettlementStatus.Entered, ((LocalDungeonSettlementOutcome)await Send(confirm)).Result);
            var play = LocalDungeonSettlementTests.Play();
            var settled = (LocalDungeonSettlementOutcome)await Send(play);
            Check.True(settled.Result == LocalDungeonSettlementStatus.Completed, settled.Reason ?? settled.Status);
            Check.Equal(LocalDungeonSettlementStatus.ResultReplay, ((LocalDungeonSettlementOutcome)await Send(play)).Result);
            var durable = await store.ReadLocalEntryAsync(owner, account.Epoch, default);
            var saved = await store.ReadAssetsAsync(durable, default);
            Check.Equal(2, saved.Receipts.Keys.Count(k => k.StartsWith("dungeon-death:", StringComparison.Ordinal)));
            Check.Equal(2, saved.Receipts.Keys.Count(k => k.StartsWith("dungeon-settlement:", StringComparison.Ordinal)));
            Check.True(saved.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(run)));
            Check.True(saved.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)));
            Check.Equal(settled.Account.Selected!.Revision, durable.Selected!.Revision);
            Check.True(!saved.Receipts.ContainsKey(LocalSuddenDungeonMissionRules.RewardReceiptKey(run.RunId)));

            if (runtime.SuddenMission is not { } mission) continue;
            Check.True(prepared.MatchesPreparedVariant(runtime));
            Check.True(prepared.MatchesPreparedVariant(LocalSuddenDungeonMissionRules.ApplyEntry(selected, seed)));
            foreach (var invalid in new[]
            {
                run with { Seed = 1 },
                run with { Definition = runtime with { Warps = [] } },
                run with { Definition = runtime with { Rooms = runtime.Rooms.RemoveAt(1) } },
                run with { Definition = runtime with { SuddenMission = mission with { Rewards = [] } } },
                run with { Definition = runtime with { ResourceHash = new('F', 64) } },
                run with { Definition = LocalSuddenDungeonMissionRules.ApplyEntry(selected with { Difficulty = 4 }, seed) }
            })
            {
                Check.Throws<InvalidDataException>(() => drops.Roll(invalid, first, room.Monsters[0]));
                Check.Throws<InvalidDataException>(() => materials.Roll(invalid, first, room.Monsters[0]));
            }
        }
    }

    private const string SampleEtc = """
        [dummy map index]
        400004859
        [appear dungeon index]
        100002950 35000 0 100002952 30000 0
        [/appear dungeon index]

        [fixed object by dungeon index]
        100002950 4 1 100002952 4 0
        [/fixed object by dungeon index]

        [dungeon mission]
        [add info]
        400004860 490019075
        [appear probability]
        1000
        [base reward]
        10327124 1
        [etc reward]
        100002950 0 10327124 1 100002950 1 10345096 1
        [/etc reward]
        [/dungeon mission]

        [dungeon mission]
        [add info]
        400004861 490019075
        [appear probability]
        1000
        [base reward]
        10327124 1
        [etc reward]
        100002950 0 10327124 1 100002950 1 10345096 1
        [/etc reward]
        [/dungeon mission]
        """;

    private static Task EtcParseEntryWarpAndPackets()
    {
        var table = LocalDungeonCatalog.ParseSuddenDungeonMissionEtc(SampleEtc);
        Check.Equal(2, table.AppearProbabilityByDungeon.Count);
        Check.Equal(35000u, table.AppearProbabilityByDungeon[100002950u]);
        Check.Equal((4, 1), (table.PortalRoomByDungeon[100002950u].X, table.PortalRoomByDungeon[100002950u].Y));
        Check.Equal(2, table.Missions.Length);
        Check.Equal(400004860u, table.Missions[0].MapId);
        Check.Equal(400004861u, table.Missions[1].MapId);

        var config = table.BuildForDungeon(100002950u, dummyX: 7, dummyY: 2);
        Check.True(config is not null, "Config must be built for eligible dungeon 100002950");
        Check.Equal((byte)7, config!.DummyX);
        Check.Equal((byte)2, config.DummyY);
        Check.Equal((byte)4, config.PortalX);
        Check.Equal((byte)1, config.PortalY);

        var rStart = new LocalDungeonRoom(0, 1, 100006090u, [], Gates: 1);
        var rPortal = new LocalDungeonRoom(4, 1, 100006093u, [new LocalDungeonMonster(109013940u, 110, 0, BlocksRoom: true)], Gates: 5);
        var rBoss = new LocalDungeonRoom(5, 1, 100006099u, [new LocalDungeonMonster(109013999u, 110, 3, BlocksRoom: true)], Gates: 4);
        var baseDef = new LocalDungeonDefinition(100002950u, 110, 0, 5, 1, rStart)
        {
            Difficulty = 1,
            Rooms = [rStart, rPortal, rBoss],
            SuddenMissionConfig = config
        };

        // Find one triggering seed and one non-triggering seed deterministically.
        LocalDungeonDefinition? triggered = null;
        LocalDungeonDefinition? skipped = null;
        uint triggerSeed = 0;
        for (uint s = 1; s < 500 && (triggered is null || skipped is null); s++)
        {
            var applied = LocalSuddenDungeonMissionRules.ApplyEntry(baseDef, s);
            if (applied.SuddenMission is not null && triggered is null)
            {
                triggered = applied;
                triggerSeed = s;
            }
            else if (applied.SuddenMission is null && skipped is null)
            {
                skipped = applied;
            }
        }
        Check.True(triggered is not null, "Expected at least one seed to trigger sudden mission");
        Check.True(skipped is not null, "Expected at least one seed to skip sudden mission");
        Check.Equal(3, skipped!.Rooms.Length);
        Check.Equal(4, triggered!.Rooms.Length);

        // Same seed produces identical mission (critical for solo/party determinism & checkpoint restore).
        var reapplied = LocalSuddenDungeonMissionRules.ApplyEntry(baseDef, triggerSeed);
        Check.Equal(triggered.SuddenMission!.MissionIndex, reapplied.SuddenMission!.MissionIndex);
        Check.Equal(triggered.SuddenMission.MapId, reapplied.SuddenMission.MapId);
        Check.Equal(2, triggered.SuddenMission.Rewards.Length);
        Check.Equal(10327124u, triggered.SuddenMission.Rewards[0].ItemId);
        Check.Equal(10345096u, triggered.SuddenMission.Rewards[1].ItemId);

        // Bidirectional warp: Portal(4,1) -> Mission(7,2) requires portal room cleared; Mission(7,2) -> Portal(4,1) works even before killing cleardummy.
        var missionRoom = triggered.Rooms.Single(r => r.X == 7 && r.Y == 2);
        Check.Equal(1, missionRoom.Monsters.Length);
        Check.Equal(LocalSuddenDungeonMissionRules.ClearDummyCode, missionRoom.Monsters[0].Code);
        Check.True(!missionRoom.Monsters[0].BlocksRoom, "cleardummy must not block return warp on mission timeout");

        var runInPortalUnclear = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 324, [], triggered, triggerSeed)
        {
            Room = rPortal
        };
        bool blockedBeforeClear = false;
        try { _ = LocalDungeonNavigation.Destination(runInPortalUnclear, 7, 2); }
        catch (InvalidDataException) { blockedBeforeClear = true; }
        Check.True(blockedBeforeClear, "Portal warp must stay closed until portal room monsters are cleared");

        var runInPortalCleared = runInPortalUnclear with { ClearedRooms = ImmutableHashSet.Create<(byte, byte)>((4, 1)) };
        var destMission = LocalDungeonNavigation.Destination(runInPortalCleared, 7, 2);
        Check.Equal(triggered.SuddenMission.MapId, destMission.MapId);

        var runInMission = runInPortalCleared with { Room = destMission };
        var destReturn = LocalDungeonNavigation.Destination(runInMission, 4, 1);
        Check.Equal(rPortal.MapId, destReturn.MapId);

        // N2174 wire format: 16B = 4 x I32(missionIndex, 0, portalX, portalY)
        byte[] n2174 = Client110DungeonPackets.SuddenDungeonMissionAppearN2174(triggered.SuddenMission.MissionIndex, 4, 1);
        Check.Equal(16, n2174.Length);
        Check.Equal(triggered.SuddenMission.MissionIndex, BinaryPrimitives.ReadInt32LittleEndian(n2174.AsSpan(0, 4)));
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(n2174.AsSpan(4, 4)));
        Check.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(n2174.AsSpan(8, 4)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n2174.AsSpan(12, 4)));

        // N2175 wire format: 6B on fail; 10 + 188*count on success
        byte[] n2175Fail = Client110DungeonPackets.SuddenDungeonMissionResultN2175(isSuccess: false, deliveredToInventory: false);
        Check.Equal(6, n2175Fail.Length);
        Check.Equal((byte)0, n2175Fail[0]);
        Check.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(n2175Fail.AsSpan(1, 4)));
        Check.Equal((byte)0, n2175Fail[5]);

        byte[] n2175Bag = Client110DungeonPackets.SuddenDungeonMissionResultN2175(
            isSuccess: true,
            deliveredToInventory: true,
            [(10327124u, 1u), (10345096u, 1u)]);
        Check.Equal(10 + 2 * 188, n2175Bag.Length);
        Check.Equal((byte)1, n2175Bag[0]);
        Check.Equal((byte)1, n2175Bag[5]);
        Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(n2175Bag.AsSpan(6, 4)));
        Check.Equal(10327124u, BinaryPrimitives.ReadUInt32LittleEndian(n2175Bag.AsSpan(10 + 2, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n2175Bag.AsSpan(10 + 6, 4)));
        Check.Equal(10345096u, BinaryPrimitives.ReadUInt32LittleEndian(n2175Bag.AsSpan(10 + 188 + 2, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n2175Bag.AsSpan(10 + 188 + 6, 4)));

        return Task.CompletedTask;
    }

    private static Task ClearDummyRewardsBagAndMailFallback()
    {
        var owner = Guid.NewGuid();
        var character = new LocalCharacter(1, 0, "测试角色", 0, 110, 1, 1, new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 0, 0, 0, 0, 0, 0, new string('0', 64));
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, owner, 1, LocalEntryPhase.TownReady, [character], character);
        var assets = new LocalAssetsSnapshot(owner, 1, character.Id, character.Revision, []);

        LocalItemTemplate MakeBox(uint id) => new(
            id,
            LocalItemKind.Stackable,
            FirstBagSlot: 65,
            LastBagSlot: 120,
            WornSlot: ushort.MaxValue,
            NativeStackLimit: 1000,
            MaximumDurability: 0,
            MinimumLevel: 1,
            UsableJobs: 0xFFFF,
            ResourceHash: new string('a', 64));

        var tBase = MakeBox(10327124u);
        var tDiff = MakeBox(10345096u);
        LocalItemTemplate? Lookup(uint id) => id == tBase.TemplateId ? tBase : id == tDiff.TemplateId ? tDiff : null;

        var active = new LocalSuddenDungeonMissionActive(
            MissionIndex: 2,
            MapId: 400004862u,
            PortalX: 4,
            PortalY: 1,
            DummyX: 7,
            DummyY: 2,
            Rewards: [new(10327124u, 1u), new(10345096u, 1u)]);

        var rStart = new LocalDungeonRoom(0, 1, 100006090u, [], Gates: 1);
        var rMission = new LocalDungeonRoom(7, 2, 400004862u, [new LocalDungeonMonster(LocalSuddenDungeonMissionRules.ClearDummyCode, 1, 0, BlocksRoom: false)], Gates: 0);
        var def = new LocalDungeonDefinition(100002950u, 110, 0, 5, 1, rStart)
        {
            Difficulty = 1,
            Rooms = [rStart, rMission],
            SuddenMission = active
        };
        var run = new LocalDungeonState(owner, 1, character.Id, LocalDungeonPhase.Ready, 324, [], def, Seed: 42)
        {
            RunId = Guid.NewGuid(),
            Room = rMission
        };

        Check.True(LocalSuddenDungeonMissionRules.IsClearDummy(def, rMission, rMission.Monsters[0]), "407003631 in mission room must match IsClearDummy");

        // 1. Bag delivery + idempotent replay guard
        var (chBag, assetsBag, outcomeBag) = LocalSuddenDungeonMissionRules.TryGrantCompletionRewards(
            account, character, assets, run, Lookup, DateTimeOffset.UtcNow);
        Check.True(outcomeBag is not null, "Expected bag reward outcome");
        Check.True(outcomeBag!.DeliveredToInventory, "Rewards should land in bag when space is available");
        Check.Equal(2, outcomeBag.Items.Length);
        Check.True(assetsBag.Items.Any(i => i.Template.TemplateId == 10327124u && i.Count == 1u), "Base reward missing from inventory");
        Check.True(assetsBag.Items.Any(i => i.Template.TemplateId == 10345096u && i.Count == 1u), "Difficulty reward missing from inventory");

        var (_, assetsReplay, outcomeReplay) = LocalSuddenDungeonMissionRules.TryGrantCompletionRewards(
            account, chBag, assetsBag, run, Lookup, DateTimeOffset.UtcNow);
        Check.True(outcomeReplay is null, "Replay must not grant sudden mission rewards a second time");
        Check.Equal(assetsBag.Items.Length, assetsReplay.Items.Length);

        // 2. Full consumable bag -> automatic system mail fallback (N2175 byte[5] = 0)
        var filler = MakeBox(10300001u);
        var filledItems = ImmutableArray.CreateBuilder<LocalItemAsset>();
        for (int s = 0; s < 56; s++)
            filledItems.Add(new LocalItemAsset(Guid.NewGuid(), filler, 1, LocalItemRules.BagLocation(filler), (ushort)(65 + s), new(0, 0), [], []));
        foreach (int qs in LocalItemQuickSlots.Positions)
            filledItems.Add(new LocalItemAsset(Guid.NewGuid(), filler, 1, LocalItemRules.BagLocation(filler), (ushort)qs, new(0, 0), [], []));
        var fullAssets = assets with { Items = filledItems.ToImmutable() };
        var runMail = run with { RunId = Guid.NewGuid() };

        var (chMail, assetsMail, outcomeMail) = LocalSuddenDungeonMissionRules.TryGrantCompletionRewards(
            account, character, fullAssets, runMail, Lookup, DateTimeOffset.UtcNow);
        Check.True(outcomeMail is not null, "Expected mail fallback outcome when bag is full");
        Check.True(!outcomeMail!.DeliveredToInventory, "Full bag must fall back to mail (N2175 byte[5]=0)");
        Check.True(outcomeMail.MailId != 0, "Mail fallback must produce a non-zero MailId");
        var mail = chMail.Gameplay.Mailbox.Mails.Single(m => m.MailId == outcomeMail.MailId);
        Check.Equal(2, mail.Attachments.Length);
        Check.True(assetsMail.Receipts.ContainsKey(LocalSuddenDungeonMissionRules.RewardReceiptKey(runMail.RunId)), "Mail fallback must record idempotent receipt");

        return Task.CompletedTask;
    }
}
