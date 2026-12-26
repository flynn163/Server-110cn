using System.Buffers.Binary;
using System.Collections.Immutable;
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
        yield return ("Sudden mission clear dummy 407003631 grants bag rewards with replay idempotency and mail fallback",
            ClearDummyRewardsBagAndMailFallback);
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
