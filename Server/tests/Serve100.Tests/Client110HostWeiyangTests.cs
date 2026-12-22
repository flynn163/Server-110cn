using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// Wave 6B-2 tests covering native 110CN Weiyang (Channel 69) protocol packets (188B N13/N14, 189B N1927, 18B N1926),
/// login &amp; SpecialLobby 188B N13(47/48) initialization (preserving worn slot 200),
/// LocalWeiyangModule C1782/C1783/C1784/C1822/C1823 110CN isolation (with 100-cap regression guard),
/// 110CN SendWeiyangEntryAsync (44B N27 + 18B N1926 + Mode1 + 188B N14(list=3) worn sync + 41B N28 + 110CN N29),
/// and TryWeiyangSettlementAfterLoadAsync deferred drain settlement (N34 + N37 + 277B N35 + 11B N36 + 188B N14(47/48) + 0B N31).
/// </summary>
public static class Client110HostWeiyangTests
{
    private static readonly string HashA = new('A', 64);
    private const uint OddTemplateId = 400410171u;
    private const uint VirtualOddTemplateId = 400410172u;
    private const uint CompassTemplateId = 490015175u;
    private const uint MaterialTemplateId = 9001u;
    private const uint WornWeaponTemplateId = 100200u;
    private const uint WeiyangDungeonId = 400000187u;

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Weiyang packets encode 188B N13(47/48) with slot 200 & +0x78/+0x80 preserved, 188B N14 update/clear, 189B N1927 preview & 1B clear",
            PacketsEncode188ByteInventoriesDeltasAnd189BytePreview);
        yield return ("110CN AssetsSkills login & Channel 69 SpecialLobby project 188B N13(47/48) with worn slot 200 and C19 move refreshes",
            AssetsSkillsLoginAndSpecialLobbyProject188ByteWeiyangBags);
        yield return ("110CN LocalWeiyangModule C1782 preview/cancel and C1783/C1784/C1822/C1823 emit 188B/189B under bridge while preserving 100-cap",
            WeiyangModuleC1782PreviewCancelAndCraftEmit188And189UnderBridge);
        yield return ("110CN Weiyang C1782 op=2 and SendWeiyangEntryAsync emit 44B N27 + 18B N1926 + Mode1 + 188B N14(list=3) + 41B N28 + 110CN N29",
            WeiyangEntryAndAdmissionEmitN27N1926Mode1WornN14N28N29);
        yield return ("110CN TryWeiyangSettlementAfterLoadAsync drains pending confirmation & C46 with 277B N35, 11B N36, 188B N14(47/48) and 0B N31",
            TryWeiyangSettlementAfterLoadDrainsPendingWith110Frames);
        yield return ("110CN Weiyang channel 69 gates (2535/2548/8721), 29B C1823 codec/route and C1891->ACK1891+N2051 funding",
            GatesCodecC1823AndC1891FundingWorkEndToEnd);
        yield return ("110CN Weiyang C20 sort list=47, 188B delta sync for disassemble/buy/box/mail/discard and compass mail preview",
            SortList47AndAllChannel188ByteSyncWorkEndToEnd);
        yield return ("110CN Weiyang full lifecycle: 8B compass box batch, list=0 fragment C1823, 8718 relaxed entry, special lobby scenes & npc=30 quick disjoint",
            FullLifecycleRulesAndScenesWorkForClient110);
        yield return ("110CN real Script.pvf Weiyang catalogs: fusion material fragments, compass boxes & npc=30 disassembly",
            RealClient110PvfWeiyangCatalogsWorkEndToEnd);
        yield return ("110CN Weiyang settlement C69/C70/N261 closure, N31 dedup, Buff 145 N1584(0)/potion block, party funding & shared combat routes",
            SettlementClosureBuff145PartyFundingAndSharedCombatWorkEndToEnd);
        yield return ("110CN Weiyang story 8720 (400000186/400000708) accepts player Thunder Cloud kill & unattributed cinematic destroy while keeping 100-cap strict",
            WeiyangStory8720BacktickMeBindingAndThunderCloudKillSettle);
        yield return ("110CN party Weiyang emits peer N2 Mode0+PeerMode1 before N27, recovers shared lagging DeadActors receipt, and allows 0-fatigue admission",
            PartyWeiyangPeerMode1BeforeN27SharedDeathReceiptRecoveryAndZeroFatigue);
    }

    public static async Task RunAsync()
    {
        foreach (var (_, test) in Cases())
            await test();
    }

    // -------------------------------------------------------------------------
    // Case 1: Client110WeiyangPackets 188B N13/N14, 189B N1927, 18B N1926
    // -------------------------------------------------------------------------

    private static Task PacketsEncode188ByteInventoriesDeltasAnd189BytePreview()
    {
        var bagOdd = MakeOdd(slot: 1, template: OddTemplateId);
        var wornOdd = MakeOdd(slot: Client110WeiyangPackets.RealWearSlot, template: OddTemplateId);
        var virtualWornOdd = MakeVirtualOdd(slot: Client110WeiyangPackets.VirtualWearFirstSlot, template: VirtualOddTemplateId);
        var compass = MakeCompass(slot: 3, template: CompassTemplateId, completedTrades: 1, native10: 12);

        var bagOddRow = LocalWeiyangProjection.OddRow(bagOdd);
        var wornOddRow = LocalWeiyangProjection.OddRow(wornOdd);
        var virtualWornRow = LocalWeiyangProjection.OddRow(virtualWornOdd);
        var compassRow = LocalWeiyangProjection.CompassRow(compass);

        // N13(list=47): preserves bag slot 1, worn slot 200, and virtual worn slot 201; U8(47) + U16(3) + 3 * 188B.
        byte[] n13Odd = Client110WeiyangPackets.Inventory(47, [bagOddRow, wornOddRow, virtualWornRow]);
        Check.Equal(3 + 3 * Client110WeiyangPackets.ItemRowBytes, n13Odd.Length);
        Check.Equal((byte)47, n13Odd[0]);
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(n13Odd.AsSpan(1, 2)));

        ReadOnlySpan<byte> rowWorn200 = n13Odd.AsSpan(3 + Client110WeiyangPackets.ItemRowBytes, Client110WeiyangPackets.ItemRowBytes);
        Check.Equal((ushort)200, BinaryPrimitives.ReadUInt16LittleEndian(rowWorn200.Slice(0, 2)));
        Check.Equal(OddTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(rowWorn200.Slice(2, 4)));
        // +0x80 (+128): 16B odd option block (type=6, value=-30 => 0xE2=226)
        Check.Bytes([6, 0, 0, 0, 226, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], rowWorn200.Slice(0x80, 16).ToArray());
        Check.True(rowWorn200.Slice(153, 35).IndexOfAnyExcept((byte)0) < 0, "188B odd row trailing 35B must be zero");

        ReadOnlySpan<byte> rowVirtual201 = n13Odd.AsSpan(3 + 2 * Client110WeiyangPackets.ItemRowBytes, Client110WeiyangPackets.ItemRowBytes);
        Check.Equal((ushort)201, BinaryPrimitives.ReadUInt16LittleEndian(rowVirtual201.Slice(0, 2)));
        Check.Equal(VirtualOddTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(rowVirtual201.Slice(2, 4)));
        Check.Bytes([6, 0, 0, 0, 25, 0, 0, 0], rowVirtual201.Slice(0x80, 8).ToArray());
        Check.True(rowVirtual201.Slice(153, 35).IndexOfAnyExcept((byte)0) < 0, "188B virtual worn odd row trailing 35B must be zero");

        // N13(list=48): preserves +0x78 (+120) completedTrades and +0x80 (+128) 16B compass block verbatim.
        byte[] n13Compass = Client110WeiyangPackets.Inventory(48, [compassRow]);
        Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, n13Compass.Length);
        Check.Equal((byte)48, n13Compass[0]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(n13Compass.AsSpan(1, 2)));
        ReadOnlySpan<byte> cRow = n13Compass.AsSpan(3, Client110WeiyangPackets.ItemRowBytes);
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(cRow.Slice(0, 2)));
        Check.Equal(CompassTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(cRow.Slice(2, 4)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(cRow.Slice(0x78, 4))); // +0x78 trade count
        Check.Bytes([1, 2, 3, 4, 5, 6, 7, 8], cRow.Slice(0x80, 8).ToArray());       // +0x80 buffs
        Check.Equal((byte)21, cRow[0x80 + 9]);                                       // +0x89 normalMonsterCount
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(cRow.Slice(0x80 + 10, 2))); // +0x8A fusion power
        Check.True(cRow.Slice(153, 35).IndexOfAnyExcept((byte)0) < 0, "188B compass row trailing 35B must be zero");

        // Empty N13 containers are 3B [list, 0, 0] (no capacity header, no trailing byte).
        Check.Bytes([47, 0, 0], Client110WeiyangPackets.Inventory(47, []));
        Check.Bytes([48, 0, 0], Client110WeiyangPackets.Inventory(48, []));

        // N14 clear slot & mixed update+clear rows (188B each).
        byte[] n14Clear = Client110WeiyangPackets.ClearSlot(48, 3);
        Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, n14Clear.Length);
        Check.Bytes([48, 1, 0], n14Clear[..3]);
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(n14Clear.AsSpan(3, 2)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(n14Clear.AsSpan(5, 4)));
        Check.True(n14Clear.AsSpan(9).IndexOfAnyExcept((byte)0) < 0, "188B delete sentinel tail must be zero");

        byte[] deleteRaw153 = new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(deleteRaw153, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(deleteRaw153.AsSpan(2), uint.MaxValue);
        byte[] n14Mixed = Client110WeiyangPackets.ItemRows(47, [new(ImmutableArray.Create(deleteRaw153)), bagOddRow]);
        Check.Equal(3 + 2 * Client110WeiyangPackets.ItemRowBytes, n14Mixed.Length);
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(n14Mixed.AsSpan(3 + 2, 4)));
        Check.Equal(OddTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(n14Mixed.AsSpan(3 + 188 + 2, 4)));

        // N1927 preview (189B = [0] + 188B) and clear (1B = [1]).
        byte[] preview = Client110WeiyangPackets.EnterableCompass(compassRow.Raw.AsSpan());
        Check.Equal(Client110WeiyangPackets.EnterableCompassBytes, preview.Length);
        Check.Equal((byte)0, preview[0]);
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(preview.AsSpan(1 + 0x78, 4)));
        Check.Bytes([1, 2, 3, 4, 5, 6, 7, 8], preview.AsSpan(1 + 0x80, 8).ToArray());
        Check.True(preview.AsSpan(1 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "189B N1927 trailing 35B must be zero");
        Check.Bytes([1], Client110WeiyangPackets.EnterableCompassCleared());

        // N1926 active ticket (18B).
        byte[] ticket = Client110WeiyangPackets.ActiveTicket(new LocalWeiyangDungeonInfo([1, 2, 3, 4, 5, 6, 7, 8], 21, 2, 1, 12));
        Check.Equal(Client110WeiyangPackets.ActiveTicketBytes, ticket.Length);
        Check.Bytes([1, 2, 3, 4, 5, 6, 7, 8, 21, 2, 1, 0, 0, 0, 12, 0, 0, 0], ticket);

        // Fail-closed validation checks.
        Check.Throws<ProtocolException>(() => Client110WeiyangPackets.Inventory(0, []));
        Check.Throws<ProtocolException>(() => Client110WeiyangPackets.Inventory(47, [new(ImmutableArray.Create(deleteRaw153))]));
        Check.Throws<ProtocolException>(() => Client110WeiyangPackets.Inventory(47, [bagOddRow, bagOddRow]));
        Check.Throws<ProtocolException>(() => Client110WeiyangPackets.EnterableCompass(deleteRaw153));
        Check.Throws<ProtocolException>(() => Client110WeiyangPackets.ExpandItemRow(new byte[152]));

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 2: Client110AssetsSkillsModule login & SpecialLobby 188B N13(47/48)
    // -------------------------------------------------------------------------

    private static async Task AssetsSkillsLoginAndSpecialLobbyProject188ByteWeiyangBags()
    {
        // Scenario A: Normal town login (Selected -> TownLoading) emits 188B N13(47) with worn slot 200 + 188B N13(48).
        {
            await using var h = await SessionHarness.CreateAsync(
                phase: LocalEntryPhase.Selected,
                channel: new LocalChannelState(LocalChannelKind.Town, true),
                items: [MakeCompass(3), MakeOdd(0), MakeOdd(200), MakeMaterial(10)],
                worn: [MakeWornWeapon(12)]);

            var routes = new RouteRegistry(Client110AssetsSkillsModule.Routes(
                [new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 120), new TransitionHandler(LocalEntryPhase.TownLoading, "LocalEntryTownLoading"))]));

            await h.DispatchAsync(routes, 120, [], seq: 10);

            var n13Odd = h.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length >= 3 && p.Body[0] == 47);
            Check.Equal(3 + 2 * Client110WeiyangPackets.ItemRowBytes, n13Odd.Body.Length);
            Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n13Odd.Body.AsSpan(1, 2)));
            Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(n13Odd.Body.AsSpan(3, 2)));
            Check.Equal((ushort)200, BinaryPrimitives.ReadUInt16LittleEndian(n13Odd.Body.AsSpan(3 + 188, 2)));
            Check.Equal(OddTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(n13Odd.Body.AsSpan(3 + 188 + 2, 4)));
            Check.Bytes([6, 0, 0, 0, 226, 0, 0, 0], n13Odd.Body.AsSpan(3 + 188 + 0x80, 8).ToArray());
            Check.True(n13Odd.Body.AsSpan(3 + 188 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "Login N13(47) slot 200 tail must be zero");

            var n13Compass = h.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length >= 3 && p.Body[0] == 48);
            Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, n13Compass.Body.Length);
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(n13Compass.Body.AsSpan(1, 2)));
            Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(n13Compass.Body.AsSpan(3, 2)));
            Check.Equal(CompassTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(n13Compass.Body.AsSpan(5, 4)));
            Check.True(n13Compass.Body.AsSpan(3 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "Login N13(48) tail must be zero");

            // C19 jade move (47:0 -> 47:200) and compass move (48:3 -> 48:5) refresh 188B N13(47/48).
            h.Sent.Clear();
            h.Executor.OnCommand = (cmd, ctx) =>
            {
                var move = ((LocalAssetsMoveCommand)cmd).Move;
                var acc = ctx.Snapshot.Get<LocalAccountSnapshot>()!;
                var cur = ctx.Snapshot.Get<LocalAssetsSnapshot>()!;
                var src = cur.Items.Single(r => r.Location == move.SourceList && r.Slot == move.SourceSlot);
                var next = cur with { Revision = cur.Revision + 1, Items = cur.Items.Replace(src, src with { Slot = move.DestinationSlot }) };
                var nextAcc = LocalAssetsRules.ProposedGameplayAccount(acc, cur, acc.Selected!, next);
                return new LocalAssetsOutcome(LocalAssetsStatus.Moved, nextAcc, next,
                    new LocalAssetMoveResult(move.SourceList, move.SourceSlot, move.Count, move.DestinationList, move.DestinationSlot),
                    Apply: true, ApplyAccount: true);
            };

            await h.DispatchAsync(routes, 19, BuildMoveBody(48, 3, CompassTemplateId, 1, 48, 5), seq: 11);
            Check.Equal((byte)1, h.Sent.Single(p => p.Class == 1 && p.Opcode == 19).Body[0]);
            var movedCompass = h.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 48);
            Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, movedCompass.Body.Length);
            Check.Equal((ushort)5, BinaryPrimitives.ReadUInt16LittleEndian(movedCompass.Body.AsSpan(3, 2)));

            h.Sent.Clear();
            await h.DispatchAsync(routes, 19, BuildMoveBody(47, 0, OddTemplateId, 1, 47, 1), seq: 12);
            Check.Equal((byte)1, h.Sent.Single(p => p.Class == 1 && p.Opcode == 19).Body[0]);
            var movedOdd = h.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 47);
            Check.Equal(3 + 2 * Client110WeiyangPackets.ItemRowBytes, movedOdd.Body.Length);
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(movedOdd.Body.AsSpan(3, 2)));
            Check.Equal((ushort)200, BinaryPrimitives.ReadUInt16LittleEndian(movedOdd.Body.AsSpan(3 + 188, 2)));
        }

        // Scenario B: Channel 69 SpecialLobby login (account.Phase remains Selected, LocalEntrySpecialLobbyLoading).
        {
            var weiyangChannel = new LocalChannelState(LocalChannelKind.SpecialLobby, true, new LocalTownPoint(126, 0, 600, 300, 0))
            {
                SpecialChannelId = 69
            };
            await using var h = await SessionHarness.CreateAsync(
                phase: LocalEntryPhase.Selected,
                channel: weiyangChannel,
                items: [MakeCompass(2), MakeOdd(200)],
                channelId: 69);

            var routes = new RouteRegistry(Client110AssetsSkillsModule.Routes(
                [new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 120), new StaticOutcomeHandler("LocalEntrySpecialLobbyLoading"))]));

            await h.DispatchAsync(routes, 120, [], seq: 20);

            var odd69 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 47);
            Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, odd69.Body.Length);
            Check.Equal((ushort)200, BinaryPrimitives.ReadUInt16LittleEndian(odd69.Body.AsSpan(3, 2)));

            var compass69 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 48);
            Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, compass69.Body.Length);
            Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(compass69.Body.AsSpan(3, 2)));
        }
    }

    // -------------------------------------------------------------------------
    // Case 3: LocalWeiyangModule C1782 preview/cancel + C1783/1784/1822/1823 (110CN vs 100-cap)
    // -------------------------------------------------------------------------

    private static async Task WeiyangModuleC1782PreviewCancelAndCraftEmit188And189UnderBridge()
    {
        var compass = MakeCompass(slot: 3, completedTrades: 1, native10: 12);
        var odd0 = MakeOdd(slot: 0);
        var odd1 = MakeOdd(slot: 1);
        var material = MakeMaterial(count: 10);

        // 1) Client110Bridge = true: all N14 (list=0/47/48) must be 188B/row and N1927 preview must be 189B.
        await using (var h = await SessionHarness.CreateAsync(
            phase: LocalEntryPhase.TownReady,
            channel: new LocalChannelState(LocalChannelKind.Town, true),
            items: [compass, odd0, odd1, material],
            client110Bridge: true))
        {
            var routes = new RouteRegistry(LocalWeiyangModule.Routes([]));

            // C1782 op=0 (preview)
            h.Executor.OnCommand = (cmd, ctx) =>
            {
                var d = (LocalWeiyangDungeonCommand)cmd;
                return new LocalWeiyangDungeonOutcome(
                    d.Operation == 0 ? LocalWeiyangDungeonStatus.Previewed : LocalWeiyangDungeonStatus.Cancelled,
                    ctx.Snapshot.Get<LocalAccountSnapshot>()!,
                    ctx.Snapshot.Get<LocalAssetsSnapshot>(),
                    LocalDungeonState.Empty,
                    compass);
            };

            await h.DispatchAsync(routes, 1782, BuildDungeonBody(op: 0, slot: 3), seq: 30);
            var n14Preview = h.Sent.Single(p => p.Class == 0 && p.Opcode == 14);
            Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, n14Preview.Body.Length);
            Check.Bytes([48, 1, 0], n14Preview.Body[..3]);
            Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(n14Preview.Body.AsSpan(3, 2)));
            Check.Equal(CompassTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(n14Preview.Body.AsSpan(5, 4)));
            Check.True(n14Preview.Body.AsSpan(3 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "C1782 preview N14(48) must be 188B");

            var n1927 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 1927);
            Check.Equal(189, n1927.Body.Length);
            Check.Equal((byte)0, n1927.Body[0]);
            Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(n1927.Body.AsSpan(1 + 0x78, 4)));
            Check.Bytes([1, 2, 3, 4, 5, 6, 7, 8], n1927.Body.AsSpan(1 + 0x80, 8).ToArray());
            Check.True(n1927.Body.AsSpan(1 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "C1782 preview N1927 must be 189B");
            Check.Bytes([1, 0, 0, 0, 0, 0, 3, 0, 0, 0], h.Sent.Single(p => p.Class == 1 && p.Opcode == 1782).Body);

            // C1782 op=1 (cancel)
            h.Sent.Clear();
            await h.DispatchAsync(routes, 1782, BuildDungeonBody(op: 1, slot: 3), seq: 31);
            Check.Bytes([1], h.Sent.Single(p => p.Class == 0 && p.Opcode == 1927).Body);
            Check.Bytes([1, 0, 0, 0, 0, 1, 255, 255, 255, 255], h.Sent.Single(p => p.Class == 1 && p.Opcode == 1782).Body);

            // C1783 (odd compound): N14(list=0) gold + material delta & N14(list=47) clears + result must all be 188B/row.
            h.Sent.Clear();
            var craftedOdd = MakeOdd(slot: 2);
            h.Executor.OnCommand = (cmd, ctx) =>
            {
                var c = (LocalWeiyangOddCraftCommand)cmd;
                var acc = ctx.Snapshot.Get<LocalAccountSnapshot>()!;
                var before = ctx.Snapshot.Get<LocalAssetsSnapshot>()!;
                var next = before with { Gold = 90, Items = [compass, MakeMaterial(7), craftedOdd] };
                return new LocalWeiyangOddOutcome(acc, next, c.Operation, 2, Apply: true) { BeforeAssets = before };
            };

            await h.DispatchAsync(routes, 1783, BuildOddCompoundBody(), seq: 32);
            var n14List = h.Sent.Where(p => p.Class == 0 && p.Opcode == 14).ToList();
            Check.Equal(2, n14List.Count);

            var bagDelta = n14List[0].Body;
            Check.Bytes([0, 2, 0], bagDelta[..3]);
            Check.Equal(3 + 2 * Client110AssetsPackets.ItemRowBytes, bagDelta.Length); // 188B gold row + 188B material row
            Check.Equal(90u, BinaryPrimitives.ReadUInt32LittleEndian(bagDelta.AsSpan(3 + 6, 4)));
            Check.Equal((ushort)65, BinaryPrimitives.ReadUInt16LittleEndian(bagDelta.AsSpan(3 + 188, 2)));
            Check.Equal(7u, BinaryPrimitives.ReadUInt32LittleEndian(bagDelta.AsSpan(3 + 188 + 6, 4)));
            Check.True(bagDelta.AsSpan(3 + 188 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "C1783 N14(0) row must be 188B");

            var oddDelta = n14List[1].Body;
            Check.Bytes([47, 3, 0], oddDelta[..3]);
            Check.Equal(3 + 3 * Client110WeiyangPackets.ItemRowBytes, oddDelta.Length);
            Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(oddDelta.AsSpan(3 + 2, 4)));
            Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(oddDelta.AsSpan(3 + 188 + 2, 4)));
            Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(oddDelta.AsSpan(3 + 2 * 188, 2)));
            Check.Equal(OddTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(oddDelta.AsSpan(3 + 2 * 188 + 2, 4)));
            Check.Bytes([6, 0, 0, 0, 226, 0, 0, 0], oddDelta.AsSpan(3 + 2 * 188 + 0x80, 8).ToArray());
            Check.True(oddDelta.AsSpan(3 + 2 * 188 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "C1783 N14(47) result row must be 188B");
            Check.Bytes([1, 0, 0, 0, 0, 2, 0, 0, 0], h.Sent.Single(p => p.Class == 1 && p.Opcode == 1783).Body);

            // C1784 (odd seal): consumes material to 0 (cleared slot in list=0) and updates sealed jade in list=47 (both 188B).
            h.Sent.Clear();
            var sealedOdd = craftedOdd with
            {
                Attributes = craftedOdd.Attributes with { Binding = 1 },
                Raw119 = craftedOdd.Raw119.SetItem(13, 1)
            };
            h.Executor.OnCommand = (cmd, ctx) =>
            {
                var c = (LocalWeiyangOddCraftCommand)cmd;
                var acc = ctx.Snapshot.Get<LocalAccountSnapshot>()!;
                var before = ctx.Snapshot.Get<LocalAssetsSnapshot>()!;
                var next = before with { Items = [compass, sealedOdd] };
                return new LocalWeiyangOddOutcome(acc, next, c.Operation, 2, Apply: true) { BeforeAssets = before };
            };

            await h.DispatchAsync(routes, 1784, BuildOddSealBody(slot: 2, materialSlot: 65), seq: 33);
            var sealN14 = h.Sent.Where(p => p.Class == 0 && p.Opcode == 14).ToList();
            Check.Equal(2, sealN14.Count);
            Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, sealN14[0].Body.Length);
            Check.Equal((ushort)65, BinaryPrimitives.ReadUInt16LittleEndian(sealN14[0].Body.AsSpan(3, 2)));
            Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(sealN14[0].Body.AsSpan(5, 4)));
            Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, sealN14[1].Body.Length);
            Check.Equal((byte)47, sealN14[1].Body[0]);
            Check.Bytes([1, 0, 0, 0, 0, 2, 0, 0, 0], h.Sent.Single(p => p.Class == 1 && p.Opcode == 1784).Body);

            // C1822 (compass compound): 188B N14(list=48)
            h.Sent.Clear();
            h.Executor.OnCommand = (_, ctx) =>
            {
                var acc = ctx.Snapshot.Get<LocalAccountSnapshot>()!;
                var before = ctx.Snapshot.Get<LocalAssetsSnapshot>()!;
                var upgraded = compass with
                {
                    Attributes = compass.Attributes with { WeiyangCompass = compass.Attributes.WeiyangCompass! with { Native10 = 18 } }
                };
                var next = before with { Items = before.Items.Replace(compass, upgraded) };
                return new LocalWeiyangCompassCraftOutcome(acc, next, 1822, compass.Slot) { BeforeAssets = before };
            };

            await h.DispatchAsync(routes, 1822, BuildCompassCompoundBody(), seq: 34);
            var n14Compass1822 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 14);
            Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, n14Compass1822.Body.Length);
            Check.Equal((byte)48, n14Compass1822.Body[0]);
            Check.Equal((ushort)18, BinaryPrimitives.ReadUInt16LittleEndian(n14Compass1822.Body.AsSpan(3 + 0x80 + 10, 2)));
            Check.True(n14Compass1822.Body.AsSpan(3 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "C1822 N14(48) must be 188B");
            Check.Bytes([1, 0, 0, 0, 0, 3, 0, 0, 0], h.Sent.Single(p => p.Class == 1 && p.Opcode == 1822).Body);

            // C1823 (compass fusion): consumes jade (188B N14 list=47 clear) and updates compass (188B N14 list=48)
            h.Sent.Clear();
            h.Executor.OnCommand = (_, ctx) =>
            {
                var acc = ctx.Snapshot.Get<LocalAccountSnapshot>()!;
                var before = ctx.Snapshot.Get<LocalAssetsSnapshot>()!;
                var curCompass = before.Items.Single(r => r.Location == 48);
                var fused = curCompass with
                {
                    Attributes = curCompass.Attributes with { WeiyangCompass = curCompass.Attributes.WeiyangCompass! with { Native10 = 24 } }
                };
                var next = before with { Items = before.Items.Replace(curCompass, fused).Remove(before.Items.Single(r => r.Location == 47 && r.Slot == 2)) };
                return new LocalWeiyangCompassCraftOutcome(acc, next, 1823, curCompass.Slot) { BeforeAssets = before };
            };

            await h.DispatchAsync(routes, 1823, BuildCompassFusionBody(compassSlot: 3, oddSlot: 2), seq: 35);
            var fusionN14 = h.Sent.Where(p => p.Class == 0 && p.Opcode == 14).ToList();
            Check.Equal(2, fusionN14.Count);
            Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, fusionN14[0].Body.Length);
            Check.Bytes([47, 1, 0], fusionN14[0].Body[..3]);
            Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(fusionN14[0].Body.AsSpan(3, 2)));
            Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(fusionN14[0].Body.AsSpan(5, 4)));
            Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, fusionN14[1].Body.Length);
            Check.Equal((byte)48, fusionN14[1].Body[0]);
            Check.Equal((ushort)24, BinaryPrimitives.ReadUInt16LittleEndian(fusionN14[1].Body.AsSpan(3 + 0x80 + 10, 2)));
            Check.Bytes([1, 0, 0, 0, 0, 3, 0, 0, 0], h.Sent.Single(p => p.Class == 1 && p.Opcode == 1823).Body);
        }

        // 2) Regression guard: Client110Bridge = false keeps exact 100-cap 153B N14 and 154B N1927.
        await using (var legacy = await SessionHarness.CreateAsync(
            phase: LocalEntryPhase.TownReady,
            channel: new LocalChannelState(LocalChannelKind.Town, true),
            items: [compass],
            client110Bridge: false))
        {
            var routes = new RouteRegistry(LocalWeiyangModule.Routes([]));
            legacy.Executor.OnCommand = (_, ctx) => new LocalWeiyangDungeonOutcome(
                LocalWeiyangDungeonStatus.Previewed,
                ctx.Snapshot.Get<LocalAccountSnapshot>()!,
                ctx.Snapshot.Get<LocalAssetsSnapshot>(),
                LocalDungeonState.Empty,
                compass);

            await legacy.DispatchAsync(routes, 1782, BuildDungeonBody(op: 0, slot: 3), seq: 40);
            Check.Equal(3 + 153, legacy.Sent.Single(p => p.Class == 0 && p.Opcode == 14).Body.Length);
            Check.Equal(154, legacy.Sent.Single(p => p.Class == 0 && p.Opcode == 1927).Body.Length);
        }
    }

    // -------------------------------------------------------------------------
    // Case 4: C1782 op=2 & Client110DungeonModule.SendWeiyangEntryAsync
    // -------------------------------------------------------------------------

    private static async Task WeiyangEntryAndAdmissionEmitN27N1926Mode1WornN14N28N29()
    {
        var compass = MakeCompass(slot: 3, native10: 12);
        var wornWeapon = MakeWornWeapon(slot: 12);

        await using var h = await SessionHarness.CreateAsync(
            phase: LocalEntryPhase.TownReady,
            channel: new LocalChannelState(LocalChannelKind.Town, true),
            items: [compass],
            worn: [wornWeapon],
            client110Bridge: true);

        var routes = new RouteRegistry(LocalWeiyangModule.Routes([]));
        h.Executor.OnCommand = (_, ctx) =>
        {
            var acc = ctx.Snapshot.Get<LocalAccountSnapshot>()!;
            var cur = ctx.Snapshot.Get<LocalAssetsSnapshot>()!;
            var run = MakeWeiyangRun(acc, compass, common: 21, followers: 2, loading: true);
            var nextAssets = cur with { Items = cur.Items.Remove(compass) };
            return new LocalWeiyangDungeonOutcome(LocalWeiyangDungeonStatus.Admitted, acc, nextAssets, run, compass, Apply: true)
            {
                ActorSpace = new LocalDungeonActorSpace(ctx.SessionId)
            };
        };

        await h.DispatchAsync(routes, 1782, BuildDungeonBody(op: 2, slot: 3), seq: 50);

        // Must NOT emit ACK16 (C1782 already acknowledged admission).
        Check.True(h.Sent.All(p => !(p.Class == 1 && p.Opcode == 16)), "Weiyang admission must not fabricate ACK16");

        // Verify exact packet order:
        // N14(48 clear 188B) -> ACK1782 -> 44B N27 -> 18B N1926 -> N5 -> N2 Mode0 -> N2 Mode1 -> 188B N14(list=3) -> 41B N28 -> 4B N1584 -> 110CN N29 -> 11B N36 -> N120
        int clearIdx = h.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 48);
        int ackIdx = h.Sent.FindIndex(p => p.Class == 1 && p.Opcode == 1782);
        int n27Idx = h.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 27);
        int n1926Idx = h.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 1926);
        int n5Idx = h.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 5);
        int mode0Idx = h.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 0);
        int mode1Idx = h.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 1);
        int wornN14Idx = h.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 3);
        int n28Idx = h.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 28);
        int n1584Idx = h.Sent.FindIndex(p => p.Class == 0 && p.Opcode == Client110DungeonPackets.ConsumableUseLimitNoticeOpcode);
        int n29Idx = h.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 29);
        int n36Idx = h.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 36);
        int n120Idx = h.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 120);

        Check.True(clearIdx >= 0 && ackIdx == clearIdx + 1, "C1782 op=2 must send 188B N14(48) clear then ACK1782");
        Check.True(n27Idx == ackIdx + 1 && n1926Idx == n27Idx + 1, "SendWeiyangEntryAsync must send 44B N27 then 18B N1926");
        Check.True(n5Idx > n1926Idx && mode0Idx > n5Idx && mode1Idx > mode0Idx, "N5 -> Mode0 -> Mode1 must follow N1926");
        Check.True(wornN14Idx == mode1Idx + 1, "188B N14(list=3) anti-naked worn sync must immediately follow N2 Mode1");
        Check.True(n28Idx == wornN14Idx + 1 && n1584Idx == n28Idx + 1 && n29Idx == n1584Idx + 1 && n36Idx == n29Idx + 1 && n120Idx == n36Idx + 1,
            "41B N28 -> 4B N1584 -> 110CN N29 -> 11B N36 -> N120 must follow N14(list=3)");
        Check.Equal(Client110DungeonPackets.DefaultConsumableUseLimit, BinaryPrimitives.ReadUInt32LittleEndian(h.Sent[n1584Idx].Body));

        // Verify binary payloads.
        Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, h.Sent[clearIdx].Body.Length);
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(h.Sent[clearIdx].Body.AsSpan(5, 4)));

        byte[] n27 = h.Sent[n27Idx].Body;
        Check.Equal(44, n27.Length);
        Check.True(n27.All(b => b == 0), "110CN Weiyang N27 must be 44 zero bytes");

        byte[] n1926 = h.Sent[n1926Idx].Body;
        Check.Bytes([1, 2, 3, 4, 5, 6, 7, 8, 21, 2, 1, 0, 0, 0, 12, 0, 0, 0], n1926);

        byte[] wornN14 = h.Sent[wornN14Idx].Body;
        Check.Equal(3 + 15 * Client110AssetsPackets.ItemRowBytes, wornN14.Length);
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(wornN14.AsSpan(3, 2)));
        Check.Equal(WornWeaponTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(wornN14.AsSpan(5, 4)));
        Check.True(wornN14.AsSpan(3 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "Worn N14(list=3) row tail must be zero");

        byte[] n28 = h.Sent[n28Idx].Body;
        Check.Equal(41, n28.Length);
        Check.Equal(WeiyangDungeonId, BinaryPrimitives.ReadUInt32LittleEndian(n28.AsSpan(0, 4)));

        byte[] n29 = h.Sent[n29Idx].Body;
        Check.Equal(Client110DungeonPackets.RoomCreateBaseBytes + Client110DungeonPackets.RoomSpawnEntryBytes, n29.Length);
        Check.Bytes(Client110DungeonPackets.DefaultRoomExtension.ToArray(), n29.AsSpan(13, 18).ToArray());
        Check.Equal((byte)0xFF, n29[37 + 16]);

        Check.Equal(11, h.Sent[n36Idx].Body.Length);
    }

    // -------------------------------------------------------------------------
    // Case 5: TryWeiyangSettlementAfterLoadAsync deferred drain settlement
    // -------------------------------------------------------------------------

    private static async Task TryWeiyangSettlementAfterLoadDrainsPendingWith110Frames()
    {
        var rewardOdd = MakeOdd(slot: 5);
        var wornOdd = MakeOdd(slot: 200);
        var rewardCompass = MakeCompass(slot: 4, native10: 9);

        // Scenario A: No pending confirmation/result -> returns false without sending packets.
        await using (var empty = await SessionHarness.CreateAsync(
            phase: LocalEntryPhase.TownReady,
            channel: new LocalChannelState(LocalChannelKind.Town, true),
            items: [rewardOdd, wornOdd, rewardCompass],
            client110Bridge: true))
        {
            var acc = empty.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var run = MakeWeiyangRun(acc, rewardCompass, common: 1, followers: 0, loading: false, cleared: true);
            await empty.PublishAsync(run);

            bool drained = await Client110DungeonModule.TryWeiyangSettlementAfterLoadAsync(
                new LocalDungeonOutcome(LocalDungeonStatus.Loaded, acc, run, Apply: true),
                empty.Context,
                sequence: 64,
                CancellationToken.None);
            Check.True(!drained, "Without pending Weiyang state, TryWeiyangSettlementAfterLoadAsync must return false");
            Check.Equal(0, empty.Sent.Count);
        }

        // Scenario B: Pending Boss confirmation (seq=61) + pending Weiyang C46 result (seq=62).
        await using (var h = await SessionHarness.CreateAsync(
            phase: LocalEntryPhase.TownReady,
            channel: new LocalChannelState(LocalChannelKind.Town, true),
            items: [rewardOdd, wornOdd, rewardCompass],
            client110Bridge: true))
        {
            var acc = h.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets = h.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
            var run = MakeWeiyangRun(acc, rewardCompass, common: 1, followers: 0, loading: false, cleared: true);

            byte[] confirmBody = new byte[39];
            BinaryPrimitives.WriteUInt16LittleEndian(confirmBody, acc.Selected!.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(confirmBody.AsSpan(2), 402);

            byte[] playBody = new byte[42];
            playBody[10] = 87;
            var playCmd = new LocalDungeonPlayResultCommand(87, ImmutableArray.Create(playBody)) { Sequence = 62 };

            var pending = new LocalDungeonPendingConfirmationState(
                acc.OwnerGuid, acc.Epoch, acc.Selected.Id, run.RunId,
                0, 0, 1001, run.Definition!.ResourceHash, 0,
                [new LocalDungeonPendingConfirmation(402, ImmutableArray.Create(confirmBody)) { Sequence = 61 }])
            {
                WeiyangResult = playCmd
            };

            await h.PublishAsync(run, LocalDungeonSettlementState.Empty, pending);

            var submitted = new List<SessionCommand>();
            h.Executor.OnCommand = (cmd, ctx) =>
            {
                submitted.Add(cmd);
                var currentAcc = ctx.Snapshot.Get<LocalAccountSnapshot>()!;
                var currentRun = ctx.Snapshot.Get<LocalDungeonState>()!;
                var currentAssets = ctx.Snapshot.Get<LocalAssetsSnapshot>()!;
                var currentPending = ctx.Snapshot.Get<LocalDungeonPendingConfirmationState>()!;

                if (cmd is LocalDungeonTryConfirmPendingCommand)
                {
                    var enteredState = new LocalDungeonSettlementState(
                        currentAcc.OwnerGuid, currentAcc.Epoch, currentAcc.Selected!.Id, currentRun.RunId, 402);
                    return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Entered, currentAcc, currentRun, enteredState, currentAssets, Apply: true)
                    {
                        ConfirmationActor = 402,
                        PendingConfirmation = currentPending with { Confirmations = [] }
                    };
                }

                Check.True(cmd is LocalDungeonDrainWeiyangResultCommand drain && drain.RunId == currentRun.RunId,
                    "Expected LocalDungeonDrainWeiyangResultCommand for current Weiyang run");
                var completedState = new LocalDungeonSettlementState(
                    currentAcc.OwnerGuid, currentAcc.Epoch, currentAcc.Selected!.Id, currentRun.RunId, 402, ResultSent: true);
                return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.WeiyangCompleted, currentAcc, currentRun, completedState, currentAssets, Apply: true)
                {
                    NoResultRankPoint = currentPending.WeiyangResult!.RankPoint,
                    PendingConfirmation = LocalDungeonPendingConfirmationState.Empty
                };
            };

            bool handled = await Client110DungeonModule.TryWeiyangSettlementAfterLoadAsync(
                new LocalDungeonOutcome(LocalDungeonStatus.Loaded, acc, run, Apply: true) { Assets = assets },
                h.Context,
                sequence: 64,
                CancellationToken.None);

            Check.True(handled, "TryWeiyangSettlementAfterLoadAsync must return true when pending Weiyang state is drained");
            Check.Equal(2, submitted.Count);
            Check.True(submitted[0] is LocalDungeonTryConfirmPendingCommand);
            Check.True(submitted[1] is LocalDungeonDrainWeiyangResultCommand);

            // Confirmation notices (seq 61): N115 + 0B N31
            var seq61 = h.Sent.Where(p => p.Sequence == 61).ToList();
            Check.Equal(2, seq61.Count);
            Check.Equal((ushort)115, seq61[0].Opcode);
            Check.Bytes([1, 1, 0x92, 1], seq61[0].Body);
            Check.Equal((ushort)31, seq61[1].Opcode);
            Check.Equal(0, seq61[1].Body.Length);

            // Settlement notices (seq 62): N34 -> N37 -> 277B N35 -> 11B N36 -> 188B N14(47) -> 188B N14(48) (must NOT duplicate N31)
            var seq62 = h.Sent.Where(p => p.Sequence == 62).ToList();
            Check.Equal(6, seq62.Count);

            Check.Equal((ushort)34, seq62[0].Opcode);
            Check.Equal(16, seq62[0].Body.Length);
            Check.Equal((byte)87, seq62[0].Body[6]);
            Check.Equal(123456u, BinaryPrimitives.ReadUInt32LittleEndian(seq62[0].Body.AsSpan(1, 4)));

            Check.Equal((ushort)37, seq62[1].Opcode);
            Check.Equal(91, seq62[1].Body.Length);

            Check.Equal((ushort)35, seq62[2].Opcode);
            Check.Equal(Client110DungeonPackets.SettlementBaseBytes, seq62[2].Body.Length); // 277B

            Check.Equal((ushort)36, seq62[3].Opcode);
            Check.Equal(11, seq62[3].Body.Length);

            // 188B N14(list=47): only bag jade slot 5 (worn slot 200 not overwritten via N14)
            Check.Equal((ushort)14, seq62[4].Opcode);
            Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, seq62[4].Body.Length);
            Check.Bytes([47, 1, 0], seq62[4].Body[..3]);
            Check.Equal((ushort)5, BinaryPrimitives.ReadUInt16LittleEndian(seq62[4].Body.AsSpan(3, 2)));
            Check.Bytes([6, 0, 0, 0, 226, 0, 0, 0], seq62[4].Body.AsSpan(3 + 0x80, 8).ToArray());
            Check.True(seq62[4].Body.AsSpan(3 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "Settlement N14(47) tail must be zero");

            // 188B N14(list=48): compass slot 4
            Check.Equal((ushort)14, seq62[5].Opcode);
            Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, seq62[5].Body.Length);
            Check.Bytes([48, 1, 0], seq62[5].Body[..3]);
            Check.Equal((ushort)4, BinaryPrimitives.ReadUInt16LittleEndian(seq62[5].Body.AsSpan(3, 2)));
            Check.True(seq62[5].Body.AsSpan(3 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "Settlement N14(48) tail must be zero");
            Check.True(seq62.All(p => p.Opcode != 31), "Deferred Weiyang result must not emit duplicate N31 after N34/N35");
        }
    }

    // -------------------------------------------------------------------------
    // Synthetic Fixtures & Harness Helpers
    // -------------------------------------------------------------------------

    private static LocalItemAsset MakeOdd(ushort slot, uint template = OddTemplateId) => new(
        Guid.NewGuid(),
        new LocalItemTemplate(template, LocalItemKind.WeiyangOdd, 0, 99, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, HashA)
        {
            WeaponQualification = LocalWeaponQualification.None,
            Weiyang = new LocalWeiyangItemMetadata(0, 2, "[sealing]")
        },
        1,
        LocalWeiyangAssetRules.OddInventory,
        slot,
        new LocalItemAttributes(1, 0)
        {
            WeiyangOdd = new LocalWeiyangOddState(new LocalWeiyangOddOption(6, -30, 0), null, null, null)
        },
        ImmutableArray.Create(new byte[119]),
        []);

    private static LocalItemAsset MakeVirtualOdd(ushort slot, uint template = VirtualOddTemplateId) => new(
        Guid.NewGuid(),
        new LocalItemTemplate(template, LocalItemKind.WeiyangOdd, 100, 199, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, HashA)
        {
            WeaponQualification = LocalWeaponQualification.None,
            Weiyang = new LocalWeiyangItemMetadata(1, 2, "[sealing]", MountingMask: 2)
        },
        1,
        LocalWeiyangAssetRules.OddInventory,
        slot,
        new LocalItemAttributes(1, 0)
        {
            WeiyangOdd = new LocalWeiyangOddState(new LocalWeiyangOddOption(6, 25, 1), null, null, null)
        },
        ImmutableArray.Create(new byte[119]),
        []);

    private static LocalItemAsset MakeCompass(ushort slot, uint template = CompassTemplateId, int completedTrades = 0, ushort native10 = 12) => new(
        Guid.NewGuid(),
        new LocalItemTemplate(template, LocalItemKind.WeiyangCompass, 0, 99, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, HashA)
        {
            WeaponQualification = LocalWeaponQualification.None,
            Weiyang = new LocalWeiyangItemMetadata(0, 2, "", 1, WeiyangDungeonId)
        },
        1,
        LocalWeiyangAssetRules.CompassInventory,
        slot,
        new LocalItemAttributes(0, 0)
        {
            WeiyangCompass = new LocalWeiyangCompassState(1, 2, 3, 4, 5, 6, 7, 8, NormalMonsterCount: 21, Native10: native10),
            TradeState = completedTrades > 0 ? new LocalItemTradeState(completedTrades, 1, false, HashA) : null
        },
        ImmutableArray.Create(new byte[119]),
        []);

    private static LocalItemAsset MakeMaterial(uint count, ushort slot = 65) => new(
        Guid.NewGuid(),
        new LocalItemTemplate(MaterialTemplateId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashA),
        count,
        0,
        slot,
        new LocalItemAttributes(0, 0),
        ImmutableArray.Create(new byte[119]),
        []);

    private static LocalItemAsset MakeWornWeapon(ushort slot = 12) => new(
        Guid.NewGuid(),
        new LocalItemTemplate(WornWeaponTemplateId, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 1, ushort.MaxValue, HashA)
        {
            WeaponQualification = LocalWeaponQualification.None
        },
        1,
        3,
        slot,
        new LocalItemAttributes(55555, 35),
        ImmutableArray.Create(new byte[119]),
        []);

    private static LocalDungeonState MakeWeiyangRun(
        LocalAccountSnapshot account,
        LocalItemAsset compass,
        byte common,
        byte followers,
        bool loading,
        bool cleared = false)
    {
        var room = new LocalDungeonRoom(0, 0, 1001, [new LocalDungeonMonster(2001, 100, cleared ? (byte)3 : (byte)0)]);
        var definition = new LocalDungeonDefinition(WeiyangDungeonId, 100, 0, 0, 0, room) { DisableClearReward = true };
        var source = new LocalWeiyangDungeonSource("synthetic.dgn", HashA);
        var item = new LocalWeiyangCompassTemplate(CompassTemplateId, definition.Id, 1, 0, 1, [], source);
        var dungeon = new LocalWeiyangDungeonResource(
            definition.Id, "[miang devil palace]", 100, 100, 0, 1, 1, 1, null, null, true, [],
            ImmutableDictionary<string, int>.Empty.Add("common", common).Add("follower", followers),
            ImmutableDictionary<string, ImmutableArray<uint>>.Empty,
            [], source, HashA);
        var floor = new LocalWeiyangFloorResource(1, 2, 0, 0, [], [item], [], source, source);
        var resources = new LocalWeiyangRunResources(HashA, item, floor, dungeon, []);
        var runId = Guid.NewGuid();
        var plan = new LocalWeiyangRunPlan("synthetic", runId, 123, resources, item, new(0, []), definition, [], [], HashA);
        return new LocalDungeonState(
            account.OwnerGuid, account.Epoch, account.Selected!.Id,
            loading ? LocalDungeonPhase.Loading : LocalDungeonPhase.Ready,
            246, [definition.Id], definition, 123)
        {
            RunId = runId,
            Room = room,
            ActorFirst = 402,
            DungeonCleared = cleared,
            ClearElapsedMilliseconds = cleared ? 123456u : 0u,
            InitializedRooms = cleared ? ImmutableHashSet.Create(((byte)0, (byte)0)) : ImmutableHashSet<(byte, byte)>.Empty,
            WeiyangEntry = new LocalWeiyangRunEntry(plan, compass, 0, DateTimeOffset.UnixEpoch, "synthetic")
        };
    }

    private static byte[] BuildDungeonBody(byte op, int slot)
    {
        byte[] body = new byte[18];
        body.AsSpan(0, 13).Fill(0xA5);
        body[13] = op;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(14), slot);
        return body;
    }

    private static byte[] BuildOddCompoundBody()
    {
        byte[] body = new byte[34];
        body.AsSpan(0, 13).Fill(0xB6);
        body[13] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(14), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(18), OddTemplateId);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(26), OddTemplateId);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(30), 65);
        return body;
    }

    private static byte[] BuildOddSealBody(int slot, int materialSlot)
    {
        byte[] body = new byte[25];
        body.AsSpan(0, 13).Fill(0xC7);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13), slot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(17), OddTemplateId);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(21), materialSlot);
        return body;
    }

    private static byte[] BuildCompassCompoundBody()
    {
        byte[] body = new byte[45];
        body.AsSpan(0, 13).Fill(0xD8);
        for (int i = 0; i < 4; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13 + 8 * i), 3 + i);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(17 + 8 * i), CompassTemplateId);
        }
        return body;
    }

    private static byte[] BuildCompassFusionBody(int compassSlot, int oddSlot)
    {
        byte[] body = new byte[25];
        body.AsSpan(0, 13).Fill(0xE9);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13), compassSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(17), CompassTemplateId);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(21), oddSlot);
        return body;
    }

    private static byte[] BuildCompassFusion110Body(int compassSlot, int materialSlot, int inventoryType)
    {
        byte[] body = new byte[29];
        body.AsSpan(0, 13).Fill(0xE9);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13), compassSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(17), CompassTemplateId);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(21), materialSlot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(25), inventoryType);
        return body;
    }

    private static byte[] BuildCompassFunding110Body(int fundingPrice)
    {
        byte[] body = new byte[17];
        body.AsSpan(0, 13).Fill(0xF1);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13), fundingPrice);
        return body;
    }

    // -------------------------------------------------------------------------
    // Case 6: Channel 69 gates, 29B C1823 codec/route & C1891 funding
    // -------------------------------------------------------------------------

    private static async Task GatesCodecC1823AndC1891FundingWorkEndToEnd()
    {
        // 1) Channel 69 & Weiyang UI gates: event 2535/2548 remain open; 8721 is real quest progression (never forged in N342)
        Check.True(Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds.Contains((ushort)2535), "N108 must include Weiyang event 2535 (0x9e7)");
        Check.True(Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds.Contains((ushort)2548), "N108 must include Weiyang auxiliary event 2548 (0x9f4)");
        Check.True(!Client110QuestPackets.SpecialChannelUnlockQuestIds.Contains(8721u), "N342 unlock list must not forge Weiyang quest 8721");

        // 2) Client110PacketCodec block-padding trim for 29B C1823 (both inv=47 and inv=0) and 17B C1891
        byte[] c1823Inv47 = BuildCompassFusion110Body(compassSlot: 3, materialSlot: 105, inventoryType: 47);
        byte[] c1823Inv47Padded = [.. c1823Inv47, 0, 0, 0]; // 32B (8B-aligned)
        Check.Equal(29, Client110PacketCodec.TrimKnownC2SPadding(1, 1823, c1823Inv47Padded).Length);
        var parsed1823 = Client110WeiyangPackets.ReadCompassFusion(Client110PacketCodec.TrimKnownC2SPadding(1, 1823, c1823Inv47Padded));
        Check.Equal(3, parsed1823.Source.Slot);
        Check.Equal(CompassTemplateId, parsed1823.Source.TemplateId);
        Check.Equal(105, parsed1823.MaterialSlot);
        Check.Equal(47, parsed1823.MaterialInventoryType);

        byte[] c1823Inv0 = BuildCompassFusion110Body(compassSlot: 3, materialSlot: 65, inventoryType: 0);
        byte[] c1823Inv0Padded = [.. c1823Inv0, 0, 0, 0];
        Check.Equal(29, Client110PacketCodec.TrimKnownC2SPadding(1, 1823, c1823Inv0Padded).Length);
        Check.Equal(0, Client110WeiyangPackets.ReadCompassFusion(Client110PacketCodec.TrimKnownC2SPadding(1, 1823, c1823Inv0Padded)).MaterialInventoryType);

        byte[] c1891 = BuildCompassFunding110Body(500_000);
        byte[] c1891Padded = [.. c1891, 0, 0, 0, 0, 0, 0, 0]; // 24B (8B-aligned)
        Check.Equal(17, Client110PacketCodec.TrimKnownC2SPadding(1, 1891, c1891Padded).Length);
        Check.Equal(500_000, Client110WeiyangPackets.ReadCompassFunding(Client110PacketCodec.TrimKnownC2SPadding(1, 1891, c1891Padded)).FundingPrice);

        // 3) LocalWeiyangModule routes 29B C1823 and 17B C1891 under Client110Bridge
        var compass = MakeCompass(slot: 3, completedTrades: 1, native10: 12);
        var odd = MakeOdd(slot: 105);
        await using var h = await SessionHarness.CreateAsync(
            phase: LocalEntryPhase.TownReady,
            channel: new LocalChannelState(LocalChannelKind.Town, true),
            items: [compass, odd],
            client110Bridge: true);

        var routes = new RouteRegistry(LocalWeiyangModule.Routes([], includeClient110Funding: true));

        var fusedCompass = MakeCompass(slot: 3, completedTrades: 1, native10: 37);
        LocalWeiyangCompassCraftCommand? capturedFusion = null;
        h.Executor.OnCommand = (cmd, ctx) =>
        {
            capturedFusion = (LocalWeiyangCompassCraftCommand)cmd;
            var acc = ctx.Snapshot.Get<LocalAccountSnapshot>()!;
            var before = ctx.Snapshot.Get<LocalAssetsSnapshot>()!;
            var next = before with { Items = [fusedCompass] };
            return new LocalWeiyangCompassCraftOutcome(acc, next, 1823, 3, Apply: true) { BeforeAssets = before };
        };

        await h.DispatchAsync(routes, 1823, c1823Inv47, seq: 80);
        Check.True(capturedFusion is not null, "C1823 29B command must reach executor");
        Check.Equal(29, capturedFusion!.Body.Length);
        Check.Equal(105, capturedFusion.MaterialSlot);
        var n14OddClear = h.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 47);
        Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, n14OddClear.Body.Length);
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(n14OddClear.Body.AsSpan(5, 4)));
        var n14CompassUpdated = h.Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 48);
        Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, n14CompassUpdated.Body.Length);
        Check.Equal((ushort)37, BinaryPrimitives.ReadUInt16LittleEndian(n14CompassUpdated.Body.AsSpan(3 + 0x80 + 10, 2)));
        Check.Bytes([1, 0, 0, 0, 0, 3, 0, 0, 0], h.Sent.Single(p => p.Class == 1 && p.Opcode == 1823).Body);

        // C1891 valid funding -> N2051(8B) + ACK1891(1B [1])
        h.Sent.Clear();
        await h.DispatchAsync(routes, 1891, c1891, seq: 81);
        var n2051 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 2051);
        Check.Equal(8, n2051.Body.Length);
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(n2051.Body.AsSpan(0, 2)));
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(n2051.Body.AsSpan(2, 2)));
        Check.Equal(500_000, BinaryPrimitives.ReadInt32LittleEndian(n2051.Body.AsSpan(4, 4)));
        Check.Bytes([1], h.Sent.Single(p => p.Class == 1 && p.Opcode == 1891).Body);

        // C1891 negative funding -> 3B reject
        h.Sent.Clear();
        await h.DispatchAsync(routes, 1891, BuildCompassFunding110Body(-100), seq: 82);
        Check.Equal((byte)0, h.Sent.Single(p => p.Class == 1 && p.Opcode == 1891).Body[0]);
        Check.Equal(3, h.Sent.Single(p => p.Class == 1 && p.Opcode == 1891).Body.Length);
    }

    // -------------------------------------------------------------------------
    // Case 7: C20 sort list=47, 188B delta sync & mail compass preview
    // -------------------------------------------------------------------------

    private static async Task SortList47AndAllChannel188ByteSyncWorkEndToEnd()
    {
        var odd0 = MakeOdd(slot: 0);
        var odd100 = MakeVirtualOdd(slot: 100, template: VirtualOddTemplateId);
        var compass0 = MakeCompass(slot: 0, completedTrades: 1, native10: 15);
        var compass1 = MakeCompass(slot: 1, completedTrades: 0, native10: 25);

        // 1) C20 sort list=47 (category=20 jade / 21 virtual jade)
        byte[] sortBody = [47, 20, 2, 0, 1, 0, 0, 0];
        Check.Equal(8, Client110AssetsPackets.TrySortRequestLength(sortBody));
        var sortReq = Client110AssetsPackets.ReadSortRequest(sortBody);
        Check.Equal((byte)47, sortReq.List);
        Check.Equal((byte)20, sortReq.Category);

        await using var h = await SessionHarness.CreateAsync(
            phase: LocalEntryPhase.TownReady,
            channel: new LocalChannelState(LocalChannelKind.Town, true),
            items: [odd0, odd100, compass0],
            client110Bridge: true);

        var routes = new RouteRegistry(Client110AssetsSkillsModule.Routes([]));
        await h.DispatchAsync(routes, Client110AssetsPackets.SortCommandOpcode, sortBody, seq: 90);
        var n13Sort = h.Sent.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 47);
        Check.Equal(3 + 2 * Client110WeiyangPackets.ItemRowBytes, n13Sort.Body.Length);
        var ack20 = h.Sent.Single(p => p.Class == 1 && p.Opcode == Client110AssetsPackets.SortCommandOpcode);
        Check.Bytes(Client110AssetsPackets.SortAccepted(47), ack20.Body);

        // The client sorts 100 virtual slots within a shared 209-slot table, including worn rows.
        var owner = h.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var stock = h.Session.Snapshot.Get<LocalAssetsSnapshot>()! with { Items = [odd0, odd100] };
        ushort[] positions = Enumerable.Range(0, 209).Select(i => (ushort)i).ToArray();
        (positions[100], positions[101]) = (101, 100);
        (positions[0], positions[1]) = (1, 0);
        var sort = new LocalClient110PermutationSortCommand(47, 21, [..positions]);
        var sorted = LocalInventorySortRules.PlanClient110Permutation(owner, stock, sort);
        LocalWeiyangMoveRules.ValidateSort(owner, stock, sorted, sort);
        Check.Equal((ushort)101, sorted.Items.Single(i => i.InstanceId == odd100.InstanceId).Slot);
        Check.Equal((ushort)0, sorted.Items.Single(i => i.InstanceId == odd0.InstanceId).Slot);
        Check.Throws<InvalidDataException>(() => LocalWeiyangMoveRules.ValidateSort(owner, stock, sorted with { Gold = sorted.Gold + 1 }, sort));
        owner = LocalAssetsRules.ProposedGameplayAccount(owner, stock, owner.Selected!, sorted);
        var wear = new LocalAssetMove(91,47,101,VirtualOddTemplateId,0,47,201,0,0,uint.MaxValue,0,0);
        var worn = LocalWeiyangMoveRules.Plan(owner, sorted, wear).Assets;
        owner = LocalAssetsRules.ProposedGameplayAccount(owner, sorted, owner.Selected!, worn);
        var auto = new LocalAssetMove(92,47,201,VirtualOddTemplateId,0,47,ushort.MaxValue,0,0,uint.MaxValue,0,0)
            { Client110WearMove = true };
        var unwear = LocalWeiyangMoveRules.Plan(owner, worn, auto);
        LocalWeiyangMoveRules.Validate(owner, worn, unwear);
        Check.Equal((ushort)100, unwear.Result.DestinationSlot);
        Check.True(LocalItemRules.Same(odd100, unwear.Assets.Items.Single(i => i.InstanceId == odd100.InstanceId)));
        Check.Throws<InvalidDataException>(() => LocalWeiyangMoveRules.Plan(owner, worn, auto with { Client110WearMove = false }));
        (positions[100], positions[101], positions[201]) = (201, 101, 100);
        var stable = LocalInventorySortRules.PlanClient110Permutation(owner, worn, sort with { Positions = [..positions] });
        Check.Equal((ushort)201, stable.Items.Single(i => i.InstanceId == odd100.InstanceId).Slot);
        var takeOff = new LocalAssetMove(92,47,100,0,0,47,201,VirtualOddTemplateId,0,uint.MaxValue,0,0);
        var back = LocalWeiyangMoveRules.Plan(owner, stable, takeOff).Assets;
        Check.True(LocalItemRules.Same(odd100, back.Items.Single(i => i.InstanceId == odd100.InstanceId)));

        h.Executor.OnCommand = (_, _) => new LocalAssetsOutcome(LocalAssetsStatus.Rejected, owner, stock);
        h.Sent.Clear();
        var full = new PacketWriter().U8(47).U8(21).U16(209);
        foreach (var slot in positions) full.U16(slot);
        await h.DispatchAsync(routes, 20, full.Bytes(), seq: 93);
        Check.Bytes([0,0,0,4,0,0,0,8,47,16,0], h.Sent.Single(p => p.Class == 1 && p.Opcode == 20).Body);
        h.Sent.Clear();
        await h.DispatchAsync(routes, 20, [47,21,2,0,1,0,1,0], seq: 94);
        Check.Bytes(Client110AssetsPackets.SortRejected(47), h.Sent.Single(p => p.Class == 1 && p.Opcode == 20).Body);
        h.Executor.OnCommand = null;

        // 2) BuildWeiyangInventoryChangePackets110: removes odd0 (disassemble/discard) and adds compass1 (buy/box/mail)
        var before = h.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var after = before with { Revision = before.Revision + 1, Items = [odd100, compass0, compass1] };
        var deltaPackets = Client110AssetsSkillsModule.BuildWeiyangInventoryChangePackets110(before, after);
        Check.Equal(2, deltaPackets.Length);
        Check.Equal((ushort)14, deltaPackets[0].Opcode);
        Check.Equal((byte)47, deltaPackets[0].Body[0]);
        Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, deltaPackets[0].Body.Length);
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(deltaPackets[0].Body.AsSpan(3, 2)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(deltaPackets[0].Body.AsSpan(5, 4)));

        Check.Equal((ushort)14, deltaPackets[1].Opcode);
        Check.Equal((byte)48, deltaPackets[1].Body[0]);
        Check.Equal(3 + Client110WeiyangPackets.ItemRowBytes, deltaPackets[1].Body.Length);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(deltaPackets[1].Body.AsSpan(3, 2)));
        Check.Equal(CompassTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(deltaPackets[1].Body.AsSpan(5, 4)));
        Check.Equal((ushort)25, BinaryPrimitives.ReadUInt16LittleEndian(deltaPackets[1].Body.AsSpan(3 + 0x80 + 10, 2)));

        // 3) Mail N97 attachment preview preserves 16B compass attributes (+0x80) inside 188B row
        var mailAttachment = new LocalMailAttachmentView(
            9001,
            LocalEquipmentSelectionPackets.CommerceView(LocalAssetsModule.ItemView(compass1) with { CountOrQuality = compass1.Count }),
            false)
        {
            Odd = LocalWeiyangProjection.CompassRow(compass1)
        };
        var mailView = new LocalMailView(1001, "未央使者", "司南附件", 0, 1700000000, [mailAttachment], false, false, false, true);
        byte[] mailPacket = Client110SkillsMailPackets.Mailbox([mailView]);
        // Confirm the 16B compass attribute signature ([1,2,3,4,5,6,7,8,0,21,25,0]) appears verbatim in N97 payload.
        byte[] compassAttrPrefix = [1, 2, 3, 4, 5, 6, 7, 8, 0, 21, 25, 0];
        Check.True(mailPacket.AsSpan().IndexOf(compassAttrPrefix) >= 0, "110CN mail N97 must preserve 16B compass attribute block");
    }

    private static byte[] BuildMoveBody(byte srcList, ushort srcSlot, uint srcTemplate, uint count, byte dstList, ushort dstSlot)
    {
        byte[] body = new byte[28];
        body[0] = srcList;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), srcSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3), srcTemplate);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7), count);
        body[11] = dstList;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(12), dstSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(22), uint.MaxValue);
        return body;
    }

    private sealed record PublishStateCommand(ImmutableArray<IModuleState> States) : SessionCommand;
    private sealed record SyntheticStateOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Synthetic";
    }

    private sealed class TransitionHandler(LocalEntryPhase targetPhase, string outcome) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            await context.Session.SubmitAsync(new PublishStateCommand([account with { Phase = targetPhase }]), token);
            return new RouteResult(outcome);
        }
    }

    private sealed class StaticOutcomeHandler(string outcome) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult(outcome));
    }

    private sealed class SyntheticExecutor : ICommandExecutor
    {
        public Func<SessionCommand, CommandContext, IModuleOutcome>? OnCommand;
        public ConcurrentQueue<SessionCommand> Commands { get; } = new();

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is PublishStateCommand publish)
                return ValueTask.FromResult(new CommandEffect("Publish", new SyntheticStateOutcome(publish.States)));

            Commands.Enqueue(command);

            if (OnCommand is { } callback)
                return ValueTask.FromResult(new CommandEffect("Synthetic", callback(command, context)));

            if (command is LocalAssetsReadCommand)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
                return ValueTask.FromResult(new CommandEffect("AssetsRead",
                    new LocalAssetsOutcome(LocalAssetsStatus.Projected, acc, assets)));
            }

            if (command is LocalClient110PermutationSortCommand)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
                return ValueTask.FromResult(new CommandEffect("LocalAssets",
                    new LocalAssetsOutcome(LocalAssetsStatus.Sorted, acc, assets)));
            }

            if (command is LocalAutomaticAwakeningRecoverCommand)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
                return ValueTask.FromResult(new CommandEffect("Gameplay",
                    new LocalGameplayOutcome(LocalGameplayStatus.Unchanged, acc, null)));
            }

            throw new InvalidOperationException("Unhandled synthetic command: " + command.GetType().Name);
        }
    }

    private sealed class SessionHarness : IAsyncDisposable
    {
        public SyntheticExecutor Executor { get; } = new();
        public GameSession Session { get; }
        public List<WirePacket> Sent { get; } = [];
        public RouteContext Context { get; }

        private SessionHarness(bool client110Bridge, int channelId)
        {
            Session = new GameSession(16, new LocalMailboxPresentationExecutor(Executor));
            Context = new RouteContext(
                Session,
                (raw, _) =>
                {
                    Sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = channelId,
                Client110Bridge = client110Bridge,
                NativeChannelInformation = true,
                NativePartyNotices = true
            };
        }

        public static async Task<SessionHarness> CreateAsync(
            LocalEntryPhase phase,
            LocalChannelState channel,
            IReadOnlyList<LocalItemAsset>? items = null,
            IReadOnlyList<LocalItemAsset>? worn = null,
            bool client110Bridge = true,
            int channelId = 19)
        {
            var h = new SessionHarness(client110Bridge, channelId);
            var stats = new[]
            {
                "hp_max", "mp_max", "strength", "vitality", "intelligence", "spirit",
                "fire_resistance", "water_resistance", "dark_resistance", "light_resistance",
                "inventory_limit", "hp_regen_speed", "mp_regen_speed", "move_speed",
                "attack_speed", "cast_speed", "hit_recovery", "jump_power", "weight"
            }.ToImmutableDictionary(key => key, _ => 1L);

            var character = new LocalCharacter(1, 0, "未央", 0, 100, 0, 0, new LocalCharacterStats(stats), 125, 1, 500, 330, 0, 0, HashA)
            {
                Gameplay = LocalGameplayProfile.Empty with
                {
                    Initialized = true,
                    Progression = LocalProgressionState.Empty with
                    {
                        Experience = 12345,
                        Sp = 7,
                        Tp = 2,
                        Hp = 100,
                        Fatigue = 99
                    }
                }
            };
            var account = new LocalAccountSnapshot("local", h.Session.Id, 1, phase, [character], character);
            var allItems = (items ?? []).Concat(worn ?? []).ToImmutableArray();
            var assets = new LocalAssetsSnapshot(account.OwnerGuid, 1, 1, 0, [])
            {
                Gold = 100,
                Coin = 5,
                Items = allItems
            };

            await h.PublishAsync(account, assets, channel, LocalDungeonState.Empty, new LocalDungeonActorSpace(h.Session.Id));
            return h;
        }

        public ValueTask PublishAsync(params IModuleState[] states)
            => SubmitVoidAsync(new PublishStateCommand(states.ToImmutableArray()));

        private async ValueTask SubmitVoidAsync(SessionCommand command)
            => _ = await Session.SubmitAsync(command, CancellationToken.None);

        public async ValueTask<RouteResult> DispatchAsync(RouteRegistry routes, ushort opcode, byte[] body, ushort seq)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            if (!routes.TryGet(key, out var handler))
                throw new InvalidOperationException($"Route 1/{opcode} not registered");
            var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, body);
            return await handler.HandleAsync(packet, Context, CancellationToken.None);
        }

        public ValueTask DisposeAsync() => Session.DisposeAsync();
    }

    // -------------------------------------------------------------------------
    // Case 8: 110CN 云上未央全流程规则与场景闭环（开盒 / 洗词条 / 进图 / 穿戴 / 分解）
    // -------------------------------------------------------------------------

    private static async Task FullLifecycleRulesAndScenesWorkForClient110()
    {
        // 1) N342 不得伪造未央真实前置任务 8718 与 8721（否则客户端 0x3c5d405 会拦截 C31 导致 2/5 与 5/5 无法接受）
        Check.True(!Client110QuestPackets.SpecialChannelUnlockQuestIds.Contains(8718u), "8718 must not be forged in SpecialChannelUnlockQuestIds");
        Check.True(!Client110QuestPackets.SpecialChannelUnlockQuestIds.Contains(8721u), "8721 must not be forged in SpecialChannelUnlockQuestIds");

        // 2) C160 110CN 8B 司南礼盒请求（单开 + 批量多开 OpenCount=2 + 历史固定过期日期礼盒放行）
        var boxCatalog = new SyntheticLifecycleCatalog();
        var owner = Guid.NewGuid();
        var gameplayNo8718 = LocalGameplayProfile.Empty with
        {
            Initialized = true,
            Progression = LocalProgressionState.Empty with { Hp = 100, Mp = 100, Fatigue = 156 }
        };
        var ch110 = new LocalCharacter(1, 0, "未央110", 0, 110, 0, 0, new(ImmutableDictionary<string, long>.Empty), 125, 0, 500, 330, 0, 0, HashA)
        {
            Gameplay = gameplayNo8718
        };
        var townAcc = new LocalAccountSnapshot("local", owner, 1, LocalEntryPhase.TownReady, [ch110], ch110);
        var expiredBoxRaw = new byte[119];
        BinaryPrimitives.WriteInt32LittleEndian(expiredBoxRaw.AsSpan(56, 4), 1_600_000_000);
        var expiredBoxItem = new LocalItemAsset(
            Guid.NewGuid(), boxCatalog.Box, 3, 0, 65,
            new LocalItemAttributes(0, 0, ExpiresAt: 1_600_000_000L), // 历史固定过期日期（与 Template.ResourceExpiration 及 Raw119[56..60] 一致）应被 EffectiveExpiry 忽略
            expiredBoxRaw.ToImmutableArray(), []);
        var boxAssets = new LocalAssetsSnapshot(owner, 1, 1, 0, []) { Items = [expiredBoxItem], Gold = 500_000 };

        byte[] body8B = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(body8B, 65);
        BinaryPrimitives.WriteUInt32LittleEndian(body8B.AsSpan(2), 2);
        var batchCmd = new LocalCashPackageOpenCommand(1, 65)
        {
            RequestOpcode = 160,
            RandomRequest = true,
            OpenCount = 2,
            Body = ImmutableArray.Create(body8B)
        };
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000L);
        bool prevDisableFixed = LocalFixedExpirationPolicy.DisableFixedExpirations;
        LocalWeiyangCompassBoxPlan boxPlan;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = false;
            Check.Throws<InvalidDataException>(() =>
                LocalWeiyangCompassBoxRules.Generate(townAcc, boxAssets, batchCmd, boxCatalog, boxCatalog, now, _ => 0));
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            var boxRecipe = LocalWeiyangCompassBoxRules.Generate(townAcc, boxAssets, batchCmd, boxCatalog, boxCatalog, now, _ => 0);
            boxPlan = LocalWeiyangCompassBoxRules.Plan(townAcc, boxAssets, batchCmd, boxRecipe, boxCatalog, boxCatalog, boxCatalog, now);
            LocalWeiyangCompassBoxRules.Validate(townAcc, boxAssets, boxPlan, boxCatalog, boxCatalog, boxCatalog);
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = prevDisableFixed;
        }
        Check.Equal(2, boxPlan.Assets.Items.Count(r => r.Location == LocalWeiyangAssetRules.CompassInventory));
        Check.Equal(1u, boxPlan.Assets.Items.Single(r => r.Location == 0 && r.Slot == 65).Count);

        // 3) C1823 29B 使用普通背包 list=0 辟邪玉碎片 (490031394) 洗司南词条，并扣减 1 个碎片 + 同步 188B N14(list=0) 与 N14(list=48)
        var openedCompass = boxPlan.Assets.Items.First(r => r.Location == 48) with { InstanceId = Guid.NewGuid() };
        var fragmentTpl = new LocalItemTemplate(490031394u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA);
        var fragmentItem = new LocalItemAsset(Guid.NewGuid(), fragmentTpl, 5, 0, 121, new(0, 0), ImmutableArray.Create(new byte[119]), []);
        var craftAssets = new LocalAssetsSnapshot(owner, 1, 1, 0, []) { Items = [openedCompass, fragmentItem], Gold = 500_000 };

        byte[] craftBody = new byte[29];
        BinaryPrimitives.WriteInt32LittleEndian(craftBody.AsSpan(13), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(craftBody.AsSpan(17), openedCompass.Template.TemplateId);
        BinaryPrimitives.WriteInt32LittleEndian(craftBody.AsSpan(21), 121);
        BinaryPrimitives.WriteInt32LittleEndian(craftBody.AsSpan(25), 0); // 普通背包 list=0
        var craftCmd = new LocalWeiyangCompassCraftCommand(2, 1823, [new(0, openedCompass.Template.TemplateId)], 121, ImmutableArray.Create(craftBody));
        var craftPlan = LocalWeiyangCompassCraftRules.Plan(townAcc, craftAssets, craftCmd, null, boxCatalog, boxCatalog, boxCatalog, _ => 0);
        LocalWeiyangCompassCraftRules.Validate(townAcc, craftAssets, craftPlan, boxCatalog, boxCatalog, boxCatalog);
        Check.Equal(4u, craftPlan.Assets.Items.Single(r => r.Location == 0 && r.Slot == 121).Count);

        // 路由层验证 188B N14(list=0) 与 N14(list=48) 同步
        await using (var h = await SessionHarness.CreateAsync(
            phase: LocalEntryPhase.TownReady,
            channel: new LocalChannelState(LocalChannelKind.Town, true) { RelaxedClient110Admission = true },
            items: [openedCompass, fragmentItem],
            client110Bridge: true))
        {
            var routes = new RouteRegistry(LocalWeiyangModule.Routes([]));
            h.Executor.OnCommand = (_, ctx) =>
            {
                var acc = ctx.Snapshot.Get<LocalAccountSnapshot>()!;
                var cur = ctx.Snapshot.Get<LocalAssetsSnapshot>()!;
                var updatedFrag = fragmentItem with { Count = 4 };
                var nextAssets = cur with { Items = [openedCompass, updatedFrag] };
                return new LocalWeiyangCompassCraftOutcome(acc, nextAssets, 1823, 0, Apply: true)
                {
                    BeforeAssets = cur
                };
            };
            await h.DispatchAsync(routes, 1823, craftBody, seq: 80);
            Check.True(h.Sent.Any(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0), "C1823 with list=0 fragment must emit 188B N14(list=0)");
            Check.True(h.Sent.Any(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 48), "C1823 must emit 188B N14(list=48)");
        }

        // 4) 司南进图 8718 任务门禁：无 8718 时 100 级与 110CN 均拒绝；真实完成 8718 后在频道 69 126/2 允许进图
        var ch69Acc = townAcc with { Phase = LocalEntryPhase.Selected };
        var ch69AccCleared8718 = ch69Acc with
        {
            Selected = ch110 with
            {
                Gameplay = gameplayNo8718 with
                {
                    Quests = gameplayNo8718.Quests with { Cleared = gameplayNo8718.Quests.Cleared.SetItem(8718, 1) }
                }
            }
        };
        var entrance = new LocalTownPoint(126, 2, 500, 330, 5);
        byte[] enterBody = BuildDungeonBody(op: 2, slot: 0);
        var enterAssets = new LocalAssetsSnapshot(owner, 1, 1, 0, []) { Items = [openedCompass], Gold = 500_000 };
        var runId = Guid.NewGuid();
        Check.Throws<InvalidDataException>(() => LocalWeiyangEntryRules.Plan(
            ch69Acc, enterAssets, 0, ImmutableArray.Create(enterBody), boxCatalog, boxCatalog, boxCatalog, boxCatalog,
            runId, 1234u, now, _ => 0, entrance, relaxedClient110Admission: false));
        var relaxedNo8718Plan = LocalWeiyangEntryRules.Plan(
            ch69Acc, enterAssets, 0, ImmutableArray.Create(enterBody), boxCatalog, boxCatalog, boxCatalog, boxCatalog,
            runId, 1234u, now, _ => 0, entrance, relaxedClient110Admission: true);
        LocalWeiyangEntryRules.Validate(ch69Acc, enterAssets, relaxedNo8718Plan, boxCatalog, boxCatalog, boxCatalog, boxCatalog);
        var entryPlan = LocalWeiyangEntryRules.Plan(
            ch69AccCleared8718, enterAssets, 0, ImmutableArray.Create(enterBody), boxCatalog, boxCatalog, boxCatalog, boxCatalog,
            runId, 1234u, now, _ => 0, entrance, relaxedClient110Admission: true);
        LocalWeiyangEntryRules.Validate(ch69AccCleared8718, enterAssets, entryPlan, boxCatalog, boxCatalog, boxCatalog, boxCatalog);
        Check.True(entryPlan.Entry.RelaxedClient110Admission, "Entry must record RelaxedClient110Admission");
        Check.True(!entryPlan.Assets.Items.Any(r => r.Location == 48), "Compass must be debited on entry");

        // 5) 未央穿戴/合成场景 LocalWeiyangAssetScene：110CN 支持频道 69 Area=0/1/2 及其他 110 特殊频道，100 级严格模式拒绝
        var ch69Area0 = new LocalChannelState(LocalChannelKind.SpecialLobby, true, new(126, 0, 500, 330, 5))
        {
            SpecialChannelId = 69,
            RelaxedClient110Admission = true
        };
        var ctx69 = new CommandContext(owner, new(true, 0, null, new IModuleState[] { ch69Acc, enterAssets, ch69Area0 }.ToImmutableDictionary(s => s.GetType())));
        var scene69 = LocalWeiyangAssetScene.Capture(ctx69, ch69Acc)!;
        Check.Equal((ushort)69, scene69.ChannelId);
        scene69.Require(ch69Acc);

        var ch69StrictArea0 = ch69Area0 with { RelaxedClient110Admission = false };
        var ctx69Strict = new CommandContext(owner, new(true, 0, null, new IModuleState[] { ch69Acc, enterAssets, ch69StrictArea0 }.ToImmutableDictionary(s => s.GetType())));
        Check.Throws<InvalidDataException>(() => LocalWeiyangAssetScene.Capture(ctx69Strict, ch69Acc));

        var special110 = LocalSpecialChannelRules.Find(81)!;
        var ch110Special = new LocalChannelState(LocalChannelKind.SpecialLobby, true, new(special110.Town, special110.LobbyArea, 500, 330, 5))
        {
            SpecialChannelId = special110.Id,
            RelaxedClient110Admission = true
        };
        var ctxSpecial110 = new CommandContext(owner, new(true, 0, null, new IModuleState[] { ch69Acc, enterAssets, ch110Special }.ToImmutableDictionary(s => s.GetType())));
        var sceneSpecial110 = LocalWeiyangAssetScene.Capture(ctxSpecial110, ch69Acc)!;
        Check.Equal(special110.Id, sceneSpecial110.ChannelId);
        sceneSpecial110.Require(ch69Acc);

        // 6) 未央快捷分解 npc=30：110CN 特殊频道大厅放行，100 级严格模式拒绝
        var townScene110 = LocalChannelTownScene.CaptureTown(ctxSpecial110, ch69Acc)!;
        var rejectingCommerce = new RejectDisassemblyCommerceCatalog();
        LocalWeiyangDisjointRules.RequireNpc(ch69Acc, 30u, rejectingCommerce, townScene110);
        Check.Throws<InvalidDataException>(() => LocalWeiyangDisjointRules.RequireNpc(ch69Acc, 9999u, rejectingCommerce, townScene110));
    }

    // -------------------------------------------------------------------------
    // Case 9: 真实 110CN Script.pvf 未央目录实证（碎片稀有度 / 司南礼盒 / npc=30 分解）
    // -------------------------------------------------------------------------

    private static Task RealClient110PvfWeiyangCatalogsWorkEndToEnd()
    {
        string pvfPath = Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
        string profilePath = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") ?? @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(pvfPath, clientProfilePath: profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);

        // 1) LocalWeiyangOddCatalog 必须正确解析 8 种辟邪玉碎片（490031390..490031397）的真实稀有度
        var oddCatalog = new LocalWeiyangOddCatalog(provider);
        oddCatalog.Prepare();
        var fusionMaterials = oddCatalog.GetCompoundResources().FusionMaterialRarities;
        Check.True(fusionMaterials.Count >= 8, $"Expected >=8 Weiyang fusion fragments, got {fusionMaterials.Count}");
        Check.Equal("epic", fusionMaterials[490031394u]);
        Check.Equal("legendary", fusionMaterials[490031395u]);
        Check.Equal("unique", fusionMaterials[490031396u]);
        Check.Equal("rare", fusionMaterials[490031397u]);

        // 2) LocalWeiyangCompassBoxCatalog 必须成功加载 110CN 原生司南礼盒
        var dungeons = new LocalWeiyangDungeonCatalog(provider);
        dungeons.Prepare();
        var assets = new LocalWeiyangAssetCatalog(provider, oddCatalog, dungeons);
        assets.Prepare();
        var boxes = new LocalWeiyangCompassBoxCatalog(provider, assets, dungeons);
        int boxCount = boxes.Prepare();
        Check.True(boxCount > 0, "110CN PVF must prepare Weiyang compass boxes");

        // 3) LocalCommerceCatalog 在 110CN 模式下放行快捷分解魔数 npc=30
        var commerce = new LocalCommerceCatalog(provider);
        commerce.Prepare();
        var ch110 = new LocalCharacter(1, 0, "未央", 0, 110, 0, 0, new(ImmutableDictionary<string, long>.Empty), 125, 0, 500, 330, 0, 0, HashA)
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true, Progression = LocalProgressionState.Empty with { Hp = 100 } }
        };
        commerce.RequireDisassembly(ch110, 30u);

        // Exercise actual virtual-odd recipes and reward templates through the channel 69 proof.
        var owner = Guid.NewGuid();
        var account = new LocalAccountSnapshot("local", owner, 1, LocalEntryPhase.Selected, [ch110], ch110);
        var scene = new LocalChannelTownScene(owner, 1, ch110.Id, new LocalTownPoint(126, 0, 600, 300, 0))
            { RelaxedClient110Admission = true };
        var planner = new LocalWeiyangOddPlanner(oddCatalog);
        var items = new LocalPvfItemTemplates(provider);
        var rng = new Random(1218);
        var rows = oddCatalog.GetCompoundResources().VirtualOutputs.DistinctBy(x=>x.TemplateId).Take(6)
            .Select((x, i) =>
            {
                var generated = planner.Generate(x.TemplateId, 1, rng.Next);
                var grant = LocalWeiyangAssetRules.OddGrant(assets.Get(x.TemplateId)!, generated.State, generated.TradeState);
                return new LocalItemAsset(Guid.NewGuid(), grant.Template, 1, 47, (ushort)(100+i), grant.Attributes, grant.Raw119, grant.Detail);
            }).ToImmutableArray();
        Check.Equal(6, rows.Length);
        var stock = new LocalAssetsSnapshot(owner, 1, ch110.Id, 0, []) { Items = rows, Gold = 123456 };
        var packet = new PacketWriter().U8(47).U16(ushort.MaxValue).U32(30).U8((byte)rows.Length);
        foreach (var row in rows) packet.U16(row.Slot);
        var dis = Client110FestivalItemsPackets.ReadDisassembly110([..packet.Bytes(), 0,0,0,0]);
        var command = new LocalDisassembleCommand(1, dis.List, dis.ToolSlot, dis.Npc, [..dis.Slots]) { Body = [..packet.Bytes()] };
        var plan = LocalWeiyangDisjointRules.Plan(account, stock, command, planner, assets, items, commerce, scene);
        LocalWeiyangDisjointRules.Validate(account, stock, plan, planner, assets, items, commerce);
        Check.Equal(6, plan.Debits.Length);
        Check.Equal(stock.Gold, plan.Assets.Gold);
        Check.True(plan.Assets.Items.Length > 0 && plan.Assets.Items.All(i=>i.Location==0 && i.Count>0));
        return Task.CompletedTask;
    }

    private sealed class RejectDisassemblyCommerceCatalog : ILocalCommerceCatalog
    {
        public void RequireNpc(LocalCharacter character, uint npc) => throw new InvalidDataException("NPC has no ordinary disassembly role");
        public void RequireDisassembly(LocalCharacter character, uint npc) => throw new InvalidDataException("NPC has no ordinary disassembly role");
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotSupportedException();
        public uint SalePrice(uint template) => 0;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
    }

    private sealed class SyntheticLifecycleCatalog : ILocalWeiyangCompassBoxCatalog, ILocalWeiyangDungeonCatalog, ILocalWeiyangAssetCatalog, ILocalWeiyangOddCatalog, ILocalWeiyangRuntimeCatalog
    {
        public string Hash => HashA;
        private static LocalWeiyangDungeonSource Source => new("synthetic.etc", HashA);
        public LocalItemTemplate Box => new(490015913u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, HashA)
        {
            PvfGiftItem = true,
            WeaponQualification = LocalWeaponQualification.None,
            ResourceExpiration = 1_600_000_000L
        };

        public LocalWeiyangCompassBoxDefinition? GetBox(uint id) => id == Box.TemplateId
            ? new("synthetic.stk", HashA, new(Box, -1, [])
            {
                RandomUse = true,
                RandomPools = [new(1, [new(1, new(101, 1, Get(101)) { AttachType = 5 })])]
            })
            : null;

        public LocalItemTemplate? Get(uint id) => id == 101
            ? new(101u, LocalItemKind.WeiyangCompass, 0, 99, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, HashA)
            {
                WeaponQualification = LocalWeaponQualification.None,
                Weiyang = new(0, 2, "[account]", 1, 201, false)
            }
            : null;

        public ImmutableArray<LocalWeiyangCompassTemplate> Compasses => [new(101, 201, 1, 0, 1, [0, 0, 0, 0, 0, 0, 0], Source)];
        public ImmutableArray<LocalWeiyangFloorResource> Floors =>
            [new(1, 1, 0, 0, [], Compasses, [new(1, [new(5, 1)])], Source, Source)];
        public ImmutableArray<LocalWeiyangDungeonResource> Dungeons =>
            [new(201, "[miang devil palace]", 100, 100, 1, 1, 4, 1, null, 1, true,
                [new LocalWeiyangMazeResource(0, 1u, 1, 1, "A", [new("boss", 0, 0, [new LocalWeiyangMapResource(1001, [], "", Source)])], [new(0, 0)], [new(0, 0)])],
                ImmutableDictionary<string, int>.Empty.Add("common", 0),
                ImmutableDictionary<string, ImmutableArray<uint>>.Empty, [], Source, HashA)];
        public ImmutableArray<LocalWeiyangBuffResource> Buffs => [new(0, "None", [], Source), new(5, "None", [], Source), new(6, "None", [], Source)];
        public LocalWeiyangFloorResource? GetFloor(byte floor) => floor == 1 ? Floors[0] : null;
        public LocalWeiyangCompassTemplate? GetCompassTemplate(uint id) => id == 101 ? Compasses[0] : null;
        public LocalWeiyangDungeonResource? GetDungeonResource(uint id) => id == 201 ? Dungeons[0] : null;
        public LocalWeiyangDropResources? GetDropResources(byte floor) => null;
        public LocalWeiyangBuffResource? GetBuff(int id) => Buffs.FirstOrDefault(b => b.Id == id);

        // ILocalWeiyangOddCatalog
        private static LocalWeiyangOddSource OddSource => new("odd.etc", HashA);
        private static readonly LocalWeiyangOddCompoundResources CompoundData = new(
            [], [], [], [], [], [],
            [1u, 1u], [6], [6],
            [new LocalWeiyangOddRarityWeight("rare", 1u)],
            OddSource)
        {
            FusionMaterialRarities = ImmutableDictionary<uint, string>.Empty.Add(490031394u, "rare")
        };
        public LocalWeiyangOddTemplate? GetTemplate(uint id) => null;
        public LocalWeiyangOddOptionDefinition? GetOption(string typeKey, string slot) => null;
        public LocalWeiyangOddOptionResources GetOptionResources() => throw new NotSupportedException();
        public LocalWeiyangOddFloorPool? GetFloorPool(int floor) => null;
        public LocalWeiyangOddCompoundResources GetCompoundResources() => CompoundData;
        public LocalWeiyangOddSealResources GetSealResources() => throw new NotSupportedException();
        public LocalWeiyangOddDisjointResources GetDisjointResources() => throw new NotSupportedException();

        // ILocalWeiyangRuntimeCatalog
        public LocalWeiyangStaticProjection GetStaticProjection(uint dungeonId, byte maze)
        {
            var room = new LocalDungeonRoom(0, 0, 1001, [new LocalDungeonMonster(99001, 100, 3)], Gates: 0);
            return new(HashA, new LocalDungeonDefinition(dungeonId, 100, maze, 0, 0, room)
            {
                Rooms = [room],
                BasisLevel = 100,
                Difficulty = 1,
                EntryFatigueCost = 4,
                RoomFatigueCost = 0,
                DisableClearReward = true,
                ResourceHash = HashA
            });
        }
        public bool IsKnownMonster(uint monsterId) => monsterId == 99001;
    }

    // -------------------------------------------------------------------------
    // Case 10: 110CN 未央结算闭环 (C69/C70/N261)、N31 去重、Buff 145 禁药、组队赏金广播与资金守恒
    // -------------------------------------------------------------------------

    private static async Task SettlementClosureBuff145PartyFundingAndSharedCombatWorkEndToEnd()
    {
        // 1) C39 杀未央 Boss 不抢发 N31；C117 确认后发唯一 N115+N31；C46 -> N34/N37/N35/N36；
        //    C69 -> ACK69([1])；C70 -> ACK70(17B) + N261([5])；C72(1,2) -> ACK72 + N23 + N24 + N13。
        {
            var compass = MakeCompass(slot: 3, native10: 12);
            await using var h = await SessionHarness.CreateAsync(
                phase: LocalEntryPhase.Selected,
                channel: new LocalChannelState(LocalChannelKind.SpecialLobby, true, new LocalTownPoint(126, 2, 600, 300, 5))
                {
                    SpecialChannelId = 69,
                    RelaxedClient110Admission = true
                },
                items: [compass],
                client110Bridge: true,
                channelId: 69);

            var acc = h.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var run = MakeWeiyangRun(acc, compass, common: 1, followers: 0, loading: false, cleared: false);
            var entrance = h.Session.Snapshot.Get<LocalChannelState>()!.Position;
            run = run with { WeiyangEntry = run.WeiyangEntry! with { ChannelEntrance = entrance } };
            await h.PublishAsync(run, LocalDungeonSettlementState.Empty);

            var routes = new RouteRegistry(LocalWeiyangModule.Routes(Client110DungeonModule.CommandRoutes()));

            // C39 击杀未央 Boss：提交 DungeonClearCommitted，但不得在 C39 抢发 N31
            h.Executor.OnCommand = (cmd, ctx) =>
            {
                var curAcc = ctx.Snapshot.Get<LocalAccountSnapshot>()!;
                var curRun = ctx.Snapshot.Get<LocalDungeonState>()!;
                var curAssets = ctx.Snapshot.Get<LocalAssetsSnapshot>()!;
                if (cmd is LocalDungeonDeathCommand)
                {
                    var clearedRun = curRun with { DungeonCleared = true, ClearElapsedMilliseconds = 45000 };
                    return new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Accepted, curAcc, curAssets, clearedRun,
                        Actor: 402, Apply: true) { DungeonClearCommitted = true };
                }
                if (cmd is LocalDungeonBossConfirmationCommand boss)
                {
                    var entered = new LocalDungeonSettlementState(curAcc.OwnerGuid, curAcc.Epoch, curAcc.Selected!.Id, curRun.RunId, boss.Actor);
                    return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Entered, curAcc, curRun, entered, curAssets, Apply: true)
                    {
                        ConfirmationActor = boss.Actor
                    };
                }
                if (cmd is LocalDungeonPlayResultCommand play)
                {
                    var finished = new LocalDungeonSettlementState(curAcc.OwnerGuid, curAcc.Epoch, curAcc.Selected!.Id, curRun.RunId, 402, ResultSent: true);
                    return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.WeiyangCompleted, curAcc, curRun, finished, curAssets, Apply: true)
                    {
                        NoResultRankPoint = play.RankPoint
                    };
                }
                if (cmd is LocalDungeonCardScrollCommand scroll)
                {
                    Check.True(scroll.Client110Bridge, "Client110 C69 must set Client110Bridge=true");
                    return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Scroll, curAcc, curRun,
                        ctx.Snapshot.Get<LocalDungeonSettlementState>(), curAssets);
                }
                if (cmd is LocalDungeonCardLayoutCommand layout)
                {
                    Check.True(layout.Client110Bridge, "Client110 C70 must set Client110Bridge=true");
                    return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Layout, curAcc, curRun,
                        ctx.Snapshot.Get<LocalDungeonSettlementState>(), curAssets)
                    {
                        Rechallenge = LocalDungeonRechallengeStatus.EntryCostUnavailable
                    };
                }
                if (cmd is LocalDungeonSettlementExitCommand exit)
                {
                    var prior = LocalWeiyangEntryScene.ReservedExit(ctx.Snapshot);
                    if (prior is not null)
                        return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ExitReplay, curAcc, curRun, prior, curAssets)
                        {
                            Return = new LocalRevivalOutcome(LocalRevivalStatus.Returned, curAcc, curAssets, curRun)
                        };
                    var exitState = ctx.Snapshot.Get<LocalDungeonSettlementState>()! with {
                        ExitOption = exit.Option, WeiyangExit = true, WeiyangReservedReturn = exit.WeiyangReservedReturn };
                    var ret = new LocalRevivalOutcome(LocalRevivalStatus.Returned, curAcc, curAssets, LocalDungeonState.Empty, Apply: true);
                    return new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Exited, curAcc, LocalDungeonState.Empty, exitState, curAssets, Apply: true)
                    {
                        Return = ret
                    };
                }
                if (cmd is LocalWeiyangPrepareSelectorCommand selector)
                {
                    var exitState = ctx.Snapshot.Get<LocalDungeonSettlementState>()!;
                    Check.Equal(exitState.RunId, selector.ExitedRun);
                    return new LocalWeiyangSelectorOutcome(true,
                        exitState.WeiyangSelectorPrepared ? null : exitState with { WeiyangSelectorPrepared = true });
                }
                if (cmd is LocalWeiyangDungeonCommand { Operation: 2, CompassSlot: 3 })
                {
                    var next = MakeWeiyangRun(curAcc, compass, common: 21, followers: 2, loading: true);
                    next = next with { WeiyangEntry = next.WeiyangEntry! with { ChannelEntrance = entrance } };
                    return new LocalWeiyangDungeonOutcome(LocalWeiyangDungeonStatus.Admitted, curAcc,
                        curAssets with { Items = curAssets.Items.Remove(compass) }, next, compass, Apply: true)
                    {
                        ActorSpace = new LocalDungeonActorSpace(ctx.SessionId),
                        SelectorPrepared = LocalWeiyangEntryScene.ReservedExit(ctx.Snapshot)?.WeiyangSelectorPrepared == true
                    };
                }
                if (cmd is LocalDungeonSelectionReturnCommand)
                    return new LocalRevivalOutcome(LocalRevivalStatus.Returned, curAcc, curAssets, curRun, Apply: true)
                        { CancelledSelector = true };
                if (cmd is LocalDungeonSpecialRewardCountCommand)
                {
                    throw new NotSupportedException("Synthetic harness skips special reward count projection");
                }
                throw new InvalidOperationException("Unexpected command: " + cmd.GetType().Name);
            };

            byte[] c39Body = new byte[74];
            BinaryPrimitives.WriteUInt32LittleEndian(c39Body, 402);
            BinaryPrimitives.WriteUInt16LittleEndian(c39Body.AsSpan(4), acc.Selected!.Id);
            await h.DispatchAsync(routes, 39, c39Body, seq: 100);
            Check.True(h.Sent.All(p => p.Opcode != 31), "Weiyang C39 clear must NOT pre-emit N31 before C117");

            // C117 -> 唯一一次 N115 + N31
            h.Sent.Clear();
            byte[] c117Body = new byte[39];
            BinaryPrimitives.WriteUInt16LittleEndian(c117Body, acc.Selected.Id);
            BinaryPrimitives.WriteUInt16LittleEndian(c117Body.AsSpan(2), 402);
            await h.DispatchAsync(routes, 117, c117Body, seq: 101);
            Check.Equal(1, h.Sent.Count(p => p.Class == 0 && p.Opcode == 115));
            Check.Equal(1, h.Sent.Count(p => p.Class == 0 && p.Opcode == 31));

            // C46 -> N34 + N37 + 277B N35 + 11B N36 (无多余 N31)
            h.Sent.Clear();
            byte[] c46Body = new byte[42];
            c46Body[10] = 90;
            await h.DispatchAsync(routes, 46, c46Body, seq: 102);
            Check.Equal(1, h.Sent.Count(p => p.Class == 0 && p.Opcode == 34));
            Check.Equal(1, h.Sent.Count(p => p.Class == 0 && p.Opcode == 35 && p.Body.Length == Client110DungeonPackets.SettlementBaseBytes));
            Check.True(h.Sent.All(p => p.Opcode != 31), "Weiyang C46 settlement must not emit extra N31");

            // C69 -> ACK69([1])
            h.Sent.Clear();
            await h.DispatchAsync(routes, 69, [], seq: 103);
            Check.Bytes([1], h.Sent.Single(p => p.Class == 1 && p.Opcode == 69).Body);

            // C70 -> ACK70(17B) + N261([5])
            h.Sent.Clear();
            await h.DispatchAsync(routes, 70, [], seq: 104);
            Check.Equal(17, h.Sent.Single(p => p.Class == 1 && p.Opcode == 70).Body.Length);
            Check.Bytes([5], h.Sent.Single(p => p.Class == 0 && p.Opcode == 261).Body);

            // The same option 1 selects another dungeon unless this run previewed a new compass.
            var cleared = h.Session.Snapshot.Get<LocalDungeonState>()!;
            var settlement = h.Session.Snapshot.Get<LocalDungeonSettlementState>()!;
            foreach (var previewRun in new[] { Guid.NewGuid(), cleared.RunId })
            {
                await h.PublishAsync(cleared, settlement, new LocalWeiyangCompassPreview(previewRun));
                h.Sent.Clear();
                await h.DispatchAsync(routes, 72, [1, 1, 1], seq: 105);
                bool reserved = previewRun == cleared.RunId;
                Check.Bytes([1, 1, 1], h.Sent.Single(p => p.Class == 1 && p.Opcode == 72).Body);
                Check.True(h.Sent.Take(3).Select(p => (p.Class, p.Opcode)).SequenceEqual(
                    new (byte, ushort)[] { (1, 72), (0, 23), (0, 24) }));
                Check.Equal(126u, BinaryPrimitives.ReadUInt32LittleEndian(h.Sent[2].Body));
                Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(h.Sent[2].Body.AsSpan(4)));
                Check.True(h.Sent.All(p => p.Opcode is not (27 or 1782)));
                Check.Equal(reserved, LocalWeiyangEntryScene.ReservedExit(h.Session.Snapshot) is not null);
                if (reserved)
                {
                    var pending = h.Session.Snapshot.Get<LocalDungeonSettlementState>()!;
                    h.Sent.Clear();
                    await h.DispatchAsync(routes, 72, [1, 1, 1], seq: 106);
                    Check.Equal((ushort)72, h.Sent.Single().Opcode);
                    Check.Bytes([1, 1, 1], h.Sent.Single().Body);

                    // ESC from the result window before the native selector request must still exit.
                    h.Sent.Clear();
                    await h.DispatchAsync(routes, 42, [], seq: 107);
                    Check.True(h.Sent.Select(p => p.Opcode).Take(2).SequenceEqual(new ushort[] { 23, 24 }));
                    Check.True(LocalWeiyangEntryScene.ReservedExit(h.Session.Snapshot) is null);

                    await h.PublishAsync(pending);
                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        h.Sent.Clear();
                        await h.DispatchAsync(routes, 15, [0, 0, 0, 0], seq: (ushort)(108 + attempt));
                        Check.Bytes([1], h.Sent[0].Body);
                        Check.Equal((ushort)15, h.Sent[0].Opcode);
                        Check.Equal(attempt == 0 ? 2 : 1, h.Sent.Count);
                        if (attempt == 0)
                        {
                            Check.Equal((ushort)27, h.Sent[1].Opcode);
                            Check.Bytes(new byte[44], h.Sent[1].Body);
                        }
                    }
                    h.Sent.Clear();
                    await h.DispatchAsync(routes, 1782, BuildDungeonBody(op: 2, slot: 3), seq: 110);
                    Check.True(h.Sent.All(p => p.Opcode is not (23 or 24 or 27)));
                    Check.True(h.Sent.Take(3).Select(p => p.Opcode).SequenceEqual(new ushort[] { 14, 1782, 1926 }));
                    Check.True(h.Sent.Where(p => p.Opcode is 28 or 29).Select(p => p.Opcode).SequenceEqual(new ushort[] { 28, 29 }));
                    Check.True(h.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading });
                }
            }
            // Manual return remains available even when a compass has been previewed.
            await h.PublishAsync(cleared, settlement);
            h.Sent.Clear();
            await h.DispatchAsync(routes, 72, [1, 2, 1], seq: 105);
            Check.Bytes([1, 1, 2], h.Sent.Single(p => p.Class == 1 && p.Opcode == 72).Body);
            var n23 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 23).Body;
            Check.Equal(126u, BinaryPrimitives.ReadUInt32LittleEndian(n23.AsSpan(2, 4)));
            Check.Equal((byte)2, n23[6]);
        }

        // 2) Buff 145 (UsableStackable) -> 进图下发 N1584(0)，且 LocalPotionRules.Plan 拒绝副本内喝药
        {
            var blockedCompass = MakeCompass(slot: 3, native10: 12) with
            {
                Attributes = new LocalItemAttributes(0, 0)
                {
                    WeiyangCompass = new LocalWeiyangCompassState(145, 2, 0, 0, 0, 0, 0, 0, NormalMonsterCount: 21, Native10: 12)
                }
            };
            await using var h = await SessionHarness.CreateAsync(
                phase: LocalEntryPhase.TownReady,
                channel: new LocalChannelState(LocalChannelKind.Town, true),
                items: [blockedCompass],
                client110Bridge: true);

            var acc = h.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var run = MakeWeiyangRun(acc, blockedCompass, common: 21, followers: 2, loading: true);
            await Client110DungeonModule.SendWeiyangEntryAsync(
                new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted, acc, run, Apply: true) { Assets = h.Session.Snapshot.Get<LocalAssetsSnapshot>() },
                new LocalWeiyangDungeonInfo([145, 2, 0, 0, 0, 0, 0, 0], 21, 2, 1, 12),
                h.Context,
                sequence: 110,
                CancellationToken.None,
                recipientSlot: 2);

            var n1584 = h.Sent.Single(p => p.Class == 0 && p.Opcode == Client110DungeonPackets.ConsumableUseLimitNoticeOpcode);
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n1584.Body));
            var n29 = h.Sent.Single(p => p.Class == 0 && p.Opcode == 29);
            Check.Equal((byte)2, n29.Body[^1]); // 组队进图 N29 尾字节为队员 slot=2

            // 验证 LocalPotionRules.Plan 拦截 Buff 145 副本喝药
            var readyRun = run with { Phase = LocalDungeonPhase.Ready, InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)0)) };
            var potionTpl = new LocalItemTemplate(99001u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashA);
            var potionAsset = new LocalItemAsset(Guid.NewGuid(), potionTpl, 5, 0, 65, new(0, 0), ImmutableArray.Create(new byte[119]), []);
            var potionAssets = h.Session.Snapshot.Get<LocalAssetsSnapshot>()! with { Items = [blockedCompass, potionAsset] };
            var potionDef = new LocalPotionDefinition(99001u, HashA, 1, 255, ushort.MaxValue, new LocalPotionRecovery(false, 100m, 0), null, 1000, null)
            {
                Dungeons = []
            };
            Check.Throws<InvalidDataException>(() =>
                LocalPotionRules.Plan(acc, potionAssets, new LocalPotionUseCommand(1, 65, 0, 1, 99001u), potionDef, 1_700_000_000_000L, readyRun));
        }

        // 3) 组队赏金 C1891 -> N2051 按真实队员槽位向全队广播、金币不足拒绝、入场资金守恒校验
        {
            await using var partyWorld = new LocalPartyWorld(16);
            var compass = MakeCompass(slot: 3, native10: 0);
            await using var leaderH = await SessionHarness.CreateAsync(
                phase: LocalEntryPhase.Selected,
                channel: new LocalChannelState(LocalChannelKind.SpecialLobby, true, new LocalTownPoint(126, 2, 600, 300, 5))
                {
                    SpecialChannelId = 69,
                    SelectionGeneration = 1,
                    RelaxedClient110Admission = true
                },
                items: [compass],
                client110Bridge: true,
                channelId: 69);
            await using var memberH = await SessionHarness.CreateAsync(
                phase: LocalEntryPhase.Selected,
                channel: new LocalChannelState(LocalChannelKind.SpecialLobby, true, new LocalTownPoint(126, 2, 600, 300, 5))
                {
                    SpecialChannelId = 69,
                    SelectionGeneration = 1,
                    RelaxedClient110Admission = true
                },
                items: [],
                client110Bridge: true,
                channelId: 69);

            // 让 member 拥有独立账号和角色 ID=2 以及 100,000 金币
            var mAcc = memberH.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var mChar = mAcc.Selected! with { Id = 2, Name = "队员2" };
            var mAcc2 = mAcc with { Account = "cloud:2", Selected = mChar, Characters = [mChar] };
            var mAssets2 = memberH.Session.Snapshot.Get<LocalAssetsSnapshot>()! with { CharacterId = 2, Gold = 100_000 };
            await memberH.PublishAsync(mAcc2, mAssets2);

            var leaderId = LocalPartyModule.CaptureScope(leaderH.Session, 69, ready: false)!;
            var memberId = LocalPartyModule.CaptureScope(memberH.Session, 69, ready: false)!;
            Check.True((await partyWorld.SetAsync(leaderId, new(0, 0, [], 4, 0, 0, 0, 0, 0))).Accepted);
            Check.True((await partyWorld.InviteAsync(leaderId, memberId, 1)).Accepted);
            Check.True((await partyWorld.AnswerAsync(memberId, leaderId.Character, true)).Accepted);
            var roster = partyWorld.For(memberId)!;
            byte memberSlot = roster.Members.Single(m => m.Identity.Session.Id == memberH.Session.Id).Slot;
            Check.True(memberSlot is >= 1 and <= 3, "Joined member must occupy non-zero party slot");

            var routes = new RouteRegistry(LocalWeiyangModule.Routes([], includeClient110Funding: true, parties: partyWorld));
            var leaderFrames = new List<WirePacket>();
            var leaderCtx = leaderH.Context with
            {
                SendAsync = (bytes, _) => { leaderFrames.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; }
            };
            var memberCtx = memberH.Context with
            {
                OnlinePeers = () => [leaderCtx, memberH.Context]
            };

            // 队员出资超过持有金币 (200,000 > 100,000) -> 拒绝 + N488
            byte[] overFund = new byte[17];
            BinaryPrimitives.WriteInt32LittleEndian(overFund.AsSpan(13, 4), 200_000);
            Check.True(routes.TryGet(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1891), out var fundHandler));
            var overResult = await fundHandler!.HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1891, 120, false, overFund, overFund),
                memberCtx, CancellationToken.None);
            Check.Equal("LocalWeiyangRejected", overResult.Outcome);
            Check.True(partyWorld.SnapshotWeiyangFunding(roster.Generation).Count == 0);

            // 队员出资 50,000 -> 自己收到 N2051(memberSlot, 50000) + ACK1891，队长也收到 N2051(memberSlot, 50000)
            memberH.Sent.Clear();
            leaderFrames.Clear();
            byte[] validFund = new byte[17];
            BinaryPrimitives.WriteInt32LittleEndian(validFund.AsSpan(13, 4), 50_000);
            var okResult = await fundHandler.HandleAsync(
                new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1891, 121, false, validFund, validFund),
                memberCtx, CancellationToken.None);
            Check.Equal("LocalWeiyangCompassFunding", okResult.Outcome);
            Check.Equal(50_000, partyWorld.SnapshotWeiyangFunding(roster.Generation)[memberH.Session.Id]);

            var selfN2051 = memberH.Sent.Single(p => p.Class == 0 && p.Opcode == 2051);
            Check.Equal((ushort)memberSlot, BinaryPrimitives.ReadUInt16LittleEndian(selfN2051.Body.AsSpan(0, 2)));
            Check.Equal(50_000, BinaryPrimitives.ReadInt32LittleEndian(selfN2051.Body.AsSpan(4, 4)));

            var leaderN2051 = leaderFrames.Single(p => p.Class == 0 && p.Opcode == 2051);
            Check.Equal((ushort)memberSlot, BinaryPrimitives.ReadUInt16LittleEndian(leaderN2051.Body.AsSpan(0, 2)));
            Check.Equal(50_000, BinaryPrimitives.ReadInt32LittleEndian(leaderN2051.Body.AsSpan(4, 4)));

            // 队员离队后自动清除赏金登记
            Check.True((await partyWorld.LeaveAsync(memberId)).Accepted);
            Check.Equal(0, partyWorld.SnapshotWeiyangFunding(roster.Generation).Count);
        }
    }

    // -------------------------------------------------------------------------
    // Case 11: 110CN 未央 4/5 任务 8720 (400000186 / 400000708) 过场销毁 & 雷云秒杀结算
    // -------------------------------------------------------------------------

    private static Task WeiyangStory8720BacktickMeBindingAndThunderCloudKillSettle()
    {
        const ushort actor = 402;
        const ushort playerId = 49;
        var rule = new LocalDungeonCinematicDestroyRule(0, 400000065u, null, HashA);
        var qiongqi = new LocalDungeonMonster(407000676u, 95, 3, true);
        var layer = new LocalDungeonRoom(6, 1, 400000708u, [qiongqi], 0) { CinematicDestroys = [rule] };
        var boss = new LocalDungeonRoom(6, 1, 400000709u, [], 0) { CinematicLayer = layer };

        LocalDungeonDefinition MakeDef(bool relaxed110) => new(400000186u, 95, 0, 6, 1, boss)
        {
            Difficulty = 1,
            Rooms = [boss],
            QuestConnections = ImmutableHashSet.Create((ushort)8720),
            ResourceHash = HashA,
            Client110RelaxedStory = relaxed110
        };

        var def100 = MakeDef(relaxed110: false);
        var def110 = MakeDef(relaxed110: true);

        byte[] BuildC39(ushort owner, byte rows, byte reason, ushort rowActor = 0, ulong dmg = 0, ushort hits = 0)
        {
            byte[] b = new byte[74 + 14 * rows];
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0, 4), actor);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4, 2), owner);
            b[30] = rows;
            if (rows > 0)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(31, 2), 0x0111);
                BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(33, 2), rowActor);
                BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(35, 8), dmg);
                BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(43, 2), hits);
            }
            b[68 + 14 * rows] = reason;
            return b;
        }

        // 1) 雷云直接秒杀穷奇：owner=player, 1 条伤害行, reason=0 (88B)
        var thunderKill = new LocalDungeonDeathCommand(actor, playerId, BuildC39(playerId, 1, 0, playerId, 9999999, 3).ToImmutableArray());
        Check.True(!LocalDungeonCinematicDestroy.Matches(thunderKill, def100, layer, 0, playerId),
            "100-cap strict mode must keep rejecting reason=0 player kill on Weiyang story Qiongqi");
        Check.True(LocalDungeonCinematicDestroy.Matches(thunderKill, def110, layer, 0, playerId),
            "110CN mode must accept player Thunder Cloud kill (reason=0) on Weiyang story Qiongqi");

        // 2) 无归属剧情销毁 / 脱手秒杀：owner=0xFFFF, 0 条伤害行, reason=7 (正常过场) & reason=0
        var movieDestroy7 = new LocalDungeonDeathCommand(actor, ushort.MaxValue, BuildC39(ushort.MaxValue, 0, 7).ToImmutableArray());
        var movieDestroy0 = new LocalDungeonDeathCommand(actor, ushort.MaxValue, BuildC39(ushort.MaxValue, 0, 0).ToImmutableArray());
        Check.True(LocalDungeonCinematicDestroy.Matches(movieDestroy7, def100, layer, 0, playerId));
        Check.True(LocalDungeonCinematicDestroy.Matches(movieDestroy7, def110, layer, 0, playerId));
        Check.True(!LocalDungeonCinematicDestroy.Matches(movieDestroy0, def100, layer, 0, playerId));
        Check.True(LocalDungeonCinematicDestroy.Matches(movieDestroy0, def110, layer, 0, playerId));

        // 3) Prepare + ValidateCommitted 收据闭环（带 Client110WeiyangKill=true 标记）
        var q8720 = new LocalQuestDefinition(8720, LocalQuestKind.ClearMap, -1, [400000708], HashA, 100, 255, -1, -1, -1,
            "side", 0, [[8719]], [], [], [], [], [], [], [], null)
        {
            Client110Verified = true,
            DestinationDungeons = [400000186]
        };
        var questCatalog = new LocalGameplayRulesTests.QuestCatalog(q8720);
        var ownerGuid = Guid.NewGuid();
        var ch = new LocalCharacter(playerId, 0, "不锈钢", 0, 110, 0, 0, new(ImmutableDictionary<string, long>.Empty), 125, 1, 500, 230, 5, 0, HashA)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 10000, Mp = 10000, Fatigue = 156 },
                Quests = LocalQuestState.Empty with
                {
                    Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(8719, 1),
                    Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(8720, new(HashA, [1], []))
                }
            }
        };
        var acc = new LocalAccountSnapshot("local", ownerGuid, 1, LocalEntryPhase.TownReady, [ch], ch);
        var assets = new LocalAssetsSnapshot(ownerGuid, 1, playerId, 0, []);
        var run = new LocalDungeonState(ownerGuid, 1, playerId, LocalDungeonPhase.Ready, 246, [400000186u], def110)
        {
            RunId = Guid.NewGuid(),
            Room = boss,
            InCinematicLayer = true,
            InitializedRooms = [(6, 1)],
            InitializedLayers = [(6, 1)]
        };
        ushort layerActor = LocalDungeonNavigation.ActorBase(run with { Room = layer });
        byte[] rawKill = BuildC39(playerId, 1, 0, playerId, 9999999, 3);
        BinaryPrimitives.WriteUInt32LittleEndian(rawKill.AsSpan(0, 4), layerActor);
        var thunderKillAtActor = new LocalDungeonDeathCommand(layerActor, playerId, rawKill.ToImmutableArray());

        var proof = LocalDungeonCinematicDestroy.Prepare(acc, assets, run, layer, layerActor, thunderKillAtActor, questCatalog);
        Check.True(proof.Client110WeiyangKill, "110CN Thunder Cloud kill proof must record Client110WeiyangKill=true");
        Check.Equal((ushort)8720, proof.QuestId);
        var serialized = LocalDungeonCombatRules.Input(acc, run, layer, layerActor, layer.Monsters[0],
            thunderKillAtActor, "", 0, scriptTerminal: proof, unattributedDeath: true);
        var committed = System.Text.Json.JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(serialized)!;
        Check.Equal(LocalDungeonCinematicDestroy.Version, committed.Version);
        Check.True(LocalDungeonCombatRules.SupportedDeathSource(committed));
        Check.True(!LocalDungeonCombatRules.SupportedDeathSource(committed with { Version = LocalDungeonCombatRules.UnattributedVersion }));
        var receiptInput = new LocalDungeonDeathReceiptInput(
            LocalDungeonCombatRules.Source, LocalDungeonCinematicDestroy.Version, "local", ownerGuid, 1,
            playerId, run.RunId, 400000186u, 0, 6, 1, 400000708u, [400000708u],
            layerActor, 407000676u, 95, 3, true, HashA, 0m, 100, "", 0u, 1, 39,
            Convert.ToBase64String(thunderKillAtActor.CompleteBody.AsSpan()))
        {
            ScriptTerminal = proof
        };
        var receiptResult = new LocalDungeonDeathReceiptResult(layerActor, 0, true, true, [400000708u], 0, []);
        var receipt = new LocalRewardReceipt("k", "{}", "{}", 1);
        LocalDungeonCinematicDestroy.ValidateCommitted(receiptInput, receiptResult, receipt, _ => throw new InvalidOperationException());

        // 4) 110CN 真实 Script.pvf 绑定回归（验证 `ME` 语法让 400000708 的 movie400000065 与 400000714 逃跑房全部成功绑定）
        string pvfPath = Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
        string profilePath = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
            ?? @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            using var provider = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var realQuests = new LocalQuestCatalog(provider);
            realQuests.Prepare();
            var realDungeons = new LocalDungeonCatalog(provider, realQuests);
            var realQ8720 = realQuests.Get(8720)!;
            var realCh = ch with
            {
                Gameplay = ch.Gameplay with
                {
                    Quests = LocalQuestState.Empty with
                    {
                        Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(8719, 1),
                        Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(8720, new(realQ8720.Hash, [1], []))
                    }
                }
            };
            var realDef = realDungeons.GetForCharacter(246, 400000186u, realCh, 8720, [8720], 1)!;
            var realBoss = realDef.Rooms.Single(r => r.X == 6 && r.Y == 1);
            Check.Equal(1, realBoss.CinematicLayer!.CinematicDestroys.Length);
            Check.True(realBoss.CinematicLayer.CinematicDestroys[0] is { Index: 0, Movie: 400000065u, TriggerIndex: null });
            var realFleeing = realDef.Rooms.Single(r => r.MapId == 400000714u);
            Check.Equal(12, realFleeing.CinematicDestroys.Length);
        }

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 12: Party Weiyang peer N2 Mode0+PeerMode1 before N27, shared death receipt recovery, and 0-fatigue admission
    // -------------------------------------------------------------------------

    private static async Task PartyWeiyangPeerMode1BeforeN27SharedDeathReceiptRecoveryAndZeroFatigue()
    {
        var compass = MakeCompass(slot: 3, native10: 12);
        var wornWeapon = MakeWornWeapon(slot: 12);

        // 1) Party Weiyang admission must project peer N2 Mode0 + Client110PeerMode1 BEFORE N27 (and never own PeerMode1 before N27).
        await using var leader = await SessionHarness.CreateAsync(
            phase: LocalEntryPhase.TownReady,
            channel: new LocalChannelState(LocalChannelKind.SpecialLobby, true, new(126, 2, 500, 330, 5))
            {
                SpecialChannelId = 69,
                RelaxedClient110Admission = true
            },
            items: [compass],
            worn: [wornWeapon],
            client110Bridge: true,
            channelId: 69);
        await using var follower = await SessionHarness.CreateAsync(
            phase: LocalEntryPhase.TownReady,
            channel: new LocalChannelState(LocalChannelKind.SpecialLobby, true, new(126, 2, 500, 330, 5))
            {
                SpecialChannelId = 69,
                RelaxedClient110Admission = true
            },
            items: [],
            worn: [wornWeapon],
            client110Bridge: true,
            channelId: 69);

        var leaderAcc = leader.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var followerAcc = follower.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var leaderChar = leaderAcc.Selected!;
        var followerChar = followerAcc.Selected! with { Id = 2, Name = "WeiyangPeer" };
        var followerAcc2 = followerAcc with { Selected = followerChar, Characters = [followerChar] };
        await follower.PublishAsync(followerAcc2);

        var leaderId = new LocalPartyIdentity(leader.Session, leaderAcc.Account, leaderAcc.OwnerGuid, leaderAcc.Epoch, leaderChar.Id, 0, 69)
        {
            RaidChannel = 69
        };
        var followerId = new LocalPartyIdentity(follower.Session, followerAcc2.Account, followerAcc2.OwnerGuid, followerAcc2.Epoch, followerChar.Id, 0, 69)
        {
            RaidChannel = 69
        };
        var roster = new LocalPartyRoster(
            Id: 1,
            Generation: Guid.NewGuid(),
            Version: 1,
            Leader: leader.Session.Id,
            Settings: LocalPartyPreferences.Default,
            Members: [new(leaderId, 0), new(followerId, 1)]);

        var leaderAssets = leader.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var partyRun = MakeWeiyangRun(leaderAcc, compass, common: 5, followers: 1, loading: true) with
        {
            PartyMemberCount = 2,
            PartyCombatMembers = [leaderChar.Id, followerChar.Id],
            PartyCombatSlots = [0, 1]
        };
        var admittedOutcome = new LocalWeiyangDungeonOutcome(
            LocalWeiyangDungeonStatus.Admitted,
            leaderAcc,
            leaderAssets with { Items = leaderAssets.Items.Remove(compass) },
            partyRun,
            compass,
            Apply: true)
        {
            ActorSpace = new LocalDungeonActorSpace(leader.Session.Id)
        };
        byte[] enterBodyBytes = BuildDungeonBody(op: 2, slot: 3);
        var reqPacket = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 1782, 55, false, enterBodyBytes, enterBodyBytes);
        await LocalWeiyangModule.ProjectAdmissionAsync(reqPacket, admittedOutcome, leader.Context, ticketOwner: true, roster, default);

        int n27Index = leader.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 27);
        Check.True(n27Index > 0, "Party Weiyang admission must emit N27");
        var n2BeforeN27 = leader.Sent.Take(n27Index).Where(p => p.Class == 0 && p.Opcode == 2).ToList();
        Check.Equal(2, n2BeforeN27.Count);
        var expectedPeerView = LocalEntryModule.View(followerChar);
        var expectedPeerMode0 = LocalActorProjection.Client110Mode0(leader.Context, follower.Session.Snapshot, expectedPeerView);
        var expectedPeerMode1 = LocalActorProjection.Client110PeerMode1(leader.Context, follower.Session.Snapshot, follower.Session.Id, expectedPeerView);
        Check.Bytes(expectedPeerMode0, n2BeforeN27[0].Body);
        Check.Bytes(expectedPeerMode1, n2BeforeN27[1].Body);

        // 2) Shared party combat run must restore missing DeadActors bit on matching permanent death receipt,
        // while a solo run strictly keeps Rejected.
        var boss = new LocalDungeonMonster(7001, 100, 3, true);
        var room = new LocalDungeonRoom(0, 0, 400000187, [boss]);
        var def = new LocalDungeonDefinition(400000187, 100, 0, 1, 0, room)
        {
            BasisLevel = 100,
            Difficulty = 1,
            MaximumPartyMembers = 4,
            DisableExperience = true,
            DisableDrops = true,
            DisableClearReward = false,
            ResourceHash = HashA
        };
        const ushort actor = 402;
        var baseRun = new LocalDungeonState(leaderAcc.OwnerGuid, leaderAcc.Epoch, leaderChar.Id, LocalDungeonPhase.Ready, 1, [def.Id], def, 1)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            ActorFirst = actor,
            Visited = [(0, 0)],
            InitializedRooms = [(0, 0)],
            SharedPartyGeneration = roster.Generation,
            PartyMemberCount = 2,
            PartyCombatMembers = [leaderChar.Id, followerChar.Id],
            PartyCombatSlots = [0, 1]
        };
        Check.True(LocalOperationHopeAdmission.IsSharedCombatRun(baseRun), "Test fixture must satisfy IsSharedCombatRun");
        byte[] deathBody = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(deathBody.AsSpan(0, 4), actor);
        BinaryPrimitives.WriteUInt16LittleEndian(deathBody.AsSpan(4, 2), leaderChar.Id);
        var deathCmd = new LocalDungeonDeathCommand(actor, leaderChar.Id, ImmutableArray.Create(deathBody));
        var combatExp = new ZeroCombatExperienceCatalog();
        var questCatalog = new LocalGameplayRulesTests.QuestCatalog([]);
        var progressionCatalog = new LocalGameplayRulesTests.ProgressionCatalog();
        var leaderAccRev2 = leaderAcc with { Selected = leaderChar with { Revision = 2 }, Characters = [leaderChar with { Revision = 2 }] };
        string deathKey = LocalDungeonCombatRules.DeathKey(baseRun, room, actor);
        string deathInput = LocalDungeonCombatRules.Input(leaderAccRev2, baseRun, room, actor, boss, deathCmd, combatExp.Hash, 0, cleanupBossActor: 0);
        string deathResult = System.Text.Json.JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor, 0, true, true, [room.MapId], 1000, [0, 0, 0, 0]));
        var assetsWithReceipt = leaderAssets with
        {
            Revision = 2,
            Receipts = leaderAssets.Receipts.SetItem(deathKey, new LocalRewardReceipt(deathKey, deathInput, deathResult, Revision: 2))
        };
        var combatExecutor = new LocalDungeonCombatExecutor(
            new FixedReadAssetsStore(assetsWithReceipt), questCatalog, progressionCatalog, combatExp, new FoundationExecutor(), true);
        CommandContext MakeCombatCtx(LocalAccountSnapshot acc, LocalAssetsSnapshot assets, LocalDungeonState state) => new(
            leader.Session.Id,
            new SessionSnapshot(true, 1, null, new IModuleState[] { acc, assets, state }.ToImmutableDictionary(s => s.GetType())));

        var sharedEffect = await combatExecutor.ExecuteAsync(deathCmd, MakeCombatCtx(leaderAccRev2, assetsWithReceipt, baseRun), default);
        var sharedOutcome = (LocalDungeonCombatOutcome)sharedEffect.Outcome!;
        Check.True(sharedOutcome.Result == LocalDungeonCombatStatus.Replay, $"Expected Replay, got {sharedOutcome.Result} ({sharedOutcome.Reason})");
        Check.True(sharedOutcome.Apply, "Shared party receipt recovery must apply repaired DeadActors");
        Check.True(sharedOutcome.Run.DeadActors.Contains(actor), "Repaired run must contain recovered actor bit");

        var soloRun = baseRun with { SharedPartyGeneration = Guid.Empty, PartyMemberCount = 0, PartyCombatMembers = [], PartyCombatSlots = [] };
        string soloInput = LocalDungeonCombatRules.Input(leaderAccRev2, soloRun, room, actor, boss, deathCmd, combatExp.Hash, 0, cleanupBossActor: 0);
        var soloAssets = leaderAssets with
        {
            Revision = 2,
            Receipts = leaderAssets.Receipts.SetItem(deathKey, new LocalRewardReceipt(deathKey, soloInput, deathResult, Revision: 2))
        };
        var soloExecutor = new LocalDungeonCombatExecutor(
            new FixedReadAssetsStore(soloAssets), questCatalog, progressionCatalog, combatExp, new FoundationExecutor(), true);
        var soloEffect = await soloExecutor.ExecuteAsync(deathCmd, MakeCombatCtx(leaderAccRev2, soloAssets, soloRun), default);
        var soloOutcome = (LocalDungeonCombatOutcome)soloEffect.Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Rejected, soloOutcome.Result);

        // 3) Weiyang 0-fatigue admission succeeds without charging fatigue and RequireCommitted accepts both waived & legacy charged receipts.
        var now = new DateTimeOffset(2026, 12, 11, 1, 0, 0, TimeSpan.Zero);
        var boxCatalog = new SyntheticLifecycleCatalog();
        var zeroChar = leaderChar with
        {
            Level = 110,
            Town = 126,
            Area = 2,
            Gameplay = leaderChar.Gameplay with
            {
                Initialized = true,
                Progression = leaderChar.Gameplay.Progression with { Hp = 100, Mp = 100, Fatigue = 0, FatigueDay = LocalProgressionRules.DayKey(now) }
            }
        };
        var zeroAcc = leaderAcc with { Phase = LocalEntryPhase.Selected, Selected = zeroChar, Characters = [zeroChar] };
        var compassTpl = boxCatalog.Get(101u)!;
        var generatedCompass = LocalWeiyangCompassPlanner.Generate(boxCatalog, compassTpl.TemplateId, _ => 0);
        var entryCompass = new LocalItemAsset(
            Guid.NewGuid(), compassTpl, 1, LocalWeiyangAssetRules.CompassInventory, 0,
            new LocalItemAttributes(0, 0) { WeiyangCompass = generatedCompass.State },
            ImmutableArray.Create(new byte[119]), []);
        var zeroAssets = new LocalAssetsSnapshot(leaderAcc.OwnerGuid, leaderAcc.Epoch, zeroChar.Id, zeroChar.Revision, []) { Items = [entryCompass] };
        var entrance = new LocalTownPoint(126, 2, 500, 330, 5);
        var zeroPlan = LocalWeiyangEntryRules.Plan(
            zeroAcc, zeroAssets, 0, ImmutableArray.Create(BuildDungeonBody(op: 2, slot: 0)),
            boxCatalog, boxCatalog, boxCatalog, boxCatalog, Guid.NewGuid(), 777u, now, _ => 0, entrance, relaxedClient110Admission: true);
        Check.Equal((ushort)0, zeroPlan.Character.Gameplay.Progression.Fatigue);
        LocalWeiyangEntryRules.Validate(zeroAcc, zeroAssets, zeroPlan, boxCatalog, boxCatalog, boxCatalog, boxCatalog);
    }

    private sealed class ZeroCombatExperienceCatalog : ILocalDungeonExperienceCatalog
    {
        public string Hash => HashA;
        public uint Reward(LocalDungeonDefinition dungeon, LocalDungeonMonster monster, byte characterLevel) => 0;
        public uint Reward(uint dungeonId, uint monsterCode, uint characterLevel, decimal multiplier) => 0;
        public LocalProgressionState ApplyExperience(LocalProgressionState progression, byte level, uint experience) => progression;
    }

    private sealed class FixedReadAssetsStore(LocalAssetsSnapshot snapshot) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account, CancellationToken cancellationToken)
            => Task.FromResult(snapshot);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot after, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
