using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110HostRubyHopeBPTests
{
    private const int HopeGate = LocalOperationHopeLayout.Gate;
    private const int BlackPurgatoryDailyGate = 162;
    private const uint HopeBossCode = 107002892u;
    private const ushort HopeMissionId = 6171;
    private const uint HopeMaterialId = 10307438u;
    private const uint BlackPurgatoryMaterialId = 500u;

    private static readonly string HexHashD = new('D', 64);
    private static readonly string HexHashE = new('E', 64);
    private static readonly string HexHashF = new('F', 64);

    private static readonly uint[] BlackPurgatoryDailyIds = [100000522u, 100000523u, 100000524u, 100000525u];

    private static readonly LocalItemTemplate HopeMaterialTemplate =
        new(HopeMaterialId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000000, 0, 1, ushort.MaxValue, HexHashF);

    private static readonly LocalItemTemplate BlackPurgatoryMaterialTemplate =
        new(BlackPurgatoryMaterialId, LocalItemKind.Stackable, 120, 175, ushort.MaxValue, 1000000, 0, 1, ushort.MaxValue, HexHashD)
        {
            PvfGiftItem = true
        };

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Ruby C1875 37B (13B NativePrefix + 24B) query/compound/replay and 100-cap 24B preservation",
            RubyCompoundC1875Client110AndLegacy100);
        yield return ("110CN Ruby C1719 20B claim emits 188B N14 + N1738 + ACK1719 while 100-cap preserves 153B N14",
            RubyTreasureClaimC1719Emits188ByteN14);
        yield return ("110CN Ruby C1719 direct claim after town return and sequential claim without empty query",
            RubyTreasureClaimC1719DirectAfterTownReturnWithoutQuery);
        yield return ("110CN Ruby Gate=180 C15 selector, C16 entry, C39 boss clear and next-floor emit N1736/N1737/N1738 + 0B N31",
            RubyGate180SelectorEntryClearAndContinuation);
        yield return ("110CN Operation Hope (Gate=77) and Black Purgatory Daily (Gate=162) routing, N35 cards, N537/N1734 and 188B N14/N13",
            OperationHopeAndBlackPurgatoryDaily110EndToEnd);
        yield return ("110CN Operation Hope selector admits the native quest rows while legacy remains unchanged",
            OperationHopeSelectorAcceptsNativeQuestRows);
    }

    private static Task OperationHopeSelectorAcceptsNativeQuestRows()
    {
        const string legacy = "[dungeon]\n8523 [is clear quest] 6170\n[/dungeon]";
        const string native = """
            [dungeon]
            8523
            [is clear quest]
            6170 100003243
            [in progress]
            6300 100003243
            [in progress]
            6301
            [/dungeon]
            """;
        Check.True(LocalDungeonCatalog.IsOperationHopeSelector(legacy, isClient110: false));
        Check.True(LocalDungeonCatalog.IsOperationHopeSelector(native, isClient110: true));
        Check.True(!LocalDungeonCatalog.IsOperationHopeSelector(native, isClient110: false));
        Check.True(!LocalDungeonCatalog.IsOperationHopeSelector(native.Replace("6170", "6171"), isClient110: true));
        return Task.CompletedTask;
    }

    public static async Task RunAsync()
    {
        foreach (var (_, run) in Cases())
            await run();
    }

    // -------------------------------------------------------------------------
    // Case 1: C1875 37B (13B NativePrefix + 24B) under Client110Bridge vs 24B under 100-cap
    // -------------------------------------------------------------------------

    private static async Task RubyCompoundC1875Client110AndLegacy100()
    {
        // Protocol codec check: encrypted 40B C1875 trims cleanly to 37B (never 24B).
        byte[] prefix13 = [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB, 0xCC, 0xDD];
        byte[] wire37Query = BuildRubyCompound110(prefix13);
        Check.Equal(37, wire37Query.Length);
        using (var crypto = new Client110PacketCrypto(Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength).Select(i => (byte)(i * 7 + 3)).ToArray()))
        {
            byte[] encoded = Client110PacketCodec.EncodeGameC2S(1, 1875, 1, wire37Query, crypto);
            var decoded = Client110PacketCodec.DecodeGameC2S(encoded, crypto);
            Check.Equal(37, decoded.Body.Length);
            Check.Bytes(wire37Query, decoded.Body);
        }

        await using var host = await HostHarness.CreateAsync(
            initialArea: 2, // Gate 180
            dungeons: new RubyExtensionTests.Catalog(),
            itemTemplates: new RubyExtensionTests.Templates(),
            level: 100);

        ushort seq = 1;
        Check.Equal("LocalDungeonSelectorOpened", (await host.SendAsync(15, BuildSelectorBody(0), seq++)).Result.Outcome);

        // Progress through Ruby floors until a cleared hidden room with >= 3 tier-0/1 boxes is available.
        int[]? compoundSlots = null;
        for (int step = 0; step < 30; step++)
        {
            seq = await ClearOneRubyFloorAsync(host, seq);
            if (LocalRubyRoutes.Hidden(host.Run.Definition!.Id))
            {
                var treasury = LocalRubyTreasure.Read(host.Assets, DateTimeOffset.UtcNow);
                var visible = LocalRubyTreasure.VisibleSlots(treasury.Boxes);
                int[] eligible = visible
                    .Select((rawIndex, visibleIndex) => (rawIndex, visibleIndex))
                    .Where(pair => treasury.Boxes[pair.rawIndex] is 10312271u or 10312272u)
                    .Take(3)
                    .Select(pair => pair.visibleIndex)
                    .ToArray();
                if (eligible.Length == 3)
                {
                    compoundSlots = eligible;
                    break;
                }
            }
        }
        Check.True(compoundSlots is { Length: 3 }, "Synthetic Ruby progression must reach a cleared hidden room with 3 eligible boxes");

        long revisionBeforeQuery = host.Assets.Revision;

        // 1) Client110Bridge=true: 37B zero-count query returns N1738 only (no ACK1875) and makes no mutation.
        var (q110Res, q110Sent) = await host.SendAsync(1875, wire37Query, seq++, client110Bridge: true);
        Check.Equal("LocalRubyCompoundProjected", q110Res.Outcome);
        Check.Equal(1, q110Sent.Count);
        Check.Equal((byte)0, q110Sent[0].Class);
        Check.Equal((ushort)1738, q110Sent[0].Opcode);
        Check.Equal(revisionBeforeQuery, host.Assets.Revision);

        // 2) Client110Bridge=false (100-cap): 37B MUST be rejected with 3B ACK1875 [0, 0, 0].
        var (bad100Res, bad100Sent) = await host.SendAsync(1875, wire37Query, seq++, client110Bridge: false);
        Check.Equal("LocalRubyCompoundRejected", bad100Res.Outcome);
        Check.Equal(1, bad100Sent.Count);
        Check.Equal((byte)1, bad100Sent[0].Class);
        Check.Equal((ushort)1875, bad100Sent[0].Opcode);
        Check.Bytes([0, 0, 0], bad100Sent[0].Body);

        // 3) Client110Bridge=false (100-cap): 24B zero-count query passes unchanged.
        var (q100Res, q100Sent) = await host.SendAsync(1875, RubyExtensionTests.CompoundBody(), seq++, client110Bridge: false);
        Check.Equal("LocalRubyCompoundProjected", q100Res.Outcome);
        Check.Equal(1, q100Sent.Count);
        Check.Equal((byte)0, q100Sent[0].Class);
        Check.Equal((ushort)1738, q100Sent[0].Opcode);

        // 4) Client110Bridge=true: 37B composition commit strips 13B prefix, commits canonical 24B proof, emits N1738 + ACK1875 [1].
        var beforeTreasury = LocalRubyTreasure.Read(host.Assets, DateTimeOffset.UtcNow);
        int visibleBefore = LocalRubyTreasure.VisibleSlots(beforeTreasury.Boxes).Length;
        byte[] wire37Commit = BuildRubyCompound110(prefix13, compoundSlots!);
        Check.Equal(37, wire37Commit.Length);

        var (c110Res, c110Sent) = await host.SendAsync(1875, wire37Commit, seq++, client110Bridge: true);
        Check.Equal("LocalRubyCompoundCompounded", c110Res.Outcome);
        Check.True(c110Sent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[] { (0, 1738), (1, 1875) }),
            "C1875 compound commit must emit N1738 before ACK1875");
        Check.Bytes([1], c110Sent[1].Body);

        var afterTreasury = LocalRubyTreasure.Read(host.Assets, DateTimeOffset.UtcNow);
        int visibleAfter = LocalRubyTreasure.VisibleSlots(afterTreasury.Boxes).Length;
        Check.Equal(visibleBefore - 2, visibleAfter);
        Check.Bytes(LocalRubyPackets.Treasury(afterTreasury.Boxes, afterTreasury.Claimed), c110Sent[0].Body);
        long revisionAfterCommit = host.Assets.Revision;
        Check.True(revisionAfterCommit > revisionBeforeQuery, "C1875 compound must persist a new asset revision");

        // 5) Exact replay under Client110Bridge=true (37B) and under 100-cap (24B) both match the canonical 24B receipt.
        var (r110Res, r110Sent) = await host.SendAsync(1875, wire37Commit, seq++, client110Bridge: true);
        Check.Equal("LocalRubyCompoundReplay", r110Res.Outcome);
        Check.Bytes(c110Sent[0].Body, r110Sent[0].Body);
        Check.Bytes([1], r110Sent[1].Body);
        Check.Equal(revisionAfterCommit, host.Assets.Revision);

        var (r100Res, r100Sent) = await host.SendAsync(1875, RubyExtensionTests.CompoundBody(compoundSlots!), seq++, client110Bridge: false);
        Check.Equal("LocalRubyCompoundReplay", r100Res.Outcome);
        Check.Bytes(c110Sent[0].Body, r100Sent[0].Body);
        Check.Bytes([1], r100Sent[1].Body);
        Check.Equal(revisionAfterCommit, host.Assets.Revision);

        // 6) Malformed 36B C1875 under Client110Bridge=true is cleanly rejected with [0, 0, 0].
        var (bad110Res, bad110Sent) = await host.SendAsync(1875, new byte[36], seq++, client110Bridge: true);
        Check.Equal("LocalRubyCompoundRejected", bad110Res.Outcome);
        Check.Bytes([0, 0, 0], bad110Sent.Single().Body);
    }

    // -------------------------------------------------------------------------
    // Case 2: C1719 20B claim under Client110Bridge -> 188B N14 + N1738 + ACK1719 (vs 153B under 100-cap)
    // -------------------------------------------------------------------------

    private static async Task RubyTreasureClaimC1719Emits188ByteN14()
    {
        // Protocol codec check: encrypted 24B C1719 trims cleanly to 20B.
        byte[] claimSlot0 = RubyExtensionTests.Selection(0);
        Check.Equal(20, claimSlot0.Length);
        using (var crypto = new Client110PacketCrypto(Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength).Select(i => (byte)(i * 11 + 5)).ToArray()))
        {
            byte[] encoded = Client110PacketCodec.EncodeGameC2S(1, 1719, 1, claimSlot0, crypto);
            var decoded = Client110PacketCodec.DecodeGameC2S(encoded, crypto);
            Check.Equal(20, decoded.Body.Length);
            Check.Bytes(claimSlot0, decoded.Body);
        }

        await using var host = await HostHarness.CreateAsync(
            initialArea: 2, // Gate 180
            dungeons: new RubyExtensionTests.Catalog(),
            itemTemplates: new RubyExtensionTests.Templates(),
            level: 100);

        ushort seq = 1;
        Check.Equal("LocalDungeonSelectorOpened", (await host.SendAsync(15, BuildSelectorBody(0), seq++)).Result.Outcome);

        // Clear Ruby floors until at least 2 boxes are earned.
        for (int step = 0; step < 15 && LocalRubyTreasure.VisibleSlots(LocalRubyTreasure.Read(host.Assets, DateTimeOffset.UtcNow).Boxes).Length < 2; step++)
            seq = await ClearOneRubyFloorAsync(host, seq);

        var earned = LocalRubyTreasure.Read(host.Assets, DateTimeOffset.UtcNow);
        Check.True(LocalRubyTreasure.VisibleSlots(earned.Boxes).Length >= 2, "Must earn at least 2 Ruby boxes before claiming");

        // Ruby has no ordinary settlement board. C72 returns through the direct town path.
        var (exit, notices) = await host.SendAsync(72, [1, 2, 1], seq++);
        Check.Equal("LocalRevivalReturned", exit.Outcome);
        Check.Equal(LocalDungeonPhase.Idle, host.Run.Phase);
        Check.Equal(16, notices.Single(p => p.Class == 0 && p.Opcode == 23).Body.Length);
        Check.Equal(19, notices.Single(p => p.Class == 0 && p.Opcode == 24).Body.Length);
        Check.True(earned.Boxes.SequenceEqual(LocalRubyTreasure.Read(host.Assets, DateTimeOffset.UtcNow).Boxes));
        Check.Equal("LocalEntryPositionSaved", (await host.SendAsync(35, BuildPositionBody(84, 249, 5), seq++)).Result.Outcome);

        // 1) Query C1719 (20B all -1) establishes frozen treasury view.
        var (queryRes, querySent) = await host.SendAsync(1719, RubyExtensionTests.Selection(), seq++, client110Bridge: true);
        Check.Equal("LocalRubyTreasureProjected", queryRes.Outcome);
        Check.True(querySent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[] { (0, 1738), (1, 1719) }));
        Check.Bytes([1], querySent[1].Body);

        // 2) Claim box 0 under Client110Bridge=true -> 188B N14 (3 + 2*188 = 379B) + N1738 + ACK1719 [1].
        uint expectedFirstBoxId = earned.Boxes[LocalRubyTreasure.VisibleSlots(earned.Boxes)[0]];
        var (claim110Res, claim110Sent) = await host.SendAsync(1719, claimSlot0, seq++, client110Bridge: true);
        Check.Equal("LocalRubyTreasureClaimed", claim110Res.Outcome);
        Check.True(claim110Sent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
        {
            (0, 14), (0, 1738), (1, 1719)
        }), "110CN C1719 claim must emit N14, N1738 and ACK1719");

        byte[] n14_110 = claim110Sent[0].Body;
        Check.Equal((byte)0, n14_110[0]);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n14_110.AsSpan(1, 2)));
        Check.Equal(3 + 2 * Client110AssetsPackets.ItemRowBytes, n14_110.Length); // 379B, never legacy 309B (153B/row)
        ReadOnlySpan<byte> itemRow188 = n14_110.AsSpan(3 + Client110AssetsPackets.ItemRowBytes, Client110AssetsPackets.ItemRowBytes);
        Check.Equal(expectedFirstBoxId, BinaryPrimitives.ReadUInt32LittleEndian(itemRow188.Slice(2, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(itemRow188.Slice(6, 4)));
        Check.True(itemRow188.Slice(153, 35).IndexOfAnyExcept((byte)0) < 0, "110CN C1719 N14 188B row must zero-fill trailing 35B");

        var afterFirst = LocalRubyTreasure.Read(host.Assets, DateTimeOffset.UtcNow);
        Check.Equal((byte)1, afterFirst.Claimed);
        Check.Bytes(LocalRubyPackets.Treasury(afterFirst.Boxes, 1), claim110Sent[1].Body);
        Check.Bytes([1], claim110Sent[2].Body);

        // 3) Refresh view via empty C1719, then claim box 0 under Client110Bridge=false (100-cap) -> 153B N14 (3 + 2*153 = 309B).
        Check.Equal("LocalRubyTreasureProjected", (await host.SendAsync(1719, RubyExtensionTests.Selection(), seq++, client110Bridge: false)).Result.Outcome);
        var (claim100Res, claim100Sent) = await host.SendAsync(1719, claimSlot0, seq++, client110Bridge: false);
        Check.Equal("LocalRubyTreasureClaimed", claim100Res.Outcome);
        Check.True(claim100Sent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
        {
            (0, 14), (0, 1738), (1, 1719)
        }));

        byte[] n14_100 = claim100Sent[0].Body;
        Check.Equal((byte)0, n14_100[0]);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n14_100.AsSpan(1, 2)));
        Check.Equal(3 + 2 * Client110AssetsPackets.LegacyItemRowBytes, n14_100.Length); // 309B unchanged for 100-cap
        Check.Equal((byte)2, LocalRubyTreasure.Read(host.Assets, DateTimeOffset.UtcNow).Claimed);
        Check.Bytes([1], claim100Sent[2].Body);
    }

    private static async Task RubyTreasureClaimC1719DirectAfterTownReturnWithoutQuery()
    {
        byte[] claimSlot0 = RubyExtensionTests.Selection(0);
        await using var host = await HostHarness.CreateAsync(
            initialArea: 2, // Gate 180
            dungeons: new RubyExtensionTests.Catalog(),
            itemTemplates: new RubyExtensionTests.Templates(),
            level: 100);

        ushort seq = 1;
        Check.Equal("LocalDungeonSelectorOpened", (await host.SendAsync(15, BuildSelectorBody(0), seq++)).Result.Outcome);

        for (int step = 0; step < 15 && LocalRubyTreasure.VisibleSlots(LocalRubyTreasure.Read(host.Assets, DateTimeOffset.UtcNow).Boxes).Length < 2; step++)
            seq = await ClearOneRubyFloorAsync(host, seq);

        var earned = LocalRubyTreasure.Read(host.Assets, DateTimeOffset.UtcNow);
        Check.True(LocalRubyTreasure.VisibleSlots(earned.Boxes).Length >= 2, "Must earn at least 2 Ruby boxes before claiming");

        // Return to town (resets LocalDungeonState to Idle with null RubyTreasureView).
        Check.Equal("LocalRevivalReturned", (await host.SendAsync(72, [1, 2, 1], seq++)).Result.Outcome);
        Check.Equal(LocalDungeonPhase.Idle, host.Run.Phase);
        Check.True(host.Run.RubyTreasureView is null);
        Check.Equal("LocalEntryPositionSaved", (await host.SendAsync(35, BuildPositionBody(84, 249, 5), seq++)).Result.Outcome);

        // 100-cap (client110Bridge=false) still rejects claiming without an explicit query view.
        var (legacyRejected, legacySent) = await host.SendAsync(1719, claimSlot0, seq++, client110Bridge: false);
        Check.Equal("LocalRubyTreasureRejected", legacyRejected.Outcome);
        Check.Bytes([0, 0, 0], legacySent.Single().Body);

        // 110CN (client110Bridge=true) claims directly without an empty C1719 query.
        var (firstRes, firstSent) = await host.SendAsync(1719, claimSlot0, seq++, client110Bridge: true);
        Check.Equal("LocalRubyTreasureClaimed", firstRes.Outcome);
        Check.True(firstSent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[] { (0, 14), (0, 1738), (1, 1719) }));
        Check.Equal((byte)1, LocalRubyTreasure.Read(host.Assets, DateTimeOffset.UtcNow).Claimed);

        // 110CN immediately claims a second box from the updated N1738 list without re-querying.
        var (secondRes, secondSent) = await host.SendAsync(1719, claimSlot0, seq++, client110Bridge: true);
        Check.Equal("LocalRubyTreasureClaimed", secondRes.Outcome);
        Check.True(secondSent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[] { (0, 14), (0, 1738), (1, 1719) }));
        Check.Equal((byte)2, LocalRubyTreasure.Read(host.Assets, DateTimeOffset.UtcNow).Claimed);
    }

    // -------------------------------------------------------------------------
    // Case 3: Ruby Gate=180 Selector (C15) -> Entry (C16) -> Boss Clear (C39) -> Next Floor (C16)
    // -------------------------------------------------------------------------

    private static async Task RubyGate180SelectorEntryClearAndContinuation()
    {
        await using var host = await HostHarness.CreateAsync(
            initialArea: 2, // Gate 180
            dungeons: new RubyExtensionTests.Catalog(),
            itemTemplates: new RubyExtensionTests.Templates(),
            level: 100);

        ushort seq = 1;

        // 1) C15 selector on Gate=180 emits N1736(12B) + N1737(6B) + N1738 before ACK15 + 11B N36 + N5 + 44B N27.
        var (selRes, selSent) = await host.SendAsync(15, BuildSelectorBody(0), seq++);
        Check.Equal("LocalDungeonSelectorOpened", selRes.Outcome);

        int sel1736 = selSent.FindIndex(p => p.Class == 0 && p.Opcode == 1736);
        int sel1737 = selSent.FindIndex(p => p.Class == 0 && p.Opcode == 1737);
        int sel1738 = selSent.FindIndex(p => p.Class == 0 && p.Opcode == 1738);
        int selAck15 = selSent.FindIndex(p => p.Class == 1 && p.Opcode == 15);
        Check.True(sel1736 >= 0 && sel1737 == sel1736 + 1 && sel1738 == sel1737 + 1 && selAck15 > sel1738,
            "Ruby Gate=180 C15 must emit N1736, N1737, N1738 before ACK15");
        Check.Equal(12, selSent[sel1736].Body.Length);
        Check.Bytes(LocalRubyPackets.Progress(0), selSent[sel1736].Body);
        Check.Equal(6, selSent[sel1737].Body.Length);
        Check.Bytes(LocalRubyPackets.Floor(9700u, 0, hidden: false), selSent[sel1737].Body);
        Check.Bytes(LocalRubyPackets.Treasury([]), selSent[sel1738].Body);
        Check.Equal(44, selSent.Single(p => p.Class == 0 && p.Opcode == 27).Body.Length);
        Check.Equal(11, selSent.Single(p => p.Class == 0 && p.Opcode == 36).Body.Length);

        // 2) C16 entry into Floor 1 (9700, difficulty=2) emits N1736/N1737/N1738 + 110CN entry frames (41B N28, 188B N14(list=3), N29).
        var (entRes, entSent) = await host.SendAsync(16, BuildEnterBody(9700u, difficulty: 2), seq++);
        Check.Equal("LocalDungeonEntryStarted", entRes.Outcome);
        int ent1736 = entSent.FindIndex(p => p.Class == 0 && p.Opcode == 1736);
        int ent1737 = entSent.FindIndex(p => p.Class == 0 && p.Opcode == 1737);
        int ent1738 = entSent.FindIndex(p => p.Class == 0 && p.Opcode == 1738);
        int entAck16 = entSent.FindIndex(p => p.Class == 1 && p.Opcode == 16);
        Check.True(ent1736 >= 0 && ent1737 == ent1736 + 1 && ent1738 == ent1737 + 1 && entAck16 > ent1738,
            "Ruby Gate=180 C16 must emit N1736, N1737, N1738 before ACK16");
        Check.Equal(41, entSent.Single(p => p.Class == 0 && p.Opcode == 28).Body.Length);
        Check.Equal(3 + 15 * Client110AssetsPackets.ItemRowBytes, entSent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 3).Body.Length);

        Check.Equal("LocalDungeonLoaded", (await host.SendAsync(37, new byte[8], seq++)).Result.Outcome);

        // 3) Traverse to boss room, kill non-bosses, then kill boss via 70B 110CN C39 -> N38 + N1736 + N1737 + N1738 + single 0B N31.
        seq = await NavigateRubyToBossRoomAsync(host, seq);
        (ushort bossActor, seq) = await KillRubyRoomAndReturnBossAsync(host, seq, includeBoss: false);
        var (bossRes, bossSent) = await host.SendAsync(39, BuildMonsterDeath110(bossActor, host.Character.Id), seq++);
        Check.Equal("LocalDungeonCombatAccepted", bossRes.Outcome);
        Check.True(host.Run.DungeonCleared, "Ruby floor 1 must commit DungeonCleared");

        int clear1736 = bossSent.FindIndex(p => p.Class == 0 && p.Opcode == 1736);
        int clear1737 = bossSent.FindIndex(p => p.Class == 0 && p.Opcode == 1737);
        int clear1738 = bossSent.FindIndex(p => p.Class == 0 && p.Opcode == 1738);
        var n31Frames = bossSent.Where(p => p.Class == 0 && p.Opcode == 31).ToArray();
        int clearN31 = bossSent.FindIndex(p => p.Class == 0 && p.Opcode == 31);

        Check.Equal(1, n31Frames.Length);
        Check.Equal(0, n31Frames[0].Body.Length); // 110CN 0B N31
        Check.True(clear1736 >= 0 && clear1737 == clear1736 + 1 && clear1738 == clear1737 + 1 && clearN31 > clear1738,
            "Ruby boss clear must emit N1736, N1737, N1738 followed by 0B N31");

        byte clearedFloors = LocalRubyCurse.Progress(host.Assets, DateTimeOffset.UtcNow).Cleared;
        Check.True(clearedFloors >= 1, "Ruby clear must advance committed progress");
        Check.Bytes(LocalRubyPackets.Progress(clearedFloors), bossSent[clear1736].Body);
        uint nextDungeon = BinaryPrimitives.ReadUInt32LittleEndian(bossSent[clear1737].Body.AsSpan(1, 4));
        Check.Equal(LocalRubyCurse.Next(host.Assets, 9700u, DateTimeOffset.UtcNow), nextDungeon);

        // 4) Follow-up C117 (ObjectConfirmed) + C46 (NoResult) + direct C16 continuation to next floor.
        var (c117Res, c117Sent) = await host.SendAsync(117, BuildBossConfirm39(host.Character.Id, bossActor), seq++);
        Check.Equal("LocalDungeonSettlementObjectConfirmed", c117Res.Outcome);
        Check.Bytes(LocalDungeonSettlementPackets.ObjectConfirmed(bossActor), c117Sent.Single(p => p.Class == 0 && p.Opcode == 115).Body);

        var (c46Res, c46Sent) = await host.SendAsync(46, BuildPlayResult(rankPoint: 90, memberCount: 1), seq++);
        Check.Equal("LocalDungeonSettlementNoResult", c46Res.Outcome);
        Check.Equal(0, c46Sent.Count);

        var (nextEntRes, nextEntSent) = await host.SendAsync(16, BuildEnterBody(nextDungeon, difficulty: 2), seq++);
        Check.Equal("LocalDungeonEntryStarted", nextEntRes.Outcome);
        Check.True(nextEntSent.Any(p => p.Class == 0 && p.Opcode == 1736), "Ruby continuation C16 must emit N1736");
        Check.True(nextEntSent.Any(p => p.Class == 0 && p.Opcode == 1737), "Ruby continuation C16 must emit N1737");
        Check.True(nextEntSent.Any(p => p.Class == 0 && p.Opcode == 1738), "Ruby continuation C16 must emit N1738");
        Check.Equal(nextDungeon, BinaryPrimitives.ReadUInt32LittleEndian(nextEntSent.Single(p => p.Class == 0 && p.Opcode == 28).Body.AsSpan(0, 4)));
    }

    // -------------------------------------------------------------------------
    // Case 4: Operation Hope (Gate=77) + Black Purgatory Daily (Gate=162) 110CN Full Chain
    // -------------------------------------------------------------------------

    private static async Task OperationHopeAndBlackPurgatoryDaily110EndToEnd()
    {
        var clock = new FixedTimeProvider(DateTimeOffset.UtcNow);

        // Part A: Operation Hope (Gate=77, Dungeon=8523)
        // C1590 handshake, C15/C16 N537, C37 ACK31, C39 boss gear drop + ACK33, C43 188B N14,
        // C46 N35 WITH free cards (despite UsesOrdinaryRewards=false), C71 188B N14 + 188B N13 + ACK34, C72 exit.
        await using (var hopeHost = await HostHarness.CreateAsync(
            initialArea: 0, // Ordinary town first so C1590 rejection outside Gate=77 is verified
            dungeons: new HopeAndBlackPurgatoryCatalog(),
            operationHopeRewards: new SyntheticHopeRewardCatalog(),
            timeProvider: clock,
            level: 100))
        {
            ushort seq = 1;

            // Outside Gate=77, C1590 is rejected cleanly through Client110DungeonModule with 3B [0, 0, 0].
            var (reject1590, reject1590Sent) = await hopeHost.SendAsync(LocalDungeonPackets.OperationHopeSelectOpcode, [], seq++);
            Check.Equal("LocalDungeonRejected", reject1590.Outcome);
            Check.Bytes([0, 0, 0], reject1590Sent.Single().Body);

            // Move to Gate=77 (area 6).
            Check.Equal("TownAreaChanged", (await hopeHost.Session.SubmitAsync(new LocalTownChangeCommand(38, 6, 84, 249, 5, 38, 0))).Status);

            var (ok1590, ok1590Sent) = await hopeHost.SendAsync(LocalDungeonPackets.OperationHopeSelectOpcode, [], seq++);
            Check.Equal("LocalDungeonOperationHopeSelected", ok1590.Outcome);
            Check.Bytes([1, 255, 255, 255, 255], ok1590Sent.Single().Body);

            var (selRes, selSent) = await hopeHost.SendAsync(15, BuildSelectorBody(0), seq++);
            Check.Equal("LocalDungeonSelectorOpened", selRes.Outcome);
            Check.Bytes(LocalEvildomWarPackets.Counters(LocalOperationHopeLayout.Dungeon, 2, 6),
                selSent.Single(p => p.Class == 0 && p.Opcode == LocalEvildomWarPackets.CountersOpcode).Body);
            Check.Equal(44, selSent.Single(p => p.Class == 0 && p.Opcode == 27).Body.Length);

            var (entRes, entSent) = await hopeHost.SendAsync(16, BuildEnterBody(LocalOperationHopeLayout.Dungeon, difficulty: 2), seq++);
            Check.Equal("LocalDungeonEntryStarted", entRes.Outcome);
            Check.Bytes(LocalEvildomWarPackets.Counters(LocalOperationHopeLayout.Dungeon, 1, 5),
                entSent.Single(p => p.Class == 0 && p.Opcode == LocalEvildomWarPackets.CountersOpcode).Body);
            Check.Equal(41, entSent.Single(p => p.Class == 0 && p.Opcode == 28).Body.Length);
            Check.Equal(3 + 15 * Client110AssetsPackets.ItemRowBytes, entSent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 3).Body.Length);

            var (loadRes, loadSent) = await hopeHost.SendAsync(37, new byte[8], seq++);
            Check.Equal("LocalDungeonLoaded", loadRes.Outcome);
            Check.Bytes(LocalQuestsPackets.Accepted(HopeMissionId, 1),
                loadSent.Single(p => p.Class == 1 && p.Opcode == 31).Body);

            // Kill boss -> 200B/item N38 swap-gear drop + 0B N31 + ACK33 mission trigger.
            ushort bossActor = LocalDungeonNavigation.ActorBase(hopeHost.Run);
            var (killRes, killSent) = await hopeHost.SendAsync(39, BuildMonsterDeath110(bossActor, hopeHost.Character.Id), seq++);
            Check.Equal("LocalDungeonCombatAccepted", killRes.Outcome);
            Check.Equal(Client110DungeonPackets.EmptyDropBytes + Client110DungeonPackets.DropItemEntryBytes,
                killSent.Single(p => p.Class == 0 && p.Opcode == 38).Body.Length);
            Check.Equal(0, killSent.Single(p => p.Class == 0 && p.Opcode == 31).Body.Length);
            Check.Bytes(LocalQuestsPackets.Triggered(HopeMissionId, 0),
                killSent.Single(p => p.Class == 1 && p.Opcode == 33).Body);

            // Pick up dropped swap gear via C43 -> ACK43 + N39 + 188B N14(list=0).
            uint dropObjectKey = hopeHost.Run.GroundDrops.Values.Single().ObjectKey;
            var (pickRes, pickSent) = await hopeHost.SendAsync(43, BuildPickup20(dropObjectKey), seq++);
            Check.Equal("LocalDungeonPickupAccepted", pickRes.Outcome);
            var pickN14 = pickSent.Single(p => p.Class == 0 && p.Opcode == 14).Body;
            Check.Equal((byte)0, pickN14[0]);
            Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, pickN14.Length);

            // C117 + C46 -> N35 MUST contain 2 free-card reward rows (277 + 29*2 = 335B), NOT 277B cardless N35!
            Check.Equal("LocalDungeonSettlementEntered",
                (await hopeHost.SendAsync(117, BuildBossConfirm39(hopeHost.Character.Id, bossActor), seq++)).Result.Outcome);
            var (c46Res, c46Sent) = await hopeHost.SendAsync(46, BuildPlayResult(rankPoint: 95, memberCount: 1), seq++);
            Check.Equal("LocalDungeonSettlementCompleted", c46Res.Outcome);
            var hopeN35 = c46Sent.Single(p => p.Class == 0 && p.Opcode == 35).Body;
            Check.Equal(Client110DungeonPackets.SettlementBaseBytes + 2 * Client110DungeonPackets.SettlementFreeItemBytes, hopeN35.Length);
            Check.Equal(11, c46Sent.Single(p => p.Class == 0 && p.Opcode == 36).Body.Length);

            // C70 layout + C71 free card -> ACK71 + 188B N14 + 188B N13 + ACK34 mission completed.
            Check.Equal("LocalDungeonSettlementLayout", (await hopeHost.SendAsync(70, [], seq++)).Result.Outcome);
            var (freeRes, freeSent) = await hopeHost.SendAsync(71, [0, 0], seq++);
            Check.Equal("LocalDungeonSettlementFreeCard", freeRes.Outcome);
            var hopeN14 = freeSent.Single(p => p.Class == 0 && p.Opcode == 14).Body;
            Check.Equal((byte)0, hopeN14[0]);
            Check.Equal(3 + 3 * Client110AssetsPackets.ItemRowBytes, hopeN14.Length); // gold + swap gear + 60 abyssal fragments
            var hopeN13 = freeSent.Single(p => p.Class == 0 && p.Opcode == 13).Body;
            Check.Equal(0, (hopeN13.Length - 5) % Client110AssetsPackets.ItemRowBytes);
            Check.Bytes(LocalQuestsPackets.Completed(HopeMissionId, 0),
                freeSent.Single(p => p.Class == 1 && p.Opcode == 34).Body);
            Check.Equal(60u, LocalItemRules.All(hopeHost.Assets).Where(i => i.Template.TemplateId == HopeMaterialId).Aggregate(0u, (s, i) => s + i.Count));

            // The free card already delivered N14 and N13. An unchanged bag has no further delta on exit.
            var (exitRes, exitSent) = await hopeHost.SendAsync(72, [1, 2, 1], seq++);
            Check.Equal("LocalDungeonSettlementExited", exitRes.Outcome);
            Check.Equal(16, exitSent.Single(p => p.Class == 0 && p.Opcode == 23).Body.Length);
            Check.Equal(19, exitSent.Single(p => p.Class == 0 && p.Opcode == 24).Body.Length);
            Check.True(!exitSent.Any(p => p.Class == 0 && p.Opcode is 13 or 14 && p.Body[0] == 0));
            Check.Equal(60u, LocalItemRules.All(hopeHost.Assets).Where(i => i.Template.TemplateId == HopeMaterialId).Aggregate(0u, (s, i) => s + i.Count));
        }

        // Part B: Black Purgatory Daily (Gate=162, 100000522..100000525)
        // N1734 4-dungeon counter sync, N35 with selectable empty card slot, C71 automatic free card -> 188B N14 + 188B N13 + N1734.
        foreach (uint dailyId in BlackPurgatoryDailyIds)
            Check.True(LocalBlackPurgatoryDailyRewardExecutor.Supported(dailyId), $"Black Purgatory Daily must support {dailyId}");

        var bpRewards = new SyntheticBlackPurgatoryDailyRewardCatalog();
        await using (var bpHost = await HostHarness.CreateAsync(
            initialArea: 7, // Gate 162
            dungeons: new HopeAndBlackPurgatoryCatalog(),
            specialRewards: new EmptySpecialRewardCatalog(),
            blackPurgatoryDailyRewards: bpRewards,
            unlimitedRaidChallenges: true,
            timeProvider: clock,
            level: 100))
        {
            ushort seq = 1;

            // C15 on Gate=162 emits N1734 with all 4 Black Purgatory Daily dungeons (remaining=1) + 44B N27.
            var (selRes, selSent) = await bpHost.SendAsync(15, BuildSelectorBody(0), seq++);
            Check.Equal("LocalDungeonSelectorOpened", selRes.Outcome);
            var n1734Before = selSent.Single(p => p.Class == 0 && p.Opcode == LocalDungeonSpecialRewardPackets.CountNotification).Body;
            Check.Equal(1 + n1734Before[0] * 5, n1734Before.Length);
            var remainingByDungeon = new Dictionary<uint, byte>();
            for (int at = 1; at < n1734Before.Length; at += 5)
                Check.True(remainingByDungeon.TryAdd(BinaryPrimitives.ReadUInt32LittleEndian(n1734Before.AsSpan(at)), n1734Before[at + 4]));
            foreach (uint id in BlackPurgatoryDailyIds)
                Check.Equal((byte)1, remainingByDungeon[id]);
            Check.Equal(44, selSent.Single(p => p.Class == 0 && p.Opcode == 27).Body.Length);

            // Enter 100000522 (difficulty=0), load, kill boss, confirm, C46 -> N35 MUST include empty selectable card (277 + 29 = 306B).
            var (entRes, entSent) = await bpHost.SendAsync(16, BuildEnterBody(100000522u, difficulty: 0), seq++);
            Check.Equal("LocalDungeonEntryStarted", entRes.Outcome);
            Check.Equal(41, entSent.Single(p => p.Class == 0 && p.Opcode == 28).Body.Length);
            Check.Equal(3 + 15 * Client110AssetsPackets.ItemRowBytes, entSent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 3).Body.Length);

            Check.Equal("LocalDungeonLoaded", (await bpHost.SendAsync(37, new byte[8], seq++)).Result.Outcome);
            ushort bossActor = LocalDungeonNavigation.ActorBase(bpHost.Run);
            Check.Equal("LocalDungeonCombatAccepted",
                (await bpHost.SendAsync(39, BuildMonsterDeath110(bossActor, bpHost.Character.Id), seq++)).Result.Outcome);
            Check.Equal("LocalDungeonSettlementEntered",
                (await bpHost.SendAsync(117, BuildBossConfirm39(bpHost.Character.Id, bossActor), seq++)).Result.Outcome);

            var (c46Res, c46Sent) = await bpHost.SendAsync(46, BuildPlayResult(rankPoint: 90, memberCount: 1), seq++);
            Check.Equal("LocalDungeonSettlementCompleted", c46Res.Outcome);
            var bpN35 = c46Sent.Single(p => p.Class == 0 && p.Opcode == 35).Body;
            Check.Equal(Client110DungeonPackets.SettlementBaseBytes + Client110DungeonPackets.SettlementFreeItemBytes, bpN35.Length);

            // C70 layout + C71 automatic free card [0] -> ACK71 + 188B N14(list=0) + 188B N13(list=0) + N1734.
            Check.Equal("LocalDungeonSettlementLayout", (await bpHost.SendAsync(70, [], seq++)).Result.Outcome);
            var (cardRes, cardSent) = await bpHost.SendAsync(71, [0], seq++);
            Check.Equal("LocalDungeonSettlementFreeCard", cardRes.Outcome);

            var bpN14 = cardSent.Single(p => p.Class == 0 && p.Opcode == 14).Body;
            Check.Equal((byte)0, bpN14[0]);
            Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(bpN14.AsSpan(1, 2)));
            Check.Equal(3 + 2 * Client110AssetsPackets.ItemRowBytes, bpN14.Length); // 379B (188B/row), never 309B (153B/row)
            ReadOnlySpan<byte> bpRow = bpN14.AsSpan(3 + Client110AssetsPackets.ItemRowBytes, Client110AssetsPackets.ItemRowBytes);
            Check.Equal(BlackPurgatoryMaterialId, BinaryPrimitives.ReadUInt32LittleEndian(bpRow.Slice(2, 4)));
            Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(bpRow.Slice(6, 4)));
            Check.True(bpRow.Slice(153, 35).IndexOfAnyExcept((byte)0) < 0, "Black Purgatory Daily N14 188B row must zero-fill trailing 35B");

            var bpN13 = cardSent.Single(p => p.Class == 0 && p.Opcode == 13).Body;
            Check.Equal(0, (bpN13.Length - 5) % Client110AssetsPackets.ItemRowBytes);
            Check.True(cardSent.Any(p => p.Class == 0 && p.Opcode == LocalDungeonSpecialRewardPackets.CountNotification),
                "Black Purgatory Daily free card must refresh N1734");
            Check.Equal(2u, LocalItemRules.All(bpHost.Assets).Single(i => i.Template.TemplateId == BlackPurgatoryMaterialId).Count);

            // Replay manual C71 [0, 0] is idempotent without double-granting.
            long revAfterClaim = bpHost.Assets.Revision;
            Check.Equal("LocalDungeonSettlementFreeCard", (await bpHost.SendAsync(71, [0, 0], seq++)).Result.Outcome);
            Check.Equal(revAfterClaim, bpHost.Assets.Revision);
            Check.Equal(2u, LocalItemRules.All(bpHost.Assets).Single(i => i.Template.TemplateId == BlackPurgatoryMaterialId).Count);

            // An unchanged bag does not need a second snapshot on return. Remaining rewards still refresh.
            var (exitRes, exitSent) = await bpHost.SendAsync(72, [1, 2, 1], seq++);
            Check.Equal("LocalDungeonSettlementExited", exitRes.Outcome);
            Check.Equal(16, exitSent.Single(p => p.Class == 0 && p.Opcode == 23).Body.Length);
            Check.Equal(19, exitSent.Single(p => p.Class == 0 && p.Opcode == 24).Body.Length);
            Check.True(!exitSent.Any(p => p.Class == 0 && p.Opcode is 13 or 14 && p.Body[0] == 0));
            Check.Equal(2u, LocalItemRules.All(bpHost.Assets).Single(i => i.Template.TemplateId == BlackPurgatoryMaterialId).Count);
            Check.True(exitSent.Any(p => p.Class == 0 && p.Opcode == LocalDungeonSpecialRewardPackets.CountNotification));
        }
    }

    // -------------------------------------------------------------------------
    // Ruby Progression Helpers
    // -------------------------------------------------------------------------

    private static async Task<ushort> ClearOneRubyFloorAsync(HostHarness host, ushort seq)
    {
        uint nextDungeon = LocalRubyCurse.Next(host.Assets, 9700u, DateTimeOffset.UtcNow);
        Check.Equal("LocalDungeonEntryStarted",
            (await host.SendAsync(16, BuildEnterBody(nextDungeon, difficulty: 2), seq++)).Result.Outcome);
        Check.Equal("LocalDungeonLoaded",
            (await host.SendAsync(37, new byte[8], seq++)).Result.Outcome);
        seq = await NavigateRubyToBossRoomAsync(host, seq);
        (_, seq) = await KillRubyRoomAndReturnBossAsync(host, seq, includeBoss: true);
        Check.True(host.Run.DungeonCleared, $"Ruby dungeon {nextDungeon} must commit DungeonCleared");
        return seq;
    }

    private static async Task<ushort> NavigateRubyToBossRoomAsync(HostHarness host, ushort seq)
    {
        var def = host.Run.Definition!;
        var target = def.Rooms.Single(r => r.X == def.BossX && r.Y == def.BossY);
        var seen = new HashSet<(byte, byte)>();
        var queue = new Queue<(LocalDungeonRoom Room, List<LocalDungeonRoom> Path)>();
        queue.Enqueue((host.Run.Room!, []));
        List<LocalDungeonRoom>? path = null;
        while (queue.TryDequeue(out var step))
        {
            if (!seen.Add((step.Room.X, step.Room.Y)))
                continue;
            if (step.Room == target)
            {
                path = step.Path;
                break;
            }
            foreach (var dest in def.Rooms)
            {
                (int exit, int entry) = (dest.X - step.Room.X, dest.Y - step.Room.Y) switch
                {
                    (1, 0) => (1, 4),
                    (-1, 0) => (4, 1),
                    (0, -1) => (2, 8),
                    (0, 1) => (8, 2),
                    _ => (0, 0)
                };
                if (exit != 0 && (step.Room.Gates & exit) != 0 && (dest.Gates & entry) != 0)
                    queue.Enqueue((dest, [.. step.Path, dest]));
            }
        }
        Check.True(path is not null, "Ruby boss room must be reachable");
        foreach (var room in path!)
        {
            (_, seq) = await KillRubyRoomAndReturnBossAsync(host, seq, includeBoss: true);
            Check.Equal("LocalDungeonRoomStarted",
                (await host.SendAsync(45, BuildMoveRoom118(room.X, room.Y), seq++)).Result.Outcome);
            Check.Equal("LocalDungeonLoaded",
                (await host.SendAsync(37, new byte[8], seq++)).Result.Outcome);
        }
        return seq;
    }

    private static async Task<(ushort Boss, ushort NextSeq)> KillRubyRoomAndReturnBossAsync(HostHarness host, ushort seq, bool includeBoss)
    {
        var room = host.Run.Room!;
        ushort first = LocalDungeonNavigation.ActorBase(host.Run);
        ushort boss = 0;
        for (int i = 0; i < room.Monsters.Length; i++)
        {
            ushort actor = checked((ushort)(first + i));
            if (room.Monsters[i].Type == 3)
            {
                boss = actor;
                if (!includeBoss)
                    continue;
            }
            if (!host.Run.DeadActors.Contains(actor))
            {
                Check.Equal("LocalDungeonCombatAccepted",
                    (await host.SendAsync(39, BuildMonsterDeath110(actor, host.Character.Id), seq++)).Result.Outcome);
            }
        }
        return (boss, seq);
    }

    // -------------------------------------------------------------------------
    // Wire Packet Builders (110CN Native Vectors)
    // -------------------------------------------------------------------------

    private static byte[] BuildRubyCompound110(byte[] prefix13, params int[] slots)
    {
        Check.Equal(13, prefix13.Length);
        byte[] body37 = new byte[37];
        prefix13.CopyTo(body37, 0);
        RubyExtensionTests.CompoundBody(slots).CopyTo(body37, 13);
        return body37;
    }

    private static byte[] BuildSelectorBody(uint target)
        => new PacketWriter(4).U32(target).Bytes();

    private static byte[] BuildEnterBody(uint dungeonId, byte difficulty = 0)
        => new PacketWriter(25)
            .U32(dungeonId)
            .U8(difficulty)
            .U16(0).U8(0).U8(0).U16(0).U32(0).U8(0).U32(0).U8(0).U32(0)
            .Bytes();

    private static byte[] BuildMoveRoom118(byte x, byte y, bool layer = false)
    {
        byte[] body = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        body[0] = x;
        body[1] = y;
        body[10] = layer ? (byte)1 : (byte)0;
        Client110DungeonPackets.DefaultRoomExtension.CopyTo(body.AsSpan(100, Client110DungeonPackets.RoomExtensionBytes));
        return body;
    }

    private static byte[] BuildMonsterDeath110(uint actor, ushort owner, byte entryCount = 0)
    {
        var writer = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes + Client110DungeonPackets.MonsterKillEntryBytes * entryCount)
            .U32(actor)
            .U16(owner)
            .U64(0).U32(0).U64(0).U32(0)
            .U8(entryCount);
        for (int i = 0; i < entryCount; i++)
            writer.U16(0x0111).U16(owner).U64(1000UL).U16(1);
        return writer.Raw(new byte[39]).Bytes();
    }

    private static byte[] BuildPickup20(uint objectKey)
    {
        byte[] body = new byte[Client110DungeonPackets.GroundPickupRequestBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(body, objectKey);
        return body;
    }

    private static byte[] BuildBossConfirm39(ushort owner, ushort bossActor)
    {
        byte[] body = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(body, owner);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), bossActor);
        return body;
    }

    private static byte[] BuildPlayResult(byte rankPoint, byte memberCount)
    {
        byte[] body = new byte[42 + 7 * memberCount];
        body[3] = memberCount;
        body[10] = rankPoint;
        return body;
    }

    private static byte[] BuildPositionBody(ushort x, ushort y, byte direction)
        => new PacketWriter(7).U16(x).U16(y).U8(direction).U16(100).Bytes();

    private static string CreateTempDbPath(string prefix)
    {
        string workDir = string.IsNullOrEmpty(Program.Work) ? Path.GetTempPath() : Program.Work;
        Directory.CreateDirectory(workDir);
        return Path.Combine(workDir, $"client110-{prefix}-{Guid.NewGuid():N}.sqlite");
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }

    // -------------------------------------------------------------------------
    // Isolated Synthetic Catalogs & End-to-End SQLite Harness
    // -------------------------------------------------------------------------

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class TestTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y)
            => town == 38 && area <= 7 && x < 1000 && y < 1000;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level)
            => from.Town == 38 && to.Town == 38 && to.Area <= 7;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level)
            => IsRoom(town, area) ? new(38, 0, 699, 284, 5) : null;
        public int? DungeonGate(ushort town, ushort area) => (town, area) switch
        {
            (38, 2) => LocalRubyCurse.Gate,
            (38, 6) => HopeGate,
            (38, 7) => BlackPurgatoryDailyGate,
            _ => null
        };
    }

    private sealed class HopeAndBlackPurgatoryCatalog : ILocalDungeonCatalog
    {
        private readonly LocalDungeonDefinition _hope;
        private readonly Dictionary<uint, LocalDungeonDefinition> _blackPurgatoryDaily = [];

        public HopeAndBlackPurgatoryCatalog()
        {
            var hopeRoom = new LocalDungeonRoom(0, 0, 550059u, [new LocalDungeonMonster(HopeBossCode, 95, 3)]);
            var hopeMission = new LocalOperationHopeMissionRow(HopeMissionId, HopeBossCode, HopeMaterialId, 60u, HexHashF);
            var hopeLayout = new LocalOperationHopeLayout(
                [HopeMissionId],
                [hopeMission],
                ImmutableDictionary<uint, LocalOperationHopeMap>.Empty.Add(550059u, new LocalOperationHopeMap(0, [])),
                ImmutableHashSet.Create(550059u),
                AreaFatigue: 4,
                MinimumFatigue: 4,
                HiddenChance: 26,
                HiddenDenominator: 100);
            _hope = new LocalDungeonDefinition(LocalOperationHopeLayout.Dungeon, 95, 0, 0, 0, hopeRoom)
            {
                Rooms = [hopeRoom],
                Difficulty = 2,
                SelectableDifficulties = [2],
                EntryFatigueCost = 4,
                RoomFatigueCost = 0,
                UsesOrdinaryRewards = false,
                UsesOrdinaryMonsterDrops = false,
                OperationHope = hopeLayout,
                OperationHopeQuota = new LocalOperationHopeQuota(Daily: 2, Weekly: 6, ResetDay: DayOfWeek.Monday),
                ResourceHash = HexHashF
            };

            foreach (uint dailyId in BlackPurgatoryDailyIds)
            {
                var bpRoom = new LocalDungeonRoom(0, 0, 6001u, [new LocalDungeonMonster(2001u, 100, 3)]);
                _blackPurgatoryDaily[dailyId] = new LocalDungeonDefinition(dailyId, 100, 0, 0, 0, bpRoom)
                {
                    Rooms = [bpRoom],
                    Difficulty = 0,
                    SelectableDifficulties = [0, 2],
                    EntryFatigueCost = 1,
                    RoomFatigueCost = 1,
                    UsesOrdinaryRewards = false,
                    UsesOrdinaryMonsterDrops = false,
                    ResourceHash = HexHashD
                };
            }
        }

        public ImmutableArray<uint> Available(int gate, byte level) => gate switch
        {
            HopeGate => [LocalOperationHopeLayout.Dungeon],
            BlackPurgatoryDailyGate => [.. BlackPurgatoryDailyIds],
            _ => []
        };

        public LocalDungeonDefinition? Get(int gate, uint id, byte level) => gate switch
        {
            HopeGate when id == LocalOperationHopeLayout.Dungeon => _hope,
            BlackPurgatoryDailyGate when _blackPurgatoryDaily.TryGetValue(id, out var bp) => bp,
            _ => null
        };
    }

    private sealed class SyntheticHopeRewardCatalog : ILocalOperationHopeRewardCatalog
    {
        public string Hash => HexHashF;

        public LocalDungeonCardRewardPlan PlanCard(LocalAccountSnapshot account, LocalAssetsSnapshot assets, LocalDungeonState run)
        {
            var gear = EquipmentRepairTests.Template(30);
            var gearGrant = LocalGiftBoxRules.Grant(gear, 1, DateTimeOffset.UnixEpoch, 123456u);
            var matGrant = LocalGiftBoxRules.Grant(HopeMaterialTemplate, 60u, DateTimeOffset.UnixEpoch);
            var card = new LocalDungeonCardRewardPlan(
                LocalOperationHopeMission.CardPolicy,
                Hash,
                Gold: 0,
                Items:
                [
                    new LocalDungeonPaidCardItemReward(gear, gearGrant.Attributes, gearGrant.Raw119, ImmutableArray<byte>.Empty),
                    new LocalDungeonPaidCardItemReward(HopeMaterialTemplate, matGrant.Attributes, matGrant.Raw119, ImmutableArray<byte>.Empty) { StackCount = 60u }
                ]);
            LocalDungeonSettlementRules.ValidateFreePlan(card);
            return card;
        }

        public ImmutableArray<LocalDungeonDropReward> PlanGround(LocalDungeonState run, ushort actor, LocalDungeonMonster monster, LocalCharacter character)
        {
            if (!LocalOperationHopeMission.GroundEligible(run, monster))
                return [];
            var gear = EquipmentRepairTests.Template(30);
            return [new LocalDungeonDropReward(0, gear, 234567u, gear.MaximumDurability)];
        }
    }

    private sealed class SyntheticBlackPurgatoryDailyRewardCatalog : ILocalBlackExileRewardCatalog
    {
        public ImmutableArray<LocalBlackExileRewardPrepared> Prepared { get; } =
            BlackPurgatoryDailyIds.Select(id => new LocalBlackExileRewardPrepared(
                id,
                id,
                Limit: 1,
                CycleRaw: 0,
                Difficulty: 0,
                RoundCount: 1,
                ResourceHash: HexHashD,
                Definitions: [],
                Rows: [],
                Containers: ImmutableDictionary<uint, LocalBlackExileRewardContainer>.Empty,
                Templates: ImmutableDictionary<uint, LocalItemTemplate>.Empty,
                SpecialProducts: ImmutableDictionary<uint, LocalGiftSpecialProduct>.Empty)).ToImmutableArray();

        public LocalBlackExileRewardPrepared? Get(uint actualDungeon)
            => Prepared.FirstOrDefault(row => row.DungeonId == actualDungeon);

        public LocalBlackExileRewardPlan Plan(uint actualDungeon, int stage, Func<uint, uint> random, DateTimeOffset now)
            => throw new InvalidOperationException("Daily reward must pass actual dungeon definition");

        public LocalBlackExileRewardPlan Plan(LocalDungeonDefinition dungeon, int stage, Func<uint, uint> random, DateTimeOffset now)
        {
            var grant = LocalGiftBoxRules.Grant(BlackPurgatoryMaterialTemplate, 2u, now);
            return new LocalBlackExileRewardPlan(
                LocalBlackExileRewardRules.Policy,
                HexHashD,
                dungeon.Id,
                dungeon.Id,
                Limit: 1,
                CycleRaw: 0,
                Stage: 0,
                RoundCount: 1,
                Rounds:
                [
                    new LocalBlackExileRewardRound(0, 100u, [grant with { Detail = [] }], [])
                    {
                        SourceColumns = [100, 0, dungeon.Difficulty, 1, 0, 1]
                    }
                ])
            {
                Difficulty = dungeon.Difficulty
            };
        }
    }

    private sealed class EmptySpecialRewardCatalog : ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit => 0;
        public ImmutableArray<LocalDungeonSpecialRewardLimit> DailyLimits => [];
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account, LocalAssetsSnapshot assets, LocalDungeonState run, DateTimeOffset now)
            => null;
    }

    private sealed class FixedExperienceCatalog : ILocalDungeonExperienceCatalog
    {
        public string Hash => HexHashE;
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 25u * (type + 1u);
    }

    private sealed class TestCharacterTemplates : ILocalCharacterTemplates
    {
        private readonly LocalEntryTests.SyntheticTemplates _base = new();

        public LocalCharacterTemplate? Get(byte job)
        {
            if (_base.Get(job) is not { } template)
                return null;
            return template with
            {
                Gameplay = new LocalGameplayProfile(
                    [new LocalLearnedSkill(12, 1, 0)],
                    new LocalProgressionState(0, 13, 2, 0, 156, 156, LocalProgressionRules.DayKey(DateTimeOffset.UtcNow), 100, 80),
                    LocalQuestState.Empty,
                    Initialized: true)
            };
        }
    }

    private sealed class EmptyItemTemplates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template) => null;
    }

    private sealed class HostHarness : IAsyncDisposable
    {
        private readonly string _dbPath;
        private readonly LocalEntryModule _entryModule;

        public SqliteStateStore Store { get; }
        public GameSession Session { get; }
        public RouteRegistry Registry { get; }
        public LocalAccountSnapshot Account => Session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalCharacter Character => Account.Selected!;
        public LocalAssetsSnapshot Assets => Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        public LocalDungeonState Run => Session.Snapshot.Get<LocalDungeonState>()!;

        private HostHarness(
            string dbPath,
            SqliteStateStore store,
            LocalEntryModule entryModule,
            GameSession session,
            RouteRegistry registry)
        {
            _dbPath = dbPath;
            Store = store;
            _entryModule = entryModule;
            Session = session;
            Registry = registry;
        }

        public static async Task<HostHarness> CreateAsync(
            ushort initialArea,
            ILocalDungeonCatalog dungeons,
            ILocalItemTemplates? itemTemplates = null,
            ILocalOperationHopeRewardCatalog? operationHopeRewards = null,
            ILocalDungeonSpecialRewardCatalog? specialRewards = null,
            ILocalBlackExileRewardCatalog? blackPurgatoryDailyRewards = null,
            bool unlimitedRaidChallenges = false,
            TimeProvider? timeProvider = null,
            byte level = 100)
        {
            string dbPath = CreateTempDbPath("ruby-hope-bp");
            var store = new SqliteStateStore(dbPath);
            await store.InitializeLocalEntryAsync(default);

            var towns = new TestTowns();
            var quests = new LocalGameplayRulesTests.QuestCatalog();
            var charTemplates = new TestCharacterTemplates();

            // Bootstrap account + level-100 character, then reopen a fresh session.
            await using (var bootstrap = new GameSession(16, new LocalEntryExecutor(store, charTemplates, towns, quests)))
            {
                foreach (var (command, expected) in new (SessionCommand, string)[]
                {
                    (new LocalLoginCommand(), "LoggedIn"),
                    (new LocalListCommand(), "List"),
                    (new LocalCreateCommand(0, "W6BHERO", 0, CompleteOpening: true), "Created"),
                    (new LocalSelectCommand(0), "Selected"),
                    (new LocalTownSyncCommand(), "TownLoading"),
                    (new LocalTownSyncCommand(), "TownReady")
                })
                {
                    Check.Equal(expected, (await bootstrap.SubmitAsync(command)).Status);
                }

                var account = bootstrap.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets = await store.ReadAssetsAsync(account, default);
                var upgraded = account.Selected! with
                {
                    Level = level,
                    Gameplay = account.Selected!.Gameplay with
                    {
                        Progression = account.Selected.Gameplay.Progression with
                        {
                            Fatigue = 156,
                            FatigueDay = LocalProgressionRules.DayKey(timeProvider?.GetUtcNow() ?? DateTimeOffset.UtcNow)
                        }
                    }
                };
                using (var write = await store.PrepareGameplayChangeAsync(account, assets, upgraded, assets, default))
                {
                    write.Commit();
                }

                await store.ReleaseOwnerAsync(bootstrap.Id, default);
            }

            ICommandExecutor executor = new LocalEntryExecutor(store, charTemplates, towns, quests);
            executor = new LocalDungeonExecutor(store, towns, dungeons, executor, store, quests, clientDelegatedCombat: true);
            executor = new LocalDungeonCombatExecutor(
                store,
                quests,
                new LocalGameplayRulesTests.ProgressionCatalog(),
                new FixedExperienceCatalog(),
                executor,
                enabled: true,
                timeProvider: timeProvider,
                operationHopeRewards: operationHopeRewards);
            executor = new LocalDungeonPickupExecutor(store, executor);
            executor = new LocalAssetsExecutor(store, executor);
            executor = new LocalRevivalExecutor(store, executor);
            executor = new LocalDungeonSettlementExecutor(
                store,
                store,
                executor,
                specialRewards: specialRewards,
                timeProvider: timeProvider,
                operationHopeRewards: operationHopeRewards);
            executor = new LocalRubyTreasureExecutor(
                store,
                dungeons,
                itemTemplates ?? new EmptyItemTemplates(),
                towns,
                executor);
            if (specialRewards is not null)
            {
                executor = new LocalDungeonSpecialRewardCountExecutor(
                    store,
                    specialRewards,
                    executor,
                    timeProvider: timeProvider,
                    unlimitedRaidChallenges: unlimitedRaidChallenges,
                    blackRewards: blackPurgatoryDailyRewards);
            }
            if (blackPurgatoryDailyRewards is not null)
            {
                executor = new LocalBlackPurgatoryDailyRewardExecutor(
                    store,
                    blackPurgatoryDailyRewards,
                    executor,
                    utcNow: timeProvider is null ? null : () => timeProvider.GetUtcNow(),
                    entropy: _ => 0,
                    unlimitedChallenges: unlimitedRaidChallenges);
            }

            var session = new GameSession(16, executor);
            var entryModule = new LocalEntryModule(store, [1], () => 0);
            var routes = LocalRubyTreasureModule.Routes(Client110DungeonModule.Routes(entryModule.Routes(), quests));
            var registry = new RouteRegistry(routes);

            var loginSteps = new List<(SessionCommand Command, string Expected)>
            {
                (new LocalLoginCommand(), "LoggedIn"),
                (new LocalListCommand(), "List"),
                (new LocalSelectCommand(0), "Selected"),
                (new LocalTownSyncCommand(), "TownLoading"),
                (new LocalTownSyncCommand(), "TownReady"),
                (new LocalAssetsReadCommand(), "Projected"),
                (new LocalRoomReturnCommand(), "RoomReturned")
            };
            if (initialArea != 0)
                loginSteps.Add((new LocalTownChangeCommand(38, checked((byte)initialArea), 84, 249, 5, 38, 0), "TownAreaChanged"));

            foreach (var (command, expected) in loginSteps)
                Check.Equal(expected, (await session.SubmitAsync(command)).Status);

            return new HostHarness(dbPath, store, entryModule, session, registry);
        }

        public async Task<(RouteResult Result, List<WirePacket> Sent)> SendAsync(
            ushort opcode,
            byte[] body,
            ushort seq,
            bool client110Bridge = true)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            if (!Registry.TryGet(key, out var handler))
                throw new InvalidOperationException($"Missing route for opcode {opcode}");

            byte[] raw = PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, body);
            var packet = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ClientToServer);
            var sent = new List<WirePacket>();
            var context = new RouteContext(
                Session,
                (frame, _) =>
                {
                    sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = client110Bridge
            };

            var result = await handler.HandleAsync(packet, context, default);
            return (result, sent);
        }

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            _entryModule.Dispose();
            TryDeleteFile(_dbPath);
        }
    }
}
