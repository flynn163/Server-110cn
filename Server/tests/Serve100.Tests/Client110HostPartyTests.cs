using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// Wave 6C-1 tests covering native 110CN party core infrastructure and multiplayer ordinary dungeon lifecycle:
/// 1) Client110PacketCodec C2S zero-padding trimming for C2(256B)/C10(11/13/15B)/C11(7/9B)/C12(3 variants+0xFFFFFFFF)/C13(4B)/C14(1B)/C121(1B)/C1396(76B);
/// 2) Client110PartyPackets N9 FullSync (+13+N delta and exact zero-field offsets), 12B N9 Remove, 19B N7(kind=0), 76B C1396 and N9 search listing;
/// 3) Dual-player Client110Bridge=true party lifecycle: C2 -> C12(30+t UI) -> C1396(76B) -> C10(13B, 19B N7) -> C11(9B decline/7B accept -> +13+2 N9 + N153, zero 13B N23)
///    -> RefreshTownPeers isolation -> C121 transfer leader -> C14 kick -> C13 leave (12B N9 Remove) + 100-cap regression guard;
/// 4) Dual-player Client110Bridge=true shared ordinary dungeon lifecycle: C15(44B N27) -> C16(41B N28, 110CN N29, 188B N14(list=3) anti-naked)
///    -> C37 -> room kill -> 118B C45 move -> C37 -> boss kill -> C42 return (16B N23 + 19B N24 + 188B N13) + 100-cap zero-regression guard.
/// </summary>
public static class Client110HostPartyTests
{
    private static readonly string HashA = new('A', 64);
    private const uint WornWeaponTemplateId = 100200u;

    private static readonly string[] StatKeys =
    [
        "hp_max", "mp_max", "strength", "vitality", "intelligence", "spirit",
        "fire_resistance", "water_resistance", "dark_resistance", "light_resistance",
        "inventory_limit", "hp_regen_speed", "mp_regen_speed", "move_speed",
        "attack_speed", "cast_speed", "hit_recovery", "jump_power", "weight"
    ];

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN B31 party C10 delayed application cannot become a solo invitation", () => DelayedApplication(false, ApplicationRace.Left));
        yield return ("110CN B31 party C2148 delayed application cannot follow a member into another team", () => DelayedApplication(true, ApplicationRace.NewParty));
        yield return ("110CN B31 party C10 delayed application rejects the same member readmitted to the same slot", () => DelayedApplication(false, ApplicationRace.Readmitted));
        yield return ("110CN B31 party C2148 delayed application cannot change approvers after leadership transfer", () => DelayedApplication(true, ApplicationRace.Transferred));
        yield return ("110CN B31 party C2148 application still reaches the same leader after renaming", () => DelayedApplication(true, ApplicationRace.Renamed));
        yield return ("110CN B31 party C10 application survives an unrelated member leaving", () => DelayedApplication(false, ApplicationRace.OtherLeft));
        yield return ("110CN B29 party C2148 conflict publishes a pruned member to the surviving leader", () => RejectedCrossMapPrune(1, false));
        yield return ("110CN B29 party C2148 failed rejection ACK still publishes leadership succession", () => RejectedCrossMapPrune(0, true));
        yield return ("110CN B29 party C2148 conflict without pruning leaves unrelated members quiet", () => RejectedCrossMapPrune(null, false));
        yield return ("110CN B21 party C2148 refused invitation can be retried immediately", () => CrossMapInvitation(false, true));
        yield return ("110CN B21 party C2148 failed forwarding releases the leader for a fresh application", () => CrossMapInvitation(true, true));
        yield return ("110CN B21 party C2148 duplicate preserves the original delivered invitation", () => CrossMapInvitation(false, false));
        yield return ("110CN B8 party C14 does not kick a replacement in the original slot",()=>DelayedRemoval(RemovalRace.KickReplacement));
        yield return ("110CN B8 party C14 does not kick a readmitted player in the same slot",()=>DelayedRemoval(RemovalRace.KickReadmitted));
        yield return ("110CN B8 party C14 cannot gain authority from a later promotion",()=>DelayedRemoval(RemovalRace.KickPromoted));
        yield return ("110CN B8 party C14 still applies after an unrelated party rename",()=>DelayedRemoval(RemovalRace.KickRenamed));
        yield return ("110CN B8 party C13 cannot leave a later admission in the same party",()=>DelayedRemoval(RemovalRace.LeaveReadmitted));
        yield return ("110CN B8 party C13 cannot leave a newly formed party",()=>DelayedRemoval(RemovalRace.LeaveNewParty));
        yield return ("110CN B8 party C13 still applies after an unrelated party rename",()=>DelayedRemoval(RemovalRace.LeaveRenamed));
        yield return ("110CN B8 party old C11 acceptance cannot consume a replacement invitation",()=>DelayedAnswer(true));
        yield return ("110CN B8 party old C11 refusal cannot consume a replacement invitation",()=>DelayedAnswer(false));
        yield return ("110CN B46 party queued refusal cannot clear a repeat invitation",()=>DelayedDecline(0,1,false));
        yield return ("110CN B46 party queued refusal cannot clear a reciprocal invitation",()=>DelayedDecline(1,0,false));
        yield return ("110CN B46 party queued refusal cannot contradict a successful join",()=>DelayedDecline(0,1,true));
        yield return ("110CN B46 party unrelated invitation still allows the queued refusal",()=>DelayedDecline(2,1,false));
        yield return ("110CN B51 party cross-area profile stops after the viewer is kicked",()=>QueuedProfile(ProfileChange.Kick));
        yield return ("110CN B51 party cross-area profile cannot follow a readmitted viewer",()=>QueuedProfile(ProfileChange.ViewerRejoins));
        yield return ("110CN B51 party cross-area profile cannot follow a readmitted sender",()=>QueuedProfile(ProfileChange.SenderRejoins));
        yield return ("110CN B51 party cross-area profile survives a party rename",()=>QueuedProfile(ProfileChange.Rename));
        yield return ("110CN B95 party nearby menu rejects a reselected viewer", () => DelayedMenu(MenuChange.ViewerReselected));
        yield return ("110CN B95 party nearby menu rejects a reselected target", () => DelayedMenu(MenuChange.TargetReselected));
        yield return ("110CN B95 party nearby menu cannot switch to a newly created team", () => DelayedMenu(MenuChange.Created));
        yield return ("110CN B95 party nearby menu cannot follow the target out of a team", () => DelayedMenu(MenuChange.Left));
        yield return ("110CN B95 party nearby menu retains the same team after a rename", () => DelayedMenu(MenuChange.Renamed));
        yield return ("110CN B100 party search rejects a reselection of the same character", () => DelayedSearch(SearchChange.Reselected));
        yield return ("110CN B100 party search rejects a later login with the same character UID", () => DelayedSearch(SearchChange.Login));
        yield return ("110CN B100 party search cannot borrow a character selected after the request", () => DelayedSearch(SearchChange.Unselected));
        yield return ("110CN B100 party search survives a position and revision change", () => DelayedSearch(SearchChange.Moved));
        yield return ("110CN B5 party refused N7 releases the same sender's retry and queues it only once", () => RefusedInvitation(false));
        yield return ("110CN B5 party refused N7 leaves the receiver available to another sender", () => RefusedInvitation(true));
        yield return ("110CN B5 party failed application preserves the accepting leader and original roster", () => FailedPeerList(1));
        yield return ("110CN B5 party failed initial join leaves both ungrouped", () => FailedPeerList(-1));
        yield return ("110CN B5 party failed recruitment preserves the recruiting team", () => FailedPeerList(0));
        yield return ("110CN B5 party failed application after rename preserves the new name and releases the applicant", () => ConcurrentPeerList(PeerRace.Rename));
        yield return ("110CN B5 party failed application after disconnect keeps the other member offline", () => ConcurrentPeerList(PeerRace.Disconnect));
        yield return ("110CN B5 party later promotion of the applicant preserves the new leader and resends the roster", () => ConcurrentPeerList(PeerRace.Promote));
        yield return ("110CN B5 party later readmission of the applicant retains the replacement and resends the roster", () => ConcurrentPeerList(PeerRace.Readmit));
        yield return("110CN late C13 in CharacterList keeps the failure ACK without N488",LateLeaveAfterReturn);
        yield return ("110CN Unknown Forest NPC826 waiting room and six-member automatic dungeon entry",UnknownForestSceneAndAutoEntry);
        yield return ("110CN Unknown Forest live C12 six-seat create joins six and rejects ordinary-channel expansion", UnknownForestSixSeatLiveCreate);
        yield return ("110CN PacketCodec trims C2(256B)/C10(11,13,15B)/C11(7,9B)/C12(3 variants+0xFFFFFFFF)/C13/C14/C121/C1396(76B)",
            CodecTrimsPartyC2SZeroPadding);
        yield return ("110CN PartyPackets encodes N9 FullSync (+13+N exact offsets), 12B Remove, 19B Invite and 76B C1396 search",
            PartyPacketsEncodeN9FullSyncRemoveInvite19BAndSearch76B);
        yield return ("110CN Dual-player party lifecycle C12->C1396->C10(19B N7)->C11(+13+2 N9 + N153, zero 13B N23)->C121->C14->C13 and 100-cap guard",
            DualPlayerPartyLifecycleAndSearchUnderClient110Bridge);
        yield return ("110CN Dual-player shared dungeon C15(44B N27)->C16(41B N28, 110CN N29, 188B N14 worn)->kill->118B C45->C42(16B N23/19B N24) and 100-cap guard",
            DualPlayerSharedDungeonFullLifecycleClient110AndLegacy100Regression);
        yield return ("110CN Party chat (C17/C416 kind=2) delivers across Seria/areas without leaking to non-party peers and emits clear failure notices",
            PartyChatCrossAreaAndFriendlyRejectionNotices);
        yield return ("110CN Town nearby click menu (11B N7), C8 Mode3 inspect (Mode0+Mode3), apply-to-party, and Bakal ch82 routing split",
            TownClickMenu11BInspectMode0Mode3AndBakalRoutingSplit);
        yield return ("110CN C2115 (37B wire / 23B body) and N2380 (6B) / N2381 (17B) codec and direct-fast vs relay-fallback arbitration",
            PartyConnectArbitrationDirectFastRelayFallbackAndMixedParty);
        yield return ("110CN Ordinary channel advanced dungeon party create/modify/search/join (Meister=9, DCOD=10, max=21) and 100-cap isolation",
            OrdinaryChannelAdvancedDungeonPartyCreateSearchAndJoinUnderClient110Bridge);
        yield return ("110CN N9 FullSync and MembersUpdate project real member fatigue rows in ascending slot order",
            PartyN9FatigueArrayAndMembersUpdateAsync);
        yield return ("110CN Adventure friend cross-area C10(15), cross-map C2147 inspect, and cross-map C2148 invite/apply/channel-guard",
            AdventureFriendCrossMapPartyInviteAndCrossAreaMenuAsync);
        yield return ("110CN Public town departure removes ghost actor on dungeon entry (N6/N23), C7/C3 exit (N6), and TCP disconnect (N6)",
            TownGhostDepartureOnDungeonEntryExitAndDisconnectAsync);
    }

    public static async Task RunAsync()
    {
        foreach (var (_, test) in Cases())
            await test();
    }

    // -------------------------------------------------------------------------
    // Case 1: Client110PacketCodec party C2S cipher block zero-padding trimming
    // -------------------------------------------------------------------------

    private static Task CodecTrimsPartyC2SZeroPadding()
    {
        byte[] material = Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
            .Select(i => (byte)((i * 13 + 7) & 0xFF))
            .ToArray();
        using var crypto = new Client110PacketCrypto(material);

        WirePacket RoundTrip(ushort opcode, byte[] logical, ushort seq = 1)
        {
            byte[] wire = Client110PacketCodec.EncodeGameC2S(1, opcode, seq, logical, crypto);
            var decoded = Client110PacketCodec.DecodeGameC2S(wire, crypto);
            Check.Equal(opcode, decoded.Opcode);
            Check.Equal(seq, decoded.Sequence);
            Check.Bytes(logical, decoded.Body);
            return decoded;
        }

        // C2 (UDP_REPORT, slot 2, bs=16): mac up to 256B (beyond legacy 64B cap).
        foreach (int macLen in new[] { 12, 100, 200, 256 })
        {
            byte[] mac = Enumerable.Range(0, macLen).Select(i => (byte)('A' + (i % 26))).ToArray();
            byte[] c2 = new PacketWriter(19 + macLen)
                .U8(1).Raw([127, 0, 0, 1]).Raw([127, 0, 0, 1])
                .U8(0x27).U8(0x10).U32(1500)
                .Block(mac)
                .Bytes();
            var decoded = RoundTrip(2, c2, 10);
            var parsed = LocalPartyP2pPackets.ReadRegister(decoded.Body);
            Check.Equal(macLen, parsed.Identity.Length);
        }

        // C10 (slot 10, bs=4): kind 0x11=11B, 0x10/0=15B, 15(nearby menu)=13B.
        byte[] c10Kind11 = new PacketWriter(11).U16(42).U8(0x11).U32(0x11223344u).U16(1).U16(2).Bytes();
        byte[] c10Kind10 = new PacketWriter(15).U16(42).U8(0x10).U32(0x11223344u).U16(1).U16(2).U32(3).Bytes();
        byte[] c10Kind0 = new PacketWriter(15).U16(42).U8(0).U32(0x11223344u).U16(0).U32(0).U16(0).Bytes();
        byte[] c10Kind15 = new PacketWriter(13).U16(42).U8(LocalPartyPeerPackets.NearbyMenuKind).U32(0).U16(0).U32(0).Bytes();
        RoundTrip(10, c10Kind11, 11);
        RoundTrip(10, c10Kind10, 12);
        var decKind0 = RoundTrip(10, c10Kind0, 13);
        Check.Equal((ushort)42, Client110PartyPackets.ReadInvite110(decKind0.Body).Target);
        RoundTrip(10, c10Kind15, 14);

        // C11 (slot 11, bs=8): accept 7B pads to 8B -> trims to 7B; decline 9B pads to 16B -> trims to 9B.
        byte[] c11Accept = new PacketWriter(7).U16(1).U8(0).U32(0).Bytes();
        byte[] c11Decline = new PacketWriter(9).U16(1).U8(0).U32(0).U16(0x85).Bytes();
        var decAccept = RoundTrip(11, c11Accept, 15);
        Check.True(LocalPartyPeerPackets.ReadAnswer(decAccept.Body).Accepted);
        var decDecline = RoundTrip(11, c11Decline, 16);
        Check.True(!LocalPartyPeerPackets.ReadAnswer(decDecline.Body).Accepted);

        // C12 (slot 12, bs=16): all 3 verified variants ending with U32(0xFFFFFFFF) sentinel (style=0 and style=1).
        byte[] title = "team110"u8.ToArray();
        byte[] roles8 = [1, 1, 2, 4, 7, 7, 7, 7];

        // Variant 1: standard (23+t for style=0, 19 for style=1)
        byte[] c12StdTitle = BuildCreate110Standard(title, options: 7, capacity: 4, dungeon: 42, difficulty: 2);
        Check.Equal(23 + title.Length, c12StdTitle.Length);
        var parsedStd = Client110PartyPackets.ReadCreate110(RoundTrip(12, c12StdTitle, 17).Body);
        Check.Equal((byte)7, parsedStd.OptionsRaw);
        Check.Equal(42u, parsedStd.Dungeon);
        Check.Bytes(title, parsedStd.TitleBytes);

        byte[] c12StdPreset = BuildCreate110Standard(null, options: 5, capacity: 4, dungeon: 0, difficulty: 0, titleStyle: 1);
        Check.Equal(19, c12StdPreset.Length);
        var parsedStdPreset = Client110PartyPackets.ReadCreate110(RoundTrip(12, c12StdPreset, 18).Body);
        Check.Equal((byte)1, parsedStdPreset.TitleStyle);
        Check.Equal((byte)5, parsedStdPreset.OptionsRaw);

        // Variant 2: ordinary party UI with 8B slot role config (30+t for style=0, 26 for style=1)
        byte[] c12UiTitle = BuildCreate110Ui(title, roles8, capacity: 4, dungeon: 100);
        Check.Equal(30 + title.Length, c12UiTitle.Length);
        var parsedUi = Client110PartyPackets.ReadCreate110(RoundTrip(12, c12UiTitle, 19).Body);
        Check.Equal((byte)0, parsedUi.OptionsRaw);
        Check.Equal(100u, parsedUi.Dungeon);
        Check.Bytes(title, parsedUi.TitleBytes);

        byte[] c12UiPreset = BuildCreate110Ui(null, roles8, capacity: 4, dungeon: 100, titleStyle: 2);
        Check.Equal(26, c12UiPreset.Length);
        var parsedUiPreset = Client110PartyPackets.ReadCreate110(RoundTrip(12, c12UiPreset, 20).Body);
        Check.Equal((byte)2, parsedUiPreset.TitleStyle);

        // Variant 3: compact without options (22+t for style=0, 18 for style=1)
        byte[] c12NoOptTitle = BuildCreate110Compact(title, capacity: 4, dungeon: 77);
        Check.Equal(22 + title.Length, c12NoOptTitle.Length);
        var parsedNoOpt = Client110PartyPackets.ReadCreate110(RoundTrip(12, c12NoOptTitle, 21).Body);
        Check.Equal((byte)0, parsedNoOpt.OptionsRaw);
        Check.Equal(77u, parsedNoOpt.Dungeon);

        byte[] c12NoOptPreset = BuildCreate110Compact(null, capacity: 4, dungeon: 77, titleStyle: 3);
        Check.Equal(18, c12NoOptPreset.Length);
        var parsedNoOptPreset = Client110PartyPackets.ReadCreate110(RoundTrip(12, c12NoOptPreset, 22).Body);
        Check.Equal((byte)3, parsedNoOptPreset.TitleStyle);

        // C13 (4B), C14 (1B), C121 (1B), C1396 (76B).
        RoundTrip(13, [0, 0, 0, 0], 23);
        RoundTrip(14, [2], 24);
        RoundTrip(121, [1], 25);
        byte[] c1396 = BuildSearch110(requester: 11, channel: 19, group: 1, title: "abc");
        Check.Equal(Client110PartyPackets.SearchRequestBytes, c1396.Length);
        RoundTrip(1396, c1396, 26);

        // C2147 (slot 5, bs=8, 52B -> encrypted 56B), C2148 (slot 6, bs=8, 53B -> encrypted 56B).
        byte[] c2147 = BuildExpandingUserInfo2147(0, 1, "AdvHero");
        Check.Equal(Client110PartyPackets.ExpandingPartyUserInfoRequestBytes, c2147.Length);
        var parsed2147 = Client110PartyPackets.ReadExpandingPartyUserInfo110(RoundTrip(Client110PartyPackets.ExpandingPartyUserInfoOpcode, c2147, 27).Body);
        Check.Equal(0, parsed2147.ActionType);
        Check.Equal(1, parsed2147.LookupMode);
        Check.Equal("AdvHero", parsed2147.TargetName);

        byte[] c2148 = BuildExpandingJoinOrInvite2148(1, "AdvHero");
        Check.Equal(Client110PartyPackets.ExpandingPartyJoinOrInviteRequestBytes, c2148.Length);
        var parsed2148 = Client110PartyPackets.ReadExpandingPartyJoinOrInvite110(RoundTrip(Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode, c2148, 28).Body);
        Check.Equal(1, parsed2148.LookupMode);
        Check.Equal("AdvHero", parsed2148.TargetName);

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 2: Client110PartyPackets N9 (+13+N exact offsets), Remove(12B), Invite(19B), Search(76B)
    // -------------------------------------------------------------------------

    private static Task PartyPacketsEncodeN9FullSyncRemoveInvite19BAndSearch76B()
    {
        byte[] title = "party-110"u8.ToArray();
        byte[] roles8 = [1, 1, 2, 4, 7, 7, 7, 7];

        // Compare 100-cap vs 110CN N9 FullSync across 1, 2, 4 members and both title styles (0 and 1).
        foreach (byte titleStyle in new byte[] { 0, 1 })
        {
            byte[] currentTitle = titleStyle == 0 ? title : [];
            foreach (int count in new[] { 1, 2, 4 })
            {
                var members = Enumerable.Range(0, count)
                    .Select(slot => new LocalPartyMemberView(
                        (byte)slot,
                        checked((ushort)(10 + slot)),
                        new LocalOculusPartyMemberRaw(0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x778899AAu)))
                    .ToArray();

                var detail = new LocalOculusPartySelfView(
                    9999, 501, 1, 19, 0, members[0].Uid,
                    42, 3, titleStyle, 0, 0,
                    new(0, 0, 0),
                    new(1, 2, 4, 6, 8, 9, 10, 11, 12, 0xAABBCCDDu, 13, 14, 15, 16, 17),
                    members[0].Raw,
                    new(2, 0, 0, 9, 10, 11, 12, 16, 17))
                {
                    TitleBytes = currentTitle
                };

                byte[] n9Legacy = LocalPartyPackets.Members(detail, members, leaderSlot: 0);
                byte[] n9BridgeDefault = Client110PartyPackets.Members110(detail, members, leaderSlot: 0);
                byte[] n9BridgeRoles = Client110PartyPackets.Members110(detail, members, leaderSlot: 0, roles8);

                if (count == 2 && titleStyle == 0)
                {
                    var legion = detail with { ChannelIndex = 81 };
                    LocalPartyMemberView[] sparse = [members[1] with { Slot = 3 }, members[0]];
                    Client110LegionPartyRow first = new(0, 0, 188, 2, false, true, false, false);
                    Client110LegionPartyRow last = new(3, 20, 156, 6, true, false, true, true);
                    byte[] update = Client110PartyPackets.MembersUpdate110(legion, sparse, 3, [first, last]);
                    byte[] tail = [23,2,0,0,0,4, 0,0,188,0,2,0,0,0,1,0,0,0,0,0, 20,0,156,0,6,0,1,0,0,0,1,0,1,0];
                    Check.True(update.AsSpan().EndsWith(tail));
                    Check.Equal(29 + 14 * 2 + tail.Length - 1, update.Length);
                    Check.Throws<ProtocolException>(() => Client110PartyPackets.MembersUpdate110(legion,sparse,3,[last,first]));
                    Check.Throws<ProtocolException>(() => Client110PartyPackets.Members110(legion,sparse,3,legion:[first]));
                    Check.Throws<ProtocolException>(() => Client110PartyPackets.Members110(detail,sparse,3,legion:[first,last]));
                }

                // Exact delta: +13B header (+8B slotRoles after raw230, +5B U8+U32 after raw78) + 1B per member (after raw90).
                Check.Equal(n9Legacy.Length + 13 + count, n9BridgeDefault.Length);
                Check.Equal(n9Legacy.Length + 13 + count, n9BridgeRoles.Length);

                // Verify single-member Self110 matches Members110 byte-for-byte.
                if (count == 1)
                {
                    byte[] self110 = Client110PartyPackets.Self110(detail);
                    Check.Bytes(n9BridgeDefault, self110);
                }

                // Exact byte-offset verification of all 3 inserted regions.
                int titleBlockBytes = titleStyle == 0 ? 4 + currentTitle.Length : 0;
                int offsetBeforeRoles = 12 + 2 + titleBlockBytes + 24; // through detail.Raw230
                Check.Bytes(n9Legacy[..offsetBeforeRoles], n9BridgeDefault[..offsetBeforeRoles]);
                Check.Bytes(new byte[8], n9BridgeDefault.AsSpan(offsetBeforeRoles, 8).ToArray());
                Check.Bytes(roles8, n9BridgeRoles.AsSpan(offsetBeforeRoles, 8).ToArray());

                int offsetRaw239 = offsetBeforeRoles + 8;
                Check.Equal((byte)16, n9BridgeDefault[offsetRaw239]);
                Check.Equal((byte)17, n9BridgeDefault[offsetRaw239 + 1]);
                // +5B zero block (U8(0) + U32(0)) after raw78
                Check.Bytes(new byte[5], n9BridgeDefault.AsSpan(offsetRaw239 + 2, 5).ToArray());

                int offsetMemberCount = offsetRaw239 + 7;
                Check.Equal((byte)count, n9BridgeDefault[offsetMemberCount]);

                int cursor = offsetMemberCount + 1;
                for (int i = 0; i < count; i++)
                {
                    Check.Equal((byte)i, n9BridgeDefault[cursor]);
                    Check.Equal((ushort)(10 + i), BinaryPrimitives.ReadUInt16LittleEndian(n9BridgeDefault.AsSpan(cursor + 1, 2)));
                    Check.Equal((byte)0x66, n9BridgeDefault[cursor + 8]);  // Raw90
                    Check.Equal((byte)0x00, n9BridgeDefault[cursor + 9]);  // 110CN +1B zero after Raw90
                    Check.Equal(0x778899AAu, BinaryPrimitives.ReadUInt32LittleEndian(n9BridgeDefault.AsSpan(cursor + 10, 4)));
                    cursor += 14;
                }

                // Post-member (11B) + tail (5B) match 100-cap verbatim.
                Check.Bytes(n9Legacy[^16..], n9BridgeDefault[cursor..]);

                // Verify LocalPartySearchPackets.List accepts 110CN Members110 rows cleanly (body[0]==1, body[1]==0, body[9]==0).
                byte[] listPacket = LocalPartySearchPackets.List(1, [n9BridgeDefault]);
                Check.Equal(4 + n9BridgeDefault.Length - 4, listPacket.Length);
                Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(listPacket.AsSpan(0, 2)));
                Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(listPacket.AsSpan(2, 2)));
                Check.Bytes(n9BridgeDefault[4..], listPacket[4..]);
            }
        }

        // N9 Remove (12B identical to 100-cap).
        byte[] remove110 = Client110PartyPackets.Remove110(501, group: 1, channel: 19);
        Check.Equal(12, remove110.Length);
        Check.Bytes(LocalPartyPackets.Remove(501, 1, 19), remove110);
        Check.Equal((byte)3, remove110[9]);

        // N7 kind=0 ordinary invite (19B vs 100-cap 17B).
        byte[] invite100 = LocalPartyPeerPackets.Invite(inviter: 11, peer: 0x12345678u, partyId: 777u, conditionRaw: 100);
        byte[] invite110 = Client110PartyPackets.Invite110(inviter: 11, peer: 0x12345678u, partyId: 777u, conditionRaw: 100);
        Check.Equal(17, invite100.Length);
        Check.Equal(Client110PartyPackets.OrdinaryInviteBytes, invite110.Length); // 19B
        Check.Equal((ushort)11, BinaryPrimitives.ReadUInt16LittleEndian(invite110.AsSpan(0, 2)));
        Check.Equal((byte)0, invite110[2]);
        Check.Equal(0x12345678u, BinaryPrimitives.ReadUInt32LittleEndian(invite110.AsSpan(3, 4)));
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(invite110.AsSpan(7, 2)));
        Check.Equal((ushort)100, BinaryPrimitives.ReadUInt16LittleEndian(invite110.AsSpan(9, 2)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(invite110.AsSpan(11, 4)));
        Check.Equal(777u, BinaryPrimitives.ReadUInt32LittleEndian(invite110.AsSpan(15, 4)));

        // C1396 76B search parser (+62B fallback, invalid length rejected).
        byte[] search76 = BuildSearch110(requester: 21, channel: 19, group: 1, title: "raid");
        var req76 = Client110PartyPackets.ReadSearch110(search76);
        Check.Equal((ushort)21, req76.Requester);
        Check.Equal((byte)1, req76.Kind);
        Check.Equal((ushort)1, req76.Group);
        Check.Equal((ushort)19, req76.Channel);
        Check.Bytes("raid"u8.ToArray(), req76.TitleBytes);
        Check.Throws<ProtocolException>(() => Client110PartyPackets.ReadSearch110(new byte[75]));
        Check.Throws<ProtocolException>(() => Client110PartyPackets.ReadSearch110(new byte[77]));

        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 3: Dual-player party lifecycle (C2, C12, C1396, C10, C11, C121, C14, C13)
    //         under Client110Bridge=true (zero 13B N23) + Client110Bridge=false guard
    // -------------------------------------------------------------------------

    private static async Task DualPlayerPartyLifecycleAndSearchUnderClient110Bridge()
    {
        // Part A: Client110Bridge = true
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true))
        {
            // 1) Both register P2P UDP endpoint via C2.
            foreach (int i in new[] { 0, 1 })
            {
                var c2Res = await f.SendAsync(i, 2, BuildUdpRegister(port: (ushort)(7001 + i)), seq: (ushort)(10 + i));
                Check.Equal("LocalPartyPeerRegistered", c2Res.Outcome);
                Check.Bytes([1], f.Sent[i].Single(p => p.Class == 1 && p.Opcode == 2).Body);
            }
            f.ClearFrames();

            // 2) Player 0 creates party via 110CN UI C12 (30+t variant with 8B slot roles + 0xFFFFFFFF).
            byte[] title = "party110"u8.ToArray();
            byte[] c12Ui = BuildCreate110Ui(title, [1, 1, 2, 4, 7, 7, 7, 7], capacity: 4, dungeon: 42);
            var c12Res = await f.SendAsync(0, 12, c12Ui, seq: 20);
            Check.Equal("LocalPartyCreated", c12Res.Outcome);

            var p0CreateFrames = f.Sent[0];
            Check.Bytes([1], p0CreateFrames.Single(p => p.Class == 1 && p.Opcode == 12).Body);
            var n9Solo = p0CreateFrames.Single(p => p.Class == 0 && p.Opcode == 9).Body;
            int expectedSolo100Len = 74 + title.Length;
            Check.Equal(expectedSolo100Len + 13 + 1 + 4, n9Solo.Length);
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, n9Solo[6]);
            Check.Equal((byte)19, n9Solo[7]);
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n9Solo.AsSpan(n9Solo.Length - 9, 4)));
            var n153Solo = p0CreateFrames.Single(p => p.Class == 0 && p.Opcode == 153).Body;
            Check.Equal(1 + 6 * 1, n153Solo.Length);
            Check.Equal((byte)1, n153Solo[0]);
            AssertNoLegacyTownContamination(f.Sent[0]);
            AssertNoLegacyTownContamination(f.Sent[1]);
            f.ClearFrames();

            // 3) Player 1 searches parties via 76B C1396 (group = 1).
            byte[] c1396 = BuildSearch110(requester: f.Players[1].Identity.Character, channel: 19, group: 1);
            var searchRes = await f.SendAsync(1, LocalPartySearchPackets.Opcode, c1396, seq: 21);
            Check.Equal("LocalPartySearchQueued", searchRes.Outcome);
            Check.Bytes([1], f.Sent[1].Single(p => p.Class == 1 && p.Opcode == 1396).Body);
            var searchList = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 9).Body;
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(searchList.AsSpan(0, 2)));
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(searchList.AsSpan(2, 2)));
            Check.Equal(n9Solo.Length - 4, searchList.Length); // Search rows omit the 4B per-member fatigue array (U32(0) only).
            // Leader Mode0 uses 110CN Mode0 (no legacy Mode1, no 13B N23).
            Check.True(f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 0), "Search must project 110CN Mode0 for leader");
            AssertNoLegacyTownContamination(f.Sent[1]);
            f.ClearFrames();

            // 4) Player 0 invites Player 1 via C10 (13B) -> Player 1 receives 19B N7(kind=0) + 110CN Mode0 (no Mode1, no 13B N23).
            uint peerToken = 0x55667788u;
            byte[] c10 = new PacketWriter(13).U16(f.Players[1].Identity.Character).U8(0).U32(peerToken).U16(0).U32(0).Bytes();
            var inviteRes = await f.SendAsync(0, 10, c10, seq: 22);
            Check.Equal("LocalPartyInvited", inviteRes.Outcome);
            Check.Bytes([1], f.Sent[0].Single(p => p.Class == 1 && p.Opcode == 10).Body);

            var n7 = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 7).Body;
            Check.Equal(Client110PartyPackets.OrdinaryInviteBytes, n7.Length); // 19B, NEVER 17B
            Check.Equal(f.Players[0].Identity.Character, BinaryPrimitives.ReadUInt16LittleEndian(n7.AsSpan(0, 2)));
            Check.Equal((byte)0, n7[2]);
            Check.Equal(peerToken, BinaryPrimitives.ReadUInt32LittleEndian(n7.AsSpan(3, 4)));
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n7.AsSpan(11, 4)));
            Check.Equal((uint)f.World.For(f.Players[0].Identity)!.Id, BinaryPrimitives.ReadUInt32LittleEndian(n7.AsSpan(15, 4)));
            AssertNoLegacyTownContamination(f.Sent[1]);
            f.ClearFrames();

            // 5a) Player 1 declines via C11 (9B) -> Player 0 receives 7B N8.
            byte[] c11Decline = new PacketWriter(9).U16(f.Players[0].Identity.Character).U8(0).U32(0).U16(0x85).Bytes();
            var declineRes = await f.SendAsync(1, 11, c11Decline, seq: 23);
            Check.Equal("LocalPartyDeclined", declineRes.Outcome);
            var n8 = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 8).Body;
            Check.Equal(7, n8.Length);
            Check.Equal(f.Players[1].Identity.Character, BinaryPrimitives.ReadUInt16LittleEndian(n8.AsSpan(0, 2)));
            f.ClearFrames();

            // 5b) Re-invite and accept via C11 (7B) -> both receive +13+2 N9 + N153 + N11, ZERO 13B N23, ZERO Mode1.
            await f.SendAsync(0, 10, c10, seq: 24);
            f.ClearFrames();
            byte[] c11Accept = new PacketWriter(7).U16(f.Players[0].Identity.Character).U8(0).U32(0).Bytes();
            var acceptRes = await f.SendAsync(1, 11, c11Accept, seq: 25);
            Check.Equal("LocalPartyJoined", acceptRes.Outcome);
            Check.Bytes(LocalPartyPeerPackets.AnswerReply(true, f.Players[0].Identity.Character, 0),
                f.Sent[1].Single(p => p.Class == 1 && p.Opcode == 11).Body);

            int expectedTwo100Len = 74 + title.Length + 13 * (2 - 1);
            foreach (int i in new[] { 0, 1 })
            {
                var n9Two = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 9).Body;
                Check.Equal(expectedTwo100Len + 13 + 2 + 8, n9Two.Length);
                Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, n9Two[6]);
                Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n9Two.AsSpan(n9Two.Length - 13, 4)));
                var n153Two = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 153).Body;
                Check.Equal(1 + 6 * 2, n153Two.Length);
                Check.Equal((byte)2, n153Two[0]);
                var n11List = f.Sent[i].Where(p => p.Class == 0 && p.Opcode == 11).ToArray();
                Check.Equal(2, n11List.Length);
                Check.Equal(1 + 22 * 2, n11List[0].Body.Length);
                AssertNoLegacyTownContamination(f.Sent[i]);
            }
            f.ClearFrames();

            // 6) Verify RefreshTownPeers skips under Client110Bridge=true (never emits 13B N23 / N22 / Mode1).
            var moveHandler = new MoveStubHandler(f.Players[0], f.Store, nextTown: 38, nextArea: 0, nextX: 600, nextY: 220);
            var movePacket = ClientPacket(35, new PacketWriter(7).U16(600).U16(220).U8(5).U16(100).Bytes(), seq: 26);
            await f.Module.HandleAsync(movePacket, moveHandler, f.Contexts[0], CancellationToken.None);
            Check.Equal(0, f.Sent[0].Count);
            Check.Equal(0, f.Sent[1].Count);

            // 7) Transfer leadership via C121 (1B slot=1) -> both receive updated 110CN N9 with leaderSlot=1 + N153.
            var transferRes = await f.SendAsync(0, LocalPartyPeerPackets.TransferLeaderOpcode, [1], seq: 27);
            Check.Equal("LocalPartyLeaderTransferred", transferRes.Outcome);
            Check.Equal(f.Players[1].Session.Id, f.World.For(f.Players[0].Identity)!.Leader);
            foreach (int i in new[] { 0, 1 })
            {
                var n9Transferred = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 9).Body;
                Check.Equal(expectedTwo100Len + 13 + 2 + 8, n9Transferred.Length);
                // LeaderSlot is at Post-Member offset before the 4B+8B fatigue array and 1B legion selector (n9[^22]).
                Check.Equal((byte)1, n9Transferred[^22]);
                Check.Equal(1 + 6 * 2, f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 153).Body.Length);
                AssertNoLegacyTownContamination(f.Sent[i]);
            }
            f.ClearFrames();

            // 8) New leader (Player 1) kicks slot 0 (Player 0) via C14 (1B) -> Player 0 gets 12B N9 Remove, Player 1 keeps 1-member 110CN N9.
            var kickRes = await f.SendAsync(1, 14, [0], seq: 28);
            Check.Equal("LocalPartyKicked", kickRes.Outcome);
            Check.Bytes([1], f.Sent[1].Single(p => p.Class == 1 && p.Opcode == 14).Body);

            var kickedRemove = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 9).Body;
            Check.Equal(12, kickedRemove.Length);
            Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, kickedRemove[6]);
            Check.Equal((byte)19, kickedRemove[7]);
            Check.Equal((byte)3, kickedRemove[9]);

            var survivorN9 = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 9).Body;
            Check.Equal(expectedSolo100Len + 13 + 1 + 4, survivorN9.Length);
            Check.Equal((byte)1, survivorN9[^18]); // surviving member remains at slot 1 as leader
            Check.Equal(1 + 6 * 1, f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 153).Body.Length);
            AssertNoLegacyTownContamination(f.Sent[0]);
            AssertNoLegacyTownContamination(f.Sent[1]);
            f.ClearFrames();

            // 9) Survivor (Player 1) leaves via C13 (4B) -> receives ACK13=[1] + 12B N9 Remove.
            var leaveRes = await f.SendAsync(1, 13, [0, 0, 0, 0], seq: 29);
            Check.Equal("LocalPartyLeft", leaveRes.Outcome);
            Check.Bytes([1], f.Sent[1].Single(p => p.Class == 1 && p.Opcode == 13).Body);
            var leaveRemove = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 9).Body;
            Check.Equal(12, leaveRemove.Length);
            Check.Equal((byte)3, leaveRemove[9]);
            Check.True(f.World.For(f.Players[1].Identity) is null);
        }

        // Part B: 100-cap zero-regression guard (Client110Bridge = false)
        await using (var legacy = await PartyHostFixture.CreateAsync(client110Bridge: false))
        {
            foreach (int i in new[] { 0, 1 })
                await legacy.SendAsync(i, 2, BuildUdpRegister(port: (ushort)(7101 + i)), seq: (ushort)(10 + i));
            legacy.ClearFrames();

            byte[] title = "party100"u8.ToArray();
            byte[] c12Legacy = new PacketWriter()
                .U8(0).U8(0).Block(title).U8(4).U32(42).U8(0).U16(0).U8(0).U8(0).U16(0).U8(7).Bytes();
            Check.Equal("LocalPartyCreated", (await legacy.SendAsync(0, 12, c12Legacy, seq: 30)).Outcome);
            var soloN9 = legacy.Sent[0].Single(p => p.Class == 0 && p.Opcode == 9).Body;
            Check.Equal(74 + title.Length, soloN9.Length);
            Check.Equal((byte)0, soloN9[6]); // 100-cap group 0
            Check.True(!legacy.Sent[0].Any(p => p.Class == 0 && p.Opcode == 153), "100-cap must not fabricate N153");
            legacy.ClearFrames();

            byte[] c10 = new PacketWriter(13).U16(legacy.Players[1].Identity.Character).U8(0).U32(99u).U16(0).U32(0).Bytes();
            await legacy.SendAsync(0, 10, c10, seq: 31);
            Check.Equal(17, legacy.Sent[1].Single(p => p.Class == 0 && p.Opcode == 7).Body.Length); // 100-cap 17B N7
            Check.True(legacy.Sent[1].Any(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 1), "100-cap retains Mode1");
            legacy.ClearFrames();

            byte[] c11 = new PacketWriter(7).U16(legacy.Players[0].Identity.Character).U8(0).U32(0).Bytes();
            await legacy.SendAsync(1, 11, c11, seq: 32);
            foreach (int i in new[] { 0, 1 })
            {
                var twoN9 = legacy.Sent[i].Single(p => p.Class == 0 && p.Opcode == 9).Body;
                Check.Equal(74 + title.Length + 13, twoN9.Length);
                Check.True(!legacy.Sent[i].Any(p => p.Class == 0 && p.Opcode == 153));
            }
        }
    }

    // -------------------------------------------------------------------------
    // Case 4: Dual-player shared ordinary dungeon lifecycle
    //         (C15 -> C16 -> C37 -> kill -> C45 -> C37 -> boss kill -> C42)
    //         under Client110Bridge=true AND Client110Bridge=false regression guard
    // -------------------------------------------------------------------------

    private static async Task DualPlayerSharedDungeonFullLifecycleClient110AndLegacy100Regression()
    {
        // Part A: Client110Bridge = true
        await using (var f = await SharedDungeonFixture.CreateAsync(client110Bridge: true))
        {
            // 1) Leader opens selector (C15) -> both receive 110CN Mode0 (no Mode1), ACK15=[1], 11B N36, N5, N3, N26, 44B N27.
            var selRes = await f.SendAsync(0, 15, new byte[4], seq: 100);
            Check.Equal("LocalPartyDungeonSelectorOpened", selRes.Outcome);

            foreach (int i in new[] { 0, 1 })
            {
                var frames = f.Sent[i];
                Check.Bytes([1], frames.Single(p => p.Class == 1 && p.Opcode == 15).Body);
                var n27 = frames.Single(p => p.Class == 0 && p.Opcode == 27).Body;
                Check.Equal(Client110DungeonPackets.EmptyPartyMonstersBytes, n27.Length); // 44B, NEVER 47B
                Check.True(n27.All(b => b == 0), "110CN N27 must be 44 zero bytes");
                Check.Equal(11, frames.Single(p => p.Class == 0 && p.Opcode == 36).Body.Length);
                Check.Equal(2, frames.Count(p => p.Class == 0 && p.Opcode == 3));
                Check.Bytes([0], frames.Single(p => p.Class == 0 && p.Opcode == 26).Body);
                Check.Equal(2, frames.Count(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 0));
                var peerMode1s = frames.Where(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 1).ToArray();
                Check.Equal(1, peerMode1s.Length);
                ushort peerMode1Uid = BinaryPrimitives.ReadUInt16LittleEndian(peerMode1s[0].Body.AsSpan(66, 2));
                ushort expectedOtherUid = f.Players[1 - i].Identity.Character;
                Check.Equal(expectedOtherUid, peerMode1Uid); // PeerMode1 ONLY for teammate, NEVER self (P0-1 anti-naked guard)
                Check.True(!frames.Any(p => p.Class == 0 && p.Opcode == 23 && p.Body.Length == 13),
                    "110CN SelectorOpened must never emit 13B N23");
            }
            f.ClearFrames();

            // 2) Leader enters dungeon 42 (C16) -> 1B ACK16 (leader only), N5, 110CN Mode0, 110CN Mode1,
            //    IMMEDIATELY followed by 188B N14(list=3) anti-naked worn sync, 41B N28, 110CN N29, 11B N36, N120.
            var enterRes = await f.SendAsync(0, 16, BuildEnterBody(42), seq: 101);
            Check.Equal("LocalPartyDungeonEntryStarted", enterRes.Outcome);
            Check.Bytes([1], f.Sent[0].Single(p => p.Class == 1 && p.Opcode == 16).Body); // 1B ACK16, NEVER 4B
            Check.True(!f.Sent[1].Any(p => p.Class == 1 && p.Opcode == 16), "Follower must not receive ACK16");

            foreach (int i in new[] { 0, 1 })
            {
                var frames = f.Sent[i];
                int mode0Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 0);
                int mode1Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 1);
                int wornN14Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == 14 && p.Body.Length >= 3 && p.Body[0] == 3);
                int n28Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == 28);
                int n1584Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == Client110DungeonPackets.ConsumableUseLimitNoticeOpcode);
                int n29Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == 29);
                int n36Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == 36);
                int n120Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == 120);

                Check.True(mode0Idx >= 0 && mode1Idx == mode0Idx + 1, "110CN entry must send Mode0 then Mode1");
                Check.True(wornN14Idx == mode1Idx + 1, "188B N14(list=3) anti-naked sync must immediately follow N2 Mode1");
                Check.True(n28Idx == wornN14Idx + 1 && n1584Idx == n28Idx + 1 && n29Idx == n1584Idx + 1 && n36Idx == n29Idx + 1 && n120Idx == n36Idx + 1,
                    "41B N28 -> N1584 -> 110CN N29 -> 11B N36 -> N120 must follow N14(list=3)");

                byte[] wornN14 = frames[wornN14Idx].Body;
                Client110M2Tests.AssertOrdinaryWornRestore(wornN14);
                Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(wornN14.AsSpan(3, 2)));
                Check.Equal(WornWeaponTemplateId, BinaryPrimitives.ReadUInt32LittleEndian(wornN14.AsSpan(5, 4)));
                Check.True(wornN14.AsSpan(3 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "188B worn row tail must be zero");

                byte[] n28 = frames[n28Idx].Body;
                Check.Equal(Client110DungeonPackets.EmptyDungeonStateBytes, n28.Length); // 41B, NEVER 36B
                Check.Equal(42u, BinaryPrimitives.ReadUInt32LittleEndian(n28.AsSpan(0, 4)));

                byte[] n29 = frames[n29Idx].Body;
                Check.Equal(Client110DungeonPackets.RoomCreateBaseBytes + Client110DungeonPackets.RoomSpawnEntryBytes, n29.Length);
                Check.Bytes(Client110DungeonPackets.DefaultRoomExtension.ToArray(), n29.AsSpan(13, 18).ToArray());
                Check.Equal((byte)0xFF, n29[37 + 16]); // explicit 0xFF sentinel in 22B spawn row

                Check.Equal(11, frames[n36Idx].Body.Length);
                // Must NEVER leak 100-cap N1360 or 153B rune refresh frames.
                Check.True(!frames.Any(p => p.Class == 0 && p.Opcode == 1360));
                Check.True(!frames.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length >= 3 && p.Body[0] == 46));
            }
            f.ClearFrames();

            // 3) Both finish room loading via C37 (8B) -> LoadingPending (ACK37 to first loader), then Ready + 11B N36 + N30 + N37 + N120 + N3.
            Check.Equal("LocalPartyDungeonLoadingPending", (await f.SendAsync(0, 37, new byte[8], seq: 102)).Outcome);
            Check.Bytes([1], f.Sent[0].Single(p => p.Class == 1 && p.Opcode == 37).Body);
            f.ClearFrames();

            Check.Equal("LocalPartyDungeonLoaded", (await f.SendAsync(1, 37, new byte[8], seq: 103)).Outcome);
            Check.True(f.Players.All(p => p.Session.Snapshot.Get<LocalDungeonState>()!.Phase == LocalDungeonPhase.Ready));
            Check.True(!f.Sent[0].Any(p => p.Class == 1 && p.Opcode == 37), "Non-final loader must not get duplicate ACK37 on release");
            Check.Bytes([1], f.Sent[1].Single(p => p.Class == 1 && p.Opcode == 37).Body);
            foreach (int i in new[] { 0, 1 })
            {
                Check.Equal(11, f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 36).Body.Length);
                Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 30));
                Check.True(f.Sent[i].Any(p => p.Class == 0 && p.Opcode == 37));
            }
            f.ClearFrames();

            // 4) Kill room (0,0) monster on shared coordinator, then move to boss room (1,0) via 118B 110CN C45.
            var run0 = f.Coordinator.For(f.Leader)!.Run;
            ushort mob0 = LocalDungeonNavigation.ActorBase(run0);
            var kill0 = await f.Coordinator.ExecuteAsync(f.Players[1].Identity, LocalGuildPartyDungeonTests.Death(mob0, f.Players[1].Identity.Character));
            Check.True(kill0.Accepted, kill0.Reason ?? "Room 0 monster kill rejected");
            Check.True(f.Players.All(p => p.Session.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(mob0)));

            byte[] c45_118 = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
            c45_118[0] = 1; // target X = 1
            c45_118[1] = 0; // target Y = 0
            Client110DungeonPackets.DefaultRoomExtension.CopyTo(c45_118.AsSpan(100, 18));

            var moveRes = await f.SendAsync(0, 45, c45_118, seq: 104);
            Check.Equal("LocalPartyDungeonRoomStarted", moveRes.Outcome);
            foreach (int i in new[] { 0, 1 })
            {
                var n29Boss = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 29).Body;
                Check.Equal((byte)1, n29Boss[0]);
                Check.Equal((byte)0, n29Boss[1]);
                Check.Equal(Client110DungeonPackets.RoomCreateBaseBytes + Client110DungeonPackets.RoomSpawnEntryBytes, n29Boss.Length);
                Check.Bytes(Client110DungeonPackets.DefaultRoomExtension.ToArray(), n29Boss.AsSpan(13, 18).ToArray());
                Check.Equal(11, f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 36).Body.Length);
            }
            f.ClearFrames();

            // 5) Load boss room (C37) and kill boss.
            await f.SendAsync(0, 37, new byte[8], seq: 105);
            await f.SendAsync(1, 37, new byte[8], seq: 106);
            var bossRun = f.Coordinator.For(f.Leader)!.Run;
            ushort bossActor = LocalDungeonNavigation.ActorBase(bossRun);
            var bossKill = await f.Coordinator.ExecuteAsync(f.Leader, LocalGuildPartyDungeonTests.Death(bossActor, f.Leader.Character));
            Check.True(bossKill.Accepted, bossKill.Reason ?? "Boss kill rejected");
            Check.True(f.Players.All(p => p.Session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared));
            f.ClearFrames();

            // 6) Both return to town via C42 -> 16B N23 + 19B N24 + 188B N13 (NEVER 13B N23 or 153B N13).
            var followerReturn = await f.SendAsync(1, 42, [], seq: 107);
            Check.Equal("LocalPartyDungeonMemberDeparted", followerReturn.Outcome);
            AssertReturnedToTown110(f.Sent[1], f.Players[1].Identity.Character);
            // Surviving leader still in dungeon gets N10(leftSlot=1) -> N9(kind=2, stable slot 0) -> N26(hostSlot=0),
            // NEVER a mid-battle N9(kind=0) FullSync, N11 endpoint reset, or 13B N23.
            int n10Idx = f.Sent[0].FindIndex(p => p.Class == 0 && p.Opcode == Client110PartyPackets.WalkoutNoticeOpcode);
            int n9UpdateIdx = f.Sent[0].FindIndex(p => p.Class == 0 && p.Opcode == 9 && p.Body.Length >= 10 && p.Body[9] == 2);
            int n26Idx = f.Sent[0].FindIndex(p => p.Class == 0 && p.Opcode == 26);
            Check.True(n10Idx >= 0 && n9UpdateIdx > n10Idx && n26Idx > n9UpdateIdx,
                "110CN surviving teammate must receive N10 -> N9(kind=2) -> N26 in strict order");
            Check.Bytes(new byte[] { 1, 0 }, f.Sent[0][n10Idx].Body);
            Check.Equal(29 + 14 + 4, f.Sent[0][n9UpdateIdx].Body.Length);
            Check.True(!f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 9 && (p.Body.Length < 10 || p.Body[9] != 2)),
                "110CN must never re-emit N9(kind=0) FullSync to surviving teammates while still in dungeon");
            Check.True(!f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 11),
                "110CN must never re-emit N11 to surviving teammates while still in dungeon");
            Check.True(!f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 23 && p.Body.Length == 13));
            f.ClearFrames();

            var leaderReturn = await f.SendAsync(0, 42, [], seq: 108);
            Check.Equal("LocalPartyDungeonClosed", leaderReturn.Outcome);
            AssertReturnedToTown110(f.Sent[0], f.Players[0].Identity.Character);
            Check.True(f.Players.All(p => p.Session.Snapshot.Get<LocalDungeonState>()!.Phase == LocalDungeonPhase.Idle));
        }

        // Part B: 100-cap zero-regression guard (Client110Bridge = false)
        await using (var legacy = await SharedDungeonFixture.CreateAsync(client110Bridge: false))
        {
            Check.Equal("LocalPartyDungeonSelectorOpened", (await legacy.SendAsync(0, 15, new byte[4], seq: 200)).Outcome);
            foreach (int i in new[] { 0, 1 })
            {
                Check.Equal(47, legacy.Sent[i].Single(p => p.Class == 0 && p.Opcode == 27).Body.Length);
                Check.Equal(10, legacy.Sent[i].Single(p => p.Class == 0 && p.Opcode == 36).Body.Length);
                Check.True(legacy.Sent[i].Any(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 1));
            }
            legacy.ClearFrames();

            Check.Equal("LocalPartyDungeonEntryStarted", (await legacy.SendAsync(0, 16, BuildEnterBody(42), seq: 201)).Outcome);
            Check.Equal(4, legacy.Sent[0].Single(p => p.Class == 1 && p.Opcode == 16).Body.Length); // 100-cap 4B ACK16
            foreach (int i in new[] { 0, 1 })
            {
                Check.Equal(36, legacy.Sent[i].Single(p => p.Class == 0 && p.Opcode == 28).Body.Length); // 100-cap 36B N28
                Check.Equal(23 + 21, legacy.Sent[i].Single(p => p.Class == 0 && p.Opcode == 29).Body.Length); // 100-cap N29
                Check.Equal(10, legacy.Sent[i].Single(p => p.Class == 0 && p.Opcode == 36).Body.Length); // 100-cap 10B N36
                Check.True(!legacy.Sent[i].Any(p => p.Class == 0 && p.Opcode == 14 && p.Body.Length >= 3 && p.Body[0] == 3
                    && p.Body.Length == 3 + checked(p.Body[1] | (p.Body[2] << 8)) * 188),
                    "100-cap must not emit 188B N14(list=3)");
            }
            legacy.ClearFrames();

            await legacy.SendAsync(0, 37, new byte[8], seq: 202);
            await legacy.SendAsync(1, 37, new byte[8], seq: 203);
            legacy.ClearFrames();

            var run = legacy.Coordinator.For(legacy.Leader)!.Run;
            ushort mob = LocalDungeonNavigation.ActorBase(run);
            Check.True((await legacy.Coordinator.ExecuteAsync(legacy.Leader, LocalGuildPartyDungeonTests.Death(mob, legacy.Leader.Character))).Accepted);

            byte[] c45_64 = new byte[64];
            c45_64[0] = 1;
            Check.Equal("LocalPartyDungeonRoomStarted", (await legacy.SendAsync(0, 45, c45_64, seq: 204)).Outcome);
            Check.Equal(23 + 21, legacy.Sent[0].Single(p => p.Class == 0 && p.Opcode == 29).Body.Length);
            Check.Equal(10, legacy.Sent[0].Single(p => p.Class == 0 && p.Opcode == 36).Body.Length);
            legacy.ClearFrames();

            await legacy.SendAsync(0, 37, new byte[8], seq: 205);
            await legacy.SendAsync(1, 37, new byte[8], seq: 206);
            legacy.ClearFrames();

            Check.Equal("LocalPartyDungeonMemberDeparted", (await legacy.SendAsync(1, 42, [], seq: 207)).Outcome);
            Check.Equal(13, legacy.Sent[1].Single(p => p.Class == 0 && p.Opcode == 23).Body.Length); // 100-cap 13B N23
        }
    }

    // -------------------------------------------------------------------------
    // Assertion & Wire Packet Builders
    // -------------------------------------------------------------------------

    private static void AssertNoLegacyTownContamination(List<WirePacket> frames)
    {
        Check.True(!frames.Any(p => p.Class == 0 && p.Opcode == 23),
            "Client110Bridge party projection must never emit legacy 13B PeerArea (N23)");
        Check.True(!frames.Any(p => p.Class == 0 && p.Opcode == 22),
            "Client110Bridge party projection must never emit legacy N22 position updates");
        Check.True(!frames.Any(p => p.Class == 0 && p.Opcode == 2 && p.Body.Length > 0 && p.Body[0] == 1),
            "Client110Bridge party projection must never emit Mode1 actor frames");
    }

    private static void AssertReturnedToTown110(List<WirePacket> frames, ushort characterId)
    {
        var n23 = frames.Single(p => p.Class == 0 && p.Opcode == 23).Body;
        Check.Equal(16, n23.Length); // 110CN 16B N23, NEVER 13B
        Check.Equal(characterId, BinaryPrimitives.ReadUInt16LittleEndian(n23.AsSpan(0, 2)));

        var n24 = frames.Single(p => p.Class == 0 && p.Opcode == 24).Body;
        Check.Equal(19, n24.Length); // 110CN 19B N24
        Check.Equal(characterId, BinaryPrimitives.ReadUInt16LittleEndian(n24.AsSpan(10, 2)));

        Check.True(!frames.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == 0),
            "Each returning party member must retain their unchanged ordinary bag");
        Check.True(!frames.Any(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0),
            "Returning one member must not project another member's inventory");
    }

    private static WirePacket ClientPacket(ushort opcode, byte[] body, ushort seq)
        => PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, body),
            TransportKind.Game,
            PacketDirection.ClientToServer);

    private static byte[] BuildUdpRegister(ushort port)
        => new PacketWriter()
            .U8(0).Raw([127, 0, 0, 1]).Raw([127, 0, 0, 1])
            .U8((byte)(port >> 8)).U8((byte)port)
            .U32(1500)
            .Block("mac-110cn"u8)
            .Bytes();

    private static byte[] BuildCreate110Standard(
        byte[]? title, byte options, byte capacity = 4, uint dungeon = 0, byte difficulty = 0, byte titleStyle = 0)
    {
        var w = new PacketWriter().U8(0).U8(titleStyle);
        if (titleStyle == 0) w.Block(title ?? []);
        return w.U8(capacity).U32(dungeon).U8(difficulty).U16(0).U8(0).U8(0).U16(0)
            .U8(options).U32(uint.MaxValue).Bytes();
    }

    private static byte[] BuildCreate110Ui(
        byte[]? title, ReadOnlySpan<byte> roles8, byte capacity = 4, uint dungeon = 0, byte difficulty = 0, byte titleStyle = 0)
    {
        var w = new PacketWriter().U8(0).U8(titleStyle);
        if (titleStyle == 0) w.Block(title ?? []);
        return w.U8(capacity).U32(dungeon).U8(difficulty).U16(0).U8(0).U8(0).U16(0)
            .Raw(roles8).U32(uint.MaxValue).Bytes();
    }

    private static byte[] BuildCreate110Compact(
        byte[]? title, byte capacity = 4, uint dungeon = 0, byte difficulty = 0, byte titleStyle = 0)
    {
        var w = new PacketWriter().U8(0).U8(titleStyle);
        if (titleStyle == 0) w.Block(title ?? []);
        return w.U8(capacity).U32(dungeon).U8(difficulty).U16(0).U8(0).U8(0).U16(0)
            .U32(uint.MaxValue).Bytes();
    }

    private static byte[] BuildSearch110(ushort requester, ushort channel, ushort group, string title = "", byte semiRaidType = 0)
    {
        byte[] body = new byte[Client110PartyPackets.SearchRequestBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(0, 2), requester);
        body[2] = 1; // kind = 1 (party search)
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(11, 4), -1); // Raw2 = -1
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(15, 2), group);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(17, 2), channel);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(19, 2), requester);
        body[24] = 1; // Sort
        body[28] = semiRaidType;
        body[29] = 7; // Roles mask
        if (title.Length > 0)
            System.Text.Encoding.ASCII.GetBytes(title).CopyTo(body.AsSpan(30));
        return body;
    }

    private static byte[] BuildEnterBody(uint dungeonId)
        => new PacketWriter(21)
            .U32(dungeonId).U8(0).U16(0).U8(0).U8(0).U16(ushort.MaxValue)
            .U32(0).U8(0).U32(0).U8(0)
            .Bytes();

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

    // -------------------------------------------------------------------------
    // Synthetic Fixtures (Party Lifecycle & Shared Dungeon)
    // -------------------------------------------------------------------------

    private sealed class PartySessionExecutor(ILocalEntryStore store, ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command switch
            {
                LocalPartyLeaveCommand leave => LocalPartyLeave.ExecuteAsync(store, null, leave, context, token),
                LocalPartyAuthorityCommand authority => LocalPartyAuthority.ExecuteAsync(store, authority, context, token),
                LocalPartyPeerRegisterCommand peer => LocalPartyPeerRegistration.ExecuteAsync(store, peer, context, token),
                LocalSpecialLobbyTeleportCommand teleport => ValueTask.FromResult(LocalSpecialChannelRules.Teleport(
                    context.Snapshot.Get<LocalAccountSnapshot>()!,context.Snapshot.Get<LocalChannelState>()!,teleport)),
                LocalCharacterInfoCommand => ValueTask.FromResult(new CommandEffect("LocalEntry",
                    new LocalEntryOutcome(LocalEntryStatus.CharacterInfo, context.Snapshot.Get<LocalAccountSnapshot>()!))),
                _ => inner.ExecuteAsync(command, context, token)
            };
    }

    private sealed class MoveStubHandler(
        LocalPartyDungeonCoordinatorTests.Player player,
        LocalPartyDungeonCoordinatorTests.MemoryStore store,
        ushort nextTown,
        ushort nextArea,
        ushort nextX,
        ushort nextY) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            await player.Change(c => c with { Town = nextTown, Area = nextArea, X = nextX, Y = nextY, Direction = 5 }, store);
            return new("LocalEntryPositionSaved");
        }
    }

    private static async Task LateLeaveAfterReturn()
    {
        await using var fixture=await PartyHostFixture.CreateAsync(client110Bridge:true,playerCount:1);
        var player=fixture.Players[0];
        var returned=player.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null};
        await player.Publish(returned,new LocalChannelState(LocalChannelKind.Town,false));
        await fixture.SendAsync(0,13,new byte[4],31);
        var ack=fixture.Sent[0].Single();
        Check.Equal((byte)1,ack.Class);
        Check.Equal((ushort)13,ack.Opcode);
        Check.Equal((ushort)31,ack.Sequence);
        Check.Bytes([0,0,0],ack.Body);

        fixture.ClearFrames();
        await fixture.SendAsync(0,13,[1,0,0,0],32);
        Check.True(fixture.Sent[0].Any(f=>f.Opcode==488));

        // Special-channel fallback delegates C13 to the local entry handler.
        fixture.ClearFrames();
        fixture.Store.Accounts[returned.Account]=new(returned,fixture.Store.Accounts[returned.Account].Assets);
        await player.Publish(new LocalChannelState(LocalChannelKind.SpecialLobby,false){SpecialChannelId=81});
        using var entry=new LocalEntryModule(fixture.Store,[],()=>0);
        var handler=entry.Routes(client110Bridge:true).Single(r=>r.Key==RouteTableBuilder.GameKey(13)).Value;
        await handler.HandleAsync(ClientPacket(13,new byte[4],33),fixture.Contexts[0],default);
        var fallbackAck=fixture.Sent[0].Single();
        Check.Equal((ushort)13,fallbackAck.Opcode);
        Check.Equal((ushort)33,fallbackAck.Sequence);
        Check.Bytes([0,0,0],fallbackAck.Body);
    }

    private enum RemovalRace { KickReplacement, KickReadmitted, KickPromoted, KickRenamed, LeaveReadmitted, LeaveNewParty, LeaveRenamed }

    private static async Task DelayedRemoval(RemovalRace race)
    {
        await using var f=await PartyHostFixture.CreateAsync(true,3);
        for(int i=0;i<3;i++)
            await f.SendAsync(i,2,BuildUdpRegister(port:(ushort)(7601+i)),(ushort)(100+i));
        var leader=f.Players[0].Identity;
        var other=f.Players[1].Identity;
        var replacement=f.Players[2].Identity;
        Check.True((await f.World.InviteAsync(leader,other,1)).Accepted);
        var before=(await f.World.AnswerAsync(other,leader.Character,true)).Roster!;
        bool kick=race is RemovalRace.KickReplacement or RemovalRace.KickReadmitted or RemovalRace.KickPromoted or RemovalRace.KickRenamed;
        int player=kick&&race!=RemovalRace.KickPromoted?0:1;
        ushort opcode=kick?(ushort)14:(ushort)13;
        byte slot=player==0?(byte)1:(byte)0;
        f.ClearFrames();
        Task<RouteResult> pending;
        LocalPartyRoster newer;
        // Hold only the requester's durable authorization while another party operation commits.
        await using(var held=await f.Players[player].Session.ReserveAsync())
        {
            pending=f.SendAsync(player,opcode,kick?[slot]:[0,0,0,0],1).AsTask();
            Check.True(!pending.IsCompleted);
            if(race==RemovalRace.KickPromoted)
                newer=(await f.World.TransferLeaderAsync(leader,before,before.Members.Single(m=>m.Identity==other))).Roster!;
            else if(race is RemovalRace.KickRenamed or RemovalRace.LeaveRenamed)
                newer=(await f.World.SetAsync(leader,before.Settings with {TitleBytes=[65]})).Roster!;
            else
            {
                Check.True((await f.World.LeaveAsync(other)).Accepted);
                if(race==RemovalRace.LeaveNewParty)
                {
                    Check.True((await f.World.InviteAsync(replacement,other,2)).Accepted);
                    newer=(await f.World.AnswerAsync(other,replacement.Character,true)).Roster!;
                }
                else
                    newer=(await f.World.RejoinAsync(race==RemovalRace.KickReplacement?replacement:other,before.Id,before.Generation,1)).Roster!;
            }
        }
        var result=await pending;
        if(race is RemovalRace.KickRenamed or RemovalRace.LeaveRenamed)
        {
            Check.Equal(kick?"LocalPartyKicked":"LocalPartyLeft",result.Outcome);
            Check.True(f.World.For(other) is null);
            Check.Bytes([65],f.World.For(leader)!.Settings.TitleBytes.ToArray());
            return;
        }
        Check.Equal("LocalPartyRejected",result.Outcome);
        Check.Equal((byte)0,f.Sent[player].Single(p=>p.Class==1&&p.Opcode==opcode).Body[0]);
        Check.True(newer.Members.All(m=>ReferenceEquals(f.World.For(m.Identity),newer)));
        Check.True(!f.Sent.SelectMany(p=>p).Any(p=>p.Class==0&&p.Opcode==9));
        // Fresh requests for the current slot or membership still work.
        Check.Equal(kick?"LocalPartyKicked":"LocalPartyLeft",(await f.SendAsync(player,opcode,kick?[slot]:[0,0,0,0],2)).Outcome);
    }

    private enum ApplicationRace { Left, NewParty, Readmitted, Transferred, Renamed, OtherLeft }
    private static async Task DelayedApplication(bool crossMap, ApplicationRace race)
    {
        await using var f = await PartyHostFixture.CreateAsync(true, 4);
        for (int i = 0; i < 4; i++)
            await f.SendAsync(i, 2, BuildUdpRegister(port: (ushort)(7901 + i)), (ushort)(100 + i));
        var leader = f.Players[0].Identity;
        var clicked = f.Players[1].Identity;
        var applicant = f.Players[2].Identity;
        var other = f.Players[3].Identity;
        Check.True((await f.World.InviteAsync(leader, clicked, 1)).Accepted);
        var before = (await f.World.AnswerAsync(clicked, leader.Character, true)).Roster!;
        if (race == ApplicationRace.OtherLeft)
            Check.True((await f.World.RejoinAsync(other, before.Id, before.Generation, 2)).Accepted);
        ushort opcode = crossMap ? Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode : (ushort)10;
        var body = crossMap ? BuildExpandingJoinOrInvite2148(0, f.Players[1].Account.Selected!.Name)
            : new PacketWriter(13).U16(clicked.Character).U8(0).U32(0).U32(0).U16(0).Bytes();
        f.ClearFrames();
        Task<RouteResult> pending;
        // Hold the applicant's authorization, without blocking either target or the party owner.
        await using (var held = await f.Players[2].Session.ReserveAsync())
        {
            pending = f.SendAsync(2, opcode, body, 1).AsTask();
            Check.True(!pending.IsCompleted);
            if (race == ApplicationRace.Renamed)
                Check.True((await f.World.SetAsync(leader, before.Settings with { TitleBytes = [65] })).Accepted);
            else if (race == ApplicationRace.OtherLeft)
                Check.True((await f.World.LeaveAsync(other)).Accepted);
            else if (race == ApplicationRace.Transferred)
                Check.True((await f.World.TransferLeaderAsync(leader, before, before.Members.Single(m => m.Identity == clicked))).Accepted);
            else
            {
                Check.True((await f.World.LeaveAsync(clicked)).Accepted);
                if (race == ApplicationRace.NewParty)
                {
                    Check.True((await f.World.InviteAsync(other, clicked, 2)).Accepted);
                    Check.True((await f.World.AnswerAsync(clicked, other.Character, true)).Accepted);
                }
                else if (race == ApplicationRace.Readmitted)
                    Check.True((await f.World.RejoinAsync(clicked, before.Id, before.Generation, 1)).Accepted);
            }
        }
        var result = await pending;
        string prefix = crossMap ? "Client110ExpandingPartyJoinOrInvite" : "LocalParty";
        if (race is not (ApplicationRace.Renamed or ApplicationRace.OtherLeft))
        {
            Check.Equal(prefix + "Rejected", result.Outcome);
            Check.Equal((byte)0, f.Sent[2].Single(p => p.Class == 1 && p.Opcode == opcode).Body[0]);
            Check.True(f.Players.All(p => f.World.InvitationFor(p.Session) is null));
            Check.True(!f.Sent.SelectMany(frames => frames).Any(p => p.Class == 0 && p.Opcode == 7));
            f.ClearFrames();
            result = await f.SendAsync(2, opcode, body, 2);
        }
        Check.Equal(prefix + "Invited", result.Outcome);
        int recipient = race switch { ApplicationRace.NewParty => 3, ApplicationRace.Left or ApplicationRace.Transferred => 1, _ => 0 };
        var invitation = f.World.InvitationFor(f.Players[recipient].Session)!;
        Check.Equal(applicant, invitation.Inviter);
        Check.Equal(f.Players[recipient].Identity, invitation.Invitee);
        Check.Equal(1, f.Sent.SelectMany(frames => frames).Count(p => p.Class == 0 && p.Opcode == 7));
        Check.True(f.Sent[recipient].Any(p => p.Class == 0 && p.Opcode == 7));
    }

    private enum ProfileChange { Kick, ViewerRejoins, SenderRejoins, Rename }

    private sealed class PartyLevelUp(PartyHostFixture fixture,int player) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await fixture.Players[player].Change(c=>c with {Level=101},fixture.Store);
            return new("SyntheticPartyLevelUp");
        }
    }

    private static async Task QueuedProfile(ProfileChange change)
    {
        await using var f=await PartyHostFixture.CreateAsync(true);
        await FormPartyAsync(f);
        await f.Players[1].Change(c=>c with {Town=40,Area=2},f.Store);
        var leader=f.Players[0].Identity;
        var other=f.Players[1].Identity;
        var roster=f.World.For(leader)!;
        int sender=change==ProfileChange.SenderRejoins?1:0;
        int viewer=1-sender;
        var original=f.Contexts[viewer];
        Func<bool>? canWrite=null;
        f.Contexts[viewer]=original with {TrySendBatch=(frames,guard)=>
        {
            var notice=PacketCodec.Decode(frames.Single(),TransportKind.Game,PacketDirection.ServerToClient);
            Check.True(notice is {Class:0,Opcode:2}&&notice.Body[0]==0);
            Check.True(canWrite is null&&guard());
            canWrite=guard;
            return true;
        }};
        // Only the reward effect is synthetic. Retain the real party N2 until the membership change commits.
        var claim=new PacketWriter(10).U16(34).U16(21331).U16(ushort.MaxValue).U16(1).U16(ushort.MaxValue).Bytes();
        await f.Module.HandleAsync(ClientPacket(34,claim,42),new PartyLevelUp(f,sender),f.Contexts[sender],default);
        f.Contexts[viewer]=original;
        Check.True(canWrite is not null&&canWrite());
        if(change==ProfileChange.Rename)
            Check.True((await f.World.SetAsync(leader,roster.Settings with {TitleBytes=[65]})).Accepted);
        else if(change==ProfileChange.Kick)
            Check.True((await f.World.KickAsync(leader,1)).Accepted);
        else
        {
            Check.True((await f.World.LeaveAsync(other)).Accepted);
            Check.True((await f.World.InviteAsync(leader,other,0)).Accepted);
            var returned=(await f.World.AnswerAsync(other,leader.Character,true)).Roster!;
            Check.Equal(roster.Generation,returned.Generation);
            Check.Equal((byte)1,returned.Members.Single(m=>m.Identity==other).Slot);
        }
        Check.True(leader.IsCurrent()&&other.IsCurrent());
        Check.Equal(change==ProfileChange.Rename,canWrite!());
    }

    private static async Task DelayedDecline(int sender,int receiver,bool joinBeforeWrite)
    {
        await using var f=await PartyHostFixture.CreateAsync(true,3);
        for(int i=0;i<3;i++)
            await f.SendAsync(i,2,BuildUdpRegister(port:(ushort)(8001+i)),(ushort)(100+i));
        byte[] Invite(int target)=>new PacketWriter(13).U16(f.Players[target].Identity.Character).U8(0).U32(123).U16(0).U32(0).Bytes();
        Check.Equal("LocalPartyInvited",(await f.SendAsync(0,10,Invite(1),1)).Outcome);

        // Retain the exact N8 guard that the connection will run again at write time.
        var original=f.Contexts[0];
        Func<bool>? canWrite=null;
        f.Contexts[0]=original with {TrySendBatch=(frames,guard)=>
        {
            if(frames.Count==1&&PacketCodec.Decode(frames[0],TransportKind.Game,PacketDirection.ServerToClient)
                is {Class:0,Opcode:8} refusal)
            {
                Check.Bytes(LocalPartyPeerPackets.Declined(f.Players[1].Identity.Character,0),refusal.Body);
                Check.True(guard());
                canWrite=guard;
                return true;
            }
            return original.TrySendBatch!(frames,guard);
        }};
        var no=new PacketWriter(9).U16(f.Players[0].Identity.Character).U8(0).U32(0).U16(0x85).Bytes();
        Check.Equal("LocalPartyDeclined",(await f.SendAsync(1,11,no,2)).Outcome);
        f.Contexts[0]=original;
        Check.True(canWrite is not null&&canWrite());

        Check.Equal("LocalPartyInvited",(await f.SendAsync(sender,10,Invite(receiver),3)).Outcome);
        var replacement=f.World.InvitationFor(f.Players[receiver].Session)!;
        Check.True(f.World.Pending(replacement));
        var yes=new PacketWriter(7).U16(f.Players[sender].Identity.Character).U8(0).U32(0).Bytes();
        if(joinBeforeWrite)Check.Equal("LocalPartyJoined",(await f.SendAsync(receiver,11,yes,4)).Outcome);
        Check.Equal(sender==2,canWrite!());
        if(!joinBeforeWrite)Check.Equal("LocalPartyJoined",(await f.SendAsync(receiver,11,yes,4)).Outcome);
        Check.Equal(2,f.World.For(f.Players[receiver].Identity)!.Members.Length);
    }

    private static async Task DelayedAnswer(bool accept)
    {
        await using var f=await PartyHostFixture.CreateAsync(true);
        for(int i=0;i<2;i++)
            await f.SendAsync(i,2,BuildUdpRegister(port:(ushort)(7701+i)),(ushort)(100+i));
        f.ClearFrames();
        var inviter=f.Players[0].Identity;
        var receiver=f.Players[1].Identity;
        var first=(await f.World.InviteAsync(inviter,receiver,42)).Invitation!;
        var yes=new PacketWriter(7).U16(inviter.Character).U8(0).U32(0).Bytes();
        var no=new PacketWriter(9).U16(inviter.Character).U8(0).U32(0).U16(0x85).Bytes();
        Task<RouteResult> pending;
        LocalPartyInvitation replacement;
        await using(var held=await f.Players[1].Session.ReserveAsync())
        {
            pending=f.SendAsync(1,11,accept?yes:no,1).AsTask();
            Check.True(!pending.IsCompleted);
            Check.True((await f.World.WithdrawUndeliveredAsync(first)).Accepted);
            replacement=(await f.World.InviteAsync(inviter,receiver,42)).Invitation!;
        }
        Check.Equal("LocalPartyRejected",(await pending).Outcome);
        Check.True(f.World.Pending(replacement)&&f.World.For(receiver) is null);
        Check.True(!f.Sent[0].Any(p=>p.Class==0&&p.Opcode is 8 or 9));
        Check.Equal("LocalPartyJoined",(await f.SendAsync(1,11,yes,2)).Outcome);
        Check.Equal(2,f.World.For(receiver)!.Members.Length);
    }

    private static async Task RejectedCrossMapPrune(int? departing, bool failReply)
    {
        await using var f = await PartyHostFixture.CreateAsync(true, 5);
        for (int i = 0; i < 5; i++)
            await f.SendAsync(i, 2, BuildUdpRegister(port: (ushort)(7801 + i)), (ushort)(100 + i));
        var leader = f.Players[0].Identity;
        var member = f.Players[1].Identity;
        Check.True((await f.World.InviteAsync(leader, member, 1)).Accepted);
        var original = (await f.World.AnswerAsync(member, leader.Character, true)).Roster!;
        await f.Players[3].Change(c => c with { Name = "跨图目标", Town = 40, Area = 2 }, f.Store);
        const ushort opcode = Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode;
        var body = BuildExpandingJoinOrInvite2148(0, "跨图目标");
        Check.Equal("Client110ExpandingPartyJoinOrInviteInvited", (await f.SendAsync(2, opcode, body, 1)).Outcome);
        var pending = f.World.InvitationFor(f.Players[3].Session);
        Check.True(pending is not null);
        f.ClearFrames();
        // A new character selection is visible to the world before its own cleanup command arrives.
        if (departing is int index)
            await f.Players[index].Publish(new LocalChannelState(LocalChannelKind.Town) { SelectionGeneration = 2 });
        if (failReply)
        {
            f.Contexts[4] = f.Contexts[4] with { SendAsync = (_, _) => throw new IOException("Synthetic rejection ACK failure") };
            await Check.ThrowsAsync<IOException>(async () => await f.SendAsync(4, opcode, body, 2));
        }
        else
        {
            Check.Equal("Client110ExpandingPartyJoinOrInviteRejected", (await f.SendAsync(4, opcode, body, 2)).Outcome);
            Check.Equal((byte)0, f.Sent[4].Single(p => p.Class == 1 && p.Opcode == opcode).Body[0]);
        }
        Check.True(ReferenceEquals(pending, f.World.InvitationFor(f.Players[3].Session)));
        Check.True(!f.Sent.SelectMany(frames => frames).Any(p => p.Class == 0 && p.Opcode == 7));
        if (departing is not int removed)
        {
            Check.True(ReferenceEquals(original, f.World.For(leader)));
            Check.True(!f.Sent[0].Any() && !f.Sent[1].Any());
            return;
        }
        int survivor = 1 - removed;
        var current = f.World.For(f.Players[survivor].Identity)!;
        Check.Equal(original.Generation, current.Generation);
        Check.Equal(original.Version + 1, current.Version);
        Check.Equal(f.Players[survivor].Session.Id, current.Leader);
        Check.Equal((byte)survivor, current.Members.Single().Slot);
        Check.True(f.Sent[survivor].Single(p => p.Class == 0 && p.Opcode == 9).Body.Length > 12);
        Check.Bytes(LocalPartyP2pPackets.Host((byte)survivor), f.Sent[survivor].Single(p => p.Class == 0 && p.Opcode == 26).Body);
        Check.Equal(7, f.Sent[survivor].Single(p => p.Class == 0 && p.Opcode == 153).Body.Length);
        Check.True(!f.Sent[removed].Any());
        Check.True((await f.World.PruneAsync()).Events.IsEmpty);
    }

    private static async Task CrossMapInvitation(bool application, bool rejectFirst)
    {
        await using var f = await PartyHostFixture.CreateAsync(true, 3);
        for (int i = 0; i < 3; i++)
            await f.SendAsync(i, 2, BuildUdpRegister(port: (ushort)(7701 + i)), (ushort)(100 + i));
        await f.Players[1].Change(c => c with { Name = "跨图队友", Town = 40, Area = 2 }, f.Store);
        if (application)
        {
            var leader = f.Players[0].Identity;
            var member = f.Players[1].Identity;
            Check.True((await f.World.InviteAsync(leader, member, 1)).Accepted);
            Check.True((await f.World.AnswerAsync(member, leader.Character, true)).Accepted);
        }
        const ushort opcode = Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode;
        var body = BuildExpandingJoinOrInvite2148(0, "跨图队友");
        int receiver = application ? 0 : 1;
        var original = f.Contexts[receiver];
        f.ClearFrames();
        if (rejectFirst)
        {
            bool refused = false;
            f.Contexts[receiver] = original with { TrySendBatch = (_, _) => { refused = true; return false; } };
            var failed = await f.SendAsync(2, opcode, body, 1);
            Check.True(refused);
            Check.Equal("Client110ExpandingPartyJoinOrInviteRejected", failed.Outcome);
            var ack = f.Sent[2].Single(p => p.Class == 1 && p.Opcode == opcode);
            Check.Equal(Client110PartyPackets.ExpandingPartyJoinOrInviteAckBytes, ack.Body.Length);
            Check.Equal((byte)0, ack.Body[0]);
            Check.True(f.Sent[2].Any(p => p.Class == 0 && p.Opcode == 488));
            Check.True(f.World.InvitationFor(original.Session) is null);
            f.Contexts[receiver] = original;
            f.ClearFrames();
        }
        Check.Equal("Client110ExpandingPartyJoinOrInviteInvited", (await f.SendAsync(2, opcode, body, 2)).Outcome);
        var pending = f.World.InvitationFor(original.Session);
        Check.True(pending is not null);
        Check.Equal("Client110ExpandingPartyJoinOrInviteReplay", (await f.SendAsync(2, opcode, body, 3)).Outcome);
        Check.True(ReferenceEquals(pending, f.World.InvitationFor(original.Session)));
        Check.Equal(1, f.Sent.SelectMany(frames => frames).Count(p => p.Class == 0 && p.Opcode == 7));
        Check.True(f.Sent[receiver].Any(p => p.Class == 0 && p.Opcode == 7));
        var yes = new PacketWriter(7).U16(f.Players[2].Identity.Character).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyJoined", (await f.SendAsync(receiver, 11, yes, 4)).Outcome);
        Check.Equal(application ? 3 : 2, f.World.For(f.Players[2].Identity)!.Members.Length);
    }

    private static async Task RefusedInvitation(bool anotherSender)
    {
        await using var f = await PartyHostFixture.CreateAsync(true,3);
        for(int i=0;i<3;i++)
            await f.SendAsync(i,2,BuildUdpRegister(port:(ushort)(7301+i)),(ushort)(100+i));
        f.ClearFrames();
        var recipient=f.Contexts[1];
        var body=new PacketWriter(13).U16(f.Players[1].Identity.Character).U8(0).U32(0).U32(0).U16(0).Bytes();
        bool refused=false;
        f.Contexts[1]=recipient with {TrySendBatch=(_,_)=>{refused=true;return false;}};
        await f.SendAsync(0,10,body,1);
        Check.True(refused);
        f.Contexts[1]=recipient;
        int sender=anotherSender?2:0;
        Check.Equal("LocalPartyInvited",(await f.SendAsync(sender,10,body,2)).Outcome);
        await f.SendAsync(sender,10,body,3);
        var notice=f.Sent[1].Single(p=>p.Class==0&&p.Opcode==7);
        var inviter=f.Players[sender].Identity;
        Check.Equal(inviter.Character,BinaryPrimitives.ReadUInt16LittleEndian(notice.Body));
        Check.Equal("LocalPartyJoined",(await f.SendAsync(1,11,new PacketWriter(7).U16(inviter.Character).U8(0).U32(0).Bytes(),4)).Outcome);
        Check.Equal(2,f.World.For(inviter)!.Members.Length);
    }

    private static async Task FailedPeerList(int leader)
    {
        await using var f=await PartyHostFixture.CreateAsync(true,3);
        for(int i=0;i<3;i++)
            await f.SendAsync(i,2,BuildUdpRegister(port:(ushort)(7401+i)),(ushort)(100+i));
        var sender=f.Players[0].Identity;
        var recipient=f.Players[1].Identity;
        LocalPartyRoster? before=null;
        if(leader>=0)
        {
            var existing=f.Players[leader].Identity;
            Check.True((await f.World.InviteAsync(existing,f.Players[2].Identity,1)).Accepted);
            before=(await f.World.AnswerAsync(f.Players[2].Identity,existing.Character,true)).Roster!;
            Check.Equal(2,before.Members.Length);
        }
        f.ClearFrames();
        var body=new PacketWriter(13).U16(recipient.Character).U8(0).U32(0).U32(0).U16(0).Bytes();
        Check.Equal("LocalPartyInvited",(await f.SendAsync(0,10,body,1)).Outcome);
        // Simulate endpoint loss between C11 admission and construction of the new N11 list.
        var original=f.Contexts[1];
        f.Contexts[1]=original with {OnlinePeers=()=>f.World.For(sender)?.Members.Length==(before?.Members.Length??1)+1
            ?Array.Empty<RouteContext>():f.Contexts.ToArray()};
        var accept=new PacketWriter(7).U16(sender.Character).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyRejected",(await f.SendAsync(1,11,accept,2)).Outcome);
        f.Contexts[1]=original;
        Check.True(f.World.For(leader==1?sender:recipient) is null,"Failed admission must remove only the entrant");
        if(before is null)
            Check.True(f.World.For(sender) is null,"A failed initial join must not leave a phantom solo team");
        else
        {
            var kept=f.World.For(f.Players[leader].Identity)!;
            Check.Equal(before.Generation,kept.Generation);
            Check.Equal(before.Leader,kept.Leader);
            Check.True(before.Members.SequenceEqual(kept.Members));
            Check.True(kept.Version>before.Version);
        }
        Check.Equal("LocalPartyInvited",(await f.SendAsync(0,10,body,3)).Outcome);
        Check.Equal("LocalPartyJoined",(await f.SendAsync(1,11,accept,4)).Outcome);
        Check.Equal((before?.Members.Length??1)+1,f.World.For(sender)!.Members.Length);
    }

    private enum PeerRace { Rename, Disconnect, Promote, Readmit }
    private static async Task ConcurrentPeerList(PeerRace race)
    {
        await using var f=await PartyHostFixture.CreateAsync(true,3);
        for(int i=0;i<3;i++)
            await f.SendAsync(i,2,BuildUdpRegister(port:(ushort)(7501+i)),(ushort)(100+i));
        var applicant=f.Players[0].Identity;
        var leader=f.Players[1].Identity;
        var member=f.Players[2].Identity;
        Check.True((await f.World.InviteAsync(leader,member,1)).Accepted);
        var before=(await f.World.AnswerAsync(member,leader.Character,true)).Roster!;
        var body=new PacketWriter(13).U16(leader.Character).U8(0).U32(0).U32(0).U16(0).Bytes();
        Check.Equal("LocalPartyInvited",(await f.SendAsync(0,10,body,1)).Outcome);
        f.ClearFrames();
        var admitted=new TaskCompletionSource<LocalPartyRoster>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume=new ManualResetEventSlim();
        f.Contexts[1]=f.Contexts[1] with {OnlinePeers=()=>
        {
            if(f.World.For(applicant) is {} joined&&admitted.TrySetResult(joined))
            {
                Check.True(resume.Wait(TimeSpan.FromSeconds(10)));
                return Array.Empty<RouteContext>();
            }
            return f.Contexts;
        }};
        var accept=new PacketWriter(7).U16(applicant.Character).U8(0).U32(0).Bytes();
        var response=Task.Run(async()=>await f.SendAsync(1,11,accept,2));
        try
        {
            var joined=await admitted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var entrant=joined.Members.Single(m=>m.Identity==applicant);
            if(race==PeerRace.Readmit)Check.True((await f.World.LeaveAsync(applicant)).Accepted);
            var later=race switch
            {
                PeerRace.Rename=>await f.World.SetAsync(leader,joined.Settings with {TitleBytes=[65]}),
                PeerRace.Disconnect=>await f.World.CloseAsync(member.Session.Id),
                PeerRace.Promote=>await f.World.TransferLeaderAsync(leader,joined,entrant),
                _=>await f.World.RejoinAsync(applicant,joined.Id,joined.Generation,entrant.Slot)
            };
            Check.True(later.Accepted);
        }
        finally{resume.Set();}
        bool retained=race is PeerRace.Promote or PeerRace.Readmit;
        Check.Equal(retained?"LocalPartyJoined":"LocalPartyRejected",(await response).Outcome);
        var current=f.World.For(leader)!;
        Check.Equal(before.Generation,current.Generation);
        Check.Equal(race==PeerRace.Promote?applicant.Session.Id:leader.Session.Id,current.Leader);
        Check.Equal(retained,f.World.For(applicant) is not null);
        Check.Equal(race!=PeerRace.Disconnect,f.World.For(member) is not null);
        if(race==PeerRace.Rename)Check.Bytes([65],current.Settings.TitleBytes.ToArray());
        if(retained)Check.True(f.Sent[0].Any(p=>p.Class==0&&p.Opcode==9)&&f.Sent[0].Any(p=>p.Class==0&&p.Opcode==11));
    }

    private sealed class PartyHostFixture : IAsyncDisposable
    {
        public LocalPartyDungeonCoordinatorTests.MemoryStore Store { get; } = new();
        public LocalPartyWorld World { get; } = new();
        public LocalPartyModule Module { get; }
        public List<LocalPartyDungeonCoordinatorTests.Player> Players { get; } = [];
        public List<RouteContext> Contexts { get; } = [];
        public List<WirePacket>[] Sent { get; }
        public bool[] RelayRegistered { get; }

        private PartyHostFixture(int playerCount)
        {
            Module = new LocalPartyModule(World);
            Sent = Enumerable.Range(0, playerCount).Select(_ => new List<WirePacket>()).ToArray();
            RelayRegistered = new bool[playerCount];
        }

        public static async Task<PartyHostFixture> CreateAsync(bool client110Bridge, int playerCount = 2,int channel=19,bool forestDungeons=false)
        {
            var f = new PartyHostFixture(playerCount);
            try
            {
                var fullStats = new LocalCharacterStats(
                    StatKeys.ToImmutableDictionary(key => key, key => key is "hp_max" or "mp_max" ? 100L : 1L));
                for (int i = 0; i < playerCount; i++)
                {
                    var player = await LocalPartyDungeonCoordinatorTests.Player.Create(
                        i + 1, f.Store, channel: channel,
                        decorate: inner => new PartySessionExecutor(f.Store,forestDungeons
                            ?new LocalDungeonExecutor(f.Store,new ForestTown(),new ForestCatalog(),inner,new ForestSoloAssets(f.Store)):inner));
                    await player.Change(c => c with { Stats = fullStats, Town = 38, Area = 0, X = 450, Y = 220 }, f.Store);
                    f.Players.Add(player);
                    if(channel==87)
                    {
                        await player.Change(c=>c with {Level=110,Stats=new(c.Stats.Values.SetItem("fame",60000))},f.Store);
                        var account=player.Account with {Phase=LocalEntryPhase.Selected};
                        await player.Publish(account,new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(183,1,500,330,0))
                            {SpecialChannelId=87,SelectionGeneration=1});
                        f.Store.Accounts[account.Account]=new(account,f.Store.Accounts[account.Account].Assets);
                    }
                }

                for (int i = 0; i < playerCount; i++)
                {
                    int idx = i;
                    f.Contexts.Add(new RouteContext(
                        f.Players[idx].Session,
                        (raw, _) =>
                        {
                            f.Sent[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                            return ValueTask.CompletedTask;
                        },
                        (outcome, detail) =>
                        {
                            if(forestDungeons)Console.WriteLine("FOREST_SOLO_TRACE "+outcome+" "+detail);
                            return ValueTask.CompletedTask;
                        })
                    {
                        ChannelId = channel,
                        Client110Bridge = client110Bridge,
                        NativeChannelInformation = true,
                        NativePartyNotices = true,
                        NativePeerKey = checked((uint)(1001 + idx)),
                        IsNativePartyTcpRegistered = () => f.RelayRegistered[idx],
                        OnlinePeers = () => f.Contexts,
                        TrySendBatch = (frames, guard) =>
                        {
                            if (!guard()) return false;
                            foreach (var raw in frames)
                                f.Sent[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                            return true;
                        }
                    });
                }

                return f;
            }
            catch
            {
                await f.DisposeAsync();
                throw;
            }
        }

        public ValueTask<RouteResult> SendAsync(int playerIndex, ushort opcode, byte[] body, ushort seq)
            => Module.HandleAsync(ClientPacket(opcode, body, seq), null, Contexts[playerIndex], CancellationToken.None);

        public void ClearFrames()
        {
            foreach (var list in Sent)
                list.Clear();
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var player in Players)
                await player.Session.DisposeAsync();
            await World.DisposeAsync();
        }
    }

    private sealed class SharedDungeonFixture : IAsyncDisposable
    {
        public LocalPartyDungeonCoordinatorTests.Fixture Core { get; }
        public LocalPartyDungeonCoordinator Coordinator { get; }
        public LocalPartyDungeonHost Host { get; }
        public LocalPartyModule Module { get; }
        public List<LocalPartyDungeonCoordinatorTests.Player> Players => Core.Players;
        public LocalPartyIdentity Leader => Core.Leader;
        public List<RouteContext> Contexts { get; } = [];
        public List<WirePacket>[] Sent { get; } = [[], []];

        private SharedDungeonFixture(
            LocalPartyDungeonCoordinatorTests.Fixture core,
            LocalPartyDungeonCoordinator coordinator)
        {
            Core = core;
            Coordinator = coordinator;
            Host = new LocalPartyDungeonHost(core.World, coordinator);
            Module = new LocalPartyModule(core.World, Host);
        }

        public static async Task<SharedDungeonFixture> CreateAsync(bool client110Bridge)
        {
            var core = await LocalPartyDungeonCoordinatorTests.Fixture.Create(2, channel: 19);
            var fullStats = new LocalCharacterStats(
                StatKeys.ToImmutableDictionary(key => key, key => key is "hp_max" or "mp_max" ? 100L : 1L));
            foreach (var player in core.Players)
            {
                var weapon = MakeWornWeapon(slot: 12);
                var beforeAssets = core.Store.Accounts[player.Account.Account].Assets;
                var nextAssets = LocalItemRules.WithItems(beforeAssets, [weapon]) with { Revision = beforeAssets.Revision + 1 };
                var nextChar = player.Account.Selected! with { Stats = fullStats };
                var nextAccount = LocalAssetsRules.ProposedGameplayAccount(player.Account, beforeAssets, nextChar, nextAssets);
                LocalAssetsRules.Validate(nextAssets, nextAccount);
                core.Store.Accounts[nextAccount.Account] = new(nextAccount, nextAssets);
                await player.Publish(nextAccount, nextAssets);
            }

            // Enable room blocking & canonical resource hash so combat/move/boss clear run through the real executors.
            var rooms = core.Catalog.Definition.Rooms
                .Select(r => r with { Monsters = r.Monsters.Select(m => m with { BlocksRoom = true }).ToImmutableArray() })
                .ToImmutableArray();
            core.Catalog.Definition = core.Catalog.Definition with { ResourceHash = HashA, Start = rooms[0], Rooms = rooms };

            var quests = new LocalGuildPartyDungeonTests.Quests();
            ICommandExecutor Planner(ILocalAssetsStore assets, ILocalGuildDungeonStore guild)
            {
                ICommandExecutor executor = new LocalDungeonExecutor(
                    core.Store, new LocalPartyDungeonCoordinatorTests.Towns(), core.Catalog,
                    new FoundationExecutor(), assets, quests, clientDelegatedCombat: true);
                executor = new LocalDungeonCombatExecutor(
                    assets, quests,
                    new LocalGuildPartyDungeonTests.Progression(),
                    new LocalGuildPartyDungeonTests.Experience(),
                    executor, enabled: true,
                    new LocalGuildPartyDungeonTests.Drops(),
                    enableServerQuestDropRolls: false, nativeDropOnly: true);
                executor = new LocalDungeonPickupExecutor(assets, executor);
                executor = new LocalRevivalExecutor(assets, executor);
                return new LocalDungeonSettlementExecutor(core.Store, assets, executor);
            }

            var coordinator = new LocalPartyDungeonCoordinator(
                core.World, core.Store, core.Store, core.Store,
                new LocalPartyDungeonCoordinatorTests.Towns(), core.Catalog, quests,
                peerReady: _ => true,
                guildEventPlannerFactory: Planner);

            var f = new SharedDungeonFixture(core, coordinator);
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    int idx = i;
                    f.Contexts.Add(new RouteContext(
                        core.Players[idx].Session,
                        (raw, _) =>
                        {
                            f.Sent[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                            return ValueTask.CompletedTask;
                        },
                        (_, _) => ValueTask.CompletedTask)
                    {
                        ChannelId = 19,
                        Client110Bridge = client110Bridge,
                        NativeChannelInformation = true,
                        NativePartyNotices = true,
                        NativePeerKey = checked((uint)(2001 + idx)),
                        OnlinePeers = () => f.Contexts,
                        TrySendBatch = (frames, guard) =>
                        {
                            if (!guard()) return false;
                            foreach (var raw in frames)
                                f.Sent[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                            return true;
                        }
                    });
                }
                return f;
            }
            catch
            {
                await f.DisposeAsync();
                throw;
            }
        }

        public ValueTask<RouteResult> SendAsync(int playerIndex, ushort opcode, byte[] body, ushort seq)
            => Module.HandleAsync(ClientPacket(opcode, body, seq), null, Contexts[playerIndex], CancellationToken.None);

        public void ClearFrames()
        {
            foreach (var list in Sent)
                list.Clear();
        }

        public async ValueTask DisposeAsync()
        {
            try { await Host.DisposeAsync(); }
            finally { await Core.DisposeAsync(); }
        }
    }

    // -------------------------------------------------------------------------
    // Case 5: 110CN Party chat (C17/C416 kind=2) & friendly failure notices
    // -------------------------------------------------------------------------

    private static async Task PartyChatCrossAreaAndFriendlyRejectionNotices()
    {
        // Verify friendly Chinese rejection messages for invite/join/kick failures.
        Check.True(LocalPartyModule.PartyFailureMessage(10, "The party is full").Contains("已满", StringComparison.Ordinal));
        Check.True(LocalPartyModule.PartyFailureMessage(10, "Players already belong to parties").Contains("已在队伍中", StringComparison.Ordinal));
        Check.True(LocalPartyModule.PartyFailureMessage(11, "The target or party endpoints are unavailable").Contains("网络探测", StringComparison.Ordinal));

        await using var f = await PartyHostFixture.CreateAsync(client110Bridge: true);
        // Register C2 and form a 2-player party through the real LocalPartyModule path.
        for (int i = 0; i < 2; i++)
            Check.Equal("LocalPartyPeerRegistered", (await f.SendAsync(i, 2, BuildUdpRegister(port: (ushort)(7201 + i)), seq: (ushort)(1 + i))).Outcome);
        byte[] c10Invite = new PacketWriter(13).U16(f.Players[1].Identity.Character).U8(0).U32(0x11223344u).U16(0).U32(0).Bytes();
        Check.Equal("LocalPartyInvited", (await f.SendAsync(0, 10, c10Invite, seq: 3)).Outcome);
        byte[] c11Accept = new PacketWriter(7).U16(f.Players[0].Identity.Character).U8(0).U32(0).Bytes();
        Check.Equal("LocalPartyJoined", (await f.SendAsync(1, 11, c11Accept, seq: 4)).Outcome);

        // Move teammate (Player 1) into Seria private room (38/1) while leader stays in town (40/0).
        await f.Players[0].Change(c => c with { Town = 40, Area = 0 }, f.Store);
        await f.Players[1].Change(c => c with { Town = 38, Area = 1 }, f.Store);

        // Create a 3rd online stranger in the exact same town/area (40/0) as the leader.
        var fullStats = new LocalCharacterStats(StatKeys.ToImmutableDictionary(k => k, k => k is "hp_max" or "mp_max" ? 100L : 1L));
        var stranger = await LocalPartyDungeonCoordinatorTests.Player.Create(
            3, f.Store, channel: 19,
            decorate: inner => new PartySessionExecutor(f.Store, inner));
        await stranger.Change(c => c with { Stats = fullStats, Town = 40, Area = 0 }, f.Store);
        var strangerSent = new List<WirePacket>();
        try
        {
            var strangerCtx = new RouteContext(
                stranger.Session,
                (raw, _) =>
                {
                    strangerSent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 19,
                Client110Bridge = true,
                NativeChannelInformation = true,
                NativePartyNotices = true,
                NativePeerKey = 3099u,
                TrySendBatch = (frames, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in frames)
                        strangerSent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
            var allPeers = new List<RouteContext> { f.Contexts[0], f.Contexts[1], strangerCtx };
            var leaderChatCtx = f.Contexts[0] with
            {
                OnlinePeers = () => allPeers,
                FindOnlinePeer = id => allPeers.FirstOrDefault(c => c.Session.Id == id)
            };

            f.ClearFrames();
            var chatRoutes = new RouteRegistry(Client110SocialModule.CommandRoutes(gmBridge: null, parties: f.World));
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            byte[] chatBody = new PacketWriter()
                .U8(2).U16(0).U32(0)
                .Block(System.Text.Encoding.GetEncoding(54936).GetBytes("集合进图"))
                .Bytes();
            var chatKey = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110SocialPackets.ChatOpcode);
            Check.True(chatRoutes.TryGet(chatKey, out var chatHandler));
            await chatHandler!.HandleAsync(ClientPacket(Client110SocialPackets.ChatOpcode, chatBody, 10), leaderChatCtx, CancellationToken.None);

            // Leader gets N12, teammate in Seria private room gets N12, stranger in same town (40/0) gets NOTHING.
            Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == Client110SocialPackets.ChatNoticeOpcode && p.Body[0] == 2));
            Check.True(f.Sent[1].Any(p => p.Class == 0 && p.Opcode == Client110SocialPackets.ChatNoticeOpcode && p.Body[0] == 2),
                "Teammate in Seria room must receive 110CN party chat");
            Check.Equal(0, strangerSent.Count);

            // Rejected C10 invite (inviting self) sends user-friendly N488 notice under 110CN.
            f.ClearFrames();
            byte[] selfInvite = new PacketWriter(13).U16(f.Players[0].Identity.Character).U8(0).U32(0).U16(0).U32(0).Bytes();
            await f.SendAsync(0, 10, selfInvite, seq: 11);
            Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 488), "110CN rejected C10 must deliver user-friendly N488 notice");
        }
        finally
        {
            await stranger.Session.DisposeAsync();
        }
    }

    private enum SearchChange { Reselected, Login, Unselected, Moved }

    private static async Task DelayedSearch(SearchChange change)
    {
        await using var f = await PartyHostFixture.CreateAsync(true);
        var viewer = f.Players[1];
        var leader = f.Players[0].Identity;
        var party = (await f.World.SetAsync(leader, LocalPartyPreferences.Default)).Roster!;
        var request = BuildSearch110(viewer.Identity.Character, channel: 19, group: 1);
        var account = viewer.Account;
        var channel = viewer.Session.Snapshot.Get<LocalChannelState>()!;
        if (change == SearchChange.Unselected)
            await viewer.Publish(account with { Phase = LocalEntryPhase.CharacterList, Selected = null });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task update;
        Task<RouteResult> pending;
        // The change is ahead of authorization on the same player queue, but not yet visible at receipt.
        await using (var held = await viewer.Session.ReserveAsync(deadline.Token))
        {
            if (change == SearchChange.Login)
            {
                var next = account with { Epoch = account.Epoch + 1 };
                var assets = f.Store.Accounts[next.Account].Assets with { Epoch = next.Epoch };
                f.Store.Accounts[next.Account] = new(next, assets);
                update = viewer.Publish(next, assets);
            }
            else if (change == SearchChange.Moved)
                update = viewer.Change(c => c with { X = 451, Revision = c.Revision + 1 }, f.Store);
            else
                update = viewer.Publish(account, channel with { SelectionGeneration = channel.SelectionGeneration + 1 });
            pending = f.Module.HandleAsync(ClientPacket(1396, request, 401), null, f.Contexts[1], deadline.Token).AsTask();
            Check.False(pending.IsCompleted);
        }
        await update.WaitAsync(deadline.Token);
        var result = await pending.WaitAsync(deadline.Token);
        if (change != SearchChange.Moved)
        {
            Check.Equal("LocalPartySearchRejected", result.Outcome);
            var rejected = f.Sent[1].Single();
            Check.True(rejected is { Class: 1, Opcode: 1396, Sequence: 401 });
            Check.Bytes([0, 0, 0, 0], rejected.Body);
            f.ClearFrames();
            result = await f.SendAsync(1, 1396, request, 402);
        }
        Check.Equal("LocalPartySearchQueued", result.Outcome);
        var frames = f.Sent[1];
        Check.Equal(3, frames.Count);
        Check.True(frames[0] is { Class: 1, Opcode: 1396 });
        Check.Equal((ushort)(change == SearchChange.Moved ? 401 : 402), frames[0].Sequence);
        Check.Bytes([1], frames[0].Body);
        Check.True(frames[1] is { Class: 0, Opcode: 2 } && frames[1].Body[0] == 0);
        Check.True(frames[2] is { Class: 0, Opcode: 9 });
        Check.Bytes([1, 0, 1, 0], frames[2].Body[..4]);
        Check.Equal(party.Id, BinaryPrimitives.ReadUInt16LittleEndian(frames[2].Body.AsSpan(4)));
        Check.True(f.World.For(viewer.Identity) is null && ReferenceEquals(party, f.World.For(leader)));
    }

    private enum MenuChange { ViewerReselected, TargetReselected, Created, Left, Renamed }

    private static async Task DelayedMenu(MenuChange change)
    {
        await using var f = await PartyHostFixture.CreateAsync(true);
        var viewer = f.Players[0];
        var target = f.Players[1];
        if (change is MenuChange.Left or MenuChange.Renamed)
            Check.True((await f.World.SetAsync(target.Identity, LocalPartyPreferences.Default)).Accepted);
        var body = new PacketWriter(13).U16(target.Identity.Character).U8(15).U32(0).U16(1).U32(0).Bytes();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task<RouteResult> pending;
        Task selection = Task.CompletedTask;
        await using (var held = await viewer.Session.ReserveAsync(deadline.Token))
        {
            // A selection command ahead of authorization has not published yet when the click arrives.
            if (change == MenuChange.ViewerReselected)
                selection = viewer.Publish(new LocalChannelState(LocalChannelKind.Town) { SelectionGeneration = 2 });
            pending = f.Module.HandleAsync(ClientPacket(10, body, 301), null, f.Contexts[0], deadline.Token).AsTask();
            Check.False(pending.IsCompleted);
            if (change == MenuChange.TargetReselected)
                await target.Publish(new LocalChannelState(LocalChannelKind.Town) { SelectionGeneration = 2 });
            else if (change == MenuChange.Left)
                Check.True((await f.World.LeaveAsync(target.Identity, deadline.Token)).Accepted);
            else if (change is MenuChange.Created or MenuChange.Renamed)
                Check.True((await f.World.SetAsync(target.Identity, LocalPartyPreferences.Default with { TitleBytes = [65] }, deadline.Token)).Accepted);
        }
        await selection.WaitAsync(deadline.Token);
        var result = await pending.WaitAsync(deadline.Token);
        if (change != MenuChange.Renamed)
        {
            Check.Equal("LocalNearbyMenuRejected", result.Outcome);
            var failure = f.Sent[0].Single();
            Check.True(failure is { Class: 1, Opcode: 10, Sequence: 301 });
            Check.Bytes([0, 0, 0, 15], failure.Body);
            f.ClearFrames();
            result = await f.SendAsync(0, 10, body, 302);
        }
        Check.Equal("LocalNearbyMenuQueued", result.Outcome);
        Check.Equal(0, f.Sent[1].Count);
        Check.Equal(2, f.Sent[0].Count);
        Check.True(f.Sent[0][0] is { Class: 1, Opcode: 10 });
        Check.Bytes([1], f.Sent[0][0].Body);
        var menu = f.Sent[0][1];
        Check.True(menu is { Class: 0, Opcode: 7 });
        ushort id = f.World.For(target.Identity)?.Id ?? ushort.MaxValue;
        Check.Bytes([2, 0, 15, 0, 0, 0, 0, (byte)id, (byte)(id >> 8), 1, 0], menu.Body);
    }

    private static async Task TownClickMenu11BInspectMode0Mode3AndBakalRoutingSplit()
    {
        await using var f = await PartyHostFixture.CreateAsync(client110Bridge: true);

        // 先注册 C2 UDP 端点（模拟真实城镇在线双方）
        for (int i = 0; i < 2; i++)
            Check.Equal("LocalPartyPeerRegistered", (await f.SendAsync(i, 2, BuildUdpRegister(port: (ushort)(7301 + i)), seq: (ushort)(100 + i))).Outcome);
        f.ClearFrames();

        // 1. 普通城镇同屏 (40, 0)：P0 点击 P1 发送 C10(kind=15, 非0 Raw7=1) -> 必须返回 11B N7(kind=15, partyId=0xFFFF, viewerUid=P0.Uid)
        ushort uid0 = f.Players[0].Identity.Character;
        ushort uid1 = f.Players[1].Identity.Character;
        byte[] c10MenuNonZeroRaw7 = new PacketWriter(13).U16(uid1).U8(LocalPartyPeerPackets.NearbyMenuKind).U32(0).U16(1).U32(0).Bytes();
        var menuRes = await f.SendAsync(0, 10, c10MenuNonZeroRaw7, seq: 1);
        Check.Equal("LocalNearbyMenuQueued", menuRes.Outcome);
        var n7Menu = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 7);
        Check.Equal(Client110PartyPackets.NearbyMenuBytes110, n7Menu.Body.Length);
        Check.Equal(uid1, BinaryPrimitives.ReadUInt16LittleEndian(n7Menu.Body.AsSpan(0, 2)));
        Check.Equal(LocalPartyPeerPackets.NearbyMenuKind, n7Menu.Body[2]);
        Check.Equal(ushort.MaxValue, BinaryPrimitives.ReadUInt16LittleEndian(n7Menu.Body.AsSpan(7, 2)));
        Check.Equal(uid0, BinaryPrimitives.ReadUInt16LittleEndian(n7Menu.Body.AsSpan(9, 2)));

        // P1 建队后，P0 再点 P1 -> 11B N7 中 partyId 必须等于 P1 真实队伍 ID，然后 P0 发起 C10(kind=0) 申请入队，P1 同意入队
        await f.SendAsync(1, 12, BuildCreate110Standard("OpenTeam"u8.ToArray(), options: 0), seq: 2);
        ushort party1Id = f.World.For(f.Players[1].Identity)!.Id;
        f.ClearFrames();
        await f.SendAsync(0, 10, c10MenuNonZeroRaw7, seq: 3);
        var n7MenuInParty = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 7);
        Check.Equal(Client110PartyPackets.NearbyMenuBytes110, n7MenuInParty.Body.Length);
        Check.Equal(party1Id, BinaryPrimitives.ReadUInt16LittleEndian(n7MenuInParty.Body.AsSpan(7, 2)));
        Check.Equal(uid0, BinaryPrimitives.ReadUInt16LittleEndian(n7MenuInParty.Body.AsSpan(9, 2)));

        // 2. 点击角色菜单“查看信息” C8(Mode 3) -> 110CN 必须先发目标 N2 Mode 0 再发完整 N2 Mode 3
        f.ClearFrames();
        var inspectRes = await LocalCharacterInfoModule.HandleAsync(f.Contexts[0], uid1, CancellationToken.None);
        Check.Equal("LocalCharacterInfoProjected", inspectRes.Outcome);
        var n2Frames = f.Sent[0].Where(p => p.Class == 0 && p.Opcode == 2).ToArray();
        Check.Equal(2, n2Frames.Length);
        Check.Equal((byte)0, n2Frames[0].Body[0]);
        Check.Equal((byte)3, n2Frames[1].Body[0]);
        Check.True(Client110SocialPackets.TryValidateMode3Prefix(n2Frames[1].Body), "N2 Mode 3 must carry valid 67B 110CN header");

        // 3. 无队 P0 申请加入有队队长 P1 (15B 110CN C10 kind=0) -> P1 收到 19B N7 -> P1 同意 -> 组成 2 人队
        f.ClearFrames();
        byte[] applyToParty15B = new PacketWriter(15).U16(uid1).U8(0).U32(0x11223344u).U32(50000u).U32(0).Bytes();
        var applyRes = await f.SendAsync(0, 10, applyToParty15B, seq: 4);
        Check.Equal("LocalPartyInvited", applyRes.Outcome);
        var leaderN7 = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 7);
        Check.Equal(Client110PartyPackets.OrdinaryInviteBytes, leaderN7.Body.Length);
        Check.Equal(uid0, BinaryPrimitives.ReadUInt16LittleEndian(leaderN7.Body));

        f.ClearFrames();
        var acceptRes = await f.SendAsync(1, 11, new PacketWriter(7).U16(uid0).U8(0).U32(0).Bytes(), seq: 5);
        Check.Equal("LocalPartyJoined", acceptRes.Outcome);
        Check.Equal(2, f.World.For(f.Players[0].Identity)!.Members.Length);

        // 4. 校验普通城镇可见性 N24 置位 AreaState Bit0 (State | 1)
        f.ClearFrames();
        var visibilityHandler = Client110SocialModule.WrapVisibility(new StubOkHandler(), f.World);
        await visibilityHandler.HandleAsync(ClientPacket(LocalEntryPackets.SyncOpcode, [], 6), f.Contexts[0], CancellationToken.None);
        var n24Snap = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == LocalEntryPackets.TownOpcode);
        Check.Equal((byte)1, (byte)(n24Snap.Body[10 + 7] & 1));

        // 5. 校验巴卡尔 ch82 上 LocalPartyModule 分流：C10(kind=10)/C11(kind=0)/C12/C13 必须透传给 inner，仅 C2 与 C10(kind=15) 留在本模块
        var bakalCtx0 = f.Contexts[0] with { ChannelId = 82 };
        var bakalCtx1 = f.Contexts[1] with { ChannelId = 82 };
        var bakalPeers = new List<RouteContext> { bakalCtx0, bakalCtx1 };
        bakalCtx0 = bakalCtx0 with { OnlinePeers = () => bakalPeers };
        bakalCtx1 = bakalCtx1 with { OnlinePeers = () => bakalPeers };
        var innerStub = new StubPassthroughHandler();
        f.ClearFrames();
        Check.Equal("BakalInnerHandled:10", (await f.Module.HandleAsync(ClientPacket(10, new PacketWriter(15).U16(uid1).U8(10).U32(0).U32(0).U32(0).Bytes(), 7), innerStub, bakalCtx0, CancellationToken.None)).Outcome);
        Check.Equal("BakalInnerHandled:11", (await f.Module.HandleAsync(ClientPacket(11, new PacketWriter(7).U16(uid1).U8(0).U32(0).Bytes(), 8), innerStub, bakalCtx0, CancellationToken.None)).Outcome);
        Check.Equal("BakalInnerHandled:12", (await f.Module.HandleAsync(ClientPacket(12, BuildCreate110Standard("BakalAuto"u8.ToArray(), options: 0), 9), innerStub, bakalCtx0, CancellationToken.None)).Outcome);
        Check.Equal("BakalInnerHandled:13", (await f.Module.HandleAsync(ClientPacket(13, [], 10), innerStub, bakalCtx0, CancellationToken.None)).Outcome);
        // C10(kind=15) 仍由 LocalPartyModule 处理并返回 11B N7
        var bakalMenuRes = await f.Module.HandleAsync(ClientPacket(10, c10MenuNonZeroRaw7, 11), innerStub, bakalCtx0, CancellationToken.None);
        Check.Equal("LocalNearbyMenuQueued", bakalMenuRes.Outcome);
        var bakalN7 = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 7);
        Check.Equal(Client110PartyPackets.NearbyMenuBytes110, bakalN7.Body.Length);
        Check.Equal(uid0, BinaryPrimitives.ReadUInt16LittleEndian(bakalN7.Body.AsSpan(9, 2)));
    }

    // -------------------------------------------------------------------------
    // Case 7: 110CN C2115 / N2380 / N2381 party P2P & TCP relay arbitration
    // -------------------------------------------------------------------------

    private static byte[] BuildConnectReport2115(uint kind, ushort slot, uint pathBit)
    {
        byte[] body = new byte[Client110PartyPackets.ConnectReportBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13, 4), kind);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(17, 2), slot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(19, 4), pathBit);
        return body;
    }

    private static async Task PartyConnectArbitrationDirectFastRelayFallbackAndMixedParty()
    {
        // 1. Wire-level codec verification: 23B C2115 pads to 24B + 13B header = exact 37B wire frame observed live.
        byte[] material = Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
            .Select(i => (byte)((i * 19 + 3) & 0xFF))
            .ToArray();
        using var crypto = new Client110PacketCrypto(material);
        byte[] logical2115 = BuildConnectReport2115(Client110PartyPackets.ConnectKindReportPath, slot: 1, pathBit: Client110PartyPackets.ConnectPathPublicBit);
        byte[] wire2115 = Client110PacketCodec.EncodeGameC2S(1, Client110PartyPackets.ConnectReportOpcode, 42, logical2115, crypto);
        Check.Equal(37, wire2115.Length);
        var decoded2115 = Client110PacketCodec.DecodeGameC2S(wire2115, crypto);
        Check.Bytes(logical2115, decoded2115.Body);
        var parsedReport = Client110PartyPackets.ReadConnectReport110(decoded2115.Body);
        Check.Equal(Client110PartyPackets.ConnectKindReportPath, parsedReport.Kind);
        Check.Equal((ushort)1, parsedReport.Slot);
        Check.Equal(Client110PartyPackets.ConnectPathPublicBit, parsedReport.PathBit);

        byte[] n2380 = Client110PartyPackets.ConnectDirectReadyNotice110(2, 0x03);
        Check.Equal(6, n2380.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n2380));
        Check.Equal((byte)0x03, n2380[2]);
        Check.Bytes(new byte[] { 0, 0, 0 }, n2380.AsSpan(3, 3).ToArray());

        var sampleDecisions = new Client110PartyConnectSlotDecision[8];
        sampleDecisions[1] = new Client110PartyConnectSlotDecision(2, 1);
        sampleDecisions[2] = new Client110PartyConnectSlotDecision(0, 0);
        byte[] n2381 = Client110PartyPackets.ConnectFinishNotice110(0x07, sampleDecisions);
        Check.Equal(17, n2381.Length);
        Check.Equal((byte)0x07, n2381[0]);
        Check.Equal((byte)2, n2381[1 + 1 * 2]);
        Check.Equal((byte)1, n2381[2 + 1 * 2]);
        Check.Equal((byte)0, n2381[1 + 2 * 2]);
        Check.Equal((byte)0, n2381[2 + 2 * 2]);

        // 2. Bidirectional direct fast path settles immediately (does NOT wait for 5s fallback timer).
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 2))
        {
            await FormPartyAsync(f);
            var arbitration = new Client110PartyConnectArbitrationModule(f.World, settleDelay: TimeSpan.FromSeconds(5));
            f.ClearFrames();

            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 0, 4), 1), f.Contexts[0], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 1, 4), 2), f.Contexts[1], CancellationToken.None);
            // One-way probe alone must not emit N2380 or settle.
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 1, 2), 3), f.Contexts[0], CancellationToken.None);
            Check.Equal(0, f.Sent[0].Count);
            Check.Equal(0, f.Sent[1].Count);

            // Second direction completes mutual PUBLIC direct -> immediate N2380 + N2381(directMask=2, finished=1).
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 0, 2), 4), f.Contexts[1], CancellationToken.None);
            sw.Stop();
            Check.True(sw.ElapsedMilliseconds < 1000, $"All-direct party should settle immediately, took {sw.ElapsedMilliseconds}ms");

            var p0N2380 = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 2380).Body;
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(p0N2380));
            Check.Equal((byte)2, p0N2380[2]);
            var p1N2380 = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 2380).Body;
            Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(p1N2380));
            Check.Equal((byte)2, p1N2380[2]);

            var p0N2381 = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 2381).Body;
            Check.Equal((byte)2, p0N2381[1 + 1 * 2]);
            Check.Equal((byte)1, p0N2381[2 + 1 * 2]);
            var p1N2381 = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 2381).Body;
            Check.Equal((byte)2, p1N2381[1 + 0 * 2]);
            Check.Equal((byte)1, p1N2381[2 + 0 * 2]);
        }

        // 3. Cross-ISP one-way/blocked direct -> 80ms timeout falls back to :11003 TCP relay + late relay compensation.
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 2))
        {
            await FormPartyAsync(f);
            var arbitration = new Client110PartyConnectArbitrationModule(f.World, settleDelay: TimeSpan.FromMilliseconds(80));
            f.RelayRegistered[0] = true;
            f.RelayRegistered[1] = false; // Simulate slot 1 connecting to :11003 late
            f.ClearFrames();

            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 0, 4), 1), f.Contexts[0], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 1, 4), 2), f.Contexts[1], CancellationToken.None);
            // Slot 0 reports one-way direct from slot 1, but slot 1 never receives from slot 0.
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 1, 2), 3), f.Contexts[0], CancellationToken.None);

            // Initial settlement: slot 0 (on :11003) settles with relayMask=0b01; slot 1 (relayBit==0 & no mutual direct)
            // is skipped to prevent DNF.exe 0x145216f80 State=3 deadlock, keeping LateRelayCompensation alive!
            await WaitForAsync(() => f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 2381));
            Check.True(!f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 2380), "One-way direct must not emit N2380");
            Check.True(!f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 2381), "Missing-relay slot 1 must not receive self-bit=0 N2381");

            var first0 = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 2381).Body;
            Check.Equal((byte)0x01, first0[0]);
            Check.Equal((byte)0, first0[1 + 1 * 2]);
            Check.Equal((byte)0, first0[2 + 1 * 2]);

            // Now slot 1 finishes connecting to :11003 and reports pathBit=4 -> idempotent N2381 re-broadcast with relayMask=0b11!
            f.ClearFrames();
            f.RelayRegistered[1] = true;
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 1, 4), 4), f.Contexts[1], CancellationToken.None);

            foreach (int i in new[] { 0, 1 })
            {
                var updated = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 2381).Body;
                Check.Equal((byte)0x03, updated[0]);
                int peerSlot = i == 0 ? 1 : 0;
                Check.Equal((byte)0, updated[1 + peerSlot * 2]);
                Check.Equal((byte)0, updated[2 + peerSlot * 2]);
            }

            // If slot 1 later disconnects from :11003, live registration check must clear bit 1 instead of lying with sticky ReportedRelayMask.
            f.ClearFrames();
            f.RelayRegistered[1] = false;
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 0, 4), 5), f.Contexts[0], CancellationToken.None);
            var afterDrop = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 2381).Body;
            Check.Equal((byte)0x01, afterDrop[0]);
        }

        // 4. 3-player mixed party: 0<->1 confirm LOCAL direct, while 2 falls back to :11003 relay.
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 3))
        {
            await FormPartyAsync(f);
            var arbitration = new Client110PartyConnectArbitrationModule(f.World, settleDelay: TimeSpan.FromMilliseconds(80));
            f.RelayRegistered[0] = true;
            f.RelayRegistered[1] = true;
            f.RelayRegistered[2] = true;
            f.ClearFrames();

            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 0, 4), 1), f.Contexts[0], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 1, 4), 2), f.Contexts[1], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 2, 4), 3), f.Contexts[2], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 1, 1), 4), f.Contexts[0], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 0, 1), 5), f.Contexts[1], CancellationToken.None);

            await WaitForAsync(() => f.Sent.All(list => list.Any(p => p.Class == 0 && p.Opcode == 2381)));

            var s0 = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 2381).Body;
            Check.Equal((byte)0x07, s0[0]);
            Check.Equal((byte)1, s0[1 + 1 * 2]); Check.Equal((byte)1, s0[2 + 1 * 2]); // 0<->1 LOCAL direct
            Check.Equal((byte)0, s0[1 + 2 * 2]); Check.Equal((byte)0, s0[2 + 2 * 2]); // 0<->2 TCP relay

            var s1 = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 2381).Body;
            Check.Equal((byte)0x07, s1[0]);
            Check.Equal((byte)1, s1[1 + 0 * 2]); Check.Equal((byte)1, s1[2 + 0 * 2]); // 1<->0 LOCAL direct
            Check.Equal((byte)0, s1[1 + 2 * 2]); Check.Equal((byte)0, s1[2 + 2 * 2]); // 1<->2 TCP relay

            var s2 = f.Sent[2].Single(p => p.Class == 0 && p.Opcode == 2381).Body;
            Check.Equal((byte)0x07, s2[0]);
            Check.Equal((byte)0, s2[1 + 0 * 2]); Check.Equal((byte)0, s2[2 + 0 * 2]); // 2<->0 TCP relay
            Check.Equal((byte)0, s2[1 + 1 * 2]); Check.Equal((byte)0, s2[2 + 1 * 2]); // 2<->1 TCP relay
        }

        // 5. 3-player party where 1 member is slow to start C2115 / :11003:
        //    must NOT prematurely broadcast partial relayMask (0x05) at 1x settleDelay and sentence slot 1 to State=3.
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 3))
        {
            await FormPartyAsync(f);
            var arbitration = new Client110PartyConnectArbitrationModule(f.World, settleDelay: TimeSpan.FromMilliseconds(80));
            f.RelayRegistered[0] = true;
            f.RelayRegistered[1] = false; // Slow member has neither connected :11003 nor sent C2115 yet
            f.RelayRegistered[2] = true;
            f.ClearFrames();

            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 0, 4), 1), f.Contexts[0], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 2, 4), 2), f.Contexts[2], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 2, 2), 3), f.Contexts[0], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 0, 2), 4), f.Contexts[2], CancellationToken.None);

            // Past 1x settleDelay (120ms > 80ms), server must still be in grace window instead of emitting partial N2381!
            await Task.Delay(120);
            Check.True(f.Sent.All(list => !list.Any(p => p.Class == 0 && p.Opcode == 2381)),
                "Must wait in grace window rather than broadcasting partial relayMask=0x05 while slot 1 has not started");

            // Slow member slot 1 arrives during grace window and reports :11003 ready -> settles with full relayMask=0x07!
            f.RelayRegistered[1] = true;
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 1, 4), 5), f.Contexts[1], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 1, 4), 6), f.Contexts[1], CancellationToken.None);

            await WaitForAsync(() => f.Sent.All(list => list.Any(p => p.Class == 0 && p.Opcode == 2381)));
            foreach (int i in new[] { 0, 1, 2 })
            {
                var body = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 2381).Body;
                Check.Equal((byte)0x07, body[0]);
            }
        }

        // 6. 3-player party where 1 member never starts before max grace timeout:
        //    must NOT send self-bit=0 N2381 to the unstarted member (avoiding DNF.exe 0x145217075 State=3 deadlock),
        //    and late arrival still compensates cleanly to full relayMask=0x07.
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 3))
        {
            await FormPartyAsync(f);
            var arbitration = new Client110PartyConnectArbitrationModule(f.World, settleDelay: TimeSpan.FromMilliseconds(50));
            f.RelayRegistered[0] = true;
            f.RelayRegistered[1] = false;
            f.RelayRegistered[2] = true;
            f.ClearFrames();

            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 0, 4), 1), f.Contexts[0], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 2, 4), 2), f.Contexts[2], CancellationToken.None);

            // Wait for max grace timeout (4 * 50ms = 200ms): slot 0 & slot 2 settle, unstarted slot 1 is NOT deadlocked.
            await WaitForAsync(() => f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 2381) && f.Sent[2].Any(p => p.Class == 0 && p.Opcode == 2381));
            Check.True(!f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 2381),
                "Unstarted missing-relay member must not receive self-bit=0 N2381 that locks it into State=3");

            // Later slot 1 connects :11003 and sends C2115 -> all 3 members receive compensated N2381 with relayMask=0x07!
            f.ClearFrames();
            f.RelayRegistered[1] = true;
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 1, 4), 3), f.Contexts[1], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 1, 4), 4), f.Contexts[1], CancellationToken.None);

            foreach (int i in new[] { 0, 1, 2 })
            {
                var updated = f.Sent[i].Last(p => p.Class == 0 && p.Opcode == 2381).Body;
                Check.Equal((byte)0x07, updated[0]);
            }
        }

        // 7. Endpoint version change via C2 creates a fresh arbitration generation (re-arbitrates cleanly instead of
        //    replaying stale direct edges) and records direct failure into failure memory on timeout fallback.
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 2))
        {
            await FormPartyAsync(f);
            var arbitration = new Client110PartyConnectArbitrationModule(f.World, settleDelay: TimeSpan.FromMilliseconds(80));
            f.RelayRegistered[0] = true;
            f.RelayRegistered[1] = true;
            f.ClearFrames();

            // Round 1: direct mutual settles via AllDirectFastPath.
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 0, 4), 1), f.Contexts[0], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 1, 4), 2), f.Contexts[1], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 1, 2), 3), f.Contexts[0], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 0, 2), 4), f.Contexts[1], CancellationToken.None);
            Check.Equal((byte)1, f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 2381).Body[2 + 1 * 2]);

            // Player 0 re-registers a new UDP port via C2 -> PeerVersion increments -> new GroupKey must NOT lock to old direct edge.
            Check.Equal("LocalPartyPeerRegistered", (await f.SendAsync(0, 2, BuildUdpRegister(port: 19991), seq: 50)).Outcome);
            f.ClearFrames();

            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 0, 4), 5), f.Contexts[0], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 1, 4), 6), f.Contexts[1], CancellationToken.None);
            // Neither side reports direct now -> must settle via TimeoutFallback with finished=0 (relay), NOT stale finished=1!
            await WaitForAsync(() => f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 2381));
            var reArb = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 2381).Body;
            Check.Equal((byte)0x03, reArb[0]);
            Check.Equal((byte)0, reArb[2 + 1 * 2]);
        }

        // 8. Member already registered on :11003 TCP relay but NOT yet started C2115 (e.g. still loading camp after retreat):
        //    must stay in grace window instead of settling via TimeoutFallback with DirectPairs=0 and locking the party onto TCP relay.
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 2))
        {
            await FormPartyAsync(f);
            var arbitration = new Client110PartyConnectArbitrationModule(f.World, settleDelay: TimeSpan.FromMilliseconds(80));
            f.RelayRegistered[0] = true;
            f.RelayRegistered[1] = true; // Both connected to :11003, but slot 1 has not sent C2115 yet
            f.ClearFrames();

            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 0, 4), 1), f.Contexts[0], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 0, 4), 2), f.Contexts[0], CancellationToken.None);

            await Task.Delay(120);
            Check.True(f.Sent.All(list => !list.Any(p => p.Class == 0 && p.Opcode == 2381)),
                "Must wait in grace window while online slot 1 has not started C2115 even if :11003 is already registered");

            // Slot 1 finishes loading, starts C2115, and both sides confirm UDP pathBit=2 -> settles via AllDirectFastPath!
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 1, 4), 3), f.Contexts[1], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 1, 2), 4), f.Contexts[0], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 0, 2), 5), f.Contexts[1], CancellationToken.None);

            await WaitForAsync(() => f.Sent.All(list => list.Any(p => p.Class == 0 && p.Opcode == 2381)));
            Check.Equal((byte)1, f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 2381).Body[2 + 1 * 2]);
            Check.Equal((byte)1, f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 2381).Body[2 + 0 * 2]);
        }

        // 9. Post-settle C2115 Start or ReportPath(path=4) before live :11003 registration must NOT emit self-bit=0 N2381
        //    (avoiding DNF.exe 0x145216f80 State=3 deadlock), and once :11003 registers, compensation completes to 0x03.
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 2))
        {
            await FormPartyAsync(f);
            var arbitration = new Client110PartyConnectArbitrationModule(f.World, settleDelay: TimeSpan.FromMilliseconds(50));
            f.RelayRegistered[0] = true;
            f.RelayRegistered[1] = false;
            f.ClearFrames();

            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 0, 4), 1), f.Contexts[0], CancellationToken.None);
            await WaitForAsync(() => f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 2381));
            Check.Equal((byte)0x01, f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 2381).Body[0]);
            Check.True(!f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 2381));

            f.ClearFrames();
            // Slot 1 has still not registered on :11003: Start and path=4 report must NOT push self-bit=0 N2381 to slot 1.
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(0, 1, 4), 2), f.Contexts[1], CancellationToken.None);
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 1, 4), 3), f.Contexts[1], CancellationToken.None);
            Check.True(!f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 2381),
                "Settled LateStartSync/LateRelayCompensation must skip self-bit=0 N2381 while :11003 is unregistered");

            // Now slot 1 registers on :11003 and sends C2115 -> both slots receive N2381 with relayMask=0x03.
            f.ClearFrames();
            f.RelayRegistered[1] = true;
            await arbitration.HandleConnectReportAsync(ClientPacket(2115, BuildConnectReport2115(1, 1, 4), 4), f.Contexts[1], CancellationToken.None);
            Check.Equal((byte)0x03, f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 2381).Body[0]);
            Check.Equal((byte)0x03, f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 2381).Body[0]);
        }
    }

    private static async Task UnknownForestSceneAndAutoEntry()
    {
        Console.WriteLine("FOREST_NPC_EVENT826="+LocalServerActivities.IsActive(826,true));
        Console.WriteLine("FOREST_CLIENT_EVENT826="+Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds.Contains((ushort)826));
        Check.True(LocalServerActivities.IsActive(826,true));Check.True(!LocalServerActivities.IsActive(826,false));
        Check.True(Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds.Contains((ushort)826));
        byte[] open=Client110FestivalItemsPackets.EventVisibility108(Client110FestivalItemsPackets.AlwaysOpenEndgameEventIds);
        int count=BinaryPrimitives.ReadUInt16LittleEndian(open);
        Check.True(Enumerable.Range(0,count).Any(i=>BinaryPrimitives.ReadUInt16LittleEndian(open.AsSpan(2+i*15))==826));
        await using var f=await PartyHostFixture.CreateAsync(true,6,87);
        for(int i=0;i<6;i++)await f.SendAsync(i,2,BuildUdpRegister((ushort)(8201+i)),(ushort)(i+1));
        var live=Convert.FromHexString("000001000000310600000000050000001000000101020407070707FFFFFFFF");
        f.ClearFrames();Check.Equal("LocalPartyCreated",(await f.SendAsync(0,12,live,10)).Outcome);
        Check.Equal((ushort)2,f.Players[0].Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
        Check.True(f.Sent[0].Any(p=>p.Class==0&&p.Opcode==24));
        Check.True(f.Sent[0].Any(p=>p.Class==0&&p.Opcode==2418&&BinaryPrimitives.ReadInt32LittleEndian(p.Body)==7));
        for(int i=1;i<6;i++)
        {
            await f.SendAsync(0,10,new PacketWriter(13).U16(f.Players[i].Identity.Character).U8(0).U32(0).U32(0).U16(0).Bytes(),(ushort)(20+i));
            Check.Equal("LocalPartyJoined",(await f.SendAsync(i,11,new PacketWriter(7).U16(f.Players[0].Identity.Character).U8(0).U32(0).Bytes(),(ushort)(30+i))).Outcome);
            Check.Equal((ushort)2,f.Players[i].Session.Snapshot.Get<LocalChannelState>()!.Position!.Area);
        }
        Console.WriteLine("FOREST_WAITING_ROOM=183/2 MEMBERS=6");
        var coordinator=new LocalPartyDungeonCoordinator(f.World,f.Store,f.Store,f.Store,new ForestTown(),new ForestCatalog(),peerReady:_=>true);
        await using var host=new LocalPartyDungeonHost(f.World,coordinator);
        var party=new LocalPartyModule(f.World,host);
        var routes=Client110AdvancedDungeonModule.Routes([],parties:f.World,partyDungeons:coordinator,startCountdownMs:40).ToDictionary(r=>r.Key,r=>r.Value);
        f.ClearFrames();var request=ClientPacket(2127,[],60);
        Check.Equal("Client110UnknownForestStarted",(await party.HandleAsync(request,routes[request.Key],f.Contexts[0],CancellationToken.None)).Outcome);
        await WaitForAsync(()=>f.Players.All(p=>p.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading}),5000);
        await WaitForAsync(()=>f.Sent.All(frames=>frames.Any(p=>p.Class==0&&p.Opcode==29)),5000);
        var runs=f.Players.Select(p=>p.Session.Snapshot.Get<LocalDungeonState>()!).ToArray();
        Check.Equal(1,runs.Select(r=>r.RunId).Distinct().Count());
        Check.True(runs.All(r=>r.Definition?.Id==100003392u&&r.SharedPartyGeneration!=Guid.Empty&&r.PartyMemberCount==6));
        var replay=await party.HandleAsync(request,routes[request.Key],f.Contexts[0],CancellationToken.None);
        Check.Equal("Client110UnknownForestStartRejected",replay.Outcome);
        for(int i=0;i<6;i++)
        {
            Check.True(f.Sent[i].Any(p=>p.Class==0&&p.Opcode==2418&&BinaryPrimitives.ReadInt32LittleEndian(p.Body)==2));
            Check.Equal((byte)0xFF,f.Sent[i].Last(p=>p.Class==0&&p.Opcode==29).Body[^1]);
        }
        Console.WriteLine("FOREST_AUTO_ENTRY=100003392 MEMBERS=6 SHARED_RUN=True REPEAT_START=REJECTED");
        await using var solo=await PartyHostFixture.CreateAsync(true,1,87,forestDungeons:true);
        await solo.SendAsync(0,2,BuildUdpRegister(9201),1);
        await solo.SendAsync(0,12,live,2);
        var soloRoutes=Client110AdvancedDungeonModule.Routes([],parties:solo.World,startCountdownMs:40).ToDictionary(r=>r.Key,r=>r.Value);
        await soloRoutes[request.Key].HandleAsync(request,solo.Contexts[0],CancellationToken.None);
        await WaitForAsync(()=>solo.Sent[0].Any(p=>p.Class==0&&p.Opcode==29),5000);
        Check.Equal(100003392u,solo.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.Definition!.Id);
        Console.WriteLine("FOREST_SOLO_AUTO_ENTRY=100003392");
    }

    private sealed class ForestSoloAssets(LocalPartyDungeonCoordinatorTests.MemoryStore store):ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)=>store.ReadAssetsAsync(account,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>new ForestSoloWrite(await store.PreparePartyDungeonAsync([new(expected,before,character,next)],token));
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>PrepareGameplayChangeAsync(expected,before,expected.Selected!,next,token);
        private sealed class ForestSoloWrite(IPreparedLocalPartyDungeonWrite write):IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>write.ProposedMembers[0].Account;
            public LocalAssetsSnapshot ProposedAssets=>write.ProposedMembers[0].Assets;
            public void Commit()=>write.Commit();
            public void Dispose()=>write.Dispose();
        }
    }
    private sealed class ForestTown:ILocalTownRoutes
    {
        public int? DungeonGate(ushort town,ushort area)=>town==183&&area==2?358:null;
        public bool IsRoom(ushort town,ushort area)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==183&&area==2;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
    }
    private sealed class ForestCatalog:ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==358?[100003392u,100003393u]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)
        {
            if(gate!=358||id is not (100003392u or 100003393u))return null;
            var room=new LocalDungeonRoom(0,0,9416,[new LocalDungeonMonster(123,110,3)]);
            return new(id,110,0,0,0,room){Rooms=[room],MaximumPartyMembers=6,DisableClearReward=true,ResourceHash=new('A',64)};
        }
    }

    private static async Task UnknownForestSixSeatLiveCreate()
    {
        // Exact C12 from 2026-12-09 09:27:57Z, ch87: custom title1, capacity6, type16.
        byte[] live=Convert.FromHexString("000001000000310600000000050000001000000101020407070707FFFFFFFF");
        var parsed=Client110PartyPackets.ReadCreate110(live);
        Check.Equal((byte)6,parsed.Capacity);Check.Equal((byte)16,parsed.SemiRaidType);
        await using(var f=await PartyHostFixture.CreateAsync(true,7,87))
        {
            for(int i=0;i<7;i++)
                Check.Equal("LocalPartyPeerRegistered",(await f.SendAsync(i,2,BuildUdpRegister((ushort)(7201+i)),(ushort)(i+1))).Outcome);
            f.ClearFrames();
            var created=await f.SendAsync(0,12,live,10);
            Console.WriteLine("UNKNOWN_FOREST_LIVE_C12="+created.Outcome);
            Check.Equal("LocalPartyCreated",created.Outcome);
            Check.Bytes([1],f.Sent[0].Single(p=>p.Class==1&&p.Opcode==12).Body);
            for(int i=1;i<6;i++)
            {
                f.ClearFrames();
                Check.Equal("LocalPartyInvited",(await f.SendAsync(0,10,new PacketWriter(13).U16(f.Players[i].Identity.Character).U8(0).U32(0).U32(0).U16(0).Bytes(),(ushort)(20+i))).Outcome);
                Check.Equal("LocalPartyJoined",(await f.SendAsync(i,11,new PacketWriter(7).U16(f.Players[0].Identity.Character).U8(0).U32(0).Bytes(),(ushort)(30+i))).Outcome);
                Check.Equal(i+1,f.World.For(f.Players[0].Identity)!.Members.Length);
                foreach(int index in Enumerable.Range(0,i+1))
                {
                    Check.True(f.Sent[index].Any(p=>p.Class==0&&p.Opcode==9),"All members need roster projection");
                    Check.Equal((byte)(i+1),f.Sent[index].Last(p=>p.Class==0&&p.Opcode==11).Body[0]);
                    Check.Equal((byte)(i+1),f.Sent[index].Last(p=>p.Class==0&&p.Opcode==153).Body[0]);
                }
            }
            Check.Equal((byte)6,f.World.For(f.Players[0].Identity)!.Settings.Capacity);
            Check.True(!(await f.World.InviteAsync(f.Players[0].Identity,f.Players[6].Identity,0)).Accepted,"A seventh member must stay blocked");
            Console.WriteLine("UNKNOWN_FOREST_MEMBERS=6 SEVENTH=REJECTED");
            var roster=f.World.For(f.Players[0].Identity)!;
            var room=new LocalDungeonRoom(0,0,1,[]);
            var definition=new LocalDungeonDefinition(100003392u,1,0,0,0,room)
                {MaximumPartyMembers=6,Rooms=[room],ResourceHash=new('A',64),DisableClearReward=true};
            Guid runId=Guid.NewGuid();
            var writes=roster.Members.Select(m=>
            {
                var account=m.Identity.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets=m.Identity.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
                var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,358,[definition.Id])
                {
                    Definition=definition,Room=room,RunId=runId,SharedPartyGeneration=roster.Generation,PartyMemberCount=6,Client110SpecialLobbyEntry=true,
                    PartyCombatMembers=roster.Members.Select(p=>p.Identity.Character).ToImmutableArray(),
                    PartyCombatSlots=roster.Members.Select(p=>p.Slot).ToImmutableArray()
                };
                Check.True(LocalOperationHopeAdmission.IsOrdinaryPartyRun(run));
                return new LocalGuildPartyDungeonMemberCommit(account,assets,account.Selected!,assets,run,run);
            }).ToImmutableArray();
            LocalPartyDungeonEntryRules.Validate(roster,new LocalDungeonEnterCommand(definition.Id,true,0,false),writes);
            LocalOperationHopePartyWrites.Validate(roster,new LocalDungeonLoadedCommand(),writes);
            Check.Throws<InvalidDataException>(()=>LocalPartyDungeonEntryRules.Validate(roster,new LocalDungeonEnterCommand(definition.Id,true,0,false),
                writes.Select(w=>w with {NextRun=w.NextRun with {Definition=definition with {Id=42}}}).ToImmutableArray()));
            Console.WriteLine("UNKNOWN_FOREST_SHARED_BOUNDARIES=PASS OTHER_DUNGEON_SIX=REJECTED");
            // Start remains on the existing advanced handler; every member receives N2418.
            var routes=Client110AdvancedDungeonModule.Routes([],parties:f.World).ToDictionary(r=>r.Key,r=>r.Value);
            f.ClearFrames();
            var result=await routes[new(TransportKind.Game,PacketDirection.ClientToServer,1,2127)]
                .HandleAsync(ClientPacket(2127,[],55),f.Contexts[0],CancellationToken.None);
            Check.Equal("Client110UnknownForestStarted",result.Outcome);
            Check.Bytes([1],f.Sent[0].Single(p=>p.Class==1&&p.Opcode==2127).Body);
            for(int i=0;i<6;i++)Check.True(f.Sent[i].Any(p=>p.Class==0&&p.Opcode==2418));
            Console.WriteLine("UNKNOWN_FOREST_START=ACCEPTED N2418_RECIPIENTS=6");
        }
        foreach(bool bridge in new[]{true,false})
        {
            await using var f=await PartyHostFixture.CreateAsync(bridge,1);
            if(bridge)Check.Equal("LocalPartyRejected",(await f.SendAsync(0,12,live,12)).Outcome);
            Check.True(!(await f.World.SetAsync(f.Players[0].Identity,
                LocalPartyPreferences.Default with {Capacity=6,SemiRaidType=16,AllowClient110OrdinarySemiRaid=bridge})).Accepted);
        }
    }

    private static async Task OrdinaryChannelAdvancedDungeonPartyCreateSearchAndJoinUnderClient110Bridge()
    {
        // Part A: 110CN ordinary town channel (RaidChannel == 0) creates/updates/searches/joins advanced dungeon parties.
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 2))
        {
            foreach (int i in new[] { 0, 1 })
                Check.Equal("LocalPartyPeerRegistered", (await f.SendAsync(i, 2, BuildUdpRegister(port: (ushort)(7201 + i)), seq: (ushort)(1 + i))).Outcome);
            f.ClearFrames();

            // 1) Exact live cloud capture from Meister's Laboratory (Town=140 Area=2, dungeon=400001561, semiRaidType=9).
            byte[] liveMeisterC12 = Convert.FromHexString("000304198AD71700000000090000010102040707070711000000");
            var createMeister = await f.SendAsync(0, 12, liveMeisterC12, seq: 10);
            Check.Equal("LocalPartyCreated", createMeister.Outcome);
            Check.Bytes([1], f.Sent[0].Single(p => p.Class == 1 && p.Opcode == 12).Body);
            Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 9), "Meister C12 must broadcast 110CN N9");
            var roster = f.World.For(f.Players[0].Identity);
            Check.True(roster is not null);
            Check.Equal((byte)9, roster!.Settings.SemiRaidType);
            Check.Equal(400001561u, roster.Settings.Dungeon);
            f.ClearFrames();

            // 2) Live capture from Destroyed Castle of the Dead (dungeon=100002627, semiRaidType=10).
            byte[] liveDcodC12 = Convert.FromHexString("00020443EBF505010000000A0000010102040707070711000000");
            var updateDcod = await f.SendAsync(0, 12, liveDcodC12, seq: 11);
            Check.Equal("LocalPartyUpdated", updateDcod.Outcome);
            Check.Equal((byte)10, f.World.For(f.Players[0].Identity)!.Settings.SemiRaidType);
            f.ClearFrames();

            // 3) Upper client bound semiRaidType=21 (DNF.exe 0x1453bcf19 cmp 0x16) succeeds.
            byte[] maxSemiC12 = new PacketWriter()
                .U8(0).U8(2).U8(4).U32(100003318u).U8(0).U16(0).U8(0).U8(21).U16(0)
                .Raw([1, 1, 2, 4, 7, 7, 7, 7]).U32(17u).Bytes();
            var updateMax = await f.SendAsync(0, 12, maxSemiC12, seq: 12);
            Check.Equal("LocalPartyUpdated", updateMax.Outcome);
            Check.Equal((byte)21, f.World.For(f.Players[0].Identity)!.Settings.SemiRaidType);
            f.ClearFrames();

            // Switch back to Meister (semiRaidType=9) before searching and inviting teammate.
            Check.Equal("LocalPartyUpdated", (await f.SendAsync(0, 12, liveMeisterC12, seq: 13)).Outcome);
            f.ClearFrames();

            // 4) Teammate searches with semiRaidType=0 and semiRaidType=9 in ordinary channel -> both return the Meister party.
            foreach (byte searchSemi in new byte[] { 0, 9 })
            {
                byte[] c1396 = BuildSearch110(f.Players[1].Identity.Character, channel: 19, group: 1, semiRaidType: searchSemi);
                var searchRes = await f.SendAsync(1, LocalPartySearchPackets.Opcode, c1396, seq: (ushort)(20 + searchSemi));
                Check.Equal("LocalPartySearchQueued", searchRes.Outcome);
                var listN9 = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 9).Body;
                Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(listN9.AsSpan(0, 2)));
                f.ClearFrames();
            }

            // 5) Leader invites teammate and teammate accepts -> both join the advanced dungeon party cleanly.
            byte[] c10 = new PacketWriter(13).U16(f.Players[1].Identity.Character).U8(0).U32(0x1234u).U16(0).U32(0).Bytes();
            Check.Equal("LocalPartyInvited", (await f.SendAsync(0, 10, c10, seq: 30)).Outcome);
            f.ClearFrames();
            byte[] c11 = new PacketWriter(7).U16(f.Players[0].Identity.Character).U8(0).U32(0).Bytes();
            var joinRes = await f.SendAsync(1, 11, c11, seq: 31);
            Check.Equal("LocalPartyJoined", joinRes.Outcome);
            Check.Equal(2, f.World.For(f.Players[0].Identity)!.Members.Length);
            Check.Equal((byte)9, f.World.For(f.Players[0].Identity)!.Settings.SemiRaidType);
            f.ClearFrames();

            // 6) Ordinary channel still rejects 100-cap dedicated semi-raid types (5/6/7/8) and out-of-range (>21).
            foreach (byte forbidden in new byte[] { 5, 6, 7, 8 })
            {
                byte[] badC12 = new PacketWriter()
                    .U8(0).U8(0).Block([]).U8(4).U32(0u).U8(5).U16(0).U8(0).U8(forbidden).U16(0)
                    .U8(0).U32(uint.MaxValue).Bytes();
                var rejected = await f.SendAsync(0, 12, badC12, seq: (ushort)(40 + forbidden));
                Check.Equal("LocalPartyRejected", rejected.Outcome);
                f.ClearFrames();
            }
            var outOfRange = await f.World.SetAsync(f.Players[0].Identity,
                LocalPartyPreferences.Default with { SemiRaidType = 22, AllowClient110OrdinarySemiRaid = true });
            Check.True(!outOfRange.Accepted, "semiRaidType=22 exceeds 110CN client bound (<0x16)");
        }

        // Part B: 100-cap zero-regression guard (Client110Bridge == false) still rejects non-zero SemiRaidType in ordinary town.
        await using (var legacy = await PartyHostFixture.CreateAsync(client110Bridge: false, playerCount: 1))
        {
            var directRejected = await legacy.World.SetAsync(legacy.Players[0].Identity,
                LocalPartyPreferences.Default with { SemiRaidType = 9, Dungeon = 400001561u });
            Check.True(!directRejected.Accepted, "100-cap ordinary town must still reject non-zero SemiRaidType");
        }
    }

    private static async Task FormPartyAsync(PartyHostFixture f, int memberCount = 0)
    {
        for (int i = 0; i < f.Players.Count; i++)
            Check.Equal("LocalPartyPeerRegistered", (await f.SendAsync(i, 2, BuildUdpRegister((ushort)(11100 + i)), (ushort)(i + 1))).Outcome);

        Check.Equal("LocalPartyCreated", (await f.SendAsync(0, 12, BuildCreate110Standard("ArbParty"u8.ToArray(), options: 0), 10)).Outcome);
        ushort leaderUid = f.Players[0].Identity.Character;
        int targetMembers = memberCount > 0 ? memberCount : f.Players.Count;
        for (int i = 1; i < targetMembers; i++)
        {
            ushort memberUid = f.Players[i].Identity.Character;
            Check.Equal("LocalPartyInvited", (await f.SendAsync(0, 10, new PacketWriter(13).U16(memberUid).U8(0).U32(0).U32(0).U16(0).Bytes(), (ushort)(20 + i))).Outcome);
            Check.Equal("LocalPartyJoined", (await f.SendAsync(i, 11, new PacketWriter(7).U16(leaderUid).U8(0).U32(0).Bytes(), (ushort)(30 + i))).Outcome);
        }
        Check.Equal(targetMembers, f.World.For(f.Players[0].Identity)!.Members.Length);
    }

    private static async Task WaitForAsync(Func<bool> predicate, int timeoutMs = 2000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!predicate())
        {
            if (sw.ElapsedMilliseconds >= timeoutMs)
                throw new InvalidOperationException($"Timed out after {timeoutMs}ms waiting for arbitration settlement");
            await Task.Delay(15);
        }
    }

    private static byte[] BuildExpandingUserInfo2147(int actionType, int lookupMode, string targetName)
    {
        byte[] body = new byte[Client110PartyPackets.ExpandingPartyUserInfoRequestBytes];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(Client110PartyPackets.ExpandingPartyUserInfoHeaderBytes, 4), actionType);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(Client110PartyPackets.ExpandingPartyUserInfoHeaderBytes + 4, 4), lookupMode);
        body[Client110PartyPackets.ExpandingPartyUserInfoHeaderBytes + 8] = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup;
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        System.Text.Encoding.GetEncoding(54936).GetBytes(targetName).CopyTo(body, Client110PartyPackets.ExpandingPartyUserInfoHeaderBytes + 9);
        return body;
    }

    private static byte[] BuildExpandingJoinOrInvite2148(int lookupMode, string targetName, byte flag = 0)
    {
        byte[] body = new byte[Client110PartyPackets.ExpandingPartyJoinOrInviteRequestBytes];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(Client110PartyPackets.ExpandingPartyUserInfoHeaderBytes, 4), lookupMode);
        body[Client110PartyPackets.ExpandingPartyUserInfoHeaderBytes + 8] = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup;
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        System.Text.Encoding.GetEncoding(54936).GetBytes(targetName).CopyTo(body, Client110PartyPackets.ExpandingPartyUserInfoHeaderBytes + 9);
        body[^1] = flag;
        return body;
    }

    private static async Task PartyN9FatigueArrayAndMembersUpdateAsync()
    {
        // 1. Protocol codec verification for Members110 and MembersUpdate110 with ascending fatigue rows.
        LocalPartyMemberView[] sparseMembers =
        [
            new(3, 102, new(0, 0, 0, 0, 0, 0, 0)),
            new(0, 101, new(0, 0, 0, 0, 0, 0, 0))
        ];
        Client110PartyFatigueRow[] fatigueRows =
        [
            new(0, 12, 156),
            new(3, 40, 188)
        ];
        var detail = new LocalOculusPartySelfView(9999, 701, 1, 19, 0, 101, 0, 0, 1, 0, 0,
            new(0, 0, 0), new(0, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            new(0, 0, 0, 0, 0, 0, 0), new(0, 0, 0, 0, 0, 0, 0, 0, 0));
        byte[] fullSync = Client110PartyPackets.Members110(detail, sparseMembers, 0, fatigues: fatigueRows);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(fullSync.AsSpan(fullSync.Length - 13, 4)));
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(fullSync.AsSpan(fullSync.Length - 9, 2)));
        Check.Equal((ushort)156, BinaryPrimitives.ReadUInt16LittleEndian(fullSync.AsSpan(fullSync.Length - 7, 2)));
        Check.Equal((ushort)40, BinaryPrimitives.ReadUInt16LittleEndian(fullSync.AsSpan(fullSync.Length - 5, 2)));
        Check.Equal((ushort)188, BinaryPrimitives.ReadUInt16LittleEndian(fullSync.AsSpan(fullSync.Length - 3, 2)));
        Check.Equal((byte)0, fullSync[^1]);

        byte[] membersUpdate = Client110PartyPackets.MembersUpdate110(detail, sparseMembers, 0, fatigues: fatigueRows);
        Check.Bytes(fullSync.AsSpan(fullSync.Length - 13, 13).ToArray(), membersUpdate.AsSpan(membersUpdate.Length - 13, 13).ToArray());
        Check.Throws<ProtocolException>(() => Client110PartyPackets.Members110(detail, sparseMembers, 0, fatigues: [fatigueRows[1], fatigueRows[0]]));

        // 2. Host integration: two players with custom remaining/limit fatigue publish exact N9 fatigue rows.
        await using var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 2);
        long today = LocalProgressionRules.DayKey(DateTimeOffset.UtcNow);
        await f.Players[0].Change(c => c with
        {
            Gameplay = c.Gameplay with { Progression = c.Gameplay.Progression with { Fatigue = 120, FatigueLimit = 156, FatigueDay = today } }
        }, f.Store);
        await f.Players[1].Change(c => c with
        {
            Gameplay = c.Gameplay with { Progression = c.Gameplay.Progression with { Fatigue = 148, FatigueLimit = 188, FatigueDay = today } }
        }, f.Store);
        await FormPartyAsync(f);

        var p0N9 = f.Sent[0].Last(p => p.Class == 0 && p.Opcode == 9).Body;
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(p0N9.AsSpan(p0N9.Length - 13, 4)));
        Check.Equal((ushort)36, BinaryPrimitives.ReadUInt16LittleEndian(p0N9.AsSpan(p0N9.Length - 9, 2)));
        Check.Equal((ushort)156, BinaryPrimitives.ReadUInt16LittleEndian(p0N9.AsSpan(p0N9.Length - 7, 2)));
        Check.Equal((ushort)40, BinaryPrimitives.ReadUInt16LittleEndian(p0N9.AsSpan(p0N9.Length - 5, 2)));
        Check.Equal((ushort)188, BinaryPrimitives.ReadUInt16LittleEndian(p0N9.AsSpan(p0N9.Length - 3, 2)));
    }

    private static async Task AdventureFriendCrossMapPartyInviteAndCrossAreaMenuAsync()
    {
        await using var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 3);
        for (int i = 0; i < f.Players.Count; i++)
        {
            Check.Equal("LocalPartyPeerRegistered",
                (await f.SendAsync(i, 2, BuildUdpRegister(port: (ushort)(7601 + i)), seq: (ushort)(1 + i))).Outcome);
        }

        // Customize distinct character names, adventure names, and move P1 to another area in the same town.
        await f.Players[0].Change(c => c with { Name = "主号战士", Town = 38, Area = 0 }, f.Store);
        await f.Players[1].Change(c => c with { Name = "帝炉弑天", Town = 40, Area = 2 }, f.Store);
        await f.Players[2].Change(c => c with { Name = "跨区队友", Town = 40, Area = 2 }, f.Store);
        foreach (var (idx, advName) in new[] { (0, "主号冒险团"), (1, "炙瑾"), (2, "三号冒险团") })
        {
            var acc = f.Players[idx].Account with { Adventure = f.Players[idx].Account.Adventure with { Name = advName } };
            f.Store.Accounts[acc.Account] = new(acc, f.Store.Accounts[acc.Account].Assets);
            await f.Players[idx].Publish(acc, f.Store.Accounts[acc.Account].Assets);
        }

        // 1. 110CN same-channel cross-area C10(kind=15) succeeds and returns 11B N7(kind=15), while 100-cap still rejects.
        f.ClearFrames();
        ushort uid1 = f.Players[1].Identity.Character;
        byte[] c10Menu = new PacketWriter(13).U16(uid1).U8(LocalPartyPeerPackets.NearbyMenuKind).U32(0).U16(1).U32(0).Bytes();
        var crossAreaMenuRes = await f.SendAsync(0, 10, c10Menu, seq: 10);
        Check.Equal("LocalNearbyMenuQueued", crossAreaMenuRes.Outcome);
        Check.Equal(Client110PartyPackets.NearbyMenuBytes110, f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 7).Body.Length);

        await using (var legacy = await PartyHostFixture.CreateAsync(client110Bridge: false, playerCount: 2))
        {
            for (int i = 0; i < 2; i++)
                await legacy.SendAsync(i, 2, BuildUdpRegister(port: (ushort)(7701 + i)), seq: (ushort)(1 + i));
            await legacy.Players[0].Change(c => c with { Town = 38, Area = 0 }, legacy.Store);
            await legacy.Players[1].Change(c => c with { Town = 40, Area = 1 }, legacy.Store);
            byte[] legacyMenu = new PacketWriter(13).U16(legacy.Players[1].Identity.Character).U8(LocalPartyPeerPackets.NearbyMenuKind).U32(0).U16(0).U32(0).Bytes();
            var legacyRes = await legacy.SendAsync(0, 10, legacyMenu, seq: 11);
            Check.Equal("LocalNearbyMenuRejected", legacyRes.Outcome);
        }

        // 2. C2147 cross-map inspect by adventure name & character name returns U8(1)+U32(0)+U32(uid)+Mode0[3..]+Mode3[3..].
        var bridgeRoutes = Client110BridgeModule.Routes().ToDictionary(kv => kv.Key, kv => kv.Value);
        var c2147Handler = bridgeRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110PartyPackets.ExpandingPartyUserInfoOpcode)];
        foreach (var (lookupMode, targetName) in new[] { (0, "帝炉弑天"), (1, "炙瑾") })
        {
            f.ClearFrames();
            var inspectRes = await c2147Handler.HandleAsync(ClientPacket(Client110PartyPackets.ExpandingPartyUserInfoOpcode,
                BuildExpandingUserInfo2147(0, lookupMode, targetName), seq: 12), f.Contexts[0], CancellationToken.None);
            Check.Equal("Client110ExpandingPartyUserInfoProjected", inspectRes.Outcome);
            var ack2147 = f.Sent[0].Single(p => p.Class == 1 && p.Opcode == Client110PartyPackets.ExpandingPartyUserInfoOpcode);
            Check.Equal((byte)1, ack2147.Body[0]);
            Check.Equal((uint)uid1, BinaryPrimitives.ReadUInt32LittleEndian(ack2147.Body.AsSpan(5, 4)));
        }

        // 3. Cross-map C2148 invite by adventure name: sender receives 7B ACK2148 (resultType=0), target receives N2 Mode0 + 19B N7(kind=0).
        f.ClearFrames();
        var inviteRes = await f.SendAsync(0, Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode,
            BuildExpandingJoinOrInvite2148(1, "炙瑾"), seq: 13);
        Check.Equal("Client110ExpandingPartyJoinOrInviteInvited", inviteRes.Outcome);
        var ack2148 = f.Sent[0].Single(p => p.Class == 1 && p.Opcode == Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode).Body;
        Check.Equal(Client110PartyPackets.ExpandingPartyJoinOrInviteAckBytes, ack2148.Length);
        Check.Equal((byte)1, ack2148[0]);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(ack2148.AsSpan(1, 4)));
        Check.Equal((byte)Client110ChannelDirectoryPackets.DefaultServerGroup, ack2148[5]);
        Check.Equal((byte)19, ack2148[6]);

        Check.True(f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 0));
        var n7 = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 7).Body;
        Check.Equal(Client110PartyPackets.OrdinaryInviteBytes, n7.Length);
        Check.Equal(f.Players[0].Identity.Character, BinaryPrimitives.ReadUInt16LittleEndian(n7.AsSpan(0, 2)));

        // P1 accepts via C11 -> 2-member party formed.
        Check.Equal("LocalPartyJoined",
            (await f.SendAsync(1, 11, new PacketWriter(7).U16(f.Players[0].Identity.Character).U8(0).U32(0).Bytes(), seq: 14)).Outcome);
        Check.Equal(2, f.World.For(f.Players[0].Identity)!.Members.Length);

        // 4. Solo P2 clicks non-leader member P1 via C2148 -> automatically forwarded to leader P0 with resultType=1 (application).
        f.ClearFrames();
        var applyRes = await f.SendAsync(2, Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode,
            BuildExpandingJoinOrInvite2148(0, "帝炉弑天"), seq: 15);
        Check.Equal("Client110ExpandingPartyJoinOrInviteInvited", applyRes.Outcome);
        var applyAck = f.Sent[2].Single(p => p.Class == 1 && p.Opcode == Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode).Body;
        Check.Equal(Client110PartyPackets.ExpandingPartyJoinOrInviteAckBytes, applyAck.Length);
        Check.Equal((byte)1, applyAck[0]);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(applyAck.AsSpan(1, 4)));
        Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 7 && p.Body.Length == Client110PartyPackets.OrdinaryInviteBytes));
        Check.True(!f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 7));

        // 5. Offline target & cross-channel target return strict 7B failure ACK2148 + N488 notice.
        f.ClearFrames();
        var offlineRes = await f.SendAsync(0, Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode,
            BuildExpandingJoinOrInvite2148(0, "不存在的角色"), seq: 16);
        Check.Equal("Client110ExpandingPartyJoinOrInviteRejected", offlineRes.Outcome);
        var offlineAck = f.Sent[0].Single(p => p.Class == 1 && p.Opcode == Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode).Body;
        Check.Equal(Client110PartyPackets.ExpandingPartyJoinOrInviteAckBytes, offlineAck.Length);
        Check.Equal((byte)0, offlineAck[0]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(offlineAck.AsSpan(1, 2)));
        Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 488));

        f.ClearFrames();
        var crossChSender = f.Contexts[0] with { ChannelId = 20 };
        var crossChRes = await f.Module.HandleAsync(
            ClientPacket(Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode, BuildExpandingJoinOrInvite2148(1, "炙瑾"), seq: 17),
            null, crossChSender, CancellationToken.None);
        Check.Equal("Client110ExpandingPartyJoinOrInviteRejected", crossChRes.Outcome);
        var crossChAck = f.Sent[0].Single(p => p.Class == 1 && p.Opcode == Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode).Body;
        Check.Equal(Client110PartyPackets.ExpandingPartyJoinOrInviteAckBytes, crossChAck.Length);
        Check.Equal((byte)0, crossChAck[0]);
        Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 488));
    }

    private static async Task TownGhostDepartureOnDungeonEntryExitAndDisconnectAsync()
    {
        // 1. Dungeon entry from a public town:
        //    - Stranger in the same public town/area receives N6 RemoveActor(actorId)
        //    - Active party teammate receives 16B N23(Town=38, Area=1) instead of N6 so the town model disappears without clearing party slot
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 3))
        {
            for (int i = 0; i < 3; i++)
                await f.Players[i].Change(c => c with { Town = 11, Area = 1 }, f.Store);
            await FormPartyAsync(f, memberCount: 2); // P0 + P1 in party, P2 stranger in same public town/area
            ushort uid0 = f.Players[0].Identity.Character;
            var beforeDungeon = f.Contexts[0].Session.Snapshot;
            f.ClearFrames();
            await f.Players[0].Publish(new LocalDungeonState(
                f.Players[0].Account.OwnerGuid, f.Players[0].Account.Epoch, uid0,
                LocalDungeonPhase.Loading, 0, [], null, 0));
            Client110SocialModule.NotifyTownDepartureIfNeeded(beforeDungeon, f.Contexts[0], f.World);

            // Stranger P2 must receive N6 RemoveActor(uid0)
            var p2N6 = f.Sent[2].Single(p => p.Class == 0 && p.Opcode == 6);
            Check.Equal(2, p2N6.Body.Length);
            Check.Equal(uid0, BinaryPrimitives.ReadUInt16LittleEndian(p2N6.Body));

            // Teammate P1 must NOT receive N6 (protects party slot), and MUST receive 16B N23 moving actor to (38, 1)
            Check.True(!f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 6),
                "Active party teammate must not receive N6 RemoveActor on dungeon entry");
            var p1N23 = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == LocalEntryPackets.AreaOpcode);
            Check.Equal(16, p1N23.Body.Length);
            Check.Equal(uid0, BinaryPrimitives.ReadUInt16LittleEndian(p1N23.Body.AsSpan(0, 2)));
            Check.Equal(38u, BinaryPrimitives.ReadUInt32LittleEndian(p1N23.Body.AsSpan(2, 4)));
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(p1N23.Body.AsSpan(6, 4)));
            Check.True(ReferenceEquals(f.World.For(f.Players[0].Identity), f.World.For(f.Players[1].Identity)));
        }

        // 2. Party member returns to character select (C7) or exits game (C3) via VisibilityHandler:
        //    Both teammate P1 and stranger P2 must receive N6 RemoveActor(uid0).
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 3))
        {
            for (int i = 0; i < 3; i++)
                await f.Players[i].Change(c => c with { Town = 11, Area = 1 }, f.Store);
            await FormPartyAsync(f, memberCount: 2);
            ushort uid0 = f.Players[0].Identity.Character;
            f.ClearFrames();

            var visibility = Client110SocialModule.WrapVisibility(
                new ActionStubHandler(async (ctx, _) =>
                {
                    var returned = f.Players[0].Account with { Phase = LocalEntryPhase.CharacterList, Selected = null };
                    await f.Players[0].Publish(returned);
                    return new RouteResult("LocalEntryReturned");
                }),
                f.World);

            await visibility.HandleAsync(ClientPacket(LocalEntryPackets.ReturnOpcode, [], 1), f.Contexts[0], CancellationToken.None);

            foreach (int viewer in new[] { 1, 2 })
            {
                var n6 = f.Sent[viewer].Single(p => p.Class == 0 && p.Opcode == 6);
                Check.Equal(2, n6.Body.Length);
                Check.Equal(uid0, BinaryPrimitives.ReadUInt16LittleEndian(n6.Body));
                Check.True(!f.Sent[viewer].Any(p => p.Class == 0 && p.Opcode == LocalEntryPackets.AreaOpcode));
            }
        }

        // 3. Abrupt TCP disconnect (Session.Active == false -> LocalPartyModule.ClosedAsync):
        //    Both former teammate P1 and stranger P2 must receive N6 RemoveActor(uid0).
        await using (var f = await PartyHostFixture.CreateAsync(client110Bridge: true, playerCount: 3))
        {
            for (int i = 0; i < 3; i++)
                await f.Players[i].Change(c => c with { Town = 11, Area = 1 }, f.Store);
            await FormPartyAsync(f, memberCount: 2);
            ushort uid0 = f.Players[0].Identity.Character;
            f.ClearFrames();

            await f.Players[0].Session.DisposeAsync();
            Check.True(!f.Contexts[0].Session.Snapshot.Active);

            await f.Module.ClosedAsync(f.Contexts[0], CancellationToken.None);

            foreach (int viewer in new[] { 1, 2 })
            {
                var n6 = f.Sent[viewer].Single(p => p.Class == 0 && p.Opcode == 6);
                Check.Equal(uid0, BinaryPrimitives.ReadUInt16LittleEndian(n6.Body));
            }
        }
    }

    private sealed class ActionStubHandler(Func<RouteContext, CancellationToken, ValueTask<RouteResult>> run) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => run(context, token);
    }

    private sealed class SaveOptions197Stub : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte[] options = Client110PreferencePackets.ReadGameOptionsSave(packet.Body);
            await context.Session.SubmitAsync(new LocalSaveClient110GameOptionsCommand([.. options]), token);
            return new RouteResult("LocalEntryOptionsSaved");
        }
    }
    private sealed class StubOkHandler : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult("LocalEntryTownEntered"));
    }

    private sealed class StubPassthroughHandler : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult($"BakalInnerHandled:{packet.Opcode}"));
    }
}
