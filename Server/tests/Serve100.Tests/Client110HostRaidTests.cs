using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// Wave 6C-3 tests covering native 110CN raid protocol &amp; Host delivery bridge
/// (Siroco 67/68 and Ozma 76/78 solo guide &amp; multiplayer recruiting lobbies):
/// 1) Client110PacketCodec C2S zero-padding trimming for all raid C2S opcodes
///    (C650/652/654/656(+1B)/657/658/659/660/661/662(+1B)/825/883/1634);
/// 2) Protocol golden-byte assertions: C656/C662 +1B parsing, N577/N578/N743 Member (+1B, 70B->71B)
///    with N578 action 1/4 unchanged, N587 RewardList110 (+21B/card, 16B->37B),
///    N7(kind=10) Requested110 (19B ch67 / 22B ch76 vs legacy 13B/16B), and 9 unchanged stage packets;
/// 3) Solo guide raids (Siroco Guide 68 &amp; Ozma Guide 78) full lifecycle under Client110Bridge=true
///    (and Client110Bridge=false legacy guard): C656(+1B) -> C662(+1B) -> C658 admission with 188B N14 ticket debit
///    + 110CN N9 -> C15(44B N27) -> C16(1B ACK16 + Scene110 with 44B N27, 41B N28, 110CN N29,
///    188B N14(list=3) anti-naked, 11B N36, Ozma N2066) -> C37 -> 118B C45 -> 4B C40 -> C41(3B ACK41 + 191B N14 coin)
///    -> 70B C39(9B N38) -> 39B C117(N115 + 0B N31) -> C72(16B N23 + 19B N24) -> N587(+21B/card) -> 188B reward claim;
/// 4) Multiplayer recruiting lobbies (Siroco 67 &amp; Ozma 76) under Client110Bridge=true and false:
///    C656(+1B) -> N577(+1B) &amp; 110CN N2 -> C825 -> N743(+1B) -> C10(kind=10) -> 19B/22B N7(kind=10)
///    -> C11(kind=10) -> N578(+2B) -> C661 + C12(110CN sentinel) + C658 -> 110CN N9 (+13+2B, group=1)
///    -> waiting-area kick/leave -> 16B N23 + 19B N24 + 8B N578 Removed + 12B N9 Remove (group=1);
/// 5) Offline guide settlement replay isolation on Client110Bridge flag.
/// </summary>
public static class Client110HostRaidTests
{
    private static readonly string HashA = new('A', 64);
    private const uint WornWeaponTemplateId = 100200u;
    private const uint TicketTemplateId = 501u;

    private static readonly string[] StatKeys =
    [
        "hp_max", "mp_max", "strength", "vitality", "intelligence", "spirit",
        "fire_resistance", "water_resistance", "dark_resistance", "light_resistance",
        "inventory_limit", "hp_regen_speed", "mp_regen_speed", "move_speed",
        "attack_speed", "cast_speed", "hit_recovery", "jump_power", "weight"
    ];

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN PacketCodec trims all raid C2S zero padding (C650..C1634 including C656/C662 +1B)",
            CodecTrimsAllRaidC2SZeroPadding);
        yield return ("110CN Raid protocol golden bytes: C656/C662 +1B, N577/N578/N743 +1B/member, N587 +21B/card, N7 19B/22B",
            ProtocolGoldenBytesAndLegacy100Regression);
        yield return ("110CN Solo guide Siroco(68) and Ozma(78) full lifecycle with Scene110 anti-naked, 188B N14/N13, N587 +21B and 100-cap guard",
            SoloGuideRaidSiroco68AndOzma78UnderClient110Bridge);
        yield return ("110CN Multiplayer recruit lobby Siroco(67) and Ozma(76) search/apply/approve/subparty/kick and 100-cap guard",
            MultiplayerRecruitLobbySiroco67AndOzma76Client110AndLegacy100);
        yield return ("110CN Offline guide settlement replay respects Client110Bridge isolation and preserves +21B N587",
            GuideOfflineSettlementReplayRespectsClient110Flag);
        yield return ("110CN Ozma phase-1 board C2061 direct-move, C72 [2,2,0] retreat preview and 61B Variant-2 localized auto-C12",
            OzmaBoardDirectMoveC2061RetreatPreviewC72AndLocalizedAutoSubpartyC12);
    }

    public static async Task RunAsync()
    {
        foreach (var (_, test) in Cases())
            await test();
    }

    // -------------------------------------------------------------------------
    // Case 1: Client110PacketCodec raid C2S cipher zero-padding trimming
    // -------------------------------------------------------------------------

    private static Task CodecTrimsAllRaidC2SZeroPadding()
    {
        byte[] material = Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
            .Select(i => (byte)((i * 19 + 5) & 0xFF))
            .ToArray();
        using var crypto = new Client110PacketCrypto(material);

        WirePacket RoundTrip(ushort opcode, byte[] logical, ushort seq)
        {
            byte[] wire = Client110PacketCodec.EncodeGameC2S(1, opcode, seq, logical, crypto);
            var decoded = Client110PacketCodec.DecodeGameC2S(wire, crypto);
            Check.Equal(opcode, decoded.Opcode);
            Check.Equal(seq, decoded.Sequence);
            Check.Bytes(logical, decoded.Body);
            return decoded;
        }

        // C650 (1B), C652 (2B), C654 (9B), C657 (2B), C658 (0B), C659 (2B), C660 (4B), C661 (12B), C883 (4B), C1634 (12B)
        Check.Equal((byte)1, LocalRaidPackets.ReadEntryCost(RoundTrip(650, [1], 10).Body));

        var card = LocalRaidPackets.ReadSelectRewardCard(RoundTrip(652, [0, 2], 11).Body);
        Check.Equal((byte)0, card.CardKindRaw);
        Check.Equal((byte)2, card.SlotRaw);

        var sym = LocalRaidPackets.ReadSymbol(RoundTrip(654, new PacketWriter(9).U32(226).U32(500).U8(1).Bytes(), 12).Body);
        Check.Equal(226u, sym.KeyRaw);
        Check.Equal(500u, sym.ValueRaw);
        Check.Equal((byte)1, sym.ModeRaw);

        Check.Equal((ushort)102, LocalRaidPackets.ReadLeave(RoundTrip(657, new PacketWriter(2).U16(102).Bytes(), 13).Body));

        LocalRaidPackets.ReadStart(RoundTrip(658, [], 14).Body);

        var waiting = LocalRaidPackets.ReadWaiting(RoundTrip(659, [1, 6], 15).Body);
        Check.Equal((byte)1, waiting.ActionRaw);
        Check.Equal((byte)6, waiting.RaidType);

        Check.Equal(0x01430001u, LocalRaidPackets.ReadRejoin(RoundTrip(660, new PacketWriter(4).U32(0x01430001u).Bytes(), 16).Body));

        var mgr = LocalRaidPackets.ReadManager(RoundTrip(661, new PacketWriter(12).U32(0).U32(101).U32(1).Bytes(), 17).Body);
        Check.Equal(0u, mgr.ActionRaw);
        Check.Equal(101u, mgr.MemberUidRaw);
        Check.Equal(1u, mgr.ValueRaw);

        var target = LocalRaidRecruitPackets.ReadTargetInfo(RoundTrip(883, new PacketWriter(4).U8(1).U16(105).U8(67).Bytes(), 18).Body);
        Check.Equal((ushort)105, target.TargetUid);
        Check.Equal((byte)67, target.ChannelFlag);

        var preyTarget = LocalRaidPackets.ReadPreyTarget(RoundTrip(1634, new PacketWriter(12).U32(1).U32(2).U32(3).Bytes(), 19).Body);
        Check.Equal(1u, preyTarget.ActionRaw);
        Check.Equal(2u, preyTarget.PartySlotRaw);
        Check.Equal(3u, preyTarget.AreaKeyRaw);

        // C656 (+1B trailing U8 over 100-cap): test across multiple title lengths spanning 16B block boundaries.
        foreach (string titleText in new[] { "A", "SIROCO110", "OZMA-GUIDE-TEAM-01" })
        {
            byte[] title = System.Text.Encoding.ASCII.GetBytes(titleText);
            byte[] c656 = BuildRaidCreate110Body(raidType: 6, title, singleRaw: 1, hardRaw: 0, singleSubtypeRaw: 0, roles: 7, extra110: 0x05);
            Check.Equal(1 + 4 + title.Length + 5, c656.Length);
            var decoded656 = RoundTrip(656, c656, 20);
            var parsed656 = LocalRaidPackets.ReadCreate110(decoded656.Body);
            Check.Equal((byte)6, parsed656.RaidType);
            Check.Bytes(title, parsed656.TitleBytes);
            Check.Equal((byte)1, parsed656.SingleRaw);
            Check.Equal((byte)7, parsed656.RecruitRolesRaw);
            Check.Throws<ProtocolException>(() => LocalRaidPackets.ReadCreate(decoded656.Body));
        }

        // C662 (+1B trailing U8 over 100-cap)
        foreach (string titleText in new[] { "R", "RENAMED-110CN-RAID" })
        {
            byte[] title = System.Text.Encoding.ASCII.GetBytes(titleText);
            byte[] c662 = BuildRaidModify110Body(raidType: 7, title, optionRaw: 3, extra110: 0x09);
            Check.Equal(1 + 4 + title.Length + 2, c662.Length);
            var decoded662 = RoundTrip(662, c662, 21);
            var parsed662 = LocalRaidPackets.ReadModify110(decoded662.Body);
            Check.Equal((byte)7, parsed662.RaidType);
            Check.Bytes(title, parsed662.TitleBytes);
            Check.Equal((byte)3, parsed662.OptionRaw);
            Check.Throws<ProtocolException>(() => LocalRaidPackets.ReadModify(decoded662.Body));
        }

        // C825 (kind=1 => 1B; kind=0 => 13B + DSTR(title))
        var searchKind1 = LocalRaidPackets.ReadSearch(RoundTrip(825, [1], 22).Body);
        Check.Equal((byte)1, searchKind1.Kind);

        byte[] searchTitle = "SIROCO"u8.ToArray();
        byte[] c825Kind0 = BuildRaidSearchBody(searchTitle, roles: 7);
        var searchKind0 = LocalRaidPackets.ReadSearch(RoundTrip(825, c825Kind0, 23).Body);
        Check.Equal((byte)0, searchKind0.Kind);
        Check.Bytes(searchTitle, searchKind0.Title);
        Check.Equal((byte)7, searchKind0.Roles);

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 2: Protocol golden bytes & 100-cap zero regression
    // -------------------------------------------------------------------------

    private static Task ProtocolGoldenBytesAndLegacy100Regression()
    {
        // 1) C656 / C662 +1B compatibility (accepts 110CN +1B and legacy 0B tail, rejects +2B)
        byte[] title = "RAID110"u8.ToArray();
        byte[] create100 = new PacketWriter().U8(6).Block(title).U8(1).U8(0).U8(0).U8(7).Bytes();
        byte[] create110 = BuildRaidCreate110Body(6, title, 1, 0, 0, 7, extra110: 0x7F);
        byte[] createTooLong = [.. create110, 0x00];
        var parsedCreate100 = LocalRaidPackets.ReadCreate110(create100);
        var parsedCreate110 = LocalRaidPackets.ReadCreate110(create110);
        Check.Equal(parsedCreate100.RaidType, parsedCreate110.RaidType);
        Check.Bytes(parsedCreate100.TitleBytes, parsedCreate110.TitleBytes);
        Check.Equal(parsedCreate100.SingleRaw, parsedCreate110.SingleRaw);
        Check.Equal(parsedCreate100.RecruitRolesRaw, parsedCreate110.RecruitRolesRaw);
        Check.Throws<ProtocolException>(() => LocalRaidPackets.ReadCreate110(createTooLong));

        byte[] modify100 = new PacketWriter().U8(7).Block(title).U8(2).Bytes();
        byte[] modify110 = BuildRaidModify110Body(7, title, 2, extra110: 0x55);
        byte[] modifyTooLong = [.. modify110, 0x00];
        var parsedMod100 = LocalRaidPackets.ReadModify110(modify100);
        var parsedMod110 = LocalRaidPackets.ReadModify110(modify110);
        Check.Equal(parsedMod100.OptionRaw, parsedMod110.OptionRaw);
        Check.Bytes(parsedMod100.TitleBytes, parsedMod110.TitleBytes);
        Check.Throws<ProtocolException>(() => LocalRaidPackets.ReadModify110(modifyTooLong));

        // 2) N577 / N578 / N743: exact +1B per member (70B -> 71B, trailing 0x00), N578 action 1 & 4 unchanged
        Check.Equal(70, LocalRaidPackets.MemberFixedBytes);
        Check.Equal(71, LocalRaidPackets.MemberFixedBytes110);
        Check.Equal(97, LocalRaidPackets.MetadataFixedBytes);
        Check.Equal(98, LocalRaidPackets.MetadataFixedBytes110);

        var leader = MakeMemberView(101, "LEADER");
        var member2 = MakeMemberView(102, "ALLY");
        var meta = new LocalRaidMetadataView(
            0x01430001u, title, 6, 0, 0, 0,
            new LocalRaidMetadataFlagsView(0, 0, 0, 0, 0, 0, 0, 0, 7, 0, 0, 0),
            leader);
        LocalRaidListRow[] rows = [new(meta, 2), new(meta with { Id = 0x01430002u }, 1)];

        // N577 List: 2 rows => +2B (each row's metadata has 1 leader member)
        byte[] list100 = LocalRaidPackets.List(rows);
        byte[] list110 = LocalRaidPackets.List110(rows);
        Check.Bytes(list100, LocalRaidPackets.List(rows, client110: false));
        Check.Bytes(list110, LocalRaidPackets.List(rows, client110: true));
        Check.Equal(list100.Length + rows.Length, list110.Length);

        // N578 Created (action 0): 1 leader in metadata + 2 members => +3B
        byte[] created100 = LocalRaidPackets.Created(meta, [leader, member2]);
        byte[] created110 = LocalRaidPackets.Created110(meta, [leader, member2]);
        Check.Equal(created100.Length + 3, created110.Length);
        Check.Equal((byte)0, created110[^1]); // trailing +1B on last member

        // N578 MetadataChanged (action 2): 1 leader in metadata => +1B at exact end
        byte[] metaChanged100 = LocalRaidPackets.MetadataChanged(meta);
        byte[] metaChanged110 = LocalRaidPackets.MetadataChanged110(meta);
        Check.Equal(metaChanged100.Length + 1, metaChanged110.Length);
        Check.Bytes(metaChanged100, metaChanged110[..^1]);
        Check.Equal((byte)0, metaChanged110[^1]);

        // N578 MembersChanged (action 3): 2 members => +2B
        byte[] members100 = LocalRaidPackets.MembersChanged(meta.Id, [leader, member2]);
        byte[] members110 = LocalRaidPackets.MembersChanged110(meta.Id, [leader, member2]);
        Check.Equal(members100.Length + 2, members110.Length);
        Check.Equal((byte)0, members110[^1]);

        // N578 Removed (action 1) = 8B unchanged; StatusChanged (action 4) = 16B (8B header + 8xU8) unchanged
        byte[] removed = LocalRaidPackets.Removed(meta.Id);
        Check.Equal(8, removed.Length);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(removed.AsSpan(4, 4)));

        byte[] statusChanged = LocalRaidPackets.StatusChanged(meta.Id, new LocalRaidStatusTail(1, 2, 3, 4, 5, 6, 7, 8));
        Check.Equal(16, statusChanged.Length);
        Check.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(statusChanged.AsSpan(4, 4)));
        Check.Bytes([1, 2, 3, 4, 5, 6, 7, 8], statusChanged[8..]);

        // N743 SearchResults: 2 rows => +2B
        byte[] search100 = LocalRaidPackets.SearchResults(2, rows);
        byte[] search110 = LocalRaidPackets.SearchResults110(2, rows);
        Check.Equal(search100.Length + rows.Length, search110.Length);

        // 3) N587 RewardList110: exact +21B zero tail per card (16B -> 37B/card)
        var cardA = new LocalRaidRewardCardView(0, 502u, 2, 0, 0x11111111u, 0x22222222u);
        var cardB = new LocalRaidRewardCardView(1, 503u, 1, 1, 0x33333333u, 0x44444444u);
        var rewardPlayer1 = new LocalRaidRewardPlayerView(101, 0, "P1"u8.ToArray(), 0, [cardA, cardB]);
        var rewardPlayer2 = new LocalRaidRewardPlayerView(102, 1, "P2"u8.ToArray(), 0, [cardA]);
        byte[] reward100 = LocalRaidStagePackets.RewardList(LocalRaidStagePackets.IndividualRewardKind, [rewardPlayer1, rewardPlayer2]);
        byte[] reward110 = LocalRaidStagePackets.RewardList110(LocalRaidStagePackets.IndividualRewardKind, [rewardPlayer1, rewardPlayer2]);
        Check.Equal(21, LocalRaidStagePackets.RewardCardTailBytes110);
        Check.Equal(reward100.Length + 3 * 21, reward110.Length);

        // Verify exact byte layout of player 1's first card inside reward110
        // Header: U8(kind) + U8(playerCount=2) = 2B
        // Player1 prefix: U16(uid) + U8(slot) + U32(nameLen=2) + 2B("P1") + U8(flag) + U8(cardCount=2) = 11B
        int card0Offset = 2 + 11;
        Check.Equal((byte)0, reward110[card0Offset]);
        Check.Equal(502u, BinaryPrimitives.ReadUInt32LittleEndian(reward110.AsSpan(card0Offset + 1, 4)));
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(reward110.AsSpan(card0Offset + 5, 2)));
        Check.Equal((byte)0, reward110[card0Offset + 7]);
        Check.Equal(0x11111111u, BinaryPrimitives.ReadUInt32LittleEndian(reward110.AsSpan(card0Offset + 8, 4)));
        Check.Equal(0x22222222u, BinaryPrimitives.ReadUInt32LittleEndian(reward110.AsSpan(card0Offset + 12, 4)));
        Check.Bytes(new byte[21], reward110.AsSpan(card0Offset + 16, 21).ToArray());
        // Card 1 starts immediately at +37B
        int card1Offset = card0Offset + 37;
        Check.Equal((byte)1, reward110[card1Offset]);
        Check.Equal(503u, BinaryPrimitives.ReadUInt32LittleEndian(reward110.AsSpan(card1Offset + 1, 4)));
        Check.Bytes(new byte[21], reward110.AsSpan(card1Offset + 16, 21).ToArray());

        // 4) N7(kind=10) Requested110: 67/50 => 19B (legacy 13B), 76 => 22B (legacy 16B)
        var view67 = new LocalRaidRecruitNotificationView(102, 10, 0x11223344u, 0x0102, 0x0304, 0x0506, null);
        byte[] n7Legacy67 = LocalRaidRecruitPackets.Requested(67, view67);
        byte[] n7Bridge67 = LocalRaidRecruitPackets.Requested110(67, view67);
        Check.Equal(13, n7Legacy67.Length);
        Check.Equal(19, n7Bridge67.Length);
        Check.Equal((ushort)102, BinaryPrimitives.ReadUInt16LittleEndian(n7Bridge67.AsSpan(0, 2)));
        Check.Equal((byte)10, n7Bridge67[2]);
        Check.Equal(0x11223344u, BinaryPrimitives.ReadUInt32LittleEndian(n7Bridge67.AsSpan(3, 4)));
        Check.Equal((ushort)0x0102, BinaryPrimitives.ReadUInt16LittleEndian(n7Bridge67.AsSpan(7, 2)));
        Check.Equal((ushort)0x0304, BinaryPrimitives.ReadUInt16LittleEndian(n7Bridge67.AsSpan(9, 2)));
        Check.Equal(0x00000506u, BinaryPrimitives.ReadUInt32LittleEndian(n7Bridge67.AsSpan(11, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n7Bridge67.AsSpan(15, 4)));

        var view76 = new LocalRaidRecruitNotificationView(102, 10, 0x11223344u, 0x0102, 0x0304, 0x0506, new(0xAA, 0xBB, 0xCC));
        byte[] n7Legacy76 = LocalRaidRecruitPackets.Requested(76, view76);
        byte[] n7Bridge76 = LocalRaidRecruitPackets.Requested110(76, view76);
        Check.Equal(16, n7Legacy76.Length);
        Check.Equal(22, n7Bridge76.Length);
        Check.Equal(0x00000506u, BinaryPrimitives.ReadUInt32LittleEndian(n7Bridge76.AsSpan(11, 4)));
        Check.Bytes([0xAA, 0xBB, 0xCC], n7Bridge76[15..18]);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n7Bridge76.AsSpan(18, 4)));

        // 5) All 9+ verified unchanged stage packets retain exact legacy byte counts
        Check.Equal(1 + 8, LocalRaidStagePackets.Symbols([new(226, 500)]).Length); // N570
        Check.Equal(1 + 4 + 1 + 1 + 2, LocalRaidStagePackets.Participation([new(101, 0, [101])]).Length); // N571
        Check.Equal(2 + 5 + 4, LocalRaidStagePackets.DungeonStates(0, [new(101, 1)], 0).Length); // N572
        Check.Equal(6, LocalRaidStagePackets.DungeonState(101, 0, 1).Length); // N573
        Check.Equal(2, LocalRaidPackets.State(2, 0).Length); // N574
        Check.Equal(1 + 4 + 2, LocalRaidStagePackets.Message(0, "OK"u8).Length); // N575
        Check.Equal(3, LocalRaidStagePackets.MemberState(101, 1).Length); // N576
        Check.Equal(13, LocalRaidStagePackets.Timer(0, 1, 100, 200).Length); // N583
        Check.Equal(5, LocalRaidStagePackets.Remaining(0, 1800).Length); // N584
        Check.Equal(10, LocalRaidStagePackets.Result(0, 0, 120).Length); // N588
        Check.Equal(4 + 13, LocalRaidStagePackets.SanityInfo([new(101, 80, 100, 0)]).Length); // N2066

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 3: Solo guide Siroco (68) & Ozma (78) full lifecycle (110CN & 100-cap)
    // -------------------------------------------------------------------------

    private static async Task SoloGuideRaidSiroco68AndOzma78UnderClient110Bridge()
    {
        var savedPostReady = LocalRaidRecruitDelivery.GuideTownPostReadyDelay;
        var savedFallback = LocalRaidRecruitDelivery.GuideTownSceneFallbackDelay;
        var savedRemove = LocalRaidRecruitDelivery.GuideTerminalRemoveDelay;
        LocalRaidRecruitDelivery.GuideTownPostReadyDelay = TimeSpan.FromMilliseconds(15);
        LocalRaidRecruitDelivery.GuideTownSceneFallbackDelay = TimeSpan.FromMilliseconds(15);
        LocalRaidRecruitDelivery.GuideTerminalRemoveDelay = TimeSpan.FromMilliseconds(15);
        try
        {
            await RunSoloGuideCaseAsync(LocalChannelKind.SirocoGuide, raidType: 6, client110Bridge: true);
            await RunSoloGuideCaseAsync(LocalChannelKind.OzmaGuide, raidType: 7, client110Bridge: true);
            await RunSoloGuideCaseAsync(LocalChannelKind.SirocoGuide, raidType: 6, client110Bridge: false);
        }
        finally
        {
            LocalRaidRecruitDelivery.GuideTownPostReadyDelay = savedPostReady;
            LocalRaidRecruitDelivery.GuideTownSceneFallbackDelay = savedFallback;
            LocalRaidRecruitDelivery.GuideTerminalRemoveDelay = savedRemove;
        }
    }

    private static async Task RunSoloGuideCaseAsync(LocalChannelKind kind, byte raidType, bool client110Bridge)
    {
        var runtimeSource = new GuideRuntimeSource(raidType);
        await using var f = new RaidHostFixture(kind, raidType, client110Bridge, runtimeSource);
        var player = await f.AddPlayerAsync(1, withWornWeapon: true, ticketCount: 3, coinCount: 3);
        ushort seq = 1;

        // 1. C656 create (+1B for 110CN, legacy 0 tail for 100-cap) -> ACK656 + N578 Created + N577 List
        byte[] title = "GUIDE-RUN"u8.ToArray();
        byte[] createBody = client110Bridge
            ? BuildRaidCreate110Body(raidType, title, singleRaw: 1, hardRaw: 0, singleSubtypeRaw: 0, roles: 7, extra110: 1)
            : new PacketWriter().U8(raidType).Block(title).U8(1).U8(0).U8(0).U8(7).Bytes();
        player.ClearAll();
        await f.SendAsync(player, LocalRaidPackets.CreateOpcode, createBody, seq++);
        var ack656 = player.Direct.Single(p => p.Class == 1 && p.Opcode == LocalRaidPackets.CreateOpcode);
        Check.Equal(5, ack656.Body.Length);
        Check.Equal((byte)1, ack656.Body[0]);

        await Until(() => player.Push.HasRaidAction(0) && player.Push.Has(LocalRaidPackets.ListOpcode),
            "guide raid create did not push N578 Created and N577 List");
        var raid = f.Raids.FindRaid(player.Identity)!;
        Check.Equal(LocalRaidMode.Guide, raid.Mode);

        // Verify N578 Created and N577 List byte sizes match 110CN (+1B/member) vs 100-cap
        byte[] expectedCreated = LocalRaidPackets.Created(
            LocalRaidSharedProjection.Metadata(raid, client110Bridge),
            LocalRaidSharedProjection.Members(raid, client110: client110Bridge),
            client110Bridge);
        Check.Bytes(expectedCreated, player.Push.Last(LocalRaidPackets.ModifyOpcode).Body);
        if (client110Bridge)
        {
            byte[] legacyCreated = LocalRaidPackets.Created(
                LocalRaidSharedProjection.Metadata(raid, client110: false),
                LocalRaidSharedProjection.Members(raid, client110: false),
                client110: false);
            Check.Equal(legacyCreated.Length + 2, expectedCreated.Length); // 1 leader + 1 member
        }

        byte[] expectedList = LocalRaidPackets.List(LocalRaidSharedProjection.Rows([raid], client110Bridge), client110Bridge);
        Check.Bytes(expectedList, player.Push.Last(LocalRaidPackets.ListOpcode).Body);

        // 2. C662 modify (+1B for 110CN) -> ACK662 + N578 MetadataChanged (+1B for 110CN)
        byte[] renamed = "GUIDE-V2"u8.ToArray();
        byte[] modifyBody = client110Bridge
            ? BuildRaidModify110Body(raidType, renamed, optionRaw: 0, extra110: 3)
            : new PacketWriter().U8(raidType).Block(renamed).U8(0).Bytes();
        player.ClearAll();
        await f.SendAsync(player, LocalRaidPackets.ModifyRequestOpcode, modifyBody, seq++);
        Check.Bytes(LocalRaidPackets.Accepted(), player.Direct.Single(p => p.Class == 1 && p.Opcode == LocalRaidPackets.ModifyRequestOpcode).Body);
        await Until(() => player.Push.HasRaidAction(2), "guide modify did not push N578 MetadataChanged");
        var modifiedRaid = f.Raids.FindRaid(player.Identity)!;
        byte[] pushedMeta = player.Push.Last(LocalRaidPackets.ModifyOpcode).Body;
        byte[] legacyMeta = LocalRaidPackets.MetadataChanged(LocalRaidSharedProjection.Metadata(modifiedRaid), client110: false);
        Check.Equal(client110Bridge ? legacyMeta.Length + 1 : legacyMeta.Length, pushedMeta.Length);

        // 3. Move to waiting area -> C658 start admission (real ticket debit + 188B N14 + 110CN N9)
        await f.MovePlayerToWaitingAsync(player);
        player.ClearAll();
        await f.SendAsync(player, LocalRaidPackets.StartOpcode, [], seq++);
        Check.Bytes(LocalRaidPackets.Accepted(), player.Direct.Single(p => p.Class == 1 && p.Opcode == LocalRaidPackets.StartOpcode).Body);

        // Verify ticket was actually debited in durable store (3 -> 2)
        var afterStartAssets = await f.Store.ReadAssetsAsync(await f.Store.ReadLocalEntryAsync(player.Session.Id, 1, default), default);
        Check.Equal(2u, afterStartAssets.Items.Single(i => i.Template.TemplateId == TicketTemplateId).Count);

        if (client110Bridge)
        {
            // LocalRaidSharedModule emits 188B N14 bag delta immediately after ACK658
            var ticketDelta = player.Direct.Single(p => p.Class == 0 && p.Opcode == 14);
            Check.Equal((byte)0, ticketDelta.Body[0]); // ordinary bag list=0
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(ticketDelta.Body.AsSpan(1, 2)));
            Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, ticketDelta.Body.Length); // 191B (188B row)
            Check.Equal(TicketTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(ticketDelta.Body.AsSpan(3 + 2, 4)));
            Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(ticketDelta.Body.AsSpan(3 + 6, 4)));
        }

        // Wait for initial stage projection (N574 + N570/N572 + N9)
        await Until(() => player.Push.Has(LocalRaidPackets.StateOpcode) && player.Push.Has(9),
            "guide start did not push initial stage state and N9 subparty");
        var n9 = player.Push.Last(9);
        var activeParty = f.Raids.ConfirmedCombatParty(player.Identity)!;
        var legacyN9 = LocalRaidSharedProjection.Party(activeParty, player.Context with { Client110Bridge = false });
        if (client110Bridge)
        {
            Check.Equal(legacyN9.Length + 13 + 1 + 4, n9.Body.Length); // +13B header + 1B*1 member + 4B*1 fatigue row
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, n9.Body[6]); // ServerGroup = 1
        }
        else
        {
            Check.Bytes(legacyN9, n9.Body);
            Check.Equal((byte)0, n9.Body[6]);
        }

        // 4. C15 select dungeon -> ACK15 + N5 + 44B N27 (vs 47B 100-cap)
        player.ClearAll();
        byte[] c15Body = new PacketWriter(6).U32(GuideRuntimeSource.DungeonId).U16(0).Bytes();
        await f.SendAsync(player, 15, c15Body, seq++);
        Check.Bytes(LocalEntryPackets.Ack(), player.Direct.Single(p => p.Class == 1 && p.Opcode == 15).Body);
        var selectN27 = player.Direct.Single(p => p.Class == 0 && p.Opcode == 27);
        Check.Equal(client110Bridge ? Client110DungeonPackets.EmptyPartyMonstersBytes : 47, selectN27.Body.Length);

        // 5. C16 enter dungeon -> 1B ACK16 + Scene110 (44B N27 + N5 + N2 Mode0/Mode1 + 188B N14(list=3) anti-naked + 41B N28 + 110CN N29 + 11B N36 + N120 [+ N2066 for Ozma])
        player.ClearAll();
        byte[] c16Body = BuildEnterBody(GuideRuntimeSource.DungeonId);
        await f.SendAsync(player, 16, c16Body, seq++);
        var ack16 = player.Direct.Single(p => p.Class == 1 && p.Opcode == 16);
        Check.Equal(client110Bridge ? 1 : 4, ack16.Body.Length);
        Check.Equal((byte)1, ack16.Body[0]);

        await Until(() => player.Push.Has(29) && player.Push.Has(120), "guide enter did not push Scene frames");
        var sceneFrames = player.Push.Snapshot();
        var sceneN27 = sceneFrames.FirstOrDefault(p => p.Class == 0 && p.Opcode == 27);
        var sceneN28 = sceneFrames.First(p => p.Class == 0 && p.Opcode == 28);
        var sceneN36 = sceneFrames.First(p => p.Class == 0 && p.Opcode == 36);
        if (client110Bridge)
        {
            if (sceneN27 is not null)
                Check.Equal(44, sceneN27.Body.Length);
            Check.Equal(41, sceneN28.Body.Length);
            Check.Equal(11, sceneN36.Body.Length);
            Check.True(!sceneFrames.Any(p => p.Opcode == 1360), "Scene110 must not send 100-cap N1360");

            // Anti-naked invariant: N14(list=3, 188B worn weapon) must immediately follow N2 Mode1 and precede N28
            int mode1Idx = sceneFrames.FindIndex(p => p.Class == 0 && p.Opcode == 2 && p.Body.Length > 0 && p.Body[0] == 1);
            int wornN14Idx = sceneFrames.FindIndex(p => p.Class == 0 && p.Opcode == 14 && p.Body.Length > 0 && p.Body[0] == 3);
            int n28Idx = sceneFrames.FindIndex(p => p.Class == 0 && p.Opcode == 28);
            Check.True(mode1Idx >= 0 && wornN14Idx == mode1Idx + 1 && wornN14Idx < n28Idx,
                "Scene110 must emit 188B N14(list=3) worn restore immediately after N2 Mode1 and before N28");
            var wornN14 = sceneFrames[wornN14Idx];
            Client110M2Tests.AssertOrdinaryWornRestore(wornN14.Body);
            Check.Equal(WornWeaponTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(wornN14.Body.AsSpan(3 + 2, 4)));

            if (raidType == 7)
                Check.True(sceneFrames.Any(p => p.Class == 0 && p.Opcode == LocalRaidStagePackets.SanityInfoOpcode),
                    "Ozma Guide Scene110 must include N2066 SanityInfo");
        }
        else
        {
            if (sceneN27 is not null)
                Check.Equal(47, sceneN27.Body.Length);
            Check.Equal(10, sceneN36.Body.Length);
        }

        // 6. C37 room loaded -> SharedRoomReadyAsync emits 11B N36 (110CN) vs 10B (100-cap)
        player.ClearAll();
        await f.SendAsync(player, 37, new byte[8], seq++);
        await Until(() => player.Push.Has(37) && player.Push.Has(36), "C37 did not push room-ready frames");
        Check.Equal(client110Bridge ? 11 : 10, player.Push.Last(36).Body.Length);

        // 7. C45 move to boss room (1,0): 118B in 110CN, 92B in 100-cap -> ACK45 + N29 -> C37 load
        player.ClearAll();
        byte[] c45Body = client110Bridge ? BuildMoveRoom110Body(1, 0) : BuildMoveRoom100Body(1, 0);
        await f.SendAsync(player, 45, c45Body, seq++);
        Check.Bytes(LocalEntryPackets.Ack(), player.Direct.Single(p => p.Class == 1 && p.Opcode == 45).Body);
        await Until(() => player.Push.Has(29), "C45 did not push boss room N29");

        player.ClearAll();
        await f.SendAsync(player, 37, new byte[8], seq++);
        await Until(() => player.Push.Has(37), "boss room C37 did not complete");

        // 8. C40 player death (4B compact form supported in 110CN; 6B in 100-cap) -> N32(false)
        player.ClearAll();
        byte[] c40Body = client110Bridge
            ? new PacketWriter(4).U16(300).U16(200).Bytes()
            : new PacketWriter(6).U16(300).U16(200).U16(player.Identity.Uid).Bytes();
        await f.SendAsync(player, 40, c40Body, seq++);
        await Until(() => player.Push.Has(32), "C40 did not push N32 death state");
        Check.Bytes(LocalRevivalPackets.State(player.Identity.Uid, false), player.Push.Last(32).Body);

        // 9. C41 self revival -> 3B ACK41 (vs 4B 100-cap) + N32(true) + 191B N14(coin) (vs 156B 100-cap)
        player.ClearAll();
        await f.SendAsync(player, 41, new PacketWriter(2).U16(player.Identity.Uid).Bytes(), seq++);
        var ack41 = player.Direct.Single(p => p.Class == 1 && p.Opcode == 41);
        if (client110Bridge)
            Check.Bytes(Client110DungeonPackets.ReviveAccepted(player.Identity.Uid), ack41.Body); // 3B
        else
            Check.Bytes(LocalRevivalPackets.Accepted(player.Identity.Uid), ack41.Body); // 4B

        await Until(() => player.Push.Has(32) && player.Push.Has(14), "C41 did not push N32 revived and N14 coin update");
        Check.Bytes(LocalRevivalPackets.State(player.Identity.Uid, true), player.Push.Last(32).Body);
        var coinN14 = player.Push.Last(14);
        if (client110Bridge)
            Check.Bytes(Client110DungeonPackets.ReviveCoinUpdate(2u), coinN14.Body); // 191B
        else
            Check.Bytes(LocalRevivalPackets.Coin(2u), coinN14.Body); // 156B

        // 10. C39 kill boss: 70B in 110CN (zero-extended internally to 74B for Game), 74B in 100-cap -> 9B N38 (vs 11B)
        ushort bossActor = (await f.Raids.ReadRuntimeAsync(player.Identity)).Run!.ActorFirst;
        player.ClearAll();
        byte[] c39Body = BuildMonsterDeathBody(bossActor, player.Identity.Uid, client110Bridge ? 70 : 74);
        await f.SendAsync(player, 39, c39Body, seq++);
        await Until(() => player.Push.Has(38), "C39 did not push boss death N38");
        var n38 = player.Push.Last(38);
        if (client110Bridge)
            Check.Bytes(Client110DungeonPackets.DropsN38(bossActor), n38.Body); // 9B
        else
            Check.Bytes(LocalDungeonDropPackets.DeathNotice(bossActor, [], player.Identity.Uid), n38.Body);
        Check.True((await f.Raids.ReadRuntimeAsync(player.Identity)).Run!.Cleared);

        // 11. C117 boss confirmation (39B) -> N115 BossConfirmed + 0B N31 (110CN only)
        player.ClearAll();
        byte[] c117Body = new byte[39];
        BinaryPrimitives.WriteUInt16LittleEndian(c117Body.AsSpan(0, 2), player.Identity.Uid);
        BinaryPrimitives.WriteUInt16LittleEndian(c117Body.AsSpan(2, 2), bossActor);
        await f.SendAsync(player, 117, c117Body, seq++);
        Check.Bytes(LocalDungeonSettlementPackets.BossConfirmed(bossActor),
            player.Direct.Single(p => p.Class == 0 && p.Opcode == 115).Body);
        if (client110Bridge)
        {
            var n31 = player.Direct.Single(p => p.Class == 0 && p.Opcode == 31);
            Check.Equal(0, n31.Body.Length);
        }
        else
        {
            Check.True(!player.Direct.Any(p => p.Opcode == 31), "100-cap C117 must not send 110CN empty N31");
        }

        // 12. C72 clear exit -> completes phase 0 & ends guide run behind SettlementGate
        player.ClearAll();
        await f.SendAsync(player, 72, [1, 0], seq++);
        Check.Bytes(LocalDungeonSettlementPackets.Exit(1, 0), player.Direct.Single(p => p.Class == 1 && p.Opcode == 72).Body);
        var endedRuntime = f.Raids.Snapshot.Runtimes.Values.Single();
        Check.Equal(LocalRaidSharedRuntimePhase.Ended, endedRuntime.Phase);
        Check.True(f.Delivery.HasPendingSettlement(player.Session), "guide ended runtime must hold SettlementGate until reward commits");

        // Probe C35 while SettlementGate is pending: verifies no premature reward claim.
        var waiting = f.Catalog.Rules.WaitingPoint;
        player.Direct.Clear();
        await f.SendAsync(player, 35, new PacketWriter(7).U16(waiting.X).U16(waiting.Y).U8(waiting.Direction).U16(0).Bytes(), seq++);
        Check.Equal(0, player.Direct.Count);

        // 13. ConfirmRuntimeRewardAsync -> lifts SettlementGate -> pushes N23/N24 town return (16B/19B vs 13B/12B),
        //     then town recovery confirmation releases N588 Result + N587 RewardList110 (+21B/card) in town.
        var rewardCatalog = new GuideRewardCatalog(endedRuntime.Reservation.Program);
        var rewardRequest = new LocalRaidRewardCompletionRequest(endedRuntime, 0);
        var completion = LocalRaidRewardRules.Complete(rewardRequest, rewardCatalog);
        using var completionWrite = new MemoryRewardCompletionWrite(completion);
        var proof = LocalRaidSharedCommittedReward.Commit(rewardRequest, rewardCatalog, completionWrite);
        var settled = await f.Raids.ConfirmRuntimeRewardAsync(endedRuntime.RaidId, proof);
        Check.Equal(LocalRaidSharedRuntimeStatus.RewardSettled, settled.Result);
        Check.True(!f.Delivery.HasPendingSettlement(player.Session));

        f.Delivery.Publish();
        await Until(() => player.Push.Has(23) && player.Push.Has(24),
            "guide settlement did not push N23/N24 town return", ms: 3000);
        Check.Equal(client110Bridge ? 16 : 13, player.Push.Last(23).Body.Length);
        Check.Equal(client110Bridge ? 19 : 12, player.Push.Last(24).Body.Length);

        // Complete client town return handshake (LocalPositionCommand at WaitingPoint + LocalTownRecoveryConfirmedCommand)
        var observedTown = await player.Session.SubmitAsync(new LocalPositionCommand(waiting.X, waiting.Y, waiting.Direction, 0));
        Check.True(observedTown.Outcome is LocalEntryOutcome { Status: LocalEntryStatus.RaidMovementObserved });
        var confirmedTown = await player.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand());
        Check.True(confirmedTown.Outcome is LocalTownRecoveryOutcome { Restored: true });

        f.Delivery.Publish();
        await Until(() => player.Push.Has(LocalRaidStagePackets.ResultOpcode)
                       && player.Push.Has(LocalRaidStagePackets.RewardListOpcode),
            "guide settlement did not push N588 and N587", ms: 6000);

        var n587 = player.Push.Last(LocalRaidStagePackets.RewardListOpcode);
        var expectedFrames110 = LocalRaidSharedFrames.SettlementFrames(settled.Runtime!, endedRuntime.Reservation.Raid, 0, completion, client110: true);
        var expectedFrames100 = LocalRaidSharedFrames.SettlementFrames(settled.Runtime!, endedRuntime.Reservation.Raid, 0, completion, client110: false);
        var expN587Bridge = expectedFrames110.Single(x => x.Opcode == LocalRaidStagePackets.RewardListOpcode).Body;
        var expN587Legacy = expectedFrames100.Single(x => x.Opcode == LocalRaidStagePackets.RewardListOpcode).Body;
        int grantCards = completion.Members.Sum(m => m.Reward.Grants.Length);
        Check.True(grantCards > 0, "guide settlement must grant at least one reward card");
        Check.Equal(expN587Legacy.Length + grantCards * LocalRaidStagePackets.RewardCardTailBytes110, expN587Bridge.Length);
        Check.Bytes(client110Bridge ? expN587Bridge : expN587Legacy, n587.Body);

        // 14. Claim entitlement through LocalRaidRewardsModule -> 188B N13 + N14(list=3) under 110CN, 153B BagPacket under 100-cap
        f.Store.AddEntitlement(new LocalRaidRewardEntitlement(
            completion.RaidId, player.Identity.Account, player.Identity.Uid, [completion], ImmutableHashSet<byte>.Empty));
        player.ClearAll();
        await f.SendAsync(player, 35, new PacketWriter(7).U16(820).U16(200).U8(5).U16(0).Bytes(), seq++);

        var claimedBag = player.Direct.First(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length > 0 && p.Body[0] == 0);
        var claimedAssets = await f.Store.ReadAssetsAsync(await f.Store.ReadLocalEntryAsync(player.Session.Id, 1, default), default);
        if (client110Bridge)
        {
            Check.Bytes(Client110DungeonModule.BuildBagN13(claimedAssets), claimedBag.Body);
            Check.True(player.Direct.Any(p => p.Class == 0 && p.Opcode == 14 && p.Body.Length > 0 && p.Body[0] == 3),
                "110CN reward claim must restore worn slots via 188B N14(list=3)");
        }
        else
        {
            Check.Bytes(LocalAssetsModule.BagPacket(claimedAssets), claimedBag.Body);
        }
    }

    // -------------------------------------------------------------------------
    // Case 4: Multiplayer recruiting lobbies Siroco (67) & Ozma (76)
    // -------------------------------------------------------------------------

    private static async Task MultiplayerRecruitLobbySiroco67AndOzma76Client110AndLegacy100()
    {
        await RunMultiplayerRecruitCaseAsync(LocalChannelKind.Siroco, raidType: 6, client110Bridge: true);
        await RunMultiplayerRecruitCaseAsync(LocalChannelKind.Ozma, raidType: 7, client110Bridge: true);
        await RunMultiplayerRecruitCaseAsync(LocalChannelKind.Siroco, raidType: 6, client110Bridge: false);
        await RunMultiplayerRecruitCaseAsync(LocalChannelKind.Ozma, raidType: 7, client110Bridge: false);
    }

    private static async Task RunMultiplayerRecruitCaseAsync(LocalChannelKind kind, byte raidType, bool client110Bridge)
    {
        var runtimeSource = new NormalLobbyRuntimeSource(raidType);
        await using var f = new RaidHostFixture(kind, raidType, client110Bridge, runtimeSource);
        var leader = await f.AddPlayerAsync(1, withWornWeapon: true, ticketCount: 3, coinCount: 3);
        var applicant = await f.AddPlayerAsync(2, withWornWeapon: true, ticketCount: 3, coinCount: 3);
        ushort seqL = 1, seqA = 1;

        // 1. Leader creates normal raid via C656 (+1B in 110CN) -> Applicant receives 110CN/100-cap N2 Mode0 + N577(+1B)
        byte[] title = "MULTI-RAID"u8.ToArray();
        byte[] createBody = client110Bridge
            ? BuildRaidCreate110Body(raidType, title, singleRaw: 0, hardRaw: 0, singleSubtypeRaw: 0, roles: 7, extra110: 0x02)
            : new PacketWriter().U8(raidType).Block(title).U8(0).U8(0).U8(0).U8(7).Bytes();
        leader.ClearAll();
        applicant.ClearAll();
        await f.SendAsync(leader, LocalRaidPackets.CreateOpcode, createBody, seqL++);
        Check.Equal((byte)1, leader.Direct.Single(p => p.Class == 1 && p.Opcode == LocalRaidPackets.CreateOpcode).Body[0]);

        await Until(() => applicant.Push.Has(2) && applicant.Push.Has(LocalRaidPackets.ListOpcode),
            "applicant did not receive leader N2 and N577 list");
        var raid = f.Raids.FindRaid(leader.Identity)!;
        var listFrame = applicant.Push.Last(LocalRaidPackets.ListOpcode);
        byte[] listLegacy = LocalRaidPackets.List(LocalRaidSharedProjection.Rows([raid]), client110: false);
        Check.Equal(client110Bridge ? listLegacy.Length + 1 : listLegacy.Length, listFrame.Body.Length);

        var mode0Frame = applicant.Push.Snapshot().First(p => p.Class == 0 && p.Opcode == 2 && p.Body.Length > 0 && p.Body[0] == 0);
        var leaderActor = LocalEntryModule.View(leader.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!);
        var leaderSnapshot = leader.Session.Snapshot;
            Check.Bytes(LocalActorProjection.Mode0(applicant.Context, leaderSnapshot, leaderActor), mode0Frame.Body);

        // 2. Applicant searches via C825(kind=0) -> N743 SearchResults (+1B/row in 110CN)
        applicant.ClearAll();
        await f.SendAsync(applicant, LocalRaidPackets.SearchOpcode, BuildRaidSearchBody("MULTI"u8.ToArray(), roles: 7), seqA++);
        var searchResults = applicant.Direct.Single(p => p.Class == 0 && p.Opcode == LocalRaidPackets.SearchResultsOpcode);
        byte[] searchLegacy = LocalRaidPackets.SearchResults(1, LocalRaidSharedProjection.Rows([raid]), client110: false);
        Check.Equal(client110Bridge ? searchLegacy.Length + 1 : searchLegacy.Length, searchResults.Body.Length);

        // 3. Applicant applies via C10(kind=10) -> Leader receives N2 + N7(kind=10): 19B(ch67) / 22B(ch76) in 110CN vs 13B/16B
        leader.ClearAll();
        applicant.ClearAll();
        byte[] c10Body = new PacketWriter(13)
            .U16(leader.Identity.Uid)
            .U8(LocalRaidRecruitPackets.RecruitKindRaw)
            .U32(0x11223344u)
            .U16(0x0055)
            .U32(0)
            .Bytes();
        await f.SendAsync(applicant, LocalRaidRecruitPackets.ApplyOpcode, c10Body, seqA++);
        Check.Bytes(LocalRaidRecruitPackets.ApplyAccepted(),
            applicant.Direct.Single(p => p.Class == 1 && p.Opcode == LocalRaidRecruitPackets.ApplyOpcode).Body);
        await Until(() => leader.Push.Has(LocalRaidRecruitPackets.RequestedOpcode),
            "leader did not receive N7(kind=10) recruit notification");
        var n7 = leader.Push.Last(LocalRaidRecruitPackets.RequestedOpcode);
        int expectedN7Len = (raidType == 7, client110Bridge) switch
        {
            (false, true) => LocalRaidRecruitPackets.RequestedBytes110,      // 19B (ch67)
            (true, true) => LocalRaidRecruitPackets.RequestedOzmaBytes110,   // 22B (ch76)
            (false, false) => 13,
            (true, false) => 16
        };
        Check.Equal(expectedN7Len, n7.Body.Length);
        Check.Equal(applicant.Identity.Uid, BinaryPrimitives.ReadUInt16LittleEndian(n7.Body.AsSpan(0, 2)));
        Check.Equal(LocalRaidRecruitPackets.RecruitKindRaw, n7.Body[2]);
        if (client110Bridge)
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n7.Body.AsSpan(n7.Body.Length - 4, 4)));

        // 4. Leader approves via C11(kind=10) -> both receive N578 MembersChanged/Created with 2 members (+2B in 110CN)
        leader.ClearAll();
        applicant.ClearAll();
        byte[] c11Body = new PacketWriter(7)
            .U16(applicant.Identity.Uid)
            .U8(LocalRaidRecruitPackets.RecruitKindRaw)
            .U32(0)
            .Bytes();
        await f.SendAsync(leader, LocalRaidRecruitPackets.ReplyOpcode, c11Body, seqL++);
        Check.Bytes(LocalRaidRecruitPackets.ReplyAccepted(applicant.Identity.Uid),
            leader.Direct.Single(p => p.Class == 1 && p.Opcode == LocalRaidRecruitPackets.ReplyOpcode).Body);

        await Until(() => leader.Push.HasRaidAction(3) && applicant.Push.HasRaidAction(0),
            "approval did not push N578 MembersChanged to leader and Created to applicant");
        var joinedRaid = f.Raids.FindRaid(leader.Identity)!;
        Check.Equal(2, joinedRaid.Members.Length);
        byte[] legacyMembers2 = LocalRaidPackets.MembersChanged(
            LocalRaidSharedProjection.Id(joinedRaid),
            LocalRaidSharedProjection.Members(joinedRaid),
            client110: false);
        Check.Equal(client110Bridge ? legacyMembers2.Length + 2 : legacyMembers2.Length,
            leader.Push.Last(LocalRaidPackets.ModifyOpcode).Body.Length);

        // 5. Assign leader alone to group 1, verify 110CN C12 (with 0xFFFFFFFF sentinel) in waiting area, then assign applicant to group 1
        await f.SendAsync(leader, LocalRaidPackets.ManagerOpcode,
            new PacketWriter(12).U32(0).U32(leader.Identity.Uid).U32(1).Bytes(), seqL++);
        Check.Bytes(LocalRaidPackets.Accepted(),
            leader.Direct.Last(p => p.Class == 1 && p.Opcode == LocalRaidPackets.ManagerOpcode).Body);

        await f.MovePlayerToWaitingAsync(leader);
        byte[] subpartyTitle = f.Raids.FindParty(leader.Identity)!.TitleBytes.ToArray();
        byte[] c12Body = client110Bridge
            ? BuildRaidSubpartyCreate110(subpartyTitle)
            : BuildRaidSubpartyCreate100(subpartyTitle);
        leader.Direct.Clear();
        await f.SendAsync(leader, 12, c12Body, seqL++);
        Check.Bytes(LocalRaidPackets.Accepted(), leader.Direct.Single(p => p.Class == 1 && p.Opcode == 12).Body);

        // Add applicant to group 1 and move applicant to waiting area
        await f.SendAsync(leader, LocalRaidPackets.ManagerOpcode,
            new PacketWriter(12).U32(0).U32(applicant.Identity.Uid).U32(1).Bytes(), seqL++);
        await f.MovePlayerToWaitingAsync(applicant);

        // 6. Start raid via C658 -> confirmed combat party publishes 2-member N9 (110CN +13+2B, group=1)
        leader.ClearAll();
        applicant.ClearAll();
        await f.SendAsync(leader, LocalRaidPackets.StartOpcode, [], seqL++);
        Check.Bytes(LocalRaidPackets.Accepted(),
            leader.Direct.Single(p => p.Class == 1 && p.Opcode == LocalRaidPackets.StartOpcode).Body);
        await Until(() => leader.Push.Has(9) && applicant.Push.Has(9),
            "multiplayer raid start did not publish 2-member N9");

        var combatParty = f.Raids.ConfirmedCombatParty(leader.Identity)!;
        Check.Equal(2, combatParty.Members.Length);
        byte[] legacyParty2 = LocalRaidSharedProjection.Party(combatParty, leader.Context with { Client110Bridge = false });
        var leaderN9 = leader.Push.Last(9);
        var applicantN9 = applicant.Push.Last(9);
        if (client110Bridge)
        {
            Check.Equal(legacyParty2.Length + 13 + 2, leaderN9.Body.Length);
            Check.Equal(legacyParty2.Length + 13 + 2, applicantN9.Body.Length);
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, leaderN9.Body[6]);
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, applicantN9.Body[6]);
            foreach (byte chatKind in new byte[] { 9, 2, 3 })
            {
                var current = await QueueChat(f, leader, applicant, chatKind);
                Check.True(current?.Invoke() == true, $"active raid must deliver chat kind {chatKind} to a nearby teammate");
            }
            bool sawMovement = false;
            var observer = applicant.Context with
            {
                TrySendBatch = (frames, valid) =>
                {
                    sawMovement = valid() && frames.Any(raw => PacketCodec.Decode(raw, TransportKind.Game,
                        PacketDirection.ServerToClient).Opcode == LocalEntryPackets.PositionOpcode);
                    return sawMovement;
                }
            };
            var movement = Client110SocialModule.WrapVisibility(new PassThroughHandler("LocalEntryRaidMovementObserved"), raids: f.Raids);
            var point = f.Catalog.Rules.WaitingPoint;
            byte[] move = new PacketWriter(7).U16(point.X).U16(point.Y).U8(5).U16(100).Bytes();
            await movement.HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 35, 8, false, move, []),
                leader.Context with { OnlinePeers = () => [observer] }, default);
            Check.True(sawMovement, "active raid members in the same area must see each other move");
        }
        else
        {
            Check.Bytes(legacyParty2, leaderN9.Body);
            Check.Bytes(legacyParty2, applicantN9.Body);
            Check.Equal((byte)0, leaderN9.Body[6]);
        }

        // 7. Separate recruiting dissolution check: waiting member kicked/dissolved receives 16B N23 + 19B N24 + 8B N578 Removed
        await using var f2 = new RaidHostFixture(kind, raidType, client110Bridge);
        var host = await f2.AddPlayerAsync(1, withWornWeapon: false, ticketCount: 1, coinCount: 1);
        var guest = await f2.AddPlayerAsync(2, withWornWeapon: false, ticketCount: 1, coinCount: 1);
        await f2.SendAsync(host, LocalRaidPackets.CreateOpcode, createBody, 1);
        await Until(() => host.Push.HasRaidAction(0), "second lobby create missing");
        await f2.SendAsync(guest, LocalRaidRecruitPackets.ApplyOpcode,
            new PacketWriter(13).U16(host.Identity.Uid).U8(10).U32(1).U16(2).U32(0).Bytes(), 2);
        await f2.SendAsync(host, LocalRaidRecruitPackets.ReplyOpcode,
            new PacketWriter(7).U16(guest.Identity.Uid).U8(10).U32(0).Bytes(), 3);
        await Until(() => guest.Push.HasRaidAction(0), "guest approval missing");
        guest.ClearAll();
        await f2.MovePlayerToWaitingAsync(guest);
        Check.Equal(f2.Catalog.Rules.WaitingPoint.Area, guest.Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);

        static async Task<Func<bool>?> QueueChat(RaidHostFixture lobby, TestPlayer from, TestPlayer to, byte kind)
        {
            Func<bool>? queued = null;
            var target = to.Context with { TrySendBatch = (_, guard) => { queued = guard; return true; } };
            var sender = from.Context with { FindOnlinePeer = id => id == to.Session.Id ? target : null, OnlinePeers = () => [target] };
            var chat = Client110SocialModule.CommandRoutes(raids: lobby.Raids).Single(r => r.Key.Opcode == Client110SocialPackets.ChatOpcode);
            byte[] body = new PacketWriter().U8(kind).U16(ushort.MaxValue).U32(0).Block("test"u8.ToArray()).Bytes();
            var packet = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, Client110SocialPackets.ChatOpcode, 9, body),
                TransportKind.Game, PacketDirection.ClientToServer);
            await chat.Value.HandleAsync(packet, sender, default);
            return queued;
        }
        var queuedChat = client110Bridge ? await QueueChat(f2, host, guest, 9) : null;
        if (client110Bridge)
            Check.True(queuedChat?.Invoke() == true, "raid chat must reach a current member");

        // Kick guest from waiting area via C657 -> guest returns to recruiting lobby with 16B N23 / 19B N24 + 8B N578 Removed
        guest.ClearAll();
        await f2.SendAsync(host, LocalRaidPackets.LeaveOpcode, new PacketWriter(2).U16(guest.Identity.Uid).Bytes(), 4);
        await Until(() => guest.Push.Has(23) && guest.Push.Has(24) && guest.Push.HasRaidAction(1),
            "waiting guest kick did not push N23/N24 lobby return and N578 Removed");
        Check.Equal(client110Bridge ? 16 : 13, guest.Push.Last(23).Body.Length);
        Check.Equal(client110Bridge ? 19 : 12, guest.Push.Last(24).Body.Length);
        Check.Equal(8, guest.Push.Last(LocalRaidPackets.ModifyOpcode).Body.Length);
        if (client110Bridge)
            Check.True(queuedChat?.Invoke() == false, "queued raid chat must expire when guest leaves raid");

        // Also verify 12B N9 Remove body produced for solo waiting leave carries group=1 in 110CN vs group=0 in 100-cap
        byte[] remove110 = Client110PartyPackets.Remove110(1, (byte)Client110ChannelDirectoryPackets.DefaultServerGroup, f2.ChannelId);
        byte[] remove100 = LocalPartyPackets.Remove(1, 0, f2.ChannelId);
        Check.Equal(12, remove110.Length);
        Check.Equal(12, remove100.Length);
        Check.Equal((byte)1, remove110[6]);
        Check.Equal((byte)0, remove100[6]);
    }

    // -------------------------------------------------------------------------
    // Case 5: Offline guide settlement replay isolation on Client110Bridge
    // -------------------------------------------------------------------------

    private static async Task GuideOfflineSettlementReplayRespectsClient110Flag()
    {
        var savedPostReady = LocalRaidRecruitDelivery.GuideTownPostReadyDelay;
        var savedFallback = LocalRaidRecruitDelivery.GuideTownSceneFallbackDelay;
        var savedRemove = LocalRaidRecruitDelivery.GuideTerminalRemoveDelay;
        LocalRaidRecruitDelivery.GuideTownPostReadyDelay = TimeSpan.FromMilliseconds(500);
        LocalRaidRecruitDelivery.GuideTownSceneFallbackDelay = TimeSpan.FromMilliseconds(500);
        LocalRaidRecruitDelivery.GuideTerminalRemoveDelay = TimeSpan.FromMilliseconds(500);
        try
        {
            var runtimeSource = new GuideRuntimeSource(raidType: 6);
            await using var f = new RaidHostFixture(LocalChannelKind.SirocoGuide, raidType: 6, client110Bridge: true, runtimeSource);
            var player = await f.AddPlayerAsync(1, withWornWeapon: true, ticketCount: 3, coinCount: 3);

            // Create -> Waiting -> Start -> Select -> Enter -> Load -> Move -> Load -> Kill -> Exit
            byte[] create110 = BuildRaidCreate110Body(6, "OFFLINE"u8.ToArray(), 1, 0, 0, 7, 1);
            await f.SendAsync(player, LocalRaidPackets.CreateOpcode, create110, 1);
            await Until(() => player.Push.HasRaidAction(0), "offline guide create missing");
            await f.MovePlayerToWaitingAsync(player);
            await f.SendAsync(player, LocalRaidPackets.StartOpcode, [], 2);
            await Until(() => player.Push.Has(LocalRaidPackets.StateOpcode), "offline guide start missing");
            await f.SendAsync(player, 15, new PacketWriter(6).U32(GuideRuntimeSource.DungeonId).U16(0).Bytes(), 3);
            await f.SendAsync(player, 16, BuildEnterBody(GuideRuntimeSource.DungeonId), 4);
            await Until(() => player.Push.Has(29), "offline guide enter missing");
            await f.SendAsync(player, 37, new byte[8], 5);
            await Until(() => player.Push.Has(37), "offline guide load 0 missing");
            await f.SendAsync(player, 45, BuildMoveRoom110Body(1, 0), 6);
            await Until(() => player.Push.Snapshot().Count(p => p.Opcode == 29) >= 2, "offline guide move missing");
            await f.SendAsync(player, 37, new byte[8], 7);
            await Until(() => player.Push.Snapshot().Count(p => p.Opcode == 37) >= 2, "offline guide load 1 missing");
            ushort bossActor = (await f.Raids.ReadRuntimeAsync(player.Identity)).Run!.ActorFirst;
            await f.SendAsync(player, 39, BuildMonsterDeathBody(bossActor, player.Identity.Uid, 70), 8);
            await f.SendAsync(player, 72, [1, 0], 9);

            // Commit reward while player is disconnecting -> RememberGuideResult caches 110CN frames
            var ended = f.Raids.Snapshot.Runtimes.Values.Single();
            var rewardCatalog = new GuideRewardCatalog(ended.Reservation.Program);
            var req = new LocalRaidRewardCompletionRequest(ended, 0);
            var completion = LocalRaidRewardRules.Complete(req, rewardCatalog);
            using var write = new MemoryRewardCompletionWrite(completion);
            var settled = await f.Raids.ConfirmRuntimeRewardAsync(ended.RaidId, LocalRaidSharedCommittedReward.Commit(req, rewardCatalog, write));
            await f.Delivery.ClosedAsync(TransportKind.Game, player.Session);
            await f.Players.RetireAsync(player.Session);

            // Reconnect same account/character with Client110Bridge=false: MUST NOT receive cached 110CN frames
            var legacyReconnect = await f.ReconnectSamePlayerAsync(player, client110Bridge: false);
            legacyReconnect.ClearAll();
            await f.SendAsync(legacyReconnect, 35, new PacketWriter(7).U16(820).U16(200).U8(5).U16(0).Bytes(), 1);
            Check.True(!legacyReconnect.Push.Has(LocalRaidStagePackets.RewardListOpcode),
                "100-cap reconnect must not replay cached 110CN guide settlement frames");
            await f.Delivery.ClosedAsync(TransportKind.Game, legacyReconnect.Session);
            await f.Players.RetireAsync(legacyReconnect.Session);

            // Reconnect same account/character with Client110Bridge=true: MUST replay cached 110CN N578(+1B) + N588 + N587(+21B/card) + N578 Removed
            var bridgeReconnect = await f.ReconnectSamePlayerAsync(player, client110Bridge: true);
            bridgeReconnect.ClearAll();
            await f.SendAsync(bridgeReconnect, 35, new PacketWriter(7).U16(820).U16(200).U8(5).U16(0).Bytes(), 2);
            Check.True(bridgeReconnect.Push.Has(LocalRaidStagePackets.ResultOpcode), "110CN reconnect missing replayed N588");
            Check.True(bridgeReconnect.Push.Has(LocalRaidStagePackets.RewardListOpcode), "110CN reconnect missing replayed N587");
            Check.True(bridgeReconnect.Push.HasRaidAction(0) && bridgeReconnect.Push.HasRaidAction(1),
                "110CN reconnect replay must bracket with N578 Created(+1B) and N578 Removed");
            var expectedFrames110 = LocalRaidSharedFrames.SettlementFrames(
                settled.Runtime!, ended.Reservation.Raid, 0, completion, client110: true);
            Check.Bytes(expectedFrames110.Single(x => x.Opcode == LocalRaidStagePackets.RewardListOpcode).Body,
                bridgeReconnect.Push.Last(LocalRaidStagePackets.RewardListOpcode).Body);
        }
        finally
        {
            LocalRaidRecruitDelivery.GuideTownPostReadyDelay = savedPostReady;
            LocalRaidRecruitDelivery.GuideTownSceneFallbackDelay = savedFallback;
            LocalRaidRecruitDelivery.GuideTerminalRemoveDelay = savedRemove;
        }
    }

    // -------------------------------------------------------------------------
    // Case 6: 110CN Ozma phase-1 board C2061 direct-move, C72 [2,2,0] retreat preview & localized Variant-2 auto C12
    // -------------------------------------------------------------------------

    private static async Task OzmaBoardDirectMoveC2061RetreatPreviewC72AndLocalizedAutoSubpartyC12()
    {
        // 1) 100-cap strict guard: localized subparty title must still be rejected when Client110Bridge=false
        {
            var legacySource = new NormalLobbyRuntimeSource(raidType: 7);
            await using var legacyFix = new RaidHostFixture(LocalChannelKind.Ozma, raidType: 7, client110Bridge: false, legacySource);
            var legacyLeader = await legacyFix.AddPlayerAsync(1, withWornWeapon: true, ticketCount: 3, coinCount: 3);
            await legacyFix.SendAsync(legacyLeader, LocalRaidPackets.CreateOpcode,
                new PacketWriter().U8(7).Block("OZMA100"u8.ToArray()).U8(0).U8(0).U8(0).U8(7).Bytes(), 1);
            await Until(() => legacyLeader.Push.HasRaidAction(0), "100-cap Ozma raid create missing");
            await legacyFix.SendAsync(legacyLeader, LocalRaidPackets.ManagerOpcode,
                new PacketWriter(12).U32(0).U32(legacyLeader.Identity.Uid).U32(1).Bytes(), 2);
            await legacyFix.MovePlayerToWaitingAsync(legacyLeader);
            legacyLeader.Direct.Clear();
            byte[] localizedTitle100 = BuildRaidSubpartyCreate100("第1队伍"u8.ToArray());
            await legacyFix.SendAsync(legacyLeader, 12, localizedTitle100, 3);
            Check.True(!legacyLeader.Direct.Any(p => p.Class == 1 && p.Opcode == 12 && p.Body.AsSpan().SequenceEqual(LocalRaidPackets.Accepted())),
                "100-cap subparty C12 must keep strict 'Party : 1' title check");
        }

        // 2) 110CN Ozma (Channel 76): Variant-2 C12 (localized title + 8xU8(7) SlotRoleConfig + 0xFFFFFFFF) + C72 [2,2,0] preview + C2061 board direct-move
        var ozmaBoardSource = new OzmaBoardRuntimeSource();
        await using var f = new RaidHostFixture(LocalChannelKind.Ozma, raidType: 7, client110Bridge: true, ozmaBoardSource);
        var leader = await f.AddPlayerAsync(1, withWornWeapon: true, ticketCount: 3, coinCount: 3);
        ushort seq = 1;

        await f.SendAsync(leader, LocalRaidPackets.CreateOpcode,
            BuildRaidCreate110Body(7, "OZMA-BOARD"u8.ToArray(), singleRaw: 0, hardRaw: 0, singleSubtypeRaw: 0, roles: 7, extra110: 1), seq++);
        await Until(() => leader.Push.HasRaidAction(0), "110CN Ozma raid create missing");

        await f.SendAsync(leader, LocalRaidPackets.ManagerOpcode,
            new PacketWriter(12).U32(0).U32(leader.Identity.Uid).U32(1).Bytes(), seq++);
        await f.MovePlayerToWaitingAsync(leader);

        // DNF.exe 0x39b8e80 single-member auto-C12: localized title + capacity 8 + 8xU8(7) + U32(-1)
        byte[] localizedTitle = "第1队伍"u8.ToArray();
        byte[] autoVariant2C12 = new PacketWriter(30 + localizedTitle.Length)
            .U8(0).U8(0).Block(localizedTitle)
            .U8(8).U32(uint.MaxValue).U8(5).U16(0).U8(0).U8(0).U16(0)
            .Raw([7, 7, 7, 7, 7, 7, 7, 7])
            .U32(0xFFFF_FFFFu)
            .Bytes();
        var parsedC12 = Client110PartyPackets.ReadCreate110(autoVariant2C12);
        Check.Equal((byte)7, parsedC12.OptionsRaw);

        leader.Direct.Clear();
        await f.SendAsync(leader, 12, autoVariant2C12, seq++);
        Check.Bytes(LocalRaidPackets.Accepted(), leader.Direct.Single(p => p.Class == 1 && p.Opcode == 12).Body);

        // Start Ozma raid via C658 -> enter initial board area dungeon 100000592
        leader.ClearAll();
        await f.SendAsync(leader, LocalRaidPackets.StartOpcode, [], seq++);
        await Until(() => leader.Push.Has(LocalRaidPackets.StateOpcode), "110CN Ozma raid start missing N579");

        leader.ClearAll();
        await f.SendAsync(leader, 15, new PacketWriter(6).U32(100000592u).U16(0).Bytes(), seq++);
        await f.SendAsync(leader, 16, BuildEnterBody(100000592u), seq++);
        await Until(() => leader.Push.Has(29), "110CN Ozma initial board dungeon 100000592 Scene110 missing");
        await f.SendAsync(leader, 37, new byte[8], seq++);
        await Until(() => leader.Push.Has(37), "110CN Ozma initial board dungeon load missing");

        var runBefore = (await f.Raids.ReadRuntimeAsync(leader.Identity)).Run!;
        Check.Equal(100000592u, runBefore.Prepared.Dungeon);
        Check.True(runBefore.Entered);

        // C72 [2, 2, 0] 3B retreat preview must return SharedRaidExitPreview + ACK72(2,2) without disconnecting or exiting
        leader.ClearAll();
        var previewRes = await f.SendAsync(leader, 72, [2, 2, 0], seq++);
        Check.Equal("SharedRaidExitPreview", previewRes.Outcome);
        Check.Bytes(LocalDungeonSettlementPackets.Exit(2, 2),
            leader.Direct.Single(p => p.Class == 1 && p.Opcode == 72).Body);
        Check.Equal(100000592u, (await f.Raids.ReadRuntimeAsync(leader.Identity)).Run!.Prepared.Dungeon);

        // Invalid C72 [1, 0, 0] (clear-exit on uncleared dungeon) must return 4B ExitRejected110 instead of throwing or 2B
        leader.ClearAll();
        var rejExitRes = await f.SendAsync(leader, 72, [1, 0, 0], seq++);
        Check.Equal("SharedRaidRejected", rejExitRes.Outcome);
        Check.Equal(4, leader.Direct.Single(p => p.Class == 1 && p.Opcode == 72).Body.Length);

        // C2061 (45B: 13B embedded base header + U32 DungeonId + 7xU32) cross-dungeon warp from 100000592 to 100000593 -> ACK2061([1]) + N5 + 44B DirectMoveN27 + Scene110
        leader.ClearAll();
        byte[] c2061Body = new PacketWriter(45)
            .Raw(new byte[13])
            .U32(100000593u)
            .Raw(new byte[28])
            .Bytes();
        var dmRes = await f.SendAsync(leader, Client110BakalRaidPackets.DungeonDirectMoveOpcode, c2061Body, seq++);
        Check.Equal("SharedRaidEntered", dmRes.Outcome);

        int ack2061Idx = leader.Direct.FindIndex(p => p.Class == 1 && p.Opcode == Client110BakalRaidPackets.DungeonDirectMoveOpcode);
        int n27Idx = leader.Direct.FindIndex(p => p.Class == 0 && p.Opcode == 27);
        Check.True(ack2061Idx >= 0, "C2061 must reply with ACK2061([1]) to release client 5000ms debounce lock");
        Check.Bytes([1], leader.Direct[ack2061Idx].Body);
        Check.True(n27Idx > ack2061Idx, "DirectMoveN27 must follow ACK2061([1])");
        Check.Equal(44, leader.Direct[n27Idx].Body.Length);

        await Until(() => leader.Push.Has(29), "C2061 board direct-move did not publish target dungeon Scene110");
        var runAfter = (await f.Raids.ReadRuntimeAsync(leader.Identity)).Run!;
        Check.Equal(100000593u, runAfter.Prepared.Dungeon);
        Check.True(runAfter.Entered);
    }

    // -------------------------------------------------------------------------
    // Packet & Asset Helpers
    // -------------------------------------------------------------------------

    private static byte[] BuildRaidCreate110Body(byte raidType, byte[] title, byte singleRaw, byte hardRaw,
        byte singleSubtypeRaw, byte roles, byte extra110)
        => new PacketWriter(1 + 4 + title.Length + 5)
            .U8(raidType).Block(title).U8(singleRaw).U8(hardRaw).U8(singleSubtypeRaw).U8(roles).U8(extra110)
            .Bytes();

    private static byte[] BuildRaidModify110Body(byte raidType, byte[] title, byte optionRaw, byte extra110)
        => new PacketWriter(1 + 4 + title.Length + 2)
            .U8(raidType).Block(title).U8(optionRaw).U8(extra110)
            .Bytes();

    private static byte[] BuildRaidSearchBody(byte[] title, byte roles)
        => new PacketWriter(13 + 4 + title.Length)
            .U8(0).U32(0).U8(0).U8(0).U8(0).U8(0).U8(roles)
            .U8(0).U8(0).U8(0)
            .Block(title)
            .Bytes();

    private static byte[] BuildEnterBody(uint dungeonId)
        => new PacketWriter(21)
            .U32(dungeonId).U8(0).U16(0).U8(0).U8(0).U16(ushort.MaxValue)
            .U32(0).U8(0).U32(0).U8(0)
            .Bytes();

    private static byte[] BuildMoveRoom110Body(byte x, byte y)
    {
        byte[] body = new byte[Client110DungeonPackets.MoveRoomRequestBytes]; // 118B
        body[0] = x;
        body[1] = y;
        return body;
    }

    private static byte[] BuildMoveRoom100Body(byte x, byte y)
    {
        byte[] body = new byte[100];
        body[0] = x;
        body[1] = y;
        return body;
    }

    private static byte[] BuildMonsterDeathBody(ushort actorKey, ushort ownerUid, int length)
    {
        byte[] body = new byte[length];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), actorKey);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4, 2), ownerUid);
        return body;
    }

    private static byte[] BuildRaidSubpartyCreate110(byte[] title)
        => new PacketWriter(23 + title.Length)
            .U8(0).U8(0).Block(title)
            .U8(4).U32(uint.MaxValue).U8(5).U16(0).U8(0).U8(0).U16(0)
            .U8(7)
            .U32(0xFFFF_FFFFu)
            .Bytes();

    private static byte[] BuildRaidSubpartyCreate100(byte[] title)
        => new PacketWriter(19 + title.Length)
            .U8(0).U8(0).Block(title)
            .U8(4).U32(uint.MaxValue).U8(5).U16(0).U8(0).U8(0).U16(0)
            .U8(7)
            .Bytes();

    private static LocalRaidMemberView MakeMemberView(ushort uid, string name) => new(
        uid, 1, LocalEntryPackets.EncodeCharacterName(name),
        new LocalRaidMemberPrefixView(0, 2, 100, 1, 0, 0, 0, 0, 0, 0, 0, 0),
        [],
        new LocalRaidMemberStatusView(0, 0, 0),
        [],
        new LocalRaidMemberTailView(0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0));

    private static LocalItemAsset MakeWornWeapon(ushort slot = 12) => new(
        Guid.NewGuid(),
        new LocalItemTemplate(WornWeaponTemplateId, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 1, ushort.MaxValue, HashA)
        {
            WeaponQualification = LocalWeaponQualification.None
        },
        1, 3, slot,
        new LocalItemAttributes(55555, 35),
        ImmutableArray.Create(new byte[119]),
        []);

    private static LocalItemAsset MakeTicketAsset(uint count) => new(
        Guid.NewGuid(),
        RaidSyntheticRewardCatalog.RewardTemplate(TicketTemplateId),
        count, 0, 57,
        new LocalItemAttributes(0, 0),
        ImmutableArray.Create(new byte[119]),
        []);

    private static LocalCharacterStats FullStats() => new(
        StatKeys.ToImmutableDictionary(key => key, key => key switch
        {
            "hp_max" or "mp_max" => 100L,
            "inventory_limit" => 100000L,
            _ => 1L
        }));

    private static async Task Until(Func<bool> predicate, string message, int ms = 1200)
    {
        long deadline = Environment.TickCount64 + ms;
        while (!predicate())
        {
            if (Environment.TickCount64 > deadline)
                throw new InvalidOperationException(message);
            await Task.Delay(5);
        }
    }

    // -------------------------------------------------------------------------
    // Synthetic Host / Game / Store Fixture
    // -------------------------------------------------------------------------

    private sealed record SeedCommand(ImmutableArray<IModuleState> States) : SessionCommand;
    private sealed record SeedOutcome(ImmutableArray<IModuleState> States) : IModuleOutcome
    {
        public string Status => "Seed";
        public ImmutableArray<IModuleState> StateChanges => States;
    }

    private sealed class SeedExecutor(ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is SeedCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.States)))
                : inner.ExecuteAsync(command, context, token);
    }

    private sealed class PassThroughHandler(string outcome) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult(outcome));
    }

    private sealed class DummyLifecycle : IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport, RouteContext context, CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport, GameSession session) => ValueTask.CompletedTask;
    }

    private sealed class PushSink
    {
        private readonly object _gate = new();
        private readonly List<WirePacket> _frames = [];

        public ValueTask SendAsync(byte[] raw, Func<bool>? guard, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (guard?.Invoke() == false)
                throw new LocalPlayerProjectionStaleException();
            var decoded = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
            lock (_gate) _frames.Add(decoded);
            return ValueTask.CompletedTask;
        }

        public bool Has(ushort opcode) { lock (_gate) return _frames.Any(p => p.Opcode == opcode); }
        public bool HasRaidAction(uint action) { lock (_gate) return _frames.Any(p => p.Opcode == 578 && p.Body.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(4, 4)) == action); }
        public WirePacket Last(ushort opcode) { lock (_gate) return _frames.Last(p => p.Opcode == opcode); }
        public List<WirePacket> Snapshot() { lock (_gate) return [.. _frames]; }
        public void Clear() { lock (_gate) _frames.Clear(); }
    }

    private sealed class TestPlayer(GameSession session, PushSink push, List<WirePacket> direct, RouteContext context)
    {
        public GameSession Session { get; } = session;
        public PushSink Push { get; } = push;
        public List<WirePacket> Direct { get; } = direct;
        public RouteContext Context { get; } = context;
        public LocalPlayerIdentity Identity { get; set; } = null!;

        public void ClearAll()
        {
            Push.Clear();
            Direct.Clear();
        }
    }

    private sealed class RaidCatalog : ILocalRaidLobbyCatalog
    {
        public LocalRaidLobbyDefinition Rules { get; }
        public ImmutableArray<LocalRaidLobbyDefinition> Lobbies => [Rules];
        public LocalRaidLobbyDefinition? Get(byte raidType) => raidType == Rules.RaidType ? Rules : null;

        public RaidCatalog(byte raidType)
        {
            ushort town = raidType == 7 ? (ushort)98 : (ushort)83;
            byte baseChannel = raidType == 7 ? (byte)76 : (byte)67;
            Rules = new LocalRaidLobbyDefinition(
                raidType, baseChannel, 95, 8935,
                new LocalTownPoint(town, 1, 820, 200, 5),
                new LocalTownPoint(town, 2, 900, 260, 5),
                767, 768, 1, 16, true, false, HashA)
            {
                MaximumParties = 4,
                NormalEntryCosts = [new(TicketTemplateId, 1)],
                SingleEntryCosts = [new(TicketTemplateId, 1)]
            };
        }
    }

    private sealed class RaidTowns(ushort town) : ILocalTownRoutes
    {
        public bool IsRoom(ushort t, ushort area) => false;
        public bool AllowsPosition(ushort t, ushort area, byte level, ushort x, ushort y)
            => t == town && area is 1 or 2 && x <= 2000 && y <= 1000;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level)
            => from.Town == to.Town;
        public LocalTownPoint? RoomExit(ushort t, ushort area, byte level) => null;
    }

    private sealed class RaidMemoryStore : ILocalEntryStore, ILocalAssetsStore, ILocalRaidSharedAdmissionStore, ILocalRaidRewardStore
    {
        private readonly object _gate = new();
        private readonly Dictionary<Guid, LocalAccountSnapshot> _accounts = [];
        private readonly Dictionary<Guid, LocalAssetsSnapshot> _assets = [];
        private readonly List<LocalRaidRewardEntitlement> _entitlements = [];

        public void Put(LocalAccountSnapshot account, LocalAssetsSnapshot assets)
        {
            lock (_gate)
            {
                _accounts[account.OwnerGuid] = account;
                _assets[account.OwnerGuid] = assets;
            }
        }

        public void AddEntitlement(LocalRaidRewardEntitlement entitlement)
        {
            lock (_gate) _entitlements.Add(entitlement);
        }

        public Task InitializeLocalEntryAsync(CancellationToken token) => Task.CompletedTask;

        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token)
        {
            lock (_gate)
            {
                var acc = _accounts[owner];
                if (acc.Epoch != epoch) throw new LocalEntryLeaseException();
                return Task.FromResult(acc);
            }
        }

        public Task<bool> IsLocalEntryCurrentAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            lock (_gate)
            {
                return Task.FromResult(_accounts.TryGetValue(expected.OwnerGuid, out var actual)
                    && actual.Account == expected.Account
                    && actual.Epoch == expected.Epoch
                    && actual.Phase == expected.Phase
                    && actual.Selected?.Id == expected.Selected?.Id
                    && actual.Selected?.Revision == expected.Selected?.Revision
                    && actual.AssetRevision == expected.AssetRevision);
            }
        }

        public Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            lock (_gate)
            {
                if (!_accounts.TryGetValue(expected.OwnerGuid, out var actual)
                    || actual.Account != expected.Account
                    || actual.Epoch != expected.Epoch
                    || actual.Phase != expected.Phase
                    || actual.Selected?.Id != expected.Selected?.Id
                    || actual.Selected?.Revision != expected.Selected?.Revision)
                    throw new LocalEntryLeaseException();
                return Task.CompletedTask;
            }
        }

        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected, string name, LocalCharacterTemplate template, uint created, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected, LocalAccountSnapshot next, bool releaseOwner, CancellationToken token) => throw new NotSupportedException();
        public Task ReleaseOwnerAsync(Guid owner, CancellationToken token) => Task.CompletedTask;

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            lock (_gate)
            {
                var acc = _accounts[expected.OwnerGuid];
                if (acc.Epoch != expected.Epoch || acc.Selected?.Id != expected.Selected?.Id)
                    throw new LocalEntryLeaseException();
                return Task.FromResult(_assets[expected.OwnerGuid]);
            }
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => throw new NotSupportedException();

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(
            LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next, CancellationToken token)
        {
            lock (_gate)
            {
                long nextRev = checked(before.Revision + 1);
                var materialized = next with
                {
                    Revision = nextRev,
                    Receipts = next.Receipts.ToImmutableDictionary(
                        p => p.Key, p => p.Value.Revision == 0 ? p.Value with { Revision = nextRev } : p.Value)
                };
                var proposedAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, character, materialized);
                return ValueTask.FromResult<IPreparedLocalAssetsWrite>(
                    new AssetsWrite(this, proposedAccount, materialized));
            }
        }

        public ValueTask<IPreparedLocalRaidSharedAdmissionWrite> PrepareSharedRaidAdmissionAsync(
            LocalRaidSharedAdmissionRequest request, CancellationToken token)
            => PrepareSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRules.Plan(request, token), token);

        public ValueTask<IPreparedLocalRaidSharedAdmissionWrite> PrepareSharedRaidAdmissionAsync(
            LocalRaidSharedAdmissionPlan plan, CancellationToken token)
        {
            var prepared = ImmutableArray.CreateBuilder<LocalRaidSharedAdmissionPreparedMember>(plan.Debits.Length);
            for (int i = 0; i < plan.Debits.Length; i++)
            {
                var debit = plan.Debits[i];
                var before = debit.Member.BeforeAssets;
                long nextRev = checked(before.Revision + 1);
                string key = LocalRaidSharedAdmissionRules.Key(plan.Receipt.Scope);
                var materialized = debit.Assets with
                {
                    Revision = nextRev,
                    Receipts = debit.Assets.Receipts.SetItem(key, debit.Assets.Receipts[key] with { Revision = nextRev })
                };
                var proposedAcc = LocalAssetsRules.ProposedGameplayAccount(
                    debit.Member.ExpectedAccount, before, debit.Member.ExpectedAccount.Selected!, materialized);
                prepared.Add(new LocalRaidSharedAdmissionPreparedMember(debit.Member.Identity, proposedAcc, materialized));
            }
            return ValueTask.FromResult<IPreparedLocalRaidSharedAdmissionWrite>(
                new AdmissionWrite(this, plan.Receipt, prepared.ToImmutable()));
        }

        public Task<LocalRaidSharedAdmissionReceipt?> ReadSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request, CancellationToken token)
            => Task.FromResult<LocalRaidSharedAdmissionReceipt?>(null);

        public Task<bool> HasPendingRaidRewardAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            lock (_gate)
                return Task.FromResult(_entitlements.Any(e => e.Account == expected.Account && e.Uid == expected.Selected?.Id && LocalRaidRewardRules.HasPending(e)));
        }

        public Task<ImmutableArray<LocalRaidRewardEntitlement>> ReadSharedRaidRewardsAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            lock (_gate)
                return Task.FromResult(_entitlements
                    .Where(e => e.Account == expected.Account && e.Uid == expected.Selected?.Id && LocalRaidRewardRules.HasPending(e))
                    .ToImmutableArray());
        }

        public ValueTask<IPreparedLocalAssetsWrite> PrepareSharedRaidRewardClaimAsync(LocalRaidRewardClaim claim, CancellationToken token)
        {
            long nextRev = checked(claim.Before.Revision + 1);
            var items = claim.Assets.Items
                .Select(item => item.InstanceId == Guid.Empty ? item with { InstanceId = Guid.NewGuid() } : item)
                .ToImmutableArray();
            var materialized = claim.Assets with { Revision = nextRev, Items = items };
            var pendingReceipt = materialized.Receipts[claim.ReceiptKey];
            var grants = LocalReceiptChanges.MaterializedGrants(pendingReceipt, materialized, LocalAssetMutations.Granted(claim.Before, materialized));
            materialized = materialized with
            {
                Receipts = materialized.Receipts.SetItem(claim.ReceiptKey, pendingReceipt with { Revision = nextRev, Grants = grants })
            };
            var proposedAcc = LocalAssetsRules.ProposedGameplayAccount(claim.Account, claim.Before, claim.Account.Selected!, materialized);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(
                new RewardClaimWrite(this, claim.Account.OwnerGuid, claim.Entitlement.RaidId, claim.StageIndex, proposedAcc, materialized));
        }

        public ValueTask<IPreparedLocalRaidRewardCompletion> PrepareSharedRaidCompletionAsync(LocalRaidRewardCompletionRequest request, CancellationToken token)
            => throw new NotSupportedException();
        public Task<LocalRaidRewardCompletion?> ReadSharedRaidCompletionAsync(Guid raidId, byte stageIndex, CancellationToken token)
            => throw new NotSupportedException();
        public ValueTask<IPreparedLocalRaidAttemptClose> PrepareSharedRaidFailureAsync(LocalRaidSharedRuntime runtime, CancellationToken token)
            => throw new NotSupportedException();
        public Task<string?> ReadSharedRaidFailureAsync(LocalRaidSharedRuntime runtime, CancellationToken token)
            => throw new NotSupportedException();

        private sealed class AssetsWrite(RaidMemoryStore owner, LocalAccountSnapshot acc, LocalAssetsSnapshot stk) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => acc;
            public LocalAssetsSnapshot ProposedAssets => stk;
            public void Commit() { owner.Put(acc, stk); }
            public void Dispose() { }
        }

        private sealed class AdmissionWrite(RaidMemoryStore owner, LocalRaidSharedAdmissionReceipt receipt,
            ImmutableArray<LocalRaidSharedAdmissionPreparedMember> members) : IPreparedLocalRaidSharedAdmissionWrite
        {
            public LocalRaidSharedAdmissionReceipt Receipt => receipt;
            public bool Replay => false;
            public ImmutableArray<LocalRaidSharedAdmissionPreparedMember> Members => members;
            public void Commit()
            {
                foreach (var m in members)
                    owner.Put(m.Account, m.Assets);
            }
            public void Dispose() { }
        }

        private sealed class RewardClaimWrite(RaidMemoryStore owner, Guid sessionId, Guid raidId, byte phase,
            LocalAccountSnapshot acc, LocalAssetsSnapshot stk) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => acc;
            public LocalAssetsSnapshot ProposedAssets => stk;
            public void Commit()
            {
                lock (owner._gate)
                {
                    owner._accounts[sessionId] = acc;
                    owner._assets[sessionId] = stk;
                    int idx = owner._entitlements.FindIndex(e => e.RaidId == raidId);
                    if (idx >= 0)
                    {
                        var ent = owner._entitlements[idx];
                        owner._entitlements[idx] = phase == byte.MaxValue
                            ? ent with { RetryClaimed = true }
                            : ent with { ClaimedPhases = ent.ClaimedPhases.Add(phase) };
                    }
                }
            }
            public void Dispose() { }
        }
    }

    private sealed class MemoryRewardCompletionWrite(LocalRaidRewardCompletion completion) : IPreparedLocalRaidRewardCompletion
    {
        public LocalRaidRewardCompletion Completion => completion;
        public bool Replay => false;
        public void Commit() { }
        public void Dispose() { }
    }

    private sealed class GuideRewardCatalog(StageProgram program) : ILocalRaidSourceRewardCatalog
    {
        public LocalRaidRewardSource Get(byte raidType) => Get(raidType, LocalRaidMode.Normal);

        public LocalRaidRewardSource Get(byte raidType, LocalRaidMode mode) => new(
            raidType, program.Source, new('E', 64),
            new LocalRaidRewardResetPolicy("guide-policy", "guide-evidence", 1, 2, 6, DayOfWeek.Saturday, true, false),
            [new LocalRaidRewardPhase(0, 1, LocalRaidRewardCountScope.Cumulative, [], [],
                [new LocalRaidRewardPool("guide-pool", LocalRaidRewardAudience.EveryEligibleMember,
                    [new LocalRaidRewardRow(0, "squad_item", -1, 1, 999, [], "guide-row")])],
                "guide-evidence")],
            null)
        {
            Mode = mode,
            Retry = new(TicketTemplateId, 1)
        };

        public LocalGiftBoxDefinition GetBooster(uint id) => new(RaidSyntheticRewardCatalog.RewardTemplate(id), -1, [])
        {
            RandomUse = true,
            RandomPools = [new(1, [new(1, new(502, 2, RaidSyntheticRewardCatalog.RewardTemplate(502))),
                                   new(1, new(503, 3, RaidSyntheticRewardCatalog.RewardTemplate(503)))])]
        };
    }

    private sealed class SyntheticClock : TimeProvider
    {
        public long Tick = 1000;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Tick;
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 11, 24, 0, 0, 0, TimeSpan.Zero).AddMilliseconds(Tick);
    }

    private sealed class GuideRuntimeSource : ILocalRaidSharedRuntimeServices
    {
        public const uint DungeonId = 101u;
        private readonly SyntheticClock _clock = new();
        private readonly byte _raidType;
        private readonly StageProgram _program;
        private readonly LocalRaidDungeonDefinition _dungeon;

        public TimeProvider Time => _clock;

        public GuideRuntimeSource(byte raidType)
        {
            _raidType = raidType;
            var at = new StageSourceSpan("guide-110cn.etc", 1, 100, new('E', 64));
            var hp = new StageSymbol(2, "GUIDE DGN HP");
            var dgn = new StageDungeonDefinition(new((int)DungeonId), null, new(hp, 5), StageDungeonState.Open, 1, null, null, null, null, at);
            var stage = new StageDefinition(0, "guide", new("guide.img", 0), null, [dgn], [], [], [], [], [], [], at);
            var src = new StageResourceIdentity(at.ResourcePath, new('1', 64), new('2', 64), at.ResourcePath + ".symbol", new('3', 64), new('4', 64))
            {
                Archive = new(new('5', 64), 123)
            };
            ushort town = raidType == 7 ? (ushort)98 : (ushort)83;
            ImmutableArray<StageRawRow> ozmaSanityRaw = raidType == 7 ? BuildOzmaSanityRaw(at) : [];
            _program = new StageProgram(
                raidType, src,
                ImmutableDictionary<string, StageSymbol>.Empty.Add(hp.Name, hp),
                new StageCommonConfiguration(1, [1800], null, 0, 0, [0, 0, 0, 0], null, 1, 1, 1, [town, 2], 300, []),
                new StageSpecialConfiguration(null, [], [], ozmaSanityRaw, [], []),
                [stage], [])
            {
                Mode = LocalRaidMode.Guide,
                ModeEntryCosts = [new(TicketTemplateId, 1)]
            };

            var start = new LocalDungeonRoom(0, 0, 1001, []) { Gates = 1 };
            var boss = new LocalDungeonRoom(1, 0, 1002, [new(2001, 100, 3) { BlocksRoom = true }]) { Gates = 4 };
            _dungeon = new LocalRaidDungeonDefinition(
                raidType, 0, DungeonId, new('9', 64),
                new LocalDungeonDefinition(DungeonId, 95, 0, 1, 0, start)
                {
                    Rooms = [start, boss],
                    ResourceHash = new('8', 64),
                    UsesOrdinaryRewards = false,
                    UsesOrdinaryMonsterDrops = false,
                    DisableExperience = true,
                    EntryFatigueCost = 0,
                    RoomFatigueCost = 0
                }, null)
            {
                Mode = LocalRaidMode.Guide,
                CoinLimit = 3
            };
        }

        public StageProgram GetProgram(byte raidType) => GetProgram(raidType, LocalRaidMode.Normal);
        public StageProgram GetProgram(byte raidType, LocalRaidMode mode)
            => raidType == _raidType && mode == LocalRaidMode.Guide ? _program : throw new InvalidDataException("Unsupported guide program");

        public LocalRaidDungeonDefinition GetDungeon(byte raidType, byte stageIndex, uint dungeon)
            => GetDungeon(raidType, LocalRaidMode.Normal, stageIndex, dungeon);
        public LocalRaidDungeonDefinition GetDungeon(byte raidType, LocalRaidMode mode, byte stageIndex, uint dungeon)
            => raidType == _raidType && mode == LocalRaidMode.Guide && dungeon == DungeonId ? _dungeon : throw new InvalidDataException("Unsupported guide dungeon");

        public bool Supports(LocalRaidSharedRuntimeEventKind kind, StageProgram program, LocalRaidDungeonDefinition? dungeon)
            => program == _program;

        public LocalRaidMechanicsPlanner CreatePlanner(LocalRaidSharedPlanningContext c)
            => new(c.Program, c.Stage, c.Mechanics, c.EvidenceId, c.TimestampFrequency, c.Utc.ToUnixTimeSeconds());

        public ImmutableArray<StageOwnerFact> Facts(LocalRaidSharedPlanningContext c) => c.Kind switch
        {
            LocalRaidSharedRuntimeEventKind.Activation => [new StageActivationFact()],
            LocalRaidSharedRuntimeEventKind.Enter => [new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered, new((int)DungeonId))],
            LocalRaidSharedRuntimeEventKind.MapEntered => [new StageOwnerMapEntered(new(checked((int)c.ProposedRun!.Room.MapId)))],
            LocalRaidSharedRuntimeEventKind.Clear => [new StageOwnerSymbolValue(_program.Stages[0].Dungeons[0].HpBinding!.Symbol, 0),
                                                      new StageOwnerDungeonOccurrence(StageDungeonEventKind.Cleared, new((int)DungeonId))],
            LocalRaidSharedRuntimeEventKind.Revival or LocalRaidSharedRuntimeEventKind.Clock => [new StageClockFact()],
            LocalRaidSharedRuntimeEventKind.Return when c.BeforeRun is { Cleared: true } => [new StageClockFact()],
            _ => []
        };

        public bool Consumes(StageRuntimeRequest r) => true;

        public LocalRaidSharedSourceMaterialization MaterializeExternal(LocalRaidSharedPlanningContext c, StageExecutionPlan p, LocalRaidMechanicsSnapshot m)
        {
            var runs = LocalRaidSharedSourceServices.Runs(c);
            if (c.Kind == LocalRaidSharedRuntimeEventKind.Activation)
            {
                m = m with
                {
                    SharedSource = new LocalRaidSharedSourceSnapshot(p.Scope, 0, c.Tick, c.Tick + 1800_000, null, null, null,
                        ImmutableDictionary<Guid, ImmutableArray<OzmaDomainEffect>>.Empty) { PreparationStarted = true }
                };
            }
            if (c.Kind == LocalRaidSharedRuntimeEventKind.Return && c.BeforeRun is { Cleared: true })
            {
                return new(p.After with { Cleared = true }, m, runs, LocalRaidSharedRuntimePhase.Ended,
                    [new LocalRaidSharedPhaseEffect(p.Scope, c.EvidenceId, null, c.Tick),
                     new LocalRaidSharedEndedEffect(p.Scope, c.EvidenceId, LocalRaidSharedEndReason.Completed)]);
            }
            return new(p.After, m, runs, LocalRaidSharedRuntimePhase.Running, []);
        }

        internal static ImmutableArray<StageRawRow> BuildOzmaSanityRaw(StageSourceSpan span)
        {
            static StageRawRow Row(string tag, StageSourceSpan s, params int[] values)
                => new(tag, values.Select(v => (StageRawAtom)new StageRawInteger(v, v.ToString(), s.StartLine)).ToImmutableArray(), s);

            return
            [
                Row("SANITY GAUGE", span),
                Row("START", span, 100),
                Row("START MAX", span, 100),
                Row("LIMIT EXPAND MAX", span, 150),
                Row("THRONE OF THE CHAOS ENTER LIMIT", span, 100),
                Row("RETURN VILLAGE", span, 30),
                Row("REVIVAL COIN", span, 50),
                Row("EGO IN CHAOS MAP CLEAR", span, 20),
                Row("SANITY HEAL BUFF", span, 5, 1, 10),
                Row("SANITY HEAL BUFF ALWAYS", span, 5, 1),
                Row("EGO IN CHAOS MAP TIME", span, 30),
                Row("SPECIAL EGO IN CHAOS MAP TIME", span, 30),
                Row("EGO IN CHAOS MAP RETURN MERCY TIME", span, 5),
                Row("EGO IN VICTIM MONSTER INDEX", span, 1),
                Row("EGO OUT VICTIM MONSTER INDEX", span, 2),
                Row("SPECIAL EGO IN VICTIM MONSTER INDEX", span, 3),
                Row("SANITY HEAL BUFF GUIDE", span, 5, 1, 10),
                Row("SANITY HEAL BUFF ALWAYS GUIDE", span, 5, 1),
                Row("/SANITY GAUGE", span)
            ];
        }

        public long? NextDue(LocalRaidSharedRuntime runtime) => null;
    }

    private sealed class NormalLobbyRuntimeSource : ILocalRaidSharedRuntimeServices
    {
        private readonly SyntheticClock _clock = new();
        private readonly byte _raidType;
        private readonly StageProgram _program;
        private readonly LocalRaidDungeonDefinition _dungeon;

        public TimeProvider Time => _clock;

        public NormalLobbyRuntimeSource(byte raidType)
        {
            _raidType = raidType;
            var at = new StageSourceSpan("normal-110cn.etc", 1, 100, new('E', 64));
            var hp = new StageSymbol(2, "NORMAL DGN HP");
            var dgn = new StageDungeonDefinition(new(101), null, new(hp, 5), StageDungeonState.Open, 1, null, null, null, null, at);
            var stage = new StageDefinition(0, "normal", new("normal.img", 0), null, [dgn], [], [], [], [], [], [], at);
            var src = new StageResourceIdentity(at.ResourcePath, new('1', 64), new('2', 64), at.ResourcePath + ".symbol", new('3', 64), new('4', 64))
            {
                Archive = new(new('5', 64), 123)
            };
            ushort town = raidType == 7 ? (ushort)98 : (ushort)83;
            _program = new StageProgram(
                raidType, src,
                ImmutableDictionary<string, StageSymbol>.Empty.Add(hp.Name, hp),
                new StageCommonConfiguration(1, [1800], null, 0, 0, [0, 0, 0, 0], null, 16, 4, 1, [town, 2], 300, []),
                new StageSpecialConfiguration(null, [], [], [], [], []),
                [stage], []);
            var room = new LocalDungeonRoom(0, 0, 1001, [new(2001, 100, 3)]);
            _dungeon = new LocalRaidDungeonDefinition(
                raidType, 0, 101u, new('9', 64),
                new LocalDungeonDefinition(101u, 95, 0, 0, 0, room)
                {
                    Rooms = [room],
                    ResourceHash = new('8', 64),
                    UsesOrdinaryRewards = false,
                    UsesOrdinaryMonsterDrops = false,
                    EntryFatigueCost = 0,
                    RoomFatigueCost = 0
                }, null)
            { CoinLimit = 3 };
        }

        public StageProgram GetProgram(byte raidType) => raidType == _raidType ? _program : throw new InvalidDataException("Unsupported normal program");
        public LocalRaidDungeonDefinition GetDungeon(byte raidType, byte stageIndex, uint dungeon) => _dungeon;
        public bool Supports(LocalRaidSharedRuntimeEventKind kind, StageProgram program, LocalRaidDungeonDefinition? dungeon) => program == _program;
        public LocalRaidMechanicsPlanner CreatePlanner(LocalRaidSharedPlanningContext c) => new(c.Program, c.Stage, c.Mechanics, c.EvidenceId, c.TimestampFrequency, c.Utc.ToUnixTimeSeconds());
        public ImmutableArray<StageOwnerFact> Facts(LocalRaidSharedPlanningContext c) => c.Kind switch
        {
            LocalRaidSharedRuntimeEventKind.Activation => [new StageActivationFact()],
            LocalRaidSharedRuntimeEventKind.Enter => [new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered, new(checked((int)c.ProposedRun!.Prepared.Dungeon)))],
            LocalRaidSharedRuntimeEventKind.MapEntered => [new StageOwnerMapEntered(new(checked((int)c.ProposedRun!.Room.MapId)))],
            LocalRaidSharedRuntimeEventKind.Revival or LocalRaidSharedRuntimeEventKind.Clock => [new StageClockFact()],
            _ => []
        };
        public bool Consumes(StageRuntimeRequest r) => true;
        public LocalRaidSharedSourceMaterialization MaterializeExternal(LocalRaidSharedPlanningContext c, StageExecutionPlan p, LocalRaidMechanicsSnapshot m)
        {
            if (c.Kind == LocalRaidSharedRuntimeEventKind.Activation)
                m = m with
                {
                    SharedSource = new LocalRaidSharedSourceSnapshot(p.Scope, 0, c.Tick, c.Tick + 1800_000, null, null, null,
                        ImmutableDictionary<Guid, ImmutableArray<OzmaDomainEffect>>.Empty) { PreparationStarted = true }
                };
            return new(p.After, m, LocalRaidSharedSourceServices.Runs(c), LocalRaidSharedRuntimePhase.Running, []);
        }
        public long? NextDue(LocalRaidSharedRuntime runtime) => null;
    }

    private sealed class OzmaBoardRuntimeSource : ILocalRaidSharedRuntimeServices
    {
        private readonly SyntheticClock _clock = new();
        private readonly StageProgram _program;
        private readonly Dictionary<uint, LocalRaidDungeonDefinition> _dungeons;

        public TimeProvider Time => _clock;

        public OzmaBoardRuntimeSource()
        {
            var at = new StageSourceSpan("ozma-board-110cn.etc", 1, 100, new('E', 64));
            var hp1 = new StageSymbol(2, "OZMA AREA 592 HP");
            var hp2 = new StageSymbol(3, "OZMA AREA 593 HP");
            var dgn592 = new StageDungeonDefinition(new(100000592), "area", new(hp1, 5), StageDungeonState.Open, 1, null, null, null, null, at);
            var dgn593 = new StageDungeonDefinition(new(100000593), "area", new(hp2, 5), StageDungeonState.Open, 1, null, null, null, null, at);
            var stage = new StageDefinition(0, "ozma-phase1", new("ozma.img", 0), null, [dgn592, dgn593], [], [], [], [], [], [], at);
            var src = new StageResourceIdentity(at.ResourcePath, new('1', 64), new('2', 64), at.ResourcePath + ".symbol", new('3', 64), new('4', 64))
            {
                Archive = new(new('5', 64), 123)
            };
            _program = new StageProgram(
                7, src,
                ImmutableDictionary<string, StageSymbol>.Empty.Add(hp1.Name, hp1).Add(hp2.Name, hp2),
                new StageCommonConfiguration(1, [1800], null, 0, 0, [0, 0, 0, 0], null, 12, 4, 1, [98, 2], 300, []),
                new StageSpecialConfiguration(null, [], [], GuideRuntimeSource.BuildOzmaSanityRaw(at), [], []),
                [stage], []);

            var room592 = new LocalDungeonRoom(0, 0, 100002250, [new(2001, 100, 3)]);
            var room593 = new LocalDungeonRoom(0, 0, 100002255, [new(2002, 100, 3)]);
            _dungeons = new Dictionary<uint, LocalRaidDungeonDefinition>
            {
                [100000592u] = new(7, 0, 100000592u, new('9', 64),
                    new LocalDungeonDefinition(100000592u, 100, 0, 0, 0, room592)
                    {
                        Rooms = [room592], ResourceHash = new('8', 64),
                        UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false,
                        DisableExperience = true,
                        EntryFatigueCost = 0, RoomFatigueCost = 0
                    }, null) { CoinLimit = 3 },
                [100000593u] = new(7, 0, 100000593u, new('7', 64),
                    new LocalDungeonDefinition(100000593u, 100, 0, 0, 0, room593)
                    {
                        Rooms = [room593], ResourceHash = new('6', 64),
                        UsesOrdinaryRewards = false, UsesOrdinaryMonsterDrops = false,
                        DisableExperience = true,
                        EntryFatigueCost = 0, RoomFatigueCost = 0
                    }, null) { CoinLimit = 3 }
            };
        }

        public StageProgram GetProgram(byte raidType) => raidType == 7 ? _program : throw new InvalidDataException("Unsupported program");
        public LocalRaidDungeonDefinition GetDungeon(byte raidType, byte stageIndex, uint dungeon) => _dungeons[dungeon];
        public bool Supports(LocalRaidSharedRuntimeEventKind kind, StageProgram program, LocalRaidDungeonDefinition? dungeon) => program == _program;
        public LocalRaidMechanicsPlanner CreatePlanner(LocalRaidSharedPlanningContext c) => new(c.Program, c.Stage, c.Mechanics, c.EvidenceId, c.TimestampFrequency, c.Utc.ToUnixTimeSeconds());
        public ImmutableArray<StageOwnerFact> Facts(LocalRaidSharedPlanningContext c) => c.Kind switch
        {
            LocalRaidSharedRuntimeEventKind.Activation => [new StageActivationFact()],
            LocalRaidSharedRuntimeEventKind.Enter => [new StageOwnerDungeonOccurrence(StageDungeonEventKind.Entered, new(checked((int)c.ProposedRun!.Prepared.Dungeon)))],
            LocalRaidSharedRuntimeEventKind.MapEntered => [new StageOwnerMapEntered(new(checked((int)c.ProposedRun!.Room.MapId)))],
            LocalRaidSharedRuntimeEventKind.Revival or LocalRaidSharedRuntimeEventKind.Clock => [new StageClockFact()],
            _ => []
        };
        public bool Consumes(StageRuntimeRequest r) => true;
        public LocalRaidSharedSourceMaterialization MaterializeExternal(LocalRaidSharedPlanningContext c, StageExecutionPlan p, LocalRaidMechanicsSnapshot m)
        {
            if (c.Kind == LocalRaidSharedRuntimeEventKind.Activation)
                m = m with
                {
                    SharedSource = new LocalRaidSharedSourceSnapshot(p.Scope, 0, c.Tick, c.Tick + 1800_000, null, null, null,
                        ImmutableDictionary<Guid, ImmutableArray<OzmaDomainEffect>>.Empty) { PreparationStarted = true }
                };
            return new(p.After, m, LocalRaidSharedSourceServices.Runs(c), LocalRaidSharedRuntimePhase.Running, []);
        }
        public long? NextDue(LocalRaidSharedRuntime runtime) => null;
    }

    private sealed class RaidHostFixture : IAsyncDisposable
    {
        public LocalPlayerConnections Players { get; } = new(8);
        public RaidCatalog Catalog { get; }
        public RaidMemoryStore Store { get; } = new();
        public LocalRaidRecruiting Raids { get; }
        public LocalRaidRecruitDelivery Delivery { get; }
        public LocalRaidSharedAdmissionCoordinator Admission { get; }
        public LocalRaidSharedRevivalCoordinator Revival { get; }
        public LocalRaidSharedModule SharedModule { get; }
        public LocalRaidRewardsModule RewardsModule { get; }
        public IReadOnlyDictionary<RouteKey, IFrameHandler> Routes { get; }
        public LocalChannelKind ChannelKind { get; }
        public byte ChannelId { get; }
        public bool Client110Bridge { get; }
        private readonly RaidTowns _towns;
        private readonly List<TestPlayer> _players = [];

        public RaidHostFixture(LocalChannelKind kind, byte raidType, bool client110Bridge, ILocalRaidSharedRuntimeServices? runtimeServices = null)
        {
            ChannelKind = kind;
            ChannelId = LocalRaidLobbyRules.ChannelType(kind);
            Client110Bridge = client110Bridge;
            Catalog = new RaidCatalog(raidType);
            _towns = new RaidTowns(Catalog.Rules.RecruitingPoint.Town);
            Raids = new LocalRaidRecruiting(Catalog, Players, 8, 8, runtimeServices);
            Delivery = new LocalRaidRecruitDelivery(Players, Raids, new DummyLifecycle(), 32, TimeSpan.FromSeconds(2));
            Admission = new LocalRaidSharedAdmissionCoordinator(Raids, Store, Store, Store, 4);
            Revival = new LocalRaidSharedRevivalCoordinator(Raids, Store, Store, 4);
            SharedModule = new LocalRaidSharedModule(Raids, Delivery, Admission, Revival);
            RewardsModule = new LocalRaidRewardsModule(Delivery);

            // Compose the production route chain: Base -> LocalRaidModule -> LocalRaidSharedModule -> LocalRaidRecruitDelivery -> LocalRaidRewardsModule
            var baseRoutes = new ushort[] { 12, 13, 15, 16, 35, 37, 39, 40, 41, 42, 45, 72, 117 }
                .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(
                    new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, op),
                    new PassThroughHandler(op == 35 ? "LocalEntryRaidMovementObserved" : "Inner")));

            IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> chain = LocalRaidModule.Routes(baseRoutes, Delivery);
            chain = SharedModule.Routes(chain);
            chain = Delivery.Routes(chain);
            chain = RewardsModule.Routes(chain);
            Routes = chain.ToDictionary(pair => pair.Key, pair => pair.Value);
        }

        public async Task<TestPlayer> AddPlayerAsync(int number, bool withWornWeapon, uint ticketCount, long coinCount)
        {
            var entryExec = new LocalEntryExecutor(Store, null!, _towns, null, null, Catalog);
            ICommandExecutor exec = new SeedExecutor(entryExec);
            exec = new LocalRaidExecutor(Store, Catalog, exec, Store, Raids);
            exec = new LocalRaidSharedPlayerExecutor(Store, Store, Raids, exec, _towns, Catalog);
            exec = new LocalRaidRewardClaimExecutor(Store, Store, Store, exec);

            var session = new GameSession(16, exec);
            var push = new PushSink();
            var direct = new List<WirePacket>();
            var ctx = new RouteContext(
                session,
                (raw, _) =>
                {
                    direct.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = ChannelId,
                Players = Players,
                Client110Bridge = Client110Bridge,
                NativeChannelInformation = true,
                NativePartyNotices = true,
                NativeTownProfile140 = true
            };

            var p = new TestPlayer(session, push, direct, ctx);
            _players.Add(p);

            var startPoint = Catalog.Rules.RecruitingPoint;
            var character = new LocalCharacter(
                checked((ushort)(100 + number)), 0, "RAIDP" + number, 2, 100, 0, 0,
                FullStats(), startPoint.Town, startPoint.Area, startPoint.X, startPoint.Y, startPoint.Direction, 0, HashA)
            {
                Gameplay = new([], new(0, 0, 0, 1, 156, 156, 0, 100, 100),
                    LocalQuestState.Empty with { Cleared = LocalQuestState.Empty.Cleared.Add(Catalog.Rules.RequiredQuest, 1) }, true)
            };

            var account = new LocalAccountSnapshot("cloud:" + (100 + number), session.Id, 1, LocalEntryPhase.TownReady, [character], character);
            var baseAssets = new LocalAssetsSnapshot(session.Id, 1, character.Id, 0, []) { Coin = coinCount };
            var items = new List<LocalItemAsset>();
            if (withWornWeapon) items.Add(MakeWornWeapon(slot: 12));
            if (ticketCount > 0) items.Add(MakeTicketAsset(ticketCount));
            var assets = LocalItemRules.WithItems(baseAssets, items) with { Revision = baseAssets.Revision + 1 };
            account = LocalAssetsRules.ProposedGameplayAccount(account, baseAssets, character, assets);
            LocalAssetsRules.Validate(assets, account);
            Store.Put(account, assets);

            var channel = new LocalChannelState(ChannelKind, true, startPoint) { SelectionGeneration = 1 };
            await session.SubmitAsync(new SeedCommand([account, assets, channel, LocalDungeonState.Empty]));

            Players.Register(session);
            var binding = Players.BindAuthenticated(session, TransportKind.Game, account.Account, ChannelId, push.SendAsync, () => { });
            Players.Admit(binding);
            Players.TryGetIdentity(session, out var identity);
            p.Identity = identity;

            // Trigger initial Delivery registration and baseline N577
            await SendAsync(p, 35, new PacketWriter(7).U16(startPoint.X).U16(startPoint.Y).U8(startPoint.Direction).U16(0).Bytes(), 0);
            await Until(() => p.Push.Has(LocalRaidPackets.ListOpcode), "initial raid list baseline missing");
            p.ClearAll();
            return p;
        }

        public async Task<TestPlayer> ReconnectSamePlayerAsync(TestPlayer prior, bool client110Bridge)
        {
            var priorAcc = prior.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var priorChar = priorAcc.Selected!;
            var entryExec = new LocalEntryExecutor(Store, null!, _towns, null, null, Catalog);
            ICommandExecutor exec = new SeedExecutor(entryExec);
            exec = new LocalRaidExecutor(Store, Catalog, exec, Store, Raids);
            exec = new LocalRaidSharedPlayerExecutor(Store, Store, Raids, exec, _towns, Catalog);
            exec = new LocalRaidRewardClaimExecutor(Store, Store, Store, exec);

            var session = new GameSession(16, exec);
            var push = new PushSink();
            var direct = new List<WirePacket>();
            var ctx = new RouteContext(
                session,
                (raw, _) =>
                {
                    direct.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = ChannelId,
                Players = Players,
                Client110Bridge = client110Bridge,
                NativeChannelInformation = true,
                NativePartyNotices = true,
                NativeTownProfile140 = true
            };

            var reconnected = new TestPlayer(session, push, direct, ctx);
            _players.Add(reconnected);

            var startPoint = Catalog.Rules.RecruitingPoint;
            var reconnectedChar = priorChar with { Weapon = null, Worn = [] };
            var account = new LocalAccountSnapshot(priorAcc.Account, session.Id, 2, LocalEntryPhase.TownReady, [reconnectedChar], reconnectedChar);
            var assets = new LocalAssetsSnapshot(session.Id, 2, reconnectedChar.Id, reconnectedChar.Revision, []);
            LocalAssetsRules.Validate(assets, account);
            Store.Put(account, assets);

            var channel = new LocalChannelState(ChannelKind, true, startPoint) { SelectionGeneration = 1 };
            await session.SubmitAsync(new SeedCommand([account, assets, channel, LocalDungeonState.Empty]));

            Players.Register(session);
            var binding = Players.BindAuthenticated(session, TransportKind.Game, account.Account, ChannelId, push.SendAsync, () => { });
            Players.Admit(binding);
            Players.TryGetIdentity(session, out var identity);
            reconnected.Identity = identity;
            return reconnected;
        }

        public async Task MovePlayerToWaitingAsync(TestPlayer player)
        {
            var account = player.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var channel = player.Session.Snapshot.Get<LocalChannelState>()!;
            var waiting = Catalog.Rules.WaitingPoint;
            var nextChannel = channel with
            {
                Position = waiting,
                LastTransition = new LocalSceneTransition(account.Selected!.Id, channel.Position!, waiting, false)
            };
            await player.Session.SubmitAsync(new SeedCommand([nextChannel]));
            await SendAsync(player, 35, new PacketWriter(7).U16(waiting.X).U16(waiting.Y).U8(waiting.Direction).U16(0).Bytes(), 0);
        }

        public async Task<RouteResult> SendAsync(TestPlayer player, ushort opcode, byte[] body, ushort sequence)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            var packet = PacketCodec.Decode(
                PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, sequence, body),
                TransportKind.Game, PacketDirection.ClientToServer);
            return await Routes[key].HandleAsync(packet, player.Context, CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            await Delivery.DisposeAsync();
            await Admission.DisposeAsync();
            await Revival.DisposeAsync();
            await Players.DisposeAsync();
            await Raids.DisposeAsync();
            foreach (var p in _players)
                await p.Session.DisposeAsync();
        }
    }
}
